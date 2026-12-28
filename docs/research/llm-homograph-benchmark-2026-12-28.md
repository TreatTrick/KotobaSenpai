# LLM Homograph Disambiguation & Phrase-Group Benchmark — 2026-12-28

## Purpose

This report investigates and resolves the `phraseGroups: 0` regression observed for `gemini-3.8-flash` (`thinking_level: low`) in the README benchmark table, updates the historical [2026-12-10 benchmark notes](llm-homograph-benchmark-2026-12-10.md), and records full per-segment results across both homograph disambiguation and split-grammar / idiom / proper-name phrase grouping.

## Test Setup

- **Date**: 2026-12-28
- **Branch**: `feature/gemini-phrase-groups-benchmark` (branched from `v1.2.0` / `2a58c70`)
- **Pipeline**: KotobaSenpai production stack (`UniDicTokenizer` + UniDic 3.1.0, `JmdictSqliteRepository`, `PitchAccentSqliteRepository`, `OnnxPitchAccentPredictor`, `LocalSegmentAnalyzer`, `SentenceTokenBuilder`, `BasicParticleCatalog` for `"Simplified Chinese"`, `PhrasePromptBuilder`, `PhraseResponseParser`, `LlmRequestDispatcher`, `PhraseGroupValidator`, `WordMeaningValidator`, `WordPitchResolver`)
- **Request settings**: `GeminiInteractions` (`/v1beta/interactions`), `ExplanationLanguage = "Simplified Chinese"`, `IncludeSentenceTranslation = true`, 4-way concurrency (`SemaphoreSlim(4)`).
- **Local span merging note**: Under the current JMdict index and `TokenBoundarySpanResolver`, several expressions from earlier runs (`気の迷い`, `汗をかく`, `気をつける`, `声をかける`, `頭を垂れた`, `踵を返して`, `首を縦に振らなかった`, `胸を打たれて`, `気を落とす`) are already merged into single local spans. Because `PhrasePromptBuilder` instructs the model not to re-emit single local chunks, fewer Suite A groups are expected than on the historical Dec 10 build (which had fewer merged dictionary spans).
- **Workloads**:
  - **Suite A (19 homograph sentences, `s0-0`–`s18-18`)**: Exact 19 Japanese sentences from the Dec 10 benchmark.
  - **Suite B (8 phrase-group sentences, `p0`–`p7`)**: Correlative/split grammar (`A ... B`), multi-chunk constructions, idioms, a multi-token proper name (`蒼崎青子`), and a control sentence (`p7`: `今日は本当にありがとうございました。`) expected to stay clean (`0` groups).

## Root Cause

1. **Prompt under-recall (not a parser or validator bug)**: Reproducing unmodified `v1.2.0` (`2a58c70`) with `gemini-3.8-flash` (`low`) yielded `rawG = 0, validG = 0, dropG = 0, warnG = 0` on Suite A — the model literally returned `groups: []` on every segment. On Suite B it returned `6` valid split groups (`dropG = 0`), confirming it supports the `parts` schema but skipped genuine patterns (`〜だけでなく〜も`, `〜しかない`, `〜必要はない`, `胸を打たれる`, `少しも〜ない`).
2. **Wording contributors**: The `v1.2.0` `PhrasePromptBuilder` gave only a negative filter (`groups contains only meaningful multi-token combinations that are not ordinary words or contiguous chunks already recognized locally`) with no positive inclusion rubric and repeated `('groups' may be empty)` in every protocol's output instruction.
3. **Why `medium` thinking is NOT the fix**: Probing `gemini-3.8-flash` at `thinking_level: medium` burned `16,122` thought tokens on Suite A (`6,677` on Suite B), nearly doubled wall time (`61.8 s`), missed `s5-5` (`いっとき` → kept `イチジ`, `12/13`), and over-grouped `本当に` on control sentence `p7`. `GeminiThinkingConfig` therefore stays at `low`.
4. **Prompt fix (`PhrasePromptBuilder.cs`)**: Added an explicit three-category positive inclusion rubric (split/correlative grammar, multi-token idioms/constructions spanning multiple local chunks, and multi-token proper names/unmerged compounds), an anti-noise boundary, explicit contiguous vs. discontinuous `parts` array nesting guidance, and changed `('groups' may be empty)` to `('groups' is empty only when the segment has no meaningful multi-token combinations)` across all 5 prompt profiles while preserving identical `SystemPrompt` prefix caching across segments.

## Summary Comparison

