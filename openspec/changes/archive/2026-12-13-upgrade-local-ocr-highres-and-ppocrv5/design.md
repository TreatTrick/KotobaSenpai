## Context

当前 `KotobaSenpai` 的本地 OCR 引擎封装于 `KotobaSenpai.Platform.Windows.Ocr.MeikiOcr`，负责对 `CapturedFrame`（`Bgra32`）运行 `meiki.text.detect.v0.1.960x544.onnx` 与 `meiki.text.rec.v0.960x32.onnx`，向 `KotobaSenpai.Core` 输出字符级坐标与文本（`OcrWord` / `OcrLine`），再供分词、振假名上色及下划线覆盖层使用。

在不引入云端视觉调用的前提下，纯离线和首屏即时预览准确率主要受制于两处本地架构瓶颈：
1. **整帧检测下采样失真**：当用户捕获 `1080p`、`1440p` 或 `4K` 窗口且未手工框选识别区域时，`MeikiOcrPreprocessor.CreateDetectionInput` 会将全窗口压缩到 `960×544` 以内，导致小字号游戏对话框和紧邻标点丢失细节。
2. **`32px` 单字符检测天花板**：`meiki.text.rec` 本质上是对固定 `32px` 高度条带做无上下文单字符检测，面对复杂形近汉字（`待/持/特`、`日/目/白`）、假名（`ソ/ン`、`シ/ツ`）、半透明底纹或发光描边艺术字时容易产生单字误认。

同时，我们明确排除以下两类本地替代路线：
- **Windows 11 `OneOCR`**：模型文件位于受 `TrustedInstaller` 保护的 `WindowsApps`，且自带私有 `onnxruntime.dll` 易与同进程 NuGet `Microsoft.ML.OnnxRuntime` 冲突，接口未公开且存在再分发合规风险。
- **`MangaOCR` ONNX**：即便是量化模型仍约 `120–444 MB` 且需自回归解码，对常规横排视觉小说而言包体和 CPU 延迟代价过高。

因此，本设计选择将 **两阶段高分聚簇精检 + 可疑行像素增强重试 + 可选轻量 `PP-OCRv5-rec` ONNX 序列兜底与 DP 字符框回贴** 全部封装在 `KotobaSenpai.Platform.Windows.Ocr.MeikiOcr` 内部，确保 `Core` 切片契约与 WPF 叠加层零改动。

## Goals / Non-Goals

**Goals:**
- 通过两阶段局部聚簇裁剪重检，显著提升 `> 720p`（`1080p` / `2K` / `4K`）全窗口识别场景的检测与裁剪清晰度，且不增加任何新模型文件。
- 通过纯托管像素增强变体对低置信度行做单批次重认，改善半透明对话框、低对比度或发光描边文字的首遍识别。
- 通过可选的轻量 `PP-OCRv5` 日语/多语移动识别 ONNX 模型（`48px` 输入高度 + 整行 CTC 序列建模）弥补 `meiki.text.rec` 在形近字上的不足，并以动态规划编辑距离精准回贴回 Meiki 单字像素框。
- 当可选 `PP-OCRv5` 资产不存在时保持 100% 优雅降级，不破坏已有环境或无模型 CI。

**Non-Goals:**
- 不引入 `OneOCR` 或 `MangaOCR`。
- 不涉及云端多模态 VLM 精校（将作为独立变更处理）。
- 不修改 `Core` 层 `OcrWord` / `OcrLine` 公共契约、`WordGroupingService` 或 WPF 渲染逻辑。
- 不在本变更中实现竖排识别（仍属 `meikiocr-ocr` 既定第二阶段）。

## Decisions

### D1. `MeikiClusterRefiner`：大窗口两阶段聚簇裁剪精检（零新增模型）
- **触发阈值**：仅当 `fullScale = MathF.Min(960f / width, 544f / height) < 0.75f`（等价于宽高超过 `1280×720`）且首遍检测返回 `>= 1` 个有效横排框时执行。
- **聚簇合并与裁剪保护**：
  - 计算首遍横排框中位高度 `medianHeight`。将垂直中心/边界间距 `<= 2.5f * medianHeight` 且水平间距 `<= 4.0f * medianHeight` 的邻近框归入同一聚簇，四周外扩 `Math.Max(24, (int)Math.Ceiling(1.5f * medianHeight))` 像素并裁剪到帧边界。
  - **收益与延迟守卫**：按包含框数降序最多取前 `MaxRefinedClusters = 3` 个聚簇，且仅当 `clusterArea < 0.50f * frameArea` 并能带来明显放大收益（`clusterScale >= fullScale * 1.25f`）时才重跑 `Detect`。如果文字铺满全屏（例如大型菜单界面），二次检测几乎无法提升分辨率，直接跳过。
