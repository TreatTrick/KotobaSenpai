using KotobaSenpai.Core.Diagnostics;
using KotobaSenpai.Core.Geometry;
using KotobaSenpai.Core.Ocr;
using KotobaSenpai.Core.Overlay;
using KotobaSenpai.Core.PhraseAnalysis;
using KotobaSenpai.Core.Session;
using KotobaSenpai.Core.TargetWindow;
using KotobaSenpai.Core.WordGrouping;

namespace KotobaSenpai.Core.Workflow;

internal sealed record PreparedPublication(
    Guid RecognitionId,
    SessionEpochSnapshot Epoch,
    WindowTarget Target,
    WordRecognitionResult Result,
    IReadOnlyList<GroupedWord> Words,
    PhraseAnalysisPlan Analysis);

/// <summary>Prepares word/phrase projections and renders preview and final overlay sessions.</summary>
internal sealed class WordOverlayPublisher(
    IOcrWordGroupingService grouping,
    IOverlayRenderer overlay,
    PhraseAnalysisOrchestrator phraseOrchestrator,
    SessionEpoch sessionEpoch,
    IDiagnosticReporter? diagnostics,
    WordPitchResolver? pitchResolver)
{
    public PreparedPublication Prepare(
        Guid recognitionId,
        SessionEpochSnapshot epoch,
        WindowTarget activeTarget,
        WordRecognitionResult result)
    {
        // First regroup characters into words in the frame coordinate system, then map each word's union box to screen.
        var analysis = phraseOrchestrator.PrepareAnalysis(recognitionId, result.Lines);
        var screenWords = grouping.Group(analysis.AnalyzedSegments)
            .Select(word =>
            {
                var map = (ScreenRect rect) =>
                    CoordinateMapper.ToScreen(rect, result.FrameWidth, result.FrameHeight, activeTarget.Bounds);
                var rects = word.Rects.Select(map).ToArray();
                var sourceTokenLines = word.SourceTokenLines
                    .Select(lines => (IReadOnlyList<SourceTokenLineGeometry>)lines
                        .Select(line => line with { Bounds = map(line.Bounds) })
                        .ToArray())
                    .ToArray();
                return word.WithRects(rects, sourceTokenLines);
            })
            .ToArray();

        var resolvedWords = pitchResolver?.Resolve(screenWords) ?? screenWords;
        diagnostics?.RecordTokens(recognitionId, activeTarget, resolvedWords);
        return new PreparedPublication(recognitionId, epoch, activeTarget, result, resolvedWords, analysis);
    }

    public void ShowPreview(PreparedPublication prepared, CancellationToken cancellationToken)
    {
        var (recognitionId, epoch, activeTarget, result, screenWords, analysis) = prepared;
        if (cancellationToken.IsCancellationRequested || !sessionEpoch.IsCurrent(epoch))
            return;

        // Reproject cached annotations immediately; an OCR correction in one segment must not erase the others.
        var cachedRun = phraseOrchestrator.GetCachedAnalysis(analysis);
        var effectiveWords = ApplyReadingOverrides(screenWords, cachedRun);
        if (!ReferenceEquals(effectiveWords, screenWords))
            diagnostics?.RecordPublishedTokens(recognitionId, activeTarget, effectiveWords);
        Publish(activeTarget, result, effectiveWords, cachedRun, CanRender(epoch, cancellationToken));
    }

    public async Task<PhraseAnalysisOutcome?> AnalyzeAndPublishAsync(PreparedPublication prepared, CancellationToken cancellationToken)
    {
        var (recognitionId, epoch, activeTarget, result, screenWords, analysis) = prepared;
        var canRender = CanRender(epoch, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (!sessionEpoch.IsCurrent(epoch))
            return null;

        var phraseRun = await phraseOrchestrator
            .AnalyzeAsync(analysis, cancellationToken, PublishProgress)
            .ConfigureAwait(false);

        cancellationToken.ThrowIfCancellationRequested();
        if (!sessionEpoch.IsCurrent(epoch))
            return null;

        var effectiveWords = ApplyReadingOverrides(screenWords, phraseRun);
        diagnostics?.RecordPhraseAnalysis(recognitionId, phraseRun.Outcome, phraseRun.Groups, phraseRun.Warning);
        diagnostics?.RecordPublishedTokens(recognitionId, activeTarget, effectiveWords);
        Publish(activeTarget, result, effectiveWords, phraseRun, canRender);
        return phraseRun.Outcome;

        // Progressive publications enrich the overlay as each segment finishes; the final publish above still runs once.
        void PublishProgress(PhraseAnalysisRun partial)
        {
            if (!canRender())
                return;
            Publish(activeTarget, result, ApplyReadingOverrides(screenWords, partial), partial, canRender);
        }
    }

    public void Hide() => overlay.Hide();

    public void Suspend() => overlay.Suspend();

    /// <summary>Reports whether a publication is still allowed for this epoch (not cancelled, not superseded).</summary>
    private Func<bool> CanRender(SessionEpochSnapshot epoch, CancellationToken cancellationToken)
        => () => !cancellationToken.IsCancellationRequested && sessionEpoch.IsCurrent(epoch);

    private void Publish(WindowTarget activeTarget, WordRecognitionResult result, IReadOnlyList<GroupedWord> words,
        PhraseAnalysisRun run, Func<bool> canRender)
        => overlay.Show(WordOverlaySession.Start(
            activeTarget,
            words,
            run.Groups.Select(group => ToScreen(group, result.FrameWidth, result.FrameHeight, activeTarget.Bounds)).ToArray(),
            run.Warning,
            run.Words,
            run.SuccessfulSegmentIds,
            run.Sentences), canRender);

    private IReadOnlyList<GroupedWord> ApplyReadingOverrides(IReadOnlyList<GroupedWord> words, PhraseAnalysisRun run)
    {
        var overrides = new Dictionary<(string SegmentId, int SpanIndex), (string Headword, string Reading)>();
        foreach (var meaning in run.Words)
        {
            if (meaning.HasOverriddenReading && meaning.SegmentId is { } segmentId
                && meaning.SpanIndex is { } spanIndex && run.SuccessfulSegmentIds.Contains(segmentId))
                overrides.TryAdd((segmentId, spanIndex), (meaning.Headword, meaning.Reading));
        }
        var groupHints = new List<ProsodyPhraseGroupHint>();
        foreach (var group in run.Groups)
        {
            if (group.SegmentId is not { } segmentId
                || !run.SuccessfulSegmentIds.Contains(segmentId)
                || !IsContiguousSpanRange(group.CoveredSpanIndices))
            {
                continue;
            }

            groupHints.Add(new ProsodyPhraseGroupHint(segmentId, group.CoveredSpanIndices[0], group.CoveredSpanIndices[^1]));
        }

        if (overrides.Count == 0 && groupHints.Count == 0)
            return words;

        if (pitchResolver is not null)
            return pitchResolver.ResolveWithReadingOverrides(words, overrides, groupHints);

        GroupedWord[]? updatedWords = null;
        for (var i = 0; i < words.Count; i++)
        {
            var word = words[i];
            if (word.SegmentId is not { } segmentId || word.SegmentSpanIndex is not { } spanIndex
                || !overrides.TryGetValue((segmentId, spanIndex), out var entry)
                || entry.Headword != word.Surface || entry.Reading == word.Reading)
                continue;
            updatedWords ??= words.ToArray();
            updatedWords[i] = word.WithContextualReading(entry.Reading);
        }
        return updatedWords ?? words;
    }

    private static bool IsContiguousSpanRange(IReadOnlyList<int> indices)
    {
        if (indices.Count < 2)
            return false;

        for (var i = 1; i < indices.Count; i++)
        {
            if (indices[i] != indices[i - 1] + 1)
                return false;
        }
        return true;
    }

    private static PhraseGroupView ToScreen(PhraseGroupView group, int frameWidth, int frameHeight, ScreenRect windowBounds)
        => new(
            group.SessionGroupId,
            group.Label,
            group.Type,
            group.Meaning,
            group.Grammar,
            group.ProviderOrder,
            group.DistinctTokenCount,
            group.Parts
                .Select(part => new PhrasePartView(
                    part.Rects.Select(rect => CoordinateMapper.ToScreen(rect, frameWidth, frameHeight, windowBounds)).ToArray())
                {
                    Surface = part.Surface,
                    Reading = part.Reading,
                    PitchAccents = part.PitchAccents,
                })
                .ToArray())
        {
            SegmentId = group.SegmentId,
            CoveredSpanIndices = group.CoveredSpanIndices,
        };
}
