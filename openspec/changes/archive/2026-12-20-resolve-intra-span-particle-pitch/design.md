## Context

The previous change (`add-accentual-phrase-pitch-layer`) introduced `AccentualPhrasePitch` and `AccentualPhrasePitchResolver` to link contiguous `host content word + function word(s)` across adjacent `GroupedWord` spans. Real UniDic 3.1.0 inspection revealed two remaining gaps visible in the overlay:

1. **Intra-span particles and auxiliaries**: JMdict-merged idioms and multi-token spans (e.g., `頭を垂れた`, `踵を返して`, `頭を振った`, `目の当たりにする`, `あっという間に`) live inside a single `GroupedWord` with `SpanPitch == null`. Because `AccentualPhrasePitchResolver` only runs across spans, `を` inside those spans never receives a connected pitch dot, and the preceding noun (`頭`, `踵`) draws a premature heiban bar. This affects both reading-overridden idioms (using `CorrectedPitchAccents`) and unoverridden multi-token spans (e.g., `頭を振った` reverted to `あたまをふった`).
2. **Na-adjective (`形状詞`) attachment rules in UniDic 3.1.0**: `助動詞-ダ` (`に`, `だ`, `な`, `で`, `だっ`, `だろう`, `なら`) and `です` encode `名詞%F*` in `aConType` without a separate `形状詞%F*` entry. Consequently, `MorphologicalPitchRules.TryFindFunctionRule` fails closed on `静かに` (`形状詞 + 助動詞-ダ 連用形-ニ`) and prevents cross-span phrase attachment for `綺麗+に`, `静か+だ`, and `静か+です`.

At the same time, `PhrasePopupViewModel.BuildCorrectedMemberWords` relies on `CorrectedPitchAccents` keeping `頭` (`こうべ`) separate from `を` so it can match `WordPitch("頭", "こうべ", [0, 3])` and display multi-variant `頭⓪ (LHH / LHH↓)` plus `垂れた① (H↓LL)`.

## Goals / Non-Goals

**Goals:**
- Resolve na-adjective (`形状詞`) + `助動詞-ダ` / `です` attachments via exact-first `形状詞` → `名詞%` fallback in `MorphologicalPitchRules`, and allow `助動詞-ダ` `連用形-ニ` spans to act as `名詞` hosts for subsequent particles.
- Compute intra-span connected pitch slices (`GroupedWord.PhraseSegments`) for multi-token spans that lack `SpanPitch` and cross-span `PhrasePitch`, covering both overridden idioms (`CorrectedPitchAccents`) and unoverridden multi-token spans.
- Render `PhraseSegments` in `OverlayAnnotationLayer` with accurate connected dots, no premature heiban bars, and value/sequence equality in `OverlayAnnotationLayer.Matches`.
- Keep `CorrectedPitchAccents`, `PitchAccents`, `WordPitch`, `WordMeaningView`, and `PhrasePopupViewModel` strictly lexical so hover popups remain unchanged.

**Non-Goals:**
- Changing JMdict/UniDic span-grouping boundaries, `Rects`, `LookupKey`, or LLM provider payloads.
- Merging `頭 + を` inside `CorrectedPitchAccents` or `PitchAccents`.
- Adding ML/statistical accent models, downstep/accentual-phrase merging between independent content words, or overriding `aConType` rules beyond the verified UniDic `形状詞` → `名詞%` convention.

## Decisions

1. **Separate overlay-only `PhraseSegments` property instead of mutating `CorrectedPitchAccents` / `PitchAccents`**
   - *Choice*: Add `public sealed record AccentualPhraseSegment(string Surface, int SurfaceOffset, string Reading, AccentualPhrasePitch? Pitch)` and `public IReadOnlyList<AccentualPhraseSegment> PhraseSegments { get; init; } = []` on `GroupedWord` (public because `KotobaSenpai.Core` only exposes internals to `KotobaSenpai.Core.Tests`).
   - *Rationale*: Mirrors the exact separation already established by `PhrasePitch`. `PhrasePopupViewModel` continues matching `WordPitch.Surface == segment.Surface` to preserve `頭⓪ (LHH / LHH↓)` and `垂れた① (H↓LL)` without polluting popup member cards with `頭を`.
   - *Alternative rejected*: Merging `頭 + を` directly in `CorrectedPitchAccents` would break `WordPitch` matching and change popup labels and existing unit/E2E assertions.

2. **Exact-first `形状詞` → `名詞%` fallback in `MorphologicalPitchRules.TryFindFunctionRule`**
   - *Choice*: Split `rawAConType` once, try exact category match first, and only when exact match fails for `"形状詞"`, retry with `"名詞"`.
   - *Rationale*: Matches UniDic 3.1.0's actual `aConType` table (`名詞%F1` on `助動詞-ダ`, `名詞%F2@1` on `です`) while preserving priority if a future token carries an explicit `形状詞%` entry.
   - *Host category*: Map `助動詞-ダ` with `ConjugationForm == "連用形-ニ"` to `"名詞"` in `MapHostCategory` so a merged `静かに` span can continue attaching to following particles like `は` or `も`.

3. **Distinct resolution paths for overridden vs. unoverridden intra-span units**
   - *Overridden (`HasOverriddenReading == true`)*: Align `CorrectedPitchAccents` strictly to contiguous slices of `SourceTokens` (fail closed to `[]` on any mismatch or fewer than 2 segments), then greedily attach contiguous unoverridden function-word units using `MorphologicalPitchRules.ResolveAttachedFunctionPosition`.
   - *Unoverridden (`HasOverriddenReading == false`)*: Walk `SourceTokens` and greedily extend valid content-word hosts with contiguous `助詞`/`助動詞` tokens using `MorphologicalPitchRules.ResolvePosition(candidateTokens)` (not `ResolveAttachedFunctionPosition`) so token-level `AModType` (such as `垂れ(M4@1) + た`) is preserved.
   - *Empty when unchanged*: If no internal attachment succeeds (`attachedAny == false`), return `[]` so spans like `いい天気` stay on the existing rendering path with zero overhead.

4. **Fail-closed and stale-data clearing**
   - Clear both `PhrasePitch` and `PhraseSegments` at the top of `AccentualPhrasePitchResolver.ApplyTo`, and clear `PhraseSegments = []` in `GroupedWord.WithDictionaryWordPitch`, `WithSpanPitch`, and `WithEffectiveReading`.
   - Overlay checks `PhraseSegments` after `SpanPitch` and before `HasOverriddenReading`, falling back to `AddMonochromeFurigana` for any segment whose `Pitch` is `null`.

## Risks / Trade-offs

- [Potential change in `SpanPitch` for existing `形状詞 + 助動詞` spans] → Verify all existing real UniDic 3.1.0 tests in `PitchAccentEndToEndIntegrationTests`.
- [Multi-token `PhraseSegment` surface spanning wrapped lines] → Existing `FuriganaLayout.GetSpanParts` already handles multi-token span slices by surface offset and line geometry; verify rendering roles and offsets in WPF tests.
- [Incremental repaint missing slice updates] → Add explicit `PhraseSegmentsEquals` value/sequence comparison in `OverlayAnnotationLayer.Matches` and cover it with a dedicated WPF test.
