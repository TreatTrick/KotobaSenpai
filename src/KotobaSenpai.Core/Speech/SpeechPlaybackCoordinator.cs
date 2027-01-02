using KotobaSenpai.Core.Logging;

namespace KotobaSenpai.Core.Speech;

/// <summary>Lifecycle phase reported while coordinating a speech playback request.</summary>
public enum SpeechPlaybackPhase
{
    Loading,
    Playing,
    Completed,
}

/// <summary>
/// Coordinates TTS synthesis and audio playback with interruption semantics and a bounded LRU WAV cache.
/// </summary>
public sealed class SpeechPlaybackCoordinator : IDisposable
{
    private const int MaxCacheEntries = 64;

    private readonly ISpeechSynthesizer _synthesizer;
    private readonly IAudioPlayer _player;
    private readonly SpeechPreferences _preferences;
    private readonly ILogger _logger;
    private readonly object _cacheGate = new();
    private readonly Dictionary<(int StyleId, string Kana), LinkedListNode<CacheEntry>> _cacheMap = new();
    private readonly LinkedList<CacheEntry> _cacheOrder = new();
    private readonly object _playbackGate = new();
    private CancellationTokenSource? _activeCts;
    private bool _disposed;

    public SpeechPlaybackCoordinator(
        ISpeechSynthesizer synthesizer,
        IAudioPlayer player,
        SpeechPreferences preferences,
        ILogger logger)
    {
        _synthesizer = synthesizer ?? throw new ArgumentNullException(nameof(synthesizer));
        _player = player ?? throw new ArgumentNullException(nameof(player));
        _preferences = preferences ?? throw new ArgumentNullException(nameof(preferences));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _synthesizer.AvailabilityChanged += OnSynthesizerAvailabilityChanged;
    }

    public bool IsAvailable => _synthesizer.IsAvailable;

    public int ActiveStyleId => SpeechVoiceCatalog.ResolveOrDefault(_preferences.SelectedStyleId).StyleId;

    public event EventHandler? AvailabilityChanged;