- **合并策略**：将聚簇局部检测结果偏移 `(+cluster.X, +cluster.Y)` 回到整帧坐标，替换原本落入该聚簇区域内的粗糙框，保留聚簇外的框，跨聚簇重复框按 `IoU > 0.5f` 去重并按 `Y1` 重排。
- **备选**：对整帧切 2×2 固定网格切片重检 → 拒绝。固定切片容易把一整行长台词从中间拦腰切断，增加边界合并误差且固定 4 倍检测耗时。

### D2. `MeikiLineEnhancementRetry`：可疑行纯托管像素增强二遍重认
- **位置与触发**：在 `MeikiOcrEngine.RunOcr` 完成首遍 `Decode` 与行置信度/Ruby 过滤策略协调后（针对首遍通过基础合法性过滤但 `meanConf < 0.80f || minConf < 0.65f` 的行），最多选取置信度最低的 `MaxEnhancedLinesPerFrame = 6` 行执行重试。
- **两个互补变体**（纯 `byte[]` / `Bitmap` 托管操作，不引入 OpenCV 或 ImageSharp）：
  1. **对比度拉伸 + 轻度锐化**：统计裁剪块亮度 `P2` 与 `P98` 做线性拉伸至 `[0, 255]`，随后施加 `amount = 0.6f` 的 `3×3` 反锐化掩模，拉高半透明底浅色字边缘。
  2. **对比度拉伸 + 亮度反色**：对拉伸后图像执行 `255 - c`，缓解部分亮色发光字/阴刻描边字体在训练分布上的偏差。
- **单批推理与保守切换**：把所有待检行的增强张量拼进同一次 `_session.Recognize(...)` 批调用；仅当候选变体产出非空字符、字符保留率 `>= 0.60f`、且满足 `enhancedMeanConf >= originalMeanConf + 0.05f` 与 `enhancedMinConf >= originalMinConf` 时替换原行，否则丢弃变体。

### D3. `PpOcrV5LineRecognizer`：可选 `PP-OCRv5-rec` ONNX 契约与优雅降级
- **模型选择与资产解析**：选用开源 Apache-2.0 的 `ppocrv5_mobile_rec.onnx`（约 16 MB）搭配 UTF-8 逐行字符表 `ppocrv5_dict.txt`，放置在与 Meiki 模型同一目录（优先 `KOTOBA_MEIKIOCR_MODEL_DIR`，其次 `AppContext.BaseDirectory/Models/`）。
  - 若 `ppocrv5_mobile_rec.onnx` 或 `ppocrv5_dict.txt` 缺失：在引擎初始化时记录一条 `Information` 日志并把 `_ppRecognizer` 设为 `null`，严禁抛 `OcrModelMissing`。`Build-Installer.ps1` 将其作为可选/随同打包资产说明并更新 `Models/README.md` 与 `THIRD-PARTY-NOTICES`。
- **预处理与推理**：
  - 从原始高分辨率帧按行框裁剪（沿用既有左上下文保护边界或解码行框范围），缩放到固定高度 `48px`，等比宽度限制在 `[48, 1920]` 并对齐到常见步长倍数（右侧零填充）。
  - **BGR + `[-1, 1]` 归一化**：`tensor[0, c, y, x] = (pixel[c] / 255.0f - 0.5f) / 0.5f`，布局 `[1, 3, 48, W]`，通道顺序 B/G/R。
  - 复用 `GraphOptimizationLevel.ORT_ENABLE_ALL`（CPU）与 `OnnxRunCancellation`；支持动态输入名称读取。
- **CTC 贪心解码**：
  - 针对输出 `[1, T, V]`，先抽样检查首帧是否非负且和近似 `1.0f`（已归一化概率），否则逐帧应用稳定 `softmax`。
  - 贪心取每步 `argmax` 索引 `idx` 与对应概率 `p`：跳过连续重复 `idx`（CTC 合并）并跳过 `idx == 0`（CTC blank）；对 `idx >= 1` 映射 `dict[idx - 1]`（当模型词表末尾含额外空格类即 `V == dict.Length + 2` 且 `idx == dict.Length + 1` 时映射为空格 `' '`；越界则安全跳过）。
  - 返回 `PpOcrV5LineResult(string Text, IReadOnlyList<(char Char, float Conf)> Chars, float MeanConfidence)`。

