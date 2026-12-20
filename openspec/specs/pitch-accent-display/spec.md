# pitch-accent-display Specification

## Purpose
定义 UniDic 音调信息从分词结果到本地振假名、假名音调标记、词语释义和短语详情的保存、传播与展示契约。

## Requirements

### Requirement: 规范化并保留 UniDic 音调
系统 SHALL 在每个 UniDic token 上同时保留原始 `aType` 字符串和可空的规范化音调核位置。规范化位置 SHALL 使用 `0` 表示平板型、`1` 表示头高型、`N` 表示第 N 拍后下降；空值、`*`、负数、非数字或无法验证的值 SHALL 表示音调未知。多值 `aType` SHALL 选择第一个可解析候选，但不得丢弃原始多值字符串。

#### Scenario: 保留单值音调
- **WHEN** UniDic token 的 `aType` 为 `2`
- **THEN** token 保留原始字符串 `2`，并提供规范化音调核位置 `2`

#### Scenario: 处理多值音调
- **WHEN** UniDic token 的 `aType` 为 `0,2` 或等价的带引号 CSV 值
- **THEN** token 保留完整解码后的原始值，并使用第一个可解析候选 `0` 作为本地展示位置

#### Scenario: 未知音调不伪造结果
- **WHEN** UniDic token 的 `aType` 为空、为 `*` 或不是合法数字
- **THEN** token 的规范化音调为未知，后续 UI 不得把它当作低音或平板型绘制

### Requirement: 按读音拍计算高低模式
系统 SHALL 根据 token 的出现形读音拆分拍，并根据规范化音调核生成与拍一一对应的高/低模式。小假名 SHALL 与前一个假名组成一拍；`っ`、`ん` 和长音 SHALL 各自计为一拍。计算结果 SHALL 提供统一的可读 notation，例如 `[2] LH↓L`，供覆盖层和释义详情复用。

#### Scenario: 计算平板型
- **WHEN** 一个三拍读音的音调核为 `0`
- **THEN** 高低模式为 `L H H`，且 notation 标明音调核为 `0` 而不插入词内下降箭头

#### Scenario: 计算头高型
- **WHEN** 一个三拍读音的音调核为 `1`
- **THEN** 高低模式为 `H L L`

#### Scenario: 计算中高或尾高型
- **WHEN** 一个四拍读音的音调核为 `2` 或 `4`
- **THEN** `2` 生成 `L H L L`，`4` 生成 `L H H H`，并在 notation 中保留下降位置/尾高标记

#### Scenario: 合并小假名为一拍
- **WHEN** 读音为 `きょう`
- **THEN** 拍序列为 `きょ`、`う`，而不是四个独立字符

#### Scenario: 音调核超出拍数
- **WHEN** 规范化音调核大于读音的拍数
- **THEN** 该 token 的音调模式被标记为未知，系统不绘制错误的红蓝标记

### Requirement: 在本地传播有序音调片段
系统 SHALL 在 `GroupedWord` 保留按源 UniDic token 顺序排列的音调片段与已解析的整词音调（`SpanPitch`）。`WordOverlaySession` SHALL 从 `GroupedWord` 将 `SpanPitch` 与 `WordPitch` 汇入本地 `WordMeaningView`。句段 token 引用和本地合并词摘要 MUST NOT 携带 `SpanPitch`。未发生读音覆盖且未解析出 `SpanPitch` 时，合并词的显示 token 不得覆盖或替代源 token 的音调序列。当词块解析出有效的 `SpanPitch` 时，展示层 SHALL 优先采用 `SpanPitch` 作为该词块的整体音调。当词块的最终有效读音被 JMdict 词典回流、助数词推导或 LLM 语境纠偏覆盖、且未能解析出有效的整词 `SpanPitch` 时，系统 MUST 将该词块对应的源 token 展示音调片段置为空（视为整组音调未知），不得把 UniDic 原同形异音词的过期音调核套用到新读音上。所有音调数据 SHALL 只用于本地渲染、详情展示和本地诊断，不得自动加入 LLM provider payload。

#### Scenario: 合并词未命中整词音调时保留每个源 token 的音调
- **WHEN** 一个本地合并词由两个 UniDic token 组成、未触发读音覆盖、未命中整词 `SpanPitch`，且两个 token 的 `aType` 不同
- **THEN** 合并词仍能按源 token 顺序取得两份音调片段，渲染和详情不会只使用第一个 token

#### Scenario: 读音被覆盖后若命中整词音调则传播整词音调
- **WHEN** `一週間` 的有效读音由 JMdict 覆盖为 `いっしゅうかん`，且整词分层解析命中 `SpanPitch([3])`
- **THEN** `GroupedWord` 与 `WordMeaningView` 传播该整词 `SpanPitch`，覆盖层与弹窗均按整词 `[3]` 展示

#### Scenario: 读音被覆盖且未命中整词音调时抑制过期音调
- **WHEN** `頭を垂れる` 的有效读音由 JMdict 从 `あたまをたれる` 覆盖为 `こうべをたれる`，且整词分层解析未命中整词 `SpanPitch`
- **THEN** 该词不保留过期的 `PitchAccents` 片段，绝不套用原 `あたま[2]` 的高低音着色、圆点或数字标记

#### Scenario: 整词音调经会话汇入释义视图
- **WHEN** 一个句段被构建为 LLM 分析请求
- **THEN** `SpanPitch` 仅沿本地会话路径进入 `WordMeaningView`。未覆盖词的源 token 音调仍可用于本地展示，provider 请求体保持既有语义字段

#### Scenario: 缺少音调时保留其他本地数据
- **WHEN** 某个 token 没有有效 `aType` 且词块未命中整词 `SpanPitch`，或因读音覆盖且无整词命中导致音调未知
- **THEN** surface、有效 reading、POS、词义和几何仍然可用，仅缺少有效音调的部分表现为未知

