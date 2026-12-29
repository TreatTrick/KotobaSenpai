# Token Cost Estimate Notes (`US$0.075 / 30 min`)

This note documents the methodology and assumptions behind the illustrative cost example cited in `README.md` (`~US$0.075` / `~¥0.50` for 30 minutes of *Witch on the Holy Night* / 魔法使いの夜 using **DeepSeek V4.1 Flash**).

> **Transparency disclaimer:** This is an empirical single-session estimate, not a fixed rate or benchmark guarantee. No raw provider invoice or full per-request token log archive is committed in this repository; actual billing depends on provider pricing, cache hit rates, reading pace, explanation language, and model selection.

## Session Assumptions

| Factor | Estimate | Notes |
| --- | --- | --- |
| Reading duration | 30 minutes | Typical visual-novel reading pace |
| Unique dialogue segments | ~120 – 180 segments | 4 – 6 new sentences per minute; repeated/unchanged frames hit the local OCR frame cache and `PhraseAnalysisCache` |
| System prompt & prefix | Reusable cached prefix | Sent identically across requests so provider prompt caching applies after warm-up |
| Output tokens / segment | ~200 – 400 tokens | Concise contextual word meanings, grammar notes, optional phrase groups, and optional sentence translation |
| Concurrent requests | Up to 4 | Bounded by `PhraseAnalysisCache.MaxConcurrency` |

## Why Costs Stay Low

1. **Local-first pipeline**: UniDic tokenization, JMdict lookup, Kanjium pitch-accent resolution, and 23 common functional particles/auxiliaries (`BasicParticleCatalog`) run locally at 0 tokens.
2. **Two-tier caching**: `OcrFrameCache` avoids redundant OCR on static/jittering frames, and `PhraseAnalysisCache` (bounded 50-entry LRU, invalidated automatically when provider/endpoint/model changes) prevents re-querying unchanged lines.
3. **Minimal thinking overhead**: Using low/minimal thinking settings keeps output tokens focused on the structured JSON payload.