### D4. 兜底触发条件与 `OcrCharacterBoxAligner` 动态规划回贴
- **兜底准入**：仅当 `_ppRecognizer is not null` 且经 D2 增强重试后行仍处于低置信区间（`minConf < 0.72f || meanConf < 0.85f`），每帧最多对 `MaxFallbackLinesPerFrame = 6` 行运行 `PP-OCRv5`。
- **采纳条件**（防止序列模型抽风反而改坏）：
  1. `PP-OCRv5` 输出非空文本且 `ppMeanConf >= 0.75f`；
  2. 存在明确置信优势：`ppMeanConf > meikiMeanConf + 0.03f` 或 `meikiMinConf < 0.65f`；
  3. 长度防漂移：当 `meikiChars.Count >= 3` 时，要求 `ppChars.Count` 处于 `[0.5x, 1.8x]` 区间内。
- **字符框对齐 (`OcrCharacterBoxAligner`)**：
  - 使用 Levenshtein / Needleman-Wunsch 动态规划对 `ppChars` 与 `meikiChars` 求最小编辑代价对齐（相等代价 0、替换代价 1、插入/删除代价 1；若相邻字符在常见日文形近或片平假名集合中可额外微调但不改变拓扑单调性）：
    - **Match / Substitute**：取 `ppChar.Char` 与 `ppChar.Conf`，直接复用对应 `meikiChar` 的 `(X1, Y1, X2, Y2)` 像素框（零偏移误差）。
    - **Delete**：丢弃未被匹配的多余 Meiki 噪点字框。
    - **Insert**：利用左右最近已对齐邻居框线性插值生成新框；若位于行首或行尾，则依据行内中位字符宽度向左或向右外推，并将坐标严格钳位至该行整体框范围且确保 `X2 > X1`、`Y2 > Y1` 与从左到右单调顺序。

### D5. 在 `MeikiOcrEngine.RunOcr` 中的流水线编排顺序
1. Pass-1 `Detect` → 若满足 `fullScale < 0.75f`，由 `MeikiClusterRefiner` 在原图聚簇裁剪重跑 Pass-2 `Detect` 并合并。
2. `SelectHorizontalBoxes` → `MeikiTextPresenceGate.FilterBoxes`（现有像素级空白门控）。
3. `MeikiOcrPreprocessor.CreateRecognitionBatch` → `meiki.text.rec` 推理 → `MeikiOcrResultDecoder.Decode`。
4. `MeikiLineConfidenceGate.Filter`（过滤明显幽灵行）→ `MeikiLineEnhancementRetry`（可疑行像素增强二遍重认）→ （可选）`PpOcrV5LineRecognizer` + `OcrCharacterBoxAligner`（仍不确定行兜底对齐）。
5. `MeikiRubyTextFilter.RemoveRubyAnnotations` → 返回 `IReadOnlyList<MeikiLine>`。
- **说明**：把 `MeikiLineConfidenceGate` 放在增强/兜底前会提前拦掉确定性极低的背景纯噪点行（避免给纯噪点行浪费增强与 PP-OCRv5 推理）；而对于通过基础门控但部分汉字拿不准的真实台词行（`meanConf` 在 `[0.55f, 0.85f)` 或含单字 `< 0.72f`），则依次获得“像素增强 → PP-OCRv5 兜底”两级救回机会。

## Risks / Trade-offs

- **[Risk] 两阶段检测或可疑行增强/兜底在极端多行杂乱画面上拉高 CPU 延迟** → **Mitigation**: 严格限定数量上限（`MaxRefinedClusters = 3`、`MaxEnhancedLinesPerFrame = 6`、`MaxFallbackLinesPerFrame = 6`），并且对清晰高分文本（`meanConf >= 0.85f && minConf >= 0.72f`）零额外推理开销。
- **[Risk] `PP-OCRv5` 词表索引偏移或模型输出的概率/logits 形式在不同转换版本间存在差异** → **Mitigation**: `PpOcrV5LineRecognizer` 自动探测是否已概率归一化再决定是否 softmax，兼容 `V == dict.Length + 1` 与 `dict.Length + 2` 两种 CTC 词表布局，并通过合成/真实模型单元测试验证。
- **[Risk] `PP-OCRv5` 对含插值的插入字符框坐标仅是线性估算，极端等宽破折号或窄假名旁可能略偏 1–2px** → **Mitigation**: 仅在真实漏字场景才触发插入插值，且在替换（`待→持`）等最常见形近错字场景下 100% 沿用 Meiki 原字框；下游 `WordGroupingService` 按词联合包围盒计算渲染区域，对 ±2px 框微调高度鲁棒。
- **[Risk] 发布包增加 ~16 MB `PP-OCRv5` 模型及 Apache-2.0 声明维护** → **Mitigation**: 模型在运行时为可选加载（不强制阻塞开发/CI），在 `THIRD-PARTY-NOTICES`、`Models/README.md` 与 `Build-Installer.ps1` 中明确记录 Apache-2.0 来源与校验清单。

