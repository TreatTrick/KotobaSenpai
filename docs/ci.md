# CI 与发布运维指南

门禁流水线定义在 `.github/workflows/ci.yml`（仅在针对 `main` 的 PR 上自动触发，也支持 `workflow_dispatch` 手动触发；不会在普通分支 `push` 上自动触发，且不设路径过滤）。`Gate` 汇总 .NET 构建、单元测试、含资产集成测试、发布 CLI 契约以及 `Website` 静态站点检查（`pnpm check`、`pnpm test`、`pnpm build`）。主程序发布流水线定义在 `.github/workflows/release.yml`（推送 `v*` 标签或手动 `workflow_dispatch` 时触发，构建精简安装包并生成 GitHub Release 草稿）。独立资源包发布流水线定义在 `.github/workflows/release-assets.yml`（推送 `assets-v*` 标签时默认构建、签名、发布到双源并执行线上校验；手动 `workflow_dispatch` 支持 `only_packages`、`publish_target`: `none|github|modelscope|both` 与 `prune_unreferenced`，通过 `scripts/Publish-Assets.ps1` 发布至独立资源仓库 `TreatTrick/KotobaSenpai-Assets` 的 `assets-v1` Release 与 ModelScope `master` 根目录，绝不会在主仓库创建 Release，详见[模块化资源包指南](asset-packages.md)）。本文件仅保留无法由工作流或测试自动检查的离线资产、仓库保护配置与排障步骤。

## 1. 离线词典与安装包资产

`scripts/Prepare-UniDic.ps1` prepares the original pinned archive under
`src/KotobaSenpai.App/Assets/UniDic/` and verifies the SHA-256 recorded in
`UniDicAssets.cs`. The large ZIP is excluded from Git. CI prepares it before
running asset-backed integration tests, and `scripts/Build-AssetPackages.ps1`
packages it into the `unidic` modular asset package (the slim installer
excludes it). Normal builds, unit tests, and the `cli-contract` job can run
without it.

`scripts/Prepare-Jmdict.ps1` reuses or builds `jmdict.db` under
`src/KotobaSenpai.App/Assets/Dictionary/`. Git ignores the database. When no
`-DatabasePath` or `-SourcePath` is passed, `JmdictIndexBuilder` downloads the
pinned `jmdict-simplified` release archive (`3.6.2+20261221203755`) and verifies
its SHA-256 digest before indexing.

`scripts/Prepare-PitchAccent.ps1` prepares the Kanjium `pitch-accent.db` in the
same directory. The builder verifies the pinned source download. A local
`-SourcePath` can supply `accents.txt`, and `-DatabasePath` can import an
existing index. `scripts/Build-AssetPackages.ps1` packages the index alongside
the Kanjium attribution and license files in `pitch-accent-dict` (the slim installer
excludes them).

`scripts/Prepare-MeikiOcr.ps1` downloads the pinned meikiocr detection and
horizontal recognition ONNX models (LGPL-3.0, immutable Hugging Face revisions
and SHA-256 digests in the script) into `src/KotobaSenpai.Platform.Windows/Models/`.
Git ignores both files. The `Test / Platform.Windows (assets)` CI job and
`.github/workflows/release-assets.yml` run it automatically; the slim installer
excludes these models and downloads them on demand as `ocr-meiki-detect` and
`ocr-meiki-rec`.

`scripts/Prepare-PpOcrV5.ps1` downloads the pinned PP-OCRv5 fallback model and
character table (Apache-2.0, fixed revision and SHA-256 in the script) into the
OCR `Models/` directory and cross-checks the character table against the model's
own `inference.yml`, so a model/vocabulary mismatch fails the build instead of
producing mojibake. Git ignores both files. Model-based OCR tests and
`scripts/Build-AssetPackages.ps1` package them into `ocr-ppocrv5`, while the slim
installer excludes them.

