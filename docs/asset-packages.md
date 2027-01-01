# 模块化资源包架构与发布运维指南

KotobaSenpai 将大体积词典与模型拆分为独立的版本化资源包，安装包仅保留应用程序、.NET 运行时与极小的 VOICEVOX 原生 DLL。用户可以在首次启动引导与**设置 → 模型与资源**（`Settings → Models & Resources`）中按需下载、更新或卸载资源包。

> 相关文档：[CI 与发布运维指南](ci.md) · [关于页与应用更新](app-updates.md)

## 1. 精简安装包与 10 个独立上游资源包

### 精简安装包（Installer）保留内容

`scripts/Build-Installer.ps1` 在构建前调用 `scripts/Prepare-VoicevoxNemo.ps1 -NativeRuntimeOnly`，仅将以下内容打入自包含 Windows 安装包（并显式校验其余大体积资产未混入发布目录）：

- KotobaSenpai 主程序、CLI（`KotobaSenpai.Cli.exe`）与自包含 .NET 10 运行时
- VOICEVOX 原生运行库：`Models\tts\voicevox_core.dll`、`Models\tts\voicevox_onnxruntime.dll`、`Models\tts\VOICEVOX-ONNXRUNTIME-TERMS.txt`
- `THIRD-PARTY-NOTICES` 等许可声明文件

### 10 个独立上游资源包（3 张 UI 卡片）

规范 ID 定义在 [`src/KotobaSenpai.Core/Assets/AssetPackageIds.cs`](../src/KotobaSenpai.Core/Assets/AssetPackageIds.cs)，必需文件列表、大小上限、`SupportedFormatVersion` 与 `LegacyBaselineVersion` 定义在 [`src/KotobaSenpai.Core/Assets/AssetPackageCatalog.cs`](../src/KotobaSenpai.Core/Assets/AssetPackageCatalog.cs)，发布版本号声明在 [`scripts/asset-packages.json`](../scripts/asset-packages.json)。

| 包 ID | 分层 / UI 卡片 | 基线版本 | 默认 `MaxBytes` | 核心文件 | 随包许可证/声明 |
| --- | --- | --- | --- | --- | --- |
| `unidic` | **核心（Core Resource Pack）** | `3.1.0` | 1024 MiB | `char.bin`, `matrix.bin`, `sys.dic`, `unk.dic`, `dicrc` | `BSD-3-Clause-UniDic.txt` |
| `jmdict` | **核心（Core Resource Pack）** | `3.6.2` | 256 MiB | `jmdict.db` | `JMdict-NOTICE.txt`, `JMdict-LICENSE.txt` |
| `pitch-accent-dict` | **核心（Core Resource Pack）** | `1.0.0` | 128 MiB | `pitch-accent.db` | `Kanjium-NOTICE.txt`, `Kanjium-LICENSE.txt` |
| `pitch-accent-model` | **核心（Core Resource Pack）** | `1.0.0` | 128 MiB | `pitch-accent.onnx`, `vocab.json`, `model_config.json` | `Kanjium-NOTICE.txt`, `Kanjium-LICENSE.txt` |
| `ocr-meiki-detect` | **核心（Core Resource Pack）** | `0.1.0` | 128 MiB | `meiki.text.detect.v0.1.960x544.onnx` | `LGPL-3.0.txt` |
| `ocr-meiki-rec` | **核心（Core Resource Pack）** | `0.1.0` | 128 MiB | `meiki.text.rec.v0.960x32.onnx` | `LGPL-3.0.txt` |
| `ocr-ppocrv5` | **核心（Core Resource Pack）** | `5.0.0` | 128 MiB | `ppocrv5_mobile_rec.onnx`, `ppocrv5_dict.txt` | `Apache-2.0.txt` |
| `tts-openjtalk-dic` | **可选（Voice Pack）** | `1.11.1` | 256 MiB | `open_jtalk_dic_utf_8-1.11/sys.dic`（排除两个原生 DLL） | `open_jtalk_dic_utf_8-1.11/COPYING` |
| `tts-voicevox-nemo` | **可选（Voice Pack）** | `0.18.0` | 256 MiB | `n0.vvm` | `VOICEVOX-ONNXRUNTIME-TERMS.txt` |
| `ocr-vertical-ndlocr` | **可选（Vertical OCR Pack）** | `2.0.0` | 256 MiB | `deim-s-1024x1024-261124.onnx`, `parseq-ndl-24x768-100-tiny-153epoch-261124.onnx`, `NDLmoji.yaml`（若存在则附带 `parseq-ndl-24x256-30-tiny-499epoch-261124.onnx` 与 `parseq-ndl-24x384-50-tiny-278epoch-261124.onnx`） | `NOTICE-NDLOCR-LITE.txt`（打包时自动生成） |

