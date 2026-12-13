## ADDED Requirements

### Requirement: 音调短语（Accentual Phrase）跨词块连读变调计算
在不改变 `GroupedWord` 词块边界、`Rects`、`LookupKey`、下划线命中检测或 LLM 请求负载的前提下，系统 SHALL 对同一句段（`SegmentId`）内有序排列的 `GroupedWord` 列表执行轻量的音调短语（Accentual Phrase / 文节）连读变调计算，并将结果按词块拍范围切片保存至 `GroupedWord.PhrasePitch`（`AccentualPhrasePitch`）：
- **短语起点（主词资格）**：音调短语仅可由有效词性可映射至 UniDic `F1–F6` 类别（`名詞`、`動詞`、`形容詞`、`形状詞`、`副詞`）且具备明确整词基础音调核的主词发起；基础音调核按 `SpanPitch.Positions[0]` → 未覆盖单 token `PitchAccentPosition` → 单 token `WordPitch.Positions[0]` 取值。缺少有效整词音调的词块（包括 `SpanPitch` 为空的未合并多词惯用句）MUST NOT 发起音调短语。
- **附着条件与硬边界**：仅当紧邻后续词块满足以下全部条件时，才顺序并入当前音调短语：(a) 与前驱词块属于同一个非空 `SegmentId`（或同为无 `SegmentId` 的单句测试序列）；(b) 源词元 UTF-16 `StartOffset` 严格紧邻连续（`prevLastToken.StartOffset + prevLastToken.Surface.Length == nextFirstToken.StartOffset`），任何标点、空白或跨段间隔 MUST 截断短语；(c) 该后续词块 `HasOverriddenReading == false` 且全部 `SourceTokens` 的 `Pos1` 均为 `助詞` 或 `助動詞`；(d) 调用 `MorphologicalPitchRules` 对累加后的付属語词元执行 `F1–F6` 及可选 `M1/M2/M4` 变调成功且结果位于 `[0, 短语总拍数]` 范围内。
- **前缀失败关闭**：当后续某一个付属語词块缺少规则、出现不支持的标记或结果越界时，延伸立即在该词块之前停止；已验证合法的多词前缀（至少 2 个词块）SHALL 提交各自切片，长度为 1 的孤立词块则保留 `PhrasePitch = null`。
- **切片映射**：系统 SHALL 基于整条短语的 `PitchAccent.BuildPattern(phraseAccentPosition, phraseMoraCount)` 生成全短语高低拍序列，按各成员词块在短语中的拍偏移精确切片写入 `AccentualPhrasePitch`（包含 `Reading`、`HighMorae`、`PhraseAccentPosition`、`PhraseMoraOffset`、`PhraseMoraCount`）。
- **LLM 纠偏后全量刷新**：当 `ApplyReadingOverrides` 更新了句内任意词块的读音或音调后，系统 SHALL 对更新后的完整词块列表重新运行音调短语计算，使主词与紧邻付属語同步切换至新短语连读曲线（若新读音导致主词音调未知，则清除原主词与紧邻付属語过期的 `PhrasePitch`）。

#### Scenario: 尾高名词与平板名词后接格助词区分连读高低音
- **WHEN** 句内连续词块为 `花`（`はな`, 音调核 `2`）+ `が`（`助詞`, `動詞/名詞%F1`），以及 `鼻`（`はな`, 音调核 `0`）+ `が`（`助詞`, `動詞/名詞%F1`）
- **THEN** `花 + が` 计算为整组 `[2]`（`LH↓L`），`花` 得到 `HighMorae = [false, true]`、`EndsHeibanPhrase = false`，`が` 得到 `HighMorae = [false]`、`EndsHeibanPhrase = false`；`鼻 + が` 计算为整组 `[0]`（`LHH`），`鼻` 得到 `HighMorae = [false, true]`、`EndsHeibanPhrase = false`，`が` 得到 `HighMorae = [true]`、`EndsHeibanPhrase = true`

#### Scenario: 副助词与助动词按 UniDic F1–F6 触发连读变调并支持多层付属語连续附着
- **WHEN** 连续词块为 `東京`（`0`）+ `まで`（`助詞`, 含 `名詞%F2@1`）或 `京都`（`1`）+ `まで`，以及连续三词块 `東京` + `まで` + `に`（`助詞`, `名詞%F1`）
- **THEN** `東京 + まで` 触发在 `ま` 后的下降核并切片映射至 `東京` 与 `まで`，`京都 + まで` 保持 `京都` `[1]` 并使 `まで` 保持全低音，且 `東京 + まで + に` 连续应用 `F1` 递推至 `に`

