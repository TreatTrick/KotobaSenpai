namespace KotobaSenpai.Core.Ocr;

/// <summary>User-selectable OCR reading-orientation routing mode.</summary>
public enum OcrOrientationMode
{
    /// <summary>Automatically route horizontal text to meikiocr and vertical text to NDLOCR-Lite when installed.</summary>
    Auto = 0,

    /// <summary>Always use horizontal OCR (meikiocr).</summary>
    Horizontal = 1,

    /// <summary>Always use vertical OCR (NDLOCR-Lite).</summary>
    Vertical = 2,
}
