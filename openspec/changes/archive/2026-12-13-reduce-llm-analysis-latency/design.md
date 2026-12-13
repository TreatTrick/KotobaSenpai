## Context

End-to-end LLM phrase analysis latency in KotobaSenpai currently averages 10+ seconds per dialogue line due to five compounding bottlenecks across OCR stabilization, HTTP transport, protocol configuration, prompt/output size, and batch orchestration:
1. `MeikiOcrWordRecognizer` runs full ~300 ms CPU ONNX inference 3–4 times per frame during `StableWindowWordRecognizer`'s 600 ms confirmation window even when the screen is static.
2. `LlmHttpClient` uses a basic `HttpClientHandler` without explicit `SocketsHttpHandler` HTTP/2 connection pooling, keep-alive pings, or response compression.
3. `OpenAiChatCompletionsProtocol` defaults `reasoning_effort` to `"low"` rather than `"none"`, only strips thinking on `deepseek.com`, and `AnthropicMessagesProtocol` does not emit ephemeral prompt caching headers.
4. `PhrasePromptBuilder` forces the LLM to output full `words[]` entries (`headword`, `pos`, `meaning`, `grammar`, `reading`) for every unmerged basic particle (`は`, `が`, `を`, `の`, `に`, `で`, `て`, etc.) and isolated basic auxiliary (`だ`, `です`, `た`, `ます`), inflating output tokens by ~35–45%.
5. `PhraseAnalysisOrchestrator` waits for `Task.WhenAll` across all segments in a screen before publishing any update, and `OverlayWindow.RenderCurrent` tears down open hover popups whenever a new session arrives.

Meanwhile, the user explicitly requires **no truncation/shortening** of content-word or nuance-particle explanations and **no dual-track Fast/Slow request split** in this change.

## Goals / Non-Goals

**Goals:**
- Cut LLM output token volume by ~35–45% on typical Japanese dialogue by excluding isolated high-frequency basic particles and basic auxiliaries from LLM `words[]` generation (when covered by a local static glossary) while retaining full sentence/token input context and preserving full explanation depth for content words, merged compounds, and nuance particles.
- Provide instant (0 ms, 0 cloud token) localized hover and group-detail explanations for skipped basic particles/auxiliaries via a static multilingual glossary (`BasicParticleGlossary`), while falling back to LLM generation for unsupported custom explanation languages.
- Disable hidden thinking by default across all 5 wire protocols (`OpenAiChatCompletions`, `OpenAiResponses`, `AnthropicMessages`, `GeminiGenerateContent`, `GeminiInteractions`), enable Anthropic ephemeral prompt caching, and add per-route adaptive HTTP 400 fallback caching in `LlmPhraseAnalyzer`.
- Publish multi-segment uncached screens progressively (`Task.WhenEach`) and refresh open WPF hover popups in-place (`OverlayHoverController.UpdateSession`) when word layout is unchanged.
- Upgrade `LlmHttpClient` to `SocketsHttpHandler` and deduplicate bit-identical OCR frames during stabilization.

**Non-Goals:**
- Do **not** split LLM analysis into dual-track (Fast + Slow) requests.
- Do **not** shorten, cap, or simplify `meaning` / `grammar` depth for content words, merged expressions, or nuance/compound particles.
- Do **not** modify `LlmConnectionDetector` probe semantics (connection checks still validate end-to-end provider structured output).

## Decisions

### D1. Input-Preserved / Output-Skipped Basic Particle Classification & Local Glossary Fallback
- **Classifier (`BasicParticleClassifier` in `KotobaSenpai.Core`)**:
  - A `LocalSpanSummary` is eligible for LLM `words[]` omission ONLY when:
    1. It wraps a single UniDic token (`span.TokenIds.Count == 1`) — multi-token merged compounds (e.g., `でも`, `について`, `頭を垂れる`) are **never** skipped;
    2. It has no kanji (`!JapaneseText.ContainsKanji(span.Surface)`) and no multi-reading ambiguity;
    3. Its source token matches either:
       - Basic particle (`Pos1 == "助詞"`): `は`, `が`, `を`, `の`, `に`, `で`, `へ`, `と`, `も`, `や`, `か`, `ね`, `よ`, `な`, `わ`, `さ`, `ぞ`, `ぜ`, `て`
       - Isolated basic auxiliary (`Pos1 == "助動詞"`): `だ`, `です`, `た`, `ます`
    4. The request's `ExplanationLanguage` is supported by `BasicParticleGlossary` (canonicalized match for built-in languages: `Simplified Chinese` / `Chinese` / `简体中文` / `中文`, and `English`).
  - All nuance/compound particles (`こそ`, `さえ`, `すら`, `ばかり`, `ほど`, `くらい`, `ぐらい`, `だけ`, `しか`, `のに`, `ものの`, `くせに`, `ながら`, `つつ`, `っけ`, `かしら`, `ってば`, etc.) remain in the LLM `words[]` request.
  - For arbitrary custom explanation languages (e.g., `French`, `Korean`), the classifier returns `false` so the LLM still generates native-language explanations without falling back to Chinese/English.
