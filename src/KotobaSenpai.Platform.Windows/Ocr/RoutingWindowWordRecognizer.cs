using KotobaSenpai.Core.Errors;
using KotobaSenpai.Core.Geometry;
using KotobaSenpai.Core.Ocr;
using KotobaSenpai.Core.TargetWindow;
using KotobaSenpai.Platform.Windows.Capture;

namespace KotobaSenpai.Platform.Windows.Ocr;

/// <summary>
/// Engine-agnostic orchestrator routing OCR requests between horizontal and vertical recognizers according to the active
/// <see cref="OcrOrientationMode"/>. In <see cref="OcrOrientationMode.Auto"/> mode, delegates orientation detection to
/// an optional <see cref="IOcrOrientationDetector"/>, shares a single captured frame and reusable text boxes via
/// <see cref="ICapturedFrameWordRecognizer"/>, and gracefully degrades to horizontal when vertical is unavailable.
/// </summary>
public sealed class RoutingWindowWordRecognizer : IWindowWordRecognizer, IDisposable
{
    public const string AutoEngineId = "auto";
    public const string AutoHorizontalOnlyEngineId = "auto-horizontal";

    private readonly IWindowWordRecognizer _horizontal;
    private readonly IWindowWordRecognizer? _vertical;
    private readonly Func<OcrOrientationMode> _modeSelector;
    private readonly bool _ownsChildren;
    private readonly Func<bool>? _isVerticalAvailable;
    private readonly IWindowFrameCapture? _capture;
    private readonly LatestRecognizedFrame? _latestRecognizedFrame;
    private readonly IOcrOrientationDetector? _orientationDetector;
    private readonly IOcrOrientationObserver? _orientationObserver;
    private readonly OcrFrameCache<OcrLine> _autoFrameCache = new();
    private int _disposed;

    public RoutingWindowWordRecognizer(
        IWindowWordRecognizer horizontal,
        IWindowWordRecognizer? vertical,
        Func<OcrOrientationMode>? modeSelector = null,
        bool ownsChildren = false,
        Func<bool>? isVerticalAvailable = null,
        IWindowFrameCapture? capture = null,
        LatestRecognizedFrame? latestRecognizedFrame = null,
        IOcrOrientationDetector? orientationDetector = null,
        IOcrOrientationObserver? orientationObserver = null)
    {
        _horizontal = horizontal ?? throw new ArgumentNullException(nameof(horizontal));
        _vertical = vertical;
        _modeSelector = modeSelector ?? (() => OcrOrientationMode.Auto);
        _ownsChildren = ownsChildren;
        _isVerticalAvailable = isVerticalAvailable;
        _capture = capture;
        _latestRecognizedFrame = latestRecognizedFrame;
        _orientationDetector = orientationDetector;
        _orientationObserver = orientationObserver;
    }

    public Task<WordRecognitionResult> RecognizeAsync(
        Guid recognitionId,
        WindowTarget target,
        CancellationToken cancellationToken = default,
        ScreenRect? region = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        cancellationToken.ThrowIfCancellationRequested();

        var mode = _modeSelector();
        return mode switch
        {
            OcrOrientationMode.Horizontal => _horizontal.RecognizeAsync(recognitionId, target, cancellationToken, region),
            OcrOrientationMode.Vertical => (_vertical ?? _horizontal).RecognizeAsync(recognitionId, target, cancellationToken, region),
            _ => RecognizeAutoAsync(recognitionId, target, region, cancellationToken),
        };
    }

