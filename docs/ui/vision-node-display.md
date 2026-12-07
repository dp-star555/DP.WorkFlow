# 视觉节点显示（通用 + 专用）

参考 VisionMaster（左图右参、“当前结果”表格、图形显示开关）和 VisionPro（ToolDisplay 选图 + LastRun 记录）的工具界面。视觉节点窗口 = 统一节点窗口（左侧分页 + 右侧主体），视觉部分分成**所有节点共用**和**节点专用**两层。节点作者不写 UI 代码就能得到共用部分；只有交互确实特殊时才加专用部分。

## 布局

| 区域 | 内容 | 共用 / 专用 |
|---|---|---|
| 左侧“参数” | 反射属性页，按 `WorkflowProperty.Category` 分组，`WorkflowPropertyVisibleWhen` 联动显隐 | 共用 |
| 左侧“输出” | 运行状态 + 标准输出成员（下游绑定用的名字） | 共用 |
| 左侧“结果表格” | 一行一个实例，点选在画布上高亮 | 共用（本次新增） |
| 左侧“直方图” | 统计画布当前显示的图像，框选灰度段在图上标出 | 共用 |
| 左侧“ROI 列表” | 有面积范围能力的节点 | 共用（按 `RangeCapability`） |
| 左侧“测量项” | 测量组 | 专用 |
| 右侧画布工具栏 | 运行本节点、加载图像/文件夹、图展示（输入/结果/模板…）、ROI 工具、卡尺布局、掩膜、**显示开关**、自适应 | 共用；卡尺/模板按节点出现 |
| 右侧画布 | 输入图 + 可编辑 ROI；结果图 + 按角色配色的结果图形 | 共用 |
| 画布专用编辑器 | 卡尺、找线/找圆/找矩形拖动、模板制作 | 专用（`IVisionCanvasGizmo`、模板页） |

## 共用部分的规则

- **结果图形**：结果实现 `IVisionDisplayFact`，按 `EVisionDisplayRole`（主结果、参考、测量线、内点、离群点、模型、区域、坐标轴）声明角色、按 `EVisionDisplayTone` 声明 OK/NG，画布统一配色。结果类型不决定颜色。
- **显示开关**：工具栏“眼睛”下拉，按角色和“图上文字”开关，只影响本窗口绘制，不改结果、不写配置。
- **结果表格**：从结果对象反射生成（`VisionResultTable`）。结果里有多实例列表（连通域、匹配、条码、缺陷、检测框…）时取元素最多的列表，一行一个实例，列是元素的标量成员，列名用输出成员的中文显示名；没有列表时列出显示项。行里的几何（`Geometry`）或点（`PointD`）用于点选高亮（品红色），状态栏显示该行说明。最多显示 2000 行，运行事实不截断。
- **直方图**（`VisionHistogram`，图像调试工具）：统计画布当前显示的那张图（输入、结果或手动加载的图），不依赖节点和引擎。范围可选整图 / ROI（有效区域）/ 当前视野；8 位 256 级，16 位分 256 箱但统计量用原始值，彩色给亮度和 R、G、B（亮度公式同 `VisionImage.ToGray8`）。在直方图上拖动框选灰度段，图上用青色标出这段像素（游程超过 40 万时只给数量）；双击或右键取消。画布上移动光标，直方图上的黄线指出该像素的值。只有直方图页可见时才在后台计算；5MP 整图 Gray8 约 7 ms、Bgr24 约 33 ms。
- 新结果类型只要给公开成员加 `[DisplayName]`（或在 `WorkflowVisionOutputNames` 登记），参数页、输出页、结果表格和下游绑定就都有中文名。

## 何时加专用部分

只在通用部分表达不了交互时加：图上拖动的几何参数（卡尺、搜索范围）、需要制作资源的流程（模板、差异模型训练）、多子项编辑（测量组）。专用部分通过 `IVisionCanvasGizmo`、页面提供器或渲染器的左侧分页贡献，不改统一窗口。

通用图像页（`VisionFrameEditorPageModel`）不按节点类型判断，只读两类声明：

