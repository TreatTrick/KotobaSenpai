using KotobaSenpai.Core.Assets;
using KotobaSenpai.Core.Logging;
using KotobaSenpai.Core.Speech;

namespace KotobaSenpai.Platform.Windows.Speech;

/// <summary>
/// Offline <see cref="ISpeechSynthesizer"/> adapter backed by bundled or downloaded VOICEVOX Nemo assets.
/// Initializes lazily on first synthesis request and uses ref-counted leases so hot-reloading or disposal
/// never frees unmanaged native handles while synthesis is in flight.
/// </summary>
public sealed class VoicevoxNemoSynthesizer : ISpeechSynthesizer, IDisposable
{
    private sealed class NativeLease(
        VoicevoxNativeLibrary library,
        string nativeDirectory,
        string voiceDataDirectory)
    {
        public VoicevoxNativeLibrary Library { get; } = library;
        public string NativeDirectory { get; } = nativeDirectory;
        public string VoiceDataDirectory { get; } = voiceDataDirectory;
        public int ActiveUsers;
        public bool Retired;
    }

    private readonly string? _explicitDirectory;
    private readonly IAssetPackageStore? _store;
    private readonly IAssetPackageManager? _packageManager;
    private readonly ILogger? _logger;
    private readonly SemaphoreSlim _initGate = new(1, 1);
    private readonly object _stateGate = new();
    private readonly List<NativeLease> _pendingDisposal = [];
    private NativeLease? _nativeLease;
    private string? _nativeDirectory;
    private string? _voiceDataDirectory;
    private bool _available;
    private bool _disposed;

    public VoicevoxNemoSynthesizer(ILogger? logger = null, string? assetDirectory = null)
        : this(logger, store: null, packageManager: null, assetDirectory: assetDirectory)
    {
    }

    public VoicevoxNemoSynthesizer(ILogger? logger, IAssetPackageStore? store, string? assetDirectory = null)
        : this(logger, store, packageManager: null, assetDirectory: assetDirectory)
    {
    }

    public VoicevoxNemoSynthesizer(
        ILogger? logger,
        IAssetPackageStore? store,
        IAssetPackageManager? packageManager,
        string? assetDirectory = null)
    {
        _logger = logger;
        _store = store;
        _packageManager = packageManager;
        _explicitDirectory = assetDirectory;
        _available = VoicevoxAssetPaths.TryResolveSplitDirectories(_explicitDirectory, _store, out var nativeDir, out var dataDir);
        if (_available)
        {
            _nativeDirectory = nativeDir;
            _voiceDataDirectory = dataDir;
        }
        if (_packageManager is not null)
            _packageManager.PackageChanged += OnPackageChanged;
    }

    public bool IsAvailable
    {
        get
        {
            lock (_stateGate)
                return !_disposed && _available;
        }
    }

    public event EventHandler? AvailabilityChanged;

    public void RefreshAvailability()
    {
        bool changed;
        bool nowAvailable;
        string? newNativeDir = null;
        string? newDataDir = null;
        NativeLease? leaseToDispose = null;

        lock (_stateGate)
        {
            if (_disposed)
                return;
            nowAvailable = VoicevoxAssetPaths.TryResolveSplitDirectories(_explicitDirectory, _store, out var nativeDir, out var dataDir);
            if (nowAvailable)
            {
                newNativeDir = nativeDir;
                newDataDir = dataDir;
            }

            changed = nowAvailable != _available
                || (nowAvailable && (
                    !string.Equals(newNativeDir, _nativeDirectory, StringComparison.OrdinalIgnoreCase)
                    || !string.Equals(newDataDir, _voiceDataDirectory, StringComparison.OrdinalIgnoreCase)));
            _available = nowAvailable;
            _nativeDirectory = newNativeDir;
            _voiceDataDirectory = newDataDir;

            if (changed && _nativeLease is not null)
            {
                var current = _nativeLease;
                _nativeLease = null;
                current.Retired = true;
                if (current.ActiveUsers == 0)
                    leaseToDispose = current;
                else
                    _pendingDisposal.Add(current);
            }
        }

        // Only disposes immediately when idle; active syntheses release and dispose the retired lease when done.
        leaseToDispose?.Library.Dispose();

        if (changed)
            AvailabilityChanged?.Invoke(this, EventArgs.Empty);
    }

