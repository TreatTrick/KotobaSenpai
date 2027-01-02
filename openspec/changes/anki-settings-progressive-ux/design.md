## Context

Settings → Anki in `src/KotobaSenpai.App/Views/SettingsPage.xaml` currently renders a flat list of 12 `SettingsCard` rows plus `AnkiSetupGuideCard` (`AnkiEnabledCard`, `AnkiSetupGuideCard`, `AnkiEndpointCard`, `AnkiApiKeyCard`, `AnkiDeckCard`, `AnkiModelCard`, six field-mapping cards, `IncludeScreenshot`, and `Tags`). Meanwhile:
- `AnkiConnectSettingsEditor` only supports `ResolveAutoWordField(...)` (populating `WordField` with `fields[0]` when blank) and leaves all other slots untouched.
- `AnkiConnectSettingsViewModel.UpdateModelFields(...)` preserves all six previous field names unconditionally, so switching from `Basic` (`Front`/`Back`) to a Japanese model (`Expression`/`Reading`) leaves stale `"Front"`/`"Back"` mappings with no warning.
- `IAnkiConnectClient` exposes 8 AnkiConnect v6 actions (`version`, `deckNames`, `modelNames`, `modelFieldNames`, `storeMediaFile`, `canAddNotes`, `canAddNotesWithErrorDetail`, `addNote`), with no `createModel` action for bootstrapping a clean Japanese card template.

Layering and repo constraints (`AGENTS.md`, `tests/KotobaSenpai.Architecture.Tests`):
- `KotobaSenpai.Core` MUST stay pure (no WPF/HTTP dependencies) and own protocol serialization/parsing, template definition, auto-mapping heuristics, stale-field reconciliation, and missing-field validation.
- `KotobaSenpai.Platform.Windows` owns HTTP transport (`AnkiConnectHttpClient`).
- `KotobaSenpai.App` owns `AnkiConnectSettingsViewModel`, `SettingsPage.xaml`, `ResourceKeys.cs`, `Strings.resx`, and `Strings.zh-CN.resx`.
- Strict warnings-as-errors, ASCII identifiers, English comments/assertions/logs, no `async void`, no `Thread.Sleep` or `BindingFlags.NonPublic` in behavior tests, and 1-to-1 sync across `ResourceKeys.cs` / `Strings.resx` / `Strings.zh-CN.resx`.

## Goals / Non-Goals

**Goals:**
- Reduce first-run visual complexity in Settings → Anki via progressive disclosure (`Expander` sections collapsed by default for **Field mapping** and **Advanced connection & export**).
- Keep the primary workflow effortless: toggle on, follow compact setup steps, click `Test connection & refresh`, choose `Target deck` and `Note type` (or click **Create recommended KotobaSenpai template** once).
- Eliminate silent broken mappings through deterministic smart auto-mapping (2-field Basic + multi-field Japanese models), stale-field clearing/remapping on note-type switch, mapping preservation on disconnect/endpoint edit, and inline missing-field warnings.
- Clarify `IncludeScreenshot` vs `ScreenshotField` cleanly with 100% backward compatibility for persisted `AnkiConnectConfiguration` keys.
- Maintain green `scripts/Invoke-LocalGate.ps1` and `scripts/Invoke-Verify.ps1 ui -Scenario anki-settings` (`Dark/en` and `Light/zh-CN`).

**Non-Goals:**
- Editing or migrating existing Anki note types/cards already created in Anki (beyond idempotently creating the `KotobaSenpai` note type when absent).
- Changing `AnkiConnectSettingsKeys` names, storage format, or DPAPI encryption for `ApiKey`.
- Adding a live HTML card previewer or custom template editor in Settings.
- Introducing new NuGet dependencies.

## Decisions

