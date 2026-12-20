## MODIFIED Requirements

### Requirement: 整词优先的分层离线音调解析
系统 SHALL 在确定每个词块的最终有效读音后（包括首次本地分组以及 LLM 返回经校验的语境读音纠偏之后），按以下优先级在本地离线解析该词块的整词音调（`SpanPitch`）：
1. 项目人工校正表，优先按 `(原始表记, 平假名有效读音)` 精确匹配，未命中时再尝试适用的汉数字规范化表记；
2. 离线 Kanjium SQLite 词典（`pitch-accent.db`），按 `(表记, 平假名有效读音)` 精确匹配（含对阿拉伯数字表记的汉数字规范化查表）；仅当词块不是纯付属語/接辞/符号（即并非全部 `SourceTokens` 均为 `助詞`/`助動詞`/`接頭辞`/`接尾辞`/`補助記号`/`記号`）时才发起整词词典查询，以防止独立助词、助动词、接头辞或接尾辞（如 `は`、`に`、`で`、`も`、`へ`、`や`、`お`、`ちゃん`、`君`、`的`、`風`）误撞单词词典条目；
3. 高确定性白名单助数词规则（`週間`、`時間`、`年生`、`ヶ月` 变体、`曜日`）；
4. 基于 UniDic `AType`/`AModType`/`AConType` 的形态学音调结合规则：对于未发生读音覆盖的词块，直接基于原 `SourceTokens` 计算；对于发生读音覆盖的词块，仅当唯一对齐到单个含汉字源词元并从 UniDic 词格取回新读音对应的有效词法与音调元数据时，才以替换后的词元序列计算整词音调，否则失败关闭并交由 `WordPitch` / `CorrectedPitchAccents` 回退或保持未知。

整词词典查询 MUST 仅使用词块的出现形 `Surface` 与最终有效读音，不得将 `LookupKey` 辞书形的词典音调直接套用到活用出现形（例如不得将 `食べる[2]` 套用到 `食べて`）；活用出现形应由第 4 层形态学规则按 UniDic 结合与变形字段推导出实际音调（如 `食べて` → `[1]`）。整词解析命中的全部合法候选核位置 SHALL 按来源顺序保留在 `SpanPitch.Positions` 中，并以第一个候选作为主展示位置；解析结果 SHALL 仅用于本地展示与诊断，不得加入 LLM 请求体。

#### Scenario: 一週間经离线词典解析出整词音调
- **WHEN** `一週間`（或 `1週間`）经有效读音解析确定为 `いっしゅうかん`
- **THEN** 分层解析通过 Kanjium 精确命中整词 `SpanPitch`，位置为 `[3]`，来源为 `Dictionary`

#### Scenario: 三週間经白名单助数词规则解析出整词音调
- **WHEN** `三週間` 经词块分组确定有效读音为 `さんしゅうかん`，且人工校正表与离线词典均无整词记录
- **THEN** 分层解析回退至白名单助数词规则，产出整词 `SpanPitch`，位置为 `[3]`，来源为 `CounterRule`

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

