using KotobaSenpai.Core.Geometry;
using KotobaSenpai.Core.Ocr;
using KotobaSenpai.Core.Tokenization;

namespace KotobaSenpai.Core.PhraseAnalysis;

/// <summary>Pure helpers for normalizing OCR lines, dialogue boundaries, ruby noise, and small text variants.</summary>
internal static class OcrTextNormalizer
{
    internal const int MinimumFuzzyMatchLength = 8;
    internal const int MaximumFuzzyCharacterEdits = 2;
    internal const int MaximumRubyAwareFuzzyCharacterEdits = 3;
    internal const int MinimumPunctuationInsensitiveMatchLength = 40;
    internal const double MaximumRubyHeightRatio = 0.72;

    internal static readonly char[] OpeningDialogueQuotes = ['「', '『'];
    internal static readonly char[] ClosingDialogueQuotes = ['」', '』'];

    // Meiki can insert a comma in the left margin of a new line. Keep it out of the
    // preceding completed block before matching boundaries or building cache keys.
    public static IReadOnlyList<OcrLine> RemoveStrayLineSeparators(IReadOnlyList<OcrLine> lines)
    {
        OcrLine[]? cleaned = null;
        for (var i = 1; i < lines.Count; i++)
        {
            var words = lines[i].Words;
            if (words.Count < 2 || words[0].Text is not ("、" or "，" or ",")
                || !SentenceSegmenter.IsSentenceFinal(lines[i - 1].Text))
                continue;

            cleaned ??= lines.ToArray();
            cleaned[i] = new OcrLine(words.Skip(1).ToArray(), lines[i].Orientation);
        }
        return cleaned ?? lines;
    }

    public static bool HasCompletedBoundary(string text)
        => text.Length > 0 && (GetContentEnd(text) < text.Length || SentenceSegmenter.IsSentenceFinal(text));

    public static string NormalizeSegmentText(string text)
        => text[..GetContentEnd(text)].TrimStart(OpeningDialogueQuotes);

    public static int GetContentEnd(string text)
    {
        var end = text.Length;
        // Only punctuation outside a closing dialogue quote is ignored; sentence punctuation remains significant.
        while (end > 0 && "、。，,.".Contains(text[end - 1])) end--;
        if (end == 0 || !ClosingDialogueQuotes.Contains(text[end - 1])) return text.Length;
        while (end > 0 && ClosingDialogueQuotes.Contains(text[end - 1])) end--;
        return end;
    }

    public static IReadOnlyList<SentenceTokenReference> GetContentTokens(IReadOnlyList<SentenceTokenReference> tokens)
    {
        var start = 0;
        var end = tokens.Count;
        while (start < end && tokens[start].Token.Surface.All(OpeningDialogueQuotes.Contains)) start++;
        var text = string.Concat(tokens.Select(token => token.Token.Surface));
        var contentEnd = GetContentEnd(text);
        var remainingLength = text.Length;
        while (end > start && remainingLength - tokens[end - 1].Token.Surface.Length >= contentEnd)
        {
            remainingLength -= tokens[end - 1].Token.Surface.Length;
            end--;
        }
        return tokens.Skip(start).Take(end - start).ToArray();
    }

    public static bool IsSmallOcrVariant(ReadOnlySpan<char> left, ReadOnlySpan<char> right)
    {
        if (left.Length > right.Length) return IsSmallOcrVariant(right, left);
        if (left.Length < 2 || right.Length - left.Length > 2 || left.SequenceEqual(right)) return false;

        // A single extra character may occur anywhere, including inside a word.
        if (right.Length == left.Length + 1)
        {
            var prefix = left.CommonPrefixLength(right);
            if (left[prefix..].SequenceEqual(right[(prefix + 1)..]) && HasSharedContent(left)) return true;
        }

        // Each end can independently gain, lose, or replace one character.
        for (var leftStart = 0; leftStart <= 1; leftStart++)
        for (var rightStart = 0; rightStart <= 1; rightStart++)
        {
            var a = left[leftStart..];
            var b = right[rightStart..];
            if (Math.Abs(a.Length - b.Length) > 1) continue;
            var shared = a.CommonPrefixLength(b);
            if (shared >= Math.Max(a.Length, b.Length) - 1 && HasSharedContent(a[..shared])) return true;
        }
        return false;

        static bool HasSharedContent(ReadOnlySpan<char> text)
        {
            var count = 0;
            foreach (var character in text)
                if (char.IsLetter(character) && ++count == 2) return true;
            return false;
        }
    }

