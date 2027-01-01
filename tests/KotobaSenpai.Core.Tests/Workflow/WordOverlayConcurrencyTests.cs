using System.Globalization;
using KotobaSenpai.Core.Dictionary;
using KotobaSenpai.Core.Geometry;
using KotobaSenpai.Core.Localization;
using KotobaSenpai.Core.Ocr;
using KotobaSenpai.Core.Overlay;
using KotobaSenpai.Core.PhraseAnalysis;
using KotobaSenpai.Core.Settings;
using KotobaSenpai.Core.TargetWindow;
using KotobaSenpai.Core.Tokenization;
using KotobaSenpai.Core.WordGrouping;
using KotobaSenpai.Core.Workflow;

namespace KotobaSenpai.Core.Tests.Workflow;

public sealed class WordOverlayConcurrencyTests
{
    private static readonly WindowTarget Target = new(new WindowHandle((nint)42), "VN", new ScreenRect(0, 0, 800, 600));

    [Fact]
    public async Task Disposing_service_cancels_in_flight_and_queued_publications_cleanly()
    {
        var firstEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseAnalyzer = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var analyzer = new BlockingAnalyzer(firstEntered, releaseAnalyzer);
        var recognizer = new SequencedRecognizer("一文目。", "二文目。", "三文目。");
        var service = CreateService(recognizer, analyzer);

        var first = await service.BeginChangedAndShowAsync(Target);
        Assert.NotNull(first);
        await firstEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var second = await service.BeginChangedAndShowAsync(Target);
        var third = await service.BeginChangedAndShowAsync(Target);
        Assert.NotNull(second);
        Assert.NotNull(third);
        // The second queued item was superseded by the third before execution.
        Assert.False(await second.Completion.WaitAsync(TimeSpan.FromSeconds(5)));

        service.Dispose();
        releaseAnalyzer.TrySetResult();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await first.Completion.WaitAsync(TimeSpan.FromSeconds(5)));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await third.Completion.WaitAsync(TimeSpan.FromSeconds(5)));
        await service.DrainPublicationsAsync().WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task Hide_clears_last_recognized_text_even_during_concurrent_publication()
    {
        var firstEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var analyzer = new BlockingAnalyzer(firstEntered, releaseFirst);
        var recognizer = new SequencedRecognizer("同じ文。", "同じ文。");
        var overlay = new CountingOverlay();
        using var service = CreateService(recognizer, analyzer, overlay);

        var first = await service.BeginChangedAndShowAsync(Target);
        Assert.NotNull(first);
        await firstEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        service.Hide();
        releaseFirst.TrySetResult();
        await service.DrainPublicationsAsync().WaitAsync(TimeSpan.FromSeconds(5));

        var afterHide = await service.BeginChangedAndShowAsync(Target);
        Assert.NotNull(afterHide);
        Assert.True(await afterHide.Completion.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.True(overlay.ShowCount >= 2);
    }

    [Fact]
    public async Task BeginChangedAndShowAsync_publishes_preview_before_synchronous_warning_result()
    {
        var recognizer = new SequencedRecognizer("警告テスト。");
        var analyzer = new StaticResultAnalyzer(new PhraseAnalysisResult(
            PhraseAnalysisOutcome.NoKey, [], "Phrase analysis requires provider configuration."));
        var overlay = new RecordingOverlay();
        using var service = CreateService(recognizer, analyzer, overlay);

        var update = await service.BeginChangedAndShowAsync(Target);
        Assert.NotNull(update);
        Assert.True(await update.Completion.WaitAsync(TimeSpan.FromSeconds(5)));

        var sessions = overlay.Snapshot();
        Assert.Equal(2, sessions.Count);
        Assert.Null(sessions[0].PhraseWarning);
        Assert.False(string.IsNullOrWhiteSpace(sessions[1].PhraseWarning));
    }

    [Fact]
    public async Task BeginChangedAndShowAsync_publishes_preview_before_asynchronous_final_result()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<PhraseAnalysisResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var analyzer = new ControlledAnalyzer(entered, release);
        var recognizer = new SequencedRecognizer("非同期順序。");
        var overlay = new RecordingOverlay();
        using var service = CreateService(recognizer, analyzer, overlay);

        var update = await service.BeginChangedAndShowAsync(Target);
        Assert.NotNull(update);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var previewOnly = overlay.Snapshot();
        Assert.Single(previewOnly);
        Assert.Null(previewOnly[0].PhraseWarning);

        release.SetResult(new PhraseAnalysisResult(PhraseAnalysisOutcome.NoKey, [], "Missing API key."));
        Assert.True(await update.Completion.WaitAsync(TimeSpan.FromSeconds(5)));

        var sessions = overlay.Snapshot();
        Assert.Equal(2, sessions.Count);
        Assert.Null(sessions[0].PhraseWarning);
        Assert.False(string.IsNullOrWhiteSpace(sessions[1].PhraseWarning));
    }

    [Fact]
    public async Task BeginChangedAndShowAsync_cancellation_preserves_order_and_suppresses_final_publication()
    {
        using var preCanceled = new CancellationTokenSource();
        preCanceled.Cancel();
        var preOverlay = new RecordingOverlay();
        using var preService = CreateService(new SequencedRecognizer("事前取消。"), new InstantAnalyzer(), preOverlay);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            preService.BeginChangedAndShowAsync(Target, preCanceled.Token));
        Assert.Empty(preOverlay.Snapshot());

        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var blocker = new TaskCompletionSource<PhraseAnalysisResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var analyzer = new ControlledAnalyzer(entered, blocker);
        var overlay = new RecordingOverlay();
        using var cts = new CancellationTokenSource();
        using var service = CreateService(new SequencedRecognizer("途中取消。"), analyzer, overlay);

        var update = await service.BeginChangedAndShowAsync(Target, cts.Token);
        Assert.NotNull(update);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Single(overlay.Snapshot());

        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            update.Completion.WaitAsync(TimeSpan.FromSeconds(5)));
        await service.DrainPublicationsAsync().WaitAsync(TimeSpan.FromSeconds(5));

        var sessions = overlay.Snapshot();
        Assert.Single(sessions);
        Assert.Null(sessions[0].PhraseWarning);
    }

    [Fact]
    public async Task BeginChangedAndShowAsync_does_not_hold_queue_lock_while_publishing()
    {
        var recognizer = new SequencedRecognizer("ロック解放。");
        WordOverlayApplicationService? service = null;
        var analyzer = new ReentrantCallbackAnalyzer(() => Task.Run(() => service!.Hide()));
        var overlay = new RecordingOverlay();
        service = CreateService(recognizer, analyzer, overlay);
        using var lifetime = service;

        var update = await service.BeginChangedAndShowAsync(Target).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.NotNull(update);
        Assert.False(await update.Completion.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.True(overlay.HideCount >= 1);
    }

    [Fact]
    public async Task Concurrent_preference_invalidations_do_not_suppress_subsequent_identical_text()
    {
        var recognizer = new SequencedRecognizer("変更テスト。", "変更テスト。");
        var language = new MutableLanguagePreferences();
        var overlay = new CountingOverlay();
        using var service = CreateService(
            recognizer,
            new InstantAnalyzer(),
            overlay,
            new WordOverlayWorkflowOptions(ExplanationLanguage: language));

        var initial = await service.RecognizeChangedAndShowAsync(Target);
        Assert.NotNull(initial);
        var countAfterFirst = overlay.ShowCount;

        language.RaiseChanged();
        var replayed = await service.RecognizeChangedAndShowAsync(Target);
        Assert.NotNull(replayed);
        Assert.True(overlay.ShowCount > countAfterFirst);
    }

    [Fact]
    public async Task Preference_toggle_during_prepare_does_not_skip_next_recognition_of_identical_text()
    {
        var settings = new MemorySettings();
        settings.SetValue(SentenceTranslationPreferences.EnabledKey, "false");
        var preferences = new SentenceTranslationPreferences(settings);
        var recognizer = new SequencedRecognizer("同じ台詞。", "同じ台詞。");
        var analyzer = new RecordingRequestAnalyzer();
        var overlay = new RecordingOverlay();
        var tokenizer = new CharTokenizer();
        var segmenter = new SentenceSegmenter();
        var spanResolver = new IdentitySpanResolver();
        var orchestrator = new PhraseAnalysisOrchestrator(
            analyzer,
            segmenter,
            new SentenceTokenBuilder(tokenizer, spanResolver),
            sentenceTranslation: preferences);
        var groupCalls = 0;
        var grouping = new GroupingHook(
            new WordGroupingService(tokenizer, segmenter, spanResolver),
            () =>
            {
                if (Interlocked.Increment(ref groupCalls) == 1)
                    preferences.Enabled = true;
            });
        using var service = new WordOverlayApplicationService(
            recognizer,
            grouping,
            overlay,
            orchestrator,
            new WordOverlayWorkflowOptions(SentenceTranslation: preferences));

        await service.RecognizeChangedAndShowAsync(Target);
        await service.RecognizeChangedAndShowAsync(Target);

        Assert.True(preferences.Enabled);
        Assert.Equal(2, recognizer.CallCount);
        Assert.Equal([false, true], analyzer.TranslationFlags.ToArray());
    }

    [Fact]
    public async Task Cancelling_automatic_recognition_allows_identical_text_to_be_reanalyzed_when_reenabled()
    {
        var manualDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var analyzer = new PhaseControlledAnalyzer(async (_, token) =>
        {
            var call = Interlocked.Increment(ref calls);
            if (call == 1)
                return new PhraseAnalysisResult(PhraseAnalysisOutcome.Success, []);
            if (call == 2)
            {
                secondStarted.TrySetResult();
                await secondRelease.Task.WaitAsync(token).ConfigureAwait(false);
                return new PhraseAnalysisResult(PhraseAnalysisOutcome.Success, []);
            }
            return new PhraseAnalysisResult(PhraseAnalysisOutcome.Success, []);
        });

        var recognizer = new SequencedRecognizer("最初の台詞です。", "まったく別の新しい文章です。", "まったく別の新しい文章です。", "まったく別の新しい文章です。");
        var overlay = new RecordingOverlay();
        var settings = new MemorySettings();
        var auto = new FakeAutoRecognitionController();
        var tokenizer = new CharTokenizer();
        var segmenter = new SentenceSegmenter();
        var spanResolver = new IdentitySpanResolver();
        var orchestrator = new PhraseAnalysisOrchestrator(analyzer, segmenter, new SentenceTokenBuilder(tokenizer, spanResolver));
        using var service = new WordOverlayApplicationService(recognizer, new WordGroupingService(tokenizer, segmenter, spanResolver), overlay, orchestrator);
        using var controller = new RecognitionSessionController(service, settings, auto);
        var autoCompletions = 0;
        controller.Completed += (_, args) =>
        {
            if (args.IsAutomatic)
                Interlocked.Increment(ref autoCompletions);
            else
                manualDone.TrySetResult();
        };

        await controller.RecognizeAsync(Target);
        await manualDone.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var cancelledRun = auto.TriggerAsync();
        await secondStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        await controller.SetAutoRecognitionAsync(false, Target);
        secondRelease.TrySetResult();
        await cancelledRun.WaitAsync(TimeSpan.FromSeconds(5));
        await service.DrainPublicationsAsync().WaitAsync(TimeSpan.FromSeconds(5));

        await controller.SetAutoRecognitionAsync(true, Target);
        await auto.TriggerAsync().WaitAsync(TimeSpan.FromSeconds(5));
        await service.DrainPublicationsAsync().WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(3, calls);
        Assert.Equal(1, Volatile.Read(ref autoCompletions));
        var lastSession = overlay.Snapshot()[^1];
        Assert.NotNull(lastSession.UnderlineSegmentIds);
        Assert.NotEmpty(lastSession.UnderlineSegmentIds);

        // Once B finishes normally, another identical OCR result of B is deduplicated.
        await auto.TriggerAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(3, calls);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Hide_and_Suspend_cancel_in_flight_publication_token_and_unblock_next_publication(bool hide)
    {
        var firstEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstCancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var analyzer = new TokenObservingAnalyzer(firstEntered, firstCancelled, releaseFirst);
        var recognizer = new SequencedRecognizer("停止前。", "再開後。");
        var overlay = new RecordingOverlay();
        using var service = CreateService(recognizer, analyzer, overlay);

        var first = await service.BeginChangedAndShowAsync(Target);
        Assert.NotNull(first);
        await firstEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var countBeforeStop = overlay.Snapshot().Count;

        if (hide)
            service.Hide();
        else
            service.Suspend();

        await firstCancelled.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(await first.Completion.WaitAsync(TimeSpan.FromSeconds(5)));

        var second = await service.BeginChangedAndShowAsync(Target).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.NotNull(second);
        Assert.True(await second.Completion.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(countBeforeStop + 2, overlay.Snapshot().Count);
    }

    [Fact]
    public async Task StopAsync_drains_active_publication_worker_before_returning()
    {
        var manualDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var workerEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseWorker = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var workerExited = 0;
        var calls = 0;
        RecognitionSessionController? controller = null;

        var analyzer = new PhaseControlledAnalyzer(async (_, _) =>
        {
            var call = Interlocked.Increment(ref calls);
            if (call == 1)
                return new PhraseAnalysisResult(PhraseAnalysisOutcome.Success, []);

            // Simulate Stop() advancing the session epoch synchronously inside Enqueue->RunWorkerAsync
            // before BeginChangedAndShowAsync returns to RunAutomaticAsync, leaving CompleteAutomaticAsync untracked.
            controller!.Stop();
            workerEntered.TrySetResult();
            await releaseWorker.Task.ConfigureAwait(false);
            Interlocked.Exchange(ref workerExited, 1);
            return new PhraseAnalysisResult(PhraseAnalysisOutcome.Success, []);
        });

        var recognizer = new SequencedRecognizer("最初の台詞。", "停止中の台詞。");
        var overlay = new RecordingOverlay();
        var settings = new MemorySettings();
        var auto = new FakeAutoRecognitionController();
        var tokenizer = new CharTokenizer();
        var segmenter = new SentenceSegmenter();
        var spanResolver = new IdentitySpanResolver();
        var orchestrator = new PhraseAnalysisOrchestrator(analyzer, segmenter, new SentenceTokenBuilder(tokenizer, spanResolver));
        using var service = new WordOverlayApplicationService(
            recognizer, new WordGroupingService(tokenizer, segmenter, spanResolver), overlay, orchestrator);
        controller = new RecognitionSessionController(service, settings, auto);
        using var controllerLifetime = controller;
        controller.Completed += (_, args) =>
        {
            if (!args.IsAutomatic)
                manualDone.TrySetResult();
        };

        await controller.RecognizeAsync(Target);
        await manualDone.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var autoTask = auto.TriggerAsync();
        await workerEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await autoTask.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.False(service.DrainPublicationsAsync().IsCompleted, "Publication worker should still be blocked before StopAsync.");

        var stopTask = controller.StopAsync();
        try
        {
            Assert.False(stopTask.IsCompleted, "StopAsync must not return while the active publication worker is still running.");
        }
        finally
        {
            releaseWorker.TrySetResult();
        }

        await stopTask.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(1, Volatile.Read(ref workerExited));
        Assert.True(service.DrainPublicationsAsync().IsCompleted);
    }

    [Fact]
    public async Task Preference_changes_during_in_flight_publication_never_commit_stale_frame()
    {
        var settings = new MemorySettings();
        settings.SetValue(SentenceTranslationPreferences.EnabledKey, "true");
        settings.SetValue(OcrOrientationSettings.OrientationKey, OcrOrientationMode.Horizontal.ToString());
        var language = new MutableLanguagePreferences();
        var translation = new SentenceTranslationPreferences(settings);
        var orientation = new OcrOrientationPreferences(settings);

        // Sub-case 1: Orientation and sentence translation toggles (do not advance epoch) during in-flight analysis.
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var recordedFlags = new List<bool>();
        var analyzer = new PhaseControlledAnalyzer(async (request, _) =>
        {
            int count;
            lock (recordedFlags)
            {
                recordedFlags.Add(request.IncludeSentenceTranslation);
                count = recordedFlags.Count;
            }
            if (count == 1)
            {
                entered.TrySetResult();
                await release.Task.ConfigureAwait(false);
            }
            return new PhraseAnalysisResult(PhraseAnalysisOutcome.Success, []);
        });

        var tokenizer = new CharTokenizer();
        var segmenter = new SentenceSegmenter();
        var spanResolver = new IdentitySpanResolver();
        var orchestrator = new PhraseAnalysisOrchestrator(
            analyzer, segmenter, new SentenceTokenBuilder(tokenizer, spanResolver), sentenceTranslation: translation);
        var recognizer = new SequencedRecognizer("設定変更テスト。", "設定変更テスト。", "設定変更テスト。");
        var overlay = new RecordingOverlay();
        using var service = new WordOverlayApplicationService(
            recognizer,
            new WordGroupingService(tokenizer, segmenter, spanResolver),
            overlay,
            orchestrator,
            new WordOverlayWorkflowOptions(
                ExplanationLanguage: language,
                SentenceTranslation: translation,
                OcrOrientation: orientation));

        var first = await service.BeginChangedAndShowAsync(Target);
        Assert.NotNull(first);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        orientation.Current = OcrOrientationMode.Vertical;
        translation.Enabled = false;
        release.TrySetResult();
        Assert.True(await first.Completion.WaitAsync(TimeSpan.FromSeconds(5)));

        // The stale first frame must not have committed to _completedFrame, so identical text re-runs with updated preferences.
        var second = await service.BeginChangedAndShowAsync(Target);
        Assert.NotNull(second);
        Assert.True(await second.Completion.WaitAsync(TimeSpan.FromSeconds(5)));

        // Sub-case 2: Explanation language change clears cache and invalidates in-flight/completed state.
        var languageEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var languageRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondCalls = 0;
        var languageAnalyzer = new PhaseControlledAnalyzer(async (_, _) =>
        {
            if (Interlocked.Increment(ref secondCalls) == 1)
            {
                languageEntered.TrySetResult();
                await languageRelease.Task.ConfigureAwait(false);
            }
            return new PhraseAnalysisResult(PhraseAnalysisOutcome.Success, []);
        });
        var langOrchestrator = new PhraseAnalysisOrchestrator(
            languageAnalyzer, segmenter, new SentenceTokenBuilder(tokenizer, spanResolver), sentenceTranslation: translation);
        var langOverlay = new RecordingOverlay();
        using var langService = new WordOverlayApplicationService(
            new SequencedRecognizer("言語切替。", "言語切替。"),
            new WordGroupingService(tokenizer, segmenter, spanResolver),
            langOverlay,
            langOrchestrator,
            new WordOverlayWorkflowOptions(
                ExplanationLanguage: language,
                SentenceTranslation: translation,
                OcrOrientation: orientation));

        var langFirst = await langService.BeginChangedAndShowAsync(Target);
        Assert.NotNull(langFirst);
        await languageEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var overlayCountBeforeLangChange = langOverlay.Snapshot().Count;

        language.EffectiveLanguage = "Chinese";
        language.RaiseChanged();
        languageRelease.TrySetResult();
        await langFirst.Completion.WaitAsync(TimeSpan.FromSeconds(5));
        await langService.DrainPublicationsAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(overlayCountBeforeLangChange, langOverlay.Snapshot().Count);

        var langSecond = await langService.BeginChangedAndShowAsync(Target);
        Assert.NotNull(langSecond);
        Assert.True(await langSecond.Completion.WaitAsync(TimeSpan.FromSeconds(5)));

        lock (recordedFlags)
            Assert.Equal([true, false], recordedFlags.ToArray());
        Assert.Equal(2, secondCalls);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Deferred_queue_item_does_not_paint_preview_when_hide_or_suspend_runs_during_handoff(bool hide)
    {
        // Case A: Hide/Suspend runs while item A is blocked and item B is queued as deferred.
        var firstEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var analyzer = new BlockingAnalyzer(firstEntered, releaseFirst);
        var recognizer = new SequencedRecognizer("先行フレーム。", "待機フレーム。", "待機フレーム。");
        var overlay = new RecordingOverlay();
        using var service = CreateService(recognizer, analyzer, overlay);

        var first = await service.BeginChangedAndShowAsync(Target);
        Assert.NotNull(first);
        await firstEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var deferred = await service.BeginChangedAndShowAsync(Target);
        Assert.NotNull(deferred);
        var countBeforeStop = overlay.Snapshot().Count;

        if (hide)
            service.Hide();
        else
            service.Suspend();

        releaseFirst.TrySetResult();
        Assert.False(await deferred.Completion.WaitAsync(TimeSpan.FromSeconds(5)));
        await service.DrainPublicationsAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(countBeforeStop, overlay.Snapshot().Count);

        // Identical text after Hide/Suspend must not be suppressed by deduplication.
        var afterStop = await service.BeginChangedAndShowAsync(Target);
        Assert.NotNull(afterStop);
        Assert.True(await afterStop.Completion.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(countBeforeStop + 2, overlay.Snapshot().Count);

        // Case B: Hide/Suspend fires inside deferred re-preparation right before ShowPreview.
        var handoffFirstEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handoffReleaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handoffOverlay = new RecordingOverlay();
        var groupCalls = 0;
        var countBeforeHandoffStop = 0;
        WordOverlayApplicationService? handoffService = null;
        var tokenizer = new CharTokenizer();
        var segmenter = new SentenceSegmenter();
        var spanResolver = new IdentitySpanResolver();
        var grouping = new GroupingHook(
            new WordGroupingService(tokenizer, segmenter, spanResolver),
            () =>
            {
                // Call 1: initial prepare for A. Call 2: initial prepare for B. Call 3: deferred re-prepare for B.
                if (Interlocked.Increment(ref groupCalls) == 3)
                {
                    countBeforeHandoffStop = handoffOverlay.Snapshot().Count;
                    if (hide)
                        handoffService!.Hide();
                    else
                        handoffService!.Suspend();
                }
            });
        var orchestrator = new PhraseAnalysisOrchestrator(
            new BlockingAnalyzer(handoffFirstEntered, handoffReleaseFirst),
            segmenter,
            new SentenceTokenBuilder(tokenizer, spanResolver));
        handoffService = new WordOverlayApplicationService(
            new SequencedRecognizer("先頭。", "遅延。"),
            grouping,
            handoffOverlay,
            orchestrator);
        using var handoffLifetime = handoffService;

        var handoffFirst = await handoffService.BeginChangedAndShowAsync(Target);
        Assert.NotNull(handoffFirst);
        await handoffFirstEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var handoffDeferred = await handoffService.BeginChangedAndShowAsync(Target);
        Assert.NotNull(handoffDeferred);
        handoffReleaseFirst.TrySetResult();

        Assert.False(await handoffDeferred.Completion.WaitAsync(TimeSpan.FromSeconds(5)));
        await handoffService.DrainPublicationsAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(3, Volatile.Read(ref groupCalls));
        Assert.Equal(countBeforeHandoffStop, handoffOverlay.Snapshot().Count);
    }

    private static WordOverlayApplicationService CreateService(
        IWindowWordRecognizer recognizer,
        ILlmPhraseAnalyzer analyzer,
        IOverlayRenderer? overlay = null,
        WordOverlayWorkflowOptions? options = null)
    {
        var tokenizer = new CharTokenizer();
        var segmenter = new SentenceSegmenter();
        var spanResolver = new IdentitySpanResolver();
        var orchestrator = new PhraseAnalysisOrchestrator(analyzer, segmenter, new SentenceTokenBuilder(tokenizer, spanResolver));
        return new WordOverlayApplicationService(
            recognizer,
            new WordGroupingService(tokenizer, segmenter, spanResolver),
            overlay ?? new CountingOverlay(),
            orchestrator,
            options);
    }

    private sealed class SequencedRecognizer(params string[] sentences) : IWindowWordRecognizer
    {
        private int _index;

        public int CallCount => Volatile.Read(ref _index);

        public Task<WordRecognitionResult> RecognizeAsync(
            Guid recognitionId,
            WindowTarget target,
            CancellationToken cancellationToken = default,
            ScreenRect? region = null)
        {
            var i = Math.Min(Interlocked.Increment(ref _index) - 1, sentences.Length - 1);
            var text = sentences[i];
            var words = text.Select((ch, idx) => new OcrWord(ch.ToString(), new ScreenRect(idx * 10, 0, 10, 20))).ToArray();
            return Task.FromResult(new WordRecognitionResult(800, 600, [new OcrLine(words)]));
        }
    }

    private sealed class BlockingAnalyzer(TaskCompletionSource entered, TaskCompletionSource release) : ILlmPhraseAnalyzer
    {
        private int _calls;

        public async Task<PhraseAnalysisResult> AnalyzeAsync(
            PhraseAnalysisRequest request,
            CancellationToken cancellationToken = default)
        {
            if (Interlocked.Increment(ref _calls) == 1)
            {
                entered.TrySetResult();
                await release.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
            cancellationToken.ThrowIfCancellationRequested();
            return new PhraseAnalysisResult(PhraseAnalysisOutcome.Success, []);
        }
    }

    private sealed class InstantAnalyzer : ILlmPhraseAnalyzer
    {
        public Task<PhraseAnalysisResult> AnalyzeAsync(PhraseAnalysisRequest request, CancellationToken cancellationToken = default)
            => Task.FromResult(new PhraseAnalysisResult(PhraseAnalysisOutcome.Success, []));
    }

    private sealed class StaticResultAnalyzer(PhraseAnalysisResult result) : ILlmPhraseAnalyzer
    {
        public Task<PhraseAnalysisResult> AnalyzeAsync(PhraseAnalysisRequest request, CancellationToken cancellationToken = default)
            => Task.FromResult(result);
    }

    private sealed class ControlledAnalyzer(
        TaskCompletionSource entered,
        TaskCompletionSource<PhraseAnalysisResult> release) : ILlmPhraseAnalyzer
    {
        public async Task<PhraseAnalysisResult> AnalyzeAsync(
            PhraseAnalysisRequest request,
            CancellationToken cancellationToken = default)
        {
            entered.TrySetResult();
            return await release.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private sealed class ReentrantCallbackAnalyzer(Func<Task> callback) : ILlmPhraseAnalyzer
    {
        public async Task<PhraseAnalysisResult> AnalyzeAsync(
            PhraseAnalysisRequest request,
            CancellationToken cancellationToken = default)
        {
            await callback().ConfigureAwait(false);
            return new PhraseAnalysisResult(PhraseAnalysisOutcome.Success, []);
        }
    }

    private sealed class RecordingOverlay : IOverlayRenderer
    {
        private readonly object _gate = new();
        private readonly List<WordOverlaySession> _sessions = [];
        private int _hideCount;

        public int HideCount => Volatile.Read(ref _hideCount);

        public IReadOnlyList<WordOverlaySession> Snapshot()
        {
            lock (_gate)
                return _sessions.ToArray();
        }

        public void Show(WordOverlaySession session, Func<bool>? canRender = null)
        {
            if (canRender?.Invoke() == false)
                return;
            lock (_gate)
                _sessions.Add(session);
        }

        public void Hide() => Interlocked.Increment(ref _hideCount);

        public void Suspend() { }
    }

    private sealed class CountingOverlay : IOverlayRenderer
    {
        private int _showCount;
        public int ShowCount => Volatile.Read(ref _showCount);

        public void Show(WordOverlaySession session, Func<bool>? canRender = null)
        {
            if (canRender?.Invoke() != false)
                Interlocked.Increment(ref _showCount);
        }

        public void Hide() { }
        public void Suspend() { }
    }

    private sealed class MutableLanguagePreferences : IExplanationLanguagePreferences
    {
        public string? CustomLanguage => null;
        public string EffectiveLanguage { get; set; } = "English";
        public event EventHandler? EffectiveLanguageChanged;
        public void RaiseChanged() => EffectiveLanguageChanged?.Invoke(this, EventArgs.Empty);
        public bool TrySave(string? language) => true;
    }

    private sealed class CharTokenizer : ITokenizer
    {
        public IReadOnlyList<Token> Tokenize(string? text)
        {
            if (string.IsNullOrEmpty(text)) return [];
            var tokens = new List<Token>(text.Length);
            for (var i = 0; i < text.Length; i++)
            {
                var surface = text[i].ToString();
                tokens.Add(new Token(surface, surface, surface, surface, surface, surface,
                    new PartsOfSpeech("名詞", "", "", ""), "", "", "", i));
            }
            return tokens;
        }
    }

    private sealed class IdentitySpanResolver : ITokenSpanResolver
    {
        public IReadOnlyList<LookupSpan> Resolve(IReadOnlyList<Token> tokens)
            => tokens.Select(token => new LookupSpan([token], token.Surface, [])).ToArray();
    }

    private sealed class MemorySettings : ISettingsService
    {
        private readonly Dictionary<string, string?> _values = new(StringComparer.Ordinal);
        public string? GetValue(string key) => _values.GetValueOrDefault(key);
        public void SetValue(string key, string? value)
        {
            if (value is null) _values.Remove(key);
            else _values[key] = value;
        }
        public IReadOnlyDictionary<string, string?> GetSnapshot(IEnumerable<string> keys)
            => keys.Distinct(StringComparer.Ordinal).ToDictionary(key => key, GetValue, StringComparer.Ordinal);
        public bool TryUpdate(IReadOnlyDictionary<string, string?> expected, IReadOnlyDictionary<string, string?> changes)
        {
            foreach (var pair in expected)
                if (!string.Equals(GetValue(pair.Key), pair.Value, StringComparison.Ordinal))
                    return false;
            foreach (var pair in changes)
                SetValue(pair.Key, pair.Value);
            return true;
        }
    }

    private sealed class GroupingHook(IOcrWordGroupingService inner, Action beforeGroup) : IOcrWordGroupingService
    {
        public IReadOnlyList<GroupedWord> Group(IReadOnlyList<OcrLine> lines, IReadOnlyList<SentenceSegment>? segments = null)
        {
            beforeGroup();
            return inner.Group(lines, segments);
        }

        public IReadOnlyList<GroupedWord> Group(IReadOnlyList<KotobaSenpai.Core.TextAnalysis.AnalyzedSegment> segments)
        {
            beforeGroup();
            return inner.Group(segments);
        }
    }

    private sealed class RecordingRequestAnalyzer : ILlmPhraseAnalyzer
    {
        private readonly object _gate = new();
        private readonly List<bool> _translationFlags = [];
        public IReadOnlyList<bool> TranslationFlags
        {
            get { lock (_gate) return _translationFlags.ToArray(); }
        }

        public Task<PhraseAnalysisResult> AnalyzeAsync(PhraseAnalysisRequest request, CancellationToken cancellationToken = default)
        {
            lock (_gate)
                _translationFlags.Add(request.IncludeSentenceTranslation);
            return Task.FromResult(new PhraseAnalysisResult(PhraseAnalysisOutcome.Success, []));
        }
    }

    private sealed class PhaseControlledAnalyzer(Func<PhraseAnalysisRequest, CancellationToken, Task<PhraseAnalysisResult>> handler) : ILlmPhraseAnalyzer
    {
        public Task<PhraseAnalysisResult> AnalyzeAsync(PhraseAnalysisRequest request, CancellationToken cancellationToken = default)
            => handler(request, cancellationToken);
    }

    private sealed class TokenObservingAnalyzer(
        TaskCompletionSource firstEntered,
        TaskCompletionSource firstCancelled,
        TaskCompletionSource releaseFirst) : ILlmPhraseAnalyzer
    {
        private int _calls;

        public async Task<PhraseAnalysisResult> AnalyzeAsync(PhraseAnalysisRequest request, CancellationToken cancellationToken = default)
        {
            if (Interlocked.Increment(ref _calls) == 1)
            {
                using var registration = cancellationToken.Register(() => firstCancelled.TrySetResult());
                firstEntered.TrySetResult();
                await releaseFirst.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
            cancellationToken.ThrowIfCancellationRequested();
            return new PhraseAnalysisResult(PhraseAnalysisOutcome.Success, []);
        }
    }

    private sealed class FakeAutoRecognitionController : IAutoRecognitionController
    {
        private Func<CancellationToken, Task>? _onChange;
        public bool IsRunning => _onChange is not null;
        public void Start(WindowTarget target, Func<CancellationToken, Task>? onChange = null) => _onChange = onChange;
        public void Stop() => _onChange = null;
        public Task TriggerAsync() => _onChange?.Invoke(CancellationToken.None) ?? Task.CompletedTask;
        public void Dispose() => Stop();
    }
}
