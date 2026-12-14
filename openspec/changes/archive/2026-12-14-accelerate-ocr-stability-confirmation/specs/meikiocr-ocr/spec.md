## RENAMED Requirements

- FROM: `### Requirement: Deduplicate consecutive bit-identical frames during recognition`
- TO: `### Requirement: Deduplicate static and micro-jitter frames during recognition`

## MODIFIED Requirements

### Requirement: Deduplicate static and micro-jitter frames during recognition
`MeikiOcrWordRecognizer` SHALL retain a short-lived (2-second) cache of the latest captured frame (`Target.Handle`, resolved `CropRegion`, `Width`, `Height`, BGRA byte buffer, timestamp, and recognized `MeikiLine[]`). When a subsequent `RecognizeAsync` call within the cache window matches target handle, crop, and dimensions:
- If the BGRA pixels are bit-identical (`SequenceEqual`), the recognizer SHALL skip ONNX engine inference, clear any pending micro-change verification state, and reuse the cached lines immediately.
- If the pixel difference is strictly localized micro-jitter (changed BGR channels with `max(|ΔB|, |ΔG|, |ΔR|) > 8` affecting at most `0.2%` of total pixels within a bounding box at most `max(96, 6% of width)` × `max(96, 8% of height)` and covering at most `0.5%` of total frame area), the recognizer SHALL discriminate oscillating cursors/icons from newly settled single characters using only diff-box patch slices (`_pendingMicro` and optional `_alternatePhase`):
  - Oscillating in-place animations (either matching `_alternatePhase` across two-state ON/OFF toggles or changing pixels inside `_pendingMicro.DiffBox` while keeping the union box within micro-jitter bounds) SHALL continue reusing the cached lines without re-running ONNX OCR.
  - A static non-identical micro-change (pixels matching `_pendingMicro.PatchBgra32` on the subsequent poll, such as a newly settled single trailing character) or a micro-change whose union box grows beyond micro-jitter limits SHALL trigger a fresh ONNX OCR run, and `Remember` SHALL retain the prior entry's patch slice as `_alternatePhase` so subsequent cursor toggles hit cache.
- Any larger pixel change, target/crop/dimension mismatch, expired entry, or `Dispose()` SHALL drop cached buffers and execute full ONNX OCR as normal when recognizing a new frame.

#### Scenario: Static bit-identical frame skips redundant CPU ONNX runs
- **WHEN** `StableWindowWordRecognizer` polls an unchanged static window frame repeatedly inside the 2-second cache window
- **THEN** `MeikiOcrWordRecognizer` executes ONNX inference only on the first poll and reuses the bit-identical cached result via `SequenceEqual` on the remaining polls

#### Scenario: Continuous blinking cursor icon reuses cached OCR lines without re-running ONNX
- **WHEN** a consecutive frame differs only inside a localized blinking cursor region (`<= 0.2%` changed pixels within micro-box limits) and subsequent frames keep changing pixels in place inside that region
- **THEN** `OcrFrameCache` defers on `_pendingMicro`, confirms in-place oscillation on follow-up frames, and reuses the cached `MeikiLine[]` without invoking ONNX OCR

#### Scenario: Two-state on-off blinking cursor reuses cached OCR lines across toggles
- **WHEN** a blinking cursor toggles cleanly between two static visual states (`ON` and `OFF`) inside a localized micro-box
- **THEN** after recognizing at most both cursor phases once, `OcrFrameCache` stores the alternate phase patch in `_alternatePhase` and reuses cached `MeikiLine[]` on subsequent `ON ↔ OFF` toggles without running ONNX OCR

#### Scenario: Newly settled single trailing character triggers fresh ONNX OCR
- **WHEN** a single new character appears inside a localized micro-box (`<= 0.2%` pixels) and remains static on the following poll (`current` matches `_pendingMicro.PatchBgra32`)
- **THEN** `OcrFrameCache` detects a static non-oscillating change, returns a cache miss on the follow-up poll, and executes fresh ONNX OCR so the final character is never lost

#### Scenario: Multi-character typewriter or large frame change triggers fresh ONNX OCR immediately
- **WHEN** a frame changes more than `0.2%` of pixels or spans a bounding box exceeding micro-box limits (or the union with `_pendingMicro` exceeds micro-box limits)
- **THEN** `OcrFrameCache` exits early with a cache miss on that same poll, releases stale cached pixels, and executes full ONNX OCR

#### Scenario: Expired entry, mismatch, or disposal releases cached buffers
- **WHEN** the cached entry exceeds its 2-second lifetime, encounters a different handle, crop, or frame dimensions, or `MeikiOcrWordRecognizer.Dispose()` is called
- **THEN** `OcrFrameCache` clears `_entry`, `_pendingMicro`, and `_alternatePhase` immediately without retaining multi-megabyte frame buffers
