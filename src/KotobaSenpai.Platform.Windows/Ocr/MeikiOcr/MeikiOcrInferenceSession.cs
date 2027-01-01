using System.Drawing;
using System.IO;
using KotobaSenpai.Core.Errors;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace KotobaSenpai.Platform.Windows.Ocr.MeikiOcr;

/// <summary>
/// Owns the meikiocr recognition ONNX session and either owns or borrows a <see cref="MeikiTextDetector"/>.
/// This type is the single place that knows the recognition model file name and input/output contract.
/// </summary>
internal sealed class MeikiOcrInferenceSession : IDisposable
{
    internal const string RecModelName = "meiki.text.rec.v0.960x32.onnx";

    private readonly MeikiTextDetector _detector;
    private readonly bool _ownsDetector;
    private readonly Func<string?> _directoryResolver;
    private readonly bool _lazyLoad;
    private InferenceSession? _recSession;
    private string? _loadedDirectory;

    private MeikiOcrInferenceSession(
        MeikiTextDetector detector,
        bool ownsDetector,
        InferenceSession? recSession,
        string? loadedDirectory,
        Func<string?> directoryResolver,
        bool lazyLoad)
    {
        _detector = detector;
        _ownsDetector = ownsDetector;
        _recSession = recSession;
        _loadedDirectory = loadedDirectory;
        _directoryResolver = directoryResolver;
        _lazyLoad = lazyLoad;
    }

    /// <summary>Validates both model files and opens standalone detection and recognition sessions.</summary>
    /// <exception cref="WindowsPlatformException">A required model file is missing (<c>OcrModelMissing</c>).</exception>
    public static MeikiOcrInferenceSession Open(string modelDirectory)
    {
        var fullDir = Path.GetFullPath(modelDirectory);
        var detPath = Path.Combine(fullDir, MeikiTextDetector.DetectionModelFileName);
        var recPath = Path.Combine(fullDir, RecModelName);
        var missing = new[] { detPath, recPath }.Where(path => !File.Exists(path)).Select(Path.GetFileName);
        if (missing.Any())
            throw new WindowsPlatformException(
                ErrorCodes.OcrModelMissing,
                $"meikiocr model files not found in '{fullDir}'. Missing: {string.Join(", ", missing)}");

        var detector = new MeikiTextDetector(fullDir);
        try
        {
            return new MeikiOcrInferenceSession(detector, ownsDetector: true, CreateSession(recPath), fullDir, () => fullDir, lazyLoad: false);
        }
        catch
        {
            // Do not leak the detection session when the recognition model fails to open.
            detector.Dispose();
            throw;
        }
    }

    /// <summary>Validates the recognition model file and opens a recognition session sharing <paramref name="sharedDetector"/>.</summary>
    public static MeikiOcrInferenceSession Open(string modelDirectory, MeikiTextDetector sharedDetector)
    {
        ArgumentNullException.ThrowIfNull(sharedDetector);
        var fullDir = Path.GetFullPath(modelDirectory);
        var recPath = Path.Combine(fullDir, RecModelName);
        if (!File.Exists(recPath))
            throw new WindowsPlatformException(
                ErrorCodes.OcrModelMissing,
                $"meikiocr model files not found in '{fullDir}'. Missing: {RecModelName}");

        return new MeikiOcrInferenceSession(sharedDetector, ownsDetector: false, CreateSession(recPath), fullDir, () => fullDir, lazyLoad: false);
    }

    /// <summary>Creates a lazily loaded, hot-reloadable session backed by a dynamic directory resolver.</summary>
    public static MeikiOcrInferenceSession OpenLazy(Func<string?> modelDirectoryResolver, MeikiTextDetector sharedDetector)
    {
        ArgumentNullException.ThrowIfNull(modelDirectoryResolver);
        ArgumentNullException.ThrowIfNull(sharedDetector);
        return new MeikiOcrInferenceSession(sharedDetector, ownsDetector: false, recSession: null, loadedDirectory: null, modelDirectoryResolver, lazyLoad: true);
    }

    public bool TryReloadIfChanged(string? resolvedDirectory, out bool directoryChanged)
    {
        directoryChanged = !string.Equals(_loadedDirectory, resolvedDirectory, StringComparison.OrdinalIgnoreCase);
        if (!directoryChanged && _recSession is not null)
            return true;

        if (string.IsNullOrWhiteSpace(resolvedDirectory)
            || !File.Exists(Path.Combine(resolvedDirectory, RecModelName)))
        {
            _recSession?.Dispose();
            _recSession = null;
            _loadedDirectory = null;
            return false;
        }

        var next = CreateSession(Path.Combine(resolvedDirectory, RecModelName));
        var previous = _recSession;
        _recSession = next;
        _loadedDirectory = resolvedDirectory;
        previous?.Dispose();
        if (_ownsDetector)
            _detector.RefreshFromStore();
        return true;
    }

