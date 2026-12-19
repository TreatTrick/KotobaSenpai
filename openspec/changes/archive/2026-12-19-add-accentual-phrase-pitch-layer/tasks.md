## 1. Core Data Model & Shared Morphological Helper

- [x] 1.1 Create `AccentualPhrasePitch` record (with `EndsHeibanPhrase`) in `src/KotobaSenpai.Core/Japanese/AccentualPhrasePitch.cs` and add `PhrasePitch` + `WithPhrasePitch(...)` to `src/KotobaSenpai.Core/WordGrouping/GroupedWord.cs` (clearing `PhrasePitch` in `WithEffectiveReading` without propagating `PhrasePitch` to `WordMeaningView` or LLM payloads).
- [x] 1.2 Add `MorphologicalPitchRules.ResolveAttachedFunctionPosition(hostMorae, hostAccentPosition, hostCategory, functionTokens)` in `src/KotobaSenpai.Core/WordGrouping/MorphologicalPitchRules.cs` reusing the existing `F1–F6` and `M1/M2/M4` loop.

## 2. Accentual Phrase Resolver & Workflow Wiring

- [x] 2.1 Implement `AccentualPhrasePitchResolver` in `src/KotobaSenpai.Core/WordGrouping/AccentualPhrasePitchResolver.cs` with host resolution, strict `SegmentId` + UTF-16 `StartOffset` contiguity, sequential function-span attachment (`Pos1 is "助詞" or "助動詞"`), prefix fail-closed commit, and per-word mora slicing.
- [x] 2.2 Wire `AccentualPhrasePitchResolver.ApplyTo` into `WordPitchResolver.ApplyTo` and expose `WordPitchResolver.ApplyAccentualPhrases(GroupedWord[])` in `src/KotobaSenpai.Core/WordGrouping/WordPitchResolver.cs`.
- [x] 2.3 Call `pitchResolver?.ApplyAccentualPhrases(updatedWords)` at the end of `WordOverlayPublisher.ApplyReadingOverrides` in `src/KotobaSenpai.Core/Workflow/WordOverlayPublisher.cs` so adjacent function spans refresh or clear stale `PhrasePitch` when an LLM overrides a host reading.

## 3. WPF Overlay Rendering

- [x] 3.1 Update `OverlayAnnotationLayer.AddPitchAnnotations`, `AddPatternAnnotations`, `AddColoredFurigana`, and `AddPitchDots` in `src/KotobaSenpai.Presentation.Wpf/Overlay/OverlayAnnotationLayer.cs` to render `word.PhrasePitch` slices (including standalone function words) and gate `AddHeibanMarker` on `EndsHeibanPhrase`.
- [x] 3.2 Update `OverlayAnnotationLayer.Matches` in `src/KotobaSenpai.Presentation.Wpf/Overlay/OverlayAnnotationLayer.cs` to compare `PhrasePitch` by value including `HighMorae` sequence equality.

## 4. Unit, Overlay & Real-Asset E2E Tests

- [x] 4.1 Add unit tests in `tests/KotobaSenpai.Core.Tests/WordGrouping/AccentualPhrasePitchResolverTests.cs` and `tests/KotobaSenpai.Core.Tests/WordGrouping/MorphologicalPitchRulesTests.cs` covering `花[2]+が` vs `鼻[0]+が`, `東京[0]+まで` vs `京都[1]+まで`, `〜だけ`/`〜くらい`/`〜です`, chained multi-particle attachment (`東京+まで+に`), punctuation/whitespace gap breaking, prefix fail-closed, and unresolved-host skipping.
- [x] 4.2 Add workflow test in `tests/KotobaSenpai.Core.Tests/Workflow/ContextualHomographReadingTests.cs` verifying `ApplyReadingOverrides` refreshes `PhrasePitch` on both the overridden host word and its adjacent particle while keeping span boundaries and LLM payloads unchanged.
- [x] 4.3 Add overlay tests in `tests/KotobaSenpai.Presentation.Wpf.Tests/OverlayAnnotationLayerTests.cs` verifying low/high dots on attached particles, heiban marker moving to the end of `鼻+が`, `Matches` repainting when `PhrasePitch.HighMorae` changes, and hover popup lexical pitch remaining independent (`PhrasePopupViewModel`).
- [x] 4.4 Add real-asset UniDic 3.1.0 E2E tests in `tests/KotobaSenpai.Platform.Windows.Tests/PitchAccentEndToEndIntegrationTests.cs` verifying real `aConType`-driven phrases (`花が`, `鼻が`, `東京まで`, `京都まで`, `私だけ`, `これくらい`, `学生です`) after confirming exact UniDic 3.1.0 expectations.

## 5. Verification

- [x] 5.1 Run `dotnet test` across Core, Architecture, Platform.Windows, and Presentation.Wpf test suites with zero failures.
