using KotobaSenpai.Core.Geometry;
using KotobaSenpai.Core.Ocr;

namespace KotobaSenpai.Platform.Windows.Ocr;

/// <summary>
/// Recognizer capability allowing an upper-level router to share one captured frame and optional pre-detected
/// text boxes without depending on concrete engine types.
/// </summary>
public interface ICapturedFrameWordRecognizer : IWindowWordRecognizer
{
    /// <summary>Whether the recognizer's required local runtime/model assets are currently available.</summary>
    bool IsAvailable { get; }

    /// <summary>Runs recognition against an already-captured frame, optionally reusing <paramref name="preDetectedBoxes"/>.</summary>
    WordRecognitionResult RecognizeCapturedFrame(
        OcrFrameContext context,
        IReadOnlyList<ScreenRect>? preDetectedBoxes = null,
        bool updateFrameCache = true,
        CancellationToken cancellationToken = default);
}
