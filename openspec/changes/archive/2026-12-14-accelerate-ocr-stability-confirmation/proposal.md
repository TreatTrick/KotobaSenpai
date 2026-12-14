## Why

Diagnostic logs from visual-novel playback (`1782×1128` crop) show that local OCR stabilization consumes 1.0–3.7 s before any LLM request starts. A tiny `28×53` px (`0.047%` of pixels) blinking click-to-continue icon at the end of a line breaks bit-exact `SequenceEqual` caching in `OcrFrameCache` (`0%` hit rate), causes trailing OCR character counts to jitter (`36 → 34 → 35 → 34 → 36`), repeatedly resets `StableWindowWordRecognizer`'s `600 ms` window (running 9–13 full CPU ONNX OCR passes), and rounds `600 ms` up to `~1000 ms` due to `200 ms` polling + `300 ms` OCR cycles. Afterward, `AutoRecognitionController` still holds its pre-typewriter trigger frame as `_baseline`, causing a redundant second 3-sample OCR cycle ~1 s after every completed stabilization.

## What Changes

- Upgrade `OcrFrameCache` (`meikiocr-ocr`) from bit-exact-only matching to micro-jitter-tolerant pixel-similarity reuse with static-vs-oscillating verification so localized blinking icons reuse cached OCR lines without missing single-character typewriter advances.
- Shorten `StableWindowWordRecognizer` (`auto-recognition`) from `600 ms` / `200 ms` polling to `350 ms` / `100 ms` polling (`~400 ms` confirmation on cached frames, ~0.4–0.7 s total OCR and stabilization).
- Synchronize `AutoRecognitionController`'s comparison baseline (`auto-recognition`) to the exact post-stabilization frame confirmed during `onChange` via a scoped `LatestRecognizedFrame` carrier, eliminating the redundant post-stabilization OCR cycle.

## Capabilities

### New Capabilities

_(None)_

### Modified Capabilities

- `meikiocr-ocr`: Expand frame cache deduplication from bit-exact matching to localized micro-jitter tolerance with static-vs-oscillating verification.
- `auto-recognition`: Shorten OCR text stability confirmation to `350 ms` at `100 ms` polling intervals, and synchronize the pixel-difference baseline to the post-stabilization recognized frame after `onChange` completes normally.

## Impact

- `src/KotobaSenpai.Platform.Windows/Ocr/OcrFrameCache.cs`
- `src/KotobaSenpai.Platform.Windows/Ocr/MeikiOcrWordRecognizer.cs`
- `src/KotobaSenpai.Platform.Windows/Capture/LatestRecognizedFrame.cs` (new)
- `src/KotobaSenpai.Platform.Windows/AutoRecognition/AutoRecognitionController.cs`
- `src/KotobaSenpai.Core/Ocr/StableWindowWordRecognizer.cs`
- `src/KotobaSenpai.App/Composition/PlatformAdapterRegistration.cs`
- Unit tests in `tests/KotobaSenpai.Core.Tests/` and `tests/KotobaSenpai.Platform.Windows.Tests/`

## Non-Goals

- No changes to ONNX execution providers (DirectML remains disabled as documented in `KotobaSenpai.Platform.Windows.csproj`), OCR model thresholds, or LLM prompts/streaming.
- No forced timeout that submits unconfirmed partial typewriter sentences to the LLM.
- No changes to `AutoRecognitionSettings` polling interval defaults (`300 ms` / min `100 ms`) or pixel difference threshold (`0.01`).
