<#
.SYNOPSIS
Builds a self-contained Windows installer for KotobaSenpai.

.DESCRIPTION
Requires the .NET 10 SDK and Inno Setup 6 or 7.
Stages only the bundled VOICEVOX native runtime DLLs (voicevox_core.dll, voicevox_onnxruntime.dll,
and VOICEVOX-ONNXRUNTIME-TERMS.txt) via Prepare-VoicevoxNemo.ps1 -NativeRuntimeOnly.
Dictionaries, OCR models, neural pitch-accent weights, and VOICEVOX voice data are decoupled into
downloadable asset packages built by scripts/Build-AssetPackages.ps1 and are excluded from publish.
The installer is written to artifacts/installer. Build intermediates are removed
from the system temporary directory when the script exits.

.EXAMPLE
powershell -ExecutionPolicy Bypass -File .\scripts\Build-Installer.ps1

.EXAMPLE
powershell -ExecutionPolicy Bypass -File .\scripts\Build-Installer.ps1 -InnoSetupCompiler "C:\Tools\Inno Setup 7\ISCC.exe"

.EXAMPLE
powershell -ExecutionPolicy Bypass -File .\scripts\Build-Installer.ps1 -Version "1.0.0"
#>

[CmdletBinding()]
param(
    [string]$Configuration = "Release",
    [string]$Version,
    [string]$OutputDirectory,
    [string]$InnoSetupCompiler,
    [string]$UniDicArchive,
    [string]$JmdictDatabase,
    [string]$PitchAccentDatabase,
    [string]$MeikiDetectModel,
    [string]$MeikiRecognitionModel,
    [string]$PpOcrV5Model,
    [string]$PpOcrV5Dictionary,
    [string]$PitchAccentModelDirectory,
    [string]$VoicevoxCoreArchive,
    [string]$VoicevoxOnnxRuntimeArchive,
    [string]$OpenJtalkDicArchive,
    [string]$NemoVvmPath,
    [string]$SigningKeyPath,
    [string]$AuthenticodeCertificatePath,
    [string]$AuthenticodeCertificatePassword,
    [string]$AuthenticodeTimestampUrl = "http://timestamp.digicert.com",
    [string]$SignToolPath
)

$ErrorActionPreference = "Stop"

function Find-SignTool {
    param([string]$ExplicitPath)

    if ($ExplicitPath) {
        $resolved = (Resolve-Path -LiteralPath $ExplicitPath -ErrorAction Stop).Path
        if (-not (Test-Path -LiteralPath $resolved -PathType Leaf)) {
            throw "signtool.exe not found: $resolved"
        }
        return $resolved
    }

    $command = Get-Command "signtool.exe" -ErrorAction SilentlyContinue
    if ($command) {
        return $command.Source
    }

    $kitsRoot = Join-Path ${env:ProgramFiles(x86)} "Windows Kits\10\bin"
    if (Test-Path -LiteralPath $kitsRoot -PathType Container) {
        $found = Get-ChildItem -LiteralPath $kitsRoot -Filter "signtool.exe" -File -Recurse -ErrorAction SilentlyContinue |
            Where-Object { $_.DirectoryName -match '\\x64$' } |
            Sort-Object FullName -Descending |
            Select-Object -First 1 -ExpandProperty FullName
        if ($found) {
            return $found
        }
    }

    throw "signtool.exe was not found. Install the Windows SDK or pass -SignToolPath."
}

function Invoke-AuthenticodeSign {
    param(
        [Parameter(Mandatory)][string]$ToolPath,
        [Parameter(Mandatory)][string]$CertificatePath,
        [string]$CertificatePassword,
        [Parameter(Mandatory)][string]$TimestampUrl,
        [Parameter(Mandatory)][string[]]$Targets
    )

    $signArguments = @("sign", "/fd", "SHA256", "/f", $CertificatePath)
    if ($CertificatePassword) {
        $signArguments += @("/p", $CertificatePassword)
    }
    if ($TimestampUrl) {
        $signArguments += @("/tr", $TimestampUrl, "/td", "SHA256")
    }
    $signArguments += $Targets
    & $ToolPath @signArguments
    if ($LASTEXITCODE -ne 0) {
        throw "Authenticode signing failed with exit code $LASTEXITCODE."
    }
}

