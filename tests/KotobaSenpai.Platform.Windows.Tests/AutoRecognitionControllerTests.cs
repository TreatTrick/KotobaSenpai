using KotobaSenpai.Core.Threading;
using KotobaSenpai.Core.Geometry;
using KotobaSenpai.Core.Logging;
using KotobaSenpai.Core.Settings;
using KotobaSenpai.Core.TargetWindow;
using KotobaSenpai.Platform.Windows.AutoRecognition;
using KotobaSenpai.Platform.Windows.Capture;

namespace KotobaSenpai.Platform.Windows.Tests;

public sealed class AutoRecognitionControllerTests
{
    [Fact]
    public void Timer_posts_are_coalesced_and_stopped_generations_cannot_sample_a_restarted_run()
    {
        var target = new WindowTarget(new WindowHandle((nint)42), "Target", new ScreenRect(0, 0, 2, 1));
        var capture = new SequencedCapture(new CapturedFrame(2, 1, new byte[8]));
        var thread = new InlineUiThread();
        using var controller = new AutoRecognitionController(capture, new FakeTracker(target), new FakeSettings(), thread);
        controller.Start(target);
        controller.SchedulePoll();
        controller.SchedulePoll();
        Assert.Equal(1, thread.PendingCount);

        controller.Stop();
        controller.Start(target);
        thread.RunPosted();
        Assert.Equal(0, capture.CallCount);

        controller.SchedulePoll();
        thread.RunPosted();
        Assert.Equal(1, capture.CallCount);
        controller.Dispose();
        controller.Stop();
        controller.SchedulePoll();
        Assert.Equal(0, thread.PendingCount);
    }

    [Fact]
    public async Task Small_typewriter_changes_accumulate_against_the_last_OCR_trigger()
    {
        var target = new WindowTarget(new WindowHandle((nint)42), "Target", new ScreenRect(0, 0, 200, 1));
        var oneCharacter = new byte[800];
        oneCharacter[0] = 255;
        var twoCharacters = (byte[])oneCharacter.Clone();
        twoCharacters[4] = 255;
        var capture = new SequencedCapture(new CapturedFrame(200, 1, new byte[800]),
            new CapturedFrame(200, 1, oneCharacter), new CapturedFrame(200, 1, twoCharacters));
        using var controller = new AutoRecognitionController(capture, new FakeTracker(target), new FakeSettings(), new InlineUiThread());
        var changes = 0;
        controller.Start(target, _ => { changes++; return Task.CompletedTask; });

        await controller.PollOnceAsync();
        await controller.PollOnceAsync();
        Assert.Equal(0, changes);
        await controller.PollOnceAsync();
        await controller.PollOnceAsync();

        Assert.Equal(1, changes);
    }

    [Fact]
    public async Task Stopping_during_capture_cancels_the_run_and_discards_its_late_sample()
    {
        var target = new WindowTarget(new WindowHandle((nint)42), "Target", new ScreenRect(0, 0, 2, 1));
        var capture = new DeferredCapture();
        var controller = new AutoRecognitionController(capture, new FakeTracker(target), new FakeSettings(), new InlineUiThread());
        var changes = 0;
        controller.Start(target, _ => { changes++; return Task.CompletedTask; });
        var pending = controller.PollOnceAsync();
        await controller.PollOnceAsync();
        Assert.Equal(1, capture.CallCount);
        controller.Stop();
        controller.Dispose();
        Assert.True(capture.CancellationToken.IsCancellationRequested);
        capture.Completion.SetResult(new CapturedFrame(2, 1, new byte[8]));
        await pending;
        Assert.False(controller.IsRunning);
        Assert.Equal(0, changes);
    }

