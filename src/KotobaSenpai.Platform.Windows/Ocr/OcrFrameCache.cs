using KotobaSenpai.Core.Geometry;
using KotobaSenpai.Core.TargetWindow;
using KotobaSenpai.Platform.Windows.Ocr.MeikiOcr;

namespace KotobaSenpai.Platform.Windows.Ocr;

/// <summary>
/// Short-lived cache of the latest OCR result, keyed by target handle, resolved crop, frame size and bit-exact pixels.
/// <see cref="KotobaSenpai.Core.Ocr.StableWindowWordRecognizer"/> re-captures the same static frame several times inside
/// its confirmation window; reusing the cached lines skips those redundant CPU ONNX passes for the price of one SIMD byte
/// comparison. Any pixel change executes a fresh inference, so a typewriter advancing one character is never missed.
/// </summary>
internal sealed class OcrFrameCache(TimeProvider? clock = null)
{
    /// <summary>How long one cached frame stays reusable.</summary>
    internal static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(2);

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly object _gate = new();
    private Entry? _entry;

    /// <summary>Returns the cached lines when the captured frame is bit-identical to the previous one inside the lifetime.</summary>
    internal bool TryGet(nint handle, ScreenRect? crop, CapturedFrame frame, out IReadOnlyList<MeikiLine> lines)
    {
        ArgumentNullException.ThrowIfNull(frame);
        lock (_gate)
        {
            lines = Array.Empty<MeikiLine>();
            if (_entry is not { } entry)
                return false;
            if (entry.Handle == handle
                && entry.Crop == crop
                && entry.Width == frame.Width
                && entry.Height == frame.Height
                && _clock.GetElapsedTime(entry.Timestamp) <= Lifetime
                && frame.Bgra32.Span.SequenceEqual(entry.Bgra32))
            {
                lines = entry.Lines;
                return true;
            }
            // Drop the stale pixels immediately instead of pinning a multi-megabyte buffer until the next capture.
            _entry = null;
            return false;
        }
    }

    /// <summary>Replaces the cached entry with the frame that was just recognized.</summary>
    internal void Remember(nint handle, ScreenRect? crop, CapturedFrame frame, IReadOnlyList<MeikiLine> lines)
    {
        ArgumentNullException.ThrowIfNull(frame);
        ArgumentNullException.ThrowIfNull(lines);
        var entry = new Entry(handle, crop, frame.Width, frame.Height,
            frame.Bgra32.ToArray(), lines, _clock.GetTimestamp());
        lock (_gate)
            _entry = entry;
    }

    /// <summary>Drops the cached entry so the next recognition always runs inference.</summary>
    internal void Clear()
    {
        lock (_gate)
            _entry = null;
    }

    private sealed record Entry(nint Handle, ScreenRect? Crop, int Width, int Height,
        byte[] Bgra32, IReadOnlyList<MeikiLine> Lines, long Timestamp);
}
