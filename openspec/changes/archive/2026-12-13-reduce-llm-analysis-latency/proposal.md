## Why

End-to-end LLM phrase analysis currently takes 10+ seconds per dialogue line due to redundant pre-request CPU OCR runs, unpooled HTTP connections, un-disabled reasoning/thinking across provider endpoints, slowest-segment blocking across multi-sentence screens, and forcing the LLM to generate full explanations for every basic Japanese particle and auxiliary. Eliminating these bottlenecks cuts both token output and transport/waiting overhead without sacrificing content-word learning depth or multi-protocol compatibility.

## What Changes

- **Skip basic particles/auxiliaries in LLM `words[]` output with local static glossary fallback**:
  - Keep all particles and auxiliaries in `Segment text` and the `token table` so sentence translation, contextual kanji reading disambiguation, and multi-token `groups[]` detection preserve full grammatical context.
  - Exclude single-token, unmerged high-frequency basic particles (`は`, `が`, `を`, `の`, `に`, `で`, `へ`, `と`, `も`, `や`, `か`, `ね`, `よ`, `な`, `わ`, `さ`, `ぞ`, `ぜ`, `て`) and isolated basic auxiliaries (`だ`, `です`, `た`, `ます`) from the LLM `words[]` explanation list when the effective explanation language is covered by the built-in static glossary (e.g., Simplified Chinese and English); retain nuance/compound particles (e.g., `こそ`, `さえ`, `すら`, `ばかり`, `ほど`, `くらい`/`ぐらい`, `だけ`, `しか`, `のに`, `ものの`, `くせに`, `ながら`, `つつ`, `っけ`, `かしら`, `ってば`) and multi-token merged spans for LLM explanation.
  - Keep underlines on skipped basic particles/auxiliaries and serve their hover explanations locally in 0 ms (0 cloud tokens) from a static multilingual glossary; for arbitrary custom explanation languages outside the static glossary, keep requesting LLM explanations to preserve language fidelity.
- **Disable hidden thinking uniformly across all 5 protocols with adaptive HTTP 400 fallback**:
  - Switch `OpenAiChatCompletionsProtocol` default `reasoning_effort` from `"low"` to `"none"`, disable thinking on major compatible reasoning hosts (`deepseek.com`, `volces.com`, `bigmodel.cn`, `dashscope.aliyuncs.com`, `dashscope-intl.aliyuncs.com`), enable Anthropic prompt caching (`cache_control: ephemeral`) on `AnthropicMessagesProtocol`, and keep minimal/disabled thinking budgets across `OpenAiResponsesProtocol`, `GeminiGenerateContentProtocol`, and `GeminiInteractionsProtocol`.
  - Add per-route `(protocolId, endpoint, model)` adaptive HTTP 400 fallback in `LlmPhraseAnalyzer` so third-party proxies that reject newer reasoning/caching fields automatically fall back once and cache the working request shape.
- **Per-segment progressive overlay publishing**:
  - Replace the all-or-nothing `Task.WhenAll` wait in `PhraseAnalysisOrchestrator` / `WordOverlayPublisher` with progressive `Task.WhenEach` publishing when 2+ uncached segments run concurrently, so faster sentences display underlines, groups, readings, and translations immediately.
- **Non-flickering in-place WPF popup refresh**:
  - Add `OverlayHoverController.UpdateSession(session)` and invoke it from `OverlayWindow.RenderCurrent` when only overlay annotations/meanings enrich without changing word text or screen bounds, refreshing open popups in-place without dismissing or flickering them.
- **HTTP transport connection pooling & compression (`LlmHttpClient`)**:
  - Replace `HttpClientHandler` with a tuned `SocketsHttpHandler` (HTTP/2 multiple connections, pooled connection lifetime/keep-alive pings, gzip/brotli/deflate decompression, `AllowAutoRedirect = false`).
- **Bit-exact OCR frame deduplication during stabilization (`MeikiOcrWordRecognizer`)**:
  - Cache the most recent frame's BGRA buffer and `MeikiLine[]` result for a short window (2 s) so `StableWindowWordRecognizer`'s repeated polls on a static frame skip redundant CPU ONNX inference via fast SIMD byte comparison.
- **Explicit Non-Goals**:
  - Do **NOT** shorten or compress the explanation depth/length of `meaning` or `grammar` for content words or nuance particles.
  - Do **NOT** split phrase analysis into dual-track (Fast + Slow) LLM requests in this change.

## Capabilities

### New Capabilities
<!-- None; all changes extend or refine existing capabilities. -->

### Modified Capabilities
- `llm-word-meanings`: Exclude unmerged basic particles and isolated basic auxiliaries from LLM `words[]` generation for built-in explanation languages while preserving them in sentence/token context, and serve their hover explanations from a local static multilingual glossary (0 ms, 0 cloud tokens).
- `llm-protocol-abstraction`: Default OpenAI-compatible reasoning effort to `"none"`, add compatible-host thinking-disable fields and Anthropic prompt caching, and support adaptive HTTP 400 fallback cached per route across all 5 wire protocols.
- `staged-overlay-analysis`: Allow multi-segment uncached analysis batches to publish progressive per-segment overlay updates as each segment completes, rather than blocking all segments on the slowest request.
- `phrase-popup-presentation`: Refresh an open hover popup in-place without dismissing or flickering when a session update only enriches annotations/meanings over an identical word layout.
- `workflow-concurrency-and-transport`: Upgrade `LlmHttpClient` to a pooled, compressed, HTTP/2 keep-alive `SocketsHttpHandler` aligned with `AppUpdateHttpClient`.
- `meikiocr-ocr`: Deduplicate consecutive bit-identical frames in `MeikiOcrWordRecognizer` during stabilization polling to skip redundant CPU ONNX inference.

## Impact

- **Core (`KotobaSenpai.Core`)**: `BasicParticleGlossary` (new), `SentenceTokenBuilder` / `PhrasePromptBuilder` input vs. output filtering coordination, `WordOverlayPublisher` / `PhraseRunAssembler` local fallback `WordMeaningView` injection, `PhraseAnalysisOrchestrator` `Task.WhenEach` progressive callback, `WordOverlayPublisher` progressive publishing. (Also clean up stray untracked `src/KotobaSenpai.Core/PhraseAnalysis/PhraseAnalysisStage.cs` left from an aborted earlier turn.)
- **Platform (`KotobaSenpai.Platform.Windows`)**: `PhrasePromptBuilder`, `ILlmProtocol` & all 5 protocol classes, `LlmPhraseAnalyzer` (per-route HTTP 400 adaptive tuning cache), `LlmHttpClient` (`SocketsHttpHandler`), `MeikiOcrWordRecognizer` (short-lived bit-exact frame cache).
- **Presentation (`KotobaSenpai.Presentation.Wpf`)**: `OverlayWindow`, `OverlayHoverController`, and `PhrasePopup` (in-place `DataContext` refresh when word layout is unchanged).
- **Tests**: Unit and integration tests across `KotobaSenpai.Core.Tests`, `KotobaSenpai.Platform.Windows.Tests`, and `KotobaSenpai.Presentation.Wpf.Tests`.
