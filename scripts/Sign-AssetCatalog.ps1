#requires -Version 7.0
<#
.SYNOPSIS
Signs a KotobaSenpai asset catalog.json and writes a detached ECDSA P-256 signature JSON (.sig).

.DESCRIPTION
Signs the UTF-8 domain prefix "kotobasenpai-asset-catalog-v1\n" concatenated with the raw UTF-8 bytes
of catalog.json, producing the kotobasenpai-update-sig-v1 envelope verified by
UpdateSignatureVerifier.VerifyDetachedPayloadSignature.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$CatalogPath,
    [Parameter(Mandatory)][string]$PrivateKeyPath,
    [string]$OutputPath
)

$ErrorActionPreference = 'Stop'

$resolvedCatalog = (Resolve-Path -LiteralPath $CatalogPath -ErrorAction Stop).Path
$resolvedKey = (Resolve-Path -LiteralPath $PrivateKeyPath -ErrorAction Stop).Path
if (-not $OutputPath) {
    $OutputPath = "$resolvedCatalog.sig"
}
$resolvedOutput = [IO.Path]::GetFullPath($OutputPath)

$utf8NoBom = [Text.UTF8Encoding]::new($false)
$domainPrefixBytes = $utf8NoBom.GetBytes("kotobasenpai-asset-catalog-v1`n")
$catalogBytes = [IO.File]::ReadAllBytes($resolvedCatalog)
$payloadBytes = [byte[]]::new($domainPrefixBytes.Length + $catalogBytes.Length)
[Buffer]::BlockCopy($domainPrefixBytes, 0, $payloadBytes, 0, $domainPrefixBytes.Length)
[Buffer]::BlockCopy($catalogBytes, 0, $payloadBytes, $domainPrefixBytes.Length, $catalogBytes.Length)

$privatePem = [IO.File]::ReadAllText($resolvedKey, $utf8NoBom)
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
            throw 'Self-verification of the generated detached catalog signature failed.'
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
    [IO.File]::WriteAllText($resolvedOutput, $json, $utf8NoBom)
    Write-Output "Detached asset catalog signature written: $resolvedOutput (keyId=$keyId)"
}
finally {
    $ecdsa.Dispose()
}
