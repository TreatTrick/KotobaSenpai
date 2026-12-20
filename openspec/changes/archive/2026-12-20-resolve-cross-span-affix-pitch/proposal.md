## Why

UniDic `P` (`P1`/`P2`/`P6`/`P13`/`P14`) and `C` (`C1`–`C5`) affix rules currently run only when JMdict merges a prefix/suffix with its host into a single `GroupedWord` span. In visual novels and everyday Japanese, many high-frequency combinations remain split across adjacent spans—such as `佐藤 + さん + は`, `田中 + さんが`, `美咲 + ちゃん + も`, `太郎 + 君 + だ`, `彼女 + 達 + は`, `先輩 + たち + は`, `映画 + 的 + に`, `猫 + 風 + だ`, `ご + 家族 + と`, and `お + 寿司 + を`. Worse, standalone `接頭辞`/`接尾辞` spans can accidentally match Kanjium dictionary entries (e.g., `お[1]`, `ちゃん[1]`, `君[0]`, `的[0]`, `風[1]`) and start bogus accentual phrases like `的 + に` or `君 + だ`.

## What Changes

- Exclude standalone pure `接頭辞` and `接尾辞` spans from Kanjium whole-span dictionary lookup in `SpanPitchResolver` (matching the existing skip for pure `助詞`/`助動詞`/punctuation spans), while continuing to look up multi-token spans containing a content stem + affix.
- Expose `MorphologicalPitchRules.ResolveAttachedPrefixPosition` and `MorphologicalPitchRules.ResolveAttachedAffixAndFunctionPosition` by reusing existing `P1`/`P2`/`P6`/`P13`/`P14`, `C1`–`C5`, `F1`–`F6`, and `M1`/`M2`/`M4` rule implementations.
- Extend `AccentualPhrasePitchResolver` so cross-span Accentual Phrases support `[optional single-token 接頭辞 span] + host content word + [0..N 接尾辞] + [0..M 助詞/助動詞]`, including unoverridden merged `[接尾辞, 助詞]` spans (like `さんが` after `田中`), rejecting pure `接頭辞`/`接尾辞` as standalone hosts, enforcing monotonic `接尾辞*` before `(助詞|助動詞)*`, and failing closed on unsupported rules, missing metadata, offset gaps, segment boundaries, or reading-overridden affix spans (like `様だ(ようだ)`).

## Capabilities

### New Capabilities

None.

### Modified Capabilities

- `pitch-accent-display`: Extend `SpanPitchResolver` bound-word dictionary skip to standalone pure `接頭辞`/`接尾辞` spans, and extend cross-span Accentual Phrase resolution to attach UniDic `P`-rule prefixes and `C`-rule suffixes (including merged unoverridden `[接尾辞, 助詞]` spans) while keeping fail-closed boundaries and lexical hover popups intact.

## Impact

- `src/KotobaSenpai.Core/WordGrouping/SpanPitchResolver.cs`
- `src/KotobaSenpai.Core/WordGrouping/MorphologicalPitchRules.cs`
- `src/KotobaSenpai.Core/WordGrouping/AccentualPhrasePitchResolver.cs`
- Tests in `KotobaSenpai.Core.Tests`, `KotobaSenpai.Presentation.Wpf.Tests`, and `KotobaSenpai.Platform.Windows.Tests`
- No new dictionary assets, no span-grouping boundary changes, no hover popup changes, and no LLM payload changes.
