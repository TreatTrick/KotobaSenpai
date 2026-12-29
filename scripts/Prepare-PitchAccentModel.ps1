<#
.SYNOPSIS
Stages and verifies the optional UniDic 3.1.0 neural pitch-accent fallback model assets.

.DESCRIPTION
Copies pitch-accent.onnx, vocab.json, and model_config.json from -SourceDirectory (defaults to
tools/PitchAccentModelTrainer/artifacts/export, falling back to already-staged assets in
src/KotobaSenpai.Platform.Windows/Models/pitch-accent, or downloading the pinned release assets
from Hugging Face at an immutable commit revision), then validates schema_version == 1 and
all SHA-256 digests against the pinned release hashes unless -AllowUnpinned is specified.

Pass -Optional to warn instead of failing when no source export, staged directory, or download is available.
Incomplete or corrupted staged assets always fail loudly.
Pass -AllowUnpinned to stage a local experimental export whose digests differ from the pinned release hashes.
Pass -ForceDownload to download and verify the pinned release assets even if local assets already exist.

The staged assets stay out of git (see root .gitignore and Models/README.md).
#>
[CmdletBinding()]
param(
    [string]$SourceDirectory,
    [string]$DestinationDirectory,
    [switch]$Optional,
    [switch]$AllowUnpinned,
    [switch]$ForceDownload
)

$ErrorActionPreference = "Stop"
$huggingFaceRepo = "I-AM-RICH/kotobasenpai-pitch-accent-v1"
$huggingFaceRevision = "a05485ab58cfec261715b2e5d34a235219a72c2d"
$baseUrl = "https://huggingface.co/$huggingFaceRepo/resolve/$huggingFaceRevision"
$expectedOnnxSha256 = "D97B9C9E8EFFBE60BDC2710563B822001BEE3C2D63FA70A4464F13B9F45146E0"
$expectedVocabSha256 = "A58722381B2892F64ABF1F13D787C8BD549CB2C1FF3DD5C249D603949A8E8A0A"
$expectedConfigSha256 = "40ECE6591B69FE0FBCC4707E5C6335693E40BCB79AB81909C16EF7FCF32E5A01"
$expectedHashes = @{
    "pitch-accent.onnx" = $expectedOnnxSha256
    "vocab.json" = $expectedVocabSha256
    "model_config.json" = $expectedConfigSha256
}
$repositoryRoot = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot "..")).Path
$defaultSourceDir = Join-Path $repositoryRoot "tools\PitchAccentModelTrainer\artifacts\export"
$destinationDir = if ($DestinationDirectory) {
    [System.IO.Path]::GetFullPath($DestinationDirectory)
}
else {
    Join-Path $repositoryRoot "src\KotobaSenpai.Platform.Windows\Models\pitch-accent"
}
$requiredFiles = @("pitch-accent.onnx", "vocab.json", "model_config.json")

