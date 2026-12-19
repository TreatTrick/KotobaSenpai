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
            new LlmPhraseAnalyzer(settings, httpClient),
            new LlmProtocolRegistry());

        var result = await detector.CheckAsync(new LlmConfiguration(
            LlmProtocolIds.GeminiInteractions,
            "https://generativelanguage.googleapis.com",
            "test-key",
            "gemini-3.8-flash"));

        Assert.True(result.Succeeded, result.ErrorDetail);
        Assert.Equal(AgentResultCode.Ok, result.Code);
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
