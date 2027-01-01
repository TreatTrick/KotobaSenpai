<div align="center">

<img src="src/KotobaSenpai.App/Assets/Branding/app-icon.png" width="112" alt="KotobaSenpai 应用图标">

# KotobaSenpai

### 玩日语视觉小说，少按暂停，多看懂剧情。

为日语视觉小说准备的 AI 阅读助手：振假名、音调、语境释义和整句翻译，直接出现在你正在读的台词旁。

[English](README.md) · **简体中文**

[官方网站](https://treattrick.github.io/KotobaSenpai/zh/) · [下载最新版](https://github.com/TreatTrick/KotobaSenpai/releases/latest)

[核心卖点](#-为什么选择-kotobasenpai) · [首次使用](#-上手只需几步) · [从源码构建](#-从源码构建)

[![Windows 桌面应用](https://img.shields.io/badge/Windows-Desktop-0078D4?logo=windows&logoColor=white)](#-从源码构建) [![.NET 10](https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet&logoColor=white)](https://dotnet.microsoft.com/) [![WPF](https://img.shields.io/badge/UI-WPF-68217A)](https://learn.microsoft.com/dotnet/desktop/wpf/)

<img src="docs/assets/overlay-reading-demo-cn.gif" width="820" alt="KotobaSenpai 在日语视觉小说文字上显示振假名和音调">

</div>

## ✨ 为什么选择 KotobaSenpai？

### 1. 🌍 用你选择的任何语言读懂日语

**目标语言由你选择，不受固定列表限制。** 语境释义和整句翻译可以使用所选 AI 模型支持的任何从左到右书写的语言，并独立于软件界面语言设置。实际可用语种和输出质量取决于 AI 服务商及模型。

**以下六种语言仅作示例。** 点击截图可查看原图。

<table>
  <tr>
    <td width="50%" align="center" valign="top">
      <strong>English</strong><br>
      <a href="docs/assets/multi-language-en.png"><img src="docs/assets/multi-language-en.png" width="100%" alt="日语视觉小说原文及英语语境释义"></a>
    </td>
    <td width="50%" align="center" valign="top">
      <strong>简体中文</strong><br>
      <a href="docs/assets/multi-language-cn.png"><img src="docs/assets/multi-language-cn.png" width="100%" alt="日语视觉小说原文及简体中文语境释义"></a>
    </td>
  </tr>
  <tr>
    <td width="50%" align="center" valign="top">
      <strong>한국어</strong><br>
      <a href="docs/assets/multi-language-ko.png"><img src="docs/assets/multi-language-ko.png" width="100%" alt="日语视觉小说原文及韩语语境释义"></a>
    </td>
    <td width="50%" align="center" valign="top">
      <strong>Español</strong><br>
      <a href="docs/assets/multi-language-es.png"><img src="docs/assets/multi-language-es.png" width="100%" alt="日语视觉小说原文及西班牙语语境释义"></a>
    </td>
  </tr>
  <tr>
    <td width="50%" align="center" valign="top">
      <strong>Português (Brasil)</strong><br>
      <a href="docs/assets/multi-language-pt.png"><img src="docs/assets/multi-language-pt.png" width="100%" alt="日语视觉小说原文及巴西葡萄牙语语境释义"></a>
    </td>
    <td width="50%" align="center" valign="top">
      <strong>Русский</strong><br>
      <a href="docs/assets/multi-language-ru.png"><img src="docs/assets/multi-language-ru.png" width="100%" alt="日语视觉小说原文及俄语语境释义"></a>
    </td>
  </tr>
</table>

### 2. 👀 振假名和音调就在原文上方

汉字上方直接显示振假名；有音调数据时，也会在读音旁标出高低音。标注贴在视觉小说原文所在的位置，不必在游戏和词典窗口之间来回移开视线。

<img src="docs/assets/furigana-appears.gif" width="760" alt="日语视觉小说原文上方出现振假名的演示">

### 3. 🎯 多音词、特殊词与惯用语，读音和音调一样准确

简单的逐词查表在遇到复合词、助数词、活用变形或带特殊读音的惯用语时，很容易标出错误音调。KotobaSenpai 结合整词音调词典、形态学变调规则与纠偏后的分句音调解析，即使面对 `金額`、`頭を垂れる`、`踵を返す`、`目の当たり`、`一週間`、`多すぎて` 这类容易出错的词组，也能在叠加层和悬停详情中给出准确的音调标注。

<img src="docs/assets/specific-words-cn.gif" width="760" alt="金額、頭を垂れる、踵を返す、目の当たり、一週間、多すぎて 等特殊词组的准确音调标注与悬停详情演示">

在搭配能力更强的模型时，KotobaSenpai 对日语同形多音词的语境发音辨别与重查音调极为准确——即使本地关闭/最小化思考（以 **`gemini-3.8-flash`** 实测，`thinking_level: low`、`total_thought_tokens = 0`），也能在同屏 19 句测试文本中一次性准确分辨 `一時`（`いちじ`/`いっとき`）、`人気`（`にんき`/`ひとけ`）、`生物`（`せいぶつ`/`なまもの`）、`下手`（`へた`/`しもて`）、`心中`（`しんじゅう`/`しんちゅう`）、`表`（`おもて`/`ひょう`）、`頭を垂れた`（`こうべをたれた`）、`踵を返して`（`きびすをかえして`）等读音差异，并自动匹配对应的高低音调：

<img src="docs/assets/multi-pronunciation.png" width="760" alt="使用 gemini-3.8-flash 在 19 句多音词与惯用语测试文本上的振假名和音调标注效果">

| 指标 | **`gemini-3.8-flash`（`low`，最新）** | `gemini-4-hydrogen`（`low`，最新） | `gemini-4-hydrogen`（`high`，12/10） | DeepSeek（`OpenAiResponses`，12/09） |
|---|---:|---:|---:|---:|
| **思考 tokens / 句** | **0** | 351 ～ 1,005 | 575 ～ 2,081 | 0 |
| **单句耗时（19 句）** | **3.6 s ～ 12.8 s**（中位 6.2 s） | 3.9 s ～ 11.4 s（中位 5.7 s） | 5.0 s ～ 15.2 s | 1.1 s ～ 3.9 s |
| **整页总耗时（4 并发）** | **32.9 s**（19 句） | 33.7 s（19 句） | 42.2 s（20 句） | 11.8 s（20 句） |
| **13 组无歧义多音异读对** | **13 / 13** ✅ | **13 / 13** ✅（`ひととき`） | **13 / 13** ✅ | 9 / 13（4 处错判） |
| **Suite A 短语组 (`phraseGroups`)** | **3**（修复前为 0） | 1 | 8（旧词典切分） | 7（旧词典切分） |
| **Suite B 短语组（分裂 `A ... B`）** | **11（9 组分裂）** | 9（6 组分裂） | — | — |
| **Suite B 对照句 `p7` 误分组** | **0** | **0** | — | — |
| **解析警告** | **0** | **0** | 0 | 1（`Dropping word '。'`） |

详见[评测分析文档](docs/research/llm-homograph-benchmark-2026-12-28.md)（含 `v1.2.0` 基线复现、`medium` 思考档对比与逐句明细）。

### 4. ⚖️ 与 LunaTranslator 的对比：该怎么选？

两款软件都很适合拿来推日文视觉小说，但设计思路与擅长场景不同——客观对比各自的优劣势，方便按你的需求选择：

| 对比维度 | KotobaSenpai | [LunaTranslator](https://github.com/HIllya51/LunaTranslator) |
|---|---|---|
| **核心定位** | **原位沉浸式日语学习叠加层**：辅助你在游玩时直接读懂日文原文 | **全能型视觉小说翻译与制卡平台**：围绕文本提取、多引擎翻译、查词、语音和 Anki 打造的工具箱 |
| **配置与兼容性** | ✅ **极简配置、免 Hook**：精简安装包体积小，首次启动自动从双源镜像下载离线词典与本地 OCR，无需 Hook 或找特殊码，几乎适配任意 Windows 窗口<br>❌ 不支持内存 Hook，依赖画面 OCR 识别 | ✅ **支持内存 Hook 与主机模拟器提取**（零 OCR 误差），也内置多种 OCR 路线<br>❌ 选项繁多，Hook / 特殊码配置门槛相对更高 |
| **读音与音调位置** | ✅ **直接在原画面每个词的上方贴合显示振假名与高低音调**，视线无需离开游戏画面，最大程度减少分心 | ❌ 主要在独立翻译窗口展示分词与读音，或用译文框覆盖原文本区域，通常需配合额外窗口/浮窗阅读 |
| **活用形音调支持** | ✅ **支持非原形的活用变形、复合词与惯用语的实时音调解析**（如 `多すぎて`、`頭を垂れた`、`踵を返して`） | ❌ 查词更偏重词典原形与 Yomitan 插件查询，缺乏对活用形的实时音调推算 |
| **同形异音词辨别** | ✅ **结合整句语境由 AI 纠正读音与词义**，能分辨 `人気`（`にんき`/`ひとけ`）、`生物`（`せいぶつ`/`なまもの`）、`下手`、`心中` 等并同步刷新音调 | ❌ 纯本地分词难以按剧情语境自动消除同形异音词歧义，常需打开词典自行判断 |
| **词义、语法与语种** | ✅ 只给出贴合当前剧情的**一条语境释义**并高亮 `A ... B` 不连续语法；**不绑死词典包**，任意 AI 支持的母语都能直接用<br>❌ 暂不支持挂载自定义离线 MDX / Yomitan 词典库 | ✅ **可挂载海量离线 MDX / Yomitan 词典与在线百科**，适合深度翻阅多条词典释义、近义词和完整例句<br>❌ 缺少原位不连续语法高亮与单一语境精简释义 |
| **离线与费用** | ❌ 仅振假名、音调和词典查词可离线；语境释义、多音词纠偏与整句翻译依赖自备 AI API Key（持续产生少量 Token 费用） | ✅ 内置大量**免费在线翻译与本地离线机翻**，不接付费大模型也能翻译完整剧情 |
| **竖排、朗读与制卡** | ✅ 可选离线 **VOICEVOX Nemo 语音朗读**（遵循声调，未安装时点击弱化喇叭图标直达下载页）、**AnkiConnect** 一键制卡，以及**自动方向路由**（横排 `meikiocr` + 可选竖排 `NDLOCR-Lite v2` 智能推荐横幅） | ✅ 成熟支持**竖排识别、离线/在线 TTS 语音朗读以及 AnkiConnect 一键制卡** |

**怎么选？**
- 想要**“不折腾 Hook、不开独立翻译窗干扰视线、在游戏原文上方直接看到准确的活用形/多音词发音与音调，配合离线声调朗读和 AnkiConnect 制卡边玩边学日语”** → 选 **KotobaSenpai**。
- 想要**“零成本免费/离线机翻、内存 Hook、玩竖排文字游戏或挂载海量离线 MDX / Yomitan 词典”** → 选 **LunaTranslator**。

### 5. 🧩 结合当前剧情解释，不拿一堆词义让你猜

KotobaSenpai 会结合上下文解释词语和有意义的语法组合，包括中间被其他词隔开的 `A ... B` 形式。它给出符合当前情景的释义，并可在同一次分析中提供整句翻译。

<img src="docs/assets/contextual-analysis-cn.gif" width="760" alt="不连续日语短语的高亮、语境释义和整句翻译">

### 6. 🤖 让本机 Agent 帮你配置 API

复制 KotobaSenpai 提供的配置提示词，粘贴给本机的 Codex、Claude Code 或 Cursor。你提供服务商资料和 API Key 后，Agent 可以查询模型、检测连接并应用配置；服务商和凭据仍由你自己选择。

<img src="docs/assets/agent-assisted-setup-cn.gif" width="760" alt="使用本机编程 Agent 配置 AI 服务">

### 7. 💸 Token 和费用消耗都很低

一条实际使用参考：使用 **DeepSeek V4.1 Flash** 游玩《魔法使之夜》（魔法使いの夜）**30 分钟约 ¥0.50**。实际费用会随服务商定价、模型和 Token 用量变化，这只是一次实测参考，不是固定费率。估算假设与说明见[费用估算说明](docs/research/cost-estimate-2026-12.md)。

### 8. 🧭 首次引导清楚，不用钻进复杂设置

精简安装包仅内置主程序、.NET 运行时与 VOICEVOX 原生 DLL。首次引导会带你一键下载核心资源包（也可按需勾选可选扩展）、配置 AI 模型、选择视觉小说窗口并开始识别。进入主界面后，常用操作围绕选择窗口、开始识别和开启自动识别展开。

<img src="docs/assets/first-run-onboarding-cn.gif" width="760" alt="KotobaSenpai 的首次启动引导">

### 9. 🪟 为 Windows 桌面打造

KotobaSenpai 是基于 **.NET 10** 和 **WPF** 开发的 Windows 桌面软件。界面简洁，窗口内叠加层专为快速、顺手地阅读而设计。

## 🚀 上手只需几步

精简安装包在首次引导时自动从双源镜像（ModelScope 与 GitHub Releases）下载必需的**核心资源包**（`unidic`、`jmdict`、`pitch-accent-dict`、`pitch-accent-model`、`ocr-meiki-detect`、`ocr-meiki-rec`、`ocr-ppocrv5`）。从 `v1.4.0` 升级时会自动校验并零重下迁移本地已有资源。之后可随时在 **设置 → 模型与资源** 中管理、更新或卸载可选扩展包（语音包：`tts-openjtalk-dic` + `tts-voicevox-nemo`；竖排识别包：`ocr-vertical-ndlocr`）。详见[模块化资源包说明](docs/asset-packages.md)。

打开**关于**页即可检查 GitHub 最新正式版。下载完成后点击**更新并重启**，设置和已安装的资源包会保留。详见[更新与发布说明](docs/app-updates.md)。

1. 手动配置 AI 服务，或让本机 Agent 协助完成。
2. 选择游戏窗口。
3. 开始识别，进入阅读。

> **无法选中管理员权限的游戏窗口？** 如果 Steam 或游戏本身以管理员身份运行，Windows 会因权限隔离阻止普通权限软件点击选中或在上方显示叠加层。用选窗器指向该窗口后会看到提示，点击界面上的**以管理员身份重启**（或右键以管理员身份运行 KotobaSenpai）即可解决。

## 🗂️ AnkiConnect 制卡集成

KotobaSenpai 支持通过 AnkiConnect 将查到的单词、读音、声调、例句、AI 解释和当前截图一键导出到 Anki：

1. 下载并打开 [Anki 桌面端](https://apps.ankiweb.net/)。
2. 在 Anki 中打开 **工具 → 插件 → 获取插件**，输入代码 `2055492159` 并重启 Anki。
3. 保持 Anki 在后台运行，打开 KotobaSenpai 的 **设置 → AnkiConnect**，启用导出并点击 **测试连接并刷新** 自动加载牌组和笔记类型。
4. 完成字段映射后，在查词弹窗点击 **+** 按钮即可制卡。（可选：在 Anki 中登录 AnkiWeb，即可免费同步到手机端复习。）

## ↕️ 自动方向与竖排日语识别（meikiocr + NDLOCR-Lite v2）

KotobaSenpai 默认采用 **自动（Auto）** 方向模式：横排文字走 `meikiocr`（零额外检测开销），竖排文字在已安装模型时自动切换至可选的 [NDLOCR-Lite](https://github.com/ndl-lab/ndlocr-lite) v2（CC BY 4.0 许可，版面检测模型蒸馏自 Meta DINOv3）；若未安装竖排模型，自动模式会平滑保持在 `meikiocr`，并在检测到明显竖排文本时弹出非抢焦点的叠加层推荐横幅（空白 CG 画面不会误触发）。

1. 打开 **设置 → 模型与资源**（或在推荐横幅中直接点击**立即下载** / 前往**设置 → 文字识别（OCR）**）安装可选的 `ocr-vertical-ndlocr` 包。
2. 资源包通过 SHA-256 校验后存储在版本化目录 `%LocalAppData%\KotobaSenpai\Packages\ocr-vertical-ndlocr\<version>\` 中。
3. 如需离线开发或测试，可运行 `scripts/Prepare-NdlocrLite.ps1`，或通过环境变量 `KOTOBA_NDLOCR_MODEL_DIR` 指定已校验的模型目录。详见 [docs/asset-packages.md](docs/asset-packages.md)。

## 🛠️ 从源码构建

前置环境：**Windows 10/11 x64** 与 **.NET 10 SDK**（版本由 `global.json` 固定）。

```powershell
dotnet restore KotobaSenpai.slnx
dotnet build KotobaSenpai.slnx -c Release
dotnet test KotobaSenpai.slnx -c Release
```

离线词典/模型准备脚本与精简安装包构建说明见 [docs/ci.md](docs/ci.md)，模块化资源包与镜像托管说明见 [docs/asset-packages.md](docs/asset-packages.md)。

## 许可证

KotobaSenpai 的原创代码采用 [MIT 许可证](LICENSE)。第三方代码和资源适用各自的许可证，详见[第三方许可声明](THIRD-PARTY-NOTICES)。

## 🐉 谢谢你看到这里

龙女仆已经开心地跳起来啦！

<p align="center"><img src="docs/assets/dragon-maid-jump.gif" width="170" alt="KotobaSenpai 的龙女仆开心地跳起来"></p>
