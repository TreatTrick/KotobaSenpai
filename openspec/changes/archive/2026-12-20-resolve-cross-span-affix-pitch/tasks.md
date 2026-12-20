## 1. Bound-Word Dictionary Filtering

- [x] 1.1 Update `SpanPitchResolver` (`IsPureBoundWord`) to skip standalone pure `接頭辞` and `接尾辞` spans alongside `助詞`/`助動詞`/`補助記号`/`記号` while preserving lookup for multi-token spans containing a content stem.

## 2. Morphological Affix Helpers

- [x] 2.1 Extract `ApplyPrefixRule` in `MorphologicalPitchRules`, reuse it from `TryInitializePrefix`, and expose `ResolveAttachedPrefixPosition`.
- [x] 2.2 Add `MorphologicalPitchRules.ResolveAttachedAffixAndFunctionPosition` supporting `C1`–`C5` suffixes (with host category updates) monotonically followed by `F1`–`F6` function words and optional `M1`/`M2`/`M4` modifications.

## 3. Cross-Span Accentual Phrase Affix Linking

- [x] 3.1 Reject pure `接頭辞` and `接尾辞` spans as standalone hosts in `AccentualPhrasePitchResolver.TryResolveHost`.
- [x] 3.2 Add `TryResolvePrefixedHost` and `CanAttachSuffixOrFunction` in `AccentualPhrasePitchResolver.ApplyTo` to link `[optional single-token 接頭辞] + host + [0..N 接尾辞] + [0..M 助詞/助動詞]` (including unoverridden merged `[接尾辞, 助詞]` spans like `さんが`), failing closed on unsupported rules, overrides, gaps, and segment boundaries.

## 4. Verification

- [x] 4.1 Add unit tests for standalone `接頭辞`/`接尾辞` lookup skipping in `SpanPitchResolverTests.cs`.
- [x] 4.2 Add unit tests for `ResolveAttachedPrefixPosition` and `ResolveAttachedAffixAndFunctionPosition` in `MorphologicalPitchRulesTests.cs`.
- [x] 4.3 Add cross-span prefix/suffix/merged-suffix-particle tests and fail-closed boundary tests in `AccentualPhrasePitchResolverTests.cs`.
- [x] 4.4 Add WPF overlay and popup lexical-preservation tests for `ご + 家族 + と` and `映画 + 的 + に` in `OverlayAnnotationLayerTests.cs`.
- [x] 4.5 Add real UniDic 3.1.0 E2E tests covering `佐藤さんは優しい。`, `田中さんが来た。`, `美咲ちゃんも来た。`, `太郎君だ。`, `彼女達は笑った。`, `先輩たちは強い。`, `映画的に現代化した。`, `猫風だ。`, `ご家族とご一緒だ。`, `お寿司を食べる。`, and `お姉様だ。` in `PitchAccentEndToEndIntegrationTests.cs`.
- [x] 4.6 Run `dotnet test` across `Core.Tests`, `Platform.Windows.Tests`, `Presentation.Wpf.Tests`, and `Architecture.Tests` (if unlocked), plus `openspec status` and `openspec validate`.
