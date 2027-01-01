using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using KotobaSenpai.Core.Assets;
using KotobaSenpai.Core.Errors;
using KotobaSenpai.Platform.Windows.Updates;

namespace KotobaSenpai.Platform.Windows.Assets;

/// <summary>
/// Fetches the remote asset catalog across ModelScope and GitHub Releases, verifies its detached
/// ECDSA P-256 signature fail-closed, persists verified cache atomically, and falls back gracefully offline.
/// </summary>
public sealed class RemoteAssetCatalogSource : IAssetCatalogSource
{
    private static readonly TimeSpan DefaultRequestTimeout = TimeSpan.FromSeconds(15);

    private readonly HttpClient _httpClient;
    private readonly string _cacheDirectory;
    private readonly string _cachePath;
    private readonly string _cacheSignaturePath;
    private readonly UpdateSignatureVerifier _signatureVerifier;
    private readonly IReadOnlyList<string>? _catalogUrls;
    private readonly Func<string?> _catalogUrlOverride;
    private readonly AssetCatalog _fallbackCatalog;
    private readonly TimeSpan _requestTimeout;
    private readonly object _gate = new();
    private readonly object _cacheGate = new();

    private AssetCatalog? _currentCatalog;

    public RemoteAssetCatalogSource(HttpClient httpClient, string cacheDirectory)
        : this(httpClient, cacheDirectory, signatureVerifier: null)
    {
    }

