<#
.SYNOPSIS
Prepares the pinned PP-OCRv5 mobile recognition assets used by the optional OCR fallback.

.DESCRIPTION
Reuses verified local assets, imports them with -ModelPath and -DictionaryPath, or downloads the
pinned Apache-2.0 ONNX export at build time. The model, its inference.yml sidecar, and the character
table are all pinned by URL and SHA-256 below, and the downloaded character table is cross-checked
against the model's own character dictionary, so a model/dictionary version mismatch fails the build
instead of producing mojibake at runtime.

The assets stay out of git: they are written to src/KotobaSenpai.Platform.Windows/Models, which only
ships with releases (see Models/README.md and THIRD-PARTY-NOTICES).
#>
[CmdletBinding()]
param(
    [string]$ModelPath,
    [string]$DictionaryPath
)

$ErrorActionPreference = "Stop"
$repositoryRoot = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot "..")).Path
$assetDirectory = Join-Path $repositoryRoot "src\KotobaSenpai.Platform.Windows\Models"
$recognizerSource = Join-Path $repositoryRoot "src\KotobaSenpai.Platform.Windows\Ocr\MeikiOcr\PpOcrV5LineRecognizer.cs"

# Pinned assets: PaddlePaddle/PP-OCRv5_mobile_rec_onnx at an immutable revision (Apache-2.0), and the
# PaddleOCR repository's plain character table pinned to the v3.8.0 commit.
$modelRevision = "ed152b8b495f84de93cda5709d768548a9127622"
$sourceBaseUrl = "https://huggingface.co/PaddlePaddle/PP-OCRv5_mobile_rec_onnx/resolve/$modelRevision"
$dictionaryRevision = "5cf92330404ea5860077b488557bdce2268e980e"
$dictionaryUrl = "https://raw.githubusercontent.com/PaddlePaddle/PaddleOCR/$dictionaryRevision/ppocr/utils/dict/ppocrv5_dict.txt"

$modelFileName = "ppocrv5_mobile_rec.onnx"
$dictionaryFileName = "ppocrv5_dict.txt"
$expectedModelSha256 = "DA72DC72CA4DC220DF0DFDE68C1DEDC31C58D3E76A25871122E5056227D50092"
$expectedConfigSha256 = "5DFEB2777F6D0DB8177D8128A8ACFCF6E6276DC4AC73EA3BF0DC06D6A5E85D8E"
$expectedDictionarySha256 = "D1979E9F794C464C0D2E0B70A7FE14DD978E9DC644C0E71F14158CDF8342AF1B"

$modelDestination = Join-Path $assetDirectory $modelFileName
$dictionaryDestination = Join-Path $assetDirectory $dictionaryFileName

