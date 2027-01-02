using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using KotobaSenpai.Core.Geometry;
using KotobaSenpai.Core.Logging;
using KotobaSenpai.Core.Ocr;
using KotobaSenpai.Core.Settings;
using KotobaSenpai.Core.TargetWindow;
using KotobaSenpai.Platform.Windows.Capture;
using KotobaSenpai.Platform.Windows.Ocr;
using KotobaSenpai.Platform.Windows.Ocr.MeikiOcr;
using KotobaSenpai.Platform.Windows.Ocr.NdlocrLite;

namespace KotobaSenpai.Platform.Windows.Tests;

/// <summary>
/// Data-driven verification suite for portrait vertical Japanese OCR fixtures, covering dataset integrity,
/// NDLOCR-Lite recognition accuracy and reading order, ruby leakage guards, and Auto-mode orientation routing.
/// </summary>
public sealed class VerticalOcrVerificationTests
{
    private sealed record VerticalOcrFixtureCase(
        string Id,
        string FixtureFileName,
        int ExpectedWidth,
        int ExpectedHeight,
        string[] ExpectedVerticalLines,
        string[] ExpectedHorizontalLines,
        string[] ForbiddenSubstrings);

    private static readonly IReadOnlyDictionary<string, VerticalOcrFixtureCase> Dataset =
        new VerticalOcrFixtureCase[]
        {
            new(
                Id: "portrait-vertical-novel",
                FixtureFileName: "ndlocr-portrait-vertical-novel.png",
                ExpectedWidth: 1179,
                ExpectedHeight: 2556,
                ExpectedVerticalLines:
                [
                    "「おい、こいつら、身の程をわからせてやるぞ!」",
                    "農民が仲間に言ったところで、それを遮る手が伸びた。",
                    "「なに勝手に仕切ってんだ」",
                    "大地主が言った。農民はびくっとなって、身体を縮ませる。",
                    "「そうだな、賭け金さえあれば、こっちはそれでいい」",
                    "大地主はどうやら、賭けに乗ったようだ。猫猫は不敵に笑って、椅子から",
                    "足を下ろす。",
                    "「さて、誰から始めましょうか?」",
                    "呆れた紙職人たちは呆然と猫猫を見ている。飯屋の主人とおかみさんはは",
                    "らはらした顔をしている。やぶは床に転がったままだ。",
                ],
                ExpectedHorizontalLines:
                [
                    "薬屋のひとりごと5",
                ],
                ForbiddenSubstrings:
                [
                    "あき",
                    "賭か",
                    "か賭",
                ]),
        }.ToDictionary(item => item.Id, StringComparer.Ordinal);

    public static TheoryData<string> FixtureCaseIds
    {
        get
        {
            var data = new TheoryData<string>();
            foreach (var id in Dataset.Keys)
                data.Add(id);
            return data;
        }
    }

    [Theory]
    [MemberData(nameof(FixtureCaseIds))]
    public void Fixture_dataset_images_exist_with_expected_portrait_dimensions(string caseId)
    {
        var fixture = Dataset[caseId];
        var fixturePath = ResolveFixturePath(fixture);
        Assert.True(File.Exists(fixturePath), $"Missing portrait vertical OCR fixture '{fixture.FixtureFileName}'.");

        using var bitmap = new Bitmap(fixturePath);
        Assert.Equal(fixture.ExpectedWidth, bitmap.Width);
        Assert.Equal(fixture.ExpectedHeight, bitmap.Height);
        Assert.True(bitmap.Height > bitmap.Width, $"Expected portrait dimensions for fixture '{fixture.Id}', got {bitmap.Width}x{bitmap.Height}.");
    }

