using KotobaSenpai.Core.Tokenization;
using KotobaSenpai.Core.Session;
using static KotobaSenpai.Core.PhraseAnalysis.OcrTextNormalizer;
using static KotobaSenpai.Core.PhraseAnalysis.TokenRebinder;

namespace KotobaSenpai.Core.PhraseAnalysis;

/// <summary>Validates and rebinds provider responses, maps current geometry and retains session group identities.</summary>
internal sealed class PhraseRunAssembler
{
    private readonly SessionEpoch _sessionEpoch;
    private readonly object _identityGate = new();
    private readonly Dictionary<(string SegmentText, string Language, bool Translation, string ModelGroupId), Guid> _sessionGroupIds = new();

    public PhraseRunAssembler(SessionEpoch sessionEpoch) => _sessionEpoch = sessionEpoch;

    public void ForgetSentence((string SegmentText, string Language, bool Translation) key)
    {
        lock (_identityGate)
            foreach (var groupKey in _sessionGroupIds.Keys
                .Where(groupKey => (groupKey.SegmentText, groupKey.Language, groupKey.Translation) == key).ToArray())
                _sessionGroupIds.Remove(groupKey);
    }

    public void ClearSessionIds()
    {
        lock (_identityGate)
        {
            _sessionGroupIds.Clear();
        }
    }

    public PhraseAnalysisRun BuildRun(IReadOnlyList<PhraseAnalysisRequest> requests,
        IReadOnlyList<PhraseAnalysisResult> results, long epoch)
    {
        // Evaluate each sentence independently: failed sentences are recorded as warnings and skipped, the rest proceed as usual, matching the "partially usable" positioning.
        var groups = new List<PhraseGroupView>();
        var wordMeanings = new List<WordMeaningView>();
        var sentences = new List<SentenceTranslation>();
        var warnings = new List<string>();
        var successfulSegmentIds = new HashSet<string>(StringComparer.Ordinal);
        PhraseAnalysisOutcome? firstFailure = null;

        for (int i = 0; i < results.Count; i++)
        {
            var result = results[i];
            var request = requests[i];
            if (!result.Succeeded)
            {
                var warning = result.Warning ?? DescribeFailure(result.Outcome);
                if (!warnings.Contains(warning))
                    warnings.Add(warning);
                firstFailure ??= result.Outcome;
                sentences.Add(new SentenceTranslation(
                    request.SegmentId,
                    request.SegmentText,
                    request.ExplanationLanguage,
                    request.IncludeSentenceTranslation,
                    Translation: null)
                {
                    State = SentenceTranslationState.Ready,
                });
                continue;
            }

            successfulSegmentIds.Add(request.SegmentId);
            sentences.Add(new SentenceTranslation(request.SegmentId, request.SegmentText, request.ExplanationLanguage,
                request.IncludeSentenceTranslation, request.IncludeSentenceTranslation ? SentenceTranslation.Validate(result.Translation) : null));

            var tokenById = requests[i].Tokens.ToDictionary(reference => reference.Id);
            var validation = PhraseGroupValidator.ValidateAndBuild(result.Groups, tokenById);
            warnings.AddRange(validation.Warnings);
            groups.AddRange(validation.ValidGroups.Select(group => PhraseGeometryMapper.MapGroup(group.WithSessionId(
                GetSessionGroupId(request, group.ModelGroupId, epoch))) with
            {
                SegmentId = request.SegmentId,
                CoveredSpanIndices = ResolveCoveredSpanIndices(group, request.LocalSpans),
            }));

            var wordValidation = WordMeaningValidator.ValidateAndBuild(result.Words, requests[i].LocalSpans,
                request.SkipsBasicParticles);
            warnings.AddRange(wordValidation.Warnings);
            wordMeanings.AddRange(wordValidation.ValidWords.Select(word => word with { SegmentId = request.SegmentId }));
            wordMeanings.AddRange(BuildLocallyExplainedWords(request, wordValidation.ValidWords));
        }

        // As long as any (processable) sentence succeeds, the overall outcome is Success; only when all fail is the first failure category taken.
        var outcome = groups.Count > 0 || results.Any(result => result.Succeeded)
            ? PhraseAnalysisOutcome.Success
            : firstFailure ?? PhraseAnalysisOutcome.Success;

        return new PhraseAnalysisRun(
            outcome,
            groups.ToArray(),
            warnings.Count > 0 ? string.Join("; ", warnings) : null)
        {
            Words = wordMeanings.ToArray(),
            SuccessfulSegmentIds = successfulSegmentIds,
            Sentences = sentences.ToArray(),
        };
    }

