namespace KotobaSenpai.Core.Anki;

/// <summary>Rotation-independent, aspect-preserving, downscale-only screenshot dimension calculator.</summary>
public static class AnkiScreenshotSizing
{
    public static (int Width, int Height) ComputeTargetDimensions(
        int sourceWidth,
        int sourceHeight,
        AnkiScreenshotQuality quality)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sourceWidth);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sourceHeight);

        var profile = AnkiScreenshotQualityProfile.For(quality);
        var longEdge = Math.Max(sourceWidth, sourceHeight);
        var shortEdge = Math.Min(sourceWidth, sourceHeight);
        var scale = Math.Min(
            1.0,
            Math.Min(
                (double)profile.MaxLongEdge / longEdge,
                (double)profile.MaxShortEdge / shortEdge));

        if (scale >= 1.0)
            return (sourceWidth, sourceHeight);

        var isLandscape = sourceWidth >= sourceHeight;
        var maxWidth = isLandscape ? profile.MaxLongEdge : profile.MaxShortEdge;
        var maxHeight = isLandscape ? profile.MaxShortEdge : profile.MaxLongEdge;
        var targetWidth = Math.Clamp(
            (int)Math.Round(sourceWidth * scale, MidpointRounding.AwayFromZero),
            1,
            maxWidth);
        var targetHeight = Math.Clamp(
            (int)Math.Round(sourceHeight * scale, MidpointRounding.AwayFromZero),
            1,
            maxHeight);
        return (targetWidth, targetHeight);
    }
}
