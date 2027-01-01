namespace KotobaSenpai.Core.Assets;

/// <summary>
/// Provides signed, verified asset catalog metadata with caching and offline fallback.
/// </summary>
public interface IAssetCatalogSource
{
    AssetCatalog? CachedOrFallbackCatalog { get; }

    Task<AssetCatalog> GetCatalogAsync(
        bool forceRefresh = false,
        bool throwOnSignatureError = false,
        CancellationToken cancellationToken = default);
}
