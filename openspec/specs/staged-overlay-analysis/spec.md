# staged-overlay-analysis Specification

## Purpose
TBD - created by archiving change defer-overlay-underlines-until-ai. Update Purpose after archive.
## Requirements
### Requirement: Stage local furigana before cloud analysis
After stable local recognition and grouping, the application SHALL publish locally resolved words and furigana（使用“JMdict 多词唯一命中回流读音 > UniDic 原读音”的本地有效读音）without waiting for provider I/O. Cached successful segments SHALL retain their underlines, groups, meanings, validated LLM reading overrides, and corresponding translations. Segments without successful analysis SHALL have local annotations only. Historical enable settings SHALL NOT bypass cloud analysis. Publication SHALL update the saved session while target visibility rules determine whether it is displayed; temporary hiding due to target invisibility, minimization, or an occlusion union strictly greater than 30% of the full client area SHALL retain the latest completed result for restoration.

#### Scenario: Initial overlay appears before a slow provider
- **WHEN** initial or full-change local recognition and grouping finish, the provider has not returned yet, and the target is renderable
- **THEN** the overlay is visible immediately with locally resolved furigana for eligible words and without word underlines or LLM meanings. When JMdict supplies a local reading override, the preview already shows that reading, such as `こうべ` above `頭` and `た` above `垂` in `頭を垂れる`, or `いっしゅうかん` above `一週間`

#### Scenario: Historical disabled-analysis setting does not bypass analysis
- **WHEN** a historical setting disables phrase analysis
- **THEN** the application still enters cloud analysis and publishes only local furigana while waiting, without successful-analysis underlines

#### Scenario: Incremental recognition preserves prior overlay and cached reading overrides during analysis
- **WHEN** incremental recognition is in progress (some segments reuse cached LLM results, and others need fresh analysis)
- **THEN** the prior overlay session SHALL NOT be cleared; unchanged word underlines, phrase groups, word meanings, and any cached reading overrides SHALL remain visible while the target is renderable until the incremental cycle completes

#### Scenario: Incremental cycle completion adds the fresh annotations
- **WHEN** all incremental segments (both cached and fresh) are processed
- **THEN** the application SHALL issue one post-analysis publication containing the merged result and reuse unchanged annotation elements from the local preview

#### Scenario: A second sentence preserves existing drawing elements
- **WHEN** a stable new sentence is appended while previous words keep the same text, effective reading, override state, geometry, underline eligibility, and font scale
- **THEN** existing furigana, pitch markers, and underlines remain the same drawing elements; the renderer adds or replaces only affected word annotations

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

### Requirement: Superseded recognition cannot publish
系统 SHALL 在较新的识别、目标切换、用户明确停止或主动隐藏并暂停后，拒绝旧任务返回的本地或云端结果。停止操作 SHALL 清除可恢复结果，主动隐藏并暂停 SHALL 保留已完成结果及有效缓存；两者都 SHALL 取消未完成任务并阻止后续模型请求和重试。只有目标因原有隐藏、最小化、遮挡规则暂时不能显示、且用户没有主动隐藏时，系统才 SHALL 允许当前有效任务更新保存结果。用户主动恢复阅读时 SHALL 检查当前画面，优先使用有效缓存，仅对缺少分析的句段请求模型；窗口自身恢复显示仍沿用原有不主动发起识别的规则。

#### Scenario: 旧分析晚于新识别返回
- **WHEN** 第二次识别已经开始，第一次云端分析才返回
- **THEN** 第一次返回的结果不能替换第二次识别的结果

#### Scenario: 原隐藏入口停止识别后旧分析返回
- **WHEN** 用户通过原隐藏入口对应的“停止识别并清除标注”操作结束会话，但云端分析尚未完成
- **THEN** 晚到结果不更新保存内容，不重新显示标注，也不重启自动识别

#### Scenario: 窗口暂时不能显示时保留当前分析
- **WHEN** 当前分析尚未完成，目标变为不可见、最小化或被遮挡的合并面积超过客户区的 30%
- **THEN** 完成结果只更新保存会话，不显示标注；窗口恢复且用户没有主动隐藏后才可展示，恢复本身不调用识别或模型

#### Scenario: 新的完整识别替代旧增量识别
- **WHEN** 增量识别尚未结束，新的完整识别已经开始
- **THEN** 系统不再接收旧增量任务的结果，只保留当前完整识别的有效结果

