using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using KotobaSenpai.Core.Geometry;
using KotobaSenpai.Core.Overlay;
using KotobaSenpai.Core.TargetWindow;
using KotobaSenpai.Platform.Windows.Overlay;
using KotobaSenpai.Presentation.Wpf.Overlay;

namespace KotobaSenpai.Presentation.Wpf.Tests;

public sealed class OverlayRecommendationBannerTests
{
    [Fact]
    public void CalculatePlacement_anchors_top_right_inset_and_clamps_to_work_area()
    {
        var workArea = new ScreenRect(0, 0, 1920, 1040);
        var target = new ScreenRect(100, 80, 800, 600);
        var placed = OverlayRecommendationBanner.CalculatePlacement(target, workArea, 388, 140, 16);
        Assert.Equal(new ScreenRect(496, 96, 388, 140), placed);

        var offscreen = new ScreenRect(1800, -40, 400, 300);
        var clamped = OverlayRecommendationBanner.CalculatePlacement(offscreen, workArea, 388, 140, 16);
        Assert.Equal(1920 - 388, clamped.X);
        Assert.Equal(0, clamped.Y);
    }

    [Fact]
    public Task Banner_buttons_fire_callbacks_and_auto_hide_stops_while_downloading() => RunSta(() =>
    {
        var banner = new OverlayRecommendationBanner(Win32OverlayNativeHost.Instance, new OverlayWindowRegistry());
        try
        {
            var downloaded = 0;
            var openedSettings = 0;
            var optedOut = 0;
            var dismissed = 0;
            var cancelled = 0;
            var target = new WindowTarget(new WindowHandle((nint)99), "Target", new ScreenRect(100, 100, 800, 600));

            banner.ShowRecommendation(new OverlayRecommendation(
                target,
                "Vertical text detected",
                "Install the optional pack.",
                "Download Now",
                "Open Settings",
                "Don't Remind Again",
                "Dismiss",
                () => downloaded++,
                () => openedSettings++,
                () => optedOut++,
                () => dismissed++,
                CancelLabel: "Cancel",
                OnCancel: () => cancelled++));

            Assert.True(banner.IsVisible);
            Assert.True(banner.IsAutoHideTimerRunning);

            var downloadBtn = Assert.IsType<Button>(banner.FindName("DownloadButton"));
            downloadBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Assert.Equal(1, downloaded);

            banner.ShowRecommendation(new OverlayRecommendation(
                target,
                "Vertical text detected",
                "Install the optional pack.",
                "Download Now",
                "Open Settings",
                "Don't Remind Again",
                "Dismiss",
                () => downloaded++,
                () => openedSettings++,
                () => optedOut++,
                () => dismissed++,
                IsDownloading: true,
                DownloadProgressPercent: 42,
                StatusText: "Downloading…",
                CancelLabel: "Cancel",
                OnCancel: () => cancelled++));

            Assert.False(banner.IsAutoHideTimerRunning);
            var cancelBtn = Assert.IsType<Button>(banner.FindName("CancelButton"));
            cancelBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Assert.Equal(1, cancelled);

            var settingsBtn = Assert.IsType<Button>(banner.FindName("OpenSettingsButton"));
            settingsBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Assert.Equal(1, openedSettings);
            Assert.False(banner.IsVisible);

            banner.ShowRecommendation(new OverlayRecommendation(
                target, "Title", "Message", "Download", "Settings", "OptOut", "Dismiss",
                () => { }, () => { }, () => optedOut++, () => dismissed++));
            var optOutBtn = Assert.IsType<Button>(banner.FindName("OptOutButton"));
            optOutBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Assert.Equal(1, optedOut);
            Assert.False(banner.IsVisible);

            banner.ShowRecommendation(new OverlayRecommendation(
                target, "Title", "Message", "Download", "Settings", "OptOut", "Dismiss",
                () => { }, () => { }, () => { }, () => dismissed++));
            var dismissBtn = Assert.IsType<Button>(banner.FindName("DismissButton"));
            dismissBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Assert.Equal(1, dismissed);
            Assert.False(banner.IsVisible);

            // UpdateContentIfVisible must never re-open a hidden/dismissed banner.
            banner.UpdateContentIfVisible(new OverlayRecommendation(
                target, "Title", "Updated", "Download", "Settings", "OptOut", "Dismiss",
                () => { }, () => { }, () => { }, () => { }));
            Assert.False(banner.IsVisible);

            banner.AttachOwner((nint)0x1234);
            Assert.Equal((nint)0x1234, banner.OwnerHandle);
        }
        finally
        {
            banner.Close();
        }
    });

    private static Task RunSta(Action action)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { action(); completion.SetResult(); }
            catch (Exception ex) { completion.SetException(ex); }
            finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completion.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }
}
