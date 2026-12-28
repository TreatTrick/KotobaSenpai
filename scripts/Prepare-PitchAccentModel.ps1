<#
.SYNOPSIS
Stages and verifies the optional UniDic 3.1.0 neural pitch-accent fallback model assets.

.DESCRIPTION
Copies pitch-accent.onnx, vocab.json, and model_config.json from -SourceDirectory (defaults to
tools/PitchAccentModelTrainer/artifacts/export, falling back to verifying already-staged assets in
src/KotobaSenpai.Platform.Windows/Models/pitch-accent), then validates schema_version == 1 and
both SHA-256 digests recorded in model_config.json against the pinned release hashes unless
-AllowUnpinned is specified.

Pass -Optional to warn instead of failing when no source export or staged model directory is present.
Incomplete or corrupted staged assets always fail loudly.
Pass -AllowUnpinned to stage an experimental export whose digests differ from the pinned release hashes.

The staged assets stay out of git (see root .gitignore and Models/README.md).
#>
[CmdletBinding()]
param(
    [string]$SourceDirectory,
    [switch]$Optional,
    [switch]$AllowUnpinned
)

$ErrorActionPreference = "Stop"
$expectedOnnxSha256 = "D97B9C9E8EFFBE60BDC2710563B822001BEE3C2D63FA70A4464F13B9F45146E0"
$expectedVocabSha256 = "A58722381B2892F64ABF1F13D787C8BD549CB2C1FF3DD5C249D603949A8E8A0A"
$repositoryRoot = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot "..")).Path
$defaultSourceDir = Join-Path $repositoryRoot "tools\PitchAccentModelTrainer\artifacts\export"
$destinationDir = Join-Path $repositoryRoot "src\KotobaSenpai.Platform.Windows\Models\pitch-accent"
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

if ($SourceDirectory) {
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

if (-not $AllowUnpinned) {
    if (-not [string]::Equals([string]$config.onnx_sha256, $expectedOnnxSha256, [System.StringComparison]::OrdinalIgnoreCase)) {
        throw "model_config.json onnx_sha256 '$($config.onnx_sha256)' does not match pinned digest '$expectedOnnxSha256'. Pass -AllowUnpinned to stage an experimental export."
    }
    if (-not [string]::Equals([string]$config.vocab_sha256, $expectedVocabSha256, [System.StringComparison]::OrdinalIgnoreCase)) {
        throw "model_config.json vocab_sha256 '$($config.vocab_sha256)' does not match pinned digest '$expectedVocabSha256'. Pass -AllowUnpinned to stage an experimental export."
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
