## ADDED Requirements

### Requirement: Deduplicate consecutive bit-identical frames during recognition
`MeikiOcrWordRecognizer` SHALL retain a short-lived (2-second) cache of the latest captured frame (`Target.Handle`, resolved `CropRegion`, `Width`, `Height`, BGRA byte buffer, timestamp, and recognized `MeikiLine[]`). When a subsequent `RecognizeAsync` call captures a frame with matching target handle, crop, and dimensions whose BGRA pixels are bit-identical (`SequenceEqual`) within the cache window, the recognizer SHALL skip ONNX engine inference and reuse the cached lines immediately. Any pixel change or expired entry SHALL execute full ONNX OCR as normal.

#### Scenario: Static frame during stabilization skips redundant CPU ONNX runs
- **WHEN** `StableWindowWordRecognizer` polls an unchanged static window frame 4 times within 600 ms
- **THEN** `MeikiOcrWordRecognizer` executes ONNX inference only on the first poll and reuses the bit-identical cached result on the remaining 3 polls

#### Scenario: Any pixel difference triggers fresh ONNX OCR
- **WHEN** a consecutive frame changes even a single pixel (such as typewriter text advancing) or exceeds the cache window
- **THEN** `MeikiOcrWordRecognizer` executes full ONNX inference on the new frame and updates the cached entry