    [Theory]
    [InlineData("generation")]
    [InlineData("region")]
    [InlineData("size")]
    [InlineData("unavailable")]
    [InlineData("failure")]
    public async Task Incompatible_samples_rebuild_the_baseline_without_recognizing(string change)
    {
        var target = new WindowTarget(new WindowHandle((nint)42), "Target", new ScreenRect(0, 0, 2, 1));
        var tracker = new FakeTracker(target);
        var settings = new FakeSettings();
        var capture = new SequencedCapture(new CapturedFrame(2, 1, new byte[8]),
            new CapturedFrame(2, 1, Enumerable.Repeat((byte)255, 8).ToArray(), change == "generation" ? 1 : 0));
        using var controller = new AutoRecognitionController(capture, tracker, settings, new InlineUiThread());
        var changes = 0;
        controller.Start(target, _ => { changes++; return Task.CompletedTask; });
        await controller.PollOnceAsync();
        if (change == "region")
            WindowRecognitionRegions.SaveForWindow(settings, target.Title, new RecognitionRegion(0, 0, 0.5, 1));
        if (change == "size") tracker.Target = new WindowTarget(target.Handle, target.Title, new ScreenRect(0, 0, 4, 1));
        if (change == "unavailable")
        {
            tracker.IsCapturable = false;
            await controller.PollOnceAsync();
            tracker.IsCapturable = true;
        }
        if (change == "failure")
        {
            capture.FailNext = true;
            await controller.PollOnceAsync();
        }
        await controller.PollOnceAsync();
        await controller.PollOnceAsync();
        Assert.Equal(0, changes);
    }

    [Fact]
    public async Task Region_saved_for_another_window_does_not_invalidate_baseline_or_crop_target()
    {
        var target = new WindowTarget(new WindowHandle((nint)42), "Target Window", new ScreenRect(0, 0, 2, 1));
        var tracker = new FakeTracker(target);
        var settings = new FakeSettings();
        var capture = new SequencedCapture(
            new CapturedFrame(2, 1, new byte[8]),
            new CapturedFrame(2, 1, new byte[] { 255, 0, 0, 255, 0, 0, 0, 255 }));
        using var controller = new AutoRecognitionController(capture, tracker, settings, new InlineUiThread());
        var changes = 0;
        controller.Start(target, _ => { changes++; return Task.CompletedTask; });

        await controller.PollOnceAsync();
        WindowRecognitionRegions.SaveForWindow(settings, "Other Window", new RecognitionRegion(0.5, 0, 0.5, 1));
        await controller.PollOnceAsync();

        // Only the left pixel changed, which would be ignored if "Other Window"'s right-half region leaked in.
        Assert.Equal(1, changes);
    }

    [Fact]
    public async Task Occlusion_keeps_the_baseline_and_static_frames_do_not_repeat_recognition()
    {
        var target = new WindowTarget(new WindowHandle((nint)42), "Target", new ScreenRect(0, 0, 2, 1));
        var tracker = new FakeTracker(target);
        var capture = new SequencedCapture(new CapturedFrame(2, 1, new byte[8]),
            new CapturedFrame(2, 1, Enumerable.Repeat((byte)255, 8).ToArray()));
        using var controller = new AutoRecognitionController(capture, tracker, new FakeSettings(), new InlineUiThread());
        var changes = 0;
        controller.Start(target, _ => { changes++; return Task.CompletedTask; });
        await controller.PollOnceAsync();
        tracker.IsOccluded = true;
        await controller.PollOnceAsync();
        await controller.PollOnceAsync();
        controller.Stop();
        await controller.PollOnceAsync();
        Assert.Equal(1, changes);
        Assert.Equal(3, capture.CallCount);
    }

