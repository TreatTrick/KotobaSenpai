# 关于页与应用更新

## 用户怎么使用

1. 点击左侧“关于”。本次运行第一次打开时会自动检查 GitHub 最新正式版，也可以点击“检查更新”。
2. 有新版时，页面显示版本、安装包大小和更新说明。点击“下载更新”后才会下载，可以随时取消。
3. 下载前会先下载并验证独立的分离签名（`.sig`，基于客户端内嵌的 ECDSA P-256 公钥）；下载后会再次验证签名、大小、SHA-256 以及（若配置了证书指纹）Authenticode 签名。通过校验后，点击“更新并重启”。
4. 应用正常停止识别并退出，安装器显示进度，安装成功后自动打开新版。不会自动重启 Windows。

设置、API 配置（API Key 以 Windows DPAPI 按当前用户加密存储）和已安装的模块化资源包（`%LocalAppData%\KotobaSenpai\Packages\`）保存在独立的用户数据目录，升级主程序不会清空它们。网络失败不会影响离线功能与识别。资源包本身的版本管理与独立更新说明见[模块化资源包指南](asset-packages.md)。

从源码或未登记的目录运行时，可以检查和下载，但不允许自动覆盖开发目录。**以管理员身份运行时同样禁用自动静默更新**（防止安装器继承高权限执行，且低权限安装器无法等待高权限父进程退出）。请以普通权限重启应用，或使用“查看发布页”手动安装。

## 签名密钥管理与发布新版本

### 首次生成离线签名密钥

在仓库目录之外生成离线 ECDSA P-256 私钥（脚本会拒绝写入仓库内部）：

```powershell
pwsh -File scripts/New-UpdateSigningKey.ps1 -PrivateKeyOut C:\Keys\kotobasenpai-update.pem
```

将输出的 `keyId` 和 SPKI 公钥 PEM 嵌入 `src/KotobaSenpai.Platform.Windows/Updates/UpdateSignatureVerifier.cs` 的 `UpdateTrustPolicy.Production`（可选：接入 Authenticode 代码签名后同步填入证书 SHA-256 指纹）。该信任根同时用于验证主程序安装包 `.exe.sig` 和资源包目录 `catalog.json.sig`（两者使用不同的域分离前缀，详见[模块化资源包指南](asset-packages.md)）。在嵌入受信任公钥前，客户端按 **fail-closed** 原则拒绝自动安装任何未签名/不可信更新。

### 构建并签名安装包

默认版本保存在仓库根目录的 `Directory.Build.props`。修改其中的三段版本号后打包并签名，例如：

```powershell
pwsh -File scripts/Build-Installer.ps1 -SigningKeyPath C:\Keys\kotobasenpai-update.pem
```

若同时拥有 Authenticode 代码签名证书，可传入 `-AuthenticodeCertificatePath`（及可选 `-AuthenticodeCertificatePassword` / `-AuthenticodeTimestampUrl` / `-SignToolPath`），脚本会在生成 `.sig` 之前先对应用、CLI 与安装包完成 Authenticode 签名。

也可以单独对已构建的版本化安装包补签：

```powershell
pwsh -File scripts/Sign-UpdatePackage.ps1 -InstallerPath artifacts\installer\KotobaSenpai-1.2.0-win-x64-Setup.exe -Version 1.2.0 -PrivateKeyPath C:\Keys\kotobasenpai-update.pem
```

发布 GitHub Release 时需要保持以下信息一致：

| 项目 | 示例 |
| --- | --- |
| 构建版本 | `1.2.0` |
| Release 标签 | `v1.2.0` |
| 应用内更新安装包 | `KotobaSenpai-1.2.0-win-x64-Setup.exe` |
| 分离签名文件 | `KotobaSenpai-1.2.0-win-x64-Setup.exe.sig` |
| 官网下载安装包 | `KotobaSenpai-win-x64-Setup.exe` |
| GitHub 资产摘要 | `digest` 字段为 `sha256:` 加 64 位十六进制摘要 |

发布正式 Release 前，先上传表中的安装包与 `.sig` 分离签名。发布后，从官网验证下载按钮能在未登录 GitHub 的情况下开始下载安装包。应用只检查 `/releases/latest`，不接收草稿和预览版。安装包、分离签名缺失，名字不匹配，签名校验失败或没有有效摘要时，会拒绝安装。

脚本仍生成不带版本号的 `KotobaSenpai-win-x64-Setup.exe` 供网站链接使用。应用内更新使用带版本号的资产，避免下载到与检查结果不一致的版本。

首次提供此功能的版本仍需要用户通过现有安装包安装。后续版本必须继续使用 `scripts/KotobaSenpai.iss`，保留现有 AppId 和更新参数：`/APPUPDATE=1 /UPDATEPID=旧进程ID`。更新模式等待旧进程最多 60 秒；普通安装继续提供原有向导。

## 本地验证

常规测试包含网络替身、取消、下载校验、安装交接、架构方向、本地化和 FluentLight 检查。

```powershell
dotnet test KotobaSenpai.slnx -c Release --filter "Category!=InteractiveDesktop"
dotnet test tests/KotobaSenpai.App.Tests/KotobaSenpai.App.Tests.csproj -c Release --filter "Category=InteractiveDesktop"
pwsh -File tests/Check-AppUpdateInstaller.ps1 -InnoSetupCompiler 'C:\Tools\Inno Setup 7\ISCC.exe'
```

最后一个脚本使用独立 AppId、临时程序和 `artifacts` 下的安装目录，实际检查等待旧进程、安装后只启动一次、保留已有文件，以及超时后安全中止。不会修改真实的 KotobaSenpai 安装目录或用户配置。日志保留在脚本输出的目录。
