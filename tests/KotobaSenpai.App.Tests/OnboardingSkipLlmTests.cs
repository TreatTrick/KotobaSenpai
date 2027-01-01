using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using KotobaSenpai.App.Guidance;
using KotobaSenpai.App.Japanese;
using KotobaSenpai.App.Localization;
using KotobaSenpai.App.Onboarding;
using KotobaSenpai.App.Resources;
using KotobaSenpai.App.Shortcuts;
using KotobaSenpai.App.ViewModels;
using KotobaSenpai.App.Views;
using KotobaSenpai.Core.Llm;
using KotobaSenpai.Core.Settings;
using KotobaSenpai.Core.Shortcuts;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;

namespace KotobaSenpai.App.Tests;

[Collection("DesktopPresentation")]
public sealed class OnboardingSkipLlmTests
{
    [Fact]
    public async Task Llm_toggle_preserves_credentials_and_successful_check_auto_enables()
    {
        var settings = new DesktopPresentationFixture.MemorySettings();
        settings.SetValue(LlmSettingsKeys.Endpoint, "https://api.example.com/v1");
        settings.SetValue(LlmSettingsKeys.ApiKey, "secret-key");
        settings.SetValue(LlmSettingsKeys.Model, "gpt-test");
        var localizer = new ResourceManagerStringLocalizer();
        var detector = new DesktopPresentationFixture.PreviewDetector { Fail = false };
        var catalog = new DesktopPresentationFixture.EmptyCatalog();
        var prefs = new LlmAnalysisPreferences(settings);
        using var llm = new LlmSettingsViewModel(
            settings, catalog, localizer, new LlmConfigurationService(settings, detector, catalog), prefs);

        Assert.True(llm.IsLlmEnabled);
        Assert.False(llm.ShowLocalModeNotice);

        llm.IsLlmEnabled = false;
        Assert.False(prefs.Enabled);
        Assert.Equal("false", settings.GetValue(LlmSettingsKeys.Enabled));
        Assert.True(llm.ShowLocalModeNotice);
        Assert.Equal("https://api.example.com/v1", settings.GetValue(LlmSettingsKeys.Endpoint));
        Assert.Equal("secret-key", settings.GetValue(LlmSettingsKeys.ApiKey));
        Assert.Equal("gpt-test", settings.GetValue(LlmSettingsKeys.Model));

        await llm.CheckConfigurationCommand.ExecuteAsync(null);
        Assert.True(llm.IsConfigurationUsable);
        Assert.True(llm.IsLlmEnabled);
        Assert.True(prefs.Enabled);
        Assert.Equal("true", settings.GetValue(LlmSettingsKeys.Enabled));
        Assert.False(llm.ShowLocalModeNotice);
    }

    [Fact]
    public async Task Onboarding_view_model_skip_sets_local_mode_and_updates_ready_summary()
    {
        var settings = new DesktopPresentationFixture.MemorySettings();
        settings.SetValue(LlmSettingsKeys.Model, "test-model");
        var localizer = new ResourceManagerStringLocalizer();
        localizer.ApplyCulture(new CultureInfo("en"));
        var prefs = new LlmAnalysisPreferences(settings);
        using var llm = new LlmSettingsViewModel(
            settings,
            new DesktopPresentationFixture.EmptyCatalog(),
            localizer,
            new LlmConfigurationService(settings, new DesktopPresentationFixture.PreviewDetector(), new DesktopPresentationFixture.EmptyCatalog()),
            prefs);
        using var assets = ViewModelDependencies.Assets(localizer);
        using var onboarding = new OnboardingViewModel(
            settings,
            localizer,
            () => new(DictionaryReady: true, ModelReady: false, HasTarget: true, TargetReady: true, LlmEnabled: llm.IsLlmEnabled),
            _ => Task.CompletedTask,
            () => Task.CompletedTask,
            () => { },
            assets,
            () => llm.IsLlmEnabled = false,
            llm);

        await onboarding.InitializeCommand.ExecuteAsync(null);
        Assert.Equal(OnboardingStep.Model, onboarding.Step);
        Assert.True(onboarding.ShowSkipModel);
        Assert.True(onboarding.SkipModelCommand.CanExecute(null));

        onboarding.SkipModelCommand.Execute(null);
        Assert.False(llm.IsLlmEnabled);
        Assert.False(prefs.Enabled);
        Assert.Equal(OnboardingStep.Window, onboarding.Step);
        Assert.False(onboarding.ShowSkipModel);
        Assert.Equal(localizer.Get(ResourceKeys.Onboarding_ReadyLocalMode), onboarding.ReadyModelSummary);

        llm.IsLlmEnabled = true;
        Assert.Equal("test-model", onboarding.ReadyModelSummary);
    }

    [Fact]
    public Task Onboarding_skip_button_and_llm_toggle_switch_render_cleanly()
        => DesktopScenarioRunner.RunAsync("onboarding-skip-llm");