### Requirement: 读音纠偏后回查 UniDic 单词音调与分句展示
对于 JMdict 或 LLM 纠偏后的有效读音，系统 SHALL 先执行第 1–3 层整词优先的离线音调解析（人工校正表、Kanjium 离线词典、白名单助数词规则）；当第 1–3 层均未命中且读音变化可以唯一对齐到一个含汉字源词元时，系统 SHALL 按以下规则从 UniDic 词格检索候选词元元数据（`AType`/合法基础核位列表、`AConType`、`AModType`、`ConjugationType`、`ConjugationForm`）并执行分层衍生与回退：
1. 词格检索 SHALL 优先执行精确匹配（`Surface`、`Kana` 归一化平假名、`Pos1`、`ConjugationType`、`ConjugationForm` 均一致）；仅当精确匹配无结果、且源词元 `Pos1` 为可活用词类（`動詞`、`形容詞`、`助動詞`）且 `ConjugationForm` 非空且不为 `*` 时，系统 SHALL 回退至放宽 `ConjugationType`、保持 `Surface`/`Kana`/`Pos1`/`ConjugationForm` 一致的二次扫描，以覆盖跨活用类型同形词（如 `行っ` 的 `五段-カ行` 与 `五段-ワア行`、`通っ` 的 `五段-ラ行` 与 `五段-ワア行`）。
2. 系统 SHALL 首先尝试用各匹配候选词元的 `Reading`、`AType`/`Positions`、`AConType`、`AModType`、`ConjugationType`、`ConjugationForm` 替换 `SourceTokens[changedTokenIndex]`，在整词范围内运行形态学音调结合规则（`MorphologicalPitchRules`）；若能够推导出至少一个位于 `[0, 整词拍数]` 范围内的有效音调核位置，系统 SHALL 将去重后保序的结果作为整词 `SpanPitch(..., SpanPitchSource.MorphologicalRule)`（同时清空 `WordPitch` 与 `CorrectedPitchAccents`），供覆盖层与悬停弹窗按统一整词音调展示。
3. 仅当上述整词形态学推导返回空（失败关闭，例如包含中间助词的多词惯用句 `頭を垂れた`、`踵を返して`、`頭を振った`，或缺少 `AModType` 的普通名词 `頭` → `こうべ`）且候选词元具备有效基础核位置时，系统 SHALL 记录单 token 单词参考（`WordPitch`，汇总各候选基础核位置）并生成按独立词/未改写活用段划分的 `CorrectedPitchAccents`；在构建 `CorrectedPitchAccents` 时，若被替换的词元自身构成可活用起点且紧随活用延续词元（如较长短语内的 `动词词干 + た/て`），系统 SHALL 优先尝试对该局部活用段运行 `MorphologicalPitchRules` 并生成合并后的分句音调，否则保留孤立纠偏词元分句。覆盖层 SHALL 使用 `CorrectedPitchAccents` 按各子段分别绘制红蓝高低音与圆点，不得把单 token 单词参考冒充整组 `SpanPitch` 涂满整条短语；多词惯用语在悬停弹窗中 SHALL 不在词头展示伪整词音调或单独的 `UniDic word pitch` 标签，而是复用词组下方的成员词卡片（`Words`）列出各个带音调的组成词及其完整候选音调（单 token 纠偏词则直接展示于词头）；当无法唯一对齐或查不到有效音调时，系统 SHALL 保持音调未知并在覆盖层回退为普通单色振假名。

#### Scenario: 整词未命中时覆盖层按子词分句上色且弹窗以成员词列表展示各词音调
- **WHEN** `頭を垂れる` 的有效读音为 `こうべをたれる`，整词分层解析与整词形态学推导均未命中整词音调，且 UniDic 命中 `頭（こうべ）` 候选音调 `0,3`、未改写动词 `垂れる` 音调为 `2`
- **THEN** 覆盖层分别按 `頭（こうべ）[0]` 与 `垂れる（たれる）[2]` 绘制红蓝高低音与圆点（绝不套用旧 `あたま[2]`），悬停弹窗词头不显示整词音调与圆圈数字，而是在下方成员词列表（`Words`）中分别展示 `頭⓪`（`LHH / LHH↓`）与 `垂れる②`（`LH↓L`）

#### Scenario: 活用惯用句的未改写动词段按形态学规则计算分句音调
- **WHEN** `頭を垂れた`（`こうべをたれた`）或 `踵を返して`（`きびすをかえして`）未命中整词音调且纠偏词元唯一对齐到 `頭` / `踵`
- **THEN** `CorrectedPitchAccents` 将纠偏名词按新读音首候选上色，并将未改写的活用动词段（`垂れ+た` → `[1]`、`返し+て` → `[1]`）按形态学规则计算音调

#### Scenario: 活用同形词纠偏读音后按 UniDic 词格形态学字段重算整词音调
- **WHEN** 词块 `空いた`（`あいた` → `すいた`）、`避けて`（`さけて` → `よけて`）或 `辛かった`（`からかった` → `つらかった`）经 LLM 纠偏读音且前 3 层整词解析未命中，纠偏词元唯一对齐到词干并在 UniDic 词格命中对应新读音的 `AType`/`AModType`/`AConType`
- **THEN** 系统替换该词元元数据并经 `MorphologicalPitchRules` 推导出整词 `SpanPitch(..., SpanPitchSource.MorphologicalRule)`，`WordPitch` 为空且 `CorrectedPitchAccents` 为空，覆盖层与弹窗按新读音的整词音调展示