    internal RemoteAssetCatalogSource(
        HttpClient httpClient,
        string cacheDirectory,
        UpdateSignatureVerifier? signatureVerifier,
        IReadOnlyList<string>? catalogUrls = null,
        Func<string?>? catalogUrlOverride = null,
        AssetCatalog? fallbackCatalog = null,
        TimeSpan? requestTimeout = null)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        ArgumentException.ThrowIfNullOrWhiteSpace(cacheDirectory);
        _cacheDirectory = Path.GetFullPath(cacheDirectory);
        _cachePath = Path.Combine(_cacheDirectory, AssetCatalogDefaults.CatalogCacheFileName);
        _cacheSignaturePath = Path.Combine(_cacheDirectory, AssetCatalogDefaults.CatalogCacheSignatureFileName);
        _signatureVerifier = signatureVerifier ?? UpdateSignatureVerifier.Default;
        _catalogUrls = catalogUrls;
        _catalogUrlOverride = catalogUrlOverride ?? (() => Environment.GetEnvironmentVariable(AssetCatalogDefaults.CatalogUrlEnvironmentVariable));
        _fallbackCatalog = fallbackCatalog ?? AssetCatalogDefaults.CreateFallbackCatalog();
        _requestTimeout = requestTimeout ?? DefaultRequestTimeout;
    }

    public AssetCatalog? CachedOrFallbackCatalog
    {
        get
        {
            lock (_gate)
            {
                if (_currentCatalog is not null)
                    return _currentCatalog;
            }

            return TryLoadVerifiedCache() ?? _fallbackCatalog;
        }
    }

    public async Task<AssetCatalog> GetCatalogAsync(
        bool forceRefresh = false,
        bool throwOnSignatureError = false,
        CancellationToken cancellationToken = default)
    {
        if (!forceRefresh)
        {
            lock (_gate)
            {
                if (_currentCatalog is not null)
                    return _currentCatalog;
            }
        }

        var candidates = ResolveCandidateUrls();
        var sawSignatureFailure = false;
        Exception? lastSignatureException = null;

        foreach (var candidateUrl in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!AssetCatalogDefaults.IsAllowedUrl(candidateUrl, out var catalogUri) || catalogUri is null)
                continue;

            var signatureUri = BuildSignatureUri(catalogUri);
            byte[] payloadBytes;
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(_requestTimeout);
            try
            {
                payloadBytes = await DownloadBoundedBytesAsync(
                    catalogUri, AssetCatalogDefaults.MaxCatalogFileBytes, timeoutCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception)
            {
                continue;
            }

            string signatureJson;
            try
            {
                var sigBytes = await DownloadBoundedBytesAsync(
                    signatureUri, UpdateSignatureVerifier.MaxSignatureFileBytes, timeoutCts.Token).ConfigureAwait(false);
                signatureJson = Encoding.UTF8.GetString(sigBytes);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (HttpRequestException exception) when (
                exception.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone)
            {
                sawSignatureFailure = true;
                lastSignatureException = exception;
                continue;
            }
            catch (InvalidDataException exception)
            {
                sawSignatureFailure = true;
                lastSignatureException = exception;
                continue;
            }
            catch (Exception)
            {
                continue;
            }

            try
            {
                _signatureVerifier.VerifyDetachedPayloadSignature(
                    payloadBytes, signatureJson, AssetCatalogDefaults.DomainPrefix);
            }
            catch (CryptographicException exception)
            {
                sawSignatureFailure = true;
                lastSignatureException = exception;
                continue;
            }

            var catalog = TryDeserializeCatalog(payloadBytes);
            if (catalog is null)
            {
                sawSignatureFailure = true;
                lastSignatureException = new InvalidDataException("The signed asset catalog JSON is invalid or uses an unsupported schema version.");
                continue;
            }

            TryPersistVerifiedCache(payloadBytes, signatureJson);
            lock (_gate)
            {
                _currentCatalog = catalog;
            }
            return catalog;
        }

        if (throwOnSignatureError && sawSignatureFailure)
        {
            throw new AssetException(
                ErrorCodes.AssetCatalogSignatureInvalid,
                "The remote asset catalog signature verification failed.",
                lastSignatureException);
        }

        var cached = TryLoadVerifiedCache();
        if (cached is not null)
        {
            lock (_gate)
            {
                _currentCatalog = cached;
            }
            return cached;
        }

        return _fallbackCatalog;
    }

    private IReadOnlyList<string> ResolveCandidateUrls()
    {
        var envOverride = _catalogUrlOverride();
        if (!string.IsNullOrWhiteSpace(envOverride))
            return [envOverride.Trim()];

        return _catalogUrls ?? AssetCatalogDefaults.GetDefaultCatalogUrls();
    }

    private static Uri BuildSignatureUri(Uri catalogUri)
    {
        var builder = new UriBuilder(catalogUri);
        builder.Path += ".sig";
        return builder.Uri;
    }

    private async Task<byte[]> DownloadBoundedBytesAsync(
        Uri uri,
        long maxBytes,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        if (_httpClient.DefaultRequestHeaders.UserAgent.Count == 0)
            request.Headers.UserAgent.Add(AssetCatalogDefaults.DefaultUserAgent);

        using var response = await _httpClient.SendAsync(
            request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        if (response.Content.Headers.ContentLength is long contentLength && contentLength > maxBytes)
            throw new InvalidDataException($"Response from '{uri}' exceeds maximum allowed size of {maxBytes} bytes.");

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var memory = new MemoryStream();
        var buffer = new byte[16 * 1024];
        while (true)
        {
            var read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (read == 0)
                break;

            if (memory.Length + read > maxBytes)
                throw new InvalidDataException($"Response from '{uri}' exceeds maximum allowed size of {maxBytes} bytes.");

            memory.Write(buffer, 0, read);
        }

        return memory.ToArray();
    }

    private static AssetCatalog? TryDeserializeCatalog(byte[] payloadBytes)
    {
        try
        {
            var catalog = JsonSerializer.Deserialize<AssetCatalog>(payloadBytes, AssetCatalogDefaults.JsonOptions);
            if (catalog is null
                || catalog.SchemaVersion != AssetCatalogRegistry.CurrentSchemaVersion
                || catalog.Packages is null)
            {
                return null;
            }

            return catalog;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private AssetCatalog? TryLoadVerifiedCache()
    {
        lock (_cacheGate)
        {
            try
            {
                if (!File.Exists(_cachePath) || !File.Exists(_cacheSignaturePath))
                    return null;

                var payloadBytes = File.ReadAllBytes(_cachePath);
                if (payloadBytes.Length > AssetCatalogDefaults.MaxCatalogFileBytes)
                    return null;

                var signatureJson = File.ReadAllText(_cacheSignaturePath, Encoding.UTF8);
                _signatureVerifier.VerifyDetachedPayloadSignature(
                    payloadBytes, signatureJson, AssetCatalogDefaults.DomainPrefix);

                return TryDeserializeCatalog(payloadBytes);
            }
            catch (Exception)
            {
                return null;
            }
        }
    }

    private void TryPersistVerifiedCache(byte[] payloadBytes, string signatureJson)
    {
        lock (_cacheGate)
        {
            try
            {
                Directory.CreateDirectory(_cacheDirectory);
                AtomicWriteFile(_cachePath, payloadBytes);
                AtomicWriteFile(_cacheSignaturePath, Encoding.UTF8.GetBytes(signatureJson));
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    private static void AtomicWriteFile(string destinationPath, byte[] bytes)
    {
        var tempPath = $"{destinationPath}.tmp-{Guid.NewGuid():N}";
        try
        {
            File.WriteAllBytes(tempPath, bytes);
            File.Move(tempPath, destinationPath, overwrite: true);
        }
        catch
        {
            try
            {
                if (File.Exists(tempPath))
                    File.Delete(tempPath);
            }
            catch (IOException)
            {
            }
            throw;
        }
    }
}
