## 1. Two-Stage High-Resolution Cluster Refinement

- [x] 1.1 Implement `MeikiClusterRefiner` in `src/KotobaSenpai.Platform.Windows/Ocr/MeikiOcr/MeikiClusterRefiner.cs` with large-frame scale trigger (`fullScale < 0.75f`), spatial box clustering (`vertical gap <= 2.5 * medianHeight`, `horizontal gap <= 4.0 * medianHeight`), clamped margin padding (`max(24px, 1.5 * medianHeight)`), `MaxRefinedClusters = 3` / `clusterArea < 0.50f * frameArea` / `clusterScale >= fullScale * 1.25f` eligibility, coordinate offsetting, `IoU > 0.5f` deduplication, and top-to-bottom sorting.
- [x] 1.2 Integrate `MeikiClusterRefiner` into `MeikiOcrEngine.RunOcr` (`src/KotobaSenpai.Platform.Windows/Ocr/MeikiOcr/MeikiOcrEngine.cs`) and `MeikiOcrInferenceSession` (`src/KotobaSenpai.Platform.Windows/Ocr/MeikiOcr/MeikiOcrInferenceSession.cs`) to crop eligible clusters from the original high-resolution frame, run pass-2 `Detect`, and merge refined boxes before horizontal selection.

## 2. Adaptive Image Enhancement Retry

- [x] 2.1 Implement pure managed pixel enhancement helpers (`P2..P98` percentile contrast stretch + `amount = 0.6f` 3×3 unsharp mask, and contrast stretch + luminance inversion `255 - c`) and conservative selection rules (`meanConf >= originalMeanConf + 0.05f`, `minConf >= originalMinConf`, char retention `>= 60%`) in `src/KotobaSenpai.Platform.Windows/Ocr/MeikiOcr/MeikiLineEnhancementRetry.cs`.
- [x] 2.2 Wire `MeikiLineEnhancementRetry` into `MeikiOcrEngine.RunOcr` and `MeikiOcrPreprocessor` (`src/KotobaSenpai.Platform.Windows/Ocr/MeikiOcr/MeikiOcrPreprocessor.cs`) for uncertain lines (`meanConf < 0.80f || minConf < 0.65f`, capped at `MaxEnhancedLinesPerFrame = 6`) as a single batched `meiki.text.rec` inference pass.

## 3. Optional PP-OCRv5-rec ONNX Recognizer & CTC Decoder

- [x] 3.1 Implement `PpOcrV5LineRecognizer` in `src/KotobaSenpai.Platform.Windows/Ocr/MeikiOcr/PpOcrV5LineRecognizer.cs` to optionally open `ppocrv5_mobile_rec.onnx` and `ppocrv5_dict.txt` from the resolved model directory (logging and disabling fallback gracefully when missing without throwing `OcrModelMissing`), preprocess high-resolution crops into `[1, 3, 48, W]` BGR tensors normalized to `[-1.0, 1.0]`, run CPU ONNX inference honoring `OnnxRunCancellation`, and execute probability/logit auto-detected greedy CTC decoding.

## 4. DP Character-Box Aligner & Engine Orchestration

- [x] 4.1 Implement `OcrCharacterBoxAligner` in `src/KotobaSenpai.Platform.Windows/Ocr/MeikiOcr/OcrCharacterBoxAligner.cs` using dynamic-programming edit-distance alignment to map `PP-OCRv5` characters onto Meiki character boxes (preserving matched/substituted boxes, dropping deletions, and interpolating clamped non-zero monotonic boxes for insertions).
- [x] 4.2 Wire `PpOcrV5LineRecognizer` (disposed with `MeikiOcrEngine`) and `OcrCharacterBoxAligner` into `MeikiOcrEngine.RunOcr` for lines still uncertain after enhancement retry (`minConf < 0.72f || meanConf < 0.85f`, capped at `MaxFallbackLinesPerFrame = 6`), enforcing acceptance gates (`ppMeanConf >= 0.75f`, confidence margin, and `[0.5x, 1.8x]` length bounds) before `MeikiRubyTextFilter.RemoveRubyAnnotations`.

## 5. Documentation, Packaging & Unit/Integration Tests

- [x] 5.1 Update `src/KotobaSenpai.Platform.Windows/Models/README.md`, `THIRD-PARTY-NOTICES`, and `scripts/Build-Installer.ps1` to document optional `ppocrv5_mobile_rec.onnx` + `ppocrv5_dict.txt` placement, Apache-2.0 provenance, and installer bundling behavior.
- [x] 5.2 Add unit tests in `tests/KotobaSenpai.Platform.Windows.Tests/MeikiClusterRefinerTests.cs` covering small-frame skip, large-frame clustering and coordinate merge, `>= 50%` area skip, `MaxRefinedClusters = 3` cap, and `IoU > 0.5f` deduplication.
- [x] 5.3 Add unit tests in `tests/KotobaSenpai.Platform.Windows.Tests/MeikiLineEnhancementRetryTests.cs` covering contrast/unsharp and inverted pixel transforms, strict replacement acceptance, rejection of degraded/truncated variants, and zero-overhead skip on high-confidence lines.
- [x] 5.4 Add unit tests in `tests/KotobaSenpai.Platform.Windows.Tests/PpOcrV5LineRecognizerTests.cs`, `tests/KotobaSenpai.Platform.Windows.Tests/OcrCharacterBoxAlignerTests.cs`, and `tests/KotobaSenpai.Platform.Windows.Tests/MeikiOcrEngineTests.cs` covering missing-optional-model graceful disablement, BGR `[-1, 1]` tensor prep, greedy CTC decoding (logits and probabilities, `dict.Length + 1` vs `dict.Length + 2`), DP substitution/deletion/insertion box alignment with monotonic `X1`, and fallback gating thresholds.
- [x] 5.5 Add `scripts/Prepare-PpOcrV5.ps1` pinning the Apache-2.0 `PP-OCRv5` ONNX export and its character table by immutable revision plus SHA-256, cross-checking the table against the model's own `inference.yml`, and wire it into `scripts/Build-Installer.ps1` so installers bundle verified assets without committing the 16.5MB model.

## 6. Verification

- [x] 6.1 Run `dotnet test KotobaSenpai.slnx` across all test suites (`Core`, `Architecture`, `Platform.Windows`, `Presentation.Wpf`, `App`) and verify zero warnings, zero errors, and passing golden OCR fixtures both with and without optional `PP-OCRv5` assets present.