    [RequiresAssetsTheory(TestAssetRequirement.NdlocrLite)]
    [Trait("Category", "RequiresAssets")]
    [MemberData(nameof(FixtureCaseIds))]
    public async Task NdlocrLite_recognizes_portrait_vertical_dataset_in_rtl_order_without_ruby_leakage(string caseId)
    {
        var fixture = Dataset[caseId];
        var modelDir = TestAssetLocator.TryResolveNdlocrLiteModelDirectory();
        Assert.True(NdlocrLiteModelAssets.HasRequiredFiles(modelDir),
            $"Stage NDLOCR-Lite v2 assets first via scripts/Prepare-NdlocrLite.ps1 ({modelDir ?? "<missing>"}).");

        var (width, height, pixels) = LoadFixturePixels(fixture);
        var capture = new CountingFrameCapture(width, height, pixels);
        var latestFrame = new LatestRecognizedFrame();
        var target = new WindowTarget(new WindowHandle(new nint(201)), fixture.Id, new ScreenRect(0, 0, width, height));

        using var recognizer = new NdlocrLiteWordRecognizer(
            capture,
            modelDirectory: modelDir,
            latestRecognizedFrame: latestFrame);

        var result = await recognizer.RecognizeAsync(Guid.NewGuid(), target, CancellationToken.None);

        Assert.Equal(fixture.ExpectedWidth, result.FrameWidth);
        Assert.Equal(fixture.ExpectedHeight, result.FrameHeight);
        AssertMixedOrientationOrdering(result.Lines);

        var verticalLines = result.Lines.Where(line => line.Orientation == TextOrientation.Vertical).ToArray();
        var horizontalLines = result.Lines.Where(line => line.Orientation == TextOrientation.Horizontal).ToArray();

        Assert.Equal(fixture.ExpectedVerticalLines, verticalLines.Select(line => line.Text).ToArray());
        Assert.Equal(fixture.ExpectedHorizontalLines, horizontalLines.Select(line => line.Text).ToArray());
        AssertVerticalGeometryAndOrder(verticalLines, width, height);
        AssertNoForbiddenSubstrings(result.Lines, fixture.ForbiddenSubstrings);
        AssertColumn4BodyShrinkAlignment(pixels, width, height, verticalLines[3]);

        Assert.NotNull(latestFrame.Current);
        Assert.Equal(width, latestFrame.Current!.ClientWidth);
        Assert.Equal(height, latestFrame.Current.ClientHeight);
    }

    [RequiresAssetsFact(TestAssetRequirement.NdlocrLite)]
    [Trait("Category", "RequiresAssets")]
    public async Task NdlocrLite_recognizes_downscaled_portrait_crop_without_duplicates_ruby_or_drift()
    {
        var fixture = Dataset["portrait-vertical-novel"];
        var modelDir = TestAssetLocator.TryResolveNdlocrLiteModelDirectory();
        Assert.True(NdlocrLiteModelAssets.HasRequiredFiles(modelDir),
            $"Stage NDLOCR-Lite v2 assets first via scripts/Prepare-NdlocrLite.ps1 ({modelDir ?? "<missing>"}).");

        // Reproduce the QuickLook downscaled 541x1234 crop (0.5475x scale around the novel text page).
        var (width, height, pixels) = LoadScaledFixtureCrop(fixture, scale: 0.5475, cropWidth: 541, cropHeight: 1234, cropX: 60, cropY: 108);
        var capture = new CountingFrameCapture(width, height, pixels);
        var target = new WindowTarget(new WindowHandle(new nint(203)), fixture.Id + "-downscaled", new ScreenRect(0, 0, width, height));

        using var recognizer = new NdlocrLiteWordRecognizer(capture, modelDirectory: modelDir);
        var result = await recognizer.RecognizeAsync(Guid.NewGuid(), target, CancellationToken.None);

        var verticalLines = result.Lines.Where(line => line.Orientation == TextOrientation.Vertical).ToArray();
        var horizontalLines = result.Lines.Where(line => line.Orientation == TextOrientation.Horizontal).ToArray();

        Assert.Equal(fixture.ExpectedVerticalLines, verticalLines.Select(line => line.Text).ToArray());
        Assert.Equal(fixture.ExpectedHorizontalLines, horizontalLines.Select(line => line.Text).ToArray());
        AssertVerticalGeometryAndOrder(verticalLines, width, height);
        AssertNoForbiddenSubstrings(result.Lines, fixture.ForbiddenSubstrings);
        AssertColumn4BodyShrinkAlignment(pixels, width, height, verticalLines[3]);
    }

