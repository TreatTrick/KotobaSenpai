using System.Buffers.Binary;
using System.IO;
using KotobaSenpai.Core.Speech;
using KotobaSenpai.Platform.Windows.Speech;

namespace KotobaSenpai.Platform.Windows.Tests.Speech;

public sealed class VoicevoxNemoSynthesizerTests
{
    [Fact]
    public async Task Missing_asset_directory_reports_unavailable_without_throwing()
    {
        var missingDir = Path.Combine(Path.GetTempPath(), "kotoba-missing-tts-" + Guid.NewGuid().ToString("N"));
        using var synthesizer = new VoicevoxNemoSynthesizer(assetDirectory: missingDir);

        Assert.False(synthesizer.IsAvailable);
        var wav = await synthesizer.SynthesizeWavAsync(SpeechProsodyBuilder.FromPreviewSample(), SpeechVoiceCatalog.DefaultStyleId);
        Assert.Empty(wav);
    }

    [RequiresAssetsFact(TestAssetRequirement.VoicevoxNemo)]
    [Trait("Category", "RequiresAssets")]
    public async Task Synthesizes_valid_non_silent_wav_for_all_nine_voices_and_pitch_pairs()
    {
        var assetDir = TestAssetLocator.TryResolveVoicevoxNemoDir();
        Assert.NotNull(assetDir);

        using var synthesizer = new VoicevoxNemoSynthesizer(assetDirectory: assetDir);
        Assert.True(synthesizer.IsAvailable);

        var testWord = new SpeechUtterance("こんにちは", [new([new("コ"), new("ン"), new("ニ"), new("チ"), new("ワ")], 0)]);
        foreach (var voice in SpeechVoiceCatalog.All)
        {
            var wav = await synthesizer.SynthesizeWavAsync(testWord, voice.StyleId);
            AssertValidNonSilentPcmWav(wav, $"voice {voice.StyleId} ({voice.SpeakerName})");
        }

        var minimalPairs = new[]
        {
            new SpeechUtterance("橋が(heiban)", [new([new("ハ"), new("シ"), new("ガ")], 0)]),
            new SpeechUtterance("橋が(odaka)", [new([new("ハ"), new("シ"), new("ガ")], 2)]),
            new SpeechUtterance("人気(ひとけ)", [new([new("ヒ"), new("ト"), new("ケ")], 0)]),
            new SpeechUtterance("人気(にんき)", [new([new("ニ"), new("ン"), new("キ")], 0)]),
            new SpeechUtterance("頭を垂れた", [
                new([new("コ"), new("ー"), new("ベ"), new("オ")], 0),
                new([new("タ"), new("レ"), new("タ")], 1),
            ]),
            new SpeechUtterance("ほんとう？", [
                new([new("ホ"), new("ン"), new("ト"), new("ー")], 0, IsInterrogative: true),
            ]),
        };

        foreach (var utterance in minimalPairs)
        {
            var wav = await synthesizer.SynthesizeWavAsync(utterance, SpeechVoiceCatalog.DefaultStyleId);
            AssertValidNonSilentPcmWav(wav, utterance.DisplayText);
        }
    }

    private static void AssertValidNonSilentPcmWav(byte[] wav, string label)
    {
        Assert.True(WaveOutAudioPlayer.TryParsePcmWav(wav, out var format, out var dataOffset, out var dataLength),
            $"Expected valid RIFF/WAVE PCM payload for {label}.");
        Assert.Equal((ushort)1, format.FormatTag);
        Assert.Equal((ushort)1, format.Channels);
        Assert.Equal(24000u, format.SamplesPerSec);
        Assert.Equal((ushort)16, format.BitsPerSample);
        Assert.True(dataLength > 1000, $"Audio payload unexpectedly short for {label}: {dataLength} bytes.");

        var hasNonSilentSample = false;
        for (var i = dataOffset; i + 1 < dataOffset + dataLength; i += 2)
        {
            var sample = BinaryPrimitives.ReadInt16LittleEndian(wav.AsSpan(i, 2));
            if (Math.Abs(sample) > 100)
            {
                hasNonSilentSample = true;
                break;
            }
        }
        Assert.True(hasNonSilentSample, $"Expected non-silent PCM waveform for {label}.");
    }

