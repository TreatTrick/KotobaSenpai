## 1. Morphological Continuation & Flattening Rules

- [x] 1.1 Extend `MorphologicalPitchRules.MapHostCategory` to resolve `て`/`で`-ending verb/adjective spans and `助動詞-デス`, `助動詞-ダ`, and `助動詞-ヌ`-ending spans via a shared backward lookup helper.
- [x] 1.2 Transition `category = "動詞"` after `助動詞-ダ 連用形-促音便` (`だっ`) in `ResolvePosition`, `ResolveAttachedFunctionPosition`, and `ResolveAttachedAffixAndFunctionPosition`.
- [x] 1.3 Apply Tokyo Japanese `尾高型 + 格助詞 の` flattening (direct noun attachment, `n1 >= 2`, `m1 == n1`, non-special final mora) in `ApplyFunctionRule` while preserving 1-mora nouns, atamadaka/nakadaka nouns, and non-`の` particles.

## 2. Trailing-Clause Cross-Span Attachment

- [x] 2.1 Add a trailing-clause cross-span pass in `AccentualPhrasePitchResolver.ApplyTo` to attach contiguous external unoverridden function spans onto the final standalone clause of unoverridden multi-token spans without `SpanPitch` (e.g., `あの頃 + の`, `目の当たりにする + と`).

## 3. Verification

- [x] 3.1 Add unit tests for `MapHostCategory`, `だっ + た`, and odaka `の` flattening/non-flattening in `MorphologicalPitchRulesTests.cs`.
- [x] 3.2 Add unit tests for `食べて + から`, `見て + も`, `飲んで + は`, `高くて + も`, `高いです + よ`, `学生 + だった + よ`, `花 + の`, `あの頃 + の`, and `目の当たりにする + と` in `AccentualPhrasePitchResolverTests.cs`.
- [x] 3.3 Add WPF overlay tests for `あの頃 + の` and `花 + の` (preserving lexical `花②` popup) in `OverlayAnnotationLayerTests.cs`.
- [x] 3.4 Add real UniDic 3.1.0 E2E tests covering all four continuation patterns in `PitchAccentEndToEndIntegrationTests.cs`.