    [RequiresAssetsTheory(TestAssetRequirement.MeikiOcr | TestAssetRequirement.NdlocrLite)]
    [Trait("Category", "RequiresAssets")]
    [MemberData(nameof(FixtureCaseIds))]
    public async Task Auto_mode_routes_portrait_vertical_dataset_to_ndlocr_lite(string caseId)
    {
        var fixture = Dataset[caseId];
        var meikiModelDir = TestAssetLocator.TryResolveMeikiModelDirectory();
        Assert.True(TestAssetLocator.HasMeikiModels(meikiModelDir),
            $"Expected meikiocr ONNX models in '{meikiModelDir ?? "<missing>"}'. Run scripts/Prepare-MeikiOcr.ps1 or set KOTOBA_MEIKIOCR_MODEL_DIR.");

        var ndlModelDir = TestAssetLocator.TryResolveNdlocrLiteModelDirectory();
        Assert.True(NdlocrLiteModelAssets.HasRequiredFiles(ndlModelDir),
            $"Stage NDLOCR-Lite v2 assets first via scripts/Prepare-NdlocrLite.ps1 ({ndlModelDir ?? "<missing>"}).");

        var (width, height, pixels) = LoadFixturePixels(fixture);
        var frame = new CapturedFrame(width, height, pixels, 1L);
        var capture = new CountingFrameCapture(width, height, pixels);
        var latestFrame = new LatestRecognizedFrame();
        var settings = new InMemorySettings();
        var logger = new NoOpLogger();
        var target = new WindowTarget(new WindowHandle(new nint(202)), fixture.Id, new ScreenRect(0, 0, width, height));

        using var detector = new MeikiTextDetector(meikiModelDir, logger: logger);
        var orientationDetector = new TextBoxOrientationDetector(detector, logger);
        var probe = orientationDetector.DetectOrientation(frame, CancellationToken.None);

        Assert.Equal(TextOrientation.Vertical, probe.Orientation);
        Assert.True(
            probe.Decision is { VerticalBoxCount: > 0 } decision && decision.VerticalArea > decision.HorizontalArea,
            "Expected portrait vertical boxes to outweigh horizontal header/page-number boxes.");

        using var meikiRecognizer = new MeikiOcrWordRecognizer(
            capture,
            logger,
            settings,
            () => meikiModelDir,
            () => meikiModelDir,
            () => meikiModelDir,
            latestFrame,
            sharedDetector: detector);
        using var ndlRecognizer = new NdlocrLiteWordRecognizer(
            capture,
            logger,
            ndlModelDir,
            latestFrame,
            settings);
        using var router = new RoutingWindowWordRecognizer(
            meikiRecognizer,
            ndlRecognizer,
            () => OcrOrientationMode.Auto,
            ownsChildren: false,
            isVerticalAvailable: () => ndlRecognizer.GetModelStatus().IsAvailable,
            capture: capture,
            latestRecognizedFrame: latestFrame,
            orientationDetector: orientationDetector);

        var result = await router.RecognizeAsync(Guid.NewGuid(), target, CancellationToken.None);

        Assert.Equal(1, capture.CaptureCount);
        var verticalLines = result.Lines.Where(line => line.Orientation == TextOrientation.Vertical).ToArray();
        Assert.Equal(fixture.ExpectedVerticalLines, verticalLines.Select(line => line.Text).ToArray());
        Assert.NotNull(latestFrame.Current);
        Assert.Equal(width, latestFrame.Current!.ClientWidth);
        Assert.Equal(height, latestFrame.Current.ClientHeight);
    }

    private static string ResolveFixturePath(VerticalOcrFixtureCase fixture)
        => Path.Combine(AppContext.BaseDirectory, "Fixtures", fixture.FixtureFileName);

    private static (int Width, int Height, byte[] Pixels) LoadFixturePixels(VerticalOcrFixtureCase fixture)
    {
        var fixturePath = ResolveFixturePath(fixture);
        using var bitmap = new Bitmap(fixturePath);
        return (bitmap.Width, bitmap.Height, OcrBitmap.CopyPixels(bitmap));
    }

