using KotobaSenpai.Core.Llm;

namespace KotobaSenpai.Core.Tests.Llm;

public sealed class LlmEndpointPolicyTests
{
    [Theory]
    [InlineData("https://api.openai.com/v1/responses")]
    [InlineData("https://generativelanguage.googleapis.com/v1beta/interactions")]
    [InlineData("http://localhost:11434/v1/chat/completions")]
    [InlineData("http://127.0.0.1:8080/v1/messages")]
    [InlineData("http://[::1]:8000/v1/chat/completions")]
    public void Accepts_https_and_loopback_http_endpoints(string endpoint)
    {
        var ok = LlmEndpointPolicy.TryValidateEndpoint(endpoint, out var uri, out var reason);

        Assert.True(ok);
        Assert.NotNull(uri);
        Assert.Null(reason);
    }

    [Theory]
    [InlineData("http://example.com/v1/chat/completions")]
    [InlineData("http://api.provider.test/v1/responses")]
    [InlineData("ftp://example.com/v1/chat/completions")]
    [InlineData("not-a-url")]
    [InlineData("")]
    public void Rejects_remote_plaintext_http_and_invalid_endpoints(string endpoint)
    {
        var ok = LlmEndpointPolicy.TryValidateEndpoint(endpoint, out var uri, out var reason);

        Assert.False(ok);
        Assert.Null(uri);
        Assert.False(string.IsNullOrWhiteSpace(reason));
    }
}
