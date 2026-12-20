using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Xml.Linq;
using KotobaSenpai.App.Controls;

namespace KotobaSenpai.App.Tests;

public sealed class FluentLightCoverageTests
{
    [Fact]
    public Task Shortcut_capture_and_readonly_hints_inherit_the_shared_presentation() => RunSta(() =>
    {
        var resources = LoadResources("Light");
        var button = new ShortcutCaptureButton { Style = (Style)resources[typeof(ShortcutCaptureButton)] };
        Assert.Equal(FluentLightKind.Button, FluentLight.GetKind(button));
        Assert.Equal(4, FluentLight.GetCornerRadius(button));
        Assert.Equal(new CornerRadius(4), button.CornerRadius);
        var hint = new ContentControl { Style = (Style)resources["ShortcutHint"], Content = new { GestureText = "Ctrl+Alt+Shift+F11" } };
        Assert.False(hint.Focusable);
        Assert.False(hint.IsHitTestVisible);
        Assert.Equal(Visibility.Visible, hint.Visibility);
        hint.Content = new { GestureText = "" };
        Assert.Equal(Visibility.Collapsed, hint.Visibility);
    });

    [Fact]
    public void All_five_actions_show_the_live_binding_beside_their_control()
    {
        var page = Source("Views/RecognitionPage.xaml");
        foreach (var action in new[] { "Recognize", "Automatic", "Stop", "Visibility", "Region" })
        {
            var expression = "{Binding Shortcuts." + action + ".Hint}";
            Assert.Single(page.Descendants(Presentation + "ContentControl"), element =>
                (string?)element.Attribute("Content") == "{Binding Shortcuts." + action + "}");
            Assert.Single(page.Descendants(), element => (string?)element.Attribute("AutomationProperties.AcceleratorKey") == expression);
        }
    }

    [Theory]
    [InlineData("Light")]
    [InlineData("Dark")]
    public Task Shortcut_keycaps_show_modifiers_and_the_inactive_state(string theme) => RunSta(() =>
    {
        var resources = LoadResources(theme);
        var hint = new ContentControl
        {
            Style = (Style)resources["ShortcutHint"],
            Content = new { GestureText = "Ctrl+Alt+Shift+F11", ShortcutLabel = "Shortcut",
                Keys = new[] { new { Text = "Ctrl", HasSeparator = false }, new { Text = "Alt", HasSeparator = true },
                    new { Text = "Shift", HasSeparator = true }, new { Text = "F11", HasSeparator = true } }, InactiveText = "Inactive" },
        };
        var frame = new Border { Background = (Brush)resources["SolidBackgroundFillColorBaseBrush"], Child = hint };
        var window = new Window
        {
            Resources = resources, Content = frame, Width = 300, Height = 120,
            WindowStyle = WindowStyle.None, ShowInTaskbar = false, ShowActivated = false,
            Left = -10000, Top = -10000,
        };
        try
        {
            window.Show();
            window.UpdateLayout();
            var settled = new DispatcherFrame();
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
            timer.Tick += (_, _) => { timer.Stop(); settled.Continue = false; };
            timer.Start();
            Dispatcher.PushFrame(settled);
            var visuals = VisualDescendants(hint).ToArray();
            var caps = visuals.OfType<Border>().Where(element => FluentLight.GetKind(element) == FluentLightKind.Surface).ToArray();
            Assert.Equal(4, caps.Length);
            Assert.All(caps, cap =>
            {
                Assert.Equal(new CornerRadius(4), cap.CornerRadius);
                Assert.Equal(4, FluentLight.GetCornerRadius(cap));
                Assert.True(cap.ActualWidth > 0);
                Assert.False(cap.IsHitTestVisible);
                Assert.True(cap.TranslatePoint(new Point(cap.ActualWidth, cap.ActualHeight), hint).X <= hint.ActualWidth + 0.5);
                Assert.True(cap.TranslatePoint(new Point(cap.ActualWidth, cap.ActualHeight), hint).Y <= hint.ActualHeight + 0.5);
            });
            Assert.Equal(3, visuals.OfType<TextBlock>().Count(text => text.Text == "+" && text.Visibility == Visibility.Visible));
            Assert.Contains(visuals.OfType<TextBlock>(), text => text.Text == "Shortcut" && text.IsVisible);
            Assert.Contains(visuals.OfType<TextBlock>(), text => text.Text == "Inactive" && text.IsVisible);
            var width = (int)Math.Ceiling(frame.ActualWidth);
            var height = (int)Math.Ceiling(frame.ActualHeight);
            var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(frame);
            var pixels = new byte[width * height * 4];
            bitmap.CopyPixels(pixels, width * 4, 0);
            var colors = Enumerable.Range(0, width * height).Select(index => BitConverter.ToUInt32(pixels, index * 4)).Distinct().Count();
            Assert.True(colors > 1, $"No visible keycaps: hint={hint.RenderSize}, position={hint.TransformToAncestor(frame).Transform(new Point())}, frame={frame.RenderSize}.");
            var directory = Path.Combine(AppContext.BaseDirectory, "previews");
            Directory.CreateDirectory(directory);
            using var file = File.Create(Path.Combine(directory, $"keycap-{theme}.png"));
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            encoder.Save(file);
        }
        finally { window.Close(); }
    });

