<div align="center">

<img src="src/KotobaSenpai.App/Assets/Branding/app-icon.png" width="112" alt="KotobaSenpai app icon">

# KotobaSenpai

### The words stay on screen. So do you.

An AI reading companion for Japanese visual novels. Furigana, pitch accents, contextual explanations, and sentence translations appear beside the lines you are reading.

**English** · [简体中文](README.zh-CN.md)

[Website](https://treattrick.github.io/KotobaSenpai/) · [Download latest release](https://github.com/TreatTrick/KotobaSenpai/releases/latest)

[Features](#-why-kotobasenpai) · [First run](#-a-simple-first-run) · [Build from source](#-build-from-source)

[![Windows desktop](https://img.shields.io/badge/Windows-Desktop-0078D4?logo=windows&logoColor=white)](#-build-from-source) [![.NET 10](https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet&logoColor=white)](https://dotnet.microsoft.com/) [![WPF](https://img.shields.io/badge/UI-WPF-68217A)](https://learn.microsoft.com/dotnet/desktop/wpf/)

<img src="docs/assets/overlay-reading-demo.gif" width="820" alt="KotobaSenpai overlaying furigana and pitch accents on Japanese visual-novel text">

</div>

## ✨ Why KotobaSenpai?

### 1. 🌍 Read Japanese in ANY LANGUAGE YOU CHOOSE

**There is no fixed target-language list.** Choose any left-to-right language supported by your AI model for contextual explanations and sentence translations. Set this language independently from the app interface. Available languages and output quality depend on the AI provider and model.

**The six languages below are just examples.** Click a screenshot to view it at full size.

<table>
  <tr>
    <td width="50%" align="center" valign="top">
      <strong>English</strong><br>
      <a href="docs/assets/multi-language-en.png"><img src="docs/assets/multi-language-en.png" width="100%" alt="Japanese visual-novel text with contextual explanations in English"></a>
    </td>
    <td width="50%" align="center" valign="top">
      <strong>简体中文</strong><br>
      <a href="docs/assets/multi-language-cn.png"><img src="docs/assets/multi-language-cn.png" width="100%" alt="Japanese visual-novel text with contextual explanations in Simplified Chinese"></a>
    </td>
  </tr>
  <tr>
    <td width="50%" align="center" valign="top">
      <strong>한국어</strong><br>
      <a href="docs/assets/multi-language-ko.png"><img src="docs/assets/multi-language-ko.png" width="100%" alt="Japanese visual-novel text with contextual explanations in Korean"></a>
    </td>
    <td width="50%" align="center" valign="top">
      <strong>Español</strong><br>
      <a href="docs/assets/multi-language-es.png"><img src="docs/assets/multi-language-es.png" width="100%" alt="Japanese visual-novel text with contextual explanations in Spanish"></a>
    </td>
  </tr>
  <tr>
    <td width="50%" align="center" valign="top">
      <strong>Português (Brasil)</strong><br>
      <a href="docs/assets/multi-language-pt.png"><img src="docs/assets/multi-language-pt.png" width="100%" alt="Japanese visual-novel text with contextual explanations in Brazilian Portuguese"></a>
    </td>
    <td width="50%" align="center" valign="top">
      <strong>Русский</strong><br>
      <a href="docs/assets/multi-language-ru.png"><img src="docs/assets/multi-language-ru.png" width="100%" alt="Japanese visual-novel text with contextual explanations in Russian"></a>
    </td>
  </tr>
</table>

### 2. 👀 Keep readings on the game text

Furigana appears above kanji, with pitch-accent patterns marked alongside the reading when available. The annotations stay over the visual novel, so you can keep your eyes on the scene instead of moving between the game and a dictionary window.

<img src="docs/assets/furigana-appears.gif" width="760" alt="Furigana appearing above Japanese visual-novel text">

### 3. 🎯 Accurate readings and pitch accents on homographs, idioms, and tricky forms

Plain token-by-token lookup often gets pitch accents wrong on compounds, counters, inflected forms, and idioms with special readings. KotobaSenpai combines whole-word pitch-accent lookup, morphological accent rules, and reading-aware resolution so tricky expressions—such as `金額`, `頭を垂れる`, `踵を返す`, `目の当たり`, `一週間`, and `多すぎて`—display accurate pitch patterns both on the overlay and in the hover popup.

<img src="docs/assets/specific-words-en.gif" width="760" alt="Accurate pitch-accent annotations and hover details for tricky Japanese words and idioms including 金額, 頭を垂れる, 踵を返す, 目の当たり, 一週間, and 多すぎて">

When paired with a capable AI model, KotobaSenpai resolves context-dependent Japanese homographs and re-matches their pitch accents with high accuracy—even with thinking minimized (`0` thinking tokens on **`gemini-3.8-flash`** at `thinking_level: low`), cleanly distinguishing pairs such as `一時` (`いちじ`/`いっとき`), `人気` (`にんき`/`ひとけ`), `生物` (`せいぶつ`/`なまもの`), `下手` (`へた`/`しもて`), `心中` (`しんじゅう`/`しんちゅう`), `表` (`おもて`/`ひょう`), `頭を垂れた` (`こうべをたれた`), and `踵を返して` (`きびすをかえして`) across 19 test sentences:

<img src="docs/assets/multi-pronunciation.png" width="760" alt="Contextual homograph furigana and pitch-accent annotations produced with gemini-3.8-flash across 19 Japanese test sentences">

| Metric | **`gemini-3.8-flash` (`low`, latest)** | `gemini-4-hydrogen` (`low`, latest) | `gemini-4-hydrogen` (`high`, Dec 10) | DeepSeek (`OpenAiResponses`, Dec 9) |
|---|---:|---:|---:|---:|
| **Thinking tokens / segment** | **0** | 351 – 1,005 | 575 – 2,081 | 0 |
| **Latency / segment (19 segs)** | **3.6 s – 12.8 s** (median 6.2 s) | 3.9 s – 11.4 s (median 5.7 s) | 5.0 s – 15.2 s | 1.1 s – 3.9 s |
| **Full-page wall time (4 concurrent)** | **32.9 s** (19 segs) | 33.7 s (19 segs) | 42.2 s (20 segs) | 11.8 s (20 segs) |
| **13 unambiguous homograph pairs** | **13 / 13** ✅ | **13 / 13** ✅ (`ひととき`) | **13 / 13** ✅ | 9 / 13 (4 errors) |
| **Suite A `phraseGroups` (homograph page)** | **3** (up from 0) | 1 | 8 (older dict spans) | 7 (older dict spans) |
| **Suite B `phraseGroups` (split `A ... B`)** | **11 (9 split)** | 9 (6 split) | — | — |
| **Suite B control `p7` noise groups** | **0** | **0** | — | — |
| **Parser warnings** | **0** | **0** | 0 | 1 (`Dropping word '。'`) |

See [benchmark notes](docs/research/llm-homograph-benchmark-2026-12-28.md) for the full per-segment breakdown (including the `v1.2.0` baseline reproduction and `medium`-thinking probe).

### 4. ⚖️ KotobaSenpai vs. LunaTranslator: which should you choose?

Both tools help you read Japanese visual novels, but they are built around different priorities. Here is an objective look at where each shines so you can pick the one that fits your workflow:

| Dimension | KotobaSenpai | [LunaTranslator](https://github.com/HIllya51/LunaTranslator) |
|---|---|---|
| **Core focus** | **In-place Japanese reading & learning overlay**: helps you read the original Japanese directly on screen with minimal distraction | **All-in-one VN translation & mining suite**: a comprehensive toolbox for text extraction, multi-engine translation, dictionaries, TTS, and Anki |
| **Setup & compatibility** | ✅ **Simple, zero-hook setup**: slim installer with automatic first-run download of offline OCR and Japanese dictionaries (no hooking or hook codes), working across virtually any Windows app window<br>❌ No memory hooking; relies on on-screen OCR | ✅ **Supports memory hooking and console emulators** (zero OCR errors) alongside built-in OCR routes<br>❌ Many more options and a higher setup threshold for hooks and special codes |
| **Where readings & pitch appear** | ✅ Renders furigana and pitch accents **directly above every word on the game text**, keeping your eyes on the scene without a separate window pulling focus | ❌ Primarily displays segmented text/furigana in a separate translation window or overlays translations over screen regions |
| **Inflected pitch accents** | ✅ Resolves pitch accents on **conjugated/inflected forms, compounds, and idioms** (e.g., `多すぎて`, `頭を垂れた`, `踵を返して`), not just dictionary lemmas | ❌ Dictionary and Yomitan lookups mainly target base dictionary forms rather than rule-derived inflected pitch |
| **Homograph disambiguation** | ✅ Uses sentence context via AI to **accurately disambiguate homographs** (`人気` `にんき`/`ひとけ`, `生物` `せいぶつ`/`なまもの`, `下手`, `心中`, etc.) and refreshes pitch accents | ❌ Local tokenizers without contextual LLM correction struggle to disambiguate context-dependent homographs automatically |
| **Meanings, grammar & languages** | ✅ Gives **one scene-fitting meaning** per word, highlights split `A ... B` grammar patterns, and works in **any AI-supported language** with zero dictionary hunting<br>❌ Does not support mounting custom offline MDX / Yomitan dictionary packs yet | ✅ Supports **mounting extensive offline MDX / Yomitan dictionaries** and online encyclopedias for multi-sense entries, synonyms, and example sentences<br>❌ No in-place split-grammar highlights or single concise contextual glosses |
| **Offline use & running cost** | ❌ Local furigana, pitch, and dictionary lookup work offline, but contextual meanings, homograph correction, and translations require a BYOK AI API key (small ongoing token cost) | ✅ Includes many **free online and offline machine translators**, so full-game translation works without a paid LLM |
| **Vertical text, TTS & Anki** | ✅ Optional offline **VOICEVOX Nemo TTS** (pitch-accent-aware, clickable hint opens download settings when missing), **AnkiConnect** export, and **Auto** OCR routing (horizontal `meikiocr` + optional vertical `NDLOCR-Lite v2` with smart banner recommendations) | ✅ Mature support for **vertical OCR, offline/online TTS playback, and one-click AnkiConnect card creation** |

**Which one should I choose?**
- Choose **KotobaSenpai** if you want **zero-hook setup across any window, accurate readings and pitch accents right above conjugated words and homographs on the game screen, offline pitch-aware TTS, AnkiConnect export, and distraction-free Japanese study**.
- Choose **LunaTranslator** if you want **memory hooking, free/offline machine translation, vertical text games, or extensive offline MDX / Yomitan dictionary packs**.

### 5. 🧩 Get one meaning for this scene, not a wall of dictionary senses

KotobaSenpai uses the surrounding sentence to explain words and meaningful grammar patterns, including expressions split apart by other words, such as `A ... B`. It picks the contextual meaning that fits the scene and can return a full-sentence translation as part of the same analysis.

<img src="docs/assets/contextual-analysis-en.gif" width="760" alt="A split Japanese phrase highlighted with its contextual explanation and sentence translation">

### 6. 🤖 Let your local Agent handle API setup

Copy KotobaSenpai's setup prompt into a local coding Agent such as Codex, Claude Code, or Cursor. After you provide the provider details and API key, the Agent can discover models, validate the connection, and apply the configuration for you. You stay in control of the credentials and provider you use.

<img src="docs/assets/agent-assisted-setup-en.gif" width="760" alt="Configuring an AI provider with a local coding Agent">

### 7. 💸 Low token use, low cost

One real-use reference: about **US$0.075** for **30 minutes** of 魔法使いの夜 (_Witch on the Holy Night_) with **DeepSeek V4.1 Flash**. Actual cost varies with provider pricing, model, and token usage; this is an example, not a fixed rate. See [cost estimate notes](docs/research/cost-estimate-2026-12.md) for the assumptions and disclaimer.

### 8. 🧭 A guided first run, without a maze of settings

The slim installer stays lightweight by bundling only the app, .NET runtime, and VOICEVOX native DLLs. Onboarding guides you through downloading the required Core Resource Pack (and any optional extensions), configuring an AI model, selecting the visual-novel window, and starting recognition. The main controls stay focused on choosing a window, starting recognition, and enabling automatic recognition.

<img src="docs/assets/first-run-onboarding-en.gif" width="760" alt="KotobaSenpai's guided first-run setup">

### 9. 🪟 Built for Windows desktop

KotobaSenpai is a Windows desktop app built with **.NET 10** and **WPF**. Its focused interface and in-window overlay are designed to keep reading responsive and unobtrusive.

## 🚀 A simple first run

The slim installer downloads the required **Core Resource Pack** (`unidic`, `jmdict`, `pitch-accent-dict`, `pitch-accent-model`, `ocr-meiki-detect`, `ocr-meiki-rec`, `ocr-ppocrv5`) during first-run onboarding from dual mirrors (ModelScope and GitHub Releases). Existing `v1.4.0` installs auto-migrate verified local assets with zero re-download. Manage, update, or remove optional packs (Voice Pack: `tts-openjtalk-dic` + `tts-voicevox-nemo`; Vertical OCR Pack: `ocr-vertical-ndlocr`) anytime in **Settings → Models & Resources**. See [modular asset package docs](docs/asset-packages.md).

Open **About** to check GitHub for the latest stable release. Download the update, then choose **Update and restart** to install it while keeping your settings and installed resource packs. See [update and release instructions](docs/app-updates.md).

1. Configure your AI provider manually or ask a local Agent to do it with you.
2. Select the game window.
3. Start recognition and read.

> **Troubleshooting elevated games:** If Steam or your game is running as Administrator, Windows blocks normal-privilege apps from picking or overlaying it. Point at the window during picking to see the Administrator warning, then click **Restart as Administrator** in KotobaSenpai (or launch KotobaSenpai as Administrator).

## 🗂️ AnkiConnect Integration

KotobaSenpai can export looked-up words, readings, pitch accents, context sentences, AI explanations, and screenshots directly to Anki via AnkiConnect:

1. Download and open [Anki Desktop](https://apps.ankiweb.net/).
2. In Anki, go to **Tools → Add-ons → Get Add-ons**, enter code `2055492159`, and restart Anki.
3. Keep Anki running in the background, open **Settings → AnkiConnect** in KotobaSenpai, enable export, and click **Test connection & refresh** to load your decks and note types.
4. Map your fields and click the **+** button in any word lookup popup to add the card. (Optional: sign in to AnkiWeb inside Anki to sync to mobile for free.)

## ↕️ Auto & Vertical Japanese OCR (meikiocr + NDLOCR-Lite v2)

KotobaSenpai defaults to **Auto** orientation mode: horizontal text routes to `meikiocr` with zero extra detection overhead, and vertical text routes to optional [NDLOCR-Lite](https://github.com/ndl-lab/ndlocr-lite) v2 (CC BY 4.0; layout detector distilled from Meta DINOv3) once installed. If NDLOCR-Lite models are not installed, Auto mode gracefully stays on `meikiocr` and shows a non-activating overlay recommendation banner when vertical text is confidently detected (blank CG frames never trigger it).

1. Open **Settings → Models & Resources** (or click **Download Now** directly from the overlay banner / **Settings → OCR**) to install the optional `ocr-vertical-ndlocr` pack.
2. Packages are SHA-256-verified and stored in versioned folders under `%LocalAppData%\KotobaSenpai\Packages\ocr-vertical-ndlocr\<version>\`.
3. For offline development or testing, run `scripts/Prepare-NdlocrLite.ps1` (or point `KOTOBA_NDLOCR_MODEL_DIR` to an existing directory containing the verified v2 files). See [docs/asset-packages.md](docs/asset-packages.md).

## 🛠️ Build from source

Prerequisites: **Windows 10/11 x64** and the **.NET 10 SDK** (pinned by `global.json`).

```powershell
dotnet restore KotobaSenpai.slnx
dotnet build KotobaSenpai.slnx -c Release
dotnet test KotobaSenpai.slnx -c Release
```

See [docs/ci.md](docs/ci.md) for offline dictionary/model staging scripts and slim installer build instructions, and [docs/asset-packages.md](docs/asset-packages.md) for modular asset packaging and mirror hosting.

## License

KotobaSenpai's original code is licensed under the [MIT License](LICENSE).
Third-party code and assets are covered by their respective licenses. See [THIRD-PARTY-NOTICES](THIRD-PARTY-NOTICES).

## 🐉 Thanks for reading

The dragon maid is celebrating your next chapter.

<p align="center"><img src="docs/assets/dragon-maid-jump.gif" width="170" alt="The KotobaSenpai dragon maid jumping for joy"></p>
