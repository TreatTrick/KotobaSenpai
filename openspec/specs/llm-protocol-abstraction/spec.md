# llm-protocol-abstraction Specification

## Purpose
TBD - created by archiving change abstract-llm-protocol. Update Purpose after archive.
## Requirements
### Requirement: Provide a pluggable provider-wire-protocol port
The system SHALL expose a protocol port that, given a canonical phrase-analysis request and a model name, produces the provider-specific request envelope and fallback request paths, applies protocol-specific authentication headers, and extracts the structured group array from the provider-specific response envelope as a JSON element. Chat SHALL use JSON object mode with a prompt-level structure example, while Anthropic and Responses SHALL declare their native structured-output mechanisms; returned results SHALL continue through local parsing and semantic validation. The port SHALL be implemented independently for OpenAI Chat Completions, Anthropic Messages, and OpenAI Responses wire formats.

#### Scenario: Select the OpenAI Chat Completions protocol
- **WHEN** the configured protocol is OpenAI Chat Completions
- **THEN** the request uses an OpenAI `messages` envelope with `response_format.type=json_object`, includes a JSON structure example in the system message, sets `max_tokens=4096`, sends Bearer authentication, and reads the group array from `choices[0].message.content`; endpoint fallback uses `/v1/chat/completions` and `/chat/completions`

#### Scenario: Select the Anthropic Messages protocol
- **WHEN** the configured protocol is Anthropic Messages
- **THEN** the request uses an Anthropic `system`+`messages`+`max_tokens` envelope with a forced `tool_use`, sends `x-api-key` and `anthropic-version: 2023-06-01` without Bearer authentication, and reads the group array from `content[].tool_use.input`; endpoint fallback uses `/v1/messages` and `/anthropic/v1/messages`

#### Scenario: Select the OpenAI Responses protocol
- **WHEN** the configured protocol is OpenAI Responses
- **THEN** the request uses an OpenAI `input` envelope with a strict `text.format` JSON schema, sends Bearer authentication, and reads the group array from the `output` array's text content; endpoint fallback uses `/v1/responses` and `/responses`

### Requirement: Select the protocol by configuration
The system SHALL select the active wire protocol from the current BYOK settings key for each new phrase-analysis or model-discovery request, defaulting to OpenAI Responses when unset or empty. Unknown stored values SHALL retain the legacy OpenAI Chat Completions fallback. Changing the key SHALL change the protocol implementation and authentication strategy used by subsequent requests without changing the phrase-analysis port contract.

#### Scenario: Default to OpenAI Responses
- **WHEN** no protocol is configured or the stored value is empty
- **THEN** the settings selector and subsequent requests use OpenAI Responses, with Bearer authentication for requests

#### Scenario: Preserve an explicitly selected protocol
- **WHEN** a supported protocol has already been saved
- **THEN** the selector and requests continue to use that protocol

#### Scenario: Preserve the legacy fallback for unknown values
- **WHEN** the stored protocol value is unknown
- **THEN** the next request uses the OpenAI Chat Completions protocol and Bearer authentication

#### Scenario: Switch protocol by configuration
- **WHEN** the protocol setting is changed to Anthropic Messages
- **THEN** subsequent phrase requests and model-list requests use the Anthropic Messages paths, envelopes, and authentication headers

#### Scenario: Change protocol without restarting
- **WHEN** the protocol setting changes while the application is running and before the next request starts
- **THEN** the next request resolves the new protocol without rebuilding the application or restarting the process

### Requirement: Preserve semantic content across protocols
All supported wire protocols SHALL transmit the same canonical semantic content — the segment text, effective non-punctuation token references with UniDic metadata, and locally resolved continuous span summaries（含经 JMdict 回流后的本地有效读音与 `LocalPos`）— and SHALL declare the same structured output fields across `groups`, `words`（包含 `headword`、`pos`、`meaning`、`grammar` 以及按需读音纠偏字符串字段 `reading`）, and optional `translation`. In non-strict structured-output schemas (`OpenAiChatCompletions`, `AnthropicMessages`, `GeminiGenerateContent`, `GeminiInteractions`), `words[].required` SHALL require `headword`, `meaning`, and `grammar`, leaving `pos` and `reading` optional so models omit redundant fields; in strict schema mode (`OpenAiResponsesProtocol` with `strict: true`), `words[].required` SHALL retain all five properties so strict providers remain compatible using empty strings `""` for unchanged `pos` or non-kanji `reading`. The protocol abstraction SHALL add no semantics beyond wire-format translation, resilient JSON root extraction, and authentication metadata handling. 当供应商响应中的某条 `words` 项省略或留空 `pos` 或 `reading` 字段时，解析器 SHALL 分别将其读取为空字符串 / 未设置并交由校验层执行本地 UniDic `LocalPos` 回退或保持本地读音，以兼顾最小输出 token 与兼容性。

