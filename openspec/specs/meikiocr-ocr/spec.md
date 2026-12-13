# meikiocr-ocr Specification

## Purpose
TBD - created by archiving change replace-ocr-with-meikiocr. Update Purpose after archive.
## Requirements
### Requirement: Local ONNX OCR engine
系统 SHALL 使用本地 ONNX meikiocr 引擎对捕获帧执行日语 OCR，通过 ONNX Runtime 加载文本检测与识别模型。引擎 SHALL 在无网络环境下完成推理，不得依赖 Windows 系统 OCR 语言包。

#### Scenario: Bundle models are present
- **WHEN** 3 个 .onnx 模型（检测、横排识别、竖排识别）随发布打包且可加载
- **THEN** 引擎成功初始化并可就任意捕获帧执行日语 OCR

#### Scenario: Required model is missing
- **WHEN** 任一必需的 .onnx 模型文件在程序目录或环境变量指定目录中缺失
- **THEN** 引擎不伪造识别结果，返回可操作、指明缺失模型与放置方式的错误

### Requirement: Character-level recognition output
系统 SHALL 对每个检测到的文本行返回逐字符的识别结果，每个字符包含原文、字符框和未受标点降权污染的原始置信度。系统 SHALL 使用 `punctuationConfFactor` 仅在非极大值抑制（NMS）阶段对标点候选置信度加权排序以去除重叠误检，同时在输出 `MeikiChar.Conf` 中保留原始识别置信度，并输出通过行级置信度门控且按阅读序列排序的字符列表。

#### Scenario: Recognize characters in a line
- **WHEN** 检测器定位到一行文本且识别模型返回该行字符并经过行级置信度门控
- **THEN** 系统返回按阅读顺序排列的字符列表，每个字符带有非空文本、字符框坐标和未受 `punctuationConfFactor` 缩放的原始置信度

#### Scenario: Overlapping character candidates
- **WHEN** 识别模型对同一位置返回多个重叠的候选字符（包括标点与普通字符重叠）
- **THEN** 系统按 `punctuationConfFactor` 调整后的 NMS 分数执行非极大值抑制以保留非重叠最优字符并丢弃重叠项，但最终写入 `MeikiChar.Conf` 的置信度仍为模型的原始置信度

### Requirement: Horizontal text recognition
系统 SHALL 对每个检测到的文本行判定横排或竖排，并**仅对横排文本行（宽 ≥ 高）执行识别**。横排文本按自左向右阅读，字符按 x 坐标升序排列。竖排文本行（高 > 宽）第一阶段 SHALL 被跳过，不执行识别、不产生识别结果。

#### Scenario: Horizontal text line
- **WHEN** 文本行宽大于等于高
- **THEN** 系统使用横排识别模型，字符按 x 坐标升序排列

#### Scenario: Vertical text line is skipped in first phase
- **WHEN** 文本行高大于宽
- **THEN** 系统不调用竖排识别模型，不产生该行的识别结果或字符框

<!-- 第二阶段（后续变更）：竖排支持。加载竖排识别模型（32x480），竖排字符按 y 升序、行在段落中按 x 降序（从右到左）；竖排段超过模型高度上限（480px）时按重叠分段识别后合并。-->

### Requirement: Reading order across lines
系统 SHALL 将识别出的横排文本行按阅读顺序排列后返回：横排行按 y 坐标升序，行内字符按 x 坐标升序。竖排行不参与本阶段排序（见竖排第二阶段注释）。

#### Scenario: Order horizontal lines
- **WHEN** 捕获帧包含多行横排文本
- **THEN** 系统按自上而下的顺序返回这些行

### Requirement: Pixel-level text-presence pre-check
在将检测出的横排文本框送入文本识别模型（`meiki.text.rec`）之前，系统 SHALL 直接基于原始 `bgra32` 帧像素在 `MeikiTextPresenceGate` 中对每个原始检测框执行轻量像素级“文字存在性”预检，综合评估三项指标并丢弃未通过阈值的空白或纯纹理误检框：
- **边缘梯度能量**：计算框内灰度亮度 $L = 0.299R + 0.587G + 0.114B$ 的二维一阶差分 $G = \max(|G_x|, |G_y|)$ 平均梯度能量（默认 `>= 3.5f`）与强边缘像素占比（$G \ge 18$，默认 `>= 0.02f`），过滤纯色、平滑渐变与柔焦背景。
- **局部对比度与前背景双峰分离度**：基于 256 级亮度直方图计算 `P95 - P5` 亮度跨度（默认 `>= 24`）及 Otsu 类间方差 $\sigma_B^2$（默认 `>= 80f`），过滤低对比度平涂底色与柔和阴影。
- **水平笔画过零率（含单字保护）**：按 Otsu 阈值 $T^*$ 二值化后扫描中心带行（框高度 `20%–80%`）的 `0↔1` 跳变次数；对宽框（`width > 2.0 * height`）要求周期性笔画交替跳变，过滤单条横向 UI 边框或实心分割线；对窄框/单字框（`width <= 2.0 * height`）在水平跳变 `>= 2` 或垂直跳变 `>= 2` 时即放行，避免误杀合法单字符（如 `一`、`ー`、`日`）。
未通过预检的检测框 MUST NOT 进入 `CreateRecognitionBatch` 或 `meiki.text.rec` 推理，系统 SHALL 通过日志记录被预检过滤的候选框数量。

