using KotobaSenpai.Core.Geometry;
using KotobaSenpai.Core.Logging;
using KotobaSenpai.Core.Ocr;
using KotobaSenpai.Core.TargetWindow;
using KotobaSenpai.Platform.Windows.Capture;
using KotobaSenpai.Platform.Windows.Ocr;

namespace KotobaSenpai.Platform.Windows.Tests.Ocr;

public sealed class FullFrameCapturingWordRecognizerTests
{
    private static readonly WindowTarget TestTarget = new(
        new WindowHandle(0x1234),
        "Game",
        new ScreenRect(0, 0, 1280, 720));

    [Fact]
    public void LatestRecognizedFrame_reuses_frame_for_null_and_full_client_crops()
    {
        using var latest = new LatestRecognizedFrame();
        var fullFrame = new CapturedFrame(1280, 720, new byte[1280 * 720 * 4]);

        latest.Record(0x1234, crop: null, 1280, 720, fullFrame);
        Assert.Same(fullFrame, latest.Current!.FullClientFrame);

        latest.Record(0x1234, crop: new ScreenRect(0, 0, 1280, 720), 1280, 720, fullFrame);
        Assert.Same(fullFrame, latest.Current!.FullClientFrame);

        var croppedFrame = new CapturedFrame(400, 100, new byte[400 * 100 * 4]);
        latest.Record(0x1234, crop: new ScreenRect(100, 500, 400, 100), 1280, 720, croppedFrame);
        Assert.Null(latest.Current!.FullClientFrame);
        Assert.Same(croppedFrame, latest.Current!.Frame);

        Assert.True(latest.TryAttachFullClientFrame(latest.Current.Sequence, 0x1234, 1280, 720, fullFrame));
        Assert.Same(fullFrame, latest.Current.FullClientFrame);
        Assert.Same(croppedFrame, latest.Current.Frame);
    }

    [Fact]
    public async Task FullFrameCapturingWordRecognizer_captures_once_when_cropped_and_enabled_only()
    {
        using var latest = new LatestRecognizedFrame();
        var croppedFrame = new CapturedFrame(400, 100, new byte[400 * 100 * 4]);
        var fullFrame = new CapturedFrame(1280, 720, new byte[1280 * 720 * 4]);
        var capture = new StubCapture(fullFrame);
        var inner = new RecordingRecognizer(latest, new ScreenRect(100, 500, 400, 100), croppedFrame);

        var disabled = new FullFrameCapturingWordRecognizer(inner, capture, latest, () => false);
        await disabled.RecognizeAsync(Guid.NewGuid(), TestTarget);
        Assert.Equal(0, capture.Calls);
        Assert.Null(latest.Current!.FullClientFrame);

        var enabled = new FullFrameCapturingWordRecognizer(inner, capture, latest, () => true);
        await enabled.RecognizeAsync(Guid.NewGuid(), TestTarget);
        Assert.Equal(1, capture.Calls);
        Assert.Null(capture.LastRegion);
        Assert.Same(fullFrame, latest.Current!.FullClientFrame);
        Assert.Same(croppedFrame, latest.Current!.Frame);
    }

    [Fact]
    public async Task FullFrameCapturingWordRecognizer_logs_warning_and_returns_result_when_secondary_capture_fails()
    {
        using var latest = new LatestRecognizedFrame();
        var croppedFrame = new CapturedFrame(400, 100, new byte[400 * 100 * 4]);
        var capture = new StubCapture(failure: new InvalidOperationException("window minimized"));
        var inner = new RecordingRecognizer(latest, new ScreenRect(100, 500, 400, 100), croppedFrame);
        var logger = new RecordingLogger();

        var recognizer = new FullFrameCapturingWordRecognizer(inner, capture, latest, () => true, logger);
        var result = await recognizer.RecognizeAsync(Guid.NewGuid(), TestTarget);

        Assert.Single(result.Lines);
        Assert.Null(latest.Current!.FullClientFrame);
        Assert.NotEmpty(logger.Warnings);
    }

    private sealed class RecordingRecognizer(LatestRecognizedFrame latest, ScreenRect crop, CapturedFrame frame) : IWindowWordRecognizer
    {
        public Task<WordRecognitionResult> RecognizeAsync(
            Guid recognitionId,
            WindowTarget target,
            CancellationToken cancellationToken = default,
            ScreenRect? region = null)
        {
            latest.Record(target.Handle.Value, crop, target.Bounds.Width, target.Bounds.Height, frame);
            return Task.FromResult(new WordRecognitionResult(
                target.Bounds.Width,
                target.Bounds.Height,
                [new OcrLine([new OcrWord("猫", crop)])]));
        }
    }

    private sealed class StubCapture(CapturedFrame? frame = null, Exception? failure = null) : IWindowFrameCapture
    {
        public int Calls { get; private set; }
        public ScreenRect? LastRegion { get; private set; }

        public Task<CapturedFrame> CaptureAsync(WindowTarget target, CancellationToken cancellationToken = default, ScreenRect? region = null)
        {
            Calls++;
            LastRegion = region;
            if (failure is not null)
                return Task.FromException<CapturedFrame>(failure);
            return Task.FromResult(frame!);
        }

        public void Stop() { }
    }

    private sealed class RecordingLogger : ILogger
    {
        public List<string> Warnings { get; } = [];
        public void Log(LogLevel level, Exception? exception, string message, params object[] args)
        {
            if (level == LogLevel.Warning)
                Warnings.Add(args.Length == 0 ? message : string.Format(System.Globalization.CultureInfo.InvariantCulture, message, args));
        }
    }
}
