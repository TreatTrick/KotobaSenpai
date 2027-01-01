<#
.SYNOPSIS
Builds standalone modular asset package ZIP archives and catalog.json for KotobaSenpai.

.DESCRIPTION
Packages the 6 decoupled runtime asset groups with required upstream license/notice files,
computes SHA-256 digests and sizes, and generates catalog.json referencing ModelScope and
GitHub Releases URLs for TreatTrick/KotobaSenpai-Assets.
Compatible with Windows PowerShell 5.1 and PowerShell 7+.
#>
[CmdletBinding()]
param(
    [string]$Version = '1.0.0',
    [string]$OutputDirectory,
    [string[]]$OnlyPackages,
    [string]$ModelScopeBaseUrl = 'https://modelscope.cn/datasets/TreatTrick/KotobaSenpai-Assets/resolve/master/',
    [string]$GitHubReleasesBaseUrl = 'https://github.com/TreatTrick/KotobaSenpai-Assets/releases/download/assets-v1/',
    [string]$RepositoryRoot
)

$ErrorActionPreference = 'Stop'

if ($Version -notmatch '^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)$') {
    throw "Asset package version '$Version' must contain three numeric segments without leading zeros (for example 1.0.0)."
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

$allPackageIds = @(
    'unidic',
    'jmdict',
    'pitch-accent',
    'ocr-core',
    'tts-voicevox-nemo',
    'ocr-vertical-ndlocr'
)

$selectedIds = if ($OnlyPackages -and $OnlyPackages.Count -gt 0) {
    $expanded = @($OnlyPackages | ForEach-Object { $_ -split ',' } | ForEach-Object { $_.Trim() } | Where-Object { $_ })
    foreach ($id in $expanded) {
        if ($allPackageIds -notcontains $id) {
            throw "Unknown asset package id '$id'. Valid IDs: $($allPackageIds -join ', ')"
        }
    }
    $expanded
}
else {
    $allPackageIds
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
        [scriptblock]$Populate
    )
    $zipName = "$PackageId-$Version.zip"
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
    Write-Host ("Built {0} ({1:N2} MiB, sha256={2})" -f $zipName, ($item.Length / 1MB), $sha256)

    $msBase = $ModelScopeBaseUrl.TrimEnd('/') + '/'
    $ghBase = $GitHubReleasesBaseUrl.TrimEnd('/') + '/'
    return [ordered]@{
        id = $PackageId
        releases = @(
            [ordered]@{
                formatVersion = 1
                version = $Version
                sha256 = $sha256
                sizeBytes = [int64]$item.Length
                urls = @(
                    "$msBase$zipName",
                    "$ghBase$zipName"
                )
            }
        )
    }
}

$appAssetsDir = Join-Path $RepositoryRoot 'src\KotobaSenpai.App\Assets'
$licensesDir = Join-Path $appAssetsDir 'Licenses'
$dictDir = Join-Path $appAssetsDir 'Dictionary'
$modelsDir = Join-Path $RepositoryRoot 'src\KotobaSenpai.Platform.Windows\Models'

$catalogPackages = @()

