## Context

当前 `KotobaSenpai` 的本地 OCR 链路位于 `KotobaSenpai.Platform.Windows.Ocr.MeikiOcr`（`MeikiOcrEngine` → `MeikiOcrPreprocessor` → `MeikiOcrInferenceSession` → `MeikiOcrResultDecoder` → `MeikiRubyTextFilter` → `MeikiOcrWordRecognizer`），最终产出 `KotobaSenpai.Core.Ocr.WordRecognitionResult`，经 `WordOverlayApplicationService` 送入 `WordGroupingService` 与 `PhraseAnalysisOrchestrator`。

现存管线存在以下导致空白/背景误识别的关键断层：
1. `MeikiOcrEngine.RunOcr` 默认 `detThreshold = 0.7f`、`recThreshold = 0.2f`，所有被检测出的横排框均未经像素级纹理/笔画验证便直接进入 `meiki.text.rec` 推理。
2. `MeikiOcrResultDecoder.Decode` 在行 95 对标点直接执行 `candidate.Conf *= punctuationConfFactor`（`0.2f`），将标点 NMS 权重污染到了 `MeikiChar.Conf`；同时缺少行级置信度与碎片门控，且 `MeikiOcrWordRecognizer` 在转换为 `Core.Ocr.OcrWord` 时完全丢弃了 `charBox.Conf`。
3. `Core` 层的 `WordOverlayApplicationService` 已经持有本地分词器（`ITokenizer` / UniDic）和词典查询能力（`IBatchDictionaryLookup` / JMdict），但此前未在识别输出进入分词编组、帧去重与云端 LLM 前对可疑行做语言学和空间一致性过滤；同时 `Token` 未暴露 MeCab 节点是否为未知词（`MeCabNodeStat.Unk`）。

此外，`KotobaSenpai.Core` 受 `CoreSliceArchitectureTests` 严格约束：
- Layer 0：`Geometry`、`Japanese`、`Logging`、`Errors`、`Settings`、`Session`、`Threading`、`Localization`、`Shortcuts`
- Layer 1：`Llm`、`TargetWindow`、`Updates`
- Layer 2：`Ocr`
- Layer 3：`Tokenization`
- Layer 4：`Dictionary`
- Layer 5：`WordGrouping`、`PhraseAnalysis`
- Layer 6：`Diagnostics`、`Overlay`
- Layer 7：`Workflow`

所有新增或修改的类型必须严格保持只向下层依赖及目录与命名空间完全一致（`IDE0130`）。

## Goals / Non-Goals

**Goals:**
- 在 `meiki.text.rec` 推理前引入零分配、像素级“文字存在性”预检（`MeikiTextPresenceGate`），拦截纯色、渐变、柔焦背景与单条水平 UI 边框。
- 引入分级置信度门控（默认 `detThreshold = 0.75f`、保持 `recThreshold = 0.2f`、分离标点 NMS 排序分数与原始置信度、`MeikiLineConfidenceGate` 过滤低置信幽灵行及低置信碎片/畸形框）并将原始字符置信度透传至 `OcrWord` / `OcrLine`。
- 暴露 `Token.IsUnknown`，并在 Layer 7 `KotobaSenpai.Core.Workflow` 中新增 `IOcrLineAuthenticityFilter` / `OcrLineAuthenticityFilter`，基于 UniDic OOV、JMdict 批量词典覆盖度、日语字符分布与空间锚点孤立度过滤中低置信度伪文本行。
- 通过 `WordOverlayWorkflowOptions.LineAuthenticityFilter` 在 `WordOverlayApplicationService.RecognizeCoreAsync` 后立即执行过滤，确保假行不进入去重键、本地分词或云端 LLM 请求，同时保持完全向后兼容。

**Non-Goals:**
- 不替换或新增 ONNX 模型，不接入 `OneOCR`、`MangaOCR` 或多模态 VLM 视觉精校。
- 不改动 `MeikiOcrPreprocessor.cs` 既有的向左扩框策略（`box.X1 - height`）或 `OcrTextNormalizer.RemoveStrayLineSeparators`。
- 不修改 LLM 请求体格式、`PhraseGroupSchema`、WPF 叠加层渲染或竖排文本支持。

## Decisions