function Assert-Sha256 {
    param([string]$Path, [string]$Expected, [string]$Name)
    $actual = (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash
    if ($actual -ne $Expected) {
        throw "$Name SHA-256 mismatch at '$Path' (got $actual, expected $Expected). Use the original pinned asset."
    }
}

function Get-CharacterDictionary {
    param([string]$ConfigPath)
    # The model's own vocabulary: "character_dict:" followed by a YAML sequence of entries. Entries that
    # need YAML quoting are single-quoted; unescape them so punctuation maps back to one character.
    $lines = [System.IO.File]::ReadAllLines($ConfigPath)
    $entries = New-Object System.Collections.Generic.List[string]
    $insideDictionary = $false
    foreach ($line in $lines) {
        if (-not $insideDictionary) {
            if ($line.TrimEnd() -eq "  character_dict:") {
                $insideDictionary = $true
            }
            continue
        }

        if (-not $line.StartsWith("  - ", [System.StringComparison]::Ordinal)) {
            break
        }

        $entry = $line.Substring(4)
        if ($entry.Length -ge 2 -and $entry[0] -eq [char]39 -and $entry[$entry.Length - 1] -eq [char]39) {
            $entry = $entry.Substring(1, $entry.Length - 2).Replace("''", "'")
        }
        $entries.Add($entry)
    }

    if ($entries.Count -eq 0) {
        throw "No character dictionary found in '$ConfigPath'."
    }
    return ,$entries.ToArray()
}

function Assert-DictionaryMatchesModel {
    param([string]$ConfigPath, [string]$DictionaryPath)
    $modelEntries = Get-CharacterDictionary -ConfigPath $ConfigPath
    $dictEntries = [System.IO.File]::ReadAllLines($DictionaryPath)
    if ($modelEntries.Count -ne $dictEntries.Count) {
        throw "PP-OCRv5 dictionary has $($dictEntries.Count) entries but the model declares $($modelEntries.Count); refusing to pair a mismatched model and character table."
    }
    for ($i = 0; $i -lt $modelEntries.Count; $i++) {
        if (-not [string]::Equals($modelEntries[$i], $dictEntries[$i], [System.StringComparison]::Ordinal)) {
            throw "PP-OCRv5 dictionary entry $i is '$($dictEntries[$i])' but the model declares '$($modelEntries[$i])'; refusing to pair a mismatched model and character table."
        }
    }
}

# The engine resolves these file names from the same directory; a rename there must not silently break packaging.
$source = Get-Content -LiteralPath $recognizerSource -Raw
foreach ($fileName in @($modelFileName, $dictionaryFileName)) {
    if (-not $source.Contains("`"$fileName`"")) {
        throw "PpOcrV5LineRecognizer no longer refers to '$fileName'; update Prepare-PpOcrV5.ps1 to match."
    }
}

New-Item -ItemType Directory -Path $assetDirectory -Force | Out-Null

if ($ModelPath -or $DictionaryPath) {
    if (-not $ModelPath -or -not $DictionaryPath) {
        throw "Pass both -ModelPath and -DictionaryPath, or neither."
    }

    $localModel = (Resolve-Path -LiteralPath $ModelPath).Path
    $localDictionary = (Resolve-Path -LiteralPath $DictionaryPath).Path
    Assert-Sha256 $localModel $expectedModelSha256 "PP-OCRv5 model"
    Assert-Sha256 $localDictionary $expectedDictionarySha256 "PP-OCRv5 dictionary"
    if ($localModel -ne $modelDestination) {
        Copy-Item -LiteralPath $localModel -Destination $modelDestination -Force
    }
    if ($localDictionary -ne $dictionaryDestination) {
        Copy-Item -LiteralPath $localDictionary -Destination $dictionaryDestination -Force
    }
}
elseif (-not (Test-Path -LiteralPath $modelDestination -PathType Leaf) -or
    -not (Test-Path -LiteralPath $dictionaryDestination -PathType Leaf)) {
    $token = [guid]::NewGuid().ToString("N")
    $temporaryModel = Join-Path $assetDirectory ($modelFileName + "." + $token + ".partial")
    $temporaryDictionary = Join-Path $assetDirectory ($dictionaryFileName + "." + $token + ".partial")
    $temporaryConfig = Join-Path ([System.IO.Path]::GetTempPath()) ("ppocrv5-inference-" + $token + ".yml")
    try {
        $ProgressPreference = "SilentlyContinue"
        Write-Host "Downloading pinned PP-OCRv5 ONNX export..."
        Invoke-WebRequest -Uri "$sourceBaseUrl/inference.onnx" -OutFile $temporaryModel -UseBasicParsing -TimeoutSec 1800
        Assert-Sha256 $temporaryModel $expectedModelSha256 "PP-OCRv5 model"

        Invoke-WebRequest -Uri "$sourceBaseUrl/inference.yml" -OutFile $temporaryConfig -UseBasicParsing -TimeoutSec 600
        Assert-Sha256 $temporaryConfig $expectedConfigSha256 "PP-OCRv5 inference config"

        Invoke-WebRequest -Uri $dictionaryUrl -OutFile $temporaryDictionary -UseBasicParsing -TimeoutSec 600
        Assert-Sha256 $temporaryDictionary $expectedDictionarySha256 "PP-OCRv5 dictionary"
        Assert-DictionaryMatchesModel -ConfigPath $temporaryConfig -DictionaryPath $temporaryDictionary

        Move-Item -LiteralPath $temporaryModel -Destination $modelDestination -Force
        Move-Item -LiteralPath $temporaryDictionary -Destination $dictionaryDestination -Force
    }
    finally {
        foreach ($temporary in @($temporaryModel, $temporaryDictionary, $temporaryConfig)) {
            if (Test-Path -LiteralPath $temporary -PathType Leaf) {
                Remove-Item -LiteralPath $temporary -Force
            }
        }
    }
}

Assert-Sha256 $modelDestination $expectedModelSha256 "PP-OCRv5 model"
Assert-Sha256 $dictionaryDestination $expectedDictionarySha256 "PP-OCRv5 dictionary"
Write-Host "Verified pinned PP-OCRv5 fallback assets:"
Write-Host "  $modelDestination"
Write-Host "  $dictionaryDestination"
Write-Output $modelDestination
