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

### Requirement: Two-stage high-resolution cluster re-detection for large frames
当全帧文本检测缩放比例 `fullScale = min(960f / frameWidth, 544f / frameHeight) < 0.75f`（即捕获窗口大于 `1280×720`，如 `1080p`/`1440p`/`4K`）且首遍粗检测定位到至少一个横排文本框时，系统 SHALL 在 `MeikiClusterRefiner` 中执行二阶段高分辨率局部聚簇精检：
- **空间聚簇与边距扩展**：将垂直间距 `<= 2.5 * medianHeight` 且水平间距 `<= 4.0 * medianHeight` 的邻近横排框合并为文本聚簇区，四周各外扩 `max(24px, 1.5 * medianHeight)` 并裁剪至原始帧边界。
- **准入资格与延迟上限**：按框数量降序筛选最多 `MaxRefinedClusters = 3` 个满足 `clusterArea < 0.50f * frameArea` 且 `clusterScale >= fullScale * 1.25f` 的聚簇区；不满足条件的聚簇区直接保留首遍检测框，避免全屏大面积文字触发无收益二次检测。
- **高分辨率重检与坐标合并**：从原始高分辨率帧裁剪各合格聚簇区后执行二次 `Detect`，将输出框偏移 `(+cluster.X, +cluster.Y)` 还原为整帧坐标，替换首遍落入该聚簇区的粗糙框；跨聚簇重叠框按 `IoU > 0.5f` 去重后按纵坐标自上而下重新排序。

#### Scenario: Large window triggers cluster refinement on localized dialogue region
- **WHEN** 捕获帧尺寸为 `1920×1080`（`fullScale = 0.5f < 0.75f`）且首遍检测在底部对话框区域发现聚簇文本框（面积 `< 50%` 整帧面积且放大倍率 `>= 1.25x`）
- **THEN** 系统从 `1920×1080` 原图裁剪该聚簇区重跑 `Detect`，将二次检测框偏移回整帧坐标替换原粗糙框，并按顶部坐标升序返回合并结果

#### Scenario: Small window or full-screen dense text skips cluster refinement
- **WHEN** 捕获帧分辨率不超过 `1280×720`（`fullScale >= 0.75f`），或聚簇区面积达到整帧面积 `>= 50%`（或放大倍率 `< 1.25x`）
- **THEN** 系统直接沿用首遍检测结果，不触发二次裁剪检测

#### Scenario: Multiple clusters cap at three and deduplicate overlapping boxes
- **WHEN** 高分辨率帧包含超过 3 个独立聚簇区或相邻聚簇边缘产生 `IoU > 0.5f` 的重叠框
- **THEN** 系统仅精检框数最多的前 3 个合格聚簇区，并按 `IoU > 0.5f` 去重保留单一框

### Requirement: Adaptive image enhancement retry for low-confidence lines
当横排文本行经过 `meiki.text.rec` 首遍解码后仍出现低置信信号（`meanConf < 0.80f || minConf < 0.65f`）时，系统 SHALL 在 `MeikiLineEnhancementRetry` 中对可疑行触发轻量化图像增强二遍重认（单帧最多处理 `MaxEnhancedLinesPerFrame = 6` 行）：
- **纯托管像素增强变体**：基于高分辨率原图裁剪生成两个无额外第三方依赖的增强变体：(1) `P2..P98` 百分位对比度拉伸叠加轻度 `3×3` 反锐化掩模（`amount = 0.6f`），提升半透明底与低对比文字清晰度；(2) 对比度拉伸后做亮度反色（`255 - c`），改善暗底发光或艺术描边字体识别。
- **单批推理与保守替换准则**：将所有待重试变体张量合并为一次 `meiki.text.rec` 批量推理；仅当某一变体产生非空文本、字符数不低于原始字符数的 `60%`、且置信度满足 `enhancedMeanConf >= originalMeanConf + 0.05f` 及 `enhancedMinConf >= originalMinConf` 时，系统才用增强结果替换原行。
- **零额外开销保护**：`meanConf >= 0.80f` 且 `minConf >= 0.65f` 的高置信行 SHALL NOT 触发任何增强或重认推理。

#### Scenario: Faint or glowing low-confidence line improves via enhancement retry
- **WHEN** 某横排文本行首遍识别的 `meanConf < 0.80f` 或 `minConf < 0.65f`，且增强变体（对比度锐化或反色）产出置信度提升 `>= 0.05f`、`minConf` 不降且字数保留 `>= 60%` 的非空文本
- **THEN** 系统在单次批量重认后用更优变体的识别行替换原始低置信行

#### Scenario: Enhancement variant with worse confidence or truncated text is rejected
- **WHEN** 增强变体未能使 `meanConf` 提高至少 `0.05f`、导致 `minConf` 下降或字符数丢失超过 `40%`
- **THEN** 系统保留首遍原始识别结果，不采用退化变体

