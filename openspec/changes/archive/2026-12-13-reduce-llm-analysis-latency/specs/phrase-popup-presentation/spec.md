## ADDED Requirements

### Requirement: Refresh open hover popup in-place on layout-preserving session updates
When `OverlayWindow.RenderCurrent` receives a new `WordOverlaySession` whose word list has identical count, word surfaces, and screen bounding rectangles as the currently rendered session (such as progressive per-segment completion arriving while the user is already hovering), the overlay SHALL update `OverlayHoverController` via `UpdateSession(session)` instead of resetting hover state via `StopHover()`. If a hover popup is currently visible for a word or phrase group, `UpdateSession` SHALL re-evaluate the hovered target against the new session and refresh its `DataContext` in-place without hiding or flickering the popup, while preserving full `StopHover()` reset whenever word text or geometry actually changes.

#### Scenario: Progressive analysis completion enriches an already-open popup without dismissing it
- **WHEN** the user opens a hover popup on a word or phrase during progressive publication and a subsequent `WordOverlaySession` with identical word surfaces and screen rectangles arrives carrying newly completed LLM meanings or translations
- **THEN** the popup remains visible without closing/reopening and its displayed content updates in-place to reflect the newly arrived annotations

#### Scenario: Text or layout change still resets hover state
- **WHEN** a new `WordOverlaySession` has different word count, surfaces, or bounding rectangles (e.g., new dialogue line or window resize)
- **THEN** `OverlayWindow` runs the full `StopHover()` and `Start(session)` cycle so stale popups do not linger over changed text
