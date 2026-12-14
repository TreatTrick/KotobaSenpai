## Why

Diagnostic payloads from single-sentence LLM calls (`~1,135` input tokens, `~400–900` output tokens, `total_cached_tokens: 0`) show three sources of avoidable latency: pretty-printed multi-line JSON wastes ~10–15% of output tokens, repeating obvious UniDic `pos` values and empty `reading: ""` strings on non-kanji words adds 50–80 output tokens per sentence, and embedding ~200 tokens of static rules inside `userContent` plus punctuation (`補助記号`) rows in `token table` bloats dynamic input and harms provider-side prompt prefix caching.

## What Changes

- Require minified single-line JSON output (no extra whitespace, indentation, or line breaks) across JSON-text protocols.
- Make `words[].pos` and `words[].reading` optional in non-strict schemas (Anthropic Messages, OpenAI Chat Completions, Gemini GenerateContent, Gemini Interactions) while retaining all five properties in `required` for `OpenAiResponsesProtocol` (`strict: true`, accepting `""` for unchanged `pos` or non-kanji `reading`); fall back to local UniDic `pos1` (`LocalSpanSummary.LocalPos`) whenever `pos` is omitted or empty, while preserving contextual model `pos` refinements and full kanji `reading` overrides.
- Move all static protocol, word-entry, field, and formatting instructions out of `userContent` into `systemPrompt` (keeping `Target explanation language: "..."` as the final line of `systemPrompt`) so `userContent` contains only dynamic per-segment data, and omit unreferenced `補助記号` punctuation rows from `token table` while keeping all punctuation intact in `Segment text`.

## Capabilities

### New Capabilities

_(None)_

### Modified Capabilities

- `llm-word-meanings`: Support omitting/empty `pos` with local UniDic `pos1` fallback and omitting/empty `reading` on non-kanji chunks while keeping full `meaning`/`grammar` depth.
- `i18n-llm-prompts`: Consolidate static analysis rules into `systemPrompt` for prefix caching, omit unreferenced `補助記号` punctuation rows from `token table`, and request minified single-line JSON output.
- `llm-protocol-abstraction`: Make `words[].pos` and `words[].reading` optional in non-strict protocol schemas and parser, while preserving `strict: true` `required` compliance in `OpenAiResponsesProtocol`.

## Impact

- `src/KotobaSenpai.Core/PhraseAnalysis/LocalSpanSummary.cs`
- `src/KotobaSenpai.Core/PhraseAnalysis/SentenceTokenBuilder.cs`
- `src/KotobaSenpai.Core/PhraseAnalysis/PhraseRunAssembler.cs`
- `src/KotobaSenpai.Core/PhraseAnalysis/WordMeaningValidator.cs`
- `src/KotobaSenpai.Platform.Windows/Llm/PhraseGroupSchema.cs`
- `src/KotobaSenpai.Platform.Windows/Llm/OpenAiResponsesProtocol.cs`
- `src/KotobaSenpai.Platform.Windows/Llm/PhraseResponseParser.cs`
- `src/KotobaSenpai.Platform.Windows/Llm/PhrasePromptBuilder.cs`
- Unit tests in `tests/KotobaSenpai.Core.Tests/` and `tests/KotobaSenpai.Platform.Windows.Tests/`

## Non-Goals

- Do NOT shorten, truncate, or restrict the teaching depth of `meaning` or `grammar` for content words or nuance particles.
- Do NOT remove punctuation from `Segment text` or alter `groups[]` token IDs.
- Do NOT introduce SSE streaming, dual-track LLM splits, or changes to `LlmParticleGlossaryGenerator`'s 23-word validation contract.
