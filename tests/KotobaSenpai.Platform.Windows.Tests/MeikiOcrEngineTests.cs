using KotobaSenpai.Core.TargetWindow;
using KotobaSenpai.Core.Errors;
using KotobaSenpai.Core.Geometry;
using KotobaSenpai.Core.Localization;
using KotobaSenpai.Platform.Windows;
using KotobaSenpai.Platform.Windows.Ocr;
using KotobaSenpai.Platform.Windows.Ocr.MeikiOcr;
using System.Drawing;

namespace KotobaSenpai.Platform.Windows.Tests;

/// <summary>
/// meikiocr engine tests. The missing-model tests always run (no model needed); the end-to-end golden tests
/// require a local model file (env var <c>KOTOBA_MEIKIOCR_MODEL_DIR</c>) and a sample image
/// (<c>KOTOBA_MEIKIOCR_GOLDEN_IMAGE</c>), otherwise they are skipped — the model is not in git, so CI is unaffected.
/// </summary>
public sealed class MeikiOcrEngineTests
{
    [Fact]
    public void Missing_model_directory_throws_ocr_model_missing()
    {
        var emptyDir = Path.Combine(Path.GetTempPath(), "meiki-missing-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(emptyDir);
        try
        {
            var ex = Assert.Throws<WindowsPlatformException>(() => new MeikiOcrEngine(emptyDir));
            Assert.Equal(ErrorCodes.OcrModelMissing, ex.ErrorCode);
        }
        finally
        {
            Directory.Delete(emptyDir, recursive: true);
        }
    }

    [Fact]
    public void Missing_required_model_file_in_nonempty_dir_throws()
    {
        var dir = Path.Combine(Path.GetTempPath(), "meiki-partial-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "meiki.text.detect.v0.1.960x544.onnx"), "not-a-model");
            var ex = Assert.Throws<WindowsPlatformException>(() => new MeikiOcrEngine(dir));
            Assert.Equal(ErrorCodes.OcrModelMissing, ex.ErrorCode);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Diagnostic_frame_and_text_files_use_the_recognition_id()
    {
        var dir = Path.Combine(Path.GetTempPath(), "meiki-diag-" + Guid.NewGuid().ToString("N"));
        var recognitionId = Guid.Parse("0123456789abcdef0123456789abcdef");
        Directory.CreateDirectory(dir);
        try
        {
            var frame = new CapturedFrame(1, 1, new byte[] { 0, 0, 0, 255 });
            var lines = new[]
            {
                new MeikiLine("日", [new MeikiChar('日', 0, 0, 1, 1, 1f)]),
            };
            var target = new WindowTarget((nint)1, "VN", new ScreenRect(0, 0, 1, 1));

            MeikiOcrWordRecognizer.DumpDiagnostics(recognitionId, frame, lines, target, dir);

            Assert.True(File.Exists(Path.Combine(dir, $"frame-{recognitionId:N}.png")));
            var ocrPath = Path.Combine(dir, $"ocr-{recognitionId:N}.txt");
            Assert.True(File.Exists(ocrPath));
            var ocrLog = File.ReadAllText(ocrPath);
            Assert.Contains("meanConf=1.00", ocrLog);
            Assert.Contains("minConf=1.00", ocrLog);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Golden_end_to_end_skips_without_models_or_sample()
    {
        var modelDir = Environment.GetEnvironmentVariable("KOTOBA_MEIKIOCR_MODEL_DIR");
        var samplePath = Environment.GetEnvironmentVariable("KOTOBA_MEIKIOCR_GOLDEN_IMAGE");
        if (string.IsNullOrWhiteSpace(modelDir) || string.IsNullOrWhiteSpace(samplePath) || !File.Exists(samplePath))
            return; // model/sample not ready, skip (CI has no model).

        using var engine = new MeikiOcrEngine(modelDir);
        var (bgra, width, height) = LoadBgra(samplePath);
        var lines = engine.RunOcr(bgra, width, height);

        Assert.NotEmpty(lines);
        // Golden check: at least one line of non-empty text, and every character box lies within the frame.
        foreach (var line in lines)
        {
            Assert.False(string.IsNullOrEmpty(line.Text));
            foreach (var c in line.Chars)
            {
                Assert.True(c.X2 > c.X1 && c.Y2 > c.Y1, "character box must have non-zero area");
                Assert.InRange(c.X1, 0, width);
                Assert.InRange(c.Y1, 0, height);
            }
        }
    }

    [Fact]
    public void Recognition_result_is_independent_of_batch_chunking()
    {
        var modelDir = Environment.GetEnvironmentVariable("KOTOBA_MEIKIOCR_MODEL_DIR");
        var samplePath = Environment.GetEnvironmentVariable("KOTOBA_MEIKIOCR_GOLDEN_IMAGE");
        if (string.IsNullOrWhiteSpace(modelDir) || string.IsNullOrWhiteSpace(samplePath) || !File.Exists(samplePath))
            return; // model/sample not ready, skip (CI has no model).

        var (bgra, width, height) = LoadBgra(samplePath);
        using var singleItemEngine = new MeikiOcrEngine(modelDir, maxBatchSize: 1);
        using var batchedEngine = new MeikiOcrEngine(modelDir, maxBatchSize: 8);

        var singleItemResult = singleItemEngine.RunOcr(bgra, width, height);
        var batchedResult = batchedEngine.RunOcr(bgra, width, height);

        Assert.Equal(Snapshot(singleItemResult), Snapshot(batchedResult));
    }

    [Fact]
    public void RunOcr_defaults_keep_calibrated_detection_and_recognition_thresholds()
    {
        var method = typeof(MeikiOcrEngine).GetMethod(
            "RunOcr",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        Assert.NotNull(method);

        var detParam = Assert.Single(method!.GetParameters(), p => p.Name == "detThreshold");
        var recParam = Assert.Single(method.GetParameters(), p => p.Name == "recThreshold");
        Assert.Equal(0.75f, detParam.DefaultValue);
        Assert.Equal(0.2f, recParam.DefaultValue);
    }

    [Fact]
    public void Narrow_leading_stroke_is_recognized_with_the_rest_of_the_line()
    {
        var modelDir = Environment.GetEnvironmentVariable("KOTOBA_MEIKIOCR_MODEL_DIR");
        if (string.IsNullOrWhiteSpace(modelDir))
        {
            modelDir = Path.Combine(AppContext.BaseDirectory, "Models");
            if (!File.Exists(Path.Combine(modelDir, "meiki.text.detect.v0.1.960x544.onnx"))
                || !File.Exists(Path.Combine(modelDir, "meiki.text.rec.v0.960x32.onnx")))
                return; // The ONNX models are optional in CI.
        }

        var samplePath = Path.Combine(AppContext.BaseDirectory, "Fixtures", "meikiocr-leading-stroke.png");
        var (bgra, width, height) = LoadBgra(samplePath);
        using var engine = new MeikiOcrEngine(modelDir);

        var lines = engine.RunOcr(bgra, width, height);

        Assert.Equal(["金額", "頭を垂れる", "踵を返す", "目の当たり", "一週間"], lines.Select(line => line.Text));
        Assert.Equal('一', lines[^1].Chars[0].Char);
        Assert.InRange(lines[^1].Chars[0].X1, 0, 25);
    }

    private static string[] Snapshot(IReadOnlyList<MeikiLine> lines)
        => lines.Select(line => string.Join(
            '|',
            line.Text,
            string.Join(';', line.Chars.Select(c => $"{c.Char}:{c.X1},{c.Y1},{c.X2},{c.Y2}"))))
            .ToArray();

    private static (ReadOnlyMemory<byte> Bgra, int Width, int Height) LoadBgra(string path)
    {
        using var image = new Bitmap(path);
        return (OcrBitmap.CopyPixels(image), image.Width, image.Height);
    }
}
