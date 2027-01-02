using System.Globalization;
using KotobaSenpai.App.ViewModels;
using KotobaSenpai.Core.Speech;
using KotobaSenpai.TestSupport;

namespace KotobaSenpai.App.Tests;

public sealed class SpeechSettingsViewModelTests
{
    [Fact]
    public void Exposes_all_nine_voicevox_nemo_voices_with_required_attribution()
    {
        var settings = new MemorySettings();
        var prefs = new SpeechPreferences(settings);
        var synth = new StubSynthesizer { IsAvailable = true };
        using var coordinator = new SpeechPlaybackCoordinator(synth, new StubPlayer(), prefs, ViewModelDependencies.Logger);
        using var vm = new SpeechSettingsViewModel(prefs, coordinator, new StubInstaller(synth), ViewModelDependencies.Localizer(), ViewModelDependencies.UiThread(), ViewModelDependencies.Logger);

        Assert.Equal(9, vm.Voices.Count);
        Assert.Equal(
            [10005, 10007, 10004, 10003, 10008, 10006, 10001, 10000, 10002],
            vm.Voices.Select(voice => voice.StyleId).ToArray());
        Assert.All(vm.Voices, voice => Assert.Contains("VOICEVOX Nemo:", voice.DisplayLabel, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Preview_uses_selected_voice_and_persists_selection()
    {
        var settings = new MemorySettings();
        var prefs = new SpeechPreferences(settings);
        var synth = new StubSynthesizer { IsAvailable = true };
        using var coordinator = new SpeechPlaybackCoordinator(synth, new StubPlayer(), prefs, ViewModelDependencies.Logger);
        using var vm = new SpeechSettingsViewModel(prefs, coordinator, new StubInstaller(synth), ViewModelDependencies.Localizer(), ViewModelDependencies.UiThread(), ViewModelDependencies.Logger);

        vm.SelectedStyleId = 10001;
        await vm.PreviewVoiceCommand.ExecuteAsync(null);

        Assert.Equal("10001", settings.GetValue(SpeechPreferences.VoiceStyleIdKey));
        Assert.Equal(10001, synth.LastStyleId);
        Assert.Equal(1, synth.CallCount);
    }

    [Fact]
    public async Task Unavailable_voice_pack_shows_install_button_and_enables_preview_after_install()
    {
        var settings = new MemorySettings();
        var prefs = new SpeechPreferences(settings);
        var synth = new StubSynthesizer { IsAvailable = false };
        var installer = new StubInstaller(synth);
        var localizer = LocalizerFactory.Create(new CultureInfo("en"));
        using var coordinator = new SpeechPlaybackCoordinator(synth, new StubPlayer(), prefs, ViewModelDependencies.Logger);
        using var vm = new SpeechSettingsViewModel(prefs, coordinator, installer, localizer, ViewModelDependencies.UiThread(), ViewModelDependencies.Logger);

        Assert.False(vm.IsVoicePackAvailable);
        Assert.True(vm.ShowInstallButton);
        Assert.Contains("Settings", vm.PreviewTooltip, StringComparison.Ordinal);

        await vm.PreviewVoiceCommand.ExecuteAsync(null);
        Assert.Equal(0, synth.CallCount);

        await vm.InstallVoicePackCommand.ExecuteAsync(null);

        Assert.True(installer.InstallCount == 1);
        Assert.True(vm.IsVoicePackAvailable);
        Assert.False(vm.ShowInstallButton);

        await vm.PreviewVoiceCommand.ExecuteAsync(null);
        Assert.Equal(1, synth.CallCount);
    }

    [Fact]
    public async Task Uncached_preview_tracks_loading_until_playback_starts_and_cached_preview_stays_false()
    {
        var settings = new MemorySettings();
        var prefs = new SpeechPreferences(settings);
        var synth = new StubSynthesizer { IsAvailable = true };
        var player = new StubPlayer();
        using var coordinator = new SpeechPlaybackCoordinator(synth, player, prefs, ViewModelDependencies.Logger);
        using var vm = new SpeechSettingsViewModel(prefs, coordinator, new StubInstaller(synth), ViewModelDependencies.Localizer(), ViewModelDependencies.UiThread(), ViewModelDependencies.Logger);

        var synthGate = synth.QueuePendingSynthesis();
        var firstPlayback = player.QueuePendingPlayback();

        Assert.False(vm.IsPreviewLoading);
        var firstPreview = vm.PreviewVoiceCommand.ExecuteAsync(null);
        Assert.True(vm.IsPreviewLoading);

        synthGate.SetResult([1, 2, 3, 4]);
        await firstPlayback.Started.Task;
        Assert.False(vm.IsPreviewLoading);

        firstPlayback.Release.SetResult();
        await firstPreview;
        Assert.False(vm.IsPreviewLoading);

        var loadingChanges = 0;
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SpeechSettingsViewModel.IsPreviewLoading))
                loadingChanges++;
        };

        var cachedPlayback = player.QueuePendingPlayback();
        var secondPreview = vm.PreviewVoiceCommand.ExecuteAsync(null);
        await cachedPlayback.Started.Task;
        Assert.False(vm.IsPreviewLoading);
        Assert.Equal(0, loadingChanges);

        cachedPlayback.Release.SetResult();
        await secondPreview;
        Assert.Equal(1, synth.CallCount);
        Assert.Equal(0, loadingChanges);
    }

