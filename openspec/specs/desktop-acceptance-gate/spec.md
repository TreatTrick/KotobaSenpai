# desktop-acceptance-gate Specification

## Purpose

Define the split between deterministic WPF presentation tests that gate pull requests and interactive OS-foreground desktop acceptance tests.

## Requirements

### Requirement: Desktop presentation checks are decomposed into independent tests

The checks previously bundled inside the monolithic `PhrasePopupThemeTests` cross-process fixture (`PhrasePopupThemeTests.cs`, `AboutPagePresentationTests.cs`, `RegionSelectionOverlayTests.cs`, `ShortcutPresentationTests.cs`, and `SupportPresentationTests.cs`) MUST be split into independently selectable test classes and `[Fact]`/`[Theory]` methods so each UI surface, theme transition, and overlay interaction can run and fail in isolation.

#### Scenario: Each presentation area runs as its own xUnit test case

- **WHEN** `dotnet test tests/KotobaSenpai.App.Tests/KotobaSenpai.App.Tests.csproj` discovers test cases
- **THEN** popup theming, main startup presentation, window selection presentation, settings/onboarding presentation, about page presentation, support presentation, overlay suspension, region selection overlay, and native shortcut checks SHALL be distinct test cases rather than one combined `[Fact]`.

### Requirement: Deterministic presentation tests gate every pull request

All deterministic WPF visual, theme, FluentLight, layout, diagnostic dialog, overlay suspension, and region selection tests MUST execute inside the required `Test / App` CI job and block PR merges via the `Gate` job. The blanket `FullyQualifiedName!~PhrasePopupThemeTests` exclusion in `.github/workflows/ci.yml` MUST be removed.

#### Scenario: PR Gate fails on deterministic WPF presentation or theme regressions

- **WHEN** a pull request introduces a regression in `PhrasePopup` theming, `OverlayWindow` suspension/region interaction, `SettingsPage`, `OnboardingPage`, or `AboutPage` presentation
- **THEN** the required `Test / App` CI job MUST execute those deterministic tests and fail the `Gate` check.

### Requirement: Interactive OS-foreground tests are explicitly categorized and capability-guarded

Only tests that depend on OS-granted foreground window activation or real global `SendInput` keyboard injection SHALL be tagged with `[Trait("Category", "InteractiveDesktop")]`. Any foreground activation assertion in those tests MUST guard with an activation capability check (e.g., `if (host.Activate() && host.IsActive)`) and MUST NOT assert byte-exact stability of the global OS foreground handle against unrelated desktop processes. The PR `Test / App` job SHALL filter `Category!=InteractiveDesktop`, while the `Desktop acceptance` job SHALL execute `Category=InteractiveDesktop`.

#### Scenario: Unattended CI runners do not flake on OS foreground lock

- **WHEN** `Test / App` runs with `--filter "Category!=InteractiveDesktop"` on an unattended `windows-latest` runner
- **THEN** zero tests SHALL fail due to OS foreground-lock denial, while `Desktop acceptance` runs `Category=InteractiveDesktop` cleanly with guarded activation checks.