#### Scenario: 标点空白与不支持的付属語边界失败关闭且保留已验证前缀
- **WHEN** 主词与助词之间存在空格或逗号间隔，或主词后依次跟随可解析助词 `まで` 与缺失 `AConType` 的第二助词
- **THEN** 空格/逗号间隔处不跨界合并；第二助词处失败关闭停止延伸，但已验证的 `主词 + まで` 前缀保留 `PhrasePitch`，而首助词即不支持时主词与助词均保持 `PhrasePitch = null`

#### Scenario: LLM 纠偏主词读音后同步刷新主词与紧邻助词的音调短语切片
- **WHEN** `ApplyReadingOverrides` 将 `額`（`がく[2]`）后紧邻 `に` 纠偏为 `ひたい[0]`（或因缺失词格元数据转为音调未知）
- **THEN** 系统重新计算整列表的 `PhrasePitch`，使 `額` 与紧邻 `に` 同步更新为 `ひたい + に` 的连读高低音切片（或在音调未知时双双清空过期 `PhrasePitch`）

#### Scenario: 音调短语计算不改变词块边界与 LLM 负载
- **WHEN** 系统执行含音调短语计算的识别与分析流程
- **THEN** `GroupedWord` 的数量、`Surface`、`Rects`、`LookupKey`、`SegmentSpanIndex` 以及发送给 LLM provider 的请求负载均与未启用前完全一致

### Requirement: 覆盖层按音调短语切片绘制连读高低音并保持弹窗词法音调独立
在渲染游戏画面叠加层时，系统 SHALL 优先使用 `GroupedWord.PhrasePitch` 的切片高低音序列绘制连读效果，同时保持悬停弹窗的词法音调独立不混入短语级变化：
- 当 `GroupedWord.PhrasePitch` 非空时，`OverlayAnnotationLayer` SHALL 使用 `PhrasePitch.HighMorae` 对汉字振假名和假名圆点（包括 `が`、`まで`、`だけ`、`くらい` 等独立助词/助动词词块）上色，且仅当 `PhrasePitch.EndsHeibanPhrase` 为 `true` 时在短语末尾画平板横杠（不在仍后接附着助词的平板主词末尾提前画横杠）。
- 当 `GroupedWord.PhrasePitch` 为空时，`OverlayAnnotationLayer` SHALL 保持既有渲染优先级（`SpanPitch` → `CorrectedPitchAccents` → `PitchAccents` → 单色振假名）。
- `OverlayAnnotationLayer.Matches` SHALL 对 `PhrasePitch` 执行逐值比较（包括 `HighMorae` 的元素序列相等性），确保主词音调刷新引发短语轮廓变化时增量渲染能重绘所有受影响的主词和付属語词块。
- 悬停弹窗（`WordMeaningView` 与 `PhrasePopupViewModel`）SHALL 继续展示每个词块自身的词法音调（`SpanPitch` / `WordPitch` / `PitchAccents`），不得用 `PhrasePitch` 替代主词的词典/形态学音调，也不得把整条短语的音调当成助词自身的词法音调展示在助词弹窗中。

#### Scenario: 覆盖层在尾高词与平板词后的助词上分别绘制低音点与高音点及短语末尾平板标记
- **WHEN** 叠加层渲染 `花[2] + が` 与 `鼻[0] + が`
- **THEN** `花 + が` 中的 `が` 上方绘制蓝色低音圆点且不绘制平板横杠；`鼻 + が` 中的 `鼻` 上方不绘制提前的平板横杠、`が` 上方绘制红色高音圆点并在 `が` 末尾绘制平板横杠

#### Scenario: 悬停弹窗保持主词与助词各自的词法音调展示
- **WHEN** 用户在叠加层悬停查看 `花[2] + が` 中的 `花` 或 `が`
- **THEN** `花` 的弹窗继续显示其词法音调 `② LH↓`，`が` 的弹窗保持助词自身释义与文法信息，不显示整组短语 `花 + が` 的音调核

#### Scenario: 主词音调变化引起短语切片更新时增量渲染刷新相关词块
- **WHEN** `WordOverlaySession` 因 LLM 读音纠偏刷新了主词及紧邻助词的 `PhrasePitch.HighMorae` 或 `EndsHeibanPhrase`
- **THEN** `OverlayAnnotationLayer.Render` 判定相关词块不再 `Matches`，并重绘更新后的振假名颜色、圆点及平板横杠
