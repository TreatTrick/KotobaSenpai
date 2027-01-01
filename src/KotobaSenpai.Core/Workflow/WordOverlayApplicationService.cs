using KotobaSenpai.Core.Errors;
using KotobaSenpai.Core.Geometry;
using KotobaSenpai.Core.Llm;
using KotobaSenpai.Core.Localization;
using KotobaSenpai.Core.Ocr;
using KotobaSenpai.Core.Overlay;
using KotobaSenpai.Core.PhraseAnalysis;
using KotobaSenpai.Core.Session;
using KotobaSenpai.Core.Settings;
using KotobaSenpai.Core.TargetWindow;
using KotobaSenpai.Core.WordGrouping;

namespace KotobaSenpai.Core.Workflow;

/// <summary>
/// Application service orchestrating the "capture -> OCR -> coordinate mapping -> overlay" use case.
/// Depends only on Core ports; platform implementations are injected via dependency injection.
/// </summary>
public sealed class WordOverlayApplicationService : IDisposable
{
    private readonly IWindowWordRecognizer _recognizer;
    private readonly PhraseAnalysisOrchestrator _phraseOrchestrator;
    private readonly IOcrLineAuthenticityFilter? _lineAuthenticityFilter;
    private readonly ISettingsService? _settings;
    private readonly ITargetWindowTracker? _tracker;
    private readonly IExplanationLanguagePreferences? _explanationLanguage;
    private readonly SentenceTranslationPreferences? _sentenceTranslation;
    private readonly OcrOrientationPreferences? _ocrOrientation;
    private readonly LlmAnalysisPreferences? _llmPreferences;
    private readonly SessionEpoch _sessionEpoch;
    private readonly WordOverlayPublisher _publisher;
    private readonly LatestPublicationQueue<QueuedPublicationItem> _publicationQueue;
    private readonly object _textStateGate = new();
    private object _preferenceStamp = new();
    private RecognizedFrameKey? _completedFrame;
    private InFlightFrame? _inFlightFrame;

    private readonly record struct RecognizedFrameKey(
        string Text,
        string ExplanationLanguage,
        bool SentenceTranslationEnabled,
        OcrOrientationMode OrientationMode,
        bool IsLocalDictionaryMode,
        object PreferenceStamp);

    private sealed record InFlightFrame(RecognizedFrameKey Key, SessionEpochSnapshot Epoch);

    private sealed record QueuedPublicationItem(
        PreparedPublication Prepared,
        string Text,
        RecognizedFrameKey FrameKey);

    public WordOverlayApplicationService(
        IWindowWordRecognizer recognizer,
        IOcrWordGroupingService grouping,
        IOverlayRenderer overlay,
        PhraseAnalysisOrchestrator phraseOrchestrator,
        WordOverlayWorkflowOptions? options = null)
    {
        _recognizer = recognizer ?? throw new ArgumentNullException(nameof(recognizer));
        ArgumentNullException.ThrowIfNull(grouping);
        ArgumentNullException.ThrowIfNull(overlay);
        _phraseOrchestrator = phraseOrchestrator ?? throw new ArgumentNullException(nameof(phraseOrchestrator));
        _sessionEpoch = phraseOrchestrator.SessionEpoch;
        options ??= new WordOverlayWorkflowOptions();
        _lineAuthenticityFilter = options.LineAuthenticityFilter;
        _settings = options.Settings;
        _tracker = options.Tracker;
        _explanationLanguage = options.ExplanationLanguage;
        _sentenceTranslation = options.SentenceTranslation;
        _ocrOrientation = options.OcrOrientation;
        _llmPreferences = options.LlmPreferences;
        _publisher = new WordOverlayPublisher(
            grouping,
            overlay,
            phraseOrchestrator,
            _sessionEpoch,
            options.Diagnostics,
            options.PitchResolver);
        _publicationQueue = new LatestPublicationQueue<QueuedPublicationItem>(
            PublishQueuedAsync,
            item => ClearInFlight(item.Prepared.Epoch));

        if (_sentenceTranslation is not null)
            _sentenceTranslation.Changed += OnSentenceTranslationChanged;
        if (_explanationLanguage is not null)
            _explanationLanguage.EffectiveLanguageChanged += OnExplanationLanguageChanged;
        if (_ocrOrientation is not null)
            _ocrOrientation.Changed += OnOcrOrientationChanged;
        if (_llmPreferences is not null)
            _llmPreferences.Changed += OnLlmPreferencesChanged;
    }

    internal SessionEpoch SessionEpoch => _sessionEpoch;

    private void OnOcrOrientationChanged(object? sender, EventArgs e)
        => InvalidatePreferenceState(clearPhraseCache: false);

