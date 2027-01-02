using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using KotobaSenpai.App.Localization;
using KotobaSenpai.App.Support;
using KotobaSenpai.App.Views;
using KotobaSenpai.App.Views.Support;
using KotobaSenpai.Core.Logging;
using Wpf.Ui.Appearance;

namespace KotobaSenpai.App.Tests;

[Collection("DesktopPresentation")]
public sealed class SupportPresentationTests
{
    [Fact]
    public Task Support_window_and_companion_layout_follow_theme_and_culture()
        => DesktopScenarioRunner.RunAsync("support-layout");

    internal static void CheckSupportPresentation(Application application)
    {
        var localizer = new ResourceManagerStringLocalizer();
        var previousLocalization = application.Resources[LocalizationHost.ResourceKey];
        using var localization = new LocalizationHost(localizer);
        var previousCulture = CultureInfo.CurrentUICulture;
        application.Resources[LocalizationHost.ResourceKey] = localization;
        using var support = new SupportService(new DesktopPresentationFixture.MemorySettings(), localizer, new SupportLogger());
        try
        {
            foreach (var culture in new[] { "en", "zh-CN" })
            {
                CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(culture);
                localizer.ApplyCulture(CultureInfo.CurrentUICulture);
                var popup = new SupportWindow(support, localizer, new SupportLogger())
                { Left = -10000, Top = -10000, ShowActivated = false };
                try
                {
                    popup.Show();
                    PumpSupportFrames();
                    Assert.NotNull(Assert.IsType<Image>(popup.FindName("QrImage")).Source);
                    Assert.Equal(localizer.Get("support.usage", 0), Assert.IsType<TextBlock>(popup.FindName("UsageText")).Text);
                    Assert.True(Assert.IsType<RadioButton>(popup.FindName(culture == "en" ? "PayPal" : "WeChat")).IsChecked);
                    Assert.Equal(SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast,
                        Assert.IsType<MascotControl>(popup.FindName("Mascot")).IsRendering);
                    foreach (var theme in new[] { ApplicationTheme.Light, ApplicationTheme.Dark })
                    {
                        KotobaSenpai.App.Themes.BrandAccentManager.Apply(theme);
                        ApplicationThemeManager.Apply(theme, Wpf.Ui.Controls.WindowBackdropType.None, false);
                        KotobaSenpai.App.Themes.BrandAccentManager.Apply(theme);
                        popup.UpdateLayout();
                        var receivedHeading = Assert.IsType<TextBlock>(popup.FindName("ReceivedHeading"));
                        Assert.Same(application.FindResource("BrandWarmBadgeBrush"), receivedHeading.Foreground);
                        var confirmThemed = Assert.IsType<Button>(popup.FindName("ConfirmButton"));
                        if (support.IsSupported)
                        {
                            // In Release builds ResetForDebugging is compiled out, so zh-CN iterates after en clicks ConfirmButton.
                            Assert.Equal(System.Windows.Media.Brushes.Transparent, confirmThemed.Background);
                            Assert.Same(application.FindResource("TextFillColorPrimaryBrush"), confirmThemed.Foreground);
                        }
                        else
                        {
                            Assert.Same(application.FindResource("AccentFillColorDefaultBrush"), confirmThemed.Background);
                            Assert.Same(application.FindResource("TextOnAccentFillColorPrimaryBrush"), confirmThemed.Foreground);
                        }
                        Assert.True(popup.ActualHeight < 620);
                        DesktopPresentationFixture.SavePreview(popup, $"support-{culture}-{theme}");
                    }
                    var before = popup.ActualHeight;
                    var confirm = Assert.IsType<Button>(popup.FindName("ConfirmButton"));
                    confirm.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    popup.UpdateLayout();
                    Assert.True(support.IsSupported);
                    Assert.Equal(System.Windows.Media.Brushes.Transparent, confirm.Background);
                    Assert.Same(application.FindResource("TextFillColorPrimaryBrush"), confirm.Foreground);
                    Assert.Equal(before, popup.ActualHeight);
                    Assert.Equal(Visibility.Visible, Assert.IsType<Grid>(popup.FindName("ThanksCard")).Visibility);
                    DesktopPresentationFixture.SavePreview(popup, $"support-thanks-{culture}");
                    var selection = Assert.IsType<RadioButton>(popup.FindName("WeChat"));
                    selection.IsChecked = true;
                    localizer.ApplyCulture(CultureInfo.GetCultureInfo(culture == "en" ? "zh-CN" : "en"));
                    Assert.True(selection.IsChecked);
                    Assert.Equal(localizer.Get("support.thanks.title"), Assert.IsType<TextBlock>(popup.FindName("HeaderTitle")).Text);
#if DEBUG
                    Assert.True(support.ResetForDebugging());
                    Assert.False(Assert.IsType<MascotControl>(popup.FindName("Mascot")).IsSupported);
#endif
                    var mascot = Assert.IsType<MascotControl>(popup.FindName("Mascot"));
                    popup.Close();
                    Assert.False(mascot.IsRendering);
                }
                finally { popup.Close(); }
                localizer.ApplyCulture(CultureInfo.CurrentUICulture);
                foreach (var size in new[] { new Size(900, 572), new Size(1100, 752) })
                {
                    var main = new MainContentView { DataContext = new { Support = support } };
                    var host = new Window
                    {
                        Content = main, Width = size.Width, Height = size.Height,
                        Left = -10000, Top = -10000, ShowActivated = false, WindowStyle = WindowStyle.None,
                    };
                    try
                    {
                        host.Show();
                        host.UpdateLayout();
                        PumpSupportFrames();
                        var companion = Assert.Single(DesktopPresentationFixture.Descendants(main).OfType<SupportCompanion>());
                        var button = Assert.IsType<Button>(companion.FindName("CoffeeButton"));
                        var mascot = Assert.Single(DesktopPresentationFixture.Descendants(companion).OfType<MascotControl>());
                        var shadow = Assert.IsType<System.Windows.Shapes.Ellipse>(companion.FindName("MascotGroundShadow"));
                        Assert.False(shadow.IsHitTestVisible);
                        Assert.False(shadow.Focusable);
                        Assert.Equal(SystemParameters.HighContrast ? Visibility.Collapsed : Visibility.Visible, shadow.Visibility);
                        Assert.Equal(134, mascot.Width);
                        Assert.Equal(300, mascot.Height);
                        if (!SystemParameters.HighContrast)
                        {
                            if (support.IsSupported)
                                Assert.Same(application.FindResource("TextFillColorPrimaryBrush"), button.Foreground);
                            else
                            {
                                Assert.Same(application.FindResource("BrandWarmSoftFillBrush"), button.Background);
                                Assert.Same(application.FindResource("BrandWarmSoftForegroundBrush"), button.Foreground);
                            }
                        }
                        Assert.True(button.IsVisible && button.ActualHeight > 20);
                        Assert.True(mascot.ActualHeight > 0);
                        var buttonBounds = button.TransformToAncestor(main).TransformBounds(new Rect(button.RenderSize));
                        Assert.True(buttonBounds.Bottom <= main.ActualHeight);
                        DesktopPresentationFixture.SavePreview(main, $"companion-{culture}-{size.Width}");
                        host.WindowState = WindowState.Minimized;
                        Assert.False(mascot.IsRendering);
                        host.Close();
                        Assert.False(mascot.IsRendering);
                    }
                    finally { host.Close(); }
                }
            }
        }
        finally
        {
            CultureInfo.CurrentUICulture = previousCulture;
            if (previousLocalization is null) application.Resources.Remove(LocalizationHost.ResourceKey);
            else application.Resources[LocalizationHost.ResourceKey] = previousLocalization;
        }
    }