#### Scenario: 跨活用类型动词同形词在词格回退匹配后重算整词音调
- **WHEN** 词块 `行った`（源词元 `行っ` 为 `五段-カ行` + `連用形-促音便`，被纠偏为 `おこなった`）或 `通った`（源词元 `通っ` 为 `五段-ラ行` + `連用形-促音便`，被纠偏为 `かよった`）在严格 `CType` 词格查询无果后触发 `Pos1 + CForm` 二次扫描并命中 `五段-ワア行` 候选词元
- **THEN** 系统代入该候选词元的 `AType`/`AModType`/`AConType` 重算整词 `MorphologicalPitchRules`，产出对应的整词 `SpanPitch(..., SpanPitchSource.MorphologicalRule)`

#### Scenario: 较长短语内被纠偏动词段的局部活用链在回退分句时仍应用形态学规则
- **WHEN** 一个包含间隔助词的多词短语因助词阻断整词形态学推导而失败关闭，但被纠偏的汉字词元是可活用词干且紧随其后为未改写的 `た`/`て` 等活用延续词元
- **THEN** `CorrectedPitchAccents` 将该被替换词元与其紧随活用延续词元合并为局部段并经 `MorphologicalPitchRules` 计算合并音调，而不是把词干和 `た`/`て` 拆成孤立分句

#### Scenario: 对齐不明确或查不到新读音音调时回退为单色振假名
- **WHEN** 纠偏读音未命中整词音调、且无法唯一分配给一个原词元或 UniDic 未返回有效匹配的音调
- **THEN** `SpanPitch` 为空、`WordPitch` 为空且 `CorrectedPitchAccents` 为空，覆盖层显示单色振假名，弹窗显示音调未知并保留纠偏后的有效读音

### Requirement: 整词优先的分层离线音调解析
系统 SHALL 在确定每个词块的最终有效读音后（包括首次本地分组以及 LLM 返回经校验的语境读音纠偏之后），按以下优先级在本地离线解析该词块的整词音调（`SpanPitch`）：
1. 项目人工校正表，优先按 `(原始表记, 平假名有效读音)` 精确匹配，未命中时再尝试适用的汉数字规范化表记；
2. 离线 Kanjium SQLite 词典（`pitch-accent.db`），按 `(表记, 平假名有效读音)` 精确匹配（含对阿拉伯数字表记的汉数字规范化查表）；仅当词块不是纯付属語/接辞/符号（即并非全部 `SourceTokens` 均为 `助詞`/`助動詞`/`接頭辞`/`接尾辞`/`補助記号`/`記号`）时才发起整词词典查询，以防止独立助词、助动词、接头辞或接尾辞（如 `は`、`に`、`で`、`も`、`へ`、`や`、`お`、`ちゃん`、`君`、`的`、`風`）误撞单词词典条目；
3. 高确定性白名单助数词规则（`週間`、`時間`、`年生`、`ヶ月` 变体、`曜日`、`人`、`回`、`枚`、`冊`、`本`、`個`、`分`、`円`、`年`、`日`、`歳`/`才`、`階`）；`ResolvePosition` MUST 校验读音后缀与助数词匹配（例如 `分` 仅接受 `ふん`/`ぷん` 而拒绝 `ぶん`/`ぶ`，以保留 `十分(じゅうぶん[3])` 与 `十二分(じゅうにぶん)` 的词典音调）且结果位于 `[0, 总拍数]` 范围内；
4. 基于 UniDic `AType`/`AModType`/`AConType` 的形态学音调结合规则：对于未发生读音覆盖的词块，直接基于原 `SourceTokens` 计算；对于发生读音覆盖的词块，仅当唯一对齐到单个含汉字源词元并从 UniDic 词格取得新读音对应的有效词法与音调元数据时，才以替换后的词元序列计算整词音调，否则失败关闭并交由 `WordPitch` / `CorrectedPitchAccents` 回退或保持未知。

整词词典查询 MUST 仅使用词块的出现形 `Surface` 与最终有效读音，不得将 `LookupKey` 辞书形的词典音调直接套用到活用出现形（例如不得将 `食べる[2]` 套用到 `食べて`）；活用出现形应由第 4 层形态学规则按 UniDic 结合与变形字段推导出实际音调（如 `食べて` → `[1]`）。整词解析命中的全部合法候选核位置 SHALL 按来源顺序保留在 `SpanPitch.Positions` 中，并以第一个候选作为主展示位置；解析结果 SHALL 仅用于本地展示与诊断，不得加入 LLM 请求体。

#### Scenario: 一週間经离线词典解析出整词音调
- **WHEN** `一週間`（或 `1週間`）经有效读音解析确定为 `いっしゅうかん`
- **THEN** 分层解析通过 Kanjium 精确命中整词 `SpanPitch`，位置为 `[3]`，来源为 `Dictionary`

#### Scenario: 三週間经白名单助数词规则解析出整词音调
- **WHEN** `三週間` 经词块分组确定有效读音为 `さんしゅうかん`，且人工校正表与离线词典均无整词记录
- **THEN** 分层解析回退至白名单助数词规则，产出整词 `SpanPitch`，位置为 `[3]`，来源为 `CounterRule`

#### Scenario: 扩容后的十二类高频助数词按 NHK 规则解析音调且拒绝错误后缀
- **WHEN** `五人`、`12人`、`四回`、`12回`、`五枚`、`12枚`、`三冊`、`12冊`、`九本`、`12本`、`三個`、`12個`、`3分`、`15分`、`五円`、`12円`、`二年`、`12年`、`12日`、`14日`、`三歳`、`12歳`、`四階`、`12階` 缺失 Kanjium 词条时进入第 3 层解析，以及 `十分`（`じゅうぶん`）进入解析
- **THEN** 扩容助数词按 NHK 2016 规则产出 `CounterRule` 整词音调（含特殊拍与 `きゅう`/`じゅう` 长音核前移），`十分(じゅうぶん)` 不被 `分` 规则误改而保留词典音调 `[3]`

