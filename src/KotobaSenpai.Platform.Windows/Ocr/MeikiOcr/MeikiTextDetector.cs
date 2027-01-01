using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using KotobaSenpai.Core.Assets;
using KotobaSenpai.Core.Errors;
using KotobaSenpai.Core.Geometry;
using KotobaSenpai.Core.Logging;
using KotobaSenpai.Core.TargetWindow;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace KotobaSenpai.Platform.Windows.Ocr.MeikiOcr;

/// <summary>
/// Standalone owner of the meikiocr text-detection ONNX session (<c>meiki.text.detect.v0.1.960x544.onnx</c>).
/// Implements <see cref="ITextBoxDetector"/> so upper-level orientation detection and <see cref="MeikiOcrEngine"/>
/// can share one detector instance without running text detection twice.
/// </summary>
public sealed class MeikiTextDetector : ITextBoxDetector, IDisposable
{
    public const string DetectionModelFileName = "meiki.text.detect.v0.1.960x544.onnx";
    public const float DefaultDetectionThreshold = 0.75f;

    private readonly Func<string?> _directoryResolver;
    private readonly IAssetPackageManager? _packageManager;
    private readonly bool _lazyLoad;
    private InferenceSession? _detSession;
    private string? _loadedDirectory;
    private readonly float _detectionThreshold;
    private readonly ILogger? _logger;
    private readonly object _gate = new();
    private bool _disposed;

    public MeikiTextDetector(
        string? modelDirectory = null,
        float detectionThreshold = DefaultDetectionThreshold,
        ILogger? logger = null)
    {
        if (!float.IsFinite(detectionThreshold) || detectionThreshold < 0f || detectionThreshold > 1f)
            throw new ArgumentOutOfRangeException(nameof(detectionThreshold), detectionThreshold, "Detection threshold must be between 0 and 1.");

        var resolvedDirectory = string.IsNullOrWhiteSpace(modelDirectory)
            ? MeikiOcrWordRecognizer.ResolveModelDirectory()
            : Path.GetFullPath(modelDirectory);
        _directoryResolver = () => resolvedDirectory;
        _detectionThreshold = detectionThreshold;
        _logger = logger;
        _detSession = OpenDetectionSession(resolvedDirectory);
        _loadedDirectory = resolvedDirectory;
    }

    /// <summary>
    /// Creates a lazily initialized, hot-reloadable detector backed by a dynamic model directory resolver.
    /// Does not throw during construction when <c>ocr-meiki-detect</c> is not yet installed.
    /// </summary>
    public MeikiTextDetector(
        Func<string?> modelDirectoryResolver,
        float detectionThreshold = DefaultDetectionThreshold,
        ILogger? logger = null,
        IAssetPackageManager? packageManager = null)
    {
        ArgumentNullException.ThrowIfNull(modelDirectoryResolver);
        if (!float.IsFinite(detectionThreshold) || detectionThreshold < 0f || detectionThreshold > 1f)
            throw new ArgumentOutOfRangeException(nameof(detectionThreshold), detectionThreshold, "Detection threshold must be between 0 and 1.");

        _directoryResolver = modelDirectoryResolver;
        _detectionThreshold = detectionThreshold;
        _logger = logger;
        _packageManager = packageManager;
        _lazyLoad = true;
        if (_packageManager is not null)
            _packageManager.PackageChanged += OnPackageChanged;
    }

    /// <summary>Reloads the detection session if the resolved model directory has changed. Returns true when a reload occurred.</summary>
    public bool RefreshFromStore()
    {
        lock (_gate)
        {
            if (_disposed)
                return false;

            var resolved = ResolveCurrentDirectory();
            if (string.Equals(_loadedDirectory, resolved, StringComparison.OrdinalIgnoreCase) && _detSession is not null)
                return false;

            ReloadLocked(resolved);
            return true;
        }
    }

    /// <summary>Reloads the detection session from the currently resolved model directory.</summary>
    public void Reload()
    {
        lock (_gate)
        {
            if (_disposed)
                return;

            ReloadLocked(ResolveCurrentDirectory());
        }
    }

