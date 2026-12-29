using KotobaSenpai.Core.Tokenization;
using KotobaSenpai.Core.Session;
using static KotobaSenpai.Core.PhraseAnalysis.OcrTextNormalizer;
using static KotobaSenpai.Core.PhraseAnalysis.TokenRebinder;
using static KotobaSenpai.Core.PhraseAnalysis.PhraseRunAssembler;

namespace KotobaSenpai.Core.PhraseAnalysis;

/// <summary>Owns bounded sentence caching, reset epochs, shared requests and provider concurrency.</summary>
internal sealed class PhraseAnalysisCache(ILlmPhraseAnalyzer analyzer, PhraseRunAssembler assembler, SessionEpoch sessionEpoch)
{
    private readonly record struct CacheKey(string SegmentText, string Language, bool Translation);

    // ponytail: four provider slots cover typical dialogue without encouraging rate-limit failures.
    private const int MaxConcurrency = 4;
    // ponytail: fifty sentences with LRU eviction bound session memory without a cache dependency.
    private const int MaxCacheSize = 50;
    private readonly ILlmPhraseAnalyzer _analyzer = analyzer;
    private readonly PhraseRunAssembler _assembler = assembler;
    private readonly SessionEpoch _sessionEpoch = sessionEpoch;
    private readonly object _cacheGate = new();
    private readonly SemaphoreSlim _providerSlots = new(MaxConcurrency);
    private readonly Dictionary<CacheKey, PendingAnalysis> _inFlight = new();
    private IReadOnlyList<PhraseAnalysisRequest> _completedBlocks = [];
    private readonly Dictionary<CacheKey, (CachedAnalysis Analysis, LinkedListNode<CacheKey> Node)> _cache = new();
    private readonly LinkedList<CacheKey> _cacheOrder = new();

    public bool IsCurrent(long epoch) => _sessionEpoch.IsCurrent(epoch);

    public (long Epoch, IReadOnlyList<PhraseAnalysisRequest> Boundaries) CaptureBoundaries()
    {
        lock (_cacheGate)
            return (_sessionEpoch.Capture().Value, _completedBlocks.Concat(_inFlight.Values
                    .Where(pending => !pending.CancellationToken.IsCancellationRequested
                        && _sessionEpoch.IsCurrent(pending.Epoch))
                    .Select(pending => pending.Request)).ToArray());
    }

    public void RememberCompletedBlocks(long epoch, IReadOnlyList<PhraseAnalysisRequest> requests,
        IReadOnlyList<PhraseAnalysisResult> results)
    {
        lock (_cacheGate)
            if (_sessionEpoch.IsCurrent(epoch))
                _completedBlocks = requests.Where((_, index) => results[index].Succeeded).ToArray();
    }

    public Task<PhraseAnalysisResult> GetOrStartAnalysis(PhraseAnalysisRequest request, long epoch,
        CancellationToken cancellationToken, out bool shared)
    {
        PendingAnalysis pending;
        var key = GetCacheKey(request);
        lock (_cacheGate)
        {
            if (!_sessionEpoch.IsCurrent(epoch))
                throw new OperationCanceledException("The prepared analysis was superseded by a cache reset.");
            // Another batch may have finished between the initial cache lookup and scheduling.
            if (TryGetCached(request, out var cached))
            {
                shared = true;
                return Task.FromResult(cached);
            }
            if (_inFlight.TryGetValue(key, out pending!)
                && !pending.CancellationToken.IsCancellationRequested
                && _sessionEpoch.IsCurrent(pending.Epoch)
                && (HaveMatchingContentTokens(pending.Request.Tokens, request.Tokens)
                    || IsSmallOcrVariant(pending.Request.SegmentText, request.SegmentText)))
            {
                shared = true;
                return AwaitAnalysisAsync(pending, request, cancellationToken);
            }
            shared = false;
            pending = new PendingAnalysis(request, epoch, cancellationToken,
                new TaskCompletionSource<PhraseAnalysisResult>(TaskCreationOptions.RunContinuationsAsynchronously));
            _inFlight[key] = pending;
        }
        _ = RunProviderAsync(request, pending, cancellationToken);
        // The owner tracks the actual transport lifetime; shared waiters can cancel their own wait independently.
        return AwaitAnalysisAsync(pending, request, CancellationToken.None);
    }

    private async Task<PhraseAnalysisResult> AwaitAnalysisAsync(PendingAnalysis pending, PhraseAnalysisRequest request, CancellationToken cancellationToken)
    {
        var result = await pending.Completion.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        return RebindResult(request, pending.Request.Tokens, pending.Request.LocalSpans, result);
    }

