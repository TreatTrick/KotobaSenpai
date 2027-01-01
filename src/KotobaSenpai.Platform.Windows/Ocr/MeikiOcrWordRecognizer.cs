using KotobaSenpai.Core.Assets;
using KotobaSenpai.Core.Ocr;
using KotobaSenpai.Core.TargetWindow;
using KotobaSenpai.Core.Errors;
using KotobaSenpai.Core.Geometry;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using KotobaSenpai.Core.Localization;
using KotobaSenpai.Core.Logging;
using KotobaSenpai.Core.Settings;
using KotobaSenpai.Platform.Windows.Assets;
using KotobaSenpai.Platform.Windows.Capture;
using KotobaSenpai.Platform.Windows.Ocr.MeikiOcr;
using CoreOcrWord = KotobaSenpai.Core.Ocr.OcrWord;

namespace KotobaSenpai.Platform.Windows.Ocr;

/// <summary>
/// Runs Japanese OCR against the target window via the local meikiocr ONNX engine, producing character-level word boxes.
/// The model directory can be overridden with the <c>KOTOBA_MEIKIOCR_MODEL_DIR</c> environment variable
/// (development/testing); otherwise it falls back to Models/ under the app directory (shipped with the release). Throws
/// <see cref="WindowsPlatformException"/> (<see cref="ErrorCodes.OcrModelMissing"/>) when the model is missing.
/// Recognized frames are published to the optional <see cref="LatestRecognizedFrame"/> so auto-recognition can adopt the
/// settled frame as its next pixel-difference baseline.
/// </summary>
public sealed class MeikiOcrWordRecognizer : ICapturedFrameWordRecognizer, IDisposable
{
    public const string EngineId = "meikiocr";

    private readonly IWindowFrameCapture _capture;
    private readonly ISettingsService _settings;
    private readonly MeikiOcrEngine _engine;
    private readonly MeikiTextDetector? _ownedDetector;
    private readonly LatestRecognizedFrame? _latestRecognizedFrame;
    private readonly IAssetPackageManager? _packageManager;
    private readonly bool _dynamicResolution;
    private readonly OcrFrameCache _frameCache = new();

    public MeikiOcrWordRecognizer(
        IWindowFrameCapture capture,
        ILogger logger,
        ISettingsService settings,
        LatestRecognizedFrame? latestRecognizedFrame = null,
        MeikiTextDetector? sharedDetector = null)
    {
        _capture = capture ?? throw new ArgumentNullException(nameof(capture));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _latestRecognizedFrame = latestRecognizedFrame;
        var modelDirectory = ResolveModelDirectory();
        _engine = sharedDetector is null
            ? new MeikiOcrEngine(modelDirectory, logger: logger)
            : new MeikiOcrEngine(modelDirectory, sharedDetector, logger: logger);
    }

    /// <summary>
    /// Creates a lazily initialized, hot-reloadable recognizer backed by separate detect, recognition, and PP-OCRv5 resolvers.
    /// Does not throw during construction when OCR models are not yet installed.
    /// </summary>
    public MeikiOcrWordRecognizer(
        IWindowFrameCapture capture,
        ILogger logger,
        ISettingsService settings,
        Func<string?> detectDirectoryResolver,
        Func<string?> recDirectoryResolver,
        Func<string?> ppOcrDirectoryResolver,
        LatestRecognizedFrame? latestRecognizedFrame = null,
        MeikiTextDetector? sharedDetector = null,
        IAssetPackageManager? packageManager = null)
    {
        ArgumentNullException.ThrowIfNull(detectDirectoryResolver);
        ArgumentNullException.ThrowIfNull(recDirectoryResolver);
        ArgumentNullException.ThrowIfNull(ppOcrDirectoryResolver);
        _capture = capture ?? throw new ArgumentNullException(nameof(capture));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _latestRecognizedFrame = latestRecognizedFrame;
        _packageManager = packageManager;
        _dynamicResolution = true;
        _ownedDetector = sharedDetector is null
            ? new MeikiTextDetector(detectDirectoryResolver, logger: logger, packageManager: packageManager)
            : null;
        var detector = sharedDetector ?? _ownedDetector!;
        _engine = new MeikiOcrEngine(recDirectoryResolver, ppOcrDirectoryResolver, detector, logger: logger);
        if (_packageManager is not null)
            _packageManager.PackageChanged += OnPackageChanged;
    }

