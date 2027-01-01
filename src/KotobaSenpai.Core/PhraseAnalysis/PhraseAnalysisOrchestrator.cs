using KotobaSenpai.Core.Japanese;
using KotobaSenpai.Core.Llm;
using KotobaSenpai.Core.Tokenization;
using KotobaSenpai.Core.Ocr;
using KotobaSenpai.Core.Logging;
using KotobaSenpai.Core.Settings;
using KotobaSenpai.Core.Session;

namespace KotobaSenpai.Core.PhraseAnalysis;

/// <summary>
/// Orchestrates phrase analysis: first prepares stable text blocks and token references, then calls
/// the provider concurrently (one independent request per sentence, concurrency-limited), validates groups,
/// assigns session ids, maps geometry, and preserves provider order. Any failure only produces a retryable
/// warning and never throws through the recognition flow; local words/spans remain usable.
/// Supports sentence-level LLM result caching: unchanged sentences reuse cached results across incremental recognition cycles.
/// </summary>
public sealed class PhraseAnalysisOrchestrator : IDisposable
{
    private readonly SentenceBlockLayout _layout;
    private readonly PhraseAnalysisCache _cache;
    private readonly PhraseRunAssembler _assembler;
    private readonly IExplanationLanguagePreferences? _explanationLanguage;
    private readonly ILogger? _logger;
    private readonly SentenceTranslationPreferences? _sentenceTranslation;
    private readonly ISettingsService? _settings;
    private readonly LlmAnalysisPreferences? _llmPreferences;
    private readonly object _providerFingerprintGate = new();
    private (string Protocol, string Endpoint, string Model)? _lastProviderFingerprint;
    private readonly SessionEpoch _sessionEpoch;

    public PhraseAnalysisOrchestrator(
        ILlmPhraseAnalyzer analyzer,
        SentenceSegmenter? segmenter = null,
        SentenceTokenBuilder? tokenBuilder = null,
        IExplanationLanguagePreferences? explanationLanguage = null,
        ILogger? logger = null,
        SentenceTranslationPreferences? sentenceTranslation = null,
        SessionEpoch? sessionEpoch = null,
        ParticleGlossaryService? particleGlossary = null,
        ISettingsService? settings = null,
        LlmAnalysisPreferences? llmPreferences = null)
    {
        ArgumentNullException.ThrowIfNull(analyzer);
        _layout = new SentenceBlockLayout(segmenter ?? new SentenceSegmenter(),
            tokenBuilder ?? throw new ArgumentNullException(nameof(tokenBuilder)),
            particleGlossary);
        _sessionEpoch = sessionEpoch ?? new SessionEpoch();
        _assembler = new PhraseRunAssembler(_sessionEpoch);
        _cache = new PhraseAnalysisCache(analyzer, _assembler, _sessionEpoch);
        _explanationLanguage = explanationLanguage;
        _logger = logger;
        _sentenceTranslation = sentenceTranslation;
        _settings = settings;
        _llmPreferences = llmPreferences;
        _lastProviderFingerprint = ReadProviderFingerprint();
    }

    public SessionEpoch SessionEpoch => _sessionEpoch;

    /// <summary>Rebuilds successful cached annotations against the current OCR geometry without calling the provider.</summary>
    public PhraseAnalysisRun GetCachedAnalysis(Guid recognitionId, IReadOnlyList<OcrLine> lines)
        => GetCachedAnalysis(PrepareAnalysis(recognitionId, lines));

    public PhraseAnalysisRun GetCachedAnalysis(PhraseAnalysisPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        EnsureProviderConfigurationCurrent();
        if (!_cache.IsCurrent(plan.Epoch))
            return new PhraseAnalysisRun(PhraseAnalysisOutcome.Success, [], null);
        if (plan.IsLocalDictionaryMode)
            return BuildLocalDictionaryRun(plan);
        var requests = plan.Requests;
        var (cached, _) = _cache.SplitByCache(requests);
        var indices = cached.Keys.Order().ToArray();
        var run = _assembler.BuildRun(indices.Select(index => requests[index]).ToArray(),
            indices.Select(index => cached[index]).ToArray(), plan.Epoch);
        return MergeLocalBaselineSentences(plan, run);
    }

    public Task<PhraseAnalysisRun> AnalyzeAsync(
        Guid recognitionId,
        IReadOnlyList<OcrLine> lines,
        CancellationToken cancellationToken = default)
        => AnalyzeAsync(PrepareAnalysis(recognitionId, lines), cancellationToken);