### D1. `MeikiTextPresenceGate` 直接扫描 `bgra32` 原始内存与三信号正交判定
- **位置与输入**：新增内部纯静态辅助类 `src/KotobaSenpai.Platform.Windows/Ocr/MeikiOcr/MeikiTextPresenceGate.cs`，在 `MeikiOcrEngine.RunOcr` 选出横排候选框（`SelectHorizontalBoxes`）之后、`MeikiOcrPreprocessor.CreateRecognitionBatch` 之前，直接基于原始 `ReadOnlySpan<byte> bgra32`、`width`、`height` 和**未左扩的原始检测框** `MeikiBox` 执行评估。
  - 理由：此时帧已驻留内存且尚未被 `Resize` 或左扩吞入空白背景；直接读取 `bgra32` 跨度零额外 `Bitmap` 分配，也便于单元测试构造纯内存合成像素块。
- **三项正交信号与默认阈值**：
  - 亮度转换：$L = 0.299R + 0.587G + 0.114B$（内存顺序 `[p]=B, [p+1]=G, [p+2]=R`）。
  1. **边缘梯度能量**：二维一阶差分 $G = \max(|G_x|, |G_y|)$，要求平均梯度能量 `>= 3.5f` 且强边缘像素占比（$G \ge 18$）`>= 0.02f`（兼顾如 `一`/`ー` 等纯水平笔画，同时排除纯色、平滑渐变、模糊背景）。
  2. **局部对比度与双峰分离度**：基于 256-bin 亮度直方图计算 `P95 - P5 >= 24`，并计算最大 Otsu 类间方差 $\sigma_B^2 = \omega_0 \omega_1 (\mu_0 - \mu_1)^2 \ge 80f$（排除低对比平涂底色和柔光阴影）。
  3. **水平笔画过零率（含窄框/单字保护）**：按 Otsu 阈值 $T^*$ 二值化后，扫描框高度 `20%–80%` 中心带行上的 `0↔1` 跳变。
     - 宽框（`width > 2.0 * height`）：要求中心带峰值水平跳变满足周期性笔画要求（例如基于 `width / height` 温和缩放并设合理上限），从而剔除整行贯通的水平 UI 分割线或边框矩形（其内部中心行水平跳变为 `0` 或仅首尾各 `1` 次）。
     - 窄框/单字框（`width <= 2.0 * height`）：只要水平跳变 `>= 2` **或** 垂直跳变 `>= 2` 即通过，保护单字（如 `一`、`ー`、`日`）不被误杀。
- **备选**：先经 `CreateRecognitionBatch` 生成 `960x32` 缩放张量后再检测 → 拒绝。缩放到 `32px` 高会模糊边缘且浪费内存拷贝与预处理计算。

### D2. 分离标点 NMS 排序权重与 `MeikiChar.Conf` 原始置信度
- **问题**：当前 `MeikiOcrResultDecoder.Decode` 在行 95 对标点直接执行 `candidate.Conf *= punctuationConfFactor`（`0.2f`）。如果直接保留该行为，带引号的合法短句（例如 `「あ」`）的均值会被标点拉低至 `~0.47`，导致误杀并污染透传给 Core 的真实置信度。
- **做法**：在 `Candidate` 内部区分 `RawConf`（原始模型分数）和 `NmsScore`（仅在 NMS 排序与去重阶段对标点乘以 `punctuationConfFactor`）。最终写入 `MeikiChar.Conf` 的必须是未缩放的 `RawConf`。
- **备选**：仅修改 `MeikiLineConfidenceGate` 忽略标点 → 不充分，因为 `OcrWord.Confidence` 透传至 Core 后仍会出现标点置信度失真。

### D3. `MeikiLineConfidenceGate` 放置在 `Decode` 之后、`MeikiRubyTextFilter` 之前
- **位置理由**：若幽灵误检行中包含碰巧被误认的汉字，而 `MeikiRubyTextFilter` 运行在它之前，这些假汉字会混入 `allKanji` 集合进而错误判定旁边的合法假名为振假名。因此 `MeikiLineConfidenceGate` 必须在 `Decode` 之后、`MeikiRubyTextFilter.RemoveRubyAnnotations` 之前执行。
- **判定规则**：
  1. **幽灵行门控**：优先取行内非标点字符计算均值与最大值（纯标点行回退取全部字符）。若 `meanConf < 0.55f` 或 `maxConf < 0.68f`，整行丢弃。
  2. **孤立碎片与畸形框过滤**：
     - 长度为 `1–2` 的行：若全为标点/非日语符号，或平均置信度 `< 0.75f`，整行丢弃（保留 `金額`、`はい`、`あ！` 等高置信短词）。
     - 字符长宽比畸形：若某字符框 `w/h > 4.5f` 或 `h/w > 6.0f` 且原始置信度 `< 0.70f` 则剔除该字符（进而若整行无剩余有效字符则丢弃）；显式豁免天然扁宽或细长字符：`一`、`ー`、`―`、`－`、`…`、`‥`、`|`、`｜`、`「`、`」`、`『`、`』`、`(`、`)`、`（`、`）`。
