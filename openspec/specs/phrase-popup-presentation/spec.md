# phrase-popup-presentation

## Purpose

规范 Windows 平台短语详情弹窗的声明式布局、只读 ViewModel 绑定、内容切换与文案解析，并确保尺寸定位及原生窗口交互保持一致。
## Requirements
### Requirement: 声明式弹窗展示

弹窗 SHALL 在编译后的 WPF XAML 中声明窗口外观、内容布局、共享样式、可选区块可见性和成员词条模板。C# 显示方法 SHALL 提供展示数据并执行窗口行为，不再构造标题、详情区块或成员词控件树。外观 SHALL 与主窗口的 Windows 11 Fluent 风格一致：突出词头，以较小的右上角圆圈数字标注已知单词音调；下方以带橙色下划线的小卡片展示“平假名  |  罗马音”，竖线两侧各保留两个空格。词性卡片 SHALL 省略“词性”标签并使用淡蓝色下划线；音调卡片 SHALL 显示本地化标签与高低音序列、使用红色下划线并省略方括号数字。释义、用法与语法、成员词 SHALL 以带标题的卡片分组。

弹窗 SHALL 使用宿主应用的动态 Fluent 主题画刷，以不透明基础底色叠加主窗口同名表面层；已打开的弹窗背景与文字 SHALL 随深浅主题切换更新。无宿主主题资源时 SHALL 使用独立的默认配色，不得依赖 App 或 WPF-UI 程序集。

顶部与成员词的元信息卡片 SHALL 按读音（平假名与罗马音）、音调、词性的顺序在同一行排列，并对齐下划线；仅当当前行宽度不足时换行，缺失的卡片不占布局空间。

#### Scenario: 维护弹窗外观

- **WHEN** 贡献者调整标题字体、区块间距或成员词颜色
- **THEN** 对应展示由弹窗的 XAML 资源或模板定义，无需修改 C# 控件工厂

#### Scenario: 独立于 App 资源加载

- **WHEN** 未提供 App 专用资源字典，直接构造 Platform 弹窗
- **THEN** 编译后的 XAML 能够加载，所有必要展示资源均可用，且无需 Platform 引用 App

### Requirement: 只读 ViewModel 直接绑定

弹窗 SHALL 使用轻量、只读的 `PhrasePopupViewModel` 作为 XAML 的 `DataContext`。ViewModel SHALL 负责三种展示模式的字段、格式化文案、可选区块状态和有序成员词列表；其属性及成员条目 SHALL 在构建完成后保持只读。弹窗 SHALL NOT 额外引入 `PhrasePopupContent` 及仅转发展示属性的包装层。当前按次整体替换模式 SHALL NOT 要求逐字段通知、可观察集合、命令或新增 MVVM 包。

ViewModel SHALL 独立于 WPF 控件和原生窗口，不持有或操作 `Window`、`FrameworkElement`、`UIElement`、`Brush`、HWND 或窗口几何。实际布局测量、DPI 与原生窗口操作 SHALL 由视图侧负责。

#### Scenario: 独立构建并验证展示逻辑

- **WHEN** 为短语组、单词释义或无释义输入构建 `PhrasePopupViewModel`
- **THEN** 无需创建 WPF 窗口即可检查该实例的模式、字段、格式化文案、可选区块状态和成员顺序

#### Scenario: 绑定只读展示实例

- **WHEN** 显示方法构建本次 `PhrasePopupViewModel` 并赋给窗口的 `DataContext`
- **THEN** XAML 直接绑定该实例的只读属性，无需额外内容包装层或逐字段变更通知

### Requirement: 保留现有三种内容模式
弹窗 SHALL 保留现有公开构造函数、显示方法，以及短语组、单词释义和无释义单词三种模式。短语显示方法 SHALL 支持接收来自原始分词片段的读音。词头、读音、罗马音和圆圈音调标记 SHALL 分别提供展示字段。罗马音 SHALL 从假名读音本地生成，并处理促音、拗音、长音与拨音；缺少读音时 SHALL NOT 显示空分隔符。音调数字和有序高低音序列 SHALL 从本地结构化音调数据生成：当存在整词 `SpanPitch` 时，右上角圆圈数字 SHALL 使用第一候选位置，音调卡片 SHALL 按来源顺序展示全部合法候选的高低音序列（多候选以 ` / ` 分隔）；当不存在 `SpanPitch` 但存在单 token 单词参考（`WordPitch`）时，弹窗 SHALL 保持标注单词来源词形与读音且不生成整词圆圈数字；未知音调 SHALL 保留本地化回退，且 SHALL NOT 生成圆圈数字或重复音调标签。

