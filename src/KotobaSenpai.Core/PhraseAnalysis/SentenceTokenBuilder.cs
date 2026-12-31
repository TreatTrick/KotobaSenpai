using KotobaSenpai.Core.Dictionary;
using KotobaSenpai.Core.Japanese;
using KotobaSenpai.Core.Ocr;
using KotobaSenpai.Core.TextAnalysis;
using KotobaSenpai.Core.Tokenization;

namespace KotobaSenpai.Core.PhraseAnalysis;

/// <summary>
/// Builds sentence-level <see cref="SentenceTokenReference"/>s (each carrying all its line boxes) and local span summaries
/// from a single-pass <see cref="LocalSegmentAnalyzer"/> result. Tokens that cannot be mapped to a character box are skipped.
/// </summary>
public sealed class SentenceTokenBuilder
{
    private readonly LocalSegmentAnalyzer _analyzer;

    public SentenceTokenBuilder(ITokenizer tokenizer, ITokenSpanResolver? spanResolver = null)
        : this(new LocalSegmentAnalyzer(tokenizer, spanResolver))
    {
    }

    public SentenceTokenBuilder(LocalSegmentAnalyzer analyzer)
    {
        _analyzer = analyzer ?? throw new ArgumentNullException(nameof(analyzer));
    }

    public sealed record SegmentTokens(
        IReadOnlyList<SentenceTokenReference> References,
        IReadOnlyList<LocalSpanSummary> LocalSpans);

    public SegmentTokens Build(IReadOnlyList<OcrLine> lines, SentenceSegment segment)
        => Build(AnalyzeSegment(lines, segment));

    internal AnalyzedSegment AnalyzeSegment(IReadOnlyList<OcrLine> lines, SentenceSegment segment)
        => _analyzer.Analyze(lines, segment);

    internal IReadOnlyList<SentenceTokenReference> BuildReferencesOnly(IReadOnlyList<OcrLine> lines, SentenceSegment segment)
        => BuildReferences(_analyzer.TokenizeOnly(lines, segment));

    internal static SegmentTokens Build(AnalyzedSegment analyzed)
    {
        ArgumentNullException.ThrowIfNull(analyzed);

        var references = BuildReferences(analyzed.Tokens);
        var referenceIdByIndex = new Dictionary<int, SentenceTokenId>(references.Count);
        for (var i = 0; i < references.Count; i++)
            referenceIdByIndex[analyzed.Tokens[i].TokenIndex] = references[i].Id;

        var localSpans = new List<LocalSpanSummary>(analyzed.Spans.Count);
        foreach (var analyzedSpan in analyzed.Spans)
        {
            var span = analyzedSpan.Span;
            var spanIds = analyzedSpan.TokenIndices
                .Select(tokenIndex => referenceIdByIndex[tokenIndex])
                .ToArray();
            localSpans.Add(new LocalSpanSummary(span.Surface, span.Reading, span.LookupKey, spanIds, span.PitchAccents)
            {
                SpanIndex = analyzedSpan.SpanIndex,
                HasOverriddenReading = span.HasOverriddenReading,
                LocalPos = ExtractLocalPos(span),
                CandidateReadings = ExtractCandidateReadings(span),
                SkipLlmWordMeaning = IsBasicFunctionalWord(span),
            });
        }

        return new SegmentTokens(references, localSpans);
    }

    private static List<SentenceTokenReference> BuildReferences(IReadOnlyList<AnalyzedToken> analyzedTokens)
    {
        var references = new List<SentenceTokenReference>(analyzedTokens.Count);
        foreach (var token in analyzedTokens)
        {
            references.Add(new SentenceTokenReference(
                token.TokenIndex,
                token.LineIndex,
                token.BlockTokenIndex,
                token.Token.StartOffset,
                token.Token,
                token.Boxes,
                token.Segments,
                token.Orientation));
        }

        return references;
    }

