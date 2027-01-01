using CommunityToolkit.Mvvm.ComponentModel;
using KotobaSenpai.App.Japanese;
using KotobaSenpai.App.Support;
using KotobaSenpai.App.Guidance;
using KotobaSenpai.Core.Assets;

namespace KotobaSenpai.App.ViewModels;

/// <summary>Composes the main window's page state and coordinates its lifetime.</summary>
public sealed partial class MainWindowViewModel(SettingsPageViewModel settings, UniDicInstallController dictionary,
    OnboardingViewModel onboarding, SupportService support, ContextualGuidance guidance, AboutPageViewModel about) : ObservableObject, IDisposable
{
    private bool _disposed;
    private SettingsSection? _pendingSettingsSection;
    public event EventHandler<SettingsSection>? SettingsSectionRequested;
    public SettingsPageViewModel Settings { get; } = settings;
    public UniDicInstallController Dictionary { get; } = dictionary;
    public OnboardingViewModel Onboarding { get; } = onboarding;
    public SupportService Support { get; } = support ?? throw new ArgumentNullException(nameof(support));
    public ContextualGuidance Guidance { get; } = guidance ?? throw new ArgumentNullException(nameof(guidance));
    public AboutPageViewModel About { get; } = about;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Selection))]
    private RecognitionPageViewModel? _recognition;
    public TargetSelectionViewModel? Selection => Recognition?.Selection;

    public void RequestSettingsSection(SettingsSection section)
    {
        if (_disposed) return;
        _pendingSettingsSection = section;
        SettingsSectionRequested?.Invoke(this, section);
    }

    public SettingsSection? ConsumePendingSettingsSection()
    {
        var section = _pendingSettingsSection;
        _pendingSettingsSection = null;
        return section;
    }

    public async Task StopAsync()
    {
        var operations = new[]
        {
            Onboarding.InitializeCommand.ExecutionTask,
            Onboarding.DownloadAssetsCommand.ExecutionTask,
            Onboarding.ContinueAfterAssetsCommand.ExecutionTask,
            Onboarding.NextCommand.ExecutionTask,
            Selection?.SelectWindowCommand.ExecutionTask, Selection?.RetryPreviewCommand.ExecutionTask,
            Recognition?.RecognizeCommand.ExecutionTask, Settings.Llm.CheckConfigurationCommand.ExecutionTask,
            Settings.Assets.CheckForUpdatesCommand.ExecutionTask,
            Settings.Assets.InstallOrUpdateCoreCommand.ExecutionTask,
            Recognition?.StopAsync(),
            Settings.Llm.FetchModelsCommand.ExecutionTask,
            About.CheckCommand.ExecutionTask, About.DownloadCommand.ExecutionTask, About.InstallCommand.ExecutionTask,
        }
        .Concat(Settings.Assets.OptionalPackages.SelectMany(item => new Task?[]
        {
            item.InstallCommand.ExecutionTask,
            item.UpdateCommand.ExecutionTask,
            item.UninstallCommand.ExecutionTask,
        }))
        .OfType<Task>().Where(task => !task.IsCompleted).ToArray();
        Dispose();
        await Task.WhenAll(operations);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        About.Dispose();
        Support?.Dispose();
        Onboarding.Dispose();
        Recognition?.Dispose();
        Settings.Dispose();
    }
}
