## Context

`WordPitchResolver.ApplyTo` resolves local and overridden pitch accents in two steps:
1. `SpanPitchResolver.Resolve` runs Tiers 1–4 (`ManualPitchOverrides` → Kanjium `pitch-accent.db` → `WhitelistedCounterPitchRules` → `MorphologicalPitchRules`). Because Tier 4 depends on UniDic's `AType`, `AModType`, and `AConType` from `SourceTokens`, `SpanPitchResolver` explicitly guards it with `!words[index].HasOverriddenReading` so stale homograph metadata from the rejected UniDic tokenization is never reused on a corrected reading.
2. When `HasOverriddenReading == true` and Tiers 1–3 miss, `WordPitchResolver` delegates to `GroupedWord.WithDictionaryWordPitch(IWordPitchLookup)` → `CorrectedWordPitch.Resolve`. `CorrectedWordPitch` uniquely aligns the reading change to one kanji source token and calls `UniDicTokenizer.FindWordPitch(token, correctedReading)`.

In `UniDicTokenizer.FindWordPitch`, the MeCab lattice scan (`ParseToLattice`) already visits every candidate `MeCabNode` for `source.Surface` matching the corrected `Kana`, yet two limitations discard necessary signal:
- Only `AType` positions (`IReadOnlyList<int>`) are returned; `AConType`, `AModType`, `CType`, and `CForm` are dropped.
- Strict `node.CType == source.ConjugationType` rejects valid homograph verb candidates that conjugate in a different paradigm while sharing the exact same surface and `CForm` (e.g., `行っ`: `五段-カ行` `いった` vs `五段-ワア行` `おこなっ` in `連用形-促音便`; `通っ`: `五段-ラ行` `とおっ` vs `五段-ワア行` `かよっ` in `連用形-促音便`).

Consequently, inflected or compound homographs whose conjugated surface is not listed verbatim in Kanjium fail to compute a unified `SpanPitch` via `MorphologicalPitchRules`, falling back to fragmented per-clause `CorrectedPitchAccents` or losing accent sandhi across auxiliaries (`た`, `て`, `かった`, etc.).

## Goals / Non-Goals

**Goals:**
- Perform a single MeCab lattice lookup per overridden word, returning full UniDic morphological metadata alongside base pitch positions.
- Reuse `MorphologicalPitchRules` directly without duplicating accent-sandhi logic.
- Safely match cross-`CType` inflecting homograph verbs (`動詞`/`形容詞`/`助動詞`) via a strict-then-relaxed `Pos1 + CForm` lattice scan.
- Preserve 100% of existing multi-clause idiom (`頭を垂れた`, `踵を返して`, `頭を振った`) and plain single-token (`頭` → `こうべ`) `WordPitch` + `CorrectedPitchAccents` behavior.
- Maintain strict fail-closed behavior whenever alignment is ambiguous, lattice lookup misses, or morphological metadata/rules are incomplete.

**Non-Goals:**
- Injecting `IWordPitchLookup` into `SpanPitchResolver` or changing the DI composition graph.
- Cross-span Accentual Phrase (noun + standalone particle) sandhi.
- Statistical or neural (ONNX/CRF) prosody fallback.
- Altering `MorphologicalPitchRules` rule semantics itself.

## Decisions

### 1. Extend `IWordPitchLookup` with `WordPitchCandidate` and a default interface method
Add a record and default method to `src/KotobaSenpai.Core/Tokenization/IWordPitchLookup.cs`:
```csharp
public sealed record WordPitchCandidate(
    IReadOnlyList<int> Positions,
    string AType,
    string AConType,
    string AModType,
    string ConjugationType,
    string ConjugationForm);

public interface IWordPitchLookup
{
    IReadOnlyList<int> FindWordPitch(Token source, string reading);

    IReadOnlyList<WordPitchCandidate> FindWordPitchCandidates(Token source, string reading)
    {
        var positions = FindWordPitch(source, reading);
        return positions.Count == 0
            ? []
            : [new WordPitchCandidate(positions, string.Join(',', positions), string.Empty, string.Empty,
                source.ConjugationType, source.ConjugationForm)];
    }
}
```
*Rationale*: Preserves source compatibility for existing test stubs implementing only `FindWordPitch`. Leaving `AConType` and `AModType` intentionally empty in the default adapter ensures test doubles cannot accidentally leak stale homograph morphological fields from `source` onto an overridden reading (preserving fail-closed semantics).

*Alternative considered*: Adding `IWordPitchLookup` as an optional constructor dependency on `SpanPitchResolver`. Rejected because misses on idioms (`頭を垂れた`) would query the MeCab lattice twice (once in `SpanPitchResolver` and again in `CorrectedWordPitch`), and `SpanPitchResolver` would lose its clean dictionary/rule-only boundary.

