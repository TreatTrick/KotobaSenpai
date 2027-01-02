using System.Text;
using KotobaSenpai.Core.Geometry;
using KotobaSenpai.Core.Japanese;
using KotobaSenpai.Core.Ocr;

namespace KotobaSenpai.Platform.Windows.Ocr.NdlocrLite;

/// <summary>
/// Filters small kana-only lines hugging the right edge of kanji inside vertical body columns when DEIMv2
/// misclassifies furigana as <c>line_main</c> instead of <c>block_rubi</c>.
/// </summary>
internal static class NdlocrLiteRubyTextFilter
{
    private const int MinimumKanaCount = 1;
    private const int MaximumRubyKanaCount = 8;
    private const int MaximumHorizontalRubyKanaCount = 2;
    private const double MinRightHugOffsetRatio = 0.55;
    private const double MaxRightGapRatio = 0.45;
    private const double MaxHorizontalRubyWidthRatio = 0.75;
    private const double MaxHorizontalRubyHeightRatio = 0.72;
    private const double MaxVerticalRubyWidthRatio = 0.72;
    private const double MaxVerticalRubyCharHeightRatio = 0.85;
    private const double MinKanjiVerticalOverlapRatio = 0.25;

    private readonly record struct BodyLineInfo(int LineIndex, ScreenRect Bounds, IReadOnlyList<ScreenRect> KanjiBounds);

    internal static IReadOnlyList<OcrLine> RemoveRubyLines(IReadOnlyList<OcrLine> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        if (lines.Count <= 1)
            return lines;

        var bodyLines = new List<BodyLineInfo>();
        var lineBounds = new ScreenRect?[lines.Count];

        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            var bounds = ComputeLineBounds(line);
            lineBounds[i] = bounds;
            if (bounds is null || line.Orientation != TextOrientation.Vertical)
                continue;

            var kanjiBounds = new List<ScreenRect>();
            foreach (var word in line.Words)
            {
                if (ContainsKanji(word.Text))
                    kanjiBounds.Add(word.FrameBounds);
            }

            if (kanjiBounds.Count > 0)
                bodyLines.Add(new BodyLineInfo(i, bounds.Value, kanjiBounds));
        }

        if (bodyLines.Count == 0)
            return lines;

        var filtered = new List<OcrLine>(lines.Count);
        var removedAny = false;
        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            if (lineBounds[i] is { } candidateRect
                && IsRubyCandidate(line, candidateRect, i, bodyLines))
            {
                removedAny = true;
                continue;
            }

            filtered.Add(line);
        }

        return removedAny ? filtered : lines;
    }

    private static bool IsRubyCandidate(
        OcrLine candidate,
        ScreenRect candidateRect,
        int candidateIndex,
        List<BodyLineInfo> bodyLines)
    {
        var kanaCount = CountPureRubyKana(candidate.Text);
        if (kanaCount < MinimumKanaCount || kanaCount > MaximumRubyKanaCount)
            return false;

        foreach (var body in bodyLines)
        {
            if (body.LineIndex == candidateIndex)
                continue;

            var bodyWidth = body.Bounds.Width;
            if (bodyWidth <= 0)
                continue;

            // Ruby must sit along the right edge of its host vertical body column.
            if (candidateRect.X < body.Bounds.X + bodyWidth * MinRightHugOffsetRatio)
                continue;
            if (candidateRect.X - body.Bounds.Right > bodyWidth * MaxRightGapRatio)
                continue;

            if (candidate.Orientation == TextOrientation.Horizontal)
            {
                if (kanaCount > MaximumHorizontalRubyKanaCount
                    || candidateRect.Width > bodyWidth * MaxHorizontalRubyWidthRatio
                    || candidateRect.Height > bodyWidth * MaxHorizontalRubyHeightRatio)
                {
                    continue;
                }
            }
            else
            {
                if (candidateRect.Width > bodyWidth * MaxVerticalRubyWidthRatio
                    || candidateRect.Height / (double)kanaCount > bodyWidth * MaxVerticalRubyCharHeightRatio)
                {
                    continue;
                }
            }

            if (OverlapsAnyKanjiVertically(candidateRect, body.KanjiBounds))
                return true;
        }

        return false;
    }

    private static int CountPureRubyKana(string text)
    {
        var kanaCount = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            if (Rune.IsPunctuation(rune))
                continue;
            if (!IsKana(rune))
                return 0;
            kanaCount++;
        }
        return kanaCount;
    }

    private static bool OverlapsAnyKanjiVertically(ScreenRect candidateRect, IReadOnlyList<ScreenRect> kanjiBounds)
    {
        foreach (var kanji in kanjiBounds)
        {
            var overlap = Math.Min(candidateRect.Bottom, kanji.Bottom) - Math.Max(candidateRect.Y, kanji.Y);
            var minHeight = Math.Min(candidateRect.Height, kanji.Height);
            if (minHeight > 0 && overlap >= minHeight * MinKanjiVerticalOverlapRatio)
                return true;
        }
        return false;
    }

    private static ScreenRect? ComputeLineBounds(OcrLine line)
    {
        if (line.Words.Count == 0)
            return null;

        var x1 = int.MaxValue;
        var y1 = int.MaxValue;
        var x2 = int.MinValue;
        var y2 = int.MinValue;
        foreach (var word in line.Words)
        {
            var b = word.FrameBounds;
            x1 = Math.Min(x1, b.X);
            y1 = Math.Min(y1, b.Y);
            x2 = Math.Max(x2, b.Right);
            y2 = Math.Max(y2, b.Bottom);
        }
        return x2 > x1 && y2 > y1 ? new ScreenRect(x1, y1, x2 - x1, y2 - y1) : null;
    }

    private static bool ContainsKanji(string text)
    {
        foreach (var rune in text.EnumerateRunes())
        {
            if (JapaneseText.IsKanji(rune))
                return true;
        }
        return false;
    }

    private static bool IsKana(Rune rune)
        => rune.Value is (>= 0x3041 and <= 0x3096)
            or (>= 0x309D and <= 0x309F)
            or (>= 0x30A1 and <= 0x30FA)
            or (>= 0x30FD and <= 0x30FF)
            or (>= 0x31F0 and <= 0x31FF)
            or (>= 0xFF66 and <= 0xFF9D)
            or 0x30FC;
}
