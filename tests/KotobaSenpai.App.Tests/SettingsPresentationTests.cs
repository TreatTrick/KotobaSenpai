using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using KotobaSenpai.App.Controls;
using KotobaSenpai.App.Japanese;
using KotobaSenpai.App.Localization;
using KotobaSenpai.App.Onboarding;
using KotobaSenpai.App.Reading;
using KotobaSenpai.App.Shortcuts;
using KotobaSenpai.App.ViewModels;
using KotobaSenpai.App.Views;
using KotobaSenpai.App.Views.Onboarding;
using KotobaSenpai.Core.Llm;
using KotobaSenpai.Core.Logging;
using KotobaSenpai.Core.Settings;
using KotobaSenpai.Core.Shortcuts;
using KotobaSenpai.Presentation.Wpf.Overlay;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;

namespace KotobaSenpai.App.Tests;

[Collection("DesktopPresentation")]
public sealed class SettingsPresentationTests
{
    [Fact]
    public Task Settings_and_onboarding_presentation_follow_theme_and_culture()
        => DesktopScenarioRunner.RunAsync("settings-and-onboarding");

    internal static void CheckAgentSettingsAndOnboarding(Application application)
    {
        application.Resources.MergedDictionaries.Add(new ResourceDictionary
            { Source = new Uri("/KotobaSenpai.Presentation.Wpf;component/Resources/FluentDesignTokens.xaml", UriKind.Relative) });
        application.Resources.MergedDictionaries.Add(new ResourceDictionary
            { Source = new Uri("/KotobaSenpai.App;component/Themes/SettingsStyles.xaml", UriKind.Relative) });
        var previousLocalization = application.Resources[LocalizationHost.ResourceKey];
        var localizer = new ResourceManagerStringLocalizer();
        using var localization = new LocalizationHost(localizer);
        application.Resources[LocalizationHost.ResourceKey] = localization;
        var settings = new DesktopPresentationFixture.MemorySettings();
        settings.SetValue(LlmSettingsKeys.Endpoint, "https://api.example.com/v1");
        settings.SetValue(LlmSettingsKeys.ApiKey, "preview-test-key");
        settings.SetValue(LlmSettingsKeys.Model, "preview-model");
        var language = new LanguageService(localizer, settings, applyGlobalCulture: _ => { });
        var detector = new DesktopPresentationFixture.PreviewDetector();
        var catalog = new DesktopPresentationFixture.EmptyCatalog();
        using var llm = new LlmSettingsViewModel(settings, catalog, localizer, new LlmConfigurationService(settings, detector, catalog), new LlmAnalysisPreferences(settings));
        using var shortcuts = new ReadingShortcutCoordinator(settings, new PreviewShortcutRegistrar());
        shortcuts.Start();
        using var shortcutSettings = new ShortcutSettingsViewModel(shortcuts, localizer);
        using var viewModel = new SettingsPageViewModel(settings, language, llm, localizer, language,
            new OverlayAppearanceViewModel(settings, localizer), new CaptureBorderPreferences(settings), new SentenceTranslationPreferences(settings), shortcuts: shortcutSettings,
            speech: ViewModelDependencies.Speech(settings, localizer),
            anki: ViewModelDependencies.Anki(settings, localizer),
            diagnosticBundleExporter: ViewModelDependencies.DiagnosticBundleExporter(), logger: ViewModelDependencies.Logger,
            ocr: ViewModelDependencies.Ocr(settings, localizer),
            assets: ViewModelDependencies.Assets(localizer));
        try
        {
            foreach (var culture in new[] { "en", "zh-CN" })
            foreach (var theme in new[] { ApplicationTheme.Light, ApplicationTheme.Dark })
            foreach (var failed in new[] { false, true })
            {
                language.ChangeCulture(new CultureInfo(culture));
                KotobaSenpai.App.Themes.BrandAccentManager.Apply(theme);
                ApplicationThemeManager.Apply(theme, WindowBackdropType.Mica, false);
                KotobaSenpai.App.Themes.BrandAccentManager.Apply(theme);
                CheckDiagnosticBundleDialog(application, localizer, culture, theme);
                if (culture == "en" && theme == ApplicationTheme.Light && !failed)
                    CheckDiagnosticBundleDialogActions(localizer);
                detector.Fail = failed;
                llm.CheckConfigurationCommand.ExecuteAsync(null).GetAwaiter().GetResult();
                var page = new SettingsPage { DataContext = viewModel };
                var model = Assert.IsType<ModelSettingsView>(page.FindName("ModelSettings"));
                var advanced = Assert.IsType<Expander>(model.FindName("AdvancedLlmSettings"));
                Assert.True(advanced.IsExpanded);
                var frame = new Border { Background = (Brush)application.FindResource("SolidBackgroundFillColorBaseBrush"), Child = page };
                TextElement.SetForeground(frame, (Brush)application.FindResource("TextFillColorPrimaryBrush"));
                var preview = new Window
                {
                    Content = frame, Width = 1000, Height = 800, Left = -10000, Top = -10000,
                    WindowStyle = WindowStyle.None, ShowActivated = false, ShowInTaskbar = false,
                };
                try
                {
                    preview.Show();
                    var loaded = new DispatcherFrame();
                    var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
                    timer.Tick += (_, _) => { timer.Stop(); loaded.Continue = false; };
                    timer.Start();
                    Dispatcher.PushFrame(loaded);
                    frame.UpdateLayout();
                    var logLevel = Assert.IsType<ComboBox>(page.FindName("LogLevelComboBox"));
                    Assert.Equal(localizer.Get("Label_LogLevel"), System.Windows.Automation.AutomationProperties.GetName(logLevel));
                    Assert.Equal(viewModel.SelectedLogLevel, logLevel.SelectedItem);
                    foreach (var level in Enum.GetValues<LogLevel>())
                    {
                        logLevel.SelectedItem = level;
                        Assert.Equal(level, viewModel.SelectedLogLevel);
                        Assert.Equal(level.ToString(), settings.GetValue("MinimumLogLevel"));
                    }
                    viewModel.SelectedLogLevel = LogLevel.Error;
                    Assert.Equal(LogLevel.Error, logLevel.SelectedItem);
                    var diagnosticSwitch = Assert.IsType<ToggleSwitch>(page.FindName("DiagnosticRecordingSwitch"));
                    Assert.Equal(localizer.Get("DiagnosticRecording_Title"), System.Windows.Automation.AutomationProperties.GetName(diagnosticSwitch));
                    Assert.Equal(viewModel.DiagnosticRecordingEnabled, diagnosticSwitch.IsChecked);
                    diagnosticSwitch.IsChecked = true;
                    Assert.True(viewModel.DiagnosticRecordingEnabled);
                    Assert.Equal("true", settings.GetValue(DiagnosticRecordingSettings.EnabledKey));
                    diagnosticSwitch.IsChecked = false;
                    Assert.False(viewModel.DiagnosticRecordingEnabled);
                    Assert.Equal("false", settings.GetValue(DiagnosticRecordingSettings.EnabledKey));
                    CheckShortcutSettingsLayout(page, frame, shortcuts, culture, theme);
                    CheckOverlayAppearancePresentation(page, frame, viewModel, culture, theme);
                    var content = Assert.IsAssignableFrom<FrameworkElement>(advanced.Content);
                    Assert.True(content.IsVisible);
                    Assert.True(content.ActualHeight > 0);
                    var copy = Assert.IsAssignableFrom<System.Windows.Controls.Button>(model.FindName("CopyAgentPromptButton"));
                    Assert.Equal(localizer.Get("Agent_CopyPrompt"), copy.Content);
                    Assert.True(copy.ActualWidth > 0);
                    llm.ReportPromptCopy(true);
                    frame.UpdateLayout();
                    var copyStatus = Assert.IsType<System.Windows.Controls.TextBlock>(model.FindName("AgentPromptCopyStatusText"));
                    var copyStatusIcon = Assert.IsType<System.Windows.Controls.Image>(model.FindName("AgentPromptCopyStatusIcon"));
                    var agentCard = Assert.IsType<SettingsCard>(model.FindName("AgentApiConfigurationCard"));
                    Assert.True(agentCard.IsAncestorOf(copyStatus));
                    Assert.Equal(localizer.Get("Agent_PromptCopied"), copyStatus.Text);
                    Assert.Same(application.FindResource("CheckmarkCircleColorIcon"), copyStatusIcon.Source);
                    var description = Assert.IsType<System.Windows.Controls.TextBlock>(agentCard.Template.FindName("CardDescription", agentCard));
                    Assert.True(copyStatus.TranslatePoint(new Point(0, 0), agentCard).Y
                        >= description.TranslatePoint(new Point(0, description.ActualHeight), agentCard).Y);
                    llm.ReportPromptCopy(false);
                    frame.UpdateLayout();
                    Assert.Equal(localizer.Get("Agent_CopyFailed"), copyStatus.Text);
                    Assert.Same(application.FindResource("WarningColorIcon"), copyStatusIcon.Source);
                    llm.ReportPromptCopy(true);
                    frame.UpdateLayout();
                    var check = Assert.IsAssignableFrom<System.Windows.Controls.Button>(model.FindName("CheckConfigurationButton"));
                    var checkCard = Assert.IsType<Card>(model.FindName("ConfigurationCheckCard"));
                    Assert.True(checkCard.IsAncestorOf(check));
                    Assert.True(checkCard.IsAncestorOf(Assert.IsType<System.Windows.Controls.TextBlock>(model.FindName("ConfigurationOperationStatusText"))));
                    Assert.True(checkCard.IsAncestorOf(Assert.IsType<System.Windows.Controls.TextBlock>(model.FindName("ConfigurationErrorDetailsText"))));
                    Assert.Equal(localizer.Get("Agent_CheckConfiguration"),
                        Assert.IsType<System.Windows.Controls.TextBlock>(model.FindName("CheckConfigurationLabel")).Text);
                    var label = Assert.IsType<System.Windows.Controls.TextBlock>(model.FindName("ConfigurationValidationText"));
                    Assert.Equal(localizer.Get(failed ? "Agent_ConfigurationUnavailable" : "Agent_ConfigurationUsable"), label.Text);
                    Assert.Same(application.FindResource(failed ? "SystemFillColorCriticalBrush" : "SystemFillColorSuccessBrush"), label.Foreground);
                    var success = Assert.IsType<System.Windows.Controls.Image>(model.FindName("ConfigurationSuccessIcon"));
                    var error = Assert.IsType<System.Windows.Controls.Image>(model.FindName("ConfigurationErrorIcon"));
                    Assert.Equal(!failed, success.IsVisible);
                    Assert.Equal(failed, error.IsVisible);
                    Assert.Same(application.FindResource("CheckmarkCircleColorIcon"), success.Source);
                    Assert.Same(application.FindResource("WarningColorIcon"), error.Source);
                    var copyError = Assert.IsAssignableFrom<System.Windows.Controls.Button>(model.FindName("CopyConfigurationErrorButton"));
                    Assert.Equal(failed, copyError.IsVisible);
                    Assert.True(check.TranslatePoint(new Point(check.ActualWidth, 0), page).X
                        < label.TranslatePoint(new Point(0, 0), page).X);
                    if (failed)
                    {
                        Assert.True(label.TranslatePoint(new Point(label.ActualWidth, 0), page).X
                            < copyError.TranslatePoint(new Point(0, 0), page).X);
                        Assert.DoesNotContain("preview-test-key", llm.ConfigurationErrorDetails);
                    }
                    var scroll = Assert.IsType<ScrollViewer>(page.FindName("SettingsScrollViewer"));
                    scroll.ScrollToVerticalOffset(agentCard.TranslatePoint(new Point(0, 0), (UIElement)scroll.Content).Y);
                    frame.UpdateLayout();
                    CheckProtocolComboBoxFits(page, model, frame, llm);
                    DesktopPresentationFixture.SavePreview(frame, $"agent-settings-{culture}-{theme}-{(failed ? "error" : "success")}");

                    detector.Pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
                    var checking = llm.CheckConfigurationCommand.ExecuteAsync(null);
                    frame.UpdateLayout();
                    var ring = Assert.IsType<ProgressRing>(model.FindName("ConfigurationProgressRing"));
                    Assert.True(ring.IsVisible);
                    Assert.True(ring.IsIndeterminate);
                    Assert.False(check.IsEnabled);
                    detector.Pending.SetResult(new(null, AgentResultCode.Cancelled));
                    var completed = new DispatcherFrame();
                    var completionTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
                    var deadline = DateTime.UtcNow.AddSeconds(5);
                    completionTimer.Tick += (_, _) =>
                    {
                        if (checking.IsCompleted && check.IsEnabled || DateTime.UtcNow >= deadline)
                        { completionTimer.Stop(); completed.Continue = false; }
                    };
                    completionTimer.Start();
                    Dispatcher.PushFrame(completed);
                    checking.GetAwaiter().GetResult();
                    detector.Pending = null;
                    frame.UpdateLayout();
                    Assert.False(ring.IsVisible);
                    Assert.False(ring.IsIndeterminate);
                    Assert.True(check.IsEnabled);
                    Assert.Equal(localizer.Get("Llm_FetchCancelled"), llm.ConfigurationStatus);
                }
                finally { preview.Close(); }
            }
            CheckOnboardingLanguageSelection(application, settings, viewModel, language, localizer);
        }
        finally
        {
            if (previousLocalization is null) application.Resources.Remove(LocalizationHost.ResourceKey);
            else application.Resources[LocalizationHost.ResourceKey] = previousLocalization;
        }
    }

