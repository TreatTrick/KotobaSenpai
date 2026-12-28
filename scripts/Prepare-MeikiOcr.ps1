<#
.SYNOPSIS
Prepares the pinned meikiocr ONNX detection and horizontal recognition models.

.DESCRIPTION
Reuses verified local models, imports existing copies with -DetectModelPath and
-RecognitionModelPath, or downloads the pinned LGPL-3.0 models from Hugging Face
at immutable revisions and verifies their SHA-256 digests.

The assets stay out of git (see root .gitignore, Models/README.md, and THIRD-PARTY-NOTICES).
#>
[CmdletBinding()]
param(
    [string]$DetectModelPath,
    [string]$RecognitionModelPath
)

$ErrorActionPreference = "Stop"
$repositoryRoot = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot "..")).Path
$assetDirectory = Join-Path $repositoryRoot "src\KotobaSenpai.Platform.Windows\Models"
$sessionSource = Join-Path $repositoryRoot "src\KotobaSenpai.Platform.Windows\Ocr\MeikiOcr\MeikiOcrInferenceSession.cs"

# Pinned assets: rtr46/meiki.text.detect.v0 and rtr46/meiki.txt.recognition.v0 at immutable revisions (LGPL-3.0).
$detectRevision = "a9cffa4f60cbf72ddb87edf19c6f98a01cd042e6"
$detectFileName = "meiki.text.detect.v0.1.960x544.onnx"
$detectUrl = "https://huggingface.co/rtr46/meiki.text.detect.v0/resolve/$detectRevision/$detectFileName"
$expectedDetectSha256 = "40B6A016667745CAE7D3055929AE3B8B1E7716AAC795F5904CD3C2C7C3B8404B"

$recognitionRevision = "a28cf5874dc2438ebb1c86336be26bcec51e3375"
$recognitionFileName = "meiki.text.rec.v0.960x32.onnx"
$recognitionUrl = "https://huggingface.co/rtr46/meiki.txt.recognition.v0/resolve/$recognitionRevision/$recognitionFileName"
$expectedRecognitionSha256 = "3E96BC772FBEE9717E536A6353032BB944C3382DD2F6960EF4890DECDA43B000"

$detectDestination = Join-Path $assetDirectory $detectFileName
$recognitionDestination = Join-Path $assetDirectory $recognitionFileName

function Assert-Sha256 {
    param([string]$Path, [string]$Expected, [string]$Name)
    $actual = (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash
    if ($actual -ne $Expected) {
        throw "$Name SHA-256 mismatch at '$Path' (got $actual, expected $Expected). Use the original pinned asset."
    }
}

# The inference session resolves these exact file names; a rename there must not silently break packaging.
$source = Get-Content -LiteralPath $sessionSource -Raw
foreach ($fileName in @($detectFileName, $recognitionFileName)) {
    if (-not $source.Contains("`"$fileName`"")) {
        throw "MeikiOcrInferenceSession no longer refers to '$fileName'; update Prepare-MeikiOcr.ps1 to match."
    }
}

New-Item -ItemType Directory -Path $assetDirectory -Force | Out-Null

if ($DetectModelPath -or $RecognitionModelPath) {
    if (-not $DetectModelPath -or -not $RecognitionModelPath) {
        throw "Pass both -DetectModelPath and -RecognitionModelPath, or neither."
    }

    $localDetect = (Resolve-Path -LiteralPath $DetectModelPath).Path
    $localRecognition = (Resolve-Path -LiteralPath $RecognitionModelPath).Path
    Assert-Sha256 $localDetect $expectedDetectSha256 "meikiocr detection model"
    Assert-Sha256 $localRecognition $expectedRecognitionSha256 "meikiocr recognition model"
    if ($localDetect -ne $detectDestination) {
        Copy-Item -LiteralPath $localDetect -Destination $detectDestination -Force
    }
    if ($localRecognition -ne $recognitionDestination) {
        Copy-Item -LiteralPath $localRecognition -Destination $recognitionDestination -Force
    }
}
elseif (-not (Test-Path -LiteralPath $detectDestination -PathType Leaf) -or
    -not (Test-Path -LiteralPath $recognitionDestination -PathType Leaf)) {
    $token = [guid]::NewGuid().ToString("N")
    $temporaryDetect = Join-Path $assetDirectory ($detectFileName + "." + $token + ".partial")
    $temporaryRecognition = Join-Path $assetDirectory ($recognitionFileName + "." + $token + ".partial")
    try {
        $ProgressPreference = "SilentlyContinue"
        Write-Host "Downloading pinned meikiocr ONNX models..."
        Invoke-WebRequest -Uri $detectUrl -OutFile $temporaryDetect -UseBasicParsing -TimeoutSec 1800
        Assert-Sha256 $temporaryDetect $expectedDetectSha256 "meikiocr detection model"

        Invoke-WebRequest -Uri $recognitionUrl -OutFile $temporaryRecognition -UseBasicParsing -TimeoutSec 1800
        Assert-Sha256 $temporaryRecognition $expectedRecognitionSha256 "meikiocr recognition model"

        Move-Item -LiteralPath $temporaryDetect -Destination $detectDestination -Force
        Move-Item -LiteralPath $temporaryRecognition -Destination $recognitionDestination -Force
    }
    finally {
        foreach ($temporary in @($temporaryDetect, $temporaryRecognition)) {
            if (Test-Path -LiteralPath $temporary -PathType Leaf) {
                Remove-Item -LiteralPath $temporary -Force
            }
        }
    }
}

Assert-Sha256 $detectDestination $expectedDetectSha256 "meikiocr detection model"
Assert-Sha256 $recognitionDestination $expectedRecognitionSha256 "meikiocr recognition model"
Write-Host "Verified pinned meikiocr models:"
Write-Host "  $detectDestination"
Write-Host "  $recognitionDestination"
Write-Output $detectDestination
