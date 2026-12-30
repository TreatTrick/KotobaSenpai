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
}
