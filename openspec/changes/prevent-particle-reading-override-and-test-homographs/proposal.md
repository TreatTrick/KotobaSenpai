## Why

Investigating GitHub Issue #1 (`もうすぐ一時になる。`) and live Notepad experiments uncovered three related gaps:
1. Greedy longest-match in `TokenBoundarySpanResolver` merges a kanji stem with a trailing case/binding particle (`助詞-格助詞` / `助詞-係助詞`) even when single- or multi-reading JMdict entries hijack high-frequency stem readings (`一時 + に → 一時に [いちどきに]`, `今日 + は → 今日は [こんにちは]`, `誰 + が → 誰が [たが]`, `彼 + の → 彼の [あの/かの]`), while reading-consistent compounds (`為に`, `故に`, `未だに`, `無性に`, `あっという間に`) and longer particle-bridged idioms (`頭を垂れる`, `目の当たり`) must continue merging.
2. Pure-kana sequences starting with a case/binding particle (`は + いい → はいい`) can collide with the reading index of unrelated kanji compounds (`廃位`, `配意`).
3. In `PhrasePromptBuilder`, instructing the LLM to return `""` whenever a reading looks fine caused fast models to omit `reading` corrections even when their own `grammar` explanation identified a different reading (e.g. `表` `おもて`/`ひょう`), and multi-reading JMdict homographs were not surfaced as disambiguation hints.

## What Changes

- Generalize `ShouldRejectParticleClosingCompound` in `TokenBoundarySpanResolver` to reject non-inflected multi-token compounds ending on `助詞-格助詞` / `助詞-係助詞` when the concatenated token readings do not match any of the compound's dictionary readings (fixing both single-reading `一時+に` and multi-reading `彼+の`).
- Add `ShouldRejectParticleLeadingKanaCompound` in `TokenBoundarySpanResolver` so pure-kana multi-token sequences starting with `助詞-格助詞` / `助詞-係助詞` do not match entries whose headwords do not start with that particle (`は+いい` rejected; `でも` / `について` preserved).
- Expose multi-reading JMdict `CandidateReadings` on `LocalSpanSummary` (populated in `SentenceTokenBuilder` for exact kanji spans with ≥2 readings) and emit `|candidates:...` plus hiragana local readings in `PhrasePromptBuilder`, while requiring explicit hiragana `reading` output for all kanji chunks (`""` for pure-kana chunks).
- Add unit tests (`TokenSpanResolverTests`, `SentenceTokenBuilderTests`, `PhrasePromptBuilderTests`, `ContextualHomographReadingTests` for 14 homograph words / 28 contexts), `FuriganaSettingsTests`, and real-asset E2E tests (`PitchAccentEndToEndIntegrationTests`).

## Capabilities

### New Capabilities

### Modified Capabilities
- `word-grouping`: Extend token-boundary dictionary spans to reject conflicting single/multi-reading particle-closing compounds (`一時に`, `彼の`) and particle-leading pure-kana reading collisions (`はいい`) while preserving consistent compounds and particle-bridged idioms.
- `llm-word-meanings`: Require explicit contextual hiragana `reading` output for all kanji chunks (pure-kana chunks keep `""`) and surface multi-reading JMdict `candidates:` hints in the prompt table.

## Impact

- Affected code:
  - `src/KotobaSenpai.Core/Dictionary/TokenBoundarySpanResolver.cs`
  - `src/KotobaSenpai.Core/PhraseAnalysis/LocalSpanSummary.cs`
  - `src/KotobaSenpai.Core/PhraseAnalysis/SentenceTokenBuilder.cs`
  - `src/KotobaSenpai.Platform.Windows/Llm/PhrasePromptBuilder.cs`
- Affected tests:
  - `tests/KotobaSenpai.Core.Tests/Dictionary/TokenSpanResolverTests.cs`
  - `tests/KotobaSenpai.Core.Tests/PhraseAnalysis/SentenceTokenBuilderTests.cs` (new)
  - `tests/KotobaSenpai.Core.Tests/Workflow/ContextualHomographReadingTests.cs` (new)
  - `tests/KotobaSenpai.Platform.Windows.Tests/LlmPhraseAnalyzerTests.cs`
  - `tests/KotobaSenpai.Presentation.Wpf.Tests/FuriganaSettingsTests.cs`
  - `tests/KotobaSenpai.Platform.Windows.Tests/PitchAccentEndToEndIntegrationTests.cs`
- Note: Re-recording `website/static/media/hero-en.mp4` and `docs/assets/overlay-reading-demo.gif` for Issue #1 remains a manual post-fix step.
