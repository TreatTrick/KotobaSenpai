namespace KotobaSenpai.Core.Anki;

/// <summary>User-selectable JPEG compression tier for AnkiConnect screenshots.</summary>
public enum AnkiScreenshotQuality
{
    Compact480p = 0,
    Balanced720p = 1,
    Hd1080p = 2,
}

/// <summary>Resolved bounding box and JPEG quality parameters for an <see cref="AnkiScreenshotQuality"/> preset.</summary>
public sealed record AnkiScreenshotQualityProfile(
    AnkiScreenshotQuality Quality,
    int MaxLongEdge,
    int MaxShortEdge,
    int JpegQuality,
    string SettingValue)
{
    public static AnkiScreenshotQualityProfile Compact480p { get; } = new(
        AnkiScreenshotQuality.Compact480p,
        MaxLongEdge: 854,
        MaxShortEdge: 480,
        JpegQuality: 80,
        SettingValue: "480p");

    public static AnkiScreenshotQualityProfile Balanced720p { get; } = new(
        AnkiScreenshotQuality.Balanced720p,
        MaxLongEdge: 1280,
        MaxShortEdge: 720,
        JpegQuality: 82,
        SettingValue: "720p");

    public static AnkiScreenshotQualityProfile Hd1080p { get; } = new(
        AnkiScreenshotQuality.Hd1080p,
        MaxLongEdge: 1920,
        MaxShortEdge: 1080,
        JpegQuality: 85,
        SettingValue: "1080p");

    public static AnkiScreenshotQualityProfile For(AnkiScreenshotQuality quality) => quality switch
    {
        AnkiScreenshotQuality.Compact480p => Compact480p,
        AnkiScreenshotQuality.Hd1080p => Hd1080p,
        _ => Balanced720p,
    };

    public static string ToSettingValue(AnkiScreenshotQuality quality)
        => For(quality).SettingValue;

    public static AnkiScreenshotQuality Parse(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return AnkiScreenshotQuality.Balanced720p;

        return raw.Trim().ToLowerInvariant() switch
        {
            "480p" or "compact480p" => AnkiScreenshotQuality.Compact480p,
            "1080p" or "hd1080p" => AnkiScreenshotQuality.Hd1080p,
            _ => AnkiScreenshotQuality.Balanced720p,
        };
    }
}
