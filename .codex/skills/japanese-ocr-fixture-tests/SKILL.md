---
name: japanese-ocr-fixture-tests
description: Create Japanese text and ruby PNG fixtures for the Meiki OCR engine, then add and run Windows OCR regression tests that exercise the real ONNX models.
---

# Japanese OCR Fixture Tests

Use this skill when a Japanese OCR regression needs a reproducible image fixture and a test exercising the Meiki ONNX models.

## Workflow

1. Inspect `tests/KotobaSenpai.Platform.Windows.Tests/Fixtures` for existing scenarios (such as `meikiocr-ruby-incremental.json`) and conventions. Keep the regression in `KotobaSenpai.Platform.Windows.Tests` when it depends on Meiki OCR or Windows imaging.
2. Author a short, high-contrast JSON scenario next to the fixture (including `ruby` entries when testing furigana) and render the PNG with:

   ```powershell
   pwsh -File .codex/skills/japanese-ocr-fixture-tests/scripts/render-ocr-fixture.ps1 `
     -ScenarioPath tests/KotobaSenpai.Platform.Windows.Tests/Fixtures/<name>.json `
     -OutputPath tests/KotobaSenpai.Platform.Windows.Tests/Fixtures/<name>.png
   ```

   Visually inspect the rendered PNG for clipped text, overlapping ruby, and contrast, and commit both `.json` and `.png`.
3. Add a `CopyToOutputDirectory` entry for each image fixture in `tests/KotobaSenpai.Platform.Windows.Tests/KotobaSenpai.Platform.Windows.Tests.csproj`, build test frames from the fixture (e.g., masking/revealing rows), and assert both recognized text and model request count/content.
4. Run the test with `KOTOBA_MEIKIOCR_MODEL_DIR` pointing to both `meiki.text.detect.v0.1.960x544.onnx` and `meiki.text.rec.v0.960x32.onnx`. The test returns early if either model is missing, so verify both files exist before treating a pass as real OCR coverage:

   ```powershell
   $env:KOTOBA_MEIKIOCR_MODEL_DIR = (Resolve-Path src/KotobaSenpai.Platform.Windows/Models).Path
   dotnet test tests/KotobaSenpai.Platform.Windows.Tests/KotobaSenpai.Platform.Windows.Tests.csproj `
     --filter FullyQualifiedName~<TestClassName>
   ```
