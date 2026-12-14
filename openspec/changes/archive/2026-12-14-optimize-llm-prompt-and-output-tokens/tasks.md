## 1. Core Local POS Fallback

- [x] 1.1 Add `LocalPos` property to `src/KotobaSenpai.Core/PhraseAnalysis/LocalSpanSummary.cs` and populate it from head token `PartsOfSpeech.Pos1` (empty when blank, `"*"`, or `"補助記号"`) in `src/KotobaSenpai.Core/PhraseAnalysis/SentenceTokenBuilder.cs`.
- [x] 1.2 Include `LocalPos` comparison in `src/KotobaSenpai.Core/PhraseAnalysis/PhraseRunAssembler.cs` (`LocalSpanContentMatches`) and resolve blank `parsed.Pos` to `span.LocalPos` (preserving oversized `word.Pos` and missing `effectivePos` rejection) in `src/KotobaSenpai.Core/PhraseAnalysis/WordMeaningValidator.cs`.
- [x] 1.3 Add unit tests in `tests/KotobaSenpai.Core.Tests/PhraseAnalysis/WordMeaningValidatorTests.cs` covering `LocalPos` fallback, explicit model `pos` override, missing `pos` + missing `LocalPos` rejection, oversized model `pos` rejection, and `SentenceTokenBuilder` `LocalPos` extraction.

## 2. Schema and Parser Optional Field Support

- [x] 2.1 Update `src/KotobaSenpai.Platform.Windows/Llm/PhraseGroupSchema.cs` so non-strict schemas require only `["headword", "meaning", "grammar"]` on `words[].items` while retaining all 5 properties, and add `strictRequired` parameter passed as `true` from `src/KotobaSenpai.Platform.Windows/Llm/OpenAiResponsesProtocol.cs`.
- [x] 2.2 Update `src/KotobaSenpai.Platform.Windows/Llm/PhraseResponseParser.cs` (`ParseWords`) so omitted, `null`, or non-string `pos` parses as `string.Empty` rather than throwing `PhraseResponseException`.

## 3. Prompt Prefix Caching, Minified JSON, and Punctuation Filtering

- [x] 3.1 Update `src/KotobaSenpai.Platform.Windows/Llm/PhrasePromptBuilder.cs` to move static protocol, word-entry, field, and minified single-line JSON instructions into `systemPrompt` (keeping `Target explanation language: "..."` last and omitting `"translation"` when disabled), keep only dynamic per-segment data in `userContent`, and filter unreferenced `補助記号` punctuation rows from `token table`.
- [x] 3.2 Update and expand `tests/KotobaSenpai.Platform.Windows.Tests/LlmPhraseAnalyzerTests.cs` (`PhrasePromptBuilderTests`, `PhraseResponseParserTests`, schema tests) verifying identical `systemPrompt` across distinct segments, minified JSON instruction, `補助記号` row filtering vs `Segment text:` preservation, `strictRequired` behavior, and optional `pos` parsing.

## 4. Verification

- [x] 4.1 Run `dotnet test KotobaSenpai.slnx --no-restore` and confirm all test projects (`Architecture`, `Core`, `Platform.Windows`, `Presentation.Wpf`, `App`) pass with zero failures or skipped tests.
- [x] 4.2 Review all modified files against `AGENTS.md`, OpenSpec delta specs, Non-Goals (`meaning`/`grammar` depth preserved, `LlmParticleGlossaryGenerator` untouched), and strict two-axis standards/spec compliance.
