## Context

`TokenBoundarySpanResolver` deliberately keeps standalone particles (`助詞`) and noun-attaching auxiliaries (`助動詞`) as separate `GroupedWord` spans so users can underline, hover, and look up each word independently and so LLM `words[]` tables remain 1:1 aligned with local spans. However, because `SpanPitchResolver` and `MorphologicalPitchRules` operate strictly on one `GroupedWord` at a time:
1. Standalone particles (`が`, `を`, `に`, `で`, `まで`, `だけ`, `くらい`, `から`, `より`) never receive pitch dots on the overlay, leaving odaka vs. heiban hosts visually indistinguishable at the particle boundary (`花[2] + が` `LH↓L` vs. `鼻[0] + が` `LHH`).
2. `OverlayAnnotationLayer` draws the heiban trailing bar (`AddHeibanMarker`) at the end of a heiban host word even when an attached particle follows immediately, cutting off the flat plateau prematurely.
3. Accent-shifting particles/auxiliaries (`東京[0] + まで` vs. `京都[1] + まで`) cannot apply UniDic's `F1–F6` sandhi rules across the span boundary.

## Goals / Non-Goals

**Goals:**
- Keep `GroupedWord` span boundaries, `Rects`, `LookupKey`, underline hit-testing, hover popup lexical pitch (`WordMeaningView`), and LLM payloads 100% unchanged.
- Reuse `MorphologicalPitchRules`'s existing `F1–F6` and `M1/M2/M4` implementation via a single shared entry point.
- Compute and render authentic connected Accentual Phrase (文节) pitch contours on the overlay across `host content word + contiguous function span(s)`.
- Refresh phrase contours across the entire sentence word list whenever `WordOverlayPublisher.ApplyReadingOverrides` updates any word's reading or pitch.
- Stay strictly fail-closed on gaps, punctuation, ambiguous/unknown hosts, or unsupported `aConType`/`aModType` rules.

**Non-Goals:**
- Merging particles into clickable `GroupedWord` spans.
- Cross-content-word prosodic phrasing or sentence-level catathesis/downstep prediction between independent content words.
- Replacing hover popup lexical pitch with phrase-level contours.
- Adding statistical/ONNX prosody models or non-UniDic sandhi overrides beyond UniDic's `aConType`/`aModType`.

## Decisions

### 1. Separate overlay `AccentualPhrasePitch` from lexical `SpanPitch`
Add `src/KotobaSenpai.Core/Japanese/AccentualPhrasePitch.cs`:
```csharp
public sealed record AccentualPhrasePitch(
    string Reading,
    IReadOnlyList<bool> HighMorae,
    int PhraseAccentPosition,
    int PhraseMoraOffset,
    int PhraseMoraCount)
{
    public bool EndsHeibanPhrase
        => PhraseAccentPosition == 0
            && PhraseMoraCount > 1
            && PhraseMoraOffset + HighMorae.Count == PhraseMoraCount;
}
```
Add `public AccentualPhrasePitch? PhrasePitch { get; private init; }` and `internal GroupedWord WithPhrasePitch(AccentualPhrasePitch? phrasePitch)` to `GroupedWord` (resetting `PhrasePitch = null` in `WithEffectiveReading`). Do NOT propagate `PhrasePitch` into `WordMeaningView` or LLM payloads.

*Alternative considered*: Mutating `SpanPitch` on particles or merging particles into host `GroupedWord`s. Rejected because merging breaks per-word underline/hover/LLM alignment, and mutating `SpanPitch` would pollute the hover popup with phrase contours instead of lexical entries.

### 2. Share `MorphologicalPitchRules` via `ResolveAttachedFunctionPosition`
Add `internal static int? ResolveAttachedFunctionPosition(IReadOnlyList<string> hostMorae, int hostAccentPosition, string hostCategory, IReadOnlyList<Token> functionTokens)` in `src/KotobaSenpai.Core/WordGrouping/MorphologicalPitchRules.cs`.
- Validate `hostMorae.Count > 0`, `0 <= hostAccentPosition <= hostMorae.Count`, non-empty `hostCategory`, and `functionTokens.Count > 0`.
- Seed `moraeBuffer`, `accent`, and `category` directly from the pre-resolved host, then iterate `functionTokens` using the exact existing `TryFindFunctionRule` + `ApplyFunctionRule` + `TryApplyOptionalModification` logic (requiring every token in `functionTokens` to have `Pos1 is "助動詞" or "助詞"` and valid hiragana morae).
- *Rationale*: Zero duplicated `F1–F6` / `M1` / `M2` / `M4` rules, and any host tier (`ManualOverride`, `Dictionary`, `CounterRule`, `MorphologicalRule`, single-token `PitchAccentPosition`, or single-token `WordPitch`) can seed a phrase cleanly.

