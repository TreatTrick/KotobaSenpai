## ADDED Requirements

### Requirement: Smart auto-mapping for two-field Basic-style note types
When discovering or switching to a two-field Basic-style note type whose fields are `Front` and `Back` (case-insensitive, in any order), `AnkiConnectSettingsEditor` SHALL auto-map `WordField`, `SentenceField`, and `ScreenshotField` to the actual `Front` field name, and `ReadingField`, `PitchField`, and `MeaningField` to the actual `Back` field name, whenever those slots are unconfigured or being replaced after a note-type switch.

#### Scenario: Fresh connection to a Basic note type populates all six fields
- **WHEN** all six field mappings are empty and the user connects to a note type with fields `["Front", "Back"]`
- **THEN** `WordField`, `SentenceField`, and `ScreenshotField` SHALL auto-map to `"Front"`
- **AND** `ReadingField`, `PitchField`, and `MeaningField` SHALL auto-map to `"Back"`

#### Scenario: Switching from a Japanese model to Basic replaces incompatible fields
- **WHEN** the user has mappings from a Japanese model (e.g., `WordField = "Expression"`, `ReadingField = "Reading"`) and switches `ModelName` to `"Basic"` with fields `["Front", "Back"]`
- **THEN** the stale Japanese field names SHALL be replaced with `"Front"` (`WordField`, `SentenceField`, `ScreenshotField`) and `"Back"` (`ReadingField`, `PitchField`, `MeaningField`)

#### Scenario: Case-insensitive Front/Back detection preserves Anki's exact field casing
- **WHEN** a two-field note type exposes fields `["front", "back"]`
- **THEN** auto-mapping SHALL assign the exact strings `"front"` and `"back"` returned by AnkiConnect

### Requirement: Heuristic auto-mapping for multi-field Japanese note types
When discovering or switching to a non-Basic note type (including multi-field Japanese mining templates and custom 2-field Japanese models such as `["Expression", "Reading"]`), `AnkiConnectSettingsEditor` SHALL perform deterministic case-insensitive heuristic matching across all six slots using recognized aliases and preserving exact field casing from AnkiConnect.

#### Scenario: Built-in and common Japanese field names match automatically
- **WHEN** the user connects to or switches to a note type with fields `["Expression", "Kana", "PitchAccent", "Context", "Glossary", "Image"]`
- **THEN** auto-mapping SHALL resolve `WordField = "Expression"`, `ReadingField = "Kana"`, `PitchField = "PitchAccent"`, `SentenceField = "Context"`, `MeaningField = "Glossary"`, and `ScreenshotField = "Image"`

#### Scenario: KotobaSenpai recommended template fields match 1-to-1
- **WHEN** the user connects to or switches to a note type with fields `["Word", "Reading", "Pitch", "Sentence", "Meaning", "Picture"]`
- **THEN** auto-mapping SHALL resolve `WordField = "Word"`, `ReadingField = "Reading"`, `PitchField = "Pitch"`, `SentenceField = "Sentence"`, `MeaningField = "Meaning"`, and `ScreenshotField = "Picture"`

#### Scenario: Unrecognized note type falls back to first field for WordField
- **WHEN** a note type has fields `["FieldA", "FieldB", "FieldC"]` that match none of the heuristic aliases and `WordField` is empty
- **THEN** `WordField` SHALL fall back to `"FieldA"` and unmatched optional slots SHALL remain empty (`""`)

### Requirement: Stale field names are cleared or remapped on note-type switch
When the user switches `ModelName` to a different connected note type whose fields are loaded (`ModelFields.Count > 0`), any previously mapped field name that does not exist in the new note type's fields SHALL be cleared and re-evaluated with smart auto-mapping, while valid field names that also exist in the new note type SHALL be preserved.

#### Scenario: Switching from Basic to a 2-field Japanese model remaps matching fields and clears unmatched ones
- **WHEN** the user is mapped to `Basic` (`WordField = "Front"`, `ReadingField = "Back"`, `SentenceField = "Front"`, `MeaningField = "Back"`) and switches `ModelName` to `ArchiveModel` with fields `["Expression", "Reading"]`
- **THEN** `WordField` SHALL become `"Expression"` and `ReadingField` SHALL become `"Reading"`
- **AND** `PitchField`, `SentenceField`, `MeaningField`, and `ScreenshotField` SHALL be cleared to `""`
- **AND** the updated mappings SHALL be persisted to `AnkiConnectPreferences`

#### Scenario: Switching between models with overlapping field names preserves matching fields
- **WHEN** the user has `WordField = "Word"`, `ReadingField = "Reading"`, and `MeaningField = "OldNotes"` and switches to a model with fields `["Word", "Reading", "Definition"]`
- **THEN** `WordField = "Word"` and `ReadingField = "Reading"` SHALL be preserved
- **AND** stale `MeaningField = "OldNotes"` SHALL be replaced by heuristic match `"Definition"`

### Requirement: Connection invalidation preserves configured field mappings
When connection state is invalidated or `ModelFields` becomes empty (such as editing `EndpointUrl`, editing `ApiKey`, failing a connection test, or refreshing a missing note type), all six configured field mappings SHALL be preserved unchanged in both the ViewModel draft and persisted settings.

#### Scenario: Editing EndpointUrl clears ModelFields without clearing field mappings
- **WHEN** the user has valid field mappings (e.g., `WordField = "Expression"`, `ReadingField = "Reading"`) and edits `EndpointUrl`
- **THEN** `IsConnected` SHALL become `false` and `ModelFields` SHALL become empty
- **AND** `WordField`, `ReadingField`, and all other configured field mappings SHALL remain intact in both the ViewModel and `AnkiConnectPreferences`

#### Scenario: Connection test failure preserves saved mappings
- **WHEN** `TestConnectionAsync` fails because Anki Desktop is closed or returns an API key error
- **THEN** `IsConnected` SHALL become `false` and `ModelFields` SHALL become empty
- **AND** previously saved field mappings SHALL NOT be cleared or overwritten

### Requirement: Inline warning for missing mapped fields on connected note type
When connected to a note type (`IsConnected = true` and `ModelFields.Count > 0`), `AnkiConnectSettingsEditor` and `AnkiConnectSettingsViewModel` SHALL validate all active non-empty mapped field names against `ModelFields` and expose a clear inline warning listing any mapped fields that do not exist in the connected note type.

#### Scenario: Manual or pre-existing missing field triggers inline warning
- **WHEN** the user is connected to a note type with fields `["Word", "Reading"]` and an active mapping contains `"NonExistentField"` (for example, saved before a field was renamed in Anki or typed manually into an editable ComboBox)
- **THEN** `HasMissingMappedFields` SHALL be `true` and `MissingMappedFields` SHALL contain `"NonExistentField"`
- **AND** `MissingFieldsWarning` SHALL provide a localized inline warning message naming the missing field(s)

#### Scenario: Fixing the missing field or disconnecting clears the inline warning
- **WHEN** the user changes the invalid mapping to a valid field in `ModelFields` (or clears it to `""`), OR when the connection is invalidated so `ModelFields` is empty
- **THEN** `HasMissingMappedFields` SHALL become `false` and `MissingFieldsWarning` SHALL become empty (`""`)
