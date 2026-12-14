## Context

Real `diag` captures on `gemini-3.8-flash` (`GeminiInteractions`) show `~1,135` input tokens, `~400–900` output tokens, and `total_cached_tokens: 0` per sentence:
- Output envelopes contain pretty-printed multi-line JSON (~10–15% pure indentation/newline tokens).
- Every `words[]` item repeats `pos` (often duplicating the UniDic `pos1` already in the request) and emits `reading: ""` for every non-kanji word (50–80 redundant output tokens per sentence).
- Static English instructions (`userInstruction`, `WordsEntryInstruction`, `WordsRules`) sit inside `userContent` (~200 static tokens repeated outside the prefix block), while `token table` emits `補助記号` punctuation rows (such as `「`, `。`, `、`) even when no `LocalSpanSummary` references them.

## Goals / Non-Goals

**Goals:**
- Maximize shared `systemPrompt` prefix stability so repeated calls share an identical static instruction prefix across different sentences while keeping `userContent` purely per-segment data.
- Cut low-information input tokens (`補助記号` punctuation rows) and output tokens (pretty-printed JSON whitespace, redundant UniDic `pos`, and empty `reading` on non-kanji chunks) across all 5 wire protocols.
- Preserve full pedagogical depth in `meaning` and `grammar`, contextual kanji reading overrides, and `OpenAiResponsesProtocol` `strict: true` schema compatibility.

**Non-Goals:**
- Shortening, truncating, or capping `meaning` or `grammar` explanations for content words or nuance particles.
- Stripping punctuation from `Segment text` or shifting `l<line>:t<token>` IDs used by `groups[]`.
- Modifying `LlmParticleGlossaryGenerator` (`pos` stays required for generated 23-entry particle glossaries) or implementing SSE streaming.

## Decisions

### Decision 1: Minified Single-Line JSON & Static-Prefix `systemPrompt` Layout
Move all static instructions (`userInstruction`, `WordsEntryInstruction` / `WordsEntryInstructionWithoutBasicFunctionalWords`, and `WordsRules`) out of `userContent` into `systemPrompt`, placed before `Target explanation language: "<lang>"` (which stays the exact trailing line of `systemPrompt`). For the four JSON-text profiles (`OpenAiChatCompletions`, `OpenAiResponses`, `GeminiGenerateContent`, `GeminiInteractions`), instruct the model to emit minified single-line JSON with no extra whitespace, indentation, or line breaks; for `AnthropicMessages`, retain its `return_groups` tool-call wording. Ensure the word `"translation"` never appears in `systemPrompt` or `userContent` when `IncludeSentenceTranslation == false`. `userContent` starts directly with `Segment text:` followed only by `token table` and `Locally recognized contiguous word chunks:`.

**Alternative considered:** Leaving static rules in `userContent` and attempting to reorder lines within `userContent` would still prevent providers like Gemini/Anthropic from caching static rules in the `system` prefix.

### Decision 2: Omit Unreferenced `補助記号` Punctuation Rows from `token table`
Compute `spanTokenIds = request.LocalSpans.SelectMany(span => span.TokenIds).ToHashSet()` when building `userContent`. Skip rows in `token table` where `string.Equals(token.Token.PartsOfSpeech.Pos1, "補助記号", StringComparison.Ordinal) && !spanTokenIds.Contains(token.Id)`. Remaining tokens retain their original `l<line>:t<token>` IDs without renumbering, and `Segment text` keeps all quotation marks and punctuation verbatim.

**Alternative considered:** Removing `補助記号` from `SentenceTokenBuilder.References` itself would break `groups[]` alignment or quote-boundary normalization (`TokenRebinder`); filtering only unreferenced `補助記号` rows in `PhrasePromptBuilder` saves input tokens without disturbing Core indices.

### Decision 3: Optional `pos` & `reading` with Local UniDic Fallback and Strict-Schema Compatibility
- `PhraseGroupSchema.ForRequest(bool includeSentenceTranslation, bool strictRequired = false)`:
  - Non-strict (`strictRequired == false`, default for Anthropic Messages, Gemini GenerateContent, Gemini Interactions): `words.items.required` is `["headword", "meaning", "grammar"]`, while `words.items.properties` still declares all 5 properties (`headword`, `pos`, `meaning`, `grammar`, `reading` in order).
  - Strict (`strictRequired == true`, passed by `OpenAiResponsesProtocol`): `words.items.required` retains `["headword", "pos", "meaning", "grammar", "reading"]` because OpenAI's `strict: true` validator rejects schemas where any declared property is absent from `required`.
- `PhrasePromptBuilder` varies word-field instructions by profile: non-strict profiles instruct omitting `pos` when the chunk's UniDic `pos1` fits context (emitting concise Japanese POS only to refine/correct it) and omitting `reading` for chunks without kanji; `OpenAiResponses` instructs setting `pos` to `""` when UniDic `pos1` fits context and setting `reading` to `""` for chunks without kanji. Both require full hiragana `reading` for every kanji chunk and full contextual depth in `meaning` and `grammar`.
- `PhraseResponseParser.ParseWords` treats `pos` as optional (`string.Empty` when omitted, `null`, or non-string, matching `reading`).
- `LocalSpanSummary` adds `public string LocalPos { get; init; } = string.Empty;` populated by `SentenceTokenBuilder` from `span.Tokens[0].PartsOfSpeech.Pos1` (`string.Empty` if blank, `"*"`, or `"補助記号"`), included in `PhraseRunAssembler.LocalSpanContentMatches`.
- `WordMeaningValidator` resolves `effectivePos = string.IsNullOrWhiteSpace(parsed.Pos) ? span.LocalPos : parsed.Pos` (when `span is not null`), still rejecting oversized explicit `parsed.Pos` (`> MaxPosLength`) and missing/oversized `effectivePos`, and writing `effectivePos.Trim()` to `WordMeaningView.Pos`.

**Alternative considered:** Dropping `pos` from `OpenAiResponsesProtocol`'s `properties` entirely would discard useful contextual POS refinements (`自動・カ変`, `形状詞`) on `OpenAiResponses`. Using `strictRequired: true` with `""` sentinel fallback keeps uniform semantic fidelity across all five protocols.

## Risks / Trade-offs

- **[Risk] A direct caller constructs `LocalSpanSummary` without `LocalPos` and the model omits `pos`** → **Mitigation:** `WordMeaningValidator` rejects blank `effectivePos` as `"missing pos"` (cleanly dropping the incomplete word rather than synthesizing invalid UI state); `SentenceTokenBuilder` always populates `LocalPos` in real runs.
- **[Risk] Moving rules out of `userContent` changes prompt assertions in existing unit tests** → **Mitigation:** Update `PhrasePromptBuilderTests` to assert the rules live in `systemPrompt` and verify `systemPrompt` byte-identity across different segments.
- **[Risk] Multi-token merged spans use `Tokens[0].PartsOfSpeech.Pos1` as `LocalPos` fallback (e.g., verb stem + `て`)** → **Mitigation:** `Tokens[0].Pos1` (`動詞`, `形容詞`, etc.) matches the headword's grammatical category, and models can still emit an explicit `pos` override whenever context nuances require it.
