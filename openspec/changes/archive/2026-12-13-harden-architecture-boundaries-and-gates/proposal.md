## Why

KotobaSenpai already maintains a strong baseline architecture (8.4/10: 5-layer project split, 20-slice Core DAG, 70 NetArchTest rules, ~1:1 test-to-code ratio, and a single CI `Gate`), but an architectural audit identified six concrete gaps preventing a 9.5+/10 rating across decoupling, merge/modification testability, long-term maintainability, and runtime stability:

1. **Unchecked `App` P/Invoke leak**: `src/KotobaSenpai.App/Support/SupportWindows.cs` declares seven `[DllImport("user32.dll")]` calls because `OverlaySeamArchitectureTests` only inspects `Presentation.Wpf`.
2. **Tight presentation-to-platform coupling**: `Presentation.Wpf` calls static Win32 helpers directly (`OverlayWindowRegistry` via `InternalsVisibleTo`, `PhrasePopupNativeMethods.SetWindowsHookEx` in `PhrasePopup.MouseInput.cs`), and `WpfOverlayRenderer` invokes `Application.Current.Dispatcher` directly instead of the `IUiThread` Core port.
3. **Inconsistent ViewModel and adapter I/O boundaries**: `SettingsPageViewModel` resolves `LocalApplicationData` paths and calls static `DiagnosticBundleExporter`, while `FileLogger`, `LogRetentionPolicy`, `FileDiagnosticReporter`, and `DiagnosticBundleExporter` reside in `App` rather than `Platform.Windows`.
4. **Excluded desktop acceptance gate**: The 867-line monolithic `PhrasePopupThemeTests` fixture (spanning 5 partial files and 8+ checks in one cross-process `[Fact]`) is excluded from the required PR `Gate` in `.github/workflows/ci.yml`, leaving theme, layout, and overlay regressions unblocked before merge.
5. **Parallel-merge hotspots & brittle architecture assertions**: `DesktopComposition.cs` concentrates all service registrations in a single 279-line file, `.csproj` files duplicate target/compiler/package versions without `Directory.Packages.props`, several core constructors (`WordOverlayApplicationService`, `RecognitionPageViewModel`, `SettingsPageViewModel`) have high parameter fan-in, and two architecture tests reflect on private field/method names (`_sessionEpoch`, `LogWindowDiagnostics`).
6. **Concurrency and HTTP transport edge cases**: `WordOverlayApplicationService._lastRecognizedText` is read/written across threads without synchronization and `PublishLatestAsync()` is launched untracked without cancellation on `Dispose()`, while `GitHubAppUpdateSource` receives a raw scoped `new HttpClient()`.

## What Changes

- **Boundary Closure**: Confine all P/Invoke declarations strictly to `Platform.Windows` (enforced across `Core`, `Presentation.Wpf`, `App`, and `Cli`); decouple `Presentation.Wpf` from static Win32 state and `Application.Current.Dispatcher` via `IUiThread`, `IOverlayWindowRegistry`, and `IPopupMouseHook`; move filesystem adapters (`FileLogger`, `LogRetentionPolicy`, `FileDiagnosticReporter`, `DiagnosticBundleExporter`) to `Platform.Windows` and forbid direct filesystem/HTTP/process I/O across all `App.ViewModels`; remove `[assembly: InternalsVisibleTo("KotobaSenpai.Presentation.Wpf")]` from `Platform.Windows`.
- **Desktop Acceptance Gate**: Decompose `PhrasePopupThemeTests` into independent, deterministic presentation/overlay test classes promoted into the required PR `Gate`, isolating only OS-foreground and `SendInput`-dependent checks under `[Trait("Category", "InteractiveDesktop")]` with activation capability guards.
- **Merge-Friction & Build Centralization**: Split `DesktopComposition.ConfigureServices` into feature-scoped registration modules inside `KotobaSenpai.App.Composition`, centralize shared MSBuild settings in `Directory.Build.props`, and adopt Central Package Management (`Directory.Packages.props`).
- **Concurrency, Constructor & Transport Hardening**: Synchronize `_lastRecognizedText` and track/cancel the `PublishLatestAsync` worker lifecycle in `WordOverlayApplicationService`, group optional/ancillary workflow collaborators into a cohesive contract to reduce constructor fan-in, and use a managed pooled `HttpClient` transport for `GitHubAppUpdateSource`.
- **Architecture Guardrail Upgrade**: Replace private-member-name reflection in architecture tests with contract-based assertions and add automated rules for repository-wide P/Invoke confinement and ViewModel I/O purity.

## Capabilities

### New Capabilities
- `architecture-boundaries`: Repository-wide native-import confinement, ViewModel I/O prohibition, injectable presentation-native seams (`IUiThread`, `IOverlayWindowRegistry`, `IPopupMouseHook`), modular composition root, centralized MSBuild/NuGet configuration, and contract-based architecture tests.
- `desktop-acceptance-gate`: Decomposed deterministic WPF presentation and overlay tests promoted into the required PR `Gate`, with OS-foreground-dependent checks isolated under `[Trait("Category", "InteractiveDesktop")]`.
- `workflow-concurrency-and-transport`: Thread-safe recognition state, tracked/cancellable background publication lifecycle in `WordOverlayApplicationService`, cohesive collaborator contracts for high-fan-in constructors, and managed `HttpClient` transport for app updates.

### Modified Capabilities
- `diagnostic-bundle-export`: Introduce Core port `IDiagnosticBundleExporter` and `DiagnosticBundleFile` in `KotobaSenpai.Core.Diagnostics` (Layer 6), move the local file/ZIP adapter to `KotobaSenpai.Platform.Windows.Diagnostics`, and remove direct `System.IO` path/archive calls from `SettingsPageViewModel`.

## Impact

- **Affected Projects**: `KotobaSenpai.Core`, `KotobaSenpai.Platform.Windows`, `KotobaSenpai.Presentation.Wpf`, `KotobaSenpai.App`, `KotobaSenpai.Cli` (via build props/architecture checks), and all 5 test projects (`Core.Tests`, `Architecture.Tests`, `Platform.Windows.Tests`, `Presentation.Wpf.Tests`, `App.Tests`).
- **Build & CI Files**: `Directory.Build.props`, new `Directory.Packages.props`, all `.csproj` files, `.github/workflows/ci.yml`, `docs/architecture.md`, and `docs/ci.md`.
- **Non-Goals**: No user-visible UI redesign, no changes to OCR/tokenizer/LLM recognition accuracy or prompts, and no breaking changes to the `KotobaSenpai.Cli` JSON wire schema or exit codes.