### 2. Two-pass MeCab lattice scan in `UniDicTokenizer.FindWordPitchCandidates`
In `src/KotobaSenpai.Platform.Windows/Japanese/UniDicTokenizer.cs`:
- **Pass 1 (strict)**: Match `node.Stat == MeCabNodeStat.Nor`, `node.Surface == source.Surface`, `Kana.ToHiragana(node.Kana) == normalizedReading`, `node.Pos1 == source.PartsOfSpeech.Pos1`, `node.CType == source.ConjugationType`, and `node.CForm == source.ConjugationForm`.
- **Pass 2 (relaxed `CType` fallback)**: Run only when Pass 1 returns 0 candidates AND `source.PartsOfSpeech.Pos1 is "動詞" or "形容詞" or "助動詞"` AND `!string.IsNullOrWhiteSpace(source.ConjugationForm) && source.ConjugationForm != "*"`. Match the same conditions except `node.CType` may differ from `source.ConjugationType`.
- **Candidate collection & deduplication**: Parse valid positions from `node.AType.Split(',')` via `PitchAccent.ParsePosition(variant, normalizedReading)`. Include a node if it yields at least one valid position OR carries usable morphological metadata (`AConType` or `AModType` non-empty and not `"*"`) so non-head suffixes/prefixes with `AType="*"` can participate in whole-span combination. Deduplicate identical candidates while preserving lattice order.
- `FindWordPitch` delegates to `FindWordPitchCandidates` and returns distinct flattened `Positions`.

*Alternative considered*: Relaxing `CType` unconditionally on all POS or relaxing `CForm`. Rejected because relaxing `CType` on non-inflecting POS or relaxing `CForm` risks cross-form misalignments (e.g., matching a `未然形` entry when the surface context is `連用形`).

### 3. Whole-span morphological derivation first inside `CorrectedWordPitch`
Extend `CorrectedWordPitchResolution` (`src/KotobaSenpai.Core/WordGrouping/CorrectedWordPitch.cs`) to:
```csharp
internal sealed record CorrectedWordPitchResolution(
    SpanPitch? SpanPitch,
    WordPitchReference? WordPitch,
    IReadOnlyList<PitchAccentSummary> Segments);
```
Inside `CorrectedWordPitch.Resolve(GroupedWord word, IWordPitchLookup lookup)`:
1. Run `FindChangedToken(word)` and verify `JapaneseText.ContainsKanji(token.Surface)`.
2. Call `lookup.FindWordPitchCandidates(token, correction.Reading)` once; return `null` if empty.
3. **Whole-span morphological attempt**: Compute `effectiveReading = Kana.ToHiragana(word.Reading)` and `spanMoraCount = PitchAccent.SplitMorae(effectiveReading).Count`. For each candidate in lattice order:
   - Construct substituted token variants for `SourceTokens[correction.TokenIndex]` using `candidate.Reading` (hiragana/kana from `correction.Reading`), `candidate.ConjugationType`, `candidate.ConjugationForm`, `candidate.AConType`, `candidate.AModType`, and each `basePosition` in `candidate.Positions` (or `"*"` if `candidate.Positions.Count == 0` when morphological metadata is present).
   - Run `MorphologicalPitchRules.ResolvePosition(substitutedTokens)` and collect every non-null result within `0 <= pos <= spanMoraCount`, deduplicating while preserving lattice order.
   - If at least one valid position is derived, return `new CorrectedWordPitchResolution(new SpanPitch(effectiveReading, derivedPositions, SpanPitchSource.MorphologicalRule), null, [])`.
4. **Fallback to `WordPitch` + `CorrectedPitchAccents`**: Flatten distinct `Positions` across all candidates (`wordPositions`). If `wordPositions.Count == 0`, return `null` (fail closed—never construct an empty `WordPitchReference`). Otherwise build `WordPitchReference(token.Surface, correction.Reading, wordPositions)` and `BuildSegments(...)`.
5. **Local inflection run for changed token inside `BuildSegments`**: When `index == changedTokenIndex` inside a longer multi-clause phrase (where whole-span failed closed due to an intervening particle), check whether the primary substituted token (`positions[0]`) satisfies `IsInflectingBase` and is followed by `IsInflectionContinuation` tokens. If `runEnd > index + 1` and `MorphologicalPitchRules.ResolvePosition(substitutedRun)` returns a valid position, emit one combined `PitchAccentSummary` for the run; otherwise emit the isolated changed-token `PitchAccentSummary`.

In `GroupedWord.WithDictionaryWordPitch`:
- If `resolved.SpanPitch is { } spanPitch`, return `WithSpanPitch(spanPitch)` (which clears `WordPitch` and `CorrectedPitchAccents`).
- Otherwise assign `WordPitch = resolved.WordPitch` and `CorrectedPitchAccents = resolved.Segments`.

`WordOverlaySession.WithLocalPitch` and `OverlayAnnotationLayer` already prefer `SpanPitch` whenever present, so no presentation or session changes are needed.

## Risks / Trade-offs

- **Candidate ordering & multi-position derivation**: When a corrected stem has multiple valid `AType` values (e.g., `0,2`), deriving whole-span positions for every valid base accent preserves all legitimate variants in lattice order, with the primary position first. → Mitigated by preserving order and deduplicating.
- **Ambiguous or multi-token overrides**: If an override changes multiple tokens simultaneously (or aligns ambiguously), `FindChangedToken` still returns `null` and fails closed. → Intentional safety boundary; no guessing.
- **Real UniDic numerical expectations**: Exact derived positions for real UniDic 3.1.0 cases (`おこなった`, `かよった`, `すいた`, `あいた`, `よけて`, `つらかった`/`からかった`) depend on UniDic 3.1.0's exact `aType`/`aModType`/`aConType` entries. → Must be verified directly against the local UniDic 3.1.0 dictionary during implementation before locking E2E test assertions.