    private async Task<WordRecognitionResult> RecognizeAutoAsync(
        Guid recognitionId,
        WindowTarget target,
        ScreenRect? region,
        CancellationToken cancellationToken)
    {
        var verticalAvailable = IsVerticalAvailable();
        if (!verticalAvailable)
        {
            if (_orientationObserver is not null
                && _orientationDetector is not null
                && _capture is not null
                && _horizontal is ICapturedFrameWordRecognizer horizontalProbe)
            {
                return await RecognizeAutoSingleCaptureAsync(
                    horizontalProbe,
                    vertical: null,
                    _orientationDetector,
                    _capture,
                    recognitionId,
                    target,
                    region,
                    cancellationToken).ConfigureAwait(false);
            }

            return await _horizontal.RecognizeAsync(recognitionId, target, cancellationToken, region).ConfigureAwait(false);
        }

        if (_orientationDetector is not null
            && _capture is not null
            && _horizontal is ICapturedFrameWordRecognizer horizontalFrame
            && _vertical is ICapturedFrameWordRecognizer verticalFrame)
        {
            return await RecognizeAutoSingleCaptureAsync(
                horizontalFrame,
                verticalFrame,
                _orientationDetector,
                _capture,
                recognitionId,
                target,
                region,
                cancellationToken).ConfigureAwait(false);
        }

        // Generic fallback when no orientation detector or captured-frame capability is supplied:
        // try horizontal first, then vertical only when no lines were found.
        var horizontalResult = await _horizontal.RecognizeAsync(recognitionId, target, cancellationToken, region)
            .ConfigureAwait(false);
        if (horizontalResult.Lines.Count > 0)
            return horizontalResult;

        try
        {
            return await _vertical!.RecognizeAsync(recognitionId, target, cancellationToken, region)
                .ConfigureAwait(false);
        }
        catch (WindowsPlatformException ex) when (ex.ErrorCode == ErrorCodes.OcrModelMissing)
        {
            return horizontalResult;
        }
    }

    private async Task<WordRecognitionResult> RecognizeAutoSingleCaptureAsync(
        ICapturedFrameWordRecognizer horizontal,
        ICapturedFrameWordRecognizer? vertical,
        IOcrOrientationDetector orientationDetector,
        IWindowFrameCapture capture,
        Guid recognitionId,
        WindowTarget target,
        ScreenRect? region,
        CancellationToken cancellationToken)
    {
        int frameWidth = target.Bounds.Width, frameHeight = target.Bounds.Height;
        var crop = CropRegion.Resolve(region, frameWidth, frameHeight);

        try
        {
            var frame = await capture.CaptureAsync(target, cancellationToken, crop).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();

            var cacheEngineId = vertical is null ? AutoHorizontalOnlyEngineId : AutoEngineId;
            if (_autoFrameCache.TryGet(target.Handle.Value, crop, frame, out var cachedLines, engineId: cacheEngineId))
            {
                _latestRecognizedFrame?.Record(target.Handle.Value, crop, frameWidth, frameHeight, frame);
                return new WordRecognitionResult(frameWidth, frameHeight, cachedLines);
            }

            var probe = orientationDetector.DetectOrientation(frame, cancellationToken);
            NotifyOrientationObserver(recognitionId, target, probe.Decision);
            var context = new OcrFrameContext(recognitionId, target, frame, crop, frameWidth, frameHeight);

            WordRecognitionResult result;
            var shouldCache = true;
            if (vertical is null || probe.Orientation == TextOrientation.Horizontal)
            {
                result = horizontal.RecognizeCapturedFrame(
                    context, probe.PreDetectedTextBoxes, updateFrameCache: false, cancellationToken);
            }
            else
            {
                try
                {
                    result = vertical.RecognizeCapturedFrame(
                        context, preDetectedBoxes: null, updateFrameCache: false, cancellationToken);
                }
                catch (WindowsPlatformException ex) when (ex.ErrorCode == ErrorCodes.OcrModelMissing)
                {
                    result = horizontal.RecognizeCapturedFrame(
                        context, probe.PreDetectedTextBoxes, updateFrameCache: false, cancellationToken);
                    // Do not cache the degraded fallback so newly installed vertical models take effect immediately.
                    shouldCache = false;
                }
            }

            if (shouldCache)
                _autoFrameCache.Remember(target.Handle.Value, crop, frame, result.Lines, engineId: cacheEngineId);
            return result;
        }
        catch
        {
            _latestRecognizedFrame?.Clear();
            throw;
        }
    }

    private void NotifyOrientationObserver(Guid recognitionId, WindowTarget target, OcrOrientationDecision? decision)
    {
        if (_orientationObserver is null || decision is not { } evaluated)
            return;

        try
        {
            _orientationObserver.OnOrientationEvaluated(recognitionId, target, evaluated);
        }
        catch (Exception)
        {
            // Observer failures must never disrupt OCR recognition results.
        }
    }

    private bool IsVerticalAvailable()
    {
        if (_vertical is null)
            return false;
        if (_isVerticalAvailable is not null)
            return _isVerticalAvailable();
        return _vertical is not ICapturedFrameWordRecognizer captured || captured.IsAvailable;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        _autoFrameCache.Clear();
        if (_ownsChildren)
        {
            (_horizontal as IDisposable)?.Dispose();
            (_vertical as IDisposable)?.Dispose();
            (_orientationDetector as IDisposable)?.Dispose();
        }
    }
}
