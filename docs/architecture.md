# Architecture

KotobaSenpai uses five logical layers across the Core, Platform.Windows, Presentation.Wpf, App, and CLI projects. The Core assembly contains both application workflows and the domain ports they coordinate; the split below describes its internal dependency rule as well as the project boundaries.

```mermaid
flowchart BT
    corePorts["1. Core domain and ports"]
    coreFlows["2. Core application workflows and policies"]
    platform["3. Platform.Windows adapters"]
    presentation["4. Presentation.Wpf surfaces"]
    app["5. App host and composition root"]
    cli["5. CLI host"]

    coreFlows --> corePorts
    platform --> coreFlows
    platform --> corePorts
    presentation --> platform
    presentation --> coreFlows
    presentation --> corePorts
    app --> presentation
    app --> platform
    app --> coreFlows
    app --> corePorts
    cli --> platform
    cli --> coreFlows
    cli --> corePorts
```

`App` also has a build-only project reference to `CLI`; it does not consume CLI types. The layer numbers describe responsibility and dependency direction, not a one-project-per-layer mapping.

The edges show compile-time project references, except for `Core application workflows -> Core domain and ports`, which is enforced between namespaces in the Core assembly.

| Rule | Placement | Principle |
| --- | --- | --- |
| Core has no dependency on WPF, App, or Platform.Windows. | Domain rules, use cases, and ports live in `KotobaSenpai.Core`. | Dependency rule: policy stays independent of delivery and infrastructure details. |
| Core slices depend only on lower Core slices. | Geometry, threading, settings, OCR, analysis, overlay, and workflow are ordered by the architecture tests. | Stable dependencies: lower-level policy does not import higher-level orchestration. |
| Platform.Windows references Core and implements its ports. | Win32 window tracking, capture, shortcuts, settings, logging, diagnostics, update transport, and provider adapters live in `KotobaSenpai.Platform.Windows`. | Dependency inversion: adapters point to contracts owned by policy. |
| WPF surfaces live in Presentation.Wpf; App is the composition root. | Views and reusable windows are presentation concerns consuming only public `Platform.Windows` seams (no `InternalsVisibleTo`). `App/Composition/` modularizes wiring into `CoreDomainRegistration`, `PlatformAdapterRegistration`, `PresentationRegistration`, and `ViewModelRegistration`. | Separation of concerns and explicit modular composition keep framework setup at the system edge. |
| Native imports are confined to Platform.Windows. | P/Invoke and Win32 calls live beside the Windows adapter code; presentation and App code use Core ports (`IUiThread`, `IPopupMouseHook`, `ISupportWindowHost`, `IOverlayWindowRegistry`) and public Win32 host facades. | Keep operating-system details behind an infrastructure boundary and prevent native imports from spreading into UI code. |
| Build settings and NuGet versions are centralized. | Repository-wide `Directory.Build.props`, source-only `src/Directory.Build.props` (`TreatWarningsAsErrors`), and `Directory.Packages.props` (`ManagePackageVersionsCentrally`) keep compiler policy and package graphs uniform across projects. | Single source of truth for compiler strictness and third-party dependencies. |
| Agent-facing results carry a typed outcome. | `AgentApiResult.Code` and `LlmDetectionResult.Code` are `AgentResultCode` in Core; the snake_case wire value is produced by a Platform converter and the localized explanation is mapped in App. | Typed contracts: orchestration and pages compare outcomes, not protocol strings, while the serialized contract stays a stable, versioned format. |

## Threading And Interop

`IUiThread` is a Core port because Windows adapters and WPF presenters (including `WpfOverlayRenderer`, target tracking, automatic recognition, and global shortcuts) must marshal callbacks without taking a direct `Application.Current.Dispatcher` dependency. `WpfUiThread` implements that port in `Presentation.Wpf`, and `App` registers it as a singleton for the desktop process. This keeps threading testable across hosts and keeps `Dispatcher` out of `Core` and `Platform.Windows`.

Win32 interop belongs strictly to `Platform.Windows`, which exposes only public interop contracts and host facades (without `InternalsVisibleTo` to `Presentation.Wpf` or `App`). Specifically:
- `ISupportWindowHost` (`Core.TargetWindow`) is implemented by `Win32SupportWindowHost` (`Platform.Windows.Overlay`) so support windows never declare P/Invoke imports directly.
- `IOverlayWindowRegistry` (`Core.TargetWindow`) and its singleton `OverlayWindowRegistry` replace mutable static HWND state so tracked-window filtering and occlusion checks remain instance-scoped and isolated in tests.
- `IPopupMouseHook` (`Core.Overlay`) is implemented by `Win32PopupMouseHook` (`Platform.Windows.Overlay`) to decouple mouse hook installation from `PhrasePopup`.
- `IDiagnosticBundleExporter` (`Core.Diagnostics`) is implemented by `DiagnosticBundleExporter` (`Platform.Windows.Diagnostics`, alongside `FileDiagnosticReporter`, `FileLogger`, and `LogRetentionPolicy` in `Platform.Windows.Logging`) so `ViewModels` remain free of direct filesystem I/O.

## Workflow, Concurrency And Transport

`WordOverlayApplicationService` delegates projection/overlay updates to `WordOverlayPublisher` and background frame scheduling to `LatestPublicationQueue<TItem>`, while `WordOverlayWorkflowOptions` (`Core.Workflow`) groups optional workflow collaborators. Immediate cached previews are always published strictly before queuing asynchronous or synchronous final analysis, lock scopes only guard pure state transitions (never external callbacks or rendering), and `Dispose()` cancels and drains active workers cleanly.

Within `Core.PhraseAnalysis`, layout and rebinding responsibilities are decomposed into cohesive pure-function internal modules: `SentenceBlockLayout` (layout orchestration facade), `SentenceBoundaryMatcher` (completed sentence range retention), `OcrTextNormalizer` (margin noise, quote trimming, ruby detection, small-variant classification), `CharacterAlignment` (banded edit-distance alignment), and `TokenRebinder` (token window matching and ID rebinding).

For application updates, `GitHubAppUpdateSource` (`Platform.Windows.Updates`) consumes a shared managed `AppUpdateHttpClient` (`SocketsHttpHandler` configured with `PooledConnectionLifetime`) registered via `PlatformAdapterRegistration` instead of instantiating scoped `HttpClient` instances per request.

## Session Validity

One scoped `SessionEpoch` instance is shared by the recognition workflow, phrase-analysis cache, and session controller. Cache resets and session transitions advance its epoch; new automatic publications rotate an identity within the same epoch so later frames can supersede earlier UI publication without discarding reusable sentence analysis. Long-running work carries a snapshot and checks it before updating cache, session state, or the overlay. This puts validity state in Core and prevents each participant from maintaining an independent generation counter.
