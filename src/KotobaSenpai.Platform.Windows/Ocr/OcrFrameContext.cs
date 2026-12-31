using KotobaSenpai.Core.Geometry;
using KotobaSenpai.Core.TargetWindow;

namespace KotobaSenpai.Platform.Windows.Ocr;

/// <summary>Shared frame metadata passed between orientation detection, routing, and OCR recognizers.</summary>
public sealed record OcrFrameContext(
    Guid RecognitionId,
    WindowTarget Target,
    CapturedFrame Frame,
    ScreenRect? Crop,
    int FrameWidth,
    int FrameHeight)
{
    public int OffsetX => Crop?.X ?? 0;
    public int OffsetY => Crop?.Y ?? 0;
}
