## ADDED Requirements

### Requirement: AnkiConnect v6 createModel protocol and client contract
`IAnkiConnectClient`, `AnkiConnectJsonProtocol`, and `AnkiConnectHttpClient` SHALL support creating a note type via the AnkiConnect v6 `createModel` action with typed request serialization, response parsing, and error classification.

#### Scenario: BuildCreateModelRequest produces valid AnkiConnect v6 JSON
- **WHEN** `AnkiConnectJsonProtocol.BuildCreateModelRequest(payload, apiKey)` is called with a model name, ordered fields, CSS, `isCloze`, and card templates (`Name`, `Front`, `Back`)
- **THEN** it SHALL serialize `{"action":"createModel","version":6,"params":{"modelName":...,"inOrderFields":[...],"css":...,"isCloze":false,"cardTemplates":[{"Name":...,"Front":...,"Back":...}]}}`
- **AND** it SHALL include `"key"` only when `apiKey` is non-whitespace (trimmed)

#### Scenario: ParseCreateModelResponse handles success and typed errors
- **WHEN** AnkiConnect returns `{"result": {"id": 123456, "name": "KotobaSenpai"}, "error": null}`
- **THEN** `ParseCreateModelResponse` SHALL return a successful `AnkiConnectResult<bool>` with value `true`
- **WHEN** AnkiConnect returns `{"result": null, "error": "Model name already exists"}` or `{"result": null, "error": "Note type already exists"}`
- **THEN** `ClassifyError` SHALL check `"already exists"` (case-insensitive) before `DeckOrModelNotFound` (`"note type"`) so `ParseCreateModelResponse` returns a failure with `AnkiErrorCode.ModelAlreadyExists`
- **WHEN** AnkiConnect returns an invalid API key, unsupported action, malformed JSON, or non-object `result`
- **THEN** `ParseCreateModelResponse` SHALL return a failure with the corresponding typed `AnkiErrorCode` (`InvalidApiKey`, `AddOnMissing`, or `ApiError`)

#### Scenario: AnkiConnectHttpClient.CreateModelAsync executes HTTP transport with standard error mapping
- **WHEN** `AnkiConnectHttpClient.CreateModelAsync(endpoint, payload, cancellationToken)` is invoked
- **THEN** it SHALL validate the endpoint URL, POST the `createModel` JSON payload to AnkiConnect, and map network refusal, timeouts, HTTP errors, and caller cancellation identically to other client actions

### Requirement: Built-in recommended KotobaSenpai note type template
`KotobaSenpai.Core.Anki` SHALL define a built-in recommended template (`KotobaSenpaiAnkiTemplate`) named `"KotobaSenpai"` containing the 6 ordered fields `Word`, `Reading`, `Pitch`, `Sentence`, `Meaning`, and `Picture`, along with clean light- and dark-mode friendly Front/Back HTML and CSS.

#### Scenario: Recommended template contains exact required fields and card structure
- **WHEN** `KotobaSenpaiAnkiTemplate.CreatePayload()` is constructed
- **THEN** `ModelName` SHALL be `"KotobaSenpai"`
- **AND** `InOrderFields` SHALL be `["Word", "Reading", "Pitch", "Sentence", "Meaning", "Picture"]` in exact order
- **AND** `IsCloze` SHALL be `false`
- **AND** `CardTemplates` SHALL contain a `"Recognition"` card template whose `Front` references `{{Word}}`, optional `{{#Sentence}}`, and optional `{{#Picture}}`, and whose `Back` includes `{{FrontSide}}`, `<hr id="answer">`, optional `{{#Reading}}`, optional `{{#Pitch}}`, and optional `{{#Meaning}}`
- **AND** `Css` SHALL provide readable Japanese font styling, responsive image sizing, and `.nightMode` dark-theme rules

### Requirement: Idempotent one-click recommended template creation and selection
`AnkiConnectSettingsViewModel` SHALL expose a `CreateRecommendedTemplateCommand` bound to a primary-layer button next to `Note type` that idempotently ensures the `"KotobaSenpai"` note type exists, selects it, refreshes models/fields, and auto-maps all 6 fields.

#### Scenario: Template does not yet exist in Anki
- **WHEN** the user invokes `CreateRecommendedTemplateCommand` and `"KotobaSenpai"` is not present in Anki's `modelNames`
- **THEN** the ViewModel SHALL verify connection/version (>= 6), call `CreateModelAsync` with `KotobaSenpaiAnkiTemplate.CreatePayload()`, refresh decks/models/fields, set `IsConnected = true`, select `ModelName = "KotobaSenpai"`, auto-map `Word`, `Reading`, `Pitch`, `Sentence`, `Meaning`, and `Picture`, persist the updated configuration, and surface a localized confirmation status

#### Scenario: Template already exists in Anki
- **WHEN** the user invokes `CreateRecommendedTemplateCommand` and `"KotobaSenpai"` is already present in Anki's `modelNames`
- **THEN** the ViewModel SHALL NOT call `CreateModelAsync`
- **AND** it SHALL fetch `"KotobaSenpai"`'s fields, set `IsConnected = true`, select `ModelName = "KotobaSenpai"`, auto-map all matching fields (clearing any stale mappings from the previous note type), persist the updated configuration, and surface a localized status indicating the existing template was selected

#### Scenario: Concurrent creation race resolves idempotently
- **WHEN** `"KotobaSenpai"` was absent during `GetModelNamesAsync` but `CreateModelAsync` returns `AnkiErrorCode.ModelAlreadyExists`
- **THEN** the ViewModel SHALL recover gracefully by refreshing `modelNames` and `modelFieldNames`, selecting `"KotobaSenpai"`, auto-mapping its fields, and reporting success without showing an error

#### Scenario: Connection or API failure surfaces clear status without corrupting saved mappings
- **WHEN** `CreateRecommendedTemplateCommand` encounters an invalid endpoint, unreachable AnkiConnect, invalid API key, unsupported action, or protocol version below 6
- **THEN** the ViewModel SHALL display the corresponding localized error status and setup hint, reset `IsBusy = false`, and preserve the user's existing saved field mappings

#### Scenario: Command respects busy guard, cancellation, and disposal
- **WHEN** `IsBusy` is `true` or the ViewModel is disposed or `EndpointUrl`/`ApiKey` is edited mid-flight
- **THEN** re-entrant invocations SHALL be ignored and superseded/cancelled in-flight responses SHALL be dropped safely without mutating state
