<#
.SYNOPSIS
Builds standalone single-upstream modular asset package ZIP archives and catalog.json for KotobaSenpai.

.DESCRIPTION
Packages the 10 decoupled single-upstream runtime assets with required upstream license/notice files
using per-package versions from scripts/asset-packages.json (or an explicit -Version override),
computes SHA-256 digests and sizes, and generates catalog.json referencing ModelScope and
GitHub Releases URLs for TreatTrick/KotobaSenpai-Assets.
When -OnlyPackages and -BaseCatalogPath are supplied, newly built releases are merged into the
existing catalog while preserving untouched packages and historical formatVersion entries.
Compatible with Windows PowerShell 5.1 and PowerShell 7+.
#>
[CmdletBinding()]
param(
    [string]$ManifestPath = (Join-Path $PSScriptRoot 'asset-packages.json'),
    [string]$Version,
    [string]$OutputDirectory,
    [string[]]$OnlyPackages,
    [string]$BaseCatalogPath,
    [string]$ModelScopeBaseUrl = 'https://modelscope.cn/datasets/TreatTrick/KotobaSenpai-Assets/resolve/master/',
    [string]$GitHubReleasesBaseUrl = 'https://github.com/TreatTrick/KotobaSenpai-Assets/releases/download/assets-v1/',
    [string]$RepositoryRoot
)

$ErrorActionPreference = 'Stop'

function Assert-ValidVersion {
    param([string]$Value, [string]$Label)
    if ($Value -notmatch '^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)$') {
        throw "Asset package version '$Value' for $Label must contain three numeric segments without leading zeros (for example 1.0.0)."
    }
}

if ($Version) {
    Assert-ValidVersion -Value $Version -Label 'override -Version'
}

if (-not (Test-Path -LiteralPath $ManifestPath -PathType Leaf)) {
    throw "Asset package manifest not found: $ManifestPath"
}
$manifest = Get-Content -LiteralPath $ManifestPath -Raw -Encoding UTF8 | ConvertFrom-Json
if ([int]$manifest.schemaVersion -ne 1) {
    throw "Unsupported manifest schemaVersion '$($manifest.schemaVersion)'; expected 1."
}

$manifestById = @{}
$allPackageIds = @()
foreach ($entry in $manifest.packages) {
    $pkgId = [string]$entry.id
    if ([string]::IsNullOrWhiteSpace($pkgId)) {
        throw "Manifest contains a package entry with an empty id."
    }
    if ($manifestById.ContainsKey($pkgId)) {
        throw "Manifest contains duplicate package id '$pkgId'."
    }
    Assert-ValidVersion -Value ([string]$entry.version) -Label $pkgId
    if ([int]$entry.formatVersion -lt 1) {
        throw "Manifest formatVersion for '$pkgId' must be >= 1."
    }
    $manifestById[$pkgId] = $entry
    $allPackageIds += $pkgId
}

if (-not $RepositoryRoot) {
    $RepositoryRoot = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
}
else {
    $RepositoryRoot = (Resolve-Path -LiteralPath $RepositoryRoot).Path
}

if (-not $OutputDirectory) {
    $OutputDirectory = Join-Path $RepositoryRoot 'artifacts\assets'
}
$OutputDirectory = [System.IO.Path]::GetFullPath($OutputDirectory)
New-Item -ItemType Directory -Path $OutputDirectory -Force | Out-Null

$selectedIds = if ($OnlyPackages -and $OnlyPackages.Count -gt 0) {
    $expanded = @($OnlyPackages | ForEach-Object { $_ -split ',' } | ForEach-Object { $_.Trim() } | Where-Object { $_ })
    $deduped = New-Object System.Collections.Generic.List[string]
    foreach ($id in $expanded) {
        if ($allPackageIds -notcontains $id) {
            throw "Unknown asset package id '$id'. Valid IDs: $($allPackageIds -join ', ')"
        }
        if (-not $deduped.Contains($id)) {
            $deduped.Add($id)
        }
    }
    $deduped.ToArray()
}
else {
    $allPackageIds
}

$expectedPackageIds = @(
    'unidic',
    'jmdict',
    'pitch-accent-dict',
    'pitch-accent-model',
    'ocr-meiki-detect',
    'ocr-meiki-rec',
    'ocr-ppocrv5',
    'tts-openjtalk-dic',
    'tts-voicevox-nemo',
    'ocr-vertical-ndlocr'
)
foreach ($id in $selectedIds) {
    if ($expectedPackageIds -notcontains $id) {
        throw "No packager rule is defined for asset package id '$id'."
    }
}

Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem

