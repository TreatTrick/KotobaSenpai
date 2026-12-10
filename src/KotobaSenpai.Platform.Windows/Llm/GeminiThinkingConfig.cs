using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace KotobaSenpai.Platform.Windows.Llm;

/// <summary>
/// Selects the minimum/off thinking setting supported by each Gemini model family so structured phrase analysis
/// avoids deep-reasoning latency without triggering HTTP 400 errors on models with stricter parameter bounds.
/// </summary>
internal static class GeminiThinkingConfig
{
    private static readonly Regex Gemini3OrLaterPattern = new(
        @"^gemini-(?:[3-9]|\d{2,})(?:[.\-]|$)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static bool SupportsMinimalThinkingLevel(string normalizedModel)
        => normalizedModel.StartsWith("gemini-3.6-flash", StringComparison.OrdinalIgnoreCase)
            || normalizedModel.StartsWith("gemini-3.5-flash-lite", StringComparison.OrdinalIgnoreCase)
            || normalizedModel.StartsWith("gemini-3.1-flash-lite", StringComparison.OrdinalIgnoreCase)
            || normalizedModel.StartsWith("gemini-3-flash", StringComparison.OrdinalIgnoreCase)
            || normalizedModel.StartsWith("gemini-robotics-er-2", StringComparison.OrdinalIgnoreCase);

    public static string SelectInteractionsThinkingLevel(string model)
    {
        var normalized = LlmEndpointHelper.NormalizeGeminiModelId(model);
        return SupportsMinimalThinkingLevel(normalized) ? "minimal" : "low";
    }

    public static JsonObject? BuildGenerateContentThinkingConfig(string model)
    {
        var normalized = LlmEndpointHelper.NormalizeGeminiModelId(model);
        if (normalized.StartsWith("gemini-2.5", StringComparison.OrdinalIgnoreCase))
        {
            var budget = normalized.Contains("pro", StringComparison.OrdinalIgnoreCase) ? 128 : 0;
            return new JsonObject { ["thinkingBudget"] = budget };
        }

        if (Gemini3OrLaterPattern.IsMatch(normalized)
            || normalized.StartsWith("gemini-robotics-er-2", StringComparison.OrdinalIgnoreCase))
        {
            return new JsonObject
            {
                ["thinkingLevel"] = SupportsMinimalThinkingLevel(normalized) ? "MINIMAL" : "LOW",
            };
        }

        return null;
    }
}
