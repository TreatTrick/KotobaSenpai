<#
.SYNOPSIS
Tier 1 runtime verification harness for KotobaSenpai.

.DESCRIPTION
Provides doctor, list, ui, and cli verification actions compatible with both
Windows PowerShell 5.1 and PowerShell 7 (pwsh).

UI scenarios run with an isolated temporary LOCALAPPDATA so host settings
under %LOCALAPPDATA%\KotobaSenpai are never modified.
#>
[CmdletBinding()]
param(
    [Parameter(Position = 0)]
    [ValidateSet('doctor', 'list', 'ui', 'cli')]
    [string]$Action = 'doctor',

    [string]$Scenario = 'anki-settings',

    [ValidateSet('Dark', 'Light')]
    [string]$Theme = 'Dark',

    [ValidateSet('en', 'zh-CN')]
    [string]$Culture = 'en',

    [string]$OutDir,

    [string]$PublishDirectory,

    [ValidateSet('Release', 'Debug')]
    [string]$Configuration = 'Release',

    [switch]$Build,

    [switch]$IncludeInteractive,

    [switch]$VisibleDesktop,

    [int]$TimeoutSeconds = 60
)

$ErrorActionPreference = 'Stop'

. (Join-Path $PSScriptRoot 'HiddenDesktop.ps1')

$repoRoot = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
$appTestsProject = Join-Path $repoRoot 'tests\KotobaSenpai.App.Tests\KotobaSenpai.App.Tests.csproj'
$appProject = Join-Path $repoRoot 'src\KotobaSenpai.App\KotobaSenpai.App.csproj'
$cliCheckScript = Join-Path $repoRoot 'tests\Check-AgentCli.ps1'
$appTestsExe = Join-Path $repoRoot ("tests\KotobaSenpai.App.Tests\bin\$Configuration\net10.0-windows10.0.19041.0\KotobaSenpai.App.Tests.exe")
$interactiveScenarios = @('native-shortcuts', 'support-activation')

function New-IsolatedTempDir {
    param([string]$Prefix)
    $root = [System.IO.Path]::GetFullPath([System.IO.Path]::GetTempPath())
    $dir = Join-Path $root ($Prefix + [Guid]::NewGuid().ToString('N'))
    [void](New-Item -ItemType Directory -Path $dir -Force)
    return $dir
}

function Remove-IsolatedTempDir {
    param(
        [string]$Path,
        [string]$Prefix
    )
    if ([string]::IsNullOrWhiteSpace($Path) -or -not (Test-Path -LiteralPath $Path)) {
        return
    }
    $tempRoot = [System.IO.Path]::GetFullPath([System.IO.Path]::GetTempPath())
    $resolved = [System.IO.Path]::GetFullPath($Path)
    $leaf = [System.IO.Path]::GetFileName($resolved)
    $escapedPrefix = [Regex]::Escape($Prefix)
    if (-not $resolved.StartsWith($tempRoot, [StringComparison]::OrdinalIgnoreCase) -or
        $leaf -notmatch ('^' + $escapedPrefix + '[0-9a-f]{32}$')) {
        throw "Refusing to remove directory outside expected temp location: $resolved"
    }
    Remove-Item -LiteralPath $resolved -Recurse -Force
}

