using KotobaSenpai.Core.Geometry;
using KotobaSenpai.Core.TargetWindow;
using KotobaSenpai.Platform.Windows.Ocr.MeikiOcr;

namespace KotobaSenpai.Platform.Windows.Ocr;

/// <summary>
/// Short-lived cache of the latest OCR result, keyed by engine id, target handle, resolved crop, frame size and pixel content.
/// <see cref="KotobaSenpai.Core.Ocr.StableWindowWordRecognizer"/> re-captures the same static frame several times inside
/// its confirmation window; reusing the cached lines skips those redundant CPU ONNX passes for the price of one SIMD byte
/// comparison. Frames that differ only inside a tiny localized region (a blinking click-to-continue icon, background
/// shimmer) also reuse the cached lines, but only after the diff is classified as an in-place animation: a single newly
/// settled character stays static on the next poll and still forces a fresh inference, so typewriter text is never lost.
/// </summary>
internal class OcrFrameCache<TLine>(TimeProvider? clock = null)
{
    /// <summary>How long one cached frame stays reusable.</summary>
    internal static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(2);

    /// <summary>Per-channel difference above which a pixel counts as changed during the localized diff scan.</summary>
    internal const int ChannelDeltaThreshold = 8;

    /// <summary>Largest share of pixels a localized micro-change may touch.</summary>
    internal const double MicroPixelRatio = 0.002;

    /// <summary>Largest share of the frame a localized micro-change box may cover.</summary>
    internal const double MicroBoxAreaRatio = 0.005;

    /// <summary>Smallest allowed micro-change box axis, so small frames still tolerate their own tiny icons.</summary>
    internal const int MinimumMicroAxisLimit = 96;

    /// <summary>Largest micro-change box width as a share of the frame width.</summary>
    internal const double MicroWidthRatio = 0.06;

    /// <summary>Largest micro-change box height as a share of the frame height.</summary>
    internal const double MicroHeightRatio = 0.08;

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly object _gate = new();
    private Entry? _entry;
    private MicroPatch? _pendingMicro;
    private MicroPatch? _alternatePhase;
    private PendingAlternate? _pendingAlternate;

    internal bool HasEntry
    {
        get
        {
            lock (_gate)
                return _entry is not null;
        }
    }

    /// <summary>
    /// Returns the cached lines when the captured frame matches the previous one inside the lifetime, either bit-exactly or
    /// as a localized micro-change classified as an oscillating animation instead of a newly settled character.
    /// </summary>
    internal bool TryGet(nint handle, ScreenRect? crop, CapturedFrame frame, out IReadOnlyList<TLine> lines, string engineId = "meikiocr")
    {
        ArgumentNullException.ThrowIfNull(frame);
        lock (_gate)
        {
            lines = Array.Empty<TLine>();
            if (_entry is not { } entry)
                return false;
            if (!string.Equals(entry.EngineId, engineId, StringComparison.Ordinal)
                || entry.Handle != handle
                || entry.Crop != crop
                || entry.Width != frame.Width
                || entry.Height != frame.Height
                || _clock.GetElapsedTime(entry.Timestamp) > Lifetime)
            {
                Reset();
                return false;
            }

            var current = frame.Bgra32.Span;
            if (current.SequenceEqual(entry.Bgra32))
            {
                // The frame is exactly the recognized one, so any pending micro-change verification is moot.
                _pendingMicro = null;
                _pendingAlternate = null;
                lines = entry.Lines;
                return true;
            }

            if (!TryMeasureMicroDiff(entry.Bgra32, current, frame.Width, frame.Height, out var diffBox))
            {
                // A non-localized change needs a fresh read of the frame; drop every cached buffer immediately.
                Reset();
                return false;
            }

            if (diffBox.IsEmpty)
            {
                // Only alpha or sub-threshold per-channel noise differs, which cannot change what the OCR engine sees.
                _pendingMicro = null;
                _pendingAlternate = null;
                lines = entry.Lines;
                return true;
            }

            // A cursor toggling back to the phase that was already recognized without OCR.
            if (_alternatePhase is { } alternate
                && alternate.Box.Contains(diffBox)
                && MatchesPatch(current, frame.Width, alternate))
            {
                _pendingMicro = null;
                _pendingAlternate = null;
                lines = entry.Lines;
                return true;
            }

            // First sighting of a localized change: reuse once and defer, so the follow-up poll can tell a settled
            // character from a changing icon.
            if (_pendingMicro is not { } pending)
            {
                _pendingMicro = CapturePatch(current, frame.Width, diffBox);
                lines = entry.Lines;
                return true;
            }

            var union = pending.Box.Union(diffBox);
            if (!WithinMicroBounds(union, frame.Width, frame.Height))
            {
                // The change jumped or spread outside one localized icon box; run a fresh OCR without retaining an
                // alternate cursor phase.
                Reset();
                return false;
            }

            if (!MatchesPatch(current, frame.Width, pending))
            {
                // The changed pixels keep moving inside the same micro-box: an animation, so keep reusing the result.
                _pendingMicro = CapturePatch(current, frame.Width, union);
                lines = entry.Lines;
                return true;
            }

            // The pixels settled inside the micro-box (a typed character or a two-state cursor hold): OCR is required.
            // Stage the small prior/current patches so Remember keeps an alternate cursor phase only if this exact frame
            // finishes OCR cleanly.
            var key = new FrameKey(entry.EngineId, entry.Handle, entry.Crop, entry.Width, entry.Height);
            _pendingAlternate = new PendingAlternate(
                key,
                CapturePatch(entry.Bgra32, frame.Width, diffBox),
                CapturePatch(current, frame.Width, diffBox),
                _clock.GetTimestamp());
            _alternatePhase = null;
            _pendingMicro = null;
            _entry = null;
            return false;
        }
    }