    [Fact]
    public async Task Skips_unavailable_targets_and_triggers_after_a_changed_frame()
    {
        var target = new WindowTarget(new WindowHandle((nint)42), "Target", new ScreenRect(0, 0, 2, 1));
        var tracker = new FakeTracker(target);
        var capture = new SequencedCapture(
            new CapturedFrame(2, 1, new byte[8]),
            new CapturedFrame(2, 1, new byte[] { 255, 0, 0, 255, 0, 0, 0, 255 }));
        var settings = new FakeSettings();
        var controller = new AutoRecognitionController(
            capture,
            tracker,
            settings,
            uiThread: new InlineUiThread());
        var callbackCount = 0;
        controller.Start(target, _ =>
        {
            callbackCount++;
            return Task.CompletedTask;
        });

        tracker.IsCapturable = false;
        await controller.PollOnceAsync();
        Assert.Equal(0, capture.CallCount);

        tracker.IsCapturable = true;
        await controller.PollOnceAsync();
        await controller.PollOnceAsync();

        Assert.Equal(2, capture.CallCount);
        Assert.Equal(1, callbackCount);
        controller.Dispose();
    }

    [Fact]
    public async Task Post_stabilization_confirmation_advances_the_baseline_without_a_second_ocr_cycle()
    {
        var target = new WindowTarget(new WindowHandle((nint)42), "Target", new ScreenRect(0, 0, 2, 1));
        var trigger = Filled(255);
        var settled = Filled(128);
        var later = Filled(200);
        // The trigger frame still shows a half-typed line; the confirmation settles on a different frame.
        var capture = new SequencedCapture(Blank(), trigger, settled, later);
        using var confirmedFrame = new LatestRecognizedFrame();
        using var controller = new AutoRecognitionController(capture, new FakeTracker(target), new FakeSettings(),
            new InlineUiThread(), latestRecognizedFrame: confirmedFrame);
        var changes = 0;
        controller.Start(target, _ =>
        {
            changes++;
            confirmedFrame.Record(target.Handle.Value, null, 2, 1, settled);
            return Task.CompletedTask;
        });

        await controller.PollOnceAsync();
        await controller.PollOnceAsync();
        Assert.Equal(1, changes);

        // The settled screen was already recognized, so polling it again must not start a second OCR cycle.
        await controller.PollOnceAsync();
        Assert.Equal(1, changes);

        // A genuinely new frame still triggers.
        await controller.PollOnceAsync();
        Assert.Equal(2, changes);
    }

    [Fact]
    public async Task A_confirmation_that_recognized_nothing_keeps_the_trigger_frame_baseline()
    {
        var target = new WindowTarget(new WindowHandle((nint)42), "Target", new ScreenRect(0, 0, 2, 1));
        var trigger = Filled(255);
        var settled = Filled(128);
        var capture = new SequencedCapture(Blank(), trigger, settled);
        using var confirmedFrame = new LatestRecognizedFrame();
        using var controller = new AutoRecognitionController(capture, new FakeTracker(target), new FakeSettings(),
            new InlineUiThread(), latestRecognizedFrame: confirmedFrame);
        var changes = 0;
        controller.Start(target, _ =>
        {
            changes++;
            return Task.CompletedTask;
        });

        await controller.PollOnceAsync();
        await controller.PollOnceAsync();
        Assert.Equal(1, changes);

        // No recognition advanced the sequence, so the trigger frame stays the baseline and the settled frame differs.
        await controller.PollOnceAsync();
        Assert.Equal(2, changes);
    }

    [Theory]
    [InlineData("handle")]
    [InlineData("crop")]
    [InlineData("client-size")]
    [InlineData("frame-size")]
    [InlineData("generation")]
    public async Task An_incompatible_confirmed_frame_never_advances_the_baseline(string mismatch)
    {
        var target = new WindowTarget(new WindowHandle((nint)42), "Target", new ScreenRect(0, 0, 2, 1));
        var trigger = Filled(255);
        var settled = Filled(128);
        var capture = new SequencedCapture(Blank(), trigger, settled, settled);
        using var confirmedFrame = new LatestRecognizedFrame();
        using var controller = new AutoRecognitionController(capture, new FakeTracker(target), new FakeSettings(),
            new InlineUiThread(), latestRecognizedFrame: confirmedFrame);
        var changes = 0;
        controller.Start(target, _ =>
        {
            changes++;
            confirmedFrame.Record(
                mismatch == "handle" ? (nint)43 : target.Handle.Value,
                mismatch == "crop" ? new ScreenRect(0, 0, 1, 1) : null,
                mismatch == "client-size" ? 3 : 2,
                1,
                mismatch switch
                {
                    "frame-size" => new CapturedFrame(4, 1, new byte[16]),
                    "generation" => new CapturedFrame(2, 1, Filled(128).Bgra32.ToArray(), 5),
                    _ => settled,
                });
            return Task.CompletedTask;
        });

        await controller.PollOnceAsync();
        await controller.PollOnceAsync();
        Assert.Equal(1, changes);

        // The baseline stayed on the trigger frame, so the settled frame still differs from it.
        await controller.PollOnceAsync();
        Assert.Equal(2, changes);
    }