- **图上编辑器**：`VisionCanvasGizmos.Register(node => ...)` 按节点给出 `IVisionCanvasGizmo`（内置：卡尺测量、找线/找圆/找矩形）。编辑器自己声明“卡尺”下拉的布局（`Layouts`、`Layout`、`CanSwitchLayout`、`SetLayout`）。
- **节点声明**（`AnalyzeVisionFrameNodeModel` 上的可覆盖成员）：`HasDedicatedRangeEditor`（范围由专用编辑器编辑，不用通用ROI工具和掩膜预览）、`AlwaysShowsEffectiveMask`、`KeepsCircularRegions`、`NoImageHint`、`FitPlaceholderRange`（首张图修正占位范围）、`UsesLocalDistances` 与 `PrepareCoordinateRemap`（换绑坐标系时换算自有的端点/长度/角度，先校验后写入）。模板节点通过 `IWorkflowVisionTemplateNode`（`TemplateImage`、`OptionsForPreview`、`SelfTestOptions`）。

- **页面扩展**（`VisionFrameEditorExtension`，`VisionFrameEditorExtensions.Register(page => ...)`）：带自己的视图、画布图层、ROI编辑器、状态文字、参数页条目和提交动作的专用部分。内置两个：测量组（`VisionMeasureGroupExtension`：测量项列表、子项编辑器切换、其它子项淡灰预览）和模板制作（`VisionTemplateExtension`：制作草稿、制作样图/试匹配/测试图像视图、试匹配）。扩展通过页面的公开宿主接口工作（`Node`、`ReportStatus`、`SetCanvasGizmo`、`LatestFacts`、`ResolveSearch`、`RetainInputFrame`）。
- **平台界面**：WinForms/WPF 各有 `VisionFrameEditorPanels`，按扩展类型注册左侧分页（测量项）和画布旁的内嵌面板（模板制作区）。

新节点需要不同的编辑行为时覆盖这些成员、注册编辑器或扩展，不改通用页面和通用渲染器。

## 第二版（已做）

- **结果表格**：点列头排序（数值按大小，再点切换升降序，“#”列保留原序号便于对照图上标签）；结果里有多个实例列表时可切换；导出 CSV（UTF-8 带 BOM，Excel 直接打开）。
- **流程画布节点卡片**：耗时前显示最近一次的判定 OK（绿）/ NG（红）。判定来自节点输出：实现 `IWorkflowVerdictSource`，或者约定的公开 `bool Passed` 成员（缺陷判定、条码等级、成像质量等结果已有），新结果类型只要提供 `Passed` 就会显示。
- **参数两级**：`[WorkflowProperty(..., Advanced = true)]` 标为高级参数（采样步长、比较预算、候选数、模型预处理、存图队列等调优项），参数页默认隐藏，勾选“显示高级参数（n）”或搜索时出现。新节点的调优项请同样标注。

## 第三版（已做）

- **专用部分拆成扩展**：测量组和模板制作从通用页拆出（见上）；通用页和通用渲染器不再出现测量组、模板的名字。“模板图像”视图只在模板节点出现。
- **参数分组**：分组按通用顺序——输入、范围、坐标系在前；筛选、判定、验证、结果、输出、保存、格式在后；其余按声明顺序（基类在前）。组内按源码声明顺序，不再按名称排序（成对参数如最小/最大保持相邻）。WinForms 的属性表控件按分组名排列分组，组内顺序同上。
- **已修改参数**：参数知道新建节点时的取值；“只看已修改（n）”只列出调过的参数，说明区显示默认值。WPF 已修改的参数名用强调色，右键“恢复默认值”（可撤销）。
- **结果联动**：结果图像上点中实例时，左侧结果表格选中并滚动到该行，画布品红高亮；点空白处取消。实例带判定（`Passed` 或 `IWorkflowVerdictSource`，显示项看 OK/NG 色调）时表格行按判定着色，标题带“OK n / NG m”。

## 后续

- 画布上的结果卡片（图上左上角 OK/NG + 关键数值）。
- WinForms 属性表的分组顺序需要更新 ModernUI 包（加分组排序特性）。