    /// <summary>Replaces the cached entry with the frame that was just recognized.</summary>
    internal void Remember(nint handle, ScreenRect? crop, CapturedFrame frame, IReadOnlyList<TLine> lines, string engineId = "meikiocr")
    {
        ArgumentNullException.ThrowIfNull(frame);
        ArgumentNullException.ThrowIfNull(lines);
        var entry = new Entry(engineId, handle, crop, frame.Width, frame.Height,
            frame.Bgra32.ToArray(), lines, _clock.GetTimestamp());
        lock (_gate)
        {
            // Promote the diff-box patch captured before the micro-change miss only when Remember completes within the
            // cache lifetime for the exact missed frame, so cancelled/failed runs never leak a stale cursor phase.
            _alternatePhase = _pendingAlternate is { } pending
                && pending.Key == new FrameKey(engineId, handle, crop, frame.Width, frame.Height)
                && _clock.GetElapsedTime(pending.Timestamp) <= Lifetime
                && MatchesPatch(frame.Bgra32.Span, frame.Width, pending.ExpectedCurrentPatch)
                ? pending.PreviousPatch
                : null;
            _pendingMicro = null;
            _pendingAlternate = null;
            _entry = entry;
        }
    }

    /// <summary>Drops the cached entry so the next recognition always runs inference.</summary>
    internal void Clear()
    {
        lock (_gate)
            Reset();
    }

    private void Reset()
    {
        _entry = null;
        _pendingMicro = null;
        _alternatePhase = null;
        _pendingAlternate = null;
    }

    /// <summary>
    /// Single-pass scan for a localized change: returns <c>true</c> with the changed bounding box while every changed
    /// pixel stays inside the micro-jitter limits, and <c>false</c> as soon as any limit is exceeded or the change is too
    /// wide to be one icon. Alpha is ignored because it does not affect the OCR engine.
    /// </summary>
    private static bool TryMeasureMicroDiff(ReadOnlySpan<byte> previous, ReadOnlySpan<byte> current,
        int width, int height, out MicroBox box)
    {
        box = default;
        var totalPixels = checked(width * height);
        var pixelLimit = MicroPixelRatio * totalPixels;
        var areaLimit = MicroBoxAreaRatio * totalPixels;
        var widthLimit = Math.Max(MinimumMicroAxisLimit, (int)(width * MicroWidthRatio));
        var heightLimit = Math.Max(MinimumMicroAxisLimit, (int)(height * MicroHeightRatio));

        var changed = 0;
        var minX = width;
        var minY = height;
        var maxX = -1;
        var maxY = -1;
        for (var y = 0; y < height; y++)
        {
            var rowOffset = y * width * 4;
            for (var x = 0; x < width; x++)
            {
                var offset = rowOffset + (x * 4);
                if (Math.Abs(previous[offset] - current[offset]) <= ChannelDeltaThreshold
                    && Math.Abs(previous[offset + 1] - current[offset + 1]) <= ChannelDeltaThreshold
                    && Math.Abs(previous[offset + 2] - current[offset + 2]) <= ChannelDeltaThreshold)
                {
                    continue;
                }

                changed++;
                if (changed > pixelLimit)
                    return false;
                if (x < minX) minX = x;
                if (x > maxX) maxX = x;
                if (y < minY) minY = y;
                if (y > maxY) maxY = y;
                var boxWidth = maxX - minX + 1;
                var boxHeight = maxY - minY + 1;
                if (boxWidth > widthLimit || boxHeight > heightLimit)
                    return false;
                if ((long)boxWidth * boxHeight > areaLimit)
                    return false;
            }
        }

        if (changed == 0)
            return true;
        box = new MicroBox(minX, minY, maxX - minX + 1, maxY - minY + 1);
        return true;
    }

