using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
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
using KotobaSenpai.Core.Assets;
using KotobaSenpai.Core.Settings;
using KotobaSenpai.Core.Shortcuts;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;

namespace KotobaSenpai.App.Tests;

[Collection("DesktopPresentation")]
public sealed class SettingsMiddleNavigationTests
{
    private static readonly SettingsSectionOffset[] SampleSections =
    [
        new(SettingsNavSection.Assets, 0),
        new(SettingsNavSection.Llm, 300),
        new(SettingsNavSection.Ocr, 650),
        new(SettingsNavSection.Speech, 950),
        new(SettingsNavSection.Shortcuts, 1250),
        new(SettingsNavSection.Appearance, 1600),
        new(SettingsNavSection.OverlayAppearance, 1950),
        new(SettingsNavSection.Anki, 2500),
        new(SettingsNavSection.Logging, 3200),
    ];

    [Fact]
    public void ResolveActiveSection_returns_assets_for_empty_list()
    {
        Assert.Equal(
            SettingsNavSection.Assets,
            SettingsScrollSpy.ResolveActiveSection([], verticalOffset: 500, viewportHeight: 600, scrollableHeight: 3000));
    }

    [Fact]
    public void ResolveActiveSection_throws_for_null_sections()
    {
        Assert.Throws<ArgumentNullException>(() =>
            SettingsScrollSpy.ResolveActiveSection(null!, verticalOffset: 0, viewportHeight: 600, scrollableHeight: 1000));
    }

    [Theory]
    [InlineData(-5)]
    [InlineData(0)]
    [InlineData(1)]
    public void ResolveActiveSection_snaps_to_first_section_at_top(double verticalOffset)
    {
        Assert.Equal(
            SettingsNavSection.Assets,
            SettingsScrollSpy.ResolveActiveSection(SampleSections, verticalOffset, viewportHeight: 600, scrollableHeight: 3000));
    }

    [Theory]
    [InlineData(2996)]
    [InlineData(2999)]
    [InlineData(3000)]
    [InlineData(3050)]
    public void ResolveActiveSection_snaps_to_last_section_near_bottom(double verticalOffset)
    {
        Assert.Equal(
            SettingsNavSection.Logging,
            SettingsScrollSpy.ResolveActiveSection(SampleSections, verticalOffset, viewportHeight: 600, scrollableHeight: 3000));
    }

    [Fact]
    public void ResolveActiveSection_does_not_snap_to_last_when_not_scrollable()
    {
        Assert.Equal(
            SettingsNavSection.Assets,
            SettingsScrollSpy.ResolveActiveSection(SampleSections, verticalOffset: 0, viewportHeight: 4000, scrollableHeight: 0));
    }

    [Fact]
    public void ResolveActiveSection_respects_capped_activation_lead()
    {
        // Tall viewport: lead is capped at 80 DIP, so threshold = 219 + 80 = 299 (< 300 => Assets), 220 + 80 = 300 (=> Llm).
        Assert.Equal(
            SettingsNavSection.Assets,
            SettingsScrollSpy.ResolveActiveSection(SampleSections, verticalOffset: 219, viewportHeight: 1000, scrollableHeight: 3000));
        Assert.Equal(
            SettingsNavSection.Llm,
            SettingsScrollSpy.ResolveActiveSection(SampleSections, verticalOffset: 220, viewportHeight: 1000, scrollableHeight: 3000));

        // Short viewport: lead is 20% of viewport = 40 DIP, so threshold = 259 + 40 = 299 (< 300 => Assets), 260 + 40 = 300 (=> Llm).
        Assert.Equal(
            SettingsNavSection.Assets,
            SettingsScrollSpy.ResolveActiveSection(SampleSections, verticalOffset: 259, viewportHeight: 200, scrollableHeight: 3000));
        Assert.Equal(
            SettingsNavSection.Llm,
            SettingsScrollSpy.ResolveActiveSection(SampleSections, verticalOffset: 260, viewportHeight: 200, scrollableHeight: 3000));
    }

