using KotobaSenpai.Core.Dictionary;
using KotobaSenpai.Core.Geometry;
using KotobaSenpai.Core.Ocr;
using KotobaSenpai.Core.Overlay;
using KotobaSenpai.Core.PhraseAnalysis;
using KotobaSenpai.Core.Settings;
using KotobaSenpai.Core.TargetWindow;
using KotobaSenpai.Core.Tokenization;
using KotobaSenpai.Core.WordGrouping;

namespace KotobaSenpai.Core.Tests.Ocr;

public sealed class VerticalOcrCoreTests
{
    [Fact]
    public void Defaults_preserve_horizontal_orientation()
    {
        var line = new OcrLine([new OcrWord("あ", new ScreenRect(10, 10, 20, 20))]);
        var token = CreateToken("日本", "ニホン", 0);
        var word = new GroupedWord(token, new ScreenRect(10, 10, 40, 20));
        var overlayLine = new OverlayLine(10, 28, 40);

        Assert.Equal(TextOrientation.Horizontal, line.Orientation);
        Assert.Equal(TextOrientation.Horizontal, word.Orientation);
        Assert.Equal(TextOrientation.Horizontal, overlayLine.Orientation);
        Assert.Equal(40, overlayLine.Length);
        Assert.Equal(TextOrientation.Horizontal, OcrOrientationSettings.Resolve(null));
        Assert.Equal(TextOrientation.Horizontal, OcrOrientationSettings.Resolve("invalid"));
        Assert.Equal(TextOrientation.Vertical, OcrOrientationSettings.Resolve("vertical"));
    }

    [Fact]
    public void TextFlowGeometry_slices_and_measures_along_active_axis()
    {
        var hPrev = new ScreenRect(10, 10, 100, 20);
        var hNext = new ScreenRect(10, 50, 100, 20);
        Assert.Equal(20, TextFlowGeometry.GetGap(hPrev, hNext, TextOrientation.Horizontal));
        Assert.Equal(20, TextFlowGeometry.GetLineThickness(hPrev, TextOrientation.Horizontal));

        var vPrev = new ScreenRect(200, 10, 20, 120);
        var vNext = new ScreenRect(150, 10, 20, 120);
        Assert.Equal(30, TextFlowGeometry.GetGap(vPrev, vNext, TextOrientation.Vertical));
        Assert.Equal(20, TextFlowGeometry.GetLineThickness(vPrev, TextOrientation.Vertical));

        var hSlice = TextFlowGeometry.SliceBounds(new ScreenRect(0, 0, 100, 20), 1, 1, 2, TextOrientation.Horizontal);
        Assert.Equal(new ScreenRect(50, 0, 50, 20), hSlice);

        var vSlice = TextFlowGeometry.SliceBounds(new ScreenRect(10, 20, 24, 100), 1, 1, 2, TextOrientation.Vertical);
        Assert.Equal(new ScreenRect(10, 70, 24, 50), vSlice);

        // Degenerate totalLength returns original bounds without throwing.
        Assert.Equal(vSlice, TextFlowGeometry.SliceBounds(vSlice, 0, 1, 0, TextOrientation.Vertical));
    }

    [Fact]
    public void OcrLineOrdering_preserves_horizontal_order_verbatim()
    {
        var first = new OcrLine([new OcrWord("右", new ScreenRect(200, 10, 20, 20))]);
        var second = new OcrLine([new OcrWord("左", new ScreenRect(20, 10, 20, 20))]);
        IReadOnlyList<OcrLine> lines = [first, second];

        var ordered = OcrLineOrdering.OrderForReading(lines);

        Assert.Same(lines, ordered);
    }

    [Fact]
    public void OcrLineOrdering_sorts_vertical_columns_right_to_left_and_chars_top_to_bottom()
    {
        var leftColBottom = new OcrLine(
            [
                new OcrWord("界", new ScreenRect(52, 220, 24, 24)),
                new OcrWord("世", new ScreenRect(50, 190, 24, 24)),
            ],
            TextOrientation.Vertical);
        var rightColTop = new OcrLine(
            [
                new OcrWord("に", new ScreenRect(150, 40, 24, 24)),
                new OcrWord("こ", new ScreenRect(151, 10, 24, 24)),
            ],
            TextOrientation.Vertical);
        var rightColBottom = new OcrLine(
            [
                new OcrWord("は", new ScreenRect(152, 120, 24, 24)),
            ],
            TextOrientation.Vertical);

        var ordered = OcrLineOrdering.OrderForReading([leftColBottom, rightColBottom, rightColTop]);

        Assert.Equal(["こに", "は", "世界"], ordered.Select(line => line.Text).ToArray());
    }

    [Fact]
    public void OcrLineOrdering_keeps_all_lines_in_mixed_orientation_frames()
    {
        var hLine = new OcrLine([new OcrWord("横", new ScreenRect(10, 10, 20, 20))], TextOrientation.Horizontal);
        var vLeft = new OcrLine([new OcrWord("左", new ScreenRect(40, 100, 20, 40))], TextOrientation.Vertical);
        var vRight = new OcrLine([new OcrWord("右", new ScreenRect(140, 100, 20, 40))], TextOrientation.Vertical);

        var ordered = OcrLineOrdering.OrderForReading([hLine, vLeft, vRight]);

        Assert.Equal(["右", "左", "横"], ordered.Select(line => line.Text).ToArray());
    }

