using System.Globalization;
using System.IO;
using System.Xml.Linq;

namespace KotobaSenpai.App.Tests;

public sealed class SurfaceHierarchyTests
{
    private static readonly XNamespace Presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";

    [Fact]
    public void Navigation_plane_continuity_and_sheet_boundary_are_configured_without_shifting_geometry()
    {
        var mainView = LoadAppXaml("Views/MainContentView.xaml");
        var contentSheet = Assert.Single(mainView.Descendants(Presentation + "Border"),
            element => (string?)element.Attribute(Xaml + "Name") == "ContentSheetBorder");
        Assert.Equal("8,0,0,0", (string?)contentSheet.Attribute("CornerRadius"));
        Assert.Equal("1,1,0,0", (string?)contentSheet.Attribute("BorderThickness"));

        var contentSheetStyle = Assert.IsType<XElement>(contentSheet.Element(Presentation + "Border.Style")?.Element(Presentation + "Style"));
        Assert.Contains(contentSheetStyle.Descendants(Presentation + "DataTrigger"),
            trigger => (string?)trigger.Attribute("Value") == "1"
                && trigger.Elements(Presentation + "Setter").Any(s => (string?)s.Attribute("Property") == "Background" && (string?)s.Attribute("Value") == "Transparent")
                && trigger.Elements(Presentation + "Setter").Any(s => (string?)s.Attribute("Property") == "BorderBrush" && (string?)s.Attribute("Value") == "Transparent"));
        AssertHasHighContrastBrushSetter(contentSheetStyle, "BorderBrush", "WindowFrameBrushKey");

        var settingsPage = LoadAppXaml("Views/SettingsPage.xaml");
        var middleNav = Assert.Single(settingsPage.Descendants(Presentation + "Border"),
            element => (string?)element.Attribute(Xaml + "Name") == "SettingsMiddleNavBorder");
        Assert.Equal("Transparent", (string?)middleNav.Attribute("Background"));
        Assert.Equal("Transparent", (string?)middleNav.Attribute("BorderBrush"));
        Assert.Equal("0,0,1,0", (string?)middleNav.Attribute("BorderThickness"));

        var settingsSheet = Assert.Single(settingsPage.Descendants(Presentation + "Border"),
            element => (string?)element.Attribute(Xaml + "Name") == "SettingsContentSheetBorder");
        Assert.Equal("1", (string?)settingsSheet.Attribute("Grid.Column"));
        Assert.Equal("8,0,0,0", (string?)settingsSheet.Attribute("CornerRadius"));
        Assert.Equal("1,1,0,0", (string?)settingsSheet.Attribute("BorderThickness"));
        Assert.Equal("-1,-1,0,0", (string?)settingsSheet.Attribute("Margin"));
        Assert.Equal("{DynamicResource LayerFillColorDefaultBrush}", (string?)settingsSheet.Attribute("Background"));
        Assert.NotNull(settingsSheet.Descendants(Presentation + "ScrollViewer")
            .SingleOrDefault(element => (string?)element.Attribute(Xaml + "Name") == "SettingsScrollViewer"));

        var settingsSheetStyle = Assert.IsType<XElement>(settingsSheet.Element(Presentation + "Border.Style")?.Element(Presentation + "Style"));
        AssertHasHighContrastBrushSetter(settingsSheetStyle, "BorderBrush", "WindowFrameBrushKey");
    }

