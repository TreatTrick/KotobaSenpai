using KotobaSenpai.Core.Geometry;
using KotobaSenpai.Core.Ocr;
using KotobaSenpai.Core.Settings;

namespace KotobaSenpai.Core.Tests;

public sealed class VerticalSceneRecommendationTests
{
    [Fact]
    public void Preferences_default_cleanly_handle_corrupt_values_and_reset()
    {
        var settings = new MemorySettings();
        var prefs = new SceneRecommendationPreferences(settings);
        Assert.False(prefs.VerticalRecommendationOptOut);
        Assert.Null(prefs.VerticalRecommendationCooldownUntilUtc);

        settings.SetValue(SceneRecommendationPreferences.VerticalOptOutKey, "not-a-bool");
        settings.SetValue(SceneRecommendationPreferences.VerticalCooldownUntilUtcKey, "not-a-date");
        var corruptPrefs = new SceneRecommendationPreferences(settings);
        Assert.False(corruptPrefs.VerticalRecommendationOptOut);
        Assert.Null(corruptPrefs.VerticalRecommendationCooldownUntilUtc);

        var changedCount = 0;
        prefs.Changed += (_, _) => changedCount++;

        var until = new DateTimeOffset(2027, 1, 2, 12, 30, 0, TimeSpan.FromHours(9));
        prefs.VerticalRecommendationOptOut = true;
        prefs.VerticalRecommendationCooldownUntilUtc = until;

        Assert.True(prefs.VerticalRecommendationOptOut);
        Assert.Equal(until.ToUniversalTime(), prefs.VerticalRecommendationCooldownUntilUtc);
        Assert.Equal(2, changedCount);

        var reloaded = new SceneRecommendationPreferences(settings);
        Assert.True(reloaded.VerticalRecommendationOptOut);
        Assert.Equal(until.ToUniversalTime(), reloaded.VerticalRecommendationCooldownUntilUtc);

        reloaded.Reset();
        Assert.False(reloaded.VerticalRecommendationOptOut);
        Assert.Null(reloaded.VerticalRecommendationCooldownUntilUtc);
    }

    [Fact]
    public void Policy_never_triggers_on_zero_box_frames_and_resets_consecutive_streak()
    {
        var prefs = new SceneRecommendationPreferences(new MemorySettings());
        var policy = new VerticalSceneRecommendationPolicy(prefs, () => DateTimeOffset.UnixEpoch);
        var window = (nint)100;

        var singleVertical = new OcrOrientationDecision(TextOrientation.Vertical, 0, 0, 1, 5000);
        var blankFrame = new OcrOrientationDecision(TextOrientation.Vertical, 0, 0, 0, 0);

        Assert.False(policy.ShouldRecommend(window, blankFrame, OcrOrientationMode.Auto, false, false));
        Assert.False(policy.ShouldRecommend(window, singleVertical, OcrOrientationMode.Auto, false, false));
        // A blank CG frame must clear the streak so the next single vertical frame does not trigger.
        Assert.False(policy.ShouldRecommend(window, blankFrame, OcrOrientationMode.Auto, false, false));
        Assert.False(policy.ShouldRecommend(window, singleVertical, OcrOrientationMode.Auto, false, false));
        Assert.True(policy.ShouldRecommend(window, singleVertical, OcrOrientationMode.Auto, false, false));
    }

    [Fact]
    public void Policy_triggers_immediately_for_multi_column_vertical_dominance()
    {
        var prefs = new SceneRecommendationPreferences(new MemorySettings());
        var policy = new VerticalSceneRecommendationPolicy(prefs, () => DateTimeOffset.UnixEpoch);
        var window = (nint)200;

        var borderline = new OcrOrientationDecision(TextOrientation.Vertical, 1, 1000, 2, 1200);
        var dominant = new OcrOrientationDecision(TextOrientation.Vertical, 1, 1000, 2, 1201);

        Assert.False(policy.ShouldRecommend(window, borderline, OcrOrientationMode.Auto, false, false));
        Assert.True(policy.ShouldRecommend(window, dominant, OcrOrientationMode.Auto, false, false));
    }

