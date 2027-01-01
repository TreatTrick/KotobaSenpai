param(
    [switch]$Fast,
    [switch]$Full,
    [switch]$WithAssets,
    [switch]$Website,
    [switch]$VisibleDesktop
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

. (Join-Path $PSScriptRoot 'HiddenDesktop.ps1')

if (-not $Fast -and -not $Full -and -not $WithAssets -and -not $Website) {
    $Fast = $true
}

$runFast = $Fast -or $Full
$runPublish = $Full
$repoRoot = Split-Path -Parent $PSScriptRoot
$failures = New-Object 'System.Collections.Generic.List[string]'

function Invoke-Step {
    param(
        [Parameter(Mandatory = $true)][string]$Name,
        [Parameter(Mandatory = $true)][scriptblock]$Action
    )

    Write-Host "==> $Name"
    $global:LASTEXITCODE = 0
    try {
        & $Action
        if ($LASTEXITCODE -ne 0) {
            throw "Command exited with code $LASTEXITCODE."
        }
        Write-Host "    PASS: $Name"
    }
    catch {
        $message = $_.Exception.Message
        $failures.Add("${Name}: $message")
        Write-Host "    FAIL: $Name ($message)"
    }
}

function Invoke-DotnetTestSuite {
    param(
        [Parameter(Mandatory = $true)][string]$Name,
        [Parameter(Mandatory = $true)][string]$Project,
        [string]$Filter,
        [string]$TrxFileName = 'results.trx',
        [switch]$UseHiddenDesktop
    )

    $resultsDir = Join-Path $repoRoot 'TestResults'
    $argsList = @(
        'test', $Project,
        '-c', 'Release',
        '--no-build',
        '--nologo',
        '--logger', "trx;LogFileName=$TrxFileName",
        '--results-directory', $resultsDir,
        '--blame-hang',
        '--blame-hang-timeout', '10m'
    )
    if (-not [string]::IsNullOrWhiteSpace($Filter)) {
        $argsList += @('--filter', $Filter)
    }

    Invoke-Step -Name $Name -Action {
        if ($UseHiddenDesktop -and (Test-KotobaHiddenDesktopRequested -VisibleDesktop:$VisibleDesktop)) {
            $dotnetPath = (Get-Command dotnet).Source
            $result = Invoke-OnHiddenDesktop -FilePath $dotnetPath -ArgumentList $argsList -WorkingDirectory $repoRoot
            if (-not [string]::IsNullOrEmpty($result.StdOut)) {
                [Console]::Out.Write($result.StdOut)
            }
            if (-not [string]::IsNullOrEmpty($result.StdErr)) {
                [Console]::Error.Write($result.StdErr)
            }
            $global:LASTEXITCODE = $result.ExitCode
        }
        else {
            & dotnet @argsList
        }
    }
}

Push-Location -LiteralPath $repoRoot
try {
    $needsBuild = $runFast -or $WithAssets
    if ($needsBuild) {
        Invoke-Step -Name 'Build (Release)' -Action {
            & dotnet build KotobaSenpai.slnx -c Release --nologo
        }
    }

    if ($runFast) {
        if ($failures.Count -eq 0) {
            Invoke-DotnetTestSuite -Name 'Test / Core' -Project 'tests/KotobaSenpai.Core.Tests/KotobaSenpai.Core.Tests.csproj' -TrxFileName 'core.trx'
            Invoke-DotnetTestSuite -Name 'Test / Architecture' -Project 'tests/KotobaSenpai.Architecture.Tests/KotobaSenpai.Architecture.Tests.csproj' -TrxFileName 'architecture.trx'
            Invoke-DotnetTestSuite -Name 'Test / Platform.Windows' -Project 'tests/KotobaSenpai.Platform.Windows.Tests/KotobaSenpai.Platform.Windows.Tests.csproj' -Filter 'Category!=RequiresAssets' -TrxFileName 'platform-windows.trx'
            Invoke-DotnetTestSuite -Name 'Test / Presentation.Wpf' -Project 'tests/KotobaSenpai.Presentation.Wpf.Tests/KotobaSenpai.Presentation.Wpf.Tests.csproj' -TrxFileName 'presentation-wpf.trx' -UseHiddenDesktop
            Invoke-DotnetTestSuite -Name 'Test / App' -Project 'tests/KotobaSenpai.App.Tests/KotobaSenpai.App.Tests.csproj' -Filter 'Category!=InteractiveDesktop' -TrxFileName 'app.trx' -UseHiddenDesktop
        }
        else {
            Write-Host 'Skipping fast test suites because the Release build failed.'
        }
    }

    if ($runPublish) {
        if ($failures.Count -eq 0) {
            $publishDir = Join-Path $repoRoot 'artifacts/local-gate-publish'
            try {
                Invoke-Step -Name 'Publish App (Release)' -Action {
                    if (Test-Path -LiteralPath $publishDir) {
                        Remove-Item -LiteralPath $publishDir -Recurse -Force
                    }
                    & dotnet publish src/KotobaSenpai.App/KotobaSenpai.App.csproj -c Release -o $publishDir --nologo
                }

                if ($failures.Count -eq 0) {
                    Invoke-Step -Name 'Check Agent CLI Contract' -Action {
                        $cliScript = Join-Path $repoRoot 'tests/Check-AgentCli.ps1'
                        if ($PSVersionTable.PSEdition -eq 'Desktop' -and (Get-Command pwsh -ErrorAction SilentlyContinue)) {
                            & pwsh -NoProfile -File $cliScript -PublishDirectory $publishDir
                        }
                        else {
                            & $cliScript -PublishDirectory $publishDir
                        }
                    }
                }
            }
            finally {
                if (Test-Path -LiteralPath $publishDir) {
                    Remove-Item -LiteralPath $publishDir -Recurse -Force
                }
            }
        }
        else {
            Write-Host 'Skipping publish and CLI contract checks because earlier steps failed.'
        }
    }

    if ($WithAssets) {
        $buildFailed = $failures | Where-Object { $_ -like 'Build (Release):*' }
        if (-not $buildFailed) {
            $resultsDir = Join-Path $repoRoot 'TestResults'
            $trxName = 'integration-assets.trx'
            $trxPath = Join-Path $resultsDir $trxName
            $previousRequireAssets = $env:KOTOBA_REQUIRE_CI_ASSETS
            try {
                $env:KOTOBA_REQUIRE_CI_ASSETS = '1'
                if (Test-Path -LiteralPath $trxPath) {
                    Remove-Item -LiteralPath $trxPath -Force
                }
                Invoke-DotnetTestSuite -Name 'Test / Platform.Windows (assets)' -Project 'tests/KotobaSenpai.Platform.Windows.Tests/KotobaSenpai.Platform.Windows.Tests.csproj' -Filter 'Category=RequiresAssets&AssetScope!=LocalTrainer' -TrxFileName $trxName
            }
            finally {
                if ($null -eq $previousRequireAssets) {
                    Remove-Item Env:KOTOBA_REQUIRE_CI_ASSETS -ErrorAction SilentlyContinue
                }
                else {
                    $env:KOTOBA_REQUIRE_CI_ASSETS = $previousRequireAssets
                }
            }

            Invoke-Step -Name 'Assert zero skipped tests in asset TRX' -Action {
                if (-not (Test-Path -LiteralPath $trxPath -PathType Leaf)) {
                    throw "Expected TRX report not found: $trxPath"
                }
                [xml]$trx = Get-Content -LiteralPath $trxPath -Raw
                $ns = New-Object System.Xml.XmlNamespaceManager($trx.NameTable)
                $ns.AddNamespace('t', 'http://microsoft.com/schemas/VisualStudio/TeamTest/2010')
                $counters = $trx.SelectSingleNode('//t:ResultSummary/t:Counters', $ns)
                if (-not $counters) {
                    throw 'TRX ResultSummary/Counters element is missing.'
                }
                $total = [int]$counters.total
                $executed = [int]$counters.executed
                $passed = [int]$counters.passed
                $failed = [int]$counters.failed
                $notExecuted = [int]$counters.notExecuted
                Write-Host "    TRX counters: total=$total executed=$executed passed=$passed failed=$failed notExecuted=$notExecuted"
                if ($total -eq 0 -or $executed -eq 0 -or $failed -ne 0 -or $notExecuted -ne 0 -or $passed -ne $total) {
                    throw "Asset-backed integration suite failed zero-skip verification (total=$total, executed=$executed, passed=$passed, failed=$failed, notExecuted=$notExecuted)."
                }
            }
        }
        else {
            Write-Host 'Skipping asset-backed integration tests because the Release build failed.'
        }
    }

    if ($Website) {
        $websiteDir = Join-Path $repoRoot 'website'
        Push-Location -LiteralPath $websiteDir
        try {
            Invoke-Step -Name 'Website / pnpm check' -Action {
                & pnpm check
            }
            Invoke-Step -Name 'Website / pnpm test' -Action {
                & pnpm test
            }
            Invoke-Step -Name 'Website / pnpm build' -Action {
                & pnpm build
            }
        }
        finally {
            Pop-Location
        }
    }
}
finally {
    Pop-Location
}

if ($failures.Count -gt 0) {
    Write-Host ''
    Write-Host 'Local gate FAILED:'
    foreach ($failure in $failures) {
        Write-Host "  - $failure"
    }
    exit 1
}

Write-Host ''
Write-Host 'Local gate PASSED.'
exit 0