| Metric | **`gemini-3.8-flash` (`low`, final prompt)** | `gemini-4-hydrogen` (`low`, final prompt) | `gemini-3.8-flash` (`low`, `v1.2.0` baseline) | `gemini-3.8-flash` (`medium`, prompt v1 probe) | `gemini-4-hydrogen` (`high`, Dec 10 hist.) | DeepSeek (`OpenAiResponses`, Dec 9 hist.) |
|---|---:|---:|---:|---:|---:|---:|
| **Suite A thinking tokens (total / per seg)** | **0** (0) | 12,012 (351–1,005) | 0 (0) | 16,122 (0–3,104) | 575–2,081 / seg | 0 |
| **Suite A input / output tokens** | **25,067 / 4,348** | 34,450 / 4,116 | 20,445 / 3,938 | — / — | — | — |
| **Suite A latency (min / median / max)** | **3.6 / 6.2 / 12.8 s** | 3.9 / 5.7 / 11.4 s | 3.2 / 4.8 / 20.3 s | 4.3 / — / 28.7 s | 5.0–15.2 s | 1.1–3.9 s |
| **Suite A wall time (4 concurrent)** | **32.9 s** (19 segs) | 33.7 s (19 segs) | 33.9 s (19 segs) | 61.8 s (19 segs) | 42.2 s (20 segs) | 11.8 s (20 segs) |
| **13 unambiguous homograph pairs** | **13 / 13** ✅ | **13 / 13** ✅ (uses `ひととき`) | 12 / 13 (`s12-12`: `したて`*) | 12 / 13 (`s5-5`: `イチジ`) | **13 / 13** ✅ | 9 / 13 (4 errors) |
| **Suite A valid `phraseGroups` (dropped)** | **3 (0)** | 1 (0) | 0 (0) | 7 (0) | 8 (historical) | 7 (historical) |
| **Suite B valid `phraseGroups` (split `A...B`)** | **11 (9)** | 9 (6) | 6 (6) | 10 (8) | — | — |
| **Suite B wall time (8 segs, 4 concurrent)** | 16.6 s | **13.5 s** | 18.7 s | 36.7 s | — | — |
| **Suite B control `p7` groups (target: 0)** | **0** ✅ | **0** ✅ | **0** ✅ | 1 (`本当に`) | — | — |
| **Parser / validator warnings** | **0** | **0** | **0** | **0** | 0 | 1 (`Dropping word '。'`) |

\* *Note on `s12-12` (`下手から声をかける`):* `しもて` ("stage left / lower side") is the expected theatre reading, though `したて` ("humble/deferential stance") is also lexically grammatical in isolation. In the final runs, both `gemini-3.8-flash` (`low`) and `gemini-4-hydrogen` (`low`) kept `シモテ`.

\* *Note on `s5-5` (`一時の気の迷い`):* `gemini-3.8-flash` (`low`, final) produced `いっとき` (`[4,0]`); `gemini-4-hydrogen` (`low`, final) produced `ひととき` (`[2]`), which is also an acceptable dictionary reading.

\* *Intermediate prompt v1 note:* An earlier `gemini-3.8-flash` (`low`) run before adding the `parts` nesting rule reached `Suite A: 3 groups` / `Suite B: 10 groups` (`p7 = 0`), but split contiguous expressions (`心中を図る`) into 3 single-token arrays and missed `なまもの` in `s11-11` (`12/13`). Adding the explicit `parts` nesting rule kept `心中を図る` and `蒼崎青子` in single inner arrays (`parts=1`) and reached `13/13` in the final run.

**Recommendation**: **`gemini-3.8-flash` (`thinking_level: low`)** remains the best default choice for Gemini Interactions: it achieves `13/13` homographs with `0` thinking tokens, lower reported input tokens (`25,067` vs `34,450`), the strongest phrase-group recall (`3` on Suite A, `11` with `9` split `A...B` groups on Suite B, `0` noise on `p7`), and `0` warnings. **`gemini-4-hydrogen` (`low`)** is a solid alternative that also hits `13/13` with `0` warnings and `9` Suite B groups, at the cost of `12,012` / `5,381` thinking tokens.

## Suite A Per-Segment Breakdown (Final `low`-Thinking Runs)

