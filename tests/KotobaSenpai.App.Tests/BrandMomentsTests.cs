using System.IO;
using System.Xml.Linq;

namespace KotobaSenpai.App.Tests;

/// <summary>Verifies P6 brand moment XAML contracts: mascot grounding, warm CoffeeButton, update badges, and support popup heading.</summary>
public sealed class BrandMomentsTests
{
    private static readonly XNamespace Presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";

    [Fact]
    public void Support_companion_grounds_mascot_with_non_hit_testable_shadow_hidden_in_high_contrast()
    {
        var doc = Source("src/KotobaSenpai.App/Views/Support/SupportCompanion.xaml");
        var shadow = doc.Descendants(Presentation + "Ellipse")
            .Single(element => (string?)element.Attribute(Xaml + "Name") == "MascotGroundShadow");

        Assert.Equal("False", (string?)shadow.Attribute("IsHitTestVisible"));
        Assert.Equal("False", (string?)shadow.Attribute("Focusable"));
        Assert.Equal("{DynamicResource TextFillColorPrimaryBrush}", (string?)shadow.Attribute("Fill"));

        var highContrastTrigger = shadow.Descendants(Presentation + "DataTrigger")
            .Single(trigger => ((string?)trigger.Attribute("Binding"))?.Contains("HighContrast", StringComparison.Ordinal) == true);
        Assert.Equal("True", (string?)highContrastTrigger.Attribute("Value"));
        var visibilitySetter = highContrastTrigger.Elements(Presentation + "Setter")
            .Single(setter => (string?)setter.Attribute("Property") == "Visibility");
        Assert.Equal("Collapsed", (string?)visibilitySetter.Attribute("Value"));

        var mascot = doc.Descendants()
            .Single(element => element.Name.LocalName == "MascotControl");
        Assert.Equal("134", (string?)mascot.Attribute("Width"));
        Assert.Equal("300", (string?)mascot.Attribute("Height"));
    }

