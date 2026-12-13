# KotobaSenpai 领域术语与架构映射指南

> 本文档整理自对 [README.zh-CN.md](../../README.zh-CN.md) 与核心源码的术语重构（`/reframe`），用于将项目的工程问题准确锚定到计算语言学、二语习得与系统工程的标准概念上，方便后续检索文献与向编码 Agent 下达精确指令。

## 问题定位辨析

“为日语视觉小说准备的 AI 阅读助手：振假名、音调、语境释义和整句翻译，直接出现在你正在读的台词旁”这一描述，可能对应三种不同的工程问题：

1. **视觉小说机翻与内存提取工具（VN Machine Translation / Text Hooking）**
   - **区分信号**：核心指标是零 OCR 误差的内存 Hook、离线/免费多引擎机翻、用独立译文窗替代原文；读音和音调只是附带功能（典型如 README 中对比的 LunaTranslator）。
2. **原位语境化二语阅读与韵律标注系统（In-situ CALL & Prosodic Reading Aid）**
   - **区分信号**：刻意不遮盖日文原文，把核心工程预算投在活用形变调规则（[MorphologicalPitchRules.cs](../../src/KotobaSenpai.Core/WordGrouping/MorphologicalPitchRules.cs)）、同形异音词遮蔽消歧（[PhrasePromptBuilder.cs](../../src/KotobaSenpai.Platform.Windows/Llm/PhrasePromptBuilder.cs#L76-L102)）、不连续语法结构 `A ... B` 和单条语境释义上。
3. **通用屏幕空间实时文本增强管线（Screen-Space Live Text Augmentation）**
   - **区分信号**：语言无关，核心难点完全集中在 WGC 帧差、打字机文本收敛、跨进程窗口 Z-order 遮挡剔除与透明叠层坐标映射。

下文围绕 **问题 2（原位语境化二语阅读与韵律标注系统，底层由实时屏幕增强管线和混合端云流式 NLP 支撑）** 展开——这是代码库在 `Core/WordGrouping`、`Core/PhraseAnalysis` 与 [README.zh-CN.md](../../README.zh-CN.md#L92-L110) 定位表中投入最深的领域内核，问题 3 则是实现该目标所必需的基础载体。

---

## 1. 最能改变后续架构与产品上限的 10 个专家术语

按对“接下来造什么”的撬动力从高到低排序：

### 1) Accent Sandhi & Accentual Phrase（音调连读变调 / 音调短语）
- **一句话意思**：孤立词条在词典里各有固定高低音核，但连成活用形、复合词或“实词+助词”的**音调短语（Accentual Phrase / アクセント句）**时，音核会按形态学与音系规则移动、合并或平板化。
- **对应代码与描述**：[MorphologicalPitchRules.cs](../../src/KotobaSenpai.Core/WordGrouping/MorphologicalPitchRules.cs#L7-L127) 解析 UniDic 的 `aType`/`aModType`（M1/M2/M4）/`aConType`（F1–F6、C1–C5、P1–P14），以及 [SpanPitchResolver.cs](../../src/KotobaSenpai.Core/WordGrouping/SpanPitchResolver.cs) 和 [README.zh-CN.md](../../README.zh-CN.md#L70-L72) 中的“形态学变调规则”。
- **真实论文 / 系统**：Minematsu 等（SSW 2007），[*CRF-based statistical learning of Japanese accent sandhi for developing Japanese text-to-speech synthesis systems*](https://www.isca-archive.org/ssw_2007/minematsu07_ssw.html)；以及开源多任务日语重音估计工具 [MARINE](https://github.com/6gsn/marine)（[Park et al., Interspeech 2022](https://www.isca-archive.org/interspeech_2022/park22b_interspeech.html)）。
- **可以直接向 Agent 提的需求**：“把当前单 span 内的 `MorphologicalPitchRules` 扩展到 **accentual phrase** 边界，按 **accent sandhi** 规则处理相邻助词/助动词的附着变调，并在置信度不足时保持 fail-closed。”

### 2) Polyphone / Homograph Disambiguation（多音词 / 同形异音词消歧，属 Contextual G2P）
- **一句话意思**：同一汉字写法在不同上下文对应不同读音（如 `人気` `にんき/ひとけ`、`生物` `せいぶつ/なまもの`），需要结合上下文语义决定字形到音素的映射（Grapheme-to-Phoneme，G2P）。
- **对应代码与描述**：[PhrasePromptBuilder.cs](../../src/KotobaSenpai.Platform.Windows/Llm/PhrasePromptBuilder.cs#L76-L102) 将候选读音 `>= 2` 的词块用 `?` 遮蔽本地读音并列出 `candidates:`，要求模型先判语义再选读音，随后由 [WordOverlayPublisher.cs](../../src/KotobaSenpai.Core/Workflow/WordOverlayPublisher.cs#L116-L147) 的 `ApplyReadingOverrides` 触发音调重查。
- **真实论文 / 系统**：Hida 等（2022），[*Polyphone disambiguation and accent prediction using pre-trained language models in Japanese TTS front-end*](https://arxiv.org/abs/2201.09427)；Yo Sato（LREC-COLING 2024），[*Disambiguating Homographs and Homophones Simultaneously: A Regrouping Method for Japanese*](https://aclanthology.org/2024.lrec-main.442/)。
- **可以直接向 Agent 提的需求**：“在 [llm-homograph-benchmark-2026-12-10.md](./llm-homograph-benchmark-2026-12-10.md) 基础上，引入本地轻量 **polyphone disambiguation** 预过滤（只在上下文高熵或候选集冲突时才放宽 LLM 覆写），并分别统计同形词召回率与误改率。”

### 3) Discontinuous Multiword Expression（不连续多词表达，Discontinuous MWE）
- **一句话意思**：语义上是一个整体、但表层被插入成分拆开的固定搭配或语法框（如 `A ... B` 呼应结构、`頭を...垂れる` 这类中间可插入修饰语的惯用语）。
- **对应代码与描述**：[README.zh-CN.md](../../README.zh-CN.md#L113) 提到的“中间被其他词隔开的 `A ... B` 形式”，以及 [PhrasePromptBuilder.cs](../../src/KotobaSenpai.Platform.Windows/Llm/PhrasePromptBuilder.cs#L26-L30) 中通过 `parts` 引用多段 `l<line>:t<token>` 的 `groups`。
- **真实论文 / 系统**：Rohanian 等（NAACL 2019），[*Bridging the Gap: Attending to Discontinuity in Identification of Multiword Expressions*](https://arxiv.org/abs/1902.10667)。
- **可以直接向 Agent 提的需求**：“给 [phrase-group-golden-set-2026-08-14.md](./phrase-group-golden-set-2026-08-14.md) 补齐 **discontinuous MWE** 的双口径评测：分别报告 exact MWE-based F1（整组完全匹配）和 token-based F1（部分片段命中），用来抓出像 `gemini-3.8-flash` 返回 0 个 `phraseGroups` 这类静默漏检。”

### 4) Stand-off Annotation & Fuzzy Anchoring（分离式标注与模糊锚定）
- **一句话意思**：不修改原始文本，而是用偏移量/token ID 将多层标注（词义、语法组、翻译）独立存放在外部（**stand-off annotation**）；当底层文本因编辑或 OCR 抖动产生微小变化时，通过上下文/编辑距离把旧标注重新挂回新文本（**fuzzy anchoring**）。
- **对应代码与描述**：[TokenRebinder.cs](../../src/KotobaSenpai.Core/PhraseAnalysis/TokenRebinder.cs) 与 [CharacterAlignment.cs](../../src/KotobaSenpai.Core/PhraseAnalysis/CharacterAlignment.cs#L84-L120)（前后向带状编辑距离，只保留所有最小编辑路径一致的无歧义字符映射），用来把缓存的 LLM 标注重投影到轻微抖动的 OCR 新帧，直接解决了 [incremental-dialogue-cache-diagnosis-2026-11-06.md](./incremental-dialogue-cache-diagnosis-2026-11-06.md) 里加一个逗号就丢标注的故障。
- **真实项目 / 标准**：[brat Standoff Format](https://brat.nlplab.org/standoff.html)；[Hypothesis — Fuzzy Anchoring](https://web.hypothes.is/blog/fuzzy-anchoring/)（基于 [W3C Web Annotation Data Model](https://www.w3.org/TR/annotation-model/) 的 `TextQuoteSelector` + `TextPositionSelector` 分层回退锚定）。
- **可以直接向 Agent 提的需求**：“审查 `TokenRebinder`，借鉴 Hypothesis 的多级 **fuzzy anchoring** 回退策略（精确位置 → 前后缀上下文锚定 → 受限编辑距离），并在锚定歧义时降级为局部失效而非整段清空。”

### 5) Split-Attention Effect & In-situ Contextual Glossing（注意力分散效应与原位语境释义）
- **一句话意思**：认知负荷理论指出，如果学习者必须在物理上分离的两个区域（游戏正文 vs. 外部词典/翻译窗）之间反复切换视线并靠工作记忆手动拼接信息，会产生额外认知负担（**split-attention effect**）；将贴合当前语境的单条释义紧贴原词呈现（**in-situ contextual glossing**）能直接消除这一损耗。
- **对应代码与描述**：[README.zh-CN.md](../../README.zh-CN.md#L64-L66)（“标注贴在视觉小说原文所在的位置，不必在游戏和词典窗口之间来回移开视线”）与 [README.zh-CN.md](../../README.zh-CN.md#L111-L113)（“只给出贴合当前剧情的一条语境释义，不拿一堆词义让你猜”），以及 [PhrasePopup.xaml.cs](../../src/KotobaSenpai.Presentation.Wpf/Overlay/PhrasePopup.xaml.cs) 的贴词悬停卡片。
- **真实理论 / 文献**：[Split attention effect（Cognitive Load Theory / Spatial Contiguity Principle）](https://en.wikipedia.org/wiki/Split_attention_effect)。
- **可以直接向 Agent 提的需求**：“按 **split-attention effect** 和空间邻近原则审查 `PhrasePopup` 的定位、字数上限与信息层级：确保悬停浮窗绝不遮挡当前词及其前后 2 个词的语境，并默认折叠次要词法字段。”

### 6) SUW-to-LUW Aggregation（短单位向长单位聚合）
- **一句话意思**：UniDic 按国立国语研究所规范输出最细粒度的**短单位（Short Unit Word, SUW）**，但查词典、标复合词音调和给学习者看词义需要更接近人类词感的**长单位（Long Unit Word, LUW）**，因此必须在 SUW 边界之上做二次聚合。
- **对应代码与描述**：[TokenBoundarySpanResolver.cs](../../src/KotobaSenpai.Core/Dictionary/TokenBoundarySpanResolver.cs#L8-L41) 在完整 UniDic token 边界上执行词典最长匹配与数字规范化，将碎片化的 SUW 拼成可查 JMdict/Kanjium 的词块 span。
- **真实项目**：[Sudachi（WorksApplications）](https://github.com/WorksApplications/Sudachi) 直接内置了对应 UniDic 短单位（A 模式）、中单位（B 模式）与长单位/专名（C 模式）的多粒度切分。
- **可以直接向 Agent 提的需求**：“对照 **SUW-to-LUW** 切分规则检查 `TokenBoundarySpanResolver` 的最长匹配逻辑，把未收入词典的专有名词/复合名词（如角色名、招式名）的聚合边界和 `MorphologicalPitchRules` 解耦。”

### 7) Fencing Token（单调栅栏令牌）
- **一句话意思**：给每次状态变更或异步出版分配一个严格单调递增的纪元号，所有延迟返回的后台任务在写入共享状态前必须校验自己的令牌是否仍为最新，防止慢响应覆盖新画面。
- **对应代码与描述**：[SessionEpoch.cs](../../src/KotobaSenpai.Core/Session/SessionEpoch.cs)、[WordOverlayApplicationService.cs](../../src/KotobaSenpai.Core/Workflow/WordOverlayApplicationService.cs#L167-L182) 的 `TryAdvancePublication`/`IsCurrent(epoch)`、[WordOverlayPublisher.cs](../../src/KotobaSenpai.Core/Workflow/WordOverlayPublisher.cs#L63-L108) 的 `CanRender()`，以及 [LatestPublicationQueue.cs](../../src/KotobaSenpai.Core/Workflow/LatestPublicationQueue.cs#L84) 的 `_resetGeneration`。
- **真实文章 / 系统**：Martin Kleppmann，[*How to do distributed locking*](https://martin.kleppmann.com/2016/02/08/how-to-do-distributed-locking.html)（系统性定义 **fencing token** 防止过期写入破坏状态）。
- **可以直接向 Agent 提的需求**：“审计所有异步管线出口（UI 渲染、缓存回写、`AutoRecognitionController` 定时回调），确保每条写入路径都在最终提交点校验统一的 **fencing token**，而不仅仅在任务启动时校验。”

### 8) Conflating Queue / Latest-Wins Backpressure（合并覆盖队列 / 最新值优先背压）
- **一句话意思**：当上游画面变化速度高于下游 LLM 消费速度时，不堆积也不阻塞生产者，而是把等待槽里未处理的旧帧直接折叠/丢弃，只保留最新一帧进入下一次执行。
- **对应代码与描述**：[LatestPublicationQueue.cs](../../src/KotobaSenpai.Core/Workflow/LatestPublicationQueue.cs#L3-L73)（单槽、最新覆盖、支持同时取消在途与等待项的异步发布队列）。
- **真实系统 / 标准库**：.NET [`BoundedChannelFullMode.DropOldest`](https://learn.microsoft.com/en-us/dotnet/api/system.threading.channels.boundedchannelfullmode) 与 Akka Streams [`conflate`](https://doc.akka.io/libraries/akka-core/current/stream/operators/Source-or-Flow/conflate.html)。
- **可以直接向 Agent 提的需求**：“为 `LatestPublicationQueue` 补一组高吞吐并发压力测试（快速翻页/Ctrl 快进场景），验证 **latest-wins conflation** 下不存在 dropped item 泄漏 `_inFlightFrame` 状态或饥饿问题。”

### 9) Singleflight / Request Coalescing（单飞去重 / 在途请求合并）
- **一句话意思**：多个并发调用同时请求同一个昂贵键值时，只向下游发一次真实请求，其余调用挂载等待同一份在途结果，且允许单个等待者独立取消而不连带杀掉主请求。
- **对应代码与描述**：[PhraseAnalysisCache.cs](../../src/KotobaSenpai.Core/PhraseAnalysis/PhraseAnalysisCache.cs#L45-L83) 的 `_inFlight` 共享 `PendingAnalysis` 与独立 `WaitAsync(cancellationToken)`。
- **真实系统 / 标准库**：Go 扩展标准库 [`golang.org/x/sync/singleflight`](https://pkg.go.dev/golang.org/x/sync/singleflight)（`Do` / `DoChan` 返回 `shared` 标志防止缓存击穿与重复请求）。
- **可以直接向 Agent 提的需求**：“检查 `PhraseAnalysisCache` 的 **singleflight** 生命周期：如果 owner 协程被取消但仍有其他 shared waiter 在等待同一句子，要不要把传输所有权转移（ref-counted cancellation）以免误杀可复用的 LLM 响应？”

### 10) Click-Through Layered Window & Occlusion Culling（穿透分层窗口与遮挡剔除）
- **一句话意思**：通过设置 `WS_EX_LAYERED | WS_EX_TRANSPARENT` 让透明叠层忽略鼠标命中测试、将点击透传给底层游戏窗口，并遍历原生 Z-order 链表计算上层实心窗口的交集覆盖率，在被遮挡时主动隐藏叠层以防“穿模悬空”。
- **对应代码与描述**：[OverlayWindowNativeHost.cs](../../src/KotobaSenpai.Platform.Windows/Overlay/OverlayWindowNativeHost.cs#L15-L41)（`WsExTransparent | WsExNoActivate | WsExToolWindow` + `PositionAboveTarget`）和 [WindowOcclusionEvaluator.cs](../../src/KotobaSenpai.Platform.Windows/Overlay/WindowOcclusionEvaluator.cs#L20-L81)（遍历 `GW_HWNDPREV` 并排除其他穿透分层辅助窗）。
- **真实文档**：Microsoft Learn Win32 [*Window Features — Layered Windows*](https://learn.microsoft.com/en-us/windows/win32/winmsg/window-features)（明确说明 `WS_EX_LAYERED` + `WS_EX_TRANSPARENT` 的 hit testing 透传语义）。
- **可以直接向 Agent 提的需求**：“改进 `WindowOcclusionEvaluator` 的 **occlusion culling**：除了整体遮挡比例阈值外，评估是否能对上层遮挡窗口矩形做局部区域裁剪（per-region clipping），避免一个小聊天窗盖住游戏一角就让整屏振假名消失。”

---

## 2. 三个解过同构问题的邻近领域

### 1) IDE 与 Language Server Protocol（LSP 增量语义高亮）
- **什么可以直接迁移**：这套“先秒出本地词法标注，再异步回填语境释义与多音词修正”的结构，本质上和现代 IDE 的**本地语法高亮（TextMate / Tree-sitter）+ 异步 [LSP Semantic Tokens](https://microsoft.github.io/language-server-protocol/specifications/lsp/3.17/specification/#textDocument_semanticTokens)** 完全同构。`SessionEpoch` 对应 LSP 的 `VersionedTextDocumentIdentifier`；`LatestPublicationQueue` 对应防抖 + `$/cancelRequest`；`TokenRebinder` 对应编辑器里的 **sticky range / marker tracking**（文字改动后尽量保持原有诊断高亮不掉）。
- **类比在哪里失效**：IDE 从编辑器内核拿到的是精确、确定性的增量编辑事件（行、列、插入/删除字符串），且自己掌控文本渲染画布；本项目只能通过像素 OCR 事后观测结果，被迫用 `CharacterAlignment` 逆推编辑，还得把叠层寄生在不配合的第三方游戏 HWND 上。
- **带回项目的术语**：`Syntactic-then-Semantic Two-Phase Highlighting`、`Versioned Document Fencing`、`Sticky Range Tracking`。

### 2) 流式语音识别与实时字幕（Streaming ASR & Live Captioning）
- **什么可以直接迁移**：视觉小说的打字机逐字吐字，和实时语音流的逐帧到达是同一类输入问题。[StableWindowWordRecognizer.cs](../../src/KotobaSenpai.Core/Ocr/StableWindowWordRecognizer.cs)（每 200ms 采样、稳定 600ms 才提交）对应的就是语音领域的 **Endpointing**（话语结束检测）；先出本地预览再由 LLM 纠偏对应 **First-Pass / Second-Pass Rescoring**（一阶段低延迟出词、二阶段大模型重打分消歧）；而 [Whisper-Streaming（Macháček et al., 2023）](https://arxiv.org/abs/2307.14743) 提出的 **Local Agreement** 策略和 [Arivazhagan et al.（2020）](https://arxiv.org/abs/1912.03393) 对重译字幕 **Stability / Flicker（闪烁度）** 的度量，直接提供了如何在“更快出现”和“别在用户眼前反复改字”之间做量化权衡的方法。
- **类比在哪里失效**：音频是一维不可逆的时间流，字幕只需要在固定区域向上滚动；视觉小说是二维画面布局，存在跨行折断、振假名与原字像素对齐、回看历史记录、以及整屏切换导致的瞬间全量失效。
- **带回项目的术语**：`Endpointing`、`First-Pass / Second-Pass Rescoring`、`Local Agreement`、`Flicker / Stability`。

### 3) 日语语音合成前端（Japanese TTS Linguistic Front-End）
- **什么可以直接迁移**：项目已经把一个标准日语 TTS 引擎的前半截（Text Normalization → UniDic 形态分析 → 多音词 G2P 消歧 → Accent Sandhi 音调推导）完整做出来了，只是最后一步没有喂给声学模型发声，而是画成了 WPF 叠层。TTS 社区（Open JTalk、MARINE、Hida 等的预训练语言模型前端）积累了大量专门针对数词、专名、复合词和助词变调的评测集与边界规则。
- **类比在哪里失效**：TTS 必须 **fail-open**——哪怕没把握也必须给出一个读音和整句 F0 停顿曲线，否则语音会哑掉；而语言学习工具在 [MorphologicalPitchRules.cs](../../src/KotobaSenpai.Core/WordGrouping/MorphologicalPitchRules.cs#L9) 里刻意选择了 **fail-closed**（元数据缺失或规则不支持就返回 `null`），宁可留白也不误导学习者。
- **带回项目的术语**：`G2P Front-End`、`Accent Sandhi`、`Accentual Phrase`、`Fail-Closed vs. Fail-Open Prosody`。

---

## 3. 未提及但代码暴露出的 4 个关键缺口

1. **跨回合对话语境与零代词消解（Cross-Turn Discourse Context & Zero-Anaphora）**
   [PhraseAnalysisOrchestrator.cs](../../src/KotobaSenpai.Core/PhraseAnalysis/PhraseAnalysisOrchestrator.cs#L10-L12) 目前是“每句独立发一次请求”。但日语视觉小说高频省略主语和宾语（zero-anaphora），且同一人物称谓、前后句呼应常决定同形词读音与译文人称。给请求附带一个短的、只读的前 $N$ 句 **sliding discourse context**（同时不把它直接粗暴拼进精确缓存键，避免缓存失效爆炸），是单句质量的天花板突破口。
2. **屏幕视觉闪烁度（Annotation Flicker / Revision Rate）的量化护栏**
   项目已有扎实的同形词准确率与延迟基准（[llm-homograph-benchmark-2026-12-10.md](./llm-homograph-benchmark-2026-12-10.md)），但还没有量化“预览态 → 终态”切换时，已经展示给用户的振假名、音调和下划线发生**回撤/跳变（flicker / erasure）**的频率——例如 [incremental-dialogue-cache-diagnosis-2026-11-06.md](./incremental-dialogue-cache-diagnosis-2026-11-06.md#L16-L20) 中出现过的 `21 → 7 → 32` 下划线闪断，适合沉淀为长期的稳定性回归指标。
3. **汉字—假名字级单调对齐（Character-Level Kanji-Kana / Ruby Alignment）**
   [FuriganaLayout.cs](../../src/KotobaSenpai.Presentation.Wpf/Overlay/FuriganaLayout.cs#L57-L61) 目前按字符位置均分拍数（`Apportion whole morae by surface offset when no per-character reading alignment is available.`）。当一个带送假名或拍数极不均匀的词（如 `承る`、`志`、`一週間`）跨行折断时，按字符比例均分拍数会把假名错位分配到另一行。引入送假名锚定（okurigana anchoring）或单调字-音对齐（monotone ruby alignment）可根治跨行振假名错位。
4. **非信任屏幕文本的提示词注入隔离（Untrusted OCR Prompt Injection）**
   [PhrasePromptBuilder.cs](../../src/KotobaSenpai.Platform.Windows/Llm/PhrasePromptBuilder.cs#L82-L91) 把任意屏幕 OCR 文本直接拼进了用户提示词。虽然目前输出受 JSON schema 限制且没有工具副作用，但既然项目定位包含“几乎适配任意 Windows 窗口”，一旦窗口里出现类似指令文本或特殊格式符号，仍可能污染 `meaning`/`translation` 或打断解析——给 OCR 载荷加明确的数据定界符（delimiter framing）与字段级守卫更稳妥。

---

## 4. 用新术语重写后的项目描述

> **KotobaSenpai** 是一款面向 Windows 日语视觉小说的 **原位语境化二语阅读与韵律标注系统（In-situ CALL & Prosodic Reading Aid）**，通过 **穿透分层窗口（click-through layered window）** 与 **Z-order 遮挡剔除（occlusion culling）** 将振假名、音调和释义直接空间配准在游戏原文之上，消除传统外部词典/翻译窗带来的 **注意力分散效应（split-attention effect）**。
>
> 其核心是一条 **两阶段渐进式端云混合 NLP 管线**：当 **像素差分与打字机静默检测（quiescence endpointing）** 确认画面收敛后，本地一阶段立即完成 OCR、UniDic **短单位向长单位聚合（SUW-to-LUW aggregation）**、词典查表以及 **fail-closed 形态学音调连读变调（accent sandhi）** 预览渲染；随后二阶段由 **单调栅栏令牌（fencing token）**、**最新值优先合并队列（latest-wins conflating queue）** 与 **在途请求单飞去重（singleflight）** 保护，异步调用 LLM 完成 **语境多音词消歧（contextual polyphone disambiguation）**、**不连续多词表达（discontinuous MWE）** 识别、单条语境释义与整句翻译，并触发音调重算；所有语义结果以 **分离式标注（stand-off annotation）** 缓存，在面对增量对白与轻微 OCR 抖动时通过无歧义带状编辑距离执行 **模糊锚定（fuzzy anchoring）** 重投影，保持阅读界面低延迟、低闪烁。