    private static void CheckProtocolComboBoxFits(SettingsPage page, ModelSettingsView model, FrameworkElement frame, LlmSettingsViewModel llm)
    {
        var protocolCombo = Assert.IsType<ComboBox>(model.FindName("LlmProtocolComboBox"));
        var originalProtocol = llm.Protocol;
        try
        {
            foreach (var choice in llm.Protocols)
            {
                llm.Protocol = choice.Id;
                frame.UpdateLayout();
                Assert.True(protocolCombo.ActualWidth >= 280,
                    $"Protocol ComboBox must stay at least 280px wide for '{choice.Name}' (got {protocolCombo.ActualWidth}).");
                Assert.True(protocolCombo.TranslatePoint(new Point(protocolCombo.ActualWidth, 0), page).X <= page.ActualWidth,
                    $"Protocol ComboBox overflows page width for '{choice.Name}'.");
                var textBlock = DesktopPresentationFixture.Descendants(protocolCombo)
                    .OfType<System.Windows.Controls.TextBlock>()
                    .FirstOrDefault(tb => tb.IsVisible && tb.Text == choice.Name);
                Assert.NotNull(textBlock);
                var formatted = new FormattedText(
                    textBlock!.Text,
                    CultureInfo.CurrentUICulture,
                    textBlock.FlowDirection,
                    new Typeface(textBlock.FontFamily, textBlock.FontStyle, textBlock.FontWeight, textBlock.FontStretch),
                    textBlock.FontSize,
                    textBlock.Foreground,
                    VisualTreeHelper.GetDpi(textBlock).PixelsPerDip);
                Assert.True(formatted.Width <= textBlock.ActualWidth + 1.0,
                    $"Protocol ComboBox label '{choice.Name}' is truncated (text={formatted.Width:0.#}, available={textBlock.ActualWidth:0.#}).");
            }
        }
        finally
        {
            llm.Protocol = originalProtocol;
            frame.UpdateLayout();
        }
    }

