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
                token.Segments));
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
        if (!JapaneseText.ContainsKanji(span.Surface)
            || !string.Equals(span.Surface, span.LookupKey, StringComparison.Ordinal))
            return Array.Empty<string>();

        var readings = span.Entries
            .SelectMany(entry => entry.Readings)
            .Where(reading => !string.IsNullOrWhiteSpace(reading))
            .Select(Kana.ToHiragana)
            .Where(JapaneseText.IsHiraganaReading)
            .Distinct(StringComparer.Ordinal)
            .Take(6)
            .ToArray();
        return readings.Length >= 2 ? readings : Array.Empty<string>();
    }
}
