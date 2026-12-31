using KotobaSenpai.Core.Settings;

namespace KotobaSenpai.Core.Anki;

/// <summary>Persists AnkiConnect preferences and notifies listeners when committed settings change.</summary>
public sealed class AnkiConnectPreferences
{
    private readonly ISettingsService _settings;
    private readonly object _gate = new();
    private AnkiConnectConfiguration _current;

    public AnkiConnectPreferences(ISettingsService settings)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _current = AnkiConnectConfiguration.Read(_settings);
    }

    public event EventHandler? Changed;

    public AnkiConnectConfiguration Current
    {
        get
        {
            lock (_gate)
                return _current;
        }
    }

    public bool IsEnabled => Current.Enabled;

    public void Save(AnkiConnectConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        configuration.Save(_settings);
        var reloaded = AnkiConnectConfiguration.Read(_settings);
        lock (_gate)
            _current = reloaded;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Update(Func<AnkiConnectConfiguration, AnkiConnectConfiguration> transform)
    {
        ArgumentNullException.ThrowIfNull(transform);
        AnkiConnectConfiguration updated;
        lock (_gate)
        {
            updated = transform(_current);
            updated.Save(_settings);
            _current = AnkiConnectConfiguration.Read(_settings);
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
