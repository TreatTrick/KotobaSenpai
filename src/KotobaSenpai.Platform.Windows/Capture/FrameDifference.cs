using KotobaSenpai.Core.TargetWindow;

namespace KotobaSenpai.Platform.Windows.Capture;

internal static class FrameDifference
{
    /// <summary>Per-channel RGB delta ignored to suppress video compression noise and Live2D micro-jitter.</summary>
    internal const int DefaultChannelTolerance = 8;

    public static bool Exceeds(
        CapturedFrame? previous,
        CapturedFrame current,
        double threshold,
        int channelTolerance = DefaultChannelTolerance)
    {
        ArgumentNullException.ThrowIfNull(current);
        if (previous is null)
            return false;
        if (previous.Width != current.Width || previous.Height != current.Height)
            return true;

        threshold = Math.Clamp(threshold, 0, 1);
        channelTolerance = Math.Max(0, channelTolerance);
        var previousPixels = previous.Bgra32.Span;
        var currentPixels = current.Bgra32.Span;
        var changedPixels = 0;
        var pixelCount = checked(current.Width * current.Height);
        for (var pixel = 0; pixel < pixelCount; pixel++)
        {
            var offset = pixel * 4;
            if (Math.Abs(previousPixels[offset] - currentPixels[offset]) > channelTolerance
                || Math.Abs(previousPixels[offset + 1] - currentPixels[offset + 1]) > channelTolerance
                || Math.Abs(previousPixels[offset + 2] - currentPixels[offset + 2]) > channelTolerance)
                changedPixels++;
        }

        return changedPixels > 0 && (double)changedPixels / pixelCount >= threshold;
    }
}
