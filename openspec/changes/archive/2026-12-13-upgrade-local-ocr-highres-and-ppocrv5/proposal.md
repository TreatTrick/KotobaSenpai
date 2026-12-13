## Why

Even with local false-positive filtering in place, `KotobaSenpai`'s offline/first-preview OCR accuracy is bounded by two structural bottlenecks in `meikiocr`: (1) full-frame detection shrinks 1080p/1440p/4K windows down into `960×544`, blurring small dialogue text before detection and recognition even begin, and (2) `meiki.text.rec` treats recognition as context-free per-character detection on `32px`-tall crops, causing frequent confusions on visually similar kanji, stylized/glowing game fonts, and faint semi-transparent text boxes. Adding two-stage high-resolution cluster re-detection, adaptive image enhancement retry, and an optional `PP-OCRv5-rec` ONNX fallback with DP character-box alignment boosts offline recognition accuracy substantially without introducing `OneOCR` DLL/permission/licensing hazards or `MangaOCR`'s ~400 MB footprint.

## What Changes

- **Two-stage high-resolution cluster re-detection (`MeikiClusterRefiner`)**: When full-frame detection downscales a large window (`min(960f / width, 544f / height) < 0.75f`, i.e., > 1280×720) and pass-1 locates horizontal boxes, merge spatially proximate boxes into up to 3 padded text-cluster regions (`clusterArea < 0.50f * frameArea` and `clusterScale >= fullScale * 1.25f`), crop from the original high-resolution frame, run pass-2 `Detect`, offset/merge refined boxes (`IoU > 0.5f` deduplication), and sort top-to-bottom.
- **Adaptive image enhancement retry (`MeikiLineEnhancementRetry`)**: For lines surviving recognition with low confidence (`meanConf < 0.80f || minConf < 0.65f`, capped at 6 lines/frame), generate two lightweight managed pixel-enhanced crops from the high-resolution source—(1) `P2..P98` percentile contrast stretch + mild 3×3 unsharp mask (`amount = 0.6f`) and (2) contrast stretch + luminance inversion (`255 - c`)—run one batched `meiki.text.rec` pass, and replace the line only when confidence improves strictly (`+0.05f` mean, `minConf` non-decreasing, `>= 60%` char count retained).
- **Optional `PP-OCRv5-rec` ONNX fallback & DP character-box alignment (`PpOcrV5LineRecognizer` + `OcrCharacterBoxAligner`)**:
  - Load optional `ppocrv5_mobile_rec.onnx` (~16 MB, Apache-2.0) and `ppocrv5_dict.txt` from the resolved model directory (`KOTOBA_MEIKIOCR_MODEL_DIR` or `Models/`). When absent, log one informational notice and gracefully disable fallback without throwing `OcrModelMissing`.
  - For lines remaining uncertain after enhancement retry (`minConf < 0.72f || meanConf < 0.85f`, capped at 6 lines/frame), resize the high-res line crop to height `48px` (width clamped to `[48, 1920]`, BGR `[-1.0, 1.0]` normalization) and run `PP-OCRv5-rec` with greedy CTC decoding.
  - Accept the fallback text only when confidence and length sanity gates pass, then dynamically align `PP-OCRv5` characters back onto `meikiocr`'s pixel boxes (`OcrCharacterBoxAligner`: match/substitute reuses original box, delete drops extra box, insert interpolates non-zero box between neighbors), emitting standard `MeikiLine` / `MeikiChar` values.
  - Document `PP-OCRv5` provenance and Apache-2.0 license in `Models/README.md` and `THIRD-PARTY-NOTICES`, and include optional bundling support in `scripts/Build-Installer.ps1`.

### Explicit Non-Goals
- No `OneOCR` (`oneocr.dll` / `WindowsApps` private binary probing) and no `MangaOCR` (~400 MB ONNX).
- No cloud VLM / multimodal LLM changes (covered separately).
- No changes to `KotobaSenpai.Core` contracts (`OcrWord`/`OcrLine`), `WordGroupingService`, `PhraseAnalysisOrchestrator`, or WPF overlay rendering.
- No vertical text recognition changes (remains Phase 2).

## Capabilities

### New Capabilities
<!-- None: all enhancements stay encapsulated inside the meikiocr-ocr Windows adapter capability. -->

### Modified Capabilities
- `meikiocr-ocr`: Add two-stage high-resolution cluster re-detection, adaptive image enhancement retry for low-confidence lines, and optional `PP-OCRv5-rec` (`48px` BGR CTC) ONNX fallback recognition with dynamic-programming character-box alignment.

## Impact

- Affected production code:
  - `src/KotobaSenpai.Platform.Windows/Ocr/MeikiOcr/MeikiClusterRefiner.cs` (new)
  - `src/KotobaSenpai.Platform.Windows/Ocr/MeikiOcr/MeikiLineEnhancementRetry.cs` (new)
  - `src/KotobaSenpai.Platform.Windows/Ocr/MeikiOcr/PpOcrV5LineRecognizer.cs` (new)
  - `src/KotobaSenpai.Platform.Windows/Ocr/MeikiOcr/OcrCharacterBoxAligner.cs` (new)
  - `src/KotobaSenpai.Platform.Windows/Ocr/MeikiOcr/MeikiOcrEngine.cs`
  - `src/KotobaSenpai.Platform.Windows/Ocr/MeikiOcr/MeikiOcrInferenceSession.cs`
  - `src/KotobaSenpai.Platform.Windows/Ocr/MeikiOcr/MeikiOcrPreprocessor.cs`
- Affected packaging & docs:
  - `src/KotobaSenpai.Platform.Windows/Models/README.md`
  - `THIRD-PARTY-NOTICES`
  - `scripts/Build-Installer.ps1`
  - `scripts/Prepare-PpOcrV5.ps1` (new: pinned download + SHA-256 verification of the optional assets)
  - `docs/ci.md`
- Affected tests:
  - `tests/KotobaSenpai.Platform.Windows.Tests/MeikiClusterRefinerTests.cs` (new)
  - `tests/KotobaSenpai.Platform.Windows.Tests/MeikiLineEnhancementRetryTests.cs` (new)
  - `tests/KotobaSenpai.Platform.Windows.Tests/PpOcrV5LineRecognizerTests.cs` (new)
  - `tests/KotobaSenpai.Platform.Windows.Tests/OcrCharacterBoxAlignerTests.cs` (new)
  - `tests/KotobaSenpai.Platform.Windows.Tests/MeikiOcrEngineTests.cs`