    public async Task<byte[]> SynthesizeWavAsync(SpeechUtterance utterance, int styleId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(utterance);
        ObjectDisposedException.ThrowIf(_disposed, this);

        var kana = VoicevoxKanaSerializer.Serialize(utterance);
        if (string.IsNullOrEmpty(kana))
            return [];

        var resolvedStyleId = (uint)SpeechVoiceCatalog.ResolveOrDefault(styleId).StyleId;
        var lease = await AcquireNativeLeaseAsync(cancellationToken).ConfigureAwait(false);
        if (lease is null)
            return [];

        try
        {
            return await Task.Run(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                return lease.Library.SynthesizeFromKana(kana, resolvedStyleId, enableInterrogativeUpspeak: true);
            }, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            ReleaseNativeLease(lease);
        }
    }

    public void Dispose()
    {
        if (_packageManager is not null)
            _packageManager.PackageChanged -= OnPackageChanged;

        NativeLease? leaseToDispose = null;
        lock (_stateGate)
        {
            if (_disposed)
                return;
            _disposed = true;
            _available = false;
            if (_nativeLease is not null)
            {
                var current = _nativeLease;
                _nativeLease = null;
                current.Retired = true;
                if (current.ActiveUsers == 0)
                    leaseToDispose = current;
                else
                    _pendingDisposal.Add(current);
            }
        }

        leaseToDispose?.Library.Dispose();

        _initGate.Wait();
        try
        {
            NativeLease? postInitLease = null;
            lock (_stateGate)
            {
                if (_nativeLease is not null)
                {
                    var current = _nativeLease;
                    _nativeLease = null;
                    current.Retired = true;
                    if (current.ActiveUsers == 0)
                        postInitLease = current;
                    else
                        _pendingDisposal.Add(current);
                }
            }
            postInitLease?.Library.Dispose();
        }
        finally
        {
            _initGate.Release();
            _initGate.Dispose();
        }
    }

    private void OnPackageChanged(object? sender, string packageId)
    {
        if (string.Equals(packageId, AssetPackageIds.TtsVoicevoxNemo, StringComparison.Ordinal))
            RefreshAvailability();
    }

    private async Task<NativeLease?> AcquireNativeLeaseAsync(CancellationToken cancellationToken)
    {
        lock (_stateGate)
        {
            if (_disposed)
                return null;
            if (_nativeLease is not null && !_nativeLease.Retired)
            {
                _nativeLease.ActiveUsers++;
                return _nativeLease;
            }
        }

        await _initGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            string nativeDir;
            string dataDir;
            lock (_stateGate)
            {
                if (_disposed)
                    return null;
                if (_nativeLease is not null && !_nativeLease.Retired)
                {
                    _nativeLease.ActiveUsers++;
                    return _nativeLease;
                }
                if (!VoicevoxAssetPaths.TryResolveSplitDirectories(_explicitDirectory, _store, out nativeDir, out dataDir))
                {
                    _available = false;
                    _nativeDirectory = null;
                    _voiceDataDirectory = null;
                    return null;
                }
                _available = true;
                _nativeDirectory = nativeDir;
                _voiceDataDirectory = dataDir;
            }

            _logger?.LogInformation("Initializing VOICEVOX Nemo TTS engine (native='{0}', data='{1}').", nativeDir, dataDir);
            var loaded = await Task.Run(() => VoicevoxNativeLibrary.Load(nativeDir, dataDir), cancellationToken).ConfigureAwait(false);
            var lease = new NativeLease(loaded, nativeDir, dataDir);
            lock (_stateGate)
            {
                if (_disposed
                    || !string.Equals(_nativeDirectory, nativeDir, StringComparison.OrdinalIgnoreCase)
                    || !string.Equals(_voiceDataDirectory, dataDir, StringComparison.OrdinalIgnoreCase))
                {
                    lease.Retired = true;
                    // Fall through to dispose outside lock.
                }
                else
                {
                    lease.ActiveUsers = 1;
                    _nativeLease = lease;
                    return lease;
                }
            }

            loaded.Dispose();
            return null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger?.LogWarning("Failed to initialize VOICEVOX Nemo TTS engine: {0}", ex.Message);
            throw;
        }
        finally
        {
            _initGate.Release();
        }
    }

    private void ReleaseNativeLease(NativeLease lease)
    {
        var shouldDispose = false;
        lock (_stateGate)
        {
            lease.ActiveUsers--;
            if (lease.Retired && lease.ActiveUsers == 0)
            {
                _pendingDisposal.Remove(lease);
                shouldDispose = true;
            }
        }

        if (shouldDispose)
            lease.Library.Dispose();
    }
}
