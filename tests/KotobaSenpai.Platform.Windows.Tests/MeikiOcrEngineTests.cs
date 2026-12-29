using KotobaSenpai.Core.TargetWindow;
using KotobaSenpai.Core.Errors;
using KotobaSenpai.Core.Geometry;
using KotobaSenpai.Core.Localization;
using KotobaSenpai.Core.Logging;
using KotobaSenpai.Platform.Windows;
using KotobaSenpai.Platform.Windows.Ocr;
using KotobaSenpai.Platform.Windows.Ocr.MeikiOcr;
using Microsoft.ML.OnnxRuntime;
using System.Drawing;

namespace KotobaSenpai.Platform.Windows.Tests;

/// <summary>
/// meikiocr engine tests. The missing-model tests always run (no model needed); the end-to-end golden tests
/// require local ONNX models prepared via <c>scripts/Prepare-MeikiOcr.ps1</c> (and optional <c>KOTOBA_MEIKIOCR_GOLDEN_IMAGE</c>
/// override), otherwise they are explicitly skipped with <c>Category=RequiresAssets</c>.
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
                new MeikiLine("日", [new MeikiChar("日", 0, 0, 1, 1, 1f)]),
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

    [RequiresAssetsFact(TestAssetRequirement.MeikiOcr)]
    [Trait("Category", "RequiresAssets")]
    public void Golden_end_to_end_recognizes_text_with_in_bounds_character_boxes()
    {
        var modelDir = ResolveRequiredModelDirectory();
        var samplePath = ResolveGoldenSamplePath();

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

    [RequiresAssetsFact(TestAssetRequirement.MeikiOcr)]
    [Trait("Category", "RequiresAssets")]
    public void Recognition_result_is_independent_of_batch_chunking()
    {
        var modelDir = ResolveRequiredModelDirectory();
        var samplePath = ResolveGoldenSamplePath();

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

    [RequiresAssetsFact(TestAssetRequirement.MeikiOcr | TestAssetRequirement.PpOcrV5)]
    [Trait("Category", "RequiresAssets")]
    public void Engine_runs_the_optional_ppocrv5_fallback_on_uncertain_lines()
    {
        var modelDirectory = ResolveRequiredModelDirectory();
        Assert.True(TestAssetLocator.HasPpOcrV5Assets(modelDirectory),
            $"Expected PP-OCRv5 assets in '{modelDirectory}'. Run scripts/Prepare-PpOcrV5.ps1.");

        var logger = new FallbackRecordingLogger();
        using var engine = new MeikiOcrEngine(modelDirectory, logger: logger);

        Assert.Contains(
            logger.Messages,
            message => message.Contains("PP-OCRv5 fallback enabled", StringComparison.Ordinal));

        // The golden fixture has a line whose first-pass minimum confidence is below 0.72, so the fallback actually runs
        // and its box-aligned correction is logged.
        using var image = new Bitmap(Path.Combine(AppContext.BaseDirectory, "Fixtures", "meikiocr-leading-stroke.png"));
        var lines = engine.RunOcr(OcrBitmap.CopyPixels(image), image.Width, image.Height);

        Assert.NotEmpty(lines);
        Assert.Contains(
            logger.Messages,
            message => message.Contains("PP-OCRv5 corrected", StringComparison.Ordinal));
    }

    [Fact]
    public void Missing_optional_ppocrv5_assets_disable_the_fallback_without_failing_engine_startup()
    {
        // The engine opens the required meikiocr models first and then resolves the optional fallback; only the optional
        // half can be exercised model-free, and it must degrade to "disabled" rather than throw OcrModelMissing.
        var directory = Path.Combine(Path.GetTempPath(), "meiki-optional-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            Assert.Null(PpOcrV5LineRecognizer.TryOpen(directory, logger: null));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Fallback_is_skipped_for_lines_that_are_already_confident()
    {
        var confident = new MeikiLine("あいう",
        [
            new MeikiChar("あ", 0, 0, 20, 20, 0.92f),
            new MeikiChar("い", 20, 0, 40, 20, 0.90f),
            new MeikiChar("う", 40, 0, 60, 20, 0.88f),
        ]);

        Assert.False(PpOcrV5LineRecognizer.NeedsFallback(confident));
        Assert.Empty(PpOcrV5LineRecognizer.SelectFallbackLineIndices([confident]));
    }

    [Fact]
    public void Fallback_is_selected_for_lines_still_below_the_high_confidence_target()
    {
        var uncertain = new MeikiLine("あいう",
        [
            new MeikiChar("あ", 0, 0, 20, 20, 0.78f),
            new MeikiChar("い", 20, 0, 40, 20, 0.60f),
            new MeikiChar("う", 40, 0, 60, 20, 0.90f),
        ]);

        Assert.True(PpOcrV5LineRecognizer.NeedsFallback(uncertain));
        Assert.Equal([0], PpOcrV5LineRecognizer.SelectFallbackLineIndices([uncertain]));
    }

    [Fact]
    public void Fallback_acceptance_requires_a_confidence_margin_unless_one_character_is_very_uncertain()
    {
        // Mean 0.70 and minimum 0.70: a 0.72 candidate does not clear the 0.03 margin.
        var uniform = CreateLine("あいうえ", 0.70f);
        Assert.False(PpOcrV5LineRecognizer.AcceptsFallback(uniform, CreateFallbackResult("あいうえ", 0.72f)));
        // A clear confidence advantage is accepted.
        Assert.True(PpOcrV5LineRecognizer.AcceptsFallback(uniform, CreateFallbackResult("あいうえ", 0.80f)));

        // A single very uncertain character keeps the meiki minimum below 0.65, so a merely comparable fallback result
        // is still worth taking.
        var uneven = new MeikiLine("あいうえ",
        [
            new MeikiChar("あ", 0, 0, 20, 20, 0.90f),
            new MeikiChar("い", 20, 0, 40, 20, 0.90f),
            new MeikiChar("う", 40, 0, 60, 20, 0.90f),
            new MeikiChar("え", 60, 0, 80, 20, 0.60f),
        ]);
        Assert.Equal(0.825f, MeikiLineEnhancementRetry.ComputeLineConfidence(uneven.Chars).Mean, 3);
        Assert.True(PpOcrV5LineRecognizer.AcceptsFallback(uneven, CreateFallbackResult("あいうえ", 0.82f)));
    }

    [Fact]
    public void Fallback_acceptance_enforces_confidence_and_length_bounds()
    {
        var meiki = CreateLine("あいうえおかきくけこ", 0.70f);

        // Below the 0.75 fallback confidence floor.
        Assert.False(PpOcrV5LineRecognizer.AcceptsFallback(meiki, CreateFallbackResult("あいうえおかきくけこ", 0.70f)));
        // Length drift of 2.0x and 0.1x is rejected for a line of at least three characters.
        Assert.False(PpOcrV5LineRecognizer.AcceptsFallback(
            meiki, CreateFallbackResult("あいうえおかきくけこあいうえおかきくけこ", 0.90f)));
        Assert.False(PpOcrV5LineRecognizer.AcceptsFallback(meiki, CreateFallbackResult("あ", 0.90f)));
        // Empty fallback text is never accepted.
        Assert.False(PpOcrV5LineRecognizer.AcceptsFallback(meiki, new PpOcrV5LineResult(string.Empty, [], 0f)));
        // A confident, same-length result is accepted.
        Assert.True(PpOcrV5LineRecognizer.AcceptsFallback(meiki, CreateFallbackResult("あいうえおかきくけこ", 0.90f)));
    }

    [RequiresAssetsFact(TestAssetRequirement.MeikiOcr)]
    [Trait("Category", "RequiresAssets")]
    public void Narrow_leading_stroke_is_recognized_with_the_rest_of_the_line()
    {
        var modelDir = ResolveRequiredModelDirectory();

        var samplePath = Path.Combine(AppContext.BaseDirectory, "Fixtures", "meikiocr-leading-stroke.png");
        var (bgra, width, height) = LoadBgra(samplePath);
        using var engine = new MeikiOcrEngine(modelDir);

        var lines = engine.RunOcr(bgra, width, height);

        Assert.Equal(["金額", "頭を垂れる", "踵を返す", "目の当たり", "一週間"], lines.Select(line => line.Text));
        Assert.Equal("一", lines[^1].Chars[0].Text);
        Assert.InRange(lines[^1].Chars[0].X1, 0, 25);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 1)]
    [InlineData(2, 1)]
    [InlineData(3, 1)]
    [InlineData(4, 2)]
    [InlineData(6, 3)]
    [InlineData(8, 4)]
    [InlineData(16, 4)]
    [InlineData(32, 4)]
    public void ResolveIntraOpNumThreads_clamps_half_processor_count_between_one_and_four(int processorCount, int expected)
    {
        Assert.Equal(expected, MeikiOcrInferenceSession.ResolveIntraOpNumThreads(processorCount));
    }

    [Fact]
    public void CreateSessionOptions_enables_all_graph_optimizations_and_caps_cpu_threads()
    {
        using var options = MeikiOcrInferenceSession.CreateSessionOptions(8);

        Assert.NotNull(options);
        Assert.Equal(GraphOptimizationLevel.ORT_ENABLE_ALL, options.GraphOptimizationLevel);
        Assert.Equal(4, options.IntraOpNumThreads);
        Assert.Equal(1, options.InterOpNumThreads);
    }

    private static string[] Snapshot(IReadOnlyList<MeikiLine> lines)
        => lines.Select(line => string.Join(
            '|',
            line.Text,
            string.Join(';', line.Chars.Select(c => $"{c.Text}:{c.X1},{c.Y1},{c.X2},{c.Y2}"))))
            .ToArray();

    private static string ResolveRequiredModelDirectory()
    {
        var modelDir = TestAssetLocator.TryResolveMeikiModelDirectory();
        Assert.True(TestAssetLocator.HasMeikiModels(modelDir),
            $"Expected meikiocr ONNX models in '{modelDir ?? "<missing>"}'. Run scripts/Prepare-MeikiOcr.ps1 or set KOTOBA_MEIKIOCR_MODEL_DIR.");
        return modelDir!;
    }

    private static string ResolveGoldenSamplePath()
    {
        var samplePath = Environment.GetEnvironmentVariable("KOTOBA_MEIKIOCR_GOLDEN_IMAGE");
        if (!string.IsNullOrWhiteSpace(samplePath) && File.Exists(samplePath))
            return samplePath;

        return Path.Combine(AppContext.BaseDirectory, "Fixtures", "meikiocr-leading-stroke.png");
    }

    private sealed class FallbackRecordingLogger : ILogger
    {
        public List<string> Messages { get; } = [];

        public void Log(LogLevel level, Exception? exception, string message, params object[] args)
            => Messages.Add(args.Length == 0 ? message : string.Format(message, args));
    }

    private static MeikiLine CreateLine(string text, float confidence)
    {
        var chars = new List<MeikiChar>(text.Length);
        for (var index = 0; index < text.Length; index++)
        {
            var x = index * 20;
            chars.Add(new MeikiChar(text[index].ToString(), x, 0, x + 20, 20, confidence));
        }

        return new MeikiLine(text, chars);
    }

    private static PpOcrV5LineResult CreateFallbackResult(string text, float confidence)
        => new(text, text.EnumerateRunes().Select(rune => new PpOcrV5Char(rune.ToString(), confidence)).ToArray(), confidence);

    [Fact]
    public void Decoder_preserves_non_bmp_kanji_and_swapped_pair_boxes_after_it()
    {
        var labels = new Microsoft.ML.OnnxRuntime.Tensors.DenseTensor<int>([1, 3]);
        var boxes = new Microsoft.ML.OnnxRuntime.Tensors.DenseTensor<float>([1, 3, 4]);
        var scores = new Microsoft.ML.OnnxRuntime.Tensors.DenseTensor<float>([1, 3]);
        labels[0, 0] = 0x20BB7; // 𠮷 (CJK Extension B)
        labels[0, 1] = '談';
        labels[0, 2] = '冗';
        for (var i = 0; i < 3; i++)
        {
            boxes[0, i, 0] = i * 10;
            boxes[0, i, 1] = 0;
            boxes[0, i, 2] = i * 10 + 10;
            boxes[0, i, 3] = 32;
            scores[0, i] = 0.95f;
        }
        var meta = new CropMeta(0, 0, 30, 32, 30, 32);

        var decoded = MeikiOcrResultDecoder.Decode([labels], [boxes], [scores], [0], [meta], 1, 0.2f, 0.2f);

        var line = Assert.Single(decoded);
        Assert.Equal("𠮷冗談", line.Text);
        Assert.Equal(["𠮷", "冗", "談"], line.Chars.Select(c => c.Text));
        Assert.Equal(0, line.Chars[0].X1);
        Assert.Equal(20, line.Chars[1].X1);
        Assert.Equal(10, line.Chars[2].X1);
    }

    [Fact]
    public void Confidence_gate_and_ruby_filter_recognize_non_bmp_kanji()
    {
        var line = new MeikiLine("𠮷", [new MeikiChar("𠮷", 0, 10, 20, 30, 0.90f)]);
        var (accepted, rejected, _) = MeikiLineConfidenceGate.Filter([line]);
        Assert.Equal(0, rejected);
        Assert.Single(accepted);

        var ruby = new MeikiLine("よし", [new MeikiChar("よ", 0, 0, 10, 10, 0.95f), new MeikiChar("し", 10, 0, 20, 10, 0.95f)]);
        var (withoutRuby, removed) = MeikiRubyTextFilter.RemoveRubyAnnotations([ruby, line]);
        Assert.Equal(2, removed);
        Assert.Equal(["𠮷"], withoutRuby.Select(item => item.Text));
    }

    private static (ReadOnlyMemory<byte> Bgra, int Width, int Height) LoadBgra(string path)
    {
        using var image = new Bitmap(path);
        return (OcrBitmap.CopyPixels(image), image.Width, image.Height);
    }
}
