#requires -Version 7.0
<#
.SYNOPSIS
Builds (optional), validates, publishes, and verifies KotobaSenpai modular asset packages across
GitHub Releases and ModelScope Git LFS.

.DESCRIPTION
Enforces fail-closed security guards:
  - Never publishes releases to the main application repository (TreatTrick/KotobaSenpai).
  - Parses pinned ECDSA P-256 production public key(s) directly from UpdateSignatureVerifier.cs.
  - Verifies catalog.json against catalog.json.sig using the domain-separated prefix
    "kotobasenpai-asset-catalog-v1\n" before publishing and after publishing.
  - Uploads archive ZIPs before catalog.json/catalog.json.sig on GitHub Releases.
  - Uses ephemeral oauth2 Git tokens for ModelScope LFS pushes, masks secrets in GitHub Actions,
    redacts tokens from all output/errors, and verifies LFS tracking and byte-exact catalog blobs.
  - Runs live HTTP HEAD (200, Content-Length, Accept-Ranges) and Range GET (206, ZIP magic 504B0304)
    checks on every mirror URL referenced by catalog.json.
#>
[CmdletBinding()]
param(
    [ValidateSet('All', 'GitHub', 'ModelScope', 'VerifyOnly')]
    [string]$Target = 'All',

    [ValidateSet('All', 'GitHub', 'ModelScope')]
    [string]$VerifyMirrors,

    [string]$AssetsDirectory,
    [string]$ManifestPath = (Join-Path $PSScriptRoot 'asset-packages.json'),
    [string[]]$OnlyPackages,
    [string]$Version,
    [string]$BaseCatalogPath,
    [switch]$Build,
    [string]$SigningKeyPath,
    [string]$GitHubRepository = 'TreatTrick/KotobaSenpai-Assets',
    [string]$GitHubReleaseTag = 'assets-v1',
    [string]$ModelScopeDataset = 'TreatTrick/KotobaSenpai-Assets',
    [string]$ModelScopeBranch = 'master',
    [string]$ModelScopeWorkingDirectory,
    [switch]$PruneUnreferencedArchives,
    [switch]$SkipVerify,
    [string]$FetchBaseCatalogTo,
    [string]$GhExecutable = 'gh',
    [string]$RepositoryRoot
)

$ErrorActionPreference = 'Stop'
$utf8NoBom = [Text.UTF8Encoding]::new($false)
$domainPrefix = "kotobasenpai-asset-catalog-v1`n"
$signatureFormat = 'kotobasenpai-update-sig-v1'
$signatureAlgorithm = 'ecdsa-p256-sha256'
$maxSignatureBytes = 16 * 1024
$userAgentHeader = 'KotobaSenpai/1.5.0'
$zipMagicHex = '504B0304'

if (-not $PSBoundParameters.ContainsKey('VerifyMirrors') -or [string]::IsNullOrWhiteSpace($VerifyMirrors)) {
    $VerifyMirrors = switch ($Target) {
        'GitHub' { 'GitHub' }
        'ModelScope' { 'ModelScope' }
        default { 'All' }
    }
}

if (-not $RepositoryRoot) {
    $RepositoryRoot = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
}
else {
    $RepositoryRoot = (Resolve-Path -LiteralPath $RepositoryRoot).Path
}

if (-not $AssetsDirectory) {
    $AssetsDirectory = Join-Path $RepositoryRoot 'artifacts\assets'
}
$AssetsDirectory = [IO.Path]::GetFullPath($AssetsDirectory)

if (-not $ModelScopeWorkingDirectory) {
    $ModelScopeWorkingDirectory = Join-Path $RepositoryRoot 'artifacts\modelscope-upload'
}
$ModelScopeWorkingDirectory = [IO.Path]::GetFullPath($ModelScopeWorkingDirectory)

# Fail-closed guard: normalize and validate GitHubRepository and ModelScopeDataset, and never target the main app repo.
$normalizedGitHubRepo = $GitHubRepository.Trim()
foreach ($prefix in @('https://github.com/', 'http://github.com/', 'git@github.com:')) {
    if ($normalizedGitHubRepo.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase)) {
        $normalizedGitHubRepo = $normalizedGitHubRepo.Substring($prefix.Length)
        break
    }
}
$normalizedGitHubRepo = $normalizedGitHubRepo.Trim().Trim('/')
if ($normalizedGitHubRepo.EndsWith('.git', [StringComparison]::OrdinalIgnoreCase)) {
    $normalizedGitHubRepo = $normalizedGitHubRepo.Substring(0, $normalizedGitHubRepo.Length - 4)
}
$normalizedGitHubRepo = $normalizedGitHubRepo.Trim().Trim('/')
if ($normalizedGitHubRepo -notmatch '^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$') {
    throw "Invalid GitHubRepository '$GitHubRepository'. Expected 'owner/repo'."
}
if ([string]::Equals($normalizedGitHubRepo, 'TreatTrick/KotobaSenpai', [StringComparison]::OrdinalIgnoreCase)) {
    throw "Refusing to publish asset releases to main repository '$GitHubRepository'. Asset releases must target the dedicated assets repository (e.g. 'TreatTrick/KotobaSenpai-Assets') so /releases/latest is never overwritten."
}

$normalizedModelScopeDataset = $ModelScopeDataset.Trim().Trim('/')
if ($normalizedModelScopeDataset -notmatch '^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$') {
    throw "Invalid ModelScopeDataset '$ModelScopeDataset'. Expected 'owner/dataset'."
}
$ModelScopeDataset = $normalizedModelScopeDataset

$script:SecretsToRedact = New-Object System.Collections.Generic.List[string]

function Register-Secret {
    param([string]$Secret)
    if ([string]::IsNullOrEmpty($Secret)) {
        return
    }
    if (-not $script:SecretsToRedact.Contains($Secret)) {
        $script:SecretsToRedact.Add($Secret)
    }
    if ($env:GITHUB_ACTIONS -eq 'true') {
        Write-Host "::add-mask::$Secret"
    }
}

function Redact-Secrets {
    param([string]$Text)
    if ([string]::IsNullOrEmpty($Text)) {
        return $Text
    }
    $result = $Text
    foreach ($secret in $script:SecretsToRedact) {
        if (-not [string]::IsNullOrEmpty($secret)) {
            $result = $result.Replace($secret, '***')
        }
    }
    return $result
}

function Get-Sha256Hex {
    param([byte[]]$Bytes)
    return [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($Bytes)).ToLowerInvariant()
}

