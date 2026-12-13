## Context

Skipping isolated high-frequency basic particles and basic auxiliaries from LLM `words[]` output cuts generated output tokens by ~35–45% per sentence while keeping full `Segment text` and `token table` input context intact. However, relying solely on hardcoded static glossaries for Simplified Chinese and English prevents users with custom explanation languages (e.g., `French`, `Korean`, `Cantonese`, or `Classical Chinese`) from receiving the same latency reduction, because `custom-translation-language` strictly forbids silently falling back to Chinese or English explanations.

Because the canonical set of isolated basic particles and auxiliaries is tiny and fixed (23 entries total), we can lazily generate all 23 entries once per custom language via a single structured LLM request on first recognition, validate them, and persist them locally under `%LOCALAPPDATA%\KotobaSenpai\particle-glossary\` so every subsequent sentence and every future app session enjoys 0 ms, zero-cloud-token particle lookup.

## Goals / Non-Goals

**Goals:**
- Support **any** custom explanation language identically to built-in Chinese and English after a single non-blocking background warmup.
- Keep `KotobaSenpai.Core` free of filesystem, HTTP, and WPF dependencies via clean DDD ports (`IParticleGlossaryStore`, `IParticleGlossaryGenerator`).
- Preserve strict `custom-translation-language` guarantees: saving settings triggers zero LLM calls, cache keys respect trimmed `EffectiveLanguage`, and uncached custom languages never silently fall back to Chinese/English.
- Reuse existing `LlmProtocolRegistry`, `ILlmProtocol` (all 5 protocols), `LlmHttpClient`, and `LlmConfiguration` without duplicating wire-protocol code.

**Non-Goals:**
- Do **not** pre-generate glossaries on settings save or startup.
- Do **not** skip nuance/compound particles (`こそ`, `さえ`, `ばかり`, `のに`, etc.) or multi-token merged spans (`でも`, `について`, `頭を垂れる`).
- Do **not** block the first sentence waiting for glossary warmup.

## Decisions

### D1. Canonical 23-Entry Catalog & Built-in Languages (`BasicParticleCatalog`)
- Define the immutable canonical catalog in `KotobaSenpai.Core/PhraseAnalysis/BasicParticleCatalog.cs`:
  - 19 particles (`Pos1 == "助詞"`): `は`, `が`, `を`, `の`, `に`, `で`, `へ`, `と`, `も`, `や`, `か`, `ね`, `よ`, `な`, `わ`, `さ`, `ぞ`, `ぜ`, `て`.
  - 4 auxiliaries (`Pos1 == "助動詞"`): `だ`, `です`, `た`, `ます`.
- Key entries by `(string Surface, string Pos1)` so `BasicParticleCatalog` never mistakes a noun or verb stem for a particle/auxiliary, and only matches single-token unmerged spans (`TokenIds.Count == 1`, `!JapaneseText.ContainsKanji(Surface)`).
- Expose `CatalogVersion` (e.g., `"v1"` or hash of the ordered 23 `(Surface, Pos1)` pairs) so future catalog additions automatically invalidate stale disk caches.
- Built-in static glossaries cover Simplified Chinese (`"Simplified Chinese"`, `"Chinese"`, `"简体中文"`, `"中文"`, `"zh-CN"`) and English (`"English"`, `"en"`), resolved synchronously in 0 ms without touching disk or `IParticleGlossaryGenerator`.

### D2. DDD Ports & Coordinator (`ParticleGlossaryService`)
- **`IParticleGlossaryStore` (`KotobaSenpai.Core`)**:
  - `bool TryLoad(string language, out IReadOnlyDictionary<(string Surface, string Pos1), BasicParticleEntry> entries)`
  - `void Save(string language, IReadOnlyDictionary<(string Surface, string Pos1), BasicParticleEntry> entries)`
- **`IParticleGlossaryGenerator` (`KotobaSenpai.Core`)**:
  - `Task<IReadOnlyDictionary<(string Surface, string Pos1), BasicParticleEntry>?> GenerateAsync(string explanationLanguage, CancellationToken cancellationToken = default)`
  - Returns `null` on missing key, transport/HTTP error, or invalid payload rather than throwing through recognition.
- **`ParticleGlossaryService` (`KotobaSenpai.Core`)**:
  - Thread-safe coordinator holding:
    - In-memory dictionary `_cache` keyed by trimmed `EffectiveLanguage` (`StringComparer.Ordinal`).
    - `_inFlight` dictionary (`HashSet<string>` / `Dictionary<string, Task>`) ensuring at most 1 concurrent background warmup per language.
    - `_cooldowns` dictionary mapping `language -> (DateTimeOffset RetryAfter, string ConfigFingerprint)` for failure backoff.
  - **Lookup / Warmup flow on `TryGetEntries(string language, string? configFingerprint, out IReadOnlyDictionary<...> entries)`**:
    1. Trim `language`; check `BasicParticleCatalog.TryGetBuiltIn(language, out entries)` -> return `true`.
    2. Check in-memory `_cache` -> return `true`.
    3. Check `_store?.TryLoad(language, out entries)`: if hit and passes 23-key validation, store in `_cache` and return `true`.
    4. On miss: check `_inFlight` and `_cooldowns` (if `configFingerprint` changed, clear old cooldown immediately). If eligible and `_generator is not null`, start detached background warmup task (`_ = WarmupAsync(language, configFingerprint)`) and immediately return `false` so the caller includes basic particles in the current LLM `words[]` request.
  - **Validation on warmup completion**:
    - Every one of the 23 canonical `(Surface, Pos1)` keys must exist with non-whitespace `Pos`, `Meaning`, and `Grammar` within `ParsedWordMeaning.MaxPosLength`, `MaxMeaningLength`, and `MaxGrammarLength`.
    - Only if all 23 entries pass validation: commit to `_cache` and persist via `_store.Save(...)`; otherwise treat as failure and set cooldown (e.g., 60 seconds).

### D3. Disk Persistence Layout & Atomic Writes (`JsonFileParticleGlossaryStore`)
- Directory: `Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "KotobaSenpai", "particle-glossary")`.
- Filename: lowercase hex SHA-256 of UTF-8 trimmed `language` + `".json"` (safe ASCII path for any Unicode language string such as `"Français (formal)/v1"`).
- JSON schema:
  ```json
  {
    "schemaVersion": 1,
    "catalogVersion": "v1",
    "language": "French",
    "entries": [
      { "surface": "は", "pos1": "助詞", "pos": "...", "meaning": "...", "grammar": "..." }
    ]
  }
  ```
- Atomic write: serialize to `<hash>.json.<guid>.tmp` in the target directory, flush, then `File.Move(tmp, target, overwrite: true)` (cleaning up `.tmp` on failure).
- Any I/O error, `JsonException`, `schemaVersion != 1`, `catalogVersion != BasicParticleCatalog.CatalogVersion`, `language != trimmedLanguage`, or missing key causes `TryLoad` to return `false` cleanly.

### D4. Integration with `PhrasePromptBuilder` & `PhraseRunAssembler`
- When preparing/executing a phrase analysis request for `EffectiveLanguage`:
  - `PhraseAnalysisRequest` carries or consults `ParticleGlossaryService`:
    - If `TryGetEntries` returns `true`, `PhrasePromptBuilder` omits spans matching `BasicParticleCatalog` from the `Locally recognized contiguous word chunks` table (still keeping full `Segment text` and `token table`) and `PhraseRunAssembler` synthesizes their `WordMeaningView` locally for successful segments.
    - Note: to handle an edge case where warmup completes *between* prompt preparation and response assembly, `PhraseAnalysisRequest` should capture a boolean `bool SkippedBasicParticles` (or `IReadOnlyDictionary<(string Surface, string Pos1), BasicParticleEntry>? BasicGlossary`) when built so request and response assembly always stay 100% consistent for a given call!
  - `LlmConnectionDetector.CreateSample()` keeps `SkippedBasicParticles = false` so connection checks always validate real provider word output.

### D5. Cross-Protocol Generator (`LlmParticleGlossaryGenerator`)
- Lives in `KotobaSenpai.Platform.Windows/Llm/` and uses `ISettingsService` (`LlmConfiguration.Read`), `HttpClient`, `LlmProtocolRegistry`, and `ILlmProtocol`.
- Sends a single compact structured request asking the model to populate `entries[]` (`surface`, `pos1`, `pos`, `meaning`, `grammar`) for all 23 canonical Japanese particles/auxiliaries in the target `ExplanationLanguage`, using each protocol's structured output mechanism (OpenAI Responses strict `json_schema`, Chat Completions `json_object` + example, Anthropic forced tool `return_glossary` / `return_groups`, Gemini `responseJsonSchema` / `response_format`) and the same non-thinking defaults and HTTP 400 tuning fallback.
- Remember: `ContributionConventionTests` requires all C# identifiers, exception messages, and log strings to be ASCII English.

## Risks / Trade-offs

- **[Risk: Custom language warmup fires one extra small request on the user's very first recognition]** → Mitigation: Only happens once per custom language across all future restarts; runs asynchronously in the background without blocking sentence 1; consumes ~600 output tokens once to save ~300–500 output tokens on every subsequent sentence forever.
- **[Risk: User configures an invalid API key or offline endpoint when trying a custom language]** → Mitigation: Warmup failure is silent (logged at Debug/Warning only), writes nothing to disk, and backs off for 60 seconds (resetting immediately if `LlmConfiguration` changes).
- **[Risk: Background warmup runs concurrently with `Dispose()` or shutdown]** → Mitigation: `ParticleGlossaryService` implements `IDisposable` with a disposal `CancellationTokenSource` so in-flight HTTP warmup cancels cleanly on app exit.
