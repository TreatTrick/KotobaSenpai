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
        cache.Remember(Target, null, Frame(0), Lines("あ"));

        // 1 of 4 pixels is 25% of a 2x2 frame: far outside the 0.2% micro-jitter budget.
        Assert.False(cache.TryGet(Target, null, Frame(200), out _));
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
        cache.Remember(Target, null, Frame(0), Lines("あ"));

        Assert.False(cache.TryGet(Target, null, Frame(200), out _));

        // The stale buffer is released on the miss, so even the original frame no longer matches.
        Assert.False(cache.TryGet(Target, null, Frame(0), out _));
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

    [Fact]
    public void Continuous_in_place_animation_reuses_the_cached_lines()
    {
        var clock = new ManualClock();
        var cache = new OcrFrameCache(clock);
        var lines = Lines("あ");
        cache.Remember(Target, null, Scene(Cursor(0)), lines);

        // The cursor keeps moving one pixel at a time inside the same small box: an animation, not new text.
        Assert.True(cache.TryGet(Target, null, Scene(Cursor(1)), out var first));
        Assert.Same(lines, first);
        Assert.True(cache.TryGet(Target, null, Scene(Cursor(2)), out var second));
        Assert.Same(lines, second);

        // Once the animation freezes on a frame that was never recognized, one fresh inference is due.
        Assert.False(cache.TryGet(Target, null, Scene(Cursor(2)), out _));
    }

    [Fact]
    public void Two_state_on_off_cursor_reuses_the_cached_lines_across_toggles()
    {
        var clock = new ManualClock();
        var cache = new OcrFrameCache(clock);
        var lines = Lines("あ");
        var cursorOn = Scene(Cursor(0));
        var cursorOff = Scene();
        cache.Remember(Target, null, cursorOn, lines);

        // First sighting of the OFF phase is reused once so the follow-up poll can classify it.
        Assert.True(cache.TryGet(Target, null, cursorOff, out _));
        // The OFF phase stayed static, so it needs its own inference instead of the ON-phase lines.
        Assert.False(cache.TryGet(Target, null, cursorOff, out _));
        cache.Remember(Target, null, cursorOff, lines);

        // Toggling back to the already recognized ON phase hits the retained alternate patch.
        Assert.True(cache.TryGet(Target, null, cursorOn, out var toggledOn));
        Assert.Same(lines, toggledOn);
        // And a second toggle back to the OFF phase is bit-identical to the cached frame.
        Assert.True(cache.TryGet(Target, null, cursorOff, out var toggledOff));
        Assert.Same(lines, toggledOff);
    }

    [Fact]
    public void A_newly_settled_single_character_costs_one_deferred_poll_then_runs_fresh_inference()
    {
        var clock = new ManualClock();
        var cache = new OcrFrameCache(clock);
        var lines = Lines("あ");
        cache.Remember(Target, null, Scene(), lines);

        // A single character appears inside the micro-box: the first poll reuses the cache and defers.
        Assert.True(cache.TryGet(Target, null, Scene(Cursor(0)), out _));
        // It stays static on the follow-up poll, so it is a typed character and needs OCR.
        Assert.False(cache.TryGet(Target, null, Scene(Cursor(0)), out _));
        cache.Remember(Target, null, Scene(Cursor(0)), lines);
        // The frame that was just recognized is reused again.
        Assert.True(cache.TryGet(Target, null, Scene(Cursor(0)), out _));
    }

    [Fact]
    public void A_large_or_multi_character_change_misses_on_the_same_poll()
    {
        var clock = new ManualClock();
        var cache = new OcrFrameCache(clock);
        cache.Remember(Target, null, Scene(), Lines("あ"));

        var large = Pixels();
        Paint(large, 100, 100, 40, 40, 255);
        Assert.False(cache.TryGet(Target, null, Frame(200, 200, large), out _));

        cache.Remember(Target, null, Scene(), Lines("あ"));
        var twoCharacters = Pixels();
        Paint(twoCharacters, 10, 10, 5, 5, 255);
        Paint(twoCharacters, 150, 10, 5, 5, 255);
        Assert.False(cache.TryGet(Target, null, Frame(200, 200, twoCharacters), out _));
    }

    [Fact]
    public void An_expired_or_cleared_entry_does_not_reuse_micro_jitter_patches()
    {
        var clock = new ManualClock();
        var cache = new OcrFrameCache(clock);
        cache.Remember(Target, null, Scene(), Lines("あ"));
        Assert.True(cache.TryGet(Target, null, Scene(Cursor(0)), out _));

        clock.Advance(OcrFrameCache.Lifetime + TimeSpan.FromMilliseconds(1));
        Assert.False(cache.TryGet(Target, null, Scene(Cursor(0)), out _));

        cache.Remember(Target, null, Scene(), Lines("あ"));
        Assert.True(cache.TryGet(Target, null, Scene(Cursor(0)), out _));
        cache.Clear();
        Assert.False(cache.TryGet(Target, null, Scene(Cursor(0)), out _));
    }

    [Fact]
    public void A_micro_change_for_a_different_target_never_matches()
    {
        var clock = new ManualClock();
        var cache = new OcrFrameCache(clock);
        cache.Remember(Target, null, Scene(), Lines("あ"));
        Assert.True(cache.TryGet(Target, null, Scene(Cursor(0)), out _));

        Assert.False(cache.TryGet((nint)43, null, Scene(Cursor(0)), out _));
    }

    [Fact]
    public void An_abandoned_micro_change_miss_never_leaks_an_alternate_phase_to_a_later_frame()
    {
        var clock = new ManualClock();
        var cache = new OcrFrameCache(clock);
        var lines = Lines("あ");
        var cursorOn = Scene(Cursor(0));
        var cursorOff = Scene();
        cache.Remember(Target, null, cursorOn, lines);

        // Trigger a micro-change miss for cursorOff, but never call Remember (simulating a cancelled/failed OCR).
        Assert.True(cache.TryGet(Target, null, cursorOff, out _));
        Assert.False(cache.TryGet(Target, null, cursorOff, out _));

        // Later recognition remembers an unrelated scene where the cursor box pixels are 50 instead of 100.
        var laterScene = Scene(pixels => Paint(pixels, 0, 0, SceneWidth, SceneHeight, 50));
        cache.Remember(Target, null, laterScene, lines);

        // Toggling back to cursorOn must be treated as a fresh micro-change, not an alternate-phase hit.
        var returningToOldPatch = Scene(pixels =>
        {
            Paint(pixels, 0, 0, SceneWidth, SceneHeight, 50);
            Paint(pixels, CursorX, CursorY, CursorWidth, CursorHeight, 255);
        });
        Assert.True(cache.TryGet(Target, null, returningToOldPatch, out _));
        Assert.False(cache.TryGet(Target, null, returningToOldPatch, out _));
    }

    [Fact]
    public void An_alternate_phase_hit_clears_any_stale_pending_micro_change()
    {
        var clock = new ManualClock();
        var cache = new OcrFrameCache(clock);
        var lines = Lines("あ");
        var cursorOn = Scene(Cursor(0));
        var cursorOff = Scene();
        cache.Remember(Target, null, cursorOn, lines);
        Assert.True(cache.TryGet(Target, null, cursorOff, out _));
        Assert.False(cache.TryGet(Target, null, cursorOff, out _));
        cache.Remember(Target, null, cursorOff, lines);

        // A momentary micro-change at another spot arms _pendingMicro, then cursor toggles to alternate phase.
        var otherSpot = Scene(pixels => Paint(pixels, 10, 10, 5, 5, 255));
        Assert.True(cache.TryGet(Target, null, otherSpot, out _));
        Assert.True(cache.TryGet(Target, null, cursorOn, out _));

        // Seeing otherSpot again must start from a clean first sighting (defer, then miss) instead of inheriting stale state.
        Assert.True(cache.TryGet(Target, null, otherSpot, out _));
        Assert.False(cache.TryGet(Target, null, otherSpot, out _));
    }

    [Fact]
    public void Consecutive_micro_changes_whose_union_outgrows_the_micro_box_miss_and_drop_alternate_phase()
    {
        var clock = new ManualClock();
        var cache = new OcrFrameCache(clock);
        var lines = Lines("あ");
        var baseline = Scene();
        cache.Remember(Target, null, baseline, lines);

        var firstSpot = Scene(pixels => Paint(pixels, 10, 10, 9, 8, 255));
        var farSpot = Scene(pixels => Paint(pixels, 150, 10, 9, 8, 255));
        Assert.True(cache.TryGet(Target, null, firstSpot, out _));
        // Union width between (10,10) and (150,10) is 149 > 96, so it must miss immediately and clear buffers.
        Assert.False(cache.TryGet(Target, null, farSpot, out _));

        cache.Remember(Target, null, farSpot, lines);
        // No alternate phase was retained for the baseline, so switching back to baseline follows normal verification.
        Assert.True(cache.TryGet(Target, null, baseline, out _));
        Assert.False(cache.TryGet(Target, null, baseline, out _));
    }

    [Fact]
    public void Sub_threshold_channel_noise_reuses_the_cached_lines_without_deferring()
    {
        var clock = new ManualClock();
        var cache = new OcrFrameCache(clock);
        var lines = Lines("あ");
        cache.Remember(Target, null, Scene(), lines);

        var noisy = Scene(pixels => Paint(pixels, 0, 0, SceneWidth, SceneHeight,
            (byte)(100 + OcrFrameCache.ChannelDeltaThreshold)));
        for (var poll = 0; poll < 5; poll++)
        {
            Assert.True(cache.TryGet(Target, null, noisy, out var reused));
            Assert.Same(lines, reused);
        }
    }

    private const nint Target = (nint)42;

    private const int SceneWidth = 200;
    private const int SceneHeight = 200;
    private const int CursorX = 20;
    private const int CursorY = 30;
    private const int CursorWidth = 9;
    private const int CursorHeight = 8;

    private static CapturedFrame Frame(byte value, int width = 2)
        => new(width, 2, Enumerable.Repeat(value, width * 2 * 4).ToArray());

    private static CapturedFrame Frame(int width, int height, byte[] pixels)
        => new(width, height, pixels);

    /// <summary>A 200x200 static dialogue scene; the cursor-sized change stays inside the 0.2% micro-jitter budget.</summary>
    private static CapturedFrame Scene(Action<byte[]>? paint = null)
        => Frame(SceneWidth, SceneHeight, Pixels(paint));

    private static byte[] Pixels(Action<byte[]>? paint = null)
    {
        var pixels = new byte[SceneWidth * SceneHeight * 4];
        Paint(pixels, 0, 0, SceneWidth, SceneHeight, 100);
        paint?.Invoke(pixels);
        return pixels;
    }

    private static Action<byte[]> Cursor(int offsetX) => pixels =>
        Paint(pixels, CursorX + offsetX, CursorY, CursorWidth, CursorHeight, 255);

    private static void Paint(byte[] pixels, int x, int y, int width, int height, byte value)
    {
        for (var row = 0; row < height; row++)
        {
            for (var column = 0; column < width; column++)
            {
                var offset = (((y + row) * SceneWidth) + x + column) * 4;
                pixels[offset] = value;
                pixels[offset + 1] = value;
                pixels[offset + 2] = value;
                pixels[offset + 3] = 255;
            }
        }
    }

    private static IReadOnlyList<MeikiLine> Lines(string text)
        => [new MeikiLine(text, [new MeikiChar(text[0].ToString(), 0, 0, 1, 1, 0.9f)])];

    /// <summary>Deterministic single-threaded clock so the 2-second reuse window is exact.</summary>
    private sealed class ManualClock : TimeProvider
    {
        private long _timestamp;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => _timestamp;

        public void Advance(TimeSpan delta) => _timestamp += delta.Ticks;
    }
}
