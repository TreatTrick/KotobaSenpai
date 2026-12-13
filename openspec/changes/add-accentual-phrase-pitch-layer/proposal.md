## Why

KotobaSenpai currently resolves pitch accents strictly inside each individual `GroupedWord` span (`SpanPitchResolver` + `MorphologicalPitchRules`). Because `TokenBoundarySpanResolver` deliberately keeps standalone particles (`助詞`, such as `が`, `は`, `を`, `に`, `で`, `まで`, `だけ`, `くらい`, `から`, `より`) and noun-attaching auxiliaries (`助動詞`, such as `です`, `だ`, `だった`) as separate clickable/hoverable spans, they never enter `MorphologicalPitchRules` together with their preceding content word. As a result, the overlay cannot render authentic connected Japanese Accentual Phrase (文节 / アクセント句) pitch contours across `content word + attached function word(s)`: odaka vs. heiban nouns before particles (`花[2] + が` `LH↓L` vs. `鼻[0] + が` `LHH`) leave `が` unannotated and draw a premature heiban bar on `鼻`, and accent-shifting particles/auxiliaries (`〜まで`, `〜だけ`, `〜くらい`, `〜から`, `〜です`) cannot display their real `F1–F6` accent sandhi contours (`東京[0] + まで` vs. `京都[1] + まで`) on screen.

## What Changes

- Add a lightweight `AccentualPhrasePitch` projection record (`src/KotobaSenpai.Core/Japanese/AccentualPhrasePitch.cs`) representing one word's mora slice of an enclosing Accentual Phrase's connected pitch contour (`Reading`, `HighMorae`, `PhraseAccentPosition`, `PhraseMoraOffset`, `PhraseMoraCount`, plus an `EndsHeibanPhrase` helper).
- Add an `AccentualPhrasePitch? PhrasePitch` property and `WithPhrasePitch(...)` helper on `GroupedWord` (`src/KotobaSenpai.Core/WordGrouping/GroupedWord.cs`), cleared on reading overrides, **without changing any `GroupedWord` span boundaries, `Rects`, hover hit-testing, dictionary lookup, `WordMeaningView`, or LLM request payloads**.
- Add a pure, fail-closed `MorphologicalPitchRules.ResolveAttachedFunctionPosition(hostMorae, hostAccentPosition, hostCategory, functionTokens)` overload (`src/KotobaSenpai.Core/WordGrouping/MorphologicalPitchRules.cs`) that reuses the existing `F1–F6` and `M1/M2/M4` rules without rule duplication.
- Add `AccentualPhrasePitchResolver` (`src/KotobaSenpai.Core/WordGrouping/AccentualPhrasePitchResolver.cs`) to scan contiguous `GroupedWord` spans within each `SegmentId` (requiring exact UTF-16 `StartOffset` contiguity so punctuation and whitespace always break phrases), pair a pitch-known host content word (`名詞`/`動詞`/`形容詞`/`形状詞`/`副詞`) with one or more immediately following function spans (`Pos1 is "助詞" or "助動詞"`), compute the connected phrase pitch via `MorphologicalPitchRules.ResolveAttachedFunctionPosition`, and slice `PitchAccent.BuildPattern` onto each member word's `PhrasePitch` (failing closed at the first unsupported function span while committing any already-valid multi-word prefix).
- Wire `AccentualPhrasePitchResolver` into `WordPitchResolver` (`src/KotobaSenpai.Core/WordGrouping/WordPitchResolver.cs`) and invoke `ApplyAccentualPhrases(updatedWords)` after patching overridden words in `WordOverlayPublisher.ApplyReadingOverrides` (`src/KotobaSenpai.Core/Workflow/WordOverlayPublisher.cs`) so adjacent particles immediately refresh when a host word's reading or pitch changes via LLM disambiguation.
- Update `OverlayAnnotationLayer` (`src/KotobaSenpai.Presentation.Wpf/Overlay/OverlayAnnotationLayer.cs`) to render `word.PhrasePitch` (colored furigana, kana pitch dots, and phrase-final heiban marker via `EndsHeibanPhrase`) when present on the overlay, while keeping hover popup lexical pitch (`PhrasePopupViewModel`) unchanged and comparing `PhrasePitch` (including `HighMorae` sequence equality) in `OverlayAnnotationLayer.Matches`.

## Capabilities

### New Capabilities

### Modified Capabilities
- `pitch-accent-display`: Add Accentual Phrase (文节) cross-span connected pitch calculation and overlay rendering for `content word + contiguous function word(s)` without altering span boundaries or hover popup lexical pitch.

## Impact

- Affected code:
  - `src/KotobaSenpai.Core/Japanese/AccentualPhrasePitch.cs` (new)
  - `src/KotobaSenpai.Core/WordGrouping/MorphologicalPitchRules.cs`
  - `src/KotobaSenpai.Core/WordGrouping/AccentualPhrasePitchResolver.cs` (new)
  - `src/KotobaSenpai.Core/WordGrouping/GroupedWord.cs`
  - `src/KotobaSenpai.Core/WordGrouping/WordPitchResolver.cs`
  - `src/KotobaSenpai.Core/Workflow/WordOverlayPublisher.cs`
  - `src/KotobaSenpai.Presentation.Wpf/Overlay/OverlayAnnotationLayer.cs`
- Affected tests:
  - `tests/KotobaSenpai.Core.Tests/WordGrouping/AccentualPhrasePitchResolverTests.cs` (new)
  - `tests/KotobaSenpai.Core.Tests/WordGrouping/MorphologicalPitchRulesTests.cs`
  - `tests/KotobaSenpai.Core.Tests/Workflow/ContextualHomographReadingTests.cs`
  - `tests/KotobaSenpai.Presentation.Wpf.Tests/OverlayAnnotationLayerTests.cs`
  - `tests/KotobaSenpai.Platform.Windows.Tests/PitchAccentEndToEndIntegrationTests.cs`
