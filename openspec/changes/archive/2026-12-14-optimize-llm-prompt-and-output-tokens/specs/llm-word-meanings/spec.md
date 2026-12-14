## MODIFIED Requirements

### Requirement: 为每个本地词返回目标语言释义

系统 SHALL 在现有句段分析调用中，在 `Segment text` 内完整保留全部原文标点与文本，在 `token table` 内保留被 `LocalSpanSummary` 引用的全部词元及非 `補助記号` 词元（含全部助词与助动词，并保持原有 `l<line>:t<token>` 编号不重排），以确保整句翻译、汉字语境消歧与 `groups[]` 短语识别具备完整上下文；同时，当 `ParticleGlossaryService` 对当前请求的 `ExplanationLanguage` 已有可用的本地基础词表（内置简体中文/英语词表，或已预热持久化到内存/磁盘的任意自定义语言词表）时，系统 SHALL 将属于 `BasicParticleCatalog` 的 23 个单字基础助词与孤立基础助动词从提示词的 `words[]` 词块表中排除。当自定义语言尚未完成首次本地预热缓存（或预热失败冷却中）时，系统 SHALL 继续在 `words[]` 词块表中包含这些基础词，由模型直接按目标语言生成释义，不静默回退英文或中文。对于未在基础目录内的语气/复合助词（例如 `こそ`、`さえ`、`すら`、`ばかり`、`ほど`、`くらい`、`ぐらい`、`だけ`、`しか`、`のに`、`ものの`、`くせに`、`ながら`、`つつ`、`っけ`、`かしら`、`ってば` 等）与多词元合并词块，无论何种语言均 SHALL 保留在 `words[]` 词块表中由模型结合语境输出完整释义，不得缩短其 `meaning` 与 `grammar` 解释深度。

对于精确表记命中词典且包含汉字、具有 2 个及以上不同词典平假名读音的本地词块，`LocalSpanSummary` SHALL 附带去重后的候选读音列表 `CandidateReadings`，并由 `SentenceTokenBuilder` 记录首个源词元 UniDic `pos1` 至 `LocalPos`（若为空、`*` 或 `補助記号` 则置空）；在提示词的 token 表与词块表中，系统 SHALL 用 `?` 屏蔽此类多音词块的本地单义猜测并附带 `|candidates:...` 提示列表，以避免错误锚定模型。系统 SHALL 允许在 `LocalSpanSummary.LocalPos` 已符合语境时省略 `pos`（或在 `OpenAiResponses` `strict: true` 模式下返回空字符串 `""`），在仅需细化或纠偏时再由模型输出 `pos`；对于不含汉字的词块 SHALL 允许省略 `reading`（或在 `strict: true` 模式下返回空字符串 `""`），而对所有含汉字词块模型仍 MUST 在 `reading` 中输出当前语境下的完整平假名读音（含送假名）。当模型返回的 `reading` 与源 UniDic token 读音一致时，`GroupedWord` 与 `WordOverlaySession` SHALL 保留/恢复未覆盖状态与源 token 音调；否则重算新读音音调。词项 SHALL 不返回词元标识，不引用请求之外的实体；若模型仍额外返回了被跳过基础词的词条，校验层 SHALL 容错忽略而不破坏其余词块的匹配。

#### Scenario: 任意已缓存自定义语言同样享受跳过基础助词提速
- **WHEN** 用户配置的自定义语言（例如 `French`）已完成一次后台预热并持久化到本地，随后的识别请求包含 `額`、`に`、`汗`、`を`、`かく`
- **THEN** `Segment text` 与 `token table` 完整保留有效词元与上下文，而 `words[]` 词块请求仅包含 `額`、`汗`、`かく`，跳过 `に`、`を`；其中 `額` 输出 `ひたい` 并触发重算音调

#### Scenario: 跳过基础助词与基础助动词的输出但保留完整输入上下文
- **WHEN** 有效释义语言已有可用的本地基础词表（内置简体中文/英语，或已预热的自定义语言），且句段为 `「昨日の夜に友達と会った。」`
- **THEN** `Segment text` 保留完整引号和标点，`token table` 保留 `に`、`と`、`た` 而不发送未被引用的 `補助記号` 标点行，词块请求表仅要求模型输出 `昨日` 等非基础词块（`の` 等基础助词同样除外），显著减少输入与输出 Token，同时不影响整句译文与 `groups[]` 识别

#### Scenario: 模型省略 pos 与纯假名 reading 时自动回退本地 UniDic 词性
- **WHEN** 本地词块为 `分かって`（`LocalPos = "動詞"`）或 `なにより`（`LocalPos = "副詞"`，无汉字），模型仅返回 `headword`、`meaning`、`grammar`（或 `strict: true` 下返回 `pos: ""`、`reading: ""`）
- **THEN** 系统不丢弃该词，而是将 `WordMeaningView.Pos` 自动回退填充为 `LocalSpanSummary.LocalPos`，并保留完整 `meaning`、`grammar` 与本地读音；若模型显式给出了语境细化 `pos`（如 `"自動・五段"`）则优先采用模型值

#### Scenario: 保留高学习价值助词与合并词给模型解释
- **WHEN** 句段包含 `こそ`、`さえ`、`ばかり`、`のに`、`くせに` 或本地合并词块 `でも`、`について`、`頭を垂れる`
- **THEN** 这些词块保留在模型词块请求表中，由模型输出完整语境释义与语法说明

