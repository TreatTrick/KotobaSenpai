using KotobaSenpai.Core.Assets;

namespace KotobaSenpai.Platform.Windows.Ocr.NdlocrLite;

/// <summary>
/// Singleton availability notifier for optional NDLOCR-Lite v2 vertical OCR weights.
/// Avoids capturing scoped recognizers inside singleton installers or view models.
/// </summary>
public sealed class NdlocrLiteModelAvailability : IDisposable
{
    private readonly string? _modelDirectory;
    private readonly IAssetPackageStore? _store;
    private readonly IAssetPackageManager? _packageManager;
    private readonly string? _bundledDirectory;
    private readonly string? _userInstallDirectory;
    private readonly object _gate = new();
    private NdlocrLiteModelStatus _status;
    private bool _disposed;

    public NdlocrLiteModelAvailability(string? modelDirectory = null)
        : this(store: null, packageManager: null, modelDirectory: modelDirectory)
    {
    }

    public NdlocrLiteModelAvailability(IAssetPackageStore? store, string? modelDirectory = null)
        : this(store, packageManager: null, modelDirectory: modelDirectory)
    {
    }

    public NdlocrLiteModelAvailability(
        IAssetPackageStore? store,
        IAssetPackageManager? packageManager,
        string? modelDirectory = null)
        : this(store, packageManager, modelDirectory, bundledDirectory: null, userInstallDirectory: null)
    {
    }

    internal NdlocrLiteModelAvailability(
        IAssetPackageStore? store,
        string? modelDirectory,
        string? bundledDirectory,
        string? userInstallDirectory)
        : this(store, packageManager: null, modelDirectory, bundledDirectory, userInstallDirectory)
    {
    }

    private NdlocrLiteModelAvailability(
        IAssetPackageStore? store,
        IAssetPackageManager? packageManager,
        string? modelDirectory,
        string? bundledDirectory,
        string? userInstallDirectory)
    {
        _store = store;
        _packageManager = packageManager;
        _modelDirectory = modelDirectory;
        _bundledDirectory = bundledDirectory;
        _userInstallDirectory = userInstallDirectory;
        _status = CheckCurrentAvailability();
        if (_packageManager is not null)
            _packageManager.PackageChanged += OnPackageChanged;
    }

    private void OnPackageChanged(object? sender, string packageId)
    {
        if (string.Equals(packageId, AssetPackageIds.OcrVerticalNdlocr, StringComparison.Ordinal))
            RefreshAvailability();
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
                return;
            _disposed = true;
        }
        if (_packageManager is not null)
            _packageManager.PackageChanged -= OnPackageChanged;
    }

    public event EventHandler? AvailabilityChanged;

    public bool IsAvailable => GetStatus().IsAvailable;

    public NdlocrLiteModelStatus GetStatus()
    {
        lock (_gate)
            return _status;
    }

    public NdlocrLiteModelStatus RefreshAvailability()
    {
        var updated = CheckCurrentAvailability();
        var changed = false;
        lock (_gate)
        {
            if (_status.IsAvailable != updated.IsAvailable
                || !string.Equals(_status.ModelDirectory, updated.ModelDirectory, StringComparison.Ordinal)
                || !_status.MissingFiles.SequenceEqual(updated.MissingFiles, StringComparer.Ordinal))
            {
                _status = updated;
                changed = true;
            }
        }

        if (changed)
            AvailabilityChanged?.Invoke(this, EventArgs.Empty);

        return updated;
    }

    private NdlocrLiteModelStatus CheckCurrentAvailability()
        => NdlocrLiteModelAssets.CheckAvailability(
            _modelDirectory,
            _store,
            _bundledDirectory ?? NdlocrLiteModelAssets.BundledDirectory,
            _userInstallDirectory ?? NdlocrLiteModelAssets.UserInstallDirectory);
}
