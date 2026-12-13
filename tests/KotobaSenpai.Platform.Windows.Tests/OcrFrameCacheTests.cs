using KotobaSenpai.Core.Geometry;
using KotobaSenpai.Core.TargetWindow;
using KotobaSenpai.Platform.Windows.Ocr;
using KotobaSenpai.Platform.Windows.Ocr.MeikiOcr;

namespace KotobaSenpai.Platform.Windows.Tests;

public sealed class OcrFrameCacheTests
{
    [Fact]
    public void Bit_identical_frames_inside_the_window_reuse_the_previous_result()
    {
        var clock = new ManualClock();
        var cache = new OcrFrameCache(clock);
        var lines = Lines("あ");
        var first = Frame(1);
        cache.Remember(Target, null, first, lines);

        clock.Advance(TimeSpan.FromMilliseconds(400));
        var second = Frame(1);

        Assert.True(cache.TryGet(Target, null, second, out var reused));
        Assert.Same(lines, reused);
    }

    [Fact]
    public void A_single_changed_pixel_runs_fresh_inference()
    {
        var clock = new ManualClock();
        var cache = new OcrFrameCache(clock);
        cache.Remember(Target, null, Frame(1), Lines("あ"));

        Assert.False(cache.TryGet(Target, null, Frame(2), out _));
    }

    [Fact]
    public void An_expired_entry_runs_fresh_inference()
    {
        var clock = new ManualClock();
        var cache = new OcrFrameCache(clock);
        cache.Remember(Target, null, Frame(1), Lines("あ"));

        clock.Advance(OcrFrameCache.Lifetime + TimeSpan.FromMilliseconds(1));

        Assert.False(cache.TryGet(Target, null, Frame(1), out _));
    }

    [Fact]
    public void A_different_target_crop_or_size_never_matches()
    {
        var clock = new ManualClock();
        var cache = new OcrFrameCache(clock);
        var crop = new ScreenRect(10, 10, 20, 20);
        cache.Remember(Target, crop, Frame(1), Lines("あ"));

        Assert.False(cache.TryGet((nint)43, crop, Frame(1), out _));
        cache.Remember(Target, crop, Frame(1), Lines("あ"));
        Assert.False(cache.TryGet(Target, null, Frame(1), out _));
        cache.Remember(Target, crop, Frame(1), Lines("あ"));
        Assert.False(cache.TryGet(Target, new ScreenRect(10, 10, 30, 20), Frame(1), out _));
        cache.Remember(Target, crop, Frame(1), Lines("あ"));
        Assert.False(cache.TryGet(Target, crop, Frame(1, width: 3), out _));
        cache.Remember(Target, crop, Frame(1), Lines("あ"));
        Assert.True(cache.TryGet(Target, crop, Frame(1), out _));
    }

    [Fact]
    public void A_mismatched_frame_releases_the_cached_pixels_immediately()
    {
        var clock = new ManualClock();
        var cache = new OcrFrameCache(clock);
        cache.Remember(Target, null, Frame(1), Lines("あ"));

        Assert.False(cache.TryGet(Target, null, Frame(2), out _));

        // The stale buffer is released on the miss, so even the original frame no longer matches.
        Assert.False(cache.TryGet(Target, null, Frame(1), out _));
    }

    [Fact]
    public void Clearing_drops_the_entry()
    {
        var clock = new ManualClock();
        var cache = new OcrFrameCache(clock);
        cache.Remember(Target, null, Frame(1), Lines("あ"));

        cache.Clear();

        Assert.False(cache.TryGet(Target, null, Frame(1), out _));
    }

    private const nint Target = (nint)42;

    private static CapturedFrame Frame(byte value, int width = 2)
        => new(width, 2, Enumerable.Repeat(value, width * 2 * 4).ToArray());

    private static IReadOnlyList<MeikiLine> Lines(string text)
        => [new MeikiLine(text, [new MeikiChar(text[0], 0, 0, 1, 1, 0.9f)])];

    /// <summary>Deterministic single-threaded clock so the 2-second reuse window is exact.</summary>
    private sealed class ManualClock : TimeProvider
    {
        private long _timestamp;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => _timestamp;

        public void Advance(TimeSpan delta) => _timestamp += delta.Ticks;
    }
}