#### Scenario: 覆盖全部本地词块并按需返回读音纠偏
- **WHEN** 句段包含 `額`、`に`、`汗`、`を`、`かく`，本地表以 `?` 屏蔽 `額` 的猜测读音并提供 `|candidates:ひたい,がく`，且 `に`、`を` 属于本地词表已覆盖的基础助词，而 `額`、`汗`、`かく` 需要模型讲解
- **THEN** 每个需要模型讲解的本地词块各有一项词级记录：`額` 输出 `ひたい` 并触发重算音调，`汗`、`かく` 可省略或返回 `reading: ""`；被跳过的 `に`、`を` 不占用模型输出 Token，即便模型额外吐出 `に` 或 `を` 也能够安全忽略

#### Scenario: 自定义语言未命中静态词表时回退模型生成
- **WHEN** 用户配置了本地尚无词表的自定义释义语言（例如 `French`）并发起第 1 句识别
- **THEN** 系统不静默回退英文或中文静态释义，也不阻塞等待预热；第 1 句仍在 `words[]` 中请求 `に`、`を` 等基础词的法语释义，同时后台启动一次 `French` 23 词词表预热

#### Scenario: 合并词按整体原文引用
- **WHEN** 本地把多个词元合并为 `でも`、`いい天気` 或 `頭を垂れる` 等词块
- **THEN** 词项以合并后的原文作为 `headword`，不拆成多项；若 `reading` 经校验后与源 UniDic token 读音一致，系统恢复 `HasOverriddenReading = false` 并保留源 token 音调

#### Scenario: 同句中同一表记出现多次时分别按语境输出
- **WHEN** 同一句段内先后出现两个 `額`（如“额头”与“金额”）
- **THEN** 模型按本地词块表顺序输出两项 `headword` 为 `額` 的记录，各自携带对应语境的 `meaning`、`grammar` 与独立平假名 `reading`（`ひたい` 与 `がく`）

### Requirement: Bound and validate word output
系统 SHALL 在接受前校验每个词：`headword` 精确匹配请求内一个尚未绑定的本地合并词的 `surface`（同一句段内同 `surface` 出现 `K` 次时，按响应顺序依次绑定到对应出现次序的本地词块，超出 `K` 次的多余重复项被丢弃）、释义/语法/词性的字段长度受限。当模型省略 `pos` 或返回空白字符串时，系统 SHALL 使用所绑定 `LocalSpanSummary.LocalPos` 作为有效词性并检验其非空与长度上限；当 `LocalPos` 亦为空、或模型显式返回的 `pos` 超长时，该词 SHALL 被丢弃。无效或匹配不到本地合并词的词 SHALL 被单独丢弃，不影响其余有效词、语法组或本地结果。每句段词级输出 SHALL 有宽松的上限，超出时保留前 N 个并记录诊断。

对于词项中的可选字段 `reading`，系统 SHALL 执行独立校验：
- 缺省、为 `null` 或空白字符串时视为未覆盖，沿用本地读音；
- 非空时经片假名转平假名归一，必须满足长度上限（1～64 字符）且全部字符均为合法日语假名（平假名、`ー`、`ゝ`、`ゞ`）；
- 若对应本地词块不含汉字（纯假名/助词）或归一后的 `reading` 与本地读音相同，系统 SHALL 忽略该覆盖并保持本地读音及既有音调；
- 若 `reading` 包含汉字、拉丁字母、空格、标点或超长等非法内容，系统 MUST 仅丢弃该词的读音覆盖并记录诊断警告，同时保留该词有效的 `pos`、`meaning`、`grammar` 及本地读音。

#### Scenario: Drop a word with an unmatched headword
- **WHEN** 一个词的 headword 匹配不到任何本地合并词（模型多算/错位/抄写误差）
- **THEN** 该词被丢弃，其他有效词继续可用，不发生级联错位

#### Scenario: Drop a duplicate headword beyond local occurrences
- **WHEN** 本地句段中某个表记仅出现 1 次，但模型返回了 2 条相同 `headword` 的词项
- **THEN** 仅保留第 1 条绑定到该本地词块，第 2 条被丢弃

#### Scenario: Bind repeated surfaces in occurrence order
- **WHEN** 本地句段中 `額` 分别在词块索引 0 和索引 5 出现两次，且模型按表顺序返回两条 `額`（`reading` 分别为 `ひたい` 和 `""`）
- **THEN** 第 1 条绑定到索引 0 并生效 `ひたい` 覆盖，第 2 条绑定到索引 5 并保持本地读音 `がく`；若模型返回第 3 条 `額` 则丢弃

#### Scenario: Fallback to LocalPos when omitted and reject when both are missing or explicit pos overflows
- **WHEN** 绑定词块的模型 `pos` 为空且 `LocalSpanSummary.LocalPos` 非空，或二者均为空，或模型显式 `pos` 超过长度上限
- **THEN** 前者回退使用 `LocalSpanSummary.LocalPos` 并保留该词；后两种情形因缺少有效词性或词性超长单独丢弃该词

#### Scenario: Reject invalid reading without dropping valid meaning
- **WHEN** 模型为 `額` 返回了合法的 `meaning`/`grammar`（及有效或可回退的 `pos`），但 `reading` 包含非法字符（如 `"hitai"` 或 `"額(ひたい)"`）
- **THEN** 系统记录告警并丢弃该读音覆盖（回退本地读音与本地音调），但仍保留该词的有效释义与语法说明

#### Scenario: Ignore reading override on pure-kana span
- **WHEN** 模型为纯假名本地词块（如助词 `は`）返回非空 `reading`（如 `"わ"`）
- **THEN** 系统忽略该读音覆盖，保留本地读音及音调

#### Scenario: Cap an oversized response
- **WHEN** provider 返回的词条数超过每句段上限
- **THEN** 系统在验证后保留前 N 个词条并记录诊断警告

#### Scenario: Ignore malformed words individually
- **WHEN** 一个词缺必填字段（`headword`/`meaning`/`grammar`）或字段类型错误，而另一个词合法
- **THEN** 合法词被保留，畸形词被丢弃，本地词块/spans 保持可用