    internal static void PumpSupportFrames(int milliseconds = 200)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(milliseconds) };
        timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }

    internal static void PumpSupportFramesUntil(Func<bool> condition, int timeoutMilliseconds = 1000)
    {
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        while (!condition() && stopwatch.ElapsedMilliseconds < timeoutMilliseconds)
            PumpSupportFrames(25);
    }

    internal sealed class SupportLogger : ILogger
    {
        public void Log(LogLevel level, Exception? exception, string message, params object[] args)
        {
            if (level == LogLevel.Error) throw new InvalidOperationException(message, exception);
        }
    }
}

[Collection("DesktopPresentation")]
public sealed class SupportPopupActivationTests
{
    [Trait("Category", "InteractiveDesktop")]
    [Fact]
    public Task Support_popup_activation_transitions_cleanly()
        => DesktopScenarioRunner.RunAsync("support-activation");

    internal static void CheckSupportPopupActivation(Application application)
    {
        var localizer = new ResourceManagerStringLocalizer();
        var previousLocalization = application.Resources[LocalizationHost.ResourceKey];
        using var localization = new LocalizationHost(localizer);
        var previousCulture = CultureInfo.CurrentUICulture;
        application.Resources[LocalizationHost.ResourceKey] = localization;
        using var support = new SupportService(new DesktopPresentationFixture.MemorySettings(), localizer, new SupportPresentationTests.SupportLogger());
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en");
            localizer.ApplyCulture(CultureInfo.CurrentUICulture);
            var main = new MainContentView { DataContext = new { Support = support } };
            var host = new Window
            {
                Content = main, Width = 900, Height = 572,
                Left = -10000, Top = -10000, ShowActivated = false, WindowStyle = WindowStyle.None,
            };
            try
            {
                host.Show();
                host.UpdateLayout();
                SupportPresentationTests.PumpSupportFrames();
                var companion = Assert.Single(DesktopPresentationFixture.Descendants(main).OfType<SupportCompanion>());
                var mascot = Assert.Single(DesktopPresentationFixture.Descendants(companion).OfType<MascotControl>());
                if (host.Activate() && host.IsActive)
                {
                    SupportPresentationTests.PumpSupportFrames();
                    var activePopup = new SupportWindow(support, localizer, new SupportPresentationTests.SupportLogger())
                    { Owner = host, Left = -10000, Top = -10000, ShowActivated = true };
                    try
                    {
                        activePopup.ShowSupport(host, false);
                        Assert.False(activePopup.IsActive);
                        Assert.True(host.IsActive);
                        Assert.InRange(activePopup.Opacity, 0, 1);
                        if (activePopup.Activate())
                        {
                            SupportPresentationTests.PumpSupportFrames(400);
                            if (activePopup.IsActive)
                            {
                                SupportPresentationTests.PumpSupportFramesUntil(() => activePopup.Opacity >= 1, 1000);
                                Assert.Equal(1, activePopup.Opacity);
                                Assert.False(host.IsActive);
                                Assert.Equal(SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast, mascot.IsRendering);
                                Assert.True(support.ConfirmSupport());
                                Assert.True(mascot.IsSupported);
                                Assert.Equal(SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast, mascot.IsRendering);
                                activePopup.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,
                                    PresentationSource.FromVisual(activePopup), 0, Key.Escape) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
                                SupportPresentationTests.PumpSupportFramesUntil(() => !activePopup.IsVisible, 1000);
                                Assert.False(activePopup.IsVisible);
                            }
                        }
                    }
                    finally { activePopup.Close(); }
                }
            }
            finally { host.Close(); }
        }
        finally
        {
            CultureInfo.CurrentUICulture = previousCulture;
            if (previousLocalization is null) application.Resources.Remove(LocalizationHost.ResourceKey);
            else application.Resources[LocalizationHost.ResourceKey] = previousLocalization;
        }
    }
}

public sealed class MascotFramesTests
{
    [Fact]
    public async Task Full_size_decoded_frames_are_frozen_shared_and_bounded()
    {
        var cache = new MascotFrames();
        var requests = await Task.WhenAll(cache.GetAsync("A/000.png"), cache.GetAsync("A/000.png"));
        Assert.Same(requests[0], requests[1]);
        Assert.True(requests[0].IsFrozen);
        Assert.Equal(249, requests[0].PixelWidth);
        Assert.Equal(560, requests[0].PixelHeight);
        for (var index = 1; index < 50; index++) await cache.GetAsync($"A/{index:000}.png");
        Assert.Equal(MascotFrames.Capacity, cache.Count);
        await cache.GetAsync("B/000.png");
        Assert.Equal(MascotFrames.Capacity, cache.Count);
    }
}
