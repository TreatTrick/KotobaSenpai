# ocr-authenticity-filtering Specification

## Purpose
Define local linguistic (UniDic OOV + JMdict batch lexical coverage + Japanese script distribution) and spatial authenticity filtering of medium/low-confidence OCR lines before frame deduplication, word grouping, and LLM analysis.

## Requirements

### Requirement: Local linguistic and spatial authenticity scoring for OCR lines
在局部 OCR 确认结果进入帧去重、本地分词编组（`WordGroupingService`）和云端短语分析（`PhraseAnalysisOrchestrator`）之前，系统 SHALL 在 `KotobaSenpai.Core.Workflow` 中提供可注入的本地语言学与空间真伪过滤端口（`IOcrLineAuthenticityFilter` / `OcrLineAuthenticityFilter`），复用已有的 `ITokenizer`（UniDic）和 `IBatchDictionaryLookup`（JMdict）剔除残余背景幻觉行：
- **高置信度直接放行与空间锚点建立**：所有 `MeanConfidence >= 0.78f` 的 `OcrLine` MUST 直接放行（不因专有名词、外来语或生僻词被误杀），并共同构成当前帧的**空间锚点集合**（用于计算主文本区中位字高与垂直分布带）。
- **中低置信度行（`MeanConfidence < 0.78f`）综合评分**：仅对未达高置信阈值的候选行计算确定性真伪得分，综合以下三类纯本地零网络信号：
  1. **UniDic OOV 率与 JMdict 批量词典覆盖度**：通过 `ITokenizer` 分词统计未知词比例（`Token.IsUnknown`）与已知语法词性覆盖度，并通过单次帧级 `IBatchDictionaryLookup.LookupForms` 查询实词 `Lemma`/`OrthBase`/`Surface` 的 JMdict 命中覆盖率。
  2. **字符集分布合理性**：对包含平假名或常见日语助词/语法成分的文本给予正向加分；对纯符号杂糅、孤立无词典支持的片假名碎片或无假名伴随的孤立生僻/扩展区汉字串施加惩罚。
  3. **空间几何孤立度**：将候选行的字符中位高度及垂直中心与空间锚点集合比对，对字高严重偏离（`< 0.45x` 或 `> 2.2x` 锚点中位字高）或垂直位置严重孤立（距最近锚点超过 `3.0x` 锚点中位字高且邻域无同行文本）的行施加惩罚。当帧内不存在任何高置信锚点行时，空间几何孤立惩罚 MUST 为 `0`，不得误杀孤立出现的中低置信度单行台词。
- **准入阈值与工作流接线**：综合得分低于准入阈值（默认 `0.45f`）的行 SHALL 被剔除并记录诊断日志；`WordOverlayApplicationService` SHALL 通过可选 `WordOverlayWorkflowOptions.LineAuthenticityFilter` 在 `RecognizeCoreAsync` 返回后、去重与分词编组前应用过滤，保持未注入该选项的既有调用方与 Core 切片层序约束完全兼容。

#### Scenario: High-confidence line bypasses linguistic rejection even with unknown proper nouns
- **WHEN** 某 `OcrLine` 的 `MeanConfidence >= 0.78f`，即便其内容包含 UniDic 未知人名或 JMdict 未收录的自造词
- **THEN** 过滤器直接保留该行，并将其纳入当前帧的空间锚点集合

#### Scenario: Medium/low-confidence background hallucination line is rejected before grouping and LLM analysis
- **WHEN** 帧内同时存在高置信度主台词行以及一条 `MeanConfidence < 0.78f` 的背景误检行（高 `Token.IsUnknown` 比例、零 JMdict 命中、无正常日语假名语法结构，且字高或垂直位置显著孤立于主文本区）
- **THEN** `OcrLineAuthenticityFilter` 判其综合真伪得分低于 `0.45f` 并予以剔除，且该假行不进入 `WordGroupingService`、帧去重键或 `PhraseAnalysisOrchestrator` 的 LLM 请求

#### Scenario: Medium/low-confidence authentic Japanese line is retained
- **WHEN** 一条 `MeanConfidence` 位于 `[0.55f, 0.78f)` 的合法日语台词具备较低未知词率、JMdict 词典命中与平假名助词结构，且与主文本区字高/位置一致
- **THEN** 过滤器计算其综合得分达到准入阈值并予以保留

#### Scenario: Standalone medium-confidence line with no anchors receives zero spatial penalty
- **WHEN** 当前帧仅识别出一条 `MeanConfidence < 0.78f` 的合法日语台词，不存在任何 `MeanConfidence >= 0.78f` 的锚点行
- **THEN** 空间孤立惩罚为 `0`，该行仅依据自信度、UniDic/JMdict 语言学与字符集特征评分并被保留，不因缺乏锚点而被误杀

#### Scenario: Architecture boundaries and backward compatibility without injected filter
- **WHEN** `WordOverlayWorkflowOptions.LineAuthenticityFilter` 为 `null`（例如仅测试既有行为的单元测试），或 `CoreSliceArchitectureTests` 检查 `KotobaSenpai.Core` 切片依赖方向
- **THEN** `WordOverlayApplicationService` 跳过过滤并原样透传全部 `OcrLine`，且位于第 7 层 `KotobaSenpai.Core.Workflow` 的 `IOcrLineAuthenticityFilter` / `OcrLineAuthenticityFilter` 仅向下依赖第 0–4 层能力，所有架构测试保持通过
