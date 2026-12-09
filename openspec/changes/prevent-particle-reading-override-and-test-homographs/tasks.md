## 1. Span Resolution Rule

- [x] 1.1 Add `ShouldRejectParticleClosingCompound` in `src/KotobaSenpai.Core/Dictionary/TokenBoundarySpanResolver.cs` and skip conflicting `[kanji stem] + [助詞-格助詞/係助詞]` candidates in `FindBestCandidate` while continuing to evaluate longer compounds.
- [x] 1.2 Generalize `ShouldRejectParticleClosingCompound` for multi-reading conflicts (e.g. `彼の`) and add `ShouldRejectParticleLeadingKanaCompound` to block pure-kana collisions starting with case/binding particles (`はいい` while keeping `でも`/`について`).
- [x] 1.3 Add leading-hiragana consistency check in `TokenBoundarySpanResolver.GetCompoundReading` so compounds like `いい天気` do not adopt `よいてんき`.
- [x] 1.4 Add `GroupedWord.WithContextualReading` (wired into `WordOverlayApplicationService.ApplyReadingOverrides`) and update `WordOverlaySession.WithLocalPitch` to restore `HasOverriddenReading = false` and source-token pitch accents when reverting an override to `SourceTokens`.

## 2. LLM Reading Disambiguation Prompt & Hints

- [x] 2.1 Add `CandidateReadings` to `LocalSpanSummary` and populate it in `SentenceTokenBuilder` for exact kanji spans with 2+ distinct dictionary readings.
- [x] 2.2 Update `PhraseGroupSchema`, `OpenAiChatCompletionsProtocol`, and `PhrasePromptBuilder` to put `reading` after `pos`/`meaning`/`grammar`, mask multi-reading token/span readings as `?` with `|candidates:...` hints, and require explicit hiragana `reading` output for kanji chunks (`""` for pure-kana chunks).

## 3. Core & Workflow Unit Tests

- [x] 3.1 Add particle-closing and particle-leading compound boundary tests in `tests/KotobaSenpai.Core.Tests/Dictionary/TokenSpanResolverTests.cs` (`一時+に`, `今日+は`, `誰+が`, `彼+の`, `は+いい` rejected; `為に`, `故に`, `頭を垂れる`, `目の当たり`, `でも`, `について` preserved).
- [x] 3.2 Add candidate-reading tests in `tests/KotobaSenpai.Core.Tests/PhraseAnalysis/PhraseGroupTests.cs` (`SentenceTokenBuilderTests`) and update `PhrasePromptBuilderTests` in `tests/KotobaSenpai.Platform.Windows.Tests/LlmPhraseAnalyzerTests.cs` for `CandidateReadings` and the updated prompt instructions.
- [x] 3.3 Create `tests/KotobaSenpai.Core.Tests/Workflow/ContextualHomographReadingTests.cs` testing 14 Japanese polysemous/homograph words across 28 contrasting contexts and same-sentence repeated occurrences through `WordOverlayApplicationService`.

## 4. Presentation & E2E Regression Tests

- [x] 4.1 Add `一時` (`いちじ`, `いっとき`, `ひととき`) furigana alignment regression tests in `tests/KotobaSenpai.Presentation.Wpf.Tests/FuriganaSettingsTests.cs`.
- [x] 4.2 Update `PitchAccentEndToEndIntegrationTests` to verify `"今日はいい天気だ。"` (no `はいい`) and `"彼の為に頑張る。"` (no `彼の`) alongside the 14 homograph E2E pairs.

## 5. Verification

- [x] 5.1 Run `openspec validate "prevent-particle-reading-override-and-test-homographs"` and execute Core, Architecture, PitchAccent E2E + LLM prompt, and FuriganaSettings test suites with 0 failures and 0 skips.
