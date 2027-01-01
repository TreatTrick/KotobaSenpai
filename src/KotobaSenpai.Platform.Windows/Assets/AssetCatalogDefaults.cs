using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;
using KotobaSenpai.Core.Assets;

namespace KotobaSenpai.Platform.Windows.Assets;

/// <summary>
/// Single-source constants, default mirror URLs, and embedded fallback catalog for modular asset packages.
/// </summary>
public static class AssetCatalogDefaults
{
    public const string CatalogUrlEnvironmentVariable = "KOTOBA_ASSET_CATALOG_URL";
    public const string PackagesDirEnvironmentVariable = "KOTOBA_PACKAGES_DIR";

    /// <summary>Domain-separation prefix prepended to raw UTF-8 catalog.json bytes before ECDSA P-256 signing.</summary>
    public const string DomainPrefix = "kotobasenpai-asset-catalog-v1\n";

    public const string ModelScopeHost = "modelscope.cn";
    public const string GitHubHost = "github.com";

    public const string ModelScopeBaseUrl =
        "https://modelscope.cn/datasets/TreatTrick/KotobaSenpai-Assets/resolve/master/";

    public const string GitHubReleasesBaseUrl =
        "https://github.com/TreatTrick/KotobaSenpai-Assets/releases/download/assets-v1/";

    public const string CatalogFileName = "catalog.json";
    public const string CatalogSignatureFileName = "catalog.json.sig";
    public const string CatalogCacheFileName = "catalog-cache.json";
    public const string CatalogCacheSignatureFileName = "catalog-cache.json.sig";

    public const string ModelScopeCatalogUrl = ModelScopeBaseUrl + CatalogFileName;
    public const string GitHubCatalogUrl = GitHubReleasesBaseUrl + CatalogFileName;

    public const long MaxCatalogFileBytes = 4L * 1024 * 1024;

    /// <summary>
    /// Product User-Agent sent with asset catalog and download requests so CDN UA ACLs
    /// (such as ModelScope LFS) accept the client.
    /// </summary>
    internal static ProductInfoHeaderValue DefaultUserAgent { get; } = CreateDefaultUserAgent();

    private static ProductInfoHeaderValue CreateDefaultUserAgent()
    {
        var version = typeof(AssetCatalogDefaults).Assembly.GetName().Version;
        var versionText = version is null
            ? "1.0.0"
            : $"{version.Major}.{version.Minor}.{Math.Max(0, version.Build)}";
        return new ProductInfoHeaderValue("KotobaSenpai", versionText);
    }

    /// <summary>
    /// Placeholder digest for fallback zip entries until Build-AssetPackages.ps1 publishes real release archives.
    /// The downloader always verifies SHA-256 strictly, so this fails closed rather than bypassing verification.
    /// </summary>
    private const string PendingArchiveSha256 = "0000000000000000000000000000000000000000000000000000000000000000";

    internal static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
    };

    /// <summary>Returns default catalog URLs ordered with culture preference (ModelScope first for zh-CN).</summary>
    public static IReadOnlyList<string> GetDefaultCatalogUrls(CultureInfo? culture = null)
    {
        var effective = culture ?? CultureInfo.CurrentUICulture;
        return IsChinaPreferredCulture(effective)
            ? [ModelScopeCatalogUrl, GitHubCatalogUrl]
            : [GitHubCatalogUrl, ModelScopeCatalogUrl];
    }

    internal static bool IsChinaPreferredCulture(CultureInfo? culture)
    {
        var effective = culture ?? CultureInfo.CurrentUICulture;
        return string.Equals(effective.Name, "zh-CN", StringComparison.OrdinalIgnoreCase)
            || string.Equals(effective.Name, "zh-Hans", StringComparison.OrdinalIgnoreCase)
            || effective.Name.StartsWith("zh-Hans-", StringComparison.OrdinalIgnoreCase);
    }

    internal static bool IsPreferredHost(Uri uri, CultureInfo? culture = null)
    {
        var targetHost = IsChinaPreferredCulture(culture) ? ModelScopeHost : GitHubHost;
        return uri.Host.Equals(targetHost, StringComparison.OrdinalIgnoreCase)
            || uri.Host.EndsWith("." + targetHost, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Allows HTTPS URLs universally and plain HTTP only for loopback addresses used by local fixture tests.
    /// </summary>
    public static bool IsAllowedUrl(string? url, out Uri? uri)
    {
        uri = null;
        if (string.IsNullOrWhiteSpace(url))
            return false;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var parsed))
            return false;
        if (string.Equals(parsed.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            uri = parsed;
            return true;
        }
        if (string.Equals(parsed.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)
            && parsed.IsLoopback)
        {
            uri = parsed;
            return true;
        }
        return false;
    }

    /// <summary>
    /// Builds the embedded fallback catalog snapshot used when both remote fetch and local cache are unavailable.
    /// </summary>
    public static AssetCatalog CreateFallbackCatalog()
    {
        var packages = AssetCatalogRegistry.All
            .Select(def => new AssetCatalogPackage(
                def.Id,
                [
                    new AssetPackageRelease(
                        FormatVersion: def.SupportedFormatVersion,
                        Version: def.LegacyBaselineVersion,
                        Sha256: PendingArchiveSha256,
                        SizeBytes: 0,
                        Urls:
                        [
                            $"{ModelScopeBaseUrl}{def.Id}-{def.LegacyBaselineVersion}.zip",
                            $"{GitHubReleasesBaseUrl}{def.Id}-{def.LegacyBaselineVersion}.zip",
                        ],
                        Notes: "Embedded fallback snapshot; hashes are updated when asset packages are published."),
                ]))
            .ToArray();

        return new AssetCatalog(
            SchemaVersion: AssetCatalogRegistry.CurrentSchemaVersion,
            GeneratedAtUtc: new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero),
            Packages: packages);
    }
}