#### Scenario: 用户主动隐藏时分析晚到
- **WHEN** 用户隐藏并暂停后，隐藏前的分析任务仍返回了结果
- **THEN** 系统忽略该结果，保留隐藏前已完成的内容，不显示标注、不发起后续分析，也不启动自动检测

#### Scenario: 隐藏时仍有排队的句段或重试
- **WHEN** 一轮分析已有请求正在执行，还有其他句段尚未发送或准备重试，用户隐藏并暂停
- **THEN** 系统取消未完成任务，隐藏后不再发送排队句段或重试请求

#### Scenario: 恢复后旧分析才返回
- **WHEN** 用户隐藏并暂停，又恢复并开始了新的本地检查，隐藏前的旧分析才返回
- **THEN** 旧结果仍被忽略，不能覆盖恢复后的结果，也不能补发后续请求

#### Scenario: 恢复时优先使用有效缓存
- **WHEN** 当前画面检查完成，部分句段在隐藏前已有成功缓存，另一些句段没有完整分析
- **THEN** 系统复用有效缓存并只请求缺少分析的句段，不因恢复动作清空缓存，不因整段原文相同就跳过缺失分析

### Requirement: 保存语言不立即替换已有显示

保存释义语言时，系统 SHALL 保留已经显示或因目标临时隐藏而保存的词义、短语组和弹窗状态，下一次识别时按现有流程更新。语言设置 SHALL 不主动触发 OCR、模型请求或新的覆盖层发布；已有目标可见性、增量合并和识别发布规则继续适用。

#### Scenario: 保存后保留当前结果
- **WHEN** 当前显示中文释义，用户保存“法语”但尚未进行新识别
- **THEN** 当前显示继续保留，之后启动的分析使用法语设置，保存本身不触发请求或覆盖层重建

### Requirement: 换语言后下一次识别不被相同原文跳过

有效语言变化时，系统 SHALL 使仅按原文判断“无需分析”的旧状态失效。下一次真正启动的手动或自动识别 SHALL 使用新语言，即使其 OCR 原文与上次完全相同；没有启动新识别时 SHALL 不主动发起 OCR 或模型调用。

#### Scenario: 原文相同仍按新语言分析
- **WHEN** 用户保存法语后，下一次识别得到与上次完全相同的日语原文
- **THEN** 系统不因原文相同而跳过分析，按法语构建新请求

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

### Requirement: 隐藏和停止同样约束整句译文

整句结果 SHALL 遵守现有识别任务的有效性和可见性规则。较新的识别、目标切换或停止识别之后，旧任务 SHALL 不得替换整句结果或重新打开弹窗。目标暂时隐藏、最小化、遮挡或用户主动临时隐藏时，仍有效的分析 SHALL 只更新保存结果，不显示弹窗；恢复后 SHALL 从折叠状态按需查看。此要求不新增隐藏操作，也不改变 `add-reading-keyboard-shortcuts` 对临时隐藏和停止的区分。

#### Scenario: 停止后旧译文晚到
- **WHEN** 用户停止识别并清除结果，未完成的模型请求随后返回译文
- **THEN** 该译文不进入当前显示结果，也不重新打开弹窗

#### Scenario: 隐藏期间完成分析
- **WHEN** 当前分析仍有效，但目标或标注暂时隐藏
- **THEN** 只保存新结果，不显示译文；恢复后也不自动展开，恢复本身不调用 OCR 或模型

#### Scenario: 切换目标后收到旧响应
- **WHEN** 用户已经换到另一个目标窗口，原目标的译文才返回
- **THEN** 原目标译文不能显示在新目标的弹窗中

### Requirement: 开关切换不运行识别但使旧跳过判断失效

保存整句翻译开关 SHALL 只更新有效设置和译文区可见性，不主动执行 OCR、调用模型、重做当前词义或更改自动识别状态。下一次真正开始的手动或自动识别 SHALL 使用新值，即使原文与上次相同，也不能使用旧开关值跳过分析。已发出的请求 SHALL 继续按原值处理，结果显示服从当前设置。

#### Scenario: 保存开关但没有识别
- **WHEN** 用户切换开关且没有开始新识别，画面也没有触发自动识别
- **THEN** 不增加 OCR 或模型请求，当前词义和语法保留，只调整译文入口及展开区

#### Scenario: 下一次原文相同
- **WHEN** 上次识别关闭翻译，用户开启后再次真正启动识别，OCR 原文未变化
- **THEN** 使用开启状态查询缓存或分析，不因原文相同直接跳过

