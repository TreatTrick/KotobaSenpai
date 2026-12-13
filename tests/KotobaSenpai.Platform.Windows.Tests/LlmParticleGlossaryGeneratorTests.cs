using System.Net;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using KotobaSenpai.Core.Llm;
using KotobaSenpai.Core.PhraseAnalysis;
using KotobaSenpai.Core.Settings;
using KotobaSenpai.Platform.Windows.Llm;
using LlmSettingsKeys = KotobaSenpai.Core.Llm.LlmSettingsKeys;

namespace KotobaSenpai.Platform.Windows.Tests;

public sealed class LlmParticleGlossaryGeneratorTests
{
    private static readonly JsonSerializerOptions WebOptions = new(JsonSerializerDefaults.Web);

    [Theory]
    [InlineData(LlmProtocolIds.OpenAiChat)]
    [InlineData(LlmProtocolIds.OpenAiResponses)]
    [InlineData(LlmProtocolIds.Anthropic)]
    [InlineData(LlmProtocolIds.Gemini)]
    [InlineData(LlmProtocolIds.GeminiInteractions)]
    public async Task Every_supported_protocol_returns_all_23_entries(string protocol)
    {
        var handler = new RecordingHandler(_ => (HttpStatusCode.OK, Envelope(protocol)));
        var generator = Create(protocol, handler);

        var entries = await generator.GenerateAsync("French");

        Assert.NotNull(entries);
        Assert.Equal(BasicParticleCatalog.EntryCount, entries.Count);
        Assert.Equal("meaning-は", entries[("は", "助詞")].Meaning);
        Assert.Equal("meaning-です", entries[("です", "助動詞")].Meaning);
        var sent = Assert.Single(handler.Requests);
        var body = Decoded(sent.Body);
        Assert.Contains("French", body);
        Assert.Contains("は|助詞", body);
        Assert.Contains("ます|助動詞", body);
        // The part of speech keeps the app's Japanese UniDic notation, matching the built-in glossaries.
        Assert.Contains("do not translate `pos`", body);
        Assert.Contains("exclusively in the target explanation language", body);
    }

    [Theory]
    [InlineData(LlmProtocolIds.OpenAiChat)]
    [InlineData(LlmProtocolIds.Anthropic)]
    public async Task A_missing_entry_returns_only_the_catalog_surfaces_the_model_answered(string protocol)
    {
        var handler = new RecordingHandler(_ => (HttpStatusCode.OK, Envelope(protocol, includeAuxiliaries: false)));
        var generator = Create(protocol, handler);

        var entries = await generator.GenerateAsync("French");

        Assert.NotNull(entries);
        Assert.Equal(19, entries.Count);
        Assert.DoesNotContain(("です", "助動詞"), entries.Keys);
    }

    [Fact]
    public async Task Entries_whose_headword_is_not_canonical_are_dropped()
    {
        var handler = new RecordingHandler(_ => (HttpStatusCode.OK, Envelope(LlmProtocolIds.OpenAiChat, extraHeadword: "こそ")));
        var generator = Create(LlmProtocolIds.OpenAiChat, handler);

        var entries = await generator.GenerateAsync("French");

        Assert.NotNull(entries);
        Assert.Equal(BasicParticleCatalog.EntryCount, entries.Count);
        Assert.DoesNotContain(entries.Keys, key => key.Surface == "こそ");
    }

