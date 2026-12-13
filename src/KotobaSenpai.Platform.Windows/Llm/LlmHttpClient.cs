using System.Net;
using System.Net.Http;

namespace KotobaSenpai.Platform.Windows.Llm;

/// <summary>
/// Shared provider transport policy for recognition and configuration entry points: a pooled, compressed,
/// HTTP/2 keep-alive connection reused across requests so repeated analyses skip TLS and connection setup.
/// </summary>
public static class LlmHttpClient
{
    public static HttpClient Create()
    {
        var handler = new SocketsHttpHandler
        {
            // Reject redirects: the configured endpoint must be the only host the BYOK key is sent to.
            AllowAutoRedirect = false,
            AutomaticDecompression = DecompressionMethods.GZip
                | DecompressionMethods.Brotli
                | DecompressionMethods.Deflate,
            PooledConnectionLifetime = TimeSpan.FromMinutes(10),
            PooledConnectionIdleTimeout = TimeSpan.FromMinutes(5),
            EnableMultipleHttp2Connections = true,
            ConnectTimeout = TimeSpan.FromSeconds(8),
            KeepAlivePingDelay = TimeSpan.FromSeconds(30),
            KeepAlivePingTimeout = TimeSpan.FromSeconds(5),
            KeepAlivePingPolicy = HttpKeepAlivePingPolicy.WithActiveRequests,
        };
        return new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(30) };
    }
}