    internal bool HasRequiredModel()
    {
        var resolved = ResolveCurrentDirectory();
        return !string.IsNullOrWhiteSpace(resolved)
            && File.Exists(Path.Combine(resolved, DetectionModelFileName));
    }

    private void OnPackageChanged(object? sender, string packageId)
    {
        if (string.Equals(packageId, AssetPackageIds.OcrMeikiDetect, StringComparison.Ordinal))
            RefreshFromStore();
    }

    private string? ResolveCurrentDirectory()
    {
        var dir = _directoryResolver();
        return string.IsNullOrWhiteSpace(dir) ? null : Path.GetFullPath(dir);
    }

    private void ReloadLocked(string? resolvedDirectory)
    {
        if (string.IsNullOrWhiteSpace(resolvedDirectory)
            || !File.Exists(Path.Combine(resolvedDirectory, DetectionModelFileName)))
        {
            _detSession?.Dispose();
            _detSession = null;
            _loadedDirectory = null;
            return;
        }

        try
        {
            var next = OpenDetectionSession(resolvedDirectory);
            var previous = _detSession;
            _detSession = next;
            _loadedDirectory = resolvedDirectory;
            previous?.Dispose();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger?.LogWarning("MeikiTextDetector: reload from '{0}' failed ({1}).", resolvedDirectory, ex.Message);
        }
    }