#### Scenario: High-confidence lines incur zero enhancement overhead
- **WHEN** 帧内全部识别行均满足 `meanConf >= 0.80f` 且 `minConf >= 0.65f`
- **THEN** `MeikiLineEnhancementRetry` 不生成增强裁剪，也不执行额外的 `meiki.text.rec` 推理

### Requirement: Optional PP-OCRv5-rec ONNX fallback and DP character-box alignment
系统 SHALL 支持可选的本地 `PP-OCRv5-rec` ONNX 整行序列识别模型（`ppocrv5_mobile_rec.onnx`）与对应字符表（`ppocrv5_dict.txt`）作为低置信度横排行的兜底纠正引擎，并通过动态规划将序列文本对齐回 Meiki 单字像素框：
- **可选资产与优雅降级**：从既有模型目录（`KOTOBA_MEIKIOCR_MODEL_DIR` 或程序目录下 `Models/`）解析 `ppocrv5_mobile_rec.onnx` 与 `ppocrv5_dict.txt`；若任一文件缺失，系统 MUST 在初始化时仅记录一条信息日志并优雅禁用兜底路径，绝不抛出 `OcrModelMissing` 错误或影响 Meiki 主管线与无模型 CI。
- **推理契约与 CTC 解码**：在 `PpOcrV5LineRecognizer` 中，将高分辨率原图行裁剪等比缩放到固定高度 `48px`（宽度限制在 `[48, 1920]` 并向右侧补齐）、采用 BGR 通道与 `(pixel / 255.0f - 0.5f) / 0.5f` 归一化构造 `[1, 3, 48, W]` 张量；在 CPU `InferenceSession`（启用 `ORT_ENABLE_ALL` 与 `OnnxRunCancellation`）上执行推理后，自动判别输出 `[1, T, V]` 为概率分布或 logits（必要时执行 softmax），再通过贪心 CTC 解码折叠连续重复索引、丢弃索引 `0` 的空白符并依据 `ppocrv5_dict.txt`（兼容 `V == dict.Length + 2` 的末尾空格类）输出逐字符 `(Char, Conf)` 与行均分。
- **按需触发与稳健准入**：仅当 `PP-OCRv5` 可用且某行在增强重试后仍不满足高置信要求（`minConf < 0.72f || meanConf < 0.85f`，单帧最多 `MaxFallbackLinesPerFrame = 6` 行）时触发兜底；仅当产出非空文本、`ppMeanConf >= 0.75f`、满足 `ppMeanConf > meikiMeanConf + 0.03f || meikiMinConf < 0.65f`，且对长度 `>= 3` 的行满足 `0.5x <= ppLen / meikiLen <= 1.8x` 时采纳 `PP-OCRv5` 文本。
- **动态规划字符框回贴**：采纳 `PP-OCRv5` 文本后，系统 SHALL 通过 `OcrCharacterBoxAligner` 执行编辑距离动态规划对齐，匹配或替换字符沿用原 `MeikiChar` 像素框坐标，删除字符丢弃多余原框，插入字符按邻近已对齐字框（或行内中位字宽，裁剪至行框范围）线性插值生成保持 `X1` 单调递增的非空像素框，并最终输出标准 `MeikiLine` / `MeikiChar`。

#### Scenario: Missing optional PP-OCRv5 model degrades gracefully without error
- **WHEN** 模型目录仅包含必需的 Meiki 模型而缺少 `ppocrv5_mobile_rec.onnx` 或 `ppocrv5_dict.txt`
- **THEN** 引擎初始化成功且不抛出 `OcrModelMissing`，记录一条禁用兜底日志后正常完成 Meiki OCR 管线

#### Scenario: Uncertain line triggers PP-OCRv5 fallback and aligns corrected text onto Meiki character boxes
- **WHEN** `PP-OCRv5` 资产就绪，某行在增强重试后仍有 `minConf < 0.72f` 或 `meanConf < 0.85f`，且 `PP-OCRv5` 返回通过置信度（`>= 0.75f`）与长度比例校验的更优序列（含替换、少量插入或删除）
- **THEN** `OcrCharacterBoxAligner` 将 `PP-OCRv5` 字符对齐并回贴到 Meiki 原像素框（或插值生成的有效非零邻域框），保持 `X1` 单调递增并输出修正后的 `MeikiLine`

#### Scenario: Unconfident or disproportionate PP-OCRv5 result is discarded
- **WHEN** `PP-OCRv5` 产出空字符串、`ppMeanConf < 0.75f`，或对长度 `>= 3` 的行输出字符数超出 `[0.5x, 1.8x]` 范围
- **THEN** 系统放弃该兜底结果，保留 Meiki 识别文本与字符框

