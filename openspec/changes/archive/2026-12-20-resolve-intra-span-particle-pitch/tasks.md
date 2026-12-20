## 1. Morphological Pitch Rules

- [x] 1.1 Refactor `MorphologicalPitchRules.TryFindFunctionRule` to check exact category match first and fall back from `形状詞` to `名詞%` rules, and map `助動詞-ダ` `連用形-ニ` to host category `名詞` in `MapHostCategory`.

## 2. Intra-Span Pitch Model

- [x] 2.1 Add public `AccentualPhraseSegment` record in `src/KotobaSenpai.Core/Japanese/AccentualPhraseSegment.cs`.
- [x] 2.2 Add `PhraseSegments` property and `WithPhraseSegments` helper to `GroupedWord`, and clear stale `PhraseSegments` in `WithDictionaryWordPitch`, `WithSpanPitch`, and `WithEffectiveReading`.

## 3. Intra-Span Accentual Phrase Resolution

- [x] 3.1 Extend `AccentualPhrasePitchResolver.ApplyTo` to clear stale `PhrasePitch`/`PhraseSegments` and resolve intra-span `PhraseSegments` for multi-token spans without `PhrasePitch` or `SpanPitch`.
- [x] 3.2 Implement `ResolveOverriddenIntraSpan` (strict `CorrectedPitchAccents` → `SourceTokens` alignment and `ResolveAttachedFunctionPosition` attachment) and `ResolveUnoverriddenIntraSpan` (`ResolvePosition` attachment preserving `AModType`), keeping `PhraseSegments` empty when no attachment occurs or on fail-closed conditions.

## 4. Overlay Rendering

- [x] 4.1 Update `OverlayAnnotationLayer.AddPitchAnnotations` to render `PhraseSegments` between `SpanPitch` and `HasOverriddenReading`/`PitchAccents` (falling back to monochrome furigana when `Pitch` is null) without changing `WordMeaningView` or `PhrasePopupViewModel`.
- [x] 4.2 Add `PhraseSegmentsEquals` value/sequence equality check to `OverlayAnnotationLayer.Matches`.

## 5. Verification

- [x] 5.1 Add unit tests for `形状詞` → `名詞%` fallback and `連用形-ニ` host category in `MorphologicalPitchRulesTests.cs`.
- [x] 5.2 Add unit tests for overridden/unoverridden intra-span `PhraseSegments`, `AModType` preservation, and fail-closed/clearing cases in `AccentualPhrasePitchResolverTests.cs`.
- [x] 5.3 Add WPF overlay tests for `頭を垂れた`, `頭を振った`, popup lexical preservation, and incremental repaint on `PhraseSegments` updates in `OverlayAnnotationLayerTests.cs`.
- [x] 5.4 Add real UniDic 3.1.0 E2E tests covering `静かに`, `頭を垂れた`, `踵を返して`, `頭を振った` (both overridden and reverted), `綺麗に咲いた。静かだ。静かです。`, `目の当たりにする。`, and `あっという間に終わった。` in `PitchAccentEndToEndIntegrationTests.cs`.
- [x] 5.5 Run `dotnet test` across `Core.Tests`, `Platform.Windows.Tests`, `Presentation.Wpf.Tests` (and `Architecture.Tests` if `KotobaSenpai.App` is not locking DLLs), plus `openspec status` and `openspec validate`.