function Get-FileSha256Hex {
    param([string]$Path)
    return (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant()
}

function Read-TrustedPublicKeysFromSource {
    param([string]$RepoRoot)
    $verifierPath = Join-Path $RepoRoot 'src\KotobaSenpai.Platform.Windows\Updates\UpdateSignatureVerifier.cs'
    if (-not (Test-Path -LiteralPath $verifierPath -PathType Leaf)) {
        throw "Trusted signing key source file not found: $verifierPath"
    }
    $source = [IO.File]::ReadAllText($verifierPath, $utf8NoBom)
    $prodMatch = [regex]::Match($source, 'public\s+static\s+UpdateTrustPolicy\s+Production\s*\{[\s\S]*?new\s+HashSet<string>')
    if (-not $prodMatch.Success) {
        throw "Could not locate UpdateTrustPolicy.Production block in '$verifierPath'."
    }
    $block = $prodMatch.Value
    $entryMatches = [regex]::Matches($block, '\["([0-9a-fA-F]+)"\]\s*=\s*"""([\s\S]*?)"""')
    $keys = [Collections.Generic.Dictionary[string, string]]::new([StringComparer]::Ordinal)
    foreach ($m in $entryMatches) {
        $keyId = $m.Groups[1].Value.Trim()
        $rawPem = $m.Groups[2].Value
        $lines = @($rawPem -split "`r?`n" | ForEach-Object { $_.Trim() } | Where-Object { $_ })
        $pem = ($lines -join "`n") + "`n"

        # Sanity-check that the parsed PEM matches its declared keyId.
        $ecdsa = [Security.Cryptography.ECDsa]::Create()
        try {
            $ecdsa.ImportFromPem($pem)
            $spki = $ecdsa.ExportSubjectPublicKeyInfo()
            $computedKeyId = (Get-Sha256Hex -Bytes $spki).Substring(0, 16)
            if (-not [string]::Equals($computedKeyId, $keyId, [StringComparison]::Ordinal)) {
                throw "Pinned public key id mismatch in UpdateSignatureVerifier.cs: declared '$keyId', computed '$computedKeyId'."
            }
        }
        finally {
            $ecdsa.Dispose()
        }
        $keys[$keyId] = $pem
    }

    if ($keys.Count -eq 0) {
        throw "No pinned public keys parsed from UpdateTrustPolicy.Production in '$verifierPath'."
    }
    return $keys
}

function Verify-CatalogSignature {
    param(
        [byte[]]$CatalogBytes,
        [string]$SignatureJson,
        [System.Collections.Generic.IDictionary[string, string]]$TrustedKeys,
        [string]$Label = 'catalog.json'
    )
    if ($null -eq $CatalogBytes -or $CatalogBytes.Length -eq 0) {
        throw "Signature verification failed for $Label : catalog payload is empty."
    }
    if ([string]::IsNullOrWhiteSpace($SignatureJson) -or $utf8NoBom.GetByteCount($SignatureJson) -gt $maxSignatureBytes) {
        throw "Signature verification failed for $Label : signature JSON is empty or exceeds $maxSignatureBytes bytes."
    }

    try {
        $envelope = $SignatureJson | ConvertFrom-Json -ErrorAction Stop
    }
    catch {
        throw "Signature verification failed for $Label : invalid signature JSON ($($_.Exception.Message))."
    }

    $format = [string]$envelope.format
    $algorithm = [string]$envelope.algorithm
    $keyId = [string]$envelope.keyId
    $sigBase64 = [string]$envelope.signature

    if ($format -ne $signatureFormat -or $algorithm -ne $signatureAlgorithm -or [string]::IsNullOrWhiteSpace($keyId) -or [string]::IsNullOrWhiteSpace($sigBase64)) {
        throw "Signature verification failed for $Label : envelope missing required fields or unsupported format/algorithm."
    }
    if (-not $TrustedKeys.ContainsKey($keyId)) {
        throw "Signature verification failed for $Label : keyId '$keyId' is not pinned in UpdateTrustPolicy.Production."
    }

    try {
        $sigBytes = [Convert]::FromBase64String($sigBase64)
    }
    catch {
        throw "Signature verification failed for $Label : signature is not valid Base64."
    }

    $prefixBytes = $utf8NoBom.GetBytes($domainPrefix)
    $payloadBytes = [byte[]]::new($prefixBytes.Length + $CatalogBytes.Length)
    [Buffer]::BlockCopy($prefixBytes, 0, $payloadBytes, 0, $prefixBytes.Length)
    [Buffer]::BlockCopy($CatalogBytes, 0, $payloadBytes, $prefixBytes.Length, $CatalogBytes.Length)

    $ecdsa = [Security.Cryptography.ECDsa]::Create()
    try {
        $ecdsa.ImportFromPem([string]$TrustedKeys[$keyId])
        $ok = $ecdsa.VerifyData(
            $payloadBytes,
            $sigBytes,
            [Security.Cryptography.HashAlgorithmName]::SHA256,
            [Security.Cryptography.DSASignatureFormat]::IeeeP1363FixedFieldConcatenation)
        if (-not $ok) {
            throw "Signature verification failed for $Label : ECDSA P-256 signature did not verify."
        }
    }
    finally {
        $ecdsa.Dispose()
    }
}

function New-AssetHttpClient {
    $handler = [Net.Http.SocketsHttpHandler]::new()
    $handler.AllowAutoRedirect = $true
    $handler.AutomaticDecompression = [Net.DecompressionMethods]::None
    $handler.ConnectTimeout = [TimeSpan]::FromSeconds(15)
    $client = [Net.Http.HttpClient]::new($handler, $true)
    $client.Timeout = [TimeSpan]::FromSeconds(60)
    $client.DefaultRequestHeaders.UserAgent.ParseAdd($userAgentHeader)
    return $client
}

function Invoke-WithRetry {
    param(
        [string]$Description,
        [int]$MaxAttempts = 3,
        [int]$DelaySeconds = 3,
        [scriptblock]$Action
    )
    for ($attempt = 1; $attempt -le $MaxAttempts; $attempt++) {
        try {
            return & $Action
        }
        catch {
            if ($attempt -ge $MaxAttempts) {
                throw
            }
            $msg = Redact-Secrets $_.Exception.Message
            Write-Warning "$Description failed (attempt $attempt/$MaxAttempts): $msg. Retrying in ${DelaySeconds}s..."
            Start-Sleep -Seconds $DelaySeconds
        }
    }
}

function Get-UrlBytes {
    param(
        [Net.Http.HttpClient]$HttpClient,
        [string]$Url,
        [string]$Label
    )
    return Invoke-WithRetry -Description "GET $Label" -Action {
        $response = $HttpClient.GetAsync($Url).GetAwaiter().GetResult()
        try {
            if (-not $response.IsSuccessStatusCode) {
                throw "HTTP $([int]$response.StatusCode) ($($response.ReasonPhrase)) from '$Url'."
            }
            return ,$response.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult()
        }
        finally {
            $response.Dispose()
        }
    }
}

function Get-MirrorBaseUrls {
    $ghBase = "https://github.com/$normalizedGitHubRepo/releases/download/$GitHubReleaseTag/"
    $msBase = "https://modelscope.cn/datasets/$ModelScopeDataset/resolve/$ModelScopeBranch/"
    return [ordered]@{
        GitHub = $ghBase
        ModelScope = $msBase
    }
}

function Fetch-VerifiedLiveCatalog {
    param(
        [Net.Http.HttpClient]$HttpClient,
        [System.Collections.Generic.IDictionary[string, string]]$TrustedKeys,
        [string[]]$MirrorOrder = @('GitHub', 'ModelScope')
    )
    $mirrorBases = Get-MirrorBaseUrls
    $errors = New-Object System.Collections.Generic.List[string]
    foreach ($mirrorName in $MirrorOrder) {
        $baseUrl = $mirrorBases[$mirrorName]
        $catalogUrl = "${baseUrl}catalog.json"
        $sigUrl = "${baseUrl}catalog.json.sig"
        try {
            Write-Host "Fetching live catalog from $mirrorName ($catalogUrl)..."
            $catalogBytes = Get-UrlBytes -HttpClient $HttpClient -Url $catalogUrl -Label "$mirrorName catalog.json"
            $sigBytes = Get-UrlBytes -HttpClient $HttpClient -Url $sigUrl -Label "$mirrorName catalog.json.sig"
            $sigJson = $utf8NoBom.GetString($sigBytes)
            Verify-CatalogSignature -CatalogBytes $catalogBytes -SignatureJson $sigJson -TrustedKeys $TrustedKeys -Label "$mirrorName live catalog.json"
            return [ordered]@{
                Mirror = $mirrorName
                CatalogBytes = $catalogBytes
                SignatureBytes = $sigBytes
                SignatureJson = $sigJson
            }
        }
        catch {
            $msg = Redact-Secrets $_.Exception.Message
            $errors.Add("${mirrorName}: $msg")
            Write-Warning "Failed to fetch verified live catalog from $mirrorName : $msg"
        }
    }
    throw "Could not fetch a validly signed live catalog.json from any mirror ($($errors -join ' | '))."
}

function Test-UrlMatchesMirror {
    param([string]$Url, [string]$MirrorName)
    $uri = [Uri]$Url
    if ($MirrorName -eq 'GitHub') {
        return $uri.Host.Equals('github.com', [StringComparison]::OrdinalIgnoreCase) -or
               $uri.Host.EndsWith('.github.com', [StringComparison]::OrdinalIgnoreCase)
    }
    return $uri.Host.Equals('modelscope.cn', [StringComparison]::OrdinalIgnoreCase) -or
           $uri.Host.EndsWith('.modelscope.cn', [StringComparison]::OrdinalIgnoreCase)
}

function Get-ArchiveFileNameFromUrl {
    param([string]$Url)
    $uri = [Uri]$Url
    return [IO.Path]::GetFileName($uri.AbsolutePath)
}

function Get-AllReferencedArchiveNames {
    param($CatalogObject)
    $names = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($pkg in $CatalogObject.packages) {
        foreach ($rel in $pkg.releases) {
            foreach ($url in $rel.urls) {
                $name = Get-ArchiveFileNameFromUrl -Url ([string]$url)
                if ($name.EndsWith('.zip', [StringComparison]::OrdinalIgnoreCase)) {
                    [void]$names.Add($name)
                }
            }
        }
    }
    return $names
}

function Get-LocalCatalogReferencedArchives {
    param($CatalogObject, [string]$Directory)
    $referencedNames = Get-AllReferencedArchiveNames -CatalogObject $CatalogObject
    $found = [ordered]@{}
    foreach ($pkg in $CatalogObject.packages) {
        foreach ($rel in $pkg.releases) {
            $expectedSize = [int64]$rel.sizeBytes
            $expectedSha = ([string]$rel.sha256).ToLowerInvariant()
            $zipNames = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
            foreach ($url in $rel.urls) {
                $name = Get-ArchiveFileNameFromUrl -Url ([string]$url)
                if ($name.EndsWith('.zip', [StringComparison]::OrdinalIgnoreCase)) {
                    [void]$zipNames.Add($name)
                }
            }
            foreach ($name in $zipNames) {
                if (-not $referencedNames.Contains($name)) {
                    continue
                }
                $fullPath = Join-Path $Directory $name
                if (Test-Path -LiteralPath $fullPath -PathType Leaf) {
                    $found[$name] = [ordered]@{
                        Path = $fullPath
                        SizeBytes = $expectedSize
                        Sha256 = $expectedSha
                    }
                }
            }
        }
    }
    return $found
}

function Compare-AssetVersion {
    param([string]$Left, [string]$Right)
    $leftParts = @($Left.Trim() -split '\.')
    $rightParts = @($Right.Trim() -split '\.')
    $max = [Math]::Max($leftParts.Count, $rightParts.Count)
    for ($i = 0; $i -lt $max; $i++) {
        $l = if ($i -lt $leftParts.Count) { $leftParts[$i] } else { '0' }
        $r = if ($i -lt $rightParts.Count) { $rightParts[$i] } else { '0' }
        $li = [Numerics.BigInteger]::Zero
        $ri = [Numerics.BigInteger]::Zero
        $lIsNum = [Numerics.BigInteger]::TryParse($l, [Globalization.NumberStyles]::None, [Globalization.CultureInfo]::InvariantCulture, [ref]$li)
        $rIsNum = [Numerics.BigInteger]::TryParse($r, [Globalization.NumberStyles]::None, [Globalization.CultureInfo]::InvariantCulture, [ref]$ri)
        if ($lIsNum -and $rIsNum) {
            $cmp = $li.CompareTo($ri)
        }
        else {
            $cmp = [string]::CompareOrdinal($l, $r)
        }
        if ($cmp -ne 0) {
            return $cmp
        }
    }
    return 0
}

function Expand-PackageIdList {
    param([string[]]$RawList)
    $result = New-Object System.Collections.Generic.List[string]
    if (-not $RawList) {
        return $result.ToArray()
    }
    foreach ($item in $RawList) {
        foreach ($part in ($item -split ',')) {
            $trimmed = $part.Trim()
            if ($trimmed -and -not $result.Contains($trimmed)) {
                $result.Add($trimmed)
            }
        }
    }
    return $result.ToArray()
}

function Validate-LocalAssets {
    param(
        [string]$Directory,
        [System.Collections.Generic.IDictionary[string, string]]$TrustedKeys,
        [string]$ManifestFile,
        [string[]]$RequestedOnlyPackages,
        [switch]$RequireAllManifestPackages
    )
    $catalogPath = Join-Path $Directory 'catalog.json'
    $sigPath = Join-Path $Directory 'catalog.json.sig'
    if (-not (Test-Path -LiteralPath $catalogPath -PathType Leaf)) {
        throw "Local catalog.json missing at '$catalogPath'."
    }
    if (-not (Test-Path -LiteralPath $sigPath -PathType Leaf)) {
        throw "Local catalog.json.sig missing at '$sigPath'."
    }

    $catalogBytes = [IO.File]::ReadAllBytes($catalogPath)
    $sigBytes = [IO.File]::ReadAllBytes($sigPath)
    $sigJson = $utf8NoBom.GetString($sigBytes)
    Verify-CatalogSignature -CatalogBytes $catalogBytes -SignatureJson $sigJson -TrustedKeys $TrustedKeys -Label $catalogPath

    $catalogObj = $utf8NoBom.GetString($catalogBytes) | ConvertFrom-Json -ErrorAction Stop
    if ([int]$catalogObj.schemaVersion -ne 1) {
        throw "Unsupported catalog schemaVersion '$($catalogObj.schemaVersion)'; expected 1."
    }
    if (-not $catalogObj.packages -or @($catalogObj.packages).Count -eq 0) {
        throw "catalog.json contains no packages."
    }

    $manifestById = [Collections.Generic.Dictionary[string, object]]::new([StringComparer]::Ordinal)
    if (Test-Path -LiteralPath $ManifestFile -PathType Leaf) {
        $manifestObj = Get-Content -LiteralPath $ManifestFile -Raw -Encoding UTF8 | ConvertFrom-Json -ErrorAction Stop
        foreach ($entry in $manifestObj.packages) {
            $manifestById[[string]$entry.id] = $entry
        }
    }
    elseif ($RequireAllManifestPackages) {
        throw "Manifest file not found: $ManifestFile"
    }

    $catalogById = [Collections.Generic.Dictionary[string, object]]::new([StringComparer]::Ordinal)
    foreach ($pkg in $catalogObj.packages) {
        $catalogById[[string]$pkg.id] = $pkg
    }

    if ($RequireAllManifestPackages) {
        foreach ($id in $manifestById.Keys) {
            if (-not $catalogById.ContainsKey($id)) {
                throw "Local catalog.json is missing manifest package '$id'."
            }
        }
    }

    $localArchives = Get-LocalCatalogReferencedArchives -CatalogObject $catalogObj -Directory $Directory
    foreach ($name in $localArchives.Keys) {
        $info = $localArchives[$name]
        $item = Get-Item -LiteralPath $info.Path
        if ([int64]$item.Length -ne [int64]$info.SizeBytes) {
            throw "Local archive size mismatch for '$name': actual $($item.Length) bytes, catalog expects $($info.SizeBytes) bytes."
        }
        $actualSha = Get-FileSha256Hex -Path $info.Path
        if ($actualSha -ne $info.Sha256) {
            throw "Local archive SHA-256 mismatch for '$name': actual $actualSha, catalog expects $($info.Sha256)."
        }
        Write-Host ("Validated local archive {0} ({1:N2} MiB, sha256 OK)" -f $name, ($item.Length / 1MB))
    }

    # Fail closed on missing local ZIP archives for the packages being published.
    $requestedIds = @(Expand-PackageIdList -RawList $RequestedOnlyPackages)
    if ($requestedIds.Count -gt 0) {
        foreach ($id in $requestedIds) {
            if (-not $catalogById.ContainsKey($id)) {
                throw "Requested package '$id' is not present in local catalog.json."
            }
            $pkg = $catalogById[$id]
            $hasArchive = $false
            foreach ($rel in $pkg.releases) {
                foreach ($url in $rel.urls) {
                    $name = Get-ArchiveFileNameFromUrl -Url ([string]$url)
                    if ($name.EndsWith('.zip', [StringComparison]::OrdinalIgnoreCase) -and $localArchives.Contains($name)) {
                        $hasArchive = $true
                        break
                    }
                }
                if ($hasArchive) { break }
            }
            if (-not $hasArchive) {
                throw "Local archive missing for requested package '$id' in '$Directory'."
            }
        }
    }
    else {
        foreach ($pkg in $catalogObj.packages) {
            $id = [string]$pkg.id
            $targetFormatVersion = if ($manifestById.ContainsKey($id)) { [int]$manifestById[$id].formatVersion } else { 0 }
            $candidates = @($pkg.releases | Where-Object {
                $targetFormatVersion -eq 0 -or [int]$_.formatVersion -eq $targetFormatVersion
            })
            if ($candidates.Count -eq 0) {
                throw "Local catalog.json has no release for package '$id' matching formatVersion $targetFormatVersion."
            }
            $latest = $candidates[0]
            foreach ($cand in $candidates) {
                if ((Compare-AssetVersion -Left ([string]$cand.version) -Right ([string]$latest.version)) -gt 0) {
                    $latest = $cand
                }
            }
            $hasLatestArchive = $false
            foreach ($url in $latest.urls) {
                $name = Get-ArchiveFileNameFromUrl -Url ([string]$url)
                if ($name.EndsWith('.zip', [StringComparison]::OrdinalIgnoreCase) -and $localArchives.Contains($name)) {
                    $hasLatestArchive = $true
                    break
                }
            }
            if (-not $hasLatestArchive) {
                throw "Local archive missing for latest release of package '$id' (formatVersion=$($latest.formatVersion), version=$($latest.version)) in '$Directory'."
            }
        }
    }

    return [ordered]@{
        CatalogPath = $catalogPath
        SigPath = $sigPath
        CatalogBytes = $catalogBytes
        SigBytes = $sigBytes
        CatalogObject = $catalogObj
        LocalArchives = $localArchives
    }
}

function Invoke-ExternalCommand {
    param(
        [string]$FilePath,
        [string[]]$Arguments,
        [string]$WorkingDirectory,
        [string]$Label
    )
    $psi = [Diagnostics.ProcessStartInfo]::new()
    $psi.FileName = $FilePath
    $psi.UseShellExecute = $false
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    $psi.CreateNoWindow = $true
    if ($WorkingDirectory) {
        $psi.WorkingDirectory = $WorkingDirectory
    }
    foreach ($arg in $Arguments) {
        $psi.ArgumentList.Add($arg)
    }

    $process = [Diagnostics.Process]::Start($psi)
    if ($null -eq $process) {
        throw "Failed to start '$FilePath' for $Label."
    }
    $stdoutTask = $process.StandardOutput.ReadToEndAsync()
    $stderrTask = $process.StandardError.ReadToEndAsync()
    $process.WaitForExit()
    $stdout = Redact-Secrets ($stdoutTask.GetAwaiter().GetResult())
    $stderr = Redact-Secrets ($stderrTask.GetAwaiter().GetResult())

    if ($process.ExitCode -ne 0) {
        $detail = (@($stdout.Trim(), $stderr.Trim()) | Where-Object { $_ }) -join "`n"
        throw "$Label failed with exit code $($process.ExitCode).`n$detail"
    }
    return $stdout
}

function Get-GitBlobBytes {
    param(
        [string]$WorkingDirectory,
        [string]$Spec
    )
    $psi = [Diagnostics.ProcessStartInfo]::new()
    $psi.FileName = 'git'
    $psi.WorkingDirectory = $WorkingDirectory
    $psi.UseShellExecute = $false
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    $psi.CreateNoWindow = $true
    $psi.ArgumentList.Add('cat-file')
    $psi.ArgumentList.Add('blob')
    $psi.ArgumentList.Add($Spec)

    $process = [Diagnostics.Process]::Start($psi)
    if ($null -eq $process) {
        throw "Failed to start git cat-file for '$Spec'."
    }
    $ms = [IO.MemoryStream]::new()
    try {
        $stderrTask = $process.StandardError.ReadToEndAsync()
        $process.StandardOutput.BaseStream.CopyTo($ms)
        $process.WaitForExit()
        $stderr = Redact-Secrets ($stderrTask.GetAwaiter().GetResult())
        if ($process.ExitCode -ne 0) {
            throw "git cat-file blob $Spec failed ($($process.ExitCode)): $stderr"
        }
        return ,$ms.ToArray()
    }
    finally {
        $ms.Dispose()
    }
}

function Publish-ToGitHub {
    param($LocalBundle)
    Write-Host "==> Publishing to GitHub Releases ($normalizedGitHubRepo @ $GitHubReleaseTag)"

    # Verify or create the release (never create the repository implicitly).
    $viewOutput = (& $GhExecutable release view $GitHubReleaseTag -R $normalizedGitHubRepo --json tagName 2>&1 | Out-String).Trim()
    if ($LASTEXITCODE -ne 0) {
        if ($viewOutput -match '(?i)(release not found|\bHTTP\s+404\b|\b404\b)') {
            Write-Host "Release '$GitHubReleaseTag' not found on '$normalizedGitHubRepo'; creating it..."
            & $GhExecutable release create $GitHubReleaseTag -R $normalizedGitHubRepo --title "KotobaSenpai Assets ($GitHubReleaseTag)" --notes "Modular asset packages for KotobaSenpai."
            if ($LASTEXITCODE -ne 0) {
                throw "Failed to create GitHub release '$GitHubReleaseTag' on '$normalizedGitHubRepo' (exit $LASTEXITCODE)."
            }
        }
        else {
            throw "Failed to inspect GitHub release '$GitHubReleaseTag' on '$normalizedGitHubRepo' (exit $LASTEXITCODE): $(Redact-Secrets $viewOutput)"
        }
    }

    # Upload ZIP archives FIRST so live clients never see a catalog referencing missing archives.
    $zipPaths = @($LocalBundle.LocalArchives.Values | ForEach-Object { $_.Path })
    if ($zipPaths.Count -gt 0) {
        Write-Host "Uploading $($zipPaths.Count) archive(s) to GitHub Releases..."
        & $GhExecutable release upload $GitHubReleaseTag @zipPaths -R $normalizedGitHubRepo --clobber
        if ($LASTEXITCODE -ne 0) {
            throw "Failed to upload ZIP archives to GitHub release '$GitHubReleaseTag' (exit $LASTEXITCODE)."
        }
    }

    # Upload signed catalog LAST.
    Write-Host "Uploading catalog.json and catalog.json.sig to GitHub Releases..."
    & $GhExecutable release upload $GitHubReleaseTag $LocalBundle.CatalogPath $LocalBundle.SigPath -R $normalizedGitHubRepo --clobber
    if ($LASTEXITCODE -ne 0) {
        throw "Failed to upload catalog.json/catalog.json.sig to GitHub release '$GitHubReleaseTag' (exit $LASTEXITCODE)."
    }

    if ($PruneUnreferencedArchives) {
        $referenced = Get-AllReferencedArchiveNames -CatalogObject $LocalBundle.CatalogObject
        $assetsJson = & $GhExecutable release view $GitHubReleaseTag -R $normalizedGitHubRepo --json assets
        if ($LASTEXITCODE -ne 0) {
            throw "Failed to list release assets on '$normalizedGitHubRepo' for pruning (exit $LASTEXITCODE)."
        }
        $assetsObj = $assetsJson | ConvertFrom-Json -ErrorAction Stop
        foreach ($asset in $assetsObj.assets) {
            $name = [string]$asset.name
            if ($name.EndsWith('.zip', [StringComparison]::OrdinalIgnoreCase) -and -not $referenced.Contains($name)) {
                Write-Host "Pruning unreferenced GitHub release asset: $name"
                & $GhExecutable release delete-asset $GitHubReleaseTag $name -R $normalizedGitHubRepo --yes
                if ($LASTEXITCODE -ne 0) {
                    throw "Failed to prune unreferenced GitHub release asset '$name' (exit $LASTEXITCODE)."
                }
            }
        }
    }

    Write-Host "GitHub Releases publish complete."
}

function Publish-ToModelScope {
    param(
        $LocalBundle,
        [Net.Http.HttpClient]$HttpClient
    )
    Write-Host "==> Publishing to ModelScope Git LFS ($ModelScopeDataset @ $ModelScopeBranch)"

    $sdkToken = $null
    $gitToken = $null
    $escapedGitToken = $null
    $previousGitTerminalPrompt = $env:GIT_TERMINAL_PROMPT
    $previousGcmInteractive = $env:GCM_INTERACTIVE

    try {
        $sdkToken = if (-not [string]::IsNullOrWhiteSpace($env:MODELSCOPE_SDK_TOKEN)) {
            $env:MODELSCOPE_SDK_TOKEN.Trim()
        }
        elseif (-not [string]::IsNullOrWhiteSpace($env:MODELSCOPE_API_TOKEN)) {
            $env:MODELSCOPE_API_TOKEN.Trim()
        }
        else {
            ''
        }

        if ([string]::IsNullOrWhiteSpace($sdkToken)) {
            if ($env:GITHUB_ACTIONS -ne 'true' -and -not $env:CI) {
                $secure = Read-Host -Prompt 'Paste ModelScope SDK Token' -AsSecureString
                $bstr = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($secure)
                try {
                    $sdkToken = [Runtime.InteropServices.Marshal]::PtrToStringBSTR($bstr).Trim()
                }
                finally {
                    [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($bstr)
                }
            }
            if ([string]::IsNullOrWhiteSpace($sdkToken)) {
                throw 'ModelScope SDK token is required. Set MODELSCOPE_SDK_TOKEN (or MODELSCOPE_API_TOKEN) and retry.'
            }
        }

        Register-Secret $sdkToken

        # Exchange SDK token for ephemeral Git access token.
        $loginBody = (@{ AccessToken = $sdkToken } | ConvertTo-Json -Compress)
        $loginContent = [Net.Http.StringContent]::new($loginBody, $utf8NoBom, 'application/json')
        try {
            $loginResponse = $HttpClient.PostAsync('https://www.modelscope.cn/api/v1/login', $loginContent).GetAwaiter().GetResult()
            try {
                $rawBody = $loginResponse.Content.ReadAsStringAsync().GetAwaiter().GetResult()
                if (-not $loginResponse.IsSuccessStatusCode) {
                    throw "ModelScope login API returned HTTP $([int]$loginResponse.StatusCode)."
                }
                $loginObj = $rawBody | ConvertFrom-Json -ErrorAction Stop
                $gitToken = ([string]$loginObj.Data.AccessToken).Trim()
            }
            finally {
                $loginResponse.Dispose()
            }
        }
        finally {
            $loginContent.Dispose()
        }

        if ([string]::IsNullOrWhiteSpace($gitToken)) {
            throw 'ModelScope login API did not return Data.AccessToken.'
        }
        Register-Secret $gitToken
        $escapedGitToken = [Uri]::EscapeDataString($gitToken)
        Register-Secret $escapedGitToken

        $cleanRemoteUrl = "https://www.modelscope.cn/datasets/$ModelScopeDataset.git"
        $authRemoteUrl = "https://oauth2:$escapedGitToken@www.modelscope.cn/datasets/$ModelScopeDataset.git"

        $env:GIT_TERMINAL_PROMPT = '0'
        $env:GCM_INTERACTIVE = 'never'

        $needClone = $true
        if (Test-Path -LiteralPath (Join-Path $ModelScopeWorkingDirectory '.git')) {
            try {
                $existingRemote = (Invoke-ExternalCommand -FilePath 'git' -Arguments @('remote', 'get-url', 'origin') -WorkingDirectory $ModelScopeWorkingDirectory -Label 'git remote get-url').Trim()
                if ([string]::Equals($existingRemote.TrimEnd('/'), $cleanRemoteUrl.TrimEnd('/'), [StringComparison]::OrdinalIgnoreCase)) {
                    $needClone = $false
                }
            }
            catch {
                $needClone = $true
            }
        }

        if ($needClone) {
            if (Test-Path -LiteralPath $ModelScopeWorkingDirectory) {
                Remove-Item -LiteralPath $ModelScopeWorkingDirectory -Recurse -Force
            }
            New-Item -ItemType Directory -Path $ModelScopeWorkingDirectory -Force | Out-Null
            Write-Host "Initializing ModelScope dataset checkout '$ModelScopeDataset'..."
            $null = Invoke-ExternalCommand -FilePath 'git' -Arguments @('init') -WorkingDirectory $ModelScopeWorkingDirectory -Label 'git init (ModelScope)'
            $null = Invoke-ExternalCommand -FilePath 'git' -Arguments @('remote', 'add', 'origin', $cleanRemoteUrl) -WorkingDirectory $ModelScopeWorkingDirectory -Label 'git remote add origin'
            $null = Invoke-ExternalCommand -FilePath 'git' -Arguments @('-c', 'credential.helper=', 'fetch', $authRemoteUrl, $ModelScopeBranch) -WorkingDirectory $ModelScopeWorkingDirectory -Label 'git fetch (ModelScope)'
            $null = Invoke-ExternalCommand -FilePath 'git' -Arguments @('checkout', '-B', $ModelScopeBranch, 'FETCH_HEAD') -WorkingDirectory $ModelScopeWorkingDirectory -Label 'git checkout (ModelScope)'
        }
        else {
            Write-Host "Updating existing ModelScope checkout at '$ModelScopeWorkingDirectory'..."
            $null = Invoke-ExternalCommand -FilePath 'git' -Arguments @('-c', 'credential.helper=', 'fetch', $authRemoteUrl, "+refs/heads/${ModelScopeBranch}:refs/remotes/origin/${ModelScopeBranch}") -WorkingDirectory $ModelScopeWorkingDirectory -Label 'git fetch (ModelScope)'
            $null = Invoke-ExternalCommand -FilePath 'git' -Arguments @('checkout', '-B', $ModelScopeBranch, "origin/$ModelScopeBranch") -WorkingDirectory $ModelScopeWorkingDirectory -Label 'git checkout'
            $null = Invoke-ExternalCommand -FilePath 'git' -Arguments @('clean', '-fd') -WorkingDirectory $ModelScopeWorkingDirectory -Label 'git clean'
        }

        $null = Invoke-ExternalCommand -FilePath 'git' -Arguments @('lfs', 'install', '--local') -WorkingDirectory $ModelScopeWorkingDirectory -Label 'git lfs install'

        # Ensure required .gitattributes rules exist without rewriting unrelated entries.
        $gitAttributesPath = Join-Path $ModelScopeWorkingDirectory '.gitattributes'
        $requiredLines = @(
            '*.zip filter=lfs diff=lfs merge=lfs -text',
            'catalog.json !filter !diff !merge -text',
            'catalog.json.sig !filter !diff !merge -text'
        )
        $existingContent = if (Test-Path -LiteralPath $gitAttributesPath -PathType Leaf) {
            [IO.File]::ReadAllText($gitAttributesPath, $utf8NoBom)
        }
        else {
            ''
        }
        $existingLines = @($existingContent -split "`r?`n" | ForEach-Object { $_.Trim() } | Where-Object { $_ })
        $mergedLines = New-Object System.Collections.Generic.List[string]
        foreach ($line in $existingLines) {
            $mergedLines.Add($line)
        }
        $attrChanged = $false
        foreach ($req in $requiredLines) {
            if (-not $mergedLines.Contains($req)) {
                $mergedLines.Add($req)
                $attrChanged = $true
            }
        }
        if ($attrChanged -or -not (Test-Path -LiteralPath $gitAttributesPath -PathType Leaf)) {
            [IO.File]::WriteAllText($gitAttributesPath, (($mergedLines -join "`n") + "`n"), $utf8NoBom)
        }

        # Verify git check-attr attributes for catalog files and *.zip.
        $attrOutput = Invoke-ExternalCommand -FilePath 'git' -Arguments @('check-attr', 'filter', 'text', '--', 'catalog.json', 'catalog.json.sig', 'verify-sample.zip') -WorkingDirectory $ModelScopeWorkingDirectory -Label 'git check-attr'
        foreach ($check in @(
            @{ Pattern = 'catalog\.json:\s+filter:\s+unspecified'; Desc = 'catalog.json filter must be unspecified' },
            @{ Pattern = 'catalog\.json:\s+text:\s+unset'; Desc = 'catalog.json text must be unset' },
            @{ Pattern = 'catalog\.json\.sig:\s+filter:\s+unspecified'; Desc = 'catalog.json.sig filter must be unspecified' },
            @{ Pattern = 'catalog\.json\.sig:\s+text:\s+unset'; Desc = 'catalog.json.sig text must be unset' },
            @{ Pattern = 'verify-sample\.zip:\s+filter:\s+lfs'; Desc = '*.zip filter must be lfs' }
        )) {
            if ($attrOutput -notmatch $check.Pattern) {
                throw "Git attribute check failed ($($check.Desc)). Output:`n$attrOutput"
            }
        }

        # Copy archives + catalog files.
        $filesToStage = New-Object System.Collections.Generic.List[string]
        $filesToStage.Add('.gitattributes')
        foreach ($name in $LocalBundle.LocalArchives.Keys) {
            $src = $LocalBundle.LocalArchives[$name].Path
            $dst = Join-Path $ModelScopeWorkingDirectory $name
            Copy-Item -LiteralPath $src -Destination $dst -Force
            $filesToStage.Add($name)
        }
        Copy-Item -LiteralPath $LocalBundle.CatalogPath -Destination (Join-Path $ModelScopeWorkingDirectory 'catalog.json') -Force
        Copy-Item -LiteralPath $LocalBundle.SigPath -Destination (Join-Path $ModelScopeWorkingDirectory 'catalog.json.sig') -Force
        $filesToStage.Add('catalog.json')
        $filesToStage.Add('catalog.json.sig')

        if ($PruneUnreferencedArchives) {
            $referenced = Get-AllReferencedArchiveNames -CatalogObject $LocalBundle.CatalogObject
            $trackedRaw = Invoke-ExternalCommand -FilePath 'git' -Arguments @('ls-files') -WorkingDirectory $ModelScopeWorkingDirectory -Label 'git ls-files'
            foreach ($tracked in ($trackedRaw -split "`r?`n")) {
                $t = $tracked.Trim()
                if ($t.EndsWith('.zip', [StringComparison]::OrdinalIgnoreCase) -and -not $referenced.Contains([IO.Path]::GetFileName($t))) {
                    Write-Host "Pruning unreferenced ModelScope archive: $t"
                    $null = Invoke-ExternalCommand -FilePath 'git' -Arguments @('rm', '--', $t) -WorkingDirectory $ModelScopeWorkingDirectory -Label "git rm $t"
                }
            }
        }

        $stageArgs = @('add', '--') + $filesToStage.ToArray()
        $null = Invoke-ExternalCommand -FilePath 'git' -Arguments $stageArgs -WorkingDirectory $ModelScopeWorkingDirectory -Label 'git add'

        # Check whether anything actually changed.
        & git -C $ModelScopeWorkingDirectory diff --cached --quiet
        if ($LASTEXITCODE -eq 0) {
            Write-Host 'No ModelScope changes to push.'
            return
        }
        if ($LASTEXITCODE -ne 1) {
            throw "git diff --cached --quiet failed with exit code $LASTEXITCODE."
        }

        # Ensure repo-local git identity exists.
        $existingName = ''
        try { $existingName = (Invoke-ExternalCommand -FilePath 'git' -Arguments @('config', '--get', 'user.name') -WorkingDirectory $ModelScopeWorkingDirectory -Label 'git config user.name').Trim() } catch { }
        if ([string]::IsNullOrWhiteSpace($existingName)) {
            $null = Invoke-ExternalCommand -FilePath 'git' -Arguments @('config', 'user.name', 'KotobaSenpai Release Bot') -WorkingDirectory $ModelScopeWorkingDirectory -Label 'git config user.name'
        }
        $existingEmail = ''
        try { $existingEmail = (Invoke-ExternalCommand -FilePath 'git' -Arguments @('config', '--get', 'user.email') -WorkingDirectory $ModelScopeWorkingDirectory -Label 'git config user.email').Trim() } catch { }
        if ([string]::IsNullOrWhiteSpace($existingEmail)) {
            $null = Invoke-ExternalCommand -FilePath 'git' -Arguments @('config', 'user.email', 'release-bot@kotobasenpai.com') -WorkingDirectory $ModelScopeWorkingDirectory -Label 'git config user.email'
        }

        $commitMsg = if ($OnlyPackages -and $OnlyPackages.Count -gt 0) {
            "Update asset packages ($($OnlyPackages -join ', '))"
        }
        else {
            'Update KotobaSenpai modular asset packages'
        }
        $null = Invoke-ExternalCommand -FilePath 'git' -Arguments @('commit', '-m', $commitMsg) -WorkingDirectory $ModelScopeWorkingDirectory -Label 'git commit'

        # Verify committed catalog blobs match local files byte-for-byte.
        $headCatalogBytes = Get-GitBlobBytes -WorkingDirectory $ModelScopeWorkingDirectory -Spec 'HEAD:catalog.json'
        $headSigBytes = Get-GitBlobBytes -WorkingDirectory $ModelScopeWorkingDirectory -Spec 'HEAD:catalog.json.sig'
        if ((Get-Sha256Hex $headCatalogBytes) -ne (Get-Sha256Hex $LocalBundle.CatalogBytes)) {
            throw 'Committed HEAD:catalog.json does not match local catalog.json byte-for-byte.'
        }
        if ((Get-Sha256Hex $headSigBytes) -ne (Get-Sha256Hex $LocalBundle.SigBytes)) {
            throw 'Committed HEAD:catalog.json.sig does not match local catalog.json.sig byte-for-byte.'
        }

        # Verify every copied .zip is tracked by Git LFS.
        $lfsListRaw = Invoke-ExternalCommand -FilePath 'git' -Arguments @('lfs', 'ls-files', '--name-only') -WorkingDirectory $ModelScopeWorkingDirectory -Label 'git lfs ls-files'
        $lfsSet = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
        foreach ($line in ($lfsListRaw -split "`r?`n")) {
            $entry = $line.Trim()
            if ($entry) { [void]$lfsSet.Add([IO.Path]::GetFileName($entry)) }
        }
        foreach ($name in $LocalBundle.LocalArchives.Keys) {
            if (-not $lfsSet.Contains($name)) {
                throw "Archive '$name' is NOT tracked by Git LFS after commit."
            }
        }

        Write-Host "Pushing commit to ModelScope ($ModelScopeDataset @ $ModelScopeBranch)..."
        $null = Invoke-ExternalCommand -FilePath 'git' -Arguments @('-c', 'credential.helper=', 'push', $authRemoteUrl, "HEAD:refs/heads/$ModelScopeBranch") -WorkingDirectory $ModelScopeWorkingDirectory -Label 'git push (ModelScope)'
        Write-Host 'ModelScope Git LFS publish complete.'
    }
    finally {
        $sdkToken = $null
        $gitToken = $null
        $escapedGitToken = $null
        $env:GIT_TERMINAL_PROMPT = $previousGitTerminalPrompt
        $env:GCM_INTERACTIVE = $previousGcmInteractive
    }
}

function Verify-LiveMirror {
    param(
        [string]$MirrorName,
        [Net.Http.HttpClient]$HttpClient,
        [System.Collections.Generic.IDictionary[string, string]]$TrustedKeys,
        [string]$LocalDir
    )
    Write-Host "==> Verifying live mirror: $MirrorName"
    $live = Fetch-VerifiedLiveCatalog -HttpClient $HttpClient -TrustedKeys $TrustedKeys -MirrorOrder @($MirrorName)

    $localCatalogPath = Join-Path $LocalDir 'catalog.json'
    $localSigPath = Join-Path $LocalDir 'catalog.json.sig'
    if (Test-Path -LiteralPath $localCatalogPath -PathType Leaf) {
        $localCatalogSha = Get-FileSha256Hex -Path $localCatalogPath
        $liveCatalogSha = Get-Sha256Hex -Bytes $live.CatalogBytes
        if ($localCatalogSha -ne $liveCatalogSha) {
            throw "$MirrorName live catalog.json SHA-256 ($liveCatalogSha) does not match local catalog.json ($localCatalogSha)."
        }
        Write-Host "$MirrorName catalog.json matches local file byte-for-byte."
    }
    if (Test-Path -LiteralPath $localSigPath -PathType Leaf) {
        $localSigSha = Get-FileSha256Hex -Path $localSigPath
        $liveSigSha = Get-Sha256Hex -Bytes $live.SignatureBytes
        if ($localSigSha -ne $liveSigSha) {
            throw "$MirrorName live catalog.json.sig SHA-256 ($liveSigSha) does not match local catalog.json.sig ($localSigSha)."
        }
        Write-Host "$MirrorName catalog.json.sig matches local file byte-for-byte."
    }

    $catalogObj = $utf8NoBom.GetString($live.CatalogBytes) | ConvertFrom-Json -ErrorAction Stop
    $checkedUrls = 0
    foreach ($pkg in $catalogObj.packages) {
        foreach ($rel in $pkg.releases) {
            $expectedSize = [int64]$rel.sizeBytes
            $releaseMatchedMirror = $false
            foreach ($url in $rel.urls) {
                $urlStr = [string]$url
                if (-not (Test-UrlMatchesMirror -Url $urlStr -MirrorName $MirrorName)) {
                    continue
                }
                $releaseMatchedMirror = $true
                $checkedUrls++
                Invoke-WithRetry -Description "$MirrorName HEAD+Range $urlStr" -Action {
                    # 1. HEAD -> 200 OK, Content-Length, Accept-Ranges: bytes
                    $headReq = [Net.Http.HttpRequestMessage]::new([Net.Http.HttpMethod]::Head, $urlStr)
                    try {
                        $headResp = $HttpClient.SendAsync($headReq, [Net.Http.HttpCompletionOption]::ResponseHeadersRead).GetAwaiter().GetResult()
                        try {
                            if ([int]$headResp.StatusCode -ne 200) {
                                throw "HEAD '$urlStr' returned HTTP $([int]$headResp.StatusCode); expected 200."
                            }
                            $actualLength = $headResp.Content.Headers.ContentLength
                            if ($null -eq $actualLength -or [int64]$actualLength -ne $expectedSize) {
                                throw "HEAD '$urlStr' Content-Length '$actualLength' does not match catalog sizeBytes '$expectedSize'."
                            }
                            $acceptRanges = @($headResp.Headers.AcceptRanges)
                            if (-not ($acceptRanges | Where-Object { $_.Equals('bytes', [StringComparison]::OrdinalIgnoreCase) })) {
                                throw "HEAD '$urlStr' missing 'Accept-Ranges: bytes' header (got: $($acceptRanges -join ', '))."
                            }
                        }
                        finally {
                            $headResp.Dispose()
                        }
                    }
                    finally {
                        $headReq.Dispose()
                    }

                    # 2. Range GET bytes=0-3 -> 206 Partial Content + ZIP magic 504B0304
                    $rangeReq = [Net.Http.HttpRequestMessage]::new([Net.Http.HttpMethod]::Get, $urlStr)
                    $rangeReq.Headers.Range = [Net.Http.Headers.RangeHeaderValue]::new(0, 3)
                    try {
                        $rangeResp = $HttpClient.SendAsync($rangeReq, [Net.Http.HttpCompletionOption]::ResponseHeadersRead).GetAwaiter().GetResult()
                        try {
                            if ([int]$rangeResp.StatusCode -ne 206) {
                                throw "Range GET '$urlStr' returned HTTP $([int]$rangeResp.StatusCode); expected 206."
                            }
                            $magicBytes = $rangeResp.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult()
                            $magicHex = [Convert]::ToHexString($magicBytes)
                            if ($magicHex -ne $zipMagicHex) {
                                throw "Range GET '$urlStr' returned bytes '$magicHex'; expected ZIP magic '$zipMagicHex'."
                            }
                        }
                        finally {
                            $rangeResp.Dispose()
                        }
                    }
                    finally {
                        $rangeReq.Dispose()
                    }
                }
                Write-Host "  OK: $urlStr ($expectedSize bytes, Range 206, ZIP magic)"
            }
            if (-not $releaseMatchedMirror) {
                throw "Release '$($pkg.id)' (formatVersion=$($rel.formatVersion), version=$($rel.version)) has no URL matching mirror '$MirrorName' in live catalog.json."
            }
        }
    }

    if ($checkedUrls -eq 0) {
        throw "No release URLs matched mirror '$MirrorName' in live catalog.json."
    }
    Write-Host "$MirrorName live verification PASSED ($checkedUrls URL(s))."
}

$trustedKeys = Read-TrustedPublicKeysFromSource -RepoRoot $RepositoryRoot
$httpClient = New-AssetHttpClient
$tempBaseCatalog = $null

try {
    # Helper mode used by CI dry runs to fetch & verify live catalog without duplicating verification code.
    if ($FetchBaseCatalogTo) {
        $live = Fetch-VerifiedLiveCatalog -HttpClient $httpClient -TrustedKeys $trustedKeys
        $outFull = [IO.Path]::GetFullPath($FetchBaseCatalogTo)
        $outDir = [IO.Path]::GetDirectoryName($outFull)
        if ($outDir) {
            New-Item -ItemType Directory -Path $outDir -Force | Out-Null
        }
        [IO.File]::WriteAllBytes($outFull, $live.CatalogBytes)
        Write-Host "Verified live catalog from $($live.Mirror) written to '$outFull'."
        return
    }

    if ($Build) {
        if ([string]::IsNullOrWhiteSpace($SigningKeyPath) -or -not (Test-Path -LiteralPath $SigningKeyPath -PathType Leaf)) {
            throw '-SigningKeyPath pointing to an existing ECDSA P-256 PEM private key is required when -Build is specified.'
        }

        $effectiveBaseCatalog = $BaseCatalogPath
        if ($OnlyPackages -and $OnlyPackages.Count -gt 0 -and [string]::IsNullOrWhiteSpace($effectiveBaseCatalog)) {
            $live = Fetch-VerifiedLiveCatalog -HttpClient $httpClient -TrustedKeys $trustedKeys
            $tempBaseCatalog = Join-Path ([IO.Path]::GetTempPath()) ('ks-base-catalog-' + [guid]::NewGuid().ToString('N') + '.json')
            [IO.File]::WriteAllBytes($tempBaseCatalog, $live.CatalogBytes)
            $effectiveBaseCatalog = $tempBaseCatalog
            Write-Host "Fetched and verified base catalog from $($live.Mirror) for partial build merge."
        }

        $buildParams = @{
            ManifestPath = $ManifestPath
            OutputDirectory = $AssetsDirectory
            RepositoryRoot = $RepositoryRoot
            GitHubReleasesBaseUrl = "https://github.com/$normalizedGitHubRepo/releases/download/$GitHubReleaseTag/"
            ModelScopeBaseUrl = "https://modelscope.cn/datasets/$ModelScopeDataset/resolve/$ModelScopeBranch/"
        }
        if ($Version) { $buildParams['Version'] = $Version }
        if ($OnlyPackages -and $OnlyPackages.Count -gt 0) { $buildParams['OnlyPackages'] = $OnlyPackages }
        if ($effectiveBaseCatalog) { $buildParams['BaseCatalogPath'] = $effectiveBaseCatalog }

        $buildScript = Join-Path $PSScriptRoot 'Build-AssetPackages.ps1'
        & $buildScript @buildParams

        $signScript = Join-Path $PSScriptRoot 'Sign-AssetCatalog.ps1'
        & $signScript -CatalogPath (Join-Path $AssetsDirectory 'catalog.json') -PrivateKeyPath $SigningKeyPath
    }

    if ($Target -ne 'VerifyOnly') {
        $requireAll = -not ($OnlyPackages -and $OnlyPackages.Count -gt 0)
        $localBundle = Validate-LocalAssets -Directory $AssetsDirectory -TrustedKeys $trustedKeys -ManifestFile $ManifestPath -RequestedOnlyPackages $OnlyPackages -RequireAllManifestPackages:$requireAll

        if ($Target -in @('GitHub', 'All')) {
            Publish-ToGitHub -LocalBundle $localBundle
        }
        if ($Target -in @('ModelScope', 'All')) {
            Publish-ToModelScope -LocalBundle $localBundle -HttpClient $httpClient
        }
    }

    if (-not $SkipVerify -or $Target -eq 'VerifyOnly') {
        $mirrorsToCheck = switch ($VerifyMirrors) {
            'GitHub' { @('GitHub') }
            'ModelScope' { @('ModelScope') }
            default { @('GitHub', 'ModelScope') }
        }
        foreach ($mirror in $mirrorsToCheck) {
            Verify-LiveMirror -MirrorName $mirror -HttpClient $httpClient -TrustedKeys $trustedKeys -LocalDir $AssetsDirectory
        }
    }
}
finally {
    if ($tempBaseCatalog -and (Test-Path -LiteralPath $tempBaseCatalog -PathType Leaf)) {
        Remove-Item -LiteralPath $tempBaseCatalog -Force -ErrorAction SilentlyContinue
    }
    $httpClient.Dispose()
}