function Invoke-BoundedProcess {
    param(
        [string]$FilePath,
        [string]$Arguments,
        [hashtable]$Environment,
        [int]$TimeoutSec,
        [switch]$UseHiddenDesktop
    )
    if ($UseHiddenDesktop -and [string]::IsNullOrEmpty($Arguments)) {
        $result = Invoke-OnHiddenDesktop -FilePath $FilePath -ArgumentList @() -WorkingDirectory $repoRoot -Environment $Environment -TimeoutSeconds $TimeoutSec
        return [PSCustomObject]@{
            ExitCode = $result.ExitCode
            TimedOut = $result.TimedOut
            StdOut   = $result.StdOut
            StdErr   = $result.StdErr
        }
    }

    $startInfo = New-Object System.Diagnostics.ProcessStartInfo
    $startInfo.FileName = $FilePath
    $startInfo.Arguments = $Arguments
    $startInfo.WorkingDirectory = $repoRoot
    $startInfo.UseShellExecute = $false
    $startInfo.CreateNoWindow = $true
    $startInfo.RedirectStandardOutput = $true
    $startInfo.RedirectStandardError = $true

    if ($Environment) {
        foreach ($key in $Environment.Keys) {
            $value = $Environment[$key]
            if ($null -eq $value) {
                $startInfo.EnvironmentVariables.Remove($key)
            }
            else {
                $startInfo.EnvironmentVariables[$key] = [string]$value
            }
        }
    }

    $process = New-Object System.Diagnostics.Process
    $process.StartInfo = $startInfo
    $timedOut = $false
    try {
        [void]$process.Start()
        $stdoutTask = $process.StandardOutput.ReadToEndAsync()
        $stderrTask = $process.StandardError.ReadToEndAsync()
        $timeoutMs = [Math]::Max(1000, $TimeoutSec * 1000)
        if (-not $process.WaitForExit($timeoutMs)) {
            $timedOut = $true
            try {
                & taskkill.exe /T /F /PID $process.Id 2>&1 | Out-Null
            }
            catch {
                try { $process.Kill() } catch { }
            }
            [void]$process.WaitForExit(5000)
        }
        $stdout = $stdoutTask.GetAwaiter().GetResult()
        $stderr = $stderrTask.GetAwaiter().GetResult()
        $exitCode = if ($timedOut) { 124 } else { $process.ExitCode }
        return [PSCustomObject]@{
            ExitCode = $exitCode
            TimedOut = $timedOut
            StdOut   = $stdout
            StdErr   = $stderr
        }
    }
    finally {
        $process.Dispose()
    }
}

function Ensure-AppTestsBuilt {
    if ($Build -or -not (Test-Path -LiteralPath $appTestsExe -PathType Leaf)) {
        Write-Host "Building KotobaSenpai.App.Tests ($Configuration)..."
        & dotnet build $appTestsProject -c $Configuration --nologo
        if ($LASTEXITCODE -ne 0) {
            throw "dotnet build failed with exit code $LASTEXITCODE."
        }
    }
    if (-not (Test-Path -LiteralPath $appTestsExe -PathType Leaf)) {
        throw "Test executable not found after build: $appTestsExe"
    }
}

function Get-ScenarioList {
    Ensure-AppTestsBuilt
    $tempLocalAppData = New-IsolatedTempDir -Prefix 'kotoba-verify-'
    try {
        $result = Invoke-BoundedProcess -FilePath $appTestsExe -Arguments '' -TimeoutSec $TimeoutSeconds -Environment @{
            'KOTOBA_DESKTOP_SCENARIO' = 'list'
            'LOCALAPPDATA'            = $tempLocalAppData
            'KOTOBA_VERIFY_OUT'       = $null
            'KOTOBA_VERIFY_THEME'     = $null
            'KOTOBA_VERIFY_CULTURE'   = $null
        }
        if ($result.ExitCode -ne 0) {
            throw "Failed to list scenarios (exit $($result.ExitCode)): $($result.StdErr)"
        }
        return $result.StdOut.Trim()
    }
    finally {
        Remove-IsolatedTempDir -Path $tempLocalAppData -Prefix 'kotoba-verify-'
    }
}