    [Theory]
    [InlineData(OcrOrientationMode.Horizontal, false, false)]
    [InlineData(OcrOrientationMode.Vertical, false, false)]
    [InlineData(OcrOrientationMode.Auto, true, false)]
    [InlineData(OcrOrientationMode.Auto, false, true)]
    public void Policy_rejects_non_auto_installed_and_installing_states(
        OcrOrientationMode mode,
        bool installed,
        bool installing)
    {
        var prefs = new SceneRecommendationPreferences(new MemorySettings());
        var policy = new VerticalSceneRecommendationPolicy(prefs, () => DateTimeOffset.UnixEpoch);
        var strongVertical = new OcrOrientationDecision(TextOrientation.Vertical, 0, 0, 3, 9000);

        Assert.False(policy.ShouldRecommend((nint)300, strongVertical, mode, installed, installing));
    }

    [Fact]
    public void Policy_isolates_streaks_per_window_and_respects_dismiss_cooldown_and_opt_out()
    {
        var now = new DateTimeOffset(2027, 1, 1, 10, 0, 0, TimeSpan.Zero);
        var settings = new MemorySettings();
        var prefs = new SceneRecommendationPreferences(settings);
        var policy = new VerticalSceneRecommendationPolicy(prefs, () => now);
        var singleVertical = new OcrOrientationDecision(TextOrientation.Vertical, 0, 0, 1, 4000);
        var strongVertical = new OcrOrientationDecision(TextOrientation.Vertical, 0, 0, 3, 12000);

        Assert.False(policy.ShouldRecommend((nint)1, singleVertical, OcrOrientationMode.Auto, false, false));
        Assert.False(policy.ShouldRecommend((nint)2, singleVertical, OcrOrientationMode.Auto, false, false));
        Assert.True(policy.ShouldRecommend((nint)1, singleVertical, OcrOrientationMode.Auto, false, false));

        policy.DismissForSession((nint)1);
        Assert.False(policy.ShouldRecommend((nint)1, strongVertical, OcrOrientationMode.Auto, false, false));
        // Cooldown suppresses other windows during the 24-hour snooze window.
        Assert.False(policy.ShouldRecommend((nint)2, strongVertical, OcrOrientationMode.Auto, false, false));

        now = now.AddHours(25);
        Assert.False(policy.ShouldRecommend((nint)1, strongVertical, OcrOrientationMode.Auto, false, false));
        Assert.True(policy.ShouldRecommend((nint)2, strongVertical, OcrOrientationMode.Auto, false, false));

        policy.OptOutPermanently();
        var restarted = new VerticalSceneRecommendationPolicy(new SceneRecommendationPreferences(settings), () => now.AddDays(30));
        Assert.False(restarted.ShouldRecommend((nint)3, strongVertical, OcrOrientationMode.Auto, false, false));
    }

    [Fact]
    public void Policy_deduplicates_single_vertical_only_samples_sharing_the_same_recognition_id()
    {
        var prefs = new SceneRecommendationPreferences(new MemorySettings());
        var policy = new VerticalSceneRecommendationPolicy(prefs, () => DateTimeOffset.UnixEpoch);
        var window = (nint)400;
        var singleVertical = new OcrOrientationDecision(TextOrientation.Vertical, 0, 0, 1, 4000);
        var firstRecognitionId = Guid.NewGuid();
        var secondRecognitionId = Guid.NewGuid();

        Assert.False(policy.ShouldRecommend(window, singleVertical, OcrOrientationMode.Auto, false, false, firstRecognitionId));
        // Stabilization polls sharing firstRecognitionId must never trigger the 2-recognition streak rule.
        Assert.False(policy.ShouldRecommend(window, singleVertical, OcrOrientationMode.Auto, false, false, firstRecognitionId));
        Assert.False(policy.ShouldRecommend(window, singleVertical, OcrOrientationMode.Auto, false, false, firstRecognitionId));

        // A second distinct recognition triggers immediately.
        Assert.True(policy.ShouldRecommend(window, singleVertical, OcrOrientationMode.Auto, false, false, secondRecognitionId));
    }

    private sealed class MemorySettings : ISettingsService
    {
        private readonly Dictionary<string, string?> _values = [];
        public string? GetValue(string key) => _values.GetValueOrDefault(key);
        public void SetValue(string key, string? value) => _values[key] = value;
        public IReadOnlyDictionary<string, string?> GetSnapshot(IEnumerable<string> keys)
            => keys.ToDictionary(key => key, key => _values.GetValueOrDefault(key));
        public bool TryUpdate(IReadOnlyDictionary<string, string?> expected, IReadOnlyDictionary<string, string?> changes)
        {
            foreach (var (key, value) in changes)
                _values[key] = value;
            return true;
        }
    }
}
