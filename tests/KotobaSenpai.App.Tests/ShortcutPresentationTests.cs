using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using KotobaSenpai.App.Controls;
using KotobaSenpai.App.Localization;
using KotobaSenpai.App.Reading;
using KotobaSenpai.App.Shortcuts;
using KotobaSenpai.App.ViewModels;
using KotobaSenpai.App.Views;
using KotobaSenpai.Core.Llm;
using KotobaSenpai.Core.Settings;
using KotobaSenpai.Core.Shortcuts;
using KotobaSenpai.Platform.Windows.Shortcuts;
using KotobaSenpai.Presentation.Wpf.Threading;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;

namespace KotobaSenpai.App.Tests;

[Collection("DesktopPresentation")]
public sealed class ShortcutFocusRecordingTests
{
    [Trait("Category", "InteractiveDesktop")]
    [Fact]
    public Task Shortcut_capture_button_records_new_key_binding()
        => DesktopScenarioRunner.RunAsync("shortcut-focus-recording");

    internal static void CheckShortcutFocusRecording(Application application)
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
        var language = new LanguageService(localizer, settings, applyGlobalCulture: _ => { });
        var catalog = new DesktopPresentationFixture.EmptyCatalog();
        using var llm = new LlmSettingsViewModel(settings, catalog, localizer,
            new LlmConfigurationService(settings, new DesktopPresentationFixture.PreviewDetector(), catalog), new LlmAnalysisPreferences(settings));
        using var shortcuts = new ReadingShortcutCoordinator(settings, new DummyRegistrar());
        shortcuts.Start();
        using var shortcutSettings = new ShortcutSettingsViewModel(shortcuts, localizer);
        using var viewModel = new SettingsPageViewModel(settings, language, llm, localizer, language,
            new OverlayAppearanceViewModel(settings, localizer), new CaptureBorderPreferences(settings), new SentenceTranslationPreferences(settings), shortcuts: shortcutSettings,
            speech: ViewModelDependencies.Speech(settings, localizer),
            anki: ViewModelDependencies.Anki(settings, localizer),
            diagnosticBundleExporter: ViewModelDependencies.DiagnosticBundleExporter(), logger: ViewModelDependencies.Logger,
            ocr: ViewModelDependencies.Ocr(settings, localizer),
            assets: ViewModelDependencies.Assets(localizer));
        var page = new SettingsPage { DataContext = viewModel };
        var frame = new Border { Background = (Brush)application.FindResource("SolidBackgroundFillColorBaseBrush"), Child = page };
        var preview = new Window
        {
            Content = frame, Width = 1000, Height = 800, Left = -10000, Top = -10000,
            WindowStyle = WindowStyle.None, ShowActivated = false, ShowInTaskbar = false,
        };
        try
        {
            KotobaSenpai.App.Themes.BrandAccentManager.Apply(ApplicationTheme.Light);
            ApplicationThemeManager.Apply(ApplicationTheme.Light, WindowBackdropType.Mica, false);
            KotobaSenpai.App.Themes.BrandAccentManager.Apply(ApplicationTheme.Light);
            preview.Show();
            var loaded = new DispatcherFrame();
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            timer.Tick += (_, _) => { timer.Stop(); loaded.Continue = false; };
            timer.Start();
            Dispatcher.PushFrame(loaded);
            frame.UpdateLayout();
            var list = Assert.IsType<ItemsControl>(page.FindName("KeyboardShortcutsList"));
            var scroll = Assert.IsType<ScrollViewer>(page.FindName("SettingsScrollViewer"));
            scroll.ScrollToVerticalOffset(list.TranslatePoint(new Point(), (UIElement)scroll.Content).Y - 50);
            frame.UpdateLayout();
            var capture = DesktopPresentationFixture.Descendants(list).OfType<ShortcutCaptureButton>().First();
            if (preview.Activate() && preview.IsActive)
            {
                Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Input);
                var invoke = Assert.IsAssignableFrom<IInvokeProvider>(new ButtonAutomationPeer(capture).GetPattern(PatternInterface.Invoke));
                invoke.Invoke();
                Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Input);
                if (capture.IsKeyboardFocused)
                {
                    Assert.True(shortcuts.IsRecording, $"Recording did not start: focused={capture.IsKeyboardFocused}, visible={capture.IsVisible}, enabled={capture.IsEnabled}.");
                    capture.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(capture), 0, Key.F6)
                        { RoutedEvent = Keyboard.PreviewKeyDownEvent });
                    capture.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(capture), 0, Key.F6)
                        { RoutedEvent = Keyboard.PreviewKeyUpEvent });
                    Assert.False(shortcuts.IsRecording);
                    Assert.Equal("F6", capture.Entry!.Hint);
                }
            }
        }
        finally
        {
            preview.Close();
            if (previousLocalization is null) application.Resources.Remove(LocalizationHost.ResourceKey);
            else application.Resources[LocalizationHost.ResourceKey] = previousLocalization;
        }
    }

    private sealed class DummyRegistrar : IGlobalShortcutRegistrar
    {
        public event EventHandler<int>? Triggered { add { } remove { } }
        public bool TryRegister(int registrationId, ShortcutGesture gesture, out int error) { error = 0; return true; }
        public void Unregister(int registrationId) { }
        public void Dispose() { }
    }
}

