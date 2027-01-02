using System.IO;
using KotobaSenpai.Core.Logging;
using KotobaSenpai.Core.Speech;
using KotobaSenpai.Platform.Windows.Anki;
using KotobaSenpai.TestSupport;
using Xunit.Abstractions;

namespace KotobaSenpai.Platform.Windows.Tests.Anki;

public sealed class MediaFoundationMp3TranscoderTests(ITestOutputHelper output)
{
    [Fact]
    public async Task TranscodeAsync_encodes_24khz_pcm_wav_to_compact_valid_mp3()
    {
        var wavBytes = BuildSineWavePcmWav(sampleRate: 24000, durationSeconds: 2.0, frequencyHz: 440.0);
        var transcoder = new MediaFoundationMp3Transcoder();

        var result = await transcoder.TranscodeAsync(wavBytes);

        Assert.False(result.IsCodecPermanentlyUnavailable, "Media Foundation MP3 codec reported permanently unavailable.");
        Assert.NotNull(result.Mp3Bytes);
        var mp3Bytes = result.Mp3Bytes!;
        Assert.True(mp3Bytes.Length > 128, $"Expected non-trivial MP3 output, got {mp3Bytes.Length} bytes.");
        Assert.True(
            mp3Bytes.Length < wavBytes.Length,
            $"Expected MP3 ({mp3Bytes.Length} B) to be smaller than 24 kHz PCM WAV ({wavBytes.Length} B).");
        Assert.True(
            HasValidMp3Header(mp3Bytes),
            $"Output bytes do not start with an ID3 tag or MP3 frame sync header: {Convert.ToHexString(mp3Bytes.AsSpan(0, Math.Min(8, mp3Bytes.Length)))}.");

        output.WriteLine(
            $"MP3 transcode verified: inputWav={wavBytes.Length} bytes, outputMp3={mp3Bytes.Length} bytes, header={Convert.ToHexString(mp3Bytes.AsSpan(0, Math.Min(8, mp3Bytes.Length)))}");
    }

    [Fact]
    public async Task VoicevoxAnkiAudioProvider_uses_descriptor_styleId_and_switches_to_wav_when_codec_unavailable()
    {
        var wavBytes = BuildSineWavePcmWav(sampleRate: 24000, durationSeconds: 0.5, frequencyHz: 440.0);
        var synth = new StubSpeechSynthesizer(wavBytes);
        var prefs = new SpeechPreferences(new MemorySettings());
        using var coordinator = new SpeechPlaybackCoordinator(synth, new NullAudioPlayer(), prefs, new SilentLogger());
        var transcoder = new StubMp3Transcoder();
        var provider = new VoicevoxAnkiAudioProvider(coordinator, transcoder, new SilentLogger());
        var utterance = new SpeechUtterance("猫", [new([new("ネ"), new("コ")], 1)]);

        var descriptor = provider.TryDescribe(utterance)!;
        Assert.EndsWith(".mp3", descriptor.PreferredFileName, StringComparison.Ordinal);

        // Change active style mid-export; SynthesizeAndEncodeAsync must still synthesize descriptor.StyleId.
        prefs.SelectedStyleId = 10007;
        transcoder.NextResult = new Mp3TranscodeResult([0xFF, 0xFB, 0x90, 0x64]);
        var mp3Data = await provider.SynthesizeAndEncodeAsync(utterance, descriptor);
        Assert.NotNull(mp3Data);
        Assert.Equal(descriptor.PreferredFileName, mp3Data!.FileName);
        Assert.Equal(descriptor.StyleId, synth.LastStyleId);

        // Permanent codec unavailability must fall back to WAV and switch future TryDescribe PreferredFileName to .wav.
        transcoder.NextResult = new Mp3TranscodeResult(null, IsCodecPermanentlyUnavailable: true);
        var nextDesc = provider.TryDescribe(utterance)!;
        var fallbackData = await provider.SynthesizeAndEncodeAsync(utterance, nextDesc);
        Assert.NotNull(fallbackData);
        Assert.Equal(nextDesc.FallbackWavFileName, fallbackData!.FileName);

        var afterUnavailable = provider.TryDescribe(utterance)!;
        Assert.EndsWith(".wav", afterUnavailable.PreferredFileName, StringComparison.Ordinal);
        Assert.Equal(afterUnavailable.FallbackWavFileName, afterUnavailable.PreferredFileName);
    }