- **核心资源包（Core Resource Pack，7 个子包）**：`unidic`、`jmdict`、`pitch-accent-dict`、`pitch-accent-model`、`ocr-meiki-detect`、`ocr-meiki-rec`、`ocr-ppocrv5` 在首次引导与**设置 → 模型与资源**中仍作为单一不可拆分的必选卡片展示，不允许只装其中一部分而进入主界面。发生更新或格式升级时，只会下载有变更或不兼容的子包。
- **语音包（Voice Pack，2 个子包）**：`tts-openjtalk-dic` 与 `tts-voicevox-nemo` 在 UI 中聚合为一张可选卡片（主 ID 仍为 `tts-voicevox-nemo`）；升级或更新时仅下载有变更的子包，卸载时一并移除已安装的子包。
- **竖排/漫画识别包（Vertical OCR Pack，1 个子包）**：`ocr-vertical-ndlocr` 作为一张可选卡片独立下载、更新或卸载。

### 阶段一策略：仅支持内置在线下载

当前阶段（Stage 1）客户端**只提供内置在线下载**，界面不提供外部 `.zip` 手动导入入口。开发或离线测试场景请使用下文的环境变量覆盖（如 `KOTOBA_ASSET_CATALOG_URL`、`KOTOBA_PACKAGES_DIR` 或各引擎的 `KOTOBA_*_DIR`）。

## 2. 双版本机制、原子切换与启动垃圾回收

### 双版本：`formatVersion` 与内容 `version`

每个目录条目在 `catalog.json` 中同时携带：

- `formatVersion`（整数，当前 `AssetCatalogRegistry.CurrentFormatVersion = 1`）：目录结构/文件契约版本。客户端**只选择 `release.FormatVersion == definition.SupportedFormatVersion` 的最高版本**，自动忽略更旧或更新的破坏性格式版本。
- `version`（三段数字版本，如 `1.0.0`、`1.2.0`）：包内容版本，按 `AssetVersionComparer`（数字分段 + SemVer 预发布优先级）比较。

**升级单个模型无需发新版应用**：若新模型保持相同的 `formatVersion`（文件名与推理接口兼容），只需重新打包该包（例如提升 `version` 到 `1.1.0`）、更新并重签 `catalog.json` + `catalog.json.sig`，所有旧客户端即可在**设置 → 模型与资源**中收到更新提示并热替换该单包。

**破坏性格式升级对旧客户端安全**：若某个包需要更改文件名、表结构或模型输入输出，将其 `formatVersion` 递增（例如 `2`），并在 `catalog.json` 中同时保留旧 `formatVersion: 1` 条目（供老客户端继续正常安装与更新）与新 `formatVersion: 2` 条目。新版客户端则同步提升对应包的 `SupportedFormatVersion`，启动后会把已安装的 `formatVersion: 1` 标记为 `UpgradeRequired`（需要升级），引导用户仅重下不兼容的组件。

### 版本化目录、原子切换与启动 GC

`VersionedAssetPackageStore` 默认使用以下目录布局：

```text
%LocalAppData%\KotobaSenpai\Packages\
├── <packageId>\
│   ├── current.json          # 当前激活版本指针（id, formatVersion, version, sha256, sizeBytes, installedAtUtc）
│   └── <version>\
│       ├── installed.json    # 与 current.json 对齐的已安装元数据
│       └── ...               # 解压后的包文件与许可证
├── .downloads\               # HTTP Range 断点续传临时分片
└── .staging\                 # 解压与迁移暂存目录
```

- **原子切换**：下载、校验与解压均在 `.staging\` 中完成；写入 `installed.json` 后在命名互斥量（`Local\KotobaSenpai.Assets.Store`）保护下将目录移入 `<packageId>\<version>\` 并原子替换 `current.json`。
- **启动 GC**：应用启动时 `DesktopComposition` 调用 `IAssetPackageStore.CleanupInactiveVersions()` 清理不再被 `current.json` 引用的旧版本残留目录（忽略异常以免阻塞启动）。

## 3. 双源托管、信任链与环境变量

### 双源镜像与命名空间自定义

默认使用 **ModelScope**（国内优先）与 **GitHub Releases** 双源冗余托管：

- ModelScope 默认基址：`https://modelscope.cn/datasets/TreatTrick/KotobaSenpai-Assets/resolve/master/`
- GitHub Releases 默认基址：`https://github.com/TreatTrick/KotobaSenpai-Assets/releases/download/assets-v1/`

