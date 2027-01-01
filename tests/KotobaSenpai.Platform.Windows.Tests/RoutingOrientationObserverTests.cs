using KotobaSenpai.Core.Geometry;
using KotobaSenpai.Core.Ocr;
using KotobaSenpai.Core.TargetWindow;
using KotobaSenpai.Platform.Windows.Capture;
using KotobaSenpai.Platform.Windows.Ocr;

namespace KotobaSenpai.Platform.Windows.Tests;

public sealed class RoutingOrientationObserverTests
{
    [Fact]
    public void TextBoxOrientationDetector_populates_decision_for_empty_and_non_empty_frames()
    {
        var frame = new CapturedFrame(100, 100, new byte[100 * 100 * 4]);
        var emptyDetector = new TextBoxOrientationDetector(new FixedBoxDetector([]), textPresencePredicate: (_, _) => true);
        var emptyProbe = emptyDetector.DetectOrientation(frame);
        Assert.NotNull(emptyProbe.Decision);
        Assert.Equal(0, emptyProbe.Decision!.Value.VerticalBoxCount);
        Assert.Equal(0, emptyProbe.Decision.Value.HorizontalBoxCount);

        var verticalBox = new ScreenRect(10, 10, 20, 80);
        var verticalDetector = new TextBoxOrientationDetector(
            new FixedBoxDetector([verticalBox]),
            textPresencePredicate: (_, _) => true);
        var verticalProbe = verticalDetector.DetectOrientation(frame);
        Assert.NotNull(verticalProbe.Decision);
        Assert.Equal(TextOrientation.Vertical, verticalProbe.Decision!.Value.Orientation);
        Assert.Equal(1, verticalProbe.Decision.Value.VerticalBoxCount);
        Assert.Equal(1600, verticalProbe.Decision.Value.VerticalArea);
    }

    [Fact]
    public async Task Router_probes_once_notifies_observer_and_reuses_boxes_when_vertical_is_missing()
    {
        var target = new WindowTarget(new WindowHandle((nint)42), "Manga", new ScreenRect(0, 0, 200, 200));
        var boxes = new[] { new ScreenRect(10, 10, 20, 80), new ScreenRect(50, 10, 20, 80) };
        var decision = new OcrOrientationDecision(TextOrientation.Vertical, 0, 0, 2, 3200);
        var detector = new CountingOrientationDetector(new OcrOrientationProbeResult(TextOrientation.Vertical, boxes, decision));
        var observer = new RecordingObserver();
        var horizontal = new RecordingCapturedRecognizer();
        var capture = new FixedCapture();

        using var router = new RoutingWindowWordRecognizer(
            horizontal,
            vertical: null,
            modeSelector: () => OcrOrientationMode.Auto,
            ownsChildren: false,
            isVerticalAvailable: () => false,
            capture: capture,
            latestRecognizedFrame: new LatestRecognizedFrame(),
            orientationDetector: detector,
            orientationObserver: observer);

        var result = await router.RecognizeAsync(Guid.NewGuid(), target);

        Assert.Single(result.Lines);
        Assert.Equal(1, capture.CallCount);
        Assert.Equal(1, detector.CallCount);
        Assert.Equal(0, horizontal.AsyncCallCount);
        Assert.Equal(1, horizontal.CapturedCallCount);
        Assert.Same(boxes, horizontal.LastPreDetectedBoxes);
        var observed = Assert.Single(observer.Events);
        Assert.Equal(target, observed.Target);
        Assert.Equal(decision, observed.Decision);
    }

    [Fact]
    public async Task Router_ignores_observer_exceptions_and_completes_ocr()
    {
        var target = new WindowTarget(new WindowHandle((nint)7), "Novel", new ScreenRect(0, 0, 100, 100));
        var decision = new OcrOrientationDecision(TextOrientation.Vertical, 0, 0, 2, 3200);
        var detector = new CountingOrientationDetector(new OcrOrientationProbeResult(TextOrientation.Vertical, [], decision));
        var horizontal = new RecordingCapturedRecognizer();

        using var router = new RoutingWindowWordRecognizer(
            horizontal,
            vertical: null,
            modeSelector: () => OcrOrientationMode.Auto,
            isVerticalAvailable: () => false,
            capture: new FixedCapture(),
            orientationDetector: detector,
            orientationObserver: new ThrowingObserver());

        var result = await router.RecognizeAsync(Guid.NewGuid(), target);
        Assert.Single(result.Lines);
        Assert.Equal(1, horizontal.CapturedCallCount);
    }

