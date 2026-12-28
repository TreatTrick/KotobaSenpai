# LLM Homograph Disambiguation & Latency Benchmark — 2026-12-10

> **Historical baseline.** For the latest `gemini-3.8-flash` (`thinking_level: low`) and `gemini-4-hydrogen` (`low`) results—including the `phraseGroups: 0` fix and split-grammar (`A ... B`) suite—see [llm-homograph-benchmark-2026-12-28.md](llm-homograph-benchmark-2026-12-28.md).

## Test Setup

- **Date**: 2026-12-10
- **Sources**:
  - Gemini run: `%LOCALAPPDATA%/KotobaSenpai/logs/kotobasenpai-2026-12-10.log` (`19:38:54`–`19:39:36`, UTC+08:00), diagnostic artifacts `diag/*-18879eee*`
  - DeepSeek baseline run: `%LOCALAPPDATA%/KotobaSenpai/logs/kotobasenpai-2026-12-09.log` (`23:16:42`–`23:16:54`, UTC+08:00), diagnostic artifacts `diag/*-09dc1c21*`
- **Workload**: 19 Japanese test sentences (`s0-0`–`s18-18`) plus 1 Notepad status-bar segment (`s19-24`: `CLn8Cl181286charactesMPlaintext...`), processed with 4-way concurrency using the exact same prompt template, schema, and local candidate-reading hints.

## Latency & Thinking-Token Comparison

| Provider / Model | Protocol | Reasoning / Thinking Setting | Per-Segment Latency | Total Wall Time (20 segments) | Diagnostic Warnings |
| --- | --- | --- | --- | --- | --- |
| Google `gemini-4-hydrogen` | `GeminiInteractions` (`/v1beta/interactions`) | Unset (defaults to `thinking_level: high`) | 4,968–15,245 ms (5.0–15.2 s) | ~42.2 s | None (`groups=8`) |
| DeepSeek (`OpenAiResponses`) | `OpenAiResponses` (`/v1/responses`) | Explicit `"reasoning": { "effort": "none" }` | 1,087–3,891 ms (1.1–3.9 s) | ~11.8 s | `Dropping word '。'` (`groups=7`) |

### Gemini Retained Diagnostic Token Breakdown (`gemini-4-hydrogen`)

Every retained `GeminiInteractions` response contained `steps = ["thought", "model_output"]`, with thinking tokens consistently exceeding actual JSON output tokens by 1.1x–4.4x:

| Segment | Input Tokens | Thought Tokens (`total_thought_tokens`) | Output Tokens (`total_output_tokens`) | Latency | Step Types |
| --- | ---: | ---: | ---: | ---: | --- |
| `s10-10` (`人気`) | 1,599 | 2,081 | 562 | 12,184 ms | `thought, model_output` |
| `s11-11` (`生物`) | 1,675 | 1,223 | 472 | 7,807 ms | `thought, model_output` |
| `s12-12` (`下手`) | 1,577 | 1,896 | 535 | 11,279 ms | `thought, model_output` |
| `s13-13` (`角`) | 1,635 | 764 | 403 | 5,721 ms | `thought, model_output` |
| `s14-14` (`大家`) | 1,635 | 575 | 545 | 5,394 ms | `thought, model_output` |
| `s15-15` (`工夫`) | 1,651 | 1,355 | 460 | 7,316 ms | `thought, model_output` |
| `s16-16` (`心中`) | 1,504 | 863 | 495 | 6,847 ms | `thought, model_output` |
| `s17-17` (`表`) | 1,553 | 980 | 439 | 7,146 ms | `thought, model_output` |
| `s18-18` (`頭を垂れた` / `踵を返して`) | 1,621 | 799 | 184 | 5,839 ms | `thought, model_output` |
| `s19-24` (Notepad status bar noise) | 1,515 | 1,209 | 277 | 6,922 ms | `thought, model_output` |

## Homograph Disambiguation & Pitch Accent Comparison (19 Japanese Segments)

Across the 13 unambiguous homograph context pairs, **`gemini-4-hydrogen` achieved 13/13** with accurate Kanjium pitch accents and zero warnings, whereas **DeepSeek achieved 9/13** with 4 errors plus one spurious punctuation entry.