    private static void CheckShortcutSettingsLayout(SettingsPage page, FrameworkElement frame,
        ReadingShortcutCoordinator shortcuts, string culture, ApplicationTheme theme)
    {
        var list = Assert.IsType<ItemsControl>(page.FindName("KeyboardShortcutsList"));
        var scroll = Assert.IsType<ScrollViewer>(page.FindName("SettingsScrollViewer"));
        scroll.ScrollToVerticalOffset(list.TranslatePoint(new Point(), (UIElement)scroll.Content).Y - 50);
        frame.UpdateLayout();
        var buttons = DesktopPresentationFixture.Descendants(list).OfType<ShortcutCaptureButton>().ToArray();
        Assert.Equal(5, buttons.Length);
        Assert.All(buttons, button =>
        {
            Assert.Equal(FluentLightKind.Button, FluentLight.GetKind(button));
            Assert.Equal(4, FluentLight.GetCornerRadius(button));
            Assert.True(button.ActualWidth >= 180);
            Assert.True(button.TranslatePoint(new Point(button.ActualWidth, 0), page).X <= page.ActualWidth);
        });
        var capture = buttons[0];
        Assert.True(ShortcutGesture.TryParse("Ctrl+Alt+Shift+F11", out var combination));
        Assert.True(shortcuts.ChangeBinding(ReadingAction.Recognize, combination).Succeeded);
        frame.UpdateLayout();
        Assert.Equal(combination.ToString(), capture.Content);
        GuidanceDesktopFixture.SavePreview(frame, Path.Combine(AppContext.BaseDirectory, "previews"), $"shortcuts-{culture}-{theme}");
        capture.Entry!.ResetCommand.Execute(null);
        Assert.Equal("F1", capture.Entry.Hint);
    }

