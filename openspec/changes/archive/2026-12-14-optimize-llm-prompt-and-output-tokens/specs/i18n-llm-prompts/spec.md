## MODIFIED Requirements

### Requirement: 统一的英文分析提示词

系统 SHALL 为短语分析使用统一维护的英文系统指令、用户指令和内容标签，独立于当前界面文化；日语原文、词元数据及用户填写的目标语言名称不受此限制。构建器 SHALL 将全部固定不变的英文规则（协议输出规则、单行紧凑 JSON 要求、`groups`/`words` 字段规则与基础助词跳过说明）统一置于 `systemPrompt` 中，并以 `Target explanation language: "..."` 作为最后一行，从而保持同配置下不同句段共享完全一致的 `systemPrompt` 前缀以提高服务端前缀缓存命中率；`userContent` SHALL 仅包含 `Segment text:`、过滤掉未被 `LocalSpanSummary` 引用的 `補助記号` 标点行后的 `token table`，以及 `Locally recognized contiguous word chunks:`。构建器 SHALL 使用该次句段分析开始时读取的语言名称字符串作为目标语言，不从提示词资源重新推断。系统 SHALL 不预先调用模型翻译提示词，也不保存生成的语言模板。

#### Scenario: 中文界面仍使用英文指令
- **WHEN** 界面为中文且构建短语分析请求
- **THEN** 指令和内容标签为英文，全部固定规则位于 `systemPrompt`，`userContent` 仅包含当前句段的文本、词元表与本地词块表，目标语言使用该次句段分析读取的当前有效语言

#### Scenario: 相同配置的不同句段共享完全一致的 systemPrompt 前缀
- **WHEN** 使用相同协议、目标语言、翻译开关与基础词表跳过状态分别为两句不同台词构建请求
- **THEN** 两次生成的 `systemPrompt` 字节级完全一致，且 `userContent` 以 `Segment text:` 开头且不含静态英文教学规则

#### Scenario: JSON 文本协议请求紧凑单行 JSON 并省略未引用的标点词元行
- **WHEN** 为句段 `「明日。」` 构建请求（其中 `「`、`。` 为未进入 `LocalSpanSummary` 的 `補助記号`）
- **THEN** 非 tool 协议的 `systemPrompt` 包含输出单行紧凑 JSON（无多余空白、缩进和换行）指令；`userContent` 的 `Segment text:` 完整保留 `「明日。」`，`token table` 省略 `「`、`。` 行而保留 `明日` 原有 `l0:t1` 编号

#### Scenario: 英文界面使用同一套模板
- **WHEN** 有效释义语言和协议相同，仅界面由中文切换为英文
- **THEN** 分析指令与内容标签不因界面文化而换成另一套模板

#### Scenario: 不依赖缺失的本地化提示词资源
- **WHEN** 当前界面资源不再含旧分析提示词键
- **THEN** 构建器仍取得真实的英文指令，不发送资源键名或空提示词
