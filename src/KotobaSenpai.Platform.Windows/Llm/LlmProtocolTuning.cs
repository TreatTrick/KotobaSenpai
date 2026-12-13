namespace KotobaSenpai.Platform.Windows.Llm;

/// <summary>
/// Optional latency and compatibility tuning for one protocol's request envelope. The default value asks every protocol
/// for its lowest-latency non-thinking shape; <see cref="LlmPhraseAnalyzer"/> steps through compatibility downgrades when
/// a relay rejects an optional field with HTTP 400 and caches the accepted shape per route.
/// </summary>
public sealed record LlmProtocolTuning
{
    /// <summary>The default tuning: protocol low-latency defaults with every optional field enabled.</summary>
    public static LlmProtocolTuning Default { get; } = new();

    /// <summary>When true, host-specific "disable thinking" compatibility fields are omitted from the payload.</summary>
    public bool DisableExtraThinkingField { get; init; }

    /// <summary>When true, Anthropic ephemeral <c>cache_control</c> markers are omitted.</summary>
    public bool DisablePromptCache { get; init; }

    /// <summary>
    /// Overrides the reasoning effort field. <c>null</c> keeps the protocol default, an empty string omits the field
    /// entirely, and any other value is serialized verbatim.
    /// </summary>
    public string? ReasoningEffort { get; init; }
}

/// <summary>Everything a protocol needs to shape one request body.</summary>
public sealed record LlmRequestOptions(string SystemPrompt, string UserContent, string Model)
{
    public bool IncludeSentenceTranslation { get; init; } = true;

    /// <summary>The resolved candidate endpoint, used to choose host-specific compatibility fields.</summary>
    public Uri? Endpoint { get; init; }

    public LlmProtocolTuning Tuning { get; init; } = LlmProtocolTuning.Default;
}
