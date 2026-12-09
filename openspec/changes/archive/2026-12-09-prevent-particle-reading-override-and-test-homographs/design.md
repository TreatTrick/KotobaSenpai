## Context

In `TokenBoundarySpanResolver`, multi-token dictionary candidates are enumerated left-to-right from UniDic tokens and selected by longest surface length (`IsBetter`). When a unique JMdict reading exists (`GetCompoundReading` finds 1 distinct reading across entries and at least one token contains kanji), the compound span replaces the UniDic reading of its constituent tokens.

This fails on phrases such as `もうすぐ一時になる。`, `今日はいい天気だ。`, and `誰が来たの？`:
- UniDic correctly emits `一時` (`いちじ`, `名詞`) + `に` (`に`, `助詞-格助詞`).
- JMdict has a single-reading entry `一時に` (`いちどきに`, "at the same time / simultaneously"), whereas `一時` has dictionary entries (`いちじ`, `ひととき`).
- Longest match merges `一時 + に` and overrides the reading to `いちどきに`.

Meanwhile, `WordOverlayApplicationService` already runs a two-stage pipeline:
1. Local preview (`ShowPreview`) renders UniDic/JMdict spans and pitches immediately.
2. Async LLM analysis (`AnalyzeAndPublishAsync`) returns contextual per-word meanings and optional kana overrides (`WordMeaningValidator`), after which `ApplyReadingOverrides` recalculates pitches (`WordPitchResolver` / `SpanPitchResolver`) and refreshes `WordOverlaySession`.

## Goals / Non-Goals

**Goals:**
- Prevent `[kanji stem] + [case/binding particle]` compounds from closing on the particle and overwriting the stem's reading when a stem dictionary match already exists and the concatenated token readings do not match any of the compound's dictionary readings (fixing both single-reading `一時に` and multi-reading `彼の`).
- Prevent pure-kana sequences starting with a case/binding particle (`は + いい`) from colliding with kanji compound readings (`廃位`/`配意`) while preserving real particle-initial expressions (`でも`, `について`, `にとって`).
- Always elicit explicit hiragana `reading` output from the LLM for kanji chunks and surface multi-reading JMdict `candidates:` hints for exact kanji spans, letting `WordMeaningValidator` normalize and compare against local readings deterministically.
- Preserve reading-consistent kanji+particle compounds (`為に` → `ために`, `故に` → `ゆえに`, `未だに` → `いまだに`, `無性に` → `むしょうに`).
- Preserve longer particle-bridged idioms (`頭を垂れる`, `目の当たり`).
- Establish comprehensive unit and real-asset regression tests across 14 polysemous/homograph words in contrasting contexts.