### 1. Progressive Disclosure Structure in `SettingsPage.xaml`
**Decision**: Reorganize the Anki section into:
1. **Primary visible layer**:
   - `AnkiSectionHeading`
   - `AnkiEnabledCard` (`AnkiEnabledSwitch`, `AnkiSaveErrorText`)
   - `AnkiSetupGuideCard` (compact quick-setup card retaining download hyperlink + `AnkiCopyCodeButton` + `CopyCodeStatus`)
   - `AnkiConnectionCard` (displays `AnkiConnectionStatusText`, `AnkiConnectionHintText`, and `AnkiTestConnectionButton` — no URL/API key text boxes here)
   - `AnkiDeckCard` (`AnkiDeckComboBox`)
   - `AnkiModelCard` (`AnkiModelComboBox` + `AnkiCreateTemplateButton` for **Create recommended KotobaSenpai template**, plus inline `AnkiTemplateStatusText` or unified connection/template feedback)
2. **Collapsed-by-default `AnkiFieldMappingExpander`** (`Expander`, `IsExpanded="False"`):
   - Header template containing localized title (`Anki_FieldMappingTitle`) + concise summary (`FieldMappingSummary`, e.g., `6 / 6 mapped`) + warning badge/text (`FieldMappingWarningBadge`, visible when `HasMissingMappedFields` is true).
   - Body containing:
     - Inline missing-field warning banner (`AnkiMissingFieldsWarningText`, `Visibility` bound to `HasMissingMappedFields`).
     - Five text field-mapping `SettingsCard`s (`AnkiWordFieldComboBox`, `AnkiReadingFieldComboBox`, `AnkiPitchFieldComboBox`, `AnkiSentenceFieldComboBox`, `AnkiMeaningFieldComboBox`).
     - `AnkiIncludeScreenshotCard` (`AnkiIncludeScreenshotSwitch`) immediately followed by `AnkiScreenshotFieldCard` (`AnkiScreenshotFieldComboBox` with `IsEnabled="{Binding Anki.IncludeScreenshot}"`).
3. **Collapsed-by-default `AnkiAdvancedExpander`** (`Expander`, `IsExpanded="False"`):
   - Header: localized `Anki_AdvancedTitle` ("Advanced connection & export").
   - Body: `AnkiEndpointCard` (`AnkiEndpointTextBox`), `AnkiApiKeyCard` (`AnkiApiKeyPasswordBox`), and `AnkiTagsCard` (`AnkiTagsTextBox`).

**Rationale**: Uses standard WPF `Expander` (already established in `src/KotobaSenpai.App/Views/ModelSettingsView.xaml:121`), which collapses content via `Visibility="Collapsed"` so collapsed child controls do not leak into `zeroSizeInteractiveElements`. Preserves all existing `x:Name` attributes so UI automation and tests remain clear and discoverable.

**Alternatives considered**:
- *Modal dialog for field mapping / advanced settings*: rejected because Settings is a single scrollable sheet with middle navigation, and modal dialogs break inline feedback when toggling between note types and checking mapped fields.
- *Hiding `AnkiScreenshotFieldComboBox` via `Visibility="Collapsed"` when `IncludeScreenshot` is off*: rejected in favor of `IsEnabled="{Binding Anki.IncludeScreenshot}"`, matching the existing `OverlayOutlineSwitch` → `OverlayOutlineColorModeComboBox` pattern in `SettingsPage.xaml` (lines 645–670) and keeping layout stable without jarring jumps.

