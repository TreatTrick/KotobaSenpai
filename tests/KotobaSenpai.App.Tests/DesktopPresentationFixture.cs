using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using KotobaSenpai.App.Localization;
using KotobaSenpai.Core.Llm;
using KotobaSenpai.Core.TargetWindow;
using Wpf.Ui.Appearance;

namespace KotobaSenpai.App.Tests;

internal static class DesktopPresentationFixture
{
    public const string OutputDirectoryEnvironmentVariable = "KOTOBA_VERIFY_OUT";
    public const string ThemeEnvironmentVariable = "KOTOBA_VERIFY_THEME";
    public const string CultureEnvironmentVariable = "KOTOBA_VERIFY_CULTURE";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private static readonly string[] SupportedScenarios =
    [
        "popup-theme",
        "main-startup",
        "window-selection",
        "settings-and-onboarding",
        "about-page",
        "support-layout",
        "support-activation",
        "suspended-overlay",
        "region-selection",
        "shortcut-focus-recording",
        "native-shortcuts",
        "anki-settings",
        "ocr-settings",
        "onboarding-assets",
        "settings-assets",
        "settings-middle-nav",
        "onboarding-skip-llm",
        "phrase-popup-speech-missing",
        "overlay-vertical-recommendation",
        "brand-accent",
    ];

    private static string _activeScenario = string.Empty;
    private static ApplicationTheme _activeTheme = ApplicationTheme.Dark;
    private static string _activeCulture = "en";
    private static bool _hasExplicitTheme;
    private static bool _hasExplicitCulture;
    private static int _savedPreviewCount;
    private static bool _verifyCaptureHookRegistered;

    public static int Run(string scenario)
    {
        if (string.Equals(scenario, "list", StringComparison.OrdinalIgnoreCase))
        {
            Console.WriteLine(JsonSerializer.Serialize(SupportedScenarios, JsonOptions));
            return 0;
        }

        try
        {
            RunOnStaAsync(scenario).GetAwaiter().GetResult();
            return 0;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine(exception);
            return 1;
        }
    }

    private static Task RunOnStaAsync(string scenario)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            var requestedTheme = ResolveTheme(out var hasExplicitTheme);
            var requestedCulture = ResolveCulture(out var hasExplicitCulture);

            _activeScenario = scenario;
            _activeTheme = requestedTheme;
            _activeCulture = requestedCulture.Name;
            _hasExplicitTheme = hasExplicitTheme;
            _hasExplicitCulture = hasExplicitCulture;
            _savedPreviewCount = 0;

            CultureInfo.CurrentCulture = requestedCulture;
            CultureInfo.CurrentUICulture = requestedCulture;