#### Scenario: Same payload and reading/pos schema fidelity across protocols
- **WHEN** the same phrase request is sent through any supported protocol
- **THEN** all protocols expose all five properties on `words[]` items in `headword, pos, meaning, grammar, reading` order; non-strict schemas require only `["headword", "meaning", "grammar"]`, `OpenAiResponsesProtocol` (`strict: true`) requires all five `["headword", "pos", "meaning", "grammar", "reading"]`, and each protocol's extracted payload runs through the same parser and validator

#### Scenario: Backward compatibility when provider omits pos or reading field
- **WHEN** a provider returns a valid structured response whose `words[]` items contain `headword`/`meaning`/`grammar` while omitting `pos` and/or `reading` (or supplying `null`)
- **THEN** `PhraseResponseParser.ParseWords` parses `Pos` as `""` and `Reading` as `null` without throwing `MalformedJson`, allowing `WordMeaningValidator` to apply local `LocalPos` fallback and local readings

#### Scenario: Fall back when a provider returns non-JSON
- **WHEN** a provider ignores its structured-output declaration and returns text that cannot be parsed as a valid JSON object even after safe recovery
- **THEN** the analyzer records a malformed-JSON warning and local words/spans remain available

### Requirement: 语言感知的共享 prompt

协议信封包装前的分析指令 SHALL 使用英文模板及该请求使用的目标语言名称，不再按界面文化翻译。三种协议 SHALL 共用同样的分析语义和目标语言规则，同时保留各自的工具调用、JSON 对象或严格结构要求。结构化输出 SHALL 继续使用语言中性的 `meaning`、`grammar` 字段，不使用 `meaningZh`、`grammarZh`。协议选择、认证、地址回退、结果解析和校验 SHALL 保留原有行为。

#### Scenario: 任一协议都要求指定语言
- **WHEN** 同一分析请求通过 OpenAI Chat Completions、Anthropic Messages 或 OpenAI Responses 发送
- **THEN** 每种协议的英文指令都使用该请求的目标语言，保持相同的词级和短语级解释范围

#### Scenario: 结构字段不随释义语言变化
- **WHEN** 任一协议构建法语或韩语分析请求
- **THEN** 结构声明继续使用 `meaning`、`grammar` 等既有字段名，不翻译字段名，也不恢复旧的中文专用字段名

#### Scenario: 共用本地解析与校验
- **WHEN** 三种协议分别收到相同语义的结构化分析结果
- **THEN** 各协议提取后仍交给同一套词级、组级解析器及校验器处理

#### Scenario: 输出机制保持协议原有约定
- **WHEN** 用户修改释义语言后分别使用三种协议
- **THEN** Chat 继续使用 JSON 对象模式和示例，Anthropic 继续强制调用结果工具，Responses 继续使用严格结构声明，认证和接口路径规则不改变

### Requirement: 优先请求配置地址并有条件回退
短语分析 SHALL 按配置快照（协议标识与配置的原始地址）构造有限的候选地址序列（含完整接口路径及查询参数的原始配置地址及按协议生成的版本/路径候选，保留自定义前缀和查询参数，使用 URI 相等性去重且不重复追加版本段或完整协议路径）。

在允许地址回退的正式分析请求（`singleEndpoint == false`）中：
- 若内存缓存中尚无 `(protocolId, configuredEndpoint)` 对应的已验证可用地址，系统 SHALL 首先原样 POST 配置的地址，仅在 HTTP 404/405 时尝试下一个唯一候选；某个候选返回 2xx 且供应商响应的封装与分析结果成功解析后，系统 SHALL 将该成功地址记入内存缓存；
- 后续针对相同 `(protocolId, configuredEndpoint)` 的分析请求 SHALL 将已缓存的成功地址置于候选序列首位直接发起请求，消除重复的 HTTP 404 往返探测；
- 若已缓存的地址之后返回 HTTP 404/405，系统 SHALL 立即移除该缓存条目，并继续顺次尝试其余未尝试的候选地址。