#### Scenario: Blank, smooth gradient, or soft-blur background box is rejected before recognition
- **WHEN** 文本检测器输出一个覆盖纯色底、平滑渐变或低对比度模糊背景的横排候选框
- **THEN** `MeikiTextPresenceGate` 判定其边缘梯度能量或双峰对比度不足并在识别批处理前丢弃该框，不触发 `meiki.text.rec` 推理

#### Scenario: Horizontal UI divider border line is rejected by stroke zero-crossing check
- **WHEN** 文本检测器输出一个宽于高两倍以上、仅包含一条贯通横线 UI 边框且内部缺少周期性水平笔画跳变的候选框
- **THEN** `MeikiTextPresenceGate` 因水平笔画过零率不足而丢弃该框

#### Scenario: Valid multi-character Japanese text line passes pre-check
- **WHEN** 候选框包含正常对比度且具清晰笔画边缘的多字符日语文本
- **THEN** 三项像素指标均达到阈值，候选框正常进入 `CreateRecognitionBatch` 与识别推理

#### Scenario: Narrow single-character or thin-stroke box is preserved
- **WHEN** 候选框为窄框或单字符框（`width <= 2.0 * height`），包含如 `一`、`ー` 或 `日` 等单个合法汉字/符号
- **THEN** 系统依据单字保护规则（水平或垂直方向存在足够跳变且对比度/梯度达标）放行该框进入识别阶段

### Requirement: Line-level aggregate confidence gate and Core confidence propagation
系统 SHALL 在保留较高检测阈值（默认 `detThreshold = 0.75f`）与宽松单字符召回阈值（默认 `recThreshold = 0.2f`）的条件下，在 `MeikiOcrResultDecoder.Decode` 与 `MeikiRubyTextFilter.RemoveRubyAnnotations` 之间执行行级置信度与碎片门控（`MeikiLineConfidenceGate`），并将未缩放字符置信度透传至 Core 层：
- **行级置信度准入**：对每行基于未缩放原始置信度（优先使用非标点字符；纯标点行回退至全部字符）计算均值与最大值；若 `meanConf < 0.55f` 或 `maxConf < 0.68f`，系统 SHALL 将该行判定为幽灵误检行并予以丢弃。
- **碎片与畸形框过滤**：若一行仅含 `1–2` 个字符且全部为标点/非日语符号或平均置信度 `< 0.75f` 的孤立低置信碎片，系统 SHALL 予以丢弃（高置信短日语文本如 `金額`、`はい`、`あ！` MUST 保留）；若字符框呈现严重畸形长宽比（`w/h > 4.5f` 或 `h/w > 6.0f`）且原始置信度 `< 0.70f`，系统 SHALL 剔除，同时显式豁免天然扁宽或细长字符（`一`、`ー`、`―`、`－`、`…`、`‥`、`|`、`｜`、`「`、`」`、`『`、`』`、`(`、`)`、`（`、`）`）。
- **Core 层透传与向后兼容**：`OcrWord` SHALL 暴露 `[0, 1]` 范围的 `Confidence` 属性（构造参数 `float confidence = 1.0f`，对 `NaN` 或越界值抛出 `ArgumentOutOfRangeException`）；`OcrLine` SHALL 暴露计算属性 `MeanConfidence`、`MinConfidence` 与 `MaxConfidence`（空行返回 `0f`）；`MeikiOcrWordRecognizer` SHALL 将 `charBox.Conf` 透传至 `OcrWord.Confidence`，并在诊断文件 `ocr-{runId}.txt` 中记录每行的平均与最低置信度。

#### Scenario: Raised detection threshold with permissive character threshold
- **WHEN** 调用 `MeikiOcrEngine.RunOcr` 未显式覆盖阈值参数
- **THEN** 系统默认使用 `detThreshold = 0.75f` 与 `recThreshold = 0.2f` 执行检测和单字符解码

#### Scenario: Ghost line with low mean or max character confidence is rejected before ruby filtering
- **WHEN** 某候选行解码后全部字符均为有效非空文本，但其非标点字符原始平均置信度 `< 0.55f` 或最高置信度 `< 0.68f`
- **THEN** `MeikiLineConfidenceGate` 在 `MeikiRubyTextFilter` 运行前丢弃该行，使其既不进入结果也不影响后续行的假名标注过滤

#### Scenario: Low-confidence 1-2 character fragments and malformed aspect-ratio boxes are rejected while valid glyphs survive
- **WHEN** 一行仅包含低置信度的 `1–2` 个标点/孤立碎片字符，或包含长宽比严重畸形且低置信度的字符框
- **THEN** 门控丢弃该误检行或畸形字符；同时高置信度短词（如 `金額`、`はい`）以及豁免清单内的细长/扁宽合法字符（如 `一`、`ー`、`…`、`「`、`」`）MUST 被保留

#### Scenario: Character confidence is propagated to Core OcrWord and OcrLine with backward-compatible defaults
- **WHEN** `MeikiOcrWordRecognizer` 将 `MeikiLine` 映射为 `OcrLine` 与 `OcrWord`
- **THEN** 每个 `OcrWord.Confidence` 保存对应的 `[0, 1]` 原始置信度，`OcrLine.MeanConfidence`、`MinConfidence`、`MaxConfidence` 正确汇总，且不传入 `confidence` 参数构造 `OcrWord` 时默认值为 `1.0f`

