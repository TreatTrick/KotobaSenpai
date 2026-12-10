using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace KotobaSenpai.Platform.Windows.Llm;

/// <summary>
/// Google Gemini official REST protocol: <c>POST /v1beta/models/{model}:generateContent</c>, with
/// <c>generationConfig.responseJsonSchema</c> structured output and <c>x-goog-api-key</c> authentication.
/// </summary>
public sealed class GeminiGenerateContentProtocol : ILlmProtocol
{
    public LlmPromptProfile PromptProfile => LlmPromptProfile.GeminiGenerateContent;

    public string Path => "/v1beta/models/{model}:generateContent";

    public Uri NormalizeEndpointForProtocol(Uri endpoint, string model)
        => LlmEndpointHelper.ForGeminiProtocol(endpoint, model);

    public IReadOnlyList<Uri> GetAnalysisCandidates(Uri endpoint, string model)
        => LlmEndpointHelper.GeminiAnalysisCandidates(endpoint, model);

    public void ApplyAuthentication(HttpRequestMessage request, string apiKey)
        => request.Headers.Add("x-goog-api-key", apiKey);

    public string BuildBody(string systemPrompt, string userContent, string model, bool includeSentenceTranslation = true)
    {
        var generationConfig = new JsonObject
        {
            ["temperature"] = 0.0,
            ["maxOutputTokens"] = 4096,
            ["responseMimeType"] = "application/json",
            ["responseJsonSchema"] = PhraseGroupSchema.ForRequest(includeSentenceTranslation),
        };
        if (GeminiThinkingConfig.BuildGenerateContentThinkingConfig(model) is { } thinkingConfig)
            generationConfig["thinkingConfig"] = thinkingConfig;

        var payload = new JsonObject
        {
            ["systemInstruction"] = new JsonObject
            {
                ["parts"] = new JsonArray(new JsonObject { ["text"] = systemPrompt }),
            },
            ["contents"] = new JsonArray(
                new JsonObject
                {
                    ["role"] = "user",
                    ["parts"] = new JsonArray(new JsonObject { ["text"] = userContent }),
                }),
            ["generationConfig"] = generationConfig,
        };
        return payload.ToJsonString(new JsonSerializerOptions(JsonSerializerDefaults.Web));
    }

    public JsonElement ExtractGroupsJson(string envelopeJson)
        => ExtractContentRoot(envelopeJson, out _).GetProperty("groups");

    public JsonElement ExtractWordsJson(string envelopeJson)
        => GetWords(ExtractContentRoot(envelopeJson, out _));

    public string? ExtractTranslation(string envelopeJson)
        => PhraseResponseParser.ParseTranslation(ExtractContentRoot(envelopeJson, out _));

    public (JsonElement Groups, JsonElement Words, string? Translation, string? RecoveryNote) ExtractPayload(
        string envelopeJson, bool includeSentenceTranslation)
    {
        var root = ExtractContentRoot(envelopeJson, out var recoveryNote);
        return (root.GetProperty("groups"), GetWords(root),
            includeSentenceTranslation ? PhraseResponseParser.ParseTranslation(root) : null, recoveryNote);
    }

    private static JsonElement GetWords(JsonElement root)
        => root.TryGetProperty("words", out var words) ? words : JsonSerializer.SerializeToElement(Array.Empty<object>());

    private static JsonElement ExtractContentRoot(string envelopeJson, out string? recoveryNote)
    {
        using var doc = JsonDocument.Parse(envelopeJson);
        if (!doc.RootElement.TryGetProperty("candidates", out var candidates) || candidates.ValueKind != JsonValueKind.Array)
            throw new PhraseResponseException("Response lacks a candidates array.");

        var textBuilder = new StringBuilder();
        foreach (var candidate in candidates.EnumerateArray())
        {
            if (candidate.ValueKind != JsonValueKind.Object
                || !candidate.TryGetProperty("content", out var content)
                || content.ValueKind != JsonValueKind.Object
                || !content.TryGetProperty("parts", out var parts)
                || parts.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            foreach (var part in parts.EnumerateArray())
            {
                if (part.ValueKind != JsonValueKind.Object)
                    continue;
                if (part.TryGetProperty("thought", out var thought) && thought.ValueKind == JsonValueKind.True)
                    continue;
                if (part.TryGetProperty("text", out var textElement) && textElement.ValueKind == JsonValueKind.String)
                {
                    var chunk = textElement.GetString();
                    if (!string.IsNullOrEmpty(chunk))
                        textBuilder.Append(chunk);
                }
            }

            if (textBuilder.Length > 0)
                return LlmJsonExtractor.ExtractObject(textBuilder.ToString(), out recoveryNote);
        }

        throw new PhraseResponseException("Response lacks a non-thought text part with group data.");
    }
}