    [Fact]
    public async Task Superseding_preview_and_dispose_never_leave_loading_stuck()
    {
        var settings = new MemorySettings();
        var prefs = new SpeechPreferences(settings);
        var synth = new StubSynthesizer { IsAvailable = true };
        var player = new StubPlayer();
        using var coordinator = new SpeechPlaybackCoordinator(synth, player, prefs, ViewModelDependencies.Logger);
        using var vm = new SpeechSettingsViewModel(prefs, coordinator, new StubInstaller(synth), ViewModelDependencies.Localizer(), ViewModelDependencies.UiThread(), ViewModelDependencies.Logger);

        var firstSynth = synth.QueuePendingSynthesis();
        var firstPreview = vm.PreviewVoiceCommand.ExecuteAsync(null);
        Assert.True(vm.IsPreviewLoading);

        vm.SelectedStyleId = 10002;
        var secondSynth = synth.QueuePendingSynthesis();
        var secondPreview = vm.PreviewVoiceCommand.ExecuteAsync(null);
        Assert.True(vm.IsPreviewLoading);

        firstSynth.SetResult([1, 2, 3, 4]);
        await firstPreview;
        // Superseded request finishing must not clear the newer request's loading indicator.
        Assert.True(vm.IsPreviewLoading);

        secondSynth.SetResult([1, 2, 3, 4]);
        await secondPreview;
        Assert.False(vm.IsPreviewLoading);

        vm.SelectedStyleId = 10003;
        var disposedSynth = synth.QueuePendingSynthesis();
        var thirdPreview = vm.PreviewVoiceCommand.ExecuteAsync(null);
        Assert.True(vm.IsPreviewLoading);

        vm.Dispose();
        Assert.False(vm.IsPreviewLoading);
        disposedSynth.SetResult([1, 2, 3, 4]);
        await thirdPreview;
        Assert.False(vm.IsPreviewLoading);
    }

    [Fact]
    public async Task Voice_pack_becoming_unavailable_resets_preview_loading()
    {
        var settings = new MemorySettings();
        var prefs = new SpeechPreferences(settings);
        var synth = new StubSynthesizer { IsAvailable = true };
        var player = new StubPlayer();
        using var coordinator = new SpeechPlaybackCoordinator(synth, player, prefs, ViewModelDependencies.Logger);
        using var vm = new SpeechSettingsViewModel(prefs, coordinator, new StubInstaller(synth), ViewModelDependencies.Localizer(), ViewModelDependencies.UiThread(), ViewModelDependencies.Logger);

        var synthGate = synth.QueuePendingSynthesis();
        var previewTask = vm.PreviewVoiceCommand.ExecuteAsync(null);
        Assert.True(vm.IsPreviewLoading);

        synth.SetAvailable(false);
        Assert.False(vm.IsVoicePackAvailable);
        Assert.False(vm.IsPreviewLoading);

        synthGate.SetResult([1, 2, 3, 4]);
        await previewTask;
        Assert.False(vm.IsPreviewLoading);
    }

    private sealed class StubSynthesizer : ISpeechSynthesizer
    {
        private readonly Queue<TaskCompletionSource<byte[]>> _pending = new();
        public bool IsAvailable { get; set; }
        public int CallCount { get; private set; }
        public int LastStyleId { get; private set; }
        public event EventHandler? AvailabilityChanged;

        public TaskCompletionSource<byte[]> QueuePendingSynthesis()
        {
            var tcs = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
            _pending.Enqueue(tcs);
            return tcs;
        }

        public void SetAvailable(bool available)
        {
            IsAvailable = available;
            AvailabilityChanged?.Invoke(this, EventArgs.Empty);
        }

        public Task<byte[]> SynthesizeWavAsync(SpeechUtterance utterance, int styleId, CancellationToken cancellationToken = default)
        {
            CallCount++;
            LastStyleId = styleId;
            if (_pending.Count > 0)
                return _pending.Dequeue().Task.WaitAsync(cancellationToken);
            return Task.FromResult<byte[]>([1, 2, 3, 4]);
        }
    }

    private sealed class PendingPlayback
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed class StubPlayer : IAudioPlayer
    {
        private readonly Queue<PendingPlayback> _pending = new();

        public PendingPlayback QueuePendingPlayback()
        {
            var entry = new PendingPlayback();
            _pending.Enqueue(entry);
            return entry;
        }

        public async Task PlayWavAsync(byte[] wavBytes, CancellationToken cancellationToken = default)
        {
            if (_pending.Count > 0)
            {
                var entry = _pending.Dequeue();
                entry.Started.TrySetResult();
                await entry.Release.Task.WaitAsync(cancellationToken);
            }
        }

        public void Stop() { }
    }

    private sealed class StubInstaller(StubSynthesizer synth) : IVoicePackInstaller
    {
        public bool IsInstalled => synth.IsAvailable;
        public int InstallCount { get; private set; }

        public Task InstallAsync(IProgress<VoicePackInstallProgress>? progress, CancellationToken cancellationToken = default)
        {
            InstallCount++;
            progress?.Report(new VoicePackInstallProgress(VoicePackInstallStage.Downloading, 50));
            synth.SetAvailable(true);
            progress?.Report(new VoicePackInstallProgress(VoicePackInstallStage.Completed, 100));
            return Task.CompletedTask;
        }
    }

    private sealed class MemorySettings : SettingsStub
    {
        private readonly Dictionary<string, string?> _values = [];
        public override string? GetValue(string key) => _values.GetValueOrDefault(key);
        public override void SetValue(string key, string? value) => _values[key] = value;
    }
}
