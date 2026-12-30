using KotobaSenpai.Core.Logging;
using KotobaSenpai.Core.Speech;
using KotobaSenpai.TestSupport;

namespace KotobaSenpai.Core.Tests.Speech;

public sealed class SpeechPlaybackCoordinatorTests
{
    [Fact]
    public async Task Unavailable_synthesizer_skips_synthesis_and_playback()
    {
        var synth = new FakeSynthesizer { IsAvailable = false };
        var player = new FakeAudioPlayer();
        var prefs = new SpeechPreferences(new MemorySettings());
        using var coordinator = new SpeechPlaybackCoordinator(synth, player, prefs, new SilentLogger());

        await coordinator.SpeakAsync(SpeechProsodyBuilder.FromPreviewSample());

        Assert.Equal(0, synth.CallCount);
        Assert.Equal(0, player.PlayCount);
    }

    [Fact]
    public async Task Repeated_utterance_with_same_voice_reuses_cache()
    {
        var synth = new FakeSynthesizer { IsAvailable = true };
        var player = new FakeAudioPlayer();
        var prefs = new SpeechPreferences(new MemorySettings());
        using var coordinator = new SpeechPlaybackCoordinator(synth, player, prefs, new SilentLogger());
        var sample = SpeechProsodyBuilder.FromPreviewSample();

        await coordinator.SpeakAsync(sample);
        await coordinator.SpeakAsync(sample);

        Assert.Equal(1, synth.CallCount);
        Assert.Equal(2, player.PlayCount);
    }

    [Fact]
    public async Task Changing_voice_bypasses_cache_for_previous_style()
    {
        var synth = new FakeSynthesizer { IsAvailable = true };
        var player = new FakeAudioPlayer();
        var prefs = new SpeechPreferences(new MemorySettings());
        using var coordinator = new SpeechPlaybackCoordinator(synth, player, prefs, new SilentLogger());
        var sample = SpeechProsodyBuilder.FromPreviewSample();

        await coordinator.SpeakAsync(sample);
        prefs.SelectedStyleId = 10007;
        await coordinator.SpeakAsync(sample);

        Assert.Equal(2, synth.CallCount);
        Assert.Equal(10007, synth.LastStyleId);
    }

    [Fact]
    public async Task New_speak_request_stops_previous_playback()
    {
        var synth = new FakeSynthesizer { IsAvailable = true };
        var player = new FakeAudioPlayer();
        var prefs = new SpeechPreferences(new MemorySettings());
        using var coordinator = new SpeechPlaybackCoordinator(synth, player, prefs, new SilentLogger());

        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        player.NextWait = gate.Task;
        var first = coordinator.SpeakAsync(SpeechProsodyBuilder.FromPreviewSample());

        player.NextWait = Task.CompletedTask;
        await coordinator.SpeakAsync(new SpeechUtterance("あ", [new([new("ア")], 1)]));
        gate.TrySetResult();
        await first;

        Assert.True(player.StopCount >= 2);
    }

    [Fact]
    public void Preferences_persist_and_reject_unknown_style_ids()
    {
        var settings = new MemorySettings();
        var prefs = new SpeechPreferences(settings);
        Assert.Equal(SpeechVoiceCatalog.DefaultStyleId, prefs.SelectedStyleId);
        Assert.Equal(9, SpeechVoiceCatalog.All.Count);

        prefs.SelectedStyleId = 10002;
        var restored = new SpeechPreferences(settings);
        Assert.Equal(10002, restored.SelectedStyleId);

        restored.SelectedStyleId = 99999;
        Assert.Equal(SpeechVoiceCatalog.DefaultStyleId, restored.SelectedStyleId);
    }

    private sealed class FakeSynthesizer : ISpeechSynthesizer
    {
        public bool IsAvailable { get; set; }
        public int CallCount { get; private set; }
        public int LastStyleId { get; private set; }
        public event EventHandler? AvailabilityChanged { add { } remove { } }

        public Task<byte[]> SynthesizeWavAsync(SpeechUtterance utterance, int styleId, CancellationToken cancellationToken = default)
        {
            CallCount++;
            LastStyleId = styleId;
            return Task.FromResult<byte[]>([1, 2, 3, 4]);
        }
    }

    private sealed class FakeAudioPlayer : IAudioPlayer
    {
        public int PlayCount { get; private set; }
        public int StopCount { get; private set; }
        public Task NextWait { get; set; } = Task.CompletedTask;

        public async Task PlayWavAsync(byte[] wavBytes, CancellationToken cancellationToken = default)
        {
            PlayCount++;
            var wait = NextWait;
            await wait.WaitAsync(cancellationToken);
        }

        public void Stop() => StopCount++;
    }

    private sealed class MemorySettings : SettingsStub
    {
        private readonly Dictionary<string, string?> _values = [];
        public override string? GetValue(string key) => _values.GetValueOrDefault(key);
        public override void SetValue(string key, string? value) => _values[key] = value;
    }

    private sealed class SilentLogger : ILogger
    {
        public void Log(LogLevel level, Exception? exception, string message, params object[] args) { }
    }
}
