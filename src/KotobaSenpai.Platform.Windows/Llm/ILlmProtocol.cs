using System.Net.Http;
using System.Text.Json;

namespace KotobaSenpai.Platform.Windows.Llm;

/// <summary>
/// Port for the provider's wire protocol: covers the POST target path, the request-body envelope (including each
/// provider's structured-output declaration), the prompt profile, and the <see cref="JsonElement"/> of the group array
/// extracted from the response envelope. HTTP, protocol-specific authentication, error mapping, cancellation/timeout stay in the
/// transport layer (<see cref="LlmPhraseAnalyzer"/>); semantic content is built by <see cref="PhrasePromptBuilder"/>.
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

    /// <summary>Wraps the shared semantic prompt into the protocol's envelope (including the structured-output declaration) and serializes it as the request body.</summary>
    /// <example>
    /// The body produced by OpenAI Chat Completions looks like:
    /// <code>
    /// { "model": "…", "temperature": 0.0,
    ///   "messages": [ { "role": "system", "content": systemPrompt },
    ///                 { "role": "user",   "content": userContent } ],
    ///   "response_format": { "type": "json_object" } }
    /// </code>
    /// Anthropic uses a forced <c>return_groups</c> tool; the root object is in the response's
    /// <c>content[].tool_use.input</c> block.
    /// </example>
    string BuildBody(string systemPrompt, string userContent, string model, bool includeSentenceTranslation = true);

    /// <summary>Builds a request body optionally tailored to the target endpoint URI.</summary>
    string BuildBody(string systemPrompt, string userContent, string model, bool includeSentenceTranslation, Uri? endpoint)
        => BuildBody(systemPrompt, userContent, model, includeSentenceTranslation);

    /// <summary>Builds a request body from the full option set, including latency/compatibility tuning.</summary>
    string BuildBody(LlmRequestOptions options)
        => BuildBody(options.SystemPrompt, options.UserContent, options.Model,
            options.IncludeSentenceTranslation, options.Endpoint);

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

    /// <summary>Extracts the root element of the structured group array from the response envelope. Throws <see cref="PhraseResponseException"/> on structural mismatch.</summary>
    /// <example>
    /// OpenAI Chat Completions envelope: <c>choices[0].message.content</c> is an embedded JSON string whose root
    /// <c>groups</c> is the target. Anthropic is extracted from:
    /// <code>
    /// content[].tool_use.input.groups
    /// </code>
    /// </example>
    JsonElement ExtractGroupsJson(string envelopeJson);

    /// <summary>Extracts the <c>words</c> array from the same content root as <see cref="ExtractGroupsJson"/>. Returns an empty array when the provider omits it (tolerated for backward compatibility).</summary>
    JsonElement ExtractWordsJson(string envelopeJson);

    string? ExtractTranslation(string envelopeJson);

    /// <summary>Extracts the analysis payload and any recovery note from the provider response.</summary>
    (JsonElement Groups, JsonElement Words, string? Translation, string? RecoveryNote) ExtractPayload(
        string envelopeJson, bool includeSentenceTranslation)
        => (ExtractGroupsJson(envelopeJson), ExtractWordsJson(envelopeJson),
            includeSentenceTranslation ? ExtractTranslation(envelopeJson) : null, null);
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
