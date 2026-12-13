## ADDED Requirements

### Requirement: LLM HTTP transport uses pooled, compressed, keep-alive connections
`LlmHttpClient.Create()` SHALL construct `HttpClient` over `SocketsHttpHandler` configured for low-latency, secure API reuse:
- `AllowAutoRedirect = false` (preserving redirect rejection);
- `AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Brotli | DecompressionMethods.Deflate`;
- `PooledConnectionLifetime = TimeSpan.FromMinutes(10)` and `PooledConnectionIdleTimeout = TimeSpan.FromMinutes(5)`;
- `EnableMultipleHttp2Connections = true`, `ConnectTimeout = TimeSpan.FromSeconds(8)`, and HTTP/2 keep-alive pings (`KeepAlivePingDelay = TimeSpan.FromSeconds(30)`, `KeepAlivePingTimeout = TimeSpan.FromSeconds(5)`, `KeepAlivePingPolicy = HttpKeepAlivePingPolicy.WithActiveRequests`);
- `Timeout = TimeSpan.FromSeconds(30)`.

#### Scenario: LlmHttpClient enforces non-redirecting pooled transport with decompression
- **WHEN** `LlmHttpClient.Create()` initializes the shared HTTP client for `LlmPhraseAnalyzer`
- **THEN** it uses `SocketsHttpHandler` with `AllowAutoRedirect = false`, automatic gzip/brotli/deflate decompression, bounded connection pooling, HTTP/2 keep-alive pings, and a 30-second request timeout
