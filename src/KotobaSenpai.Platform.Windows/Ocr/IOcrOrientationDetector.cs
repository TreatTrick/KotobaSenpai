using KotobaSenpai.Core.Geometry;
using KotobaSenpai.Core.Ocr;
using KotobaSenpai.Core.TargetWindow;

namespace KotobaSenpai.Platform.Windows.Ocr;

/// <summary>Result of probing a frame's dominant reading orientation, optionally carrying reusable detected boxes.</summary>
public sealed record OcrOrientationProbeResult(
    TextOrientation Orientation,
    IReadOnlyList<ScreenRect>? PreDetectedTextBoxes = null,
    OcrOrientationDecision? Decision = null);

/// <summary>Determines the dominant reading orientation of a captured frame independently of any specific OCR recognizer.</summary>
public interface IOcrOrientationDetector
{
    OcrOrientationProbeResult DetectOrientation(CapturedFrame frame, CancellationToken cancellationToken = default);
}
