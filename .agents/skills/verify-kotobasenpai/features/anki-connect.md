# Anki Connect

## What the User Sees

Settings -> AnkiConnect uses progressive disclosure:
- **Primary visible layer**: Enable toggle, compact quick-setup guide (official Anki download hyperlink and one-click add-on code `2055492159` copy button), connection status card with `Test connection & refresh`, `Target deck`, and `Note type` paired with the one-click **Create KotobaSenpai template** button.
- **Field mapping expander (`AnkiFieldMappingExpander`, collapsed by default)**: Header shows active mapped-field count (out of 6 when screenshots are enabled, 5 when disabled) plus a caution badge when any active mapped field is missing from the connected note type. Expanding reveals an inline missing-field warning banner (when applicable), the 5 text field-mapping ComboBoxes, `IncludeScreenshot`, and `ScreenshotField` (disabled when `IncludeScreenshot` is off while preserving the saved field name).
- **Advanced connection & export expander (`AnkiAdvancedExpander`, collapsed by default)**: Groups `AnkiConnect URL`, `API key` (masked/revealable `PasswordBox`), and `Tags`.

Users can idempotently create or select the built-in 6-field `KotobaSenpai` note type (`Word`, `Reading`, `Pitch`, `Sentence`, `Meaning`, `Picture`) via AnkiConnect v6 `createModel`, with smart auto-mapping for 2-field Basic-style (`Front`/`Back`) and multi-field Japanese models, stale-field clearing/remapping when switching note types, and mapping preservation on connection invalidation or disconnect.

## Source Entry Points

- `src/KotobaSenpai.Core/Anki/AnkiConnectConfiguration.cs`
- `src/KotobaSenpai.Core/Anki/AnkiConnectJsonProtocol.cs`
- `src/KotobaSenpai.Core/Anki/AnkiConnectPreferences.cs`
- `src/KotobaSenpai.Core/Anki/AnkiConnectSettingsEditor.cs`
- `src/KotobaSenpai.Core/Anki/AnkiExportCoordinator.cs`
- `src/KotobaSenpai.Core/Anki/AnkiModelCreationPayload.cs`
- `src/KotobaSenpai.Core/Anki/AnkiNotePayloadBuilder.cs`
- `src/KotobaSenpai.Core/Anki/KotobaSenpaiAnkiTemplate.cs`
- `src/KotobaSenpai.Platform.Windows/Anki/AnkiConnectHttpClient.cs`
- `src/KotobaSenpai.Platform.Windows/Anki/LatestFrameAnkiScreenshotProvider.cs`
- `src/KotobaSenpai.App/ViewModels/AnkiConnectSettingsViewModel.cs`
- `src/KotobaSenpai.App/Views/SettingsPage.xaml`
- `src/KotobaSenpai.App/Views/SettingsPage.xaml.cs`

## Verification Commands

```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\Invoke-LocalGate.ps1
powershell -ExecutionPolicy Bypass -File .\scripts\Invoke-Verify.ps1 ui -Scenario anki-settings -Theme Dark -Culture en
powershell -ExecutionPolicy Bypass -File .\scripts\Invoke-Verify.ps1 ui -Scenario anki-settings -Theme Light -Culture zh-CN
dotnet test tests/KotobaSenpai.App.Tests/KotobaSenpai.App.Tests.csproj -c Release --filter "FullyQualifiedName~Anki" --nologo
```

## Proof Evidence

- `anki-settings-Dark-en.png` and `anki-settings-Light-zh-CN.png` visually verify theme polarity, localized labels, compact primary layer, collapsed `Field mapping` / `Advanced connection & export` expanders, and unclipped `AnkiCreateTemplateButton`.
- Corresponding `.layout.json` files confirm requested `theme`, `culture`, non-zero dimensions, no clipped elements, and empty `zeroSizeInteractiveElements`.
- Scenario assertions verify `AnkiFieldMappingExpander` and `AnkiAdvancedExpander` default to collapsed, editable `ComboBox` selection updates immediately and survives list refreshes, `IncludeScreenshot` disables `ScreenshotField` without clearing the persisted value, switching note types remaps stale fields cleanly, editing the endpoint preserves field mappings when `ModelFields` clears, and `PasswordBox` stays two-way bound across reveal toggles without touching `%LOCALAPPDATA%\KotobaSenpai`.
