using KotobaSenpai.Core.Geometry;
using KotobaSenpai.Core.TargetWindow;

namespace KotobaSenpai.Platform.Windows.Ocr;

/// <summary>Detects candidate text bounding boxes in a captured frame without performing character recognition.</summary>
public interface ITextBoxDetector
{
    IReadOnlyList<ScreenRect> DetectTextBoxes(CapturedFrame frame, CancellationToken cancellationToken = default);
}
