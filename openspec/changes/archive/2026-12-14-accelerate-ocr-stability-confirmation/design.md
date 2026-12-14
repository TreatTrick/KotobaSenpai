## Context

Real diagnostic captures from visual-novel playback (`1782×1128` recognition crop) revealed why local OCR confirmation takes 1.0–3.7 s before any LLM request begins:
- A `28×53` px (`941` pixels, `0.047%` of the frame) blinking end-of-dialogue cursor icon causes bit-exact `SequenceEqual` in `OcrFrameCache` to miss on almost every poll (`0%` hit rate), forcing full CPU ONNX OCR (`~300–450 ms`) per sample.
- The cursor icon sits next to the last line and causes trailing OCR jitter (`36 → 34 → 35 → 34 → 36` characters), repeatedly resetting `StableWindowWordRecognizer`'s `600 ms` timer and forcing 9–13 OCR runs per dialogue line.
- With `SampleInterval = 200 ms` and ~300 ms per uncached CPU OCR, each cycle takes ~500 ms (`< 600 ms`), pushing even clean static lines to two cycles (`~1,000 ms`).
- `AutoRecognitionController` keeps its pre-typewriter trigger frame as `_baseline`, so once `StableWindowWordRecognizer` settles and `onChange` returns, the next 300 ms poll still sees pixel differences from the finished dialogue and triggers a redundant second 3-sample OCR run.

Core stays completely free of platform capture types (`KotobaSenpai.Architecture.Tests`), while `KotobaSenpai.App` composes `KotobaSenpai.Platform.Windows` adapters without `InternalsVisibleTo`.

## Goals / Non-Goals

**Goals:**
- Reuse cached `MeikiLine[]` across localized blinking cursor icons and background micro-jitter without delaying or dropping genuine single-character typewriter completions.
- Cut local OCR stabilization latency on typical static/blinking dialogue from `1.0–3.7 s` down to `~0.4–0.7 s`.
- Eliminate the redundant post-stabilization OCR cycle in `AutoRecognitionController` without performing an extra WGC capture.

**Non-Goals:**
- Changing ONNX execution providers (DirectML remains disabled per `KotobaSenpai.Platform.Windows.csproj`), detection/recognition thresholds, or LLM streaming/prompts.
- Adding a hard wall-clock timeout that forwards partially typed sentences to the LLM.
- Altering `AutoRecognitionSettings` polling interval defaults (`300 ms` / min `100 ms`) or pixel difference threshold (`0.01`).

## Decisions

### Decision 1: Micro-Jitter-Tolerant `OcrFrameCache` with Static-vs-Oscillating Discrimination
Keep `frame.Bgra32.Span.SequenceEqual(entry.Bgra32)` as Fast Path 1 (~0.5 ms SIMD) so completely unchanged frames pay zero per-pixel inspection cost and clear any pending micro-change state.

When `SequenceEqual` fails on matching `(Handle, Crop, Width, Height)` inside `Lifetime` (`2 s`), run a single-pass BGRA scan (ignoring alpha) against `entry.Bgra32` with per-channel tolerance `ChannelDeltaThreshold = 8` (`max(|ΔB|, |ΔG|, |ΔR|) > 8` marks a changed pixel), accumulating `changedPixels` and `(minX, minY, maxX, maxY)` bounds with **immediate early-exit** as soon as any threshold fails:
- `changedPixels / totalPixels <= 0.002` (`0.2%`)
- `diffBoxWidth <= Math.Max(96, (int)(width * 0.06))`
- `diffBoxHeight <= Math.Max(96, (int)(height * 0.08))`
- `diffBoxArea / totalPixels <= 0.005` (`0.5%`)

Notice that on tiny synthetic frames (such as `2×2` unit-test frames), changing even 1 pixel is `25% > 0.2%`, preserving exact-pixel miss behavior automatically.

