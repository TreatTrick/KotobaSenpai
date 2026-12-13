## 1. Pixel-Level Text-Presence Pre-Check

- [x] 1.1 Implement `MeikiTextPresenceGate` in `src/KotobaSenpai.Platform.Windows/Ocr/MeikiOcr/MeikiTextPresenceGate.cs` operating directly on `ReadOnlySpan<byte> bgra32`, frame dimensions, and raw `MeikiBox` coordinates with edge gradient energy, 256-bin luminance `P95 - P5` + Otsu between-class variance, and central-band zero-crossing rate (including the narrow/single-character `width <= 2.0 * height` horizontal-or-vertical safeguard).
- [x] 1.2 Integrate `MeikiTextPresenceGate` into `MeikiOcrEngine.RunOcr` (`src/KotobaSenpai.Platform.Windows/Ocr/MeikiOcr/MeikiOcrEngine.cs`) right after `SelectHorizontalBoxes` and before `MeikiOcrPreprocessor.CreateRecognitionBatch`, logging the filtered box count via `ILogger`.

## 2. Raw Confidence Preservation, Line Confidence Gate & Core Propagation

- [x] 2.1 Update `MeikiOcrResultDecoder.Decode` in `src/KotobaSenpai.Platform.Windows/Ocr/MeikiOcr/MeikiOcrResultDecoder.cs` to apply `punctuationConfFactor` only to the NMS ranking score while preserving the unscaled raw model confidence on `MeikiChar.Conf`.
- [x] 2.2 Implement `MeikiLineConfidenceGate` in `src/KotobaSenpai.Platform.Windows/Ocr/MeikiOcr/MeikiLineConfidenceGate.cs` to reject ghost lines (`meanConf < 0.55f` or `maxConf < 0.68f` over non-punctuation chars with punctuation-only fallback), isolated low-confidence 1–2 character fragments, and low-confidence malformed-aspect-ratio boxes (exempting thin/wide Japanese glyphs), and wire it in `MeikiOcrEngine.RunOcr` after `Decode` and before `MeikiRubyTextFilter.RemoveRubyAnnotations` with `detThreshold = 0.75f` and `recThreshold = 0.2f` defaults plus rejection logging.
- [x] 2.3 Add `Confidence` (`float confidence = 1.0f` with `[0, 1]` and non-`NaN` validation) to `OcrWord` (`src/KotobaSenpai.Core/Ocr/OcrWord.cs`) and `MeanConfidence`, `MinConfidence`, and `MaxConfidence` properties to `OcrLine` (`src/KotobaSenpai.Core/Ocr/OcrLine.cs`).
- [x] 2.4 Update `MeikiOcrWordRecognizer` (`src/KotobaSenpai.Platform.Windows/Ocr/MeikiOcrWordRecognizer.cs`) to propagate `Math.Clamp(charBox.Conf, 0f, 1f)` into `OcrWord` and record per-line `meanConf` and `minConf` in `DumpDiagnostics` (`ocr-{runId}.txt`).

## 3. Tokenizer Unknown Flag & Core Linguistic/Spatial Authenticity Filter

- [x] 3.1 Add `IsUnknown` (`bool isUnknown = false`) to `Token` (`src/KotobaSenpai.Core/Tokenization/Token.cs`) and map `node.Stat == MeCabNodeStat.Unk` in `UniDicTokenizer.Tokenize` (`src/KotobaSenpai.Platform.Windows/Japanese/UniDicTokenizer.cs`).
- [x] 3.2 Add `IOcrLineAuthenticityFilter` (`src/KotobaSenpai.Core/Workflow/IOcrLineAuthenticityFilter.cs`) and `OcrLineAuthenticityFilter` (`src/KotobaSenpai.Core/Workflow/OcrLineAuthenticityFilter.cs`) implementing high-confidence bypass (`MeanConfidence >= 0.78f` forming spatial anchors), single-pass frame-level `ITokenizer` + `IBatchDictionaryLookup` lexical coverage, Japanese script distribution scoring, and anchor-aware spatial isolation scoring (zero spatial penalty when no anchors exist).
- [x] 3.3 Add `IOcrLineAuthenticityFilter? LineAuthenticityFilter = null` to `WordOverlayWorkflowOptions` (`src/KotobaSenpai.Core/Workflow/WordOverlayWorkflowOptions.cs`), apply it in `WordOverlayApplicationService.RecognizeCoreAsync` (`src/KotobaSenpai.Core/Workflow/WordOverlayApplicationService.cs`) before deduplication, grouping, and LLM analysis, and register `IOcrLineAuthenticityFilter` -> `OcrLineAuthenticityFilter` in `CoreDomainRegistration` (`src/KotobaSenpai.App/Composition/CoreDomainRegistration.cs`).

## 4. Unit, Architecture, and Integration Tests

- [x] 4.1 Add unit tests in `tests/KotobaSenpai.Platform.Windows.Tests/MeikiTextPresenceGateTests.cs` covering blank, smooth gradient, low-contrast blur, horizontal UI divider line, valid multi-character Japanese text, and narrow single-character (`一` / `日`) cases.
- [x] 4.2 Add unit tests in `tests/KotobaSenpai.Platform.Windows.Tests/MeikiLineConfidenceGateTests.cs` and update `tests/KotobaSenpai.Platform.Windows.Tests/MeikiOcrEngineTests.cs` to verify raw confidence preservation across punctuation NMS, ghost-line rejection, short fragment/aspect-ratio filtering with glyph exemptions, `detThreshold = 0.75f` default, and `OcrWord.Confidence` / `OcrLine` aggregates.
- [x] 4.3 Update `tests/KotobaSenpai.Platform.Windows.Tests/UniDicTokenizerTests.cs` to verify `Token.IsUnknown` for known vs unknown tokens and default `false` on manual construction.
- [x] 4.4 Add unit and workflow tests in `tests/KotobaSenpai.Core.Tests/Workflow/OcrLineAuthenticityFilterTests.cs` and `tests/KotobaSenpai.Core.Tests/Workflow/WindowWordOverlayTests.cs` verifying high-confidence OOV bypass, low-confidence hallucination rejection, authentic Japanese line retention, anchor-free zero spatial penalty, and filtered lines being excluded before `WordGroupingService` and `PhraseAnalysisOrchestrator`.

## 5. Verification

- [x] 5.1 Run `dotnet test` across Core, Architecture (`CoreSliceArchitectureTests`), Platform.Windows, Presentation.Wpf, and App (`CompositionRootTests`) test suites and confirm zero errors and passing existing golden OCR fixtures (such as `meikiocr-leading-stroke.png`).
