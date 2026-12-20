## 1. Expanded Counter Rules

- [x] 1.1 Expand `WhitelistedCounterPitchRules.cs` with the 12 new counters (`人`, `回`, `枚`, `冊`, `本`, `個`, `分`, `円`, `年`, `日`, `歳`/`才`, `階`), including NHK 2016 readings, `RetractCounterPrefixAccent`, irregular forms, and strict suffix validation (rejecting `ぶん`/`ぶ` for `分`).

## 2. Arabic-Digit Multi-Reading Fallback

- [x] 2.1 Add the targeted `WhitelistedCounterPitchRules.DeriveReading` fallback in `TokenBoundarySpanResolver.ResolveSegment` when a normalized Arabic-digit counter hits multiple JMdict readings and leaves empty UniDic source token readings.

## 3. Verification

- [x] 3.1 Update existing `三冊` unwhitelisted-counter placeholder tests in `SpanPitchResolverTests.cs` and `PitchAccentEndToEndIntegrationTests.cs` to use `三軒`.
- [x] 3.2 Add unit tests covering readings, sokuon/rendaku, NHK pitch positions, `ぶん` rejection, and unwhitelisted fail-closed cases for all 12 new counters in `SpanPitchResolverTests.cs`.
- [x] 3.3 Add real UniDic 3.1.0 E2E tests covering all 12 new counters (including `3分` and `12日`/`14日`) and `十分(じゅうぶん[3])` preservation in `PitchAccentEndToEndIntegrationTests.cs`.
