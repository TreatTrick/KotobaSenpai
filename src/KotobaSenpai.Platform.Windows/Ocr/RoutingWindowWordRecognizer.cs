using KotobaSenpai.Core.Geometry;
using KotobaSenpai.Core.Ocr;
using KotobaSenpai.Core.TargetWindow;

namespace KotobaSenpai.Platform.Windows.Ocr;

/// <summary>
/// Routes OCR requests to either the horizontal recognizer (meikiocr) or the vertical recognizer (NDLOCR-Lite)
/// based on the active <see cref="TextOrientation"/>. Defaults to horizontal for zero regression.
/// </summary>
public sealed class RoutingWindowWordRecognizer : IWindowWordRecognizer, IDisposable
{
    private readonly IWindowWordRecognizer _horizontal;
    private readonly IWindowWordRecognizer? _vertical;
    private readonly Func<TextOrientation> _orientationSelector;
    private readonly bool _ownsChildren;
    private bool _disposed;

    public RoutingWindowWordRecognizer(
        IWindowWordRecognizer horizontal,
        IWindowWordRecognizer? vertical,
        Func<TextOrientation>? orientationSelector = null,
        bool ownsChildren = false)
    {
        _horizontal = horizontal ?? throw new ArgumentNullException(nameof(horizontal));
        _vertical = vertical;
        _orientationSelector = orientationSelector ?? (() => TextOrientation.Horizontal);
        _ownsChildren = ownsChildren;
    }

    public Task<WordRecognitionResult> RecognizeAsync(
        Guid recognitionId,
        WindowTarget target,
        CancellationToken cancellationToken = default,
        ScreenRect? region = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var orientation = _orientationSelector();
        var active = orientation == TextOrientation.Vertical && _vertical is not null
            ? _vertical
            : _horizontal;
        return active.RecognizeAsync(recognitionId, target, cancellationToken, region);
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        if (_ownsChildren)
        {
            (_horizontal as IDisposable)?.Dispose();
            (_vertical as IDisposable)?.Dispose();
        }
    }
}