### 2. Pure Auto-Mapping, Stale-Field Reconciliation, and Missing-Field Validation in `AnkiConnectSettingsEditor`
**Decision**: Add pure, unit-testable domain methods in `AnkiConnectSettingsEditor` operating on `AnkiConnectConfiguration` and `IReadOnlyList<string> modelFields` (keeping `ResolveAutoWordField` intact during Commit 1/2 so `AnkiConnectSettingsViewModel` stays compilable, and removing `ResolveAutoWordField` in Commit 3 once the ViewModel switches over):
- `AnkiFieldMappingResolution ReconcileFieldMappings(IReadOnlyList<string> modelFields, bool replaceStaleFields)` (plus a static pure `AutoMapFields(...)` helper):
  - When `modelFields.Count == 0`: returns unchanged mappings (`Changed = false`) — guaranteeing connection invalidation / disconnect NEVER clears user mappings.
  - When `replaceStaleFields == true` (triggered on switching `ModelName` to a different connected model or applying the recommended template):
    1. Keep any non-empty mapped field that exists in `modelFields` (`StringComparer.Ordinal`).
    2. Clear any mapped field that does NOT exist in `modelFields` to `""`.
    3. Fill cleared/blank slots using the smart auto-mapper:
       - **2-field Basic-style (`Front`/`Back`, case-insensitive)**: map unconfigured/cleared `Word`/`Sentence`/`Screenshot` → actual `Front`, `Reading`/`Pitch`/`Meaning` → actual `Back`.
       - **Multi-field / Japanese models**: case-insensitive alias matching (exact match first, then separator-normalized match, then substring fallback) for:
         - `Word`: `Word`, `Expression`, `Vocab`, `Vocabulary`, `TargetWord`, `Kanji`, `Term`, `Front` (fallback to `modelFields[0]` if `WordField` is still empty).
         - `Reading`: `Reading`, `Kana`, `Furigana`, `Pronunciation`, `Yomi`, `WordReading`.
         - `Pitch`: `Pitch`, `PitchAccent`, `Pitch Accent`, `Accent`, `PitchPosition`, `PitchNumber`.
         - `Sentence`: `Sentence`, `Context`, `Example`, `ExampleSentence`, `MainSentence`.
         - `Meaning`: `Meaning`, `Glossary`, `Definition`, `Translation`, `English`, `Explanation`, `Notes`, `Back`.
         - `Screenshot`: `Picture`, `Image`, `Screenshot`, `Snapshot`, `Screen`, `Photo`, `Media`.
  - When `replaceStaleFields == false` (triggered on initial connection / re-testing the SAME `ModelName`):
    - If `!Draft.HasAnyFieldMapping` (fresh setup, all 6 blank): run full smart auto-mapping across all 6 slots.
    - If some fields are already configured: preserve all existing non-empty mappings (even if one is missing from `modelFields`, so the user sees the inline warning instead of silent data loss), and only auto-populate `WordField` if it is blank.
- `AnkiFieldMappingHealth EvaluateFieldMappingHealth(IReadOnlyList<string> modelFields, bool isConnected)`:
  - Computes active slot total (`Draft.IncludeScreenshot ? 6 : 5`), active mapped count (count of non-empty active slots), and `MissingFields` (distinct active non-empty mapped field names not present in `modelFields`, empty when `!isConnected || modelFields.Count == 0`).

**Rationale**: Putting all heuristics, reconciliation, and health math in `KotobaSenpai.Core` keeps `AnkiConnectSettingsViewModel` thin and allows exhaustive deterministic unit testing without WPF dispatchers.

**Alternatives considered**:
- *Always clearing missing fields even on initial `TestConnectionAsync`*: rejected because if a user renamed a field in Anki or typed a custom field before fixing Anki, silently wiping their saved setting on refresh would lose intent and prevent the inline missing-field warning from ever being useful during refresh.

### 3. AnkiConnect v6 `createModel` Contract & Built-in `KotobaSenpai` Template
**Decision**:
- Add immutable payload records in `src/KotobaSenpai.Core/Anki/`:
  - `AnkiCardTemplateDefinition(string Name, string Front, string Back)`
  - `AnkiModelCreationPayload(string ModelName, IReadOnlyList<string> InOrderFields, string Css, IReadOnlyList<AnkiCardTemplateDefinition> CardTemplates, bool IsCloze = false)`
  - `KotobaSenpaiAnkiTemplate` static class providing `ModelName = "KotobaSenpai"`, `Fields = ["Word", "Reading", "Pitch", "Sentence", "Meaning", "Picture"]`, and `CreatePayload()`.
