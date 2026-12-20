## MODIFIED Requirements

### Requirement: Token-boundary dictionary spans
系统 SHALL 在 UniDic 输出的完整 token 边界上生成连续候选词块，不得从 token 中间开始或结束；候选 SHALL 在一次识别内批量查询词典，并按从左到右的最长覆盖选择非重叠 span。对于包含至少一个汉字的多 token 候选，除精确拼接各 token `Surface` 外，当末尾 token 为可活用动词或形容词且其 `Surface` 与辞书形（`OrthBase`/`Lemma`）不同时，系统 SHALL 额外生成“前缀 `Surface` + 末尾 token 辞书形”作为词典候选；命中后 SHALL 按既有活用延续规则吸收紧随其后的助动词及接续助词 `て`/`で`，使单个 span 覆盖完整出现形，并以命中的辞书形作为 `LookupKey`。纯假名多 token 序列 SHALL 不触发末尾辞书形归一化匹配，以避免误合并普通助词与活用短串。

对于紧邻汉字词元的可规范化阿拉伯数字片段（半角 `0-9` 或全角 `０-９` 构成的无前导零的 1–99 整数），系统 SHALL 额外生成将数字片段规范化为汉数字的词典查词候选（例如为 `1週間` 生成 `一週間` 查词键），并在命中唯一词典读音时保留原始 OCR `Surface`（`1週間`）同时采用命中的有效读音（`いっしゅうかん`）；若规范化后的词典条目存在多个读音导致未生成唯一读音、且源词元中包含空读音（如 `3分` 规范化命中 `三分` 的多读音词条），系统 SHALL 回退至白名单助数词规则推导有效读音（`さんぷん`）。当连续 token 序列未在 JMdict 命中整词，但严格匹配 `[合法前部（1–99 汉数字/半角/全角数字或「何」；「曜日」对应「月/火/水/木/金/土/日/何」）] + [白名单助数词（週間/時間/年生/ヶ月/か月/ヵ月/カ月/箇月/曜日/人/回/枚/冊/本/個/分/円/年/日/歳/才/階）]` 时，系统 SHALL 将其合并为单个连续 span，并依据标准音变表（含促音化、连浊及 `ひとり/ふたり/ついたち/はつか/はたち` 等不规则读音）推导其有效读音；超出可确定范围的数字或非白名单助数词（如 `三軒`）SHALL 不强行合并或编造读音。

当非活用多 token 词典候选以格助词或系助词（`助詞-格助詞` 或 `助詞-係助詞`）结尾、其前序主干包含汉字且自身已命中词典词条、且候选全部词典读音中没有任何一项与各源 token UniDic 读音拼接结果一致时，系统 SHALL 拒绝在该助词处闭合合并（但仍应继续考察跨越该助词的更长复合词或惯用语）；对于词典读音命中源 token 读音拼接的汉字加助词词条（如 `為に`、`故に`），系统 SHALL 保留正常合并。当纯假名多 token 词典候选以格助词或系助词（`助詞-格助詞` 或 `助詞-係助詞`）开头、且命中的词典词条中没有任何词条的 `Headword` 以该助词表记开头时，系统 SHALL 拒绝该误合并（如阻止 `は + いい` 碰撞 `廃位`/`配意`），同时保留真正的助词开头表达（如 `でも`、`について`、`として`）。当复合词表记以平假名或长音符开头、而唯一词典读音不以该字面平假名前缀开头时（如 `いい天気` 对应 JMdict 读音 `よいてんき`），系统 SHALL 不使用该词典读音覆盖源 token 读音。

#### Scenario: Prevent a cross-token false match
- **WHEN** token 序列为 `も`、`ちゃんと`，且词典存在 `もち` 但不存在 `もちゃんと`
- **THEN** 系统不得生成 `もち` span；`も` 与 `ちゃんと` 各自保持为独立 span

#### Scenario: Merge a dictionary word across UniDic tokens
- **WHEN** token 序列为 `で`、`も`，且词典存在 `でも`
- **THEN** 系统生成一个覆盖两个 token 的 `でも` span，不同时生成重叠的 `で` span

#### Scenario: Merge a conjugated multi-token idiom with trailing lemma normalization
- **WHEN** token 序列为 `踵`、`を`、`返し`（`OrthBase=返す`）、`て`，且词典存在 `踵を返す`
- **THEN** 系统生成一个覆盖全部 4 个 token 的 `踵を返して` span，其 `LookupKey` 为 `踵を返す`，不将其拆成独立片段；`頭を垂れた` 命中 `頭を垂れる` 同理

#### Scenario: Pure-kana tokens do not trigger conjugated multi-token normalization
- **WHEN** 连续纯假名 token 序列（如 `に`、`し`、`た`）中末尾 token 发生活用变形
- **THEN** 系统不为该纯假名序列生成末尾辞书形多词候选，避免误命中无关假名词条