    /// <summary>
    /// Returns synthesized 24 kHz mono PCM WAV bytes from the shared LRU cache (or synthesizes on cache miss)
    /// without touching <see cref="IAudioPlayer"/> or interrupting active playback.
    /// </summary>
    public async Task<byte[]> GetOrSynthesizeWavAsync(
        SpeechUtterance utterance,
        int? styleIdOverride = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(utterance);
        if (_disposed || !IsAvailable || !utterance.HasContent)
            return [];

        var serializedKana = VoicevoxKanaSerializer.Serialize(utterance);
        if (string.IsNullOrEmpty(serializedKana))
            return [];

        var styleId = SpeechVoiceCatalog.ResolveOrDefault(styleIdOverride ?? _preferences.SelectedStyleId).StyleId;
        var cached = TryGetCached(styleId, serializedKana);
        if (cached is not null)
            return cached;

        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            var wavBytes = await _synthesizer.SynthesizeWavAsync(utterance, styleId, cancellationToken).ConfigureAwait(false);
            if (wavBytes.Length > 0)
                StoreCached(styleId, serializedKana, wavBytes);
            return wavBytes;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Speech synthesis failed for style {0} ({1}): {2}", styleId, serializedKana, ex.Message);
            return [];
        }
    }

    public async Task SpeakAsync(
        SpeechUtterance utterance,
        int? styleIdOverride = null,
        CancellationToken cancellationToken = default,
        Action<SpeechPlaybackPhase>? onPhaseChanged = null)
    {
        ArgumentNullException.ThrowIfNull(utterance);
        if (_disposed || !IsAvailable || !utterance.HasContent)
            return;

        var serializedKana = VoicevoxKanaSerializer.Serialize(utterance);
        if (string.IsNullOrEmpty(serializedKana))
            return;

        var styleId = SpeechVoiceCatalog.ResolveOrDefault(styleIdOverride ?? _preferences.SelectedStyleId).StyleId;
        var currentCts = BeginNewPlayback(cancellationToken);
        var token = currentCts.Token;

        try
        {
            var wavBytes = TryGetCached(styleId, serializedKana);
            if (wavBytes is null)
            {
                token.ThrowIfCancellationRequested();
                ReportPhase(onPhaseChanged, SpeechPlaybackPhase.Loading);
                wavBytes = await _synthesizer.SynthesizeWavAsync(utterance, styleId, token).ConfigureAwait(false);
                if (wavBytes.Length > 0)
                    StoreCached(styleId, serializedKana, wavBytes);
            }

            token.ThrowIfCancellationRequested();
            if (wavBytes.Length > 0)
            {
                ReportPhase(onPhaseChanged, SpeechPlaybackPhase.Playing);
                await _player.PlayWavAsync(wavBytes, token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // Expected when superseded by a newer click or stopped.
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Speech playback failed for style {0} ({1}): {2}", styleId, serializedKana, ex.Message);
        }
        finally
        {
            EndPlayback(currentCts);
            ReportPhase(onPhaseChanged, SpeechPlaybackPhase.Completed);
        }
    }

    private void ReportPhase(Action<SpeechPlaybackPhase>? callback, SpeechPlaybackPhase phase)
    {
        if (callback is null)
            return;
        try
        {
            callback(phase);
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Speech phase callback failed for {0}: {1}", phase, ex.Message);
        }
    }

    public void Stop()
    {
        CancellationTokenSource? previous;
        lock (_playbackGate)
        {
            previous = _activeCts;
            _activeCts = null;
        }
        previous?.Cancel();
        previous?.Dispose();
        _player.Stop();
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _synthesizer.AvailabilityChanged -= OnSynthesizerAvailabilityChanged;
        Stop();
    }

    private void OnSynthesizerAvailabilityChanged(object? sender, EventArgs e)
        => AvailabilityChanged?.Invoke(this, EventArgs.Empty);

    private CancellationTokenSource BeginNewPlayback(CancellationToken callerToken)
    {
        CancellationTokenSource? previous;
        var next = CancellationTokenSource.CreateLinkedTokenSource(callerToken);
        lock (_playbackGate)
        {
            previous = _activeCts;
            _activeCts = next;
        }
        previous?.Cancel();
        previous?.Dispose();
        _player.Stop();
        return next;
    }

    private void EndPlayback(CancellationTokenSource completed)
    {
        lock (_playbackGate)
        {
            if (ReferenceEquals(_activeCts, completed))
                _activeCts = null;
        }
        completed.Dispose();
    }

    private byte[]? TryGetCached(int styleId, string kana)
    {
        lock (_cacheGate)
        {
            if (!_cacheMap.TryGetValue((styleId, kana), out var node))
                return null;
            _cacheOrder.Remove(node);
            _cacheOrder.AddFirst(node);
            return node.Value.WavBytes;
        }
    }

    private void StoreCached(int styleId, string kana, byte[] wavBytes)
    {
        lock (_cacheGate)
        {
            var key = (styleId, kana);
            if (_cacheMap.TryGetValue(key, out var existing))
            {
                existing.Value = new CacheEntry(key, wavBytes);
                _cacheOrder.Remove(existing);
                _cacheOrder.AddFirst(existing);
                return;
            }

            while (_cacheOrder.Count >= MaxCacheEntries)
            {
                var oldest = _cacheOrder.Last!;
                _cacheOrder.RemoveLast();
                _cacheMap.Remove(oldest.Value.Key);
            }

            var node = new LinkedListNode<CacheEntry>(new CacheEntry(key, wavBytes));
            _cacheOrder.AddFirst(node);
            _cacheMap[key] = node;
        }
    }

    private sealed record CacheEntry((int StyleId, string Kana) Key, byte[] WavBytes);
}