- Add `AnkiErrorCode.ModelAlreadyExists` and classify `"already exists"` (case-insensitive) in `AnkiConnectJsonProtocol.ClassifyError` **before** the `DeckOrModelNotFound` (`"note type"` / `"model was not found"`) check, so both `"Model name already exists"` and `"Note type already exists"` classify as `AnkiErrorCode.ModelAlreadyExists`.
- Add `AnkiConnectJsonProtocol.BuildCreateModelRequest(AnkiModelCreationPayload payload, string? apiKey = null)` emitting exact AnkiConnect v6 JSON:
  ```json
  {
    "action": "createModel",
    "version": 6,
    "params": {
      "modelName": "KotobaSenpai",
      "inOrderFields": ["Word", "Reading", "Pitch", "Sentence", "Meaning", "Picture"],
      "css": "...",
      "isCloze": false,
      "cardTemplates": [
        { "Name": "Recognition", "Front": "...", "Back": "..." }
      ]
    }
  }
  ```
- Add `AnkiConnectJsonProtocol.ParseCreateModelResponse(string json)` returning `AnkiConnectResult<bool>`: returns `Success(true)` when `error` is null and `result` is a non-null `JsonObject`; returns typed error otherwise.
- In Commit 2 (together so the entire solution builds cleanly at every commit boundary), add `Task<AnkiConnectResult<bool>> CreateModelAsync(AnkiConnectEndpoint endpoint, AnkiModelCreationPayload model, CancellationToken cancellationToken = default)` to `IAnkiConnectClient`, implement it in `AnkiConnectHttpClient` using the existing `SendAsync` pipeline, and update all 7 `IAnkiConnectClient` test stubs across the solution.
- In `AnkiConnectSettingsViewModel`, add `CreateRecommendedTemplateCommand` sharing `IsBusy` and `_connectionSlot` with `TestConnectionCommand` (plus `CanCreateRecommendedTemplate => !IsBusy`):
  1. Validate endpoint; cancel `_modelFieldsSlot`; acquire `_connectionSlot.BeginNext()`.
  2. Call `GetVersionAsync` (>= 6), `GetDeckNamesAsync`, `GetModelNamesAsync`.
  3. If `"KotobaSenpai"` is absent from `models`, call `CreateModelAsync(endpoint, KotobaSenpaiAnkiTemplate.CreatePayload(), token)` (treating `AnkiErrorCode.ModelAlreadyExists` idempotently as already existing), then re-fetch `GetModelNamesAsync`.
  4. Fetch `GetModelFieldNamesAsync(endpoint, "KotobaSenpai", token)`.
  5. Post to `_uiThread` (guarded by `_connectionSlot.IsCurrent(version)`): update `Decks`/`Models`, auto-select first deck if blank, select `ModelName = "KotobaSenpai"`, set `IsConnected = true`, reconcile & auto-map all 6 fields (`replaceStaleFields: true`), persist via `SaveCurrent()`, and set localized confirmation status (created vs selected existing).

**Rationale**: Reusing `_connectionSlot` and `IsBusy` guarantees `TestConnectionCommand` and `CreateRecommendedTemplateCommand` can never race each other or apply stale UI callbacks after endpoint edits or disposal.

### 4. Persisted Configuration & Screenshot Compatibility
**Decision**: Keep `AnkiConnectSettingsKeys` and `AnkiConnectConfiguration.Read/Save` completely unchanged. Only the UI (`IsEnabled="{Binding Anki.IncludeScreenshot}"`) and `EvaluateFieldMappingHealth` respect `IncludeScreenshot` when deciding whether `ScreenshotField` is active. `AnkiExportCoordinator` already gates screenshot upload on `config.IncludeScreenshot && !string.IsNullOrWhiteSpace(config.ScreenshotField)`.

**Rationale**: Zero migration risk for existing user settings files and zero regressions in `AnkiExportCoordinator` or `AnkiNotePayloadBuilder`.