    [Fact]
    public async Task A_failed_confirmation_clears_the_baseline_instead_of_syncing_a_frame()
    {
        var target = new WindowTarget(new WindowHandle((nint)42), "Target", new ScreenRect(0, 0, 2, 1));
        var settled = Filled(128);
        var capture = new SequencedCapture(Blank(), Filled(255), Filled(200));
        using var confirmedFrame = new LatestRecognizedFrame();
        using var controller = new AutoRecognitionController(capture, new FakeTracker(target), new FakeSettings(),
            new InlineUiThread(), latestRecognizedFrame: confirmedFrame);
        var changes = 0;
        controller.Start(target, _ =>
        {
            changes++;
            confirmedFrame.Record(target.Handle.Value, null, 2, 1, settled);
            throw new InvalidOperationException("OCR failed.");
        });

        await controller.PollOnceAsync();
        await controller.PollOnceAsync();
        Assert.Equal(1, changes);

        // The baseline was cleared, so the next arbitrary frame only establishes a new one.
        await controller.PollOnceAsync();
        Assert.Equal(1, changes);
    }

    [Fact]
    public async Task A_cancelled_confirmation_clears_the_baseline_instead_of_syncing_a_frame()
    {
        var target = new WindowTarget(new WindowHandle((nint)42), "Target", new ScreenRect(0, 0, 2, 1));
        var settled = Filled(128);
        var capture = new SequencedCapture(Blank(), Filled(255), Filled(200));
        using var confirmedFrame = new LatestRecognizedFrame();
        using var controller = new AutoRecognitionController(capture, new FakeTracker(target), new FakeSettings(),
            new InlineUiThread(), latestRecognizedFrame: confirmedFrame);
        var changes = 0;
        controller.Start(target, _ =>
        {
            changes++;
            confirmedFrame.Record(target.Handle.Value, null, 2, 1, settled);
            throw new OperationCanceledException();
        });

        await controller.PollOnceAsync();
        await controller.PollOnceAsync();
        Assert.Equal(1, changes);

        await controller.PollOnceAsync();
        Assert.Equal(1, changes);
    }

    [Fact]
    public async Task Stopping_while_awaiting_the_confirmation_skips_the_baseline_sync()
    {
        var target = new WindowTarget(new WindowHandle((nint)42), "Target", new ScreenRect(0, 0, 2, 1));
        var settled = Filled(128);
        var capture = new SequencedCapture(Blank(), Filled(255), Filled(200));
        using var confirmedFrame = new LatestRecognizedFrame();
        using var controller = new AutoRecognitionController(capture, new FakeTracker(target), new FakeSettings(),
            new InlineUiThread(), latestRecognizedFrame: confirmedFrame);
        var changes = 0;
        controller.Start(target, _ =>
        {
            changes++;
            confirmedFrame.Record(target.Handle.Value, null, 2, 1, settled);
            controller.Stop();
            return Task.CompletedTask;
        });

        await controller.PollOnceAsync();
        await controller.PollOnceAsync();
        Assert.Equal(1, changes);
        Assert.False(controller.IsRunning);

        // A restarted run establishes its own baseline instead of adopting the stopped run's frame.
        controller.Start(target);
        await controller.PollOnceAsync();
        Assert.Equal(1, changes);
    }