    [Fact]
    public void ResolveActiveSection_tracks_every_boundary()
    {
        Assert.Equal(SettingsNavSection.Ocr, SettingsScrollSpy.ResolveActiveSection(SampleSections, 570, 600, 3000));
        Assert.Equal(SettingsNavSection.Speech, SettingsScrollSpy.ResolveActiveSection(SampleSections, 870, 600, 3000));
        Assert.Equal(SettingsNavSection.Shortcuts, SettingsScrollSpy.ResolveActiveSection(SampleSections, 1170, 600, 3000));
        Assert.Equal(SettingsNavSection.Appearance, SettingsScrollSpy.ResolveActiveSection(SampleSections, 1520, 600, 3000));
        Assert.Equal(SettingsNavSection.OverlayAppearance, SettingsScrollSpy.ResolveActiveSection(SampleSections, 1870, 600, 3000));
        Assert.Equal(SettingsNavSection.Anki, SettingsScrollSpy.ResolveActiveSection(SampleSections, 2420, 600, 3000));
    }

    [Fact]
    public Task Middle_navigation_rail_supports_click_scroll_cancel_scrollspy_and_deep_links()
        => DesktopScenarioRunner.RunAsync("settings-middle-nav");

    internal static void CheckSettingsMiddleNavigation(Application application)
    {
        var previousLocalization = application.Resources[LocalizationHost.ResourceKey];
        var localizer = new ResourceManagerStringLocalizer();
        localizer.ApplyCulture(new CultureInfo("en"));
        using var localization = new LocalizationHost(localizer);
        application.Resources[LocalizationHost.ResourceKey] = localization;

        var settings = new DesktopPresentationFixture.MemorySettings();
        var language = new LanguageService(localizer, settings, applyGlobalCulture: _ => { });
        language.Initialize();
        using var llm = ViewModelDependencies.Llm(settings, new DesktopPresentationFixture.EmptyCatalog(), localizer);
        using var shortcuts = new ReadingShortcutCoordinator(settings, new NoOpShortcutRegistrar());
        shortcuts.Start();
        using var shortcutSettings = new ShortcutSettingsViewModel(shortcuts, localizer);
        using var viewModel = new SettingsPageViewModel(
            settings,
            language,
            llm,
            localizer,
            language,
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

        Window? host = null;
        try
        {
            KotobaSenpai.App.Themes.BrandAccentManager.Apply(ApplicationTheme.Dark);
            ApplicationThemeManager.Apply(ApplicationTheme.Dark, WindowBackdropType.Mica, false);
            KotobaSenpai.App.Themes.BrandAccentManager.Apply(ApplicationTheme.Dark);
            var page = new SettingsPage { DataContext = viewModel };
            host = new Window
            {
                Content = page,
                Width = 1000,
                Height = 760,
                Left = -10000,
                Top = -10000,
                WindowStyle = WindowStyle.None,
                ShowActivated = false,
                ShowInTaskbar = false,
            };
            host.Show();
            WaitForMs(150);
            page.UpdateLayout();

            var navPanel = Assert.IsType<StackPanel>(page.FindName("SettingsMiddleNavPanel"));
            var scrollViewer = Assert.IsType<ScrollViewer>(page.FindName("SettingsScrollViewer"));
            var navButtons = navPanel.Children.OfType<RadioButton>().ToArray();
            Assert.Equal(9, navButtons.Length);
            Assert.Equal(3, navPanel.Children.OfType<System.Windows.Controls.TextBlock>().Count());

            Assert.Equal(SettingsNavSection.Assets, page.ActiveNavSection);
            Assert.Equal(true, Assert.IsType<RadioButton>(page.FindName("NavAssetsButton")).IsChecked);

            // Verify every Fluent color icon resource loads as a frozen, non-empty DrawingImage.
            var iconDictionary = new ResourceDictionary
            {
                Source = new Uri("/KotobaSenpai.App;component/Themes/FluentColorIcons.xaml", UriKind.Relative),
            };
            Assert.True(iconDictionary.Keys.Count >= 80,
                $"Expected at least 80 Fluent color icons, found {iconDictionary.Keys.Count}.");
            foreach (var key in iconDictionary.Keys)
            {
                var drawingImage = Assert.IsType<DrawingImage>(iconDictionary[key]);
                Assert.True(drawingImage.IsFrozen, $"Color icon '{key}' must be frozen.");
                var group = Assert.IsType<DrawingGroup>(drawingImage.Drawing);
                Assert.True(group.Children.Count >= 2, $"Color icon '{key}' must contain drawing geometry beyond the transparent viewport.");
            }

            // Verify localized group headers update cleanly between en and zh-CN.
            var groupHeaders = navPanel.Children.OfType<System.Windows.Controls.TextBlock>().ToArray();
            Assert.Equal(localizer.Get(ResourceKeys.SettingsNav_GroupCore), groupHeaders[0].Text);
            Assert.Equal(localizer.Get(ResourceKeys.SettingsNav_GroupAppearance), groupHeaders[1].Text);
            Assert.Equal(localizer.Get(ResourceKeys.SettingsNav_GroupAdvanced), groupHeaders[2].Text);

            // Verify clear visual hierarchy: clickable items are indented right of group headers and each carries a visible icon.
            var firstHeaderLeft = groupHeaders[0].TransformToAncestor(navPanel).Transform(new Point(0, 0)).X;
            foreach (var button in navButtons)
            {
                var buttonLeft = button.TransformToAncestor(navPanel).Transform(new Point(0, 0)).X;
                Assert.True(buttonLeft > firstHeaderLeft,
                    $"Nav item '{button.Name}' must be indented right of group header (item={buttonLeft:0.#}, header={firstHeaderLeft:0.#}).");
                var icon = Assert.Single(DesktopPresentationFixture.Descendants(button).OfType<System.Windows.Controls.Image>());
                Assert.True(icon.Source is not null && icon.IsVisible && icon.ActualWidth > 0, $"Nav item '{button.Name}' must display a visible icon.");
            }

            language.ChangeCulture(new CultureInfo("zh-CN"));
            WaitForMs(80);
            page.UpdateLayout();
            Assert.Equal(localizer.Get(ResourceKeys.SettingsNav_GroupCore), groupHeaders[0].Text);
            Assert.Equal(localizer.Get(ResourceKeys.SettingsNav_GroupAppearance), groupHeaders[1].Text);
            Assert.Equal(localizer.Get(ResourceKeys.SettingsNav_GroupAdvanced), groupHeaders[2].Text);
            language.ChangeCulture(new CultureInfo("en"));
            WaitForMs(80);
            page.UpdateLayout();

            // Click-to-smooth-scroll to Anki must not flicker through intermediate sections.
            var checkedNames = new List<string>();
            foreach (var button in navButtons)
            {
                button.Checked += (_, _) => checkedNames.Add(button.Name);
            }

            var navAnki = Assert.IsType<RadioButton>(page.FindName("NavAnkiButton"));
            navAnki.IsChecked = true;
            WaitForMs(350);
            page.UpdateLayout();

            Assert.Equal(SettingsNavSection.Anki, page.ActiveNavSection);
            Assert.True(scrollViewer.VerticalOffset > 0, "Clicking Anki must scroll SettingsScrollViewer down.");
            Assert.Equal(["NavAnkiButton"], checkedNames);

            // PreviewMouseWheel cancels an in-progress programmatic scroll animation.
            var navAssets = Assert.IsType<RadioButton>(page.FindName("NavAssetsButton"));
            navAssets.IsChecked = true;
            WaitForMs(40);
            var offsetAtCancel = scrollViewer.VerticalOffset;
            scrollViewer.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, -120)
            {
                RoutedEvent = UIElement.PreviewMouseWheelEvent,
            });
            WaitForMs(300);
            page.UpdateLayout();
            Assert.True(
                Math.Abs(scrollViewer.VerticalOffset - offsetAtCancel) < 40 || scrollViewer.VerticalOffset > 200,
                $"Mouse wheel must cancel programmatic scroll back to top (offsetAtCancel={offsetAtCancel:0.#}, final={scrollViewer.VerticalOffset:0.#}).");

            // Direct scroll to Shortcuts updates selection without re-triggering programmatic scroll.
            var shortcutsHeading = Assert.IsAssignableFrom<FrameworkElement>(page.FindName("ShortcutsSectionHeading"));
            var scrollContent = Assert.IsAssignableFrom<Visual>(scrollViewer.Content);
            var shortcutsTop = shortcutsHeading.TransformToAncestor(scrollContent).Transform(new Point(0, 0)).Y;
            scrollViewer.ScrollToVerticalOffset(shortcutsTop);
            WaitForMs(80);
            page.UpdateLayout();
            Assert.Equal(SettingsNavSection.Shortcuts, page.ActiveNavSection);
            Assert.Equal(true, Assert.IsType<RadioButton>(page.FindName("NavShortcutsButton")).IsChecked);
            Assert.InRange(Math.Abs(scrollViewer.VerticalOffset - shortcutsTop), 0, 5);

            // Direct scroll to bottom activates Logging.
            scrollViewer.ScrollToVerticalOffset(scrollViewer.ScrollableHeight);
            WaitForMs(80);
            page.UpdateLayout();
            Assert.Equal(SettingsNavSection.Logging, page.ActiveNavSection);
            Assert.Equal(true, Assert.IsType<RadioButton>(page.FindName("NavLoggingButton")).IsChecked);

            // Re-clicking an already-checked section button after scrolling partway down scrolls back to its heading.
            var ankiHeading = Assert.IsAssignableFrom<FrameworkElement>(page.FindName("AnkiSectionHeading"));
            var ankiScrollContent = Assert.IsAssignableFrom<Visual>(scrollViewer.Content);
            var ankiTop = ankiHeading.TransformToAncestor(ankiScrollContent).Transform(new Point(0, 0)).Y;
            scrollViewer.ScrollToVerticalOffset(ankiTop + 180);
            WaitForMs(60);
            page.UpdateLayout();
            Assert.Equal(SettingsNavSection.Anki, page.ActiveNavSection);
            var offsetBeforeReclick = scrollViewer.VerticalOffset;
            navAnki.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            WaitForMs(350);
            page.UpdateLayout();
            Assert.Equal(SettingsNavSection.Anki, page.ActiveNavSection);
            Assert.True(scrollViewer.VerticalOffset < offsetBeforeReclick - 100,
                $"Re-clicking already-active Anki must scroll back to its heading (before={offsetBeforeReclick:0.#}, after={scrollViewer.VerticalOffset:0.#}).");

            // Deep-link synchronization for SpeechVoicePack, VerticalOcr, and Assets.
            page.ScrollToSection(SettingsSection.SpeechVoicePack);
            WaitForMs(50);
            page.UpdateLayout();
            Assert.Equal(SettingsNavSection.Speech, page.ActiveNavSection);
            Assert.Equal(true, Assert.IsType<RadioButton>(page.FindName("NavSpeechButton")).IsChecked);

            page.ScrollToSection(SettingsSection.VerticalOcr);
            WaitForMs(50);
            page.UpdateLayout();
            var ocrOffset = scrollViewer.VerticalOffset;
            Assert.Equal(SettingsNavSection.Ocr, page.ActiveNavSection);
            Assert.Equal(true, Assert.IsType<RadioButton>(page.FindName("NavOcrButton")).IsChecked);

            page.ScrollToSection(SettingsSection.Assets);
            WaitForMs(50);
            page.UpdateLayout();
            Assert.Equal(SettingsNavSection.Assets, page.ActiveNavSection);
            Assert.Equal(true, Assert.IsType<RadioButton>(page.FindName("NavAssetsButton")).IsChecked);
            Assert.True(scrollViewer.VerticalOffset < ocrOffset,
                $"Deep-link to Assets must scroll above VerticalOcr (assets={scrollViewer.VerticalOffset:0.#}, ocr={ocrOffset:0.#}).");

            // Verify real MainContentView hosting at MainWindow.MinWidth (1100 px) keeps key SettingsCards unclipped with readable headers.
            CheckMainWindowMinWidthLayout(application, settings, viewModel, localizer);
        }
        finally
        {
            host?.Close();
            application.Resources[LocalizationHost.ResourceKey] = previousLocalization;
        }
    }

    private static void CheckMainWindowMinWidthLayout(
        Application application,
        DesktopPresentationFixture.MemorySettings settings,
        SettingsPageViewModel settingsVm,
        ResourceManagerStringLocalizer localizer)
    {
        using var dictionary = new UniDicInstallController(
            new DictionaryInstallerStub(), new UserMessageResolver(localizer), localizer);
        using var onboarding = ViewModelDependencies.Onboarding(
            settings, localizer, () => new(true, true), _ => Task.CompletedTask, () => Task.CompletedTask);
        using var main = new MainWindowViewModel(
            settingsVm, dictionary, onboarding,
            ViewModelDependencies.Support(),
            new ContextualGuidance(settings, ViewModelDependencies.Logger),
            ViewModelDependencies.About());

        var shell = new MainContentView { DataContext = main };
        var window = new Window
        {
            Content = shell,
            Width = 1100,
            Height = 760,
            Left = -10000,
            Top = -10000,
            WindowStyle = WindowStyle.None,
            ShowActivated = false,
            ShowInTaskbar = false,
        };
        try
        {
            window.Show();
            WaitForMs(100);
            var nav = Assert.IsType<TabControl>(shell.FindName("MainNavigation"));
            nav.SelectedIndex = 1;
            WaitForMs(150);
            shell.UpdateLayout();

            var settingsPage = Assert.IsType<SettingsPage>(shell.FindName("SettingsView"));
            var scrollViewer = Assert.IsType<ScrollViewer>(settingsPage.FindName("SettingsScrollViewer"));
            var scrollContent = Assert.IsAssignableFrom<Visual>(scrollViewer.Content);
            var modelView = Assert.IsType<ModelSettingsView>(settingsPage.FindName("ModelSettings"));
            var advanced = Assert.IsType<Expander>(modelView.FindName("AdvancedLlmSettings"));
            advanced.IsExpanded = true;
            shell.UpdateLayout();

            AssertCardFits(scrollViewer, scrollContent,
                Assert.IsType<SettingsCard>(settingsPage.FindName("AnkiConnectionCard")),
                Assert.IsAssignableFrom<FrameworkElement>(settingsPage.FindName("AnkiTestConnectionButton")),
                minHeaderWidth: 120);
            AssertCardFits(scrollViewer, scrollContent,
                Assert.IsType<SettingsCard>(settingsPage.FindName("AnkiModelCard")),
                Assert.IsAssignableFrom<FrameworkElement>(settingsPage.FindName("AnkiCreateTemplateButton")),
                minHeaderWidth: 120);
            AssertCardFits(scrollViewer, scrollContent,
                Assert.IsType<SettingsCard>(settingsPage.FindName("SpeechVoiceCard")),
                Assert.IsAssignableFrom<FrameworkElement>(settingsPage.FindName("SpeechPreviewButton")),
                minHeaderWidth: 120);

            var protocolCombo = Assert.IsType<ComboBox>(modelView.FindName("LlmProtocolComboBox"));
            var protocolCard = FindAncestor<SettingsCard>(protocolCombo);
            Assert.NotNull(protocolCard);
            AssertCardFits(scrollViewer, scrollContent, protocolCard!, protocolCombo, minHeaderWidth: 100);
            _ = application;
        }
        finally
        {
            window.Close();
        }
    }

    private static void AssertCardFits(
        ScrollViewer scrollViewer,
        Visual scrollContent,
        SettingsCard card,
        FrameworkElement rightControl,
        double minHeaderWidth)
    {
        var cardTop = card.TransformToAncestor(scrollContent).Transform(new Point(0, 0)).Y;
        scrollViewer.ScrollToVerticalOffset(Math.Max(0, cardTop - 24));
        scrollViewer.UpdateLayout();

        var controlBounds = rightControl.TransformToAncestor(card)
            .TransformBounds(new Rect(0, 0, rightControl.ActualWidth, rightControl.ActualHeight));
        Assert.True(controlBounds.Right <= card.ActualWidth + 1.0,
            $"Control '{rightControl.Name}' overflows '{card.Name}' (right={controlBounds.Right:0.#}, cardWidth={card.ActualWidth:0.#}).");

        var cardBoundsInContent = card.TransformToAncestor(scrollContent)
            .TransformBounds(new Rect(0, 0, card.ActualWidth, card.ActualHeight));
        Assert.True(cardBoundsInContent.Right <= scrollViewer.ViewportWidth + 1.0,
            $"Card '{card.Name}' overflows viewport at MinWidth (right={cardBoundsInContent.Right:0.#}, viewport={scrollViewer.ViewportWidth:0.#}, cardWidth={card.ActualWidth:0.#}, svActual={scrollViewer.ActualWidth:0.#}).");

        var headerText = DesktopPresentationFixture.Descendants(card)
            .OfType<System.Windows.Controls.TextBlock>()
            .FirstOrDefault(tb => tb.IsVisible && string.Equals(tb.Text, card.Header?.ToString(), StringComparison.Ordinal));
        Assert.NotNull(headerText);
        Assert.True(headerText!.ActualWidth >= minHeaderWidth,
            $"Header text '{headerText.Text}' in '{card.Name}' is too narrow (width={headerText.ActualWidth:0.#}, min={minHeaderWidth:0.#}).");
    }

    private static T? FindAncestor<T>(DependencyObject element) where T : DependencyObject
    {
        for (var current = VisualTreeHelper.GetParent(element); current is not null; current = VisualTreeHelper.GetParent(current))
        {
            if (current is T match)
                return match;
        }
        return null;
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