function Find-InnoSetupCompiler {
    param([string]$ExplicitPath)

    if ($ExplicitPath) {
        $resolved = (Resolve-Path -LiteralPath $ExplicitPath -ErrorAction Stop).Path
        if ((Get-Item -LiteralPath $resolved).PSIsContainer) {
            $resolved = Join-Path $resolved "ISCC.exe"
        }
        if (-not (Test-Path -LiteralPath $resolved -PathType Leaf)) {
            throw "Inno Setup compiler not found: $resolved"
        }
        return $resolved
    }

    $command = Get-Command "ISCC.exe" -ErrorAction SilentlyContinue
    if ($command) {
        return $command.Source
    }

    $candidates = @(
        (Join-Path ${env:ProgramFiles(x86)} "Inno Setup 7\ISCC.exe"),
        (Join-Path ${env:ProgramFiles(x86)} "Inno Setup 6\ISCC.exe"),
        (Join-Path $env:ProgramFiles "Inno Setup 7\ISCC.exe"),
        (Join-Path $env:ProgramFiles "Inno Setup 6\ISCC.exe")
    )
    foreach ($candidate in $candidates) {
        if ($candidate -and (Test-Path -LiteralPath $candidate -PathType Leaf)) {
            return $candidate
        }
    }

    $bundledCompiler = Get-ChildItem -LiteralPath (Join-Path $script:RepositoryRoot "artifacts\packaging-tools") `
        -Filter "ISCC.exe" -File -Recurse -ErrorAction SilentlyContinue |
        Select-Object -First 1 -ExpandProperty FullName
    if ($bundledCompiler) {
        return $bundledCompiler
    }

    throw "Inno Setup 6 or 7 was not found. Install Inno Setup or pass -InnoSetupCompiler with the path to ISCC.exe."
}

$script:RepositoryRoot = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
if (-not $Version) {
    $buildProperties = [xml](Get-Content -LiteralPath (Join-Path $script:RepositoryRoot 'Directory.Build.props') -Raw)
    $Version = [string]$buildProperties.Project.PropertyGroup.Version
}
$parsedVersion = $null
if ($Version -notmatch '^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)$' -or
    -not [System.Version]::TryParse($Version, [ref]$parsedVersion) -or
    $parsedVersion.Major -gt 65534 -or $parsedVersion.Minor -gt 65534 -or $parsedVersion.Build -gt 65534) {
    throw "The application version must contain three numbers between 0 and 65534, for example 1.0.3."
}
$project = Join-Path $script:RepositoryRoot "src\KotobaSenpai.App\KotobaSenpai.App.csproj"
$notices = Join-Path $script:RepositoryRoot "THIRD-PARTY-NOTICES"

if (-not $OutputDirectory) {
    $OutputDirectory = Join-Path $script:RepositoryRoot "artifacts\installer"
}
$OutputDirectory = [System.IO.Path]::GetFullPath($OutputDirectory)

if (-not (Test-Path -LiteralPath $project -PathType Leaf)) {
    throw "Application project not found: $project"
}
if (-not (Test-Path -LiteralPath $notices -PathType Leaf)) {
    throw "Third-party notices not found: $notices"
}
if (-not (Get-Command "dotnet" -ErrorAction SilentlyContinue)) {
    throw ".NET SDK was not found. Install the .NET 10 SDK and run this script again."
}

$compiler = Find-InnoSetupCompiler -ExplicitPath $InnoSetupCompiler
$ttsArguments = @{
    NativeRuntimeOnly = $true
}
if ($VoicevoxCoreArchive) { $ttsArguments.VoicevoxCoreArchive = $VoicevoxCoreArchive }
if ($VoicevoxOnnxRuntimeArchive) { $ttsArguments.VoicevoxOnnxRuntimeArchive = $VoicevoxOnnxRuntimeArchive }
$null = & (Join-Path $PSScriptRoot "Prepare-VoicevoxNemo.ps1") @ttsArguments
$installerName = "KotobaSenpai-$Version-win-x64-Setup.exe"
$tempRoot = [System.IO.Path]::GetFullPath([System.IO.Path]::GetTempPath())
$workDirectory = Join-Path $tempRoot ("KotobaSenpai-installer-" + [guid]::NewGuid().ToString("N"))
$publishDirectory = Join-Path $workDirectory "publish"
$scriptPath = Join-Path $PSScriptRoot "KotobaSenpai.iss"

New-Item -ItemType Directory -Path $OutputDirectory -Force | Out-Null
New-Item -ItemType Directory -Path $workDirectory -Force | Out-Null

try {
    Write-Host "Publishing KotobaSenpai for win-x64..."
    $publishArguments = @(
        "publish", $project,
        "--configuration", $Configuration,
        "--runtime", "win-x64",
        "--self-contained", "true",
        "-p:Version=$Version",
        "--output", $publishDirectory
    )
    & dotnet @publishArguments
    if ($LASTEXITCODE -ne 0) {
        throw ".NET publish failed with exit code $LASTEXITCODE."
    }

    $publishedTtsDir = Join-Path (Join-Path $publishDirectory "Models") "tts"
    $requiredNativeTtsFiles = @(
        "voicevox_core.dll",
        "voicevox_onnxruntime.dll",
        "VOICEVOX-ONNXRUNTIME-TERMS.txt"
    )
    $missingNativeTtsFiles = @($requiredNativeTtsFiles | Where-Object {
        -not (Test-Path -LiteralPath (Join-Path $publishedTtsDir $_) -PathType Leaf)
    })
    if ($missingNativeTtsFiles.Count -gt 0) {
        throw ("Required VOICEVOX native runtime assets are missing from the published application ({0}). Run scripts/Prepare-VoicevoxNemo.ps1 -NativeRuntimeOnly before building the installer." -f ($missingNativeTtsFiles -join ", "))
    }
    Write-Host "Bundled VOICEVOX native runtime DLLs and terms."

    $forbiddenRelativePaths = @(
        "Assets\UniDic\unidic-3.1.0.zip",
        "jmdict.db",
        "pitch-accent.db",
        "Models\meiki.text.detect.v0.1.960x544.onnx",
        "Models\meiki.text.rec.v0.960x32.onnx",
        "Models\ppocrv5_mobile_rec.onnx",
        "Models\ppocrv5_dict.txt",
        "Models\pitch-accent\pitch-accent.onnx",
        "Models\pitch-accent\vocab.json",
        "Models\pitch-accent\model_config.json",
        "Models\tts\n0.vvm",
        "Models\tts\open_jtalk_dic_utf_8-1.11",
        "Models\ndlocr-lite\deim-s-1024x1024-261124.onnx",
        "Models\ndlocr-lite\parseq-ndl-24x768-100-tiny-153epoch-261124.onnx",
        "Models\ndlocr-lite\NDLmoji.yaml"
    )
    $presentForbidden = @($forbiddenRelativePaths | Where-Object {
        Test-Path -LiteralPath (Join-Path $publishDirectory $_)
    })
    if ($presentForbidden.Count -gt 0) {
        throw ("Detached asset(s) must not be bundled in the slim installer publish output: {0}" -f ($presentForbidden -join ", "))
    }
    Write-Host "Verified detached assets are excluded from the published application."
    & (Join-Path $script:RepositoryRoot "tests\Check-AgentCli.ps1") -PublishDirectory $publishDirectory

    $resolvedSignTool = $null
    if ($AuthenticodeCertificatePath) {
        $resolvedSignTool = Find-SignTool -ExplicitPath $SignToolPath
        $appExe = Join-Path $publishDirectory "KotobaSenpai.App.exe"
        $cliExe = Join-Path $publishDirectory "KotobaSenpai.Cli.exe"
        $signTargets = @($appExe, $cliExe) | Where-Object { Test-Path -LiteralPath $_ -PathType Leaf }
        if ($signTargets.Count -gt 0) {
            Write-Host "Authenticode-signing published executables..."
            Invoke-AuthenticodeSign -ToolPath $resolvedSignTool -CertificatePath $AuthenticodeCertificatePath `
                -CertificatePassword $AuthenticodeCertificatePassword -TimestampUrl $AuthenticodeTimestampUrl -Targets $signTargets
        }
    }

    Write-Host "Compiling installer..."
    $compilerArguments = @('/Qp', "/DPublishDir=$publishDirectory", "/DNoticesFile=$notices",
        "/DAppIcon=$(Join-Path $script:RepositoryRoot 'src\KotobaSenpai.App\Assets\Branding\app-icon.ico')",
        "/DAppVersion=$Version", "/DOutputDir=$OutputDirectory", $scriptPath)
    & $compiler @compilerArguments
    if ($LASTEXITCODE -ne 0) {
        throw "Inno Setup compilation failed with exit code $LASTEXITCODE."
    }

    $installerPath = Join-Path $OutputDirectory $installerName
    if (-not (Test-Path -LiteralPath $installerPath -PathType Leaf)) {
        throw "Inno Setup completed without producing the installer: $installerPath"
    }

    if ($AuthenticodeCertificatePath) {
        Write-Host "Authenticode-signing installer..."
        Invoke-AuthenticodeSign -ToolPath $resolvedSignTool -CertificatePath $AuthenticodeCertificatePath `
            -CertificatePassword $AuthenticodeCertificatePassword -TimestampUrl $AuthenticodeTimestampUrl -Targets @($installerPath)
    }

    if ($SigningKeyPath) {
        & (Join-Path $PSScriptRoot "Sign-UpdatePackage.ps1") `
            -InstallerPath $installerPath -Version $Version -Tag "v$Version" -PrivateKeyPath $SigningKeyPath
    }
    else {
        Write-Warning "No -SigningKeyPath was supplied; no detached .sig file was generated. Clients with pinned update signing keys will reject unsigned releases."
    }

    $installer = Get-Item -LiteralPath $installerPath
    $stableInstallerPath = Join-Path $OutputDirectory 'KotobaSenpai-win-x64-Setup.exe'
    Copy-Item -LiteralPath $installerPath -Destination $stableInstallerPath -Force
    Write-Host "Installer created: $($installer.FullName)"
    Write-Host "Latest-release installer alias created: $stableInstallerPath"
    Write-Host ("Size: {0:N1} MiB" -f ($installer.Length / 1MB))
}
finally {
    $resolvedTempRoot = [System.IO.Path]::GetFullPath($tempRoot).TrimEnd([System.IO.Path]::DirectorySeparatorChar) + [System.IO.Path]::DirectorySeparatorChar
    $resolvedWorkDirectory = [System.IO.Path]::GetFullPath($workDirectory)
    if (-not $resolvedWorkDirectory.StartsWith($resolvedTempRoot, [System.StringComparison]::OrdinalIgnoreCase)) {
        throw "Refusing to remove temporary build files outside the system temporary directory: $resolvedWorkDirectory"
    }
    if (Test-Path -LiteralPath $resolvedWorkDirectory) {
        Remove-Item -LiteralPath $resolvedWorkDirectory -Recurse -Force
    }
}
