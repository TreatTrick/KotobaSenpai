using KotobaSenpai.Core.Dictionary;
using KotobaSenpai.Core.Japanese;
using KotobaSenpai.Core.Tokenization;
using KotobaSenpai.Core.Ocr;

namespace KotobaSenpai.Core.PhraseAnalysis;

/// <summary>
/// Tokenizes a sentence segment's merged lines as one block so a word split across lines becomes a single token, producing
/// sentence-level <see cref="SentenceTokenReference"/>s (each carrying all its line boxes) and local span summaries. Tokens
/// that cannot be mapped to a character box are skipped (no word/underline is produced, and they don't enter the request).
/// </summary>
public sealed class SentenceTokenBuilder
{
    private readonly ITokenizer _tokenizer;
    private readonly ITokenSpanResolver? _spanResolver;

    public SentenceTokenBuilder(ITokenizer tokenizer, ITokenSpanResolver? spanResolver = null)
    {
        _tokenizer = tokenizer ?? throw new ArgumentNullException(nameof(tokenizer));
        _spanResolver = spanResolver;
    }

    public sealed record SegmentTokens(
        IReadOnlyList<SentenceTokenReference> References,
        IReadOnlyList<LocalSpanSummary> LocalSpans);

    public SegmentTokens Build(IReadOnlyList<OcrLine> lines, SentenceSegment segment)
    {
        ArgumentNullException.ThrowIfNull(lines);
        ArgumentNullException.ThrowIfNull(segment);

        var block = segment.LineIndices.Select(lineIndex => lines[lineIndex]).ToArray();
        var splitTokens = LineBlockTokenizer.Tokenize(_tokenizer, block);

        var references = new List<SentenceTokenReference>();
        // Keyed by value so a resolver returning equivalent (not identical) token instances still maps; identical duplicate
        // values in one segment are vanishingly rare and spans are contiguous, so the last-id fallback is acceptable.
        var idByToken = new Dictionary<Token, SentenceTokenId>();
        var sentenceIndex = 0;
        for (int i = 0; i < splitTokens.Count; i++)
        {
            var st = splitTokens[i];
            var boxes = st.Segments.SelectMany(s => s.Boxes).ToArray();
            if (boxes.Length == 0)
                continue; // no character box, skip
            var reference = new SentenceTokenReference(
                sentenceIndex,
                st.Segments[0].LineIndex,
                i,
                st.Token.StartOffset,
                st.Token,
                boxes,
                st.Segments);
            references.Add(reference);
            idByToken[st.Token] = reference.Id;
            sentenceIndex++;
        }

        var localSpans = new List<LocalSpanSummary>();
        if (_spanResolver is not null)
        {
            foreach (var span in _spanResolver.Resolve(splitTokens.Select(st => st.Token).ToArray()))
            {
                var spanIds = span.Tokens
                    .Where(token => idByToken.TryGetValue(token, out _))
                    .Select(token => idByToken[token])
                    .ToArray();
                if (spanIds.Length == 0)
                    continue;
                localSpans.Add(new LocalSpanSummary(span.Surface, span.Reading, span.LookupKey, spanIds, span.PitchAccents)
                {
                    SpanIndex = localSpans.Count,
                    HasOverriddenReading = span.HasOverriddenReading,
                    LocalPos = ExtractLocalPos(span),
                    CandidateReadings = ExtractCandidateReadings(span),
                    SkipLlmWordMeaning = IsBasicFunctionalWord(span),
                });
            }
        }

        return new SegmentTokens(references, localSpans);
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
            .Select(entry => entry.Reading)
            .Where(reading => !string.IsNullOrWhiteSpace(reading))
            .Select(Kana.ToHiragana)
            .Where(JapaneseText.IsHiraganaReading)
            .Distinct(StringComparer.Ordinal)
            .Take(6)
            .ToArray();
        return readings.Length >= 2 ? readings : Array.Empty<string>();
    }
}