## Migration Plan

1. 先落地不依赖新模型的 Part A（`MeikiClusterRefiner`）和 Part B（`MeikiLineEnhancementRetry`）及其单元测试，验证现有黄金样例与高分辨率截图回归稳定。
2. 落地 Part C（`PpOcrV5LineRecognizer` + `OcrCharacterBoxAligner`）及完备的合成张量/DP 对齐单测，在 `MeikiOcrEngine` 接通可选兜底；缺少 `ppocrv5_mobile_rec.onnx` 时自动跳过相关模型集成测试。
3. 补齐 `THIRD-PARTY-NOTICES`、`Models/README.md` 与 `scripts/Build-Installer.ps1` 的可选资产说明与校验，最后运行全套 `dotnet test` 确认零回归。

## Review Hardening

实现完成后的代码评审发现并修正了以下边界问题，均不改变既有契约与门槛数值：

- **D1 合并改为并集覆盖率判定**：首遍粗框仅当该聚簇所有二次检测框的**并集**覆盖其面积 `> 50%` 时才被替换（而非单个框覆盖即替换）。这样「1 个粘连大框被拆成 2 行」能被正确替换，而「二次检测漏掉某行」仍保留首遍框，不会丢字；二次检测的竖排框在合并前即被过滤，不参与替换。
- **D2 增强先在高分辨率裁剪上做**：对比度拉伸/反色/锐化作用于原始高分裁剪，再做 `32px` 缩放，避免在已缩小的 `1–2px` 笔画上锐化产生振铃。
- **D3/D4 行裁剪上下文收紧**：二次识别裁剪改为「字符并集 + `4px`（且不超过行高 1/4）左侧上下文」，并用同帧其他行的字符并集做左侧防撞，避免把左邻文本框或对话框边框喂入识别；不再无条件左扩 `1 × 行高`。
- **D3 窄行不拉伸**：等比缩放后宽度不足时右侧中性补齐，而不是把窄单字横向拉伸到 `48px` 最小宽度。
- **D3/D4 空白字符过滤**：采纳 `PP-OCRv5` 结果前丢弃空白字符，避免虚增长度校验比例与多余插入槽位。
- **D4 取消语义**：被 `RunOptions.Terminate` 中断的兜底推理按取消重新抛出，不会因为一次中途取消而永久禁用可选兜底。
- **D4 插入框几何**：插入字框按可用缝隙等分，宽度取槽宽且不超过行内中位字宽（两侧都有锚点且缝隙不足 1px/字时退化为 1px，避免撑爆邻居）；`X1` 钳制下界取 `max(行框左边界, 前一锚点 X1)`、上界取 `下一锚点 X1 - 1`，因此即使行框带左扩上下文（`PP-OCRv5` 路径）也能在数学上保证 `X1` 单调不减且不越过下一锚点。
- **D3 资产固定与配套校验**：`scripts/Prepare-PpOcrV5.ps1` 以不可变 revision + SHA-256 下载 `PaddlePaddle/PP-OCRv5_mobile_rec_onnx` 的 `inference.onnx`（16.5MB）与 PaddleOCR 固定 commit 的 `ppocrv5_dict.txt`，并下载模型自带 `inference.yml` 把其中 `character_dict`（含 YAML 引用解转义）与字符表逐项比对，配套不一致直接失败；`Build-Installer.ps1` 打包前调用该脚本，因此安装包自动包含校验过的资产，而 git 中不出现 16.5MB 二进制。
- **D3 非 BMP 词表条目**：`PP-OCRv5` 字符表含 912 条扩展 B 区汉字（UTF-16 代理对）。`MeikiChar` 以 `char` 为坐标载体，无法容纳非 BMP 码位，因此这类词表条目在 CTC 解码时丢弃，而不是输出两个孤立代理项污染下游分词。
