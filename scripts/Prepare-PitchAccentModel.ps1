<#
.SYNOPSIS
Stages and verifies the optional UniDic 3.1.0 neural pitch-accent fallback model assets.

.DESCRIPTION
Copies pitch-accent.onnx, vocab.json, and model_config.json from -SourceDirectory (defaults to
tools/PitchAccentModelTrainer/artifacts/export, falling back to verifying already-staged assets in
src/KotobaSenpai.Platform.Windows/Models/pitch-accent), then validates schema_version == 1 and
the SHA-256 digests recorded in model_config.json (plus the pinned release hashes when using the
default paths).

Pass -Optional to warn instead of failing when no source export or staged model directory is present.
Incomplete or corrupted staged assets always fail loudly.

The staged assets stay out of git (see root .gitignore and Models/README.md).
#>
[CmdletBinding()]
param(
    [string]$SourceDirectory,
    [switch]$Optional
)

$ErrorActionPreference = "Stop"
$repositoryRoot = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot "..")).Path
$defaultSourceDir = Join-Path $repositoryRoot "tools\PitchAccentModelTrainer\artifacts\export"
$destinationDir = Join-Path $repositoryRoot "src\KotobaSenpai.Platform.Windows\Models\pitch-accent"
$requiredFiles = @("pitch-accent.onnx", "vocab.json", "model_config.json")
$pinnedOnnxSha256 = "8F2B826B87E162EBBECE36DBC1A8C95F75328BE8A695B11EAD72AEC5842ABD0C"
$pinnedVocabSha256 = "9546D73B013ACF7C68A8A18B204AFE7CB73EE52E51EEEB142027F856213B4DC7"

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

$checkPinnedDigests = $false
if ($SourceDirectory) {
    $sourceDir = (Resolve-Path -LiteralPath $SourceDirectory -ErrorAction Stop).Path
}
elseif (Test-AllAssetsPresent $defaultSourceDir) {
    $sourceDir = $defaultSourceDir
    $checkPinnedDigests = $true
}
elseif (Test-AllAssetsPresent $destinationDir) {
    $sourceDir = $destinationDir
    $checkPinnedDigests = $true
}
elseif (Test-AnyAssetPresent $destinationDir) {
    $missing = @($requiredFiles | Where-Object { -not (Test-Path -LiteralPath (Join-Path $destinationDir $_) -PathType Leaf) })
    throw "Staged pitch-accent fallback assets in '$destinationDir' are incomplete; missing: $($missing -join ', ')."
}
elseif ($Optional) {
    Write-Warning "Optional neural pitch-accent fallback assets are absent (checked '$defaultSourceDir' and '$destinationDir'); Layer 5 fallback stays disabled."
    return
}
else {
    throw "Required pitch-accent fallback asset directory not found: '$defaultSourceDir'."
}

foreach ($fileName in $requiredFiles) {
    $sourcePath = Join-Path $sourceDir $fileName
    if (-not (Test-Path -LiteralPath $sourcePath -PathType Leaf)) {
        throw "Required pitch-accent fallback asset not found: $sourcePath"
    }
}

$configPath = Join-Path $sourceDir "model_config.json"
$config = Get-Content -LiteralPath $configPath -Raw | ConvertFrom-Json
if ([int]$config.schema_version -ne 1) {
    throw "Unsupported pitch-accent model schema_version '$($config.schema_version)'; expected 1."
}
if ($config.model_file -ne "pitch-accent.onnx" -or $config.vocab_file -ne "vocab.json") {
    throw "Unexpected file names in model_config.json (model_file=$($config.model_file), vocab_file=$($config.vocab_file))."
}

if ($checkPinnedDigests) {
    if (-not [string]::Equals($config.onnx_sha256, $pinnedOnnxSha256, [System.StringComparison]::OrdinalIgnoreCase)) {
        throw "Pitch-accent model_config.json onnx_sha256 mismatch (got $($config.onnx_sha256), expected pinned $pinnedOnnxSha256)."
    }
    if (-not [string]::Equals($config.vocab_sha256, $pinnedVocabSha256, [System.StringComparison]::OrdinalIgnoreCase)) {
        throw "Pitch-accent model_config.json vocab_sha256 mismatch (got $($config.vocab_sha256), expected pinned $pinnedVocabSha256)."
    }
}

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

Write-Host "Verified staged pitch-accent neural fallback assets:"
Write-Host "  $destinationDir\pitch-accent.onnx"
Write-Host "  $destinationDir\vocab.json"
Write-Host "  $destinationDir\model_config.json"
Write-Output $destinationDir