#### Scenario: Share the resolved span with lookup and underline
- **WHEN** 一个候选 span 在识别阶段已命中或确认未命中词典
- **THEN** 下划线热区、悬停弹窗和诊断 SHALL 使用同一个 span 结果，不得在悬停时从单个字符重新猜词

#### Scenario: Resolve inflection chains with UniDic lemma
- **WHEN** UniDic 输出一个有词典 lemma 的动词/形容词，后面紧跟活用助动词（如 `なかっ` + `た`）
- **THEN** 系统以基础 lemma 查词，同时让 span 覆盖完整出现形 `なかった`

#### Scenario: Hard boundaries
- **WHEN** 候选 token 之间存在标点、空白或非连续字符偏移
- **THEN** 系统不得跨越该边界合并词块

#### Scenario: 半角数字加助数词通过数字规范化命中词典
- **WHEN** token 序列为 `1`、`週間`，JMdict 收录 `一週間`（唯一读音 `いっしゅうかん`）而未收录 `1週間`
- **THEN** 系统生成一个覆盖 `1週間` 的 span，保留 `Surface = "1週間"`，并将有效读音设为 `いっしゅうかん`

#### Scenario: JMdict 多读音数字助数词回退白名单读音推导
- **WHEN** token 序列为 `3`（读音空）、`分`（`ぷん`），规范化命中 JMdict 多读音词条 `三分`（`さんぶん`/`さんぷん`/`さんぶ`）
- **THEN** 系统保留 `Surface = "3分"` 并回退至白名单助数词推导有效读音 `さんぷん`

#### Scenario: JMdict 缺整词条目时合并白名单助数词并推导有效读音
- **WHEN** token 序列为 `三`、`週間`（或 `3`、`ヶ月`，或 `三`、`冊`），且 JMdict 中没有对应整词记录
- **THEN** 系统将其合并为单个 span `三週間`（或 `3ヶ月`、`三冊`），并推导出有效读音 `さんしゅうかん`（或 `さんかげつ`、`さんさつ`）；非白名单助数词（如 `三軒`）仍保持未合并

#### Scenario: 数词续接位置仍参与普通词典匹配
- **WHEN** token 序列为 `百`、`一`、`度`，且 JMdict 仅命中 `一度`
- **THEN** `一度` 仍参与普通复合词匹配。从数词续接位置开始的候选不使用数字归一化或白名单助数词推导

#### Scenario: Preserve source readings when compound dictionary reading contradicts leading hiragana
- **WHEN** token 序列为 `いい` + `天気`，JMdict 命中 `いい天気` 且唯一读音为 `よいてんき`
- **THEN** 系统保留 `いい天気` span，但不覆盖成 `よいてんき`，沿用源 token 读音 `いいてんき` 与既有音调

#### Scenario: Reject particle-closing compounds that conflict with the stem reading
- **WHEN** token 序列为 `一時`（`いちじ`）+ `に`（`助詞-格助詞`）、`今日`（`きょう`）+ `は`（`助詞-係助詞`）、`誰`（`だれ`）+ `が`（`助詞-格助詞`）或 `彼`（`かれ`）+ `の`（`助詞-格助詞`），且词典同时收录前序词条与读音冲突的整词 `一時に`（`いちどきに`）/ `今日は`（`こんにちは`）/ `誰が`（`たが`）/ `彼の`（`あの` / `かの`）
- **THEN** 系统不在助词处闭合合并，前序汉字词保持独立 span 并保留原有读音

#### Scenario: Reject particle-leading pure-kana reading collisions
- **WHEN** token 序列为 `は`（`助詞-係助詞`）+ `いい`（形容词），而词典中 `はいい` 仅对应汉字开头的词条（如 `廃位`、`配意`）
- **THEN** 系统拒绝将其合并为 `はいい`，保留 `は` 与 `いい` 为独立 span；对于词典 `Headword` 以该助词开头的纯假名组合（如 `でも`、`について`），仍正常合并

#### Scenario: Preserve reading-consistent kanji plus particle compounds
- **WHEN** token 序列为 `為`（`ため`）+ `に`（`助詞-格助詞`）或 `故`（`ゆえ`）+ `に`（`助詞-格助詞`），且词典整词唯一读音与源 token 读音拼接结果（`ために` / `ゆえに`）一致
- **THEN** 系统正常合并为单个 span `為に` / `故に`

#### Scenario: Preserve longer particle-bridged idioms
- **WHEN** token 序列为 `頭` + `を`（`助詞-格助詞`）+ `垂れる` 或 `目` + `の`（`助詞-格助詞`）+ `当たり`，即使前缀加助词命中冲突词条
- **THEN** 系统继续向后扫描并合并为完整惯用语 span `頭を垂れる` / `目の当たり`
