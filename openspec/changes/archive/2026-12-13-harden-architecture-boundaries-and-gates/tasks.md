## 1. Centralized Build & Modular Composition Root

- [x] 1.1 Centralize shared compiler properties (`ImplicitUsings`, `Nullable`, `EnableWindowsTargeting` where applicable) in root `Directory.Build.props` and `TreatWarningsAsErrors` in `src/Directory.Build.props`, deduplicating repeated properties from `src/**/*.csproj` and `tests/**/*.csproj`.
- [x] 1.2 Create root `Directory.Packages.props` with `<ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally>` and `<PackageVersion>` entries for every NuGet dependency across `src/`, `tests/`, and `tools/`, removing inline `Version="..."` attributes from project files.
- [x] 1.3 Split `DesktopComposition.ConfigureServices` (`src/KotobaSenpai.App/Composition/DesktopComposition.cs`) into `CoreDomainRegistration.cs`, `PlatformAdapterRegistration.cs`, `PresentationRegistration.cs`, and `ViewModelRegistration.cs` under `KotobaSenpai.App.Composition`.
- [x] 1.4 Run `dotnet build KotobaSenpai.slnx -c Release` and `dotnet test tests/KotobaSenpai.App.Tests/KotobaSenpai.App.Tests.csproj -c Release --filter "FullyQualifiedName~CompositionRootTests"` + `KotobaSenpai.Architecture.Tests` to confirm zero warnings and intact DI validation.

## 2. Close Native-Import & ViewModel I/O Leaks

- [x] 2.1 Add `ISupportWindowHost` in `KotobaSenpai.Core.TargetWindow` (Layer 1) and implement `Win32SupportWindowHost` in `KotobaSenpai.Platform.Windows.Overlay` (wrapping cursor lookup, fullscreen detection, and monitor/owner positioning).
- [x] 2.2 Refactor `SupportCoordinator.cs`, `MascotControl.cs`, and `SupportWindow.xaml.cs` to use `ISupportWindowHost`, register it in `PlatformAdapterRegistration`, and delete `src/KotobaSenpai.App/Support/SupportWindows.cs`.
- [x] 2.3 Add `DiagnosticBundleFile` and `IDiagnosticBundleExporter` to `KotobaSenpai.Core.Diagnostics` (Layer 6), move `DiagnosticBundleExporter` and `FileDiagnosticReporter` into `KotobaSenpai.Platform.Windows.Diagnostics`, and move `FileLogger` and `LogRetentionPolicy` into `KotobaSenpai.Platform.Windows.Logging` (`LogConfiguration` stays in `App.Logging` as zero-I/O settings parsing for ViewModels).
- [x] 2.4 Update `SettingsPageViewModel` and `SettingsPage.xaml.cs` to consume injected `IDiagnosticBundleExporter`, removing `Environment.SpecialFolder.LocalApplicationData` path resolution and direct `System.IO` archive calls from `SettingsPageViewModel`.
- [x] 2.5 Expand `OverlaySeamArchitectureTests` to enforce zero `[DllImport]`/`[LibraryImport]` across `Core`, `Presentation.Wpf`, `App`, and `Cli`; add a `DependencyDirectionTests` rule forbidding `System.IO.File`, `System.IO.Directory`, `System.IO.Path`, `System.IO.Compression`, `System.Net.Http`, and `System.Diagnostics.Process` across all `KotobaSenpai.App.ViewModels`; update `Logging_Port_ResidesInCore_Implementation_ResidesInApp` (and affected tests in `App.Tests`/`Platform.Windows.Tests`) to reflect `Platform.Windows` placement.
- [x] 2.6 Verify `KotobaSenpai.Architecture.Tests`, `KotobaSenpai.Platform.Windows.Tests`, and `KotobaSenpai.App.Tests` (diagnostic/support/settings tests) pass in Release.

## 3. Decouple Presentation.Wpf Native & Dispatcher Seams