**Distinguishing blinking icons from single-character typewriter completion:**
A newly typed Japanese character (`~36×36` to `60×62` px, `~0.02–0.1%` pixels) fits inside the same single-frame micro-box as a blinking wait cursor (`28×53` px, `0.047%`). Unconditionally hitting on any `< 0.2%` diff would risk returning stale OCR without the final character of a line. Instead, `OcrFrameCache` keeps only lightweight diff-box patch slices (`<= 0.5%` of frame bytes, typically 6–30 KB—never a second multi-MB frame buffer):
- `_pendingMicro`: `(ScreenRect DiffBox, byte[] PatchBgra32)` captured on the first unseen micro-localized diff against `_entry`.
- `_alternatePhase`: optional `(ScreenRect DiffBox, byte[] PatchBgra32)` holding the previous `_entry`'s patch for that `DiffBox` after a verified micro-change miss replaces `_entry`.

On a micro-localized diff `D = (diffBox, changedPixels)` against `_entry`:
1. If `_alternatePhase` exists, `diffBox` lies within `_alternatePhase.DiffBox`, and `current` pixels inside `_alternatePhase.DiffBox` match `_alternatePhase.PatchBgra32` within `ChannelDeltaThreshold` → **HIT** (a 2-state ON/OFF blinking cursor toggled back to its previously recognized alternate phase; return `_entry.Lines`).
2. Else if `_pendingMicro` is `null` → capture `current`'s patch for `diffBox` into `_pendingMicro` and return **HIT** (defers OCR by one poll = `100 ms`).
3. Else (`_pendingMicro` is populated): compute `unionBox = Union(_pendingMicro.DiffBox, diffBox)`. If `unionBox` still satisfies the micro-box width/height/area bounds AND `current` pixels inside `_pendingMicro.DiffBox` **differ** from `_pendingMicro.PatchBgra32` beyond `ChannelDeltaThreshold` → **confirmed in-place animation** (continuous pulsing/rotating icon); update `_pendingMicro` to `current`'s patch for `unionBox` and return **HIT** (`_entry.Lines`).
4. Otherwise (`current` matches `_pendingMicro.PatchBgra32` statically, indicating a permanently settled final character, OR `unionBox` exceeded micro-box bounds, indicating a second typed character or broader change) → return **MISS** to execute one fresh ONNX OCR.

When `Remember(...)` stores a new `_entry` after a micro-change miss (same handle, crop, and dimensions where the prior `_entry` differed within micro-box limits), retain the prior `_entry`'s patch for that `diffBox` as `_alternatePhase` so slow 2-state ON/OFF blinking cursors hit cache on future toggles. On any non-micro miss, expiry (`> 2 s`), or `Clear()`, release `_entry`, `_pendingMicro`, and `_alternatePhase` immediately.

**Alternative considered:** Simply ignoring diffs `< 0.2%` without static-vs-oscillating verification would fail whenever a single character appears at the end of a slow typewriter line. Tracking diff-box patches avoids storing a second full frame while adding only 100 ms confirmation cost for a single final character.

### Decision 2: Shorten `StableWindowWordRecognizer` Confirmation Window & Sampling Interval
In `src/KotobaSenpai.Core/Ocr/StableWindowWordRecognizer.cs`:
- Change `SampleInterval` from `200 ms` to `100 ms`.
- Change `ConfirmationWindow` from `600 ms` to `350 ms`.

**Rationale:** Once `OcrFrameCache` eliminates repeated ONNX calls on static and blinking-cursor frames, each confirmation poll takes ~1–5 ms instead of 300–450 ms, completing 4 polls in `~400 ms` (`>= 350 ms`). Even if one poll executes CPU ONNX (`~300 ms`), `100 ms + 300 ms = 400 ms >= 350 ms`, avoiding the previous `500 ms < 600 ms` rounding trap that doubled confirmation to `1,000 ms`. Four polls across `350 ms` also guarantee `_pendingMicro` receives at least one follow-up observation to verify whether a trailing micro-change is a static new character or an oscillating cursor. All existing invariants remain: `changedAt` resets on text change, the final sample's geometry is returned, no wall-clock timeout cuts off active typewriters, and cancellation aborts cleanly.

**Alternative considered:** Reducing `ConfirmationWindow` below `300 ms` increases sensitivity to slower inter-character typewriter pauses (`~250 ms/char`). `350 ms / 100 ms` balances latency against typewriter safety.

