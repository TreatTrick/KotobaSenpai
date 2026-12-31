using KotobaSenpai.Core.Geometry;
using KotobaSenpai.Core.Tokenization;
using KotobaSenpai.Core.WordGrouping;
using KotobaSenpai.Presentation.Wpf.Overlay;

namespace KotobaSenpai.Presentation.Wpf.Tests;

public sealed class VerticalOverlayPresentationTests
{
    [Fact]
    public void FuriganaLayout_slices_along_Y_for_vertical_words_and_along_X_for_horizontal()
    {
        var token = new Token("日本", "日本", "日本", "ニホン", "ニホン", "ニホン", new PartsOfSpeech("名詞", "*", "*", "*"), "", "", "", 0);
        var vertical = new GroupedWord(token, new ScreenRect(100, 20, 30, 80))
            .WithOrientation(TextOrientation.Vertical);
        var horizontal = new GroupedWord(token, new ScreenRect(20, 100, 80, 30));

        var vPart = Assert.Single(FuriganaLayout.GetParts(vertical, 0, 1, 1, 2));
        var hPart = Assert.Single(FuriganaLayout.GetParts(horizontal, 0, 1, 1, 2));

        Assert.Equal(new ScreenRect(100, 60, 30, 40), vPart.Bounds);
        Assert.Equal(new ScreenRect(60, 100, 40, 30), hPart.Bounds);
    }

    [Fact]
    public void OverlayAnnotation_marks_vertical_elongated_and_bracket_glyphs_for_rotation()
    {
        Assert.True(OverlayAnnotation.RequiresVerticalRotation("ー"));
        Assert.True(OverlayAnnotation.RequiresVerticalRotation("〜"));
        Assert.True(OverlayAnnotation.RequiresVerticalRotation("「"));
        Assert.True(OverlayAnnotation.RequiresVerticalRotation("」"));
        Assert.False(OverlayAnnotation.RequiresVerticalRotation("あ"));
        Assert.False(OverlayAnnotation.RequiresVerticalRotation("桜"));
        Assert.False(OverlayAnnotation.RequiresVerticalRotation("ーー"));
    }

    [Fact]
    public void PhrasePopup_CalculatePlacement_prefers_left_for_vertical_and_right_for_horizontal()
    {
        var workArea = new ScreenRect(0, 0, 1200, 800);
        var anchor = new ScreenRect(550, 200, 32, 120);

        var verticalPlacement = PhrasePopup.CalculatePlacement(anchor, workArea, 300, 200, 8, TextOrientation.Vertical);
        var horizontalPlacement = PhrasePopup.CalculatePlacement(anchor, workArea, 300, 200, 8, TextOrientation.Horizontal);

        Assert.True(verticalPlacement.Right <= anchor.X);
        Assert.True(horizontalPlacement.X >= anchor.Right);
    }
}
