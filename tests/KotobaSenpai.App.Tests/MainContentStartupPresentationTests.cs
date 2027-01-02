using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using CommunityToolkit.Mvvm.ComponentModel;
using KotobaSenpai.App.Localization;
using KotobaSenpai.App.Views;

namespace KotobaSenpai.App.Tests;

[Collection("DesktopPresentation")]
public sealed class MainContentStartupPresentationTests
{
    [Fact]
    public Task Main_content_starts_cleanly_without_recognition_runtime()
        => DesktopScenarioRunner.RunAsync("main-startup");

    internal static void CheckMainContentStartup(Application application)
    {
        var previousLocalization = application.Resources[LocalizationHost.ResourceKey];
        var localizer = LocalizerFactory.Create(CultureInfo.GetCultureInfo("en"));
        using var localization = new LocalizationHost(localizer);
        application.Resources[LocalizationHost.ResourceKey] = localization;
        try
        {
            application.Resources.MergedDictionaries.Add(new ResourceDictionary
            {
                Source = new Uri("/KotobaSenpai.App;component/Themes/FluentColorIcons.xaml", UriKind.Relative),
            });
            var recognition = new StubRecognitionState();
            var content = new MainContentView { Width = 1100, Height = 752, DataContext = new { Recognition = recognition } };
            content.Measure(new Size(1100, 752));
            content.Arrange(new Rect(0, 0, 1100, 752));
            content.UpdateLayout();

            var navigation = Assert.IsType<TabControl>(content.FindName("MainNavigation"));
            navigation.ApplyTemplate();
            var footer = Assert.IsType<Border>(navigation.Template.FindName("FooterStatusBar", navigation));
            var icon = Assert.IsType<System.Windows.Controls.Image>(navigation.Template.FindName("FooterStatusIcon", navigation));
            var subtitle = Assert.IsType<System.Windows.Controls.TextBlock>(content.FindName("AppSubtitleText"));

            Assert.Same(application.FindResource("InfoColorIcon"), icon.Source);
            Assert.Equal(Visibility.Collapsed, icon.Visibility);
            var baselineHeight = footer.ActualHeight;
            Assert.True(baselineHeight >= 46, $"Expected single-line footer height >= 46 DIPs, got {baselineHeight:F2}.");

            foreach (var status in new[] { "", "   ", "Ready", null })
            {
                recognition.Status = status;
                content.UpdateLayout();
                var expected = string.IsNullOrWhiteSpace(status) ? Visibility.Collapsed : Visibility.Visible;
                Assert.Equal(expected, icon.Visibility);
                Assert.Equal(baselineHeight, footer.ActualHeight, precision: 2);
            }

            Assert.Equal(TextWrapping.NoWrap, subtitle.TextWrapping);
            Assert.Equal(TextTrimming.CharacterEllipsis, subtitle.TextTrimming);
            Assert.Equal("Japanese reading assistant", subtitle.ToolTip);
            Assert.True(subtitle.ActualHeight <= 18.5,
                $"English App_Subtitle must stay on a single line (<= 18.5 DIPs), got {subtitle.ActualHeight:F2}.");

            Assert.NotNull(navigation.ItemContainerStyle);
            Assert.Equal(3, navigation.Items.Count);
            navigation.SelectedIndex = 1;
            content.UpdateLayout();
            Assert.IsType<SettingsPage>(navigation.SelectedContent);
            navigation.SelectedIndex = 2;
            content.UpdateLayout();
            Assert.IsType<AboutPage>(navigation.SelectedContent);
        }
        finally
        {
            application.Resources[LocalizationHost.ResourceKey] = previousLocalization;
        }
    }

    private sealed class StubRecognitionState : ObservableObject
    {
        private string? _status;
        public string? Status
        {
            get => _status;
            set => SetProperty(ref _status, value);
        }
    }
}
