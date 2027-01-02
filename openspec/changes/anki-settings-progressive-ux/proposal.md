## Why

Configuring AnkiConnect in KotobaSenpai currently exposes 12 flat `SettingsCard` rows at once—including localhost endpoint URL, API key, six raw field-mapping ComboBoxes, an overlapping screenshot toggle/field pair, and tags—making initial setup intimidating for learners who just want to connect Anki, pick a deck and note type, and start mining cards. Furthermore, switching note types leaves stale field names behind without guidance or smart defaults, and new users have no built-in Japanese note template to get started quickly.

## What Changes

- **Progressive disclosure in Settings → Anki (`SettingsPage.xaml`)**:
  - Keep the primary visible layer focused on the essential workflow: enable toggle, compact quick-setup guide, connection status + `Test connection & refresh` action, `Target deck`, and `Note type` (paired with a one-click **Create recommended KotobaSenpai template** action).
  - Move the six field-mapping selectors into a collapsed-by-default **Field mapping** `Expander` with a concise header summary showing the mapped field count and a warning indicator when any mapped field is missing from the currently connected note type.
  - Move `AnkiConnect URL`, `API key`, and `Tags` into a collapsed-by-default **Advanced connection & export** `Expander` while preserving existing defaults (`http://127.0.0.1:8765`, empty API key, `KotobaSenpai`).
  - Resolve the UI overlap between `IncludeScreenshot` and `ScreenshotField`: keep `IncludeScreenshot` as the clear toggle controlling whether screenshots are exported, disable (or hide) the `ScreenshotField` selector when `IncludeScreenshot` is off, and retain full backward compatibility with all existing `AnkiConnectConfiguration` persisted setting keys.
- **Smart auto-mapping & stale-field handling (`AnkiConnectSettingsEditor`, `AnkiConnectSettingsViewModel`)**:
  - Auto-map 2-field Basic-style models (`Front`/`Back`) by mapping `Word`/`Sentence`/`Screenshot` → `Front` and `Reading`/`Pitch`/`Meaning` → `Back` when fields are unconfigured or replacing incompatible fields.
  - Apply case-insensitive heuristic matching for multi-field Japanese models (`Word`/`Expression`, `Reading`/`Kana`, `Pitch`/`PitchAccent`, `Sentence`/`Context`, `Meaning`/`Glossary`/`Definition`, `Picture`/`Image`/`Screenshot`).
  - Clear or remap stale field names that do not exist in the newly selected note type when switching note types, while preserving all configured mappings when connection state is merely invalidated (e.g., editing the endpoint URL or disconnecting, where `ModelFields` becomes empty).
  - Surface a clear inline warning when any mapped field does not exist in the currently connected note type.
- **One-click recommended template (`createModel`)**:
  - Extend `IAnkiConnectClient`, `AnkiConnectJsonProtocol`, and `AnkiConnectHttpClient` with `CreateModelAsync(...)` implementing the AnkiConnect v6 `createModel` action.
  - Provide a built-in recommended `KotobaSenpai` note type with 6 fields (`Word`, `Reading`, `Pitch`, `Sentence`, `Meaning`, `Picture`) and clean Front/Back HTML + CSS styling.
  - Implement idempotent one-click UX: if `KotobaSenpai` already exists in Anki, select it and auto-map its 6 fields; otherwise create it via `createModel`, refresh models/fields, select it, and auto-map all 6 fields.
- **Localization, tests, and runtime verification**:
  - Add synchronized English (`Strings.resx`), Simplified Chinese (`Strings.zh-CN.resx`), and `ResourceKeys.cs` entries for all new UI labels, summaries, statuses, and warnings.
  - Update unit, protocol, HTTP client, ViewModel, and desktop presentation tests, plus `.agents/skills/verify-kotobasenpai/features/anki-connect.md`, and pass both `scripts/Invoke-LocalGate.ps1` and `scripts/Invoke-Verify.ps1 ui -Scenario anki-settings` (`Dark/en` and `Light/zh-CN`).

## Capabilities

### New Capabilities
- `anki-settings-progressive-disclosure`: Progressive-disclosure layout for Settings → Anki, collapsed-by-default Field mapping and Advanced connection & export expanders with summary/warning header state, screenshot setting cleanup with persisted-key backward compatibility, and bilingual localization/runtime layout verification.
- `anki-field-auto-mapping`: Heuristic auto-mapping for 2-field Basic-style and multi-field Japanese note types, stale-field clearing/remapping on note-type switch, mapping preservation on connection invalidation/disconnect, and inline missing-field warning reporting.
- `anki-recommended-template`: AnkiConnect v6 `createModel` protocol/client support, built-in 6-field `KotobaSenpai` note type template definition (fields, Front/Back HTML, CSS), and idempotent one-click creation, selection, and auto-mapping flow.

### Modified Capabilities
<!-- No existing specs exist under openspec/specs/. -->

## Impact

- **Core (`src/KotobaSenpai.Core/Anki/`)**: `IAnkiConnectClient.cs`, `AnkiConnectJsonProtocol.cs`, `AnkiConnectSettingsEditor.cs`, new template definition / model creation payload record(s) (e.g., `AnkiModelCreationPayload.cs` / `KotobaSenpaiAnkiTemplate.cs`), and `AnkiConnectConfiguration.cs` (backward-compatible; no persisted key renames or removals).
- **Platform (`src/KotobaSenpai.Platform.Windows/Anki/`)**: `AnkiConnectHttpClient.cs` (`CreateModelAsync`).
- **App (`src/KotobaSenpai.App/`)**: `ViewModels/AnkiConnectSettingsViewModel.cs`, `Views/SettingsPage.xaml`, `Resources/ResourceKeys.cs`, `Resources/Strings.resx`, `Resources/Strings.zh-CN.resx`.
- **Tests & Verification**:
  - `tests/KotobaSenpai.Core.Tests/Anki/AnkiConnectTests.cs`
  - `tests/KotobaSenpai.Core.Tests/Anki/AnkiConnectSettingsEditorTests.cs`
  - `tests/KotobaSenpai.Platform.Windows.Tests/Anki/AnkiConnectHttpClientTests.cs`
  - `tests/KotobaSenpai.App.Tests/AnkiConnectSettingsViewModelTests.cs`
  - `tests/KotobaSenpai.App.Tests/AnkiSettingsPresentationTests.cs`
  - `tests/KotobaSenpai.App.Tests/DesktopPresentationFixture.cs` (scenario scroll anchor)
  - `tests/KotobaSenpai.App.Tests/SettingsMiddleNavigationTests.cs` (`AssertCardFits` card target and Anki re-click scroll check)
  - `tests/KotobaSenpai.App.Tests/IconDisciplineTests.cs` (unique monochrome `SymbolIcon` compliance for any new `SettingsCard`)
  - Test stubs implementing `IAnkiConnectClient` (`OcrSettingsPresentationTests.cs`, `ViewModelDependencies.cs`, `PhrasePopupAnkiTests.cs`, `VerticalOverlayPresentationTests.cs`)
  - `.agents/skills/verify-kotobasenpai/features/anki-connect.md`
- **Dependencies**: None (no new NuGet packages; stays within existing layer boundaries enforced by `KotobaSenpai.Architecture.Tests`).
