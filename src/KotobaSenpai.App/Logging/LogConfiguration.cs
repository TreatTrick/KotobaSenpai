using KotobaSenpai.Core.Logging;
using KotobaSenpai.Core.Settings;

namespace KotobaSenpai.App.Logging;

/// <summary>
/// Reads the minimum log level: through <see cref="ISettingsService"/> it takes the <c>MinimumLogLevel</c> field (e.g.
/// "Debug"/"Warning"/"Information") and parses it into a <see cref="LogLevel"/>; when the field is missing or parsing fails it falls back to
/// <see cref="LogLevel.Information"/> so verbose diagnostics and sensitive text stay off by default. File I/O and fault tolerance are handled uniformly by the settings service; this class only parses strings to levels.
/// </summary>
public static class LogConfiguration
{
    public const string MinimumLogLevelKey = "MinimumLogLevel";

    /// <summary>Reads the minimum log level; <paramref name="settings"/> is injected to make it testable.</summary>
    public static LogLevel LoadMinimumLevel(ISettingsService settings)
    {
        var raw = settings.GetValue(MinimumLogLevelKey);
        if (raw is not null && Enum.TryParse(raw, ignoreCase: true, out LogLevel level) && Enum.IsDefined(level))
            return level;

        return LogLevel.Information;
    }

    public static void SaveMinimumLevel(ISettingsService settings, LogLevel level)
    {
        ArgumentNullException.ThrowIfNull(settings);
        settings.SetValue(MinimumLogLevelKey, level.ToString());
    }
}
