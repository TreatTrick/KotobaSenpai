<#
.SYNOPSIS
Prepares the pinned VOICEVOX Nemo offline TTS assets under src/KotobaSenpai.Platform.Windows/Models/tts/.

.DESCRIPTION
Reuses verified local assets, imports existing copies via parameters, or downloads the pinned releases
from GitHub and verifies their SHA-256 digests:
  - voicevox_core 0.17.2 (MIT)
  - voicevox_onnxruntime 1.23.2 (VOICEVOX ONNX Runtime Terms)
  - open_jtalk_dic_utf_8-1.11 (Modified BSD)
  - VOICEVOX Nemo n0.vvm 0.18.0 (credit: "VOICEVOX Nemo:<voice name>")

Binaries stay out of git (see root .gitignore, Models/tts/README.md, and THIRD-PARTY-NOTICES).
#>
[CmdletBinding()]
param(
    [string]$VoicevoxCoreArchive,
    [string]$VoicevoxOnnxRuntimeArchive,
    [string]$OpenJtalkDicArchive,
    [string]$NemoVvmPath,
    [switch]$NativeRuntimeOnly
)

$ErrorActionPreference = "Stop"
$repositoryRoot = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot "..")).Path
$assetDirectory = Join-Path $repositoryRoot "src\KotobaSenpai.Platform.Windows\Models\tts"

$coreUrl = "https://github.com/VOICEVOX/voicevox_core/releases/download/0.17.2/voicevox_core-windows-x64-0.17.2.zip"
$coreSha256 = "FE33B890777470B367584E80A6D65D227FA94ADCD7FCCFD8AFDC2966AD24BC14"

$ortUrl = "https://github.com/VOICEVOX/onnxruntime-builder/releases/download/voicevox_onnxruntime-1.23.2/voicevox_onnxruntime-win-x64-1.23.2.tgz"
$ortSha256 = "1BF9635D1C0FFD4E7345E0F628CECBABDE65782C73C5051D52A52E7EDF7CE11C"

$dicUrl = "https://github.com/r9y9/open_jtalk/releases/download/v1.11.1/open_jtalk_dic_utf_8-1.11.tar.gz"
$dicSha256 = "FE6BA0E43542CEF98339ABDFFD903E062008EA170B04E7E2A35DA805902F382A"

$vvmUrl = "https://github.com/VOICEVOX/voicevox_vvm/releases/download/0.18.0/n0.vvm"
$vvmSha256 = "F9793559A0ECAD1622C15E68674860D7D00CE2736CF02B3F46B083E989C74EC7"

$coreDllDestination = Join-Path $assetDirectory "voicevox_core.dll"
$ortDllDestination = Join-Path $assetDirectory "voicevox_onnxruntime.dll"
$ortTermsDestination = Join-Path $assetDirectory "VOICEVOX-ONNXRUNTIME-TERMS.txt"
$dicDirDestination = Join-Path $assetDirectory "open_jtalk_dic_utf_8-1.11"
$dicSentinelDestination = Join-Path $dicDirDestination "sys.dic"
$vvmDestination = Join-Path $assetDirectory "n0.vvm"

