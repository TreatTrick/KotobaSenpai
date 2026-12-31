<#
.SYNOPSIS
Prepares the pinned NDLOCR-Lite v2 vertical Japanese OCR ONNX models and charset.

.DESCRIPTION
Reuses verified local assets, imports existing copies with -DetectModelPath,
-RecognitionModelPath, and -CharsetPath, or downloads the pinned v2 assets from
NDL Lab and GitHub (commit 339d8e458774f8f63b833135df16ccae500eb04a) and verifies
their SHA-256 digests.

The downloaded files stay out of git (see root .gitignore,
Models/ndlocr-lite/README.md, and THIRD-PARTY-NOTICES).
#>
[CmdletBinding()]
param(
    [string]$DetectModelPath,
    [string]$RecognitionModelPath,
    [string]$CharsetPath
)

$ErrorActionPreference = "Stop"
$repositoryRoot = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot "..")).Path
$assetDirectory = Join-Path $repositoryRoot "src\KotobaSenpai.Platform.Windows\Models\ndlocr-lite"
$assetsSource = Join-Path $repositoryRoot "src\KotobaSenpai.Platform.Windows\Ocr\NdlocrLite\NdlocrLiteModelAssets.cs"

$upstreamCommit = "339d8e458774f8f63b833135df16ccae500eb04a"
$baseModelUrl = "https://lab.ndl.go.jp/dataset/ndlocr-lite/onnx/v2/"

$detectFileName = "deim-s-1024x1024-261124.onnx"
$detectUrl = $baseModelUrl + $detectFileName
$expectedDetectSha256 = "F9A41C8453DD687F370BEE199FD6D47ECF583CC14F1D839A0B416DB39B356E8C"

$recognitionFileName = "parseq-ndl-24x768-100-tiny-153epoch-261124.onnx"
$recognitionUrl = $baseModelUrl + $recognitionFileName
$expectedRecognitionSha256 = "06462B0DBD5B0B8508545C8C3D485CF20DBF4FFA652FE145E69C9E7457080602"

$charsetFileName = "NDLmoji.yaml"
$charsetUrl = "https://raw.githubusercontent.com/ndl-lab/ndlocr-lite/$upstreamCommit/src/config/$charsetFileName"
$expectedCharsetSha256 = "F6AD5A2DE444B495155866AF811CF1A98309DCAE3225DB802767EA531A2DC529"

$items = @(
    @{ Name = "NDLOCR-Lite detection model"; FileName = $detectFileName; Url = $detectUrl; Sha256 = $expectedDetectSha256; LocalPath = $DetectModelPath },
    @{ Name = "NDLOCR-Lite PARSeq recognition model"; FileName = $recognitionFileName; Url = $recognitionUrl; Sha256 = $expectedRecognitionSha256; LocalPath = $RecognitionModelPath },
    @{ Name = "NDLOCR-Lite charset"; FileName = $charsetFileName; Url = $charsetUrl; Sha256 = $expectedCharsetSha256; LocalPath = $CharsetPath }
)

function Assert-Sha256 {
    param([string]$Path, [string]$Expected, [string]$Name)
    $actual = (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash
    if ($actual -ne $Expected) {
        throw "$Name SHA-256 mismatch at '$Path' (got $actual, expected $Expected). Use the original pinned asset."
    }
}

$source = Get-Content -LiteralPath $assetsSource -Raw
foreach ($item in $items) {
    if (-not $source.Contains("`"$($item.FileName)`"")) {
        throw "NdlocrLiteModelAssets no longer refers to '$($item.FileName)'; update Prepare-NdlocrLite.ps1 to match."
    }
    if (-not $source.Contains("`"$($item.Sha256)`"")) {
        throw "NdlocrLiteModelAssets no longer refers to SHA-256 '$($item.Sha256)' for '$($item.FileName)'."
    }
}

New-Item -ItemType Directory -Path $assetDirectory -Force | Out-Null

$suppliedCount = (@($DetectModelPath, $RecognitionModelPath, $CharsetPath) | Where-Object { -not [string]::IsNullOrWhiteSpace($_) }).Count
if ($suppliedCount -gt 0 -and $suppliedCount -lt 3) {
    throw "Pass all three of -DetectModelPath, -RecognitionModelPath, and -CharsetPath, or none."
}

$ProgressPreference = "SilentlyContinue"
foreach ($item in $items) {
    $destination = Join-Path $assetDirectory $item.FileName
    if ($suppliedCount -eq 3) {
        $local = (Resolve-Path -LiteralPath $item.LocalPath).Path
        Assert-Sha256 $local $item.Sha256 $item.Name
        if ($local -ne $destination) {
            Copy-Item -LiteralPath $local -Destination $destination -Force
        }
    }
    elseif (-not (Test-Path -LiteralPath $destination -PathType Leaf)) {
        $token = [guid]::NewGuid().ToString("N")
        $temporary = Join-Path $assetDirectory ($item.FileName + "." + $token + ".partial")
        try {
            Write-Host "Downloading $($item.Name) ($($item.FileName))..."
            Invoke-WebRequest -Uri $item.Url -OutFile $temporary -UseBasicParsing -TimeoutSec 1800
            Assert-Sha256 $temporary $item.Sha256 $item.Name
            Move-Item -LiteralPath $temporary -Destination $destination -Force
        }
        finally {
            if (Test-Path -LiteralPath $temporary -PathType Leaf) {
                Remove-Item -LiteralPath $temporary -Force
            }
        }
    }

    Assert-Sha256 $destination $item.Sha256 $item.Name
}

Write-Host "Verified pinned NDLOCR-Lite v2 assets:"
foreach ($item in $items) {
    Write-Host "  $(Join-Path $assetDirectory $item.FileName)"
}
Write-Output $assetDirectory