#### Scenario: LLM 纠偏读音后重新解析整词音调
- **WHEN** `額` 的有效读音被 LLM 从 `がく` 纠偏为 `ひたい`，且离线词典收录 `額（ひたい）` 的整词音调
- **THEN** 系统以 `("額", "ひたい")` 重新运行分层解析并更新为新读音对应的整词 `SpanPitch`，不再停留在音调未知或仅单 token 参考

#### Scenario: LLM 纠偏活用词读音且词典缺项时经形态学规则产出整词音调
- **WHEN** `行った` 的有效读音被 LLM 从 `いった` 纠偏为 `おこなった`，且前 3 层整词解析均未命中，但 UniDic 词格返回 `行っ（おこなっ）` 的有效音调与变形元数据
- **THEN** 第 4 层形态学规则使用替换后的词元序列推导出 `SpanPitch(..., SpanPitchSource.MorphologicalRule)`，使覆盖层与弹窗显示一致的整词音调

#### Scenario: 独立助词与助动词不查离线整词词典
- **WHEN** 独立词块为纯 `助詞` 或 `助動詞`（如 `は`、`に`、`で`、`も`、`へ`、`や`、`です`、`だ`），且 Kanjium 存在同名同读音的单拍条目
- **THEN** 分层解析跳过离线词典查询并返回 `SpanPitch = null`，避免误标孤立红点

#### Scenario: 独立接头辞与接尾辞不查离线整词词典
- **WHEN** 独立词块为纯 `接頭辞` 或 `接尾辞`（如 `お`、`ちゃん`、`君`、`的`、`風`），且 Kanjium 存在同名同读音条目
- **THEN** 分层解析跳过离线词典查询并返回 `SpanPitch = null`，而含实词词干的合并词块（如 `論理的`、`お米`）仍正常查表

#### Scenario: 活用形不误用辞书形词典音调而由形态学规则解析
- **WHEN** 词块 `Surface` 为 `食べて`、`LookupKey` 为 `食べる`、有效读音为 `たべて`，离线词典仅收录 `食べる` 而未收录 `食べて`
- **THEN** 整词词典查询不以 `食べる` 查表，第 4 层形态学规则基于 `食べ(aType=2, aModType=M4@1)` 与 `て(aConType=動詞%F1)` 产出 `SpanPitch([1], MorphologicalRule)`；当形态学字段缺失时安全回退为空

### Requirement: 基于 UniDic 结合与变形字段计算形态学整词音调
对于在人工校正表、离线词典和白名单助数词规则均未命中的词块，当其未发生读音覆盖（`HasOverriddenReading == false`）、或虽发生读音覆盖但可唯一对齐到单个含汉字源词元并从 UniDic 词格取回有效新读音元数据时，系统 SHALL 使用有效 `SourceTokens` 的 UniDic `AType`、`AModType` 与 `AConType` 在本地离线计算整词音调核（来源标记为 `SpanPitchSource.MorphologicalRule`）：
- 单 token 词块仅在携带可解析的 `AModType`（`M1@k`、`M2@k`、`M4@k`）且具备有效基础音调核时应用变形计算；无 `AModType` 的普通单 token SHALL 返回未知（未覆盖词沿用既有单 token `aType` 展示，覆盖词交由单 token `WordPitch` 回退）。
- 多 token 词块 SHALL 从左至右逐语素递推计算：按 `AModType`（含 `M4@k` 对无声化母音不前移与特殊拍 `っ`/`ん`/`ー` 继续左移一拍的保护）处理活用变形，按 `AConType` 处理付属語（`F1`–`F6`，含 `助動詞-タ` 单拍末拍平板归一避免产生动词尾高型）、接尾辞/複合語（`C1`–`C5`）与确定性接頭辞（`P1`/`P2`/`P6`/`P13`/`P14`）的结合变调，并允许活用助动词多层连续叠链。
- 查找 `AConType` 付属語规则时，系统 SHALL 优先精确匹配前驱词类别；若未命中且前驱词类别为 `形状詞`（因 UniDic 3.1.0 对 `助動詞-ダ` 与 `です` 仅标注 `名詞%F*`），系统 SHALL 回退查找 `名詞%` 规则。
- 当词块发生读音覆盖但无法唯一对齐到单个含汉字词元、词格查无有效元数据、任意必需 token 缺少有效读音/基础音调/匹配规则，或遇到未支持的规则标记或越界结果时，系统 MUST 失败关闭并返回未知，交由既有回退路径处理，不得伪造音调。

#### Scenario: 单 token 意志形应用 M1 变形规则
- **WHEN** `食べよう`（`aType=2, aModType=M1@1`）与 `行こう`（`aType=0, aModType=M1@1`）未在离线词典命中
- **THEN** 形态学规则分别计算出 `SpanPitch([3], MorphologicalRule)`（`たべよ＼う`）与 `SpanPitch([2], MorphologicalRule)`（`いこ＼う`）

#### Scenario: 一段与五段动词て形及过去形正确变调
- **WHEN** 未发生读音覆盖的多 token 活用词块 `食べて`、`食べた`、`見て`、`集めて`、`書いて`、`歩いて`、`飲んで`、`呼んで`、`行った`、`呼んだ` 进入解析
- **THEN** 形态学规则分别计算出 `[1]`、`[1]`、`[1]`、`[2]`、`[1]`、`[2]`、`[1]`、`[0]`、`[0]`、`[0]`

#### Scenario: M4 核前移遵守无声化母音与特殊拍保护
- **WHEN** `つけて`（`つ` 无声化）、`助けて`（`す` 无声化）与 `ぞんじて`（核前移落于 `ん`）进入解析
- **THEN** 形态学规则分别计算出 `[2]`（`つけ＼て`）、`[3]`（`たすけ＼て`）与 `[1]`（`ぞ＼んじて`）

