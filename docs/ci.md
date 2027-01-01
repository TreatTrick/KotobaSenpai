# CI 与发布运维指南

门禁流水线定义在 `.github/workflows/ci.yml`（仅在针对 `main` 的 PR 上自动触发，也支持 `workflow_dispatch` 手动触发；不会在普通分支 `push` 上自动触发，且不设路径过滤）。`Gate` 汇总 .NET 构建、单元测试、含资产集成测试、发布 CLI 契约以及 `Website` 静态站点检查（`pnpm check`、`pnpm test`、`pnpm build`）。发布流水线定义在 `.github/workflows/release.yml`（推送 `v*` 标签或手动 `workflow_dispatch` 时触发，自动完成全量含资产测试、构建签名与 GitHub Release 草稿发布）。本文件仅保留无法由工作流或测试自动检查的离线资产、仓库保护配置与排障步骤。

## 1. 离线词典与安装包资产

`scripts/Prepare-UniDic.ps1` prepares the original pinned archive under
`src/KotobaSenpai.App/Assets/UniDic/` and verifies the SHA-256 recorded in
`UniDicAssets.cs`. The large ZIP is excluded from Git. CI prepares it before
running asset-backed integration tests and publishing. Normal builds and unit tests can run without it.

`scripts/Prepare-Jmdict.ps1` reuses or builds `jmdict.db` under
`src/KotobaSenpai.App/Assets/Dictionary/`. Git ignores the database. When no
`-DatabasePath` or `-SourcePath` is passed, `JmdictIndexBuilder` downloads the
pinned `jmdict-simplified` release archive (`3.6.2+20261221203755`) and verifies
its SHA-256 digest before indexing.

`scripts/Prepare-PitchAccent.ps1` prepares the Kanjium `pitch-accent.db` in the
same directory. The builder verifies the pinned source download. A local
`-SourcePath` can supply `accents.txt`, and `-DatabasePath` can import an
existing index. Publishing includes the index and Kanjium attribution and
license files in the application root.

`scripts/Prepare-MeikiOcr.ps1` downloads the pinned meikiocr detection and
horizontal recognition ONNX models (LGPL-3.0, immutable Hugging Face revisions
and SHA-256 digests in the script) into `src/KotobaSenpai.Platform.Windows/Models/`.
Git ignores both files. `Build-Installer.ps1` and the `Test / Platform.Windows (assets)`
CI job run it automatically.

`scripts/Prepare-PpOcrV5.ps1` downloads the pinned PP-OCRv5 fallback model and
character table (Apache-2.0, fixed revision and SHA-256 in the script) into the
OCR `Models/` directory and cross-checks the character table against the model's
own `inference.yml`, so a model/vocabulary mismatch fails the build instead of
producing mojibake. Git ignores both files. `Build-Installer.ps1` runs it before
publishing, and the model-based OCR tests exercise the fallback when the assets
are present.

`scripts/Prepare-PitchAccentModel.ps1` stages and verifies the optional Layer 5
neural pitch-accent fallback model (`pitch-accent.onnx`, `vocab.json`, and
`model_config.json`) under `src/KotobaSenpai.Platform.Windows/Models/pitch-accent/`.
`Build-Installer.ps1` calls it with `-Optional` when `-PitchAccentModelDirectory`
is not specified so incomplete/corrupt staged files fail loudly while absent
optional assets emit a warning.

`scripts/Prepare-VoicevoxNemo.ps1` downloads or imports the pinned offline
VOICEVOX Nemo TTS assets (`voicevox_core.dll` `0.17.2`,
`voicevox_onnxruntime.dll` `1.23.2`, `open_jtalk_dic_utf_8-1.11`, and `n0.vvm`
`0.18.0`) under `src/KotobaSenpai.Platform.Windows/Models/tts/` and verifies
their SHA-256 digests. Git ignores all binary files in that directory (keeping
`README.md`). `Build-Installer.ps1` bundles them directly into the installer and
verifies they exist in the published application.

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

The self-contained Windows installer includes the offline dictionary assets, the OCR models,
and the .NET runtime:

```powershell
./scripts/Build-Installer.ps1 -UniDicArchive C:\Assets\unidic-3.1.0.zip -JmdictDatabase C:\Assets\jmdict.db -PitchAccentDatabase C:\Assets\pitch-accent.db
```

All dictionary and PP-OCRv5 parameters are optional. The installer script prepares missing assets
before publishing and verifies that the dictionaries and the fallback assets exist in the publish
directory. For direct `dotnet publish`, run all preparation scripts first. The installed
application uses local dictionary files, while AI requests use the configured
provider connection.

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

`.github/workflows/release.yml` 使用以下仓库 Secrets：

- `UPDATE_SIGNING_PRIVATE_KEY_PEM`（tag 正式发版必需）：离线生成的 ECDSA P-256 私钥 PEM（对应 `UpdateTrustPolicy.Production` 中嵌入的公钥），用于生成 `.exe.sig` 分离签名。
- `AUTHENTICODE_PFX_BASE64` 与 `AUTHENTICODE_PFX_PASSWORD`（可选）：Authenticode 代码签名证书（Base64 编码的 `.pfx` 与密码）。

## 3. 失败排查

- **测试失败**：下载对应 Job 的 `test-results-<Suite>` 工件（含 TRX）。
- **`Test / Platform.Windows (assets)` 失败或报零跳过校验错误**：确认 `Prepare-*.ps1` 均成功下载/校验资产，并查看 `test-results-Platform.Windows-assets` 中的 `integration-assets.trx`。
- **卡住不退出**：超时会把挂起进程的调用栈写入 `TestResults` 工件（`--blame-hang-timeout 10m`）。
- **`Agent CLI contract` 失败**：多半是 `AgentApiContract` 版本号/命令表被改动，或 `PublishAgentCli` 拷贝目标失效；可在发布后运行 `./tests/Check-AgentCli.ps1 -PublishDirectory ./artifacts/publish` 复现。
- **`Website` 失败**：在 `website/` 目录运行 `pnpm install --frozen-lockfile`、`pnpm check`、`pnpm test`、`pnpm build` 复现。
- **`Desktop acceptance` 红**：下载 `previews/*.png` 区分「无人值守 runner 未授予前台锁」与真实渲染/交互回归。

