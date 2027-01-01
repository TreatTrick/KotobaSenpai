namespace KotobaSenpai.Core.Assets;

/// <summary>
/// Orchestrates asset package status queries, catalog refreshes, bundle installs, upgrades, and optional removal.
/// </summary>
public interface IAssetPackageManager
{
    event EventHandler<string>? PackageChanged;

    event EventHandler? CatalogRefreshed;

    IReadOnlyList<AssetPackageStatus> GetStatuses();

    AssetPackageStatus GetStatus(string packageId);

    Task<AssetCatalog> RefreshCatalogAsync(CancellationToken cancellationToken = default);

    Task InstallCoreBundleAsync(
        IProgress<CoreBundleInstallProgress>? progress = null,
        CancellationToken cancellationToken = default);

    Task InstallOrUpgradePackageAsync(
        string packageId,
        IProgress<AssetInstallProgress>? progress = null,
        CancellationToken cancellationToken = default);

    Task UninstallOptionalPackageAsync(
        string packageId,
        CancellationToken cancellationToken = default);
}