`scripts/Prepare-PitchAccentModel.ps1` stages and verifies the optional Layer 5
neural pitch-accent fallback model (`pitch-accent.onnx`, `vocab.json`, and
`model_config.json`) under `src/KotobaSenpai.Platform.Windows/Models/pitch-accent/`.
Asset-package builds (`scripts/Build-AssetPackages.ps1`) package them into
`pitch-accent-model`, and CI asset jobs use it directly; the slim installer
excludes these files.

`scripts/Prepare-VoicevoxNemo.ps1` downloads or imports the pinned offline
VOICEVOX Nemo TTS assets (`voicevox_core.dll` `0.17.2`,
`voicevox_onnxruntime.dll` `1.23.2`, `open_jtalk_dic_utf_8-1.11`, and `n0.vvm`
`0.18.0`) under `src/KotobaSenpai.Platform.Windows/Models/tts/` and verifies
their SHA-256 digests. Git ignores all binary files in that directory (keeping
`README.md`). `Build-Installer.ps1` runs it with `-NativeRuntimeOnly` so the
slim installer bundles **only** `voicevox_core.dll`, `voicevox_onnxruntime.dll`,
and `VOICEVOX-ONNXRUNTIME-TERMS.txt`; voice data is shipped separately as the
optional `tts-openjtalk-dic` (`open_jtalk_dic_utf_8-1.11`) and
`tts-voicevox-nemo` (`n0.vvm`) asset packages.

All preparation scripts accept existing local assets:

```powershell
./scripts/Prepare-UniDic.ps1 -ArchivePath C:\Assets\unidic-3.1.0.zip
./scripts/Prepare-Jmdict.ps1 -DatabasePath C:\Assets\jmdict.db
./scripts/Prepare-PitchAccent.ps1 -DatabasePath C:\Assets\pitch-accent.db
./scripts/Prepare-MeikiOcr.ps1 -DetectModelPath C:\Assets\meiki.text.detect.v0.1.960x544.onnx -RecognitionModelPath C:\Assets\meiki.text.rec.v0.960x32.onnx
./scripts/Prepare-PpOcrV5.ps1 -ModelPath C:\Assets\ppocrv5_mobile_rec.onnx -DictionaryPath C:\Assets\ppocrv5_dict.txt
./scripts/Prepare-PitchAccentModel.ps1 -SourceDirectory C:\Assets\pitch-accent
./scripts/Prepare-VoicevoxNemo.ps1 -VoicevoxCoreArchive C:\Assets\voicevox_core.zip -VoicevoxOnnxRuntimeArchive C:\Assets\voicevox_onnxruntime.tgz -OpenJtalkDicArchive C:\Assets\open_jtalk_dic.tar.gz -NemoVvmPath C:\Assets\n0.vvm
```

The self-contained Windows **slim installer** includes the application, the .NET
runtime, and only the VOICEVOX native runtime DLLs (`voicevox_core.dll`,
`voicevox_onnxruntime.dll`, and `VOICEVOX-ONNXRUNTIME-TERMS.txt`):

```powershell
./scripts/Build-Installer.ps1
```

`Build-Installer.ps1` runs `scripts/Prepare-VoicevoxNemo.ps1 -NativeRuntimeOnly`
and explicitly fails if detached dictionary, OCR, neural pitch-accent, or TTS
voice files appear in the publish output. Build and sign those 10 detached
packages separately with `scripts/Build-AssetPackages.ps1` and
`scripts/Sign-AssetCatalog.ps1` (see [asset-packages.md](asset-packages.md)).
The installed application downloads required core packages on first run and
keeps local resources under `%LocalAppData%\KotobaSenpai\Packages\`, while AI
requests use the configured provider connection.

桌面验收（仅在本地有真实交互桌面时运行）：

```powershell
dotnet test tests/KotobaSenpai.App.Tests/KotobaSenpai.App.Tests.csproj -c Release --filter "Category=InteractiveDesktop"
```

模拟干净 CI 环境（无 `settings.json`、UniDic 词典、OCR 模型）：

```powershell
$env:LOCALAPPDATA = Join-Path $env:TEMP 'kotoba-ci-clean'
dotnet test KotobaSenpai.slnx
```

## 2. 让「必须通过才能合并」真正生效

工作流只能**运行**检查，拦截合并需要在仓库设置导入规则集（Ruleset）或配置经典分支保护：

### 2.1 建议：导入 `.github/rulesets/main-protection.json`

禁止删除 `main`、禁止强推、强制走 PR、必需检查 = `Gate` 且分支必须基于最新 `main`：

```powershell
gh api --method POST repos/TreatTrick/KotobaSenpai/rulesets `
  --input .github/rulesets/main-protection.json
```

