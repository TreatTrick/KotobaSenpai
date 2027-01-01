using KotobaSenpai.Core.Settings;

namespace KotobaSenpai.Core.Llm;

/// <summary>Persists whether cloud LLM analysis is enabled and publishes committed changes.</summary>
public sealed class LlmAnalysisPreferences(ISettingsService settings)
{
    private bool _enabled = !bool.TryParse(settings.GetValue(LlmSettingsKeys.Enabled), out var enabled) || enabled;

    public event EventHandler? Changed;

    public bool Enabled
    {
        get => Volatile.Read(ref _enabled);
        set
        {
            if (value == Enabled) return;
            settings.SetValue(LlmSettingsKeys.Enabled, value ? "true" : "false");
            Volatile.Write(ref _enabled, value);
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }
}
