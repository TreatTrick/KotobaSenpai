using KotobaSenpai.Core.Assets;

namespace KotobaSenpai.App.Tests;

/// <summary>
/// In-memory fake <see cref="IAssetPackageManager"/> for deterministic unit tests and
/// isolated Tier 1 presentation scenarios without network or filesystem side effects.
/// </summary>
internal sealed class FakeAssetPackageManager : IAssetPackageManager
{
    private readonly Dictionary<string, AssetPackageStatus> _statuses = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Func<string, IProgress<AssetInstallProgress>?, CancellationToken, Task>> _handlers = new(StringComparer.Ordinal);

    public FakeAssetPackageManager(bool coreInstalled = true)
    {
        foreach (var def in AssetCatalogRegistry.All)
        {
            var isCore = def.Tier == AssetPackageTier.Core;
            var installed = coreInstalled && isCore
                ? new InstalledAssetPackage(
                    def.Id,
                    def.SupportedFormatVersion,
                    def.LegacyBaselineVersion,
                    new string('a', 64),
                    isCore ? 120L * 1024 * 1024 : 80L * 1024 * 1024,
                    DateTimeOffset.UtcNow,
                    $@"C:\fake\assets\{def.Id}\{def.LegacyBaselineVersion}")
                : null;
            var release = new AssetPackageRelease(
                def.SupportedFormatVersion,
                def.LegacyBaselineVersion,
                new string('a', 64),
                def.Id switch
                {
                    AssetPackageIds.UniDic => 260L * 1024 * 1024,
                    AssetPackageIds.Jmdict => 42L * 1024 * 1024,
                    AssetPackageIds.PitchAccentDict => 5L * 1024 * 1024,
                    AssetPackageIds.PitchAccentModel => 23L * 1024 * 1024,
                    AssetPackageIds.OcrMeikiDetect => 35L * 1024 * 1024,
                    AssetPackageIds.OcrMeikiRec => 40L * 1024 * 1024,
                    AssetPackageIds.OcrPpOcrV5 => 20L * 1024 * 1024,
                    AssetPackageIds.TtsOpenJtalkDic => 25L * 1024 * 1024,
                    AssetPackageIds.TtsVoicevoxNemo => 115L * 1024 * 1024,
                    AssetPackageIds.OcrVerticalNdlocr => 75L * 1024 * 1024,
                    _ => 50L * 1024 * 1024,
                },
                ["https://example.invalid/asset.zip"]);
            var state = installed is null ? AssetPackageState.NotInstalled : AssetPackageState.Installed;
            _statuses[def.Id] = new AssetPackageStatus(def, state, installed, release);
        }
    }

    public event EventHandler<string>? PackageChanged;

    public event EventHandler? CatalogRefreshed;

    public List<string> InstalledPackageCalls { get; } = [];
    public List<string> UninstalledPackageCalls { get; } = [];
    public int RefreshCatalogCalls { get; private set; }
    public Func<CancellationToken, Task>? RefreshCatalogHandler { get; set; }
    public Func<IProgress<CoreBundleInstallProgress>?, CancellationToken, Task>? InstallCoreBundleHandler { get; set; }
    public Func<string, CancellationToken, Task>? UninstallHandler { get; set; }

    public void SetStatus(string packageId, AssetPackageState state, InstalledAssetPackage? installed, AssetPackageRelease? latest)
    {
        var def = AssetCatalogRegistry.GetDefinition(packageId);
        _statuses[packageId] = new AssetPackageStatus(def, state, installed, latest);
    }

    public void SetInstallHandler(
        string packageId,
        Func<string, IProgress<AssetInstallProgress>?, CancellationToken, Task> handler)
        => _handlers[packageId] = handler;

    public void RaisePackageChanged(string packageId) => PackageChanged?.Invoke(this, packageId);

    public IReadOnlyList<AssetPackageStatus> GetStatuses()
        => AssetCatalogRegistry.All.Select(d => _statuses[d.Id]).ToArray();

    public AssetPackageStatus GetStatus(string packageId) => _statuses[packageId];