#### Scenario: 显示短语组详情
- **WHEN** `ShowResult` 接收到标题、释义、语法、源读音和有序成员词释义
- **THEN** 弹窗显示标题、“平假名 | 罗马音”读音、非空释义和语法区块，以及按输入顺序排列的成员词区块；短语头部不显示音调数字、词性或音调卡片
- **AND** 成员词区块前显示细分隔线；每个成员词以独立卡片显示词头、已知音调的圆圈数字、可选读音与罗马音、带下划线的词性及音调卡片和可选释义

#### Scenario: 隐藏缺失的短语组内容
- **WHEN** 短语组的释义或语法为空，且没有成员词
- **THEN** 对应区块及其标题、成员词分隔线均不占据布局空间

#### Scenario: 显示有释义的单词
- **WHEN** `ShowWordMeaning` 接收到单词释义
- **THEN** 弹窗先以主标题显示词头和已知音调的右上角圆圈数字，下方按读音、音调、词性的顺序显示可自动换行的下划线卡片，再显示释义卡片、用法与语法卡片

#### Scenario: 显示命中整词多候选音调的单词
- **WHEN** `ShowWordMeaning` 接收到带有整词 `SpanPitch([0, 3])` 的单词（例如 `頭 / こうべ`）
- **THEN** 词头右上角显示主型别圆圈数字 `⓪`，音调卡片同时展示两个候选的高低音序列（如 `LHH / LHH↓`），不丢弃次候选

#### Scenario: 仅有单 token 单词参考时不伪造整词圆圈数字
- **WHEN** `ShowWordMeaning` 接收到 `頭を垂れる`（无整词 `SpanPitch`，仅有单 token `WordPitch` 指向 `頭（こうべ）` 的 `[0, 3]`）
- **THEN** 词头右上角不显示整组圆圈数字，音调卡片标注 UniDic 单词参考 `頭（こうべ）` 及其全部候选

#### Scenario: 显示无释义的单词
- **WHEN** `ShowWordWithoutMeaning` 接收到单词
- **THEN** 弹窗显示词头与读音标题、已知或未知音调以及现有无释义提示，不显示释义、语法或成员词区块

### Requirement: 复用时完整替换内容

每次显示调用 SHALL 根据本次输入创建新的、完整的 `PhrasePopupViewModel`，并在测量和定位弹窗前，通过一次 `DataContext` 赋值整体替换绑定源。新输入中缺失的字段和成员条目 SHALL NOT 残留上一次调用的可见内容。隐藏后的弹窗 SHALL 仍可通过现有显示方法复用。

#### Scenario: 在内容模式间切换

- **WHEN** 同一个弹窗先显示内容完整的短语组，再显示单词释义，最后显示无释义回退
- **THEN** 每次显示绑定新的 ViewModel 实例，仅包含当前模式的内容，不残留旧区块标题、成员条目或字段值，先前实例的只读内容保持不变

#### Scenario: 隐藏后再次显示

- **WHEN** 调用 `HidePopup` 后，后续显示方法提供了新内容
- **THEN** 现有弹窗实例能够显示新内容，无需新增公共生命周期接口或修改调用方

### Requirement: 保留 Platform 层接口处的文案解析

ViewModel 构建逻辑 SHALL 通过注入的 `IStringLocalizer` 解析音调、释义、用法与语法、成员词标题及音调未知和无释义文本；词性直接展示已有词性内容，不额外添加标签。未提供本地化器时使用英文回退。短语与单词模式 SHALL 使用一致的本地化区块标题。XAML SHALL 将这些字符串作为 ViewModel 属性绑定。

#### Scenario: 为一次显示调用解析文案

- **WHEN** 显示调用提供了本地化器
- **THEN** 本地化字段使用现有资源键和本次调用返回的值，音调数字与高低音序列分开呈现

#### Scenario: 未提供本地化器时显示

- **WHEN** 显示调用未提供本地化器
- **THEN** 弹窗显示现有英文回退标题和提示，XAML 加载不会失败

### Requirement: 根据当前绑定内容确定尺寸和位置

弹窗 SHALL 在计算期望窗口尺寸前测量新绑定内容，包括已生成的成员词条目。弹窗 SHALL NOT 将宽高限制为 360 DIP；尺寸 SHALL 随内容展开。正文使用适合阅读的默认列宽，较长词头可使窗口进一步加宽；窗口仅受所选显示器可用工作区约束，超出时换行或滚动。尺寸测量 SHALL 包含实际内边距与描边，并在显示器 DPI 改变时重新计算可用 DIP 空间。最终物理像素位置 SHALL 保留负坐标显示器和靠近底部边缘时改放锚点上方的回退。