    private static void CheckDiagnosticBundleDialog(Application application, Core.Localization.IStringLocalizer localizer,
        string culture, ApplicationTheme theme)
    {
        var dialog = new DiagnosticBundleDialog(null,
            localizer.Get("DiagnosticExport_ConfirmTitle"),
            localizer.Get("DiagnosticExport_ContentHeading"),
            "- " + localizer.Get("DiagnosticExport_LogFiles", 3) + Environment.NewLine
                + "- " + localizer.Get("DiagnosticExport_Frames", 2),
            localizer.Get("DiagnosticExport_LocalOnly"),
            localizer.Get("DiagnosticExport_Continue"),
            localizer.Get("DiagnosticExport_ConfirmButton"),
            localizer.Get("DiagnosticExport_CancelButton"),
            isConfirmation: true)
        {
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -10000,
            Top = -10000,
            ShowActivated = false,
        };
        try
        {
            dialog.Show();
            dialog.UpdateLayout();
            var surface = Assert.IsType<Border>(dialog.FindName("DialogSurface"));
            var host = Assert.Single(DesktopPresentationFixture.Descendants(dialog).OfType<FluentLightHost>());
            Assert.True(host.IsAncestorOf(surface));
            Assert.Equal(FluentLightKind.Surface, FluentLight.GetKind(surface));
            Assert.Equal(new CornerRadius(8), surface.CornerRadius);
            Assert.Same(application.FindResource("SolidBackgroundFillColorBaseBrush"), surface.Background);
            Assert.Equal(localizer.Get("DiagnosticExport_ConfirmTitle"), Assert.IsType<System.Windows.Controls.TextBlock>(dialog.FindName("DialogTitle")).Text);
            Assert.Contains(localizer.Get("DiagnosticExport_ContentHeading"), Assert.IsType<System.Windows.Controls.TextBlock>(dialog.FindName("MessageText")).Text);
            var dialogIcon = Assert.IsType<System.Windows.Controls.Image>(dialog.FindName("DialogIcon"));
            Assert.True(dialogIcon.IsVisible);
            Assert.Same(application.FindResource("WarningColorIcon"), dialogIcon.Source);

            var buttons = DesktopPresentationFixture.Descendants(dialog).OfType<Wpf.Ui.Controls.Button>().ToArray();
            Assert.Equal(3, buttons.Length);
            Assert.All(buttons, button =>
            {
                Assert.Equal(FluentLightKind.Button, FluentLight.GetKind(button));
                Assert.Equal(new CornerRadius(4), button.CornerRadius);
                Assert.Equal(4, FluentLight.GetCornerRadius(button));
            });

            DesktopPresentationFixture.SavePreview(dialog, $"diagnostic-dialog-{culture}-{theme}");
        }
        finally { dialog.Close(); }
    }

    private static void CheckDiagnosticBundleDialogActions(Core.Localization.IStringLocalizer localizer)
    {
        Assert.False(ShowDialogAndClick(localizer, "CancelButton"));
        Assert.True(ShowDialogAndClick(localizer, "PrimaryButton"));
        Assert.False(ShowDialogAndClick(localizer, null));
    }

