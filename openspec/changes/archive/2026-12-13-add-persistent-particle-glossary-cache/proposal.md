## Why

A hardcoded static particle glossary only supports built-in languages (Simplified Chinese and English), forcing users who configure custom explanation languages (such as French, Korean, Thai, or Cantonese) to keep sending all high-frequency basic particles and auxiliaries to the LLM on every sentence. Generating and locally persisting the fixed 23-entry basic particle/auxiliary glossary once per custom language unlocks the same 35–45% output-token speedup and 0 ms hover fallback for **any** explanation language without manual translation maintenance.

## What Changes

- **Canonical 23-entry basic particle & auxiliary catalog (`BasicParticleCatalog`)**:
  - Define the fixed catalog of 19 unmerged single-token basic particles (`は`, `が`, `を`, `の`, `に`, `で`, `へ`, `と`, `も`, `や`, `か`, `ね`, `よ`, `な`, `わ`, `さ`, `ぞ`, `ぜ`, `て` when `Pos1 == "助詞"`) and 4 isolated single-token basic auxiliaries (`だ`, `です`, `た`, `ます` when `Pos1 == "助動詞"`), leaving nuance/compound particles and multi-token merged spans untouched for full contextual LLM explanation.
  - Ship built-in 0 ms static glossaries for Simplified Chinese and English requiring zero disk or network I/O.
- **Lazy first-recognition LLM warmup & persistent disk cache for arbitrary custom languages**:
  - On the first real recognition/analysis in an uncached custom explanation language, keep basic particles/auxiliaries in the LLM `words[]` prompt for that initial request (zero blocking, zero silent fallback to English/Chinese) and asynchronously trigger one small structured LLM warmup request generating all 23 entries in the target language.
  - Validate completeness and field bounds, then atomically persist the glossary to `%LOCALAPPDATA%\KotobaSenpai\particle-glossary\<sha256>.json` with `schemaVersion` and `catalogVersion`.
  - From the second sentence onward—and across application restarts—serve the 23 entries locally at 0 ms from memory/disk while omitting them from LLM `words[]` output (keeping full `Segment text` and `token table` context).
- **Single-flight deduplication & silent failure backoff**:
  - Deduplicate concurrent warmup requests per trimmed language name, never persist partial/invalid responses, never display blocking error warnings on warmup failure, and apply a configuration-aware cooldown before retrying on a later recognition.
- **Strict compliance with `custom-translation-language`**:
  - Saving a custom explanation language in Settings performs zero network/LLM calls; warmup runs lazily only when actual recognition/analysis starts.

## Capabilities

### New Capabilities
- `persistent-particle-glossary`: Canonical 23-entry basic particle/auxiliary catalog, built-in Simplified Chinese & English glossaries, lazy first-recognition LLM generation for arbitrary custom languages across all 5 protocols, validation, atomic versioned LocalAppData persistence, and failure backoff.

### Modified Capabilities
- `llm-word-meanings`: Extend basic particle/auxiliary `words[]` omission and 0 ms local glossary hover lookup to any explanation language backed by either a built-in glossary or a persisted/cached local glossary, while safely including them in LLM `words[]` during first-sentence warmup of an uncached custom language.
- `custom-translation-language`: Clarify that saving a custom language in Settings never triggers glossary warmup; persistent per-language glossaries warm lazily on the first actual recognition using the trimmed `EffectiveLanguage` string.

## Impact

- **Core (`KotobaSenpai.Core`)**: `BasicParticleCatalog`, `IParticleGlossaryStore`, `IParticleGlossaryGenerator`, `ParticleGlossaryService` (lookup, single-flight warmup, validation, cooldown), and integration hooks with `PhrasePromptBuilder` / `PhraseRunAssembler`.
- **Platform (`KotobaSenpai.Platform.Windows`)**: `JsonFileParticleGlossaryStore` (`%LOCALAPPDATA%\KotobaSenpai\particle-glossary\`), `LlmParticleGlossaryGenerator` reusing `LlmProtocolRegistry`, `ILlmProtocol` (all 5 protocols), `LlmHttpClient`, and `LlmConfiguration`.
- **App Composition (`KotobaSenpai.App`)**: Register `IParticleGlossaryStore`, `IParticleGlossaryGenerator`, and `ParticleGlossaryService` in `PlatformAdapterRegistration` / `CoreDomainRegistration`.
- **Tests**: Unit and integration tests in `KotobaSenpai.Core.Tests`, `KotobaSenpai.Platform.Windows.Tests`, and `KotobaSenpai.App.Tests`.