#### Scenario: 动词多层助动词叠链连续递推准确
- **WHEN** `食べます`、`行きます`、`食べません`、`食べませんでした`、`食べない`、`行かない`、`食べなかった`、`行かなかった`、`食べたい`、`食べられる`、`食べさせられる`、`食べさせられた`、`行ったら`、`食べたら` 进入解析
- **THEN** 形态学规则分别计算出 `[3]`、`[3]`、`[4]`、`[4]`、`[2]`、`[0]`、`[2]`、`[3]`、`[3]`、`[4]`、`[6]`、`[5]`、`[3]`、`[1]`

#### Scenario: い形容词活用链正确计算整词音调
- **WHEN** `高かった`、`赤かった`、`面白かった`、`高くて`、`赤くて`、`高いです`、`赤いです` 进入解析
- **THEN** 形态学规则分别计算出 `[2]`、`[2]`、`[4]`、`[2]`、`[2]`、`[2]`、`[2]`

#### Scenario: 形状词后接助动词ダ与です回退匹配名词 F 规则
- **WHEN** 合并词块 `静かに`（`形状詞` `静か[1]` + `助動詞-ダ 連用形-ニ` `に` 且 `aConType = 名詞%F1`），或跨词块 `綺麗に`、`静かだ`、`静かです` 进入解析；若某付属語显式携带 `形状詞%` 规则
- **THEN** 缺失 `形状詞%` 时回退匹配 `名詞%` 规则，使 `静かに` 产出 `SpanPitch([1], MorphologicalRule)`；显式携带 `形状詞%` 时优先使用 `形状詞%`；两者均未命中时仍失败关闭

#### Scenario: 词典缺项的能产前后缀复合词按 C/P 规则计算
- **WHEN** 离线词典未收录 `論理的`（`C4`）、`物理学`（`C3`）、`食べやすい`（`C1`）、`食べすぎる`（`C1`）或 `食べすぎた`（`C1` + `F2@1`）
- **THEN** 形态学规则分别计算出 `[0]`、`[3]`、`[4]`、`[4]`、`[3]`

#### Scenario: 读音被覆盖词块在替换唯一对齐词元的 UniDic 词格元数据后可计算形态学整词音调
- **WHEN** 词块发生读音覆盖、唯一对齐到单个含汉字词元，且从 UniDic 词格取得有效 `AType`/`AModType`/`AConType` 后替换进 `SourceTokens` 并满足形态学结合规则
- **THEN** 系统计算出合法的整词 `SpanPitch(..., SpanPitchSource.MorphologicalRule)`（当新词元具备多个合法基础核位时，按顺序推导并去重全部合法整词核位）

#### Scenario: 读音被覆盖词块对齐不明确或词格无匹配元数据时保持失败关闭
- **WHEN** 词块 `HasOverriddenReading` 为 `true` 且无法唯一对齐到单个含汉字词元，或词格未返回带有有效形态学字段的候选（包括仅实现旧版 `FindWordPitch` 的轻量桩实现），或某个源 token 缺少必需 `AType`/`AConType` 或包含未支持的规则标记
- **THEN** 形态学规则返回空结果，不伪造整词 `SpanPitch`

