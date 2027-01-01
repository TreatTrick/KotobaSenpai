# Anki Connect

## What the User Sees

Users configure the AnkiConnect endpoint, optional API key (masked/revealable `PasswordBox`), deck, note model, and field mappings in Settings, test connectivity, and export words with context screenshots.

## Source Entry Points

- `src/KotobaSenpai.Core/Anki/AnkiConnectConfiguration.cs`
- `src/KotobaSenpai.Core/Anki/AnkiConnectPreferences.cs`
- `src/KotobaSenpai.Core/Anki/AnkiExportCoordinator.cs`
- `src/KotobaSenpai.Core/Anki/AnkiNotePayloadBuilder.cs`
- `src/KotobaSenpai.Platform.Windows/Anki/AnkiConnectHttpClient.cs`
- `src/KotobaSenpai.Platform.Windows/Anki/LatestFrameAnkiScreenshotProvider.cs`
- `src/KotobaSenpai.App/ViewModels/AnkiConnectSettingsViewModel.cs`
- `src/KotobaSenpai.App/Views/SettingsPage.xaml.cs`

## Verification Commands

```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\Invoke-Verify.ps1 ui -Scenario anki-settings -Theme Dark -Culture en
powershell -ExecutionPolicy Bypass -File .\scripts\Invoke-Verify.ps1 ui -Scenario anki-settings -Theme Light -Culture zh-CN
dotnet test tests/KotobaSenpai.App.Tests/KotobaSenpai.App.Tests.csproj -c Release --filter "FullyQualifiedName~Anki" --nologo
```

## Proof Evidence

- `anki-settings-Dark-en.png` and `anki-settings-Light-zh-CN.png` visually verify theme polarity and localized labels.
- Corresponding `.layout.json` files confirm requested `theme`, `culture`, non-zero dimensions, and empty `zeroSizeInteractiveElements`.
- Scenario assertions verify editable `ComboBox` selection updates immediately, survives list refreshes and model changes, preserves field mappings on endpoint edits, and keeps `PasswordBox` two-way bound across reveal toggles without touching `%LOCALAPPDATA%\KotobaSenpai`.
