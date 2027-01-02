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
        IVoicevoxNativeSession library,
        string nativeDirectory,
        string voiceModelDirectory,
        string openJtalkDirectory)
    {
        public IVoicevoxNativeSession Library { get; } = library;
        public SemaphoreSlim SynthesisGate { get; } = new(1, 1);
        public string NativeDirectory { get; } = nativeDirectory;
        public string VoiceModelDirectory { get; } = voiceModelDirectory;
        public string OpenJtalkDirectory { get; } = openJtalkDirectory;
        public int ActiveUsers;
        public bool Retired;

        public void DisposeResources()
        {
            Library.Dispose();
            SynthesisGate.Dispose();
        }
    }

    private readonly string? _explicitDirectory;
    private readonly IAssetPackageStore? _store;
    private readonly IAssetPackageManager? _packageManager;
    private readonly ILogger? _logger;
    private readonly Func<string, string, string, IVoicevoxNativeSession> _sessionLoader;
    private readonly Func<ResolvedDirectories?> _directoryResolver;
    private readonly SemaphoreSlim _initGate = new(1, 1);
    private readonly object _stateGate = new();
    private readonly List<NativeLease> _pendingDisposal = [];
    private NativeLease? _nativeLease;
    private string? _nativeDirectory;
    private string? _voiceModelDirectory;
    private string? _openJtalkDirectory;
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
        _sessionLoader = VoicevoxNativeLibrary.Load;
        _directoryResolver = () => VoicevoxAssetPaths.TryResolveSplitDirectories(
            _explicitDirectory, _store, out var nativeDir, out var voiceModelDir, out var openJtalkDir)
            ? new ResolvedDirectories(nativeDir, voiceModelDir, openJtalkDir)
            : null;
        if (_directoryResolver() is { } resolved)
        {
            _available = true;
            _nativeDirectory = resolved.NativeDirectory;
            _voiceModelDirectory = resolved.VoiceModelDirectory;
            _openJtalkDirectory = resolved.OpenJtalkDirectory;
        }
        if (_packageManager is not null)
            _packageManager.PackageChanged += OnPackageChanged;
    }

    internal VoicevoxNemoSynthesizer(
        Func<string, string, string, IVoicevoxNativeSession> sessionLoader,
        Func<ResolvedDirectories?> directoryResolver,
        ILogger? logger = null)
    {
        _sessionLoader = sessionLoader ?? throw new ArgumentNullException(nameof(sessionLoader));
        _directoryResolver = directoryResolver ?? throw new ArgumentNullException(nameof(directoryResolver));
        _logger = logger;
        if (_directoryResolver() is { } resolved)
        {
            _available = true;
            _nativeDirectory = resolved.NativeDirectory;
            _voiceModelDirectory = resolved.VoiceModelDirectory;
            _openJtalkDirectory = resolved.OpenJtalkDirectory;
        }
    }

    internal readonly record struct ResolvedDirectories(
        string NativeDirectory,
        string VoiceModelDirectory,
        string OpenJtalkDirectory);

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
        string? newVoiceModelDir = null;
        string? newOpenJtalkDir = null;
        NativeLease? leaseToDispose = null;

        lock (_stateGate)
        {
            if (_disposed)
                return;
            var resolved = _directoryResolver();
            nowAvailable = resolved is not null;
            if (resolved is { } dirs)
            {
                newNativeDir = dirs.NativeDirectory;
                newVoiceModelDir = dirs.VoiceModelDirectory;
                newOpenJtalkDir = dirs.OpenJtalkDirectory;
            }

            changed = nowAvailable != _available
                || (nowAvailable && (
                    !string.Equals(newNativeDir, _nativeDirectory, StringComparison.OrdinalIgnoreCase)
                    || !string.Equals(newVoiceModelDir, _voiceModelDirectory, StringComparison.OrdinalIgnoreCase)
                    || !string.Equals(newOpenJtalkDir, _openJtalkDirectory, StringComparison.OrdinalIgnoreCase)));
            _available = nowAvailable;
            _nativeDirectory = newNativeDir;
            _voiceModelDirectory = newVoiceModelDir;
            _openJtalkDirectory = newOpenJtalkDir;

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
        leaseToDispose?.DisposeResources();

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
            await lease.SynthesisGate.WaitAsync(cancellationToken).ConfigureAwait(false);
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
                lease.SynthesisGate.Release();
            }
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

        leaseToDispose?.DisposeResources();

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
            postInitLease?.DisposeResources();
        }
        finally
        {
            _initGate.Release();
            _initGate.Dispose();
        }
    }

    private void OnPackageChanged(object? sender, string packageId)
    {
        if (string.Equals(packageId, AssetPackageIds.TtsVoicevoxNemo, StringComparison.Ordinal)
            || string.Equals(packageId, AssetPackageIds.TtsOpenJtalkDic, StringComparison.Ordinal))
        {
            RefreshAvailability();
        }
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
            string voiceModelDir;
            string openJtalkDir;
            lock (_stateGate)
            {
                if (_disposed)
                    return null;
                if (_nativeLease is not null && !_nativeLease.Retired)
                {
                    _nativeLease.ActiveUsers++;
                    return _nativeLease;
                }
                if (_directoryResolver() is not { } resolved)
                {
                    _available = false;
                    _nativeDirectory = null;
                    _voiceModelDirectory = null;
                    _openJtalkDirectory = null;
                    return null;
                }
                nativeDir = resolved.NativeDirectory;
                voiceModelDir = resolved.VoiceModelDirectory;
                openJtalkDir = resolved.OpenJtalkDirectory;
                _available = true;
                _nativeDirectory = nativeDir;
                _voiceModelDirectory = voiceModelDir;
                _openJtalkDirectory = openJtalkDir;
            }

            _logger?.LogInformation(
                "Initializing VOICEVOX Nemo TTS engine (native='{0}', voiceModel='{1}', openJtalk='{2}').",
                nativeDir, voiceModelDir, openJtalkDir);
            var loaded = await Task.Run(
                () => _sessionLoader(nativeDir, voiceModelDir, openJtalkDir),
                cancellationToken).ConfigureAwait(false);
            var lease = new NativeLease(loaded, nativeDir, voiceModelDir, openJtalkDir);
            lock (_stateGate)
            {
                if (_disposed
                    || !string.Equals(_nativeDirectory, nativeDir, StringComparison.OrdinalIgnoreCase)
                    || !string.Equals(_voiceModelDirectory, voiceModelDir, StringComparison.OrdinalIgnoreCase)
                    || !string.Equals(_openJtalkDirectory, openJtalkDir, StringComparison.OrdinalIgnoreCase))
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

            lease.DisposeResources();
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
            lease.DisposeResources();
    }
}
