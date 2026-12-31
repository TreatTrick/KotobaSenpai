using KotobaSenpai.Core.Settings;

namespace KotobaSenpai.Core.Ocr;

/// <summary>Shared storage contract and fallback for the active OCR orientation mode.</summary>
public static class OcrOrientationSettings
{
    public const string OrientationKey = "OcrTextOrientation";
    public const OcrOrientationMode DefaultMode = OcrOrientationMode.Auto;

    /// <summary>Parses a stored orientation mode value, defaulting safely to <see cref="OcrOrientationMode.Auto"/>.</summary>
    public static OcrOrientationMode Resolve(string? raw)
        => Enum.TryParse<OcrOrientationMode>(raw, ignoreCase: true, out var parsed)
            && Enum.IsDefined(parsed)
                ? parsed
                : DefaultMode;

    public static OcrOrientationMode Load(ISettingsService settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return Resolve(settings.GetValue(OrientationKey));
    }

    public static void Save(ISettingsService settings, OcrOrientationMode mode)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (!Enum.IsDefined(mode))
            throw new ArgumentOutOfRangeException(nameof(mode), mode, "Unsupported OCR orientation mode.");
        settings.SetValue(OrientationKey, mode.ToString());
    }
}
