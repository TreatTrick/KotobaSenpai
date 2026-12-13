namespace KotobaSenpai.Platform.Windows.Llm;

/// <summary>
/// The OpenAI-compatible <c>reasoning_effort</c> policy shared by the Chat Completions and Responses protocols:
/// non-thinking by default for a compact structured answer, then a compatibility ladder for strict relays.
/// </summary>
internal static class OpenAiReasoningEffort
{
    /// <summary>The default effort: both faster and cheaper than reasoning for this task.</summary>
    internal const string Default = "none";

    /// <summary>The effective field value; an empty string means the field is omitted from the payload.</summary>
    internal static string Resolve(LlmProtocolTuning tuning) => tuning.ReasoningEffort ?? Default;

    /// <summary>Returns the next compatibility downgrade, or <c>null</c> when no step remains.</summary>
    internal static LlmProtocolTuning? Downgrade(LlmProtocolTuning tuning)
        => tuning.ReasoningEffort switch
        {
            null => tuning with { ReasoningEffort = "low" },
            "low" => tuning with { ReasoningEffort = string.Empty },
            _ => null,
        };
}
