using System.IO;
using KotobaSenpai.Core.Errors;
using KotobaSenpai.Core.Geometry;
using KotobaSenpai.Core.Logging;
using KotobaSenpai.Core.Ocr;
using KotobaSenpai.Core.TargetWindow;
using KotobaSenpai.Platform.Windows.Capture;
using KotobaSenpai.Platform.Windows.Ocr.MeikiOcr;
using Microsoft.ML.OnnxRuntime;

namespace KotobaSenpai.Platform.Windows.Ocr.NdlocrLite;

/// <summary>
/// Adapter skeleton for vertical Japanese OCR backed by NDLOCR-Lite via <c>Microsoft.ML.OnnxRuntime</c>.
/// Binary ONNX weights are loaded lazily from <see cref="NdlocrLiteModelAssets.ResolveModelDirectory"/> and are never
/// bundled in the git repository. When weights are missing, <see cref="RecognizeAsync"/> fails gracefully with
/// <see cref="ErrorCodes.OcrModelMissing"/> and clear setup/download + license attribution guidance.
/// </summary>
public sealed class NdlocrLiteWordRecognizer : IWindowWordRecognizer, IDisposable
{
    public const string EngineId = "ndlocr-lite";

    private readonly IWindowFrameCapture _capture;
    private readonly ILogger? _logger;
    private readonly string? _modelDirectory;
    private readonly object _gate = new();
    private InferenceSession? _layoutSession;
    private InferenceSession? _recognizerSession;
    private bool _disposed;

    public NdlocrLiteWordRecognizer(
        IWindowFrameCapture capture,
        ILogger? logger = null,
        string? modelDirectory = null)
    {
        _capture = capture ?? throw new ArgumentNullException(nameof(capture));
        _logger = logger;
        _modelDirectory = modelDirectory;
    }

    /// <summary>Checks whether optional NDLOCR-Lite ONNX weights are installed locally.</summary>
    public NdlocrLiteModelStatus GetModelStatus()
        => NdlocrLiteModelAssets.CheckAvailability(_modelDirectory);

    public async Task<WordRecognitionResult> RecognizeAsync(
        Guid recognitionId,
        WindowTarget target,
        CancellationToken cancellationToken = default,
        ScreenRect? region = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        cancellationToken.ThrowIfCancellationRequested();

        var status = GetModelStatus();
        if (!status.IsAvailable)
        {
            var guidance = status.BuildSetupGuidance();
            _logger?.LogWarning("[OCR] {0}", guidance);
            throw new WindowsPlatformException(ErrorCodes.OcrModelMissing, guidance);
        }

        EnsureSessionsLoaded(status.ModelDirectory);

        int frameWidth = target.Bounds.Width, frameHeight = target.Bounds.Height;
        var crop = CropRegion.Resolve(region, frameWidth, frameHeight);
        var frame = await _capture.CaptureAsync(target, cancellationToken, crop).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();

        IReadOnlyList<OcrLine> lines;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            try
            {
                lines = OnnxRunCancellation.Execute(cancellationToken, options =>
                {
                    _ = options;
                    _ = frame;
                    // Runtime tensor preprocessing / PARSeq CTC-attention decoding is wired here once
                    // the optional local NDLOCR-Lite weights are provisioned in a Windows GPU/CPU test environment.
                    return Array.Empty<OcrLine>();
                });
            }
            catch (OperationCanceledException) { throw; }
            catch (WindowsPlatformException) { throw; }
            catch (Exception ex)
            {
                throw new WindowsPlatformException(
                    ErrorCodes.OcrInferenceFailed,
                    "NDLOCR-Lite vertical OCR inference failed.",
                    ex);
            }
        }

        var ordered = OcrLineOrdering.OrderForReading(lines);
        return new WordRecognitionResult(frameWidth, frameHeight, ordered);
    }

    /// <summary>
    /// Converts raw vertical line boxes from frame-local coordinates into full-frame <see cref="OcrLine"/> objects
    /// ordered right-to-left by column and top-to-bottom inside each column.
    /// </summary>
    internal static IReadOnlyList<OcrLine> NormalizeVerticalLines(
        IReadOnlyList<OcrLine> rawLines,
        int frameWidth,
        int frameHeight,
        int offsetX = 0,
        int offsetY = 0)
    {
        ArgumentNullException.ThrowIfNull(rawLines);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(frameWidth);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(frameHeight);
        var normalized = new List<OcrLine>(rawLines.Count);
        foreach (var line in rawLines)
        {
            if (line.Words.Count == 0)
                continue;

            var words = new List<OcrWord>(line.Words.Count);
            foreach (var word in line.Words)
            {
                var x1 = Math.Max(0, word.FrameBounds.X + offsetX);
                var y1 = Math.Max(0, word.FrameBounds.Y + offsetY);
                var x2 = Math.Max(x1 + 1, Math.Min(frameWidth, word.FrameBounds.Right + offsetX));
                var y2 = Math.Max(y1 + 1, Math.Min(frameHeight, word.FrameBounds.Bottom + offsetY));
                words.Add(new OcrWord(word.Text, new ScreenRect(x1, y1, x2 - x1, y2 - y1), word.Confidence));
            }
            if (words.Count > 0)
                normalized.Add(new OcrLine(words, TextOrientation.Vertical));
        }

        return OcrLineOrdering.OrderForReading(normalized);
    }

    private void EnsureSessionsLoaded(string modelDirectory)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_layoutSession is not null && _recognizerSession is not null)
                return;

            try
            {
                using var sessionOptions = new SessionOptions();
                var layoutPath = Path.Combine(modelDirectory, NdlocrLiteModelAssets.RequiredModelFiles[0]);
                var recPath = Path.Combine(modelDirectory, NdlocrLiteModelAssets.RequiredModelFiles[1]);

                var layout = new InferenceSession(layoutPath, sessionOptions);
                try
                {
                    var rec = new InferenceSession(recPath, sessionOptions);
                    _layoutSession = layout;
                    _recognizerSession = rec;
                }
                catch
                {
                    layout.Dispose();
                    throw;
                }
            }
            catch (Exception ex) when (ex is not WindowsPlatformException)
            {
                throw new WindowsPlatformException(
                    ErrorCodes.OcrInferenceFailed,
                    $"Failed to initialize NDLOCR-Lite ONNX Runtime sessions from '{modelDirectory}'.",
                    ex);
            }
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
                return;
            _disposed = true;
            _layoutSession?.Dispose();
            _layoutSession = null;
            _recognizerSession?.Dispose();
            _recognizerSession = null;
        }
    }
}
