## ADDED Requirements

### Requirement: Disable hidden thinking by default across all supported wire protocols
All supported LLM wire protocols SHALL configure the lowest-latency non-thinking or minimum-thinking parameters supported by their provider family by default so structured phrase analysis avoids deep-reasoning latency:
- `OpenAiChatCompletionsProtocol` SHALL default `reasoning_effort` to `"none"` (instead of `"low"`) and SHALL attach `"thinking": {"type": "disabled"}` for known thinking hosts (`deepseek.com`, `volces.com`, `bigmodel.cn` and subdomains) and `"enable_thinking": false` for DashScope hosts (`dashscope.aliyuncs.com`, `dashscope-intl.aliyuncs.com`);
- `OpenAiResponsesProtocol` SHALL set `reasoning.effort` to `"none"`;
- `AnthropicMessagesProtocol` SHALL keep `thinking: {"type": "disabled"}`;
- `GeminiGenerateContentProtocol` and `GeminiInteractionsProtocol` SHALL continue selecting the minimum supported thinking budget/level (`0` / `MINIMAL` / `minimal` / `low` per model family).

#### Scenario: OpenAI Chat Completions defaults reasoning_effort to none and disables compatible host thinking
- **WHEN** `OpenAiChatCompletionsProtocol` builds a request body for a standard OpenAI, DeepSeek, Volcengine (`volces.com`), Zhipu (`bigmodel.cn`), or DashScope (`dashscope.aliyuncs.com`) endpoint
- **THEN** the payload sets `reasoning_effort` to `"none"`, DeepSeek/Volcengine/Zhipu payloads include `thinking: {"type": "disabled"}`, and DashScope payloads include `enable_thinking: false`

### Requirement: Ephemeral prompt caching for Anthropic Messages
`AnthropicMessagesProtocol` SHALL mark its shared `system` prompt block and `return_groups` tool definition with `"cache_control": {"type": "ephemeral"}` by default so repeated requests reuse provider-side KV cache and lower time-to-first-token.

#### Scenario: Anthropic Messages attaches ephemeral cache_control by default
- **WHEN** `AnthropicMessagesProtocol` builds a request without cache-disable tuning
- **THEN** `system` is serialized as a text content block array with `cache_control: {"type": "ephemeral"}` and the `return_groups` tool carries `cache_control: {"type": "ephemeral"}`

### Requirement: Adaptive HTTP 400 compatibility fallback cached per route
When an analysis request receives HTTP 400 (`BadRequest`) on a candidate endpoint while using optional latency-tuning parameters (such as `reasoning_effort: "none"`, host-specific thinking fields, or Anthropic `cache_control`), `LlmPhraseAnalyzer` SHALL step through protocol-safe compatibility fallbacks (e.g., `reasoning_effort` `"none"` -> `"low"` -> omitted; omitting extra thinking fields; omitting `cache_control`) against the **same** endpoint without triggering HTTP 404/405 address switching. Once a fallback succeeds and parses cleanly, the analyzer SHALL cache the accepted tuning per `(protocolId, configuredEndpoint, model)` in memory so subsequent requests succeed in a single round trip. HTTP 400 responses with no remaining fallback step or from `singleEndpoint == true` probes SHALL return `Refused` as before.

#### Scenario: Proxy rejecting reasoning_effort none falls back and caches working tuning
- **WHEN** an OpenAI-compatible endpoint returns HTTP 400 on `reasoning_effort: "none"` and returns HTTP 200 on the retry with `"low"` (or omitted `reasoning_effort`)
- **THEN** the first analysis succeeds after the single retry, and the next sentence request for the same `(protocolId, configuredEndpoint, model)` sends the cached compatible payload directly in 1 HTTP call

#### Scenario: Anthropic proxy rejecting cache_control falls back without cache_control
- **WHEN** an Anthropic-compatible proxy returns HTTP 400 when `cache_control` is present and succeeds when `cache_control` is omitted
- **THEN** `LlmPhraseAnalyzer` retries on the same endpoint without `cache_control` and caches `DisablePromptCache = true` for that route