- **Data Flow**:
  - `SentenceTokenBuilder` attaches a flag or metadata (e.g., `bool IsBasicParticleOrAuxiliary` on `LocalSpanSummary`, defaulting `false` for backward compatibility) or `BasicParticleGlossary` evaluates `PhraseAnalysisRequest.Tokens` + `LocalSpans`. Attaching `IsBasicFunctionalWord` (or `SkipLlmWordMeaning` derived per token/span) on `LocalSpanSummary` keeps `PhrasePromptBuilder` stateless and avoids repeating UniDic POS inspection in Platform.
  - `PhrasePromptBuilder` ALWAYS includes all tokens in `Segment text` and `token table`, and filters out spans flagged as skippable (when the language is supported by `BasicParticleGlossary`) from the `Locally recognized contiguous word chunks` table and explicitly instructs the model to emit `words[]` only for those listed chunks.
  - `WordMeaningValidator` / `PhraseRunAssembler`: tolerates if a model still emits an entry for a skipped basic particle (either ignoring unrequested entries cleanly or letting normal span matching skip already-omitted chunks without cascading failures). After validating LLM-returned `words[]`, `PhraseRunAssembler` synthesizes `WordMeaningView` entries from `BasicParticleGlossary` for every skipped span in a **successful** segment (`SegmentId` and `SpanIndex` preserved), so underlines, word hover popups, and phrase-group member listings (`GetCoveredWordMeanings`) all work seamlessly at 0 ms.
- **Alternative Considered**: Leaving skipped particles without `WordMeaningView` (showing "no meaning") or hiding their underlines. Rejected because learners hovering `は`/`に`/`で` would perceive missing underlines/meanings as a recognition bug.

### D2. Uniform Non-Thinking Defaults, Anthropic Prompt Caching & Adaptive HTTP 400 Fallback
- **Protocol Defaults**:
  - `OpenAiChatCompletionsProtocol`: change `reasoning_effort` default from `"low"` to `"none"`, and emit host-matched thinking-disable fields when `Tuning.DisableExtraThinkingField == false`:
    - `deepseek.com`, `volces.com`, `bigmodel.cn` (and subdomains) -> `"thinking": { "type": "disabled" }`
    - `dashscope.aliyuncs.com`, `dashscope-intl.aliyuncs.com` -> `"enable_thinking": false`
  - `OpenAiResponsesProtocol`: keep `"reasoning": { "effort": "none" }`, parameterized by `Tuning`.
  - `AnthropicMessagesProtocol`: keep `"thinking": { "type": "disabled" }` and serialize `system` as `[{"type":"text","text":systemPrompt,"cache_control":{"type":"ephemeral"}}]` plus `"cache_control":{"type":"ephemeral"}` on the `return_groups` tool when `Tuning.DisablePromptCache == false`.
  - `GeminiGenerateContentProtocol` & `GeminiInteractionsProtocol`: preserve existing `GeminiThinkingConfig` minimum-thinking selection.
- **Adaptive Per-Route HTTP 400 Fallback (`LlmPhraseAnalyzer`)**:
  - Maintain `ConcurrentDictionary<(string ProtocolId, string ConfiguredEndpoint, string Model), LlmProtocolTuning> _acceptedTuning`.
  - When `singleEndpoint == false` and a candidate returns HTTP 400 (`BadRequest`), compute the next downgrade step for the active protocol:
    - OpenAI Chat/Responses: if extra thinking field was sent -> disable extra thinking field; else if `reasoning_effort` was `"none"` -> try `"low"`; else if `"low"` -> try `""` (omit `reasoning_effort`/`reasoning`).
    - Anthropic: if `cache_control` was enabled -> retry with `DisablePromptCache = true`.
  - Retry on the **same** candidate URI (never triggers HTTP 404/405 address switching). Once a response succeeds and parses cleanly, record the working `LlmProtocolTuning` in `_acceptedTuning` so all subsequent requests start with the compatible payload on attempt 1.
- **Alternative Considered**: Hardcoding `"low"` or omitting `reasoning_effort` globally. Rejected because `"none"` saves 1–5 s on reasoning-capable OpenAI/compatible models, while automatic cached fallback guarantees zero breakage on strict third-party proxies.

### D3. Per-Segment Progressive Publishing via `Task.WhenEach`
- In `PhraseAnalysisOrchestrator.AnalyzeAsync`, accept an optional `Action<PhraseAnalysisRun>? onProgress = null` callback.
- When `uncached.Count >= 2` and `onProgress is not null`:
  - Wrap each uncached task with its `OriginalIndex` and iterate `await foreach (var completed in Task.WhenEach(tasks))`.
  - As each segment resolves (before the last one), build a partial `PhraseAnalysisRun` containing all cached segments + completed segments so far, and invoke `onProgress(partialRun)` (unless cancelled or epoch-superseded).
  - After all tasks finish, proceed with `RememberCompletedBlocks` and return the final complete `PhraseAnalysisRun` (which `WordOverlayPublisher` publishes once as the final session).