当显式指定单地址探测（`singleEndpoint == true`）时，系统 SHALL 严格仅请求传入地址，不读取也不写入回退地址缓存。其他非 404/405 失败（HTTP 400/401/403/429/5xx、超时、传输错误、取消或响应格式错误）SHALL 立即返回对应失败结果，不触发地址切换。

#### Scenario: 完整地址直接成功
- **WHEN** 用户填写完整接口地址且该地址返回可解析的 HTTP 成功响应
- **THEN** 分析器只向该地址发送一次请求，不追加任何协议路径

#### Scenario: 在路径不存在时继续
- **WHEN** 原地址或后续候选返回 HTTP 404 或 405
- **THEN** 分析器使用相同的请求体与协议认证尝试下一个唯一候选，成功后立即停止

#### Scenario: 首次 404 回退成功后后续句段直接命中缓存地址
- **WHEN** 用户配置 `https://api.deepseek.com` 并使用 OpenAI Responses，第 1 个句段请求根路径返回 404 后回退到 `https://api.deepseek.com/v1/responses` 并返回可成功解析的 HTTP 200 响应
- **THEN** 后续句段请求直接向 `https://api.deepseek.com/v1/responses` 发送 POST，不再重复向根路径发送 404 请求

#### Scenario: 已缓存回退地址失效时自动驱逐并重新回退
- **WHEN** 已缓存的分析地址随后返回 HTTP 404 或 405
- **THEN** 系统清除该缓存项并继续依次尝试其余唯一候选地址，若新候选返回可成功解析的 2xx 响应则更新缓存

#### Scenario: 切换协议或修改配置地址不复用旧缓存
- **WHEN** 用户修改了端点地址或切换了协议
- **THEN** 新请求按新的 `(protocolId, configuredEndpoint)` 键重新探测，不复用旧配置缓存的地址

#### Scenario: 全部地址不可用
- **WHEN** 所有候选均返回 HTTP 404/405
- **THEN** 分析器返回 Refused，警告包含最终 HTTP 状态码和已尝试地址数量

#### Scenario: 其他失败不触发地址切换
- **WHEN** 返回 HTTP 400、401、403、429 或 5xx，或发生超时、传输错误、取消或成功响应格式错误
- **THEN** 分析器立即返回对应失败结果，不再尝试其他地址

#### Scenario: 畸形的成功响应不建立缓存
- **WHEN** 未缓存的候选返回 HTTP 2xx，但供应商响应的封装或分析结果无法解析
- **THEN** 分析器返回 `MalformedJson`，本次分析不写入端点缓存，也不继续尝试其他候选

### Requirement: 保留 HTTP 尝试的错误诊断
启用诊断时，每次 HTTP 失败 SHALL 保存请求体、脱敏后的响应体及空的 groups/words 数组；日志 SHALL 记录协议、目标路径、状态码和耗时，不记录认证请求头或 URL 查询参数。

#### Scenario: 错误响应回显 API Key
- **WHEN** HTTP 错误响应中包含当前配置的 API Key
- **THEN** 诊断中该值被替换为 `[REDACTED]`，日志与结果警告不暴露该值

### Requirement: 共用显式配置的供应商请求执行能力
正式识别、设置页检测和 CLI 检测 SHALL 使用同一套协议注册、认证、地址候选、请求构造、HTTP 执行、响应提取、提示构造、解析与语义校验实现。公共执行层 SHALL 接收不可变的显式配置快照，正式识别适配从设置中读取快照，验证适配传入候选快照。CLI SHALL 不包含另一套供应商协议或认证实现。Core SHALL 保持无 HTTP、WPF 和文件系统依赖，Platform.Windows SHALL 不反向依赖 App。

#### Scenario: 相同输入经过不同入口
- **WHEN** UI、CLI 或正式识别使用相同协议、地址、模型、密钥、目标释义语言和规范请求
- **THEN** 产生等价的认证、地址候选、请求体和响应解析行为，不因入口不同而改用另一套供应商格式

#### Scenario: 新增受支持协议
- **WHEN** 将来在共享注册表加入协议实现
- **THEN** 各入口从注册表获取能力，不需要分别修改 CLI 和 UI 的协议实现副本