| Segment / Sentence | Local Default | Gemini (`gemini-4-hydrogen`) | DeepSeek (`OpenAiResponses`) | Assessment |
| --- | --- | --- | --- | --- |
| `s0-0` もうすぐ一時になる。 | イチジ `[2]` | イチジ `[2]` | イチジ `[2]` | Both correct |
| `s1-1` 今日はいい天気だ。 | キョウ `[1]` / イイテンキ `[3]` | キョウ `[1]` / イイテンキ `[3]` | キョウ `[1]` / イイテンキ `[3]` | Both correct; compound pitch preserved |
| `s2-2` 誰が来たの? | ダレ `[1]` / キタ `[1]` | ダレ `[1]` / キタ `[1]` | ダレ `[1]` / キタ `[1]` | Both correct |
| `s3-3` 彼の為に頑張る。 | カレ `[1]` / タメニ `[2]` / ガンバル `[3]` | カレ `[1]` / タメニ `[2]` / ガンバル `[3]` | カレ `[1]` / タメニ `[2]` / ガンバル `[3]` | Both correct |
| `s4-4` あっという間に終わった。 | アットイウマニ / オワッタ `[0]` | アットイウマニ / オワッタ `[0]` | アットイウマニ / オワッタ `[0]` | Both correct |
| `s5-5` 「もうすぐ一時になるが、一時の気の迷いだ。 | イチジ / イチジ | イチジ `[2]` / **いっとき** `[4,0]` | イチジ `[2]` / ひととき `[2]` | Gemini more natural (`一時の気の迷い` = `いっとき`) |
| `s6-6` 一時に大勢の人が集まった。 | イチジ `[2]` | イチジ `[2]` | イチジ `[2]` | Both kept `イチジ` (see Root-Cause item 3) |
| `s7-7` 額に汗をかくが、支払う額は大きい。 | ガク / ガク | ひたい `[0]` / ガク `[0,2]` | ひたい `[0]` / ガク `[0,2]` | Both correct |
| `s8-8` ドアが開く。本を開く。 | ヒラク / ヒラク | あく `[0]` / ヒラク `[2]` | あく `[0]` / ヒラク `[2]` | Both correct |
| `s9-9` 別れは辛い。このカレーは辛い。 | ツライ / ツライ | ツライ `[0,2]` / からい `[2]` | ツライ `[0,2]` / からい `[2]` | Both correct |
| `s10-10` 人気が高い店だ。人気のない廊下。 | ニンキ / ニンキ | ニンキ `[0]` / **ひとけ** `[0]` | ニンキ / **ニンキ** | Gemini correct; DeepSeek missed override |
| `s11-11` 海の生物を調べる。夏は生物に気をつける。 | セイブツ / セイブツ | セイブツ `[1,0]` / **なまもの** `[2]` | セイブツ / **セイブツ** | Gemini correct; DeepSeek missed override |
| `s12-12` 絵が下手だ。下手から声をかける。 | ヘタ / シモテ | ヘタ `[2]` / **シモテ** `[0,3]` | ヘタ / **へた** | Gemini correct; DeepSeek overwrote valid `シモテ` |
| `s13-13` 次の角を曲がる。牛の角を触る。 | カド / カド | カド `[1]` / つの `[2]` | カド `[1]` / つの `[2]` | Both correct |
| `s14-14` 大家に家賃を払う。音楽の大家に学ぶ。 | オオヤ / オオヤ | オオヤ `[1]` / たいか `[1]` | オオヤ `[1]` / たいか `[1]` | Both correct |
| `s15-15` 少し工夫が必要だ。工事現場の工夫が働く。 | クフウ / クフウ | クフウ `[0]` / こうふ `[1]` | クフウ `[0]` / こうふ `[1]` | Both correct |
| `s16-16` 心中を図る。心中を察する。 | シンジュウ / シンチュウ | **シンジュウ** `[0]` / シンチュウ `[1,0]` | **しんちゅう** / シンチュウ | Gemini correct; DeepSeek overwrote valid `シンジュウ` |
| `s17-17` 表に出ろ。結果をまとめた表。 | ヒョウ / オモテ | おもて `[3]` / ひょう `[0]` | おもて `[3]` / ひょう `[0]` | Both correct |
| `s18-18` 頭を垂れた。踵を返して去った。 | アタマヲタレタ / カカトヲカエシテ | こうべをたれた `[0]+[1]` / きびすをかえして `[0]+[1]` | こうべをたれた / きびすをかえして | Both correct; compound pitch resolved |

## Root-Cause Breakdown

### Application / Configuration Issues

1. **Unconfigured `thinking_level` in `GeminiInteractionsProtocol` (resolved in `v1.2.0`, `6486c64`)**
   - `OpenAiResponsesProtocol` explicitly passes `"reasoning": { "effort": "none" }`, whereas `GeminiInteractionsProtocol` previously only set `generation_config.max_output_tokens`, leaving `gemini-4-hydrogen` on its default `high` thinking level.
   - Resolved by adding `GeminiThinkingConfig` so Gemini Interactions defaults to `"low"` (or `"minimal"` on supported Flash-Lite/3.x variants).
2. **Non-Japanese UI noise segments are still sent to the LLM (`s19-24`) (resolved in `v1.2.0`, `7671c39`)**
   - `s19-24` (`CLn8Cl181286charactesMPlaintextTUi(LFLUTF.8119090`) contained zero kana or kanji characters, yet spent 6,922 ms and 1,209 thinking tokens in the Dec 10 Gemini run.
   - Resolved by skipping segments with no Japanese characters before dispatching LLM requests (covered by shared `LocalSegmentAnalyzer` tests).
3. **`s6-6` (`一時に大勢の人が集まった。`) retaining `いちじ`**
   - Intentional local segmentation splits `一時` + `に` to protect high-frequency `一時になる` (`いちじ`). In JMdict, `いちどきに` is only indexed under `一時に`, while standalone `一時` only lists `いちじ`, `ひととき`, and `いっとき`, and the sentence itself is also grammatical as "at 1 o'clock".

### Model Capability Differences (Non-Bug)

- With the exact same code, prompt, and candidate list, switching from DeepSeek to Gemini eliminated all four context-disambiguation errors (`人気のない`, `夏は生物に気をつける`, `下手から声をかける`, `心中を図る`), improved `s5-5` (`いっとき` vs `ひととき`), and stopped returning extra `words[]` entries for punctuation (`Dropping word '。'`).