function Assert-Sha256 {
    param([string]$Path, [string]$Expected, [string]$Name)
    $actual = (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash
    if (-not [string]::Equals($actual, $Expected, [System.StringComparison]::OrdinalIgnoreCase)) {
        throw "$Name SHA-256 mismatch at '$Path' (got $actual, expected $Expected)."
    }
}

function Test-AllAssetsPresent {
    param([string]$Directory)
    if (-not (Test-Path -LiteralPath $Directory -PathType Container)) {
        return $false
    }
    foreach ($fileName in $requiredFiles) {
        if (-not (Test-Path -LiteralPath (Join-Path $Directory $fileName) -PathType Leaf)) {
            return $false
        }
    }
    return $true
}

function Test-AnyAssetPresent {
    param([string]$Directory)
    if (-not (Test-Path -LiteralPath $Directory -PathType Container)) {
        return $false
    }
    foreach ($fileName in $requiredFiles) {
        if (Test-Path -LiteralPath (Join-Path $Directory $fileName) -PathType Leaf) {
            return $true
        }
    }
    return $false
}

function Assert-ModelConfig {
    param(
        [string]$ConfigPath,
        [switch]$SkipPinnedDigestCheck
    )
    $config = Get-Content -LiteralPath $ConfigPath -Raw | ConvertFrom-Json
    if ([int]$config.schema_version -ne 1) {
        throw "Unsupported pitch-accent model schema_version '$($config.schema_version)'; expected 1."
    }
    if ($config.model_file -ne "pitch-accent.onnx" -or $config.vocab_file -ne "vocab.json") {
        throw "Unexpected file names in model_config.json (model_file=$($config.model_file), vocab_file=$($config.vocab_file))."
    }
    if (-not $SkipPinnedDigestCheck) {
        Assert-Sha256 $ConfigPath $expectedConfigSha256 "Pitch-accent model_config.json"
        if (-not [string]::Equals([string]$config.onnx_sha256, $expectedOnnxSha256, [System.StringComparison]::OrdinalIgnoreCase)) {
            throw "model_config.json onnx_sha256 '$($config.onnx_sha256)' does not match pinned digest '$expectedOnnxSha256'. Pass -AllowUnpinned to stage an experimental export."
        }
        if (-not [string]::Equals([string]$config.vocab_sha256, $expectedVocabSha256, [System.StringComparison]::OrdinalIgnoreCase)) {
            throw "model_config.json vocab_sha256 '$($config.vocab_sha256)' does not match pinned digest '$expectedVocabSha256'. Pass -AllowUnpinned to stage an experimental export."
        }
    }
    return $config
}

$sourceDir = $null
$shouldDownload = $false

if ($ForceDownload) {
    if ($AllowUnpinned) {
        throw "-AllowUnpinned cannot be combined with -ForceDownload; remote downloads are always verified against pinned digests."
    }
    $shouldDownload = $true
}
elseif ($SourceDirectory) {
    $sourceDir = (Resolve-Path -LiteralPath $SourceDirectory -ErrorAction Stop).Path
}
elseif (Test-AllAssetsPresent $defaultSourceDir) {
    $sourceDir = $defaultSourceDir
}
elseif (Test-AllAssetsPresent $destinationDir) {
    $sourceDir = $destinationDir
}
elseif (Test-AnyAssetPresent $destinationDir) {
    $missing = @($requiredFiles | Where-Object { -not (Test-Path -LiteralPath (Join-Path $destinationDir $_) -PathType Leaf) })
    throw "Staged pitch-accent fallback assets in '$destinationDir' are incomplete; missing: $($missing -join ', ')."
}
elseif ($AllowUnpinned) {
    throw "Required local pitch-accent fallback asset directory not found for -AllowUnpinned: '$defaultSourceDir'."
}
else {
    $shouldDownload = $true
}

if ($shouldDownload) {
    New-Item -ItemType Directory -Path $destinationDir -Force | Out-Null
    $token = [guid]::NewGuid().ToString("N")
    $temporaryPaths = @{}
    foreach ($fileName in $requiredFiles) {
        $temporaryPaths[$fileName] = Join-Path $destinationDir ($fileName + "." + $token + ".partial")
    }
    try {
        $ProgressPreference = "SilentlyContinue"
        Write-Host "Downloading pinned pitch-accent model assets from Hugging Face '$huggingFaceRepo@$huggingFaceRevision'..."
        foreach ($fileName in $requiredFiles) {
            $url = "$baseUrl/$fileName"
            $tempPath = $temporaryPaths[$fileName]
            Invoke-WebRequest -Uri $url -OutFile $tempPath -UseBasicParsing -TimeoutSec 600
            Assert-Sha256 $tempPath $expectedHashes[$fileName] "Downloaded $fileName"
        }

        $null = Assert-ModelConfig $temporaryPaths["model_config.json"]
        Assert-Sha256 $temporaryPaths["pitch-accent.onnx"] $expectedOnnxSha256 "Downloaded pitch-accent ONNX model"
        Assert-Sha256 $temporaryPaths["vocab.json"] $expectedVocabSha256 "Downloaded pitch-accent vocab"

        foreach ($fileName in $requiredFiles) {
            Move-Item -LiteralPath $temporaryPaths[$fileName] -Destination (Join-Path $destinationDir $fileName) -Force
        }
    }
    catch {
        if ($Optional) {
            Write-Warning "Failed to download optional neural pitch-accent fallback assets from '$baseUrl' ($($_.Exception.Message)); Layer 5 fallback stays disabled."
            return
        }
        throw
    }
    finally {
        foreach ($tempPath in $temporaryPaths.Values) {
            if (Test-Path -LiteralPath $tempPath -PathType Leaf) {
                Remove-Item -LiteralPath $tempPath -Force
            }
        }
    }

    Assert-Sha256 (Join-Path $destinationDir "pitch-accent.onnx") $expectedOnnxSha256 "Staged pitch-accent ONNX model"
    Assert-Sha256 (Join-Path $destinationDir "vocab.json") $expectedVocabSha256 "Staged pitch-accent vocab"
    Assert-Sha256 (Join-Path $destinationDir "model_config.json") $expectedConfigSha256 "Staged pitch-accent model_config.json"
}
else {
    foreach ($fileName in $requiredFiles) {
        $sourcePath = Join-Path $sourceDir $fileName
        if (-not (Test-Path -LiteralPath $sourcePath -PathType Leaf)) {
            throw "Required pitch-accent fallback asset not found: $sourcePath"
        }
    }

    $config = Assert-ModelConfig (Join-Path $sourceDir "model_config.json") -SkipPinnedDigestCheck:$AllowUnpinned
    Assert-Sha256 (Join-Path $sourceDir "pitch-accent.onnx") $config.onnx_sha256 "Pitch-accent ONNX model"
    Assert-Sha256 (Join-Path $sourceDir "vocab.json") $config.vocab_sha256 "Pitch-accent vocab"

    New-Item -ItemType Directory -Path $destinationDir -Force | Out-Null
    foreach ($fileName in $requiredFiles) {
        $sourcePath = Join-Path $sourceDir $fileName
        $destinationPath = Join-Path $destinationDir $fileName
        if ([System.IO.Path]::GetFullPath($sourcePath) -ne [System.IO.Path]::GetFullPath($destinationPath)) {
            Copy-Item -LiteralPath $sourcePath -Destination $destinationPath -Force
        }
    }

    Assert-Sha256 (Join-Path $destinationDir "pitch-accent.onnx") $config.onnx_sha256 "Staged pitch-accent ONNX model"
    Assert-Sha256 (Join-Path $destinationDir "vocab.json") $config.vocab_sha256 "Staged pitch-accent vocab"
    if (-not $AllowUnpinned) {
        Assert-Sha256 (Join-Path $destinationDir "model_config.json") $expectedConfigSha256 "Staged pitch-accent model_config.json"
    }
}

Write-Host "Verified staged pitch-accent neural fallback assets:"
Write-Host "  $destinationDir\pitch-accent.onnx"
Write-Host "  $destinationDir\vocab.json"
Write-Host "  $destinationDir\model_config.json"
Write-Output $destinationDir
