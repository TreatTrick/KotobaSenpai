# CI 与发布运维指南

门禁流水线定义在 `.github/workflows/ci.yml`。本文件仅保留无法由工作流或测试自动检查的离线资产、仓库保护配置与排障步骤。

## 1. 离线词典与安装包资产

`scripts/Prepare-UniDic.ps1` prepares the original pinned archive under
`src/KotobaSenpai.App/Assets/UniDic/` and verifies the SHA-256 recorded in
`UniDicAssets.cs`. The large ZIP is excluded from Git. CI prepares it before
publishing. Normal builds and fixture-based tests can run without it.

`scripts/Prepare-Jmdict.ps1` reuses or builds `jmdict.db` under
`src/KotobaSenpai.App/Assets/Dictionary/`. Git ignores the database. The
preparation script can build it from the English JMdict data, and publishing
places it in the application root.

`scripts/Prepare-PitchAccent.ps1` prepares the Kanjium `pitch-accent.db` in the
same directory. The builder verifies the pinned source download. A local
`-SourcePath` can supply `accents.txt`, and `-DatabasePath` can import an
existing index. Publishing includes the index and Kanjium attribution and
license files in the application root.

`scripts/Prepare-PpOcrV5.ps1` downloads the pinned PP-OCRv5 fallback model and
character table (Apache-2.0, fixed revision and SHA-256 in the script) into the
OCR `Models/` directory and cross-checks the character table against the model's
own `inference.yml`, so a model/vocabulary mismatch fails the build instead of
producing mojibake. Git ignores both files. `Build-Installer.ps1` runs it before
publishing, and the model-based OCR tests exercise the fallback when the assets
are present.

All preparation scripts accept existing local assets:

```powershell
./scripts/Prepare-UniDic.ps1 -ArchivePath C:\Assets\unidic-3.1.0.zip
./scripts/Prepare-Jmdict.ps1 -DatabasePath C:\Assets\jmdict.db
./scripts/Prepare-PitchAccent.ps1 -DatabasePath C:\Assets\pitch-accent.db
./scripts/Prepare-PpOcrV5.ps1 -ModelPath C:\Assets\ppocrv5_mobile_rec.onnx -DictionaryPath C:\Assets\ppocrv5_dict.txt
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

## 3. 失败排查

- **测试失败**：下载对应 Job 的 `test-results-<Suite>` 工件（含 TRX）。
- **卡住不退出**：超时会把挂起进程的调用栈写入 `TestResults` 工件（`--blame-hang-timeout 10m`）。
- **`Agent CLI contract` 失败**：多半是 `AgentApiContract` 版本号/命令表被改动，或 `PublishAgentCli` 拷贝目标失效；可在发布后运行 `./tests/Check-AgentCli.ps1 -PublishDirectory ./artifacts/publish` 复现。
- **`Desktop acceptance` 红**：下载 `previews/*.png` 区分「无人值守 runner 未授予前台锁」与真实渲染/交互回归。

## 4. 维护约定

- 断言里不要读取**全局桌面状态**（前台窗口、焦点、其他进程窗口）；这类断言会随宿主环境产生假红。
- 新增第三方包时确认 `THIRD-PARTY-NOTICES` 与之一致（当前缺 WPF-UI、CommunityToolkit.Mvvm、Microsoft.Data.Sqlite、SQLitePCLRaw、FluentIcons 的署名）。
