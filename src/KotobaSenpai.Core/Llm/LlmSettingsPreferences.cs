using KotobaSenpai.Core.Settings;

namespace KotobaSenpai.Core.Llm;

/// <summary>Typed settings helpers for reading and persisting LLM provider fields via <see cref="ISettingsService"/>.</summary>
public static class LlmSettingsPreferences
{
    public static LlmConfiguration Load(ISettingsService settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return LlmConfiguration.Read(settings);
    }

    public static void SaveProtocol(ISettingsService settings, string protocol)
    {
        ArgumentNullException.ThrowIfNull(settings);
        settings.SetValue(LlmSettingsKeys.Protocol, protocol);
    }

    public static void SaveEndpoint(ISettingsService settings, string endpoint)
    {
        ArgumentNullException.ThrowIfNull(settings);
        settings.SetValue(LlmSettingsKeys.Endpoint, endpoint);
    }

    public static void SaveApiKey(ISettingsService settings, string apiKey)
    {
        ArgumentNullException.ThrowIfNull(settings);
        settings.SetValue(LlmSettingsKeys.ApiKey, apiKey);
    }

    public static void SaveModel(ISettingsService settings, string model)
    {
        ArgumentNullException.ThrowIfNull(settings);
        settings.SetValue(LlmSettingsKeys.Model, model);
    }
}
