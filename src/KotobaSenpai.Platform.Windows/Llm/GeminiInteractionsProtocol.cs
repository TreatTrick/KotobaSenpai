using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace KotobaSenpai.Platform.Windows.Llm;

/// <summary>
/// Google Gemini Interactions REST protocol: <c>POST /v1beta/interactions</c> (or <c>/v1/interactions</c>),
/// with <c>response_format</c> JSON schema, stateless <c>store = false</c>, and <c>x-goog-api-key</c> authentication.
/// </summary>
public sealed class GeminiInteractionsProtocol : ILlmProtocol
{
    public LlmPromptProfile PromptProfile => LlmPromptProfile.GeminiInteractions;

    public string Path => "/v1beta/interactions";

    public Uri NormalizeEndpointForProtocol(Uri endpoint, string model)
        => LlmEndpointHelper.ForGeminiInteractionsProtocol(endpoint);

    public IReadOnlyList<Uri> GetAnalysisCandidates(Uri endpoint, string model)
        => LlmEndpointHelper.GeminiInteractionsCandidates(endpoint);

    public void ApplyAuthentication(HttpRequestMessage request, string apiKey)
        => request.Headers.Add("x-goog-api-key", apiKey);

    public string BuildBody(string systemPrompt, string userContent, string model, bool includeSentenceTranslation = true)
    {
        var payload = new JsonObject
        {
            ["model"] = LlmEndpointHelper.NormalizeGeminiModelId(model),
            ["system_instruction"] = systemPrompt,
            ["input"] = userContent,
            ["store"] = false,
            ["generation_config"] = new JsonObject
            {
                ["max_output_tokens"] = 4096,
                ["thinking_level"] = GeminiThinkingConfig.SelectInteractionsThinkingLevel(model),
            },
            ["response_format"] = new JsonObject
            {
                ["type"] = "text",
                ["mime_type"] = "application/json",
                ["schema"] = PhraseGroupSchema.ForRequest(includeSentenceTranslation),
            },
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
        if (!doc.RootElement.TryGetProperty("steps", out var steps) || steps.ValueKind != JsonValueKind.Array)
            throw new PhraseResponseException("Response lacks a steps array.");

        var textBuilder = new StringBuilder();
        foreach (var step in steps.EnumerateArray())
        {
            if (step.ValueKind != JsonValueKind.Object
                || !step.TryGetProperty("type", out var stepType)
                || stepType.GetString() != "model_output"
                || !step.TryGetProperty("content", out var content)
                || content.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            foreach (var block in content.EnumerateArray())
            {
                if (block.ValueKind != JsonValueKind.Object
                    || !block.TryGetProperty("type", out var blockType)
                    || blockType.GetString() != "text")
                {
                    continue;
                }

                if (block.TryGetProperty("text", out var textElement) && textElement.ValueKind == JsonValueKind.String)
                {
                    var chunk = textElement.GetString();
                    if (!string.IsNullOrEmpty(chunk))
                        textBuilder.Append(chunk);
                }
            }
        }

        if (textBuilder.Length > 0)
            return LlmJsonExtractor.ExtractObject(textBuilder.ToString(), out recoveryNote);

        throw new PhraseResponseException("Response lacks a model_output text block with group data.");
    }
}