    internal static void CheckOnboardingSkipLlm(Application application)
    {
        var previousLocalization = application.Resources[LocalizationHost.ResourceKey];
        var localizer = new ResourceManagerStringLocalizer();
        localizer.ApplyCulture(new CultureInfo("en"));
        using var localization = new LocalizationHost(localizer);
        application.Resources[LocalizationHost.ResourceKey] = localization;

        var settings = new DesktopPresentationFixture.MemorySettings();
        settings.SetValue(LlmSettingsKeys.Endpoint, "https://api.example.com/v1");
        settings.SetValue(LlmSettingsKeys.ApiKey, "secret-key");
        settings.SetValue(LlmSettingsKeys.Model, "gpt-test");
        var prefs = new LlmAnalysisPreferences(settings);
        var language = new LanguageService(localizer, settings, applyGlobalCulture: _ => { });
        language.Initialize();
        var catalog = new DesktopPresentationFixture.EmptyCatalog();
        using var llm = new LlmSettingsViewModel(
            settings, catalog, localizer,
            new LlmConfigurationService(settings, new DesktopPresentationFixture.PreviewDetector(), catalog),
            prefs);
        using var shortcuts = new ReadingShortcutCoordinator(settings, new NoOpShortcutRegistrar());
        shortcuts.Start();
        using var shortcutSettings = new ShortcutSettingsViewModel(shortcuts, localizer);
        using var assets = ViewModelDependencies.Assets(localizer);
        using var settingsVm = new SettingsPageViewModel(
            settings, language, llm, localizer, language,
            new OverlayAppearanceViewModel(settings, localizer),
            new CaptureBorderPreferences(settings),
            new SentenceTranslationPreferences(settings),
            shortcutSettings,
            ViewModelDependencies.Speech(settings, localizer),
            ViewModelDependencies.Anki(settings, localizer),
            ViewModelDependencies.DiagnosticBundleExporter(),
            ViewModelDependencies.Logger,
            ViewModelDependencies.Ocr(settings, localizer),
            assets);
        using var dictionary = new UniDicInstallController(
            new DictionaryInstallerStub(), new UserMessageResolver(localizer), localizer);
        using var onboarding = new OnboardingViewModel(
            settings,
            localizer,
            () => new(DictionaryReady: true, ModelReady: false, HasTarget: true, TargetReady: true, LlmEnabled: llm.IsLlmEnabled),
            _ => Task.CompletedTask,
            () => Task.CompletedTask,
            () => { },
            assets,
            () => llm.IsLlmEnabled = false,
            llm);
        using var main = new MainWindowViewModel(
            settingsVm, dictionary, onboarding,
            ViewModelDependencies.Support(),
            new ContextualGuidance(settings, ViewModelDependencies.Logger),
            ViewModelDependencies.About());

        Window? host = null;
        try
        {
            onboarding.InitializeCommand.ExecuteAsync(null).GetAwaiter().GetResult();

            var onboardingPage = new OnboardingPage { DataContext = main };
            var background = (System.Windows.Media.Brush)application.FindResource("SolidBackgroundFillColorBaseBrush");
            var foreground = (System.Windows.Media.Brush)application.FindResource("TextFillColorPrimaryBrush");
            var frame = new Border { Background = background, Child = onboardingPage };
            System.Windows.Documents.TextElement.SetForeground(frame, foreground);
            host = new Window
            {
                Content = frame,
                Background = background,
                Width = 1080,
                Height = 760,
                Left = -10000,
                Top = -10000,
                WindowStyle = WindowStyle.None,
                ShowActivated = false,
                ShowInTaskbar = false,
            };
            host.Show();
            WaitForMs(150);
            onboardingPage.UpdateLayout();

            var skipButton = Assert.IsType<Wpf.Ui.Controls.Button>(onboardingPage.FindName("SkipModelButton"));
            var nextButton = Assert.IsType<Wpf.Ui.Controls.Button>(onboardingPage.FindName("NextButton"));
            Assert.True(skipButton.IsVisible);
            Assert.True(skipButton.ActualWidth > 0);
            Assert.True(skipButton.TranslatePoint(new Point(skipButton.ActualWidth, 0), onboardingPage).X
                <= nextButton.TranslatePoint(new Point(0, 0), onboardingPage).X + 1.0);

            DesktopPresentationFixture.SavePreview(frame, "onboarding-skip-llm-model");

            var modelSettings = new ModelSettingsView { DataContext = settingsVm };
            host.Content = modelSettings;
            host.Width = 760;
            host.Height = 420;
            WaitForMs(100);
            modelSettings.UpdateLayout();

            var llmSwitch = Assert.IsType<ToggleSwitch>(modelSettings.FindName("LlmEnabledSwitch"));
            var noticeText = Assert.IsType<System.Windows.Controls.TextBlock>(modelSettings.FindName("LlmLocalModeNoticeText"));
            Assert.Equal(true, llmSwitch.IsChecked);
            Assert.Equal(Visibility.Collapsed, noticeText.Visibility);

            llmSwitch.IsChecked = false;
            WaitForMs(80);
            modelSettings.UpdateLayout();
            Assert.False(prefs.Enabled);
            Assert.Equal(Visibility.Visible, noticeText.Visibility);
            Assert.Equal(localizer.Get(ResourceKeys.Llm_LocalModeNotice), noticeText.Text);
        }
        finally
        {
            host?.Close();
            application.Resources[LocalizationHost.ResourceKey] = previousLocalization;
        }
    }

    private static void WaitForMs(int milliseconds)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(milliseconds) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            frame.Continue = false;
        };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }

    private sealed class NoOpShortcutRegistrar : IGlobalShortcutRegistrar
    {
        public event EventHandler<int>? Triggered { add { } remove { } }
        public bool TryRegister(int registrationId, ShortcutGesture gesture, out int error) { error = 0; return true; }
        public void Unregister(int registrationId) { }
        public void Dispose() { }
    }
}
