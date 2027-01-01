# OCR & Overlay

## What the User Sees

Users select a target window or screen region, choose OCR orientation (Auto / Horizontal / Vertical), optionally install the NDLOCR-Lite vertical model, and view furigana annotations overlaid on recognized Japanese text.

## Source Entry Points

- `src/KotobaSenpai.Core/Ocr/OcrOrientationMode.cs`
- `src/KotobaSenpai.Core/Ocr/OcrOrientationPreferences.cs`
- `src/KotobaSenpai.Core/Workflow/WordOverlayApplicationService.cs`
- `src/KotobaSenpai.Platform.Windows/Ocr/MeikiOcr/MeikiOcrEngine.cs`
- `src/KotobaSenpai.Platform.Windows/Ocr/NdlocrLite/NdlocrLiteModelInstaller.cs`
- `src/KotobaSenpai.Platform.Windows/Ocr/NdlocrLite/NdlocrLiteWordRecognizer.cs`
- `src/KotobaSenpai.Presentation.Wpf/Overlay/OverlayWindow.cs`
- `src/KotobaSenpai.Presentation.Wpf/Overlay/RegionSelectorWindow.cs`
- `src/KotobaSenpai.Presentation.Wpf/Overlay/OverlayAnnotationLayer.cs`
- `src/KotobaSenpai.App/ViewModels/OcrSettingsViewModel.cs`
- `src/KotobaSenpai.App/Views/SettingsPage.xaml.cs`

## Verification Commands

```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\Invoke-Verify.ps1 ui -Scenario ocr-settings -Theme Dark -Culture en
powershell -ExecutionPolicy Bypass -File .\scripts\Invoke-Verify.ps1 ui -Scenario suspended-overlay -Theme Dark -Culture en
powershell -ExecutionPolicy Bypass -File .\scripts\Invoke-Verify.ps1 ui -Scenario region-selection -Theme Light -Culture zh-CN
dotnet test tests/KotobaSenpai.App.Tests/KotobaSenpai.App.Tests.csproj -c Release --filter "FullyQualifiedName~OcrSettings" --nologo
```

## Proof Evidence

- `ocr-settings-<Theme>-<Culture>.png` and `.layout.json` show orientation selector binding, NDLOCR-Lite status text, CC BY 4.0 attribution, and install button visibility.
- `suspended-overlay` and `region-selection` exit 0 with no unhandled WPF exceptions.
- Check `zeroSizeInteractiveElements` is empty in `.layout.json` and review any `clippedElements` reported for scrolled settings content.