### Requirement: 音调短语（Accentual Phrase）跨词块连读变调计算
在不改变 `GroupedWord` 词块边界、`Rects`、`LookupKey`、下划线命中检测或 LLM 请求负载的前提下，系统 SHALL 对同一句段（`SegmentId`）内有序排列的 `GroupedWord` 列表执行轻量的音调短语（Accentual Phrase / 文节）连读变调计算，并将结果按词块拍范围切片保存至 `GroupedWord.PhrasePitch`（`AccentualPhrasePitch`）以及多词元内部切片集合 `GroupedWord.PhraseSegments`（`IReadOnlyList<AccentualPhraseSegment>`）：
- **短语起点（主词资格与可选前置接头辞）**：音调短语仅可由有效词性可映射至 UniDic `F1–F6` 类别（`名詞`、`動詞`、`形容詞`、`形状詞`、`副詞`，以及以 `助動詞-ダ 連用形-ニ` 结尾的 `名詞` 主词）且具备明确整词基础音调核的主词发起；纯 `助詞`/`助動詞`/`接頭辞`/`接尾辞`/`補助記号`/`記号` 词块 MUST NOT 作为独立主词发起短语。基础音调核按 `SpanPitch.Positions[0]` → 未覆盖单 token `PitchAccentPosition` → 单 token `WordPitch.Positions[0]` 取值。缺少有效整词音调的词块（包括 `SpanPitch` 为空的未合并多词惯用句）MUST NOT 发起跨词块音调短语。若主词前紧邻一个未覆盖读音、单 token、且 `Pos1 == "接頭辞"` 的词块，且主词首词元不是 `接頭辞`，系统 SHALL 先尝试复用 UniDic `P1`/`P2`/`P6`/`P13`/`P14` 规则（`MorphologicalPitchRules.ResolveAttachedPrefixPosition`）将前置接头辞并入短语起点；若前置接头辞规则不支持或缺少必需元数据（如 `P13` 且 `aType == "*"`），则仅跳过该接头辞，不影响主词自身与后续接尾辞/付属語的正常连读。
- **附着条件与硬边界**：跨词块短语遵循 `[可选单 token 接頭辞] + 主词 + [0..N 接尾辞] + [0..M 助詞/助動詞]` 的单调顺序。仅当紧邻后续词块满足以下全部条件时，才顺序并入当前音调短语：(a) 与前驱词块属于同一个非空 `SegmentId`（或同为无 `SegmentId` 的单句测试序列）；(b) 源词元 UTF-16 `StartOffset` 严格紧邻连续（`prevLastToken.StartOffset + prevLastToken.Surface.Length == nextFirstToken.StartOffset`），任何标点、空白或跨段间隔 MUST 截断短语；(c) 该后续词块 `HasOverriddenReading == false` 且全部 `SourceTokens` 的 `Pos1` 均为 `接尾辞`、`助詞` 或 `助動詞`，并遵守单调阶段约束（一旦前驱或当前词块内已出现 `助詞`/`助動詞`，不得再附着 `接尾辞`；支持 `さんが` 等未覆盖的合并 `[接尾辞, 助詞]` 词块）；(d) 调用 `MorphologicalPitchRules.ResolveAttachedAffixAndFunctionPosition` 对累加后的接尾辞与付属語词元依次执行 `C1`–`C5`（含更新主词类别，如 `的` 使 `名詞` 转为 `形状詞`）、`F1`–`F6` 及可选 `M1`/`M2`/`M4` 变调成功且结果位于 `[0, 短语总拍数]` 范围内。
- **前缀失败关闭**：当后续某一个接尾辞或付属語词块缺少规则、出现不支持的标记、被读音覆盖（如 `様だ` → `ようだ`）或结果越界时，延伸立即在该词块之前停止；已验证合法的多词前缀（至少 2 个词块）SHALL 提交各自切片，长度为 1 的孤立词块则保留 `PhrasePitch = null`。
- **切片映射**：系统 SHALL 基于整条短语的 `PitchAccent.BuildPattern(phraseAccentPosition, phraseMoraCount)` 生成全短语高低拍序列，按各成员词块在短语中的拍偏移精确切片写入 `AccentualPhrasePitch`（包含 `Reading`、`HighMorae`、`PhraseAccentPosition`、`PhraseMoraOffset`、`PhraseMoraCount`）。
- **词块内部音调短语切片（`PhraseSegments`）**：跨词块计算结束后，对于 `PhrasePitch == null`、`SpanPitch == null` 且 `SourceTokens.Count > 1` 的多词元词块，系统 SHALL 执行词块内部连读切片并写入 `GroupedWord.PhraseSegments`：
  - 若 `HasOverriddenReading == true`，仅当 `CorrectedPitchAccents` 至少包含 2 个分句且能按 `SurfaceOffset` 与 `Surface` 严格对齐到连续的 `SourceTokens` 切片时，才将未覆盖的紧邻付属語单元经 `MorphologicalPitchRules.ResolveAttachedFunctionPosition` 并入前驱主词并生成切片；未验证覆盖、对齐失败或无任何内部附着发生时 MUST 保持 `PhraseSegments` 为空。
  - 若 `HasOverriddenReading == false`，从左至右将有效主词 token 与严格紧邻的 `助詞`/`助動詞` token 经 `MorphologicalPitchRules.ResolvePosition`（以保留主词 `AModType` 变形规则）组合并生成切片；无法附着的独立 token 保留其单 token 音调或 `Pitch = null`；若整块未发生任何内部附着，MUST 保持 `PhraseSegments` 为空。
  - `GroupedWord.PhraseSegments` MUST NOT 改动 `CorrectedPitchAccents`、`PitchAccents` 或 `WordPitch` 的词法分句。
- **LLM 纠偏与重算后全量刷新**：当 `ApplyReadingOverrides` 更新了句内任意词块的读音或音调、或调用 `WithDictionaryWordPitch`、`WithSpanPitch`、`WithEffectiveReading` 与 `ApplyTo` 时，系统 SHALL 先清空过期的 `PhrasePitch` 与 `PhraseSegments`，再对更新后的完整词块列表重新运行跨词块与词块内部音调短语计算。

#### Scenario: 尾高名词与平板名词后接格助词区分连读高低音
- **WHEN** 句内连续词块为 `花`（`はな`, 音调核 `2`）+ `が`（`助詞`, `動詞/名詞%F1`），以及 `鼻`（`はな`, 音调核 `0`）+ `が`（`助詞`, `動詞/名詞%F1`）
- **THEN** `花 + が` 计算为整组 `[2]`（`LH↓L`），`花` 得到 `HighMorae = [false, true]`、`EndsHeibanPhrase = false`，`が` 得到 `HighMorae = [false]`、`EndsHeibanPhrase = false`；`鼻 + が` 计算为整组 `[0]`（`LHH`），`鼻` 得到 `HighMorae = [false, true]`、`EndsHeibanPhrase = false`，`が` 得到 `HighMorae = [true]`、`EndsHeibanPhrase = true`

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
