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
    public async Task Uncached_playback_emits_loading_playing_and_completed_phases()
    {
        var synth = new FakeSynthesizer { IsAvailable = true };
        var player = new FakeAudioPlayer();
        var prefs = new SpeechPreferences(new MemorySettings());
        using var coordinator = new SpeechPlaybackCoordinator(synth, player, prefs, new SilentLogger());

        var synthGate = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        var playGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        synth.NextSynthesis = synthGate.Task;
        player.NextWait = playGate.Task;

        var phases = new List<SpeechPlaybackPhase>();
        var speakTask = coordinator.SpeakAsync(
            SpeechProsodyBuilder.FromPreviewSample(),
            onPhaseChanged: phases.Add);

        Assert.Equal([SpeechPlaybackPhase.Loading], phases);

        synthGate.SetResult([1, 2, 3, 4]);
        await player.PlayStarted.Task;
        Assert.Equal([SpeechPlaybackPhase.Loading, SpeechPlaybackPhase.Playing], phases);

        playGate.SetResult();
        await speakTask;
        Assert.Equal([SpeechPlaybackPhase.Loading, SpeechPlaybackPhase.Playing, SpeechPlaybackPhase.Completed], phases);
    }

    [Fact]
    public async Task Cached_playback_skips_loading_phase()
    {
        var synth = new FakeSynthesizer { IsAvailable = true };
        var player = new FakeAudioPlayer();
        var prefs = new SpeechPreferences(new MemorySettings());
        using var coordinator = new SpeechPlaybackCoordinator(synth, player, prefs, new SilentLogger());
        var sample = SpeechProsodyBuilder.FromPreviewSample();

        await coordinator.SpeakAsync(sample);

        var phases = new List<SpeechPlaybackPhase>();
        await coordinator.SpeakAsync(sample, onPhaseChanged: phases.Add);

        Assert.Equal(1, synth.CallCount);
        Assert.Equal([SpeechPlaybackPhase.Playing, SpeechPlaybackPhase.Completed], phases);
    }

    [Fact]
    public async Task Cancelled_during_synthesis_emits_loading_and_completed_only()
    {
        var synth = new FakeSynthesizer { IsAvailable = true };
        var player = new FakeAudioPlayer();
        var prefs = new SpeechPreferences(new MemorySettings());
        using var coordinator = new SpeechPlaybackCoordinator(synth, player, prefs, new SilentLogger());

        var synthGate = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        synth.NextSynthesis = synthGate.Task;

        using var cts = new CancellationTokenSource();
        var phases = new List<SpeechPlaybackPhase>();
        var speakTask = coordinator.SpeakAsync(
            SpeechProsodyBuilder.FromPreviewSample(),
            cancellationToken: cts.Token,
            onPhaseChanged: phases.Add);

        Assert.Equal([SpeechPlaybackPhase.Loading], phases);

        await cts.CancelAsync();
        await speakTask;

        Assert.Equal([SpeechPlaybackPhase.Loading, SpeechPlaybackPhase.Completed], phases);
        Assert.Equal(0, player.PlayCount);
    }

    [Fact]
    public async Task Synthesis_failure_and_empty_wav_always_emit_completed()
    {
        var synth = new FakeSynthesizer { IsAvailable = true };
        var player = new FakeAudioPlayer();
        var prefs = new SpeechPreferences(new MemorySettings());
        using var coordinator = new SpeechPlaybackCoordinator(synth, player, prefs, new SilentLogger());
        var sample = SpeechProsodyBuilder.FromPreviewSample();

        synth.NextSynthesis = Task.FromException<byte[]>(new InvalidOperationException("boom"));
        var failurePhases = new List<SpeechPlaybackPhase>();
        await coordinator.SpeakAsync(sample, onPhaseChanged: failurePhases.Add);
        Assert.Equal([SpeechPlaybackPhase.Loading, SpeechPlaybackPhase.Completed], failurePhases);

        synth.NextSynthesis = Task.FromResult(Array.Empty<byte>());
        var emptyPhases = new List<SpeechPlaybackPhase>();
        await coordinator.SpeakAsync(sample, onPhaseChanged: emptyPhases.Add);
        Assert.Equal([SpeechPlaybackPhase.Loading, SpeechPlaybackPhase.Completed], emptyPhases);
        Assert.Equal(0, player.PlayCount);
    }

    [Fact]
    public async Task Throwing_phase_callback_does_not_break_playback_or_caching()
    {
        var synth = new FakeSynthesizer { IsAvailable = true };
        var player = new FakeAudioPlayer();
        var prefs = new SpeechPreferences(new MemorySettings());
        using var coordinator = new SpeechPlaybackCoordinator(synth, player, prefs, new SilentLogger());
        var sample = SpeechProsodyBuilder.FromPreviewSample();

        await coordinator.SpeakAsync(sample, onPhaseChanged: _ => throw new InvalidOperationException("callback failed"));
        await coordinator.SpeakAsync(sample, onPhaseChanged: _ => throw new InvalidOperationException("callback failed"));

        Assert.Equal(1, synth.CallCount);
        Assert.Equal(2, player.PlayCount);
    }

    [Fact]
    public async Task Superseded_synthesis_returning_bytes_after_cts_dispose_logs_no_warning_or_playing_phase()
    {
        var synth = new FakeSynthesizer { IsAvailable = true, IgnoreCancellationToken = true };
        var player = new FakeAudioPlayer();
        var prefs = new SpeechPreferences(new MemorySettings());
        var logger = new RecordingLogger();
        using var coordinator = new SpeechPlaybackCoordinator(synth, player, prefs, logger);

        var firstGate = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        synth.NextSynthesis = firstGate.Task;
        var firstPhases = new List<SpeechPlaybackPhase>();
        var firstTask = coordinator.SpeakAsync(
            SpeechProsodyBuilder.FromPreviewSample(),
            onPhaseChanged: firstPhases.Add);

        Assert.Equal([SpeechPlaybackPhase.Loading], firstPhases);

        // Superseding call cancels and disposes the first CTS while the first native synthesis is still running.
        await coordinator.SpeakAsync(new SpeechUtterance("あ", [new([new("ア")], 1)]));

        firstGate.SetResult([1, 2, 3, 4]);
        await firstTask;

        Assert.Equal([SpeechPlaybackPhase.Loading, SpeechPlaybackPhase.Completed], firstPhases);
        Assert.Equal(1, player.PlayCount);
        Assert.Empty(logger.Warnings);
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

    [Fact]
    public async Task GetOrSynthesizeWavAsync_reuses_lru_cache_without_playing_and_handles_failure_and_cancellation()
    {
        var synth = new FakeSynthesizer { IsAvailable = true };
        var player = new FakeAudioPlayer();
        var prefs = new SpeechPreferences(new MemorySettings());
        var logger = new RecordingLogger();
        using var coordinator = new SpeechPlaybackCoordinator(synth, player, prefs, logger);
        var sample = SpeechProsodyBuilder.FromPreviewSample();

        Assert.Equal(SpeechVoiceCatalog.DefaultStyleId, coordinator.ActiveStyleId);

        // Populate cache via SpeakAsync, then verify GetOrSynthesizeWavAsync hits cache without touching player.
        await coordinator.SpeakAsync(sample);
        Assert.Equal(1, synth.CallCount);
        Assert.Equal(1, player.PlayCount);

        var cached = await coordinator.GetOrSynthesizeWavAsync(sample);
        Assert.Equal([1, 2, 3, 4], cached);
        Assert.Equal(1, synth.CallCount);
        Assert.Equal(1, player.PlayCount);

        // Non-cancellation synthesis failure returns empty array and logs warning.
        var other = new SpeechUtterance("猫", [new([new("ネ"), new("コ")], 1)]);
        synth.NextSynthesis = Task.FromException<byte[]>(new InvalidOperationException("synthesis failed"));
        Assert.Empty(await coordinator.GetOrSynthesizeWavAsync(other));
        Assert.Single(logger.Warnings);

        // Caller cancellation is rethrown.
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => coordinator.GetOrSynthesizeWavAsync(other, cancellationToken: cts.Token));

        // Unavailable synthesizer returns empty bytes.
        synth.IsAvailable = false;
        Assert.Empty(await coordinator.GetOrSynthesizeWavAsync(other));
    }

    private sealed class FakeSynthesizer : ISpeechSynthesizer
    {
        public bool IsAvailable { get; set; }
        public bool IgnoreCancellationToken { get; set; }
        public int CallCount { get; private set; }
        public int LastStyleId { get; private set; }
        public Task<byte[]>? NextSynthesis { get; set; }
        public event EventHandler? AvailabilityChanged { add { } remove { } }

        public Task<byte[]> SynthesizeWavAsync(SpeechUtterance utterance, int styleId, CancellationToken cancellationToken = default)
        {
            CallCount++;
            LastStyleId = styleId;
            if (NextSynthesis is { } next)
            {
                NextSynthesis = null;
                return IgnoreCancellationToken ? next : next.WaitAsync(cancellationToken);
            }
            return Task.FromResult<byte[]>([1, 2, 3, 4]);
        }
    }

    private sealed class FakeAudioPlayer : IAudioPlayer
    {
        public int PlayCount { get; private set; }
        public int StopCount { get; private set; }
        public Task NextWait { get; set; } = Task.CompletedTask;
        public TaskCompletionSource PlayStarted { get; private set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task PlayWavAsync(byte[] wavBytes, CancellationToken cancellationToken = default)
        {
            PlayCount++;
            PlayStarted.TrySetResult();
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

    private sealed class RecordingLogger : ILogger
    {
        public List<string> Warnings { get; } = [];
        public void Log(LogLevel level, Exception? exception, string message, params object[] args)
        {
            if (level >= LogLevel.Warning)
                Warnings.Add(string.Format(System.Globalization.CultureInfo.InvariantCulture, message, args));
        }
    }
}
