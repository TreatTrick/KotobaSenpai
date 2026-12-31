using System.Net.Http;

namespace KotobaSenpai.Platform.Windows.Anki;

/// <summary>Owns the shared <see cref="HttpClient"/> instance used for local AnkiConnect requests.</summary>
public sealed class AnkiConnectHttpClientHandle : IDisposable
{
    public HttpClient Client { get; } = new(new SocketsHttpHandler
    {
        // Reject redirects so API keys and note payloads are only sent to the configured endpoint.
        AllowAutoRedirect = false,
    }, disposeHandler: true)
    {
        Timeout = TimeSpan.FromSeconds(5),
    };

    public void Dispose() => Client.Dispose();
}
