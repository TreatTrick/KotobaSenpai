## ADDED Requirements

### Requirement: Primary Anki settings layer uses progressive disclosure
The Settings → Anki section in `SettingsPage.xaml` SHALL present a concise primary visible layer containing only the essential controls required for standard setup: the AnkiConnect enable toggle, a compact quick-setup guide, connection status with the `Test connection & refresh` action, `Target deck`, and `Note type` paired with the one-click recommended template action.

#### Scenario: Initial Settings page load shows primary controls and hides secondary controls
- **WHEN** the user opens Settings → Anki with default state
- **THEN** the enable toggle, compact setup guide, connection status + `Test connection & refresh` button, `Target deck` selector, `Note type` selector, and `Create recommended KotobaSenpai template` button SHALL be visible in the primary layer
- **AND** the **Field mapping** expander and **Advanced connection & export** expander SHALL be collapsed (`IsExpanded = false`) by default

#### Scenario: Compact setup guide preserves essential onboarding actions
- **WHEN** the user views the compact setup guide in the primary layer
- **THEN** the official Anki download hyperlink (`https://apps.ankiweb.net/`) and the one-click copy action for add-on code `2055492159` with copy feedback status SHALL remain directly accessible

### Requirement: Field mapping expander summarizes mapping state and warnings
The Settings → Anki section SHALL place the six field-mapping selectors (`Word`, `Reading`, `Pitch`, `Sentence`, `Meaning`, `Screenshot`) inside a collapsed-by-default **Field mapping** `Expander` (`AnkiFieldMappingExpander`) whose header displays a concise summary of active mapped fields and a visible warning indicator whenever any active mapped field is missing from the connected note type.

#### Scenario: Expander header shows active mapped field count when healthy
- **WHEN** the user is connected to a note type whose fields match all active mapped slots (for example, all 6 fields mapped with screenshots enabled)
- **THEN** the **Field mapping** expander header SHALL display the active mapped count (such as 6 of 6 mapped) without a missing-field warning indicator

#### Scenario: Expander header surfaces missing-field warning while collapsed
- **WHEN** the user is connected to a note type and one or more active mapped field names do not exist in `ModelFields`
- **THEN** the **Field mapping** expander header SHALL display a warning indicator with the count of missing mapped fields even while the expander is collapsed
- **AND** expanding the **Field mapping** expander SHALL show an inline warning message identifying the missing mapped field names

#### Scenario: Expander reveals all field-mapping selectors when expanded
- **WHEN** the user expands `AnkiFieldMappingExpander`
- **THEN** all six editable field-mapping ComboBoxes (`AnkiWordFieldComboBox`, `AnkiReadingFieldComboBox`, `AnkiPitchFieldComboBox`, `AnkiSentenceFieldComboBox`, `AnkiMeaningFieldComboBox`, `AnkiScreenshotFieldComboBox`) SHALL be visible with non-zero layout dimensions and bound two-way to `AnkiConnectSettingsViewModel`

### Requirement: Advanced connection and export settings are grouped in a collapsed expander
The Settings → Anki section SHALL place `AnkiConnect URL` (`AnkiEndpointTextBox`), `API key` (`AnkiApiKeyPasswordBox`), and `Tags` (`AnkiTagsTextBox`) inside a collapsed-by-default **Advanced connection & export** `Expander` (`AnkiAdvancedExpander`) while preserving existing persisted defaults (`http://127.0.0.1:8765`, empty API key, and `KotobaSenpai` tags).

#### Scenario: Default advanced settings work without expanding the advanced section
- **WHEN** a user has never expanded `AnkiAdvancedExpander`
- **THEN** `AnkiConnectConfiguration` SHALL retain default values `EndpointUrl = "http://127.0.0.1:8765"`, `ApiKey = ""`, and `Tags = "KotobaSenpai"`
- **AND** clicking `Test connection & refresh` in the primary layer SHALL connect using the default localhost endpoint

#### Scenario: Expanding advanced settings exposes endpoint, password box, and tags
- **WHEN** the user expands `AnkiAdvancedExpander`
- **THEN** `AnkiEndpointTextBox`, `AnkiApiKeyPasswordBox` (with working two-way binding and reveal toggle), and `AnkiTagsTextBox` SHALL be visible, interactive, and have non-zero layout dimensions

### Requirement: Screenshot setting overlap is cleanly resolved with backward compatibility
The UI SHALL clarify the relationship between `IncludeScreenshot` (`AnkiIncludeScreenshotSwitch`) and `ScreenshotField` (`AnkiScreenshotFieldComboBox`) without removing, renaming, or changing the persistence semantics of any `AnkiConnectConfiguration` setting key (`AnkiConnect.IncludeScreenshot` and `AnkiConnect.ScreenshotField`).

#### Scenario: Disabling IncludeScreenshot disables screenshot field input while preserving saved field name
- **WHEN** `IncludeScreenshot` is turned off (`false`)
- **THEN** `AnkiScreenshotFieldComboBox` SHALL be disabled (`IsEnabled = false`)
- **AND** the persisted `AnkiConnect.ScreenshotField` value SHALL be preserved intact so re-enabling `IncludeScreenshot` restores the previously selected field
- **AND** `AnkiConnect.IncludeScreenshot` SHALL persist `"false"` so `AnkiExportCoordinator` continues skipping screenshot capture and upload

#### Scenario: Active field summary and missing-field warnings ignore ScreenshotField when screenshots are disabled
- **WHEN** `IncludeScreenshot` is `false` and `ScreenshotField` contains a field name that is empty or missing from the connected note type
- **THEN** the **Field mapping** expander summary SHALL count active text fields out of 5 rather than 6
- **AND** `ScreenshotField` SHALL NOT trigger a missing-field warning while `IncludeScreenshot` is `false`

#### Scenario: Re-enabling IncludeScreenshot immediately restores validation and control interactivity
- **WHEN** `IncludeScreenshot` is turned back on (`true`)
- **THEN** `AnkiScreenshotFieldComboBox` SHALL become enabled (`IsEnabled = true`)
- **AND** the active field summary denominator SHALL return to 6 and missing-field validation SHALL include `ScreenshotField`

### Requirement: Bilingual localization and runtime UI layout verification pass
All new and updated user-facing labels, expander headers, summaries, button text, statuses, and inline warnings SHALL be localized in both `Strings.resx` (English) and `Strings.zh-CN.resx` (Simplified Chinese) with matching constants in `ResourceKeys.cs`, and the `anki-settings` runtime verification scenario SHALL pass with clean layout metrics.

#### Scenario: Switching language refreshes all Anki progressive-disclosure strings
- **WHEN** the application culture changes between `en` and `zh-CN` and `RefreshLanguage()` runs
- **THEN** connection status, connection hints, copy status, save errors, field mapping summary, missing-field warnings, and template action feedback SHALL update to the active culture

#### Scenario: Runtime verification passes for Dark/en and Light/zh-CN
- **WHEN** `scripts/Invoke-Verify.ps1 ui -Scenario anki-settings` runs for both `-Theme Dark -Culture en` and `-Theme Light -Culture zh-CN`
- **THEN** both runs SHALL succeed with non-zero dimensions, visible Anki settings scrolled into the capture viewport, and an empty `zeroSizeInteractiveElements` list in the generated `.layout.json` report
