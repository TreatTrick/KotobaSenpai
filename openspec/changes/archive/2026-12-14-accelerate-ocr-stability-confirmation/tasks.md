## 1. Micro-Jitter-Tolerant OCR Frame Cache

- [x] 1.1 Update `src/KotobaSenpai.Platform.Windows/Ocr/OcrFrameCache.cs` to add Fast Path 2 localized micro-change detection (single-pass BGR diff with `ChannelDeltaThreshold = 8`, early-exit limits `<= 0.2%` pixels and `<= max(96, 6%)` × `max(96, 8%)` / `0.5%` area) and lightweight diff-box patch state (`_pendingMicro`, `_alternatePhase`) so oscillating cursors hit cache while newly settled single characters miss on the follow-up poll, dropping all buffers on non-micro miss, expiry, or `Clear()`.
- [x] 1.2 Expand `tests/KotobaSenpai.Platform.Windows.Tests/OcrFrameCacheTests.cs` to cover continuous animated cursor reuse, two-state ON/OFF cursor toggles (`_alternatePhase`), newly settled single trailing character detection via `_pendingMicro`, immediate miss on large/multi-character changes, and buffer release on expiry/mismatch/`Clear()`.

## 2. Shortened Text Stability Confirmation Window

- [x] 2.1 Update `src/KotobaSenpai.Core/Ocr/StableWindowWordRecognizer.cs` to shorten `SampleInterval` to `100 ms` and `ConfirmationWindow` to `350 ms` while preserving all existing change-reset, final-geometry, no-forced-timeout, and cancellation invariants.
- [x] 2.2 Update `tests/KotobaSenpai.Core.Tests/Ocr/StableWindowWordRecognizerTests.cs` to match the `350 ms / 100 ms` cadence and verify typewriter completion waits, slow-typewriter non-timeout behavior, final-sample geometry retention, and cancellation.

## 3. Post-Stabilization Baseline Synchronization

- [x] 3.1 Add `src/KotobaSenpai.Platform.Windows/Capture/LatestRecognizedFrame.cs` (`public sealed class LatestRecognizedFrame : IDisposable`) storing thread-safe monotonic `Snapshot(Sequence, Handle, Crop, ClientWidth, ClientHeight, Frame)` records with `CurrentSequence`, `Current`, `Record`, `Clear`, and `Dispose`.
- [x] 3.2 Update `src/KotobaSenpai.Platform.Windows/Ocr/MeikiOcrWordRecognizer.cs` to accept optional `LatestRecognizedFrame?`, call `Record(...)` on successful recognition (both cache-hit and fresh-OCR paths), and call `Clear()` in `Dispose()`.
- [x] 3.3 Update `src/KotobaSenpai.Platform.Windows/AutoRecognition/AutoRecognitionController.cs` to accept optional `LatestRecognizedFrame?`, capture `CurrentSequence` before invoking `onChange`, and advance `_baseline` after normal `onChange` completion only when `Sequence` advanced and `Handle`, resolved `Crop`, client size, frame size, `CaptureGeneration`, and active cancellation token all match.
- [x] 3.4 Register `services.AddScoped<LatestRecognizedFrame>()` in `src/KotobaSenpai.App/Composition/PlatformAdapterRegistration.cs` and wire it into `MeikiOcrWordRecognizer` and `AutoRecognitionController`.
- [x] 3.5 Add unit tests in `tests/KotobaSenpai.Platform.Windows.Tests/AutoRecognitionControllerTests.cs` verifying post-stabilization baseline sync eliminates redundant second OCR triggers while cancelled/failed/stopped/incompatible runs never poison `_baseline`.

## 4. Verification

- [x] 4.1 Run `dotnet test KotobaSenpai.slnx` and confirm all test suites (including `KotobaSenpai.Architecture.Tests`) pass with zero failures or skipped tests.
- [x] 4.2 Review modified files against `AGENTS.md` (English comments, assertion messages, and test fixtures) and verify `KotobaSenpai.Core` remains free of platform capture dependencies.
