using KotobaSenpai.Core.Geometry;
using KotobaSenpai.Core.Logging;
using KotobaSenpai.Core.Ocr;
using KotobaSenpai.Core.TargetWindow;
using KotobaSenpai.Platform.Windows.Capture;

namespace KotobaSenpai.Platform.Windows.Ocr;

/// <summary>
/// Wraps the stabilized window recognizer to capture and attach one frozen full client-area frame
/// on confirmed cropped recognitions when requested by the caller (without coupling OCR to Anki).
/// </summary>
public sealed class FullFrameCapturingWordRecognizer(
    IWindowWordRecognizer inner,
    IWindowFrameCapture capture,
    LatestRecognizedFrame latestRecognizedFrame,
    Func<bool>? shouldCaptureFullFrame = null,
    ILogger? logger = null) : IWindowWordRecognizer
{
    private readonly IWindowWordRecognizer _inner = inner ?? throw new ArgumentNullException(nameof(inner));
    private readonly IWindowFrameCapture _capture = capture ?? throw new ArgumentNullException(nameof(capture));
    private readonly LatestRecognizedFrame _latestRecognizedFrame = latestRecognizedFrame
        ?? throw new ArgumentNullException(nameof(latestRecognizedFrame));

    public async Task<WordRecognitionResult> RecognizeAsync(
        Guid recognitionId,
        WindowTarget target,
        CancellationToken cancellationToken = default,
        ScreenRect? region = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        var sequenceBefore = _latestRecognizedFrame.CurrentSequence;
        var result = await _inner
            .RecognizeAsync(recognitionId, target, cancellationToken, region)
            .ConfigureAwait(false);

        if (shouldCaptureFullFrame?.Invoke() != true)
            return result;

        var snapshot = _latestRecognizedFrame.Current;
        if (snapshot is null
            || snapshot.Sequence <= sequenceBefore
            || snapshot.Handle != target.Handle.Value
            || snapshot.FullClientFrame is not null)
        {
            return result;
        }

        try
        {
            var fullFrame = await _capture
                .CaptureAsync(target, cancellationToken, region: null)
                .ConfigureAwait(false);
            _latestRecognizedFrame.TryAttachFullClientFrame(
                snapshot.Sequence,
                snapshot.Handle,
                snapshot.ClientWidth,
                snapshot.ClientHeight,
                fullFrame);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger?.LogWarning(
                "[OCR] Failed to capture full client frame for recognition {0:N}: {1}",
                recognitionId,
                ex.Message);
        }

        return result;
    }
}
