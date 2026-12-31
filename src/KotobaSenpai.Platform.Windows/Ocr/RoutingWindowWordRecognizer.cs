using KotobaSenpai.Core.Errors;
using KotobaSenpai.Core.Geometry;
using KotobaSenpai.Core.Ocr;
using KotobaSenpai.Core.TargetWindow;
using KotobaSenpai.Platform.Windows.Capture;
using KotobaSenpai.Platform.Windows.Ocr.NdlocrLite;

namespace KotobaSenpai.Platform.Windows.Ocr;

/// <summary>
/// Routes OCR requests between horizontal (meikiocr) and vertical (NDLOCR-Lite) recognizers according to the active
/// <see cref="OcrOrientationMode"/>. In <see cref="OcrOrientationMode.Auto"/> mode, horizontal frames stay on meikiocr
/// with zero extra detection overhead, vertical frames route to NDLOCR-Lite when installed, and missing vertical models
/// gracefully stay on meikiocr without throwing <see cref="ErrorCodes.OcrModelMissing"/>.
/// </summary>
public sealed class RoutingWindowWordRecognizer : IWindowWordRecognizer, IDisposable
{
    public const string AutoEngineId = "auto";

    private readonly IWindowWordRecognizer _horizontal;
    private readonly IWindowWordRecognizer? _vertical;
    private readonly Func<OcrOrientationMode> _modeSelector;
    private readonly bool _ownsChildren;
    private readonly Func<bool>? _isVerticalAvailable;
    private readonly IWindowFrameCapture? _capture;
    private readonly LatestRecognizedFrame? _latestRecognizedFrame;
    private readonly OcrFrameCache<OcrLine> _autoFrameCache = new();
    private int _disposed;

    public RoutingWindowWordRecognizer(
        IWindowWordRecognizer horizontal,
        IWindowWordRecognizer? vertical,
        Func<OcrOrientationMode>? modeSelector = null,
        bool ownsChildren = false,
        Func<bool>? isVerticalAvailable = null,
        IWindowFrameCapture? capture = null,
        LatestRecognizedFrame? latestRecognizedFrame = null)
    {
        _horizontal = horizontal ?? throw new ArgumentNullException(nameof(horizontal));
        _vertical = vertical;
        _modeSelector = modeSelector ?? (() => OcrOrientationMode.Auto);
        _ownsChildren = ownsChildren;
        _isVerticalAvailable = isVerticalAvailable;
        _capture = capture;
        _latestRecognizedFrame = latestRecognizedFrame;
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
            return await _horizontal.RecognizeAsync(recognitionId, target, cancellationToken, region).ConfigureAwait(false);

        if (_horizontal is MeikiOcrWordRecognizer meiki
            && _vertical is NdlocrLiteWordRecognizer ndlocr
            && _capture is not null)
        {
            return await RecognizeAutoSingleCaptureAsync(
                meiki, ndlocr, _capture, recognitionId, target, region, cancellationToken).ConfigureAwait(false);
        }

        // Generic fallback for custom/test recognizers: try horizontal first, then vertical only when no lines were found.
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
        MeikiOcrWordRecognizer meiki,
        NdlocrLiteWordRecognizer ndlocr,
        IWindowFrameCapture capture,
        Guid recognitionId,
        WindowTarget target,
        ScreenRect? region,
        CancellationToken cancellationToken)
    {
        int frameWidth = target.Bounds.Width, frameHeight = target.Bounds.Height;
        var crop = CropRegion.Resolve(region, frameWidth, frameHeight);
        var offsetX = crop?.X ?? 0;
        var offsetY = crop?.Y ?? 0;

        try
        {
            var frame = await capture.CaptureAsync(target, cancellationToken, crop).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();

            if (_autoFrameCache.TryGet(target.Handle, crop, frame, out var cachedLines, engineId: AutoEngineId))
            {
                _latestRecognizedFrame?.Record(target.Handle, crop, frameWidth, frameHeight, frame);
                return new WordRecognitionResult(frameWidth, frameHeight, cachedLines);
            }

            var probe = meiki.TryAutoRecognizeCapturedFrame(
                recognitionId, target, frame, crop, frameWidth, frameHeight, offsetX, offsetY,
                allowVerticalRedirect: true, cancellationToken);

            WordRecognitionResult result;
            var shouldCache = true;
            if (!probe.ShouldUseVertical && probe.Result is not null)
            {
                result = probe.Result;
            }
            else
            {
                try
                {
                    result = ndlocr.RecognizeCapturedFrame(
                        recognitionId, target, frame, crop, frameWidth, frameHeight, offsetX, offsetY,
                        updateFrameCache: false, cancellationToken);
                }
                catch (WindowsPlatformException ex) when (ex.ErrorCode == ErrorCodes.OcrModelMissing)
                {
                    var fallback = meiki.TryAutoRecognizeCapturedFrame(
                        recognitionId, target, frame, crop, frameWidth, frameHeight, offsetX, offsetY,
                        allowVerticalRedirect: false, cancellationToken);
                    result = fallback.Result ?? new WordRecognitionResult(frameWidth, frameHeight, []);
                    // Do not cache the degraded fallback so newly installed vertical models take effect immediately.
                    shouldCache = false;
                }
            }

            if (shouldCache)
                _autoFrameCache.Remember(target.Handle, crop, frame, result.Lines, engineId: AutoEngineId);
            return result;
        }
        catch
        {
            _latestRecognizedFrame?.Clear();
            throw;
        }
    }

    private bool IsVerticalAvailable()
    {
        if (_vertical is null)
            return false;
        if (_isVerticalAvailable is not null)
            return _isVerticalAvailable();
        return _vertical is not NdlocrLiteWordRecognizer ndlocr || ndlocr.GetModelStatus().IsAvailable;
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
        }
    }
}
