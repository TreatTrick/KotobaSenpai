using KotobaSenpai.Core.Anki;
using KotobaSenpai.Core.Logging;
using KotobaSenpai.Core.Speech;

namespace KotobaSenpai.Platform.Windows.Anki;

/// <summary>
/// Synthesizes Anki audio through <see cref="SpeechPlaybackCoordinator"/>'s shared LRU WAV cache
/// and transcodes to 64 kbps mono MP3 with graceful fallback to WAV.
/// </summary>
public sealed class VoicevoxAnkiAudioProvider : IAnkiAudioProvider
{
    private readonly SpeechPlaybackCoordinator _speechCoordinator;
    private readonly IAudioMp3Transcoder _transcoder;
    private readonly ILogger? _logger;
    private int _mp3CodecUnavailable;

    public VoicevoxAnkiAudioProvider(
        SpeechPlaybackCoordinator speechCoordinator,
        IAudioMp3Transcoder transcoder,
        ILogger? logger = null)
    {
        _speechCoordinator = speechCoordinator ?? throw new ArgumentNullException(nameof(speechCoordinator));
        _transcoder = transcoder ?? throw new ArgumentNullException(nameof(transcoder));
        _logger = logger;
    }

    public bool IsAvailable => _speechCoordinator.IsAvailable;

    public AnkiAudioDescriptor? TryDescribe(SpeechUtterance? utterance)
    {
        if (!IsAvailable || utterance is not { HasContent: true })
            return null;

        var serializedKana = VoicevoxKanaSerializer.Serialize(utterance);
        if (string.IsNullOrEmpty(serializedKana))
            return null;

        var styleId = _speechCoordinator.ActiveStyleId;
        var wavFileName = AnkiMediaNaming.BuildVoicevoxAudioFileName(styleId, serializedKana, useWav: true);
        var preferredFileName = Volatile.Read(ref _mp3CodecUnavailable) != 0
            ? wavFileName
            : AnkiMediaNaming.BuildVoicevoxAudioFileName(styleId, serializedKana, useWav: false);

        return new AnkiAudioDescriptor(preferredFileName, wavFileName, styleId, serializedKana);
    }

    public async Task<AnkiAudioData?> SynthesizeAndEncodeAsync(
        SpeechUtterance utterance,
        AnkiAudioDescriptor descriptor,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(utterance);
        ArgumentNullException.ThrowIfNull(descriptor);

        // Pass the descriptor's styleId so mid-export preference changes cannot mismatch the pre-hashed filename.
        var wavBytes = await _speechCoordinator
            .GetOrSynthesizeWavAsync(utterance, descriptor.StyleId, cancellationToken)
            .ConfigureAwait(false);
        if (wavBytes.Length == 0)
            return null;

        if (Volatile.Read(ref _mp3CodecUnavailable) != 0
            || string.Equals(descriptor.PreferredFileName, descriptor.FallbackWavFileName, StringComparison.Ordinal))
        {
            return new AnkiAudioData(descriptor.FallbackWavFileName, Convert.ToBase64String(wavBytes));
        }

        Mp3TranscodeResult transcodeResult;
        try
        {
            transcodeResult = await _transcoder
                .TranscodeAsync(wavBytes, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger?.LogWarning("[ANKI] MP3 transcoder threw unexpectedly; falling back to WAV: {0}", ex.Message);
            return new AnkiAudioData(descriptor.FallbackWavFileName, Convert.ToBase64String(wavBytes));
        }

        if (transcodeResult.Mp3Bytes is { Length: > 0 } mp3Bytes)
            return new AnkiAudioData(descriptor.PreferredFileName, Convert.ToBase64String(mp3Bytes));

        if (transcodeResult.IsCodecPermanentlyUnavailable)
        {
            Volatile.Write(ref _mp3CodecUnavailable, 1);
            _logger?.LogWarning(
                "[ANKI] Media Foundation MP3 encoder is unavailable on this Windows edition; switching Anki audio export to WAV.");
        }
        else
        {
            _logger?.LogWarning("[ANKI] Falling back to WAV for Anki audio export after MP3 transcoding failure.");
        }

        return new AnkiAudioData(descriptor.FallbackWavFileName, Convert.ToBase64String(wavBytes));
    }
}
