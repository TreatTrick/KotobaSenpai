## Why

KotobaSenpai's local `meikiocr` pipeline currently runs recognition on every detected region above `detThreshold = 0.7f` with a permissive `recThreshold = 0.2f`, zero pixel-level texture/stroke validation, and no line-level or linguistic authenticity checks. As a result, flat backgrounds, gradients, UI borders, and bokeh textures occasionally trigger false-positive "ghost lines" that surface as fake furigana/underlines on screen and pollute downstream tokenization and cloud LLM analysis. Adding three purely local, zero-network false-positive rejection gates cuts background hallucinations dramatically before any overlay rendering or LLM request occurs.

## What Changes

- **Pixel-level text-presence pre-check (`MeikiTextPresenceGate`)**: Inspect each raw detected horizontal box in `bgra32` frame memory before `MeikiOcrPreprocessor.CreateRecognitionBatch` across three orthogonal signals—edge gradient energy, local contrast / Otsu bimodal foreground-background separation, and stroke zero-crossing rate (with a narrow/single-character safeguard)—and discard blank, gradient, or single-line UI border boxes before running `meiki.text.rec`.
- **Tiered confidence gating and Core confidence propagation**:
  - Raise `MeikiOcrEngine.RunOcr` default `detThreshold` from `0.7f` to `0.75f` while keeping `recThreshold = 0.2f` permissive for thin strokes.
  - Preserve unscaled `RawConf` on `MeikiChar.Conf` in `MeikiOcrResultDecoder.Decode` while applying `punctuationConfFactor` only to NMS ranking.
  - Add `MeikiLineConfidenceGate` after `Decode` and before `MeikiRubyTextFilter.RemoveRubyAnnotations` to reject low-confidence ghost lines (`meanConf < 0.55f` or `maxConf < 0.68f`), isolated low-confidence 1–2 char fragments, and low-confidence malformed-aspect-ratio boxes (exempting naturally thin/wide Japanese glyphs).
  - Propagate character confidence to `OcrWord.Confidence` (backward-compatible default `1.0f`) and expose `OcrLine.MeanConfidence`, `MinConfidence`, and `MaxConfidence`, plus log line confidence in `MeikiOcrWordRecognizer.DumpDiagnostics`.
- **Local linguistic and spatial authenticity scoring (`OcrLineAuthenticityFilter`)**:
  - Expose `Token.IsUnknown` (default `false`, populated from `MeCabNodeStat.Unk` in `UniDicTokenizer`).
  - Add `IOcrLineAuthenticityFilter` and `OcrLineAuthenticityFilter` in `KotobaSenpai.Core.Workflow` (Layer 7) to bypass high-confidence lines (`MeanConfidence >= 0.78f`) as spatial anchors and score medium/low-confidence lines using UniDic OOV rate, batch JMdict lexical coverage (`IBatchDictionaryLookup`), Japanese script distribution, and spatial/height isolation against anchor lines (zero penalty when no anchors exist).
  - Wire `IOcrLineAuthenticityFilter` optionally via `WordOverlayWorkflowOptions` inside `WordOverlayApplicationService.RecognizeCoreAsync` before frame deduplication, `WordGroupingService`, and `PhraseAnalysisOrchestrator`, and register it in `CoreDomainRegistration`.

### Explicit Non-Goals
- No ONNX model swaps and no `OneOCR`, `MangaOCR`, or VLM multimodal integration.
- No changes to the existing left-context crop expansion policy in `MeikiOcrPreprocessor.cs` or to `OcrTextNormalizer.RemoveStrayLineSeparators`.
- No changes to LLM request payloads, `PhraseGroupSchema`, overlay rendering, or vertical text support.

## Capabilities

### New Capabilities
- `ocr-authenticity-filtering`: Local linguistic (UniDic OOV + JMdict lexical coverage + script distribution) and spatial authenticity filtering of medium/low-confidence OCR lines prior to frame deduplication, word grouping, and LLM analysis.

### Modified Capabilities
- `meikiocr-ocr`: Add pixel-level text-presence pre-check before recognition inference, raise default detection threshold to `0.75f`, preserve raw character confidence separately from punctuation NMS scaling, add line-level aggregate confidence and fragment/aspect-ratio gating before ruby filtering, and propagate confidence to `OcrWord` and `OcrLine`.
- `japanese-tokenizer`: Expose `Token.IsUnknown` (default `false`) mapped from `MeCabNodeStat.Unk` in `UniDicTokenizer`.

## Impact

- Affected production code:
  - `src/KotobaSenpai.Platform.Windows/Ocr/MeikiOcr/MeikiTextPresenceGate.cs` (new)
  - `src/KotobaSenpai.Platform.Windows/Ocr/MeikiOcr/MeikiLineConfidenceGate.cs` (new)
  - `src/KotobaSenpai.Platform.Windows/Ocr/MeikiOcr/MeikiOcrEngine.cs`
  - `src/KotobaSenpai.Platform.Windows/Ocr/MeikiOcr/MeikiOcrResultDecoder.cs`
  - `src/KotobaSenpai.Platform.Windows/Ocr/MeikiOcrWordRecognizer.cs`
  - `src/KotobaSenpai.Core/Ocr/OcrWord.cs`
  - `src/KotobaSenpai.Core/Ocr/OcrLine.cs`
  - `src/KotobaSenpai.Core/Tokenization/Token.cs`
  - `src/KotobaSenpai.Platform.Windows/Japanese/UniDicTokenizer.cs`
  - `src/KotobaSenpai.Core/Workflow/IOcrLineAuthenticityFilter.cs` (new)
  - `src/KotobaSenpai.Core/Workflow/OcrLineAuthenticityFilter.cs` (new)
  - `src/KotobaSenpai.Core/Workflow/WordOverlayWorkflowOptions.cs`
  - `src/KotobaSenpai.Core/Workflow/WordOverlayApplicationService.cs`
  - `src/KotobaSenpai.App/Composition/CoreDomainRegistration.cs`
- Affected tests:
  - `tests/KotobaSenpai.Platform.Windows.Tests/MeikiTextPresenceGateTests.cs` (new)
  - `tests/KotobaSenpai.Platform.Windows.Tests/MeikiLineConfidenceGateTests.cs` (new)
  - `tests/KotobaSenpai.Platform.Windows.Tests/MeikiOcrEngineTests.cs`
  - `tests/KotobaSenpai.Platform.Windows.Tests/UniDicTokenizerTests.cs`
  - `tests/KotobaSenpai.Core.Tests/Workflow/OcrLineAuthenticityFilterTests.cs` (new)
  - `tests/KotobaSenpai.Core.Tests/Workflow/WindowWordOverlayTests.cs`
  - `tests/KotobaSenpai.Architecture.Tests/CoreSliceArchitectureTests.cs` (verified unchanged/passing) and `tests/KotobaSenpai.App.Tests/CompositionRootTests.cs`
