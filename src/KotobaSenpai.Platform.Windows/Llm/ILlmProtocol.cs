using System.Net.Http;
using System.Text.Json;

namespace KotobaSenpai.Platform.Windows.Llm;

/// <summary>
/// Port for the provider's wire protocol: covers the POST target path, authentication, request-body envelope,
/// compatibility downgrades, endpoint/model candidate resolution, and extracting the structured content root from the
/// response envelope. HTTP transport, route memory, retries, and error mapping live in <see cref="LlmRequestDispatcher"/>;
/// semantic content is built by <see cref="PhrasePromptBuilder"/>.
/// </summary>
public interface ILlmProtocol
{
    /// <summary>Identifies the prompt wording required by the wire protocol.</summary>
    LlmPromptProfile PromptProfile { get; }

    /// <summary>POST target path used for fallback after the configured URL returns HTTP 404 or 405.</summary>
    /// <example>OpenAI uses <c>/chat/completions</c>, Anthropic uses <c>/v1/messages</c>.</example>
    string Path { get; }

    /// <summary>Applies this protocol's authentication headers to a request.</summary>
    void ApplyAuthentication(HttpRequestMessage request, string apiKey);

    /// <summary>Builds a request body from the full option set, including latency/compatibility tuning.</summary>
    string BuildBody(LlmRequestOptions options);

    /// <summary>
    /// Returns the next protocol-safe compatibility downgrade for a body the endpoint rejected with HTTP 400, or
    /// <c>null</c> when no downgrade remains. Implementations must only drop optional tuning fields.
    /// </summary>
    LlmProtocolTuning? DowngradeTuning(LlmRequestOptions options) => null;

    /// <summary>Normalizes the configured endpoint URI for this protocol and model during auto-detection.</summary>
    Uri NormalizeEndpointForProtocol(Uri endpoint, string model)
        => LlmEndpointHelper.ForProtocol(endpoint, Path);

    /// <summary>Returns ordered fallback endpoints for analyzing with this protocol and model.</summary>
    IReadOnlyList<Uri> GetAnalysisCandidates(Uri endpoint, string model)
        => LlmEndpointHelper.AnalysisCandidates(endpoint, Path);

    /// <summary>Returns ordered fallback endpoints for discovering models with this protocol.</summary>
    IReadOnlyList<Uri> GetModelCandidates(Uri endpoint)
        => LlmEndpointHelper.StandardModelCandidates(endpoint);

    /// <summary>
    /// Extracts the structured content root JSON object from the provider response envelope once.
    /// Throws <see cref="PhraseResponseException"/> on structural mismatch.
    /// </summary>
    JsonElement ExtractContentRoot(string envelopeJson, out string? recoveryNote);

    /// <summary>Extracts the analysis payload and any recovery note from the provider response with a single envelope parse.</summary>
    (JsonElement Groups, JsonElement Words, string? Translation, string? RecoveryNote) ExtractPayload(
        string envelopeJson, bool includeSentenceTranslation)
    {
        var root = ExtractContentRoot(envelopeJson, out var recoveryNote);
        var groups = root.GetProperty("groups");
        var words = root.TryGetProperty("words", out var extractedWords)
            ? extractedWords
            : JsonSerializer.SerializeToElement(Array.Empty<object>());
        var translation = includeSentenceTranslation ? PhraseResponseParser.ParseTranslation(root) : null;
        return (groups, words, translation, recoveryNote);
    }
}

/// <summary>Prompt variants whose tool/structured-output instructions match each protocol.</summary>
public enum LlmPromptProfile
{
    AnthropicMessages,
    OpenAiChatCompletions,
    OpenAiResponses,
    GeminiGenerateContent,
    GeminiInteractions,
}