### Decision 3: Synchronize `AutoRecognitionController` Baseline to Post-Stabilization Frame
Add a public thread-safe scoped carrier `LatestRecognizedFrame : IDisposable` in `KotobaSenpai.Platform.Windows.Capture` (public because `KotobaSenpai.App` composes `Platform.Windows` adapters without `InternalsVisibleTo`, keeping `KotobaSenpai.Core` unpolluted by `CapturedFrame` or Windows types):
- Stores `Snapshot(long Sequence, nint Handle, ScreenRect? Crop, int ClientWidth, int ClientHeight, CapturedFrame Frame)` with monotonic `Sequence`, `CurrentSequence`, `Current`, `Record(...)`, `Clear()`, and `Dispose() => Clear()`.
- `MeikiOcrWordRecognizer` takes an optional `LatestRecognizedFrame? latestRecognizedFrame = null`, calls `Record(target.Handle, crop, frameWidth, frameHeight, frame)` whenever a recognition succeeds (both cache-hit and fresh-OCR paths), and calls `Clear()` in `Dispose()`.
- `AutoRecognitionController` takes an optional `LatestRecognizedFrame? latestRecognizedFrame = null`:
  - Captures `sequenceBefore = _latestRecognizedFrame?.CurrentSequence ?? 0` before invoking `await onChange(cancellationToken)`.
  - After `onChange` returns normally (without throwing, cancelling, or `Stop()`/`ClearBaseline()`), reads `confirmed = _latestRecognizedFrame?.Current`.
  - If `confirmed is not null && confirmed.Sequence > sequenceBefore` and matches the current `snapshot.Handle`, resolved `CropRegion.Resolve(region, snapshot.Bounds.Width, snapshot.Bounds.Height)`, `snapshot.Bounds.Width`, `snapshot.Bounds.Height`, `frame.Width`, `frame.Height`, and `frame.CaptureGeneration`, updates `_baseline` under `_gate` (guarded by `_cancellation?.Token == cancellationToken && !cancellationToken.IsCancellationRequested`) to `confirmed.Frame`.
- `PlatformAdapterRegistration.AddWindowsPlatformAdapters` registers `services.AddScoped<LatestRecognizedFrame>()` and wires it into both `MeikiOcrWordRecognizer` and `AutoRecognitionController`.

**Alternatives considered:**
- Adding a synchronous callback event directly on `WordOverlayApplicationService` would require exposing platform `CapturedFrame` through Core or leaking pixel abstractions into domain interfaces. A scoped carrier inside `Platform.Windows` keeps Core pure and preserves backward compatibility for existing tests (`= null` optional parameters).
- Calling `_capture.CaptureAsync` again after `onChange` would introduce extra D3D11/WGC capture overhead and a race window where post-stabilization player clicks could be swallowed into `_baseline`. Reusing the exact frame confirmed by `StableWindowWordRecognizer` avoids both issues.

## Risks / Trade-offs

- **[Risk] A very fast 1-character click advance inside a micro-box is delayed by 100 ms before `_pendingMicro` misses** → **Mitigation:** `100 ms` is negligible compared to the `1.0–3.7 s` saved on every blinking-cursor dialogue; on the second poll (`+100 ms`), the static character matches `_pendingMicro` and immediately runs fresh ONNX OCR.
- **[Risk] Subtle UI hover highlights or translucent vignette gradients near small text exceed `ChannelDeltaThreshold = 8` globally** → **Mitigation:** Early-exit aborts the micro-check as soon as `changedPixels > 0.2%` or `diffBox` exceeds bounds, falling back immediately to normal OCR without stalling.
- **[Risk] A target window pauses, resizes, or changes crop region while `onChange` is running, risking a stale `_baseline`** → **Mitigation:** `AutoRecognitionController` verifies `Sequence > sequenceBefore` plus exact match on `Handle`, resolved `Crop`, client dimensions, frame dimensions, `CaptureGeneration`, and active `_cancellation` token before updating `_baseline`.
- **[Risk] Existing unit tests depend on `600 ms / 200 ms` tick counts in `StableWindowWordRecognizerTests`** → **Mitigation:** Update `StableWindowWordRecognizerTests` alongside the constant change while keeping all invariants (`5` polls vs `4` polls on `ManualClock`) explicitly tested.