    public bool IsAvailable => !_dynamicResolution || _engine.HasRequiredModels();

    internal OcrFrameCache FrameCache => _frameCache;

    /// <summary>Reloads OCR sessions if any resolved OCR model directory has changed.</summary>
    public void RefreshFromStore()
    {
        if (!_dynamicResolution)
            return;
        var detectorChanged = _ownedDetector?.RefreshFromStore() == true;
        var engineChanged = _engine.RefreshFromStore();
        if (detectorChanged || engineChanged)
            _frameCache.Clear();
    }

    /// <summary>Reloads OCR sessions from the currently resolved OCR model directories.</summary>
    public void Reload()
    {
        if (!_dynamicResolution)
            return;
        _frameCache.Clear();
        _ownedDetector?.Reload();
        _engine.Reload();
    }

    private void OnPackageChanged(object? sender, string packageId)
    {
        if (string.Equals(packageId, AssetPackageIds.OcrMeikiDetect, StringComparison.Ordinal))
        {
            // Always clear cache immediately to avoid an event-ordering race when sharedDetector subscribes independently.
            _frameCache.Clear();
            RefreshFromStore();
        }
        else if (packageId is AssetPackageIds.OcrMeikiRec or AssetPackageIds.OcrPpOcrV5)
        {
            RefreshFromStore();
        }
    }

    public void Dispose()
    {
        if (_packageManager is not null)
            _packageManager.PackageChanged -= OnPackageChanged;
        _frameCache.Clear();
        _latestRecognizedFrame?.Clear();
        _engine.Dispose();
        _ownedDetector?.Dispose();
    }

    public async Task<WordRecognitionResult> RecognizeAsync(
        Guid recognitionId,
        WindowTarget target,
        CancellationToken cancellationToken = default,
        ScreenRect? region = null)
    {
        cancellationToken.ThrowIfCancellationRequested();

        int frameWidth = target.Bounds.Width, frameHeight = target.Bounds.Height;
        // The capture layer reads only the resolved client-relative region from the selected window.
        // A degenerate region falls back to the full client area; OCR boxes retain full-client coordinates.
        var crop = CropRegion.Resolve(region, frameWidth, frameHeight);

        // StableWindowWordRecognizer polls a static frame several times while confirming it; a matching frame (identical or
        // micro-jitter only) reuses the previous inference result instead of paying another full CPU ONNX pass.
        try
        {
            var frame = await _capture.CaptureAsync(target, cancellationToken, crop).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            var context = new OcrFrameContext(recognitionId, target, frame, crop, frameWidth, frameHeight);
            return RecognizeCapturedFrame(context, preDetectedBoxes: null, updateFrameCache: true, cancellationToken);
        }
        catch
        {
            // An earlier sample inside the same stabilization loop may already have recorded an unconfirmed frame;
            // clear it so a swallowed failure or cancellation cannot advance the poller baseline.
            _latestRecognizedFrame?.Clear();
            throw;
        }
    }

    public WordRecognitionResult RecognizeCapturedFrame(
        OcrFrameContext context,
        IReadOnlyList<ScreenRect>? preDetectedBoxes = null,
        bool updateFrameCache = true,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        cancellationToken.ThrowIfCancellationRequested();

        IReadOnlyList<MeikiLine> lines;
        if (updateFrameCache && _frameCache.TryGet(context.Target.Handle.Value, context.Crop, context.Frame, out var cachedLines, engineId: EngineId))
        {
            lines = cachedLines;
        }
        else
        {
            try
            {
                lines = _engine.RunOcr(
                    context.Frame.Bgra32,
                    context.Frame.Width,
                    context.Frame.Height,
                    cancellationToken: cancellationToken,
                    preDetectedBoxes: preDetectedBoxes);
            }
            catch (OperationCanceledException) { throw; }
            catch (WindowsPlatformException) { throw; }
            catch (Exception ex)
            {
                throw new WindowsPlatformException(
                    ErrorCodes.OcrInferenceFailed,
                    "meikiocr inference failed.",
                    ex);
            }

            if (DiagnosticRecordingSettings.IsEnabled(_settings))
                DumpDiagnostics(context.RecognitionId, context.Frame, lines, context.Target);
            if (updateFrameCache)
                _frameCache.Remember(context.Target.Handle.Value, context.Crop, context.Frame, lines, engineId: EngineId);
        }

        // Both paths recognized this exact frame, so auto-recognition may treat it as the settled baseline.
        _latestRecognizedFrame?.Record(context.Target.Handle.Value, context.Crop, context.FrameWidth, context.FrameHeight, context.Frame);

        // Preserve line structure: one OcrLine per line, so the tokenizer service can re-assemble words line by line.
        // Boxes from a region OCR are offset back to full-frame coordinates by the crop origin.
        return new WordRecognitionResult(
            context.FrameWidth,
            context.FrameHeight,
            ToOcrLines(lines, context.FrameWidth, context.FrameHeight, context.OffsetX, context.OffsetY));
    }