    [Fact]
    public void SentenceSegmenter_breaks_on_vertical_column_gap_and_orientation_change()
    {
        var segmenter = new SentenceSegmenter();
        var col1 = new OcrLine([new OcrWord("私", new ScreenRect(200, 10, 20, 60))], TextOrientation.Vertical);
        var col2Close = new OcrLine([new OcrWord("は", new ScreenRect(165, 10, 20, 60))], TextOrientation.Vertical); // gap = 15 <= 30
        var col3Far = new OcrLine([new OcrWord("猫", new ScreenRect(100, 10, 20, 60))], TextOrientation.Vertical);   // gap = 45 > 30
        var horizontal = new OcrLine([new OcrWord("だ", new ScreenRect(10, 100, 20, 20))], TextOrientation.Horizontal);

        var segments = segmenter.Segment([col1, col2Close, col3Far, horizontal]);

        Assert.Equal(3, segments.Count);
        Assert.Equal([0, 1], segments[0].LineIndices);
        Assert.Equal([2], segments[1].LineIndices);
        Assert.Equal([3], segments[2].LineIndices);
    }

    [Fact]
    public void OcrTextNormalizer_filters_vertical_ruby_by_width_without_affecting_horizontal()
    {
        var mainKanjiVertical = new SentenceTokenReference(
            0, 1, 0, 0, CreateToken("桜", "サクラ", 0), [new ScreenRect(100, 10, 30, 30)]);
        var rubyKanaVertical = new SentenceTokenReference(
            1, 2, 0, 0, CreateToken("さくら", "サクラ", 0), [new ScreenRect(132, 10, 12, 30)]); // narrow width, full height
        var mainKanjiHorizontal = new SentenceTokenReference(
            0, 3, 0, 0, CreateToken("猫", "ネコ", 0), [new ScreenRect(10, 100, 30, 30)]);
        var rubyKanaHorizontal = new SentenceTokenReference(
            1, 4, 0, 0, CreateToken("ねこ", "ネコ", 0), [new ScreenRect(10, 82, 30, 12)]); // short height, full width

        var orientations = new Dictionary<int, TextOrientation>
        {
            [1] = TextOrientation.Vertical,
            [2] = TextOrientation.Vertical,
            [3] = TextOrientation.Horizontal,
            [4] = TextOrientation.Horizontal,
        };

        var rubyLines = OcrTextNormalizer.GetSmallRubyLineIds(
            [mainKanjiVertical, rubyKanaVertical, mainKanjiHorizontal, rubyKanaHorizontal],
            orientations);

        Assert.Contains(2, rubyLines);
        Assert.DoesNotContain(1, rubyLines);
        Assert.Contains(4, rubyLines);
        Assert.DoesNotContain(3, rubyLines);
    }

    [Fact]
    public void WordOverlaySession_emits_left_edge_vertical_lines_and_preserves_horizontal_lines()
    {
        var target = new WindowTarget(new nint(1), "Test", new ScreenRect(0, 0, 400, 400));
        var verticalWord = new GroupedWord(CreateToken("桜", "サクラ", 0), new ScreenRect(200, 50, 24, 96))
            .WithOrientation(TextOrientation.Vertical);
        var horizontalWord = new GroupedWord(CreateToken("猫", "ネコ", 2), new ScreenRect(20, 300, 60, 24));

        var session = WordOverlaySession.Start(target, [verticalWord, horizontalWord]);

        Assert.Equal(2, session.Words.Count);
        Assert.Equal(new OverlayLine(200, 50, 96, 2, TextOrientation.Vertical), session.Lines[0]);
        Assert.Equal(new OverlayLine(20, 322, 60, 2, TextOrientation.Horizontal), session.Lines[1]);
    }

    [Fact]
    public void GroupedWord_fallback_source_token_lines_slice_vertically_when_oriented_vertical()
    {
        var t1 = CreateToken("日", "ニチ", 0);
        var t2 = CreateToken("本", "ホン", 1);
        var span = new LookupSpan([t1, t2], "日本", []);
        var word = new GroupedWord(span, [new ScreenRect(100, 20, 30, 80)]).WithOrientation(TextOrientation.Vertical);

        var rebuilt = word.WithRects([new ScreenRect(100, 20, 30, 80)]);

        Assert.Equal(new ScreenRect(100, 20, 30, 40), rebuilt.SourceTokenLines[0][0].Bounds);
        Assert.Equal(new ScreenRect(100, 60, 30, 40), rebuilt.SourceTokenLines[1][0].Bounds);
    }

    private static Token CreateToken(string surface, string reading, int startOffset)
        => new(surface, surface, surface, reading, reading, reading, new PartsOfSpeech("名詞", "*", "*", "*"), "", "", "", startOffset);
}
