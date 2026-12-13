# persistent-particle-glossary Specification

## Purpose
TBD - created by archiving change add-persistent-particle-glossary-cache. Update Purpose after archive.
## Requirements
### Requirement: Canonical 23-entry basic particle and auxiliary catalog
The system SHALL define a canonical catalog (`BasicParticleCatalog`) consisting exclusively of 19 unmerged single-token high-frequency basic particles (`Pos1 == "助詞"`): `は`, `が`, `を`, `の`, `に`, `で`, `へ`, `と`, `も`, `や`, `か`, `ね`, `よ`, `な`, `わ`, `さ`, `ぞ`, `ぜ`, `て`, and 4 isolated single-token basic auxiliaries (`Pos1 == "助動詞"`): `だ`, `です`, `た`, `ます`. Nuance or compound particles (such as `こそ`, `さえ`, `すら`, `ばかり`, `ほど`, `くらい`, `ぐらい`, `だけ`, `しか`, `のに`, `ものの`, `くせに`, `ながら`, `つつ`, `っけ`, `かしら`, `ってば`) and multi-token merged spans SHALL NOT belong to this catalog.

#### Scenario: Basic particle and auxiliary matching requires single-token surface and POS match
- **WHEN** the tokenizer produces a single-token span for `は` (`Pos1 == "助詞"`) or `です` (`Pos1 == "助動詞"`)
- **THEN** `BasicParticleCatalog` classifies it as a basic catalog entry

#### Scenario: Nuance particles and multi-token compounds are excluded from the catalog
- **WHEN** a span is `こそ`, `ばかり`, `のに` (`Pos1 == "助詞"`), or a multi-token merged span such as `でも` or `頭を垂れる`
- **THEN** `BasicParticleCatalog` returns false so the span continues to receive contextual LLM explanation

### Requirement: Built-in zero-latency glossaries for Simplified Chinese and English
`BasicParticleCatalog` SHALL provide built-in static `WordMeaningView` definitions (including `pos`, `meaning`, and `grammar`) for all 23 canonical entries in Simplified Chinese and English with zero disk or network I/O.

#### Scenario: Built-in language resolves all 23 entries immediately
- **WHEN** the effective explanation language resolves to Simplified Chinese or English
- **THEN** `ParticleGlossaryService` returns a complete 23-entry glossary immediately at startup without reading disk or calling an LLM

### Requirement: Lazy first-recognition LLM warmup for arbitrary custom explanation languages
When an actual phrase-analysis request runs for a trimmed `EffectiveLanguage` that is neither built-in nor already cached in memory or on disk, `ParticleGlossaryService` SHALL trigger at most one asynchronous background warmup request per language via `IParticleGlossaryGenerator` to generate all 23 canonical entries in that target explanation language. While warmup is in progress or not yet cached, the system SHALL NOT block the current phrase-analysis request and SHALL NOT fall back silently to English or Chinese; instead, the initial request keeps basic particles/auxiliaries in the LLM `words[]` table so the first sentence still receives native-language LLM explanations.

#### Scenario: First recognition in an uncached custom language triggers non-blocking warmup
- **WHEN** the user configures `French` (or `Cantonese`) and triggers the first recognition
- **THEN** the first sentence request keeps basic particles/auxiliaries in `words[]` for immediate French explanation, while one background warmup call generates the 23-entry French glossary

#### Scenario: Concurrent sentences share a single in-flight warmup request
- **WHEN** a screen contains three uncached sentences in `French` before the French glossary is cached
- **THEN** `ParticleGlossaryService` issues only one background warmup request for `French`

#### Scenario: Subsequent recognitions use the warmed glossary at zero cloud token cost
- **WHEN** the background warmup for `French` completes and persists, and the user advances to the next dialogue line
- **THEN** all 23 basic particles/auxiliaries are omitted from LLM `words[]` requests and resolved locally in French at 0 ms

### Requirement: Validate and atomically persist custom-language glossaries across restarts
`ParticleGlossaryService` SHALL accept a generated custom-language glossary only when every one of the 23 canonical `(surface, pos1)` keys is present with non-empty `pos`, `meaning`, and `grammar` strings within `ParsedWordMeaning` length limits (`MaxPosLength`, `MaxMeaningLength`, `MaxGrammarLength`). Validated glossaries SHALL be persisted atomically via `IParticleGlossaryStore` under `%LOCALAPPDATA%\KotobaSenpai\particle-glossary\<sha256-of-trimmed-language>.json` with `schemaVersion`, `catalogVersion`, `language`, and `entries`. Corrupt, incomplete, unreadable, or version-mismatched files SHALL be treated cleanly as cache misses without crashing startup or recognition.

#### Scenario: Persisted glossary survives application restart
- **WHEN** a validated 23-entry `Korean` glossary has been persisted to disk and the application restarts
- **THEN** the first recognition in `Korean` after restart loads the glossary from disk, skips the 23 entries in LLM `words[]`, and makes zero warmup LLM calls

#### Scenario: Corrupt or version-mismatched disk file falls back cleanly
- **WHEN** a glossary JSON file on disk is truncated, invalid JSON, missing any of the 23 keys, or carries an older `catalogVersion`
- **THEN** `IParticleGlossaryStore` treats it as a cache miss without throwing, allowing normal recognition and fresh warmup

### Requirement: Warmup failure backoff without user-facing errors
If background glossary warmup fails (missing API key, timeout, HTTP error, malformed JSON, or incomplete/invalid entries), `ParticleGlossaryService` SHALL NOT persist partial data, SHALL NOT surface an error banner or interrupt reading, and SHALL enforce a cooldown window (reset immediately if `LlmConfiguration` changes) before retrying warmup on a future recognition.

#### Scenario: Warmup failure leaves reading uninterrupted and backs off
- **WHEN** background warmup for `French` fails with HTTP 429 or malformed JSON
- **THEN** no partial file is written, no user-facing error warning is shown, subsequent recognitions continue sending basic particles to the LLM safely, and warmup is not retried until the cooldown expires or LLM configuration changes

### Requirement: Reuse shared LLM wire protocol and transport stack
`LlmParticleGlossaryGenerator` SHALL reuse the shared `LlmProtocolRegistry`, `ILlmProtocol` (supporting OpenAI Chat Completions, OpenAI Responses, Anthropic Messages, Gemini GenerateContent, and Gemini Interactions), `LlmHttpClient`, and `LlmConfiguration` snapshot without duplicating HTTP clients, authentication headers, or endpoint candidate resolution.

#### Scenario: Generator uses the configured protocol and endpoint rules
- **WHEN** the user selects any of the 5 supported protocols for phrase analysis
- **THEN** `LlmParticleGlossaryGenerator` executes its warmup request through the same protocol, authentication, endpoint candidate fallback, and non-thinking settings

