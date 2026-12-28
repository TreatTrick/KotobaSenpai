#requires -Version 7.0
<#
.SYNOPSIS
Generates an offline ECDSA P-256 signing key pair for KotobaSenpai auto-update verification.

.DESCRIPTION
Writes the PKCS#8 private key PEM to a path outside the repository root, prints the 16-character keyId
and SubjectPublicKeyInfo public key PEM snippet to embed into UpdateTrustPolicy.Production.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$PrivateKeyOut,
    [switch]$Force
)

$ErrorActionPreference = 'Stop'

$repositoryRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..')).TrimEnd([IO.Path]::DirectorySeparatorChar) + [IO.Path]::DirectorySeparatorChar
$resolvedOut = [IO.Path]::GetFullPath($PrivateKeyOut)
if ($resolvedOut.StartsWith($repositoryRoot, [StringComparison]::OrdinalIgnoreCase)) {
    throw "Refusing to write the private signing key inside the repository root: $resolvedOut"
}
if ((Test-Path -LiteralPath $resolvedOut) -and -not $Force) {
    throw "Refusing to overwrite existing key file without -Force: $resolvedOut"
}

$parentDir = [IO.Path]::GetDirectoryName($resolvedOut)
if (-not [string]::IsNullOrWhiteSpace($parentDir)) {
    New-Item -ItemType Directory -Path $parentDir -Force | Out-Null
}

$ecdsa = [Security.Cryptography.ECDsa]::Create([Security.Cryptography.ECCurve]::CreateFromFriendlyName('nistP256'))
try {
    $privatePem = $ecdsa.ExportPkcs8PrivateKeyPem()
    $publicSpki = $ecdsa.ExportSubjectPublicKeyInfo()
    $publicPem = $ecdsa.ExportSubjectPublicKeyInfoPem()
    $keyId = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($publicSpki)).ToLowerInvariant().Substring(0, 16)

    [IO.File]::WriteAllText($resolvedOut, $privatePem, [Text.UTF8Encoding]::new($false))

    Write-Output "Private key written to: $resolvedOut"
    Write-Output "Keep this file offline and never commit it to source control."
    Write-Output ""
    Write-Output "KeyId: $keyId"
    Write-Output "Embed this public key in src/KotobaSenpai.Platform.Windows/Updates/UpdateSignatureVerifier.cs (UpdateTrustPolicy.Production):"
    Write-Output $publicPem
}
finally {
    $ecdsa.Dispose()
}
