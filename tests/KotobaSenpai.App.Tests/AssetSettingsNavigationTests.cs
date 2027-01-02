using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using KotobaSenpai.App.Controls;
using KotobaSenpai.App.Guidance;
using KotobaSenpai.App.Japanese;
using KotobaSenpai.App.Localization;
using KotobaSenpai.App.Navigation;
using KotobaSenpai.App.Resources;
using KotobaSenpai.App.Shortcuts;
using KotobaSenpai.App.ViewModels;
using KotobaSenpai.App.Views;
using KotobaSenpai.App.Views.Onboarding;
using KotobaSenpai.Core.Assets;
using KotobaSenpai.Core.Llm;
using KotobaSenpai.Core.Settings;
using KotobaSenpai.Core.Shortcuts;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;

namespace KotobaSenpai.App.Tests;

[Collection("DesktopPresentation")]
public sealed class AssetSettingsNavigationTests
{
    [Fact]
    public void Navigator_requests_target_settings_section_on_ui_thread()
    {
        var settings = new DesktopPresentationFixture.MemorySettings();
        var localizer = new ResourceManagerStringLocalizer();
        var language = new LanguageService(localizer, settings, applyGlobalCulture: _ => { });
        language.Initialize();
        using var llm = ViewModelDependencies.Llm(settings, new DesktopPresentationFixture.EmptyCatalog(), localizer);
        using var shortcuts = new ReadingShortcutCoordinator(settings, new NoOpShortcutRegistrar());
        shortcuts.Start();
        using var shortcutSettings = new ShortcutSettingsViewModel(shortcuts, localizer);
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
            ViewModelDependencies.Assets(localizer));
        using var dictionary = new UniDicInstallController(
            new DictionaryInstallerStub(), new UserMessageResolver(localizer), localizer);
        using var onboarding = ViewModelDependencies.Onboarding(
            settings, localizer, () => new(true, true), _ => Task.CompletedTask, () => Task.CompletedTask);
        using var main = new MainWindowViewModel(
            settingsVm, dictionary, onboarding,
            ViewModelDependencies.Support(),
            new ContextualGuidance(settings, ViewModelDependencies.Logger),
            ViewModelDependencies.About());

        var navigator = new WpfAssetSettingsNavigator(main, ViewModelDependencies.UiThread());
        SettingsSection? received = null;
        main.SettingsSectionRequested += (_, section) => received = section;

        navigator.NavigateTo(SettingsSection.SpeechVoicePack);

