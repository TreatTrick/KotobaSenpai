using KotobaSenpai.Core.Assets;
using KotobaSenpai.Core.Errors;
using KotobaSenpai.Platform.Windows.Assets;

namespace KotobaSenpai.Platform.Windows.Tests.Assets;

public sealed class AssetPackageManagerTests : IDisposable
{
    private readonly string _tempDir;
    private readonly VersionedAssetPackageStore _store;
    private readonly FakeCatalogSource _catalogSource;
    private readonly FakeDownloader _downloader;
    private readonly AssetPackageManager _manager;

    public AssetPackageManagerTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"ks-mgr-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        _store = new VersionedAssetPackageStore(_tempDir, $@"Local\KotobaSenpai.MgrTest.{Guid.NewGuid():N}");
        _catalogSource = new FakeCatalogSource(CreateCatalog("1.0.0"));
        _downloader = new FakeDownloader(_tempDir);
        _manager = new AssetPackageManager(_store, _catalogSource, _downloader);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }

    [Fact]
    public async Task InstallCoreBundleAsync_installs_missing_core_packages_with_aggregate_progress()
    {
        var changedIds = new List<string>();
        _manager.PackageChanged += (_, id) => changedIds.Add(id);

        var progressReports = new List<CoreBundleInstallProgress>();
        var progress = new RecordingProgress<CoreBundleInstallProgress>(progressReports);

        await _manager.InstallCoreBundleAsync(progress);

        Assert.Equal(7, changedIds.Count);
        Assert.Equal(AssetPackageIds.CorePackageIds.OrderBy(x => x), changedIds.OrderBy(x => x));
        Assert.NotEmpty(progressReports);
        Assert.Equal(7, progressReports[^1].CompletedPackages);
        Assert.Equal(7, progressReports[^1].TotalPackages);
        Assert.Equal(progressReports[^1].AggregateTotalBytes, progressReports[^1].AggregateBytesReceived);

        // Optional packages must remain not installed.
        Assert.Equal(AssetPackageState.NotInstalled, _manager.GetStatus(AssetPackageIds.TtsOpenJtalkDic).State);
        Assert.Equal(AssetPackageState.NotInstalled, _manager.GetStatus(AssetPackageIds.TtsVoicevoxNemo).State);
        Assert.Equal(AssetPackageState.NotInstalled, _manager.GetStatus(AssetPackageIds.OcrVerticalNdlocr).State);

        // Re-running is a no-op.
        _downloader.CallCount = 0;
        await _manager.InstallCoreBundleAsync();
        Assert.Equal(0, _downloader.CallCount);
    }

    [Fact]
    public async Task UninstallOptionalPackageAsync_rejects_core_packages_and_removes_optional()
    {
        foreach (var coreId in AssetPackageIds.CorePackageIds)
        {
            var ex = await Assert.ThrowsAsync<AssetException>(() => _manager.UninstallOptionalPackageAsync(coreId));
            Assert.Equal(ErrorCodes.AssetUninstallNotAllowed, ex.ErrorCode);
        }

        await _manager.InstallOrUpgradePackageAsync(AssetPackageIds.TtsVoicevoxNemo);
        Assert.Equal(AssetPackageState.Installed, _manager.GetStatus(AssetPackageIds.TtsVoicevoxNemo).State);

        string? changedId = null;
        _manager.PackageChanged += (_, id) => changedId = id;

        await _manager.UninstallOptionalPackageAsync(AssetPackageIds.TtsVoicevoxNemo);
        Assert.Equal(AssetPackageIds.TtsVoicevoxNemo, changedId);
        Assert.Equal(AssetPackageState.NotInstalled, _manager.GetStatus(AssetPackageIds.TtsVoicevoxNemo).State);
    }

    [Fact]
    public async Task InstallOrUpgradePackageAsync_preserves_old_version_when_download_fails()
    {
        await _manager.InstallOrUpgradePackageAsync(AssetPackageIds.Jmdict);
        Assert.Equal("1.0.0", _store.GetInstalled(AssetPackageIds.Jmdict)?.Version);

        _catalogSource.Catalog = CreateCatalog("1.1.0");
        Assert.Equal(AssetPackageState.UpdateAvailable, _manager.GetStatus(AssetPackageIds.Jmdict).State);

        _downloader.ShouldFail = true;
        await Assert.ThrowsAsync<AssetException>(() => _manager.InstallOrUpgradePackageAsync(AssetPackageIds.Jmdict));
        Assert.Equal("1.0.0", _store.GetInstalled(AssetPackageIds.Jmdict)?.Version);
    }

    [Fact]
    public async Task RefreshCatalogAsync_forces_refresh()
    {
        await _manager.RefreshCatalogAsync();
        Assert.True(_catalogSource.LastForceRefresh);
    }

    [Fact]
    public async Task Reentrant_PackageChanged_handler_does_not_deadlock()
    {
        AssetPackageStatus? observed = null;
        _manager.PackageChanged += (_, id) => observed = _manager.GetStatus(id);

        await _manager.InstallOrUpgradePackageAsync(AssetPackageIds.Jmdict);
        Assert.NotNull(observed);
        Assert.Equal(AssetPackageState.Installed, observed.State);
    }

    [Fact]
    public async Task InstallCoreBundleAsync_emits_single_completed_event_per_package()
    {
        var completed = new List<CoreBundleInstallProgress>();
        var progress = new RecordingProgress<CoreBundleInstallProgress>(completed);

        await _manager.InstallCoreBundleAsync(progress);

        var completedEvents = completed.Where(p => p.Stage == AssetInstallStage.Completed).ToList();
        Assert.Equal(7, completedEvents.Count);
        Assert.Equal([1, 2, 3, 4, 5, 6, 7], completedEvents.Select(e => e.CompletedPackages).ToArray());
    }

    [Fact]
    public async Task Cancelled_install_cleans_up_staging_and_does_not_raise_PackageChanged()
    {
        using var cts = new CancellationTokenSource();
        var changed = false;
        _manager.PackageChanged += (_, _) => changed = true;

        var cancellingDownloader = new CancellingDownloader(_tempDir, cts);
        var manager = new AssetPackageManager(_store, _catalogSource, cancellingDownloader);
        manager.PackageChanged += (_, _) => changed = true;

        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            manager.InstallOrUpgradePackageAsync(AssetPackageIds.Jmdict, cancellationToken: cts.Token));

        Assert.False(changed);
        Assert.Null(_store.GetInstalled(AssetPackageIds.Jmdict));
        var stagingRoot = Path.Combine(_tempDir, ".staging");
        Assert.Empty(Directory.Exists(stagingRoot) ? Directory.GetDirectories(stagingRoot) : []);
    }

    private sealed class CancellingDownloader(string rootDir, CancellationTokenSource cts) : IAssetPackageDownloader
    {
        public Task<DownloadedAssetPackage> DownloadAndExtractAsync(
            AssetPackageDefinition definition,
            AssetPackageRelease release,
            IProgress<AssetInstallProgress>? progress = null,
            CancellationToken cancellationToken = default)
        {
            var stagingDir = Path.Combine(rootDir, ".staging", $"cancel-{Guid.NewGuid():N}");
            Directory.CreateDirectory(stagingDir);
            cts.Cancel();
            return Task.FromResult(new DownloadedAssetPackage(stagingDir, release.Sha256, 10, "github.com"));
        }
    }

    private static AssetCatalog CreateCatalog(string version) =>
        new(
            SchemaVersion: 1,
            GeneratedAtUtc: DateTimeOffset.UtcNow,
            Packages: AssetCatalogRegistry.All
                .Select(def => new AssetCatalogPackage(
                    def.Id,
                    [
                        new AssetPackageRelease(
                            1,
                            version,
                            new string('a', 64),
                            1000,
                            [$"https://github.com/test/{def.Id}-{version}.zip"]),
                    ]))
                .ToArray());

    private sealed class FakeCatalogSource(AssetCatalog catalog) : IAssetCatalogSource
    {
        public AssetCatalog Catalog { get; set; } = catalog;
        public bool LastForceRefresh { get; private set; }
        public AssetCatalog? CachedOrFallbackCatalog => Catalog;

        public Task<AssetCatalog> GetCatalogAsync(
            bool forceRefresh = false,
            bool throwOnSignatureError = false,
            CancellationToken cancellationToken = default)
        {
            LastForceRefresh = forceRefresh;
            return Task.FromResult(Catalog);
        }
    }

    private sealed class FakeDownloader(string rootDir) : IAssetPackageDownloader
    {
        public int CallCount { get; set; }
        public bool ShouldFail { get; set; }

        public Task<DownloadedAssetPackage> DownloadAndExtractAsync(
            AssetPackageDefinition definition,
            AssetPackageRelease release,
            IProgress<AssetInstallProgress>? progress = null,
            CancellationToken cancellationToken = default)
        {
            CallCount++;
            if (ShouldFail)
                throw new AssetException(ErrorCodes.AssetDownloadFailed, "Simulated download failure.");

            var stagingDir = Path.Combine(rootDir, ".staging", $"{definition.Id}-{release.Version}-{Guid.NewGuid():N}");
            Directory.CreateDirectory(stagingDir);
            foreach (var required in definition.RequiredFiles)
            {
                var full = Path.Combine(stagingDir, required.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                File.WriteAllText(full, "fixture");
            }

            progress?.Report(new AssetInstallProgress(
                definition.Id, AssetInstallStage.Downloading, release.SizeBytes / 2, release.SizeBytes, "github.com"));
            progress?.Report(new AssetInstallProgress(
                definition.Id, AssetInstallStage.Downloading, release.SizeBytes, release.SizeBytes, "github.com"));

            return Task.FromResult(new DownloadedAssetPackage(
                stagingDir,
                release.Sha256,
                release.SizeBytes,
                "github.com"));
        }
    }

    private sealed class RecordingProgress<T>(List<T> reports) : IProgress<T>
    {
        public void Report(T value) => reports.Add(value);
    }
}
