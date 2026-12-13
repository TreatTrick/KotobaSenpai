## Context

KotobaSenpai is a Windows WPF desktop + CLI application organized into five layers (`Core`, `Platform.Windows`, `Presentation.Wpf`, `App`, `Cli`) with 70 automated `NetArchTest` rules, 20 ordered Core capability slices (`Layer 0`–`Layer 7`), `IDE0130` namespace/folder parity, `TreatWarningsAsErrors`, and a single PR `Gate` in `.github/workflows/ci.yml`.

An architectural audit scored the current design at **8.4 / 10**. Reaching **9.5+ / 10** requires closing six remaining structural, test-gate, and concurrency gaps without altering user-visible UI behavior, OCR/LLM quality, or the `KotobaSenpai.Cli` JSON wire contract:

| Gap | Current Location | Target State | Expected Score Uplift |
| --- | --- | --- | --- |
| App P/Invoke leak | `App/Support/SupportWindows.cs` (7 `user32.dll` imports) | Behind Core/Platform adapter; P/Invoke forbidden in `Core`/`Presentation.Wpf`/`App`/`Cli` | Decoupling 8.5 -> 9.6 |
| Presentation-Platform static coupling & `Application.Current` | `OverlayWindowRegistry` (`InternalsVisibleTo`), `PhrasePopupNativeMethods` in `PhrasePopup.MouseInput.cs`, `Application.Current.Dispatcher` in `WpfOverlayRenderer` | Injectable `IOverlayWindowRegistry` (`Core.TargetWindow`), `IPopupMouseHook`, and `IUiThread` | Decoupling + Testability |
| ViewModel I/O & adapter placement | `SettingsPageViewModel` (`LocalApplicationData` + static `DiagnosticBundleExporter`); `FileLogger`/`FileDiagnosticReporter` in `App` | `IDiagnosticBundleExporter` in `Core.Diagnostics`; file adapters in `Platform.Windows`; ViewModel I/O prohibition test | Decoupling + Maintainability |
| Excluded desktop acceptance fixture | `PhrasePopupThemeTests` (867 lines across 5 partial files, 1 combined `[Fact]`) excluded from PR `Gate` | Split into independent deterministic facts inside `Test / App`; only OS-foreground/SendInput tests under `Category=InteractiveDesktop` | Testability 8.5 -> 9.6, Gate Stability 8.4 -> 9.5 |
| Parallel merge friction & brittle arch tests | 279-line `DesktopComposition.cs`, repeated `.csproj` metadata/versions, 10-param `WordOverlayApplicationService`, `_sessionEpoch`/`LogWindowDiagnostics` reflection | Feature-modular `App.Composition`, `Directory.Build.props` + `Directory.Packages.props`, cohesive workflow options record, contract-based arch tests | Maintainability 8.2 -> 9.4 |
| Concurrency & HTTP transport edge cases | Unsynchronized `_lastRecognizedText` + untracked `PublishLatestAsync()` in `WordOverlayApplicationService`; scoped `new HttpClient()` for `GitHubAppUpdateSource` | Thread-safe `_lastRecognizedText`, tracked/cancellable worker lifecycle, pooled `SocketsHttpHandler` factory | Stability 8.4 -> 9.6 |

## Goals / Non-Goals

**Goals:**
- Enforce zero `[DllImport]`/`[LibraryImport]` outside `KotobaSenpai.Platform.Windows` via `OverlaySeamArchitectureTests`.
- Remove `[assembly: InternalsVisibleTo("KotobaSenpai.Presentation.Wpf")]` from `src/KotobaSenpai.Platform.Windows/Properties/AssemblyInfo.cs` and make overlay HWND registration, popup mouse hooking, and UI thread marshaling injectable.
- Move all filesystem-backed adapters (`FileLogger`, `LogRetentionPolicy`, `FileDiagnosticReporter`, `DiagnosticBundleExporter`) to `Platform.Windows` and forbid direct `System.IO` file/directory/path/compression, `HttpClient`, and `Process` usage in all `App.ViewModels`.
- Split `PhrasePopupThemeTests` so deterministic WPF visual/theme/overlay tests run inside the required PR `Gate`, leaving only genuine OS-foreground/SendInput tests under `[Trait("Category", "InteractiveDesktop")]`.
- Reduce merge conflicts via modular composition registration and centralized MSBuild/NuGet files (`Directory.Build.props` + `Directory.Packages.props`).
- Harden `WordOverlayApplicationService` concurrency/disposal and `GitHubAppUpdateSource` HTTP pooling.

