using System.Text.Encodings.Web;
using System.Text.Json;
using KotobaSenpai.Core.Settings;

namespace KotobaSenpai.Core.TargetWindow;

/// <summary>
/// Persists recognition regions per window title in <see cref="ISettingsService"/> so selecting a region
/// for one game or application does not leak into other windows.
/// </summary>
public static class WindowRecognitionRegions
{
    public const string SettingsKey = "RecognitionRegionsByWindow";
    public const int MaxCachedWindows = 100;

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>Normalizes a window title into a lookup key, or returns null for empty/untitled windows.</summary>
    public static string? NormalizeWindowKey(string? windowTitle)
    {
        if (string.IsNullOrWhiteSpace(windowTitle))
            return null;
        return windowTitle.Trim();
    }

    /// <summary>
    /// Looks up the saved recognition region for <paramref name="windowTitle"/> (case-insensitive, trimmed).
    /// Returns null when unset, malformed, or untitled so unmapped windows default to the full window.
    /// </summary>
    public static RecognitionRegion? GetForWindow(ISettingsService? settings, string? windowTitle)
    {
        if (settings is null)
            return null;

        var key = NormalizeWindowKey(windowTitle);
        if (key is null)
            return null;

        var raw = settings.GetValue(SettingsKey);
        if (string.IsNullOrWhiteSpace(raw))
            return null;

        try
        {
            using var document = JsonDocument.Parse(raw);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                return null;

            foreach (var property in document.RootElement.EnumerateObject())
            {
                if (!string.Equals(property.Name, key, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (property.Value.ValueKind != JsonValueKind.String)
                    return null;
                return RecognitionRegion.TryParse(property.Value.GetString(), out var region) ? region : null;
            }
        }
        catch (JsonException)
        {
            return null;
        }

        return null;
    }

    /// <summary>
    /// Saves <paramref name="region"/> for <paramref name="windowTitle"/>, refreshing its recency and evicting
    /// the oldest entries when more than <see cref="MaxCachedWindows"/> distinct windows are stored.
    /// </summary>
    public static void SaveForWindow(ISettingsService settings, string? windowTitle, RecognitionRegion region)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(region);

        var key = NormalizeWindowKey(windowTitle);
        if (key is null)
            return;

        var entries = ReadEntries(settings.GetValue(SettingsKey));
        entries.RemoveAll(entry => string.Equals(entry.Key, key, StringComparison.OrdinalIgnoreCase));
        entries.Add(new KeyValuePair<string, string>(key, region.Serialize()));

        while (entries.Count > MaxCachedWindows)
            entries.RemoveAt(0);

        var ordered = new Dictionary<string, string>(entries.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var entry in entries)
            ordered[entry.Key] = entry.Value;

        settings.SetValue(SettingsKey, JsonSerializer.Serialize(ordered, SerializerOptions));
    }

    private static List<KeyValuePair<string, string>> ReadEntries(string? raw)
    {
        var entries = new List<KeyValuePair<string, string>>();
        if (string.IsNullOrWhiteSpace(raw))
            return entries;

        try
        {
            using var document = JsonDocument.Parse(raw);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                return entries;

            foreach (var property in document.RootElement.EnumerateObject())
            {
                var entryKey = NormalizeWindowKey(property.Name);
                if (entryKey is null || property.Value.ValueKind != JsonValueKind.String)
                    continue;
                var value = property.Value.GetString();
                if (!RecognitionRegion.TryParse(value, out _))
                    continue;
                entries.RemoveAll(entry => string.Equals(entry.Key, entryKey, StringComparison.OrdinalIgnoreCase));
                entries.Add(new KeyValuePair<string, string>(entryKey, value!));
            }
        }
        catch (JsonException)
        {
            entries.Clear();
        }

        return entries;
    }
}
