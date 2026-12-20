## Context

Real UniDic 3.1.0 inspection against common visual novel phrases revealed that while JMdict merges some prefix/suffix compounds (e.g., `姫様`, `お兄ちゃん`, `アニメ化`, `ゲーム性`, `ご連絡`, `無計画`, `不採用`, `お名前`), many remain split across adjacent `GroupedWord` spans:

- `佐藤 + さん + は`, `田中 + さんが` (merged `[接尾辞, 助詞]`), `美咲 + ちゃん + も`, `太郎 + 君 + だ`, `彼女 + 達 + は`, `先輩 + たち + は`
- `映画 + 的 + に`, `猫 + 風 + だ`
- `ご + 家族 + と`, `お + 寿司 + を`

In addition, standalone `接頭辞` and `接尾辞` spans were not excluded by `SpanPitchResolver.IsPureFunctionWord`, so Kanjium matched isolated entries like `お[1]`, `ちゃん[1]`, `君[0]`, `的[0]`, and `風[1]`. Those spurious `SpanPitch` entries then started broken Accentual Phrases such as `的 + に`, `君 + だ`, and `ちゃん + も` instead of linking back to their preceding host noun.

## Goals / Non-Goals

**Goals:**
- Prevent standalone pure `接頭辞`/`接尾辞` spans from colliding with Kanjium entries in `SpanPitchResolver`.
- Reuse existing UniDic `P1`/`P2`/`P6`/`P13`/`P14`, `C1`–`C5`, `F1`–`F6`, and `M1`/`M2`/`M4` rule logic inside `MorphologicalPitchRules` via two clean helpers: `ResolveAttachedPrefixPosition` and `ResolveAttachedAffixAndFunctionPosition`.
- Extend cross-span `AccentualPhrasePitchResolver` to handle `[optional single-token 接頭辞] + host + [0..N 接尾辞] + [0..M 助詞/助動詞]`, including unoverridden merged `[接尾辞, 助詞]` spans (`さんが` after `田中`), with monotonic suffix-before-function ordering and strict fail-closed guards.

**Non-Goals:**
- Merging arbitrary noun + noun compounds across spans (e.g., `特別 + 感` where UniDic tags `感` as `名詞`).
- Merging reading-overridden suffix spans (e.g., `お姉 + 様だ(ようだ)` where JMdict overrode `様` to `よう`).
- Modifying span boundaries, hover popup `WordMeaningView`/`PhrasePopupViewModel`, or LLM provider payloads.
- Supporting unverified prefix rules outside the existing `P1`/`P2`/`P6`/`P13`/`P14` set (e.g., `P4`).

## Decisions

1. **Skip standalone pure `接頭辞` / `接尾辞` in `SpanPitchResolver.IsPureBoundWord`**
   - *Choice*: Extend the dictionary skip set from `{"助詞", "助動詞", "補助記号", "記号"}` to `{"助詞", "助動詞", "接頭辞", "接尾辞", "補助記号", "記号"}`.
   - *Rationale*: A standalone prefix or suffix has no independent lexical pitch outside its host compound. Multi-token spans that include a content stem alongside an affix (e.g., `論理的`, `お米`, `三週間`) still have a non-bound token, so their dictionary lookup is unaffected.

2. **Reject pure `接頭辞` / `接尾辞` as standalone phrase hosts**
   - *Choice*: Mirror the same pure bound-word set in `AccentualPhrasePitchResolver.TryResolveHost`.
   - *Rationale*: Guarantees that even if a prefix/suffix carries a raw token `aType` or fails to attach to its neighbor, it never starts a bogus phrase like `的 + に`.

3. **Reuse `MorphologicalPitchRules` via `ResolveAttachedPrefixPosition` and `ResolveAttachedAffixAndFunctionPosition`**
   - *Choice*: Extract `ApplyPrefixRule` for shared use by `TryInitializePrefix` and `ResolveAttachedPrefixPosition`. Add `ResolveAttachedAffixAndFunctionPosition` which applies `C1`–`C5` (updating `category = MapCategory(token) ?? category` so e.g. `映画(名詞) + 的(形状詞的)` transitions to `形状詞` before `に`) and then `F1`–`F6` with monotonic `previousWasFunctionWord` enforcement.
   - *Rationale*: Zero duplicated rule tables; preserves exact consistency with intra-span morphological pitch calculation.

4. **Strict monotonic cross-span attachment grammar**
   - *Choice*: At index `i`, optionally consume a single unoverridden single-token `接頭辞` span plus an immediately following non-prefixed valid host via `TryResolvePrefixedHost`. Then greedily attach contiguous unoverridden spans whose tokens are all in `{"接尾辞", "助詞", "助動詞"}` and transition monotonically from `接尾辞` to `助詞`/`助動詞` (even within one merged span such as `さんが = [さん(接尾辞), が(助詞)]`).
   - *Rationale*: Prevents prefix stacking, prevents attaching suffixes after particles, safely skips overridden spans like `様だ(ようだ)`, and cleanly falls back to normal `host + particle` resolution if a leading prefix fails closed (e.g., `P13` with `aType == "*"`).

## Risks / Trade-offs

- [Standalone `接尾辞`/`接頭辞` dictionary skip changing an existing test expectation] → Verify all tests in `Core.Tests` and `Platform.Windows.Tests`.
- [Prefix fails closed on `P13` with missing `aType`] → `TryResolvePrefixedHost` returns `false`, so the loop falls back to `TryResolveHost(words[i])` (returns `false` for pure prefix), advances `i++`, and still resolves `host + particle` normally at `i + 1`.
- [Multi-token merged `さんが` after `田中`] → Validated directly against real UniDic 3.1.0 in E2E tests.