    /// <summary>
    /// Analyzes the prepared plan. When two or more segments must reach the provider and <paramref name="onProgress"/> is
    /// supplied, partial runs are reported as each segment completes so a fast sentence is not held back by the slowest
    /// one; the returned run is always the complete one.
    /// </summary>
    public async Task<PhraseAnalysisRun> AnalyzeAsync(
        PhraseAnalysisPlan plan,
        CancellationToken cancellationToken = default,
        Action<PhraseAnalysisRun>? onProgress = null)
    {
        ArgumentNullException.ThrowIfNull(plan);
        EnsureProviderConfigurationCurrent();
        if (!_cache.IsCurrent(plan.Epoch))
            return Cancelled("The prepared analysis was superseded by a cache reset.");
        if (plan.IsLocalDictionaryMode)
            return BuildLocalDictionaryRun(plan);
        var recognitionId = plan.RecognitionId;
        var requests = plan.Requests;
        if (requests.Count == 0)
            return new PhraseAnalysisRun(PhraseAnalysisOutcome.Success, [], null);

        var results = new PhraseAnalysisResult?[requests.Count];
        try
        {
            var (cached, uncached) = _cache.SplitByCache(requests);
            for (int i = 0; i < requests.Count; i++)
            {
                var request = requests[i];
                _logger?.Log(LogLevel.Trace, null,
                    "[PHRASE] Recognition {0:N}: segment={1}, cached={2}, tokens={3}, source='{4}', normalized='{5}'.",
                    recognitionId, request.SegmentId, cached.ContainsKey(i), request.Tokens.Count,
                    request.SegmentText, OcrTextNormalizer.NormalizeSegmentText(request.AnalysisText));
            }
            foreach (var (index, cachedResult) in cached)
                results[index] = cachedResult;
            var tasks = new List<Task<PhraseAnalysisResult>>();
            var sharedRequests = 0;
            foreach (var item in uncached)
            {
                tasks.Add(_cache.GetOrStartAnalysis(item.Request, plan.Epoch, cancellationToken, out var shared));
                if (shared) sharedRequests++;
            }
            _logger?.LogInformation("[PHRASE] Recognition {0:N}: segments={1}, cacheHits={2}, providerRequests={3}.",
                recognitionId, requests.Count, cached.Count, uncached.Count - sharedRequests);
            if (sharedRequests > 0)
                _logger?.LogInformation("[PHRASE] Recognition {0:N}: inFlightHits={1}.", recognitionId, sharedRequests);
            if (uncached.Count >= 2 && onProgress is not null)
            {
                await PublishProgressivelyAsync(plan, requests, uncached, tasks, results, plan.Epoch, onProgress, cancellationToken)
                    .ConfigureAwait(false);
            }
            else
            {
                var freshResults = await Task.WhenAll(tasks).ConfigureAwait(false);
                for (int i = 0; i < uncached.Count; i++)
                    results[uncached[i].OriginalIndex] = freshResults[i];
            }
            cancellationToken.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException)
        {
            return Cancelled("Phrase analysis cancelled.");
        }

        if (results.Any(result => result is null))
            return Cancelled("The prepared analysis was superseded by a cache reset.");
        var finalResults = results.Select(result => result!).ToArray();
        _cache.RememberCompletedBlocks(plan.Epoch, requests, finalResults);
        return _assembler.BuildRun(requests, finalResults, plan.Epoch);
    }

    /// <summary>
    /// Awaits the concurrent uncached segment tasks in completion order and reports a partial run after every task except
    /// the last, so intermediate updates merge the already-cached segments with the segments finished so far.
    /// </summary>
    private async Task PublishProgressivelyAsync(
        PhraseAnalysisPlan plan,
        IReadOnlyList<PhraseAnalysisRequest> requests,
        IReadOnlyList<PhraseAnalysisCache.CacheableRequest> uncached,
        IReadOnlyList<Task<PhraseAnalysisResult>> tasks,
        PhraseAnalysisResult?[] results,
        long epoch,
        Action<PhraseAnalysisRun> onProgress,
        CancellationToken cancellationToken)
    {
        var wrapped = new List<Task<(int Index, PhraseAnalysisResult Result)>>(tasks.Count);
        for (var index = 0; index < tasks.Count; index++)
            wrapped.Add(AwaitWithIndexAsync(tasks[index], index));

        var completed = 0;
        await foreach (var finished in Task.WhenEach(wrapped).ConfigureAwait(false))
        {
            var (index, result) = await finished.ConfigureAwait(false);
            results[uncached[index].OriginalIndex] = result;
            completed++;
            if (completed >= uncached.Count)
                break;
            if (cancellationToken.IsCancellationRequested || !_cache.IsCurrent(epoch))
                continue;
            onProgress(BuildPartialRun(plan, requests, results, epoch));
        }
    }

    private static async Task<(int Index, PhraseAnalysisResult Result)> AwaitWithIndexAsync(
        Task<PhraseAnalysisResult> task, int index)
        => (index, await task.ConfigureAwait(false));

    /// <summary>
    /// Builds a run containing only the cached segments and the segments already completed, in request order, so
    /// still-pending segments keep their local-only preview instead of being reported as failures.
    /// </summary>
    private PhraseAnalysisRun BuildPartialRun(
        PhraseAnalysisPlan plan, IReadOnlyList<PhraseAnalysisRequest> requests, PhraseAnalysisResult?[] results, long epoch)
    {
        var completedRequests = new List<PhraseAnalysisRequest>(requests.Count);
        var completedResults = new List<PhraseAnalysisResult>(requests.Count);
        for (var index = 0; index < requests.Count; index++)
        {
            if (results[index] is not { } result)
                continue;
            completedRequests.Add(requests[index]);
            completedResults.Add(result);
        }
        return MergeLocalBaselineSentences(plan, _assembler.BuildRun(completedRequests, completedResults, epoch));
    }