    public void EnsureLoaded(string? resolvedDirectory)
    {
        if (!_lazyLoad && _recSession is not null)
            return;

        if (_recSession is not null && string.Equals(_loadedDirectory, resolvedDirectory, StringComparison.OrdinalIgnoreCase))
            return;

        if (string.IsNullOrWhiteSpace(resolvedDirectory))
            throw new WindowsPlatformException(
                ErrorCodes.OcrModelMissing,
                $"meikiocr model directory is not configured. Missing: {RecModelName}");

        var recPath = Path.Combine(resolvedDirectory, RecModelName);
        if (!File.Exists(recPath))
            throw new WindowsPlatformException(
                ErrorCodes.OcrModelMissing,
                $"meikiocr model files not found in '{resolvedDirectory}'. Missing: {RecModelName}");

        var next = CreateSession(recPath);
        var previous = _recSession;
        _recSession = next;
        _loadedDirectory = resolvedDirectory;
        previous?.Dispose();
    }

    /// <summary>Resolves the intra-op CPU thread count for OCR inference sessions.</summary>
    internal static int ResolveIntraOpNumThreads(int processorCount) => Math.Clamp(processorCount / 2, 1, 4);

    /// <summary>Creates session options with graph optimization enabled and capped CPU threads.</summary>
    internal static SessionOptions CreateSessionOptions(int processorCount) => new()
    {
        GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL,
        IntraOpNumThreads = ResolveIntraOpNumThreads(processorCount),
        InterOpNumThreads = 1,
    };

    /// <summary>Creates session options for the current machine's processor count.</summary>
    internal static SessionOptions CreateSessionOptions() => CreateSessionOptions(Environment.ProcessorCount);

    private static InferenceSession CreateSession(string modelPath)
    {
        using var options = CreateSessionOptions();
        return new InferenceSession(modelPath, options);
    }

    /// <summary>Runs text detection and returns boxes above the threshold, sorted top to bottom.</summary>
    public IReadOnlyList<MeikiBox> Detect(
        Bitmap image,
        float confidenceThreshold,
        RunOptions options,
        CancellationToken cancellationToken)
        => _detector.Detect(image, confidenceThreshold, options, cancellationToken);

    /// <summary>Runs text detection on one region of the frame and returns boxes in full-frame coordinates.</summary>
    public IReadOnlyList<MeikiBox> DetectRegion(
        Bitmap image,
        MeikiBox region,
        float confidenceThreshold,
        RunOptions options,
        CancellationToken cancellationToken)
        => _detector.DetectRegion(image, region, confidenceThreshold, options, cancellationToken);

    /// <summary>Runs one recognition batch and returns per-character codes, boxes and scores.</summary>
    public (Tensor<int> Labels, Tensor<float> Boxes, Tensor<float> Scores) Recognize(
        DenseTensor<float> batch,
        RunOptions options)
    {
        var recSession = _recSession ?? throw new WindowsPlatformException(
            ErrorCodes.OcrModelMissing,
            $"meikiocr recognition session is not loaded. Missing: {RecModelName}");
        var inputNames = recSession.InputNames.ToArray();
        var origSizes = new DenseTensor<long>(new[] { 1, 2 });
        origSizes[0, 0] = MeikiOcrPreprocessor.InputRecWidth;
        origSizes[0, 1] = MeikiOcrPreprocessor.InputRecHeight;
        using var outputs = recSession.Run(new[]
        {
            NamedOnnxValue.CreateFromTensor(inputNames[0], batch),
            NamedOnnxValue.CreateFromTensor(inputNames[1], origSizes),
        }, recSession.OutputNames, options);
        // char_codes output is Int32 (see the rec model's output metadata).
        var labels = outputs[0].AsTensor<int>();
        var boxes = outputs[1].AsTensor<float>();
        var scores = outputs[2].AsTensor<float>();
        return (
            new DenseTensor<int>(labels.ToArray(), labels.Dimensions.ToArray()),
            new DenseTensor<float>(boxes.ToArray(), boxes.Dimensions.ToArray()),
            new DenseTensor<float>(scores.ToArray(), scores.Dimensions.ToArray()));
    }

    public void Dispose()
    {
        _recSession?.Dispose();
        _recSession = null;
        if (_ownsDetector)
            _detector.Dispose();
    }
}
