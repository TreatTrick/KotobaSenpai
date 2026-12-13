using KotobaSenpai.Core.Geometry;
using KotobaSenpai.Core.Overlay;
using KotobaSenpai.Core.PhraseAnalysis;
using KotobaSenpai.Core.TargetWindow;
using KotobaSenpai.Core.Tokenization;
using KotobaSenpai.Core.WordGrouping;
using KotobaSenpai.Presentation.Wpf.Overlay;

namespace KotobaSenpai.Presentation.Wpf.Tests;

public sealed class OverlayHoverTests
{
    [Theory]
    [InlineData("reorder")]
    [InlineData("foreground")]
    [InlineData("title")]
    public void Non_geometry_window_events_preserve_the_hover_popup(string change)
    {
        var rendered = new TargetWindowSnapshot((nint)42, "Target", new ScreenRect(100, 100, 800, 600), 1, true, false, true);
        var current = change switch
        {
            "foreground" => rendered with { IsForeground = false },
            "title" => rendered with { Title = "Updated title" },
            _ => rendered with { }
        };

        Assert.False(OverlayWindow.RequiresGeometryRender(rendered, current, isVisible: true));
    }

    [Fact]
    public void Geometry_changes_and_restoring_a_hidden_overlay_still_rebuild_it()
    {
        var rendered = new TargetWindowSnapshot((nint)42, "Target", new ScreenRect(100, 100, 800, 600), 1, true, false, true);

        Assert.True(OverlayWindow.RequiresGeometryRender(null, rendered, isVisible: true));
        Assert.True(OverlayWindow.RequiresGeometryRender(rendered, rendered, isVisible: false));
        Assert.True(OverlayWindow.RequiresGeometryRender(rendered,
            rendered with { Bounds = new ScreenRect(200, 100, 800, 600) }, isVisible: true));
        Assert.True(OverlayWindow.RequiresGeometryRender(rendered,
            rendered with { Bounds = new ScreenRect(100, 100, 1000, 700) }, isVisible: true));
        Assert.True(OverlayWindow.RequiresGeometryRender(rendered,
            rendered with { DpiScale = 1.25 }, isVisible: true));
    }

    [Fact]
    public void Group_hover_maps_one_cross_line_word_to_all_underline_indices()
    {
        var lineOwners = new[] { 0, 0, 1 };

        var lineIndices = OverlayAnnotationLayer.GetLineIndicesForWords([0], lineOwners);

        Assert.Equal([0, 1], lineIndices);
    }

    [Fact]
    public void Group_hover_maps_all_member_words_without_using_word_indices_as_line_indices()
    {
        var lineOwners = new[] { 0, 0, 1, 2 };

        var lineIndices = OverlayAnnotationLayer.GetLineIndicesForWords([0, 2], lineOwners);

        Assert.Equal([0, 1, 3], lineIndices);
    }

    [Fact]
    public void Layout_preserving_updates_refresh_in_place_and_text_or_geometry_changes_reset_hover()
    {
        var target = new WindowTarget((nint)42, "Target", new ScreenRect(0, 0, 800, 600));
        var word = new GroupedWord(Token("あ"), new ScreenRect(10, 10, 20, 20)).WithSegmentId("s0");
        var rendered = WordOverlaySession.Start(target, [word]);
        var enriched = WordOverlaySession.Start(target, [word],
            wordMeanings: [new WordMeaningView("あ", "あ", "助詞", "meaning", "grammar") { SegmentId = "s0", SpanIndex = 0 }]);
        var moved = WordOverlaySession.Start(target,
            [new GroupedWord(Token("あ"), new ScreenRect(10, 60, 20, 20)).WithSegmentId("s0")]);
        var otherText = WordOverlaySession.Start(target,
            [new GroupedWord(Token("い"), new ScreenRect(10, 10, 20, 20)).WithSegmentId("s0")]);
        var longer = WordOverlaySession.Start(target, [word,
            new GroupedWord(Token("い"), new ScreenRect(40, 10, 20, 20)).WithSegmentId("s0")]);

        Assert.True(OverlayWindow.HasIdenticalWordLayout(rendered, enriched));
        Assert.False(OverlayWindow.HasIdenticalWordLayout(null, rendered));
        Assert.False(OverlayWindow.HasIdenticalWordLayout(rendered, moved));
        Assert.False(OverlayWindow.HasIdenticalWordLayout(rendered, otherText));
        Assert.False(OverlayWindow.HasIdenticalWordLayout(rendered, longer));
    }

    private static Token Token(string surface)
        => new(surface, surface, surface, surface, surface, surface,
            new PartsOfSpeech("助詞", "", "", ""), "", "", "", 0);
}