    private static IEnumerable<DependencyObject> VisualDescendants(DependencyObject parent)
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            var child = VisualTreeHelper.GetChild(parent, index);
            yield return child;
            foreach (var descendant in VisualDescendants(child)) yield return descendant;
        }
    }

    private static readonly XNamespace Presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
    private static readonly XNamespace WpfUi = "http://schemas.lepo.co/wpfui/2022/xaml";
    private static readonly XNamespace Controls = "clr-namespace:KotobaSenpai.App.Controls";
    private static readonly XNamespace Views = "clr-namespace:KotobaSenpai.App.Views";

    [Fact]
    public void Fetch_models_uses_a_filled_accent_button_with_the_configuration_checks_corner_style()
    {
        var button = Assert.Single(Source("Views/OnboardingModelView.xaml").Descendants(),
            element => (string?)element.Attribute("Command") == "{Binding FetchModelsCommand}");
        Assert.Equal("{StaticResource OnboardingButton}", (string?)button.Attribute("Style"));
        Assert.Equal("{DynamicResource AccentFillColorDefaultBrush}", (string?)button.Attribute("Background"));
        Assert.Equal("{DynamicResource TextOnAccentFillColorPrimaryBrush}", (string?)button.Attribute("Foreground"));
    }

    [Fact]
    public void Onboarding_leaves_the_shell_mica_background_visible()
    {
        Assert.Equal("Mica", (string?)Source("MainWindow.xaml").Root!.Attribute("WindowBackdropType"));
        Assert.Equal("Transparent", (string?)Source("Views/OnboardingPage.xaml").Root!.Attribute("Background"));
    }

    [Theory]
    [InlineData("Light")]
    [InlineData("Dark")]
    public Task The_content_layer_is_translucent_in_both_themes(string theme) => RunSta(() =>
    {
        var brush = Assert.IsType<SolidColorBrush>(LoadResources(theme)["LayerFillColorDefaultBrush"]);
        Assert.InRange(brush.Color.A * brush.Opacity, 1, 254);
    });

    [Fact]
    public void The_shell_shares_one_light_host_between_onboarding_and_main_pages()
    {
        var shell = Source("MainWindow.xaml");
        var host = Assert.Single(shell.Descendants(Controls + nameof(FluentLightHost)));
        var content = Assert.Single(host.Elements(Presentation + nameof(ContentControl)));
        Assert.Single(content.Descendants(Views + "OnboardingPage"));
        Assert.Single(content.Descendants(Views + "MainContentView"));
        Assert.Empty(Source("Views/MainContentView.xaml").Descendants(Controls + nameof(FluentLightHost)));
    }

    [Fact]
    public void Every_window_and_popup_has_its_own_light_host_and_pages_inherit_the_shell_host()
    {
        var appRoot = AppSourceRoot();
        var offenders = new List<string>();

        foreach (var file in EnumerateAppXamlFiles(appRoot))
        {
            var relative = Path.GetRelativePath(appRoot, file).Replace(Path.DirectorySeparatorChar, '/');
            var document = XDocument.Load(file);
            var root = document.Root!;

            if (root.Name.LocalName is "Window" or "FluentWindow")
            {
                var hosts = root.Descendants(Controls + nameof(FluentLightHost)).Count();
                if (hosts != 1)
                    offenders.Add($"{relative}: Window root must contain exactly one FluentLightHost (found {hosts}).");
            }
            else if (root.Name.LocalName is "UserControl" or "Page")
            {
                var strayHosts = document.Descendants(Controls + nameof(FluentLightHost))
                    .Count(host => !host.Ancestors(Presentation + "Popup").Any());
                if (strayHosts > 0)
                    offenders.Add($"{relative}: UserControl/Page must inherit the shell FluentLightHost instead of declaring its own.");
            }

            foreach (var popup in document.Descendants(Presentation + "Popup"))
            {
                if (!popup.Descendants(Controls + nameof(FluentLightHost)).Any())
                    offenders.Add($"{relative}: Popup visual tree must provide its own FluentLightHost.");
            }
        }

        Assert.True(offenders.Count == 0, string.Join(Environment.NewLine, offenders));
    }

    [Fact]
    public Task Default_card_style_and_all_raw_cards_provide_fluent_light_surface() => RunSta(() =>
    {
        var resources = LoadResources("Light");
        Assert.True(resources.Contains(typeof(Wpf.Ui.Controls.Card)),
            "SettingsStyles.xaml must define an implicit Style for ui:Card with FluentLight defaults.");
        var style = Assert.IsType<Style>(resources[typeof(Wpf.Ui.Controls.Card)]);
        var card = new Wpf.Ui.Controls.Card { Style = style };
        Assert.Equal(FluentLightKind.Surface, FluentLight.GetKind(card));
        Assert.Equal(4d, FluentLight.GetCornerRadius(card));

        var appRoot = AppSourceRoot();
        var offenders = new List<string>();
        foreach (var file in EnumerateAppXamlFiles(appRoot))
        {
            var relative = Path.GetRelativePath(appRoot, file).Replace(Path.DirectorySeparatorChar, '/');
            var document = XDocument.Load(file);
            foreach (var element in document.Descendants(WpfUi + "Card"))
            {
                if ((string?)element.Attribute(Controls + "FluentLight.Kind") == "None")
                    offenders.Add($"{relative}: ui:Card must not disable FluentLight.");

                var cornerRadius = (string?)element.Attribute("CornerRadius");
                var lightRadius = (string?)element.Attribute(Controls + "FluentLight.CornerRadius");
                if (TryParseUniformNumber(cornerRadius, out var cr)
                    && TryParseUniformNumber(lightRadius, out var flCr)
                    && Math.Abs(cr - flCr) > 0.001)
                {
                    offenders.Add($"{relative}: ui:Card CornerRadius ({cr}) must match FluentLight.CornerRadius ({flCr}).");
                }
            }
        }

        Assert.True(offenders.Count == 0, string.Join(Environment.NewLine, offenders));
    });

    [Fact]
    public void All_buttons_in_app_xaml_inherit_or_declare_fluent_light()
    {
        var appRoot = AppSourceRoot();
        var sharedStyles = new Dictionary<string, XElement>(StringComparer.Ordinal);
        LoadKeyedStyles(Source("Themes/SettingsStyles.xaml"), sharedStyles);
        LoadKeyedStyles(Source("Themes/OnboardingStyles.xaml"), sharedStyles);

        var offenders = new List<string>();
        foreach (var file in EnumerateAppXamlFiles(appRoot))
        {
            var relative = Path.GetRelativePath(appRoot, file).Replace(Path.DirectorySeparatorChar, '/');
            var document = XDocument.Load(file);
            if (document.Root?.Name.LocalName == "ResourceDictionary") continue;

            var localStyles = new Dictionary<string, XElement>(sharedStyles, StringComparer.Ordinal);
            LoadKeyedStyles(document, localStyles);
            var implicitButtonKinds = LoadImplicitButtonStyles(document, localStyles);

            foreach (var button in document.Descendants().Where(e =>
                         (e.Name == Presentation + "Button" || e.Name == WpfUi + "Button")
                         && !e.Ancestors(Presentation + "ControlTemplate").Any()))
            {
                var explicitKind = (string?)button.Attribute(Controls + "FluentLight.Kind");
                if (explicitKind is "Button" or "Surface") continue;

                var styleAttr = (string?)button.Attribute("Style");
                if (TryExtractStaticResourceKey(styleAttr, out var styleKey)
                    && ResolveStyleKind(styleKey, localStyles) is "Button" or "Surface")
                {
                    continue;
                }

                if (string.IsNullOrWhiteSpace(styleAttr)
                    && implicitButtonKinds.TryGetValue(button.Name.LocalName, out var implicitKind)
                    && implicitKind is "Button" or "Surface")
                {
                    continue;
                }

                var name = (string?)button.Attribute(Xaml + "Name") ?? "<unnamed>";
                offenders.Add($"{relative}: <{button.Name.LocalName} x:Name=\"{name}\"> must inherit a FluentLight style or set controls:FluentLight.Kind.");
            }
        }

        Assert.True(offenders.Count == 0, string.Join(Environment.NewLine, offenders));
    }

    [Fact]
    public void Explicit_fluent_light_corner_radius_matches_rendered_corner_radius()
    {
        var appRoot = AppSourceRoot();
        var offenders = new List<string>();

        foreach (var file in EnumerateAppXamlFiles(appRoot))
        {
            var relative = Path.GetRelativePath(appRoot, file).Replace(Path.DirectorySeparatorChar, '/');
            var document = XDocument.Load(file);

            foreach (var element in document.Descendants())
            {
                var kind = (string?)element.Attribute(Controls + "FluentLight.Kind");
                var cornerAttr = (string?)element.Attribute("CornerRadius");
                var lightCornerAttr = (string?)element.Attribute(Controls + "FluentLight.CornerRadius");

                if (TryParseUniformNumber(cornerAttr, out var cr) && TryParseUniformNumber(lightCornerAttr, out var flCr)
                    && Math.Abs(cr - flCr) > 0.001)
                {
                    offenders.Add($"{relative}: <{element.Name.LocalName}> CornerRadius={cr} does not match FluentLight.CornerRadius={flCr}.");
                }

                if (kind is "Surface" or "Button"
                    && TryParseUniformNumber(cornerAttr, out var nonDefaultCr)
                    && Math.Abs(nonDefaultCr - 4) > 0.001
                    && string.IsNullOrWhiteSpace(lightCornerAttr))
                {
                    offenders.Add($"{relative}: <{element.Name.LocalName}> with CornerRadius={nonDefaultCr} must set matching FluentLight.CornerRadius.");
                }
            }

            foreach (var style in document.Descendants(Presentation + "Style"))
            {
                var setters = style.Elements(Presentation + "Setter").ToArray();
                var kind = setters.FirstOrDefault(s => (string?)s.Attribute("Property") == "controls:FluentLight.Kind")?.Attribute("Value")?.Value;
                var corner = setters.FirstOrDefault(s => (string?)s.Attribute("Property") == "CornerRadius")?.Attribute("Value")?.Value;
                var lightCorner = setters.FirstOrDefault(s => (string?)s.Attribute("Property") == "controls:FluentLight.CornerRadius")?.Attribute("Value")?.Value;

                if (TryParseUniformNumber(corner, out var cr) && TryParseUniformNumber(lightCorner, out var flCr)
                    && Math.Abs(cr - flCr) > 0.001)
                {
                    var key = (string?)style.Attribute(Xaml + "Key") ?? (string?)style.Attribute("TargetType") ?? "<style>";
                    offenders.Add($"{relative}: Style '{key}' CornerRadius={cr} does not match FluentLight.CornerRadius={flCr}.");
                }

                if (kind is "Surface" or "Button"
                    && TryParseUniformNumber(corner, out var nonDefaultCr)
                    && Math.Abs(nonDefaultCr - 4) > 0.001
                    && string.IsNullOrWhiteSpace(lightCorner))
                {
                    var key = (string?)style.Attribute(Xaml + "Key") ?? (string?)style.Attribute("TargetType") ?? "<style>";
                    offenders.Add($"{relative}: Style '{key}' with CornerRadius={nonDefaultCr} must set matching FluentLight.CornerRadius.");
                }
            }
        }

        Assert.True(offenders.Count == 0, string.Join(Environment.NewLine, offenders));
    }

    [Fact]
    public void Content_elements_do_not_declare_fluent_light_directly()
    {
        var appRoot = AppSourceRoot();
        var contentTypes = new HashSet<string>(StringComparer.Ordinal) { "TextBlock", "Image", "SymbolIcon", "Path", "Run" };
        var offenders = new List<string>();

        foreach (var file in EnumerateAppXamlFiles(appRoot))
        {
            var relative = Path.GetRelativePath(appRoot, file).Replace(Path.DirectorySeparatorChar, '/');
            var document = XDocument.Load(file);
            foreach (var element in document.Descendants().Where(e => contentTypes.Contains(e.Name.LocalName)))
            {
                var kind = (string?)element.Attribute(Controls + "FluentLight.Kind");
                if (kind is not null and not "None")
                    offenders.Add($"{relative}: Content element <{element.Name.LocalName}> must inherit FluentLight from its enclosing surface rather than setting Kind={kind}.");
            }
        }

        Assert.True(offenders.Count == 0, string.Join(Environment.NewLine, offenders));
    }

    [Fact]
    public void Standalone_surface_borders_declare_fluent_light_and_matching_corner_radius()
    {
        var appRoot = AppSourceRoot();
        var surfaceBrushes = new[]
        {
            "CardBackgroundFillColorDefaultBrush",
            "LayerFillColorDefaultBrush",
            "ControlFillColorSecondaryBrush",
        };
        var offenders = new List<string>();

        foreach (var file in EnumerateAppXamlFiles(appRoot))
        {
            var relative = Path.GetRelativePath(appRoot, file).Replace(Path.DirectorySeparatorChar, '/');
            var document = XDocument.Load(file);
            if (document.Root?.Name.LocalName == "ResourceDictionary") continue;

            foreach (var border in document.Descendants(Presentation + "Border"))
            {
                if (border.Ancestors(Presentation + "ControlTemplate").Any()) continue;
                if (border.Parent?.Name == Controls + nameof(FluentLightHost)) continue;
                if (TryParseUniformNumber((string?)border.Attribute("Width"), out var width) && width <= 32) continue;
                if (border.Attribute("Style") is not null) continue;

                var background = (string?)border.Attribute("Background") ?? string.Empty;
                if (!surfaceBrushes.Any(brush => background.Contains(brush, StringComparison.Ordinal))) continue;

                var cornerAttr = (string?)border.Attribute("CornerRadius");
                if (!TryParseUniformNumber(cornerAttr, out var cornerRadius)) continue;

                var kind = (string?)border.Attribute(Controls + "FluentLight.Kind");
                var name = (string?)border.Attribute(Xaml + "Name") ?? "<unnamed>";
                if (kind is not ("Surface" or "None"))
                {
                    offenders.Add($"{relative}: Standalone surface <Border x:Name=\"{name}\"> must set controls:FluentLight.Kind=\"Surface\" (or \"None\").");
                    continue;
                }

                if (kind == "Surface")
                {
                    var lightCornerAttr = (string?)border.Attribute(Controls + "FluentLight.CornerRadius");
                    if (!TryParseUniformNumber(lightCornerAttr, out var lightRadius) || Math.Abs(cornerRadius - lightRadius) > 0.001)
                    {
                        offenders.Add($"{relative}: Standalone surface <Border x:Name=\"{name}\"> CornerRadius ({cornerRadius}) must match controls:FluentLight.CornerRadius ({lightCornerAttr ?? "<missing>"}).");
                    }
                }
            }
        }

        Assert.True(offenders.Count == 0, string.Join(Environment.NewLine, offenders));
    }

    [Fact]
    public void Diagnostic_bundle_dialog_uses_fluent_light_surfaces_and_matching_button_corners()
    {
        var dialog = Source("Views/DiagnosticBundleDialog.xaml");
        var surface = Assert.Single(dialog.Descendants(Presentation + "Border"), element =>
            (string?)element.Attribute(Controls + "FluentLight.Kind") == "Surface");
        Assert.Equal("8", (string?)surface.Attribute(Controls + "FluentLight.CornerRadius"));

        var buttons = dialog.Descendants().Where(element => element.Name.LocalName == "Button").ToArray();
        Assert.Equal(3, buttons.Length);
        Assert.All(buttons, button => Assert.Equal("4", (string?)button.Attribute(Controls + "FluentLight.CornerRadius")));
    }

    [Theory]
    [InlineData("OnboardingButton", FluentLightKind.Button, 8)]
    [InlineData("OnboardingPrimaryButton", FluentLightKind.Button, 23)]
    [InlineData("OnboardingLinkButton", FluentLightKind.Button, 8)]
    [InlineData("OnboardingTab", FluentLightKind.Button, 6)]
    [InlineData("OnboardingStepBadge", FluentLightKind.Surface, 14)]
    [InlineData("OnboardingTextInput", FluentLightKind.Surface, 4)]
    [InlineData("OnboardingComboInput", FluentLightKind.Button, 4)]
    [InlineData("MaskedApiKeyInput", FluentLightKind.Surface, 4)]
    [InlineData("SettingInput", FluentLightKind.Button, 4)]
    [InlineData("SettingTextInput", FluentLightKind.Surface, 4)]
    [InlineData("SupportButton", FluentLightKind.Button, 6)]
    public Task Shared_styles_supply_light_feedback_and_match_control_corners(string key, FluentLightKind kind, double radius)
        => RunSta(() =>
        {
            var style = Assert.IsType<Style>(LoadResources("Light")[key]);
            var element = Assert.IsAssignableFrom<FrameworkElement>(Activator.CreateInstance(style.TargetType));
            element.Style = style;

            Assert.Equal(kind, FluentLight.GetKind(element));
            Assert.Equal(radius, FluentLight.GetCornerRadius(element));
        });

    // Inline the project dictionaries so their static references share a scope without starting Application.
    private static ResourceDictionary LoadResources(string theme) => (ResourceDictionary)XamlReader.Parse($$"""
                <ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                    xmlns:ui="clr-namespace:Wpf.Ui.Controls;assembly=Wpf.Ui"
                    xmlns:markup="clr-namespace:Wpf.Ui.Markup;assembly=Wpf.Ui"
                    xmlns:controls="clr-namespace:KotobaSenpai.App.Controls;assembly=KotobaSenpai.App"
                    xmlns:system="clr-namespace:System;assembly=System.Runtime">
                  <ResourceDictionary.MergedDictionaries>
                    <markup:ThemesDictionary Theme="{{theme}}" />
                    <markup:ControlsDictionary />
                  </ResourceDictionary.MergedDictionaries>
                  {{string.Join(Environment.NewLine, Source("../KotobaSenpai.Presentation.Wpf/Resources/FluentDesignTokens.xaml").Root!.Elements())}}
                  {{string.Join(Environment.NewLine, Source("Themes/SettingsStyles.xaml").Root!.Elements())}}
                  {{string.Join(Environment.NewLine, Source("Themes/OnboardingStyles.xaml").Root!.Elements())}}
                  {{string.Join(Environment.NewLine, Source("Views/Support/SupportWindow.xaml").Root!.Element(Presentation + "Window.Resources")!.Elements())}}
                </ResourceDictionary>
                """);

    private static string AppSourceRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var candidate = Path.Combine(directory.FullName, "src", "KotobaSenpai.App");
            if (Directory.Exists(candidate)) return candidate;
        }
        throw new DirectoryNotFoundException("Application source directory was not found.");
    }

    private static IEnumerable<string> EnumerateAppXamlFiles(string appRoot) =>
        Directory.EnumerateFiles(appRoot, "*.xaml", SearchOption.AllDirectories)
            .Where(path =>
            {
                var segments = path.Split(Path.DirectorySeparatorChar);
                return !segments.Contains("bin", StringComparer.OrdinalIgnoreCase)
                    && !segments.Contains("obj", StringComparer.OrdinalIgnoreCase);
            });

    private static bool TryParseUniformNumber(string? value, out double number)
    {
        number = 0;
        if (string.IsNullOrWhiteSpace(value)) return false;
        return double.TryParse(value.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out number);
    }

    private static void LoadKeyedStyles(XDocument document, IDictionary<string, XElement> styles)
    {
        foreach (var style in document.Descendants(Presentation + "Style"))
        {
            var key = (string?)style.Attribute(Xaml + "Key");
            if (!string.IsNullOrWhiteSpace(key))
                styles[key] = style;
        }
    }

    private static Dictionary<string, string> LoadImplicitButtonStyles(XDocument document, IReadOnlyDictionary<string, XElement> styles)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var style in document.Descendants(Presentation + "Style"))
        {
            if (style.Attribute(Xaml + "Key") is not null) continue;
            var target = (string?)style.Attribute("TargetType");
            if (target is not ("Button" or "ui:Button")) continue;
            var kind = ResolveStyleKind(style, styles, new HashSet<string>(StringComparer.Ordinal));
            if (kind is not null)
                result[target.Contains(':') ? target[(target.IndexOf(':') + 1)..] : target] = kind;
        }
        return result;
    }

    private static string? ResolveStyleKind(string key, IReadOnlyDictionary<string, XElement> styles)
        => styles.TryGetValue(key, out var style)
            ? ResolveStyleKind(style, styles, new HashSet<string>(StringComparer.Ordinal) { key })
            : null;

    private static string? ResolveStyleKind(XElement style, IReadOnlyDictionary<string, XElement> styles, HashSet<string> visited)
    {
        var kind = style.Elements(Presentation + "Setter")
            .FirstOrDefault(s => (string?)s.Attribute("Property") == "controls:FluentLight.Kind")
            ?.Attribute("Value")?.Value;
        if (!string.IsNullOrWhiteSpace(kind)) return kind;

        var basedOn = (string?)style.Attribute("BasedOn");
        if (TryExtractStaticResourceKey(basedOn, out var parentKey)
            && visited.Add(parentKey)
            && styles.TryGetValue(parentKey, out var parent))
        {
            return ResolveStyleKind(parent, styles, visited);
        }
        return null;
    }

    private static bool TryExtractStaticResourceKey(string? markup, out string key)
    {
        key = string.Empty;
        if (string.IsNullOrWhiteSpace(markup)) return false;
        var match = Regex.Match(markup.Trim(), @"^\{StaticResource\s+([^}\s]+)\}$");
        if (!match.Success) return false;
        key = match.Groups[1].Value;
        return true;
    }

    private static XDocument Source(string path)
    {
        var candidate = Path.Combine(AppSourceRoot(), path);
        if (File.Exists(candidate)) return XDocument.Load(candidate);
        throw new FileNotFoundException("Application XAML source was not found.", path);
    }

    private static Task RunSta(Action action)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { action(); completion.SetResult(); }
            catch (Exception exception) { completion.SetException(exception); }
            finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completion.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }
}