#### Scenario: 短内容切换为长内容后再切回

- **WHEN** 同一个弹窗依次显示短内容、包含多个成员词的长内容，再次显示短内容
- **THEN** 每次尺寸计算均使用当前内容，不使用过期绑定或模板；内容可超过旧版宽高限制，且切换后滚动位置回到顶部

#### Scenario: 较长词头超过默认阅读列宽

- **WHEN** 词头的自然宽度大于正文默认列宽
- **THEN** 弹窗可继续加宽，直至所选显示器工作区边界，而不是将默认列宽当成固定上限

#### Scenario: 在显示器边缘或 DPI 变化后定位

- **WHEN** 锚点靠近所选显示器底部或右侧边缘，或弹窗移动到不同 DPI 的显示器
- **THEN** 现有物理像素定位与有限次 DPI 重试使弹窗保持在该显示器工作区内，必要时放到锚点上方

### Requirement: 鼠标停留与弹窗交互

弹窗 SHALL 保持非全局置顶、不可激活的工具窗口行为，并拦截其可见区域内的鼠标输入，不向下方窗口透传；点击 SHALL NOT 丢失或抢占焦点。标注覆盖层本身 SHALL 继续鼠标穿透。弹窗 SHALL 归属标注覆盖层，以保持正确的窗口层级及关闭生命周期。覆盖层和弹窗的 HWND SHALL 在窗口源初始化后向 `OverlayWindowRegistry` 登记，并在关闭时使用原始 HWND 注销。

弹窗打开且鼠标尚未进入时，鼠标位于原悬停词区、保持静止或接近弹窗边缘 SHALL 保持显示；离开原词区并远离弹窗 SHALL 隐藏。进入弹窗后（包括弹出时鼠标已在内部），鼠标只有离开弹窗最近边缘超过 10 DIP 才隐藏；物理像素阈值 SHALL 按弹窗当前原生 DPI 换算，包括角落距离。保留弹窗的判断 SHALL 优先于下方其他词或短语的命中，不重建内容或重置滚动位置。内容替换、隐藏、目标几何或会话变更 SHALL 重置停留状态。

内容纵向超过显示器工作区时 SHALL 显示内部垂直滚动条，支持滚轮与滚动条操作；滚轮 SHALL 在不激活弹窗的情况下滚动内容，且在滚动边界处也不得向下方窗口透传。短内容 SHALL 不显示多余滚动条；切换内容 SHALL 回到顶部。

#### Scenario: 在目标窗口上方显示

- **WHEN** 现有覆盖层渲染器显示弹窗
- **THEN** 弹窗不抢占焦点、不出现在任务栏中，鼠标输入由弹窗接收，下方窗口不响应这些输入

#### Scenario: 从词区移入弹窗

- **WHEN** 鼠标离开单词或短语的原词区，并穿过间隙向弹窗移动
- **THEN** 弹窗保持显示和当前内容；进入后允许操作，沿最近边缘外移不超过 10 DIP 仍保持显示
- **AND** 鼠标首次进入前离开原词区并远离弹窗，或进入后离开超过 10 DIP 时，弹窗隐藏
- **AND** 退出距离触发隐藏后若鼠标仍在原词区，不立即重开；离开原词区后再次进入才重新触发

#### Scenario: 弹出时鼠标已在内部

- **WHEN** 弹窗因内容较长或屏幕边缘定位而覆盖当前鼠标位置
- **THEN** 立即使用进入后的退出距离规则，不因鼠标离开原词区而隐藏；下方其他词不得替换当前内容

#### Scenario: 滚动长内容

- **WHEN** 内容纵向超出当前显示器工作区，鼠标位于弹窗内并滚动滚轮
- **THEN** 显示垂直滚动条并滚动弹窗内容，不激活弹窗或滚动下方窗口，悬停检测保留当前滚动位置

#### Scenario: 登记并关闭弹窗

- **WHEN** 弹窗的原生窗口源完成初始化，随后窗口被关闭
- **THEN** 其 HWND 通过现有辅助窗口注册表登记，并在关闭后注销

### Requirement: 在现有弹窗中展开整句内容

整句翻译开关开启时，弹窗 SHALL 在最上方第一行提供译文按钮，放在词头、读音、词义、语法和成员词之前。折叠时只显示按钮，展开时在按钮下方显示原文、AI 参考译文或提示，现有查词内容排在后面。关闭时 SHALL 立即隐藏按钮与展开区，不留空白占位。内容数据 SHALL 保持只读，显示开关和展开状态由视图管理。鼠标持续停留期间 SHALL 保持当前内容，不反复替换绑定源。新增文案 SHALL 使用现有本地化机制，未提供本地化器时使用英文回退。模型译文 SHALL 按普通文字显示。

