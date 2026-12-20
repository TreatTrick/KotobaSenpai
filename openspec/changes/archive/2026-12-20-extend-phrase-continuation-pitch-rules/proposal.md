## Why

Real UniDic 3.1.0 output revealed four common continuation gaps in cross-span Accentual Phrase pitch linking:
1. `て`/`で`-ending verb/adjective spans (`食べて`, `見て`, `飲んで`, `高くて`) return `null` from `MorphologicalPitchRules.MapHostCategory`, leaving following particles (`から`, `も`, `は`) unannotated.
2. Polite/plain endings (`高いです`, `食べません`) and past copula (`学生だったよ`, `静かだったよ`) fail to chain sentence-final particles (`よ`, `ね`, `か`) because `MapHostCategory` lacks `助動詞-デス`/`助動詞-ダ`/`助動詞-ヌ` handling and `助動詞-ダ 連用形-促音便` (`だっ`) does not transition its category to `動詞` before `た`.
3. Tokyo Japanese 2+ mora odaka nouns followed by the case particle `の` (e.g., `花[2] + の`, `山[2] + の`, `男[3] + の`, `妹[4] + の`) retain a spurious downstep instead of flattening to heiban `[0]`.
4. Unoverridden multi-token spans without `SpanPitch` (such as `あの頃` before `の`, or `目の当たりにする` before `と`) leave the trailing clause disconnected from the following external particle.

## What Changes

- Extend `MorphologicalPitchRules.MapHostCategory` to resolve `て`/`で`-ending verb/adjective spans and `助動詞-デス`, `助動詞-ダ`, and `助動詞-ヌ`-ending spans back to their underlying host category.
- Transition `category = "動詞"` after `助動詞-ダ 連用形-促音便` (`だっ`) inside `ResolvePosition`, `ResolveAttachedFunctionPosition`, and `ResolveAttachedAffixAndFunctionPosition` so `た` (`助動詞-タ`, `動詞%F2@1`) chains cleanly in `学生 + だった + よ` and `静か + だった + よ`.
- Apply Tokyo Japanese `尾高型 + の` flattening (direct noun attachment only, `n1 >= 2`, `m1 == n1`, non-special final mora, `助詞-格助詞` `の`) while preserving 1-mora nouns (`目`/`手`), atamadaka/nakadaka nouns (`雨`, `頃`, `日本(にっぽん)[3]`), and non-`の` particles (`花+が`).
- Add trailing-clause cross-span particle attachment in `AccentualPhrasePitchResolver` for unoverridden multi-token spans without `SpanPitch` (such as `あの頃 + の` and `目の当たりにする + と`), updating the span's `PhraseSegments` and assigning `PhrasePitch` to the attached external function spans.

## Capabilities

### New Capabilities

None.

### Modified Capabilities

- `pitch-accent-display`: Extend `音调短语（Accentual Phrase）跨词块连读变调计算` with `て`/`で` and `デス`/`ダ`/`ヌ` host categories, `だっ` → `動詞` category transition, Tokyo odaka `の` flattening, and trailing-clause cross-span attachment.

## Impact

- `src/KotobaSenpai.Core/WordGrouping/MorphologicalPitchRules.cs`
- `src/KotobaSenpai.Core/WordGrouping/AccentualPhrasePitchResolver.cs`
- Tests in `MorphologicalPitchRulesTests.cs`, `AccentualPhrasePitchResolverTests.cs`, `OverlayAnnotationLayerTests.cs`, and `PitchAccentEndToEndIntegrationTests.cs`
- No changes to span boundaries, hover popup layouts, or LLM payloads.
