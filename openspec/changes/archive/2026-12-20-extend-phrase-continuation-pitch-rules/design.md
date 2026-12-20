## Context

After shipping intra-span particle linking (`resolve-intra-span-particle-pitch`) and cross-span affix linking (`resolve-cross-span-affix-pitch`), probing real UniDic 3.1.0 revealed four remaining high-frequency continuation patterns:

1. **`て`/`で` verbs & adjectives + particles** (`食べてから`, `見ても`, `飲んでは`, `高くても`): `MorphologicalPitchRules.MapHostCategory` returns `null` when the last token is `助詞-接続助詞` (`て`/`で`).
2. **Polite/plain endings & past copula + final particles** (`高いですよ`, `食べませんよ`, `学生だったよ`, `静かだったよ`): `MapHostCategory` lacks `助動詞-デス`/`助動詞-ダ`/`助動詞-ヌ`, and `助動詞-ダ 連用形-促音便` (`だっ`) does not transition its category to `動詞` before `た` (`助動詞-タ` only carries `動詞%F2@1,形容詞%F4@-2`).
3. **Tokyo Japanese `尾高型 + の` flattening** (`花[2] + の`, `山[2] + の`, `男[3] + の`, `妹[4] + の`): UniDic tags `の` with `名詞%F1`, which preserves odaka downstep instead of applying standard Tokyo flattening to `[0]`.
4. **Trailing-clause cross-span attachment** (`あの頃 + の`, `目の当たりにする + と`): unoverridden multi-token spans without `SpanPitch` never connect their final token to an immediately following external particle.

## Goals / Non-Goals

**Goals:**
- Resolve `て`/`で`-ending verbs/adjectives and `デス`/`ダ`/`ヌ`-ending spans in `MapHostCategory`.
- Transition `category = "動詞"` after `助動詞-ダ 連用形-促音便` (`だっ`) so `だった` chains cleanly.
- Flatten Tokyo Japanese 2+ mora odaka nouns directly followed by `助詞-格助詞` `の` (non-special final mora), leaving 1-mora nouns, atamadaka/nakadaka nouns, and non-`の` particles untouched.
- Attach external unoverridden function spans onto the trailing standalone clause of an unoverridden multi-token span without `SpanPitch` (`あの頃 + の`, `目の当たりにする + と`).

**Non-Goals:**
- Applying `の` flattening across reading-overridden idioms, non-case `の` (`準体助詞`/`終助詞`), or 1-mora nouns (`目`, `手`, `気`).
- Changing `WordMeaningView`, `PhrasePopupViewModel`, span grouping boundaries, or LLM payloads.

## Decisions

1. **Shared backward category lookup in `MorphologicalPitchRules.MapHostCategory`**
   - *Choice*: Extract a small private helper `FindPriorHostCategory(IReadOnlyList<Token> sourceTokens, int startIndex)` used by `助動詞-タ`, `て`/`で` (`助詞-接続助詞`), `助動詞-デス`, `助動詞-ダ` (defaulting to `"名詞"`), and `助動詞-ヌ` so `食べて` → `"動詞"`, `高くて` → `"形容詞"`, `高いです` → `"形容詞"`, `食べません` → `"動詞"`, `学生だった` → `"名詞"`, and `静かだった` → `"形状詞"` (which falls back to `"名詞%"`).
   - *Rationale*: Reuses existing category semantics with minimal code.

2. **Category transition after `助動詞-ダ 連用形-促音便` (`だっ`)**
   - *Choice*: In `ResolvePosition`, `ResolveAttachedFunctionPosition`, and `ResolveAttachedAffixAndFunctionPosition`, after applying a `助動詞` token with `ConjugationType == "助動詞-ダ" && ConjugationForm == "連用形-促音便"`, set `category = "動詞"`.
   - *Rationale*: `助動詞-タ` (`た`) in UniDic 3.1.0 only lists `動詞%F2@1,形容詞%F4@-2`, so transitioning `だっ` to `動詞` lets `学生 + だった + よ` (`[5]`) and `静か + だった + よ` (`[1]`) resolve directly from UniDic rules.

3. **Tokyo odaka `の` flattening inside `ApplyFunctionRule`**
   - *Choice*: Pass `isDirectHostAttachment` (`!previousWasFunctionWord`) and `moraeBuffer` to `ApplyFunctionRule`; when `rule.Kind == FunctionKind.F1 && category == "名詞" && isDirectHostAttachment && token.Surface == "の" && token.PartsOfSpeech.Pos1 == "助詞" && token.PartsOfSpeech.Pos2 == "格助詞" && n1 >= 2 && m1 == n1 && !PitchAccent.IsSpecialMora(moraeBuffer[n1 - 1])`, return `0`.
   - *Rationale*: Accurately models standard Tokyo Japanese (`花[2]+の` → `[0]`, `山[2]+の` → `[0]`, `男[3]+の` → `[0]`, `妹[4]+の` → `[0]`) while leaving `目[1]+の` (`1`), `雨[1]+の` (`1`), `頃[1]+の` (`1`), `日本(にっぽん)[3]+の` (`3`), and `花[2]+が` (`2`) untouched.

4. **Trailing-clause cross-span pass in `AccentualPhrasePitchResolver`**
   - *Choice*: Run a lightweight pass after intra-span resolution for unoverridden multi-token spans (`PhrasePitch is null && SpanPitch is null && !HasOverriddenReading && SourceTokens.Count > 1`). If its trailing segment is a standalone clause (`PhraseMoraOffset == 0 && HighMorae.Count == PhraseMoraCount`, or `SourceTokens[^1]` when `PhraseSegments` is empty), greedily attach contiguous external function spans using `ResolveAttachedFunctionPosition`, update `words[i].PhraseSegments` (extending the trailing segment's `PhraseMoraCount`), and assign `PhrasePitch` to each attached external function span.
   - *Rationale*: Connects `あの頃 + の` and `目の当たりにする + と` without modifying span grouping or breaking existing `PhraseSegments` invariants.

## Risks / Trade-offs

- [Potential interaction between `の` flattening and existing tests] → Verified in `Core.Tests` and `Platform.Windows.Tests`.
- [Trailing-clause pass colliding with already-resolved cross-span phrases] → Guarded by requiring `words[j].PhrasePitch is null` and strict contiguity + same `SegmentId`.
