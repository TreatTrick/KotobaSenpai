using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using KotobaSenpai.Core.Llm;
using KotobaSenpai.Core.TargetWindow;
using Wpf.Ui.Appearance;

namespace KotobaSenpai.App.Tests;

internal static class DesktopPresentationFixture
{
    public static int Run(string scenario)
    {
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
            var application = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            try
            {
                application.Resources.MergedDictionaries.Add(new Wpf.Ui.Markup.ThemesDictionary { Theme = ApplicationTheme.Dark });
                application.Resources.MergedDictionaries.Add(new Wpf.Ui.Markup.ControlsDictionary());
                if (scenario is not ("popup-theme" or "suspended-overlay" or "region-selection" or "native-shortcuts"))
                {
                    application.Resources.MergedDictionaries.Add(new ResourceDictionary
                        { Source = new Uri("/KotobaSenpai.Presentation.Wpf;component/Resources/FluentDesignTokens.xaml", UriKind.Relative) });
                    application.Resources.MergedDictionaries.Add(new ResourceDictionary
                        { Source = new Uri("/KotobaSenpai.App;component/Themes/FluentColorIcons.xaml", UriKind.Relative) });
                    application.Resources.MergedDictionaries.Add(new ResourceDictionary
                        { Source = new Uri("/KotobaSenpai.App;component/Themes/SettingsStyles.xaml", UriKind.Relative) });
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
            default:
                throw new ArgumentOutOfRangeException(nameof(scenario), scenario, "Unknown desktop presentation scenario.");
        }
    }

    internal static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            yield return child;
            foreach (var descendant in Descendants(child))
                yield return descendant;
        }
    }

    internal static void SavePreview(FrameworkElement element, string name)
    {
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(element.ActualWidth),
            (int)Math.Ceiling(element.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(element);
        var directory = Path.Combine(AppContext.BaseDirectory, "previews");
        Directory.CreateDirectory(directory);
        using var file = File.Create(Path.Combine(directory, name + ".png"));
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        encoder.Save(file);
    }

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
