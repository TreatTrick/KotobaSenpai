#requires -Version 7.0
<#
.SYNOPSIS
Signs a versioned KotobaSenpai Windows installer and writes a detached ECDSA P-256 signature JSON (.sig).

.DESCRIPTION
Produces the canonical kotobasenpai-update-sig-v1 JSON envelope verified by UpdateSignatureVerifier.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$InstallerPath,
    [Parameter(Mandatory)][string]$Version,
    [string]$Tag,
    [Parameter(Mandatory)][string]$PrivateKeyPath,
    [string]$OutputPath
)

$ErrorActionPreference = 'Stop'

if ($Version -notmatch '^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)$') {
    throw "Version must be three numeric segments without leading zeros, for example 1.2.0."
}
if (-not $Tag) {
    $Tag = "v$Version"
}
$expectedTag = $Tag.StartsWith('v') ? $Tag.Substring(1) : $Tag
if ($expectedTag -ne $Version) {
    throw "Tag '$Tag' does not match version '$Version'."
}

$resolvedInstaller = (Resolve-Path -LiteralPath $InstallerPath -ErrorAction Stop).Path
$resolvedKey = (Resolve-Path -LiteralPath $PrivateKeyPath -ErrorAction Stop).Path
if (-not $OutputPath) {
    $OutputPath = "$resolvedInstaller.sig"
}
$resolvedOutput = [IO.Path]::GetFullPath($OutputPath)

$expectedName = "KotobaSenpai-$Version-win-x64-Setup.exe"
$actualName = [IO.Path]::GetFileName($resolvedInstaller)
if ($actualName -ne $expectedName) {
    throw "Installer file name '$actualName' does not match expected versioned name '$expectedName'."
}

$installer = Get-Item -LiteralPath $resolvedInstaller
$sha256 = (Get-FileHash -LiteralPath $resolvedInstaller -Algorithm SHA256).Hash.ToLowerInvariant()
$payload = (@(
    'kotobasenpai-update-v1'
    "tag=$Tag"
    "version=$Version"
    "file=$expectedName"
    "size=$($installer.Length.ToString([Globalization.CultureInfo]::InvariantCulture))"
    "sha256=$sha256"
) -join "`n") + "`n"
$payloadBytes = [Text.UTF8Encoding]::new($false).GetBytes($payload)

$privatePem = [IO.File]::ReadAllText($resolvedKey, [Text.UTF8Encoding]::new($false))
$ecdsa = [Security.Cryptography.ECDsa]::Create()
try {
    $ecdsa.ImportFromPem($privatePem)
    $spki = $ecdsa.ExportSubjectPublicKeyInfo()
    $keyId = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($spki)).ToLowerInvariant().Substring(0, 16)
    $signatureBytes = $ecdsa.SignData(
        $payloadBytes,
        [Security.Cryptography.HashAlgorithmName]::SHA256,
        [Security.Cryptography.DSASignatureFormat]::IeeeP1363FixedFieldConcatenation)

    $verifier = [Security.Cryptography.ECDsa]::Create()
    try {
        $verifier.ImportFromPem($ecdsa.ExportSubjectPublicKeyInfoPem())
        if (-not $verifier.VerifyData(
            $payloadBytes,
            $signatureBytes,
            [Security.Cryptography.HashAlgorithmName]::SHA256,
            [Security.Cryptography.DSASignatureFormat]::IeeeP1363FixedFieldConcatenation)) {
            throw 'Self-verification of the generated detached signature failed.'
        }
    }
    finally {
        $verifier.Dispose()
    }

    $envelope = [ordered]@{
        format = 'kotobasenpai-update-sig-v1'
        algorithm = 'ecdsa-p256-sha256'
        keyId = $keyId
        signature = [Convert]::ToBase64String($signatureBytes)
    }
    $json = $envelope | ConvertTo-Json -Compress
    $outDir = [IO.Path]::GetDirectoryName($resolvedOutput)
    if (-not [string]::IsNullOrWhiteSpace($outDir)) {
        New-Item -ItemType Directory -Path $outDir -Force | Out-Null
    }
    [IO.File]::WriteAllText($resolvedOutput, $json, [Text.UTF8Encoding]::new($false))
    Write-Output "Detached update signature written: $resolvedOutput (keyId=$keyId)"
}
finally {
    $ecdsa.Dispose()
}