## Risks / Trade-offs

- **[Pitfall: `AnkiSettingsPresentationTests.cs` asserts legacy behavior & collapsed controls]** → `tests/KotobaSenpai.App.Tests/AnkiSettingsPresentationTests.cs` currently:
  1. Asserts the old behavior that switching `ModelName` from `Kaishi` (`Front`/`Back`) to `ArchiveModel` (`["Expression", "Reading"]`) preserves `"Front"` and `"Back"` as `WordField`/`ReadingField`. Under the new spec, switching to `ArchiveModel` clears stale `"Front"`/`"Back"` and auto-maps `WordField = "Expression"` and `ReadingField = "Reading"`.
  2. Directly locates and interacts with `AnkiWordFieldComboBox`, `AnkiReadingFieldComboBox`, `AnkiEndpointTextBox`, and `AnkiApiKeyPasswordBox` (including its `RevealButton` template part) assuming they are immediately visible.
  **Mitigation**: Update `AnkiSettingsPresentationTests.CheckAnkiSettings` to (a) assert `AnkiFieldMappingExpander.IsExpanded == false` and `AnkiAdvancedExpander.IsExpanded == false` on initial load, (b) expand each `Expander` (`expander.IsExpanded = true; Pump();`) before interacting with or asserting layout/templates of controls inside it, (c) verify switching to `ArchiveModel` remaps to `"Expression"`/`"Reading"` and clears stale fields, and (d) verify editing `AnkiEndpointTextBox` invalidates connection state (`ModelFields` empty) while **preserving** `"Expression"`/`"Reading"`.
- **[Pitfall: `DesktopPresentationFixture.cs` scroll anchor & `zeroSizeInteractiveElements`]** → `tests/KotobaSenpai.App.Tests/DesktopPresentationFixture.cs` (line 290) currently scrolls to `"anki-settings" => "AnkiEndpointTextBox"` before capturing preview screenshots. Moving `AnkiEndpointTextBox` into collapsed `AnkiAdvancedExpander` breaks that scroll anchor! Additionally, `InspectLayout` flags any `IsVisible == true` interactive element with `ActualWidth <= 0 || ActualHeight <= 0` in `zeroSizeInteractiveElements`.
  **Mitigation**: Update the `"anki-settings"` anchor in `DesktopPresentationFixture.cs` to a primary visible Anki element (e.g., `"AnkiSectionHeading"` or `"AnkiDeckComboBox"`), use standard WPF `Expander` (which sets collapsed content `Visibility="Collapsed"` so `IsVisible == false`), and explicitly inspect `zeroSizeInteractiveElements` in `anki-settings-Dark-en.layout.json` and `anki-settings-Light-zh-CN.layout.json` during `Invoke-Verify.ps1 ui -Scenario anki-settings`.
- **[Existing `AnkiConnectSettingsViewModelTests` expectations]** → Existing tests such as `TestConnectionAsync_loads_decks_models_fields_and_preserves_existing_missing_selection` and `Auto_populating_WordField_notifies_all_six_field_bindings_and_preserves_siblings` assert old single-field auto-mapping / stale-field preservation on model switch.
  **Mitigation**: Update affected assertions to verify the new 6-field Basic auto-mapping and stale-field clearing on model switch, while adding dedicated tests for mapping preservation on refresh/disconnect, missing-field warnings, and `CreateRecommendedTemplateCommand`.
- **[AnkiConnect `createModel` schema sensitivity]** → AnkiConnect v6 requires PascalCase keys (`Name`, `Front`, `Back`) inside `cardTemplates` and camelCase keys (`modelName`, `inOrderFields`, `css`, `isCloze`, `cardTemplates`) in `params`.
  **Mitigation**: Lock down exact JSON serialization shape in `AnkiConnectTests` and `AnkiConnectHttpClientTests` before integrating with the ViewModel.