若要更换为自己的 ModelScope 数据集命名空间或 GitHub 资源仓库，请同步修改以下位置：

1. [`src/KotobaSenpai.Platform.Windows/Assets/AssetCatalogDefaults.cs`](../src/KotobaSenpai.Platform.Windows/Assets/AssetCatalogDefaults.cs)：`ModelScopeBaseUrl`、`GitHubReleasesBaseUrl`（以及域名发生改变时的 `ModelScopeHost` / `GitHubHost`）。
2. [`scripts/Build-AssetPackages.ps1`](../scripts/Build-AssetPackages.ps1)：参数默认值 `-ModelScopeBaseUrl` 与 `-GitHubReleasesBaseUrl`（也可在调用脚本时通过命令行参数覆盖）。
3. [`.github/workflows/release-assets.yml`](../.github/workflows/release-assets.yml)：若需要传入自定义基址，在调用 `./scripts/Build-AssetPackages.ps1` 时显式传入 `-ModelScopeBaseUrl` / `-GitHubReleasesBaseUrl`。

### 镜像测速、断点续传与安全校验

- **Happy-Eyeballs 并发 HEAD 测速**：`DualSourceAssetDownloader` 并行向候选镜像发起 `HEAD` 探测（单次超时 `4s`），按界面语言偏好加权（`zh-CN` / `zh-Hans` 偏好 `modelscope.cn`，其余偏好 `github.com`；非偏好镜像先返回时短暂等待偏好镜像 `150ms`），失败自动切换到下一镜像。
- **HTTP `Range` 断点续传**：在 `.downloads\` 中复用已下载分片并通过 `Range` 请求头继续下载；服务端返回异常 `206` 范围或 `416` 不匹配时自动从零重下。
- **完整性与解压安全**：流式校验 SHA-256 与 `MaxBytes` 上限，解压阶段拦截 Zip-Slip 路径穿越与 Unix 符号链接。
- **URL 协议限制**：`AssetCatalogDefaults.IsAllowedUrl` 仅允许 `https://` URL，以及供本地测试使用的 loopback（`127.0.0.1` / `localhost`）`http://` URL。

### ECDSA P-256 目录签名信任链

- 远端目录包含 `catalog.json` 与分离签名 `catalog.json.sig`。
- 签名前先在 `catalog.json` 原始 UTF-8 字节前拼接域分离前缀 `kotobasenpai-asset-catalog-v1\n`（`AssetCatalogDefaults.DomainPrefix`），避免与应用安装包签名互相混淆。
- 签名信封格式复用 `kotobasenpai-update-sig-v1`（`ecdsa-p256-sha256`，IEEE P1363 编码），与主程序共享 [`UpdateTrustPolicy.Production`](../src/KotobaSenpai.Platform.Windows/Updates/UpdateSignatureVerifier.cs) 中固定的 ECDSA P-256 公钥。
- 远端签名验证采用 **fail-closed**：签名缺失或校验失败时会拒绝覆盖缓存；网络不可达时可回退至上次通过验签的本地缓存（`catalog-cache.json` + `catalog-cache.json.sig`），否则回退至内嵌占位快照（占位 SHA-256 全零，因此下载校验仍会 fail-closed）。

### 环境变量覆盖

