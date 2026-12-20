## MODIFIED Requirements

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
- **短语起点（主词资格）**：音调短语仅可由有效词性可映射至 UniDic `F1–F6` 类别（`名詞`、`動詞`、`形容詞`、`形状詞`、`副詞`，以及以 `助動詞-ダ 連用形-ニ` 结尾的 `名詞` 主词）且具备明确整词基础音调核的主词发起；基础音调核按 `SpanPitch.Positions[0]` → 未覆盖单 token `PitchAccentPosition` → 单 token `WordPitch.Positions[0]` 取值。缺少有效整词音调的词块（包括 `SpanPitch` 为空的未合并多词惯用句）MUST NOT 发起跨词块音调短语。
- **附着条件与硬边界**：仅当紧邻后续词块满足以下全部条件时，才顺序并入当前音调短语：(a) 与前驱词块属于同一个非空 `SegmentId`（或同为无 `SegmentId` 的单句测试序列）；(b) 源词元 UTF-16 `StartOffset` 严格紧邻连续（`prevLastToken.StartOffset + prevLastToken.Surface.Length == nextFirstToken.StartOffset`），任何标点、空白或跨段间隔 MUST 截断短语；(c) 该后续词块 `HasOverriddenReading == false` 且全部 `SourceTokens` 的 `Pos1` 均为 `助詞` 或 `助動詞`；(d) 调用 `MorphologicalPitchRules` 对累加后的付属語词元执行 `F1–F6` 及可选 `M1/M2/M4` 变调成功且结果位于 `[0, 短语总拍数]` 范围内。
- **前缀失败关闭**：当后续某一个付属語词块缺少规则、出现不支持的标记或结果越界时，延伸立即在该词块之前停止；已验证合法的多词前缀（至少 2 个词块）SHALL 提交各自切片，长度为 1 的孤立词块则保留 `PhrasePitch = null`。
- **切片映射**：系统 SHALL 基于整条短语的 `PitchAccent.BuildPattern(phraseAccentPosition, phraseMoraCount)` 生成全短语高低拍序列，按各成员词块在短语中的拍偏移精确切片写入 `AccentualPhrasePitch`（包含 `Reading`、`HighMorae`、`PhraseAccentPosition`、`PhraseMoraOffset`、`PhraseMoraCount`）。
- **词块内部音调短语切片（`PhraseSegments`）**：跨词块计算结束后，对于 `PhrasePitch == null`、`SpanPitch == null` 且 `SourceTokens.Count > 1` 的多词元词块，系统 SHALL 执行词块内部连读切片并写入 `GroupedWord.PhraseSegments`：
  - 若 `HasOverriddenReading == true`，仅当 `CorrectedPitchAccents` 至少包含 2 个分句且能按 `SurfaceOffset` 与 `Surface` 严格对齐到连续的 `SourceTokens` 切片时，才将未覆盖的紧邻付属語单元经 `MorphologicalPitchRules.ResolveAttachedFunctionPosition` 并入前驱主词并生成切片；未验证覆盖、对齐失败或无任何内部附着发生时 MUST 保持 `PhraseSegments` 为空。
  - 若 `HasOverriddenReading == false`，从左至右将有效主词 token 与严格紧邻的 `助詞`/`助動詞` token 经 `MorphologicalPitchRules.ResolvePosition`（以保留主词 `AModType` 变形规则）组合并生成切片；无法附着的独立 token 保留其单 token 音调或 `Pitch = null`；若整块未发生任何内部附着，MUST 保持 `PhraseSegments` 为空。
  - `GroupedWord.PhraseSegments` MUST NOT 改动 `CorrectedPitchAccents`、`PitchAccents` 或 `WordPitch` 的词法分句。
- **LLM 纠偏与重算后全量刷新**：当 `ApplyReadingOverrides` 更新了句内任意词块的读音或音调、或调用 `WithDictionaryWordPitch`、`WithSpanPitch`、`WithEffectiveReading` 与 `ApplyTo` 时，系统 SHALL 先清空过期的 `PhrasePitch` 与 `PhraseSegments`，再对更新后的完整词块列表重新运行跨词块与词块内部音调短语计算。

#### Scenario: 尾高名词与平板名词后接格助词区分连读高低音
- **WHEN** 句内连续词块为 `花`（`はな`, 音调核 `2`）+ `が`（`助詞`, `動詞/名詞%F1`），以及 `鼻`（`はな`, 音调核 `0`）+ `が`（`助詞`, `動詞/名詞%F1`）
- **THEN** `花 + が` 计算为整组 `[2]`（`LH↓L`），`花` 得到 `HighMorae = [false, true]`、`EndsHeibanPhrase = false`，`が` 得到 `HighMorae = [false]`、`EndsHeibanPhrase = false`；`鼻 + が` 计算为整组 `[0]`（`LHH`），`鼻` 得到 `HighMorae = [false, true]`、`EndsHeibanPhrase = false`，`が` 得到 `HighMorae = [true]`、`EndsHeibanPhrase = true`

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
