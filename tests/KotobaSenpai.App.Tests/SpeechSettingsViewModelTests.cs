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

    private sealed class StubSynthesizer : ISpeechSynthesizer
    {
        public bool IsAvailable { get; set; }
        public int CallCount { get; private set; }
        public int LastStyleId { get; private set; }
        public event EventHandler? AvailabilityChanged;

        public void SetAvailable(bool available)
        {
            IsAvailable = available;
            AvailabilityChanged?.Invoke(this, EventArgs.Empty);
        }

        public Task<byte[]> SynthesizeWavAsync(SpeechUtterance utterance, int styleId, CancellationToken cancellationToken = default)
        {
            CallCount++;
            LastStyleId = styleId;
            return Task.FromResult<byte[]>([1, 2, 3, 4]);
        }
    }

    private sealed class StubPlayer : IAudioPlayer
    {
        public Task PlayWavAsync(byte[] wavBytes, CancellationToken cancellationToken = default) => Task.CompletedTask;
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
