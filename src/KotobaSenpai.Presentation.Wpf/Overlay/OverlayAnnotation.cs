using System.Globalization;
using System.Windows;
using System.Windows.Media;
using KotobaSenpai.Core.Settings;

namespace KotobaSenpai.Presentation.Wpf.Overlay;

public enum OverlayColorRole { Furigana, High, Low, Underline, Hover, Heiban }

/// <summary>Shares frozen brushes and pens across all annotations in one appearance snapshot.</summary>
public sealed class OverlayAnnotationStyle
{
    private readonly Brush[] _fills;
    private readonly Pen?[] _outlines;
    public OverlayAppearance Appearance { get; }

    public OverlayAnnotationStyle(OverlayAppearance appearance)
    {
        Appearance = appearance;
        string[] colors = [appearance.FuriganaColor, appearance.PitchHighColor, appearance.PitchLowColor,
            appearance.UnderlineColor, "#FF4500", appearance.PitchHeibanColor];
        _fills = colors.Select(CreateBrush).ToArray();
        _outlines = colors.Select(color =>
        {
            if (!appearance.OutlineEnabled)
                return null;
            // Drawing twice the requested width behind the fill leaves that width visible outside the geometry.
            var pen = new Pen(CreateBrush(OverlayAppearanceSettings.GetOutlineColor(color, appearance.OutlineColorMode)),
                appearance.OutlineThickness * 2)
                { LineJoin = PenLineJoin.Round };
            pen.Freeze();
            return pen;
        }).ToArray();
    }

    internal Brush Fill(OverlayColorRole role) => _fills[(int)role];
    internal Pen? Outline(OverlayColorRole role) => _outlines[(int)role];

    private static Brush CreateBrush(string hex)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return brush;
    }
}

/// <summary>Draws glyphs or rounded markers without changing their layout or mouse hit regions.</summary>
public sealed class OverlayAnnotation : FrameworkElement
{
    private OverlayAnnotationStyle _style;
    private OverlayColorRole _role;
    internal Geometry? Glyph { get; private init; }

    private OverlayAnnotation(double width, double height, OverlayColorRole role, OverlayAnnotationStyle style)
    {
        Width = width;
        Height = height;
        _role = role;
        _style = style;
        IsHitTestVisible = false;
        Focusable = false;
    }

    public OverlayColorRole Role
    {
        get => _role;
        set { if (_role != value) { _role = value; InvalidateVisual(); } }
    }

    private const string VerticalRotatedGlyphs = "ー〜～…‥「」『』（）［］｛｝〈〉《》【】－—";

    internal static bool RequiresVerticalRotation(string text)
        => text.Length == 1 && VerticalRotatedGlyphs.Contains(text[0]);

    /// <summary>Mirrors the JapaneseFontFamily token so glyphs resolve Japanese forms without merged app resources.</summary>
    public const string JapaneseFontFamilyName = "Yu Gothic UI, Meiryo UI, Yu Gothic, Meiryo";

    internal static CultureInfo JapaneseCulture { get; } = CultureInfo.GetCultureInfo("ja-JP");

    internal static Typeface JapaneseTypeface { get; } = new(new FontFamily(JapaneseFontFamilyName),
        FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);

    public static OverlayAnnotation CreateText(string text, double fontSize, OverlayColorRole role,
        OverlayAnnotationStyle style, double pixelsPerDip = 1, bool vertical = false)
    {
        var formatted = new FormattedText(text, JapaneseCulture, FlowDirection.LeftToRight, JapaneseTypeface,
            fontSize, Brushes.Black, pixelsPerDip);
        var glyph = formatted.BuildGeometry(new Point());
        var width = formatted.WidthIncludingTrailingWhitespace;
        var height = formatted.Height;
        if (vertical && RequiresVerticalRotation(text))
        {
            var rotated = glyph.Clone();
            rotated.Transform = new RotateTransform(90);
            var bounds = rotated.Bounds;
            if (!bounds.IsEmpty && bounds.Width > 0 && bounds.Height > 0)
            {
                var transformGroup = new TransformGroup();
                transformGroup.Children.Add(new RotateTransform(90));
                transformGroup.Children.Add(new TranslateTransform(-bounds.Left, -bounds.Top));
                transformGroup.Freeze();
                rotated.Transform = transformGroup;
                rotated.Freeze();
                return new OverlayAnnotation(bounds.Width, bounds.Height, role, style) { Glyph = rotated };
            }
            rotated.Freeze();
            return new OverlayAnnotation(width, height, role, style) { Glyph = rotated };
        }
        glyph.Freeze();
        return new OverlayAnnotation(width, height, role, style) { Glyph = glyph };
    }

    public static OverlayAnnotation CreatePill(double width, double height, OverlayColorRole role, OverlayAnnotationStyle style)
        => new(width, height, role, style);

    public void ApplyStyle(OverlayAnnotationStyle style)
    {
        _style = style;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        var outline = _style.Outline(Role);
        var fill = _style.Fill(Role);
        if (Glyph is { } glyph)
        {
            if (outline is not null)
                drawingContext.DrawGeometry(null, outline, glyph);
            drawingContext.DrawGeometry(fill, null, glyph);
        }
        else
        {
            var rect = new Rect(0, 0, Width, Height);
            var radius = Math.Min(Width, Height) / 2;
            if (outline is not null)
                drawingContext.DrawRoundedRectangle(null, outline, rect, radius, radius);
            drawingContext.DrawRoundedRectangle(fill, null, rect, radius, radius);
        }
    }
}
