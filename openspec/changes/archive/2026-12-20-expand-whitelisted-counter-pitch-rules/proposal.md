## Why

`WhitelistedCounterPitchRules` currently covers only 5 counters (`週間`, `時間`, `年生`, `ヶ月` variants, `曜日`). High-frequency numeric expressions such as `人`, `回`, `枚`, `冊`, `本`, `個`, `分`, `円`, `年`, `日`, `歳`/`才`, and `階` miss Kanjium for most numbers above 3 and either split into separate numeral/counter spans or fall back to inaccurate readings (e.g., `3分` losing the numeral reading because JMdict lists multiple readings for `三分`, or UniDic assigning `ぷん` to `五分`).

## What Changes

- Expand `WhitelistedCounterPitchRules` from 5 to 17 counters (adding `人`, `回`, `枚`, `冊`, `本`, `個`, `分`, `円`, `年`, `日`, `歳`/`才`, `階`) with deterministic NHK 2016 readings (sokuon, rendaku, irregular day/person/age forms) and accent positions for numbers 1–99 and `何`.
- Enforce strict suffix validation in `WhitelistedCounterPitchRules.ResolvePosition` (e.g., `分` accepts only `ふん`/`ぷん` and never `ぶん`/`ぶ`, preserving `十分(じゅうぶん[3])` and `十二分(じゅうにぶん)`).
- Add a targeted fallback in `TokenBoundarySpanResolver.ResolveSegment` when a normalized Arabic-digit counter span hits multiple JMdict readings (leaving `reading == null` while a source token has empty UniDic reading, e.g., `3分` → `三分`), delegating to `WhitelistedCounterPitchRules.DeriveReading`.
- Keep Kanjium dictionary lookup strictly higher priority than counter rules, and continue rejecting unwhitelisted counters (e.g., `三軒`) and out-of-range numbers.

## Capabilities

### New Capabilities

None.

### Modified Capabilities

- `pitch-accent-display`: Expand Layer 3 whitelisted counter rules in `整词优先的分层离线音调解析` to cover all 17 counters with NHK pitch rules and strict suffix guards.
- `word-grouping`: Expand `Token-boundary dictionary spans` to merge/derive readings for the 12 new counters and add the Arabic-digit multi-reading fallback.

## Impact

- `src/KotobaSenpai.Core/Japanese/WhitelistedCounterPitchRules.cs`
- `src/KotobaSenpai.Core/Dictionary/TokenBoundarySpanResolver.cs`
- Tests in `SpanPitchResolverTests.cs` and `PitchAccentEndToEndIntegrationTests.cs`
- No changes to dictionary schemas, LLM payloads, or hover popup layouts.