    [Fact]
    public async Task A_swallowed_failure_that_cleared_the_latest_frame_keeps_the_trigger_frame_baseline()
    {
        var target = new WindowTarget(new WindowHandle((nint)42), "Target", new ScreenRect(0, 0, 2, 1));
        var trigger = Filled(255);
        var settled = Filled(128);
        var capture = new SequencedCapture(Blank(), trigger, settled);
        using var confirmedFrame = new LatestRecognizedFrame();
        using var controller = new AutoRecognitionController(capture, new FakeTracker(target), new FakeSettings(),
            new InlineUiThread(), latestRecognizedFrame: confirmedFrame);
        var changes = 0;
        controller.Start(target, _ =>
        {
            changes++;
            // Sample 1 recorded a frame, then sample 2 failed and cleared LatestRecognizedFrame before returning normally
            // (matching RecognitionSessionController.RunAutomaticAsync catching workflow exceptions).
            confirmedFrame.Record(target.Handle.Value, null, 2, 1, settled);
            confirmedFrame.Clear();
            return Task.CompletedTask;
        });

        await controller.PollOnceAsync();
        await controller.PollOnceAsync();
        Assert.Equal(1, changes);

        // Because the unconfirmed frame was cleared, the baseline stays on trigger and settled still triggers again.
        await controller.PollOnceAsync();
        Assert.Equal(2, changes);
    }

    private static CapturedFrame Blank() => new(2, 1, new byte[8]);

    private static CapturedFrame Filled(byte value)
        => new(2, 1, new byte[] { value, value, value, 255, value, value, value, 255 });

    private sealed class SequencedCapture(params CapturedFrame[] frames) : IWindowFrameCapture
    {
        public void Stop() { }

        private int _index;

        public int CallCount => _index;
        public bool FailNext { get; set; }

        public Task<CapturedFrame> CaptureAsync(WindowTarget target, CancellationToken cancellationToken = default, ScreenRect? region = null)
        {
            if (FailNext)
            {
                FailNext = false;
                throw new InvalidOperationException("Capture failed.");
            }
            return Task.FromResult(frames[Math.Min(_index++, frames.Length - 1)]);
        }
    }

    private sealed class DeferredCapture : IWindowFrameCapture
    {
        public TaskCompletionSource<CapturedFrame> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public CancellationToken CancellationToken { get; private set; }
        public int CallCount { get; private set; }
        public void Stop() { }
        public Task<CapturedFrame> CaptureAsync(WindowTarget target, CancellationToken cancellationToken = default, ScreenRect? region = null)
        {
            CallCount++;
            CancellationToken = cancellationToken;
            return Completion.Task;
        }
    }

    private sealed class FakeTracker(WindowTarget target) : ITargetWindowTracker
    {
        private EventHandler<TargetWindowSnapshot>? _changed;

        public event EventHandler<TargetWindowSnapshot>? Changed
        {
            add => _changed += value;
            remove => _changed -= value;
        }

        public bool IsCapturable { get; set; } = true;
        public bool IsOccluded { get; set; }
        public WindowTarget Target { get; set; } = target;

        public TargetWindowSnapshot? Current
            => new(Target.Handle, Target.Title, Target.Bounds, 1, IsCapturable, !IsCapturable, false, IsOccluded);

        public TargetWindowSnapshot Attach(WindowTarget value) => Current!;

        public TargetWindowSnapshot Refresh() => Current!;

        public void Detach() { }

        public void Dispose() { }
    }

    private sealed class FakeSettings : KotobaSenpai.TestSupport.SettingsStub
    {
        private readonly Dictionary<string, string?> _values = new(StringComparer.Ordinal);

        public override string? GetValue(string key) => _values.TryGetValue(key, out var value) ? value : null;

        public override void SetValue(string key, string? value) => _values[key] = value;
    }
}
