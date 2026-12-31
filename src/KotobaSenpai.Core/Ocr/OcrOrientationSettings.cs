using KotobaSenpai.Core.Geometry;

using KotobaSenpai.Core.Settings;

namespace KotobaSenpai.Core.Ocr;

/// <summary>Shared storage contract and fallback for the active OCR reading orientation.</summary>
public static class OcrOrientationSettings
{
    public const string OrientationKey = "OcrTextOrientation";
    public const TextOrientation DefaultOrientation = TextOrientation.Horizontal;

    /// <summary>Parses a stored orientation value, defaulting safely to <see cref="TextOrientation.Horizontal"/>.</summary>
    public static TextOrientation Resolve(string? raw)
        => Enum.TryParse<TextOrientation>(raw, ignoreCase: true, out var parsed)
            && Enum.IsDefined(parsed)
                ? parsed
                : DefaultOrientation;

    public static TextOrientation Load(ISettingsService settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return Resolve(settings.GetValue(OrientationKey));
    }

    public static void Save(ISettingsService settings, TextOrientation orientation)
    {
        ArgumentNullException.ThrowIfNull(settings);
        settings.SetValue(OrientationKey, orientation.ToString());
    }
}
