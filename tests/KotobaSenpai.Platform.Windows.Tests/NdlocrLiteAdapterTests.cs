using System.IO;
using KotobaSenpai.Core.Errors;
using KotobaSenpai.Core.Geometry;
using KotobaSenpai.Core.Ocr;
using KotobaSenpai.Core.TargetWindow;
using KotobaSenpai.Platform.Windows;
using KotobaSenpai.Platform.Windows.Ocr;
using KotobaSenpai.Platform.Windows.Ocr.MeikiOcr;
using KotobaSenpai.Platform.Windows.Ocr.NdlocrLite;

namespace KotobaSenpai.Platform.Windows.Tests;

public sealed class NdlocrLiteAdapterTests
{
    [Fact]
    public void Missing_model_directory_reports_actionable_guidance_with_license_attribution()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"kotoba-ndlocr-missing-{Guid.NewGuid():N}");
        var status = NdlocrLiteModelAssets.CheckAvailability(tempDir);

        Assert.False(status.IsAvailable);
        Assert.Equal(NdlocrLiteModelAssets.RequiredModelFiles.Count, status.MissingFiles.Count);

        var guidance = status.BuildSetupGuidance();
        Assert.Contains(NdlocrLiteModelAssets.ModelDirEnvironmentVariable, guidance, StringComparison.Ordinal);
        Assert.Contains("CC BY 4.0", guidance, StringComparison.Ordinal);
        Assert.Contains("DINOv3", guidance, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Recognizer_fails_gracefully_with_OcrModelMissing_when_weights_are_absent()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"kotoba-ndlocr-absent-{Guid.NewGuid():N}");
        using var recognizer = new NdlocrLiteWordRecognizer(new StubCapture(), modelDirectory: tempDir);
        var target = new WindowTarget(new nint(1), "Novel", new ScreenRect(0, 0, 800, 600));

        var ex = await Assert.ThrowsAsync<WindowsPlatformException>(
            () => recognizer.RecognizeAsync(Guid.NewGuid(), target));

        Assert.Equal(ErrorCodes.OcrModelMissing, ex.ErrorCode);
        Assert.Contains("CC BY 4.0", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void NormalizeVerticalLines_clamps_offsets_and_orders_right_to_left()
    {
        var left = new OcrLine([new OcrWord("後", new ScreenRect(20, 10, 20, 20))]);
        var right = new OcrLine([new OcrWord("先", new ScreenRect(120, 10, 20, 20))]);

        var normalized = NdlocrLiteWordRecognizer.NormalizeVerticalLines([left, right], 400, 300, offsetX: 10, offsetY: 5);

        Assert.Equal(["先", "後"], normalized.Select(l => l.Text).ToArray());
        Assert.All(normalized, line => Assert.Equal(TextOrientation.Vertical, line.Orientation));
        Assert.Equal(new ScreenRect(130, 15, 20, 20), normalized[0].Words[0].FrameBounds);
    }

    [Fact]
    public async Task RoutingWindowWordRecognizer_switches_between_horizontal_and_vertical()
    {
        var horizontal = new StubRecognizer("横");
        var vertical = new StubRecognizer("縦");
        var mode = TextOrientation.Horizontal;
        using var router = new RoutingWindowWordRecognizer(horizontal, vertical, () => mode);
        var target = new WindowTarget(new nint(1), "Game", new ScreenRect(0, 0, 400, 400));

        var hResult = await router.RecognizeAsync(Guid.NewGuid(), target);
        mode = TextOrientation.Vertical;
        var vResult = await router.RecognizeAsync(Guid.NewGuid(), target);

        Assert.Equal("横", hResult.Lines[0].Text);
        Assert.Equal("縦", vResult.Lines[0].Text);
    }

    [Fact]
    public void OcrFrameCache_isolates_entries_by_engine_id()
    {
        var cache = new OcrFrameCache();
        var frame = new CapturedFrame(4, 4, new byte[4 * 4 * 4], 0L);
        IReadOnlyList<MeikiLine> lines = [new MeikiLine("test", [])];

        cache.Remember(new nint(1), null, frame, lines, engineId: "meikiocr");

        Assert.True(cache.TryGet(new nint(1), null, frame, out _, engineId: "meikiocr"));
        Assert.False(cache.TryGet(new nint(1), null, frame, out _, engineId: NdlocrLiteWordRecognizer.EngineId));
    }

    private sealed class StubCapture : IWindowFrameCapture
    {
        public Task<CapturedFrame> CaptureAsync(WindowTarget target, CancellationToken cancellationToken = default, ScreenRect? crop = null)
            => Task.FromResult(new CapturedFrame(16, 16, new byte[16 * 16 * 4], 0L));

        public void Stop() { }
    }

    private sealed class StubRecognizer(string text) : IWindowWordRecognizer
    {
        public Task<WordRecognitionResult> RecognizeAsync(Guid recognitionId, WindowTarget target, CancellationToken cancellationToken = default, ScreenRect? region = null)
            => Task.FromResult(new WordRecognitionResult(
                target.Bounds.Width,
                target.Bounds.Height,
                [new OcrLine([new OcrWord(text, new ScreenRect(10, 10, 20, 20))])]));
    }
}
