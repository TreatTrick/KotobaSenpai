namespace KotobaSenpai.Core.Anki;

/// <summary>Pinned immutable reference to a recognized frame that can be encoded after duplicate checks.</summary>
public interface IAnkiScreenshotCapture
{
    AnkiScreenshotData? Encode(AnkiScreenshotQuality quality);
}

/// <summary>Optional port that captures an immutable reference to the latest recognized frame for Anki cards.</summary>
public interface IAnkiScreenshotProvider
{
    IAnkiScreenshotCapture? CaptureCurrentReference();
}
