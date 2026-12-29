using KotobaSenpai.Core.Japanese;

namespace KotobaSenpai.Core.PhraseAnalysis;

/// <summary>
/// Validates the provider-returned per-word meanings against the request's local merged spans and converts them to
/// <see cref="WordMeaningView"/>. A word is matched back to a local span by exact surface (the headword the model copied
/// from the request's local-chunk table), so a mis-numbered or extra word only drops itself rather than cascading.
/// Invalid/unmatched words are dropped individually; at most <see cref="ParsedWordMeaning.MaxWordsPerSegment"/> are kept.
/// </summary>
public static class WordMeaningValidator
{
    public sealed record ValidationResult(
        IReadOnlyList<WordMeaningView> ValidWords,
        int DroppedCount,
        IReadOnlyList<string> Warnings);

    public static ValidationResult ValidateAndBuild(
        IReadOnlyList<ParsedWordMeaning> parsedWords,
        IReadOnlyList<LocalSpanSummary> localSpans,
        bool skipLocallyExplainedWords = false)
    {
        ArgumentNullException.ThrowIfNull(parsedWords);
        ArgumentNullException.ThrowIfNull(localSpans);

        // A skipped basic particle/auxiliary is served by the local glossary, so the request never asked for it. Only the
        // requested (non-skipped) spans may consume a returned annotation; otherwise a skipped で in 学校で元気でいる would
        // swallow the meaning the model returned for the following copula で.
        var requestedByIndex = new Dictionary<int, LocalSpanSummary>();
        var skippedByIndex = skipLocallyExplainedWords ? new Dictionary<int, LocalSpanSummary>() : null;
        var bySurface = new Dictionary<string, Queue<(int EffectiveIndex, LocalSpanSummary Span)>>(StringComparer.Ordinal);
        // Models occasionally echo entries for locally explained words anyway; absorb one per skipped occurrence, silently.
        var silentEchoRemaining = skipLocallyExplainedWords
            ? new Dictionary<string, int>(StringComparer.Ordinal)
            : null;
        var consumedIndices = new HashSet<int>();

        for (var i = 0; i < localSpans.Count; i++)
        {
            var localSpan = localSpans[i];
            var effectiveIndex = localSpan.SpanIndex ?? i;
            if (skipLocallyExplainedWords && localSpan.SkipLlmWordMeaning)
            {
                skippedByIndex![effectiveIndex] = localSpan;
                silentEchoRemaining![localSpan.Surface] = silentEchoRemaining.GetValueOrDefault(localSpan.Surface) + 1;
                continue;
            }

            requestedByIndex[effectiveIndex] = localSpan;
            if (!bySurface.TryGetValue(localSpan.Surface, out var queue))
            {
                queue = new Queue<(int EffectiveIndex, LocalSpanSummary Span)>();
                bySurface[localSpan.Surface] = queue;
            }
            queue.Enqueue((effectiveIndex, localSpan));
        }

        var valid = new List<WordMeaningView>();
        var warnings = new List<string>();
        var dropped = 0;

        foreach (var parsed in parsedWords)
        {
            if (valid.Count >= ParsedWordMeaning.MaxWordsPerSegment)
            {
                warnings.Add($"Dropping words beyond the {ParsedWordMeaning.MaxWordsPerSegment}-word limit.");
                dropped++;
                continue;
            }

            LocalSpanSummary? span = null;
            if (parsed.SpanIndex is int targetIndex && !consumedIndices.Contains(targetIndex))
            {
                if (requestedByIndex.TryGetValue(targetIndex, out var indexedSpan)
                    && string.Equals(indexedSpan.Surface, parsed.Headword, StringComparison.Ordinal))
                {
                    span = indexedSpan;
                    consumedIndices.Add(targetIndex);
                }
                else if (skippedByIndex is not null
                    && skippedByIndex.TryGetValue(targetIndex, out var skippedSpan)
                    && string.Equals(skippedSpan.Surface, parsed.Headword, StringComparison.Ordinal))
                {
                    consumedIndices.Add(targetIndex);
                    if (silentEchoRemaining!.TryGetValue(skippedSpan.Surface, out var skippedBudget) && skippedBudget > 0)
                        silentEchoRemaining[skippedSpan.Surface] = skippedBudget - 1;
                    continue;
                }
            }

            // Fallback to exact-surface FIFO order when spanIndex is omitted or does not match an unconsumed span.
            if (span is null && bySurface.TryGetValue(parsed.Headword, out var occurrences))
            {
                while (occurrences.TryDequeue(out var candidate))
                {
                    if (consumedIndices.Add(candidate.EffectiveIndex))
                    {
                        span = candidate.Span;
                        break;
                    }
                }
            }

            if (span is null
                && silentEchoRemaining is not null
                && silentEchoRemaining.TryGetValue(parsed.Headword, out var remaining) && remaining > 0)
            {
                silentEchoRemaining[parsed.Headword] = remaining - 1;
                continue;
            }
            var effectivePos = span is not null && string.IsNullOrWhiteSpace(parsed.Pos)
                ? span.LocalPos
                : parsed.Pos;
            var reason = FirstInvalidReason(parsed, span, effectivePos);
            if (reason is not null)
            {
                warnings.Add($"Dropping word '{parsed.Headword}': {reason}");
                dropped++;
                continue;
            }

            var local = span!;
            var overrideReading = GetReadingOverride(parsed, local, warnings);
            var pitchUnknown = local.HasOverriddenReading || overrideReading is not null;
            valid.Add(new WordMeaningView(local.Surface, overrideReading ?? local.Reading,
                effectivePos.Trim(), parsed.Meaning, parsed.Grammar, pitchUnknown ? [] : local.PitchAccents)
            {
                SpanIndex = local.SpanIndex,
                HasOverriddenReading = pitchUnknown,
            });
        }

        return new ValidationResult(valid, dropped, warnings);
    }

    private static string? GetReadingOverride(ParsedWordMeaning parsed, LocalSpanSummary span, List<string> warnings)
    {
        if (string.IsNullOrEmpty(parsed.Reading))
            return null;
        var reading = Kana.ToHiragana(parsed.Reading);
        if (reading.Length > ParsedWordMeaning.MaxReadingLength || !JapaneseText.IsHiraganaReading(reading))
        {
            warnings.Add($"Ignoring invalid reading for word '{span.Surface}': expected 1–64 kana characters.");
            return null;
        }
        if (!JapaneseText.ContainsKanji(span.Surface) || reading == Kana.ToHiragana(span.Reading))
            return null;
        return reading;
    }

    private static string? FirstInvalidReason(ParsedWordMeaning word, LocalSpanSummary? span, string? effectivePos)
    {
        if (string.IsNullOrWhiteSpace(word.Headword))
            return "missing headword";
        if (word.Headword.Length > ParsedWordMeaning.MaxHeadwordLength)
            return "headword too long";
        if (span is null)
            return "no remaining local span for this headword";
        if (word.Pos.Length > ParsedWordMeaning.MaxPosLength)
            return "pos too long";
        if (string.IsNullOrWhiteSpace(effectivePos))
            return "missing pos";
        if (effectivePos.Length > ParsedWordMeaning.MaxPosLength)
            return "pos too long";
        if (string.IsNullOrWhiteSpace(word.Meaning))
            return "missing meaning";
        if (string.IsNullOrWhiteSpace(word.Grammar))
            return "missing grammar explanation";
        if (word.Meaning.Length > ParsedWordMeaning.MaxMeaningLength)
            return "meaning too long";
        if (word.Grammar.Length > ParsedWordMeaning.MaxGrammarLength)
            return "grammar explanation too long";
        return null;
    }
}
