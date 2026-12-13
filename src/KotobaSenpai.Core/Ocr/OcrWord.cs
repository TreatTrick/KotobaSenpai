using KotobaSenpai.Core.Geometry;
namespace KotobaSenpai.Core.Ocr;

/// <summary>A character returned by OCR and its physical-pixel position in the capture frame. The meikiocr engine outputs character-level granularity.</summary>
public sealed record OcrWord
{
    public OcrWord(string? text, ScreenRect frameBounds, float confidence = 1.0f)
    {
        if (string.IsNullOrWhiteSpace(text))
            throw new ArgumentException("OCR word must not be empty.", nameof(text));
        if (float.IsNaN(confidence) || confidence < 0f || confidence > 1f)
            throw new ArgumentOutOfRangeException(nameof(confidence), confidence, "OCR confidence must be within [0, 1].");

        Text = text.Trim();
        FrameBounds = frameBounds;
        Confidence = confidence;
    }

    public string Text { get; }

    /// <summary>Position of this character relative to the captured target window, not the screen or selection region origin.</summary>
    public ScreenRect FrameBounds { get; }

    /// <summary>Raw OCR recognition confidence in the range [0, 1].</summary>
    public float Confidence { get; }
}