    [Fact]
    public async Task Missing_configuration_returns_null_without_a_request()
    {
        var handler = new RecordingHandler(_ => (HttpStatusCode.OK, Envelope(LlmProtocolIds.OpenAiChat)));
        var generator = new LlmParticleGlossaryGenerator(new Settings(apiKey: ""), new HttpClient(handler));

        Assert.Null(await generator.GenerateAsync("French"));
        Assert.Empty(handler.Requests);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task Provider_errors_return_null_instead_of_throwing(HttpStatusCode status)
    {
        var handler = new RecordingHandler(_ => (status, """{"error":"rejected"}"""));
        var generator = Create(LlmProtocolIds.OpenAiChat, handler);

        Assert.Null(await generator.GenerateAsync("French"));
    }

    [Fact]
    public async Task An_unusable_payload_returns_null_instead_of_throwing()
    {
        var handler = new RecordingHandler(_ => (HttpStatusCode.OK, """{"choices":[{"message":{"content":"not json"}}]}"""));
        var generator = Create(LlmProtocolIds.OpenAiChat, handler);

        Assert.Null(await generator.GenerateAsync("French"));
    }

    [Fact]
    public async Task An_endpoint_rejecting_the_envelope_is_retried_with_a_downgrade_on_the_same_address()
    {
        var handler = new RecordingHandler(request => ReasoningEffort(request.Body) == "low"
            ? (HttpStatusCode.OK, Envelope(LlmProtocolIds.OpenAiChat))
            : (HttpStatusCode.BadRequest, """{"error":"unsupported field"}"""));
        var generator = Create(LlmProtocolIds.OpenAiChat, handler);

        var entries = await generator.GenerateAsync("French");

        Assert.NotNull(entries);
        Assert.Equal(BasicParticleCatalog.EntryCount, entries.Count);
        Assert.Equal(["none", "low"], handler.Requests.Select(request => ReasoningEffort(request.Body)).ToArray());
        Assert.Single(handler.Requests.Select(request => request.Uri).Distinct());
    }

    [Fact]
    public async Task A_routing_error_moves_to_the_next_candidate_address()
    {
        var handler = new RecordingHandler(request => request.Uri.AbsolutePath == "/"
            ? (HttpStatusCode.NotFound, "")
            : (HttpStatusCode.OK, Envelope(LlmProtocolIds.OpenAiChat)));
        var generator = Create(LlmProtocolIds.OpenAiChat, handler);

        Assert.NotNull(await generator.GenerateAsync("French"));
        Assert.True(handler.Requests.Count > 1);
    }

    private static LlmParticleGlossaryGenerator Create(string protocol, RecordingHandler handler)
        => new(new Settings(protocol: protocol), new HttpClient(handler));

    private static string ReasoningEffort(string body)
    {
        using var document = JsonDocument.Parse(body);
        return document.RootElement.TryGetProperty("reasoning_effort", out var value)
            ? value.GetString() ?? string.Empty
            : "<omitted>";
    }

    /// <summary>Provider bodies escape non-ASCII as \\uXXXX, so re-serialize without escaping for text assertions.</summary>
    private static string Decoded(string body)
    {
        using var document = JsonDocument.Parse(body);
        return JsonSerializer.Serialize(document.RootElement,
            new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
    }

    private static string Envelope(string protocol, bool includeAuxiliaries = true, string? extraHeadword = null)
    {
        var keys = includeAuxiliaries
            ? BasicParticleCatalog.Keys
            : BasicParticleCatalog.Keys.Where(key => key.Pos1 == "助詞").ToArray();
        var words = keys
            .Select(key => Word(key.Surface))
            .ToList();
        if (extraHeadword is not null)
            words.Add(Word(extraHeadword));
        var payload = JsonSerializer.Serialize(new { groups = Array.Empty<object>(), words }, WebOptions);
        return protocol switch
        {
            LlmProtocolIds.Anthropic => JsonSerializer.Serialize(new
            {
                content = new[]
                {
                    new { type = "tool_use", name = "return_groups", input = new { groups = Array.Empty<object>(), words } },
                },
            }, WebOptions),
            LlmProtocolIds.OpenAiResponses => JsonSerializer.Serialize(new
            {
                output = new[]
                {
                    new { type = "message", content = new[] { new { type = "output_text", text = payload } } },
                },
            }, WebOptions),
            LlmProtocolIds.Gemini => JsonSerializer.Serialize(new
            {
                candidates = new[] { new { content = new { parts = new[] { new { text = payload } } } } },
            }, WebOptions),
            LlmProtocolIds.GeminiInteractions => JsonSerializer.Serialize(new
            {
                steps = new[]
                {
                    new
                    {
                        type = "model_output",
                        content = new[] { new { type = "text", text = payload } },
                    },
                },
            }, WebOptions),
            _ => JsonSerializer.Serialize(
                new { choices = new[] { new { message = new { content = payload } } } }, WebOptions),
        };
    }

    private static GlossaryWord Word(string surface)
        => new(surface, "pos", "meaning-" + surface, "grammar-" + surface, "");

    private sealed record GlossaryWord(string Headword, string Pos, string Meaning, string Grammar, string Reading);

    private sealed class Settings(string protocol = LlmProtocolIds.OpenAiChat, string apiKey = "secret") : KotobaSenpai.TestSupport.SettingsStub
    {
        public override string? GetValue(string key) => key switch
        {
            LlmSettingsKeys.Endpoint => "https://example.com",
            LlmSettingsKeys.Protocol => protocol,
            LlmSettingsKeys.ApiKey => apiKey,
            LlmSettingsKeys.Model => "test-model",
            _ => null,
        };

        public override void SetValue(string key, string? value) { }
    }

    private sealed record SentRequest(Uri Uri, string Body);

    private sealed class RecordingHandler(
        Func<SentRequest, (HttpStatusCode Status, string Body)> respond) : HttpMessageHandler
    {
        public List<SentRequest> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var sent = new SentRequest(request.RequestUri!,
                await request.Content!.ReadAsStringAsync(cancellationToken));
            Requests.Add(sent);
            var (status, body) = respond(sent);
            return new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        }
    }
}
