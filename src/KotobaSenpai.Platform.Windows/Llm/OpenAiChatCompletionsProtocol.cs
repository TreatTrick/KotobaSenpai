using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace KotobaSenpai.Platform.Windows.Llm;

/// <summary>OpenAI Chat Completions protocol with JSON object output and a prompt-level output example.</summary>
public sealed class OpenAiChatCompletionsProtocol : ILlmProtocol
{
    private const string OutputExample = """{"groups":[{"modelGroupId":"g1","type":"grammar","parts":[["l0:t0","l0:t1"]],"label":"example","meaning":"example","grammar":"example"}],"words":[{"headword":"example","pos":"example","meaning":"example","grammar":"example","reading":""}]}""";

    /// <summary>Hosts that disable hidden thinking through a <c>thinking</c> object.</summary>
    private static readonly string[] ThinkingDisabledHosts = ["deepseek.com", "volces.com", "bigmodel.cn"];

    /// <summary>Hosts that disable hidden thinking through <c>enable_thinking</c>.</summary>
    private static readonly string[] DashScopeHosts = ["dashscope.aliyuncs.com", "dashscope-intl.aliyuncs.com"];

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
        => BuildBody(new LlmRequestOptions(systemPrompt, userContent, model)
        {
            IncludeSentenceTranslation = includeSentenceTranslation,
            Endpoint = endpoint,
        });

    public string BuildBody(LlmRequestOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        var example = options.IncludeSentenceTranslation
            ? OutputExample[..^1] + ",\"translation\":\"example\"}"
            : OutputExample;
        var payload = new JsonObject
        {
            ["model"] = options.Model,
            ["max_tokens"] = 4096,
        };
        var reasoningEffort = OpenAiReasoningEffort.Resolve(options.Tuning);
        if (reasoningEffort.Length > 0)
            payload["reasoning_effort"] = reasoningEffort;
        payload["temperature"] = 0.0;
        payload["messages"] = new JsonArray(
            new JsonObject
            {
                ["role"] = "system",
                ["content"] = options.SystemPrompt
                    + "\nJSON output structure example (replace all example values with the actual analysis):\n" + example,
            },
            new JsonObject { ["role"] = "user", ["content"] = options.UserContent });
        payload["response_format"] = new JsonObject { ["type"] = "json_object" };

        if (!options.Tuning.DisableExtraThinkingField)
            ApplyThinkingDisableField(payload, options.Endpoint);

        return payload.ToJsonString(new JsonSerializerOptions(JsonSerializerDefaults.Web));
    }

    public LlmProtocolTuning? DowngradeTuning(LlmRequestOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (!options.Tuning.DisableExtraThinkingField && HasThinkingDisableField(options.Endpoint))
            return options.Tuning with { DisableExtraThinkingField = true };
        return OpenAiReasoningEffort.Downgrade(options.Tuning);
    }

    private static void ApplyThinkingDisableField(JsonObject payload, Uri? endpoint)
    {
        if (MatchesHost(endpoint, ThinkingDisabledHosts))
            payload["thinking"] = new JsonObject { ["type"] = "disabled" };
        else if (MatchesHost(endpoint, DashScopeHosts))
            payload["enable_thinking"] = false;
    }

    private static bool HasThinkingDisableField(Uri? endpoint)
        => MatchesHost(endpoint, ThinkingDisabledHosts) || MatchesHost(endpoint, DashScopeHosts);

    private static bool MatchesHost(Uri? endpoint, IReadOnlyList<string> hosts)
        => endpoint is not null && hosts.Any(host =>
            endpoint.Host.Equals(host, StringComparison.OrdinalIgnoreCase)
            || endpoint.Host.EndsWith("." + host, StringComparison.OrdinalIgnoreCase));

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