**Non-Goals:**
- Keeping `一時に` merged locally with a forced `いちじに` reading (avoided because local JMdict hover would display the contradictory adverbial gloss "simultaneously" for time-of-day usage).
- Automated re-recording of `website/static/media/hero-en.mp4` and `docs/assets/overlay-reading-demo.gif` (remains a manual screen-recording step for Issue #1).

## Decisions

### 1. Narrowed rejection via `ShouldRejectParticleClosingCompound` in `FindBestCandidate`
In `TokenBoundarySpanResolver.FindBestCandidate`, for each non-inflected compound candidate (`!form.IsInflected`):
- Check `ShouldRejectParticleClosingCompound(segment, start, end, entries, matches)`:
  1. Require at least 2 tokens (`end - start >= 2`) and the final token (`segment[end - 1]`) to be `Pos1 == "助詞"` with `Pos2 is "格助詞" or "係助詞"`.
  2. Require at least one token in the prefix (`segment[start .. (end - 1)]`) to contain kanji (`JapaneseText.ContainsKanji`).
  3. Require the prefix stem to already match a dictionary entry in `matches` (reusing `FindTokenMatch` / `TryGetEntries` for 1-token stems, or concatenated surface lookup in `matches` for multi-token stems — zero additional SQLite queries).
  4. Extract all valid hiragana readings from `entries` and check whether `string.Concat(tokenReadings)` matches any entry reading. Reject when no entry reading matches (covering both single-reading conflicts like `一時に` and multi-reading conflicts like `彼の` → `あの`/`かの`).
- Also check `ShouldRejectParticleLeadingKanaCompound`: when a pure-kana compound (`!ContainsKanji(lookupKey)`) begins with `助詞-格助詞` or `助詞-係助詞`, reject it unless at least one matched `DictionaryEntry.Headword` begins with that particle surface (rejects `は + いい → 廃位/配意`; keeps `でも`, `では`, `について`, `にとって`, `として`, `による`).
- When either rule holds, `continue` in `FindBestCandidate` instead of breaking `EnumerateCompoundForms`, ensuring longer candidates spanning past the particle (e.g. `頭 + を + 垂れる`) remain eligible.

### 2. Reordered `words[]` schema, `?` masking, and `candidates:` hints in `PhrasePromptBuilder`
- `LocalSpanSummary` carries optional `CandidateReadings` populated in `SentenceTokenBuilder.ExtractCandidateReadings(LookupSpan)` only when `ContainsKanji(Surface)` and `Surface == LookupKey` with at least 2 distinct hiragana readings (capped at 6).
- `PhraseGroupSchema` and `OpenAiChatCompletionsProtocol.OutputExample` order `words[]` fields as `headword`, `pos`, `meaning`, `grammar`, `reading` so non-thinking fast models establish contextual meaning and grammar before choosing the reading.
- For spans with `CandidateReadings.Count >= 2`, `PhrasePromptBuilder.Build` masks the single UniDic reading as `?` in both the `token table` and `Locally recognized contiguous word chunks`, while appending `|candidates:r1,r2,...` so misleading local guesses do not anchor the model.
- `WordsInstruction` instructs the model to determine `pos`, `meaning`, and `grammar` first and then write `reading` in hiragana for kanji chunks (`""` for pure-kana chunks). `WordMeaningValidator` remains unchanged and ignores readings identical to the local reading.

### 3. Literal leading-hiragana compound guard & pitch restoration on reading revert
- `TokenBoundarySpanResolver.GetCompoundReading` rejects a compound reading override when the compound's surface starts with literal hiragana/`ー` that the candidate reading does not start with (so `いい天気` is not overridden to JMdict `よいてんき` and keeps UniDic `イイテンキ` + source pitches `いい[1] + 天気[1]`).
- `GroupedWord.WithContextualReading` (used by `WordOverlayApplicationService.ApplyReadingOverrides`) and `WordOverlaySession.WithLocalPitch` restore `HasOverriddenReading = false` and source-token `PitchAccents` whenever an LLM reading reverts an earlier override back to the concatenated UniDic `SourceTokens` reading, while leaving `GroupedWord.WithOverriddenReading` unchanged.

*Alternatives considered:*
- Rejecting all `kanji + 助詞` closures unconditionally: unnecessarily breaks reading-consistent `為に`/`故に`/`未だに`/`無性に` lookups.
- Merging `一時 + に` locally without overriding reading: causes local hover dictionary lookup in Issue #5 to display adverbial glosses under time-of-day reading `いちじ`.

### 2. Four-layer regression test strategy
1. **Unit span resolution (`TokenSpanResolverTests`)**: Verify conflict rejection (`一時+に`, `今日+は`, `誰+が`), consistent preservation (`為に`, `故に`), particle-bridged idioms (`頭を垂れる`, `目の当たり`), and pure-kana merges (`でも`).
2. **Two-stage contextual homograph workflow (`ContextualHomographReadingTests`)**: Drive `WordOverlayApplicationService` with stubbed recognizer/LLM/dictionary/pitch lookups across 14 homograph words (28 contexts + same-sentence dual occurrences) to verify preview-to-corrected refresh of readings, `HasOverriddenReading`, `SpanPitch`, and `WordOverlaySession.TryGetMeaning`.
3. **Furigana alignment (`FuriganaSettingsTests`)**: Verify `一時` aligns as a single 2-character kanji segment across `いちじ`, `いっとき`, and `ひととき`.
4. **Real-asset E2E (`PitchAccentEndToEndIntegrationTests`)**: Verify real UniDic 3.1.0 + `jmdict.db` + `pitch-accent.db` behavior for particle-closing boundaries and all 14 homograph words across 28 sentences.

## Risks / Trade-offs

- **Rare `一時に` (`いちどきに`) pitch coloring**: When the LLM overrides `一時` to `いちどき` in `一時に集まる`, `一時` and `に` remain split spans, so Kanjium lookup `("一時", "いちどき")` misses `("一時に", "いちどきに") [3]` and renders uncolored furigana (`SpanPitch = null`) while the displayed text reading (`いちどき` + `に`) stays accurate. → Acceptable trade-off to keep high-frequency `一時になる` / `一時に帰る` segmentation and dictionary lookup clean.
- **Multi-token stem in `ShouldRejectParticleClosingCompound`**: If a multi-token stem's key wasn't normalized, it uses concatenated surfaces, which matches how `CollectCandidateForms` indexes multi-token prefixes in `matches`.
