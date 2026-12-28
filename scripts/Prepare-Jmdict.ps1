<#
.SYNOPSIS
Prepares the JMdict index for offline application distribution.

.DESCRIPTION
Reuses the bundled asset, imports an existing index with -DatabasePath,
or builds it from a local JMdict JSON/ZIP via -SourcePath or the pinned
jmdict-simplified release archive verified by SHA-256.
#>
[CmdletBinding()]
param(
    [string]$DatabasePath,
    [string]$SourcePath,
    [switch]$Force
)

$ErrorActionPreference = "Stop"
$repositoryRoot = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot "..")).Path
$assetDirectory = Join-Path $repositoryRoot "src/KotobaSenpai.App/Assets/Dictionary"
$destination = Join-Path $assetDirectory "jmdict.db"

if ($DatabasePath -and $SourcePath) {
    throw "Provide either -DatabasePath or -SourcePath, not both."
}

$source = $null
if ($DatabasePath) {
    $source = (Resolve-Path -LiteralPath $DatabasePath).Path
    if (-not (Test-Path -LiteralPath $source -PathType Leaf)) {
        throw "JMdict database must be a file: $source"
    }
}

$builderArguments = @()
if ($SourcePath) {
    $resolvedSource = (Resolve-Path -LiteralPath $SourcePath).Path
    if (-not (Test-Path -LiteralPath $resolvedSource -PathType Leaf)) {
        throw "JMdict source must be a file: $resolvedSource"
    }
    $builderArguments = @('--source', $resolvedSource)
}

if ($source -ne $destination -and ($Force -or $source -or $SourcePath -or -not (Test-Path -LiteralPath $destination -PathType Leaf))) {
    New-Item -ItemType Directory -Path $assetDirectory -Force | Out-Null
    $temporaryDatabase = Join-Path $assetDirectory ("jmdict.db." + [guid]::NewGuid().ToString("N") + ".partial")
    try {
        if ($source) {
            Copy-Item -LiteralPath $source -Destination $temporaryDatabase
        }
        else {
            $builder = Join-Path $repositoryRoot "tools/JmdictIndexBuilder/JmdictIndexBuilder.csproj"
            Push-Location -LiteralPath $repositoryRoot
            try {
                & dotnet run --project $builder --configuration Release -- --output $temporaryDatabase @builderArguments | Out-Host
                if ($LASTEXITCODE -ne 0) {
                    throw "JMdict index builder failed with exit code $LASTEXITCODE."
                }
            }
            finally {
                Pop-Location
            }
        }

        if (-not (Test-Path -LiteralPath $temporaryDatabase -PathType Leaf)) {
            throw "JMdict index preparation did not produce a database: $temporaryDatabase"
        }
        if (Test-Path -LiteralPath $destination -PathType Leaf) {
            [System.IO.File]::Replace($temporaryDatabase, $destination, [NullString]::Value)
        }
        else {
            [System.IO.File]::Move($temporaryDatabase, $destination)
        }
    }
    finally {
        if (Test-Path -LiteralPath $temporaryDatabase -PathType Leaf) {
            Remove-Item -LiteralPath $temporaryDatabase -Force
        }
    }
}

Write-Host "Prepared offline JMdict index: $destination"
Write-Output $destination