    private static bool ShowDialogAndClick(Core.Localization.IStringLocalizer localizer, string? buttonName)
    {
        var dialog = new DiagnosticBundleDialog(null,
            localizer.Get("DiagnosticExport_ConfirmTitle"),
            localizer.Get("DiagnosticExport_ContentHeading"),
            "- " + localizer.Get("DiagnosticExport_LogFiles", 1),
            localizer.Get("DiagnosticExport_LocalOnly"),
            localizer.Get("DiagnosticExport_Continue"),
            localizer.Get("DiagnosticExport_ConfirmButton"),
            localizer.Get("DiagnosticExport_CancelButton"),
            isConfirmation: true)
        {
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -10000,
            Top = -10000,
            ShowActivated = false,
        };
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (buttonName is null)
                dialog.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(dialog), 0, Key.Escape)
                    { RoutedEvent = Keyboard.KeyDownEvent });
            else
            {
                var button = Assert.IsType<Wpf.Ui.Controls.Button>(dialog.FindName(buttonName));
                button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            }
        };
        timer.Start();
        try { return dialog.ShowDialog() == true; }
        finally
        {
            timer.Stop();
            dialog.Close();
        }
    }

    private static void CheckOnboardingLanguageSelection(Application application, DesktopPresentationFixture.MemorySettings settings,
        SettingsPageViewModel settingsViewModel, LanguageService language, ResourceManagerStringLocalizer localizer)
    {
        application.Resources.MergedDictionaries.Add(new ResourceDictionary
            { Source = new Uri("/KotobaSenpai.App;component/Themes/FluentColorIcons.xaml", UriKind.Relative) });
        using var dictionary = new UniDicInstallController(new DictionaryInstallerStub(), new UserMessageResolver(localizer), localizer);
        Assert.True(language.TrySave("French"));
        var readiness = new OnboardingReadiness(false, false);
        var preparation = new TaskCompletionSource();
        var preparations = 0;
        using var onboarding = ViewModelDependencies.Onboarding(settings, localizer, () => readiness,
            _ => { preparations++; return preparation.Task; },
            () => throw new InvalidOperationException("Recognition must not start when switching languages."));
        using var shell = new MainWindowViewModel(settingsViewModel, dictionary, onboarding, ViewModelDependencies.Support(), ViewModelDependencies.Guidance(), ViewModelDependencies.About());
        var initializing = onboarding.InitializeCommand.ExecuteAsync(null);
        var page = new OnboardingPage { DataContext = shell };
        var host = new Window
        {
            Content = page, Width = 900, Height = 620, Left = -10000, Top = -10000,
            WindowStyle = WindowStyle.None, ShowActivated = false, ShowInTaskbar = false,
        };
        try
        {
            host.Show();
            page.Dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
            var selector = Assert.IsType<ComboBox>(page.FindName("OnboardingLanguageSelector"));
            Assert.Equal(language.AvailableCultures, selector.Items.Cast<CultureInfo>());
            Assert.Equal("NativeName", selector.DisplayMemberPath);
            var surface = Assert.IsType<Border>(page.FindName("OnboardingSurface"));
            var themeSelector = Assert.IsType<ComboBox>(page.FindName("OnboardingThemeSelector"));
            Assert.Equal(settingsViewModel.ThemeModes, themeSelector.Items.Cast<ThemeModeChoice>());

            void CheckLanguage(OnboardingStep step)
            {
                var settled = new DispatcherFrame();
                var settleTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(260) };
                settleTimer.Tick += (_, _) => { settleTimer.Stop(); settled.Continue = false; };
                settleTimer.Start();
                Dispatcher.PushFrame(settled);
                var checkpoint = settings.GetValue(OnboardingViewModel.StateKey);
                var attempts = preparations;
                var expectedView = onboarding.IsGuideVisible ? "Onboarding" + step + "Step" : nameof(OnboardingPreparationView);
                var currentView = Assert.Single(DesktopPresentationFixture.Descendants(page).OfType<UserControl>(), control => control.GetType().Name == expectedView);
                foreach (var culture in language.AvailableCultures)
                {
                    Assert.True(selector.IsVisible);
                    Assert.True(selector.IsEnabled);
                    selector.SelectedItem = culture;
                    page.Dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
                    page.UpdateLayout();
                    Assert.Same(currentView, Assert.Single(DesktopPresentationFixture.Descendants(page).OfType<UserControl>(), control => control.GetType().Name == expectedView));
                    Assert.Equal(culture, language.CurrentCulture);
                    Assert.Equal(culture.Name, settings.GetValue("Language"));
                    Assert.Equal("French", language.CustomLanguage);
                    Assert.Equal(localizer.Get("Label_Language"), System.Windows.Automation.AutomationProperties.GetName(selector));
                    var layout = Assert.Single(DesktopPresentationFixture.Descendants(page).OfType<OnboardingStepLayout>());
                    Assert.Equal(onboarding.HeroTitle,
                        Assert.IsType<System.Windows.Controls.TextBlock>(layout.FindName("StepHeading")).Text);
                    if (step == OnboardingStep.Ready)
                        Assert.Equal(localizer.Get("Onboarding_ReadyHint"),
                            Assert.Single(DesktopPresentationFixture.Descendants(page).OfType<System.Windows.Controls.TextBlock>(), text => text.Tag as string == "ReadyHint").Text);
                    var footer = Assert.IsType<Grid>(page.FindName("OnboardingFooter"));
                    var scroll = Assert.IsType<ScrollViewer>(page.FindName("StepScroll"));
                    Assert.False(scroll.IsAncestorOf(footer));
                    Assert.True(footer.IsVisible);
                    Assert.True(footer.ActualHeight > 0);
                    Assert.True(footer.TranslatePoint(new Point(0, footer.ActualHeight), page).Y <= page.ActualHeight);
                    Assert.True(surface.ActualWidth <= page.ActualWidth);
                    Assert.True(themeSelector.IsEnabled);
                    if (onboarding.IsGuideVisible && step == OnboardingStep.Model)
                    {
                        var editor = Assert.Single(DesktopPresentationFixture.Descendants(page).OfType<OnboardingModelView>());
                        Assert.Same(settingsViewModel, editor.DataContext);
                        var success = Assert.IsType<Grid>(editor.FindName("ConfigurationSuccess"));
                        Assert.Equal(settingsViewModel.Llm.IsConfigurationUsable, success.IsVisible);
                        if (success.IsVisible)
                        {
                            var check = Assert.IsAssignableFrom<System.Windows.Controls.Button>(editor.FindName("CheckConfigurationButton"));
                            var icon = Assert.IsType<System.Windows.Controls.Image>(editor.FindName("ConfigurationSuccessIcon"));
                            var text = Assert.IsType<System.Windows.Controls.TextBlock>(editor.FindName("ConfigurationSuccessText"));
                            Assert.Same(application.FindResource("CheckmarkCircleColorIcon"), icon.Source);
                            Assert.Same(application.FindResource("SystemFillColorSuccessBrush"), text.Foreground);
                            Assert.Equal(localizer.Get("Onboarding_ConfigurationUsable"), text.Text);
                            Assert.True(success.TranslatePoint(new Point(), editor).X >= check.TranslatePoint(new Point(check.ActualWidth, 0), editor).X);
                            Assert.InRange(success.TranslatePoint(new Point(0, success.ActualHeight / 2), editor).Y
                                - check.TranslatePoint(new Point(0, check.ActualHeight / 2), editor).Y, -1, 1);
                            Assert.False(Assert.IsType<System.Windows.Controls.TextBlock>(editor.FindName("ValidationText")).IsVisible);
                        }
                    }
                    foreach (var theme in new[] { ApplicationTheme.Light, ApplicationTheme.Dark })
                    foreach (var width in new[] { 900, 1100 })
                    {
                        themeSelector.SelectedValue = theme == ApplicationTheme.Light ? AppThemeMode.Light : AppThemeMode.Dark;
                        Assert.Equal(themeSelector.SelectedValue, settingsViewModel.SelectedTheme);
                        KotobaSenpai.App.Themes.BrandAccentManager.Apply(theme);
                        ApplicationThemeManager.Apply(theme, WindowBackdropType.Mica, false);
                        KotobaSenpai.App.Themes.BrandAccentManager.Apply(theme);
                        host.Width = width;
                        host.Height = width == 900 ? 620 : 752;
                        host.UpdateLayout();
                        Assert.Same(currentView, Assert.Single(DesktopPresentationFixture.Descendants(page).OfType<UserControl>(), control => control.GetType().Name == expectedView));
                        Assert.Same(application.FindResource("LayerFillColorDefaultBrush"), surface.Background);
                        if (onboarding.IsGuideVisible)
                        {
                            var badge = Assert.Single(DesktopPresentationFixture.Descendants(page).OfType<Border>(),
                                border => border.Name == "ProgressBadge" && border.Tag is true);
                            Assert.Same(application.FindResource("AccentFillColorDefaultBrush"), badge.Background);
                            CheckOnboardingProgressConnectors(page);
                        }
                        Assert.True(footer.TranslatePoint(new Point(0, footer.ActualHeight), page).Y <= page.ActualHeight);
                        Assert.True(selector.TranslatePoint(new Point(selector.ActualWidth, 0), page).X <= page.ActualWidth);
                        var bitmap = new RenderTargetBitmap(width, (int)host.Height, 96, 96, PixelFormats.Pbgra32);
                        bitmap.Render(page);
                        var directory = Path.Combine(AppContext.BaseDirectory, "previews");
                        Directory.CreateDirectory(directory);
                        using var file = File.Create(Path.Combine(directory,
                            $"onboarding-{step}-{culture.Name}-{theme}-{width}-{(onboarding.HasError ? "error" : onboarding.IsBusy ? "busy" : "ready")}.png"));
                        var encoder = new PngBitmapEncoder();
                        encoder.Frames.Add(BitmapFrame.Create(bitmap));
                        encoder.Save(file);
                    }
                    Assert.Equal(step, onboarding.Step);
                    Assert.Equal(checkpoint, settings.GetValue(OnboardingViewModel.StateKey));
                    Assert.Equal(attempts, preparations);
                }
            }

            Assert.True(onboarding.IsBusy);
            CheckLanguage(OnboardingStep.Model);
            preparation.SetException(new InvalidOperationException("Preparation failed."));
            page.Dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
            initializing.GetAwaiter().GetResult();
            Assert.True(onboarding.HasError);
            CheckLanguage(OnboardingStep.Model);

            readiness = new(true, true, true, true);
            preparation = new TaskCompletionSource();
            initializing = onboarding.InitializeCommand.ExecuteAsync(null);
            Assert.True(onboarding.IsPreparingRuntime);
            CheckLanguage(OnboardingStep.Model);
            preparation.SetResult();
            page.Dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
            initializing.GetAwaiter().GetResult();
            settingsViewModel.Llm.IsConfigurationUsable = true;
            CheckLanguage(OnboardingStep.Model);
            var modelEditor = Assert.Single(DesktopPresentationFixture.Descendants(page).OfType<OnboardingModelView>());
            var password = Assert.IsType<System.Windows.Controls.PasswordBox>(modelEditor.FindName("LlmApiKeyPasswordBox"));
            Assert.Equal(settingsViewModel.Llm.ApiKey, password.Password);
            settingsViewModel.Llm.ApiKey = "external-test-key";
            host.UpdateLayout();
            Assert.False(Assert.IsType<Grid>(modelEditor.FindName("ConfigurationSuccess")).IsVisible);
            Assert.Equal("external-test-key", password.Password);
            password.Password = "edited-test-key";
            Assert.Equal("edited-test-key", settingsViewModel.Llm.ApiKey);
            var methods = Assert.IsType<TabControl>(modelEditor.FindName("ConfigurationMethods"));
            methods.SelectedIndex = 1;
            host.UpdateLayout();
            Assert.Same(settingsViewModel.Llm, Assert.IsAssignableFrom<FrameworkElement>(methods.SelectedContent).DataContext);
            onboarding.NextCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            page.Dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
            CheckLanguage(OnboardingStep.Window);
            onboarding.NextCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            page.Dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
            CheckLanguage(OnboardingStep.Ready);
            Assert.Equal(2, preparations);
        }
        finally { host.Close(); }
    }

    private static void CheckOnboardingProgressConnectors(OnboardingPage page)
    {
        var badges = DesktopPresentationFixture.Descendants(page).OfType<Border>().Where(border => border.Name == "ProgressBadge").ToArray();
        Assert.Equal(3, badges.Length);

        for (var index = 0; index < badges.Length; index++)
        {
            var badge = badges[index];
            var cell = Assert.IsType<Grid>(VisualTreeHelper.GetParent(badge));
            var previous = Assert.Single(cell.Children.OfType<Border>(), border => border.Name == "ProgressConnectorPrevious");
            var next = Assert.Single(cell.Children.OfType<Border>(), border => border.Name == "ProgressConnectorNext");

            Assert.Equal(index > 0 ? Visibility.Visible : Visibility.Collapsed, previous.Visibility);
            Assert.Equal(index < badges.Length - 1 ? Visibility.Visible : Visibility.Collapsed, next.Visibility);

            if (previous.Visibility == Visibility.Visible)
            {
                var lineEnd = previous.TranslatePoint(new Point(previous.ActualWidth, previous.ActualHeight / 2), page);
                var badgeStart = badge.TranslatePoint(new Point(0, badge.ActualHeight / 2), page);
                Assert.InRange(Math.Abs((badgeStart.X - lineEnd.X) - 3), 0, 0.5);
                Assert.InRange(Math.Abs(lineEnd.Y - badgeStart.Y), 0, 0.5);
            }

            if (next.Visibility == Visibility.Visible)
            {
                var lineStart = next.TranslatePoint(new Point(0, next.ActualHeight / 2), page);
                var badgeEnd = badge.TranslatePoint(new Point(badge.ActualWidth, badge.ActualHeight / 2), page);
                Assert.InRange(Math.Abs((lineStart.X - badgeEnd.X) - 3), 0, 0.5);
                Assert.InRange(Math.Abs(lineStart.Y - badgeEnd.Y), 0, 0.5);
            }
        }
    }

    private static void CheckOverlayAppearancePresentation(SettingsPage page, Border frame,
        SettingsPageViewModel viewModel, string culture, ApplicationTheme theme)
    {
        var transparency = Assert.IsType<Slider>(page.FindName("PopupTransparencySlider"));
        Assert.Equal(0, transparency.Minimum);
        Assert.Equal(1, transparency.Maximum);
        Assert.Equal(viewModel.OverlayAppearance.PopupBackgroundTransparency, transparency.Value);
        Assert.Empty(viewModel.OverlayAppearance.PopupBackgroundTransparencyError);
        transparency.Value = 0.75;
        Assert.Equal(0.75, viewModel.OverlayAppearance.PopupBackgroundTransparency);
        transparency.Value = 0.5;
        var items = Assert.IsType<ItemsControl>(page.FindName("OverlayColorSettings"));
        Assert.Equal(5, items.Items.Count);
        var heiban = Assert.Single(viewModel.OverlayAppearance.Colors, color => color.Key == "OverlayPitchHeibanColor");
        Assert.NotEqual(heiban.Key, heiban.Label);
        Assert.NotEqual(heiban.Key + "_Description", heiban.Description);
        var container = Assert.IsType<ContentPresenter>(items.ItemContainerGenerator.ContainerFromItem(heiban));
        var picker = Assert.Single(DesktopPresentationFixture.Descendants(container).OfType<OverlayColorPicker>());
        Assert.Same(viewModel.OverlayAppearance, picker.Settings);
        var choice = Assert.IsType<OverlayColorChoice>(picker.DataContext);
        var choose = Assert.IsAssignableFrom<System.Windows.Controls.Button>(picker.FindName("ChooseColorButton"));
        Assert.Equal(choice.Label, System.Windows.Automation.AutomationProperties.GetName(choose));
        var popup = Assert.IsType<Popup>(picker.FindName("PickerPopup"));
        var hex = Assert.IsType<System.Windows.Controls.TextBox>(picker.FindName("HexInput"));
        var confirm = Assert.IsAssignableFrom<System.Windows.Controls.Button>(picker.FindName("ConfirmColorButton"));
        var cancel = Assert.IsAssignableFrom<System.Windows.Controls.Button>(picker.FindName("CancelColorButton"));
        var original = choice.Value;

        Assert.False(popup.StaysOpen);
        popup.StaysOpen = true;
        try
        {
            choose.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Assert.True(popup.IsOpen);
            Assert.Equal(original, hex.Text);
            page.Dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
            var spectrum = Assert.IsType<ColorSpectrum>(picker.FindName("Spectrum"));
            var hue = Assert.IsType<Slider>(picker.FindName("HueSlider"));
            Assert.True(spectrum.ActualWidth > 0);
            hue.Value = 120;
            spectrum.SelectAt(new Point(spectrum.ActualWidth, 0));
            Assert.Equal("#00FF00", hex.Text);
            Assert.Equal(original, choice.Value);
            spectrum.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(spectrum) ?? PresentationSource.FromVisual(page)!, 0, Key.Left)
                { RoutedEvent = Keyboard.KeyDownEvent });
            Assert.NotEqual("#00FF00", hex.Text);
            Assert.Equal(120, spectrum.Hue);
            hue.Value = 240;
            spectrum.SelectAt(new Point(spectrum.ActualWidth, 0));
            Assert.Equal("#0000FF", hex.Text);
            var pickerLightHost = Assert.IsType<FluentLightHost>(popup.Child);
            var pickerFrame = Assert.IsType<Border>(pickerLightHost.Child);
            pickerFrame.UpdateLayout();
            DesktopPresentationFixture.SavePreview(pickerFrame, $"color-picker-{culture}-{theme}");
            hex.Text = "#000000";
            Assert.Equal(original, choice.Value);
            cancel.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Assert.False(popup.IsOpen);
            Assert.Equal(original, choice.Value);

            choose.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            hex.Text = "#556677";
            hex.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(hex) ?? PresentationSource.FromVisual(page)!, 0, Key.Escape)
                { RoutedEvent = Keyboard.PreviewKeyDownEvent });
            Assert.False(popup.IsOpen);
            Assert.Equal(original, choice.Value);

            choose.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            hex.Text = "#123";
            confirm.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Assert.True(popup.IsOpen);
            Assert.NotEmpty(choice.ErrorMessage);
            Assert.Equal(original, choice.Value);
            spectrum.Color = Colors.Black;
            hex.Text = "#123";
            spectrum.SelectAt(new Point(spectrum.ActualWidth, spectrum.ActualHeight));
            Assert.Equal("#000000", hex.Text);
            hex.Text = "#abcdef";
            hex.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(hex) ?? PresentationSource.FromVisual(page)!, 0, Key.Enter)
                { RoutedEvent = Keyboard.PreviewKeyDownEvent });
            Assert.False(popup.IsOpen);
            Assert.Equal("#ABCDEF", choice.Value);
        }
        finally { popup.StaysOpen = false; }
        var preview = Assert.IsType<OverlayAppearancePreview>(page.FindName("OverlayPreview"));
        Assert.Equal(viewModel.OverlayAppearance.Appearance, preview.Appearance);
        Assert.Equal("#ABCDEF", preview.Appearance.PitchHeibanColor);
        Assert.NotEmpty(preview.Children.OfType<OverlayAnnotation>());
        var outline = Assert.IsType<ToggleSwitch>(page.FindName("OverlayOutlineSwitch"));
        var outlineMode = Assert.IsType<ComboBox>(page.FindName("OverlayOutlineColorModeComboBox"));
        var outlineThickness = Assert.IsType<Slider>(page.FindName("OverlayOutlineThicknessSlider"));
        Assert.Equal(3, outlineMode.Items.Count);
        outlineMode.SelectedValue = OverlayOutlineColorMode.White;
        outlineThickness.Value = 2.25;
        frame.UpdateLayout();
        Assert.Equal(OverlayOutlineColorMode.White, preview.Appearance.OutlineColorMode);
        Assert.Equal(2.25, preview.Appearance.OutlineThickness);
        outline.IsChecked = false;
        frame.UpdateLayout();
        Assert.False(outlineMode.IsEnabled);
        Assert.False(outlineThickness.IsEnabled);
        viewModel.OverlayAppearance.ResetColorsCommand.Execute(null);
        Assert.False(viewModel.OverlayAppearance.OutlineEnabled);
        Assert.Equal(OverlayOutlineColorMode.White, viewModel.OverlayAppearance.OutlineColorMode);
        Assert.Equal(2.25, viewModel.OverlayAppearance.OutlineThickness);
        Assert.Equal(OverlayAppearanceSettings.Default.PitchHeibanColor, choice.Value);
        outline.IsChecked = true;
        outlineMode.SelectedValue = OverlayOutlineColorMode.Auto;
        outlineThickness.Value = 1;

        var scroll = Assert.IsType<ScrollViewer>(page.FindName("SettingsScrollViewer"));
        scroll.ScrollToVerticalOffset(((FrameworkElement)page.FindName("PopupTransparencyCard")).TranslatePoint(new Point(), (UIElement)scroll.Content).Y - 40);
        var settled = new DispatcherFrame();
        var settleTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        settleTimer.Tick += (_, _) => { settleTimer.Stop(); settled.Continue = false; };
        settleTimer.Start();
        Dispatcher.PushFrame(settled);
        frame.Dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
        frame.UpdateLayout();
        DesktopPresentationFixture.SavePreview(frame, $"overlay-appearance-{culture}-{theme}");
    }

    private sealed class PreviewShortcutRegistrar : IGlobalShortcutRegistrar
    {
        public event EventHandler<int>? Triggered { add { } remove { } }
        public bool TryRegister(int registrationId, ShortcutGesture gesture, out int error) { error = 0; return true; }
        public void Unregister(int registrationId) { }
        public void Dispose() { }
    }
}