function Assert-Sha256 {
    param([string]$Path, [string]$Expected, [string]$Name)
    $actual = (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash
    if ($actual -ne $Expected) {
        throw "$Name SHA-256 mismatch at '$Path' (got $actual, expected $Expected)."
    }
}

function Test-NativeRuntimeComplete {
    return (Test-Path -LiteralPath $coreDllDestination -PathType Leaf) -and
        (Test-Path -LiteralPath $ortDllDestination -PathType Leaf) -and
        (Test-Path -LiteralPath $ortTermsDestination -PathType Leaf)
}

function Test-AssetsComplete {
    return (Test-NativeRuntimeComplete) -and
        (Test-Path -LiteralPath $vvmDestination -PathType Leaf) -and
        (Test-Path -LiteralPath $dicSentinelDestination -PathType Leaf)
}

function Get-OrDownload {
    param([string]$LocalPath, [string]$Url, [string]$TempPath, [string]$ExpectedSha256, [string]$Label)
    if ($LocalPath) {
        $resolved = (Resolve-Path -LiteralPath $LocalPath -ErrorAction Stop).Path
        Assert-Sha256 $resolved $ExpectedSha256 $Label
        return $resolved
    }

    $ProgressPreference = "SilentlyContinue"
    Write-Host "Downloading $Label..."
    Invoke-WebRequest -Uri $Url -OutFile $TempPath -UseBasicParsing -TimeoutSec 1800
    Assert-Sha256 $TempPath $ExpectedSha256 $Label
    return $TempPath
}

New-Item -ItemType Directory -Path $assetDirectory -Force | Out-Null

$explicitAny = [bool]($VoicevoxCoreArchive -or $VoicevoxOnnxRuntimeArchive -or $OpenJtalkDicArchive -or $NemoVvmPath)
if ($NativeRuntimeOnly) {
    $explicitNativeAny = [bool]($VoicevoxCoreArchive -or $VoicevoxOnnxRuntimeArchive)
    if (-not $explicitNativeAny -and (Test-NativeRuntimeComplete)) {
        Write-Host "Verified existing VOICEVOX Nemo native runtime assets at: $assetDirectory"
        Write-Output $assetDirectory
        return
    }
}
elseif (-not $explicitAny -and (Test-AssetsComplete)) {
    Assert-Sha256 $vvmDestination $vvmSha256 "VOICEVOX Nemo n0.vvm"
    Write-Host "Verified existing VOICEVOX Nemo TTS assets at: $assetDirectory"
    Write-Output $assetDirectory
    return
}

$token = [guid]::NewGuid().ToString("N")
$tempRoot = Join-Path ([System.IO.Path]::GetTempPath()) "kotoba-tts-$token"
New-Item -ItemType Directory -Path $tempRoot -Force | Out-Null

try {
    $coreZip = Get-OrDownload $VoicevoxCoreArchive $coreUrl (Join-Path $tempRoot "voicevox_core.zip") $coreSha256 "voicevox_core 0.17.2"
    $ortTgz = Get-OrDownload $VoicevoxOnnxRuntimeArchive $ortUrl (Join-Path $tempRoot "voicevox_onnxruntime.tgz") $ortSha256 "voicevox_onnxruntime 1.23.2"

    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $coreExtract = Join-Path $tempRoot "core"
    [System.IO.Compression.ZipFile]::ExtractToDirectory($coreZip, $coreExtract)
    $coreDll = Get-ChildItem -LiteralPath $coreExtract -Filter "voicevox_core.dll" -File -Recurse | Select-Object -First 1
    if (-not $coreDll) { throw "voicevox_core.dll not found in '$coreZip'." }
    Copy-Item -LiteralPath $coreDll.FullName -Destination $coreDllDestination -Force

    $ortExtract = Join-Path $tempRoot "ort"
    New-Item -ItemType Directory -Path $ortExtract -Force | Out-Null
    & tar -xzf $ortTgz -C $ortExtract
    if ($LASTEXITCODE -ne 0) { throw "Failed to extract '$ortTgz'." }
    $ortDll = Get-ChildItem -LiteralPath $ortExtract -Filter "voicevox_onnxruntime.dll" -File -Recurse | Select-Object -First 1
    if (-not $ortDll) { throw "voicevox_onnxruntime.dll not found in '$ortTgz'." }
    Copy-Item -LiteralPath $ortDll.FullName -Destination $ortDllDestination -Force
    $ortTerms = Get-ChildItem -LiteralPath $ortExtract -Filter "TERMS.txt" -File -Recurse | Select-Object -First 1
    if ($ortTerms) {
        Copy-Item -LiteralPath $ortTerms.FullName -Destination $ortTermsDestination -Force
    }

    if ($NativeRuntimeOnly) {
        if (-not (Test-NativeRuntimeComplete)) {
            throw "VOICEVOX Nemo native runtime staging is incomplete under '$assetDirectory'."
        }
        Write-Host "Prepared pinned VOICEVOX Nemo native runtime assets:"
        Write-Host "  $coreDllDestination"
        Write-Host "  $ortDllDestination"
        Write-Host "  $ortTermsDestination"
        Write-Output $assetDirectory
        return
    }

    $dicTgz = Get-OrDownload $OpenJtalkDicArchive $dicUrl (Join-Path $tempRoot "open_jtalk_dic.tar.gz") $dicSha256 "open_jtalk_dic_utf_8-1.11"
    $vvmFile = Get-OrDownload $NemoVvmPath $vvmUrl (Join-Path $tempRoot "n0.vvm") $vvmSha256 "VOICEVOX Nemo n0.vvm 0.18.0"

    $dicExtract = Join-Path $tempRoot "dic"
    New-Item -ItemType Directory -Path $dicExtract -Force | Out-Null
    & tar -xzf $dicTgz -C $dicExtract
    if ($LASTEXITCODE -ne 0) { throw "Failed to extract '$dicTgz'." }
    $dicSentinel = Get-ChildItem -LiteralPath $dicExtract -Filter "sys.dic" -File -Recurse | Select-Object -First 1
    if (-not $dicSentinel) { throw "sys.dic not found in '$dicTgz'." }
    if (Test-Path -LiteralPath $dicDirDestination) {
        Remove-Item -LiteralPath $dicDirDestination -Recurse -Force
    }
    Copy-Item -LiteralPath $dicSentinel.DirectoryName -Destination $dicDirDestination -Recurse -Force

    Copy-Item -LiteralPath $vvmFile -Destination $vvmDestination -Force
    Assert-Sha256 $vvmDestination $vvmSha256 "VOICEVOX Nemo n0.vvm"

    if (-not (Test-AssetsComplete)) {
        throw "VOICEVOX Nemo TTS asset staging is incomplete under '$assetDirectory'."
    }

    Write-Host "Prepared pinned VOICEVOX Nemo TTS assets:"
    Write-Host "  $coreDllDestination"
    Write-Host "  $ortDllDestination"
    Write-Host "  $dicDirDestination"
    Write-Host "  $vvmDestination"
    Write-Output $assetDirectory
}
finally {
    if (Test-Path -LiteralPath $tempRoot) {
        Remove-Item -LiteralPath $tempRoot -Recurse -Force
    }
}
