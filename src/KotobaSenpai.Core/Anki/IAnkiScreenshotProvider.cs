namespace KotobaSenpai.Core.Anki;

/// <summary>Optional port that encodes the most recently recognized frame as a PNG screenshot for Anki cards.</summary>
public interface IAnkiScreenshotProvider
{
    AnkiScreenshotData? TryCaptureCurrentScreenshot(string word);
}
