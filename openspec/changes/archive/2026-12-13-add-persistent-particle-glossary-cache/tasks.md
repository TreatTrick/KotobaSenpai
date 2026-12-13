## 1. Core Catalog, Ports & Glossary Coordinator

- [x] 1.1 Create `BasicParticleCatalog` in `KotobaSenpai.Core/PhraseAnalysis/` defining the 23 canonical `(Surface, Pos1)` entries (19 single-token particles with `Pos1 == "助詞"` and 4 isolated auxiliaries with `Pos1 == "助動詞"`), `CatalogVersion`, span classification helpers (excluding multi-token spans and kanji spans), and built-in Simplified Chinese and English glossaries.
- [x] 1.2 Define `BasicParticleEntry`, `IParticleGlossaryStore`, and `IParticleGlossaryGenerator` ports in `KotobaSenpai.Core/PhraseAnalysis/`.
- [x] 1.3 Implement `ParticleGlossaryService` (`IDisposable`) in `KotobaSenpai.Core/PhraseAnalysis/` with lookup order (`BuiltIn -> Memory -> IParticleGlossaryStore`), 23-entry completeness and length validation, single-flight per-language background warmup, config-fingerprint-aware failure cooldown, and clean disposal cancellation.

## 2. Platform Disk Store & Cross-Protocol LLM Generator

- [x] 2.1 Implement `JsonFileParticleGlossaryStore` in `KotobaSenpai.Platform.Windows/Llm/` storing versioned glossary JSON files under `%LOCALAPPDATA%\KotobaSenpai\particle-glossary\<sha256-of-trimmed-language>.json` with atomic temp-file writes and resilient miss handling on corrupt/incomplete/version-mismatched files.
- [x] 2.2 Implement `LlmParticleGlossaryGenerator` in `KotobaSenpai.Platform.Windows/Llm/` reusing `ISettingsService`, `HttpClient`, `LlmProtocolRegistry`, and `ILlmProtocol` (supporting OpenAI Chat Completions, OpenAI Responses, Anthropic Messages, Gemini GenerateContent, and Gemini Interactions) with a strict 23-entry schema/prompt and safe non-throwing failure handling.

## 3. Workflow, Prompt & Composition Integration

- [x] 3.1 Wire `IParticleGlossaryStore`, `IParticleGlossaryGenerator`, and `ParticleGlossaryService` into `PlatformAdapterRegistration` / `CoreDomainRegistration` while keeping `ViewModel` constructors explicit (`CompositionBoundaryTests` compliant).
- [x] 3.2 Integrate `ParticleGlossaryService` with `SentenceBlockLayout` / `PhraseAnalysisRequest` / `PhrasePromptBuilder` / `PhraseRunAssembler`: snapshot glossary availability per request so cached/built-in languages skip the 23 basic items in `words[]` (while keeping `Segment text` and `token table` intact) and synthesize their `WordMeaningView` locally on successful segments, whereas uncached custom languages keep them in `words[]` while background warmup runs lazily.
- [x] 3.3 Verify saving a custom explanation language in Settings performs zero LLM/warmup calls (`custom-translation-language` invariant) and that warmup runs only during actual recognition.

## 4. Tests & Verification

- [x] 4.1 Add Core unit tests covering `BasicParticleCatalog` classification, built-in Chinese/English resolution, `ParticleGlossaryService` single-flight warmup deduplication, incomplete/invalid entry rejection, failure cooldown + config-change reset, and lazy warmup only on recognition (not settings save).
- [x] 4.2 Add Platform tests covering `JsonFileParticleGlossaryStore` atomic persistence, cross-restart reload, corrupt/version-mismatched fallback, and `LlmParticleGlossaryGenerator` across all 5 wire protocols.
- [x] 4.3 Add workflow tests verifying first-sentence LLM fallback during uncached custom-language warmup followed by 0 ms local glossary lookup + `words[]` omission on sentence 2+, and run `dotnet build KotobaSenpai.slnx` plus all 5 test suites (`Architecture`, `Core`, `Platform.Windows`, `Presentation.Wpf`, `App`).