    private static OcrLine[] ToOcrLines(
        IReadOnlyList<MeikiLine> lines,
        int frameWidth,
        int frameHeight,
        int offsetX,
        int offsetY)
        => lines
            .Select(meikiLine => new OcrLine(
                meikiLine.Chars
                    // The model may output non-word characters for blank/whitespace fallbacks; OcrWord rejects empty text, so filter before constructing.
                    .Where(charBox => !string.IsNullOrWhiteSpace(charBox.Text) && charBox.Text != "\0")
                    .Select(charBox => new CoreOcrWord(
                        charBox.Text,
                        ToValidRect(charBox, frameWidth, frameHeight, offsetX, offsetY),
                        Math.Clamp(charBox.Conf, 0f, 1f)))
                    .ToArray()))
            .Where(line => line.Words.Count > 0)
            .ToArray();

    /// <summary>
    /// Writes diagnostics to disk: saves the captured frame PNG and the OCR-recognized text to a fixed directory, so you can
    /// verify what was captured and what was recognized.
    /// </summary>
    internal static void DumpDiagnostics(
        Guid recognitionId,
        CapturedFrame frame,
        IReadOnlyList<MeikiLine> lines,
        WindowTarget target,
        string? diagnosticDirectory = null)
    {
        var dir = diagnosticDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "KotobaSenpai", "diag");
        Directory.CreateDirectory(dir);
        var runId = recognitionId.ToString("N");
        SavePng(Path.Combine(dir, $"frame-{runId}.png"), frame);
        var text = new List<string>
    {
        $"target={target.Title} bounds={target.Bounds}",
        $"frame={frame.Width}x{frame.Height} lines={lines.Count}",
        };
        text.AddRange(lines.Select(l =>
        {
            var meanConf = l.Chars.Count == 0 ? 0f : l.Chars.Average(c => c.Conf);
            var minConf = l.Chars.Count == 0 ? 0f : l.Chars.Min(c => c.Conf);
            return string.Format(
                CultureInfo.InvariantCulture,
                "[{0}] chars={1} meanConf={2:F2} minConf={3:F2}",
                l.Text, l.Chars.Count, meanConf, minConf);
        }));
        File.WriteAllLines(Path.Combine(dir, $"ocr-{runId}.txt"), text);
        PruneToLatest(dir, "frame-");
        PruneToLatest(dir, "ocr-");
    }

    /// <summary>Writes OCR frame and line diagnostics for any engine producing <see cref="OcrLine"/> results.</summary>
    internal static void DumpOcrLineDiagnostics(
        Guid recognitionId,
        CapturedFrame frame,
        IReadOnlyList<OcrLine> lines,
        WindowTarget target,
        string engineId,
        string? diagnosticDirectory = null)
    {
        var dir = diagnosticDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "KotobaSenpai", "diag");
        Directory.CreateDirectory(dir);
        var runId = recognitionId.ToString("N");
        SavePng(Path.Combine(dir, $"frame-{runId}.png"), frame);
        var text = new List<string>
        {
            $"engine={engineId} target={target.Title} bounds={target.Bounds}",
            $"frame={frame.Width}x{frame.Height} lines={lines.Count}",
        };
        text.AddRange(lines.Select(l =>
        {
            var meanConf = l.Words.Count == 0 ? 0f : l.Words.Average(w => w.Confidence);
            var minConf = l.Words.Count == 0 ? 0f : l.Words.Min(w => w.Confidence);
            return string.Format(
                CultureInfo.InvariantCulture,
                "[{0}] orientation={1} words={2} meanConf={3:F2} minConf={4:F2}",
                l.Text, l.Orientation, l.Words.Count, meanConf, minConf);
        }));
        File.WriteAllLines(Path.Combine(dir, $"ocr-{runId}.txt"), text);
        PruneToLatest(dir, "frame-");
        PruneToLatest(dir, "ocr-");
    }

    /// <summary>Keeps only the latest <paramref name="max"/> files whose name starts with <paramref name="prefix"/>, deleting older ones so diag never accumulates unboundedly.</summary>
    private static void PruneToLatest(string dir, string prefix, int max = 10)
    {
        foreach (var file in Directory.GetFiles(dir, $"{prefix}*")
            .OrderByDescending(File.GetLastWriteTimeUtc)
            .Skip(max))
        {
            try { File.Delete(file); } catch (IOException) { }
        }
    }

    private static void SavePng(string path, CapturedFrame frame)
    {
        // Bgra32 and Format32bppArgb are both B,G,R,A in memory, so a direct copy works.
        using var bmp = new Bitmap(frame.Width, frame.Height, PixelFormat.Format32bppArgb);
        var data = bmp.LockBits(
            new Rectangle(0, 0, frame.Width, frame.Height),
            ImageLockMode.WriteOnly,
            PixelFormat.Format32bppArgb);
        try
        {
            Marshal.Copy(frame.Bgra32.ToArray(), 0, data.Scan0, frame.Bgra32.Length);
        }
        finally
        {
            bmp.UnlockBits(data);
        }
        bmp.Save(path, ImageFormat.Png);
    }

    /// <summary>Clamps a character box into a valid <see cref="ScreenRect"/>, offset by the crop origin so cropped-OCR boxes land in full-frame coordinates.</summary>
    private static ScreenRect ToValidRect(MeikiChar c, int frameWidth, int frameHeight, int offsetX = 0, int offsetY = 0)
    {
        var x1 = Math.Max(0, c.X1 + offsetX);
        var y1 = Math.Max(0, c.Y1 + offsetY);
        var x2 = Math.Max(x1 + 1, Math.Min(frameWidth, c.X2 + offsetX));
        var y2 = Math.Max(y1 + 1, Math.Min(frameHeight, c.Y2 + offsetY));
        return new ScreenRect(x1, y1, x2 - x1, y2 - y1);
    }

    internal static string ResolveModelDirectory()
        => ResolveDetectModelDirectory(store: null);

    public static string ResolveDetectModelDirectory(IAssetPackageStore? store)
        => AssetPathResolution.ResolveDirectory(
            explicitDirectory: null,
            environmentVariableName: "KOTOBA_MEIKIOCR_MODEL_DIR",
            store: store,
            packageId: AssetPackageIds.OcrMeikiDetect,
            validator: HasDetectModel,
            legacyFallbackDirectory: Path.Combine(AppContext.BaseDirectory, "Models"))
            ?? Path.Combine(AppContext.BaseDirectory, "Models");

    public static string ResolveRecModelDirectory(IAssetPackageStore? store)
        => AssetPathResolution.ResolveDirectory(
            explicitDirectory: null,
            environmentVariableName: "KOTOBA_MEIKIOCR_MODEL_DIR",
            store: store,
            packageId: AssetPackageIds.OcrMeikiRec,
            validator: HasRecModel,
            legacyFallbackDirectory: Path.Combine(AppContext.BaseDirectory, "Models"))
            ?? Path.Combine(AppContext.BaseDirectory, "Models");

    public static string ResolvePpOcrV5ModelDirectory(IAssetPackageStore? store)
        => AssetPathResolution.ResolveDirectory(
            explicitDirectory: null,
            environmentVariableName: "KOTOBA_MEIKIOCR_MODEL_DIR",
            store: store,
            packageId: AssetPackageIds.OcrPpOcrV5,
            validator: HasPpOcrV5Models,
            legacyFallbackDirectory: Path.Combine(AppContext.BaseDirectory, "Models"))
            ?? Path.Combine(AppContext.BaseDirectory, "Models");

    internal static bool HasDetectModel(string directory)
        => !string.IsNullOrWhiteSpace(directory)
            && File.Exists(Path.Combine(directory, MeikiTextDetector.DetectionModelFileName));

    internal static bool HasRecModel(string directory)
        => !string.IsNullOrWhiteSpace(directory)
            && File.Exists(Path.Combine(directory, MeikiOcrInferenceSession.RecModelName));

    internal static bool HasPpOcrV5Models(string directory)
        => !string.IsNullOrWhiteSpace(directory)
            && File.Exists(Path.Combine(directory, PpOcrV5LineRecognizer.ModelFileName))
            && File.Exists(Path.Combine(directory, PpOcrV5LineRecognizer.DictionaryFileName));
}
