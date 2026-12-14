## MODIFIED Requirements

### Requirement: 像素差异变化检测
系统 SHALL 以可配置的间隔（默认 300ms）从当前选中 HWND 的 WGC 会话读取识别区域，并与上一次触发 OCR 的可比较样本进行像素级差异比较，使低于阈值的小变化能够累计。当差异超过阈值时，系统 SHALL 触发 OCR 文本稳定确认，并在 `onChange` 正常返回后将比较基线同步为本次稳定确认阶段最终采纳的已识别帧（当该帧序号较调用前前进且句柄、裁剪区域、客户区尺寸、帧尺寸及捕获代次均与当前目标一致时），避免稳定文本结束后因保留打字前旧基线而在下一轮轮询再次触发重复 OCR。差异采样和后续 OCR SHALL 使用同一目标的 WGC 画面，不依赖桌面屏幕拷贝，也 SHALL NOT 被 WGC 到帧事件直接驱动。遮挡和失去前台焦点 SHALL NOT 暂停检测；目标隐藏、最小化、关闭或捕获不可用时 SHALL 暂停提供有效样本，失败后按当前轮询间隔有限重试，不执行无界内部重试。

#### Scenario: 无变化时不触发识别
- **WHEN** 连续两份可比较样本的像素差异低于阈值
- **THEN** 系统 SHALL 不启动新的 OCR 确认；已经开始的文字稳定确认 SHALL 继续按自己的采样间隔执行

#### Scenario: 有变化时触发 OCR 确认
- **WHEN** 连续两份可比较样本的像素差异超过阈值
- **THEN** 系统 SHALL 从同一目标会话读取当前有效区域画面执行 OCR，并将 OCR 结果与上一次已识别的文本进行对比

#### Scenario: OCR 确认文本未变化时跳过
- **WHEN** 像素差异超阈值但 OCR 文本结果与上次完全相同
- **THEN** 系统 SHALL 不触发 LLM 分析和 overlay 更新，保持当前状态

#### Scenario: OCR 确认文本已变化时启动识别
- **WHEN** 像素差异超阈值且 OCR 文本结果与上次不同
- **THEN** 系统 SHALL 启动新一轮识别流程（全变或增量，取决于文本关系）；合并遮挡比例超过客户区面积的 30% 时只更新保存的会话，不显示浮层，30% 及以下仍可显示

#### Scenario: Post-stabilization baseline sync prevents redundant OCR cycle
- **WHEN** pixel difference exceeds threshold, `onChange` runs OCR stabilization to a final settled frame, and returns normally with an updated compatible `LatestRecognizedFrame`
- **THEN** `AutoRecognitionController` advances `_baseline` to that post-stabilization frame so the next poll against the unchanged settled screen does not re-trigger OCR

#### Scenario: Cancelled, failed, or incompatible confirmation does not overwrite baseline
- **WHEN** `onChange` is cancelled, throws, is stopped while awaiting, or yields a frame whose handle, resolved crop, client size, frame size, or capture generation no longer matches the active poll target
- **THEN** `AutoRecognitionController` leaves the post-stabilization sync unapplied (or clears the invalid baseline as appropriate) without writing an incompatible frame into `_baseline`

#### Scenario: 目标窗口不可用时暂停检测
- **WHEN** 目标窗口被隐藏、最小化或关闭，或当前 WGC 会话不能提供有效样本
- **THEN** 系统 SHALL 不对不可用缓存执行 OCR，目标与捕获恢复可用后重新建立比较基线；关闭后的旧目标不得自动替换为其他 HWND

#### Scenario: 遮挡期间继续检测
- **WHEN** 已启用自动识别且目标被部分或完全遮挡，但仍可捕获并继续产生画面
- **THEN** 系统 SHALL 继续读取该目标区域、比较像素并按文本变化运行识别，遮挡物自身的变化不进入样本

#### Scenario: Captured pixels remain static
- **WHEN** 当前代次有效但目标没有产生变化，或反复返回相同像素
- **THEN** 系统 SHALL 按无变化处理，不强制运行 OCR 或 LLM，也不将重复像素报告为捕获失败

### Requirement: Confirm stable OCR text before cloud analysis

Manual recognition, automatic recognition, and resume SHALL confirm locally recognized text for at least 350 ms before submitting the confirmed snapshot for phrase analysis. Local confirmation SHALL sample at 100 ms intervals, restart the confirmation window whenever text changes, and retain the latest sample geometry. Pixel differences SHALL NOT gate samples within confirmation (any frame-level micro-jitter caching lives inside the recognizer and never prevents final text confirmation). Background-only changes SHALL NOT restart the text confirmation window. Existing annotations SHALL remain during automatic confirmation. Continuously changing text SHALL wait until stable or cancelled, without a timeout that forces a partial sentence to the provider.

#### Scenario: Typewriter text becomes complete
- **WHEN** OCR first returns a partial line and subsequent samples return its completed text
- **THEN** only the completed snapshot that remains unchanged for 350 ms at 100 ms sampling intervals is submitted for analysis

#### Scenario: Pause while confirming text
- **WHEN** the user stops, hides, or disables automatic recognition during automatic confirmation
- **THEN** confirmation is cancelled and its partial text cannot trigger a model request
