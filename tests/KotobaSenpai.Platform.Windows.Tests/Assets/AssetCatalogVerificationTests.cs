using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using KotobaSenpai.Core.Assets;
using KotobaSenpai.Core.Errors;
using KotobaSenpai.Core.Updates;
using KotobaSenpai.Platform.Windows.Assets;
using KotobaSenpai.Platform.Windows.Updates;

namespace KotobaSenpai.Platform.Windows.Tests.Assets;

public sealed class AssetCatalogVerificationTests : IDisposable
{
    private readonly string _tempDir;
    private readonly ECDsa _trustedKey;
    private readonly ECDsa _untrustedKey;
    private readonly UpdateSignatureVerifier _verifier;

    public AssetCatalogVerificationTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"ks-cat-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);

        _trustedKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        _untrustedKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);

        var trustedKeyId = UpdateSignatureVerifier.ComputeKeyId(_trustedKey.ExportSubjectPublicKeyInfo());
        var policy = new UpdateTrustPolicy(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [trustedKeyId] = _trustedKey.ExportSubjectPublicKeyInfoPem(),
        });
        _verifier = new UpdateSignatureVerifier(policy);
    }

    public void Dispose()
    {
        _trustedKey.Dispose();
        _untrustedKey.Dispose();
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }

    [Fact]
    public async Task Valid_signed_catalog_is_verified_cached_and_returned()
    {
        var expected = CreateSampleCatalog("1.2.3");
        var payload = JsonSerializer.SerializeToUtf8Bytes(expected, AssetCatalogDefaults.JsonOptions);
        var signature = UpdateSignatureVerifier.CreateDetachedPayloadSignatureJson(
            payload, _trustedKey, AssetCatalogDefaults.DomainPrefix);

        var catalogUrl = "https://catalog.example.test/catalog.json";
        var responses = new Dictionary<string, (HttpStatusCode Status, byte[] Body)>(StringComparer.OrdinalIgnoreCase)
        {
            [catalogUrl] = (HttpStatusCode.OK, payload),
            [catalogUrl + ".sig"] = (HttpStatusCode.OK, Encoding.UTF8.GetBytes(signature)),
        };

        using var httpClient = new HttpClient(new StubHandler(responses));
        var source = new RemoteAssetCatalogSource(
            httpClient,
            _tempDir,
            _verifier,
            [catalogUrl],
            catalogUrlOverride: () => null);

        var loaded = await source.GetCatalogAsync(forceRefresh: true);
        Assert.Equal("1.2.3", loaded.Packages[0].Releases[0].Version);
        Assert.True(File.Exists(Path.Combine(_tempDir, AssetCatalogDefaults.CatalogCacheFileName)));
        Assert.True(File.Exists(Path.Combine(_tempDir, AssetCatalogDefaults.CatalogCacheSignatureFileName)));
    }

    [Fact]
    public async Task Tampered_catalog_is_rejected_and_preserves_verified_cache()
    {
        var goodCatalog = CreateSampleCatalog("1.2.0");
        var goodPayload = JsonSerializer.SerializeToUtf8Bytes(goodCatalog, AssetCatalogDefaults.JsonOptions);
        var goodSig = UpdateSignatureVerifier.CreateDetachedPayloadSignatureJson(
            goodPayload, _trustedKey, AssetCatalogDefaults.DomainPrefix);

        var catalogUrl = "https://catalog.example.test/catalog.json";
        var responses = new Dictionary<string, (HttpStatusCode Status, byte[] Body)>(StringComparer.OrdinalIgnoreCase)
        {
            [catalogUrl] = (HttpStatusCode.OK, goodPayload),
            [catalogUrl + ".sig"] = (HttpStatusCode.OK, Encoding.UTF8.GetBytes(goodSig)),
        };

        using var httpClient = new HttpClient(new StubHandler(responses));
        var source = new RemoteAssetCatalogSource(
            httpClient,
            _tempDir,
            _verifier,
            [catalogUrl],
            catalogUrlOverride: () => null);

        var initial = await source.GetCatalogAsync(forceRefresh: true);
        Assert.Equal("1.2.0", initial.Packages[0].Releases[0].Version);

        // Tamper with the remote payload while keeping the original signature.
        var tamperedPayload = JsonSerializer.SerializeToUtf8Bytes(
            CreateSampleCatalog("9.9.9"), AssetCatalogDefaults.JsonOptions);
        responses[catalogUrl] = (HttpStatusCode.OK, tamperedPayload);

        var ex = await Assert.ThrowsAsync<AssetException>(() =>
            source.GetCatalogAsync(forceRefresh: true, throwOnSignatureError: true));
        Assert.Equal(ErrorCodes.AssetCatalogSignatureInvalid, ex.ErrorCode);

        // Non-strict refresh falls back to the verified cache without overwriting it.
        var fallback = await source.GetCatalogAsync(forceRefresh: true, throwOnSignatureError: false);
        Assert.Equal("1.2.0", fallback.Packages[0].Releases[0].Version);
    }

    [Fact]
    public async Task Untrusted_key_and_missing_signature_are_rejected()
    {
        var catalog = CreateSampleCatalog("1.5.0");
        var payload = JsonSerializer.SerializeToUtf8Bytes(catalog, AssetCatalogDefaults.JsonOptions);
        var badSig = UpdateSignatureVerifier.CreateDetachedPayloadSignatureJson(
            payload, _untrustedKey, AssetCatalogDefaults.DomainPrefix);

        var catalogUrl = "https://catalog.example.test/catalog.json";
        var responses = new Dictionary<string, (HttpStatusCode Status, byte[] Body)>(StringComparer.OrdinalIgnoreCase)
        {
            [catalogUrl] = (HttpStatusCode.OK, payload),
            [catalogUrl + ".sig"] = (HttpStatusCode.OK, Encoding.UTF8.GetBytes(badSig)),
        };

        using var httpClient = new HttpClient(new StubHandler(responses));
        var source = new RemoteAssetCatalogSource(
            httpClient,
            _tempDir,
            _verifier,
            [catalogUrl],
            catalogUrlOverride: () => null);

        var ex = await Assert.ThrowsAsync<AssetException>(() =>
            source.GetCatalogAsync(forceRefresh: true, throwOnSignatureError: true));
        Assert.Equal(ErrorCodes.AssetCatalogSignatureInvalid, ex.ErrorCode);

        // Missing (404) signature must throw AssetCatalogSignatureInvalid in strict mode.
        responses[catalogUrl + ".sig"] = (HttpStatusCode.NotFound, []);
        var missingSigEx = await Assert.ThrowsAsync<AssetException>(() =>
            source.GetCatalogAsync(forceRefresh: true, throwOnSignatureError: true));
        Assert.Equal(ErrorCodes.AssetCatalogSignatureInvalid, missingSigEx.ErrorCode);

        // Missing signature returns fallback catalog without throwing when non-strict.
        var fallback = await source.GetCatalogAsync(forceRefresh: true, throwOnSignatureError: false);
        Assert.Equal(AssetCatalogRegistry.All.Count, fallback.Packages.Count);
    }

    [Fact]
    public async Task Catalog_url_override_takes_precedence_over_default_urls()
    {
        var overrideCatalog = CreateSampleCatalog("2.1.0");
        var payload = JsonSerializer.SerializeToUtf8Bytes(overrideCatalog, AssetCatalogDefaults.JsonOptions);
        var sig = UpdateSignatureVerifier.CreateDetachedPayloadSignatureJson(
            payload, _trustedKey, AssetCatalogDefaults.DomainPrefix);

        var overrideUrl = "http://127.0.0.1:49152/custom/catalog.json";
        var responses = new Dictionary<string, (HttpStatusCode Status, byte[] Body)>(StringComparer.OrdinalIgnoreCase)
        {
            [overrideUrl] = (HttpStatusCode.OK, payload),
            [overrideUrl + ".sig"] = (HttpStatusCode.OK, Encoding.UTF8.GetBytes(sig)),
        };

        using var httpClient = new HttpClient(new StubHandler(responses));
        var source = new RemoteAssetCatalogSource(
            httpClient,
            _tempDir,
            _verifier,
            ["https://unreachable.example.test/catalog.json"],
            catalogUrlOverride: () => overrideUrl);

        var loaded = await source.GetCatalogAsync(forceRefresh: true);
        Assert.Equal("2.1.0", loaded.Packages[0].Releases[0].Version);
    }

    [Fact]
    public void Domain_separation_prevents_replaying_app_update_signature_as_catalog()
    {
        var release = new AppRelease(
            "v1.5.0",
            new Version(1, 5, 0),
            "notes",
            new Uri("https://example.com/setup.exe"),
            1234,
            new string('a', 64));

        var updatePayload = UpdateSignatureVerifier.BuildSignedPayload(release);
        var updateSig = UpdateSignatureVerifier.CreateDetachedSignatureJson(release, _trustedKey);

        // Same key and envelope format, but verifying with catalog domain prefix must fail.
        Assert.Throws<CryptographicException>(() =>
            _verifier.VerifyDetachedPayloadSignature(updatePayload, updateSig, AssetCatalogDefaults.DomainPrefix));
    }

    [Fact]
    public async Task Offline_startup_falls_back_to_embedded_catalog_and_ignores_corrupt_cache()
    {
        File.WriteAllText(
            Path.Combine(_tempDir, AssetCatalogDefaults.CatalogCacheFileName),
            "{not valid json");
        File.WriteAllText(
            Path.Combine(_tempDir, AssetCatalogDefaults.CatalogCacheSignatureFileName),
            "{}");

        var fallbackCatalog = CreateSampleCatalog("1.0.1-fallback");
        using var httpClient = new HttpClient(new StubHandler(
            new Dictionary<string, (HttpStatusCode, byte[])>()));
        var source = new RemoteAssetCatalogSource(
            httpClient,
            _tempDir,
            _verifier,
            ["https://offline.example.test/catalog.json"],
            catalogUrlOverride: () => null,
            fallbackCatalog: fallbackCatalog);

        var result = await source.GetCatalogAsync(forceRefresh: true);
        Assert.Equal("1.0.1-fallback", result.Packages[0].Releases[0].Version);
    }

    [Fact]
    public void Allowed_url_policy_accepts_https_and_loopback_http_only()
    {
        Assert.True(AssetCatalogDefaults.IsAllowedUrl("https://modelscope.cn/a", out _));
        Assert.True(AssetCatalogDefaults.IsAllowedUrl("http://127.0.0.1:8080/catalog.json", out _));
        Assert.True(AssetCatalogDefaults.IsAllowedUrl("http://localhost:8080/catalog.json", out _));
        Assert.False(AssetCatalogDefaults.IsAllowedUrl("http://example.com/catalog.json", out _));
        Assert.False(AssetCatalogDefaults.IsAllowedUrl("file:///C:/catalog.json", out _));
        Assert.False(AssetCatalogDefaults.IsAllowedUrl("ftp://example.com/catalog.json", out _));
    }

    [Fact]
    public async Task Remote_catalog_fetch_sends_default_user_agent_header()
    {
        var expected = CreateSampleCatalog("1.0.0");
        var payload = JsonSerializer.SerializeToUtf8Bytes(expected, AssetCatalogDefaults.JsonOptions);
        var signature = UpdateSignatureVerifier.CreateDetachedPayloadSignatureJson(
            payload, _trustedKey, AssetCatalogDefaults.DomainPrefix);

        var catalogUrl = "https://catalog.example.test/catalog.json";
        var responses = new Dictionary<string, (HttpStatusCode Status, byte[] Body)>(StringComparer.OrdinalIgnoreCase)
        {
            [catalogUrl] = (HttpStatusCode.OK, payload),
            [catalogUrl + ".sig"] = (HttpStatusCode.OK, Encoding.UTF8.GetBytes(signature)),
        };

        var capturedUserAgents = new List<string>();
        using var httpClient = new HttpClient(new StubHandler(responses, req =>
        {
            capturedUserAgents.Add(req.Headers.UserAgent.ToString());
        }));
        var source = new RemoteAssetCatalogSource(
            httpClient,
            _tempDir,
            _verifier,
            catalogUrls: [catalogUrl],
            catalogUrlOverride: () => null);

        await source.GetCatalogAsync(forceRefresh: true);
        Assert.Equal(2, capturedUserAgents.Count);
        Assert.All(capturedUserAgents, ua => Assert.Contains("KotobaSenpai/", ua, StringComparison.Ordinal));
    }

    private static AssetCatalog CreateSampleCatalog(string jmdictVersion) =>
        new(
            SchemaVersion: 1,
            GeneratedAtUtc: new DateTimeOffset(2026, 5, 1, 0, 0, 0, TimeSpan.Zero),
            Packages:
            [
                new AssetCatalogPackage(
                    AssetPackageIds.Jmdict,
                    [
                        new AssetPackageRelease(
                            1,
                            jmdictVersion,
                            new string('a', 64),
                            1024,
                            ["https://catalog.example.test/jmdict.zip"]),
                    ]),
            ]);

    private sealed class StubHandler(
        IReadOnlyDictionary<string, (HttpStatusCode Status, byte[] Body)> responses,
        Action<HttpRequestMessage>? onRequest = null) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            onRequest?.Invoke(request);
            var url = request.RequestUri?.ToString() ?? string.Empty;
            if (!responses.TryGetValue(url, out var entry))
                throw new HttpRequestException($"Simulated offline failure for {url}");

            var response = new HttpResponseMessage(entry.Status)
            {
                Content = new ByteArrayContent(entry.Body),
            };
            return Task.FromResult(response);
        }
    }
}
