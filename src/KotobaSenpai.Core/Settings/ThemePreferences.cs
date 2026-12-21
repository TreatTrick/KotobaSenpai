namespace KotobaSenpai.Core.Settings;

/// <summary>Typed settings helpers for reading and persisting <see cref="AppThemeMode"/> via <see cref="ISettingsService"/>.</summary>
public static class ThemePreferences
{
    public const string SettingsKey = "Theme";

    public static AppThemeMode? Load(ISettingsService settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var value = settings.GetValue(SettingsKey);
        if (value is null)
            return null;

        return Enum.TryParse<AppThemeMode>(value, ignoreCase: true, out var mode) ? mode : null;
    }

    public static void Save(ISettingsService settings, AppThemeMode mode)
    {
        ArgumentNullException.ThrowIfNull(settings);
        settings.SetValue(SettingsKey, mode.ToString());
    }
}
