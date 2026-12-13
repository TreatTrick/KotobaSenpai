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
        var screenWords = grouping.Group(analysis.Lines, analysis.Segments)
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

        pitchResolver?.ApplyTo(screenWords);
        diagnostics?.RecordTokens(recognitionId, activeTarget, screenWords);
        return new PreparedPublication(recognitionId, epoch, activeTarget, result, screenWords, analysis);
    }

    public void ShowPreview(PreparedPublication prepared, CancellationToken cancellationToken)
    {
        var (recognitionId, epoch, activeTarget, result, screenWords, analysis) = prepared;
        if (cancellationToken.IsCancellationRequested || !sessionEpoch.IsCurrent(epoch))
            return;

        bool CanRender() => !cancellationToken.IsCancellationRequested && sessionEpoch.IsCurrent(epoch);
        // Reproject cached annotations immediately; an OCR correction in one segment must not erase the others.
        var cachedRun = phraseOrchestrator.GetCachedAnalysis(analysis);
        var effectiveWords = ApplyReadingOverrides(screenWords, cachedRun);
        if (!ReferenceEquals(effectiveWords, screenWords))
            diagnostics?.RecordPublishedTokens(recognitionId, activeTarget, effectiveWords);
        overlay.Show(WordOverlaySession.Start(
            activeTarget,
            effectiveWords,
            cachedRun.Groups.Select(group => ToScreen(group, result.FrameWidth, result.FrameHeight, activeTarget.Bounds)).ToArray(),
            cachedRun.Warning,
            cachedRun.Words,
            cachedRun.SuccessfulSegmentIds,
            cachedRun.Sentences), CanRender);
    }

    public async Task<PhraseAnalysisOutcome?> AnalyzeAndPublishAsync(PreparedPublication prepared, CancellationToken cancellationToken)
    {
        var (recognitionId, epoch, activeTarget, result, screenWords, analysis) = prepared;
        bool CanRender() => !cancellationToken.IsCancellationRequested && sessionEpoch.IsCurrent(epoch);
        cancellationToken.ThrowIfCancellationRequested();
        if (!sessionEpoch.IsCurrent(epoch))
            return null;

        var phraseRun = await phraseOrchestrator
            .AnalyzeAsync(analysis, cancellationToken)
            .ConfigureAwait(false);

        cancellationToken.ThrowIfCancellationRequested();
        if (!sessionEpoch.IsCurrent(epoch))
            return null;

        var phraseGroups = phraseRun.Groups
            .Select(group => ToScreen(group, result.FrameWidth, result.FrameHeight, activeTarget.Bounds))
            .ToArray();
        var effectiveWords = ApplyReadingOverrides(screenWords, phraseRun);
        diagnostics?.RecordPhraseAnalysis(recognitionId, phraseRun.Outcome, phraseRun.Groups, phraseRun.Warning);
        diagnostics?.RecordPublishedTokens(recognitionId, activeTarget, effectiveWords);
        overlay.Show(WordOverlaySession.Start(
            activeTarget,
            effectiveWords,
            phraseGroups,
            phraseRun.Warning,
            phraseRun.Words,
            phraseRun.SuccessfulSegmentIds,
            phraseRun.Sentences), CanRender);
        return phraseRun.Outcome;
    }

    public void Hide() => overlay.Hide();

    public void Suspend() => overlay.Suspend();

    private IReadOnlyList<GroupedWord> ApplyReadingOverrides(IReadOnlyList<GroupedWord> words, PhraseAnalysisRun run)
    {
        var overrides = new Dictionary<(string SegmentId, int SpanIndex), WordMeaningView>();
        foreach (var meaning in run.Words)
        {
            if (meaning.HasOverriddenReading && meaning.SegmentId is { } segmentId
                && meaning.SpanIndex is { } spanIndex && run.SuccessfulSegmentIds.Contains(segmentId))
                overrides.TryAdd((segmentId, spanIndex), meaning);
        }
        if (overrides.Count == 0)
            return words;

        var changes = new List<(int Index, GroupedWord Word)>();
        for (var i = 0; i < words.Count; i++)
        {
            var word = words[i];
            if (word.SegmentId is not { } segmentId || word.SegmentSpanIndex is not { } spanIndex
                || !overrides.TryGetValue((segmentId, spanIndex), out var meaning)
                || meaning.Headword != word.Surface || meaning.Reading == word.Reading)
                continue;
            changes.Add((i, word.WithContextualReading(meaning.Reading)));
        }
        if (changes.Count == 0)
            return words;

        var correctedWords = changes.Select(change => change.Word).ToArray();
        pitchResolver?.ApplyTo(correctedWords);
        var updatedWords = words.ToArray();
        for (var i = 0; i < changes.Count; i++)
            updatedWords[changes[i].Index] = correctedWords[i];
        return updatedWords;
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
                .ToArray()) { SegmentId = group.SegmentId };
}