- **引擎默认参数**：`MeikiOcrEngine.RunOcr` 默认 `detThreshold` 由 `0.7f` 温和上调至 `0.75f`，`recThreshold` 维持 `0.2f`。实测标定：在黄金测试夹具 `meikiocr-leading-stroke.png` 上，`detThreshold = 0.80f` 会在检测阶段提前漏掉 `"一週間"`（检测分约 `0.76–0.77`），而 `0.75f` 可完整召回全部分析行并由 Gate 1–3 在后续拦截背景误检。

### D4. `OcrWord.Confidence` 与 `OcrLine` 聚合属性的向后兼容扩展
- `src/KotobaSenpai.Core/Ocr/OcrWord.cs` 新增 `public float Confidence { get; }`，构造函数签名为 `OcrWord(string? text, ScreenRect frameBounds, float confidence = 1.0f)`，校验 `!float.IsNaN(confidence) && confidence is >= 0f and <= 1f`（否则抛 `ArgumentOutOfRangeException`）。默认值 `1.0f` 保证现有大量手写测试夹具无需修改即可保持高置信放行语义。
- `src/KotobaSenpai.Core/Ocr/OcrLine.cs` 新增只读计算属性 `MeanConfidence`、`MinConfidence`、`MaxConfidence`（`Words.Count == 0` 时返回 `0f`）。
- `MeikiOcrWordRecognizer` 构造 `CoreOcrWord` 时传入 `Math.Clamp(charBox.Conf, 0f, 1f)`，并在 `DumpDiagnostics` 写入每行的 `meanConf` 与 `minConf`，便于真实画面回归标定。

### D5. `Token.IsUnknown` 由 `UniDicTokenizer` 从 `MeCabNodeStat.Unk` 映射
- `src/KotobaSenpai.Core/Tokenization/Token.cs` 新增 `public bool IsUnknown { get; }` 及可选尾参 `bool isUnknown = false`，保证既有手工构造 `Token` 的测试零破坏。
- `src/KotobaSenpai.Platform.Windows/Japanese/UniDicTokenizer.cs` 在 `Tokenize` 循环中传入 `isUnknown: node.Stat == MeCabNodeStat.Unk`。

### D6. `OcrLineAuthenticityFilter` 放在 Layer 7 `KotobaSenpai.Core.Workflow` 并由 `WordOverlayApplicationService` 接线
- **层序考量**：`OcrLineAuthenticityFilter` 需要同时读取 `Core.Ocr`（L2）、`Core.Tokenization`（L3）和 `Core.Dictionary`（L4）。如果放进 `Core.Ocr`（L2）或 `Core.PhraseAnalysis`（L5，不能依赖同层或绕开结构），要么直接违反 `CoreSliceArchitectureTests` 的单向层序约束，要么污染 `PhraseAnalysis` 职责。放在 Layer 7 `KotobaSenpai.Core.Workflow` 可合法向下依赖 L0–L4 全部能力且完全不触动 `CoreSliceArchitectureTests` 的切片表。
- **执行时机**：在 `WordOverlayApplicationService.RecognizeCoreAsync` 中于 `_recognizer.RecognizeAsync(...)` 返回后立即调用 `_lineAuthenticityFilter?.Filter(result.Lines)` 并回填 `result with { Lines = filtered }`。
  - **关键优势**：只会在 `StableWindowWordRecognizer` 稳定确认之后执行一次（不拖慢 200ms 采样循环），且执行在 `BeginChangedAndShowAsync` 帧去重键生成、`WordGroupingService` 分词建框以及 `PhraseAnalysisOrchestrator` 云端请求之前——被过滤的假行彻底无机会触发渲染或 LLM 调用。
- **可选性**：通过 `WordOverlayWorkflowOptions.LineAuthenticityFilter`（默认 `null`）注入，`CoreDomainRegistration` 在生产环境注册 `IOcrLineAuthenticityFilter` → `OcrLineAuthenticityFilter`。未注入该选项的既有单测行为保持不变。

