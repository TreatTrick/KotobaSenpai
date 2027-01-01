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
        var rendered = new TargetWindowSnapshot(new WindowHandle((nint)42), "Target", new ScreenRect(100, 100, 800, 600), 1, true, false, true);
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
        var rendered = new TargetWindowSnapshot(new WindowHandle((nint)42), "Target", new ScreenRect(100, 100, 800, 600), 1, true, false, true);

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
        var target = new WindowTarget(new WindowHandle((nint)42), "Target", new ScreenRect(0, 0, 800, 600));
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

    [Theory]
    [InlineData(1.5, 1.0, 1.5)]
    [InlineData(null, 1.25, 1.25)]
    [InlineData(0.0, 1.75, 1.75)]
    [InlineData(null, 0.0, 1.0)]
    public void Render_dpi_scale_prefers_target_dpi_and_falls_back_safely(double? targetDpi, double overlayDpi, double expected)
        => Assert.Equal(expected, OverlayWindow.ResolveRenderDpiScale(targetDpi, overlayDpi), precision: 6);

    [Fact]
    public void Parses_wm_dpichanged_wparam_and_ignores_unrelated_or_zero_messages()
    {
        Assert.True(OverlayWindow.TryParseDpiChangedScale(OverlayWindow.WmDpiChanged, (144 << 16) | 144, out var scale150));
        Assert.Equal(1.5, scale150, precision: 6);

        Assert.True(OverlayWindow.TryParseDpiChangedScale(OverlayWindow.WmDpiChanged, (120 << 16) | 120, out var scale125));
        Assert.Equal(1.25, scale125, precision: 6);

        Assert.False(OverlayWindow.TryParseDpiChangedScale(0x0005, (144 << 16) | 144, out _));
        Assert.False(OverlayWindow.TryParseDpiChangedScale(OverlayWindow.WmDpiChanged, 0, out _));
    }

    [Theory]
    [InlineData(1.0, 1.5, true)]
    [InlineData(1.5, 1.5, false)]
    [InlineData(1.5, 1.50005, false)]
    [InlineData(1.0, 0.0, false)]
    public void Determines_when_dpi_change_requires_overlay_refresh(double rendered, double incoming, bool expected)
        => Assert.Equal(expected, OverlayWindow.ShouldRefreshForDpiChange(rendered, incoming));

    private static Token Token(string surface)
        => new(surface, surface, surface, surface, surface, surface,
            new PartsOfSpeech("助詞", "", "", ""), "", "", "", 0);
}
