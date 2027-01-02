using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Text;
using KotobaSenpai.Core.Geometry;
using KotobaSenpai.Core.Ocr;
using KotobaSenpai.Core.TargetWindow;
using KotobaSenpai.Platform.Windows.Ocr.MeikiOcr;
using KotobaSenpai.Platform.Windows.Ocr.NdlocrLite;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace KotobaSenpai.Platform.Windows.Tests;

public sealed class NdlocrLiteCharacterBoxAlignerTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Vertical_alignment_tracks_actual_glyph_ink_without_punctuation_drift(bool darkMode)
    {
        var bg = darkMode ? Color.FromArgb(59, 55, 48) : Color.White;
        var fg = darkMode ? Color.FromArgb(232, 226, 212) : Color.FromArgb(24, 24, 24);
        string[] samples =
        [
            "大地主が言った。農民はびくっとなって、身体を縮ませる。",
            "「なに勝手に仕切ってんだ」",
            "足を下ろす。",
        ];

        var fontName = ResolveJapaneseFontName();
        foreach (var text in samples)
        {
            var (frame, lineBounds, truth) = RenderVerticalLine(text, fontName, 30f, 32f, bg, fg, compressYakumono: false);
            var runes = text.EnumerateRunes().ToArray();
            var rects = NdlocrLiteCharacterBoxAligner.Align(frame, lineBounds, runes, TextOrientation.Vertical);

            Assert.Equal(runes.Length, rects.Length);
            for (var i = 0; i < runes.Length; i++)
            {
                var predictedCenter = (rects[i].Y + rects[i].Bottom) / 2.0;
                var actualCenter = (truth[i].Top + truth[i].Bottom) / 2.0;
                var error = Math.Abs(predictedCenter - actualCenter);
                Assert.True(
                    error <= 4.0,
                    $"Vertical glyph '{runes[i]}' at index {i} drifted by {error:F1}px (predicted={rects[i].Y}..{rects[i].Bottom}, truth={truth[i].Top}..{truth[i].Bottom}).");
            }
        }
    }

    [Fact]
    public void Vertical_alignment_handles_ichi_split_strokes_yakumono_compression_and_dropped_space()
    {
        const string rendered = "「一二三言った。」「本当? 縮ませる。」";
        const string recognized = "「一二三言った。」「本当?縮ませる。」";

        var fontName = ResolveJapaneseFontName();
        var (frame, lineBounds, renderedTruth) = RenderVerticalLine(
            rendered, fontName, 30f, 36f, Color.White, Color.Black, compressYakumono: true);

        var expectedTruth = new List<(Rune Rune, int Top, int Bottom)>();
        var renderedRunes = rendered.EnumerateRunes().ToArray();
        for (var i = 0; i < renderedRunes.Length; i++)
        {
            if (!Rune.IsWhiteSpace(renderedRunes[i]))
                expectedTruth.Add((renderedRunes[i], renderedTruth[i].Top, renderedTruth[i].Bottom));
        }

        var runes = recognized.EnumerateRunes().ToArray();
        var rects = NdlocrLiteCharacterBoxAligner.Align(frame, lineBounds, runes, TextOrientation.Vertical);
        Assert.Equal(expectedTruth.Count, rects.Length);

        for (var i = 0; i < rects.Length; i++)
        {
            var predictedCenter = (rects[i].Y + rects[i].Bottom) / 2.0;
            var actualCenter = (expectedTruth[i].Top + expectedTruth[i].Bottom) / 2.0;
            var error = Math.Abs(predictedCenter - actualCenter);
            Assert.True(
                error <= 5.0,
                $"Glyph '{runes[i]}' at index {i} drifted by {error:F1}px (predicted={rects[i].Y}..{rects[i].Bottom}, truth={expectedTruth[i].Top}..{expectedTruth[i].Bottom}).");

            if (i > 0)
            {
                Assert.True(
                    rects[i].Y >= rects[i - 1].Bottom - 1,
                    $"Adjacent vertical boxes overlapped between '{runes[i - 1]}' ({rects[i - 1].Y}..{rects[i - 1].Bottom}) and '{runes[i]}' ({rects[i].Y}..{rects[i].Bottom}).");
            }
        }

        // Kanji '一' (index 1) should be expanded to a comfortable hover/underline height without overlapping neighbors.
        var ichiRect = rects[1];
        Assert.True(ichiRect.Height >= 12, $"Expected expanded height for vertical '一', got {ichiRect.Height}px.");
    }

    [Fact]
    public void Vertical_alignment_handles_gradient_background()
    {
        const string text = "大地主が言った。身体を縮ませる。";
        const int width = 120;
        const int height = 760;
        var fontName = ResolveJapaneseFontName();
        using var bitmap = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        var truth = new List<(int Top, int Bottom)>();

        using (var graphics = Graphics.FromImage(bitmap))
        {
            using (var bgBrush = new LinearGradientBrush(
                new Rectangle(0, 0, width, height),
                Color.FromArgb(40, 90, 160),
                Color.FromArgb(15, 25, 50),
                LinearGradientMode.Vertical))
            {
                graphics.FillRectangle(bgBrush, 0, 0, width, height);
            }

            graphics.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            using var font = new Font(fontName, 30f, FontStyle.Regular, GraphicsUnit.Pixel);
            using var sf = new StringFormat(StringFormatFlags.DirectionVertical);
            var y = 40f;
            foreach (var rune in text.EnumerateRunes())
            {
                var ch = rune.ToString();
                var (inkTop, inkBot) = MeasureSingleVerticalGlyphInk(ch, font, sf, 48, 60);
                graphics.DrawString(ch, font, Brushes.White, new PointF(38f, y), sf);
                truth.Add(((int)MathF.Round(y + inkTop), (int)MathF.Round(y + inkBot)));
                y += 36f;
            }
        }

        var frame = new CapturedFrame(width, height, OcrBitmap.CopyPixels(bitmap), 1L);
        var lineBounds = new ScreenRect(32, truth[0].Top - 2, 48, truth[^1].Bottom - truth[0].Top + 4);
        var runes = text.EnumerateRunes().ToArray();
        var rects = NdlocrLiteCharacterBoxAligner.Align(frame, lineBounds, runes, TextOrientation.Vertical);

        Assert.Equal(runes.Length, rects.Length);
        for (var i = 0; i < runes.Length; i++)
        {
            var predictedCenter = (rects[i].Y + rects[i].Bottom) / 2.0;
            var actualCenter = (truth[i].Top + truth[i].Bottom) / 2.0;
            Assert.True(
                Math.Abs(predictedCenter - actualCenter) <= 4.0,
                $"Gradient vertical glyph '{runes[i]}' drifted (predicted={rects[i].Y}..{rects[i].Bottom}, truth={truth[i].Top}..{truth[i].Bottom}).");
        }
    }

    [Theory]
    [InlineData("第12話:  薬屋のひとりごと 5", "第12話:薬屋のひとりごと5")]
    [InlineData("第12話:  薬屋のひとりごと 5", "第12話: 薬屋のひとりごと 5")]
    public void Horizontal_alignment_handles_proportional_ascii_and_spaces(string rendered, string recognized)
    {
        const int width = 760;
        const int height = 96;
        var fontName = ResolveJapaneseFontName();
        using var bitmap = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        using (var graphics = Graphics.FromImage(bitmap))
        {
            graphics.Clear(Color.White);
            graphics.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            using var font = new Font(fontName, 30f, FontStyle.Regular, GraphicsUnit.Pixel);
            graphics.DrawString(rendered, font, Brushes.Black, new PointF(24f, 24f));
        }

        var pixels = OcrBitmap.CopyPixels(bitmap);
        var frame = new CapturedFrame(width, height, pixels, 1L);
        var (inkLeft, inkRight) = FindHorizontalInkBounds(pixels, width, height);
        var lineBounds = new ScreenRect(Math.Max(0, inkLeft - 2), 18, inkRight - inkLeft + 4, 48);

        var runes = recognized.EnumerateRunes().ToArray();
        var rects = NdlocrLiteCharacterBoxAligner.Align(frame, lineBounds, runes, TextOrientation.Horizontal);

        Assert.Equal(runes.Length, rects.Length);
        for (var i = 0; i < rects.Length; i++)
        {
            Assert.True(rects[i].Width > 0 && rects[i].Height > 0);
            if (i > 0)
                Assert.True(rects[i].X >= rects[i - 1].X, $"Expected monotonic X ordering at index {i} ('{runes[i]}').");
        }

        // Verify the final ASCII digit '5' stays aligned near the right end of ink rather than stretched across space.
        var lastRect = rects[^1];
        Assert.True(
            lastRect.Right >= inkRight - 3 && lastRect.Width <= 24,
            $"Expected trailing '5' box tight at right ink edge {inkRight}, got {lastRect}.");

        // Verify BuildOcrLine skips emitted whitespace while keeping surrounding character boxes anchored.
        var line = NdlocrLitePostprocessor.BuildOcrLine(
            recognized, 0.99f, lineBounds.X, lineBounds.Y, lineBounds.Right, lineBounds.Bottom, width, height, frame: frame);
        Assert.NotNull(line);
        Assert.Equal(recognized.Replace(" ", string.Empty, StringComparison.Ordinal), line!.Text);
        Assert.Equal(lastRect, line.Words[^1].FrameBounds);
    }

    [Fact]
    public void Aligner_handles_noisy_fallback_null_frame_single_char_touching_glyphs_and_surrogate_pairs()
    {
        // 1. Noisy textured background triggers graceful monotonic weighted fallback.
        const int width = 60;
        const int height = 400;
        var noise = new byte[width * height * 4];
        new Random(42).NextBytes(noise);
        var noisyFrame = new CapturedFrame(width, height, noise, 1L);
        var sampleRunes = "「身体を縮ませる。」".EnumerateRunes().ToArray();
        var noisyRects = NdlocrLiteCharacterBoxAligner.Align(noisyFrame, new ScreenRect(5, 10, 40, 360), sampleRunes, TextOrientation.Vertical);
        AssertMonotonicInBounds(noisyRects, new ScreenRect(5, 10, 40, 360), TextOrientation.Vertical);
        Assert.True(noisyRects[0].Height < noisyRects[2].Height, "Expected leading '「' fallback slice to be shorter than kanji.");
        Assert.True(noisyRects[^1].Height < noisyRects[2].Height, "Expected trailing '。' fallback slice to be shorter than kanji.");

        // 2. Null frame still applies typographic boundary-punctuation weighting.
        var nullRects = NdlocrLiteCharacterBoxAligner.Align(null, new ScreenRect(10, 20, 30, 300), sampleRunes, TextOrientation.Vertical);
        Assert.Equal(sampleRunes.Length, nullRects.Length);
        AssertMonotonicInBounds(nullRects, new ScreenRect(10, 20, 30, 300), TextOrientation.Vertical);
        Assert.True(nullRects[0].Height < nullRects[2].Height);
        Assert.True(nullRects[^1].Height < nullRects[2].Height);

        // 3. Single-character vertical '一' expands slightly for hover ergonomics inside box bounds.
        var singleBmp = new byte[40 * 40 * 4];
        for (var y = 18; y <= 21; y++)
            for (var x = 8; x <= 31; x++)
            {
                var off = (y * 40 + x) * 4;
                singleBmp[off] = 255;
                singleBmp[off + 1] = 255;
                singleBmp[off + 2] = 255;
                singleBmp[off + 3] = 255;
            }
        var singleFrame = new CapturedFrame(40, 40, singleBmp, 1L);
        var singleRects = NdlocrLiteCharacterBoxAligner.Align(singleFrame, new ScreenRect(4, 4, 32, 32), ['一'.ToRune()], TextOrientation.Vertical);
        Assert.Single(singleRects);
        Assert.True(singleRects[0].Height > 4, $"Expected expanded single vertical '一' height, got {singleRects[0].Height}.");

        // 4. Touching glyphs and non-BMP surrogate pairs ('𠮟る').
        const string surrogateText = "𠮟る";
        var surrogateRunes = surrogateText.EnumerateRunes().ToArray();
        Assert.Equal(2, surrogateRunes.Length);
        var touchBmp = new byte[40 * 80 * 4];
        for (var y = 6; y < 74; y++)
            for (var x = 8; x < 32; x++)
            {
                var off = (y * 40 + x) * 4;
                touchBmp[off] = 255;
                touchBmp[off + 1] = 255;
                touchBmp[off + 2] = 255;
                touchBmp[off + 3] = 255;
            }
        var touchFrame = new CapturedFrame(40, 80, touchBmp, 1L);
        var touchLine = NdlocrLitePostprocessor.BuildOcrLine(surrogateText, 0.95f, 4, 4, 36, 76, 40, 80, frame: touchFrame);
        Assert.NotNull(touchLine);
        Assert.Equal(2, touchLine!.Words.Count);
        Assert.Equal("𠮟", touchLine.Words[0].Text);
        Assert.Equal("る", touchLine.Words[1].Text);
    }

    [Fact]
    public void ParseDetections_suppresses_embedded_cross_class_sub_line_while_keeping_adjacent_column()
    {
        // label = classIndex + 1: 2 -> cls=1 (line_main), 5 -> cls=4 (line_note).
        var labels = new DenseTensor<long>([1, 3]);
        labels[0, 0] = 2; // cls=1 full column
        labels[0, 1] = 5; // cls=4 embedded sub-line (100% inside full column)
        labels[0, 2] = 2; // cls=1 adjacent column

        var boxes = new DenseTensor<float>([1, 3, 4]);
        // Full column: (285, 105) - (316, 842)
        boxes[0, 0, 0] = 285f; boxes[0, 0, 1] = 105f; boxes[0, 0, 2] = 316f; boxes[0, 0, 3] = 842f;
        // Embedded sub-line: (286, 272) - (314, 516)
        boxes[0, 1, 0] = 286f; boxes[0, 1, 1] = 272f; boxes[0, 1, 2] = 314f; boxes[0, 1, 3] = 516f;
        // Adjacent column: (344, 118) - (375, 931)
        boxes[0, 2, 0] = 344f; boxes[0, 2, 1] = 118f; boxes[0, 2, 2] = 375f; boxes[0, 2, 3] = 931f;

        var scores = new DenseTensor<float>([1, 3]);
        scores[0, 0] = 0.74f;
        scores[0, 1] = 0.31f;
        scores[0, 2] = 0.90f;

        NamedOnnxValue[] outputs =
        [
            NamedOnnxValue.CreateFromTensor("labels", labels),
            NamedOnnxValue.CreateFromTensor("boxes", boxes),
            NamedOnnxValue.CreateFromTensor("scores", scores),
        ];

        var detections = NdlocrLitePostprocessor.ParseDetections(outputs, maxWh: 1000, inputWidth: 1000, inputHeight: 1000, frameWidth: 541, frameHeight: 1234);
        Assert.Equal(2, detections.Count);
        Assert.All(detections, d => Assert.Equal(1, d.ClassIndex));
        Assert.Contains(detections, d => d.X1 == 285 && d.Y1 == 105);
        Assert.Contains(detections, d => d.X1 == 344 && d.Y1 == 118);
    }

    [Fact]
    public void Ruby_filter_removes_adjacent_furigana_and_preserves_body_lines_headers_and_page_numbers()
    {
        var leftBodyColumn = new OcrLine(
        [
            new OcrWord("呆", new ScreenRect(82, 116, 31, 31), 0.99f),
            new OcrWord("れ", new ScreenRect(82, 147, 31, 31), 0.99f),
        ], TextOrientation.Vertical);

        var rightBodyColumn = new OcrLine(
        [
            new OcrWord("賭", new ScreenRect(285, 260, 31, 31), 0.99f),
            new OcrWord("け", new ScreenRect(285, 291, 31, 31), 0.99f),
        ], TextOrientation.Vertical);

        var singleCharHorizontalRuby = new OcrLine(
        [
            new OcrWord("か", new ScreenRect(315, 279, 10, 16), 0.60f),
            new OcrWord(".", new ScreenRect(325, 279, 9, 16), 0.60f),
        ], TextOrientation.Horizontal);

        var multiCharVerticalRuby = new OcrLine(
        [
            new OcrWord("あ", new ScreenRect(117, 118, 13, 15), 0.70f),
            new OcrWord("き", new ScreenRect(117, 133, 13, 16), 0.70f),
        ], TextOrientation.Vertical);

        var shortAllKanaBodyColumn = new OcrLine(
        [
            new OcrWord("う", new ScreenRect(340, 118, 30, 30), 0.99f),
            new OcrWord("ん", new ScreenRect(340, 148, 30, 30), 0.99f),
        ], TextOrientation.Vertical);

        var header = new OcrLine(
        [
            new OcrWord("薬", new ScreenRect(152, 12, 24, 25), 0.99f),
            new OcrWord("5", new ScreenRect(346, 12, 24, 25), 0.99f),
        ], TextOrientation.Horizontal);

        var pageNumber = new OcrLine(
        [
            new OcrWord("4", new ScreenRect(240, 1190, 16, 22), 0.99f),
            new OcrWord("1", new ScreenRect(256, 1190, 16, 22), 0.99f),
            new OcrWord("4", new ScreenRect(272, 1190, 16, 22), 0.99f),
        ], TextOrientation.Horizontal);

        var filtered = NdlocrLiteRubyTextFilter.RemoveRubyLines(
        [
            leftBodyColumn,
            rightBodyColumn,
            singleCharHorizontalRuby,
            multiCharVerticalRuby,
            shortAllKanaBodyColumn,
            header,
            pageNumber,
        ]);

        Assert.Equal(5, filtered.Count);
        Assert.Contains(leftBodyColumn, filtered);
        Assert.Contains(rightBodyColumn, filtered);
        Assert.Contains(shortAllKanaBodyColumn, filtered);
        Assert.Contains(header, filtered);
        Assert.Contains(pageNumber, filtered);
        Assert.DoesNotContain(singleCharHorizontalRuby, filtered);
        Assert.DoesNotContain(multiCharVerticalRuby, filtered);
    }

    private static (CapturedFrame Frame, ScreenRect LineBounds, List<(int Top, int Bottom)> Truth) RenderVerticalLine(
        string text,
        string fontName,
        float fontSize,
        float basePitch,
        Color bg,
        Color fg,
        bool compressYakumono)
    {
        var runes = text.EnumerateRunes().ToArray();
        const int width = 120;
        var height = Math.Max(200, (int)MathF.Ceiling(80 + runes.Length * (basePitch + 4)));
        using var bitmap = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        var truth = new List<(int Top, int Bottom)>(runes.Length);

        using (var graphics = Graphics.FromImage(bitmap))
        {
            graphics.Clear(bg);
            graphics.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            using var font = new Font(fontName, fontSize, FontStyle.Regular, GraphicsUnit.Pixel);
            using var fgBrush = new SolidBrush(fg);
            using var sf = new StringFormat(StringFormatFlags.DirectionVertical);

            var y = 40f;
            foreach (var rune in runes)
            {
                var ch = rune.ToString();
                var cellH = compressYakumono && rune.Value is '。' or '、' or '「' or '」'
                    ? basePitch * 0.55f
                    : basePitch;
                if (Rune.IsWhiteSpace(rune))
                {
                    truth.Add(((int)MathF.Round(y), (int)MathF.Round(y + cellH)));
                }
                else
                {
                    var (inkTop, inkBot) = MeasureSingleVerticalGlyphInk(ch, font, sf, 48, (int)MathF.Ceiling(basePitch * 2));
                    graphics.DrawString(ch, font, fgBrush, new PointF(40f, y), sf);
                    truth.Add(((int)MathF.Round(y + inkTop), (int)MathF.Round(y + inkBot)));
                }
                y += cellH;
            }
        }

        var firstInk = truth.Where(t => t.Bottom > t.Top).Min(t => t.Top);
        var lastInk = truth.Where(t => t.Bottom > t.Top).Max(t => t.Bottom);
        var pixels = OcrBitmap.CopyPixels(bitmap);
        var frame = new CapturedFrame(width, height, pixels, 1L);
        var lineBounds = new ScreenRect(36, Math.Max(0, firstInk - 2), 48, Math.Min(height, lastInk + 2) - Math.Max(0, firstInk - 2));
        return (frame, lineBounds, truth);
    }

    private static (int Top, int Bottom) MeasureSingleVerticalGlyphInk(string ch, Font font, StringFormat sf, int w, int h)
    {
        using var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.Clear(Color.Black);
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            g.DrawString(ch, font, Brushes.White, new PointF(4f, 0f), sf);
        }

        var pixels = OcrBitmap.CopyPixels(bmp);
        var top = h;
        var bottom = 0;
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                if (pixels[(y * w + x) * 4] > 32)
                {
                    if (y < top) top = y;
                    if (y + 1 > bottom) bottom = y + 1;
                }
            }
        }
        return bottom > top ? (top, bottom) : (0, 1);
    }

    private static (int Left, int Right) FindHorizontalInkBounds(byte[] pixels, int width, int height)
    {
        var left = width;
        var right = 0;
        for (var x = 0; x < width; x++)
        {
            for (var y = 0; y < height; y++)
            {
                var off = (y * width + x) * 4;
                if (pixels[off] < 220 || pixels[off + 1] < 220 || pixels[off + 2] < 220)
                {
                    if (x < left) left = x;
                    if (x + 1 > right) right = x + 1;
                    break;
                }
            }
        }
        return (left, right);
    }

    private static void AssertMonotonicInBounds(ScreenRect[] rects, ScreenRect bounds, TextOrientation orientation)
    {
        for (var i = 0; i < rects.Length; i++)
        {
            var r = rects[i];
            Assert.True(r.Width > 0 && r.Height > 0);
            Assert.InRange(r.X, bounds.X, bounds.Right - 1);
            Assert.InRange(r.Y, bounds.Y, bounds.Bottom - 1);
            Assert.InRange(r.Right, r.X + 1, bounds.Right);
            Assert.InRange(r.Bottom, r.Y + 1, bounds.Bottom);
            if (i > 0)
            {
                if (orientation == TextOrientation.Vertical)
                    Assert.True(r.Y >= rects[i - 1].Y);
                else
                    Assert.True(r.X >= rects[i - 1].X);
            }
        }
    }

    private static string ResolveJapaneseFontName()
    {
        string[] candidates = ["Yu Gothic", "Yu Gothic UI", "Meiryo", "MS Gothic"];
        using var fonts = new InstalledFontCollection();
        var installed = fonts.Families.Select(f => f.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return candidates.FirstOrDefault(installed.Contains) ?? FontFamily.GenericSansSerif.Name;
    }
}

file static class CharRuneExtensions
{
    public static Rune ToRune(this char value) => new(value);
}