function Assert-FileExists {
    param([string]$Path, [string]$Label)
    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) {
        throw "Required asset file missing for $Label : $Path"
    }
}

function Add-ZipFileEntry {
    param(
        [System.IO.Compression.ZipArchive]$Archive,
        [string]$SourcePath,
        [string]$EntryName
    )
    $normalizedEntry = $EntryName.Replace('\', '/').TrimStart('/')
    $entry = $Archive.CreateEntry($normalizedEntry, [System.IO.Compression.CompressionLevel]::Optimal)
    $entryStream = $entry.Open()
    try {
        $fileStream = [System.IO.File]::OpenRead($SourcePath)
        try {
            $fileStream.CopyTo($entryStream)
        }
        finally {
            $fileStream.Dispose()
        }
    }
    finally {
        $entryStream.Dispose()
    }
}

function Add-ZipDirectoryEntries {
    param(
        [System.IO.Compression.ZipArchive]$Archive,
        [string]$SourceDir,
        [string]$EntryPrefix,
        [string[]]$ExcludedFileNames = @()
    )
    $root = (Resolve-Path -LiteralPath $SourceDir).Path.TrimEnd('\', '/')
    $files = Get-ChildItem -LiteralPath $root -File -Recurse | Sort-Object FullName
    foreach ($file in $files) {
        if ($ExcludedFileNames -contains $file.Name) {
            continue
        }
        $relative = $file.FullName.Substring($root.Length).TrimStart('\', '/').Replace('\', '/')
        $entryName = if ([string]::IsNullOrEmpty($EntryPrefix)) { $relative } else { "$EntryPrefix/$relative" }
        Add-ZipFileEntry -Archive $Archive -SourcePath $file.FullName -EntryName $entryName
    }
}

function New-PackageZip {
    param(
        [string]$PackageId,
        [string]$PackageVersion,
        [int]$FormatVersion,
        [string]$Notes,
        [scriptblock]$Populate
    )
    $zipName = "$PackageId-$PackageVersion.zip"
    $zipPath = Join-Path $OutputDirectory $zipName
    $tempZip = "$zipPath.tmp"
    if (Test-Path -LiteralPath $tempZip) {
        Remove-Item -LiteralPath $tempZip -Force
    }

    $stream = [System.IO.File]::Create($tempZip)
    try {
        $archive = New-Object System.IO.Compression.ZipArchive($stream, [System.IO.Compression.ZipArchiveMode]::Create, $false)
        try {
            & $Populate $archive
        }
        finally {
            $archive.Dispose()
        }
    }
    catch {
        $stream.Dispose()
        if (Test-Path -LiteralPath $tempZip) { Remove-Item -LiteralPath $tempZip -Force }
        throw
    }
    $stream.Dispose()

    Move-Item -LiteralPath $tempZip -Destination $zipPath -Force
    $item = Get-Item -LiteralPath $zipPath
    $sha256 = (Get-FileHash -LiteralPath $zipPath -Algorithm SHA256).Hash.ToLowerInvariant()
    Write-Host ("Built {0} ({1:N2} MiB, fmt={2}, sha256={3})" -f $zipName, ($item.Length / 1MB), $FormatVersion, $sha256)

    $msBase = $ModelScopeBaseUrl.TrimEnd('/') + '/'
    $ghBase = $GitHubReleasesBaseUrl.TrimEnd('/') + '/'
    $release = [ordered]@{
        formatVersion = $FormatVersion
        version = $PackageVersion
        sha256 = $sha256
        sizeBytes = [int64]$item.Length
        urls = @(
            "$msBase$zipName",
            "$ghBase$zipName"
        )
    }
    if (-not [string]::IsNullOrWhiteSpace($Notes)) {
        $release['notes'] = $Notes
    }

    return [ordered]@{
        id = $PackageId
        releases = @($release)
    }
}

$appAssetsDir = Join-Path $RepositoryRoot 'src\KotobaSenpai.App\Assets'
$licensesDir = Join-Path $appAssetsDir 'Licenses'
$dictDir = Join-Path $appAssetsDir 'Dictionary'
$modelsDir = Join-Path $RepositoryRoot 'src\KotobaSenpai.Platform.Windows\Models'

$builtPackagesById = @{}

foreach ($id in $selectedIds) {
    $entry = $manifestById[$id]
    $pkgVersion = if ($Version) { $Version } else { [string]$entry.version }
    $pkgFormatVersion = [int]$entry.formatVersion
    $pkgNotes = [string]$entry.upstream

    switch ($id) {
        'unidic' {
            $unidicZip = Join-Path $appAssetsDir 'UniDic\unidic-3.1.0.zip'
            $bsdLicense = Join-Path $licensesDir 'BSD-3-Clause-UniDic.txt'
            Assert-FileExists $unidicZip 'unidic'
            Assert-FileExists $bsdLicense 'unidic license'

            $extractTemp = Join-Path ([System.IO.Path]::GetTempPath()) ('ks-unidic-pkg-' + [guid]::NewGuid().ToString('N'))
            try {
                [System.IO.Compression.ZipFile]::ExtractToDirectory($unidicZip, $extractTemp)
                $dicrc = Get-ChildItem -LiteralPath $extractTemp -Filter 'dicrc' -File -Recurse | Select-Object -First 1
                if (-not $dicrc) { throw "Could not find dicrc inside '$unidicZip'." }
                $dicRoot = $dicrc.DirectoryName
                foreach ($req in @('char.bin', 'matrix.bin', 'sys.dic', 'unk.dic', 'dicrc')) {
                    Assert-FileExists (Join-Path $dicRoot $req) "unidic ($req)"
                }

                $builtPackagesById[$id] = New-PackageZip -PackageId $id -PackageVersion $pkgVersion -FormatVersion $pkgFormatVersion -Notes $pkgNotes -Populate {
                    param($archive)
                    Add-ZipDirectoryEntries -Archive $archive -SourceDir $dicRoot -EntryPrefix '' -ExcludedFileNames @('BSD-3-Clause-UniDic.txt')
                    Add-ZipFileEntry -Archive $archive -SourcePath $bsdLicense -EntryName 'BSD-3-Clause-UniDic.txt'
                }
            }
            finally {
                if (Test-Path -LiteralPath $extractTemp) {
                    Remove-Item -LiteralPath $extractTemp -Recurse -Force
                }
            }
        }
        'jmdict' {
            $db = Join-Path $dictDir 'jmdict.db'
            $notice = Join-Path $dictDir 'JMdict-NOTICE.txt'
            $license = Join-Path $dictDir 'JMdict-LICENSE.txt'
            Assert-FileExists $db 'jmdict'
            Assert-FileExists $notice 'jmdict notice'
            Assert-FileExists $license 'jmdict license'

            $builtPackagesById[$id] = New-PackageZip -PackageId $id -PackageVersion $pkgVersion -FormatVersion $pkgFormatVersion -Notes $pkgNotes -Populate {
                param($archive)
                Add-ZipFileEntry -Archive $archive -SourcePath $db -EntryName 'jmdict.db'
                Add-ZipFileEntry -Archive $archive -SourcePath $notice -EntryName 'JMdict-NOTICE.txt'
                Add-ZipFileEntry -Archive $archive -SourcePath $license -EntryName 'JMdict-LICENSE.txt'
            }
        }
        'pitch-accent-dict' {
            $db = Join-Path $dictDir 'pitch-accent.db'
            $notice = Join-Path $dictDir 'Kanjium-NOTICE.txt'
            $license = Join-Path $dictDir 'Kanjium-LICENSE.txt'
            foreach ($pair in @(
                @($db, 'pitch-accent.db'),
                @($notice, 'Kanjium-NOTICE.txt'),
                @($license, 'Kanjium-LICENSE.txt')
            )) {
                Assert-FileExists $pair[0] "pitch-accent-dict ($($pair[1]))"
            }

            $builtPackagesById[$id] = New-PackageZip -PackageId $id -PackageVersion $pkgVersion -FormatVersion $pkgFormatVersion -Notes $pkgNotes -Populate {
                param($archive)
                Add-ZipFileEntry -Archive $archive -SourcePath $db -EntryName 'pitch-accent.db'
                Add-ZipFileEntry -Archive $archive -SourcePath $notice -EntryName 'Kanjium-NOTICE.txt'
                Add-ZipFileEntry -Archive $archive -SourcePath $license -EntryName 'Kanjium-LICENSE.txt'
            }
        }
        'pitch-accent-model' {
            $modelDir = Join-Path $modelsDir 'pitch-accent'
            $onnx = Join-Path $modelDir 'pitch-accent.onnx'
            $vocab = Join-Path $modelDir 'vocab.json'
            $config = Join-Path $modelDir 'model_config.json'
            $notice = Join-Path $dictDir 'Kanjium-NOTICE.txt'
            $license = Join-Path $dictDir 'Kanjium-LICENSE.txt'
            foreach ($pair in @(
                @($onnx, 'pitch-accent.onnx'),
                @($vocab, 'vocab.json'),
                @($config, 'model_config.json'),
                @($notice, 'Kanjium-NOTICE.txt'),
                @($license, 'Kanjium-LICENSE.txt')
            )) {
                Assert-FileExists $pair[0] "pitch-accent-model ($($pair[1]))"
            }

            $builtPackagesById[$id] = New-PackageZip -PackageId $id -PackageVersion $pkgVersion -FormatVersion $pkgFormatVersion -Notes $pkgNotes -Populate {
                param($archive)
                Add-ZipFileEntry -Archive $archive -SourcePath $onnx -EntryName 'pitch-accent.onnx'
                Add-ZipFileEntry -Archive $archive -SourcePath $vocab -EntryName 'vocab.json'
                Add-ZipFileEntry -Archive $archive -SourcePath $config -EntryName 'model_config.json'
                Add-ZipFileEntry -Archive $archive -SourcePath $notice -EntryName 'Kanjium-NOTICE.txt'
                Add-ZipFileEntry -Archive $archive -SourcePath $license -EntryName 'Kanjium-LICENSE.txt'
            }
        }
        'ocr-meiki-detect' {
            $meikiDet = Join-Path $modelsDir 'meiki.text.detect.v0.1.960x544.onnx'
            $lgpl = Join-Path $licensesDir 'LGPL-3.0.txt'
            Assert-FileExists $meikiDet 'ocr-meiki-detect (meiki.text.detect.v0.1.960x544.onnx)'
            Assert-FileExists $lgpl 'ocr-meiki-detect (LGPL-3.0.txt)'

            $builtPackagesById[$id] = New-PackageZip -PackageId $id -PackageVersion $pkgVersion -FormatVersion $pkgFormatVersion -Notes $pkgNotes -Populate {
                param($archive)
                Add-ZipFileEntry -Archive $archive -SourcePath $meikiDet -EntryName 'meiki.text.detect.v0.1.960x544.onnx'
                Add-ZipFileEntry -Archive $archive -SourcePath $lgpl -EntryName 'LGPL-3.0.txt'
            }
        }
        'ocr-meiki-rec' {
            $meikiRec = Join-Path $modelsDir 'meiki.text.rec.v0.960x32.onnx'
            $lgpl = Join-Path $licensesDir 'LGPL-3.0.txt'
            Assert-FileExists $meikiRec 'ocr-meiki-rec (meiki.text.rec.v0.960x32.onnx)'
            Assert-FileExists $lgpl 'ocr-meiki-rec (LGPL-3.0.txt)'

            $builtPackagesById[$id] = New-PackageZip -PackageId $id -PackageVersion $pkgVersion -FormatVersion $pkgFormatVersion -Notes $pkgNotes -Populate {
                param($archive)
                Add-ZipFileEntry -Archive $archive -SourcePath $meikiRec -EntryName 'meiki.text.rec.v0.960x32.onnx'
                Add-ZipFileEntry -Archive $archive -SourcePath $lgpl -EntryName 'LGPL-3.0.txt'
            }
        }
        'ocr-ppocrv5' {
            $ppModel = Join-Path $modelsDir 'ppocrv5_mobile_rec.onnx'
            $ppDict = Join-Path $modelsDir 'ppocrv5_dict.txt'
            $apache = Join-Path $licensesDir 'Apache-2.0.txt'
            foreach ($pair in @(
                @($ppModel, 'ppocrv5_mobile_rec.onnx'),
                @($ppDict, 'ppocrv5_dict.txt'),
                @($apache, 'Apache-2.0.txt')
            )) {
                Assert-FileExists $pair[0] "ocr-ppocrv5 ($($pair[1]))"
            }

            $builtPackagesById[$id] = New-PackageZip -PackageId $id -PackageVersion $pkgVersion -FormatVersion $pkgFormatVersion -Notes $pkgNotes -Populate {
                param($archive)
                Add-ZipFileEntry -Archive $archive -SourcePath $ppModel -EntryName 'ppocrv5_mobile_rec.onnx'
                Add-ZipFileEntry -Archive $archive -SourcePath $ppDict -EntryName 'ppocrv5_dict.txt'
                Add-ZipFileEntry -Archive $archive -SourcePath $apache -EntryName 'Apache-2.0.txt'
            }
        }
        'tts-openjtalk-dic' {
            $dicDir = Join-Path $modelsDir 'tts\open_jtalk_dic_utf_8-1.11'
            $sysDic = Join-Path $dicDir 'sys.dic'
            $copying = Join-Path $dicDir 'COPYING'
            Assert-FileExists $sysDic 'tts-openjtalk-dic (open_jtalk_dic_utf_8-1.11/sys.dic)'
            Assert-FileExists $copying 'tts-openjtalk-dic (open_jtalk_dic_utf_8-1.11/COPYING)'

            $builtPackagesById[$id] = New-PackageZip -PackageId $id -PackageVersion $pkgVersion -FormatVersion $pkgFormatVersion -Notes $pkgNotes -Populate {
                param($archive)
                Add-ZipDirectoryEntries -Archive $archive -SourceDir $dicDir -EntryPrefix 'open_jtalk_dic_utf_8-1.11' `
                    -ExcludedFileNames @('voicevox_core.dll', 'voicevox_onnxruntime.dll')
            }
        }
        'tts-voicevox-nemo' {
            $ttsDir = Join-Path $modelsDir 'tts'
            $vvm = Join-Path $ttsDir 'n0.vvm'
            $terms = Join-Path $ttsDir 'VOICEVOX-ONNXRUNTIME-TERMS.txt'
            Assert-FileExists $vvm 'tts-voicevox-nemo (n0.vvm)'
            Assert-FileExists $terms 'tts-voicevox-nemo (VOICEVOX-ONNXRUNTIME-TERMS.txt)'

            $builtPackagesById[$id] = New-PackageZip -PackageId $id -PackageVersion $pkgVersion -FormatVersion $pkgFormatVersion -Notes $pkgNotes -Populate {
                param($archive)
                Add-ZipFileEntry -Archive $archive -SourcePath $vvm -EntryName 'n0.vvm'
                Add-ZipFileEntry -Archive $archive -SourcePath $terms -EntryName 'VOICEVOX-ONNXRUNTIME-TERMS.txt'
            }
        }
        'ocr-vertical-ndlocr' {
            $ndlDir = Join-Path $modelsDir 'ndlocr-lite'
            $det = Join-Path $ndlDir 'deim-s-1024x1024-261124.onnx'
            $rec100 = Join-Path $ndlDir 'parseq-ndl-24x768-100-tiny-153epoch-261124.onnx'
            $charset = Join-Path $ndlDir 'NDLmoji.yaml'
            Assert-FileExists $det 'ocr-vertical-ndlocr (deim-s)'
            Assert-FileExists $rec100 'ocr-vertical-ndlocr (parseq-100)'
            Assert-FileExists $charset 'ocr-vertical-ndlocr (NDLmoji.yaml)'

            $optionalModels = @(
                'parseq-ndl-24x256-30-tiny-499epoch-261124.onnx',
                'parseq-ndl-24x384-50-tiny-278epoch-261124.onnx'
            )

            $noticeText = @(
                'NDLOCR-Lite v2 (National Diet Library / NDL Lab)'
                'Source: https://github.com/ndl-lab/ndlocr-lite'
                'License: CC BY 4.0 (attribution to National Diet Library / NDL Lab required).'
                'Layout model notice: distilled from Meta DINOv3; preserve upstream DINOv3 terms alongside CC BY 4.0.'
            ) -join "`n"
            $noticeTemp = Join-Path ([System.IO.Path]::GetTempPath()) ('ks-ndl-notice-' + [guid]::NewGuid().ToString('N') + '.txt')
            [System.IO.File]::WriteAllText($noticeTemp, $noticeText + "`n", (New-Object System.Text.UTF8Encoding($false)))
            try {
                $builtPackagesById[$id] = New-PackageZip -PackageId $id -PackageVersion $pkgVersion -FormatVersion $pkgFormatVersion -Notes $pkgNotes -Populate {
                    param($archive)
                    Add-ZipFileEntry -Archive $archive -SourcePath $det -EntryName 'deim-s-1024x1024-261124.onnx'
                    Add-ZipFileEntry -Archive $archive -SourcePath $rec100 -EntryName 'parseq-ndl-24x768-100-tiny-153epoch-261124.onnx'
                    Add-ZipFileEntry -Archive $archive -SourcePath $charset -EntryName 'NDLmoji.yaml'
                    foreach ($opt in $optionalModels) {
                        $optPath = Join-Path $ndlDir $opt
                        if (Test-Path -LiteralPath $optPath -PathType Leaf) {
                            Add-ZipFileEntry -Archive $archive -SourcePath $optPath -EntryName $opt
                        }
                    }
                    Add-ZipFileEntry -Archive $archive -SourcePath $noticeTemp -EntryName 'NOTICE-NDLOCR-LITE.txt'
                }
            }
            finally {
                if (Test-Path -LiteralPath $noticeTemp) {
                    Remove-Item -LiteralPath $noticeTemp -Force
                }
            }
        }
    }
}

$catalogPackages = @()

if ($BaseCatalogPath) {
    if (-not (Test-Path -LiteralPath $BaseCatalogPath -PathType Leaf)) {
        throw "Base catalog file not found: $BaseCatalogPath"
    }
    $baseCatalog = Get-Content -LiteralPath $BaseCatalogPath -Raw -Encoding UTF8 | ConvertFrom-Json
    if ([int]$baseCatalog.schemaVersion -ne 1) {
        throw "Unsupported base catalog schemaVersion '$($baseCatalog.schemaVersion)'; expected 1."
    }
    $mergedById = @{}
    $orderedIds = New-Object System.Collections.Generic.List[string]

    foreach ($pkg in $baseCatalog.packages) {
        $pkgId = [string]$pkg.id
        $releaseList = New-Object System.Collections.Generic.List[object]
        foreach ($rel in $pkg.releases) {
            $relObj = [ordered]@{
                formatVersion = [int]$rel.formatVersion
                version = [string]$rel.version
                sha256 = [string]$rel.sha256
                sizeBytes = [int64]$rel.sizeBytes
                urls = @($rel.urls | ForEach-Object { [string]$_ })
            }
            if ($null -ne $rel.PSObject.Properties['notes'] -and -not [string]::IsNullOrWhiteSpace([string]$rel.notes)) {
                $relObj['notes'] = [string]$rel.notes
            }
            $releaseList.Add($relObj)
        }
        $mergedById[$pkgId] = $releaseList
        if (-not $orderedIds.Contains($pkgId)) {
            $orderedIds.Add($pkgId)
        }
    }

    foreach ($id in $selectedIds) {
        $built = $builtPackagesById[$id]
        $newRel = $built.releases[0]
        if (-not $mergedById.ContainsKey($id)) {
            $mergedById[$id] = New-Object System.Collections.Generic.List[object]
            $orderedIds.Add($id)
        }
        $existingList = $mergedById[$id]
        $filtered = New-Object System.Collections.Generic.List[object]
        foreach ($rel in $existingList) {
            $sameTuple = ([int]$rel.formatVersion -eq [int]$newRel.formatVersion) -and ([string]$rel.version -eq [string]$newRel.version)
            if (-not $sameTuple) {
                $filtered.Add($rel)
            }
        }
        $filtered.Add($newRel)
        $mergedById[$id] = $filtered
    }

    foreach ($pkgId in $orderedIds) {
        $catalogPackages += [ordered]@{
            id = $pkgId
            releases = @($mergedById[$pkgId].ToArray())
        }
    }
}
else {
    foreach ($id in $selectedIds) {
        $catalogPackages += $builtPackagesById[$id]
    }
}

$catalog = [ordered]@{
    schemaVersion = 1
    generatedAtUtc = [DateTimeOffset]::UtcNow.ToString('o')
    packages = $catalogPackages
}

$catalogPath = Join-Path $OutputDirectory 'catalog.json'
$catalogJson = $catalog | ConvertTo-Json -Depth 10
[System.IO.File]::WriteAllText($catalogPath, $catalogJson, (New-Object System.Text.UTF8Encoding($false)))
Write-Output "Asset catalog written: $catalogPath ($($catalogPackages.Count) package(s))"
