## Why

When an LLM or JMdict overrides a span's reading (`HasOverriddenReading == true`) and Tiers 1–3 (`ManualPitchOverrides`, Kanjium `pitch-accent.db`, `WhitelistedCounterPitchRules`) miss, `SpanPitchResolver` unconditionally skips Tier 4 (`MorphologicalPitchRules`) because `!words[index].HasOverriddenReading` guards it (`src/KotobaSenpai.Core/WordGrouping/SpanPitchResolver.cs`). Execution then falls back to `CorrectedWordPitch`, which calls `UniDicTokenizer.FindWordPitch`: even though `UniDicTokenizer` already locates the matching `MeCabNode` in the MeCab lattice for the corrected reading, it discards `AConType`, `AModType`, `CType`, and `CForm` and rejects cross-conjugation-type verb homographs (`node.CType == source.ConjugationType`), leaving inflected homographs such as `行った` (`いった` → `おこなった`), `通った` (`とおった` → `かよった`), `空いた` (`あいた` → `すいた`), `開いた` (`ひらいた` → `あいた`), `避けて` (`さけて` → `よけて`), and `辛かった` (`からかった` → `つらかった`) unable to derive a unified morphological `SpanPitch` and splitting them into disjoint stem + auxiliary segments without accent sandhi.

## What Changes

- Extend `IWordPitchLookup` (`src/KotobaSenpai.Core/Tokenization/IWordPitchLookup.cs`) with a `WordPitchCandidate` record (`Positions`, `AType`, `AConType`, `AModType`, `ConjugationType`, `ConjugationForm`) and a default interface method `FindWordPitchCandidates(Token source, string reading)` whose default implementation wraps `FindWordPitch` with empty `AConType` and `AModType` so lightweight test doubles stay fail-closed and source-compatible.
- Implement `FindWordPitchCandidates` in `UniDicTokenizer` (`src/KotobaSenpai.Platform.Windows/Japanese/UniDicTokenizer.cs`) using a two-pass MeCab lattice scan: Pass 1 performs strict matching (`Surface`, `Kana`, `Pos1`, `CType`, `CForm`), and Pass 2 (only when Pass 1 yields zero matches and `Pos1` is an inflecting class `動詞`/`形容詞`/`助動詞` with a non-empty, non-`*` `CForm`) relaxes `CType` while preserving exact `Surface`, `Kana`, `Pos1`, and `CForm`. Delegate `FindWordPitch` to `FindWordPitchCandidates`.
- Update `CorrectedWordPitch` (`src/KotobaSenpai.Core/WordGrouping/CorrectedWordPitch.cs`) and `GroupedWord.WithDictionaryWordPitch` (`src/KotobaSenpai.Core/WordGrouping/GroupedWord.cs`) so that, after uniquely aligning the override to one kanji source token and querying `FindWordPitchCandidates` once:
  1. First attempt whole-span `MorphologicalPitchRules.ResolvePosition` by substituting `SourceTokens[changedTokenIndex]` with a corrected `Token` built from each candidate (iterating each valid base position in `candidate.Positions`, or `AType = "*"` when a candidate carries morphological rules without a base accent), collecting deduplicated in-bounds (`0 <= pos <= spanMoraCount`) positions in lattice order. When non-empty, return a whole-span `SpanPitch(effectiveReading, derivedPositions, SpanPitchSource.MorphologicalRule)` (clearing `WordPitch` and `CorrectedPitchAccents`).
  2. Otherwise (fail-closed for particle-bridged multi-clause idioms such as `頭を垂れた`, `踵を返して`, `頭を振った`, or plain single-token nouns without `AModType` such as `頭` → `こうべ`), fall back to the existing `WordPitch` + per-clause `CorrectedPitchAccents` behavior; inside `BuildSegments`, if the substituted token starts an inflecting continuation run (e.g., `[changed verb stem] + た/て` inside a longer phrase), try `MorphologicalPitchRules.ResolvePosition` on that local run before falling back to an isolated changed-token segment.
- Add unit tests, workflow tests, and real-asset UniDic 3.1.0 E2E tests covering overridden inflected/compound homographs, cross-`CType` verb pairs (`行った`, `通った`), single-token `AModType` overrides, preserved multi-clause idioms (`頭を垂れた`, `踵を返して`), and fail-closed ambiguous-alignment/missing-rule cases.

## Capabilities

### New Capabilities

### Modified Capabilities
- `pitch-accent-display`: Allow Tier 4 morphological pitch derivation for uniquely aligned kanji reading overrides using verified UniDic lattice metadata (`AType`/`AModType`/`AConType`) with `CType`-relaxed inflecting-POS lattice fallback, while preserving fail-closed fallback to `WordPitch` + per-clause `CorrectedPitchAccents` for multi-clause idioms and plain single-token lookups.

## Impact

- Affected code:
  - `src/KotobaSenpai.Core/Tokenization/IWordPitchLookup.cs`
  - `src/KotobaSenpai.Platform.Windows/Japanese/UniDicTokenizer.cs`
  - `src/KotobaSenpai.Core/WordGrouping/CorrectedWordPitch.cs`
  - `src/KotobaSenpai.Core/WordGrouping/GroupedWord.cs`
- Affected tests:
  - `tests/KotobaSenpai.Core.Tests/WordGrouping/CorrectedWordPitchTests.cs`
  - `tests/KotobaSenpai.Platform.Windows.Tests/UniDicTokenizerTests.cs`
  - `tests/KotobaSenpai.Platform.Windows.Tests/PitchAccentEndToEndIntegrationTests.cs`
  - `tests/KotobaSenpai.Core.Tests/Workflow/ContextualHomographReadingTests.cs`
