## 1. Core Contracts & UniDic Lattice Lookup

- [ ] 1.1 Add `WordPitchCandidate` record and default `FindWordPitchCandidates(Token source, string reading)` method to `src/KotobaSenpai.Core/Tokenization/IWordPitchLookup.cs` (default wrapper leaves `AConType` and `AModType` empty to remain fail-closed for legacy stubs).
- [ ] 1.2 Implement two-pass `FindWordPitchCandidates` in `src/KotobaSenpai.Platform.Windows/Japanese/UniDicTokenizer.cs` (Pass 1 strict `Surface` + `Kana` + `Pos1` + `CType` + `CForm`; Pass 2 relaxing `CType` only for inflecting `動詞`/`形容詞`/`助動詞` with valid `CForm` when Pass 1 returns empty; deduplicating in lattice order) and delegate `FindWordPitch` to it.

## 2. Morphological Recalculation in CorrectedWordPitch & GroupedWord

- [ ] 2.1 Update `CorrectedWordPitchResolution` and `CorrectedWordPitch.Resolve` in `src/KotobaSenpai.Core/WordGrouping/CorrectedWordPitch.cs` to attempt whole-span `MorphologicalPitchRules.ResolvePosition` using substituted candidate tokens (deriving and deduplicating all in-bounds positions in lattice order) and return `SpanPitch(..., SpanPitchSource.MorphologicalRule)` before falling back to `WordPitch` + `CorrectedPitchAccents`.
- [ ] 2.2 Update `CorrectedWordPitch.BuildSegments` in `src/KotobaSenpai.Core/WordGrouping/CorrectedWordPitch.cs` so a substituted inflecting token inside a multi-clause phrase also resolves its immediate inflection continuation run via `MorphologicalPitchRules.ResolvePosition` when possible, failing closed to an isolated changed-token segment otherwise.
- [ ] 2.3 Update `GroupedWord.WithDictionaryWordPitch` in `src/KotobaSenpai.Core/WordGrouping/GroupedWord.cs` to apply `WithSpanPitch(resolved.SpanPitch)` when whole-span morphological derivation succeeds.

## 3. Unit, Workflow & Real-Asset E2E Tests

- [ ] 3.1 Add unit tests in `tests/KotobaSenpai.Core.Tests/WordGrouping/CorrectedWordPitchTests.cs` covering whole-span inflected reading overrides (`SpanPitchSource.MorphologicalRule`, `WordPitch == null`, empty `CorrectedPitchAccents`), multi-position candidate derivation, single-token `AModType` override vs plain noun fallback, local verb inflection run inside a multi-clause phrase, unchanged multi-clause idiom preservation (`頭を垂れた`), and fail-closed behavior on default stub / missing rules / ambiguous alignment.
- [ ] 3.2 Add lattice lookup tests in `tests/KotobaSenpai.Platform.Windows.Tests/UniDicTokenizerTests.cs` verifying `FindWordPitchCandidates` exposes `AConType`/`AModType` and resolves cross-`CType` homograph verbs (`行った` → `おこなっ`, `通った` → `かよっ`) while rejecting wrong POS or wrong `CForm`.
- [ ] 3.3 Add real-asset E2E tests in `tests/KotobaSenpai.Platform.Windows.Tests/PitchAccentEndToEndIntegrationTests.cs` verifying end-to-end reading-override pitch recalculation on real UniDic 3.1.0 (`行った` → `おこなった`, `通った` → `かよった`, `空いた` → `すいた`, `開いた` → `あいた`, `避けて` → `よけて`, `辛かった` → `つらかった`/`からかった`) alongside preserved `頭を垂れた` and `踵を返して` assertions.
- [ ] 3.4 Add workflow regression test in `tests/KotobaSenpai.Core.Tests/Workflow/ContextualHomographReadingTests.cs` confirming `WordOverlayApplicationService` refreshes an overridden inflected homograph to whole-span `SpanPitchSource.MorphologicalRule` in `WordOverlaySession`.

## 4. Verification

- [ ] 4.1 Run `dotnet test` across Core, Architecture, Platform.Windows (including `UniDicTokenizerTests` and `PitchAccentEndToEndIntegrationTests`), and Presentation.Wpf test suites with zero failures.