    private static (int Width, int Height, byte[] Pixels) LoadScaledFixtureCrop(
        VerticalOcrFixtureCase fixture,
        double scale,
        int cropWidth,
        int cropHeight,
        int cropX,
        int cropY)
    {
        var fixturePath = ResolveFixturePath(fixture);
        using var source = new Bitmap(fixturePath);
        var scaledWidth = (int)Math.Round(source.Width * scale);
        var scaledHeight = (int)Math.Round(source.Height * scale);
        using var scaled = new Bitmap(scaledWidth, scaledHeight, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (var graphics = Graphics.FromImage(scaled))
        {
            graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            graphics.SmoothingMode = SmoothingMode.HighQuality;
            graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
            graphics.DrawImage(source, new Rectangle(0, 0, scaledWidth, scaledHeight));
        }

        var safeX = Math.Clamp(cropX, 0, Math.Max(0, scaledWidth - cropWidth));
        var safeY = Math.Clamp(cropY, 0, Math.Max(0, scaledHeight - cropHeight));
        using var crop = scaled.Clone(new Rectangle(safeX, safeY, cropWidth, cropHeight), scaled.PixelFormat);
        return (crop.Width, crop.Height, OcrBitmap.CopyPixels(crop));
    }

    private static void AssertColumn4BodyShrinkAlignment(byte[] pixels, int width, int height, OcrLine column4)
    {
        const string targetPhrase = "身体を縮ませる";
        var index = column4.Text.IndexOf(targetPhrase, StringComparison.Ordinal);
        Assert.True(index >= 0, $"Expected column 4 to contain '{targetPhrase}', got '{column4.Text}'.");

        var bgSamples = new List<double>();
        var colX1 = column4.Words.Min(w => w.FrameBounds.X);
        var colX2 = column4.Words.Max(w => w.FrameBounds.Right);
        var colY1 = column4.Words.Min(w => w.FrameBounds.Y);
        var colY2 = column4.Words.Max(w => w.FrameBounds.Bottom);
        for (var y = colY1; y < colY2; y += 4)
        {
            for (var x = colX1; x < colX2; x += 2)
            {
                var off = (y * width + x) * 4;
                bgSamples.Add(0.299 * pixels[off + 2] + 0.587 * pixels[off + 1] + 0.114 * pixels[off]);
            }
        }
        bgSamples.Sort();
        var bgLum = bgSamples[bgSamples.Count / 2];

        var centers = new double[targetPhrase.Length];
        for (var i = 0; i < targetPhrase.Length; i++)
        {
            var word = column4.Words[index + i];
            var bounds = word.FrameBounds;
            double weightedY = 0;
            double weightSum = 0;
            for (var y = Math.Max(0, bounds.Y); y < Math.Min(height, bounds.Bottom); y++)
            {
                for (var x = Math.Max(0, bounds.X); x < Math.Min(width, bounds.Right); x++)
                {
                    var off = (y * width + x) * 4;
                    var lum = 0.299 * pixels[off + 2] + 0.587 * pixels[off + 1] + 0.114 * pixels[off];
                    var diff = Math.Abs(lum - bgLum);
                    if (diff > 45.0)
                    {
                        weightedY += y * diff;
                        weightSum += diff;
                    }
                }
            }

            Assert.True(weightSum > 0, $"Expected visible foreground ink inside bounds {bounds} for '{word.Text}'.");
            centers[i] = weightedY / weightSum;
            var boxCenter = (bounds.Y + bounds.Bottom) / 2.0;
            var drift = Math.Abs(centers[i] - boxCenter);
            var maxAllowedDrift = bounds.Height * 0.28;
            Assert.True(
                drift <= maxAllowedDrift,
                $"Expected glyph '{word.Text}' box center ({boxCenter:F1}) to stay aligned with its ink center ({centers[i]:F1}), drift={drift:F1}px > {maxAllowedDrift:F1}px.");
        }

        // Verify 'を' sits strictly between '体' and '縮' with its ink centroid centered inside its box.
        var bodyTai = column4.Words[index + 1].FrameBounds;
        var wo = column4.Words[index + 2].FrameBounds;
        var chijimu = column4.Words[index + 3].FrameBounds;
        Assert.True(wo.Y >= bodyTai.Bottom - 2, $"Expected 'を' ({wo}) below '体' ({bodyTai}).");
        Assert.True(chijimu.Y >= wo.Bottom - 2, $"Expected '縮' ({chijimu}) below 'を' ({wo}).");
        Assert.InRange(centers[2], wo.Y, wo.Bottom);
    }

    private static void AssertMixedOrientationOrdering(IReadOnlyList<OcrLine> lines)
    {
        var seenHorizontal = false;
        foreach (var line in lines)
        {
            if (line.Orientation == TextOrientation.Horizontal)
                seenHorizontal = true;
            else
                Assert.False(seenHorizontal, "Vertical lines must appear before horizontal lines in mixed-orientation output.");
        }
    }

    private static void AssertVerticalGeometryAndOrder(IReadOnlyList<OcrLine> verticalLines, int width, int height)
    {
        double? previousCenterX = null;
        for (var i = 0; i < verticalLines.Count; i++)
        {
            var words = verticalLines[i].Words;
            Assert.NotEmpty(words);

            double centerXSum = 0;
            for (var k = 0; k < words.Count; k++)
            {
                var bounds = words[k].FrameBounds;
                Assert.True(bounds.Width > 0 && bounds.Height > 0, $"Word box must have positive area on line {i}, word {k}.");
                Assert.InRange(bounds.X, 0, width - 1);
                Assert.InRange(bounds.Y, 0, height - 1);
                Assert.InRange(bounds.Right, bounds.X + 1, width);
                Assert.InRange(bounds.Bottom, bounds.Y + 1, height);

                if (k > 0)
                {
                    Assert.True(
                        words[k - 1].FrameBounds.Y <= bounds.Y,
                        $"Vertical word Y coordinate must be non-decreasing on line {i}, word {k}.");
                }

                centerXSum += bounds.X + bounds.Width / 2.0;
            }

            var centerX = centerXSum / words.Count;
            if (previousCenterX is double prev)
            {
                Assert.True(
                    prev > centerX,
                    $"Vertical columns must progress strictly right-to-left (line {i - 1} centerX={prev:F1}, line {i} centerX={centerX:F1}).");
            }
            previousCenterX = centerX;
        }
    }

    private static void AssertNoForbiddenSubstrings(IReadOnlyList<OcrLine> lines, IReadOnlyList<string> forbiddenSubstrings)
    {
        foreach (var line in lines)
        {
            foreach (var forbidden in forbiddenSubstrings)
            {
                Assert.False(
                    line.Text.Contains(forbidden, StringComparison.Ordinal),
                    $"Unexpected ruby or leaked substring '{forbidden}' detected in recognized line.");
            }
        }
    }

    private sealed class CountingFrameCapture(int width, int height, byte[] pixels) : IWindowFrameCapture
    {
        public int CaptureCount { get; private set; }

        public Task<CapturedFrame> CaptureAsync(WindowTarget target, CancellationToken cancellationToken = default, ScreenRect? crop = null)
        {
            cancellationToken.ThrowIfCancellationRequested();
            CaptureCount++;
            return Task.FromResult(new CapturedFrame(width, height, pixels, CaptureCount));
        }

        public void Stop() { }
    }

    private sealed class NoOpLogger : ILogger
    {
        public bool IsEnabled(LogLevel level) => false;
        public void Log(LogLevel level, Exception? exception, string messageTemplate, params object?[] args) { }
    }

    private sealed class InMemorySettings : ISettingsService
    {
        private readonly Dictionary<string, string?> _values = new(StringComparer.Ordinal);
        public string? GetValue(string key) => _values.TryGetValue(key, out var value) ? value : null;
        public void SetValue(string key, string? value)
        {
            if (value is null) _values.Remove(key);
            else _values[key] = value;
        }
        public IReadOnlyDictionary<string, string?> GetSnapshot(IEnumerable<string> keys)
            => keys.Distinct(StringComparer.Ordinal).ToDictionary(key => key, GetValue, StringComparer.Ordinal);
        public bool TryUpdate(IReadOnlyDictionary<string, string?> expected, IReadOnlyDictionary<string, string?> changes)
        {
            foreach (var (key, value) in expected)
                if (GetValue(key) != value) return false;
            foreach (var (key, value) in changes)
                SetValue(key, value);
            return true;
        }
    }
}
