using System.Globalization;

namespace KotobaSenpai.Core.Settings;

/// <summary>
/// Persists scene-based recommendation opt-out and cooldown state through <see cref="ISettingsService"/>.
/// </summary>
public sealed class SceneRecommendationPreferences
{
    public const string VerticalOptOutKey = "VerticalRecommendationOptOut";
    public const string VerticalCooldownUntilUtcKey = "VerticalRecommendationCooldownUntilUtc";

    private readonly ISettingsService _settings;
    private readonly object _gate = new();
    private bool _verticalOptOut;
    private DateTimeOffset? _verticalCooldownUntilUtc;

    public SceneRecommendationPreferences(ISettingsService settings)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _verticalOptOut = ParseBool(_settings.GetValue(VerticalOptOutKey));
        _verticalCooldownUntilUtc = ParseTimestamp(_settings.GetValue(VerticalCooldownUntilUtcKey));
    }

    public event EventHandler? Changed;

    public bool VerticalRecommendationOptOut
    {
        get
        {
            lock (_gate)
                return _verticalOptOut;
        }
        set
        {
            var changed = false;
            lock (_gate)
            {
                if (_verticalOptOut == value)
                    return;
                _settings.SetValue(VerticalOptOutKey, value ? "true" : "false");
                _verticalOptOut = value;
                changed = true;
            }

            if (changed)
                Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    public DateTimeOffset? VerticalRecommendationCooldownUntilUtc
    {
        get
        {
            lock (_gate)
                return _verticalCooldownUntilUtc;
        }
        set
        {
            var normalized = value?.ToUniversalTime();
            var changed = false;
            lock (_gate)
            {
                if (_verticalCooldownUntilUtc == normalized)
                    return;
                _settings.SetValue(
                    VerticalCooldownUntilUtcKey,
                    normalized?.ToString("O", CultureInfo.InvariantCulture));
                _verticalCooldownUntilUtc = normalized;
                changed = true;
            }

            if (changed)
                Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    public void Reset()
    {
        var changed = false;
        lock (_gate)
        {
            if (_verticalOptOut || _verticalCooldownUntilUtc is not null)
            {
                _settings.SetValue(VerticalOptOutKey, "false");
                _settings.SetValue(VerticalCooldownUntilUtcKey, null);
                _verticalOptOut = false;
                _verticalCooldownUntilUtc = null;
                changed = true;
            }
        }

        if (changed)
            Changed?.Invoke(this, EventArgs.Empty);
    }

    private static bool ParseBool(string? raw)
        => bool.TryParse(raw, out var parsed) && parsed;

    private static DateTimeOffset? ParseTimestamp(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;

        return DateTimeOffset.TryParse(
            raw,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
            out var parsed)
            ? parsed
            : null;
    }
}