**Non-Goals:**
- Redesigning WPF UI layouts, FluentLight styles, or localization copy.
- Changing OCR models, JMdict/UniDic/pitch logic, or LLM prompts/protocols.
- Modifying `KotobaSenpai.Cli` JSON input/output schemas or exit codes.
- Refactoring `FluentLight` visual tree helpers unless needed for test decoupling.

## Decisions

### Decision 1: Confine Support Win32 P/Invokes behind a Core/Platform Host Contract
- **Choice**: Define `ISupportWindowHost` in `KotobaSenpai.Core.TargetWindow` (or `KotobaSenpai.Core.Overlay` if strictly UI-support positioning—prefer `KotobaSenpai.Core.TargetWindow` Layer 1 or `KotobaSenpai.Core.Overlay` Layer 6; `App.Support` is above Core so Layer 6 `KotobaSenpai.Core.Overlay` or a dedicated `ISupportWindowPlacement` contract in `Platform.Windows` vs Core works, and placing `ISupportWindowHost` in `KotobaSenpai.Core.TargetWindow` keeps all window/monitor geometry in Layer 1 alongside `ScreenRect`/`WindowTarget`). Implement `Win32SupportWindowHost` in `KotobaSenpai.Platform.Windows.Overlay` encapsulating `GetCursorScreenPosition()`, `IsForegroundFullScreen()`, and `PositionWindowNearOwner(nint windowHandle, nint ownerHandle, double widthDip, double heightDip, bool centerOnOwner)`.
- **Alternative considered**: Keeping `SupportWindows` in `Presentation.Wpf` — rejected because `Presentation.Wpf` is already required to have zero native imports by `OverlaySeamArchitectureTests`.
- **Update sites**: `SupportCoordinator.cs`, `MascotControl.cs`, `SupportWindow.xaml.cs`, `DesktopComposition`, delete `src/KotobaSenpai.App/Support/SupportWindows.cs`. Expand `OverlaySeamArchitectureTests.AssertNoNativeImports` to assert zero P/Invokes across `Core`, `Presentation.Wpf`, `App`, and `Cli`.

### Decision 2: Injectable Presentation-Platform Seams (`IOverlayWindowRegistry`, `IUiThread`, `IPopupMouseHook`)
- **Choice 2a (`IOverlayWindowRegistry`)**: Define `IOverlayWindowRegistry` + thread-safe instance implementation `OverlayWindowRegistry` in `KotobaSenpai.Core.TargetWindow` (Layer 1 — lower than `Ocr`, `Overlay`, and `Workflow`, and already referenced by `Platform.Windows.Capture` and `Platform.Windows.Overlay`). Register `IOverlayWindowRegistry` as scoped (per desktop window scope) or singleton in `DesktopComposition`. Update `DesktopOverlayWindow`, `OverlayWindow`, `PhrasePopup`, and `RegionSelectorWindow` to accept `IOverlayWindowRegistry?` (non-null in DI, optional default null or no-op in isolated view constructors if needed by parameterless XAML/tests, or injected explicitly in tests), and update `WindowPickerCandidates`, `WindowOcclusionEvaluator`, `WinEventTargetWindowTracker` plus `PhrasePopupViewTests`, `RegionSelectorWindowTests`, and `WindowPickerTests`. Remove `[assembly: InternalsVisibleTo("KotobaSenpai.Presentation.Wpf")]` from `src/KotobaSenpai.Platform.Windows/Properties/AssemblyInfo.cs`.
  - **Alternative considered**: Placing `IOverlayWindowRegistry` in `Core.Overlay` (Layer 6) — rejected because `Platform.Windows.Capture` (`WindowPickerCandidates`) and `Platform.Windows.Overlay` (`WinEventTargetWindowTracker`, `WindowOcclusionEvaluator`) implement `TargetWindow` (Layer 1) contracts; keeping the registry in `Core.TargetWindow` avoids inverted slice semantics.
