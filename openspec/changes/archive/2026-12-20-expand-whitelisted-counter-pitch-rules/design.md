## Context

`WhitelistedCounterPitchRules` currently supports 5 counters (`週間`, `時間`, `年生`, `ヶ月` variants, `曜日`), which all follow the uniform accent formula `prefixMoraCount + 1`. Probing real UniDic 3.1.0 and `pitch-accent.db` showed that the 12 additional everyday counters (`人`, `回`, `枚`, `冊`, `本`, `個`, `分`, `円`, `年`, `日`, `歳`/`才`, `階`) are mostly absent from Kanjium beyond 1–3, frequently remain split across separate tokens, or fall back to wrong readings (e.g., `3分` has empty reading on `3` because JMdict lists multiple readings for `三分`; `五分` gets `ぷん` from UniDic).

## Goals / Non-Goals

**Goals:**
- Support deterministic NHK 2016 reading derivation and pitch accent resolution for `人`, `回`, `枚`, `冊`, `本`, `個`, `分`, `円`, `年`, `日`, `歳`/`才`, and `階` across 1–99 and `何` (preserving the existing 5 counters unchanged).
- Protect ambiguous readings like `十分` (`じゅうぶん[3]`) and `十二分` (`じゅうにぶん`) by restricting `分` pitch resolution to `ふん`/`ぷん` only.
- Fix normalized Arabic-digit counter spans that hit multiple JMdict readings (e.g., `3分` → `さんぷん`).

**Non-Goals:**
- Supporting numbers ≥ 100, decimals, leading-zero strings, or non-whitelisted counters (e.g., `三軒`).
- Replacing Kanjium dictionary entries where exact matches already exist.
- Guessing between `ぷん` and `ぶん` on kanji `分` forms that already have valid dictionary readings.

## Decisions

1. **Counter-specific NHK 2016 pitch rules with `RetractCounterPrefixAccent`**
   - *Choice*: Introduce `RetractCounterPrefixAccent(IReadOnlyList<string> prefixMorae)` which retracts one mora from the end of the prefix when the final mora is a special mora (`っ`, `ん`, `ー`) or `う` following a U-vowel mora (handling `きゅう`, `じゅう`). Apply per-counter rules:
     - Existing 5 (`週間`, `時間`, `年生`, `ヶ月` variants, `曜日`): `prefixMoraCount + 1`.
     - `回`: `何` → `1`, `2` → `0`, others → `prefixMoraCount + 1`.
     - `枚`, `冊`, `本`, `個`, `分` (`ふん`/`ぷん`), `円`, `年`, `歳`/`才` (`さい`): `RetractCounterPrefixAccent(prefixMorae)` (`はたち` → `1`).
     - `階`: `何` → `1`, `1..99` → `0`.
     - `人`: `ひとり` → `2`, `ふたり` → `3`, `何` → `1`, `units == 4` → `0`, `units is 3 or 5` (or `しちにん`/`くにん`) → `prefixMoraCount + 1`, others → `RetractCounterPrefixAccent(prefixMorae)`.
     - `日`: irregular `ついたち`/`ここのか` → `4`, `いつか` → `3`, `ふつか/みっか/よっか/むいか/なのか/ようか/とおか/はつか` → `0`, `じゅうよっか` → `3`, `にじゅうよっか` → `5`, `何` → `1`, others (`〜にち`) → `RetractCounterPrefixAccent(prefixMorae)`.
   - *Rationale*: Matches standard NHK 2016 broadcast accents with zero external data.

2. **Strict suffix allowlist in `ResolvePosition`**
   - *Choice*: Each counter validates that `reading` ends with one of its valid suffixes (`ふん`/`ぷん` for `分`, `ほん`/`ぽん`/`ぼん` for `本`, `かい`/`がい` for `階`, `にん` or exact `ひとり`/`ふたり` for `人`, `にち` or exact irregular days for `日`, `さい` or exact `はたち` for `歳`/`才`).
   - *Rationale*: Guarantees `十分(じゅうぶん)` and `十二分(じゅうにぶん)` keep their dictionary pitch and never collide with minute rules.

3. **Targeted Arabic-digit multi-reading fallback in `TokenBoundarySpanResolver.ResolveSegment`**
   - *Choice*: Only when `reading is null && canStartNumber && source.Any(token => string.IsNullOrEmpty(token.Reading))`, call `WhitelistedCounterPitchRules.DeriveReading` on the concatenated surface.
   - *Rationale*: Fixes `3分` (where UniDic leaves `3` reading empty and JMdict returns multiple readings for `三分`) without affecting kanji spans or single-reading normalized hits like `1週間`.

## Risks / Trade-offs

- [Existing tests using `三冊` as an unwhitelisted counter placeholder] → Update those two fixtures to `三軒` (`SpanPitchResolverTests.cs` and `PitchAccentEndToEndIntegrationTests.cs`).
- [Pitch rule mismatch with Kanjium for numbers 1–3] → Kanjium runs at Layer 2 before Layer 3 (`CounterRule`), so dictionary entries continue to take priority.
