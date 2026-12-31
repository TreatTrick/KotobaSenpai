using KotobaSenpai.Core.Geometry;
using KotobaSenpai.Core.Settings;

namespace KotobaSenpai.Core.Ocr;

/// <summary>Caches and persists the active OCR text orientation and notifies subscribers when it changes.</summary>
public sealed class OcrOrientationPreferences
{
    private readonly ISettingsService _settings;
    private readonly object _gate = new();
    private TextOrientation _current;

    public OcrOrientationPreferences(ISettingsService settings)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _current = OcrOrientationSettings.Load(_settings);
    }

    public event EventHandler? Changed;

    public TextOrientation Current
    {
        get
        {
            lock (_gate)
                return _current;
        }
        set
        {
            if (!Enum.IsDefined(value))
                throw new ArgumentOutOfRangeException(nameof(value), value, "Unsupported text orientation.");

            var changed = false;
            lock (_gate)
            {
                if (_current == value)
                    return;
                OcrOrientationSettings.Save(_settings, value);
                _current = value;
                changed = true;
            }

            if (changed)
                Changed?.Invoke(this, EventArgs.Empty);
        }
    }
}