#### Scenario: 保留查词内容
- **WHEN** 用户在单词或短语详情中展开整句译文
- **THEN** 整句内容在顶部按钮下方展开，原有词头、读音、词义、语法和成员词继续显示在其后

#### Scenario: 查词内容很长也能找到入口
- **WHEN** 弹窗有较长的语法解释或多个成员词
- **THEN** 初次打开时顶部译文按钮可见，不需要滚到词义或成员词末尾才能找到

#### Scenario: 无译文时展示提示
- **WHEN** 当前句段没有有效译文，用户点击展开
- **THEN** 显示当前原文（如有）和本地化提示，不出现空白译文卡片或上一条译文

#### Scenario: 设置关闭后保留普通查词
- **WHEN** 用户关闭整句翻译，然后查看词语或短语
- **THEN** 不显示译文按钮与内容区，词头、读音、词义和语法正常显示，顶部不留译文占位

#### Scenario: 再次开启但当前没有生成译文
- **WHEN** 当前内容来自关闭状态的分析，用户开启后点击顶部按钮
- **THEN** 显示“下次识别时生成整句译文”的本地化提示，不额外请求模型

### Requirement: 展开收起遵守现有弹窗交互

弹窗 SHALL 在展开和收起后重新测量内容并定位，继续遵守当前显示器工作区、DPI、换行和内部滚动规则。操作 SHALL 不激活弹窗、不向游戏透传点击或滚轮。展开后 SHALL 更新鼠标停留判断，保留原有进入弹窗与离开超过 10 DIP 的规则。

#### Scenario: 靠近屏幕底部展开长译文
- **WHEN** 用户在屏幕底部附近展开较长的原文和译文
- **THEN** 弹窗重新定位到可用区域，必要时放在锚点上方并显示内部滚动条，内容不被屏幕裁掉

#### Scenario: 按钮点击不影响游戏
- **WHEN** 用户点击展开、收起或滚动译文
- **THEN** 游戏不收到这些鼠标输入，弹窗不抢焦点，也不会因尺寸变化立即消失

### Requirement: 详情弹窗使用普通样式且不启用 FluentLight

PhraseOverlay 详情弹窗（当前代码中的 `PhrasePopup`）及其中的按钮、原文区和译文区 SHALL 使用普通样式，不启用 FluentLight 光效，不创建灯光宿主或设置灯光类型。此要求是用户对该弹窗指定的例外。弹窗 SHALL 沿用项目字体、主题配色和实际圆角，支持普通悬停、按下和键盘焦点反馈，保持 Windows 层不引用应用层，并保留无应用资源时的独立加载能力。

#### Scenario: 鼠标经过弹窗和译文按钮
- **WHEN** 鼠标移入详情弹窗、顶部译文按钮或展开内容
- **THEN** 不出现 FluentLight 光效，按钮只呈现普通交互反馈，原有不抢焦点行为继续有效

#### Scenario: 独立加载窗口
- **WHEN** 测试直接创建没有应用资源的详情弹窗
- **THEN** 窗口仍能加载并显示默认样式，Windows 层不需要引用应用层程序集

### Requirement: Refresh open hover popup in-place on layout-preserving session updates
When `OverlayWindow.RenderCurrent` receives a new `WordOverlaySession` whose word list has identical count, word surfaces, and screen bounding rectangles as the currently rendered session (such as progressive per-segment completion arriving while the user is already hovering), the overlay SHALL update `OverlayHoverController` via `UpdateSession(session)` instead of resetting hover state via `StopHover()`. If a hover popup is currently visible for a word or phrase group, `UpdateSession` SHALL re-evaluate the hovered target against the new session and refresh its `DataContext` in-place without hiding or flickering the popup, while preserving full `StopHover()` reset whenever word text or geometry actually changes.

#### Scenario: Progressive analysis completion enriches an already-open popup without dismissing it
- **WHEN** the user opens a hover popup on a word or phrase during progressive publication and a subsequent `WordOverlaySession` with identical word surfaces and screen rectangles arrives carrying newly completed LLM meanings or translations
- **THEN** the popup remains visible without closing/reopening and its displayed content updates in-place to reflect the newly arrived annotations

#### Scenario: Text or layout change still resets hover state
- **WHEN** a new `WordOverlaySession` has different word count, surfaces, or bounding rectangles (e.g., new dialogue line or window resize)
- **THEN** `OverlayWindow` runs the full `StopHover()` and `Start(session)` cycle so stale popups do not linger over changed text

