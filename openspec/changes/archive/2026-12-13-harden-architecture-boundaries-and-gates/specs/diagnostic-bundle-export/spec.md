## ADDED Requirements

### Requirement: Diagnostic bundle export uses a Core port

`DiagnosticBundleFile` and `IDiagnosticBundleExporter` SHALL be defined in `KotobaSenpai.Core.Diagnostics` (Layer 6 of the Core slice hierarchy), and the local ZIP/filesystem implementation SHALL reside in `KotobaSenpai.Platform.Windows.Diagnostics` with configured log and diagnostic directories injected at composition time. `SettingsPageViewModel` MUST consume `IDiagnosticBundleExporter` and MUST NOT resolve `Environment.SpecialFolder.LocalApplicationData` or call static filesystem/ZIP helpers.

#### Scenario: SettingsPageViewModel collects and exports diagnostic bundles through the Core port

- **WHEN** `SettingsPageViewModel` collects available bundle files or executes `ExportDiagnosticBundleAsync`
- **THEN** it MUST delegate collection and archive creation exclusively to the injected `IDiagnosticBundleExporter` port.

#### Scenario: Core diagnostics slice preserves layer ordering

- **WHEN** `CoreSliceArchitectureTests` validates `KotobaSenpai.Core.Diagnostics` (Layer 6)
- **THEN** `IDiagnosticBundleExporter` and `DiagnosticBundleFile` MUST remain free of `System.IO`, `System.IO.Compression`, WPF, or platform dependencies.
