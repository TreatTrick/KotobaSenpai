# architecture-boundaries Specification

## Purpose

Define enforced solution-wide architectural boundaries for native interop confinement, injectable WPF seams, ViewModel I/O isolation, modular DI composition, centralized MSBuild/CPM configuration, and contract-based architecture tests.

## Requirements

### Requirement: Native imports are confined to Platform.Windows across the entire solution

Every `[DllImport]` and `[LibraryImport]` P/Invoke declaration in production assemblies MUST reside exclusively in `KotobaSenpai.Platform.Windows`. `KotobaSenpai.Core`, `KotobaSenpai.Presentation.Wpf`, `KotobaSenpai.App`, and `KotobaSenpai.Cli` SHALL NOT declare native interop imports; any Win32 support operations required by `KotobaSenpai.App` (such as support window positioning, fullscreen detection, and cursor lookup) MUST delegate through a Core or Platform adapter contract.

#### Scenario: Architecture tests reject P/Invoke declarations in any non-platform production assembly

- **WHEN** `KotobaSenpai.Architecture.Tests` scans all types in `KotobaSenpai.Core`, `KotobaSenpai.Presentation.Wpf`, `KotobaSenpai.App`, and `KotobaSenpai.Cli`
- **THEN** zero methods SHALL carry `MethodAttributes.PinvokeImpl`, `DllImportAttribute`, or `LibraryImportAttribute`.

#### Scenario: Support window positioning uses a Windows adapter without App-side P/Invoke

- **WHEN** `SupportWindow` or `MascotControl` queries cursor position, foreground fullscreen status, or monitor placement
- **THEN** it MUST invoke an adapter hosted in `KotobaSenpai.Platform.Windows` rather than declaring `user32.dll` imports inside `KotobaSenpai.App`.

### Requirement: Overlay presentation dispatches through IUiThread and injectable native seams

`KotobaSenpai.Presentation.Wpf` MUST NOT reach into static global Win32 state or `Application.Current.Dispatcher` inside overlay rendering and input seams:
- `WpfOverlayRenderer` SHALL dispatch UI work through an injected `IUiThread` contract rather than calling `Application.Current.Dispatcher.Invoke` directly.
- Overlay window handle tracking SHALL use an injectable `IOverlayWindowRegistry` port defined in `KotobaSenpai.Core.TargetWindow` (Layer 1) with an instance-based implementation, and `KotobaSenpai.Platform.Windows` SHALL NOT grant `InternalsVisibleTo("KotobaSenpai.Presentation.Wpf")`.
- `PhrasePopup` mouse hook interception SHALL delegate hook installation, uninstallation, and callback bridging through an injectable `IPopupMouseHook` port implemented in `KotobaSenpai.Platform.Windows.Overlay`.

#### Scenario: Presentation.Wpf compiles without InternalsVisibleTo from Platform.Windows

- **WHEN** `KotobaSenpai.Platform.Windows` assembly attributes are inspected
- **THEN** `InternalsVisibleTo("KotobaSenpai.Presentation.Wpf")` MUST NOT be present, and `OverlayWindow`, `DesktopOverlayWindow`, `PhrasePopup`, and `RegionSelectorWindow` MUST register/unregister their HWNDs through `IOverlayWindowRegistry`.

#### Scenario: WpfOverlayRenderer executes on an injected IUiThread in unit tests

- **WHEN** `WpfOverlayRenderer.Show`, `RefreshAppearance`, `Hide`, `Suspend`, or `Dispose` is invoked with a test `IUiThread` implementation and without a global `Application.Current`
- **THEN** all UI callbacks MUST marshal through the injected `IUiThread` rather than reading `Application.Current.Dispatcher`.

### Requirement: All ViewModels remain free of direct filesystem, HTTP, and process I/O

Every type in `KotobaSenpai.App.ViewModels` MUST delegate filesystem access, archive creation, HTTP requests, and external process execution to Core ports or domain/infrastructure services. Filesystem adapters (`FileLogger`, `LogRetentionPolicy`, `FileDiagnosticReporter`, and `DiagnosticBundleExporter`) SHALL reside in `KotobaSenpai.Platform.Windows` behind Core ports.

#### Scenario: ViewModels fail architecture tests if they touch System.IO or process/network APIs

- **WHEN** `KotobaSenpai.Architecture.Tests` inspects all types under `KotobaSenpai.App.ViewModels`
- **THEN** no ViewModel SHALL depend on `System.IO.File`, `System.IO.Directory`, `System.IO.Path`, `System.IO.Compression`, `System.Environment.SpecialFolder`, `System.Net.Http`, or `System.Diagnostics.Process`.

#### Scenario: Logging and diagnostic file adapters reside in Platform.Windows

- **WHEN** `DependencyDirectionTests` verifies the placement of `ILogger`, `IDiagnosticReporter`, and `IDiagnosticBundleExporter` implementations
- **THEN** the ports SHALL reside in `KotobaSenpai.Core` and the file-backed implementations (`FileLogger`, `FileDiagnosticReporter`, `DiagnosticBundleExporter`) SHALL reside in `KotobaSenpai.Platform.Windows`.

### Requirement: Composition root is modularized by feature

`DesktopComposition` SHALL remain the sole DI container boundary (`ValidateOnBuild = true`, `ValidateScopes = true`), and service registrations MUST be decomposed into feature- or layer-scoped internal registration modules under `KotobaSenpai.App.Composition` (e.g., Core workflows/domain, Windows platform adapters, WPF presentation surfaces, and Desktop ViewModels) so independent features do not collide in one monolithic registration method.

#### Scenario: Modular registration keeps strict DI validation and scope isolation intact

- **WHEN** `CompositionRootTests` builds the service provider from `DesktopComposition.ConfigureServices`
- **THEN** container validation (`ValidateOnBuild` and `ValidateScopes`) MUST succeed with zero missing dependencies and preserve window-scope isolation while spreading registrations across feature modules in `KotobaSenpai.App.Composition`.

### Requirement: Solution build settings and package versions are centralized

Shared MSBuild compiler settings (`ImplicitUsings`, `Nullable`, `TreatWarningsAsErrors` for source projects) MUST be centralized in `Directory.Build.props`, and all NuGet package versions across `src/`, `tests/`, and `tools/` MUST be managed centrally via `Directory.Packages.props` (`ManagePackageVersionsCentrally=true`).

#### Scenario: Adding or upgrading a NuGet package updates one central version entry

- **WHEN** `.csproj` files in `src/` and `tests/` are inspected
- **THEN** `<PackageReference>` items SHALL NOT specify inline `Version="..."` attributes, and `Directory.Packages.props` SHALL define the single authoritative `<PackageVersion>` for each package.

### Requirement: Architecture tests assert contracts instead of private implementation names

Architecture tests MUST enforce structural boundaries, dependency directions, and behavioral/type contracts rather than reflecting on private field names or private method names (such as `_sessionEpoch` or `LogWindowDiagnostics`).

#### Scenario: Internal refactoring of field or helper names does not trigger false-positive architecture failures

- **WHEN** a Core workflow or WPF window renames private fields or internal helper methods while preserving its required Core `SessionEpoch` dependency and separate diagnostics collaborator
- **THEN** `CoreSliceArchitectureTests` and `OverlaySeamArchitectureTests` MUST continue to pass without brittle private-symbol coupling.
