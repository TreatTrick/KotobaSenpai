using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using KotobaSenpai.Core.Llm;
using KotobaSenpai.Platform.Windows.Llm;

namespace KotobaSenpai.Platform.Windows.Tests;

public sealed class LlmConnectionDetectorTests
{
    [Fact]
    public void CreateSample_populates_local_pos_from_sample_token()
    {
        var span = Assert.Single(LlmConnectionDetector.CreateSample().LocalSpans);

        Assert.Equal("名詞", span.LocalPos);
    }

    [Fact]
    public async Task CheckAsync_succeeds_when_provider_omits_redundant_pos_in_compact_word_output()
    {
        var payload = JsonSerializer.Serialize(new
        {
            translation = "Japanese language",
            groups = Array.Empty<object>(),
            words = new[]
            {
                new
                {
                    headword = "日本語",
                    reading = "にほんご",
                    meaning = "Japanese (language)",
                    grammar = "Noun denoting the Japanese language.",
                },
            },
        });
        var envelope = JsonSerializer.Serialize(new
        {
            steps = new[]
            {
                new
                {
                    type = "model_output",
                    content = new[]
                    {
                        new { type = "text", text = payload },
                    },
                },
            },
        });
        var handler = new StaticResponseHandler(envelope);
        var settings = new ReadOnlySettingsStub();
        using var httpClient = new HttpClient(handler);
        var detector = new LlmConnectionDetector(
            httpClient,
            new LlmProtocolRegistry());

        var result = await detector.CheckAsync(new LlmConfiguration(
            LlmProtocolIds.GeminiInteractions,
            "https://generativelanguage.googleapis.com",
            "test-key",
            "gemini-3.8-flash"));

        Assert.True(result.Succeeded, result.ErrorDetail);
        Assert.Equal(AgentResultCode.Ok, result.Code);
    }

    [Fact]
    public async Task DetectAsync_bypasses_cached_route_and_tuning_and_validates_payload()
    {
        var payload = JsonSerializer.Serialize(new
        {
            groups = Array.Empty<object>(),
            words = new[] { new { headword = "日本語", pos = "名詞", meaning = "Japanese", grammar = "Noun" } },
        });
        var responsesEnvelope = JsonSerializer.Serialize(new
        {
            output = new[] { new { type = "message", content = new[] { new { type = "output_text", text = payload } } } },
        });
        var requests = new List<(Uri Uri, string Body)>();
        using var httpClient = new HttpClient(new CallbackHandler(async request =>
        {
            var body = await request.Content!.ReadAsStringAsync();
            requests.Add((request.RequestUri!, body));
            if (requests.Count == 1)
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            if (requests.Count == 2)
                return new HttpResponseMessage(HttpStatusCode.BadRequest)
                {
                    Content = new StringContent("""{"error":{"message":"unsupported reasoning.effort"}}""", Encoding.UTF8, "application/json"),
                };
            if (requests.Count == 3)
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(responsesEnvelope, Encoding.UTF8, "application/json"),
                };
            return new HttpResponseMessage(HttpStatusCode.BadRequest)
            {
                Content = new StringContent("""{"error":{"message":"unsupported reasoning.effort"}}""", Encoding.UTF8, "application/json"),
            };
        }));
        var registry = new LlmProtocolRegistry();
        var dispatcher = new LlmRequestDispatcher(httpClient, registry);
        var settings = new StaticLlmSettings(LlmProtocolIds.OpenAiResponses, "https://provider.example");
        var analyzer = new LlmPhraseAnalyzer(settings, dispatcher);
        var detector = new LlmConnectionDetector(dispatcher, registry);

        var analysisResult = await analyzer.AnalyzeAsync(LlmConnectionDetector.CreateSample());
        Assert.True(analysisResult.Succeeded);

        var detectResult = await detector.DetectAsync(new LlmConfiguration(
            LlmProtocolIds.OpenAiResponses, "https://provider.example", "test-key", "test-model"));
        Assert.False(detectResult.Succeeded);
        // DetectAsync starts from the default tuning (reasoning.effort=none) rather than reusing the cached downgrade.
        using var doc = JsonDocument.Parse(requests[3].Body);
        Assert.Equal("none", doc.RootElement.GetProperty("reasoning").GetProperty("effort").GetString());
    }

    [Fact]
    public async Task DetectAsync_downgrades_tuning_on_http_400_without_reusing_cached_route()
    {
        var payload = JsonSerializer.Serialize(new
        {
            groups = Array.Empty<object>(),
            words = new[] { new { spanIndex = 0, headword = "日本語", pos = "名詞", meaning = "Japanese", grammar = "Noun" } },
        });
        var responsesEnvelope = JsonSerializer.Serialize(new
        {
            output = new[] { new { type = "message", content = new[] { new { type = "output_text", text = payload } } } },
        });
        var requests = new List<(Uri Uri, string Body)>();
        using var httpClient = new HttpClient(new CallbackHandler(async request =>
        {
            var body = await request.Content!.ReadAsStringAsync();
            requests.Add((request.RequestUri!, body));
            if (body.Contains("\"none\"", StringComparison.Ordinal))
                return new HttpResponseMessage(HttpStatusCode.BadRequest)
                {
                    Content = new StringContent("""{"error":{"message":"unsupported reasoning.effort"}}""", Encoding.UTF8, "application/json"),
                };
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(responsesEnvelope, Encoding.UTF8, "application/json"),
            };
        }));
        var registry = new LlmProtocolRegistry();
        var dispatcher = new LlmRequestDispatcher(httpClient, registry);
        var detector = new LlmConnectionDetector(dispatcher, registry);

        var result = await detector.DetectAsync(new LlmConfiguration(
            LlmProtocolIds.OpenAiResponses, "https://provider.example/v1/responses", "test-key", "test-model"));

        Assert.True(result.Succeeded, result.ErrorDetail);
        Assert.Equal(2, requests.Count);
        using var firstBody = JsonDocument.Parse(requests[0].Body);
        using var secondBody = JsonDocument.Parse(requests[1].Body);
        Assert.Equal("none", firstBody.RootElement.GetProperty("reasoning").GetProperty("effort").GetString());
        Assert.NotEqual("none", secondBody.RootElement.GetProperty("reasoning").GetProperty("effort").GetString());
    }

    private sealed class StaticLlmSettings(string protocol, string endpoint) : KotobaSenpai.TestSupport.SettingsStub
    {
        public override string? GetValue(string key) => key switch
        {
            KotobaSenpai.Core.Llm.LlmSettingsKeys.Protocol => protocol,
            KotobaSenpai.Core.Llm.LlmSettingsKeys.Endpoint => endpoint,
            KotobaSenpai.Core.Llm.LlmSettingsKeys.ApiKey => "test-key",
            KotobaSenpai.Core.Llm.LlmSettingsKeys.Model => "test-model",
            _ => null,
        };
        public override void SetValue(string key, string? value)
            => throw new InvalidOperationException("Settings must remain read-only.");
    }

    private sealed class CallbackHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> handler) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => handler(request);
    }

    private sealed class ReadOnlySettingsStub : KotobaSenpai.TestSupport.SettingsStub
    {
        public override string? GetValue(string key) => null;
        public override void SetValue(string key, string? value)
            => throw new InvalidOperationException("Connection check must not save settings.");
    }

    private sealed class StaticResponseHandler(string envelope) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(envelope, Encoding.UTF8, "application/json"),
            });
    }
}