foreach ($id in $selectedIds) {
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

                $catalogPackages += New-PackageZip -PackageId $id -Populate {
                    param($archive)
                    Add-ZipDirectoryEntries -Archive $archive -SourceDir $dicRoot -EntryPrefix ''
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

            $catalogPackages += New-PackageZip -PackageId $id -Populate {
                param($archive)
                Add-ZipFileEntry -Archive $archive -SourcePath $db -EntryName 'jmdict.db'
                Add-ZipFileEntry -Archive $archive -SourcePath $notice -EntryName 'JMdict-NOTICE.txt'
                Add-ZipFileEntry -Archive $archive -SourcePath $license -EntryName 'JMdict-LICENSE.txt'
            }
        }
        'pitch-accent' {
            $db = Join-Path $dictDir 'pitch-accent.db'
            $notice = Join-Path $dictDir 'Kanjium-NOTICE.txt'
            $license = Join-Path $dictDir 'Kanjium-LICENSE.txt'
            $modelDir = Join-Path $modelsDir 'pitch-accent'
            $onnx = Join-Path $modelDir 'pitch-accent.onnx'
            $vocab = Join-Path $modelDir 'vocab.json'
            $config = Join-Path $modelDir 'model_config.json'
            foreach ($pair in @(
                @($db, 'pitch-accent.db'),
                @($notice, 'Kanjium-NOTICE.txt'),
                @($license, 'Kanjium-LICENSE.txt'),
                @($onnx, 'pitch-accent.onnx'),
                @($vocab, 'vocab.json'),
                @($config, 'model_config.json')
            )) {
                Assert-FileExists $pair[0] "pitch-accent ($($pair[1]))"
            }

            $catalogPackages += New-PackageZip -PackageId $id -Populate {
                param($archive)
                Add-ZipFileEntry -Archive $archive -SourcePath $db -EntryName 'pitch-accent.db'
                Add-ZipFileEntry -Archive $archive -SourcePath $notice -EntryName 'Kanjium-NOTICE.txt'
                Add-ZipFileEntry -Archive $archive -SourcePath $license -EntryName 'Kanjium-LICENSE.txt'
                Add-ZipFileEntry -Archive $archive -SourcePath $onnx -EntryName 'pitch-accent.onnx'
                Add-ZipFileEntry -Archive $archive -SourcePath $vocab -EntryName 'vocab.json'
                Add-ZipFileEntry -Archive $archive -SourcePath $config -EntryName 'model_config.json'
            }
        }
        'ocr-core' {
            $meikiDet = Join-Path $modelsDir 'meiki.text.detect.v0.1.960x544.onnx'
            $meikiRec = Join-Path $modelsDir 'meiki.text.rec.v0.960x32.onnx'
            $ppModel = Join-Path $modelsDir 'ppocrv5_mobile_rec.onnx'
            $ppDict = Join-Path $modelsDir 'ppocrv5_dict.txt'
            $lgpl = Join-Path $licensesDir 'LGPL-3.0.txt'
            $apache = Join-Path $licensesDir 'Apache-2.0.txt'
            foreach ($pair in @(
                @($meikiDet, 'meiki.text.detect.v0.1.960x544.onnx'),
                @($meikiRec, 'meiki.text.rec.v0.960x32.onnx'),
                @($ppModel, 'ppocrv5_mobile_rec.onnx'),
                @($ppDict, 'ppocrv5_dict.txt'),
                @($lgpl, 'LGPL-3.0.txt'),
                @($apache, 'Apache-2.0.txt')
            )) {
                Assert-FileExists $pair[0] "ocr-core ($($pair[1]))"
            }

            $catalogPackages += New-PackageZip -PackageId $id -Populate {
                param($archive)
                Add-ZipFileEntry -Archive $archive -SourcePath $meikiDet -EntryName 'meiki.text.detect.v0.1.960x544.onnx'
                Add-ZipFileEntry -Archive $archive -SourcePath $meikiRec -EntryName 'meiki.text.rec.v0.960x32.onnx'
                Add-ZipFileEntry -Archive $archive -SourcePath $ppModel -EntryName 'ppocrv5_mobile_rec.onnx'
                Add-ZipFileEntry -Archive $archive -SourcePath $ppDict -EntryName 'ppocrv5_dict.txt'
                Add-ZipFileEntry -Archive $archive -SourcePath $lgpl -EntryName 'LGPL-3.0.txt'
                Add-ZipFileEntry -Archive $archive -SourcePath $apache -EntryName 'Apache-2.0.txt'
            }
        }
        'tts-voicevox-nemo' {
            $ttsDir = Join-Path $modelsDir 'tts'
            $vvm = Join-Path $ttsDir 'n0.vvm'
            $dicDir = Join-Path $ttsDir 'open_jtalk_dic_utf_8-1.11'
            $sysDic = Join-Path $dicDir 'sys.dic'
            $terms = Join-Path $ttsDir 'VOICEVOX-ONNXRUNTIME-TERMS.txt'
            Assert-FileExists $vvm 'tts-voicevox-nemo (n0.vvm)'
            Assert-FileExists $sysDic 'tts-voicevox-nemo (open_jtalk_dic_utf_8-1.11/sys.dic)'
            Assert-FileExists $terms 'tts-voicevox-nemo (VOICEVOX-ONNXRUNTIME-TERMS.txt)'

            $catalogPackages += New-PackageZip -PackageId $id -Populate {
                param($archive)
                Add-ZipFileEntry -Archive $archive -SourcePath $vvm -EntryName 'n0.vvm'
                Add-ZipDirectoryEntries -Archive $archive -SourceDir $dicDir -EntryPrefix 'open_jtalk_dic_utf_8-1.11' `
                    -ExcludedFileNames @('voicevox_core.dll', 'voicevox_onnxruntime.dll')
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
                $catalogPackages += New-PackageZip -PackageId $id -Populate {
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

$catalog = [ordered]@{
    schemaVersion = 1
    generatedAtUtc = [DateTimeOffset]::UtcNow.ToString('o')
    packages = $catalogPackages
}

$catalogPath = Join-Path $OutputDirectory 'catalog.json'
$catalogJson = $catalog | ConvertTo-Json -Depth 10
[System.IO.File]::WriteAllText($catalogPath, $catalogJson, (New-Object System.Text.UTF8Encoding($false)))
Write-Output "Asset catalog written: $catalogPath ($($catalogPackages.Count) package(s))"