function Invoke-Doctor {
    Write-Host '=== KotobaSenpai Verification Doctor ==='
    $dotnetVersion = $null
    try {
        $dotnetVersion = (& dotnet --version 2>&1) -join ' '
    }
    catch {
        $dotnetVersion = $null
    }
    if ([string]::IsNullOrWhiteSpace($dotnetVersion) -or $LASTEXITCODE -ne 0) {
        Write-Host '[FAIL] dotnet SDK not found on PATH.'
        return 1
    }
    Write-Host ("[OK]   dotnet SDK: {0}" -f $dotnetVersion.Trim())

    if (Test-Path -LiteralPath $appTestsExe -PathType Leaf) {
        $exeInfo = Get-Item -LiteralPath $appTestsExe
        $newestSrc = Get-ChildItem -Path (Join-Path $repoRoot 'src') -Recurse -File -ErrorAction SilentlyContinue |
            Where-Object { $_.FullName -notmatch '\\(bin|obj)\\' } |
            Sort-Object -Property LastWriteTimeUtc -Descending |
            Select-Object -First 1
        if ($null -ne $newestSrc -and $newestSrc.LastWriteTimeUtc -gt $exeInfo.LastWriteTimeUtc) {
            $relSrc = $newestSrc.FullName.Substring($repoRoot.Length + 1)
            Write-Host ("[WARN] {0} is stale (exe: {1:u}, newest src: {2} @ {3:u}). Pass -Build to refresh." -f $Configuration, $exeInfo.LastWriteTimeUtc, $relSrc, $newestSrc.LastWriteTimeUtc)
        }
        else {
            Write-Host ("[OK]   App.Tests binary ({0}): {1} (built {2:u})" -f $Configuration, $appTestsExe, $exeInfo.LastWriteTimeUtc)
        }
    }
    else {
        Write-Host ("[WARN] App.Tests binary ({0}) missing: {1}. Run with -Build." -f $Configuration, $appTestsExe)
    }

    $assetChecks = @(
        [PSCustomObject]@{ Asset = 'UniDic';           Files = @('src\KotobaSenpai.App\Assets\UniDic\unidic-3.1.0.zip') },
        [PSCustomObject]@{ Asset = 'JMdict';           Files = @('src\KotobaSenpai.App\Assets\Dictionary\jmdict.db') },
        [PSCustomObject]@{ Asset = 'PitchAccent DB';   Files = @('src\KotobaSenpai.App\Assets\Dictionary\pitch-accent.db') },
        [PSCustomObject]@{ Asset = 'MeikiOCR';         Files = @(
            'src\KotobaSenpai.Platform.Windows\Models\meiki.text.detect.v0.1.960x544.onnx',
            'src\KotobaSenpai.Platform.Windows\Models\meiki.text.rec.v0.960x32.onnx'
        ) },
        [PSCustomObject]@{ Asset = 'PP-OCRv5';         Files = @(
            'src\KotobaSenpai.Platform.Windows\Models\ppocrv5_mobile_rec.onnx',
            'src\KotobaSenpai.Platform.Windows\Models\ppocrv5_dict.txt'
        ) },
        [PSCustomObject]@{ Asset = 'PitchAccent ONNX'; Files = @(
            'src\KotobaSenpai.Platform.Windows\Models\pitch-accent\pitch-accent.onnx',
            'src\KotobaSenpai.Platform.Windows\Models\pitch-accent\vocab.json',
            'src\KotobaSenpai.Platform.Windows\Models\pitch-accent\model_config.json'
        ) },
        [PSCustomObject]@{ Asset = 'VOICEVOX Nemo';    Files = @(
            'src\KotobaSenpai.Platform.Windows\Models\tts\voicevox_core.dll',
            'src\KotobaSenpai.Platform.Windows\Models\tts\voicevox_onnxruntime.dll',
            'src\KotobaSenpai.Platform.Windows\Models\tts\n0.vvm',
            'src\KotobaSenpai.Platform.Windows\Models\tts\open_jtalk_dic_utf_8-1.11\sys.dic'
        ) },
        [PSCustomObject]@{ Asset = 'NDLOCR-Lite';      Files = @(
            'src\KotobaSenpai.Platform.Windows\Models\ndlocr-lite\deim-s-1024x1024-261124.onnx',
            'src\KotobaSenpai.Platform.Windows\Models\ndlocr-lite\parseq-ndl-24x768-100-tiny-153epoch-261124.onnx',
            'src\KotobaSenpai.Platform.Windows\Models\ndlocr-lite\NDLmoji.yaml'
        ) }
    )

    Write-Host ''
    Write-Host 'Offline Assets:'
    $rows = @()
    foreach ($item in $assetChecks) {
        $presentCount = 0
        foreach ($rel in $item.Files) {
            if (Test-Path -LiteralPath (Join-Path $repoRoot $rel) -PathType Leaf) {
                $presentCount++
            }
        }
        $status = if ($presentCount -eq $item.Files.Count) {
            'Present'
        }
        elseif ($presentCount -eq 0) {
            'Missing'
        }
        else {
            ("Partial ({0}/{1})" -f $presentCount, $item.Files.Count)
        }
        $rows += [PSCustomObject]@{
            Asset  = $item.Asset
            Status = $status
            Files  = ("{0}/{1}" -f $presentCount, $item.Files.Count)
        }
    }
    $rows | Format-Table -AutoSize | Out-String | Write-Host

    $orphans = @(Get-Process -Name 'KotobaSenpai.App.Tests' -ErrorAction SilentlyContinue)
    if ($orphans.Count -gt 0) {
        $pids = ($orphans | ForEach-Object { $_.Id }) -join ', '
        Write-Host ("[WARN] Orphaned KotobaSenpai.App.Tests process(es) detected: PID {0}" -f $pids)
    }
    else {
        Write-Host '[OK]   No orphaned KotobaSenpai.App.Tests processes.'
    }

    return 0
}