    /// <summary>Whether a diff box still fits the micro-jitter limits used to accept an in-place animation.</summary>
    private static bool WithinMicroBounds(MicroBox box, int width, int height)
    {
        if (box.Width > Math.Max(MinimumMicroAxisLimit, (int)(width * MicroWidthRatio)))
            return false;
        if (box.Height > Math.Max(MinimumMicroAxisLimit, (int)(height * MicroHeightRatio)))
            return false;
        return (double)box.Area / checked(width * height) <= MicroBoxAreaRatio;
    }

    /// <summary>Copies the pixels of one micro box into a compact patch buffer (at most 0.5% of a frame).</summary>
    private static MicroPatch CapturePatch(ReadOnlySpan<byte> pixels, int width, MicroBox box)
    {
        var rowBytes = box.Width * 4;
        var patch = new byte[rowBytes * box.Height];
        for (var y = 0; y < box.Height; y++)
        {
            var sourceOffset = (((box.Y + y) * width) + box.X) * 4;
            pixels.Slice(sourceOffset, rowBytes).CopyTo(patch.AsSpan(y * rowBytes, rowBytes));
        }
        return new MicroPatch(box, patch);
    }

    /// <summary>Whether the current pixels inside the patch box equal the patch within the channel tolerance.</summary>
    private static bool MatchesPatch(ReadOnlySpan<byte> current, int width, MicroPatch patch)
    {
        var box = patch.Box;
        for (var y = 0; y < box.Height; y++)
        {
            var currentRowOffset = ((box.Y + y) * width) * 4;
            var patchRowOffset = y * box.Width * 4;
            for (var x = 0; x < box.Width; x++)
            {
                var currentOffset = currentRowOffset + ((x + box.X) * 4);
                var patchOffset = patchRowOffset + (x * 4);
                if (Math.Abs(patch.Bgra32[patchOffset] - current[currentOffset]) > ChannelDeltaThreshold
                    || Math.Abs(patch.Bgra32[patchOffset + 1] - current[currentOffset + 1]) > ChannelDeltaThreshold
                    || Math.Abs(patch.Bgra32[patchOffset + 2] - current[currentOffset + 2]) > ChannelDeltaThreshold)
                {
                    return false;
                }
            }
        }
        return true;
    }

    private readonly record struct FrameKey(string EngineId, nint Handle, ScreenRect? Crop, int Width, int Height);

    private readonly record struct MicroBox(int X, int Y, int Width, int Height)
    {
        public bool IsEmpty => Width <= 0 || Height <= 0;

        public int Right => X + Width;

        public int Bottom => Y + Height;

        public int Area => checked(Width * Height);

        public bool Contains(MicroBox other)
            => other.X >= X && other.Y >= Y && other.Right <= Right && other.Bottom <= Bottom;

        public MicroBox Union(MicroBox other)
        {
            var left = Math.Min(X, other.X);
            var top = Math.Min(Y, other.Y);
            var right = Math.Max(Right, other.Right);
            var bottom = Math.Max(Bottom, other.Bottom);
            return new MicroBox(left, top, right - left, bottom - top);
        }
    }

    private sealed record MicroPatch(MicroBox Box, byte[] Bgra32);

    private sealed record PendingAlternate(
        FrameKey Key,
        MicroPatch PreviousPatch,
        MicroPatch ExpectedCurrentPatch,
        long Timestamp);

    private sealed record Entry(string EngineId, nint Handle, ScreenRect? Crop, int Width, int Height,
        byte[] Bgra32, IReadOnlyList<TLine> Lines, long Timestamp);
}

/// <summary>Non-generic alias for <see cref="MeikiLine"/> frame caching used by meikiocr.</summary>
internal sealed class OcrFrameCache(TimeProvider? clock = null) : OcrFrameCache<MeikiLine>(clock);
