---
name: japanese-ocr-fixture-tests
description: Create Japanese text and ruby PNG fixtures for the Meiki OCR engine, then add and run Windows OCR regression tests that exercise the real ONNX models.
---

# Japanese OCR Fixture Tests

Use this skill when a Japanese OCR regression needs a reproducible image fixture and a test that starts at the Meiki OCR engine.

## Workflow

1. Inspect `tests/KotobaSenpai.Platform.Windows.Tests` for existing OCR fixtures, test conventions, and project copy rules. Keep the regression in the Windows test project when it depends on Meiki OCR or Windows imaging.
2. Write the Japanese sample and layout to a JSON scenario next to the fixture under `tests/KotobaSenpai.Platform.Windows.Tests/Fixtures`. Keep Japanese phrases as test data. Prefer a short, high-contrast scene that isolates the regression; include a real ruby reading when the bug concerns furigana.
3. Generate the PNG from the checked-in scenario with the helper below. Commit both the scenario and rendered image so contributors can reproduce and review the fixture.

   ```powershell
   pwsh -File .codex/skills/japanese-ocr-fixture-tests/scripts/render-ocr-fixture.ps1 `
     -ScenarioPath tests/KotobaSenpai.Platform.Windows.Tests/Fixtures/meikiocr-ruby-incremental.json `
     -OutputPath tests/KotobaSenpai.Platform.Windows.Tests/Fixtures/meikiocr-ruby-incremental.png
   ```

   The scenario uses pixel coordinates, a Japanese-capable font installed on Windows, a background/text color, and ordered text lines. Each optional ruby entry names its `base`, `reading`, and zero-based `occurrence`; the helper centers the reading over that base text. Check the generated PNG visually for clipped text, overlapping ruby, and adequate contrast before using it.
4. Build the test frames from the same fixture where practical. Reveal or mask rows in sequence to reproduce what changes between captures, then pass those frames through the actual recognizer and application service. Assert the recognized new sentence and the number/content of model requests so a cache regression fails observably. Add a `CopyToOutputDirectory` entry for each image fixture in the test project file.
5. Run the focused Windows test with `KOTOBA_MEIKIOCR_MODEL_DIR` set to a directory containing both `meiki.text.detect.v0.1.960x544.onnx` and `meiki.text.rec.v0.960x32.onnx`. The regression test returns early when those models are missing, so verify both files exist before treating a passing test command as real OCR coverage. Then run other directly affected Windows OCR tests.

   ```powershell
   $env:KOTOBA_MEIKIOCR_MODEL_DIR = (Resolve-Path src/KotobaSenpai.Platform.Windows/Models).Path
   dotnet test tests/KotobaSenpai.Platform.Windows.Tests/KotobaSenpai.Platform.Windows.Tests.csproj `
     --filter FullyQualifiedName~MeikiOcrRubyIncrementalTests
   ```

6. Keep test names, comments, logs, and assertion messages in English, following `AGENTS.md`. Japanese belongs in the sample text and OCR fixture. Report the fixture path, model directory used, and test result.

## Fixture scenario format

See `tests/KotobaSenpai.Platform.Windows.Tests/Fixtures/meikiocr-ruby-incremental.json` for a working scenario. Use `width`, `height`, `fontFamily`, `fontSize`, `rubyFontSize`, `backgroundColor`, `textColor`, `left`, `top`, and `lineSpacing` to define the canvas and default layout. A line can override `x`, `y`, or `textColor` and can include `ruby` entries:

```json
{
  "text": "駅前の喫茶店で待ち合わせた。",
  "ruby": [
    { "base": "駅前", "reading": "えきまえ", "occurrence": 0 }
  ]
}
```
