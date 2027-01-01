using System.Windows;
using KotobaSenpai.Core.Overlay;
using KotobaSenpai.Core.Settings;
using KotobaSenpai.Presentation.Wpf.Overlay;
using KotobaSenpai.Presentation.Wpf.Threading;

namespace KotobaSenpai.App.Tests;

[Collection("DesktopPresentation")]
public sealed class OverlaySuspensionPresentationTests
{
    [Fact]
    public Task Suspended_overlay_ignores_target_updates_until_resumed()
        => DesktopScenarioRunner.RunAsync("suspended-overlay");

    internal static void CheckSuspendedOverlay()
    {
        var target = new Window
        {
            Style = null, AllowsTransparency = false, ShowActivated = false, ShowInTaskbar = false,
            Left = -10000, Top = -10000, Width = 400, Height = 200,
        };
        target.Show();
        var tracker = new DesktopPresentationFixture.PresentationTracker();
        tracker.Attach(new(new KotobaSenpai.Core.TargetWindow.WindowHandle(new System.Windows.Interop.WindowInteropHelper(target).Handle), "Overlay test target", new(-10000, -10000, 400, 200)));
        var settings = new DesktopPresentationFixture.MemorySettings();
        var renderer = new WpfOverlayRenderer(new WpfUiThread(System.Windows.Threading.Dispatcher.CurrentDispatcher), settings: settings, tracker: tracker);
        var session = WordOverlaySession.Start(tracker.Current!.Target, []);
        Window? overlay = null;
        try
        {
            renderer.Show(session);
            overlay = Assert.Single(Application.Current.Windows.Cast<Window>(), window => window.GetType().Name == "OverlayWindow");
            Assert.True(overlay.IsVisible);
            renderer.Suspend();
            Assert.False(overlay.IsVisible);
            tracker.Publish(tracker.Current! with { IsMinimized = true });
            tracker.Publish(tracker.Current! with { IsMinimized = false, Bounds = new(-9900, -9900, 500, 250) });
            settings.SetValue(OverlayAppearanceSettings.PopupBackgroundTransparencyKey, "0.6");
            renderer.RefreshAppearance();
            renderer.Show(session, () => false);
            Assert.False(overlay.IsVisible);
            renderer.Show(session);
            Assert.True(overlay.IsVisible);
            renderer.Hide();
            Assert.False(overlay.IsVisible);
        }
        finally { overlay?.Close(); target.Close(); }
    }
}