#### Scenario: 保留正式识别回退规则
- **WHEN** 正式识别收到 HTTP 400、401、403、429、5xx 或解析失败
- **THEN** 保留既有失败与地址回退规则，不因自动检测能力而在正式识别中无界切换协议或地址

#### Scenario: 验证候选不改设置
- **WHEN** 对与当前设置不同的候选执行检测
- **THEN** 公共执行层使用显式快照完成请求，不通过临时写入 `ISettingsService` 模拟候选

### Requirement: 三种协议使用相同的译文字段

OpenAI Chat Completions、Anthropic Messages 和 OpenAI Responses SHALL 按本次请求的开关决定输出结构。开启时，Chat 的 JSON 示例、Anthropic 的工具输入结构、Responses 的严格结构声明 SHALL 包含相同的 `translation` 字符串字段；关闭时 SHALL 只声明原有 `groups` 和 `words`，不要求译文。三种协议提取后 SHALL 使用同一套规则，不新增另一套翻译协议、认证或地址回退流程。

#### Scenario: Chat 返回译文
- **WHEN** 开关开启，使用 OpenAI Chat Completions 分析句段
- **THEN** JSON 对象模式和示例包含 `translation`，从现有消息内容中的分析对象取得译文

#### Scenario: Anthropic 返回译文
- **WHEN** 开关开启，使用 Anthropic Messages 分析句段
- **THEN** 现有强制结果工具要求字符串字段 `translation`，从该工具的输入对象取得译文

#### Scenario: Responses 返回译文
- **WHEN** 开关开启，使用 OpenAI Responses 分析句段
- **THEN** 严格结构声明要求字符串字段 `translation`，从现有输出文字中的分析对象取得译文

#### Scenario: 旧格式缺少译文
- **WHEN** 请求要求译文，但供应商返回合法旧格式，只有 `groups` 和 `words`
- **THEN** 三种协议均把整句译文视为缺失，其他合法结果仍交给现有流程处理

#### Scenario: 三种协议关闭翻译
- **WHEN** 相同请求在关闭整句翻译时分别使用三种协议
- **THEN** 示例或结构声明都不包含 `translation`，只生成词义和语法；额外返回译文也被忽略

#### Scenario: 连接检测复用新结构
- **WHEN** 设置页或命令行使用共享分析流程检测连接
- **THEN** 请求使用同样的开关规则；关闭时不要求译文，开启时仅因译文缺失也不单独判定连接失败，其他规则保持原有约定

### Requirement: 安全容错提取供应商文本 JSON 响应
对于通过文本字符串承载结构化分析结果的协议（OpenAI Responses 的 `output_text` 与 OpenAI Chat Completions 的 `choices[0].message.content`），系统 SHALL 首先执行标准严格 JSON 解析；当标准解析失败时，系统 SHALL 尝试以下受限的安全恢复流程：
1. 去除首尾空白并剥离单一完整 Markdown 代码围栏（` ```json ... ``` ` 或 ` ``` ... ``` `）后重新解析；
2. 若仍失败且首个非空白字符为 `{`，使用 JSON 词法扫描器定位第一个完整平衡的根 JSON 对象 `{ ... }`，仅当该根对象之后至文本末尾的全部剩余字符仅由空白字符和多余的闭合花括号 `}` 构成时，提取该根对象并解析为有效结果，同时记录包含已剥离字符信息的 Warning 日志。

对于根对象本身被截断、字段语法损坏、或根对象之后存在非空白且非 `}` 的多余文本/第二个 JSON 对象的响应，系统 MUST 拒绝恢复并按既有流程判定为 `MalformedJson`，同时继续保留原始响应体的诊断记录。

#### Scenario: 恢复 DeepSeek 尾随多余闭合花括号的响应
- **WHEN** OpenAI Responses 供应商在 `strict: true` 下返回的 `output_text` 为完整合法 JSON 对象末尾多出一个或多个 `}`（例如 `..."translation":"right before one's eyes"}}`）
- **THEN** 系统成功提取并解析第一个完整根 JSON 对象，正常产出该句段的词义、译文与下划线，并输出一条 Warning 日志记录容错恢复

#### Scenario: 恢复被 Markdown 代码围栏包裹的 JSON 响应
- **WHEN** OpenAI Chat Completions 或 OpenAI Responses 返回的文本内容被 ` ```json ... ``` ` 围栏包裹但内部为合法 JSON 对象
- **THEN** 系统剥离围栏并成功解析，不误判为 `MalformedJson`