    [Fact]
    public void Card_styles_separate_fill_from_sheet_with_soft_strokes_and_high_contrast_fallbacks()
    {
        var styles = LoadAppXaml("Themes/SettingsStyles.xaml");

        var uiCardStyle = Assert.Single(styles.Descendants(Presentation + "Style"),
            element => (string?)element.Attribute("TargetType") == "ui:Card");
        Assert.Contains(uiCardStyle.Elements(Presentation + "Setter"),
            setter => (string?)setter.Attribute("Property") == "Background"
                && (string?)setter.Attribute("Value") == "{DynamicResource LayerFillColorAltBrush}");
        Assert.Contains(uiCardStyle.Elements(Presentation + "Setter"),
            setter => (string?)setter.Attribute("Property") == "BorderBrush"
                && (string?)setter.Attribute("Value") == "{DynamicResource CardStrokeColorDefaultBrush}");
        AssertHasHighContrastBrushSetter(uiCardStyle, "Background", "WindowBrushKey");
        AssertHasHighContrastBrushSetter(uiCardStyle, "BorderBrush", "WindowFrameBrushKey");

        var settingsCardStyle = Assert.Single(styles.Descendants(Presentation + "Style"),
            element => (string?)element.Attribute("TargetType") == "controls:SettingsCard");
        // SettingsCard.Background keeps CardBackgroundFillColorDefaultBrush for existing presentation contracts.
        Assert.Contains(settingsCardStyle.Elements(Presentation + "Setter"),
            setter => (string?)setter.Attribute("Property") == "Background"
                && (string?)setter.Attribute("Value") == "{DynamicResource CardBackgroundFillColorDefaultBrush}");
        var cardSurface = Assert.Single(settingsCardStyle.Descendants(Presentation + "Border"),
            element => (string?)element.Attribute(Xaml + "Name") == "CardSurface");
        Assert.Equal("{DynamicResource LayerFillColorAltBrush}", (string?)cardSurface.Attribute("Background"));

        var cardBorder = Assert.Single(settingsCardStyle.Descendants(Presentation + "Border"),
            element => (string?)element.Attribute(Xaml + "Name") == "CardBorder");
        Assert.Equal("{TemplateBinding BorderBrush}", (string?)cardBorder.Attribute("BorderBrush"));
        Assert.True(double.TryParse((string?)cardBorder.Attribute("Opacity"), NumberStyles.Float, CultureInfo.InvariantCulture, out var opacity) && opacity is > 0 and < 1,
            "CardBorder must soften the hairline stroke on standard themes.");
        Assert.Equal("False", (string?)cardBorder.Attribute("IsHitTestVisible"));

        var highContrastTrigger = settingsCardStyle.Descendants(Presentation + "DataTrigger")
            .Single(trigger => (string?)trigger.Attribute("Value") == "True"
                && ((string?)trigger.Attribute("Binding") ?? string.Empty).Contains("HighContrast", StringComparison.Ordinal));
        Assert.Contains(highContrastTrigger.Elements(Presentation + "Setter"),
            setter => (string?)setter.Attribute("TargetName") == "CardSurface"
                && (string?)setter.Attribute("Property") == "Background"
                && ((string?)setter.Attribute("Value") ?? string.Empty).Contains("WindowBrushKey", StringComparison.Ordinal));
        Assert.Contains(highContrastTrigger.Elements(Presentation + "Setter"),
            setter => (string?)setter.Attribute("TargetName") == "CardBorder"
                && (string?)setter.Attribute("Property") == "BorderBrush"
                && ((string?)setter.Attribute("Value") ?? string.Empty).Contains("WindowFrameBrushKey", StringComparison.Ordinal));
        Assert.Contains(highContrastTrigger.Elements(Presentation + "Setter"),
            setter => (string?)setter.Attribute("TargetName") == "CardBorder"
                && (string?)setter.Attribute("Property") == "Opacity"
                && (string?)setter.Attribute("Value") == "1");
    }

    private static void AssertHasHighContrastBrushSetter(XElement style, string propertyName, string systemColorKey)
    {
        var trigger = style.Descendants(Presentation + "DataTrigger")
            .FirstOrDefault(element => (string?)element.Attribute("Value") == "True"
                && ((string?)element.Attribute("Binding") ?? string.Empty).Contains("HighContrast", StringComparison.Ordinal));
        Assert.NotNull(trigger);
        Assert.Contains(trigger.Elements(Presentation + "Setter"),
            setter => (string?)setter.Attribute("Property") == propertyName
                && ((string?)setter.Attribute("Value") ?? string.Empty).Contains(systemColorKey, StringComparison.Ordinal));
    }

    private static XDocument LoadAppXaml(string relativePath)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "src", "KotobaSenpai.App", relativePath);
            if (File.Exists(candidate))
                return XDocument.Load(candidate);
            dir = dir.Parent;
        }
        throw new FileNotFoundException("Application XAML source was not found.", relativePath);
    }
}