    private async Task RunProviderAsync(PhraseAnalysisRequest request, PendingAnalysis pending, CancellationToken cancellationToken)
    {
        var entered = false;
        try
        {
            await _providerSlots.WaitAsync(cancellationToken).ConfigureAwait(false);
            entered = true;
            cancellationToken.ThrowIfCancellationRequested();
            var result = await _analyzer.AnalyzeAsync(request, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (result.Succeeded) CacheResult(request, result, pending.Epoch);
            pending.Completion.TrySetResult(result);
        }
        catch (OperationCanceledException exception) { pending.Completion.TrySetCanceled(exception.CancellationToken); }
        catch (Exception exception) { pending.Completion.TrySetException(exception); }
        finally
        {
            if (entered) _providerSlots.Release();
            var key = GetCacheKey(request);
            lock (_cacheGate)
                if (_inFlight.TryGetValue(key, out var current) && ReferenceEquals(current, pending)) _inFlight.Remove(key);
        }
    }

    public (Dictionary<int, PhraseAnalysisResult> cached, List<CacheableRequest> uncached) SplitByCache(
        IReadOnlyList<PhraseAnalysisRequest> requests)
    {
        var cached = new Dictionary<int, PhraseAnalysisResult>();
        var uncached = new List<CacheableRequest>();
        for (int i = 0; i < requests.Count; i++)
        {
            if (TryGetCached(requests[i], out var result))
                cached[i] = result;
            else
                uncached.Add(new CacheableRequest(requests[i], i));
        }
        return (cached, uncached);
    }

    private void CacheResult(PhraseAnalysisRequest request, PhraseAnalysisResult result, long epoch)
    {
        var key = GetCacheKey(request);
        var cached = new CachedAnalysis(request.Tokens, request.LocalSpans, result);
        lock (_cacheGate)
        {
            if (!_sessionEpoch.IsCurrent(epoch)) return;
            if (_cache.TryGetValue(key, out var existing))
            {
                _cache[key] = (cached, existing.Node);
                Promote(existing.Node);
                return;
            }

            if (_cache.Count >= MaxCacheSize)
            {
                var oldest = _cacheOrder.First!;
                _cache.Remove(oldest.Value);
                _cacheOrder.RemoveFirst();
                _assembler.ForgetSentence((oldest.Value.SegmentText, oldest.Value.Language, oldest.Value.Translation));
            }
            var node = _cacheOrder.AddLast(key);
            _cache[key] = (cached, node);
        }
    }

    public SessionEpochSnapshot ClearCache()
    {
        lock (_cacheGate)
        {
            var epoch = _sessionEpoch.Advance();
            _inFlight.Clear();
            _completedBlocks = [];
            _cache.Clear();
            _cacheOrder.Clear();
            _assembler.ClearSessionIds();
            return epoch;
        }
    }

    private bool TryGetCached(PhraseAnalysisRequest request, out PhraseAnalysisResult result)
    {
        CachedAnalysis? cached = null;
        var key = GetCacheKey(request);
        lock (_cacheGate)
        {
            if (_cache.TryGetValue(key, out var exact))
            {
                cached = exact.Analysis;
                Promote(exact.Node);
            }
            else
            {
                var candidates = _cache
                    .Where(entry => entry.Key.Language == key.Language && entry.Key.Translation == key.Translation)
                    .Select(entry => entry.Value)
                    .Where(entry => TryBuildTokenMap(entry.Analysis.Tokens, request.Tokens, out _, allowSmallVariant: false))
                    .Take(2)
                    .ToArray();
                if (candidates.Length == 1)
                {
                    cached = candidates[0].Analysis;
                    Promote(candidates[0].Node);
                }
            }
        }

        result = null!;
        if (cached is null || !TryBuildTokenMap(cached.Tokens, request.Tokens, out _))
            return false;

        result = RebindResult(request, cached.Tokens, cached.LocalSpans, cached.Result);
        return true;
    }

    private void Promote(LinkedListNode<CacheKey> node)
    {
        if (ReferenceEquals(_cacheOrder.Last, node))
            return;
        _cacheOrder.Remove(node);
        _cacheOrder.AddLast(node);
    }

    private static CacheKey GetCacheKey(PhraseAnalysisRequest request)
        => new(NormalizeSegmentText(request.AnalysisText), request.ExplanationLanguage, request.IncludeSentenceTranslation);

    internal sealed record CacheableRequest(PhraseAnalysisRequest Request, int OriginalIndex);

    private sealed record CachedAnalysis(IReadOnlyList<SentenceTokenReference> Tokens, IReadOnlyList<LocalSpanSummary> LocalSpans, PhraseAnalysisResult Result);
    private sealed record PendingAnalysis(PhraseAnalysisRequest Request, long Epoch, CancellationToken CancellationToken,
        TaskCompletionSource<PhraseAnalysisResult> Completion);
}
