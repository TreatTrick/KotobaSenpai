using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using KotobaSenpai.App.Localization;
using KotobaSenpai.App.Views;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;

namespace KotobaSenpai.App.Tests;

[Collection("DesktopPresentation")]
public sealed class WindowSelectionPresentationTests
{
    [Fact]
    public Task Window_selection_card_layout_and_preview_rendering()
        => DesktopScenarioRunner.RunAsync("window-selection");

    internal static void CheckWindowSelectionPresentation(Application application)
    {
        var previousLocalization = application.Resources[LocalizationHost.ResourceKey];
        var localizer = new ResourceManagerStringLocalizer();
        using var localization = new LocalizationHost(localizer);
        application.Resources[LocalizationHost.ResourceKey] = localization;
        try
        {
            foreach (var culture in new[] { "en", "zh-CN" })
            foreach (var theme in new[] { ApplicationTheme.Light, ApplicationTheme.Dark })
            foreach (var width in new[] { 420, 660 })
            {
                localizer.ApplyCulture(CultureInfo.GetCultureInfo(culture));
                KotobaSenpai.App.Themes.BrandAccentManager.Apply(theme);
                ApplicationThemeManager.Apply(theme, WindowBackdropType.Mica, false);
                KotobaSenpai.App.Themes.BrandAccentManager.Apply(theme);
                var page = new TargetSelectionView
                {
                    DataContext = new
                    {
                        HasPreview = true, HasPreviewError = false, TargetTitle = "Preview target", TargetStatus = "Selected",
                        PreviewError = string.Empty, SelectionButtonText = localizer.Get("WindowPicker_Select"),
                        SelectWindowCommand = new CommunityToolkit.Mvvm.Input.RelayCommand(() => { }),
                        RetryPreviewCommand = new CommunityToolkit.Mvvm.Input.RelayCommand(() => { }),
                    },
                };
                var image = Assert.IsType<System.Windows.Controls.Image>(page.FindName("TargetPreviewImage"));
                var source = BitmapSource.Create(320, 180, 96, 96, PixelFormats.Bgra32, null,
                    Enumerable.Repeat((byte)255, 320 * 180 * 4).ToArray(), 320 * 4);
                image.Source = source;
                var frame = new Border { Child = page, Background = (Brush)application.FindResource("SolidBackgroundFillColorBaseBrush") };
                TextElement.SetForeground(frame, (Brush)application.FindResource("TextFillColorPrimaryBrush"));
                var host = new Window { Content = frame, Width = width, Height = 720, Left = -10000, Top = -10000, ShowActivated = false, ShowInTaskbar = false };
                try
                {
                    host.Show();
                    var settled = new DispatcherFrame();
                    var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
                    timer.Tick += (_, _) => { timer.Stop(); settled.Continue = false; };
                    timer.Start();
                    Dispatcher.PushFrame(settled);
                    image.Source = source;
                    host.UpdateLayout();
                    Assert.Same(source, image.Source);
                    Assert.True(image.IsVisible);
                    var card = Assert.IsType<KotobaSenpai.App.Controls.SettingsCard>(page.FindName("TargetWindowCard"));
                    Assert.Same(application.FindResource("CardBackgroundFillColorDefaultBrush"), card.Background);
                    Assert.Equal("Preview target", System.Windows.Automation.AutomationProperties.GetName(card));
                    Assert.Equal("Preview target", System.Windows.Automation.AutomationProperties.GetName(image));
                    Assert.Equal(Stretch.Uniform, image.Stretch);
                    var preview = Assert.IsType<Border>(VisualTreeHelper.GetParent(VisualTreeHelper.GetParent(image)));
                    Assert.Equal(144, preview.ActualWidth);
                    Assert.Equal(preview.ActualWidth, preview.ActualHeight);
                    Assert.Same(application.FindResource("LayerFillColorDefaultBrush"), preview.Background);
                    Assert.Empty(DesktopPresentationFixture.Descendants(page).OfType<ComboBox>());
                    var select = Assert.IsAssignableFrom<System.Windows.Controls.Button>(page.FindName("SelectWindowButton"));
                    Assert.Equal(localizer.Get("WindowPicker_Select"), select.Content);
                    Assert.Equal(select.Content, System.Windows.Automation.AutomationProperties.GetName(select));
                    Assert.True(select.TranslatePoint(new Point(select.ActualWidth, 0), page).X <= page.ActualWidth);
                    var bitmap = new RenderTargetBitmap(width, 720, 96, 96, PixelFormats.Pbgra32);
                    bitmap.Render(frame);
                    var previewDirectory = Path.Combine(AppContext.BaseDirectory, "previews");
                    Directory.CreateDirectory(previewDirectory);
                    using var file = File.Create(Path.Combine(previewDirectory, $"window-picker-{culture}-{theme}-{width}.png"));
                    var encoder = new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(bitmap));
                    encoder.Save(file);
                    page.IsOnboarding = true;
                    page.Width = 400;
                    page.HorizontalAlignment = HorizontalAlignment.Center;
                    host.UpdateLayout();
                    Assert.Equal(400, preview.ActualWidth);
                    Assert.InRange(preview.ActualHeight, 244, 246);
                    Assert.False(select.IsVisible);
                    Assert.True(image.IsVisible);
                    Assert.Same(source, image.Source);
                }
                finally { host.Close(); }
            }
        }
        finally
        {
            if (previousLocalization is null) application.Resources.Remove(LocalizationHost.ResourceKey);
            else application.Resources[LocalizationHost.ResourceKey] = previousLocalization;
        }
    }
}
