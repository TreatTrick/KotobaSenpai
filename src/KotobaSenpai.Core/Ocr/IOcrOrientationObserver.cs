using KotobaSenpai.Core.TargetWindow;

namespace KotobaSenpai.Core.Ocr;

/// <summary>Receives structured orientation evaluations emitted during Auto-mode OCR routing.</summary>
public interface IOcrOrientationObserver
{
    void OnOrientationEvaluated(WindowTarget target, OcrOrientationDecision decision);

    /// <summary>Receives an orientation evaluation tagged with the owning recognition request identifier.</summary>
    void OnOrientationEvaluated(Guid recognitionId, WindowTarget target, OcrOrientationDecision decision)
        => OnOrientationEvaluated(target, decision);
}
