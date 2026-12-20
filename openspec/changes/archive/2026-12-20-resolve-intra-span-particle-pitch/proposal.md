## Why

`AccentualPhrasePitchResolver` currently connects function words only *across* adjacent `GroupedWord` spans, leaving particles and auxiliaries inside merged multi-token spans unannotated (such as `を` in `頭を垂れた`, `踵を返して`, and `頭を振った`, both when reading-overridden and when unoverridden). In addition, UniDic 3.1.0 marks copula/adverbial attachments after na-adjectives (`形状詞`, such as `に` in `静かに` / `綺麗に`, `だ` in `静かだ`, and `です` in `静かです`) with `名詞%F*` rather than `形状詞%F*`, causing `MorphologicalPitchRules` to fail closed on `静かに` and preventing cross-span attachment for `綺麗+に` and `静か+だ`/`静か+です`.

## What Changes

- Add `形状詞` → `名詞%` fallback in `MorphologicalPitchRules` function-rule lookup (exact `形状詞%` match still takes precedence) and map `助動詞-ダ` `連用形-ニ` as a `名詞` host category so merged `静かに` spans can resolve whole-span pitch and continue attaching to following particles.
- Introduce `AccentualPhraseSegment` and `GroupedWord.PhraseSegments` to store per-slice intra-span Accentual Phrase pitch contours for multi-token spans that lack a whole-span `SpanPitch` (covering both overridden idioms with `CorrectedPitchAccents` and unoverridden multi-token spans such as `頭を振った` or `目の当たりにする`).
- Extend `AccentualPhrasePitchResolver` to compute intra-span `PhraseSegments` after cross-span resolution while failing closed on unverified overrides, offset gaps, and unsupported particles, and clearing stale `PhraseSegments` on re-resolution or reading overrides.
- Render `GroupedWord.PhraseSegments` in `OverlayAnnotationLayer` with priority between `SpanPitch` and `CorrectedPitchAccents`/`PitchAccents`, compare `PhraseSegments` by value/sequence in `OverlayAnnotationLayer.Matches`, and keep hover popups (`WordMeaningView` / `PhrasePopupViewModel`) strictly lexical without merging particles into member cards.

## Capabilities

### New Capabilities

None.

### Modified Capabilities

- `pitch-accent-display`: Extend morphological pitch rules with `形状詞` → `名詞%` fallback and `連用形-ニ` host category mapping; add intra-span Accentual Phrase slicing (`PhraseSegments`) for multi-token spans without `SpanPitch`; extend overlay rendering priority and incremental equality checks while preserving lexical hover popup display.

## Impact

- `src/KotobaSenpai.Core/Japanese/AccentualPhraseSegment.cs` (new public record)
- `src/KotobaSenpai.Core/WordGrouping/MorphologicalPitchRules.cs`
- `src/KotobaSenpai.Core/WordGrouping/GroupedWord.cs`
- `src/KotobaSenpai.Core/WordGrouping/AccentualPhrasePitchResolver.cs`
- `src/KotobaSenpai.Presentation.Wpf/Overlay/OverlayAnnotationLayer.cs`
- Tests in `KotobaSenpai.Core.Tests`, `KotobaSenpai.Presentation.Wpf.Tests`, and `KotobaSenpai.Platform.Windows.Tests`
- No changes to `WordMeaningView`, `PhrasePopupViewModel`, `CorrectedPitchAccents` lexical segmentation, span grouping boundaries, or LLM provider payloads.