    /// <summary>
    /// Synthesizes <see cref="WordMeaningView"/> entries for basic particles/auxiliaries whose chunk was omitted from the
    /// LLM request, so their underlines, hover popups and phrase-group member listings keep working at 0 ms and zero
    /// cloud tokens. The glossary is the snapshot taken when the request was prepared, so a warmup that finishes while
    /// the response is in flight cannot change what this run synthesizes.
    /// </summary>
    private static IEnumerable<WordMeaningView> BuildLocallyExplainedWords(
        PhraseAnalysisRequest request, IReadOnlyList<WordMeaningView> validatedWords)
    {
        if (!request.SkipsBasicParticles)
            return [];

        var coveredSpanIndices = validatedWords
            .Where(word => word.SpanIndex is not null)
            .Select(word => word.SpanIndex!.Value)
            .ToHashSet();
        var locallyExplained = new List<WordMeaningView>();
        foreach (var span in request.LocalSpans)
        {
            if (!span.SkipLlmWordMeaning || span.SpanIndex is not int spanIndex
                || coveredSpanIndices.Contains(spanIndex)
                || !BasicParticleCatalog.TryResolve(request.BasicGlossary, span.Surface, out var explanation))
                continue;
            locallyExplained.Add(new WordMeaningView(span.Surface, span.Reading, explanation.Pos,
                explanation.Meaning, explanation.Grammar, span.PitchAccents)
            {
                SegmentId = request.SegmentId,
                SpanIndex = spanIndex,
            });
        }
        return locallyExplained;
    }

    internal static PhraseAnalysisResult RebindResult(PhraseAnalysisRequest request,
        IReadOnlyList<SentenceTokenReference> tokens, IReadOnlyList<LocalSpanSummary> localSpans,
        PhraseAnalysisResult result)
    {
        if (tokens.Select(token => (token.Id, token.Token))
                .SequenceEqual(request.Tokens.Select(token => (token.Id, token.Token)))
            && HaveMatchingLocalSpans(localSpans, request.LocalSpans))
            return result;

        if (!TryBuildTokenMap(tokens, request.Tokens, out var ids))
            return new PhraseAnalysisResult(result.Outcome, [], result.Warning)
            {
                Translation = result.Translation,
                Endpoint = result.Endpoint,
                ProviderStatusCode = result.ProviderStatusCode,
            };

        var validGroupIds = PhraseGroupValidator.ValidateAndBuild(result.Groups, tokens.ToDictionary(token => token.Id))
            .ValidGroups.Select(group => group.ModelGroupId).ToHashSet(StringComparer.Ordinal);
        var contentTokenIds = GetContentTokens(tokens).Select(token => token.Id).ToHashSet();
        var boundaryTokenIds = tokens.Select(token => token.Id).Where(id => !contentTokenIds.Contains(id)).ToHashSet();
        var groups = result.Groups
            .Where(group => validGroupIds.Contains(group.ModelGroupId)
                && group.PartTokenIds.All(part => part.All(id => ids.ContainsKey(id) || boundaryTokenIds.Contains(id))))
            .DistinctBy(group => group.ModelGroupId, StringComparer.Ordinal)
            .Select(group => new ParsedPhraseGroup(group.ModelGroupId, group.Type,
                group.PartTokenIds.Select(part => (IReadOnlyList<SentenceTokenId>)part
                    .Where(ids.ContainsKey).Select(id => ids[id]).ToArray()).ToArray(),
                group.Label, group.Meaning, group.Grammar))
            .Where(group => group.PartTokenIds.Count > 0 && group.PartTokenIds.All(part => part.Count > 0))
            .ToArray();
        var safeWordSurfaces = GetSafelyReboundWordSurfaces(localSpans, request.LocalSpans, ids);
        return new PhraseAnalysisResult(result.Outcome, groups, result.Warning)
        {
            Words = result.Words.Where(word => safeWordSurfaces.Contains(word.Headword)).ToArray(),
            Translation = result.Translation,
            Endpoint = result.Endpoint,
            ProviderStatusCode = result.ProviderStatusCode,
        };
    }