    private void OnSentenceTranslationChanged(object? sender, EventArgs e)
        => InvalidatePreferenceState(clearPhraseCache: false);

    private void OnLlmPreferencesChanged(object? sender, EventArgs e)
        => InvalidatePreferenceState(clearPhraseCache: true);

    private void OnExplanationLanguageChanged(object? sender, EventArgs e)
        // In-flight requests finish normally; add cancellation only if mid-analysis language switching needs support.
        => InvalidatePreferenceState(clearPhraseCache: true);

    private void InvalidatePreferenceState(bool clearPhraseCache)
    {
        if (clearPhraseCache)
            _phraseOrchestrator.ClearCache();

        lock (_textStateGate)
        {
            _preferenceStamp = new object();
            _completedFrame = null;
            _inFlightFrame = null;
        }
    }

    public void Dispose()
    {
        if (_sentenceTranslation is not null)
            _sentenceTranslation.Changed -= OnSentenceTranslationChanged;
        if (_explanationLanguage is not null)
            _explanationLanguage.EffectiveLanguageChanged -= OnExplanationLanguageChanged;
        if (_ocrOrientation is not null)
            _ocrOrientation.Changed -= OnOcrOrientationChanged;
        if (_llmPreferences is not null)
            _llmPreferences.Changed -= OnLlmPreferencesChanged;

        lock (_textStateGate)
        {
            _preferenceStamp = new object();
            _completedFrame = null;
            _inFlightFrame = null;
        }

        _publicationQueue.Dispose();
    }

    internal Task DrainPublicationsAsync() => _publicationQueue.DrainAsync();

