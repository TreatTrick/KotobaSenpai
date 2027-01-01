# meikiocr 模型

本目录存放 meikiocr 本地 ONNX 模型，**不入 git**（见根 `.gitignore`），发布时通过 `scripts/Build-AssetPackages.ps1` 单独打包为 `ocr-meiki-detect`、`ocr-meiki-rec` 与 `ocr-ppocrv5` 三个独立上游资源包（精简安装包不包含这些模型）。详见 [`docs/asset-packages.md`](../../../docs/asset-packages.md)。

第一阶段需要 2 个模型（来源 `rtr46/meiki`，LGPL-3.0，见仓库根 `THIRD-PARTY-NOTICES`）：

| 模型 | 文件 | 用途 |
|---|---|---|
| 文本检测 | `meiki.text.detect.v0.1.960x544.onnx`（14.5MB） | 定位文本框 |
| 横排识别 | `meiki.text.rec.v0.960x32.onnx`（18.6MB） | 识别横排字符 |

通过固定版本脚本下载并校验 SHA-256（CI 的 `Test / Platform.Windows (assets)` Job 与 `.github/workflows/release-assets.yml` 会自动执行）：

```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\Prepare-MeikiOcr.ps1
```

第二阶段（竖排）另需 `meiki.text.rec.v0.vertical.32x480.onnx`。

## 可选：PP-OCRv5 兜底识别

当以下**两个**文件同时位于本目录时，引擎会额外启用 `PP-OCRv5` 整行序列兜底识别，用于修正 `meiki.text.rec` 在形近字上把握不足的横排行；缺少任一个文件时只在启动日志记录一条信息并跳过兜底，不影响主识别管线，也不影响无模型 CI：

| 资产 | 文件 | 用途 |
|---|---|---|
| PP-OCRv5 识别模型 | `ppocrv5_mobile_rec.onnx`（16.5MB） | 48px 输入高度的整行 CTC 识别 |
| 字符表 | `ppocrv5_dict.txt`（UTF-8，逐行一个字符） | 将 CTC 索引映射为字符，必须与模型词表顺序一致 |

- 来源：`PaddlePaddle/PP-OCRv5_mobile_rec_onnx`（Hugging Face）固定 revision `ed152b8b495f84de93cda5709d768548a9127622` 的 `inference.onnx`；字符表取自 `PaddlePaddle/PaddleOCR` 固定 commit `5cf92330404ea5860077b488557bdce2268e980e` 的 `ppocr/utils/dict/ppocrv5_dict.txt`。
- 许可：Apache License 2.0，声明与 SHA-256 见仓库根 `THIRD-PARTY-NOTICES`。
- 两个文件必须配套：字符表顺序与模型输出词表不一致会直接导致乱码。`scripts/Prepare-PpOcrV5.ps1` 会下载模型自带的 `inference.yml`，把其中的 `character_dict` 与字符表逐项比对，不一致时直接失败，避免模型与词表版本错配。

### 准备与校验

```powershell
# 下载固定版本并校验 SHA-256（用于本地开发/测试或构建 ocr-ppocrv5 资源包）
powershell -ExecutionPolicy Bypass -File .\scripts\Prepare-PpOcrV5.ps1
```

离线环境可用已校验过的本地文件：

```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\Prepare-PpOcrV5.ps1 -ModelPath D:\assets\ppocrv5_mobile_rec.onnx -DictionaryPath D:\assets\ppocrv5_dict.txt
```

`scripts/Build-AssetPackages.ps1` 会将这两个资产单独打包为 `ocr-ppocrv5` 资源包；精简安装包不包含这些文件。

开发/测试时也可用环境变量 `KOTOBA_MEIKIOCR_MODEL_DIR` 指向含上述文件的目录（引擎优先读取该变量，可选资产也从同一目录解析）。