- **Choice 2b (`IUiThread` in `WpfOverlayRenderer`)**: Inject `IUiThread` into `WpfOverlayRenderer` (and fall back cleanly only if an explicit test/legacy constructor provides `IUiThread`; better yet, require `IUiThread` in the primary constructor and update the single caller `ShortcutPresentationTests.cs:115` and `DesktopComposition`). Replace all `Application.Current.Dispatcher.Invoke` and `_window.Dispatcher.Invoke` calls with `_uiThread.Invoke(...)`.
- **Choice 2c (`IPopupMouseHook`)**: Define `IPopupMouseHook` (and `PopupMouseEvent` / `PopupMouseAction` value types) in `KotobaSenpai.Core.Overlay` (Layer 6), and implement `Win32PopupMouseHook` in `KotobaSenpai.Platform.Windows.Overlay` wrapping `SetWindowsHookEx` / `UnhookWindowsHookEx` / `WindowFromPoint`. `PhrasePopup` consumes `IPopupMouseHook?` (resolved via DI for production overlay windows, mockable in `Presentation.Wpf.Tests`). This eliminates direct `PhrasePopupNativeMethods` coupling from `PhrasePopup.MouseInput.cs` and `PhrasePopup.xaml.cs`.

### Decision 3: `IDiagnosticBundleExporter` Port, Adapter Migration, and ViewModel I/O Purity
- **Choice**:
  - Define `DiagnosticBundleFile` and `IDiagnosticBundleExporter` in `KotobaSenpai.Core.Diagnostics` (Layer 6).
  - Move `DiagnosticBundleExporter` (implementing `IDiagnosticBundleExporter`, taking `logsDirectory` and `diagnosticsDirectory` in its constructor), `FileDiagnosticReporter`, `FileLogger`, and `LogRetentionPolicy` into `KotobaSenpai.Platform.Windows` (`Diagnostics` and `Logging` folders/namespaces).
  - Inject `IDiagnosticBundleExporter` into `SettingsPageViewModel`, removing `Environment.GetFolderPath(LocalApplicationData)` and static `DiagnosticBundleExporter` calls from the ViewModel.
  - Add a new rule in `DependencyDirectionTests` asserting that *all* `KotobaSenpai.App.ViewModels` types do not depend on `System.IO.File`, `System.IO.Directory`, `System.IO.Path`, `System.IO.Compression`, `System.Net.Http`, or `System.Diagnostics.Process` (generalizing the existing `AboutPageViewModel` rule while still permitting ViewModels to catch `IOException` thrown by Core ports).
  - Update `DependencyDirectionTests.Logging_Port_ResidesInCore_Implementation_ResidesInApp` -> `Logging_Port_ResidesInCore_Implementation_ResidesInPlatform` (and corresponding `using` directives) so architecture tests stay aligned with the cleaner adapter placement.
- **Alternative considered**: Keeping `FileLogger` and `DiagnosticBundleExporter` in `App` and only injecting an interface from `App.Diagnostics` — rejected because `App` is the composition root, not the infrastructure layer, and keeping concrete file adapters in `Platform.Windows` matches `SettingsService`, `JmdictSqliteRepository`, and `UniDicDictionaryInstaller`.

### Decision 4: Decompose `PhrasePopupThemeTests` and Promote Deterministic UI Tests into PR `Gate`
- **Choice**:
  - Refactor `ConfigurationProcessFixture.cs` so `KOTOBA_DESKTOP_SCENARIO` (or per-test STA dispatcher helper when no process isolation is required) runs individual presentation scenarios rather than one mega-batch `CheckDesktopPresentationAsync()`. Evaluate which scenarios truly require a fresh process (global `Application.Current` + `ApplicationThemeManager.Apply` static dictionary mutation vs isolated `Window`/`UserControl` tests): scenarios mutating `Application.Current` / `ApplicationThemeManager` can launch `ConfigurationProcessFixture` per scenario (or group deterministic theme tests by scenario) with `< 5s` per test, OR run in dedicated STA process invocations per `[Fact]`.
  - Split the 5 partial files (`PhrasePopupThemeTests.cs`, `AboutPagePresentationTests.cs`, `RegionSelectionOverlayTests.cs`, `ShortcutPresentationTests.cs`, `SupportPresentationTests.cs`) into independent test classes/facts:
    1. Deterministic (PR-gating): `PhrasePopupThemeTests`, `MainContentStartupPresentationTests`, `WindowSelectionPresentationTests`, `SettingsPresentationTests` (excluding live focus-recording if focus-dependent), `OnboardingPresentationTests`, `AboutPagePresentationTests`, `SupportLayoutPresentationTests`, `OverlaySuspensionTests`, `RegionSelectionOverlayTests`.
    2. Interactive OS-dependent (`[Trait("Category", "InteractiveDesktop")]`): `NativeShortcutAcceptanceTests` (`CheckNativeShortcuts` using `SendInput`), `ShortcutFocusRecordingTests` (if `IsKeyboardFocused` requires foreground), and `SupportPopupActivationTests` (asserting `if (host.Activate() && host.IsActive)`).
  - Update `.github/workflows/ci.yml`:
    - `Test / App`: replace `filter: FullyQualifiedName!~PhrasePopupThemeTests` with `filter: Category!=InteractiveDesktop`.
    - `desktop-acceptance`: replace `--filter "FullyQualifiedName~PhrasePopupThemeTests"` with `--filter "Category=InteractiveDesktop"`.
  - Update `docs/ci.md` to document the completed promotion and remaining `InteractiveDesktop` boundary.