    public async Task<WordRecognitionResult> RecognizeAndShowAsync(
        WindowTarget target,
        CancellationToken cancellationToken = default)
    {
        var recognitionId = Guid.NewGuid();
        var activeTarget = ValidateTarget(target);
        var epoch = _phraseOrchestrator.ClearCacheAndCaptureEpoch();
        _publicationQueue.CancelCurrentAndPending();
        ClearDeduplicationState();
        _publisher.Hide();

        var result = await RecognizeCoreAsync(recognitionId, activeTarget, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (!IsCurrent(epoch) || _publicationQueue.IsDisposed)
            return result;

        await PublishAsync(recognitionId, epoch, activeTarget, result, cancellationToken)
            .ConfigureAwait(false);
        return result;
    }

    /// <summary>Confirms local OCR and schedules cloud publication without blocking subsequent observations.</summary>
    public async Task<RecognitionUpdate?> BeginChangedAndShowAsync(WindowTarget target, CancellationToken cancellationToken = default)
    {
        var observedEpoch = _sessionEpoch.Capture();
        var activeTarget = ValidateTarget(target);
        var recognitionId = Guid.NewGuid();
        var result = await RecognizeCoreAsync(recognitionId, activeTarget, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (!IsCurrent(observedEpoch))
            return new RecognitionUpdate(result, Task.FromResult(false)) { Epoch = observedEpoch };

        var newText = GetRecognizedText(result.Lines);
        var currentKey = CaptureCurrentFrameKey(newText);
        lock (_textStateGate)
        {
            if (_publicationQueue.IsDisposed)
                return new RecognitionUpdate(result, Task.FromResult(false)) { Epoch = observedEpoch };
            if (_completedFrame == currentKey
                || (_inFlightFrame is { } inFlight && inFlight.Key == currentKey && IsCurrent(inFlight.Epoch)))
                return new RecognitionUpdate(result, Task.FromResult(true)) { Epoch = observedEpoch };
        }

        if (!_sessionEpoch.TryAdvancePublication(observedEpoch, out var epoch))
            return new RecognitionUpdate(result, Task.FromResult(false)) { Epoch = epoch };

        if (!TryPrepareAndPreview(recognitionId, epoch, activeTarget, result, newText, cancellationToken,
                out var prepared, out var frameKey))
            return new RecognitionUpdate(result, Task.FromResult(false)) { Epoch = epoch };

        var completion = _publicationQueue.Enqueue(
            new QueuedPublicationItem(prepared, newText, frameKey),
            item => IsCurrent(item.Prepared.Epoch),
            cancellationToken);
        return new RecognitionUpdate(result, completion) { Epoch = epoch };
    }

    /// <summary>Waits for both local confirmation and the queued cloud publication.</summary>
    public async Task<WordRecognitionResult?> RecognizeChangedAndShowAsync(WindowTarget target, CancellationToken cancellationToken = default)
    {
        var update = await BeginChangedAndShowAsync(target, cancellationToken).ConfigureAwait(false);
        if (update is null) return null;
        await update.Completion.ConfigureAwait(false);
        return update.Result;
    }

    private async Task<bool> PublishQueuedAsync(
        QueuedPublicationItem queued,
        bool isDeferred,
        CancellationToken cancellationToken)
    {
        PreparedPublication prepared;
        RecognizedFrameKey frameKey;
        if (isDeferred)
        {
            if (!TryPrepareAndPreview(queued.Prepared.RecognitionId, queued.Prepared.Epoch, queued.Prepared.Target,
                    queued.Prepared.Result, queued.Text, cancellationToken, out prepared, out frameKey))
                return false;
        }
        else
        {
            prepared = queued.Prepared;
            frameKey = queued.FrameKey;
        }

        return await ExecutePreparedPublicationAsync(prepared, frameKey, cancellationToken).ConfigureAwait(false);
    }

    private async Task<WordRecognitionResult> RecognizeCoreAsync(
        Guid recognitionId,
        WindowTarget activeTarget,
        CancellationToken cancellationToken)
    {
        var regionPixels = ReadRegionPixels(activeTarget);
        var result = await _recognizer.RecognizeAsync(recognitionId, activeTarget, cancellationToken, regionPixels)
            .ConfigureAwait(false);
        if (_lineAuthenticityFilter is null || result.Lines.Count == 0)
            return result;

        var filteredLines = _lineAuthenticityFilter.Filter(result.Lines);
        return ReferenceEquals(filteredLines, result.Lines) ? result : result with { Lines = filteredLines };
    }

    /// <summary>Checks the current frame and reuses successful analysis without clearing its cache.</summary>
    public async Task<WordRecognitionResult> ResumeAndShowAsync(WindowTarget target, CancellationToken cancellationToken = default)
    {
        var activeTarget = ValidateTarget(target);
        if (_tracker is not null && !_tracker.Refresh().IsRenderable)
            throw new BusinessRuleValidationException(ErrorCodes.TargetWindowUnavailable,
                "The target window must be renderable before resuming reading.");
        var epoch = _sessionEpoch.Advance();
        _publicationQueue.CancelCurrentAndPending();
        ClearDeduplicationState();

        var recognitionId = Guid.NewGuid();
        var result = await RecognizeCoreAsync(recognitionId, activeTarget, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (!IsCurrent(epoch) || _publicationQueue.IsDisposed)
            return result;

        await PublishAsync(recognitionId, epoch, activeTarget, result, cancellationToken).ConfigureAwait(false);
        return result;
    }

    public void Suspend()
    {
        _sessionEpoch.Advance();
        ClearDeduplicationState();
        _publicationQueue.CancelCurrentAndPending();
        _publisher.Suspend();
    }

    public void Hide()
    {
        _sessionEpoch.Advance();
        ClearDeduplicationState();
        _publicationQueue.CancelCurrentAndPending();
        _publisher.Hide();
    }

    private async Task PublishAsync(
        Guid recognitionId,
        SessionEpochSnapshot epoch,
        WindowTarget activeTarget,
        WordRecognitionResult result,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var recognizedText = GetRecognizedText(result.Lines);
        if (!TryPrepareAndPreview(recognitionId, epoch, activeTarget, result, recognizedText, cancellationToken,
                out var prepared, out var frameKey))
            return;

        await ExecutePreparedPublicationAsync(prepared, frameKey, cancellationToken).ConfigureAwait(false);
    }

    private bool TryPrepareAndPreview(
        Guid recognitionId,
        SessionEpochSnapshot epoch,
        WindowTarget activeTarget,
        WordRecognitionResult result,
        string recognizedText,
        CancellationToken cancellationToken,
        out PreparedPublication prepared,
        out RecognizedFrameKey frameKey)
    {
        var stampBeforePrepare = CapturePreferenceStamp();
        prepared = _publisher.Prepare(recognitionId, epoch, activeTarget, result);
        frameKey = BuildPreparedFrameKey(recognizedText, prepared.Analysis, stampBeforePrepare);
        if (!TryBeginInFlight(frameKey, epoch, stampBeforePrepare))
            return false;

        // Always show the immediate preview before queuing background or synchronous final publication.
        _publisher.ShowPreview(prepared, cancellationToken);
        return true;
    }

    private async Task<bool> ExecutePreparedPublicationAsync(
        PreparedPublication prepared,
        RecognizedFrameKey frameKey,
        CancellationToken cancellationToken)
    {
        PhraseAnalysisOutcome? outcome = null;
        var completedNormally = false;
        try
        {
            outcome = await _publisher.AnalyzeAndPublishAsync(prepared, cancellationToken).ConfigureAwait(false);
            completedNormally = true;
            return IsCurrent(prepared.Epoch);
        }
        finally
        {
            FinalizeFrame(frameKey, prepared.Epoch, completedNormally ? outcome : null);
        }
    }

    private string CurrentExplanationLanguage => _explanationLanguage?.EffectiveLanguage ?? "English";

    private bool CurrentSentenceTranslationEnabled => _sentenceTranslation?.Enabled ?? true;

    private OcrOrientationMode CurrentOrientationMode => _ocrOrientation?.Current ?? OcrOrientationMode.Auto;

    private bool CurrentIsLocalDictionaryMode
        => _llmPreferences is not null
            && (!_llmPreferences.Enabled || (_settings is not null && !LlmConfiguration.Read(_settings).IsConfigured));

    private object CapturePreferenceStamp()
    {
        lock (_textStateGate)
            return _preferenceStamp;
    }

    private RecognizedFrameKey CaptureCurrentFrameKey(string text)
    {
        lock (_textStateGate)
        {
            return new RecognizedFrameKey(
                text,
                CurrentExplanationLanguage,
                CurrentSentenceTranslationEnabled,
                CurrentOrientationMode,
                CurrentIsLocalDictionaryMode,
                _preferenceStamp);
        }
    }

    private RecognizedFrameKey BuildPreparedFrameKey(string text, PhraseAnalysisPlan plan, object preferenceStamp)
        => new(text, plan.ExplanationLanguage, plan.IncludeSentenceTranslation, CurrentOrientationMode, plan.IsLocalDictionaryMode, preferenceStamp);

    private bool TryBeginInFlight(RecognizedFrameKey frameKey, SessionEpochSnapshot epoch, object stampBeforePrepare)
    {
        lock (_textStateGate)
        {
            if (_publicationQueue.IsDisposed || !IsCurrent(epoch))
                return false;
            _completedFrame = null;
            _inFlightFrame = ReferenceEquals(stampBeforePrepare, _preferenceStamp)
                ? new InFlightFrame(frameKey, epoch)
                : null;
            return true;
        }
    }

    private void ClearInFlight(SessionEpochSnapshot epoch)
    {
        lock (_textStateGate)
        {
            if (_inFlightFrame?.Epoch == epoch)
                _inFlightFrame = null;
        }
    }

    private void ClearDeduplicationState()
    {
        lock (_textStateGate)
        {
            _completedFrame = null;
            _inFlightFrame = null;
        }
    }

    private void FinalizeFrame(RecognizedFrameKey frameKey, SessionEpochSnapshot epoch, PhraseAnalysisOutcome? outcome)
    {
        lock (_textStateGate)
        {
            if (_inFlightFrame?.Epoch == epoch)
                _inFlightFrame = null;

            if (_publicationQueue.IsDisposed
                || outcome is null
                || outcome == PhraseAnalysisOutcome.Cancelled
                || !IsCurrent(epoch)
                || !ReferenceEquals(frameKey.PreferenceStamp, _preferenceStamp)
                || frameKey.ExplanationLanguage != CurrentExplanationLanguage
                || frameKey.SentenceTranslationEnabled != CurrentSentenceTranslationEnabled
                || frameKey.OrientationMode != CurrentOrientationMode
                || frameKey.IsLocalDictionaryMode != CurrentIsLocalDictionaryMode)
                return;

            _completedFrame = frameKey;
        }
    }

    private bool IsCurrent(SessionEpochSnapshot epoch) => _sessionEpoch.IsCurrent(epoch);

    private WindowTarget ValidateTarget(WindowTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (_tracker is null)
            return target;

        var current = _tracker.Current;
        if (current is null || current.Handle != target.Handle)
            throw new BusinessRuleValidationException(
                ErrorCodes.TargetWindowUnavailable,
                "The selected target window is not currently tracked.");

        var snapshot = _tracker.Refresh();
        if (!snapshot.IsCapturable)
            throw new BusinessRuleValidationException(
                ErrorCodes.TargetWindowUnavailable,
                "The target window must be visible and restored before recognition.");
        return snapshot.Target;
    }

    private static string GetRecognizedText(IReadOnlyList<OcrLine> lines)
        => string.Concat(lines.Select(line => line.Text));

    /// <summary>Reads the saved recognition region for <paramref name="target"/> and converts it to a window/frame pixel rect; null when unset or invalid (=> full window).</summary>
    private ScreenRect? ReadRegionPixels(WindowTarget target)
        => WindowRecognitionRegions.GetForWindow(_settings, target.Title)
            ?.ToPixelRect(target.Bounds.Width, target.Bounds.Height);
}

/// <summary>A confirmed local snapshot and its tracked publication; false completion means it was superseded.</summary>
public sealed record RecognitionUpdate(WordRecognitionResult Result, Task<bool> Completion)
{
    internal SessionEpochSnapshot Epoch { get; init; }
}
