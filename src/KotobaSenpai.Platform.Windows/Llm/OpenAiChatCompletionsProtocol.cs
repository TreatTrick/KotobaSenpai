using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace KotobaSenpai.Platform.Windows.Llm;

/// <summary>OpenAI Chat Completions protocol with JSON object output and a prompt-level output example.</summary>
public sealed class OpenAiChatCompletionsProtocol : ILlmProtocol
{
    private const string OutputExample = """{"groups":[{"modelGroupId":"g1","type":"grammar","parts":[["l0:t0","l0:t1"]],"label":"example","meaning":"example","grammar":"example"}],"words":[{"headword":"example","pos":"example","meaning":"example","grammar":"example","reading":""}]}""";

    public LlmPromptProfile PromptProfile => LlmPromptProfile.OpenAiChatCompletions;

    public string Path => "/chat/completions";

    public void ApplyAuthentication(HttpRequestMessage request, string apiKey)
        => request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", apiKey);

    public string BuildBody(string systemPrompt, string userContent, string model, bool includeSentenceTranslation = true)
        => BuildBody(systemPrompt, userContent, model, includeSentenceTranslation, endpoint: null);

    public string BuildBody(
        string systemPrompt,
        string userContent,
        string model,
        bool includeSentenceTranslation,
        Uri? endpoint)
    {
        var example = includeSentenceTranslation ? OutputExample[..^1] + ",\"translation\":\"example\"}" : OutputExample;
        var payload = new JsonObject
        {
            ["model"] = model,
            ["max_tokens"] = 4096,
            ["reasoning_effort"] = "low",
            ["temperature"] = 0.0,
            ["messages"] = new JsonArray(
                new JsonObject { ["role"] = "system", ["content"] = systemPrompt + "\nJSON output structure example (replace all example values with the actual analysis):\n" + example },
                new JsonObject { ["role"] = "user", ["content"] = userContent }),
            ["response_format"] = new JsonObject
            {
                ["type"] = "json_object",
            },
        };
        if (IsDeepSeekEndpoint(endpoint))
            payload["thinking"] = new JsonObject { ["type"] = "disabled" };
        return payload.ToJsonString(new JsonSerializerOptions(JsonSerializerDefaults.Web));
    }

    private static bool IsDeepSeekEndpoint(Uri? endpoint)
        => endpoint is not null
            && (endpoint.Host.Equals("deepseek.com", StringComparison.OrdinalIgnoreCase)
                || endpoint.Host.EndsWith(".deepseek.com", StringComparison.OrdinalIgnoreCase));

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
        var choices = doc.RootElement.GetProperty("choices");
        if (choices.GetArrayLength() == 0)
            throw new PhraseResponseException("Response has an empty choices array.");
        var content = choices[0]
            .GetProperty("message").GetProperty("content").GetString()
            ?? throw new PhraseResponseException("Assistant content is empty.");
        return LlmJsonExtractor.ExtractObject(content, out recoveryNote);
    }

}