| Segment | Sentence | `gemini-3.8-flash` (`low`, final) — Tokens (in/th/out), Latency | `3.8-flash` Readings & Pitch / Groups | `gemini-4-hydrogen` (`low`, final) — Tokens (in/th/out), Latency | `4-hydrogen` Readings & Pitch / Groups |
| --- | --- | --- | --- | --- | --- |
| `s0-0` | もうすぐ一時になる。 | 1,211 / 0 / 142, 7,090 ms | `イチジ [2]` | 1,715 / 595 / 146, 9,496 ms | `イチジ [2]` |
| `s1-1` | 今日はいい天気だ。 | 1,202 / 0 / 92, 5,502 ms | `キョウ [1]` / `イイテンキ [3]` | 1,704 / 521 / 119, 8,743 ms | `キョウ [1]` / `イイテンキ [3]` |
| `s2-2` | 誰が来たの? | 1,198 / 0 / 93, 8,012 ms | `ダレ [1]` / `キタ [1]` | 1,702 / 531 / 106, 8,610 ms | `ダレ [1]` / `キタ [1]` |
| `s3-3` | 彼の為に頑張る。 | 1,215 / 0 / 182, 6,198 ms | `タメニ [2]` · G: `〜のために` (`p=2`) | 1,715 / 734 / 220, 11,447 ms | `タメニ [2]` · G: `〜の為に` (`p=1`) |
| `s4-4` | あっという間に終わった。 | 1,284 / 0 / 150, 7,605 ms | `アットイウマニ [1,0,0]` / `オワッタ [0]` | 1,781 / 610 / 153, 4,266 ms | `アットイウマニ [1,0,0]` / `オワッタ [0]` |
| `s5-5` | 「もうすぐ一時になるが、一時の気の迷いだ。 | 1,416 / 0 / 252, 9,123 ms | `イチジ [2]` / **`いっとき* [4,0]`** | 1,907 / 1,005 / 258, 7,031 ms | `イチジ [2]` / `ひととき* [2]` |
| `s6-6` | 一時に大勢の人が集まった。 | 1,318 / 0 / 213, 3,944 ms | `イチジ [2]` | 1,811 / 640 / 195, 5,771 ms | `イチジ [2]` |
| `s7-7` | 額に汗をかくが、支払う額は大きい。 | 1,379 / 0 / 278, 6,180 ms | **`ひたい* [0]`** / `ガク [0,2]` | 1,872 / 819 / 268, 7,143 ms | **`ひたい* [0]`** / `ガク [0,2]` |
| `s8-8` | ドアが開く。本を開く。 | 1,263 / 0 / 168, 3,603 ms | **`あく* [0]`** / `ヒラク [2]` | 1,757 / 442 / 197, 4,266 ms | **`あく* [0]`** / `ヒラク [2]` |
| `s9-9` | 別れは辛い。このカレーは辛い。 | 1,299 / 0 / 198, 6,039 ms | `ツライ [0,2]` / **`からい* [2]`** | 1,789 / 515 / 166, 3,859 ms | `ツライ [0,2]` / **`からい* [2]`** |
| `s10-10` | 人気が高い店だ。人気のない廊下。 | 1,355 / 0 / 276, 11,201 ms | `ニンキ [0]` / **`ひとけ* [0]`** | 1,846 / 578 / 237, 4,456 ms | `ニンキ [0]` / **`ひとけ* [0]`** |
| `s11-11` | 海の生物を調べる。夏は生物に気をつける。 | 1,436 / 0 / 264, 12,839 ms | `セイブツ [1,0]` / **`なまもの* [2]`** | 1,915 / 646 / 276, 5,509 ms | `セイブツ [1,0]` / **`なまもの* [2]`** |
| `s12-12` | 絵が下手だ。下手から声をかける。 | 1,342 / 0 / 291, 7,360 ms | `ヘタ [2]` / **`シモテ [0,3]`** | 1,834 / 968 / 272, 8,171 ms | `ヘタ [2]` / **`シモテ [0,3]`** |
| `s13-13` | 次の角を曲がる。牛の角を触る。 | 1,382 / 0 / 264, 4,706 ms | `カド [1]` / **`つの* [2]`** | 1,872 / 502 / 256, 4,612 ms | `カド [1]` / **`つの* [2]`** |
| `s14-14` | 大家に家賃を払う。音楽の大家に学ぶ。 | 1,378 / 0 / 256, 4,119 ms | `オオヤ [1]` / **`たいか* [1]`** | 1,872 / 351 / 285, 3,969 ms | `オオヤ [1]` / **`たいか* [1]`** |
| `s15-15` | 少し工夫が必要だ。工事現場の工夫が働く。 | 1,397 / 0 / 289, 4,299 ms | `クフウ [0]` / **`こうふ* [1]`** | 1,887 / 713 / 300, 5,698 ms | `クフウ [0]` / **`こうふ* [1]`** |
| `s16-16` | 心中を図る。心中を察する。 | 1,267 / 0 / 388, 7,329 ms | **`シンジュウ [0]`** / **`シンチュウ [1,0]`** · G: `心中を図る` (`p=1`), `心中を察する` (`p=1`) | 1,762 / 520 / 221, 5,418 ms | **`シンジュウ [0]`** / **`シンチュウ [1,0]`** |
| `s17-17` | 表に出ろ。結果をまとめた表。 | 1,322 / 0 / 259, 4,072 ms | **`おもて* [3]`** / **`ひょう* [0]`** | 1,811 / 658 / 229, 5,237 ms | **`おもて* [3]`** / **`ひょう* [0]`** |
| `s18-18` | 頭を垂れた。踵を返して去った。 | 1,403 / 0 / 293, 4,505 ms | **`こうべをたれた [0,3,1]`** / **`きびすをかえして [0,1]`** | 1,898 / 664 / 212, 6,694 ms | **`こうべをたれた [0,3,1]`** / **`きびすをかえして [0,1]`** |