    [Fact]
    public async Task TranscodeAsync_returns_null_for_invalid_wav_and_propagates_caller_cancellation()
    {
        var transcoder = new MediaFoundationMp3Transcoder();

        var invalidResult = await transcoder.TranscodeAsync([1, 2, 3, 4]);
        Assert.Null(invalidResult.Mp3Bytes);
        Assert.False(invalidResult.IsCodecPermanentlyUnavailable);

        var wavBytes = BuildSineWavePcmWav(sampleRate: 24000, durationSeconds: 0.5, frequencyHz: 440.0);
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => transcoder.TranscodeAsync(wavBytes, cts.Token));
    }

    [Fact]
    public async Task VoicevoxAnkiAudioProvider_falls_back_to_wav_when_transcoder_throws_non_cancellation_exception()
    {
        var wavBytes = BuildSineWavePcmWav(sampleRate: 24000, durationSeconds: 0.5, frequencyHz: 440.0);
        var synth = new StubSpeechSynthesizer(wavBytes);
        var prefs = new SpeechPreferences(new MemorySettings());
        using var coordinator = new SpeechPlaybackCoordinator(synth, new NullAudioPlayer(), prefs, new SilentLogger());
        var logger = new RecordingLogger();
        var transcoder = new StubMp3Transcoder
        {
            NextException = new InvalidOperationException("transcoder crashed"),
        };
        var provider = new VoicevoxAnkiAudioProvider(coordinator, transcoder, logger);
        var utterance = new SpeechUtterance("猫", [new([new("ネ"), new("コ")], 1)]);

        var descriptor = provider.TryDescribe(utterance)!;
        var data = await provider.SynthesizeAndEncodeAsync(utterance, descriptor);

        Assert.NotNull(data);
        Assert.Equal(descriptor.FallbackWavFileName, data!.FileName);
        Assert.Equal(wavBytes, Convert.FromBase64String(data.Base64Data));
        Assert.Single(logger.Warnings);
    }

    private static bool HasValidMp3Header(byte[] bytes)
    {
        if (bytes.Length >= 3 && bytes[0] == 'I' && bytes[1] == 'D' && bytes[2] == '3')
            return true;
        return bytes.Length >= 2 && bytes[0] == 0xFF && (bytes[1] & 0xE0) == 0xE0;
    }

    private static byte[] BuildSineWavePcmWav(int sampleRate, double durationSeconds, double frequencyHz)
    {
        var sampleCount = (int)(sampleRate * durationSeconds);
        var dataLength = sampleCount * 2;
        using var stream = new MemoryStream(44 + dataLength);
        using var writer = new BinaryWriter(stream);

        writer.Write("RIFF"u8);
        writer.Write(36 + dataLength);
        writer.Write("WAVE"u8);
        writer.Write("fmt "u8);
        writer.Write(16);
        writer.Write((short)1); // PCM
        writer.Write((short)1); // mono
        writer.Write(sampleRate);
        writer.Write(sampleRate * 2); // byte rate
        writer.Write((short)2); // block align
        writer.Write((short)16); // bits per sample
        writer.Write("data"u8);
        writer.Write(dataLength);

        for (var i = 0; i < sampleCount; i++)
        {
            var sample = (short)(Math.Sin(2.0 * Math.PI * frequencyHz * i / sampleRate) * 16000);
            writer.Write(sample);
        }

        return stream.ToArray();
    }

    private sealed class StubMp3Transcoder : IAudioMp3Transcoder
    {
        public Mp3TranscodeResult NextResult { get; set; } = new(null);
        public Exception? NextException { get; set; }

        public Task<Mp3TranscodeResult> TranscodeAsync(byte[] wavBytes, CancellationToken cancellationToken = default)
            => NextException is not null
                ? Task.FromException<Mp3TranscodeResult>(NextException)
                : Task.FromResult(NextResult);
    }

    private sealed class StubSpeechSynthesizer(byte[] wavBytes) : ISpeechSynthesizer
    {
        public bool IsAvailable => true;
        public int LastStyleId { get; private set; }
        public event EventHandler? AvailabilityChanged { add { } remove { } }

        public Task<byte[]> SynthesizeWavAsync(SpeechUtterance utterance, int styleId, CancellationToken cancellationToken = default)
        {
            LastStyleId = styleId;
            return Task.FromResult(wavBytes);
        }
    }

    private sealed class NullAudioPlayer : IAudioPlayer
    {
        public Task PlayWavAsync(byte[] wavBytes, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public void Stop() { }
    }

    private sealed class SilentLogger : ILogger
    {
        public void Log(LogLevel level, Exception? exception, string message, params object[] args) { }
    }

    private sealed class RecordingLogger : ILogger
    {
        public List<string> Warnings { get; } = [];
        public void Log(LogLevel level, Exception? exception, string message, params object[] args)
        {
            if (level == LogLevel.Warning)
                Warnings.Add(args.Length == 0 ? message : string.Format(System.Globalization.CultureInfo.InvariantCulture, message, args));
        }
    }

    private sealed class MemorySettings : SettingsStub
    {
        private readonly Dictionary<string, string?> _values = new(StringComparer.Ordinal);
        public override string? GetValue(string key) => _values.GetValueOrDefault(key);
        public override void SetValue(string key, string? value)
        {
            if (value is null)
                _values.Remove(key);
            else
                _values[key] = value;
        }
    }
}