    public static HashSet<int> GetSmallRubyLineIds(IReadOnlyList<SentenceTokenReference> references)
        => GetSmallRubyLineIds(references, lineOrientations: null);

    public static HashSet<int> GetSmallRubyLineIds(
        IReadOnlyList<SentenceTokenReference> references,
        IReadOnlyDictionary<int, TextOrientation>? lineOrientations)
    {
        var horizontalSizes = new List<int>();
        var verticalSizes = new List<int>();
        foreach (var reference in references)
        {
            var orientation = ResolveOrientation(reference, lineOrientations);
            foreach (var box in reference.Boxes)
            {
                var size = TextFlowGeometry.GetLineThickness(box, orientation);
                if (size <= 0) continue;
                if (orientation == TextOrientation.Vertical)
                    verticalSizes.Add(size);
                else
                    horizontalSizes.Add(size);
            }
        }
        if (horizontalSizes.Count == 0 && verticalSizes.Count == 0)
            return [];

        horizontalSizes.Sort();
        verticalSizes.Sort();
        var horizontalMedian = horizontalSizes.Count > 0 ? horizontalSizes[horizontalSizes.Count / 2] : 0;
        var verticalMedian = verticalSizes.Count > 0 ? verticalSizes[verticalSizes.Count / 2] : 0;

        return references.GroupBy(reference => reference.LineId)
            .Where(line =>
            {
                var orientation = ResolveOrientation(line.First(), lineOrientations);
                var median = orientation == TextOrientation.Vertical ? verticalMedian : horizontalMedian;
                if (median <= 0) return false;
                return line.Where(reference => reference.Token.Surface.All(IsKana))
                    .Where(reference => reference.Boxes.Count > 0
                        && reference.Boxes.All(box =>
                        {
                            var size = TextFlowGeometry.GetLineThickness(box, orientation);
                            return size > 0 && size <= median * MaximumRubyHeightRatio;
                        }))
                    .Sum(reference => reference.Token.Surface.Length) >= 2;
            })
            .Select(line => line.Key)
            .ToHashSet();

        static TextOrientation ResolveOrientation(SentenceTokenReference reference, IReadOnlyDictionary<int, TextOrientation>? map)
            => map is not null && map.TryGetValue(reference.LineId, out var orientation)
                ? orientation
                : reference.Orientation;
    }

    public static string GetFuzzyMatchText(string text, bool ignorePunctuation)
        => ignorePunctuation
            ? new string(text.Where(character => !char.IsPunctuation(character) && !char.IsWhiteSpace(character)).ToArray())
            : text;

    public static bool IsLeadingOcrNoise(IReadOnlyList<SentenceTokenReference> tokens, int start, int end)
    {
        var prefix = string.Concat(tokens.Skip(start).Take(end - start).Select(reference => reference.Token.Surface));
        return GetFuzzyMatchText(prefix, ignorePunctuation: true).Length <= MaximumFuzzyCharacterEdits
            && !SentenceSegmenter.IsSentenceFinal(prefix);
    }

    public static bool HaveSameSentenceFinalPunctuation(string left, string right)
        => GetSentenceFinalPunctuation(left) == GetSentenceFinalPunctuation(right);

    private static char? GetSentenceFinalPunctuation(string text)
    {
        var end = text.TrimEnd().Length;
        while (end > 0 && ClosingDialogueQuotes.Contains(text[end - 1]))
            end--;
        return end > 0 && "。！？…‥．?!".Contains(text[end - 1]) ? text[end - 1] : null;
    }

    private static bool IsKana(char character)
        => character is >= '\u3041' and <= '\u3096'
            or >= '\u309D' and <= '\u309F'
            or >= '\u30A1' and <= '\u30FA'
            or >= '\u30FD' and <= '\u30FF'
            or >= '\u31F0' and <= '\u31FF'
            or >= '\uFF66' and <= '\uFF9D';
}