    private static HashSet<string> GetSafelyReboundWordSurfaces(
        IReadOnlyList<LocalSpanSummary> original, IReadOnlyList<LocalSpanSummary> current,
        IReadOnlyDictionary<SentenceTokenId, SentenceTokenId> tokenMap)
    {
        var safeSurfaces = new HashSet<string>(StringComparer.Ordinal);
        var usedCurrentSpans = new HashSet<int>();
        foreach (var surfaceGroup in original.GroupBy(span => span.Surface, StringComparer.Ordinal))
        {
            var allOccurrencesMatch = true;
            foreach (var sourceSpan in surfaceGroup)
            {
                if (sourceSpan.TokenIds.Any(id => !tokenMap.ContainsKey(id)))
                {
                    allOccurrencesMatch = false;
                    break;
                }

                var reboundIds = sourceSpan.TokenIds.Select(id => tokenMap[id]).ToArray();
                var matchingIndices = current.Select((span, index) => (span, index))
                    .Where(item => !usedCurrentSpans.Contains(item.index)
                        && LocalSpanContentMatches(sourceSpan, item.span)
                        && reboundIds.SequenceEqual(item.span.TokenIds))
                    .Select(item => item.index)
                    .Take(2)
                    .ToArray();
                if (matchingIndices.Length != 1)
                {
                    allOccurrencesMatch = false;
                    break;
                }
                usedCurrentSpans.Add(matchingIndices[0]);
            }

            if (allOccurrencesMatch)
                safeSurfaces.Add(surfaceGroup.Key);
        }
        return safeSurfaces;
    }

    private static bool HaveMatchingLocalSpans(IReadOnlyList<LocalSpanSummary> left,
        IReadOnlyList<LocalSpanSummary> right)
        => left.Count == right.Count && left.Zip(right).All(pair =>
            LocalSpanContentMatches(pair.First, pair.Second)
            && pair.First.SpanIndex == pair.Second.SpanIndex
            && pair.First.TokenIds.SequenceEqual(pair.Second.TokenIds));

    private static bool LocalSpanContentMatches(LocalSpanSummary left, LocalSpanSummary right)
        => left.Surface == right.Surface
            && left.Reading == right.Reading
            && left.LocalPos == right.LocalPos
            && left.LookupKey == right.LookupKey
            && left.HasOverriddenReading == right.HasOverriddenReading
            && left.SkipLlmWordMeaning == right.SkipLlmWordMeaning
            && left.CandidateReadings.SequenceEqual(right.CandidateReadings)
            && left.PitchAccents.SequenceEqual(right.PitchAccents);

    private static IReadOnlyList<int> ResolveCoveredSpanIndices(PhraseGroup group, IReadOnlyList<LocalSpanSummary> localSpans)
    {
        if (localSpans.Count == 0)
            return [];

        var groupTokenIds = group.Parts
            .SelectMany(part => part.Tokens)
            .Select(token => token.Id)
            .ToHashSet();
        if (groupTokenIds.Count == 0)
            return [];

        var matchedIndices = new List<int>();
        var coveredTokenIds = new HashSet<SentenceTokenId>();
        foreach (var span in localSpans)
        {
            if (span.SpanIndex is not int spanIndex || span.TokenIds.Count == 0)
                continue;

            if (!span.TokenIds.All(groupTokenIds.Contains))
                continue;

            matchedIndices.Add(spanIndex);
            foreach (var tokenId in span.TokenIds)
                coveredTokenIds.Add(tokenId);
        }

        if (coveredTokenIds.Count != groupTokenIds.Count)
            return [];

        return matchedIndices.Distinct().OrderBy(index => index).ToArray();
    }

    private Guid GetSessionGroupId(PhraseAnalysisRequest request, string modelGroupId, long epoch)
    {
        lock (_identityGate)
        {
            // A late run can still be returned to its caller, but it cannot seed identities after reset.
            if (!_sessionEpoch.IsCurrent(epoch)) return Guid.NewGuid();
            var key = (NormalizeSegmentText(request.AnalysisText), request.ExplanationLanguage, request.IncludeSentenceTranslation, modelGroupId);
            if (_sessionGroupIds.TryGetValue(key, out var id))
                return id;
            id = Guid.NewGuid();
            _sessionGroupIds[key] = id;
            return id;
        }
    }

    private static string DescribeFailure(PhraseAnalysisOutcome outcome) => outcome switch
    {
        PhraseAnalysisOutcome.NoKey => "Phrase analysis requires provider configuration.",
        PhraseAnalysisOutcome.Timeout => "Phrase analysis provider timed out.",
        PhraseAnalysisOutcome.Refused => "Phrase analysis provider refused the request.",
        PhraseAnalysisOutcome.MalformedJson => "Phrase analysis provider returned malformed JSON.",
        PhraseAnalysisOutcome.TransportError => "Phrase analysis provider transport error.",
        PhraseAnalysisOutcome.InvalidResponse => "Phrase analysis provider returned an invalid response.",
        _ => "Phrase analysis failed.",
    };

}
