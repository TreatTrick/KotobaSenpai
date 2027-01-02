using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using KotobaSenpai.Core.Geometry;
using KotobaSenpai.Core.PhraseAnalysis;
using KotobaSenpai.Core.Settings;
using KotobaSenpai.Presentation.Wpf.Overlay;
using Wpf.Ui.Appearance;

namespace KotobaSenpai.App.Tests;

[Collection("DesktopPresentation")]
public sealed class PhrasePopupThemeTests
{
    [Fact]
    public Task Open_popup_follows_application_theme_changes_without_replacing_content()
        => DesktopScenarioRunner.RunAsync("popup-theme");

    internal static void CheckPopupTheme(Application application)
    {
        PhrasePopup? popup = null;
        try
        {
            popup = new PhrasePopup(nativeHost: KotobaSenpai.Platform.Windows.Overlay.Win32OverlayNativeHost.Instance);
            popup.ShowWordMeaning(new WordMeaningView("Word", "", "Noun", "Meaning", ""),
                new ScreenRect(100, 100, 100, 30));
            var content = popup.DataContext;
            var frame = Assert.IsType<Border>(popup.FindName("PopupFrame"));
            var layer = Assert.IsType<Border>(frame.Child);
            var heading = Assert.IsType<TextBlock>(popup.FindName("Heading"));
            var backgrounds = new List<Color>();

            foreach (var theme in new[] { ApplicationTheme.Light, ApplicationTheme.Dark, ApplicationTheme.Light })
            {
                ApplicationThemeManager.Apply(theme, Wpf.Ui.Controls.WindowBackdropType.Mica, false);
                KotobaSenpai.App.Themes.BrandAccentManager.Apply(theme);
                popup.UpdateLayout();

                Assert.Same(application.FindResource("SolidBackgroundFillColorBaseBrush"), frame.Background);
                Assert.Same(application.FindResource("LayerFillColorDefaultBrush"), layer.Background);
                Assert.Same(application.FindResource("TextFillColorPrimaryBrush"), heading.Foreground);
                Assert.Same(content, popup.DataContext);
                Assert.True(popup.IsVisible);
                backgrounds.Add(Assert.IsType<SolidColorBrush>(frame.Background).Color);
                var bitmap = new RenderTargetBitmap((int)Math.Ceiling(popup.ActualWidth),
                    (int)Math.Ceiling(popup.ActualHeight), 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(popup);
                var pixel = new byte[4];
                bitmap.CopyPixels(new Int32Rect(10, 10, 1, 1), pixel, 4, 0);
                var alpha = 255 * (1 - OverlayAppearanceSettings.Default.PopupBackgroundTransparency);
                Assert.InRange(pixel[3], (byte)Math.Floor(alpha), (byte)Math.Ceiling(alpha));
                var directory = Path.Combine(AppContext.BaseDirectory, "previews");
                Directory.CreateDirectory(directory);
                using var file = File.Create(Path.Combine(directory, $"phrase-popup-{theme}.png"));
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bitmap));
                encoder.Save(file);
            }
            Assert.NotEqual(backgrounds[0], backgrounds[1]);
            Assert.Equal(backgrounds[0], backgrounds[2]);
        }
        finally
        {
            popup?.Close();
        }
    }
}
