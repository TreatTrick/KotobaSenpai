using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using KotobaSenpai.App.Localization;
using KotobaSenpai.App.Views;
using Wpf.Ui.Controls;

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
        var localizer = LocalizerFactory.Create(CultureInfo.CurrentUICulture);
        using var localization = new LocalizationHost(localizer);
        application.Resources[LocalizationHost.ResourceKey] = localization;
        try
        {
            application.Resources.MergedDictionaries.Add(new ResourceDictionary
            {
                Source = new Uri("/KotobaSenpai.App;component/Themes/FluentColorIcons.xaml", UriKind.Relative),
            });

            var content = new MainContentView { Width = 1100, Height = 752, DataContext = new { } };
            content.Measure(new Size(1100, 752));
            content.Arrange(new Rect(0, 0, 1100, 752));
            content.UpdateLayout();

            var navigation = Assert.IsType<TabControl>(content.FindName("MainNavigation"));
            navigation.ApplyTemplate();
            Assert.Null(navigation.Template.FindName("FooterStatusBar", navigation));
            var subtitle = Assert.IsType<System.Windows.Controls.TextBlock>(content.FindName("AppSubtitleText"));

            Assert.Equal(TextWrapping.NoWrap, subtitle.TextWrapping);
            Assert.Equal(TextTrimming.CharacterEllipsis, subtitle.TextTrimming);
            Assert.Equal(localizer.Get("App_Subtitle"), subtitle.ToolTip);
            Assert.True(subtitle.ActualHeight <= 18.5,
                $"App_Subtitle must stay on a single line (<= 18.5 DIPs), got {subtitle.ActualHeight:F2}.");

            Assert.NotNull(navigation.ItemContainerStyle);
            Assert.Equal(3, navigation.Items.Count);
            navigation.SelectedIndex = 1;
            content.UpdateLayout();
            Assert.IsType<SettingsPage>(navigation.SelectedContent);
            navigation.SelectedIndex = 2;
            content.UpdateLayout();
            Assert.IsType<AboutPage>(navigation.SelectedContent);

            CheckMainWindowTitleBarAlignment();
        }
        finally
        {
            application.Resources[LocalizationHost.ResourceKey] = previousLocalization;
        }
    }

    private static void CheckMainWindowTitleBarAlignment()
    {
        var window = new MainWindow
        {
            Width = 1180,
            Height = 800,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -10000,
            Top = -10000,
            ShowActivated = false,
            ShowInTaskbar = false,
            DataContext = new { Onboarding = new { IsMain = true } },
        };
        try
        {
            window.Show();
            window.UpdateLayout();

            var titleBar = Assert.IsType<TitleBar>(window.FindName("AppTitleBar"));
            titleBar.ApplyTemplate();
            titleBar.UpdateLayout();

            var expectedCenterY = titleBar.ActualHeight / 2.0;
            Assert.Equal(32.0, titleBar.ActualHeight, precision: 2);

            var iconHost = Assert.IsType<ContentPresenter>(titleBar.Template.FindName("PART_Icon", titleBar));
            var imageIcon = Assert.Single(DesktopPresentationFixture.Descendants(iconHost).OfType<ImageIcon>());
            var titleBlock = Assert.Single(DesktopPresentationFixture.Descendants(titleBar).OfType<System.Windows.Controls.TextBlock>(),
                text => text.Text == titleBar.Title);
            var minimize = Assert.IsType<TitleBarButton>(titleBar.Template.FindName("PART_MinimizeButton", titleBar));
            var maximize = Assert.IsType<TitleBarButton>(titleBar.Template.FindName("PART_MaximizeButton", titleBar));
            var close = Assert.IsType<TitleBarButton>(titleBar.Template.FindName("PART_CloseButton", titleBar));

            Assert.Equal(16.0, imageIcon.ActualHeight, precision: 2);
            Assert.True(imageIcon.ActualHeight <= iconHost.ActualHeight + 0.01,
                $"TitleBar ImageIcon ({imageIcon.ActualHeight:F2}) overflows PART_Icon ({iconHost.ActualHeight:F2}).");

            foreach (var (name, element) in new (string, FrameworkElement)[]
            {
                ("PART_Icon", iconHost),
                ("ImageIcon", imageIcon),
                ("TitleText", titleBlock),
                ("PART_MinimizeButton", minimize),
                ("PART_MaximizeButton", maximize),
                ("PART_CloseButton", close),
            })
            {
                var top = element.TranslatePoint(new Point(0, 0), titleBar).Y;
                var centerY = top + (element.ActualHeight / 2.0);
                Assert.True(Math.Abs(centerY - expectedCenterY) <= 0.5,
                    $"{name} vertical center ({centerY:F2}) must match TitleBar center ({expectedCenterY:F2}).");
            }
        }
        finally
        {
            window.Close();
        }
    }
}
