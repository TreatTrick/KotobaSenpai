# workflow-concurrency-and-transport Specification

## Purpose

Define thread-safe publication lifecycle, cohesive workflow collaborator contracts, and managed HTTP update transport.
## Requirements
### Requirement: Recognition workflow state and background publication are synchronized and bounded

`WordOverlayApplicationService` MUST synchronize all reads and writes to `_lastRecognizedText` across threads, MUST track the `PublishLatestAsync` background worker task, and MUST cancel and observe any in-flight/pending background publication cleanly when `Hide()`, `Suspend()`, or `Dispose()` runs.

#### Scenario: Concurrent recognition and language/translation changes do not race on _lastRecognizedText

- **WHEN** `BeginChangedAndShowAsync` completes OCR on a background thread concurrently with `Hide()` or preference change events on the UI thread
- **THEN** `_lastRecognizedText` updates and invalidations SHALL be serialized cleanly without torn state or stale suppression of the next recognition cycle.

#### Scenario: Disposing WordOverlayApplicationService shuts down the publication worker cleanly

- **WHEN** `WordOverlayApplicationService.Dispose()` or `DisposeAsync()` is called while a queued publication is pending or executing
- **THEN** the service SHALL cancel its internal publication token, drain or fail pending `TaskCompletionSource` handles deterministically, and leave zero unobserved worker exceptions.

### Requirement: High-fan-in workflow and ViewModel constructors use cohesive collaborator contracts

`WordOverlayApplicationService` SHALL replace its six nullable optional constructor parameters with a cohesive collaborator options contract (e.g., `WordOverlayCollaborators` or `WordOverlayWorkflowOptions`) so adding optional workflow hooks does not force cascading test signature edits across unrelated tests, while keeping all ViewModel constructors explicitly composed with zero optional parameters as enforced by `CompositionBoundaryTests`.

#### Scenario: Adding a workflow diagnostic or preference collaborator preserves existing constructor call sites

- **WHEN** `WordOverlayApplicationService` is constructed in unit tests with its core required ports (`IWindowWordRecognizer`, `IOcrWordGroupingService`, `IOverlayRenderer`, `PhraseAnalysisOrchestrator`) and optional `WordOverlayWorkflowOptions`
- **THEN** tests that only exercise recognition/overlay flow SHALL NOT require updating a 10-argument positional constructor signature.

### Requirement: Update transport manages HTTP connections safely

`GitHubAppUpdateSource` MUST NOT receive an unmanaged scoped `new HttpClient()` instantiated inline inside DI registration; application update HTTP calls SHALL use a managed `HttpClient` factory configured with `SocketsHttpHandler` (`PooledConnectionLifetime`) and explicit ownership/disposal aligned with `LlmHttpClient`.

#### Scenario: Update source reuses pooled connections across scopes without DNS staleness

- **WHEN** `DesktopComposition` constructs `IAppUpdateSource` across window scopes
- **THEN** HTTP transport SHALL use a shared pooled handler policy (`SocketsHttpHandler.PooledConnectionLifetime`) rather than creating unmanaged per-scope `HttpClient` instances.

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