- [x] 3.1 Define `IOverlayWindowRegistry` and instance-based `OverlayWindowRegistry` in `KotobaSenpai.Core.TargetWindow` (Layer 1), register it in composition, and remove the static `src/KotobaSenpai.Platform.Windows/Overlay/OverlayWindowRegistry.cs`.
- [x] 3.2 Update `DesktopOverlayWindow`, `OverlayWindow`, `PhrasePopup`, `RegionSelectorWindow`, `WindowPickerCandidates`, `WindowOcclusionEvaluator`, and `WinEventTargetWindowTracker` (plus `PhrasePopupViewTests`, `RegionSelectorWindowTests`, `WindowPickerTests`) to use `IOverlayWindowRegistry`.
- [x] 3.3 Remove `[assembly: InternalsVisibleTo("KotobaSenpai.Presentation.Wpf")]` from `src/KotobaSenpai.Platform.Windows/Properties/AssemblyInfo.cs` and add an architecture test verifying `Platform.Windows` no longer grants `InternalsVisibleTo` to `Presentation.Wpf`.
- [x] 3.4 Inject `IUiThread` into `WpfOverlayRenderer` (`src/KotobaSenpai.Presentation.Wpf/Overlay/WpfOverlayRenderer.cs`), replacing all `Application.Current.Dispatcher.Invoke` and `_window.Dispatcher.Invoke` calls; update `PresentationRegistration` and `ShortcutPresentationTests.cs`.
- [x] 3.5 Extract `IPopupMouseHook` in `KotobaSenpai.Core.Overlay` (Layer 6) with `Win32PopupMouseHook` in `KotobaSenpai.Platform.Windows.Overlay` and update `PhrasePopup.MouseInput.cs` / `PhrasePopup.xaml.cs` so `Presentation.Wpf` no longer calls `PhrasePopupNativeMethods.SetWindowsHookEx` directly.
- [x] 3.6 Replace brittle private-member-name reflection in `CoreSliceArchitectureTests.Recognition_and_phrase_analysis_use_the_shared_core_epoch` (`_sessionEpoch`) and `OverlaySeamArchitectureTests.Overlay_window_delegates_visual_diagnostics_to_an_independent_module` (`LogWindowDiagnostics`/`LogCanvasDiagnostics`) with contract-based type/dependency assertions.
- [x] 3.7 Verify `KotobaSenpai.Architecture.Tests` and `KotobaSenpai.Presentation.Wpf.Tests` pass in Release.

## 4. Workflow Concurrency, Constructor Hygiene & Update HTTP Transport

- [x] 4.1 Synchronize `_lastRecognizedText` access in `WordOverlayApplicationService` (`src/KotobaSenpai.Core/Workflow/WordOverlayApplicationService.cs`), track the `PublishLatestAsync` worker `Task`, link a service-lifetime `CancellationTokenSource`, and cancel/drain pending publications cleanly in `Hide()`, `Suspend()`, and `Dispose()`.
- [x] 4.2 Introduce `WordOverlayWorkflowOptions` in `KotobaSenpai.Core.Workflow` to replace the six optional nullable constructor parameters on `WordOverlayApplicationService`, and update `CoreDomainRegistration` and `Core.Tests` / `App.Tests` call sites cleanly.
- [x] 4.3 Add deterministic concurrency and disposal regression tests in `KotobaSenpai.Core.Tests` verifying concurrent `_lastRecognizedText` updates and clean cancellation/drain on `Dispose()`.
- [x] 4.4 Introduce `AppUpdateHttpClient` (`SocketsHttpHandler` with `PooledConnectionLifetime`) in `KotobaSenpai.Platform.Windows.Updates` and wire `GitHubAppUpdateSource` through a managed shared transport in `PlatformAdapterRegistration` instead of scoped `new HttpClient()`.
- [x] 4.5 Verify `KotobaSenpai.Core.Tests` and `KotobaSenpai.Platform.Windows.Tests` pass in Release.

## 5. Split PhrasePopupThemeTests & Promote Deterministic UI Tests to PR Gate

- [x] 5.1 Refactor `tests/KotobaSenpai.App.Tests/ConfigurationProcessFixture.cs` to dispatch individual presentation scenarios (`KOTOBA_DESKTOP_SCENARIO`) rather than executing all 8+ checks in one batch.
- [x] 5.2 Split `PhrasePopupThemeTests.cs`, `AboutPagePresentationTests.cs`, `RegionSelectionOverlayTests.cs`, `ShortcutPresentationTests.cs`, and `SupportPresentationTests.cs` into independent test classes and `[Fact]`/`[Theory]` methods covering popup theming, main startup, window selection, settings/onboarding, about page, support layout, overlay suspension, and region selection.
- [x] 5.3 Isolate OS-foreground and `SendInput`-dependent checks (`NativeShortcutAcceptanceTests`, focus-gated shortcut recording, and active-window focus transitions in `SupportPresentationTests`) with `[Trait("Category", "InteractiveDesktop")]` and `if (host.Activate() && host.IsActive)` capability guards.
- [x] 5.4 Update `.github/workflows/ci.yml`: change `Test / App` filter from `FullyQualifiedName!~PhrasePopupThemeTests` to `Category!=InteractiveDesktop`, and change `desktop-acceptance` filter to `Category=InteractiveDesktop`.
- [x] 5.5 Run `dotnet test tests/KotobaSenpai.App.Tests/KotobaSenpai.App.Tests.csproj -c Release --filter "Category!=InteractiveDesktop"` locally (and run `Category=InteractiveDesktop` on the local desktop session) to verify deterministic behavior.

## 6. Documentation Sync & Final End-to-End Verification

- [x] 6.1 Update `docs/architecture.md` and `docs/ci.md` to reflect the new ports (`ISupportWindowHost`, `IOverlayWindowRegistry`, `IPopupMouseHook`, `IDiagnosticBundleExporter`), `Platform.Windows` adapter locations, centralized build/CPM files, and the promoted `Test / App` PR gate.
- [x] 6.2 Run full solution validation (`dotnet build KotobaSenpai.slnx -c Release`, all 5 test projects with CI filters, offline asset prep if available + `dotnet publish`, and `./tests/Check-AgentCli.ps1`) and confirm zero warnings and all gating checks green.