- When `uncached.Count <= 1` or `onProgress is null`, no intermediate callback fires, preserving exact single-refresh semantics for 1-segment frames and existing tests.

### D4. In-Place Non-Flickering WPF Hover Refresh
- Add `OverlayHoverController.UpdateSession(WordOverlaySession session)`:
  - Replaces `_session = session` without stopping `_hoverTimer` or calling `DismissPopup()`.
  - If `_phrasePopup.IsVisible`:
    - If `_hoveredGroup >= 0 && _hoveredGroup < session.PhraseGroups.Count`, rebuild `PhrasePopupViewModel.ForPhrase(...)` via a new `PhrasePopup.RefreshGroupContent(...)` (updates `DataContext` in-place while preserving open state, scroll offset, and hover tracking if content changed, or skipping if unchanged).
    - Else if `_hoverIndex >= 0 && _hoverIndex < session.Words.Count`, refresh the word popup via `PhrasePopup.RefreshWordContent(...)` using `session.TryGetMeaning(word)` or `GetMeaningOrDefault(word)`.
- In `OverlayWindow.RenderCurrent`, compare the incoming `session.Words` against the previously rendered `_session?.Words` using `HasIdenticalWordLayout(previous, current)` (same count, same `Surface`, same `Bounds` / `Rects`). When true, call `_hover.UpdateSession(session)` instead of `StopHover()` + `_hover.Start(session)`.
- **Alternative Considered**: Always calling `StopHover()`. Rejected because progressive per-segment completion would abruptly close a popup the user is already reading on an earlier sentence.

### D5. Pooled Compressed HTTP Transport (`LlmHttpClient`)
- Replace `new HttpClientHandler { AllowAutoRedirect = false }` with `SocketsHttpHandler`:
  - `AllowAutoRedirect = false` (preserves security requirement rejecting redirects)
  - `AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Brotli | DecompressionMethods.Deflate`
  - `PooledConnectionLifetime = TimeSpan.FromMinutes(10)`
  - `PooledConnectionIdleTimeout = TimeSpan.FromMinutes(5)`
  - `EnableMultipleHttp2Connections = true`
  - `ConnectTimeout = TimeSpan.FromSeconds(8)`
  - `KeepAlivePingDelay = TimeSpan.FromSeconds(30)`
  - `KeepAlivePingTimeout = TimeSpan.FromSeconds(5)`
  - `KeepAlivePingPolicy = HttpKeepAlivePingPolicy.WithActiveRequests`
- Keep `Timeout = TimeSpan.FromSeconds(30)`.

### D6. Bit-Exact OCR Frame Deduplication (`MeikiOcrWordRecognizer`)
- Store a single latest snapshot in `MeikiOcrWordRecognizer` (`CachedFrameOcr(nint Handle, ScreenRect? Crop, int Width, int Height, byte[] Bgra32, IReadOnlyList<MeikiLine> Lines, long TimestampTicks)`) guarded by a lightweight lock.
- After `CaptureAsync` returns a frame, if `Stopwatch.GetElapsedTime(cached.TimestampTicks) <= TimeSpan.FromSeconds(2)` and `(target.Handle, crop, frame.Width, frame.Height)` match and `frame.Bgra32.Span.SequenceEqual(cached.Bgra32)`, bypass `_engine.RunOcr(...)` and reuse `cached.Lines`.
- **Alternative Considered**: Using `FrameDifference` with a loose pixel threshold. Rejected because `StableWindowWordRecognizer` relies on bit-exact or character-exact typewriter progression; `SequenceEqual` is ~0.2 ms via SIMD and guarantees zero missed character changes.

## Risks / Trade-offs

- **[Risk: Custom/obscure static glossary wording differs slightly from LLM style]** → Mitigation: Keep `BasicParticleGlossary` entries concise, accurate, and aligned with standard Japanese pedagogy for Simplified Chinese and English; restrict skipping strictly to unambiguous single-token basic particles/auxiliaries so any nuanced particle or compound still goes to the LLM.
- **[Risk: Third-party OpenAI/Anthropic relays reject `reasoning_effort: "none"`, `enable_thinking`, or `cache_control`]** → Mitigation: Adaptive same-endpoint HTTP 400 fallback automatically steps down unsupported flags and caches the working `LlmProtocolTuning` per route.
- **[Risk: Progressive per-segment updates refresh the overlay multiple times on multi-sentence screens]** → Mitigation: `OverlayAnnotationLayer` already reuses unchanged elements, and `OverlayHoverController.UpdateSession` preserves open popups without flicker when word layout is unchanged; single-segment frames still emit one refresh.
- **[Cleanup Note]** → Remove stray untracked `src/KotobaSenpai.Core/PhraseAnalysis/PhraseAnalysisStage.cs` created before proposal approval when applying this change.
