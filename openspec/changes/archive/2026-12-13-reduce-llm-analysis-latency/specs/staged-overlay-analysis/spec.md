## MODIFIED Requirements

### Requirement: Publish one post-analysis overlay refresh
When a recognition batch contains **one** uncached sentence segment, the application SHALL replace the staged overlay once upon completion. When a recognition batch contains **two or more** uncached sentence segments, the application SHALL publish progressive overlay updates as each uncached segment completes (`Task.WhenEach`), merging already-cached segments with all segments completed so far, rather than blocking every segment on the slowest provider response. Each publication SHALL add underlines, validated meanings (plus local static glossary entries for skipped basic particles/auxiliaries), and validated LLM contextual reading overrides for completed successful segments, preserve local furigana for incomplete or failed segments, and expose any failure warning once failed segments complete.

#### Scenario: All requests succeed
- **WHEN** every sentence request completes successfully and no word has a validated LLM reading override
- **THEN** the final replacement overlay preserves local furigana and adds underlines, phrase groups, and validated word meanings

#### Scenario: All requests succeed with contextual reading override
- **WHEN** every sentence request completes successfully and at least one word carries a validated LLM reading override（例如 `額` 由 `がく` 纠偏为 `ひたい`）
- **THEN** the final replacement overlay atomically updates that word's furigana and popup reading to `ひたい`（suppressing stale pitch markers）, while adding underlines, phrase groups, and validated word meanings without triggering an extra refresh beyond the progressive publications

#### Scenario: Multi-segment batch publishes faster segments before slower segments finish
- **WHEN** a recognition batch sends two uncached sentence requests where segment 1 completes in 1.2 s and segment 2 completes in 3.5 s
- **THEN** the overlay publishes an intermediate update immediately after segment 1 finishes (showing segment 1's underlines, phrase groups, meanings, and translation while segment 2 keeps local preview) and publishes the final merged overlay once segment 2 completes

#### Scenario: Some requests fail
- **WHEN** at least one sentence request succeeds and another fails
- **THEN** the final replacement overlay underlines, annotates, and applies reading overrides only for words from successful segments, leaves failed-segment words with local furigana only, and exposes a retryable warning

#### Scenario: Every request fails
- **WHEN** all sentence requests fail, time out, are refused, or return malformed data
- **THEN** the overlay remains local-furigana-only and exposes a retryable warning without rendering invalid groups, meanings, or reading overrides

#### Scenario: Incremental merge preserves cached segments and reading overrides
- **WHEN** incremental analysis produces fresh results for some segments and reuses cached results for others
- **THEN** both progressive and final replacement overlays SHALL retain the cached segments and contain underlines, groups, and validated word meanings from both fresh and cached segments, applying validated reading overrides wherever present

### Requirement: 整句译文随本轮结果一起更新

系统 SHALL 在每个句段完成分析并发布覆盖层更新时一并发布该句段的原文与本次要求并获得的译文，不为译文增加单独的二次请求。入口是否显示 SHALL 同时服从当前开关，关闭时不得重新显示入口。第一次识别等待模型时 SHALL 保持原有本地预览。在多句增量或并发分析期间，已完成句段随本轮渐进/最终覆盖层更新发布，尚未完成的句段保持等待状态；若文字内容与布局未发生变化，已打开的详情弹窗 SHALL 原地刷新而不闪烁关闭，仅在文字/布局变化时关闭旧弹窗并恢复折叠。失败句段 SHALL 不借用上一轮译文。

#### Scenario: 首次分析完成
- **WHEN** 本次要求译文，且本轮词义、语法和译文均已返回
- **THEN** 它们随同一次完成更新发布，译文保持折叠，不自动弹出

#### Scenario: 增量或并发多句识别部分先完成
- **WHEN** 同一批中有 2 句以上未命中缓存的句段，第 1 句先于第 2 句完成
- **THEN** 已完成的第 1 句译文与标注先行随渐进刷新就绪，第 2 句完成后补充进来，不把新原文和旧译文混搭

#### Scenario: 增量识别尚未完成
- **WHEN** 同一批中仍有句段在等待模型返回，而部分句段已完成
- **THEN** 尚未完成的句段保持等待状态并保留本地预览，不显示上一轮译文，也不把新原文和旧译文混搭

#### Scenario: 部分句段失败
- **WHEN** 一段分析成功，另一段失败
- **THEN** 成功段可以查看本轮译文，失败段不显示旧译文，其他本地信息按现有规则保留
