## MODIFIED Requirements

### Requirement: 为每个本地词返回目标语言释义

系统 SHALL 在现有句段分析调用中，除 `groups[]` 外返回平行的 `words[]`，覆盖请求内 `LocalSpans` 的每个本地合并词（按表顺序，包含同句中重复出现的相同表记），包括助词和助动词。每项 SHALL 用 `headword` 逐字复制对应词块的原文，按请求的有效语言生成该词在语境中的单一最佳 `meaning` 和简洁 `grammar`，保留现有日语词性 `pos` 约定，并包含语境读音字段 `reading`。

对于精确表记命中词典且包含汉字、具有 2 个及以上不同词典平假名读音的本地词块，`LocalSpanSummary` SHALL 附带去重后的候选读音列表 `CandidateReadings`；在提示词的 token 表与词块表中，系统 SHALL 用 `?` 屏蔽此类多音词块的本地单义猜测并附带 `|candidates:...` 提示列表，以避免错误锚定模型。JSON Schema 与提示词 SHALL 将 `words[]` 字段按 `headword`、`pos`、`meaning`、`grammar`、`reading` 顺序排列，要求模型先确定语境词义与语法，再对所有含汉字词块在 `reading` 中输出当前语境下的完整平假名读音（含送假名），对不含汉字的词块输出空字符串 `""`。当模型返回的 `reading` 与源 UniDic token 读音一致时，`GroupedWord` 与 `WordOverlaySession` SHALL 保留/恢复未覆盖状态与源 token 音调；否则重算新读音音调。词项 SHALL 不返回词元标识，不引用请求之外的实体。

#### Scenario: 覆盖全部本地词块并按需返回读音纠偏
- **WHEN** 句段包含 `額`、`に`、`汗`、`を`、`かく` 等本地词块，且本地表以 `?` 屏蔽 `額` 的猜测读音并提供 `|candidates:ひたい,がく`
- **THEN** 每个词块各有一项词级记录，先输出 `pos`/`meaning`/`grammar` 再输出 `reading`；其中 `額` 输出 `ひたい` 并触发重算音调，纯假名词块（如 `に`、`を`、`かく`）输出 `""`

#### Scenario: 合并词按整体原文引用
- **WHEN** 本地把多个词元合并为 `でも`、`いい天気` 或 `頭を垂れる` 等词块
- **THEN** 词项以合并后的原文作为 `headword`，不拆成多项；若 `reading` 经校验后与源 UniDic token 读音一致，系统恢复 `HasOverriddenReading = false` 并保留源 token 音调

#### Scenario: 同句中同一表记出现多次时分别按语境输出
- **WHEN** 同一句段内先后出现两个 `額`（如“额头”与“金额”）
- **THEN** 模型按本地词块表顺序输出两项 `headword` 为 `額` 的记录，各自携带对应语境的 `meaning`、`grammar` 与独立平假名 `reading`（`ひたい` 与 `がく`）