| 环境变量 | 作用 |
| --- | --- |
| `KOTOBA_ASSET_CATALOG_URL` | 覆盖远端 `catalog.json` 地址（测试/内网镜像常用；若为 `http://` 则仅允许 loopback 地址） |
| `KOTOBA_PACKAGES_DIR` | 覆盖默认的 `%LocalAppData%\KotobaSenpai\Packages\` 根目录 |
| `KOTOBA_UNIDIC_DIR` | 直接指定本地 UniDic 词典目录（开发/测试） |
| `KOTOBA_MEIKIOCR_MODEL_DIR` | 直接指定本地 `meikiocr` / PP-OCRv5 模型目录（开发/测试） |
| `KOTOBA_PITCH_MODEL_DIR` | 直接指定本地神经音调模型目录（开发/测试） |
| `KOTOBA_TTS_MODEL_DIR` | 直接指定本地 VOICEVOX Nemo TTS 模型目录（开发/测试） |
| `KOTOBA_NDLOCR_MODEL_DIR` | 直接指定本地 NDLOCR-Lite v2 模型目录（开发/测试） |

## 4. 打包、签名与发布工作流

### 本地准备与打包

1. 准备原生运行库（若仅构建精简安装包）：
   ```powershell
   powershell -ExecutionPolicy Bypass -File .\scripts\Prepare-VoicevoxNemo.ps1 -NativeRuntimeOnly
   ```
2. 根据 [`scripts/asset-packages.json`](../scripts/asset-packages.json) 打包全部 10 个独立上游资源包并生成 `catalog.json`（默认使用清单一对一对齐上游的版本号，也可传入 `-Version` 统一覆盖；Windows PowerShell 5.1 与 PowerShell 7+ 均可运行）：
   ```powershell
   powershell -ExecutionPolicy Bypass -File .\scripts\Build-AssetPackages.ps1 -OutputDirectory artifacts\assets
   ```
   若仅更新单个包（例如 `ocr-ppocrv5`），可配合 `-OnlyPackages` 与 `-BaseCatalogPath` 合并进现有目录并保留其余包及历史 `formatVersion` 条目：
   ```powershell
   powershell -ExecutionPolicy Bypass -File .\scripts\Build-AssetPackages.ps1 -OnlyPackages ocr-ppocrv5 -BaseCatalogPath existing\catalog.json -OutputDirectory artifacts\assets
   ```
3. 使用离线 ECDSA P-256 私钥签名 `catalog.json`（`Sign-AssetCatalog.ps1` 需要 **PowerShell 7+**）：
   ```powershell
   pwsh -File .\scripts\Sign-AssetCatalog.ps1 -CatalogPath artifacts\assets\catalog.json -PrivateKeyPath C:\Keys\kotobasenpai-update.pem
   ```
   将生成的 10 个 `.zip`、`catalog.json` 与 `catalog.json.sig` 上传至对应的 ModelScope 数据集与 GitHub Releases 标签（默认 `assets-v1`）。

### GitHub Actions 工作流

[`.github/workflows/release-assets.yml`](../.github/workflows/release-assets.yml) 监听 `assets-v*` 标签推送（或手动 `workflow_dispatch`，支持可选的 `version` 覆盖和 `only_packages` 过滤）：

1. 校验版本格式（`assets-vX.Y.Z` 或清单默认版本）。
2. 执行全部 8 个 `scripts/Prepare-*.ps1` 脚本拉取并校验上游固定资产。
3. 运行 `scripts/Build-AssetPackages.ps1 -ManifestPath scripts/asset-packages.json` 生成 10 个 ZIP 与 `catalog.json`（含来自清单 `upstream` 的 `notes` 字段）。
4. 使用仓库 Secret `UPDATE_SIGNING_PRIVATE_KEY_PEM` 运行 `scripts/Sign-AssetCatalog.ps1` 生成 `catalog.json.sig`（tag 触发缺少密钥会直接失败；手动触发无密钥时仅跳过签名）。
5. 生成 `SHA256SUMS.txt` 并通过 `actions/upload-artifact@v4` 上传所有打包产物。

> **切勿在主仓库 `TreatTrick/KotobaSenpai` 上创建 `assets-v*` GitHub Release**，否则会覆盖主仓库的 `/releases/latest` 并破坏应用内自动更新与官网下载链接。请从 workflow 工件下载产物后，手动上传至独立的资源仓库 **`TreatTrick/KotobaSenpai-Assets`**（标签 `assets-v1`）以及 ModelScope 数据集（默认 `TreatTrick/KotobaSenpai-Assets`）的 `master` 分支根目录，确认双源均可访问后再对外生效。

## 5. `v1.4.0` 零重下自动迁移与智能场景推荐

### 旧版 `v1.4.0` 零重下自动迁移

升级到精简安装包后，应用启动时 `DesktopComposition` 会运行 `LegacyAssetMigrator.MigrateLegacyAssets()`，幂等地将已校验的旧版文件迁入 `%LocalAppData%\KotobaSenpai\Packages\<id>\<LegacyBaselineVersion>\`（使用每个包在 `AssetCatalogRegistry` 中对齐上游的 `LegacyBaselineVersion`，避免迁移后误报“有可用更新”或出现版本倒挂；若某包已以兼容 `formatVersion: 1` 安装则跳过，绝不删除 `AppContext.BaseDirectory` 中的原文件，也不触碰安装包内的 VOICEVOX 原生 DLL）：

- `unidic`（`3.1.0`）：优先从 `%LocalAppData%\KotobaSenpai\unidic\dicdir\` 迁移，否则校验 SHA-256 后从安装目录 `Assets\UniDic\unidic-3.1.0.zip` 解压迁移。
- `jmdict`（`3.6.2`）：从旧版安装目录 `AppContext.BaseDirectory\jmdict.db` 与对应许可证迁入。
- `pitch-accent-dict`（`1.0.0`）：从旧版安装目录 `AppContext.BaseDirectory\pitch-accent.db` 与 Kanjium 许可证迁入。
- `pitch-accent-model`（`1.0.0`）：从旧版安装目录 `AppContext.BaseDirectory\Models\pitch-accent\` 迁入 `pitch-accent.onnx`、`vocab.json`、`model_config.json` 与 Kanjium 许可证。
- `ocr-meiki-detect`（`0.1.0`）、`ocr-meiki-rec`（`0.1.0`）、`ocr-ppocrv5`（`5.0.0`）：从旧版安装目录 `AppContext.BaseDirectory\Models\` 分别迁入对应上游模型/词表文件。
- `tts-openjtalk-dic`（`1.11.1`）：优先从 `%LocalAppData%\KotobaSenpai\tts\` 迁移，否则从 `AppContext.BaseDirectory\Models\tts\` 迁移 `open_jtalk_dic_utf_8-1.11\`（显式排除 `voicevox_core.dll` 与 `voicevox_onnxruntime.dll`）。
- `tts-voicevox-nemo`（`0.18.0`）：优先从 `%LocalAppData%\KotobaSenpai\tts\` 迁移，否则从 `AppContext.BaseDirectory\Models\tts\` 迁移 `n0.vvm` 与条款文件（显式排除原生 DLL）。
- `ocr-vertical-ndlocr`（`2.0.0`）：优先从 `%LocalAppData%\KotobaSenpai\Models\ndlocr-lite\` 迁移，否则从 `AppContext.BaseDirectory\Models\ndlocr-lite\` 迁移。

迁移完成后及用户显式卸载可选包时，状态会持久化到 `%LocalAppData%\KotobaSenpai\Packages\.package-state.json`，确保已卸载的旧版可选包不会在下一次启动时被重新迁移“复活”，运行时也不会回退读取残留的旧目录（重新安装后会自动清除卸载标记）。

### 智能功能提示与竖排场景推荐

- **未安装语音包时的可点击朗读按钮**：在查词弹窗（`PhrasePopup`）中，若尚未安装 `tts-voicevox-nemo`，朗读图标保持低饱和度弱化样式（提示需要前往**设置 → 模型与资源**下载），但**依然可点击**：点击后直接跳转至**设置 → 语音朗读（语音包）**（`SpeechVoicePackCard`）并关闭弹窗；当语音包已安装但目标词条无发音文本时，按钮仍保持禁用。
- **竖排/漫画识别推荐横幅与提示卡**：在**自动（Auto）**方向模式且未安装（也未正在下载）`ocr-vertical-ndlocr` 时，`VerticalSceneRecommendationPolicy` 会在复用现有帧检测结果的前提下（无重复检测）判断是否推荐安装：
  - **零误报保护**：空白 CG 或无文字帧（`VerticalBoxCount <= 0`）**绝不触发**并立即重置连续计数；同一识别批次的重复采样（相同 `recognitionId`）不会重复计数。
  - **触发条件**：单帧出现多列竖排主导（`VerticalBoxCount >= 2` 且 `VerticalArea > HorizontalArea * 1.2`）时立即提示；单列纯竖排帧需连续 2 帧确认。
  - **非抢焦点叠加层横幅**：叠加层右上角弹出非激活（`WS_EX_NOACTIVATE` + `MA_NOACTIVATE`）悬浮横幅（默认 12 秒自动收起，悬停或下载中暂停计时），支持**立即下载 / 取消 / 前往设置（跳转至设置 → 文字识别（OCR）的 `OcrVerticalModelCard`） / 不再提醒 / 关闭**；关闭后默认进入 24 小时冷却期，选择“不再提醒”则持久化关闭提示。
