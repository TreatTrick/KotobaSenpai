## MODIFIED Requirements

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