    /// <summary>
    /// A span can be explained locally only when <see cref="BasicParticleCatalog"/> accepts it: exactly one UniDic token
    /// matching a basic particle/auxiliary by surface and part of speech; merged compounds always stay with the LLM.
    /// </summary>
    private static bool IsBasicFunctionalWord(LookupSpan span)
        => span.Tokens.Count == 1
            && BasicParticleCatalog.IsBasicFunctionalWord(
                span.Surface, span.Tokens[0].PartsOfSpeech.Pos1, span.Tokens.Count);

    /// <summary>
    /// Extracts the head token's UniDic <c>Pos1</c> so the validator can restore it when the provider omits a redundant POS.
    /// </summary>
    private static string ExtractLocalPos(LookupSpan span)
    {
        var pos1 = span.Tokens[0].PartsOfSpeech.Pos1;
        if (string.IsNullOrWhiteSpace(pos1)
            || string.Equals(pos1, "*", StringComparison.Ordinal)
            || string.Equals(pos1, "補助記号", StringComparison.Ordinal))
            return string.Empty;
        return pos1.Trim();
    }

    private static IReadOnlyList<string> ExtractCandidateReadings(LookupSpan span)
    {
        if (!JapaneseText.ContainsKanji(span.Surface))
            return Array.Empty<string>();

        var dictReadings = span.Entries
            .SelectMany(entry => entry.Readings)
            .Where(reading => !string.IsNullOrWhiteSpace(reading))
            .Select(Kana.ToHiragana)
            .Where(JapaneseText.IsHiraganaReading)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        if (dictReadings.Length < 2)
            return Array.Empty<string>();

        if (string.Equals(span.Surface, span.LookupKey, StringComparison.Ordinal))
            return dictReadings.Take(6).ToArray();

        // Reject stem-mutating irregulars (such as 来る) where suffix replacement cannot reliably derive candidates.
        if (span.Tokens.Any(token => string.Equals(token.ConjugationType, "カ行変格", StringComparison.Ordinal)))
            return Array.Empty<string>();

        var lastKanjiEnd = FindLastKanjiEndOffset(span.LookupKey);
        if (lastKanjiEnd <= 0
            || span.Surface.Length < lastKanjiEnd
            || !span.Surface.AsSpan(0, lastKanjiEnd).SequenceEqual(span.LookupKey.AsSpan(0, lastKanjiEnd)))
            return Array.Empty<string>();

        var lemmaSuffix = Kana.ToHiragana(span.LookupKey[lastKanjiEnd..]);
        var surfaceSuffix = Kana.ToHiragana(span.Surface[lastKanjiEnd..]);
        if ((lemmaSuffix.Length > 0 && !JapaneseText.IsHiraganaReading(lemmaSuffix))
            || (surfaceSuffix.Length > 0 && !JapaneseText.IsHiraganaReading(surfaceSuffix)))
            return Array.Empty<string>();

        var derived = new List<string>(dictReadings.Length);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var dictReading in dictReadings)
        {
            string candidate;
            if (lemmaSuffix.Length == 0)
            {
                candidate = dictReading + surfaceSuffix;
            }
            else if (dictReading.Length > lemmaSuffix.Length
                && dictReading.EndsWith(lemmaSuffix, StringComparison.Ordinal))
            {
                candidate = dictReading[..^lemmaSuffix.Length] + surfaceSuffix;
            }
            else
            {
                continue;
            }

            if (JapaneseText.IsHiraganaReading(candidate) && seen.Add(candidate))
                derived.Add(candidate);
        }

        var localReading = Kana.ToHiragana(span.Reading);
        if (derived.Count < 2 || !seen.Contains(localReading))
            return Array.Empty<string>();

        return derived.Take(6).ToArray();
    }

    private static int FindLastKanjiEndOffset(string text)
    {
        var lastEnd = -1;
        var offset = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            offset += rune.Utf16SequenceLength;
            if (JapaneseText.IsKanji(rune))
                lastEnd = offset;
        }
        return lastEnd;
    }
}