### Requirement: 音调短语（Accentual Phrase）跨词块连读变调计算
在不改变 `GroupedWord` 词块边界、`Rects`、`LookupKey`、下划线命中检测或 LLM 请求负载的前提下，系统 SHALL 对同一句段（`SegmentId`）内有序排列的 `GroupedWord` 列表执行轻量的音调短语（Accentual Phrase / 文节）连读变调计算，并将结果按词块拍范围切片保存至 `GroupedWord.PhrasePitch`（`AccentualPhrasePitch`）以及多词元内部切片集合 `GroupedWord.PhraseSegments`（`IReadOnlyList<AccentualPhraseSegment>`）：
- **短语起点（主词资格与可选前置接头辞）**：音调短语仅可由有效词性可映射至 UniDic `F1–F6` 类别（`名詞`、`動詞`、`形容詞`、`形状詞`、`副詞`，以 `助動詞-ダ 連用形-ニ` 结尾的 `名詞` 主词，以 `助動詞-デス`/`助動詞-ダ`/`助動詞-ヌ` 结尾的主词，以及以接续助词 `て`/`で` 结尾的动词/形容词主词）且具备明确整词基础音调核的主词发起；纯 `助詞`/`助動詞`/`接頭辞`/`接尾辞`/`補助記号`/`記号` 词块 MUST NOT 作为独立主词发起短语。基础音调核按 `SpanPitch.Positions[0]` → 未覆盖单 token `PitchAccentPosition` → 单 token `WordPitch.Positions[0]` 取值。缺少有效整词音调的词块（包括 `SpanPitch` 为空的未合并多词惯用句）MUST NOT 发起跨词块音调短语。若主词前紧邻一个未覆盖读音、单 token、且 `Pos1 == "接頭辞"` 的词块，且主词首词元不是 `接頭辞`，系统 SHALL 先尝试复用 UniDic `P1`/`P2`/`P6`/`P13`/`P14` 规则（`MorphologicalPitchRules.ResolveAttachedPrefixPosition`）将前置接头辞并入短语起点；若前置接头辞规则不支持或缺少必需元数据（如 `P13` 且 `aType == "*"`），则仅跳过该接头辞，不影响主词自身与后续接尾辞/付属語的正常连读。
- **附着条件与硬边界**：跨词块短语遵循 `[可选单 token 接頭辞] + 主词 + [0..N 接尾辞] + [0..M 助詞/助動詞]` 的单调顺序。仅当紧邻后续词块满足以下全部条件时，才顺序并入当前音调短语：(a) 与前驱词块属于同一个非空 `SegmentId`（或同为无 `SegmentId` 的单句测试序列）；(b) 源词元 UTF-16 `StartOffset` 严格紧邻连续（`prevLastToken.StartOffset + prevLastToken.Surface.Length == nextFirstToken.StartOffset`），任何标点、空白或跨段间隔 MUST 截断短语；(c) 该后续词块 `HasOverriddenReading == false` 且全部 `SourceTokens` 的 `Pos1` 均为 `接尾辞`、`助詞` 或 `助動詞`，并遵守单调阶段约束（一旦前驱或当前词块内已出现 `助詞`/`助動詞`，不得再附着 `接尾辞`；支持 `さんが` 等未覆盖的合并 `[接尾辞, 助詞]` 词块）；(d) 调用 `MorphologicalPitchRules.ResolveAttachedAffixAndFunctionPosition` 对累加后的接尾辞与付属語词元依次执行 `C1`–`C5`（含更新主词类别，如 `的` 使 `名詞` 转为 `形状詞`）、`F1`–`F6` 及可选 `M1`/`M2`/`M4` 变调成功且结果位于 `[0, 短语总拍数]` 范围内。在应用 `F1`–`F6` 时，若遇到 `助動詞-ダ 連用形-促音便`（`だっ`），系统 SHALL 将后续类别切换为 `動詞` 以允许紧随 `た`（`動詞%F2@1`）正确递推；对于东京标准语的 `尾高型` 名词（直接附着、拍数 `>= 2`、`m1 == n1` 且末拍非特殊拍 `っ`/`ん`/`ー`）后紧邻 `助詞-格助詞` `の` 的 `F1` 结合，系统 SHALL 执行平板化归 `0`，但保留单拍名词（如 `目`/`手`）、头高/中高名词（如 `雨`/`頃`/`日本(にっぽん)[3]`）及非 `の` 助词（如 `花+が`）的原核位。
- **前缀失败关闭**：当后续某一个接尾辞或付属語词块缺少规则、出现不支持的标记、被读音覆盖（如 `様だ` → `ようだ`）或结果越界时，延伸立即在该词块之前停止；已验证合法的多词前缀（至少 2 个词块）SHALL 提交各自切片，长度为 1 的孤立词块则保留 `PhrasePitch = null`。
- **切片映射**：系统 SHALL 基于整条短语的 `PitchAccent.BuildPattern(phraseAccentPosition, phraseMoraCount)` 生成全短语高低拍序列，按各成员词块在短语中的拍偏移精确切片写入 `AccentualPhrasePitch`（包含 `Reading`、`HighMorae`、`PhraseAccentPosition`、`PhraseMoraOffset`、`PhraseMoraCount`）。
- **词块内部音调短语切片（`PhraseSegments`）与尾分句跨词块附着**：跨词块计算结束后，对于 `PhrasePitch == null`、`SpanPitch == null` 且 `SourceTokens.Count > 1` 的多词元词块，系统 SHALL 执行词块内部连读切片并写入 `GroupedWord.PhraseSegments`：
  - 若 `HasOverriddenReading == true`，仅当 `CorrectedPitchAccents` 至少包含 2 个分句且能按 `SurfaceOffset` 与 `Surface` 严格对齐到连续的 `SourceTokens` 切片时，才将未覆盖的紧邻付属語单元经 `MorphologicalPitchRules.ResolveAttachedFunctionPosition` 并入前驱主词并生成切片；未验证覆盖、对齐失败或无任何内部附着发生时 MUST 保持 `PhraseSegments` 为空。
  - 若 `HasOverriddenReading == false`，从左至右将有效主词 token 与严格紧邻的 `助詞`/`助動詞` token 经 `MorphologicalPitchRules.ResolvePosition`（以保留主词 `AModType` 变形规则）组合并生成切片；无法附着的独立 token 保留其单 token 音调或 `Pitch = null`；若整块未发生任何内部附着，MUST 保持 `PhraseSegments` 为空。
  - 对于未覆盖且 `SpanPitch == null` 的多词元词块，若其末尾分句为独立单 token 分句（`PhraseMoraOffset == 0 && HighMorae.Count == PhraseMoraCount`，或 `PhraseSegments` 为空时取 `SourceTokens[^1]`），且其后紧邻同段、严格连续、尚未分配 `PhrasePitch` 的未覆盖付属語词块（例如 `あの頃 + の`、`目の当たりにする + と`），系统 SHALL 将这些外部付属語词块并入该尾分句短语，更新 `PhraseSegments` 末尾切片并写入外部付属語词块的 `PhrasePitch`。
  - `GroupedWord.PhraseSegments` MUST NOT 改动 `CorrectedPitchAccents`、`PitchAccents` 或 `WordPitch` 的词法分句。
- **LLM 纠偏与重算后全量刷新**：当 `ApplyReadingOverrides` 更新了句内任意词块的读音或音调、或调用 `WithDictionaryWordPitch`、`WithSpanPitch`、`WithEffectiveReading` 与 `ApplyTo` 时，系统 SHALL 先清空过期的 `PhrasePitch` 与 `PhraseSegments`，再对更新后的完整词块列表重新运行跨词块与词块内部音调短语计算。

#### Scenario: 尾高名词与平板名词后接格助词区分连读高低音
- **WHEN** 句内连续词块为 `花`（`はな`, 音调核 `2`）+ `が`（`助詞`, `動詞/名詞%F1`），以及 `鼻`（`はな`, 音调核 `0`）+ `が`（`助詞`, `動詞/名詞%F1`）
- **THEN** `花 + が` 计算为整组 `[2]`（`LH↓L`），`花` 得到 `HighMorae = [false, true]`、`EndsHeibanPhrase = false`，`が` 得到 `HighMorae = [false]`、`EndsHeibanPhrase = false`；`鼻 + が` 计算为整组 `[0]`（`LHH`），`鼻` 得到 `HighMorae = [false, true]`、`EndsHeibanPhrase = false`，`が` 得到 `HighMorae = [true]`、`EndsHeibanPhrase = true`