## Suite B Per-Segment Breakdown (Final `low`-Thinking Runs)

| Segment | Sentence | `gemini-3.8-flash` (`low`, final) | `gemini-4-hydrogen` (`low`, final) |
| --- | --- | --- | --- |
| `p0` | もし雨が降ったら、明日の予定は中止にするしかない。 | `もし〜たら` (`p=2`), `〜にする` (`p=2`, prosody), `〜しかない` (`p=2`, prosody) · 10,755 ms, th=0 | `もし〜たら` (`p=2`) · 7,049 ms, th=796 |
| `p1` | 彼は英語だけでなく、日本語も流暢に話せる。 | `〜だけでなく〜も` (`p=2`) · 5,673 ms, th=0 | `だけでなく…も` (`p=2`) · 5,279 ms, th=558 |
| `p2` | いくら頼んでも、彼女は決して首を縦に振らなかった。 | `いくら〜ても` (`p=2`, prosody), `決して〜ない` (`p=2`) · 5,543 ms, th=0 | `いくら〜ても` (`p=2`), `決して〜ない` (`p=2`) · 7,632 ms, th=921 |
| `p3` | まるで夢を見ているかのように、静かな夜だった。 | `まるで〜かのように` (`p=2`) · 10,706 ms, th=0 | `まるで〜かのように` (`p=2`), `〜ている` (`p=1`) · 6,834 ms, th=517 |
| `p4` | 彼の言葉に胸を打たれて、思わず涙がこぼれた。 | `胸を打たれる` (`p=1`) · 5,008 ms, th=0 | *(none)* · 7,266 ms, th=1,012 |
| `p5` | そんなことで気を落とす必要はないよ。 | `必要はない` (`p=2`, prosody) · 4,530 ms, th=0 | `〜必要はない` (`p=1`, prosody) · 4,409 ms, th=373 |
| `p6` | 蒼崎青子は昔から少しも変わっていない。 | `蒼崎青子` (`p=1`, prosody), `少しも〜ない` (`p=2`, prosody) · 6,331 ms, th=0 | `蒼崎青子` (`p=1`, prosody), `少しも〜ない` (`p=2`) · 6,174 ms, th=469 |
| `p7` | 今日は本当にありがとうございました。 | *(none — clean control)* · 4,327 ms, th=0 | *(none — clean control)* · 5,830 ms, th=735 |

> Notice in `p6` that both models grouped `蒼崎青子` as a single contiguous inner array (`[["l0:t0","l0:t1","l0:t2","l0:t3"]]`), which feeds `LlmPhraseGroupPitchResolver` directly via `ProsodyPhraseGroupHint`.

## Follow-Up Notes

- `gemini-3.8-flash` (`low`) still exhibits mild run-to-run variance on borderline readings (e.g., `s11-11` in one intermediate run and `s12-12` in baseline), whereas `s18-18` idioms and `s7`–`s10`/`s13`–`s17` were consistently accurate across all runs.
- In `s3-3`, `gemini-3.8-flash` emitted `〜のために` with `parts=2` (`[[l0:t1],[l0:t2]]`) instead of `parts=1`; the contiguous `parts` hint resolved both `蒼崎青子` (`p6`), `胸を打たれる` (`p4`), `心中を図る` (`s16-16`), and `心中を察する` (`s16-16`) cleanly as `parts=1`.