### Decision 5: Modularize `DesktopComposition` & Centralize Build/Package Management
- **Choice**:
  - Split `DesktopComposition.ConfigureServices` (`src/KotobaSenpai.App/Composition/DesktopComposition.cs`) into four cohesive `internal static` registration classes in `KotobaSenpai.App.Composition`:
    - `CoreDomainRegistration.cs` (Session, SentenceSegmenter/TokenBuilder, WordGrouping, PhraseAnalysis, WordOverlayApplicationService, RecognitionSessionController, Preferences)
    - `PlatformAdapterRegistration.cs` (WGC capture, MeikiOCR, WinEvent tracker, AutoRecognition, Shortcuts, JMdict/PitchAccent SQLite, UniDic, LLM HTTP/protocols, FileLogger, Diagnostics, AppUpdate, SupportHost)
    - `PresentationRegistration.cs` (`WpfUiThread`, `WpfOverlayRenderer`, `RegionSelectorWindow`, `FluentThemeService`, `LocalizationHost`)
    - `ViewModelRegistration.cs` (All ViewModels, `SupportService`, `RecognitionStartup`, `DesktopSession`)
  - `DesktopComposition` stays the single entry point owning `ServiceProvider` and `IServiceScope`, preserving `CompositionBoundaryTests` (`ValidateOnBuild = true`, `ValidateScopes = true`).
  - Add root `Directory.Packages.props` (`<ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally>`) with `<PackageVersion>` entries, remove inline `Version="..."` from all 10 `.csproj` files, and centralize `<ImplicitUsings>enable</ImplicitUsings>`, `<Nullable>enable</Nullable>`, `<EnableWindowsTargeting>true</EnableWindowsTargeting>` in `Directory.Build.props` plus `<TreatWarningsAsErrors>true</TreatWarningsAsErrors>` in `src/Directory.Build.props`.

### Decision 6: Harden Concurrency, Constructor Fan-In, Update HTTP Transport, and Architecture Tests
- **Choice 6a (`WordOverlayApplicationService` concurrency & lifecycle)**:
  - Guard `_lastRecognizedText` reads/writes under a dedicated lock (`_stateGate` or existing `_publicationGate`) so `OnSentenceTranslationChanged`, `OnExplanationLanguageChanged`, `Hide()`, `RecognizeAndShowAsync`, `BeginChangedAndShowAsync`, and `ResumeAndShowAsync` never race.
  - Track the background `PublishLatestAsync()` task (`private Task? _publicationWorker;`) and own a `private CancellationTokenSource _disposeCts = new();` linked with incoming `CancellationToken`s in `QueuedPublication` (and cancelled on `Hide()`, `Suspend()`, `Dispose()`), plus expose `internal Task DrainPublicationsAsync()` (or `IAsyncDisposable`) for deterministic shutdown/testing. Cancel superseded `_pendingPublication` cleanly instead of leaving an untracked fire-and-forget loop.
- **Choice 6b (Constructor fan-in)**:
  - Introduce `public sealed record WordOverlayWorkflowOptions(IDiagnosticReporter? Diagnostics = null, ISettingsService? Settings = null, ITargetWindowTracker? Tracker = null, IExplanationLanguagePreferences? ExplanationLanguage = null, SentenceTranslationPreferences? SentenceTranslation = null, WordPitchResolver? PitchResolver = null)` in `KotobaSenpai.Core.Workflow`, reducing `WordOverlayApplicationService` from 10 constructor parameters (6 optional) to 5 parameters (`recognizer`, `grouping`, `overlay`, `phraseOrchestrator`, `WordOverlayWorkflowOptions? options = null`).
  - Keep `SettingsPageViewModel` / `RecognitionPageViewModel` constructors explicit (required by `CompositionBoundaryTests`), while evaluating grouping tightly related preference objects only if it keeps `CompositionBoundaryTests` explicit-dependency invariants clear.