    [Fact]
    public async Task Lease_synthesis_gate_serializes_concurrent_calls_and_defers_dispose_until_active_users_complete()
    {
        var dirs = new VoicevoxNemoSynthesizer.ResolvedDirectories("native", "voice", "openjtalk");
        var firstEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var releaseFirst = new ManualResetEventSlim(false);
        var maxConcurrent = 0;
        var active = 0;
        var disposedCount = 0;

        var session = new StubNativeSession(
            synthesize: () =>
            {
                var current = Interlocked.Increment(ref active);
                UpdateMax(ref maxConcurrent, current);
                try
                {
                    if (firstEntered.TrySetResult())
                        releaseFirst.Wait(TimeSpan.FromSeconds(5));
                    return [1, 2, 3, 4];
                }
                finally
                {
                    Interlocked.Decrement(ref active);
                }
            },
            onDispose: () => Interlocked.Increment(ref disposedCount));

        var synthesizer = new VoicevoxNemoSynthesizer(
            (_, _, _) => session,
            () => dirs);

        var utterance = new SpeechUtterance("猫", [new([new("ネ"), new("コ")], 1)]);
        var firstTask = synthesizer.SynthesizeWavAsync(utterance, SpeechVoiceCatalog.DefaultStyleId);
        await firstEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var secondTask = synthesizer.SynthesizeWavAsync(utterance, SpeechVoiceCatalog.DefaultStyleId);

        // Disposing while synthesis is in flight must not dispose the active session or throw ObjectDisposedException.
        synthesizer.Dispose();
        Assert.Equal(0, Volatile.Read(ref disposedCount));

        releaseFirst.Set();
        var results = await Task.WhenAll(firstTask, secondTask).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(1, Volatile.Read(ref maxConcurrent));
        Assert.Equal(1, Volatile.Read(ref disposedCount));
        Assert.All(results, bytes => Assert.Equal([1, 2, 3, 4], bytes));
    }

    [Fact]
    public async Task Concurrent_dispose_during_native_load_disposes_discarded_lease_cleanly()
    {
        var dirs = new VoicevoxNemoSynthesizer.ResolvedDirectories("native", "voice", "openjtalk");
        var loaderEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var releaseLoader = new ManualResetEventSlim(false);
        var disposedCount = 0;
        var synthesizeCalls = 0;

        var synthesizer = new VoicevoxNemoSynthesizer(
            (_, _, _) =>
            {
                loaderEntered.TrySetResult();
                releaseLoader.Wait(TimeSpan.FromSeconds(5));
                return new StubNativeSession(
                    () =>
                    {
                        Interlocked.Increment(ref synthesizeCalls);
                        return [9];
                    },
                    () => Interlocked.Increment(ref disposedCount));
            },
            () => dirs);

        var utterance = new SpeechUtterance("猫", [new([new("ネ"), new("コ")], 1)]);
        var synthTask = synthesizer.SynthesizeWavAsync(utterance, SpeechVoiceCatalog.DefaultStyleId);
        await loaderEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var disposeTask = Task.Run(synthesizer.Dispose);
        // Wait deterministically for Dispose() to set _disposed = true before it blocks on _initGate.Wait().
        Assert.True(SpinWait.SpinUntil(() => !synthesizer.IsAvailable, TimeSpan.FromSeconds(5)));
        releaseLoader.Set();

        var result = await synthTask.WaitAsync(TimeSpan.FromSeconds(5));
        await disposeTask.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Empty(result);
        Assert.Equal(0, Volatile.Read(ref synthesizeCalls));
        Assert.Equal(1, Volatile.Read(ref disposedCount));
    }

    private static void UpdateMax(ref int target, int candidate)
    {
        int snapshot;
        do
        {
            snapshot = Volatile.Read(ref target);
            if (candidate <= snapshot)
                return;
        }
        while (Interlocked.CompareExchange(ref target, candidate, snapshot) != snapshot);
    }

    private sealed class StubNativeSession(Func<byte[]> synthesize, Action onDispose) : IVoicevoxNativeSession
    {
        public byte[] SynthesizeFromKana(string kana, uint styleId, bool enableInterrogativeUpspeak)
            => synthesize();

        public void Dispose() => onDispose();
    }
}