        Assert.Equal(SettingsSection.SpeechVoicePack, received);
        Assert.Equal(SettingsSection.SpeechVoicePack, main.ConsumePendingSettingsSection());
        Assert.Null(main.ConsumePendingSettingsSection());
    }

    [Fact]
    public Task Onboarding_assets_setup_renders_without_zip_import_ui()
        => DesktopScenarioRunner.RunAsync("onboarding-assets");

    [Fact]
    public Task Settings_assets_section_renders_update_badge_and_no_core_uninstall()
        => DesktopScenarioRunner.RunAsync("settings-assets");

    internal static void CheckOnboardingAssets(Application application)
    {
        var previousLocalization = application.Resources[LocalizationHost.ResourceKey];
        var localizer = new ResourceManagerStringLocalizer();
        localizer.ApplyCulture(new CultureInfo("en"));
        using var localization = new LocalizationHost(localizer);
        application.Resources[LocalizationHost.ResourceKey] = localization;

        var settings = new DesktopPresentationFixture.MemorySettings();
        settings.SetValue("Language", CultureInfo.CurrentUICulture.Name);
        settings.SetValue(ContextualGuidance.MainCompletionKey, ContextualGuidance.CompletedValue);
        var manager = new FakeAssetPackageManager(coreInstalled: false);
        using var assets = ViewModelDependencies.Assets(localizer, manager);
        var language = new LanguageService(localizer, settings, applyGlobalCulture: _ => { });
        language.Initialize();
        using var llm = ViewModelDependencies.Llm(settings, new DesktopPresentationFixture.EmptyCatalog(), localizer);
        using var shortcuts = new ReadingShortcutCoordinator(settings, new NoOpShortcutRegistrar());
        shortcuts.Start();
        using var shortcutSettings = new ShortcutSettingsViewModel(shortcuts, localizer);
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
        using var onboarding = ViewModelDependencies.Onboarding(
            settings, localizer, () => new(false, false, AssetsRequireDownload: !assets.IsCoreReady),
            _ => Task.CompletedTask, () => Task.CompletedTask, assets);
        using var main = new MainWindowViewModel(
            settingsVm, dictionary, onboarding,
            ViewModelDependencies.Support(),
            new ContextualGuidance(settings, ViewModelDependencies.Logger),
            ViewModelDependencies.About());

        Window? host = null;
        try
        {
            onboarding.InitializeCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            Assert.True(onboarding.IsAssetsSetupVisible);

            KotobaSenpai.App.Themes.BrandAccentManager.Apply(ApplicationTheme.Dark);
            ApplicationThemeManager.Apply(ApplicationTheme.Dark, WindowBackdropType.Mica, false);
            KotobaSenpai.App.Themes.BrandAccentManager.Apply(ApplicationTheme.Dark);
            var page = new OnboardingPage { DataContext = main };
            host = new Window
            {
                Content = page,
                Width = 960,
                Height = 680,
                Left = -10000,
                Top = -10000,
                WindowStyle = WindowStyle.None,
                ShowActivated = false,
                ShowInTaskbar = false,
            };
            host.Show();
            page.Dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
            page.UpdateLayout();

            var prep = Assert.Single(DesktopPresentationFixture.Descendants(page).OfType<OnboardingPreparationView>());
            var setupPanel = Assert.Single(DesktopPresentationFixture.Descendants(prep).OfType<StackPanel>(),
                panel => panel.Tag as string == "OnboardingAssetsSetupPanel");
            Assert.True(setupPanel.IsVisible);
            var downloadButton = Assert.IsType<Wpf.Ui.Controls.Button>(page.FindName("DownloadAssetsButton"));
            Assert.True(downloadButton.IsVisible);

            AssertNoZipImportUi(page);
        }
        finally
        {
            host?.Close();
            application.Resources[LocalizationHost.ResourceKey] = previousLocalization;
        }
    }

    internal static void CheckSettingsAssets(Application application)
    {
        var previousLocalization = application.Resources[LocalizationHost.ResourceKey];
        var localizer = new ResourceManagerStringLocalizer();
        localizer.ApplyCulture(new CultureInfo("en"));
        using var localization = new LocalizationHost(localizer);
        application.Resources[LocalizationHost.ResourceKey] = localization;

        var settings = new DesktopPresentationFixture.MemorySettings();
        settings.SetValue("Language", CultureInfo.CurrentUICulture.Name);
        settings.SetValue(ContextualGuidance.MainCompletionKey, ContextualGuidance.CompletedValue);
        var manager = new FakeAssetPackageManager(coreInstalled: true);
        manager.SetStatus(
            AssetPackageIds.Jmdict,
            AssetPackageState.UpdateAvailable,
            FakeAssetPackageManager.MakeInstalled(AssetPackageIds.Jmdict, "1.0.0", 42L * 1024 * 1024),
            FakeAssetPackageManager.MakeRelease("1.1.0", 45L * 1024 * 1024));
        manager.SetStatus(
            AssetPackageIds.TtsOpenJtalkDic,
            AssetPackageState.Installed,
            FakeAssetPackageManager.MakeInstalled(AssetPackageIds.TtsOpenJtalkDic, "1.11.1", 25L * 1024 * 1024),
            FakeAssetPackageManager.MakeRelease("1.11.1", 25L * 1024 * 1024));
        manager.SetStatus(
            AssetPackageIds.TtsVoicevoxNemo,
            AssetPackageState.Installed,
            FakeAssetPackageManager.MakeInstalled(AssetPackageIds.TtsVoicevoxNemo, "0.18.0", 115L * 1024 * 1024),
            FakeAssetPackageManager.MakeRelease("0.18.0", 115L * 1024 * 1024));
        using var assets = ViewModelDependencies.Assets(localizer, manager);
        var language = new LanguageService(localizer, settings, applyGlobalCulture: _ => { });
        language.Initialize();
        using var llm = ViewModelDependencies.Llm(settings, new DesktopPresentationFixture.EmptyCatalog(), localizer);
        using var shortcuts = new ReadingShortcutCoordinator(settings, new NoOpShortcutRegistrar());
        shortcuts.Start();
        using var shortcutSettings = new ShortcutSettingsViewModel(shortcuts, localizer);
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
        using var onboarding = ViewModelDependencies.Onboarding(
            settings, localizer, () => new(true, true), _ => Task.CompletedTask, () => Task.CompletedTask, assets);
        using var main = new MainWindowViewModel(
            settingsVm, dictionary, onboarding,
            ViewModelDependencies.Support(),
            new ContextualGuidance(settings, ViewModelDependencies.Logger),
            ViewModelDependencies.About());

        Window? host = null;
        try
        {
            KotobaSenpai.App.Themes.BrandAccentManager.Apply(ApplicationTheme.Dark);
            ApplicationThemeManager.Apply(ApplicationTheme.Dark, WindowBackdropType.Mica, false);
            KotobaSenpai.App.Themes.BrandAccentManager.Apply(ApplicationTheme.Dark);
            var view = new MainContentView { DataContext = main };
            host = new Window
            {
                Content = view,
                Width = 1120,
                Height = 760,
                Left = -10000,
                Top = -10000,
                WindowStyle = WindowStyle.None,
                ShowActivated = false,
                ShowInTaskbar = false,
            };
            host.Show();
            view.Dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);

            var navigator = new WpfAssetSettingsNavigator(main, ViewModelDependencies.UiThread());
            navigator.AttachWindow(host);
            // Navigate directly to SpeechVoicePack from the unvisited Recognize tab and verify scroll offset.
            navigator.NavigateTo(SettingsSection.SpeechVoicePack);
            view.Dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
            view.Dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
            view.UpdateLayout();

            var nav = Assert.IsType<TabControl>(view.FindName("MainNavigation"));
            Assert.Equal(1, nav.SelectedIndex);
            Assert.True(assets.HasAnyUpdates);
            var settingsPage = Assert.IsType<SettingsPage>(view.FindName("SettingsView"));
            var scrollViewer = Assert.IsType<ScrollViewer>(settingsPage.FindName("SettingsScrollViewer"));
            Assert.True(scrollViewer.VerticalOffset > 0, "Deep-link navigation to SpeechVoicePack must scroll SettingsScrollViewer.");

            var coreCard = Assert.IsType<SettingsCard>(settingsPage.FindName("CoreAssetCard"));
            Assert.True(coreCard.IsVisible);

            // Verify deep-link scrolling works for VerticalOcr as well, then return to Assets for capture.
            settingsPage.ScrollToSection(SettingsSection.VerticalOcr);
            Assert.True(scrollViewer.VerticalOffset > 0, "Deep-link navigation to VerticalOcr must scroll SettingsScrollViewer.");
            settingsPage.ScrollToSection(SettingsSection.Assets);
            view.Dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
            view.UpdateLayout();

            // Duplicate optional asset list is removed from the top Models & Resources section.
            Assert.Null(settingsPage.FindName("OptionalAssetsList"));

            // Verify Core card has no Uninstall button.
            var coreButtons = DesktopPresentationFixture.Descendants(coreCard).OfType<System.Windows.Controls.Button>().ToArray();
            Assert.DoesNotContain(coreButtons, b => b.Content?.ToString()?.Contains("Uninstall", StringComparison.OrdinalIgnoreCase) == true);

            // Verify feature-owned lifecycle cards expose the expected controls and status.
            var speechUninstallButton = Assert.IsType<Wpf.Ui.Controls.Button>(settingsPage.FindName("SpeechUninstallButton"));
            var speechStatusText = Assert.IsType<System.Windows.Controls.TextBlock>(settingsPage.FindName("SpeechVoicePackStatusText"));
            var ocrInstallButton = Assert.IsType<Wpf.Ui.Controls.Button>(settingsPage.FindName("OcrInstallVerticalModelButton"));
            Assert.Equal(Visibility.Visible, speechUninstallButton.Visibility);
            Assert.Contains(localizer.Get(ResourceKeys.Assets_StateInstalled), speechStatusText.Text, StringComparison.Ordinal);
            Assert.Contains("0.18.0", speechStatusText.Text, StringComparison.Ordinal);
            Assert.Equal(Visibility.Visible, ocrInstallButton.Visibility);

            AssertNoZipImportUi(view);
        }
        finally
        {
            host?.Close();
            application.Resources[LocalizationHost.ResourceKey] = previousLocalization;
        }
    }

    private static void AssertNoZipImportUi(DependencyObject root)
    {
        foreach (var text in DesktopPresentationFixture.Descendants(root).OfType<System.Windows.Controls.TextBlock>())
        {
            Assert.DoesNotContain(".zip", text.Text ?? string.Empty, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("import zip", text.Text ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        }

        foreach (var button in DesktopPresentationFixture.Descendants(root).OfType<System.Windows.Controls.Button>())
        {
            var label = button.Content?.ToString() ?? string.Empty;
            Assert.DoesNotContain(".zip", label, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("import", label, StringComparison.OrdinalIgnoreCase);
        }
    }

    private sealed class NoOpShortcutRegistrar : IGlobalShortcutRegistrar
    {
        public event EventHandler<int>? Triggered { add { } remove { } }
        public bool TryRegister(int registrationId, ShortcutGesture gesture, out int error) { error = 0; return true; }
        public void Unregister(int registrationId) { }
        public void Dispose() { }
    }
}