[Collection("DesktopPresentation")]
public sealed class NativeShortcutAcceptanceTests
{
    [Trait("Category", "InteractiveDesktop")]
    [Fact]
    public Task Native_global_shortcuts_trigger_without_stealing_focus()
        => DesktopScenarioRunner.RunAsync("native-shortcuts");

    internal static void CheckNativeShortcuts()
    {
        using var registrar = new Win32GlobalShortcutRegistrar(new WpfUiThread(Dispatcher.CurrentDispatcher));
        using var shortcuts = new ReadingShortcutCoordinator(new DesktopPresentationFixture.MemorySettings(), registrar);
        var actions = new NativeReadingActions();
        shortcuts.Attach(actions);
        shortcuts.Start();
        var shell = new Window
        {
            Title = "Shortcut lifecycle test", ShowActivated = false, ShowInTaskbar = false,
            Style = null, AllowsTransparency = false,
            WindowState = WindowState.Minimized, Left = -10000, Top = -10000, Width = 200, Height = 100,
        };
        shell.Show();
        try
        {
            foreach (var action in Enum.GetValues<ReadingAction>())
            {
                var binding = shortcuts.GetBinding(action);
                Assert.True(binding.RegistrationId is not null,
                    $"Expected native shortcut registration for {action} ({binding.Gesture}) to succeed, got Error={binding.Error}, NativeError={binding.NativeError}.");
                PressFunctionKey((byte)(0x70 + (int)action));
            }
            Assert.Equal(Enum.GetValues<ReadingAction>(), actions.Executed);
            Assert.Equal(WindowState.Minimized, shell.WindowState);
            ShortcutNative.AssertNoFocusStealing(new WindowInteropHelper(shell).Handle);

            var previous = actions.Executed.Count;
            PressFunctionKey(0x71, repeat: true);
            Assert.Equal(previous + 1, actions.Executed.Count);
            CheckExternalConflict(shortcuts, actions);
            using var contender = new Win32GlobalShortcutRegistrar(new WpfUiThread(Dispatcher.CurrentDispatcher));
            Assert.False(contender.TryRegister(100, new("F1"), out var conflict));
            Assert.Equal(1409, conflict);
            Assert.True(shortcuts.ChangeBinding(ReadingAction.Recognize, new("F6")).Succeeded);
            PressFunctionKey(0x75);
            Assert.Equal(ReadingAction.Recognize, actions.Executed[^1]);
            Assert.True(contender.TryRegister(101, new("F1"), out _));
            contender.Unregister(101);
            Assert.True(shortcuts.ChangeBinding(ReadingAction.Recognize, null).Succeeded);
            Assert.True(contender.TryRegister(102, new("F6"), out _));
            shortcuts.Dispose();
            foreach (var action in Enum.GetValues<ReadingAction>())
                Assert.True(contender.TryRegister(200 + (int)action, ReadingShortcutCoordinator.DefaultGesture(action), out _));
        }
        finally { shell.Close(); }
    }