#### Scenario: 拒绝真正截断或夹带杂质的畸形响应
- **WHEN** 供应商返回的 JSON 文本缺少闭合引号/括号（被截断），或在根对象后附带了额外说明文字或第二个 JSON 对象
- **THEN** 系统不强行截断猜测，仍判定为 `MalformedJson` 并记录诊断文件，同时保留本地振假名可用

### Requirement: Disable hidden thinking by default across all supported wire protocols
All supported LLM wire protocols SHALL configure the lowest-latency non-thinking or minimum-thinking parameters supported by their provider family by default so structured phrase analysis avoids deep-reasoning latency:
- `OpenAiChatCompletionsProtocol` SHALL default `reasoning_effort` to `"none"` (instead of `"low"`) and SHALL attach `"thinking": {"type": "disabled"}` for known thinking hosts (`deepseek.com`, `volces.com`, `bigmodel.cn` and subdomains) and `"enable_thinking": false` for DashScope hosts (`dashscope.aliyuncs.com`, `dashscope-intl.aliyuncs.com`);
- `OpenAiResponsesProtocol` SHALL set `reasoning.effort` to `"none"`;
- `AnthropicMessagesProtocol` SHALL keep `thinking: {"type": "disabled"}`;
- `GeminiGenerateContentProtocol` and `GeminiInteractionsProtocol` SHALL continue selecting the minimum supported thinking budget/level (`0` / `MINIMAL` / `minimal` / `low` per model family).

#### Scenario: OpenAI Chat Completions defaults reasoning_effort to none and disables compatible host thinking
- **WHEN** `OpenAiChatCompletionsProtocol` builds a request body for a standard OpenAI, DeepSeek, Volcengine (`volces.com`), Zhipu (`bigmodel.cn`), or DashScope (`dashscope.aliyuncs.com`) endpoint
- **THEN** the payload sets `reasoning_effort` to `"none"`, DeepSeek/Volcengine/Zhipu payloads include `thinking: {"type": "disabled"}`, and DashScope payloads include `enable_thinking: false`

### Requirement: Ephemeral prompt caching for Anthropic Messages
`AnthropicMessagesProtocol` SHALL mark its shared `system` prompt block and `return_groups` tool definition with `"cache_control": {"type": "ephemeral"}` by default so repeated requests reuse provider-side KV cache and lower time-to-first-token.

#### Scenario: Anthropic Messages attaches ephemeral cache_control by default
- **WHEN** `AnthropicMessagesProtocol` builds a request without cache-disable tuning
- **THEN** `system` is serialized as a text content block array with `cache_control: {"type": "ephemeral"}` and the `return_groups` tool carries `cache_control: {"type": "ephemeral"}`

### Requirement: Adaptive HTTP 400 compatibility fallback cached per route
When an analysis request receives HTTP 400 (`BadRequest`) on a candidate endpoint while using optional latency-tuning parameters (such as `reasoning_effort: "none"`, host-specific thinking fields, or Anthropic `cache_control`), `LlmPhraseAnalyzer` SHALL step through protocol-safe compatibility fallbacks (e.g., `reasoning_effort` `"none"` -> `"low"` -> omitted; omitting extra thinking fields; omitting `cache_control`) against the **same** endpoint without triggering HTTP 404/405 address switching. Once a fallback succeeds and parses cleanly, the analyzer SHALL cache the accepted tuning per `(protocolId, configuredEndpoint, model)` in memory so subsequent requests succeed in a single round trip. HTTP 400 responses with no remaining fallback step or from `singleEndpoint == true` probes SHALL return `Refused` as before.

#### Scenario: Proxy rejecting reasoning_effort none falls back and caches working tuning
- **WHEN** an OpenAI-compatible endpoint returns HTTP 400 on `reasoning_effort: "none"` and returns HTTP 200 on the retry with `"low"` (or omitted `reasoning_effort`)
- **THEN** the first analysis succeeds after the single retry, and the next sentence request for the same `(protocolId, configuredEndpoint, model)` sends the cached compatible payload directly in 1 HTTP call

#### Scenario: Anthropic proxy rejecting cache_control falls back without cache_control
- **WHEN** an Anthropic-compatible proxy returns HTTP 400 when `cache_control` is present and succeeds when `cache_control` is omitted
- **THEN** `LlmPhraseAnalyzer` retries on the same endpoint without `cache_control` and caches `DisablePromptCache = true` for that route

