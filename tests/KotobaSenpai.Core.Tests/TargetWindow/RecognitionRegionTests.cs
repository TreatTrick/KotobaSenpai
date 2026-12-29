using KotobaSenpai.Core.TargetWindow;
using KotobaSenpai.Core.Geometry;

namespace KotobaSenpai.Core.Tests.TargetWindow;

public sealed class RecognitionRegionTests
{
    [Fact]
    public void Full_region_maps_to_whole_window()
    {
        var rect = RecognitionRegion.Full.ToPixelRect(100, 80);
        Assert.Equal(new ScreenRect(0, 0, 100, 80), rect);
    }

    [Fact]
    public void Normalized_region_maps_to_pixel_rect()
    {
        var region = new RecognitionRegion(0.25, 0.5, 0.5, 0.25);
        var rect = region.ToPixelRect(200, 100);
        Assert.Equal(new ScreenRect(50, 50, 100, 25), rect);
    }

    [Fact]
    public void Pixel_rect_roundtrips_to_normalized()
    {
        var rect = new ScreenRect(20, 10, 60, 40);
        var region = RecognitionRegion.FromPixelRect(rect, 200, 100);
        Assert.Equal(0.1, region.X, 6);
        Assert.Equal(0.1, region.Y, 6);
        Assert.Equal(0.3, region.Width, 6);
        Assert.Equal(0.4, region.Height, 6);
    }

    [Fact]
    public void Rejects_region_outside_unit_square_or_degenerate()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new RecognitionRegion(0.5, 0.5, 0.6, 0.1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new RecognitionRegion(0, 0, 0, 0.1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new RecognitionRegion(-0.1, 0, 0.5, 0.5));
    }

    [Fact]
    public void Serialize_and_parse_roundtrip()
    {
        var region = new RecognitionRegion(0.25, 0.5, 0.5, 0.25);
        Assert.True(RecognitionRegion.TryParse(region.Serialize(), out var parsed));
        Assert.Equal(region, parsed);
    }

    [Fact]
    public void TryParse_rejects_malformed()
    {
        Assert.False(RecognitionRegion.TryParse("1,2,3", out _));
        Assert.False(RecognitionRegion.TryParse("a,b,c,d", out _));
        Assert.False(RecognitionRegion.TryParse("0.5,0.5,0.6,0.1", out _)); // out of unit square
        Assert.False(RecognitionRegion.TryParse(null, out _));
    }

    [Fact]
    public void Window_regions_are_isolated_per_window_title()
    {
        var settings = new DictionarySettings();
        var regionA = new RecognitionRegion(0.1, 0.6, 0.8, 0.3);
        var regionB = new RecognitionRegion(0.05, 0.1, 0.9, 0.4);

        WindowRecognitionRegions.SaveForWindow(settings, "Window A", regionA);

        Assert.Equal(regionA, WindowRecognitionRegions.GetForWindow(settings, "Window A"));
        Assert.Null(WindowRecognitionRegions.GetForWindow(settings, "Window B"));

        WindowRecognitionRegions.SaveForWindow(settings, "Window B", regionB);

        Assert.Equal(regionA, WindowRecognitionRegions.GetForWindow(settings, "Window A"));
        Assert.Equal(regionB, WindowRecognitionRegions.GetForWindow(settings, "Window B"));
    }

    [Fact]
    public void Window_region_lookup_is_case_insensitive_and_trimmed()
    {
        var settings = new DictionarySettings();
        var first = new RecognitionRegion(0.1, 0.2, 0.5, 0.5);
        var updated = new RecognitionRegion(0.2, 0.3, 0.4, 0.4);

        WindowRecognitionRegions.SaveForWindow(settings, "  Sample Game  ", first);
        Assert.Equal(first, WindowRecognitionRegions.GetForWindow(settings, "sample game"));

        WindowRecognitionRegions.SaveForWindow(settings, "SAMPLE GAME", updated);
        Assert.Equal(updated, WindowRecognitionRegions.GetForWindow(settings, "Sample Game"));
    }

    [Fact]
    public void Untitled_or_whitespace_window_titles_are_ignored()
    {
        var settings = new DictionarySettings();
        var region = new RecognitionRegion(0.1, 0.2, 0.5, 0.5);

        WindowRecognitionRegions.SaveForWindow(settings, null, region);
        WindowRecognitionRegions.SaveForWindow(settings, "   ", region);

        Assert.Null(settings.GetValue(WindowRecognitionRegions.SettingsKey));
        Assert.Null(WindowRecognitionRegions.GetForWindow(settings, null));
        Assert.Null(WindowRecognitionRegions.GetForWindow(settings, "  "));
    }

    [Fact]
    public void Legacy_global_recognition_region_key_is_ignored()
    {
        var settings = new DictionarySettings();
        settings.SetValue("RecognitionRegion", "0.1,0.6,0.8,0.3");

        Assert.Null(WindowRecognitionRegions.GetForWindow(settings, "Unmapped Window"));
    }

    [Fact]
    public void Malformed_json_returns_null_and_recovers_on_save()
    {
        var settings = new DictionarySettings();
        settings.SetValue(WindowRecognitionRegions.SettingsKey, "{not valid json");
        Assert.Null(WindowRecognitionRegions.GetForWindow(settings, "Window A"));

        settings.SetValue(WindowRecognitionRegions.SettingsKey, "[\"array\"]");
        Assert.Null(WindowRecognitionRegions.GetForWindow(settings, "Window A"));

        var region = new RecognitionRegion(0.1, 0.2, 0.5, 0.5);
        WindowRecognitionRegions.SaveForWindow(settings, "Window A", region);
        Assert.Equal(region, WindowRecognitionRegions.GetForWindow(settings, "Window A"));
    }

    [Fact]
    public void Saving_beyond_max_cached_windows_evicts_oldest_entries_and_refreshes_recency()
    {
        var settings = new DictionarySettings();
        var region = new RecognitionRegion(0.1, 0.2, 0.5, 0.5);
        var refreshed = new RecognitionRegion(0.2, 0.2, 0.6, 0.6);

        for (var i = 0; i < WindowRecognitionRegions.MaxCachedWindows; i++)
            WindowRecognitionRegions.SaveForWindow(settings, $"Window {i}", region);

        // Refresh Window 0 so Window 1 becomes the oldest entry.
        WindowRecognitionRegions.SaveForWindow(settings, "Window 0", refreshed);
        WindowRecognitionRegions.SaveForWindow(settings, "Window 100", region);

        Assert.Equal(refreshed, WindowRecognitionRegions.GetForWindow(settings, "Window 0"));
        Assert.Null(WindowRecognitionRegions.GetForWindow(settings, "Window 1"));
        Assert.Equal(region, WindowRecognitionRegions.GetForWindow(settings, "Window 2"));
        Assert.Equal(region, WindowRecognitionRegions.GetForWindow(settings, "Window 100"));
    }

    private sealed class DictionarySettings : KotobaSenpai.TestSupport.SettingsStub
    {
        private readonly Dictionary<string, string?> _values = new(StringComparer.Ordinal);
        public override string? GetValue(string key) => _values.TryGetValue(key, out var value) ? value : null;
        public override void SetValue(string key, string? value) => _values[key] = value;
    }
}