    [Fact]
    public async Task Router_caches_horizontal_only_auto_results_across_stabilization_samples()
    {
        var target = new WindowTarget(new WindowHandle((nint)9), "Novel", new ScreenRect(0, 0, 100, 100));
        var decision = new OcrOrientationDecision(TextOrientation.Vertical, 0, 0, 1, 2000);
        var detector = new CountingOrientationDetector(new OcrOrientationProbeResult(TextOrientation.Vertical, [], decision));
        var observer = new RecordingObserver();
        var horizontal = new RecordingCapturedRecognizer();
        var capture = new FixedCapture();

        using var router = new RoutingWindowWordRecognizer(
            horizontal,
            vertical: null,
            modeSelector: () => OcrOrientationMode.Auto,
            isVerticalAvailable: () => false,
            capture: capture,
            orientationDetector: detector,
            orientationObserver: observer);
        var stabilized = new StableWindowWordRecognizer(router);

        var recognitionId = Guid.NewGuid();
        var result = await stabilized.RecognizeAsync(recognitionId, target);

        Assert.Single(result.Lines);
        Assert.True(capture.CallCount >= 2);
        Assert.Equal(1, detector.CallCount);
        Assert.Equal(1, horizontal.CapturedCallCount);
        var observed = Assert.Single(observer.RecognitionIds);
        Assert.Equal(recognitionId, observed);
    }

    private sealed class FixedBoxDetector(IReadOnlyList<ScreenRect> boxes) : ITextBoxDetector
    {
        public IReadOnlyList<ScreenRect> DetectTextBoxes(CapturedFrame frame, CancellationToken cancellationToken = default) => boxes;
    }

    private sealed class CountingOrientationDetector(OcrOrientationProbeResult result) : IOcrOrientationDetector
    {
        public int CallCount { get; private set; }
        public OcrOrientationProbeResult DetectOrientation(CapturedFrame frame, CancellationToken cancellationToken = default)
        {
            CallCount++;
            return result;
        }
    }

    private sealed class RecordingObserver : IOcrOrientationObserver
    {
        public List<(WindowTarget Target, OcrOrientationDecision Decision)> Events { get; } = [];
        public List<Guid> RecognitionIds { get; } = [];
        public void OnOrientationEvaluated(WindowTarget target, OcrOrientationDecision decision) => Events.Add((target, decision));
        public void OnOrientationEvaluated(Guid recognitionId, WindowTarget target, OcrOrientationDecision decision)
        {
            RecognitionIds.Add(recognitionId);
            Events.Add((target, decision));
        }
    }

    private sealed class ThrowingObserver : IOcrOrientationObserver
    {
        public void OnOrientationEvaluated(WindowTarget target, OcrOrientationDecision decision)
            => throw new InvalidOperationException("Observer boom");
    }

    private sealed class FixedCapture : IWindowFrameCapture
    {
        public int CallCount { get; private set; }
        public Task<CapturedFrame> CaptureAsync(WindowTarget target, CancellationToken cancellationToken = default, ScreenRect? region = null)
        {
            CallCount++;
            return Task.FromResult(new CapturedFrame(target.Bounds.Width, target.Bounds.Height, new byte[target.Bounds.Width * target.Bounds.Height * 4]));
        }
        public void Stop() { }
    }

    private sealed class RecordingCapturedRecognizer : ICapturedFrameWordRecognizer
    {
        public bool IsAvailable => true;
        public int AsyncCallCount { get; private set; }
        public int CapturedCallCount { get; private set; }
        public IReadOnlyList<ScreenRect>? LastPreDetectedBoxes { get; private set; }

        public Task<WordRecognitionResult> RecognizeAsync(Guid recognitionId, WindowTarget target, CancellationToken cancellationToken = default, ScreenRect? region = null)
        {
            AsyncCallCount++;
            return Task.FromResult(new WordRecognitionResult(target.Bounds.Width, target.Bounds.Height,
                [new OcrLine([new OcrWord("a", new ScreenRect(0, 0, 10, 10))])]));
        }

        public WordRecognitionResult RecognizeCapturedFrame(
            OcrFrameContext context,
            IReadOnlyList<ScreenRect>? preDetectedBoxes = null,
            bool updateFrameCache = true,
            CancellationToken cancellationToken = default)
        {
            CapturedCallCount++;
            LastPreDetectedBoxes = preDetectedBoxes;
            return new WordRecognitionResult(context.FrameWidth, context.FrameHeight,
                [new OcrLine([new OcrWord("a", new ScreenRect(0, 0, 10, 10))])]);
        }
    }
}