或网页操作：**Settings → Rules → New ruleset → Import a ruleset**，选择该文件。
审核人数默认 `0` 便于单人维护者自助合并；多人协作时可将 `required_approving_review_count` 改为 `1`。

### 2.2 备选：经典分支保护

**Settings → Branches → Add branch protection rule**（`main`）：
勾选 **Require a pull request before merging**、**Require status checks to pass before merging**（选中 **`Gate`**，需先在默认分支成功运行一次才会出现）、**Require branches to be up to date before merging**、**Do not allow bypassing the above settings**。

验证是否生效：

```powershell
gh api repos/TreatTrick/KotobaSenpai/rulesets --jq '.[].name'
gh pr checks <PR编号>     # 应看到 Gate 为 required
```

### 发布流水线 Secrets

`.github/workflows/release.yml` 与 `.github/workflows/release-assets.yml` 使用以下仓库 Secrets：

- `UPDATE_SIGNING_PRIVATE_KEY_PEM`（tag 正式发版及资源发布必需）：离线生成的 ECDSA P-256 私钥 PEM（对应 `UpdateTrustPolicy.Production` 中嵌入的公钥），用于生成安装包 `.exe.sig` 及资源目录 `catalog.json.sig` 分离签名（后者额外拼接 `kotobasenpai-asset-catalog-v1\n` 域分离前缀）。
- `ASSETS_REPO_PAT`（资源发布到 `github` 或 `both` 必需）：仅对独立资源仓库 `TreatTrick/KotobaSenpai-Assets` 具备 `contents: write` 权限的 Fine-grained PAT，供 `scripts/Publish-Assets.ps1` 上传 Release 归档与签名目录。
- `MODELSCOPE_SDK_TOKEN`（资源发布到 `modelscope` 或 `both` 必需）：ModelScope SDK Token，脚本会通过登录接口换取临时 Git 令牌并在 GitHub Actions 中自动 mask，绝不写入 `.git/config`。
- `AUTHENTICODE_PFX_BASE64` 与 `AUTHENTICODE_PFX_PASSWORD`（可选）：Authenticode 代码签名证书（Base64 编码的 `.pfx` 与密码）。

## 3. 失败排查

- **测试失败**：下载对应 Job 的 `test-results-<Suite>` 工件（含 TRX）。
- **`Test / Platform.Windows (assets)` 失败或报零跳过校验错误**：确认 `Prepare-*.ps1` 均成功下载/校验资产，并查看 `test-results-Platform.Windows-assets` 中的 `integration-assets.trx`。
- **卡住不退出**：超时会把挂起进程的调用栈写入 `TestResults` 工件（`--blame-hang-timeout 10m`）。
- **`Agent CLI contract` 失败**：多半是 `AgentApiContract` 版本号/命令表被改动，或 `PublishAgentCli` 拷贝目标失效；可在发布后运行 `./tests/Check-AgentCli.ps1 -PublishDirectory ./artifacts/publish` 复现。
- **`Website` 失败**：在 `website/` 目录运行 `pnpm install --frozen-lockfile`、`pnpm check`、`pnpm test`、`pnpm build` 复现。
- **`Desktop acceptance` 红**：下载 `previews/*.png` 区分「无人值守 runner 未授予前台锁」与真实渲染/交互回归。