    private static PhraseAnalysisRun MergeLocalBaselineSentences(PhraseAnalysisPlan plan, PhraseAnalysisRun run)
    {
        var requests = plan.Requests;
        if (requests.Count == 0)
            return run;

        var covered = new HashSet<string>(run.Sentences.Select(s => s.SegmentId), StringComparer.Ordinal);
        List<SentenceTranslation>? merged = null;
        foreach (var request in requests)
        {
            if (covered.Contains(request.SegmentId))
                continue;

            merged ??= [.. run.Sentences];
            covered.Add(request.SegmentId);
            var state = plan.IsLocalDictionaryMode
                ? SentenceTranslationState.LlmUnavailable
                : plan.IncludeSentenceTranslation
                    ? SentenceTranslationState.Pending
                    : SentenceTranslationState.Ready;
            merged.Add(new SentenceTranslation(
                request.SegmentId,
                request.SegmentText,
                plan.ExplanationLanguage,
                Requested: !plan.IsLocalDictionaryMode && plan.IncludeSentenceTranslation,
                Translation: null)
            {
                State = state,
            });
        }

        return merged is null ? run : run with { Sentences = merged.ToArray() };
    }

    /// <summary>Retains completed block boundaries before either local grouping or provider analysis begins.</summary>
    public PhraseAnalysisPlan PrepareAnalysis(Guid recognitionId, IReadOnlyList<OcrLine> lines)
    {
        if (recognitionId == Guid.Empty)
            throw new ArgumentException("Recognition id must not be empty.", nameof(recognitionId));
        ArgumentNullException.ThrowIfNull(lines);
        EnsureProviderConfigurationCurrent();

        var language = _explanationLanguage?.EffectiveLanguage ?? "English";
        var translation = _sentenceTranslation?.Enabled ?? true;
        var isLocalMode = IsLocalDictionaryMode();
        var (epoch, boundaries) = _cache.CaptureBoundaries();
        return _layout.Prepare(
            recognitionId,
            epoch,
            lines,
            isLocalMode ? [] : boundaries,
            language,
            translation,
            skipParticleGlossary: isLocalMode,
            isLocalDictionaryMode: isLocalMode);
    }

    private bool IsLocalDictionaryMode()
    {
        if (_llmPreferences is null)
            return false;
        if (!_llmPreferences.Enabled)
            return true;
        return _settings is not null && !LlmConfiguration.Read(_settings).IsConfigured;
    }

    private static PhraseAnalysisRun BuildLocalDictionaryRun(PhraseAnalysisPlan plan)
    {
        var successfulSegmentIds = new HashSet<string>(StringComparer.Ordinal);
        var sentences = new List<SentenceTranslation>();
        foreach (var analyzed in plan.AnalyzedSegments)
        {
            if (!JapaneseText.ContainsJapanese(analyzed.SegmentText))
                continue;
            successfulSegmentIds.Add(analyzed.Segment.SegmentId);
            sentences.Add(new SentenceTranslation(
                analyzed.Segment.SegmentId,
                analyzed.SegmentText,
                plan.ExplanationLanguage,
                Requested: false,
                Translation: null)
            {
                State = SentenceTranslationState.LlmUnavailable,
            });
        }

        return new PhraseAnalysisRun(PhraseAnalysisOutcome.Success, [], null)
        {
            SuccessfulSegmentIds = successfulSegmentIds,
            Words = LocalDictionaryWordMeaningBuilder.Build(plan.AnalyzedSegments),
            Sentences = sentences,
        };
    }

    public void ClearCache() => _cache.ClearCache();

    public void Dispose() => _cache.Dispose();

    internal SessionEpochSnapshot ClearCacheAndCaptureEpoch() => _cache.ClearCache();

    private void EnsureProviderConfigurationCurrent()
    {
        if (_settings is null)
            return;
        var current = ReadProviderFingerprint();
        lock (_providerFingerprintGate)
        {
            if (_lastProviderFingerprint == current)
                return;
            _lastProviderFingerprint = current;
            _cache.ClearCache();
        }
    }

    private (string Protocol, string Endpoint, string Model)? ReadProviderFingerprint()
        => _settings is null
            ? null
            : (LlmProtocolIds.Normalize(_settings.GetValue(LlmSettingsKeys.Protocol)),
                _settings.GetValue(LlmSettingsKeys.Endpoint)?.Trim() ?? string.Empty,
                _settings.GetValue(LlmSettingsKeys.Model)?.Trim() ?? string.Empty);

    private static PhraseAnalysisRun Cancelled(string warning)
        => new(PhraseAnalysisOutcome.Cancelled, [], warning);
}
