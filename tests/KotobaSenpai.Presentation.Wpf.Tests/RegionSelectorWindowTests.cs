using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using KotobaSenpai.Core.Geometry;
using KotobaSenpai.Core.Localization;
using KotobaSenpai.Core.Settings;
using KotobaSenpai.Core.TargetWindow;
using KotobaSenpai.Platform.Windows.Overlay;
using KotobaSenpai.Presentation.Wpf.Overlay;

namespace KotobaSenpai.Presentation.Wpf.Tests;

public sealed class RegionSelectorWindowTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Disposal_releases_subscriptions_and_native_registration_even_before_first_show(bool show) => RunSta(() =>
    {
        var localizer = new FeedbackLocalizer();
        var tracker = new FakeTracker();
        var registry = new OverlayWindowRegistry();
        var selector = new RegionSelectorWindow(new RecordingSettings(), localizer, tracker, windowRegistry: registry, nativeHost: Win32OverlayNativeHost.Instance);
        Window? target = null;
        nint handle = 0;
        try
        {
            Assert.Equal(1, localizer.SubscriberCount);
            Assert.Equal(1, tracker.SubscriberCount);
            if (show)
            {
                var created = CreateTarget();
                target = created.Window;
                tracker.Attach(created.Target);
                selector.Show(created.Target);
                handle = new WindowInteropHelper(selector).Handle;
                Assert.Contains(new WindowHandle(handle), registry.Snapshot());
            }

            selector.Dispose();
            selector.Dispose();

            Assert.False(selector.IsVisible);
            Assert.Equal(0, localizer.SubscriberCount);
            Assert.Equal(0, tracker.SubscriberCount);
            Assert.DoesNotContain(new WindowHandle(handle), registry.Snapshot());
        }
        finally { selector.Dispose(); target?.Close(); }
    });

    [Theory]
    [InlineData("confirm")]
    [InlineData("close")]
    [InlineData("target-close")]
    [InlineData("target-switch")]
    public Task Interactive_selection_reports_its_lifetime_and_survives_temporary_target_hiding(string action) => RunSta(() =>
    {
        var (window, target) = CreateTarget();
        var tracker = new FakeTracker();
        var snapshot = tracker.Attach(target);
        var selector = new RegionSelectorWindow(new RecordingSettings(), tracker: tracker, nativeHost: Win32OverlayNativeHost.Instance);
        var states = new List<bool>();
        selector.SelectionStateChanged += (_, _) => states.Add(selector.IsSelecting);
        try
        {
            Assert.False(selector.IsSelecting);
            selector.Show(target);
            Assert.True(selector.IsSelecting);
            Assert.Equal(new[] { true }, states);

            tracker.Publish(snapshot with { IsMinimized = true });
            Assert.False(selector.IsVisible);
            Assert.True(selector.IsSelecting);
            tracker.Publish(snapshot);
            Assert.True(selector.IsVisible);
            Assert.Equal(new[] { true }, states);

            if (action == "confirm")
            {
                var canvas = Assert.IsType<Canvas>(selector.Content);
                Assert.Single(canvas.Children.OfType<Button>()).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            if (action == "close") selector.Close();
            if (action == "target-close") tracker.Publish(snapshot with { IsValid = false });
            if (action == "target-switch") tracker.Publish(snapshot with { Handle = new WindowHandle((nint)999) });

            Assert.False(selector.IsVisible);
            Assert.False(selector.IsSelecting);
            Assert.Equal(new[] { true, false }, states);
        }
        finally
        {
            if (action != "close") selector.Close();
            window.Close();
        }
    });

    [Fact]
    public Task Passive_feedback_and_unavailable_targets_do_not_start_interactive_selection() => RunSta(() =>
    {
        var (window, target) = CreateTarget();
        var tracker = new FakeTracker();
        var snapshot = tracker.Attach(target);
        var selector = new RegionSelectorWindow(new RecordingSettings(), tracker: tracker, nativeHost: Win32OverlayNativeHost.Instance);
        var changes = 0;
        selector.SelectionStateChanged += (_, _) => changes++;
        try
        {
            selector.Flash(target);
            Assert.False(selector.IsSelecting);
            selector.StopFlashing();
            tracker.Publish(snapshot with { IsMinimized = true });
            selector.Show(target);

            Assert.False(selector.IsSelecting);
            Assert.False(selector.IsVisible);
            Assert.Equal(0, changes);
        }
        finally
        {
            selector.Close();
            window.Close();
        }
    });

    [Fact]
    public Task Editor_region_has_a_nearly_transparent_input_surface_around_the_confirm_button() => RunSta(() =>
    {
        var (window, target) = CreateTarget();
        var registry = new OverlayWindowRegistry();
        var selector = new RegionSelectorWindow(new RecordingSettings(), windowRegistry: registry, nativeHost: Win32OverlayNativeHost.Instance);
        try
        {
            var region = new RecognitionRegion(0.1, 0.2, 0.6, 0.5);
            selector.Show(target, region);
            selector.UpdateLayout();
            var canvas = Assert.IsType<Canvas>(selector.Content);
            var scale = PresentationSource.FromVisual(selector)!.CompositionTarget!.TransformToDevice.M11;
            var pixels = region.ToPixelRect(target.Bounds.Width, target.Bounds.Height);
            var point = new Point((pixels.X + pixels.Width / 4d) / scale,
                (pixels.Y + pixels.Height / 2d) / scale);
            var image = new RenderTargetBitmap((int)Math.Ceiling(selector.Width),
                (int)Math.Ceiling(selector.Height), 96, 96, PixelFormats.Pbgra32);
            image.Render(canvas);

            Assert.Equal(1, PixelAt(image, (int)point.X, (int)point.Y).Alpha);
            Assert.IsType<System.Windows.Shapes.Rectangle>(canvas.InputHitTest(point));
            Assert.Same(Cursors.Arrow, selector.Cursor);
        }
        finally
        {
            selector.Close();
            window.Close();
        }
    });

    [Fact]
    public Task Confirm_button_remains_clickable_across_redraws_and_stops_animation_when_hidden() => RunSta(() =>
    {
        var (window, target) = CreateTarget();
        var tracker = new FakeTracker();
        var snapshot = tracker.Attach(target);
        var settings = new RecordingSettings();
        var selector = new RegionSelectorWindow(settings, tracker: tracker, nativeHost: Win32OverlayNativeHost.Instance);
        try
        {
            selector.Show(target, new RecognitionRegion(0.1, 0.2, 0.6, 0.5));
            selector.UpdateLayout();
            var canvas = Assert.IsType<Canvas>(selector.Content);
            var button = Assert.Single(canvas.Children.OfType<Button>());
            Assert.Same(Cursors.Hand, button.Cursor);
            Assert.Same(Cursors.Arrow, selector.Cursor);
            var border = SystemParameters.HighContrast ? null : Assert.IsType<LinearGradientBrush>(button.BorderBrush);
            var rotation = border is null ? null : Assert.IsType<RotateTransform>(border.RelativeTransform);
            if (rotation is not null)
                Assert.Equal(SystemParameters.ClientAreaAnimation, rotation.HasAnimatedProperties);

            tracker.Publish(snapshot);
            Assert.Same(button, Assert.Single(canvas.Children.OfType<Button>()));
            tracker.Publish(snapshot with { IsMinimized = true });
            Assert.False(selector.IsVisible);
            if (rotation is not null)
                Assert.False(rotation.HasAnimatedProperties);

            tracker.Publish(snapshot);
            Assert.True(selector.IsVisible);
            Assert.Same(button, Assert.Single(canvas.Children.OfType<Button>()));
            if (rotation is not null)
                Assert.Equal(SystemParameters.ClientAreaAnimation, rotation.HasAnimatedProperties);

            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.False(selector.IsVisible);
            Assert.Equal(1, settings.WriteCount);
            if (rotation is not null)
                Assert.False(rotation.HasAnimatedProperties);
        }
        finally
        {
            selector.Close();
            window.Close();
        }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Empty_feedback_draws_a_passive_glowing_rim_with_a_transparent_center(bool savedRegion) => RunSta(() =>
    {
        var (window, target) = CreateTarget();
        var settings = new RecordingSettings();
        var registry = new OverlayWindowRegistry();
        var selector = new RegionSelectorWindow(settings, windowRegistry: registry, nativeHost: Win32OverlayNativeHost.Instance);
        try
        {
            var region = savedRegion ? new RecognitionRegion(0.1, 0.6, 0.8, 0.3) : null;
            var activeBefore = Native.GetActiveWindow();

            selector.Flash(target, region);

            Assert.True(selector.IsVisible);
            var canvas = Assert.IsType<Canvas>(selector.Content);
            var outline = Assert.Single(canvas.Children.OfType<Grid>());
            selector.UpdateLayout();
            Assert.False(canvas.IsHitTestVisible);
            Assert.False(selector.ShowActivated);
            Assert.False(selector.ShowInTaskbar);
            Assert.False(selector.Topmost);
            Assert.Equal(activeBefore, Native.GetActiveWindow());
            var handle = new WindowInteropHelper(selector).Handle;
            Assert.Equal(0x20, Native.GetWindowLongPtr(handle, -20).ToInt64() & 0x20);
            Assert.Contains(new WindowHandle(handle), registry.Snapshot());
            var scale = PresentationSource.FromVisual(selector)!.CompositionTarget!.TransformToDevice.M11;
            var pixels = (region ?? RecognitionRegion.Full).ToPixelRect(target.Bounds.Width, target.Bounds.Height);
            Assert.Equal(pixels.X / scale, Canvas.GetLeft(outline), precision: 3);
            Assert.Equal(pixels.Y / scale, Canvas.GetTop(outline), precision: 3);
            Assert.Equal(pixels.Width / scale, outline.Width, precision: 3);
            Assert.Equal(pixels.Height / scale, outline.Height, precision: 3);
            var image = new RenderTargetBitmap((int)Math.Ceiling(selector.Width), (int)Math.Ceiling(selector.Height),
                96, 96, PixelFormats.Pbgra32);
            image.Render(outline);
            var centerX = (int)(Canvas.GetLeft(outline) + outline.Width / 2);
            var top = (int)Canvas.GetTop(outline);
            var center = PixelAt(image, centerX, (int)(top + outline.Height / 2));
            var rim = PixelAt(image, centerX, top + 4);
            var glow = PixelAt(image, centerX, top + 10);
            Assert.Equal(0, center.Alpha);
            Assert.True(rim.Alpha > glow.Alpha && glow.Alpha > 0,
                $"The warning rim must fade into a soft halo (rim alpha: {rim.Alpha}, halo alpha: {glow.Alpha}).");
            Assert.True(glow.Red > glow.Green && glow.Red > glow.Blue, "The warning halo must remain red.");
            Assert.Equal(0, settings.WriteCount);
        }
        finally
        {
            selector.Close();
            window.Close();
        }
    });

    [Fact]
    public Task Feedback_flashes_exactly_five_times_then_hides_and_unregisters_on_close() => RunSta(() =>
    {
        var (window, target) = CreateTarget();
        var registry = new OverlayWindowRegistry();
        var selector = new RegionSelectorWindow(new RecordingSettings(), windowRegistry: registry, nativeHost: Win32OverlayNativeHost.Instance);
        var handle = nint.Zero;
        try
        {
            selector.Flash(target);
            Assert.True(selector.IsVisible);
            handle = new WindowInteropHelper(selector).Handle;
            var canvas = Assert.IsType<Canvas>(selector.Content);
            var outline = Assert.Single(canvas.Children.OfType<Grid>());
            var message = Assert.Single(canvas.Children.OfType<Border>());
            var messageBlinked = false;
            var offPhases = 0;
            var pulses = outline.IsVisible ? 1 : 0;
            outline.IsVisibleChanged += (_, e) =>
            {
                if ((bool)e.NewValue)
                    pulses++;
                else if (canvas.Children.Contains(outline))
                {
                    offPhases++;
                    messageBlinked |= !message.IsVisible || message.Opacity != 1;
                }
            };
            var frame = new DispatcherFrame();
            selector.IsVisibleChanged += (_, _) => { if (!selector.IsVisible) frame.Continue = false; };
            var timedOut = false;
            var timeout = new DispatcherTimer(DispatcherPriority.Normal)
            {
                Interval = TimeSpan.FromSeconds(10),
            };
            timeout.Tick += (_, _) => { timedOut = true; frame.Continue = false; };
            timeout.Start();
            try { Dispatcher.PushFrame(frame); }
            finally { timeout.Stop(); }

            Assert.False(timedOut, "Region feedback must finish without user interaction.");
            Assert.Equal(5, pulses);
            Assert.Equal(5, offPhases);
            Assert.False(messageBlinked, "The error message must remain visible while only the rim blinks.");
            Assert.False(selector.IsVisible);
            Assert.Empty(canvas.Children.Cast<UIElement>());
        }
        finally
        {
            selector.Close();
            window.Close();
        }
        Assert.DoesNotContain(new WindowHandle(handle), registry.Snapshot());
    });

    [Fact]
    public Task Opening_the_editor_cancels_feedback_and_restores_mouse_input() => RunSta(() =>
    {
        var (window, target) = CreateTarget();
        var registry = new OverlayWindowRegistry();
        var selector = new RegionSelectorWindow(new RecordingSettings(), windowRegistry: registry, nativeHost: Win32OverlayNativeHost.Instance);
        try
        {
            selector.Flash(target);
            Assert.True(selector.IsVisible);
            selector.StopFlashing();
            Assert.False(selector.IsVisible);

            selector.Flash(target);
            selector.Show(target);
            selector.StopFlashing();
            selector.Flash(target);

            Assert.True(selector.IsVisible);
            var canvas = Assert.IsType<Canvas>(selector.Content);
            Assert.True(canvas.IsHitTestVisible);
            Assert.Single(canvas.Children.OfType<Button>());
            var handle = new WindowInteropHelper(selector).Handle;
            Assert.Equal(0, Native.GetWindowLongPtr(handle, -20).ToInt64() & 0x20);
        }
        finally
        {
            selector.Close();
            window.Close();
        }
    });

    [Theory]
    [InlineData("switch")]
    [InlineData("minimize")]
    [InlineData("occlude")]
    [InlineData("close")]
    public Task Losing_the_target_stops_feedback_without_showing_it_again(string change) => RunSta(() =>
    {
        var (window, target) = CreateTarget();
        var tracker = new FakeTracker();
        var initial = tracker.Attach(target);
        var selector = new RegionSelectorWindow(new RecordingSettings(), tracker: tracker, nativeHost: Win32OverlayNativeHost.Instance);
        try
        {
            selector.Flash(target, new RecognitionRegion(0.1, 0.6, 0.8, 0.3));
            Assert.True(selector.IsVisible);
            var moved = initial with
            {
                Bounds = new ScreenRect(initial.Bounds.X + 40, initial.Bounds.Y, initial.Bounds.Width, initial.Bounds.Height),
            };
            tracker.Publish(moved);
            var handle = new WindowInteropHelper(selector).Handle;
            Assert.True(Native.GetWindowRect(handle, out var bounds));
            Assert.Equal(moved.Bounds.X, bounds.Left);
            tracker.Publish(change switch
            {
                "switch" => moved with { Handle = new WindowHandle((nint)999) },
                "minimize" => moved with { IsMinimized = true },
                "occlude" => moved with { IsOccluded = true },
                _ => moved with { IsValid = false },
            });

            Assert.False(selector.IsVisible);
            tracker.Publish(initial);
            Assert.False(selector.IsVisible);
        }
        finally
        {
            selector.Close();
            window.Close();
        }
    });

    [Fact]
    public Task Feedback_message_is_localized_includes_an_error_icon_and_refreshes_while_visible() => RunSta(() =>
    {
        var (window, target) = CreateTarget();
        var localizer = new FeedbackLocalizer();
        var selector = new RegionSelectorWindow(new RecordingSettings(), localizer, nativeHost: Win32OverlayNativeHost.Instance);
        try
        {
            selector.Flash(target);
            selector.UpdateLayout();
            var canvas = Assert.IsType<Canvas>(selector.Content);
            var message = Assert.Single(canvas.Children.OfType<Border>());
            var content = Assert.IsType<Grid>(message.Child);
            var text = Assert.Single(content.Children.OfType<TextBlock>());
            var icon = Assert.Single(content.Children.OfType<Image>());

            Assert.Equal(localizer.Translation, text.Text);
            Assert.Equal("Region_NoJapanese", localizer.LastKey);
            Assert.NotNull(icon.Source);
            Assert.Equal(0, Grid.GetColumn(icon));
            Assert.Equal(1, Grid.GetColumn(text));
            Assert.True(message.IsVisible);

            localizer.ChangeTranslation("Updated language: choose a different area.");

            Assert.Equal(localizer.Translation, text.Text);
            selector.Close();
            Assert.Equal(0, localizer.SubscriberCount);
        }
        finally
        {
            if (selector.IsVisible)
                selector.Close();
            window.Close();
        }
    });

    private static (byte Blue, byte Green, byte Red, byte Alpha) PixelAt(BitmapSource image, int x, int y)
    {
        var pixel = new byte[4];
        image.CopyPixels(new Int32Rect(x, y, 1, 1), pixel, 4, 0);
        return (pixel[0], pixel[1], pixel[2], pixel[3]);
    }

    private static (Window Window, WindowTarget Target) CreateTarget()
    {
        var window = new Window
        {
            WindowStyle = WindowStyle.None, ShowActivated = false, ShowInTaskbar = false,
            Left = 100, Top = 100, Width = 800, Height = 450, Background = Brushes.White,
        };
        window.Show();
        var handle = new WindowInteropHelper(window).Handle;
        Assert.True(Native.GetWindowRect(handle, out var bounds));
        return (window, new WindowTarget(new WindowHandle(handle), "Target",
            new ScreenRect(bounds.Left, bounds.Top, bounds.Right - bounds.Left, bounds.Bottom - bounds.Top)));
    }

    private static Task RunSta(Action action)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { action(); completion.SetResult(); }
            catch (Exception exception) { completion.SetException(exception); }
            finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completion.Task.WaitAsync(TimeSpan.FromSeconds(30));
    }

    private sealed class RecordingSettings : KotobaSenpai.TestSupport.SettingsStub
    {
        public int WriteCount { get; private set; }
        public override string? GetValue(string key) => null;
        public override void SetValue(string key, string? value) => WriteCount++;
    }

    private sealed class FeedbackLocalizer : IStringLocalizer
    {
        private EventHandler? _cultureChanged;
        public string Translation { get; private set; } = "No recognizable Japanese was found in this area. Please select a different area.";
        public string? LastKey { get; private set; }
        public int SubscriberCount => _cultureChanged?.GetInvocationList().Length ?? 0;
        public string Get(string key, params object[] args) { LastKey = key; return Translation; }
        public event EventHandler? CultureChanged
        {
            add => _cultureChanged += value;
            remove => _cultureChanged -= value;
        }
        public void ChangeTranslation(string text) { Translation = text; _cultureChanged?.Invoke(this, EventArgs.Empty); }
    }

    private sealed class FakeTracker : ITargetWindowTracker
    {
        public event EventHandler<TargetWindowSnapshot>? Changed;
        public int SubscriberCount => Changed?.GetInvocationList().Length ?? 0;
        public TargetWindowSnapshot? Current { get; private set; }
        public TargetWindowSnapshot Attach(WindowTarget target)
        {
            var snapshot = new TargetWindowSnapshot(target.Handle, target.Title, target.Bounds, 1, true, false, true);
            Publish(snapshot);
            return snapshot;
        }
        public void Publish(TargetWindowSnapshot snapshot) { Current = snapshot; Changed?.Invoke(this, snapshot); }
        public TargetWindowSnapshot Refresh() => Current!;
        public void Detach() => Current = null;
        public void Dispose() { }
    }

    private static class Native
    {
        [StructLayout(LayoutKind.Sequential)]
        public struct Rect { public int Left, Top, Right, Bottom; }

        [DllImport("user32.dll")]
        public static extern nint GetActiveWindow();

        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
        public static extern nint GetWindowLongPtr(nint handle, int index);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool GetWindowRect(nint handle, out Rect rect);
    }
}