    public async Task<AssetCatalog> RefreshCatalogAsync(CancellationToken cancellationToken = default)
    {
        RefreshCatalogCalls++;
        if (RefreshCatalogHandler is not null)
            await RefreshCatalogHandler(cancellationToken);
        CatalogRefreshed?.Invoke(this, EventArgs.Empty);
        return new AssetCatalog(1, DateTimeOffset.UtcNow, []);
    }

    public async Task InstallCoreBundleAsync(
        IProgress<CoreBundleInstallProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (InstallCoreBundleHandler is not null)
        {
            await InstallCoreBundleHandler(progress, cancellationToken);
            return;
        }

        var pending = AssetCatalogRegistry.Core
            .Select(d => _statuses[d.Id])
            .Where(s => s.State != AssetPackageState.Installed)
            .ToArray();
        var total = pending.Sum(s => s.LatestCompatibleRelease?.SizeBytes ?? 0);
        long completed = 0;

        for (var i = 0; i < pending.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var status = pending[i];
            var release = status.LatestCompatibleRelease!;
            progress?.Report(new CoreBundleInstallProgress(i, pending.Length, status.Definition.Id,
                AssetInstallStage.Downloading, completed + release.SizeBytes / 2, total));
            await CommitReleaseAsync(status.Definition.Id, release);
            completed += release.SizeBytes;
            progress?.Report(new CoreBundleInstallProgress(i + 1, pending.Length, status.Definition.Id,
                AssetInstallStage.Completed, completed, total));
        }
    }

    public async Task InstallOrUpgradePackageAsync(
        string packageId,
        IProgress<AssetInstallProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        InstalledPackageCalls.Add(packageId);
        if (_handlers.TryGetValue(packageId, out var handler))
        {
            await handler(packageId, progress, cancellationToken);
            return;
        }

        var status = _statuses[packageId];
        var release = status.LatestCompatibleRelease
            ?? throw new InvalidOperationException($"No release configured for '{packageId}'.");
        cancellationToken.ThrowIfCancellationRequested();
        progress?.Report(new AssetInstallProgress(packageId, AssetInstallStage.Downloading, release.SizeBytes / 2, release.SizeBytes));
        await CommitReleaseAsync(packageId, release);
        progress?.Report(new AssetInstallProgress(packageId, AssetInstallStage.Completed, release.SizeBytes, release.SizeBytes));
    }

    public async Task UninstallOptionalPackageAsync(
        string packageId,
        CancellationToken cancellationToken = default)
    {
        UninstalledPackageCalls.Add(packageId);
        if (UninstallHandler is not null)
        {
            await UninstallHandler(packageId, cancellationToken);
            return;
        }

        cancellationToken.ThrowIfCancellationRequested();
        var status = _statuses[packageId];
        if (status.Definition.Tier == AssetPackageTier.Core)
            throw new InvalidOperationException("Cannot uninstall Core package.");
        _statuses[packageId] = status with { State = AssetPackageState.NotInstalled, Installed = null };
        PackageChanged?.Invoke(this, packageId);
    }

    public Task CommitReleaseAsync(string packageId, AssetPackageRelease release)
    {
        var def = AssetCatalogRegistry.GetDefinition(packageId);
        var installed = new InstalledAssetPackage(
            packageId, release.FormatVersion, release.Version, release.Sha256,
            release.SizeBytes, DateTimeOffset.UtcNow, $@"C:\fake\assets\{packageId}\{release.Version}");
        _statuses[packageId] = new AssetPackageStatus(def, AssetPackageState.Installed, installed, release);
        PackageChanged?.Invoke(this, packageId);
        return Task.CompletedTask;
    }

    public static AssetPackageRelease MakeRelease(string version, long sizeBytes, int formatVersion = 1)
        => new(formatVersion, version, new string('b', 64), sizeBytes, ["https://example.invalid/asset.zip"]);

    public static InstalledAssetPackage MakeInstalled(string id, string version, long sizeBytes, int formatVersion = 1)
        => new(id, formatVersion, version, new string('a', 64), sizeBytes, DateTimeOffset.UtcNow, $@"C:\fake\assets\{id}\{version}");
}