function Invoke-UiVerification {
    Ensure-AppTestsBuilt

    if ([string]::IsNullOrWhiteSpace($OutDir)) {
        $timestamp = Get-Date -Format 'yyyyMMdd-HHmmss'
        $resolvedOutDir = Join-Path $repoRoot ("artifacts\verify\" + $timestamp)
    }
    elseif ([System.IO.Path]::IsPathRooted($OutDir)) {
        $resolvedOutDir = [System.IO.Path]::GetFullPath($OutDir)
    }
    else {
        $resolvedOutDir = [System.IO.Path]::GetFullPath((Join-Path $repoRoot $OutDir))
    }
    [void](New-Item -ItemType Directory -Path $resolvedOutDir -Force)

    $targets = @()
    if ([string]::Equals($Scenario, 'all', [StringComparison]::OrdinalIgnoreCase)) {
        $rawList = Get-ScenarioList
        $all = $rawList | ConvertFrom-Json
        foreach ($name in $all) {
            if (-not $IncludeInteractive -and ($interactiveScenarios -contains $name)) {
                Write-Host ("[SKIP] Interactive scenario '{0}' (pass -IncludeInteractive to run)." -f $name)
                continue
            }
            $targets += [string]$name
        }
    }
    else {
        $targets += $Scenario
    }

    $failures = @()
    foreach ($name in $targets) {
        $tempLocalAppData = New-IsolatedTempDir -Prefix 'kotoba-verify-'
        Write-Host ("[RUN]  {0} (Theme={1}, Culture={2})" -f $name, $Theme, $Culture)
        $useHidden = (Test-KotobaHiddenDesktopRequested -VisibleDesktop:$VisibleDesktop) -and ($interactiveScenarios -notcontains $name)
        try {
            $result = Invoke-BoundedProcess -FilePath $appTestsExe -Arguments '' -TimeoutSec $TimeoutSeconds -UseHiddenDesktop:$useHidden -Environment @{
                'KOTOBA_DESKTOP_SCENARIO' = $name
                'KOTOBA_VERIFY_OUT'       = $resolvedOutDir
                'KOTOBA_VERIFY_THEME'     = $Theme
                'KOTOBA_VERIFY_CULTURE'   = $Culture
                'LOCALAPPDATA'            = $tempLocalAppData
            }
            if ($result.TimedOut) {
                Write-Host ("[FAIL] {0} timed out after {1}s." -f $name, $TimeoutSeconds)
                $failures += $name
            }
            elseif ($result.ExitCode -ne 0) {
                Write-Host ("[FAIL] {0} exited with code {1}." -f $name, $result.ExitCode)
                if (-not [string]::IsNullOrWhiteSpace($result.StdErr)) {
                    Write-Host $result.StdErr.Trim()
                }
                $failures += $name
            }
            else {
                Write-Host ("[PASS] {0}" -f $name)
            }
        }
        finally {
            Remove-IsolatedTempDir -Path $tempLocalAppData -Prefix 'kotoba-verify-'
        }
    }

    Write-Host ''
    Write-Host ("Evidence directory: {0}" -f $resolvedOutDir)
    $artifacts = @(Get-ChildItem -LiteralPath $resolvedOutDir -File | Sort-Object -Property Name)
    if ($artifacts.Count -gt 0) {
        $table = @()
        foreach ($file in $artifacts) {
            $clipped = ''
            $zeroSize = ''
            if ($file.Name.EndsWith('.layout.json', [StringComparison]::OrdinalIgnoreCase)) {
                try {
                    $layout = Get-Content -LiteralPath $file.FullName -Raw | ConvertFrom-Json
                    $clipped = [string]$layout.clippedElements.Count
                    $zeroSize = [string]$layout.zeroSizeInteractiveElements.Count
                }
                catch {
                    $clipped = 'ERR'
                    $zeroSize = 'ERR'
                }
            }
            $table += [PSCustomObject]@{
                File     = $file.Name
                Bytes    = $file.Length
                Clipped  = $clipped
                ZeroSize = $zeroSize
            }
        }
        $table | Format-Table -AutoSize | Out-String | Write-Host
    }
    else {
        Write-Host '[WARN] No artifacts were written to the output directory.'
    }

    if ($failures.Count -gt 0) {
        Write-Host ("[FAIL] {0} scenario(s) failed: {1}" -f $failures.Count, ($failures -join ', '))
        return 1
    }
    return 0
}

function Invoke-CliVerification {
    $tempPublish = $null
    $tempLocalAppData = New-IsolatedTempDir -Prefix 'kotoba-verify-'
    try {
        if ([string]::IsNullOrWhiteSpace($PublishDirectory)) {
            $tempPublish = New-IsolatedTempDir -Prefix 'kotoba-verify-pub-'
            Write-Host ("Publishing KotobaSenpai.App ({0}) to {1}..." -f $Configuration, $tempPublish)
            & dotnet publish $appProject -c $Configuration -o $tempPublish --nologo
            if ($LASTEXITCODE -ne 0) {
                throw "dotnet publish failed with exit code $LASTEXITCODE. Ensure offline assets are staged or pass -PublishDirectory."
            }
            $targetPublishDir = $tempPublish
        }
        else {
            $targetPublishDir = (Resolve-Path -LiteralPath $PublishDirectory).Path
        }

        $previousLocalAppData = $env:LOCALAPPDATA
        try {
            $env:LOCALAPPDATA = $tempLocalAppData
            if ($PSVersionTable.PSEdition -eq 'Desktop' -and (Get-Command pwsh -ErrorAction SilentlyContinue)) {
                & pwsh -NoProfile -File $cliCheckScript -PublishDirectory $targetPublishDir
            }
            else {
                & $cliCheckScript -PublishDirectory $targetPublishDir
            }
            if ($LASTEXITCODE -ne 0) {
                return $LASTEXITCODE
            }
            return 0
        }
        finally {
            $env:LOCALAPPDATA = $previousLocalAppData
        }
    }
    finally {
        Remove-IsolatedTempDir -Path $tempLocalAppData -Prefix 'kotoba-verify-'
        if ($null -ne $tempPublish) {
            Remove-IsolatedTempDir -Path $tempPublish -Prefix 'kotoba-verify-pub-'
        }
    }
}

switch ($Action) {
    'doctor' { exit (Invoke-Doctor) }
    'list'   { Write-Output (Get-ScenarioList); exit 0 }
    'ui'     { exit (Invoke-UiVerification) }
    'cli'    { exit (Invoke-CliVerification) }
}