#### Scenario: 东京音尾高名词直接后接格助词の时平板化
- **WHEN** 句内连续词块为 `花[2] + の`、`山[2] + の`、`男[3] + の`、`妹[4] + の`，以及 `目[1] + の`、`雨[1] + の`、`頃[1] + の`、`日本(にっぽん)[3] + の`、`花[2] + が`
- **THEN** 前四组 2 拍以上尾高名词 + 格助词 `の` 平板化为 `[0]`（`の` 得高音点与 `EndsHeibanPhrase = true`）；`目+の`、`雨+の`、`頃+の`、`日本+の` 与 `花+が` 保持各自原核位

#### Scenario: て/で结尾用言与です/だ/だった/ません后接助词链连读
- **WHEN** 句内出现 `食べて + から`、`見て + も`、`飲んで + は`、`高くて + も`、`高いです + よ`、`学生 + です + よ`、`学生 + だった + よ`、`静か + だった + よ`、`食べません + よ`、`食べます + か`
- **THEN** 系统通过扩展后的 `MapHostCategory` 与 `だっ` → `動詞` 类别转换正确计算整条文节并向紧随助词写入 `PhrasePitch`

#### Scenario: 未覆盖多词元词块的尾分句跨词块附着外部助词
- **WHEN** 句内出现 `あの頃 + の`（`あの頃` 无 `SpanPitch` 且 `PhraseSegments` 为空）或 `目の当たりにする + と`（末尾分句为独立 `する`）
- **THEN** 系统更新原词块的 `PhraseSegments`（末尾分句延长 `PhraseMoraCount` 并取消提前平板横杠），并为紧邻外部助词 `の` / `と` 写入对应 `PhrasePitch`

#### Scenario: 跨词块接头辞与接尾辞复用 UniDic P 和 C 规则连读并继续附着助词
- **WHEN** 句内连续词块为 `ご(P1) + 家族(1) + と`、`お(P2) + 寿司(2)`、`美咲(0) + ちゃん(C3) + も`、`太郎(1) + 君(C4) + だ`、`映画(1) + 的(C4,形状詞的) + に` 或 `田中(0) + さんが([さん(C4), が(F1)])`
- **THEN** 系统分别将各组计算为完整跨词块短语（`ご+家族+と` → `[2]`、`お+寿司` → `[3]`、`美咲+ちゃん+も` → `[3]`、`太郎+君+だ` → `[0]`、`映画+的+に` → `[0]`、`田中+さんが` → `[0]`），并仅在平板短语最末词块标记 `EndsHeibanPhrase = true`

#### Scenario: 跨词块接辞遵守单调顺序、读音覆盖与失败关闭边界
- **WHEN** `接尾辞` 出现在 `助詞` 之后，或接尾辞词块发生读音覆盖（如 `お姉 + 様だ(ようだ)`），或独立 `接頭辞`/`接尾辞` 无合法主词，或前置 `接頭辞` 为缺少 `aType` 的 `P13`，或存在空格/跨段间隔
- **THEN** `助詞` 后的 `接尾辞` 与覆盖态接尾辞词块不并入短语；孤立 `接頭辞`/`接尾辞` 保持 `PhrasePitch = null`；不支持的前置 `接頭辞` 失败关闭但不阻碍后续主词与助词正常连读；间隔处截断短语

#### Scenario: 副助词与助动词按 UniDic F1–F6 触发连读变调并支持多层付属語连续附着
- **WHEN** 连续词块为 `東京`（`0`）+ `まで`（`助詞`, 含 `名詞%F2@1`）或 `京都`（`1`）+ `まで`，以及连续三词块 `東京` + `まで` + `に`（`助詞`, `名詞%F1`）
- **THEN** `東京 + まで` 触发在 `ま` 后的下降核并切片映射至 `東京` 与 `まで`，`京都 + まで` 保持 `京都` `[1]` 并使 `まで` 保持全低音，且 `東京 + まで + に` 连续应用 `F1` 递推至 `に`

#### Scenario: 标点空白与不支持的付属語边界失败关闭且保留已验证前缀
- **WHEN** 主词与助词之间存在空格或逗号间隔，或主词后依次跟随可解析助词 `まで` 与缺失 `AConType` 的第二助词
- **THEN** 空格/逗号间隔处不跨界合并；第二助词处失败关闭停止延伸，但已验证的 `主词 + まで` 前缀保留 `PhrasePitch`，而首助词即不支持时主词与助词均保持 `PhrasePitch = null`

#### Scenario: 合并惯用句在读音覆盖与未覆盖状态下均解析词块内部助词连读切片
- **WHEN** 合并词块 `頭を垂れた`（`こうべをたれた`）、`踵を返して`（`きびすをかえして`）、`頭を振った`（`かぶりをふった`）经读音覆盖保留 `CorrectedPitchAccents`，以及 `頭を振った`（`あたまをふった`）未覆盖读音且 `SpanPitch == null`
- **THEN** 系统为各词块填充 `PhraseSegments`：覆盖态 `頭を垂れた` 得到 `頭([F,T,T], EndsHeiban=false)`、`を([T], EndsHeiban=true)`、`垂れた([T,F,F])`；覆盖态 `頭を振った` 得到 `頭([F,T,T], EndsHeiban=false)`、`を([F], EndsHeiban=false)`、`振った([F,T,T], EndsHeiban=true)`；未覆盖态 `頭を振った`（`あたま[2]`）得到 `頭([F,T,F])`、`を([F])`、`振っ([F,T], EndsHeiban=false)`、`た([T], EndsHeiban=true)`；且 `CorrectedPitchAccents` 保持词法分句不变

#### Scenario: 未覆盖多词元内部主词附着保留 M4 等变形规则且无附着词块保持空 PhraseSegments
- **WHEN** 未覆盖词块含 `垂れ(2, M4@1) + た`，或不含任何内部助词/助动词附着（如 `いい天気`），或为未验证的读音覆盖词块（`CorrectedPitchAccents == []`）
- **THEN** 内部 `垂れ + た` 通过 `ResolvePosition` 产出 `垂れ([T,F])`、`た([F])`；`いい天気` 与未验证覆盖词块保持 `PhraseSegments` 为空

