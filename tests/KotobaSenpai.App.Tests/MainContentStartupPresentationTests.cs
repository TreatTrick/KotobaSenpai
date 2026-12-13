using System.Windows;
using System.Windows.Controls;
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
        application.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("/KotobaSenpai.App;component/Themes/FluentColorIcons.xaml", UriKind.Relative),
        });
        var content = new MainContentView { Width = 1100, Height = 752 };
        content.Measure(new Size(1100, 752));
        content.Arrange(new Rect(0, 0, 1100, 752));
        content.UpdateLayout();
        var navigation = Assert.IsType<TabControl>(content.FindName("MainNavigation"));
        Assert.NotNull(navigation.ItemContainerStyle);
        Assert.Equal(3, navigation.Items.Count);
        navigation.SelectedIndex = 1;
        content.UpdateLayout();
        Assert.IsType<SettingsPage>(navigation.SelectedContent);
        navigation.SelectedIndex = 2;
        content.UpdateLayout();
        Assert.IsType<AboutPage>(navigation.SelectedContent);
    }
}