    private InferenceSession EnsureSessionLoadedLocked()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_lazyLoad)
        {
            var resolved = ResolveCurrentDirectory();
            if (_detSession is null || !string.Equals(_loadedDirectory, resolved, StringComparison.OrdinalIgnoreCase))
            {
                if (string.IsNullOrWhiteSpace(resolved))
                {
                    throw new WindowsPlatformException(
                        ErrorCodes.OcrModelMissing,
                        $"meikiocr model directory is not configured. Missing: {DetectionModelFileName}");
                }

                var next = OpenDetectionSession(resolved);
                var previous = _detSession;
                _detSession = next;
                _loadedDirectory = resolved;
                previous?.Dispose();
            }
        }

        return _detSession ?? throw new WindowsPlatformException(
            ErrorCodes.OcrModelMissing,
            $"meikiocr detection session is not loaded. Missing: {DetectionModelFileName}");
    }

    private static InferenceSession OpenDetectionSession(string resolvedDirectory)
    {
        var detPath = Path.Combine(resolvedDirectory, DetectionModelFileName);
        if (!File.Exists(detPath))
            throw new WindowsPlatformException(
                ErrorCodes.OcrModelMissing,
                $"meikiocr model files not found in '{resolvedDirectory}'. Missing: {DetectionModelFileName}");

        // CPU instead of DirectML: measured DML crushes detection-model confidence well below threshold.
        using var options = MeikiOcrInferenceSession.CreateSessionOptions();
        return new InferenceSession(detPath, options);
    }

    public IReadOnlyList<ScreenRect> DetectTextBoxes(CapturedFrame frame, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(frame);
        cancellationToken.ThrowIfCancellationRequested();

        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            try
            {
                return OnnxRunCancellation.Execute<IReadOnlyList<ScreenRect>>(cancellationToken, options =>
                {
                    using var image = OcrBitmap.FromBgra(frame.Bgra32, frame.Width, frame.Height);
                    var boxes = Detect(image, _detectionThreshold, options, cancellationToken);
                    _logger?.LogInformation("MeikiTextDetector: frame {0}x{1}, detected {2} text boxes", frame.Width, frame.Height, boxes.Count);
                    if (boxes.Count == 0)
                        return Array.Empty<ScreenRect>();

                    var rects = new List<ScreenRect>(boxes.Count);
                    foreach (var box in boxes)
                    {
                        var width = box.X2 - box.X1;
                        var height = box.Y2 - box.Y1;
                        if (width > 0 && height > 0)
                            rects.Add(new ScreenRect(box.X1, box.Y1, width, height));
                    }
                    return rects;
                });
            }
            catch (OperationCanceledException) { throw; }
            catch (WindowsPlatformException) { throw; }
            catch (Exception ex)
            {
                throw new WindowsPlatformException(
                    ErrorCodes.OcrInferenceFailed,
                    "meikiocr text detection failed.",
                    ex);
            }
        }
    }

    /// <summary>Runs text detection and returns boxes above the threshold, sorted top to bottom.</summary>
    internal IReadOnlyList<MeikiBox> Detect(
        Bitmap image,
        float confidenceThreshold,
        RunOptions options,
        CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            var detSession = EnsureSessionLoadedLocked();
            var (tensor, scale) = MeikiOcrPreprocessor.CreateDetectionInput(image, cancellationToken);

            var inputNames = detSession.InputNames.ToArray();
            var origSizes = new DenseTensor<long>(new[] { 1, 2 });
            origSizes[0, 0] = (long)(MeikiOcrPreprocessor.InputDetWidth / scale);
            origSizes[0, 1] = (long)(MeikiOcrPreprocessor.InputDetHeight / scale);
            using var outputs = detSession.Run(new[]
            {
                NamedOnnxValue.CreateFromTensor(inputNames[0], tensor),
                NamedOnnxValue.CreateFromTensor(inputNames[1], origSizes),
            }, detSession.OutputNames, options);

            var boxes = outputs[1].AsTensor<float>();
            var scores = outputs[2].AsTensor<float>();
            int count = boxes.Dimensions[1];

            var detected = new List<MeikiBox>();
            for (int j = 0; j < count; j++)
            {
                if (scores[0, j] <= confidenceThreshold)
                    continue;
                detected.Add(new MeikiBox(
                    Clamp(boxes[0, j, 0], image.Width),
                    Clamp(boxes[0, j, 1], image.Height),
                    Clamp(boxes[0, j, 2], image.Width),
                    Clamp(boxes[0, j, 3], image.Height)));
            }

            // Sort by y (top to bottom), corresponding to ocr.py text_boxes.sort(key=bbox[1]).
            detected.Sort((a, b) => a.Y1.CompareTo(b.Y1));
            return detected;
        }
    }

    /// <summary>
    /// Runs text detection on one region of the frame and returns boxes in full-frame coordinates so high-resolution
    /// clusters are re-detected without full-frame downscaling.
    /// </summary>
    internal IReadOnlyList<MeikiBox> DetectRegion(
        Bitmap image,
        MeikiBox region,
        float confidenceThreshold,
        RunOptions options,
        CancellationToken cancellationToken)
    {
        var clipped = Rectangle.Intersect(
            new Rectangle(0, 0, image.Width, image.Height),
            new Rectangle(region.X1, region.Y1, region.X2 - region.X1, region.Y2 - region.Y1));
        if (clipped.Width < 2 || clipped.Height < 2)
            return Array.Empty<MeikiBox>();

        using var crop = image.Clone(clipped, PixelFormat.Format32bppArgb);
        var detected = Detect(crop, confidenceThreshold, options, cancellationToken);
        var offset = new List<MeikiBox>(detected.Count);
        foreach (var box in detected)
        {
            offset.Add(new MeikiBox(
                Math.Clamp(box.X1 + clipped.X, 0, image.Width),
                Math.Clamp(box.Y1 + clipped.Y, 0, image.Height),
                Math.Clamp(box.X2 + clipped.X, 0, image.Width),
                Math.Clamp(box.Y2 + clipped.Y, 0, image.Height)));
        }

        return offset;
    }

    public void Dispose()
    {
        if (_packageManager is not null)
            _packageManager.PackageChanged -= OnPackageChanged;

        lock (_gate)
        {
            if (_disposed)
                return;
            _disposed = true;
            _detSession?.Dispose();
            _detSession = null;
        }
    }

    private static int Clamp(float value, int max)
        => (int)Math.Clamp(value, 0, max);
}