            var application = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            try
            {
                application.Resources.MergedDictionaries.Add(new Wpf.Ui.Markup.ThemesDictionary { Theme = requestedTheme });
                application.Resources.MergedDictionaries.Add(new Wpf.Ui.Markup.ControlsDictionary());
                // Mirror FluentThemeService: apply the brand accent after ThemesDictionary is merged (so UiApplication.Current
                // binds to this Application), then reload the theme dictionary so accent-derived brushes such as
                // ToggleSwitchFillOn capture the brand accent rather than the WPF-UI default accent.
                KotobaSenpai.App.Themes.BrandAccentManager.Apply(requestedTheme);
                ApplicationThemeManager.Apply(requestedTheme, Wpf.Ui.Controls.WindowBackdropType.None, false);
                if (scenario is not ("popup-theme" or "suspended-overlay" or "region-selection" or "native-shortcuts"))
                {
                    application.Resources.MergedDictionaries.Add(new ResourceDictionary
                        { Source = new Uri("/KotobaSenpai.Presentation.Wpf;component/Resources/FluentDesignTokens.xaml", UriKind.Relative) });
                    application.Resources.MergedDictionaries.Add(new ResourceDictionary
                        { Source = new Uri("/KotobaSenpai.App;component/Themes/FluentColorIcons.xaml", UriKind.Relative) });
                    application.Resources.MergedDictionaries.Add(new ResourceDictionary
                        { Source = new Uri("/KotobaSenpai.App;component/Themes/SettingsStyles.xaml", UriKind.Relative) });
                }

                if (IsVerifyMode())
                {
                    RegisterVerifyCaptureHook();
                }

                Dispatch(application, scenario);
                completion.SetResult();
            }
            catch (Exception exception)
            {
                completion.SetException(exception);
            }
            finally
            {
                application.Shutdown();
                Dispatcher.CurrentDispatcher.InvokeShutdown();
            }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completion.Task.WaitAsync(TimeSpan.FromSeconds(45));
    }

    private static bool IsVerifyMode()
        => !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(OutputDirectoryEnvironmentVariable));

    private static string ResolveOutputDirectory()
    {
        var configured = Environment.GetEnvironmentVariable(OutputDirectoryEnvironmentVariable);
        return string.IsNullOrWhiteSpace(configured)
            ? Path.Combine(AppContext.BaseDirectory, "previews")
            : configured;
    }

    private static ApplicationTheme ResolveTheme(out bool hasExplicitTheme)
    {
        var raw = Environment.GetEnvironmentVariable(ThemeEnvironmentVariable);
        if (string.IsNullOrWhiteSpace(raw))
        {
            hasExplicitTheme = false;
            return ApplicationTheme.Dark;
        }

        hasExplicitTheme = true;
        return string.Equals(raw.Trim(), "Light", StringComparison.OrdinalIgnoreCase)
            ? ApplicationTheme.Light
            : ApplicationTheme.Dark;
    }

    private static CultureInfo ResolveCulture(out bool hasExplicitCulture)
    {
        var raw = Environment.GetEnvironmentVariable(CultureEnvironmentVariable);
        if (string.IsNullOrWhiteSpace(raw))
        {
            hasExplicitCulture = false;
            return CultureInfo.CurrentUICulture;
        }

        hasExplicitCulture = true;
        return CultureInfo.GetCultureInfo(raw.Trim());
    }

    private static void RegisterVerifyCaptureHook()
    {
        if (_verifyCaptureHookRegistered)
        {
            return;
        }

        _verifyCaptureHookRegistered = true;
        EventManager.RegisterClassHandler(
            typeof(Window),
            FrameworkElement.LoadedEvent,
            new RoutedEventHandler(OnVerifyWindowLoaded));
    }

    private static void OnVerifyWindowLoaded(object sender, RoutedEventArgs e)
    {
        if (!IsVerifyMode() || _savedPreviewCount > 0 || sender is not Window window)
        {
            return;
        }

        window.Closing -= OnVerifyWindowClosing;
        window.Closing += OnVerifyWindowClosing;
    }

    private static void OnVerifyWindowClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (sender is not Window window)
        {
            return;
        }

        window.Closing -= OnVerifyWindowClosing;

        if (!IsVerifyMode() || _savedPreviewCount > 0 || !window.IsLoaded)
        {
            return;
        }

        if (window.ActualWidth <= 0 || window.ActualHeight <= 0)
        {
            return;
        }

        CaptureWindowWithVerifyOverrides(window);
    }

    private static void CaptureWindowWithVerifyOverrides(Window window)
    {
        var target = window.Content as FrameworkElement ?? window;
        var previousTheme = ApplicationThemeManager.GetAppTheme();
        var localizationHost = LocalizationHost.Find(target);
        var managerLocalizer = localizationHost?.Localizer as ResourceManagerStringLocalizer;
        var previousLocalizerCulture = managerLocalizer?.CurrentCulture;
        var previousUiCulture = CultureInfo.CurrentUICulture;
        var previousCulture = CultureInfo.CurrentCulture;
        var previousWindowBackground = window.Background;
        var previousForeground = target.ReadLocalValue(System.Windows.Documents.TextElement.ForegroundProperty);
        ScrollViewer? scrollViewer = null;
        double previousVerticalOffset = 0;
        var scrolled = false;

        try
        {
            if (_hasExplicitTheme)
            {
                // Always apply the brand accent and reload the theme dictionary so scenarios that applied the system
                // accent before capture cannot leave stale theme-dictionary brushes (such as ToggleSwitchFillOn).
                KotobaSenpai.App.Themes.BrandAccentManager.Apply(_activeTheme);
                ApplicationThemeManager.Apply(_activeTheme, Wpf.Ui.Controls.WindowBackdropType.None, false);
                KotobaSenpai.App.Themes.BrandAccentManager.Apply(_activeTheme);
            }

            if (_hasExplicitCulture)
            {
                var requested = CultureInfo.GetCultureInfo(_activeCulture);
                CultureInfo.CurrentCulture = requested;
                CultureInfo.CurrentUICulture = requested;
                if (managerLocalizer is not null
                    && !string.Equals(managerLocalizer.CurrentCulture.Name, requested.Name, StringComparison.OrdinalIgnoreCase))
                {
                    managerLocalizer.ApplyCulture(requested);
                }
            }

            Brush? captureBackground = null;
            if (!window.AllowsTransparency)
            {
                if (Application.Current?.TryFindResource("SolidBackgroundFillColorBaseBrush") is Brush backgroundBrush)
                {
                    window.Background = backgroundBrush;
                    captureBackground = backgroundBrush;
                }
                else
                {
                    captureBackground = window.Background;
                }

                if (Application.Current?.TryFindResource("TextFillColorPrimaryBrush") is Brush foregroundBrush)
                {
                    System.Windows.Documents.TextElement.SetForeground(target, foregroundBrush);
                }
            }

            target.UpdateLayout();

            var anchorName = _activeScenario switch
            {
                "anki-settings" => "AnkiEndpointTextBox",
                "ocr-settings" => "OcrOrientationComboBox",
                _ => null,
            };

            if (anchorName is not null)
            {
                scrollViewer = FindNamedDescendant<ScrollViewer>(target, "SettingsScrollViewer");
                var anchor = FindNamedDescendant<FrameworkElement>(target, anchorName);
                if (scrollViewer is not null && anchor is not null && scrollViewer.Content is Visual scrollContent)
                {
                    previousVerticalOffset = scrollViewer.VerticalOffset;
                    if (TryGetBoundsRelativeToVisual(anchor, scrollContent, out var anchorBounds))
                    {
                        var desiredOffset = Math.Max(0, anchorBounds.Top - 80);
                        scrollViewer.ScrollToVerticalOffset(desiredOffset);
                        scrolled = true;
                        target.UpdateLayout();
                        // Second pass settles layout after vertical scroll offset changes.
                        target.UpdateLayout();
                    }
                }
            }

            var previewName = string.Create(
                CultureInfo.InvariantCulture,
                $"{_activeScenario}-{_activeTheme}-{_activeCulture}");
            SavePreview(target, previewName, captureBackground);

            if (string.Equals(_activeScenario, "anki-settings", StringComparison.Ordinal)
                && scrollViewer is not null
                && scrollViewer.Content is Visual mediaScrollContent)
            {
                var mediaAnchor = FindNamedDescendant<FrameworkElement>(target, "AnkiScreenshotQualityComboBox");
                if (mediaAnchor is not null && TryGetBoundsRelativeToVisual(mediaAnchor, mediaScrollContent, out var mediaBounds))
                {
                    scrollViewer.ScrollToVerticalOffset(Math.Max(0, mediaBounds.Top - 160));
                    scrolled = true;
                    target.UpdateLayout();
                    target.UpdateLayout();
                    var mediaPreviewName = string.Create(
                        CultureInfo.InvariantCulture,
                        $"anki-settings-media-{_activeTheme}-{_activeCulture}");
                    SavePreview(target, mediaPreviewName, captureBackground);
                }
            }
        }
        finally
        {
            if (scrolled && scrollViewer is not null)
            {
                scrollViewer.ScrollToVerticalOffset(previousVerticalOffset);
            }

            if (previousForeground == DependencyProperty.UnsetValue)
            {
                target.ClearValue(System.Windows.Documents.TextElement.ForegroundProperty);
            }
            else
            {
                target.SetValue(System.Windows.Documents.TextElement.ForegroundProperty, previousForeground);
            }

            if (!window.AllowsTransparency)
            {
                window.Background = previousWindowBackground;
            }

            if (_hasExplicitTheme && ApplicationThemeManager.GetAppTheme() != previousTheme)
            {
                KotobaSenpai.App.Themes.BrandAccentManager.Apply(previousTheme);
                ApplicationThemeManager.Apply(previousTheme, Wpf.Ui.Controls.WindowBackdropType.None, false);
                KotobaSenpai.App.Themes.BrandAccentManager.Apply(previousTheme);
            }

            if (_hasExplicitCulture)
            {
                CultureInfo.CurrentCulture = previousCulture;
                CultureInfo.CurrentUICulture = previousUiCulture;
                if (previousLocalizerCulture is not null
                    && managerLocalizer is not null
                    && !string.Equals(managerLocalizer.CurrentCulture.Name, previousLocalizerCulture.Name, StringComparison.OrdinalIgnoreCase))
                {
                    managerLocalizer.ApplyCulture(previousLocalizerCulture);
                }
            }

            target.UpdateLayout();
        }
    }

    private static T? FindNamedDescendant<T>(DependencyObject root, string name) where T : FrameworkElement
    {
        foreach (var node in Descendants(root))
        {
            if (node is T element && string.Equals(element.Name, name, StringComparison.Ordinal))
            {
                return element;
            }
        }

        return null;
    }

    private static void Dispatch(Application application, string scenario)
    {
        switch (scenario)
        {
            case "popup-theme":
                PhrasePopupThemeTests.CheckPopupTheme(application);
                break;
            case "main-startup":
                MainContentStartupPresentationTests.CheckMainContentStartup(application);
                break;
            case "window-selection":
                WindowSelectionPresentationTests.CheckWindowSelectionPresentation(application);
                break;
            case "settings-and-onboarding":
                SettingsPresentationTests.CheckAgentSettingsAndOnboarding(application);
                break;
            case "about-page":
                AboutPagePresentationTests.CheckAboutPresentation(application);
                break;
            case "support-layout":
                SupportPresentationTests.CheckSupportPresentation(application);
                break;
            case "support-activation":
                SupportPopupActivationTests.CheckSupportPopupActivation(application);
                break;
            case "suspended-overlay":
                OverlaySuspensionPresentationTests.CheckSuspendedOverlay();
                break;
            case "region-selection":
                RegionSelectionOverlayTests.CheckRegionSelectionOverlay();
                break;
            case "shortcut-focus-recording":
                ShortcutFocusRecordingTests.CheckShortcutFocusRecording(application);
                break;
            case "native-shortcuts":
                NativeShortcutAcceptanceTests.CheckNativeShortcuts();
                break;
            case "anki-settings":
                AnkiSettingsPresentationTests.CheckAnkiSettings(application);
                break;
            case "ocr-settings":
                OcrSettingsPresentationTests.CheckOcrSettings(application);
                break;
            case "onboarding-assets":
                AssetSettingsNavigationTests.CheckOnboardingAssets(application);
                break;
            case "settings-assets":
                AssetSettingsNavigationTests.CheckSettingsAssets(application);
                break;
            case "settings-middle-nav":
                SettingsMiddleNavigationTests.CheckSettingsMiddleNavigation(application);
                break;
            case "onboarding-skip-llm":
                OnboardingSkipLlmTests.CheckOnboardingSkipLlm(application);
                break;
            case "phrase-popup-speech-missing":
                SmartRecommendationPresentationTests.CheckPhrasePopupSpeechMissing(application);
                break;
            case "overlay-vertical-recommendation":
                SmartRecommendationPresentationTests.CheckOverlayVerticalRecommendation(application);
                break;
            case "brand-accent":
                BrandAccentTests.CheckBrandAccent(application);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(scenario), scenario, "Unknown desktop presentation scenario.");
        }
    }

    internal static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
    {
        if (parent is not Visual)
        {
            yield break;
        }

        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            yield return child;
            foreach (var descendant in Descendants(child))
                yield return descendant;
        }
    }

    internal static void SavePreview(FrameworkElement element, string name)
        => SavePreview(element, name, background: null);

    private static void SavePreview(FrameworkElement element, string name, Brush? background)
    {
        var width = Math.Max(1, (int)Math.Ceiling(element.ActualWidth));
        var height = Math.Max(1, (int)Math.Ceiling(element.ActualHeight));
        var dpiInfo = VisualTreeHelper.GetDpi(element);
        var dpi = dpiInfo.PixelsPerInchX > 0 ? dpiInfo.PixelsPerInchX : 96.0;

        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        if (background is not null)
        {
            var backdrop = new DrawingVisual();
            using (var context = backdrop.RenderOpen())
            {
                context.DrawRectangle(background, null, new Rect(0, 0, width, height));
            }
            bitmap.Render(backdrop);
        }
        bitmap.Render(element);

        var directory = ResolveOutputDirectory();
        Directory.CreateDirectory(directory);

        using (var file = File.Create(Path.Combine(directory, name + ".png")))
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            encoder.Save(file);
        }

        var report = InspectLayout(element, name, dpi);
        File.WriteAllText(
            Path.Combine(directory, name + ".layout.json"),
            JsonSerializer.Serialize(report, JsonOptions));

        _savedPreviewCount++;
    }

    private static LayoutReport InspectLayout(FrameworkElement root, string name, double dpi)
    {
        const double tolerance = 1.0;
        var rootWidth = root.ActualWidth;
        var rootHeight = root.ActualHeight;
        var clippedElements = new List<ClippedElementEntry>();
        var zeroSizeInteractiveElements = new List<ZeroSizeElementEntry>();

        var appTheme = ApplicationThemeManager.GetAppTheme();
        var actualTheme = appTheme == ApplicationTheme.Unknown ? _activeTheme.ToString() : appTheme.ToString();
        var activeLocalizer = (LocalizationHost.Find(root)?.Localizer as ResourceManagerStringLocalizer)
            ?? ((Application.Current?.Resources[LocalizationHost.ResourceKey] as LocalizationHost)?.Localizer as ResourceManagerStringLocalizer);
        var actualCulture = activeLocalizer?.CurrentCulture.Name ?? CultureInfo.CurrentUICulture.Name;

        foreach (var node in Descendants(root))
        {
            if (node is not FrameworkElement element || !element.IsVisible)
            {
                continue;
            }

            var isInteractive = element is ButtonBase or ComboBox or TextBoxBase
                or Wpf.Ui.Controls.PasswordBox or System.Windows.Controls.PasswordBox;
            if (isInteractive
                && (element.ActualWidth <= 0 || element.ActualHeight <= 0)
                && !IsInsideTrack(element))
            {
                zeroSizeInteractiveElements.Add(new ZeroSizeElementEntry(
                    element.GetType().Name,
                    element.Name,
                    Math.Round(element.ActualWidth, 2),
                    Math.Round(element.ActualHeight, 2)));
            }

            var isInspectedForClipping = element is TextBlock or Button or ComboBox or TextBox;
            if (!isInspectedForClipping || element.ActualWidth <= 0 || element.ActualHeight <= 0)
            {
                continue;
            }

            if (!TryGetBoundsRelativeToVisual(element, root, out var bounds))
            {
                continue;
            }

            if (TryFindScrollViewport(element, root, out var viewport, out var isVerticallyScrollable))
            {
                var outsideViewport = bounds.Bottom <= viewport.Top + tolerance
                    || bounds.Top >= viewport.Bottom - tolerance
                    || bounds.Right <= viewport.Left + tolerance
                    || bounds.Left >= viewport.Right - tolerance;
                if (outsideViewport)
                {
                    continue;
                }

                var clippedHorizontally = bounds.Left < viewport.Left - tolerance
                    || bounds.Right > viewport.Right + tolerance;
                var clippedVertically = !isVerticallyScrollable
                    && (bounds.Top < viewport.Top - tolerance || bounds.Bottom > viewport.Bottom + tolerance);
                if (clippedHorizontally || clippedVertically)
                {
                    clippedElements.Add(new ClippedElementEntry(
                        element.GetType().Name,
                        element.Name,
                        Math.Round(bounds.Left, 2),
                        Math.Round(bounds.Top, 2),
                        Math.Round(bounds.Width, 2),
                        Math.Round(bounds.Height, 2)));
                }
            }
            else if (bounds.Left < -tolerance
                || bounds.Top < -tolerance
                || bounds.Right > rootWidth + tolerance
                || bounds.Bottom > rootHeight + tolerance)
            {
                clippedElements.Add(new ClippedElementEntry(
                    element.GetType().Name,
                    element.Name,
                    Math.Round(bounds.Left, 2),
                    Math.Round(bounds.Top, 2),
                    Math.Round(bounds.Width, 2),
                    Math.Round(bounds.Height, 2)));
            }
        }

        return new LayoutReport(
            _activeScenario,
            name,
            actualTheme,
            actualCulture,
            Math.Round(rootWidth, 2),
            Math.Round(rootHeight, 2),
            Math.Round(dpi, 2),
            clippedElements,
            zeroSizeInteractiveElements);
    }

    private static bool IsInsideTrack(DependencyObject element)
    {
        var current = VisualTreeHelper.GetParent(element);
        while (current is not null)
        {
            if (current is Track)
            {
                return true;
            }

            current = VisualTreeHelper.GetParent(current);
        }

        return false;
    }

    private static bool TryFindScrollViewport(
        FrameworkElement element,
        FrameworkElement root,
        out Rect viewportBounds,
        out bool isVerticallyScrollable)
    {
        viewportBounds = Rect.Empty;
        isVerticallyScrollable = false;

        var current = VisualTreeHelper.GetParent(element);
        ScrollContentPresenter? presenter = null;
        ScrollViewer? owner = null;
        while (current is not null)
        {
            if (presenter is null && current is ScrollContentPresenter scp && scp.ActualWidth > 0 && scp.ActualHeight > 0)
            {
                presenter = scp;
            }
            else if (presenter is not null && current is ScrollViewer sv)
            {
                owner = sv;
                break;
            }

            if (ReferenceEquals(current, root))
            {
                break;
            }

            current = VisualTreeHelper.GetParent(current);
        }

        if (presenter is null || !TryGetBoundsRelativeToVisual(presenter, root, out viewportBounds))
        {
            return false;
        }

        isVerticallyScrollable = owner is not null
            && owner.VerticalScrollBarVisibility != ScrollBarVisibility.Disabled
            && owner.ScrollableHeight > 0;
        return true;
    }

    private static bool TryGetBoundsRelativeToVisual(FrameworkElement element, Visual ancestor, out Rect bounds)
    {
        bounds = Rect.Empty;
        try
        {
            if (!ancestor.IsAncestorOf(element))
            {
                return false;
            }

            var transform = element.TransformToAncestor(ancestor);
            bounds = transform.TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));
            return true;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    private sealed record LayoutReport(
        string Scenario,
        string Name,
        string Theme,
        string Culture,
        double Width,
        double Height,
        double Dpi,
        IReadOnlyList<ClippedElementEntry> ClippedElements,
        IReadOnlyList<ZeroSizeElementEntry> ZeroSizeInteractiveElements);

    private sealed record ClippedElementEntry(
        string Type,
        string Name,
        double X,
        double Y,
        double Width,
        double Height);

    private sealed record ZeroSizeElementEntry(
        string Type,
        string Name,
        double Width,
        double Height);

    internal sealed class MemorySettings : KotobaSenpai.TestSupport.SettingsStub
    {
        private readonly Dictionary<string, string?> _values = [];
        public override string? GetValue(string key) => _values.GetValueOrDefault(key);
        public override void SetValue(string key, string? value) => _values[key] = value;
    }

    internal sealed class EmptyCatalog : ILlmModelCatalog
    {
        public Task<LlmModelCatalogResult> GetModelsAsync(LlmModelCatalogRequest request, CancellationToken cancellationToken = default)
            => Task.FromResult(LlmModelCatalogResult.Success([]));
    }

    internal sealed class PreviewDetector : ILlmConnectionDetector
    {
        public Task<LlmDetectionResult> CheckAsync(LlmConfiguration configuration, CancellationToken cancellationToken = default)
            => DetectAsync(configuration, cancellationToken);
        public bool Fail { get; set; }
        public TaskCompletionSource<LlmDetectionResult>? Pending { get; set; }
        public Task<LlmDetectionResult> DetectAsync(LlmConfiguration candidate, CancellationToken cancellationToken = default)
            => Pending?.Task ?? Task.FromResult(Fail
                ? new LlmDetectionResult(null, AgentResultCode.AuthenticationFailed, "HTTP 401: the provider rejected preview-test-key.")
                : new LlmDetectionResult(candidate));
    }

    internal sealed class PresentationTracker : ITargetWindowTracker
    {
        public event EventHandler<TargetWindowSnapshot>? Changed;
        public TargetWindowSnapshot? Current { get; private set; }
        public TargetWindowSnapshot Attach(WindowTarget target)
            => Current = new(target.Handle, target.Title, target.Bounds, 1, true, false, true);
        public void Publish(TargetWindowSnapshot state) { Current = state; Changed?.Invoke(this, state); }
        public TargetWindowSnapshot Refresh() => Current!;
        public void Detach() => Current = null;
        public void Dispose() => Detach();
    }
}
