## ADDED Requirements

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