### D7. 确定性语言学与空间真伪评分规则及“无锚点豁免”原则
- **高置信快速通道与锚点建立**：`MeanConfidence >= 0.78f` 的行无条件通过，并收集为 `anchorLines`（提取字符中位高度与各行垂直中心 `Y`）。
- **中低置信行（`MeanConfidence < 0.78f`）评分**：
  1. 对待检行调用 `ITokenizer.Tokenize(line.Text)`；收集所有内容词候选形式（`Lemma`、`OrthBase`、`Surface`）在整帧内合并执行**单次** `IBatchDictionaryLookup.LookupForms(...)`（避免 N 次 SQLite 查询）。
  2. 计算三项局部指标并合成确定性总分 `score`：
     - **基础置信信号**：基于 `line.MeanConfidence` 线性映射。
     - **语言学真实性（UniDic + JMdict）**：计算已知词比例（`!token.IsUnknown` 且非纯未知記号/空白）、有效日语语法词性（助词/助动词/动词/名词等）以及实词在 JMdict 的覆盖率；全未知/零词典命中的乱码串大幅扣分。
     - **字符集分布**：存在平假名或合法日语助词加分；纯符号/标点杂糅、无词典支持的孤立片假名碎片或无假名伴随的孤立汉字串扣分。
     - **空间几何孤立惩罚**：仅当 `anchorLines.Count > 0` 时计算：若候选行字符中位高度相对锚点中位高度 `< 0.45x` 或 `> 2.2x`，或距最近锚点垂直距离超过 `3.0x` 锚点中位高度且邻域无同级文本行，则施加孤立惩罚。**当 `anchorLines.Count == 0` 时，空间惩罚恒为 `0f`**，确保屏幕上只出现单行中低置信度台词时不会被错误淘汰。
  3. 总分低于 `0.45f` 时剔除该行，并通过 `ILogger` 输出诊断摘要（文本截断、置信度、OOV 率、JMdict 命中数、总分）。

## Risks / Trade-offs

- **[Risk] 像素阈值或行级置信度门控对低对比度描边字、半透明对话框或艺术字过严，导致真字幕漏检** → **Mitigation**: 第一道像素门控仅针对明显的空白/渐变/单线边框设定保守下限，对窄框/单字启用水平或垂直双方向跳变豁免；`recThreshold` 保持 `0.2f`；所有默认阈值作为命名常量集中管理且函数支持参数覆盖；同时在 `DumpDiagnostics` 中输出每行置信度与过滤统计，便于基于实际游戏截图迅速微调校准。
- **[Risk] 仅含稀有汉字或专有名词、未收录于 JMdict 且字符置信度在 `[0.55f, 0.78f)` 之间的短行被误判为背景幻觉** → **Mitigation**: `MeanConfidence >= 0.78f` 完全豁免语言学过滤；对于 `< 0.78f` 的行，评分采用“置信度 + UniDic 词法 + JMdict + 字符集 - 空间孤立”的加权融合而非单一指标一票否决，且当无高置信锚点行时空间惩罚归零，降低单行台词误杀率。
- **[Risk] `StableWindowWordRecognizer` 在本地确认阶段本身会每 200ms 跑一次 `MeikiOcrWordRecognizer`** → **Mitigation**: Gate 1（`MeikiTextPresenceGate`）与 Gate 2（`MeikiLineConfidenceGate`）内嵌在 `MeikiOcrEngine` 中，提前剔除背景误检框不仅减少每轮无效的 `meiki.text.rec` 推理次数，还能避免随机闪现的背景假字反复打断 `StableWindowWordRecognizer` 的 600ms 文本稳定确认窗口。

## Migration Plan

1. 按架构层次自底向上实施：先在 `KotobaSenpai.Core` 扩展 `OcrWord`、`OcrLine` 与 `Token.IsUnknown`（全部向后兼容默认值）；再实现 `Platform.Windows` 侧 `MeikiTextPresenceGate`、`MeikiLineConfidenceGate`、`MeikiOcrResultDecoder` 原始置信度保留与 `UniDicTokenizer.IsUnknown` 映射；最后实现 `Core.Workflow` 层的 `IOcrLineAuthenticityFilter`、`OcrLineAuthenticityFilter` 及 `WordOverlayApplicationService` + `CoreDomainRegistration` 接线。
2. 补齐单元测试、架构测试与端到端回归测试，确保已有黄金样本（如 `meikiocr-leading-stroke.png`）与全部既有测试套件 100% 通过。
3. 回滚策略：Gate 1/Gate 2 可通过阈值或开关退回既有默认行为，Gate 3 通过不注入 `WordOverlayWorkflowOptions.LineAuthenticityFilter` 即可瞬间旁路。
