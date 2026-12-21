using KotobaSenpai.Core.Settings;

namespace KotobaSenpai.App.Tests;

/// <summary>
/// Typed preference helper tests verifying theme reading/writing and fallback through an in-memory <see cref="ISettingsService"/>.
/// </summary>
public sealed class PreferenceStoreTests
{
    [Fact]
    public void Theme_preferences_round_trips_value()
    {
        var settings = new FakeSettings();

        ThemePreferences.Save(settings, AppThemeMode.Dark);

        Assert.Equal("Dark", settings.Values[ThemePreferences.SettingsKey]);
        Assert.Equal(AppThemeMode.Dark, ThemePreferences.Load(settings));
    }

    [Fact]
    public void Theme_preferences_treats_absent_as_null()
    {
        Assert.Null(ThemePreferences.Load(new FakeSettings()));
    }

    [Fact]
    public void Theme_preferences_returns_null_for_unparseable_enum()
    {
        var settings = new FakeSettings();
        settings.Values[ThemePreferences.SettingsKey] = "HotPink";

        Assert.Null(ThemePreferences.Load(settings));
    }

    private sealed class FakeSettings : KotobaSenpai.TestSupport.SettingsStub
    {
        public Dictionary<string, string?> Values { get; } = new();

        public override string? GetValue(string key) =>
            Values.TryGetValue(key, out var v) ? v : null;

        public override void SetValue(string key, string? value) => Values[key] = value;
    }
}
