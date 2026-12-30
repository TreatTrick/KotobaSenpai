using System.Globalization;
using KotobaSenpai.Core.Settings;

namespace KotobaSenpai.Core.Speech;

/// <summary>Persists the selected VOICEVOX Nemo voice style ID and publishes committed changes.</summary>
public sealed class SpeechPreferences(ISettingsService settings)
{
    public const string VoiceStyleIdKey = "Speech.VoiceStyleId";

    private int _selectedStyleId = LoadInitialStyleId(settings ?? throw new ArgumentNullException(nameof(settings)));

    public event EventHandler? Changed;

    public int SelectedStyleId
    {
        get => Volatile.Read(ref _selectedStyleId);
        set
        {
            var resolved = SpeechVoiceCatalog.IsSupportedStyleId(value)
                ? value
                : SpeechVoiceCatalog.DefaultStyleId;
            if (resolved == SelectedStyleId)
                return;
            settings.SetValue(VoiceStyleIdKey, resolved.ToString(CultureInfo.InvariantCulture));
            Volatile.Write(ref _selectedStyleId, resolved);
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    private static int LoadInitialStyleId(ISettingsService settings)
    {
        var raw = settings.GetValue(VoiceStyleIdKey);
        return int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
            && SpeechVoiceCatalog.IsSupportedStyleId(parsed)
            ? parsed
            : SpeechVoiceCatalog.DefaultStyleId;
    }
}