#### Scenario: High-confidence lines skip PP-OCRv5 fallback
- **WHEN** 某行在增强后已满足 `minConf >= 0.72f` 且 `meanConf >= 0.85f`
- **THEN** 系统不调用 `PpOcrV5LineRecognizer`

### Requirement: Deduplicate static and micro-jitter frames during recognition
`MeikiOcrWordRecognizer` SHALL retain a short-lived (2-second) cache of the latest captured frame (`Target.Handle`, resolved `CropRegion`, `Width`, `Height`, BGRA byte buffer, timestamp, and recognized `MeikiLine[]`). When a subsequent `RecognizeAsync` call within the cache window matches target handle, crop, and dimensions:
- If the BGRA pixels are bit-identical (`SequenceEqual`), the recognizer SHALL skip ONNX engine inference, clear any pending micro-change verification state, and reuse the cached lines immediately.
- If the pixel difference is strictly localized micro-jitter (changed BGR channels with `max(|ΔB|, |ΔG|, |ΔR|) > 8` affecting at most `0.2%` of total pixels within a bounding box at most `max(96, 6% of width)` × `max(96, 8% of height)` and covering at most `0.5%` of total frame area), the recognizer SHALL discriminate oscillating cursors/icons from newly settled single characters using only diff-box patch slices (`_pendingMicro` and optional `_alternatePhase`):
  - Oscillating in-place animations (either matching `_alternatePhase` across two-state ON/OFF toggles or changing pixels inside `_pendingMicro.DiffBox` while keeping the union box within micro-jitter bounds) SHALL continue reusing the cached lines without re-running ONNX OCR.
  - A static non-identical micro-change (pixels matching `_pendingMicro.PatchBgra32` on the subsequent poll, such as a newly settled single trailing character) or a micro-change whose union box grows beyond micro-jitter limits SHALL trigger a fresh ONNX OCR run, and `Remember` SHALL retain the prior entry's patch slice as `_alternatePhase` so subsequent cursor toggles hit cache.
- Any larger pixel change, target/crop/dimension mismatch, expired entry, or `Dispose()` SHALL drop cached buffers and execute full ONNX OCR as normal when recognizing a new frame.

#### Scenario: Static bit-identical frame skips redundant CPU ONNX runs
- **WHEN** `StableWindowWordRecognizer` polls an unchanged static window frame repeatedly inside the 2-second cache window
- **THEN** `MeikiOcrWordRecognizer` executes ONNX inference only on the first poll and reuses the bit-identical cached result via `SequenceEqual` on the remaining polls

#### Scenario: Continuous blinking cursor icon reuses cached OCR lines without re-running ONNX
- **WHEN** a consecutive frame differs only inside a localized blinking cursor region (`<= 0.2%` changed pixels within micro-box limits) and subsequent frames keep changing pixels in place inside that region
- **THEN** `OcrFrameCache` defers on `_pendingMicro`, confirms in-place oscillation on follow-up frames, and reuses the cached `MeikiLine[]` without invoking ONNX OCR

#### Scenario: Two-state on-off blinking cursor reuses cached OCR lines across toggles
- **WHEN** a blinking cursor toggles cleanly between two static visual states (`ON` and `OFF`) inside a localized micro-box
- **THEN** after recognizing at most both cursor phases once, `OcrFrameCache` stores the alternate phase patch in `_alternatePhase` and reuses cached `MeikiLine[]` on subsequent `ON ↔ OFF` toggles without running ONNX OCR

#### Scenario: Newly settled single trailing character triggers fresh ONNX OCR
- **WHEN** a single new character appears inside a localized micro-box (`<= 0.2%` pixels) and remains static on the following poll (`current` matches `_pendingMicro.PatchBgra32`)
- **THEN** `OcrFrameCache` detects a static non-oscillating change, returns a cache miss on the follow-up poll, and executes fresh ONNX OCR so the final character is never lost

#### Scenario: Multi-character typewriter or large frame change triggers fresh ONNX OCR immediately
- **WHEN** a frame changes more than `0.2%` of pixels or spans a bounding box exceeding micro-box limits (or the union with `_pendingMicro` exceeds micro-box limits)
- **THEN** `OcrFrameCache` exits early with a cache miss on that same poll, releases stale cached pixels, and executes full ONNX OCR

#### Scenario: Expired entry, mismatch, or disposal releases cached buffers
- **WHEN** the cached entry exceeds its 2-second lifetime, encounters a different handle, crop, or frame dimensions, or `MeikiOcrWordRecognizer.Dispose()` is called
- **THEN** `OcrFrameCache` clears `_entry`, `_pendingMicro`, and `_alternatePhase` immediately without retaining multi-megabyte frame buffers

