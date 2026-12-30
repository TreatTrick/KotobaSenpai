<#
.SYNOPSIS
Builds a self-contained Windows installer for KotobaSenpai.

.DESCRIPTION
Requires the .NET 10 SDK, Inno Setup 6 or 7, and the two required meikiocr ONNX models.
The pinned PP-OCRv5 fallback recognizer assets (ppocrv5_mobile_rec.onnx + ppocrv5_dict.txt) are
prepared automatically through Prepare-PpOcrV5.ps1 and bundled with the installer.
Bundles UniDic, JMdict, and the Kanjium pitch accent index. Pass -UniDicArchive,
-JmdictDatabase, -PitchAccentDatabase, -PpOcrV5Model, or -PpOcrV5Dictionary to use existing local assets.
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
$modelsDirectory = Join-Path $script:RepositoryRoot "src\KotobaSenpai.Platform.Windows\Models"
$requiredModels = @(
    "meiki.text.detect.v0.1.960x544.onnx",
    "meiki.text.rec.v0.960x32.onnx"
)
# Optional PP-OCRv5 fallback assets (Apache-2.0): only bundled when both files exist. The engine disables the fallback
# at runtime when either is missing, so the installer must never require them.
$optionalModels = @(
    "ppocrv5_mobile_rec.onnx",
    "ppocrv5_dict.txt"
)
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
$bundledArchive = & (Join-Path $PSScriptRoot "Prepare-UniDic.ps1") -ArchivePath $UniDicArchive
$null = & (Join-Path $PSScriptRoot "Prepare-Jmdict.ps1") -DatabasePath $JmdictDatabase
$null = & (Join-Path $PSScriptRoot "Prepare-PitchAccent.ps1") -DatabasePath $PitchAccentDatabase
$meikiArguments = @{}
if ($MeikiDetectModel) { $meikiArguments.DetectModelPath = $MeikiDetectModel }
if ($MeikiRecognitionModel) { $meikiArguments.RecognitionModelPath = $MeikiRecognitionModel }
$null = & (Join-Path $PSScriptRoot "Prepare-MeikiOcr.ps1") @meikiArguments
foreach ($model in $requiredModels) {
    $modelPath = Join-Path $modelsDirectory $model
    if (-not (Test-Path -LiteralPath $modelPath -PathType Leaf)) {
        throw "Required OCR model not found: $modelPath"
    }
}
$ppOcrV5Arguments = @{}
if ($PpOcrV5Model) { $ppOcrV5Arguments.ModelPath = $PpOcrV5Model }
if ($PpOcrV5Dictionary) { $ppOcrV5Arguments.DictionaryPath = $PpOcrV5Dictionary }
$null = & (Join-Path $PSScriptRoot "Prepare-PpOcrV5.ps1") @ppOcrV5Arguments
if ($PitchAccentModelDirectory) {
    $null = & (Join-Path $PSScriptRoot "Prepare-PitchAccentModel.ps1") -SourceDirectory $PitchAccentModelDirectory
}
else {
    $null = & (Join-Path $PSScriptRoot "Prepare-PitchAccentModel.ps1")
}
$ttsArguments = @{}
if ($VoicevoxCoreArchive) { $ttsArguments.VoicevoxCoreArchive = $VoicevoxCoreArchive }
if ($VoicevoxOnnxRuntimeArchive) { $ttsArguments.VoicevoxOnnxRuntimeArchive = $VoicevoxOnnxRuntimeArchive }
if ($OpenJtalkDicArchive) { $ttsArguments.OpenJtalkDicArchive = $OpenJtalkDicArchive }
if ($NemoVvmPath) { $ttsArguments.NemoVvmPath = $NemoVvmPath }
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

    foreach ($model in $requiredModels) {
        $publishedModel = Join-Path (Join-Path $publishDirectory "Models") $model
        if (-not (Test-Path -LiteralPath $publishedModel -PathType Leaf)) {
            throw "Required OCR model is missing from the published application: $publishedModel"
        }
    }
    $bundledOptionalModels = @($optionalModels | Where-Object {
        Test-Path -LiteralPath (Join-Path (Join-Path $publishDirectory "Models") $_) -PathType Leaf
    })
    if ($bundledOptionalModels.Count -eq $optionalModels.Count) {
        Write-Host "Bundled pinned PP-OCRv5 fallback assets."
    }
    elseif ($bundledOptionalModels.Count -eq 0) {
        Write-Warning "PP-OCRv5 fallback assets are missing from the published application; the fallback recognizer stays disabled at runtime. Run scripts/Prepare-PpOcrV5.ps1 and build the installer again."
    }
    else {
        Write-Warning ("PP-OCRv5 fallback assets are incomplete in the published application ({0}); the fallback recognizer stays disabled at runtime. Expected both: {1}." -f ($bundledOptionalModels -join ", "), ($optionalModels -join ", "))
    }
    $requiredPitchFiles = @("pitch-accent.onnx", "vocab.json", "model_config.json")
    $publishedPitchDir = Join-Path (Join-Path $publishDirectory "Models") "pitch-accent"
    $missingPitchFiles = @($requiredPitchFiles | Where-Object {
        -not (Test-Path -LiteralPath (Join-Path $publishedPitchDir $_) -PathType Leaf)
    })
    if ($missingPitchFiles.Count -gt 0) {
        throw ("Required neural pitch-accent fallback assets are missing from the published application ({0}). Run scripts/Prepare-PitchAccentModel.ps1 before building the installer." -f ($missingPitchFiles -join ", "))
    }
    Write-Host "Bundled pinned neural pitch-accent fallback assets."
    $publishedTtsDir = Join-Path (Join-Path $publishDirectory "Models") "tts"
    $requiredTtsFiles = @(
        "voicevox_core.dll",
        "voicevox_onnxruntime.dll",
        "n0.vvm",
        "open_jtalk_dic_utf_8-1.11\sys.dic"
    )
    $missingTtsFiles = @($requiredTtsFiles | Where-Object {
        -not (Test-Path -LiteralPath (Join-Path $publishedTtsDir $_) -PathType Leaf)
    })
    if ($missingTtsFiles.Count -gt 0) {
        throw ("Required VOICEVOX Nemo TTS assets are missing from the published application ({0}). Run scripts/Prepare-VoicevoxNemo.ps1 before building the installer." -f ($missingTtsFiles -join ", "))
    }
    Write-Host "Bundled pinned VOICEVOX Nemo TTS assets."
    $publishedArchive = Join-Path $publishDirectory ("Assets\UniDic\" + [System.IO.Path]::GetFileName($bundledArchive))
    if (-not (Test-Path -LiteralPath $publishedArchive -PathType Leaf)) {
        throw "Required offline UniDic archive is missing from the published application: $publishedArchive"
    }
    if ((Get-FileHash -LiteralPath $publishedArchive -Algorithm SHA256).Hash -ne
        (Get-FileHash -LiteralPath $bundledArchive -Algorithm SHA256).Hash) {
        throw "Published UniDic archive does not match the verified release asset."
    }
    $publishedDictionary = Join-Path $publishDirectory "jmdict.db"
    if (-not (Test-Path -LiteralPath $publishedDictionary -PathType Leaf)) {
        throw "Required offline JMdict index is missing from the published application: $publishedDictionary"
    }
    foreach ($asset in @("pitch-accent.db", "Kanjium-NOTICE.txt", "Kanjium-LICENSE.txt")) {
        $publishedAsset = Join-Path $publishDirectory $asset
        if (-not (Test-Path -LiteralPath $publishedAsset -PathType Leaf)) {
            throw "Required pitch accent asset is missing from the published application: $publishedAsset"
        }
    }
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
