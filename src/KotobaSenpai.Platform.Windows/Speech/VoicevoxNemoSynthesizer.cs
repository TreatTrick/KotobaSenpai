using KotobaSenpai.Core.Logging;
using KotobaSenpai.Core.Speech;

namespace KotobaSenpai.Platform.Windows.Speech;

/// <summary>
/// Offline <see cref="ISpeechSynthesizer"/> adapter backed by bundled or downloaded VOICEVOX Nemo assets.
/// Initializes lazily on first synthesis request so app startup stays fast.
/// </summary>
public sealed class VoicevoxNemoSynthesizer : ISpeechSynthesizer, IDisposable
{
    private readonly string? _explicitDirectory;
    private readonly ILogger? _logger;
    private readonly SemaphoreSlim _initGate = new(1, 1);
    private readonly object _stateGate = new();
    private VoicevoxNativeLibrary? _native;
    private string? _resolvedDirectory;
    private bool _available;
    private bool _disposed;

    public VoicevoxNemoSynthesizer(ILogger? logger = null, string? assetDirectory = null)
    {
        _logger = logger;
        _explicitDirectory = assetDirectory;
        _available = VoicevoxAssetPaths.TryResolveAvailableDirectory(_explicitDirectory, out var dir);
        if (_available)
            _resolvedDirectory = dir;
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
        lock (_stateGate)
        {
            if (_disposed)
                return;
            nowAvailable = VoicevoxAssetPaths.TryResolveAvailableDirectory(_explicitDirectory, out var dir);
            changed = nowAvailable != _available || (nowAvailable && !string.Equals(dir, _resolvedDirectory, StringComparison.OrdinalIgnoreCase));
            _available = nowAvailable;
            _resolvedDirectory = nowAvailable ? dir : null;
        }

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
        var native = await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        if (native is null)
            return [];

        return await Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            return native.SynthesizeFromKana(kana, resolvedStyleId, enableInterrogativeUpspeak: true);
        }, cancellationToken).ConfigureAwait(false);
    }

    public void Dispose()
    {
        lock (_stateGate)
        {
            if (_disposed)
                return;
            _disposed = true;
            _available = false;
        }

        _initGate.Wait();
        try
        {
            _native?.Dispose();
            _native = null;
        }
        finally
        {
            _initGate.Release();
            _initGate.Dispose();
        }
    }

    private async Task<VoicevoxNativeLibrary?> EnsureInitializedAsync(CancellationToken cancellationToken)
    {
        lock (_stateGate)
        {
            if (_disposed)
                return null;
            if (_native is not null)
                return _native;
        }

        await _initGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            string? dir;
            lock (_stateGate)
            {
                if (_disposed)
                    return null;
                if (_native is not null)
                    return _native;
                if (!VoicevoxAssetPaths.TryResolveAvailableDirectory(_explicitDirectory, out var resolved))
                {
                    _available = false;
                    _resolvedDirectory = null;
                    return null;
                }
                dir = resolved;
                _available = true;
                _resolvedDirectory = resolved;
            }

            _logger?.LogInformation("Initializing VOICEVOX Nemo TTS engine from '{0}'.", dir);
            var loaded = await Task.Run(() => VoicevoxNativeLibrary.Load(dir), cancellationToken).ConfigureAwait(false);
            lock (_stateGate)
            {
                if (_disposed)
                {
                    loaded.Dispose();
                    return null;
                }
                _native = loaded;
            }
            return loaded;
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
}
