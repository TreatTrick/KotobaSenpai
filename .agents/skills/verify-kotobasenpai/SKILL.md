---
name: verify-kotobasenpai
description: Verify KotobaSenpai UI layout, theme, culture, and CLI behavior using the isolated Tier 1 runtime verification harness.
---

# Verify KotobaSenpai

Tier 1 runtime verification runs presentation scenarios and CLI contract checks against isolated temporary `LOCALAPPDATA` directories so `%LOCALAPPDATA%\KotobaSenpai` is never modified. Non-interactive `ui` scenarios run on a temporary hidden Windows desktop by default (pass `-VisibleDesktop` to observe windows on the active desktop).

## Launch

Run commands from the repository root in Windows PowerShell 5.1 or PowerShell 7 (`pwsh`):

```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\Invoke-Verify.ps1 doctor
```

Pass `-Build` on `list` or `ui` when `KotobaSenpai.App.Tests.exe` is missing or older than `src/`.

## Doctor

Check SDK availability, binary freshness, offline asset presence, and orphaned `KotobaSenpai.App.Tests` processes (read-only):

```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\Invoke-Verify.ps1 doctor
```

Optional offline assets (`UniDic`, `JMdict`, `PitchAccent DB`, `MeikiOCR`, `PP-OCRv5`, `PitchAccent ONNX`, `VOICEVOX Nemo`, `NDLOCR-Lite`) are reported as `Present`, `Partial`, or `Missing`. Missing assets do not block `ui` scenarios or non-asset unit tests; they are required for `cli` publish unless you pass an existing `-PublishDirectory`.

## Drive

1. List authoritative desktop scenarios:

```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\Invoke-Verify.ps1 list
```

2. Run a single scenario with explicit theme, culture, and output directory:

```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\Invoke-Verify.ps1 ui -Scenario anki-settings -Theme Dark -Culture en -OutDir artifacts/verify/anki-dark-en
powershell -ExecutionPolicy Bypass -File .\scripts\Invoke-Verify.ps1 ui -Scenario anki-settings -Theme Light -Culture zh-CN -OutDir artifacts/verify/anki-light-zh
```

3. Run all non-interactive scenarios (`native-shortcuts` and `support-activation` are skipped by default; pass `-IncludeInteractive` only when running on an interactive desktop):

```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\Invoke-Verify.ps1 ui -Scenario all -Theme Dark -Culture en
```

4. Run the published Agent CLI contract check (publishes to a temp directory unless `-PublishDirectory` is supplied):

```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\Invoke-Verify.ps1 cli
```

5. Run the non-interactive automated test suite:

```powershell
dotnet test tests/KotobaSenpai.App.Tests/KotobaSenpai.App.Tests.csproj -c Release --filter "Category!=InteractiveDesktop" --nologo
```

## Evidence

Each `ui` run writes artifacts to `-OutDir` (default `artifacts/verify/<yyyyMMdd-HHmmss>`):

- `<name>.png`: Rendered bitmap of the visual under test.
- `<name>.layout.json`: `{ scenario, name, theme, culture, width, height, dpi, clippedElements, zeroSizeInteractiveElements }`.

Inspect both the PNG (for visual alignment, contrast, truncation, and localization) and `.layout.json` (for `clippedElements` and `zeroSizeInteractiveElements` entries).

## Cleanup

`scripts/Invoke-Verify.ps1` deletes its temporary `LOCALAPPDATA` (`kotoba-verify-*`) and temporary publish (`kotoba-verify-pub-*`) directories in `finally` blocks, kills only its own timed-out child PID tree, and preserves `-OutDir` artifacts for inspection. Remove old `artifacts/verify/*` folders manually when no longer needed.

## Helpers

- `scripts/Invoke-Verify.ps1`: PS 5.1 / pwsh 7 verification entrypoint (`doctor`, `list`, `ui`, `cli`).
- `tests/KotobaSenpai.App.Tests/DesktopPresentationFixture.cs`: Authoritative `SupportedScenarios`, env var overrides (`KOTOBA_VERIFY_OUT`, `KOTOBA_VERIFY_THEME`, `KOTOBA_VERIFY_CULTURE`, `KOTOBA_DESKTOP_SCENARIO=list`), and `SavePreview` PNG + `.layout.json` output.
- `tests/KotobaSenpai.App.Tests/DesktopScenarioRunner.cs`: Isolated scenario process runner that strips verify env vars from child xUnit tests.
- `tests/Check-AgentCli.ps1`: Published `KotobaSenpai.Cli.exe` capability, standalone, and validation contract checks.

## Feature Map

See [features/README.md](features/README.md) for the 5 grounded feature verification guides.
