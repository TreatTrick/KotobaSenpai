<#
.SYNOPSIS
Stages and verifies the optional UniDic 3.1.0 neural pitch-accent fallback model assets.

.DESCRIPTION
Copies pitch-accent.onnx, vocab.json, and model_config.json from -SourceDirectory (defaults to
tools/PitchAccentModelTrainer/artifacts/export) into src/KotobaSenpai.Platform.Windows/Models/pitch-accent,
then validates schema_version == 1 and both SHA-256 digests recorded in model_config.json.

The staged assets stay out of git (see root .gitignore and Models/README.md).
#>
[CmdletBinding()]
param(
    [string]$SourceDirectory
)

$ErrorActionPreference = "Stop"
$repositoryRoot = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot "..")).Path
if (-not $SourceDirectory) {
    $SourceDirectory = Join-Path $repositoryRoot "tools\PitchAccentModelTrainer\artifacts\export"
}
$sourceDir = (Resolve-Path -LiteralPath $SourceDirectory -ErrorAction Stop).Path
$destinationDir = Join-Path $repositoryRoot "src\KotobaSenpai.Platform.Windows\Models\pitch-accent"

$requiredFiles = @("pitch-accent.onnx", "vocab.json", "model_config.json")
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

function Assert-Sha256 {
    param([string]$Path, [string]$Expected, [string]$Name)
    $actual = (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash
    if (-not [string]::Equals($actual, $Expected, [System.StringComparison]::OrdinalIgnoreCase)) {
        throw "$Name SHA-256 mismatch at '$Path' (got $actual, expected $Expected)."
    }
}

Assert-Sha256 (Join-Path $sourceDir "pitch-accent.onnx") $config.onnx_sha256 "Pitch-accent ONNX model"
Assert-Sha256 (Join-Path $sourceDir "vocab.json") $config.vocab_sha256 "Pitch-accent vocab"

New-Item -ItemType Directory -Path $destinationDir -Force | Out-Null
foreach ($fileName in $requiredFiles) {
    $sourcePath = Join-Path $sourceDir $fileName
    $destinationPath = Join-Path $destinationDir $fileName
    if ($sourcePath -ne $destinationPath) {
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
