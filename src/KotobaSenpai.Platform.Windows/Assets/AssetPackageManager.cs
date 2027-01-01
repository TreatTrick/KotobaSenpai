using System.Collections.Concurrent;
using KotobaSenpai.Core.Assets;
using KotobaSenpai.Core.Errors;

namespace KotobaSenpai.Platform.Windows.Assets;

/// <summary>
/// Thread-safe orchestration service coordinating catalog lookup, status resolution,
/// indivisible core bundle installation, individual package upgrades, and optional uninstallation.
/// </summary>
public sealed class AssetPackageManager : IAssetPackageManager
{
    private readonly IAssetPackageStore _store;
    private readonly IAssetCatalogSource _catalogSource;
    private readonly IAssetPackageDownloader _downloader;
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _packageLocks = new(StringComparer.Ordinal);

    public event EventHandler<string>? PackageChanged;

    public event EventHandler? CatalogRefreshed;

    public AssetPackageManager(
        IAssetPackageStore store,
        IAssetCatalogSource catalogSource,
        DualSourceAssetDownloader downloader)
        : this(store, catalogSource, (IAssetPackageDownloader)downloader)
    {
    }

    internal AssetPackageManager(
        IAssetPackageStore store,
        IAssetCatalogSource catalogSource,
        IAssetPackageDownloader downloader)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _catalogSource = catalogSource ?? throw new ArgumentNullException(nameof(catalogSource));
        _downloader = downloader ?? throw new ArgumentNullException(nameof(downloader));
    }

    public IReadOnlyList<AssetPackageStatus> GetStatuses()
    {
        var catalog = _catalogSource.CachedOrFallbackCatalog;
        var installed = _store.GetAllInstalled();

        return AssetCatalogRegistry.All
            .Select(def => AssetCatalogRegistry.ResolveStatus(
                def,
                installed.GetValueOrDefault(def.Id),
                catalog))
            .ToArray();
    }

    public AssetPackageStatus GetStatus(string packageId)
    {
        var definition = AssetCatalogRegistry.GetDefinition(packageId);
        var catalog = _catalogSource.CachedOrFallbackCatalog;
        var installed = _store.GetInstalled(definition.Id);
        return AssetCatalogRegistry.ResolveStatus(definition, installed, catalog);
    }

    public async Task<AssetCatalog> RefreshCatalogAsync(CancellationToken cancellationToken = default)
    {
        var catalog = await _catalogSource.GetCatalogAsync(
            forceRefresh: true, throwOnSignatureError: false, cancellationToken).ConfigureAwait(false);
        CatalogRefreshed?.Invoke(this, EventArgs.Empty);
        return catalog;
    }

    public async Task InstallCoreBundleAsync(
        IProgress<CoreBundleInstallProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var catalog = await _catalogSource.GetCatalogAsync(
            forceRefresh: false, throwOnSignatureError: false, cancellationToken).ConfigureAwait(false);
        var installed = _store.GetAllInstalled();

        var pending = new List<(AssetPackageDefinition Definition, AssetPackageRelease Release)>();
        foreach (var definition in AssetCatalogRegistry.Core)
        {
            var status = AssetCatalogRegistry.ResolveStatus(
                definition,
                installed.GetValueOrDefault(definition.Id),
                catalog);
            if (status.State != AssetPackageState.Installed)
            {
                if (status.LatestCompatibleRelease is null)
                {
                    throw new AssetException(
                        ErrorCodes.AssetPackageIncompatible,
                        $"No compatible release (formatVersion {definition.SupportedFormatVersion}) is available for core package '{definition.Id}'.");
                }
                pending.Add((definition, status.LatestCompatibleRelease));
            }
        }

        if (pending.Count == 0)
            return;

        var totalBytes = pending.Sum(item => Math.Max(0L, item.Release.SizeBytes));
        long completedBytes = 0;

        for (var i = 0; i < pending.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (definition, release) = pending[i];
            var packageIndex = i;
            var packageExpectedBytes = Math.Max(0L, release.SizeBytes);

            var adapterProgress = progress is null
                ? null
                : new SynchronousProgress<AssetInstallProgress>(p =>
                {
                    // Avoid emitting a premature Completed event before CompletedPackages is incremented.
                    if (p.Stage == AssetInstallStage.Completed)
                        return;

                    var currentReceived = packageExpectedBytes > 0
                        ? Math.Min(p.BytesReceived, packageExpectedBytes)
                        : 0L;
                    progress.Report(new CoreBundleInstallProgress(
                        CompletedPackages: packageIndex,
                        TotalPackages: pending.Count,
                        CurrentPackageId: definition.Id,
                        Stage: p.Stage,
                        AggregateBytesReceived: completedBytes + currentReceived,
                        AggregateTotalBytes: totalBytes));
                });

            await InstallPackageInternalAsync(
                definition, release, adapterProgress, cancellationToken, skipIfCompatibleUpToDate: true)
                .ConfigureAwait(false);
            completedBytes += packageExpectedBytes;

            progress?.Report(new CoreBundleInstallProgress(
                CompletedPackages: packageIndex + 1,
                TotalPackages: pending.Count,
                CurrentPackageId: definition.Id,
                Stage: AssetInstallStage.Completed,
                AggregateBytesReceived: completedBytes,
                AggregateTotalBytes: totalBytes));
        }
    }

    public async Task InstallOrUpgradePackageAsync(
        string packageId,
        IProgress<AssetInstallProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var definition = AssetCatalogRegistry.GetDefinition(packageId);
        var catalog = await _catalogSource.GetCatalogAsync(
            forceRefresh: false, throwOnSignatureError: false, cancellationToken).ConfigureAwait(false);
        var release = AssetCatalogRegistry.SelectLatestCompatibleRelease(definition, catalog);
        if (release is null)
        {
            throw new AssetException(
                ErrorCodes.AssetPackageIncompatible,
                $"No compatible release (formatVersion {definition.SupportedFormatVersion}) is available for package '{definition.Id}'.");
        }

        await InstallPackageInternalAsync(definition, release, progress, cancellationToken).ConfigureAwait(false);
    }

    public async Task UninstallOptionalPackageAsync(
        string packageId,
        CancellationToken cancellationToken = default)
    {
        var definition = AssetCatalogRegistry.GetDefinition(packageId);
        if (definition.Tier == AssetPackageTier.Core)
        {
            throw new AssetException(
                ErrorCodes.AssetUninstallNotAllowed,
                $"Core package '{definition.Id}' is required and cannot be uninstalled.");
        }

        var gate = _packageLocks.GetOrAdd(definition.Id, static _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _store.DeletePackage(definition.Id);
        }
        finally
        {
            gate.Release();
        }

        PackageChanged?.Invoke(this, definition.Id);
    }

    private async Task InstallPackageInternalAsync(
        AssetPackageDefinition definition,
        AssetPackageRelease release,
        IProgress<AssetInstallProgress>? progress,
        CancellationToken cancellationToken,
        bool skipIfCompatibleUpToDate = false)
    {
        var gate = _packageLocks.GetOrAdd(definition.Id, static _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        string? stagingDir = null;
        var committed = false;
        try
        {
            if (skipIfCompatibleUpToDate)
            {
                var current = _store.GetInstalled(definition.Id);
                if (current is not null
                    && current.FormatVersion == definition.SupportedFormatVersion
                    && AssetVersionComparer.CompareVersions(current.Version, release.Version) >= 0)
                {
                    return;
                }
            }

            var downloaded = await _downloader.DownloadAndExtractAsync(
                definition, release, progress, cancellationToken).ConfigureAwait(false);
            stagingDir = downloaded.StagingDirectoryPath;

            cancellationToken.ThrowIfCancellationRequested();

            progress?.Report(new AssetInstallProgress(
                definition.Id,
                AssetInstallStage.Installing,
                downloaded.SizeBytes,
                downloaded.SizeBytes,
                downloaded.ActiveSource));

            _store.CommitStagedPackage(
                definition.Id,
                release.FormatVersion,
                release.Version,
                downloaded.Sha256Hex,
                downloaded.SizeBytes,
                stagingDir);
            stagingDir = null;
            committed = true;

            progress?.Report(new AssetInstallProgress(
                definition.Id,
                AssetInstallStage.Completed,
                downloaded.SizeBytes,
                downloaded.SizeBytes,
                downloaded.ActiveSource));
        }
        finally
        {
            if (stagingDir is not null)
            {
                try
                {
                    if (Directory.Exists(stagingDir))
                        Directory.Delete(stagingDir, recursive: true);
                }
                catch (IOException)
                {
                }
                catch (UnauthorizedAccessException)
                {
                }
            }
            gate.Release();
        }

        if (committed)
            PackageChanged?.Invoke(this, definition.Id);
    }

    private sealed class SynchronousProgress<T>(Action<T> handler) : IProgress<T>
    {
        public void Report(T value) => handler(value);
    }
}