#### Scenario: LLM 纠偏主词读音后同步刷新主词与紧邻助词的音调短语切片并清除过期内部切片
- **WHEN** `ApplyReadingOverrides` 将 `額`（`がく[2]`）后紧邻 `に` 纠偏为 `ひたい[0]`（或因缺失词格元数据转为音调未知），或覆盖词块重算后不再具备内部切片
- **THEN** 系统重新计算整列表的 `PhrasePitch` 与 `PhraseSegments`，同步更新或清空受影响词块的过期切片

#### Scenario: 音调短语计算不改变词块边界与 LLM 负载
- **WHEN** 系统执行含音调短语计算的识别与分析流程
- **THEN** `GroupedWord` 的数量、`Surface`、`Rects`、`LookupKey`、`SegmentSpanIndex` 以及发送给 LLM provider 的请求负载均与未启用前完全一致

### Requirement: 覆盖层按音调短语切片绘制连读高低音并保持弹窗词法音调独立
在渲染游戏画面叠加层时，系统 SHALL 优先使用 `GroupedWord.PhrasePitch` 或多词元内部切片 `GroupedWord.PhraseSegments` 绘制连读效果，同时保持悬停弹窗的词法音调独立不混入短语级变化：
- 当 `GroupedWord.PhrasePitch` 非空时，`OverlayAnnotationLayer` SHALL 使用 `PhrasePitch.HighMorae` 对汉字振假名和假名圆点（包括 `が`、`まで`、`だけ`、`くらい` 等独立助词/助动词词块）上色，且仅当 `PhrasePitch.EndsHeibanPhrase` 为 `true` 时在短语末尾画平板横杠（不在仍后接附着助词的平板主词末尾提前画横杠）。
- 当 `GroupedWord.PhrasePitch` 为空且 `GroupedWord.SpanPitch` 为空、而 `GroupedWord.PhraseSegments` 非空时，`OverlayAnnotationLayer` SHALL 按顺序渲染每个内部切片（优先于 `CorrectedPitchAccents` 与 `PitchAccents`）：有有效 `Pitch` 的切片按 `Pitch.HighMorae` 与 `Pitch.EndsHeibanPhrase` 绘制红蓝音调与短语末尾平板横杠；`Pitch == null` 的切片回退为单色振假名。
- 当 `GroupedWord.PhrasePitch` 与 `GroupedWord.PhraseSegments` 均为空时，`OverlayAnnotationLayer` SHALL 保持既有渲染优先级（`SpanPitch` → `CorrectedPitchAccents` → `PitchAccents` → 单色振假名）。
- `OverlayAnnotationLayer.Matches` SHALL 对 `PhrasePitch` 与 `PhraseSegments` 执行逐值比较（包括 `HighMorae` 的元素序列相等性），确保任一短语轮廓变化时增量渲染能重绘所有受影响的词块。
- 悬停弹窗（`WordMeaningView` 与 `PhrasePopupViewModel`）SHALL 继续展示每个词块自身的词法音调（`SpanPitch` / `WordPitch` / `CorrectedPitchAccents` / `PitchAccents`），不得用 `PhrasePitch` 或 `PhraseSegments` 替代主词的词典/形态学音调或合并词法成员卡片（例如 `頭を垂れた` 悬停弹窗仍列出 `頭⓪ (LHH / LHH↓)` 与 `垂れた① (H↓LL)`）。

#### Scenario: 覆盖层在尾高词与平板词后的助词上分别绘制低音点与高音点及短语末尾平板标记
- **WHEN** 叠加层渲染 `花[2] + が` 与 `鼻[0] + が`
- **THEN** `花 + が` 中的 `が` 上方绘制蓝色低音圆点且不绘制平板横杠；`鼻 + が` 中的 `鼻` 上方不绘制提前的平板横杠、`が` 上方绘制红色高音圆点并在 `が` 末尾绘制平板横杠

#### Scenario: 覆盖层按 PhraseSegments 绘制合并词块内部连读圆点且弹窗保持词法成员卡片
- **WHEN** 叠加层渲染带 `PhraseSegments` 的覆盖态 `頭を垂れた`（`こうべをたれた`）与未覆盖态 `頭を振った`（`あたまをふった`）
- **THEN** `頭を垂れた` 的渲染角色序列为 `[Low, High, High, High, Heiban, High, Low, Low]`（`頭` 末尾无提前平板横杠、`を` 绘制红点与平板横杠）；未覆盖态 `頭を振った` 的渲染角色序列为 `[Low, High, Low, Low, Low, High, High, Heiban]`；且 `頭を垂れた` 的 `PhrasePopupViewModel.ForWord` 仍列出 `頭⓪ (LHH / LHH↓)` 与 `垂れた① (H↓LL)`

#### Scenario: 悬停弹窗保持主词与助词各自的词法音调展示
- **WHEN** 用户在叠加层悬停查看 `花[2] + が` 中的 `花` 或 `が`
- **THEN** `花` 的弹窗继续显示其词法音调 `② LH↓`，`が` 的弹窗保持助词自身释义与文法信息，不显示整组短语 `花 + が` 的音调核

#### Scenario: 短语切片变化引起增量渲染刷新相关词块
- **WHEN** `WordOverlaySession` 刷新了主词及紧邻助词的 `PhrasePitch.HighMorae`/`EndsHeibanPhrase`，或仅更新了 `PhraseSegments` 中某个切片的 `Pitch.HighMorae`
- **THEN** `OverlayAnnotationLayer.Render` 判定相关词块不再 `Matches`，并重绘更新后的振假名颜色、圆点及平板横杠