- **Choice 6c (`GitHubAppUpdateSource` HTTP pooling)**:
  - Introduce `AppUpdateHttpClient.Create()` (in `KotobaSenpai.Platform.Windows.Updates`, using `SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(2) }`) registered as a named/typed singleton or shared factory in `PlatformAdapterRegistration`, rather than instantiating unmanaged `new HttpClient()` per window scope.
- **Choice 6d (Contract-based architecture tests)**:
  - In `CoreSliceArchitectureTests.Recognition_and_phrase_analysis_use_the_shared_core_epoch`, assert constructor/dependency types (e.g., `WordOverlayApplicationService`, `RecognitionSessionController`, and `PhraseAnalysisOrchestrator` take or expose `SessionEpoch` and have no competing generation counter types/fields) without pinning exact private field name `_sessionEpoch`.
  - In `OverlaySeamArchitectureTests.Overlay_window_delegates_visual_diagnostics_to_an_independent_module`, assert `OverlayWindow` holds a dependency on `OverlayDiagnostics` and `OverlayDiagnostics` is independent of `Window`/`OverlayWindow`, instead of hardcoding deleted private method names `"LogWindowDiagnostics"` / `"LogCanvasDiagnostics"`.

## Risks / Trade-offs

- **[Risk] Splitting `PhrasePopupThemeTests` into separate processes increases CI `Test / App` duration** → Keep pure control/overlay checks in-process on dedicated STA threads where `Application.Current` is not mutated, and use process isolation only for tests that initialize `new Application()` or mutate `ApplicationThemeManager` global resources.
- **[Risk] Moving `FileLogger` / `DiagnosticBundleExporter` to `Platform.Windows` breaks existing test helpers or `App` diagnostics tests** → Update `KotobaSenpai.App.Tests` / `Platform.Windows.Tests` references in the same phase and run all 5 test suites immediately after each move.
- **[Risk] Central Package Management (`Directory.Packages.props`) interacts with `tools/*` or `artifacts/*` projects** → Place `Directory.Packages.props` at repo root and ensure `tools/` `.csproj` files also omit inline `Version` (or opt out if any transient scratch project exists outside solution). Check `artifacts/` / `.codex/tmp/` folders so standalone scratch `.csproj` files don't break `dotnet build KotobaSenpai.slnx`. (Wait: `artifacts/` and `.codex/tmp/` might look up parent `Directory.Packages.props` if built standalone; test `KotobaSenpai.slnx` and `Check-AgentCli.ps1` explicitly).
- **[Risk] `Core.TargetWindow` receiving `IOverlayWindowRegistry` could violate `CoreSliceArchitectureTests` if `OverlayWindowRegistry` references higher layers** → Keep `IOverlayWindowRegistry` and `OverlayWindowRegistry` using only `nint` / `IReadOnlySet<nint>` (zero dependencies on any other Core slice).

## Migration Plan

Execute in 6 independently verifiable phases so `KotobaSenpai.slnx` builds with zero warnings and all gating tests pass at the end of every phase:
1. **Phase 1**: Centralize `Directory.Build.props` + `Directory.Packages.props`, and split `DesktopComposition.cs` into feature registration modules.
2. **Phase 2**: Confine `SupportWindows` P/Invokes to `Platform.Windows`, introduce `IDiagnosticBundleExporter` in `Core.Diagnostics`, migrate `FileLogger`/`LogRetentionPolicy`/`FileDiagnosticReporter`/`DiagnosticBundleExporter` to `Platform.Windows`, and upgrade `OverlaySeamArchitectureTests` + `DependencyDirectionTests`.
3. **Phase 3**: Introduce `IOverlayWindowRegistry` in `Core.TargetWindow` and `IPopupMouseHook` in `Core.Overlay`, inject `IUiThread` into `WpfOverlayRenderer`, remove `InternalsVisibleTo("KotobaSenpai.Presentation.Wpf")`, and replace brittle private-name reflection in architecture tests.
4. **Phase 4**: Harden `WordOverlayApplicationService` concurrency/worker lifecycle + `WordOverlayWorkflowOptions`, add concurrency/disposal tests, and pool `GitHubAppUpdateSource` `HttpClient`.
5. **Phase 5**: Decompose `PhrasePopupThemeTests` into independent test classes, isolate `Category=InteractiveDesktop`, and promote deterministic presentation tests into `.github/workflows/ci.yml` PR `Gate`.
6. **Phase 6**: Update `docs/architecture.md` and `docs/ci.md`, run full Release build, all 5 test suites, and `Check-AgentCli.ps1` end-to-end.