### 3. Strict contiguity & prefix fail-closed scanning in `AccentualPhrasePitchResolver`
Add `internal sealed class AccentualPhrasePitchResolver` (`src/KotobaSenpai.Core/WordGrouping/AccentualPhrasePitchResolver.cs`) with `ApplyTo(GroupedWord[] words)`:
1. First clear stale `PhrasePitch` (only retaining/assigning slices produced in the current pass).
2. Scan `words` left-to-right; check host eligibility via `TryResolveHost(word, out reading, out morae, out accent, out category)`:
   - Reject standalone function words (`Pos1 is "助詞" or "助動詞"`) and punctuation/whitespace as phrase heads.
   - Determine host accent from `word.SpanPitch?.Positions[0]`, else (when `!word.HasOverriddenReading && word.SourceTokens.Count == 1`) `word.Token.PitchAccentPosition`, else (when `word.SourceTokens.Count == 1`) `word.WordPitch?.Positions[0]`. Words with unknown whole-span pitch (including unresolved multi-clause idioms where `SpanPitch == null`) cannot start a phrase.
   - Map `hostCategory` from `word.SourceTokens[^1]` (or preceding stem if the span ends in a suffix/auxiliary whose effective category is `名詞`/`動詞`/`形容詞`/`形状詞`/`副詞`), returning `false` if unmappable.
3. Greedily inspect subsequent spans `j = i + 1, ...`:
   - Require `words[j].SegmentId == words[j - 1].SegmentId`.
   - Require strict UTF-16 contiguity: `LastTokenEnd(words[j - 1]) == FirstTokenStart(words[j])` (any comma, period, space, or line gap breaks the phrase).
   - Require `!words[j].HasOverriddenReading && words[j].SourceTokens.Count > 0 && words[j].SourceTokens.All(t => t.PartsOfSpeech.Pos1 is "助詞" or "助動詞")`.
   - Append `words[j].SourceTokens` to `attachedTokens` and call `MorphologicalPitchRules.ResolveAttachedFunctionPosition(hostMorae, hostAccent, hostCategory, attachedTokens)`. If `null` or out of bounds, stop before `j`.
4. Commit only when at least one function span attached (`phraseWords.Count >= 2`):
   - Compute `fullPattern = PitchAccent.BuildPattern(lastValidAccent, totalMoraCount)`.
   - Slice `fullPattern` by each member word's mora count (`SplitMorae(Kana.ToHiragana(member.Reading))`) and apply `member.WithPhrasePitch(new AccentualPhrasePitch(...))`.

### 4. Full-array refresh after `ApplyReadingOverrides`
- `WordPitchResolver.ApplyTo(GroupedWord[] words)` calls `AccentualPhrasePitchResolver.ApplyTo(words)` after resolving per-word pitches.
- Expose `internal void ApplyAccentualPhrases(GroupedWord[] words)` on `WordPitchResolver` (pure in-memory, zero SQLite/MeCab calls).
- At the end of `WordOverlayPublisher.ApplyReadingOverrides` (`src/KotobaSenpai.Core/Workflow/WordOverlayPublisher.cs`), call `pitchResolver?.ApplyAccentualPhrases(updatedWords)`. Because `ApplyReadingOverrides` patches `updatedWords[index]` only at overridden indices, calling `ApplyAccentualPhrases` on the full `updatedWords` array ensures adjacent untouched particles immediately reflect updated host contours (or clear stale `PhrasePitch` if the host pitch became unknown).

### 5. Overlay rendering & value-equality diffing in `OverlayAnnotationLayer`
In `src/KotobaSenpai.Presentation.Wpf/Overlay/OverlayAnnotationLayer.cs`:
- In `AddPitchAnnotations`: check `word.PhrasePitch` first. Build a `PitchAccentPattern` (or pass `morae`, `HighMorae`, and `showHeibanMarker: phrasePitch.EndsHeibanPhrase`) into `AddPatternAnnotations` → `AddColoredFurigana` / `AddPitchDots` so kanji furigana and kana pitch dots share the exact existing geometry/style code path, with `AddHeibanMarker` gated on `showHeibanMarker` rather than `pattern.AccentPosition == 0 && pattern.Morae.Count > 1`.
- In `OverlayAnnotationLayer.Matches`: explicitly compare `PhrasePitch` by value including `HighMorae.SequenceEqual(...)` (`PhrasePitch` holds `IReadOnlyList<bool>`, where default C# record equality compares list references rather than elements!).

## Risks / Trade-offs

- **UniDic `aConType` rules for specific particles (e.g., `の` after odaka nouns, `くらい`, `だけ`, `まで`)**: Real UniDic 3.1.0 entries determine which particle combinations resolve vs. fail closed. → Verify exact `aConType` behavior against the bundled UniDic 3.1.0 during implementation before locking E2E assertions; keep rule engine strictly faithful to UniDic rather than inventing ad-hoc overrides.
- **Collection equality in `OverlayAnnotationLayer.Matches`**: `IReadOnlyList<bool>` on `AccentualPhrasePitch` uses reference equality under default `record` `Equals`. → Explicitly check `SequenceEqual` on `HighMorae` in `Matches` and cover it with an incremental-render WPF unit test.
- **Multi-token inflected host category mapping**: When a host span ends in an auxiliary (e.g., `食べ + ない` followed by `から`), `MapHostCategory` must reflect the effective trailing grammatical category (`形容詞` for `助動詞-ナイ`, etc.) or fail closed cleanly. → Keep category mapping explicit and fail closed on unverified auxiliary endings.
