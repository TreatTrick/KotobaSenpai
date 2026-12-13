## 1. Housekeeping & Core Basic Particle Glossary

- [x] 1.1 Remove the stray untracked `src/KotobaSenpai.Core/PhraseAnalysis/PhraseAnalysisStage.cs` file left before proposal creation.
- [x] 1.2 Add `BasicParticleGlossary` in `KotobaSenpai.Core/PhraseAnalysis/` classifying unmerged single-token basic particles (`は`, `が`, `を`, `の`, `に`, `で`, `へ`, `と`, `も`, `や`, `か`, `ね`, `よ`, `な`, `わ`, `さ`, `ぞ`, `ぜ`, `て` with `Pos1 == "助詞"`) and isolated basic auxiliaries (`だ`, `です`, `た`, `ます` with `Pos1 == "助動詞"`), while excluding nuance/compound particles and multi-token merged spans, and providing static 0 ms `WordMeaningView` definitions for built-in explanation languages (Simplified Chinese and English).
- [x] 1.3 Mark skippable basic particle/auxiliary spans in `LocalSpanSummary` / `SentenceTokenBuilder` (defaulting `false` for backward compatibility) and update `PhrasePromptBuilder` to keep full `Segment text` and `token table` context while omitting skippable spans from the `words[]` chunk table when `BasicParticleGlossary.SupportsLanguage(request.ExplanationLanguage)` is true (preserving full LLM explanations for content words, nuance particles, merged spans, and unsupported custom languages without shortening `meaning` or `grammar`).
- [x] 1.4 Update `PhraseRunAssembler` and `WordMeaningValidator` so skipped basic particles/auxiliaries are safely tolerated if echoed by the LLM and receive synthesized `WordMeaningView` entries from `BasicParticleGlossary` after successful segment completion (preserving `(SegmentId, SpanIndex)` binding and underlines).

## 2. Wire Protocols, Prompt Caching & Adaptive HTTP 400 Fallback

- [x] 2.1 Add `LlmProtocolTuning` and `LlmRequestOptions` to `ILlmProtocol` with backward-compatible default interface methods so existing `BuildBody` callers stay unchanged.
- [x] 2.2 Update `OpenAiChatCompletionsProtocol` to default `reasoning_effort` to `"none"` and attach thinking-disable fields for compatible reasoning hosts (`deepseek.com`, `volces.com`, `bigmodel.cn` -> `thinking: {"type":"disabled"}`; `dashscope.aliyuncs.com` / `dashscope-intl.aliyuncs.com` -> `enable_thinking: false`), and wire `LlmProtocolTuning` overrides in `OpenAiResponsesProtocol`.
- [x] 2.3 Update `AnthropicMessagesProtocol` to emit `"cache_control": {"type": "ephemeral"}` on the `system` block and `return_groups` tool when `DisablePromptCache` is false.
- [x] 2.4 Add per-route `(protocolId, configuredEndpoint, model)` tuning cache and same-endpoint HTTP 400 adaptive downgrade retry logic in `LlmPhraseAnalyzer` (preserving HTTP 404/405 address fallback and `singleEndpoint == true` semantics).

## 3. HTTP Transport & OCR Frame Deduplication

- [x] 3.1 Upgrade `LlmHttpClient.Create()` to `SocketsHttpHandler` with `AllowAutoRedirect = false`, `AutomaticDecompression = GZip | Brotli | Deflate`, `PooledConnectionLifetime = 10m`, `PooledConnectionIdleTimeout = 5m`, `EnableMultipleHttp2Connections = true`, `ConnectTimeout = 8s`, HTTP/2 keep-alive pings (`30s` / `5s`), and `Timeout = 30s`.
- [x] 3.2 Add a short-lived (2 s) bit-exact BGRA frame deduplication cache in `MeikiOcrWordRecognizer` keyed by `(Target.Handle, CropRegion, Width, Height)` using `Span.SequenceEqual`, skipping redundant ONNX inference on identical frames during `StableWindowWordRecognizer` polling.

## 4. Progressive Per-Segment Publishing & In-Place WPF Popup Refresh

- [x] 4.1 Update `PhraseAnalysisOrchestrator.AnalyzeAsync` to accept an optional `Action<PhraseAnalysisRun>? onProgress` callback and iterate uncached segment tasks with `Task.WhenEach` when 2+ uncached segments run concurrently, emitting partial runs with cached + completed segments so far.
- [x] 4.2 Wire `WordOverlayPublisher.AnalyzeAndPublishAsync` to publish progressive overlay updates from `onProgress` while enforcing epoch and cancellation checks.
- [x] 4.3 Add `OverlayHoverController.UpdateSession(WordOverlaySession)` and `PhrasePopup` in-place content refresh methods (`RefreshWordContent` / `RefreshGroupContent`), and update `OverlayWindow.RenderCurrent` to call `UpdateSession` instead of `StopHover()` when incoming word surfaces and screen rectangles match the currently rendered session.

## 5. Tests & Verification

- [x] 5.1 Add unit tests for `BasicParticleGlossary`, `SentenceTokenBuilder` / `PhrasePromptBuilder` particle filtering (Chinese/English skip vs. nuance/merged retention vs. unsupported custom language fallback), and `PhraseRunAssembler` glossary injection (verifying ASCII English identifiers/log messages per `ContributionConventionTests`).
- [x] 5.2 Update and expand `LlmPhraseAnalyzerTests` for `OpenAiChatCompletionsProtocol` `"none"` default, DeepSeek/Volces/BigModel/DashScope thinking-disable fields, Anthropic `cache_control`, and same-endpoint HTTP 400 adaptive fallback + route caching.
- [x] 5.3 Add tests for `PhraseAnalysisOrchestrator` / `WordOverlayPublisher` progressive `Task.WhenEach` publishing (2+ uncached segments vs. 1 uncached segment), `OverlayHoverTests` in-place `UpdateSession` refresh, and `MeikiOcrWordRecognizer` bit-exact frame deduplication.
- [x] 5.4 Run `dotnet build KotobaSenpai.slnx` and all 5 test suites (`Architecture`, `Core`, `Platform.Windows`, `Presentation.Wpf`, `App`) and confirm zero errors or skipped assertions.