    private static void CheckExternalConflict(ReadingShortcutCoordinator shortcuts, NativeReadingActions actions)
    {
        var start = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "KotobaSenpai.App.Tests.exe"))
        {
            UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden,
            RedirectStandardInput = true, RedirectStandardOutput = true,
        };
        start.Environment["KOTOBA_SHORTCUT_CONFLICT_FIXTURE"] = "1";
        using var holder = Process.Start(start)!;
        try
        {
            Assert.Equal("ready", holder.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult());
            Assert.True(ShortcutGesture.TryParse("Ctrl+Alt+Shift+F11", out var gesture));
            var previous = shortcuts.GetBinding(ReadingAction.Recognize);
            var result = shortcuts.ChangeBinding(ReadingAction.Recognize, gesture);
            Assert.Equal(ShortcutBindingError.Unavailable, result.Error);
            Assert.Equal(1409, result.NativeError);
            Assert.Equal(previous, shortcuts.GetBinding(ReadingAction.Recognize));
            var settings = new DesktopPresentationFixture.MemorySettings();
            settings.SetValue(ReadingShortcutCoordinator.SettingsKey(ReadingAction.Recognize), gesture.ToString());
            using (var registrar = new Win32GlobalShortcutRegistrar(new WpfUiThread(Dispatcher.CurrentDispatcher)))
            using (var startup = new ReadingShortcutCoordinator(settings, registrar))
            {
                startup.Start();
                Assert.Equal(ShortcutBindingError.Unavailable, startup.GetBinding(ReadingAction.Recognize).Error);
            }
            holder.StandardInput.WriteLine("stop");
            Assert.True(holder.WaitForExit(5000));
            Assert.Equal(0, holder.ExitCode);
            Assert.True(shortcuts.ChangeBinding(ReadingAction.Recognize, gesture).Succeeded);
            var before = actions.Executed.Count;
            try
            {
                foreach (var key in new byte[] { 0x11, 0x12, 0x10 }) ShortcutNative.keybd_event(key, 0, 0, UIntPtr.Zero);
                PressFunctionKey(0x7A);
            }
            finally
            {
                foreach (var key in new byte[] { 0x10, 0x12, 0x11 }) ShortcutNative.keybd_event(key, 0, 2, UIntPtr.Zero);
            }
            Assert.Equal(before + 1, actions.Executed.Count);
            Assert.Equal(ReadingAction.Recognize, actions.Executed[^1]);
            Assert.True(shortcuts.ChangeBinding(ReadingAction.Recognize, new("F1")).Succeeded);
        }
        finally { if (!holder.HasExited) holder.Kill(entireProcessTree: true); }
    }

    private static void PressFunctionKey(byte key, bool repeat = false)
    {
        try
        {
            ShortcutNative.keybd_event(key, 0, 0, UIntPtr.Zero);
            if (repeat) ShortcutNative.keybd_event(key, 0, 0, UIntPtr.Zero);
        }
        finally { ShortcutNative.keybd_event(key, 0, 2, UIntPtr.Zero); }
        var settled = new DispatcherFrame();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        timer.Tick += (_, _) => { timer.Stop(); settled.Continue = false; };
        timer.Start();
        Dispatcher.PushFrame(settled);
    }

    private sealed class NativeReadingActions : IReadingActions
    {
        public List<ReadingAction> Executed { get; } = [];
        public bool CanExecute(ReadingAction action) => true;
        public Task ExecuteAsync(ReadingAction action) { Executed.Add(action); return Task.CompletedTask; }
    }

    private static class ShortcutNative
    {
        [DllImport("user32.dll")] public static extern void keybd_event(byte key, byte scan, uint flags, UIntPtr extra);
        [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hWnd, out uint processId);

        internal static void AssertNoFocusStealing(nint shell)
        {
            var foreground = GetForegroundWindow();
            Assert.NotEqual(shell, foreground);
            if (foreground == 0)
                return;
            if (GetWindowThreadProcessId(foreground, out var owner) == 0)
                return;
            Assert.NotEqual((uint)Environment.ProcessId, owner);
        }
    }
}