- **[Pitfall: `SettingsMiddleNavigationTests.cs` card fit & scroll-offset assertions]** → `tests/KotobaSenpai.App.Tests/SettingsMiddleNavigationTests.cs:369-372` asserts `AssertCardFits(scrollViewer, scrollContent, AnkiEndpointCard, AnkiTestConnectionButton, minHeaderWidth: 120)`. Moving `AnkiEndpointCard` inside collapsed `AnkiAdvancedExpander` and `AnkiTestConnectionButton` into `AnkiConnectionCard` breaks `TransformToAncestor`. In addition, lines `276-288` scroll to `ankiTop + 180` and verify re-clicking `NavAnkiButton` scrolls back by more than `100px`; collapsing the field-mapping and advanced sections shortens the Anki section, which could reduce available scroll travel below `Logging`.
  **Mitigation**: Update `SettingsMiddleNavigationTests.cs:369-372` to assert `AssertCardFits` on the primary `AnkiConnectionCard` + `AnkiTestConnectionButton` (and `AnkiModelCard` + `AnkiCreateTemplateButton`), and verify the `ankiTop + 180` re-click scroll test still has sufficient scroll range (adjusting the test offset or checking the actual Anki section height if needed).
- **[Pitfall: `IconDisciplineTests.cs` unique monochrome card icons]** → `tests/KotobaSenpai.App.Tests/IconDisciplineTests.cs:96-130` enforces that every `SettingsCard` in `SettingsPage.xaml` and `ModelSettingsView.xaml` (except `AllowedEntityColorCards`, which includes `AnkiEnabledCard`) uses a globally unique monochrome BMP `SymbolIcon` with `Foreground="{DynamicResource TextFillColorSecondaryBrush}"` (also unique against shortcut and overlay color icons). Adding `AnkiConnectionCard` while retaining `AnkiEndpointCard` inside `AnkiAdvancedExpander` will fail `IconDisciplineTests` if both reuse `Server24` or any already-used symbol.
  **Mitigation**: Assign a distinct, unused monochrome BMP `SymbolRegular` (e.g., `PlugConnected24` or `Link24` after checking all existing cards/converters) with `TextFillColorSecondaryBrush` to `AnkiConnectionCard`, and run `IconDisciplineTests` as part of Commit 3 verification.
- **[Pitfall: `AnkiModelCard` button width / clipping inside `280px` right-hand column]** → `SettingsInputWidth` is `280px`. Placing a long label such as `"Create recommended KotobaSenpai template"` with an icon inside a fixed `Width="{StaticResource SettingsInputWidth}"` `StackPanel` can overflow `280px` and trigger `clippedElements` in `.layout.json` or fail `AssertCardFits` at `MainWindow.MinWidth` (`1100px`).
  **Mitigation**: Keep the right-hand container on `AnkiModelCard` auto-sized (e.g., `MinWidth="{StaticResource SettingsInputWidth}"` without capping the button to `280px`, right-aligned) and/or use concise localized button copy (e.g., `"Create KotobaSenpai template"` / `"创建推荐模板"`) verified by `AssertCardFits(..., minHeaderWidth: 120)` at `1100px` and `.layout.json` `clippedElements` in both `Dark/en` and `Light/zh-CN`.
- **[Localized header summary length in `zh-CN` and `en`]** → Long summary text inside an `Expander` header could clip horizontally on narrow windows.
  **Mitigation**: Keep header summaries concise (e.g., `Field mapping · 6/6 mapped` / `字段映射 · 已映射 6/6`) with `TextTrimming="CharacterEllipsis"` / wrapping-safe grid columns and verify in both `Dark/en` and `Light/zh-CN` screenshots + `.layout.json` `clippedElements`.

## Migration Plan

- No data migration required: all 13 keys in `AnkiConnectSettingsKeys` remain backward-compatible.
- Existing users upgrading will see the cleaner progressive-disclosure UI with their previously saved endpoint, API key, deck, note type, field mappings, screenshot preference, and tags intact.
- Rollback is a clean git revert with no persistent schema changes.