    [Fact]
    public void Coffee_button_binds_p1_warm_tokens_without_hardcoded_yellow_or_green_colors()
    {
        var path = "src/KotobaSenpai.App/Views/Support/SupportCompanion.xaml";
        var raw = File.ReadAllText(SourcePath(path));

        foreach (var forbidden in new[] { "#6B4014", "#E0FFCC3D", "#FFFFCC3D", "#FFCC3D", "#1F55B95E", "#3355B95E", "#55B95E" })
            Assert.DoesNotContain(forbidden, raw, StringComparison.OrdinalIgnoreCase);

        foreach (var brush in new[]
                 {
                     "{DynamicResource BrandWarmSoftFillBrush}",
                     "{DynamicResource BrandWarmSoftHoverFillBrush}",
                     "{DynamicResource BrandWarmSoftForegroundBrush}",
                     "{DynamicResource BrandWarmSupportedFillBrush}",
                     "{DynamicResource BrandWarmSupportedHoverFillBrush}",
                     "{DynamicResource TextFillColorPrimaryBrush}",
                     "{DynamicResource AccentFillColorDefaultBrush}",
                     "SystemColors.ControlBrushKey",
                     "SystemColors.ControlTextBrushKey",
                     "SystemColors.HighlightBrushKey",
                     "SystemColors.HighlightTextBrushKey",
                 })
        {
            Assert.Contains(brush, raw, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Navigation_update_badges_share_theme_aware_template_and_preserve_metadata()
    {
        var doc = Source("src/KotobaSenpai.App/Views/MainContentView.xaml");
        var template = doc.Descendants(Presentation + "ControlTemplate")
            .Single(element => (string?)element.Attribute(Xaml + "Key") == "UpdateBadgeTemplate");

        var circle = template.Descendants(Presentation + "Ellipse")
            .Single(element => (string?)element.Attribute(Xaml + "Name") == "BadgeCircle");
        var arrow = template.Descendants(Presentation + "Path")
            .Single(element => (string?)element.Attribute(Xaml + "Name") == "BadgeArrow");

        Assert.Equal("{DynamicResource BrandWarmBadgeBrush}", (string?)circle.Attribute("Fill"));
        Assert.Equal("{DynamicResource BrandWarmBadgeForegroundBrush}", (string?)arrow.Attribute("Stroke"));

        var highContrastTrigger = template.Descendants(Presentation + "DataTrigger")
            .Single(trigger => ((string?)trigger.Attribute("Binding"))?.Contains("HighContrast", StringComparison.Ordinal) == true);
        Assert.Contains("SystemColors.HighlightBrushKey", highContrastTrigger.ToString(), StringComparison.Ordinal);
        Assert.Contains("SystemColors.HighlightTextBrushKey", highContrastTrigger.ToString(), StringComparison.Ordinal);

        var style = doc.Descendants(Presentation + "Style")
            .Single(element => (string?)element.Attribute(Xaml + "Key") == "UpdateBadgeStyle");
        var setters = style.Elements(Presentation + "Setter")
            .ToDictionary(s => (string)s.Attribute("Property")!, s => (string)s.Attribute("Value")!);
        Assert.Equal("{StaticResource UpdateBadgeTemplate}", setters["Template"]);
        Assert.Equal("18", setters["Width"]);
        Assert.Equal("18", setters["Height"]);
        Assert.Equal("8,0,0,0", setters["Margin"]);
        Assert.Equal("False", setters["Focusable"]);
        Assert.Equal("False", setters["IsTabStop"]);

        foreach (var (name, tooltipKey) in new[]
                 {
                     ("SettingsUpdateIndicator", "Assets_UpdateAvailableBadge"),
                     ("AboutUpdateIndicator", "About_UpdateAvailable"),
                 })
        {
            var badge = doc.Descendants(Presentation + "Control")
                .Single(element => (string?)element.Attribute(Xaml + "Name") == name);
            Assert.Equal("{StaticResource UpdateBadgeStyle}", (string?)badge.Attribute("Style"));
            Assert.Equal($"{{loc:Loc Key={tooltipKey}}}", (string?)badge.Attribute("ToolTip"));
            Assert.Equal($"{{loc:Loc Key={tooltipKey}}}", (string?)badge.Attribute("AutomationProperties.Name"));
            Assert.Equal("Polite", (string?)badge.Attribute("AutomationProperties.LiveSetting"));
        }

        Assert.DoesNotContain("UpdateAvailableColorIcon",
            File.ReadAllText(SourcePath("src/KotobaSenpai.App/Views/MainContentView.xaml")),
            StringComparison.Ordinal);
    }

    [Fact]
    public void Support_window_received_heading_uses_brand_warm_badge_brush_with_high_contrast_fallback()
    {
        var path = "src/KotobaSenpai.App/Views/Support/SupportWindow.xaml";
        var raw = File.ReadAllText(SourcePath(path));
        Assert.DoesNotContain("#E56796", raw, StringComparison.OrdinalIgnoreCase);

        var doc = Source(path);
        var heading = doc.Descendants(Presentation + "TextBlock")
            .Single(element => (string?)element.Attribute(Xaml + "Name") == "ReceivedHeading");
        Assert.Contains("{DynamicResource BrandWarmBadgeBrush}", heading.ToString(), StringComparison.Ordinal);
        Assert.Contains("HighContrast", heading.ToString(), StringComparison.Ordinal);
        Assert.Contains("SystemColors.ControlTextBrushKey", heading.ToString(), StringComparison.Ordinal);
    }

    private static XDocument Source(string relativePath) => XDocument.Load(SourcePath(relativePath));

    private static string SourcePath(string relativePath)
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var candidate = Path.Combine(directory.FullName, relativePath);
            if (File.Exists(candidate))
                return candidate;
        }
        throw new FileNotFoundException("Repository source file was not found.", relativePath);
    }
}
