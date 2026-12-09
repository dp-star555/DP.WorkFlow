# 已落地的视觉算子

2026-10-06 节点调整（不兼容旧配方中被删除的节点类型）：

- 删除重复节点：读取图像文件、顺序读取图像目录、采集面阵帧、采集线扫帧（统一用“图像获取”）；平移模板定位（并入“模板定位”，角度、尺度区间都固定即平移）；测量两点距离（用“视觉点间距”）；定位坐标映射（用“构建本帧坐标系”＋“点坐标系转换”）；边缘线圆测量（用“找线”“找圆”）。
- 新增“找线”“找圆”：在图像页画搜索ROI，节点内排布多把卡尺取边缘点，再鲁棒拟合直线或圆。
- 列表结果可直接使用：读码支持码制/文本过滤、排序、期望个数，输出首个文本、文本列表、合并文本和个数合格；筛选连通域支持排序，结果“首个”即排序第一个。详见下方“列表结果的用法”。
- “识别单行文字”改为画一个可旋转的矩形文字框，绑定坐标系后随工件移动旋转。
- 工具箱分类按作业顺序改为 5.Vision 下的“1.取图/2.图像处理/3.区域/4.定位/5.测量/6.几何/7.检测/8.识别/9.标定”；属性面板的枚举选项显示中文。
- 内置模块15种节点，加几何包9种、读码和文字识别各1种，共26种注册类型，全部在工具箱中显示。

2026-10-05增加“创建区域／掩膜”：内置模块现有21种节点，手绘ROI可输出同帧区域并供下游复用。普通图像页和模板制作／试匹配页支持有效掩膜预览，使用PropertyGrid现有绑定功能选择上游区域，详见下方“掩膜创建、绑定与显示”。

2026-10-02独立几何及坐标包提供9节点：本帧坐标构建（自带坐标系定义）、点生成/选择、点和直线转换、生成直线、点点/点线/线线距离。模板仅是坐标来源之一，卡尺/Blob/拟合可接入同一几何链路。图像获取已融合为AcquireFrame：内置20＋独立12，共32种注册类型，工具箱隐藏四种兼容取图类型后展示28种；见[取图说明](new-vision-file-pipeline.md#acquisition-入口与图像来源)、[几何测量](vision-geometry-measurement.md)和[业务坐标](vision-coordinate-systems.md)。下文早期数量和验证数字保留为历史记录。

算子扩展时增加了8个节点，`WorkflowImageRuntimePluginModule` 目前共注册37个节点。算法属于独立DP.Vision；其中31个算法节点已按节点配置选择引擎，运行前统一准备。两个示例从插件包发现实现，编译期不引用具体引擎。相机现场工作按用户安排延期，不阻塞这些算子。默认选择、配置归属及部署方式见[算法插件文档](../../../DP.Vision/ALGORITHM_PLUGINS.md)。

| NodeType | 标准输出 | 已实现语义 |
|---|---|---|
| Vision.CreateRegion | RegionAnalysisResult | 由包含／排除ROI、矩形及上游掩膜创建精确同帧区域，无需厂商引擎，可供多个下游复用 |
| Vision.PreprocessImage | ImageFrame | 灰度、反相、Gaussian、中值、固定增益/偏置、显式Gray16→Gray8 |
| Vision.TransformImage | ImageFrame | “图像几何变换”：摆正/裁剪（中心、方向可绑定模板定位结果，按放大倍数截取固定尺寸并转正）、整图旋转、整图缩放、极坐标展开（圆心/半径可绑定找圆，列为角度、行为半径，顺时针为正）；双线性/最近邻插值，图外填充灰度；输出新帧 |
| Vision.CombineImages | ImageFrame | “图像运算”：两幅同尺寸灰度图相加、相减、差的绝对值、相乘、取小、取大，结果 = 运算值×比例+偏置后饱和到0..255；图像B必须绑定；输出新帧 |
| Vision.ThresholdRegion | RegionAnalysisResult | 分割方式三选一：固定区间（0..255灰度闭区间）；自动阈值（范围∩掩码内的直方图用最大类间方差或三角法求阈值 t，取暗类 ≤ t 或亮类 > t，阈值规则与引擎无关）；动态阈值（与 (2r+1)² 窗口平均灰度比较，亮于/暗于/偏离背景至少“偏差”，光照不均也能找点状缺陷）。原图矩形及精确ROI/绑定掩码交集；旧配方默认固定区间 |
| Vision.ExtractColor | RegionAnalysisResult | “颜色提取”：范围∩掩码内 HSV 落在给定范围的像素组成精确区域。色相用度（红0、绿120、蓝240），最小大于最大表示跨过 0°（红 340..20）；饱和度、明度 0..255。默认 `opencv.color-extract`，可选 `halcon.color-extract`（两者在阈值边界半级以内可能差 1 级） |
| Vision.FilterImage | ImageFrame | “频带滤波”：(低通σ平滑 − 高通σ平滑)×增益+偏置。只设低通σ为平滑；只设高通σ（偏置128）为去背景/去光照不均；两者都设为带通。大σ由引擎近似（误差≤2灰度级），16MP σ=50 约 40 ms；输出新帧 |
| Vision.ColorChannel | ImageFrame | “颜色通道”：把彩色图的红/绿/蓝/色相/饱和度/明度取成灰度新帧，让阈值、测量、匹配在对比度最好的通道上工作（色相 0..255 对应 0..360°）；整图，输出新帧 |
| Vision.AverageImages | ImageFrame | “多帧平均”：同一静止画面的 2..8 帧（同尺寸 Gray8，输入图像与图像2必须绑定，图像3..8可选）逐像素平均，结果四舍五入（.5 向上），噪声约降为 1/√N；输出新帧。默认 `opencv.average`，可选 `halcon.average` |
| Vision.FlatFieldCorrect | ImageFrame | “平场校正”：白参考图（均匀空场）＋可选暗参考图，按 (g−暗)×min(增益上限, 目标/(白−暗)) 消除暗角和照明不均；参考图首次执行时读取制作模型，文件不变时复用（按路径、修改时间缓存）；输出新帧 |
| Vision.UndistortImage | ImageFrame | “图像去畸变”：相机参数（11个数：宽 高 fx fy cx cy k1 k2 p1 p2 k3）直接填写，或给标定板图像文件夹（棋盘格/圆点阵，≥3张找得到板的图）由节点标定，误差超过上限报错；标定结果按文件清单缓存；焦距缩放、插值、边界灰度可选；输出新帧，之后再接N点标定做像素→毫米 |
| Vision.ComputeAlignment | VisionAlignmentResult | “对位计算”：绑定“标定（像素→世界）”或“求解仿射标定”结果（需含旋转中心），当前与目标特征（单点+角度，或两点）都按图像坐标输入并经标定映射到机械坐标，输出XYθ补偿（先绕旋转中心转再平移）、两点距离差（可设上限）以及可选的UVW/XXY各轴位移；θ轴反向可选 |
| Vision.Calibrate | VisionCalibration | “标定（像素→世界）”：一台相机的原图像素标到一个世界/机械坐标（名称、单位、相机标识、适用图像尺寸都随结果走）。模型相似（≥2点，允许镜像）/仿射（≥3）/透视（≥4），由 opencv/halcon/托管 IPointCalibrator 求解；点来自表格、“标定点采集”写的点文件（文件变了自动重标）或输入图像中的标定板（板面毫米坐标，相机与尺寸取自图像）；可填镜头参数在点上去畸变（不重采样整图）；旋转轨迹点（≥3）求旋转中心供对位；可设 RMS 上限 |
| Vision.CollectCalibrationPoint | WorkflowCalibrationCollectResult | “标定点采集”：每执行一次往点文件追加“P,图像X,图像Y,世界X,世界Y”或旋转轨迹点“R,图像X,图像Y”，配合循环/运动/定位做九点标定；“清空后写入”为真时开始新一轮；相对路径按程序目录 |
| Vision.MapToWorld | VisionWorldMapResult | “映射到世界坐标”：用标定把数值（X、Y、角度）、点、直线（两端点、长度、方向）或本帧坐标系（原点和 +X 方向）换成世界坐标；角度从图像顺时针换成世界“+X 转向 +Y”；绑定输入图像时检查尺寸、相机身份和几何是否来自这张图 |
| Vision.ExtractContours | ContourExtractionResult | “亚像素轮廓”：范围（矩形∩区域）内按边缘强度（3×3 Sobel |Gx|+|Gy|）滞后阈值提取边缘，连成有序亚像素轮廓（原图坐标，闭合标记），短轮廓按最少点数丢弃；输出轮廓列表、数量、总长度 |
| Vision.GradeBarcode | WorkflowVisionBarcodeGradeFact | 一维码等级（ISO/IEC 15416 相对等级）：框选一个码，输出总等级、各参数和“合格”（不低于最低等级且内容符合期望）；读不到或多码不合格。默认 `opencv.barcode-grade`，可选 `halcon.barcode-grade`。读一维码内容用“读取条码”选 `opencv.barcode` |
| Vision.JudgeColor | ColorJudgeResult | “颜色判定”：范围内 RGB 均值换算 Lab，与“参考颜色”（名称=R,G,B;…，从同一相机同一光源的良品取样）比色差（ΔE2000 或 ΔE76），最近且不超过最大色差者为结果颜色（OK），否则 no_match（NG）；输出颜色、色差、Lab、HSV 和各参考色差。默认 `opencv.color`，可选 `halcon.color`、`managed.color` |
| Vision.CheckImageQuality | ImageQualityResult | “成像质量”：范围内平均灰度、标准差、过曝/欠曝比例（直方图），可选清晰度（拉普拉斯方差、Tenengrad，Gray8）；限值取平凡值（0、255、100%）表示不判，超限 NG 并列出原因。清晰度只在同一场景下可比，先在清晰样图上读数再设下限。默认 `opencv.histogram` + `opencv.sharpness` |
| Vision.GrayStatistics | WorkflowVisionGrayStatistics | “灰度统计”：范围（矩形/ROI/上游掩膜）内平均灰度、标准差、最小/最大/中位灰度、灰度范围和 256 级直方图；彩色按亮度转灰，16 位不支持。用于有无判断、亮度监控。默认 `opencv.histogram`（有掩膜时按游程计数，5MP 约 2 ms），可选 `halcon.histogram` |
| Vision.RegionSetOperation | RegionAnalysisResult | “区域运算”：两个同帧 Region 的并集、交集、差集(A−B)、对称差，或 A 在图内的补集；直接在游程上归并，无引擎差异（31 万游程约 15 ms） |
| Vision.FitRobustCircle | RobustCircleResult | “鲁棒拟合圆”：同帧卡尺边缘点 RANSAC 拟合圆，剔除离群点后几何细化；与“鲁棒拟合直线”成对。`managed.robust-circle` |
| Vision.SaveImage | WorkflowVisionImageSaveResult | “图像存储”：保存目录 + 文件名模板（{date} {time} {ms} {seq} {result} {node} {frame}，“/”分子目录），PNG/BMP/JPEG/TIFF；可按 OK/NG 条件存；磁盘剩余低于下限时不存并给原因。默认后台保存（队列满时等待不丢图，后台失败在下一次执行时报错走失败端口）。默认 `opencv.image-write`，可选 `halcon.image-write` |
| Vision.ClassifyTemplates | TemplateClassificationResult | 模板分类：“类别”按模板顺序写类别名（同名即同一类别的多个模板），每个模板在算法属性里选模板清单；各模板分别匹配，有模板达到最小分数且领先第二名“最小分差”的类别胜出，否则 no_match / ambiguous。所有模板须用同一个匹配实现（OpenCV 或 HALCON；新增模板默认 OpenCV 金字塔形状匹配 `opencv.template-shape-model`） |
| Vision.VerifyCharacters | WorkflowVisionCharacterVerificationFact | 字符验证（OCV）：矩形框一行字（可画一个可旋转矩形并跟随定位，摆正裁出后验证，字符框换回原图），给出期望文本（可绑定）和参考字形文件夹（A.png、U+0061.png），经文字质量组合（分割 + 配对 + 单字比较）逐字比较缺墨/多墨，输出逐字状态与合格。分割和单字比较目前只有 OpenCV 实现 |
| Vision.DeepClassify | DeepClassificationResult | “深度学习分类”：矩形范围送入分类网络（ONNX），输出最高类别、分数和各类别分数；最高分低于“最低分数”记为未完成（low_score）。模型文件、输入尺寸、缩放（拉伸/等比填充）、通道（RGB/BGR/灰度）、像素比例、均值、标准差按模型填写；Softmax 用于原始分数输出。默认 `onnx.dl-network`，可选 `opencv.dl-network`、`halcon.dl-network`（HALCON 需深度学习许可）；可画一个可旋转矩形并跟随定位：按原图像素间距摆正裁出后送网络，检测框（含方向）换回原图 |
| Vision.DeepDetect | DeepDetectionResult | “深度学习检测”：YOLOv8 输出格式（[1,4+C,N] 或 [1,N,4+C]），每框取最高类别，置信度过滤后逐类 NMS，框坐标换回原图；默认 640×640 等比填充，“类别名”必填（决定类别数）；可画一个可旋转矩形并跟随定位：按原图像素间距摆正裁出后送网络，检测框（含方向）换回原图 |
| Vision.DeepSegment | DeepSegmentationResult | “深度学习分割”：输出 [1,C,h,w]，类别0为背景（单通道输出按 logit>0），每个前景类别给出原图坐标的精确区域（与范围∩掩码取交集），可接连通域/缺陷判定 |
| Vision.MorphRegion | RegionAnalysisResult | 膨胀、腐蚀、开闭、填孔；方形/离散椭圆/十字核 |
| Vision.SelectBlobs | BlobAnalysisResult | 面积、栅格圆度、面积矩长短轴比筛选；可按面积/质心X/质心Y/圆度排序，`First`为排序首个；保留精确Region |
| Vision.InspectVariation | VisionDefectSet | “差异模型检测”：良品图文件夹（1张=单张金样，允许偏差取8邻域最大差；≥2张=逐像素均值和标准差）建模，按 max(绝对容差, 相对容差×偏差) 判定偏亮/偏暗，8连通分块、最小面积过滤后转统一缺陷（类别“偏亮”/“偏暗”，可测对比度），接“缺陷判定”。良品图与检测图须同样对齐、同尺寸（会动的产品先摆正）；模型按文件清单缓存 |
| Vision.JudgeDefects | VisionDefectJudgement | “缺陷判定”：连通域或缺陷集合转成统一缺陷（可测平均灰度与对比度），按等级表（严重的在前；最小面积/长度/宽度/对比度/分数，允许个数，允许总面积）判定；合格走 OK，不合格或无法判定走 NG，执行错误走失败出口 |
| Vision.MeasureCaliper | VisionCaliperMeasurement | 直线或圆弧卡尺：双线性带采样、灰度剖面、极性、梯度峰抛物线插值、间距抑制 |
| Vision.FitRobustLine | RobustLineResult | 聚合同帧卡尺边缘，确定性RANSAC＋正交TLS，输出内点索引与RMS |
| Vision.FindLine | VisionFindLineResult | 矩形搜索框内排布N把卡尺（沿框宽度排布、沿高度扫描），每把取首个/最强/末个边缘，鲁棒拟合直线；输出拟合直线、角度、边缘点 |
| Vision.FindCircle | VisionFindCircleResult | 期望圆周上排布N把径向卡尺（由内向外/由外向内，可只扫圆弧），鲁棒拟合圆；输出圆心、半径、直径、边缘点 |
| Vision.FindRectangle | VisionFindRectangleResult | 期望矩形（可旋转）四边各排布N把卡尺，垂直于边扫描（由内向外/由外向内），每边鲁棒拟合直线（忽略点数按边计），相邻边求交；输出四个角点、中心、宽高、角度、最大直角偏差、各边直线及各边找线结果。某条边内点不足或相邻边接近平行时失败并指明哪条边/哪个角 |
| Vision.MeasureGroup | VisionMeasureGroupResult | “测量组”：同一张图、同一坐标系下多个找线/找圆/找矩形测量项；每项产出与对应单节点相同的结果。下游按 `Items.<测量项标识>.成员` 绑定（设计器显示为“项名 · 成员”），失败策略为全部必须成功或允许部分失败 |
| Vision.LocateTemplatePose | TemplatePoseResult | “模板定位”：显式角度／尺度区间，都固定时即平移定位；新节点默认 OpenCV 金字塔形状匹配（节点内制作的模板 `opencv.template-shape-model`，绑定模板图像 `opencv.template-pose-shape`，5MP/16MP 整图 ±180° 约 30～85 ms），旧配方缺实现字段时仍按原平方差 `opencv.template-pose`；HALCON资源模型原生范围搜索；“最大匹配数”大于1时输出“全部匹配”（按分数降序，第一个与中心/角度等单个成员相同），“最大重叠”控制同一目标不重复计入，两个引擎用同一条筛选规则 |

卡尺、圆弧卡尺和找线/找圆/找矩形的取点、拟合与结果类型由 DP.Vision 工具层（`DP.Vision.Tools`）提供，节点只负责搜索ROI、坐标系换算、参数校验和算法槽位；所以这些结果类型的命名空间是 `DP.Vision.Tools`。

## 成功/失败出口（检测NG不中止）

- 所有视觉节点（含几何、读码、OCR）都有“成功”和“失败”两个控制出口。“失败”出口默认不显示，需要做NG分流时在节点属性的“输出端口”里勾选“启用输出 失败”；已有失败连线的旧流程自动显示。
- “失败”出口连线后，节点失败（例如找不到边缘、模板未匹配、读码失败）不再中止本次运行，而是沿失败支路继续，便于做NG分流、计数、剔除。故障照常记录：节点在画布上标红，“运行监控”轨迹里有“NodeFailed”和“NodeFaultRouted”两条记录。
- “失败”出口未连线时保持原规则：本次运行以故障结束（或交给恢复处理）。
- 工作台运行失败不再弹窗：失败节点标红，自动切到“运行监控”页查看原因；宿主需要额外记录时可订阅 `RunFaulted` 事件。
- 失败节点没有输出结果，失败支路上的节点不要绑定它的结果。

## 定位随动扩展

后续增加两个独立节点包，内置模块仍为19个节点：`Vision.ReadBarcode`（默认 opencv.qr-code，其它码制选 halcon.code；精确掩码、同帧读码事实）与 `Vision.RecognizeTextLine`（默认 ppocr.recognize，显式预处理依赖；2026-10-06起为一个可旋转矩形文字框，识别前校正为水平小图，可跟随定位）。宿主从目录发现，不编译引用节点包。机器资源配置、取消检查、准备错误定位及人工复核详见 [复核说明](../plugins/vision-plugin-review.md)。

模板匹配输出位姿测量值，经“构建本帧坐标系”生成`CoordinateSystem`后，Blob/颜色/阈值Region、卡尺及鲁棒直线可显式绑定。局部ROI编辑、正反矩阵、双坐标结果及不支持的范围详见[定位坐标系机制](vision-coordinate-systems.md)。下方653项为算子扩展时的历史验证基线。

## 双宿主默认示例

WinForms/WPF现在默认调用 `WorkflowImageDemo.PopulateProcessing`：

```text
Start → 文件 → 预处理 → 阈值Region → 填孔 → Blob → 特征筛选 → 掩码颜色
```

源仍是随输出复制的`VisionData/demo.pgm`，无需相机和模型。结果为两个Blob，掩码颜色均值170；基础示例`Populate`仍用于说明不带掩码的原图均值26.5625。

注意：控制流不是数据流。此示例颜色绑定形态学Region，而不是自动使用上一个筛选节点；筛选结果用于后续数量、面积、轴比判断。需要其他数据来源必须显式绑定。

## 预处理与Region链路

```csharp
var process = new PreprocessVisionImageNodeModel {
    Frame = WorkflowInput<ImageFrame>.FromBinding(new("file", "$")),
    Operation = EImagePreprocessing.Gray16ToGray8,
    Gain = 1d / 257, Offset = 0
};
var blob = new AnalyzeVisionBlobsNodeModel {
    Frame = WorkflowInput<ImageFrame>.FromBinding(new("process", "$")),
    Mask = WorkflowInput<RegionAnalysisResult>.FromBinding(new("morph", "$")),
    MinimumGray = 0, MaximumGray = 255
};
```

- 预处理保持尺寸和坐标系，但无论像素恰巧相同与否，输出均使用**新FrameId**。默认16位增益是1，不会偷偷自动归一化；常见满量程映射须显式设置1/257。
- 除Grayscale外，操作只接受明确灰度位深。Gaussian边界Reflect101，中值Replicate，增益/偏置饱和到0..255。
- Region不拥有图像，保存FrameId、宽高和精确游程。形态学不改变图像，因此保持FrameId。
- Blob、颜色、阈值节点新增`Mask`绑定；默认空Literal表示未启用，不能保存运行Region事实Literal。掩码与配置ROI求交，跨帧或尺寸不一致拒绝，不因尺寸相同就认为同帧。
- 形态学半径0..31，0为恒等。画布外恒为零背景，每一步都在有限画布上运算；贴边闭运算可能收缩边缘，不会隐式扩展画布。FillHoles填补不与画布边界四连通的背景，忽略核和半径。
- 所有Blob观测新增`Features`：GridPerimeter、Circularity、MajorAxisLength、MinorAxisLength、OrientationRadians、Elongation。周长包含孔洞边界，是**栅格单元边界长度**，不是亚像素轮廓周长；单像素圆度为π/4。

## 卡尺与鲁棒直线

在同一输入帧上放置至少三个扫描带。例如三个水平带穿过一条近竖直边缘，分别得到卡尺结果（VisionCaliperMeasurement）；将它们按顺序绑定到`FitVisionRobustLineNodeModel.Samples`。

```csharp
var fit = new FitVisionRobustLineNodeModel {
    Frame = WorkflowInput<ImageFrame>.FromBinding(new("image", "$")),
    Samples = new() {
        WorkflowInput<VisionCaliperMeasurement>.FromBinding(new("caliper1", "$")),
        WorkflowInput<VisionCaliperMeasurement>.FromBinding(new("caliper2", "$")),
        WorkflowInput<VisionCaliperMeasurement>.FromBinding(new("caliper3", "$"))
    },
    DistanceThreshold = .5, MinimumInliers = 3
};
```

- 卡尺仅接受Gray8。起终点是原图像素边界坐标；像素中心为`.5`。整个采样带必须处于可采样像素中心范围，不裁剪越界带。
- 沿带约1px均匀采样，垂直方向使用BandSampleStep（默认1px）平均；绑定定位后间隔乘尺度，不暗中滤波。端部各约两个采样步长不输出梯度峰，那里没有足够插值邻域。
- `Profile`保存灰度剖面；`Edges`按扫描距离排序，含Position、Distance、带符号Gradient。Rising/Falling均相对于起点→终点，反向扫描会反转极性。
- 输出`VisionCaliperMeasurement`保留直线卡尺原有成员名（Start/End/Profile/Edges/Count/MeasuredEdges/LocatedEdges），已有绑定路径不变；直线形状、1px采样间隔时原始`CaliperResult`在`Line`成员中。
- 卡尺节点是**单个卡尺**（对应HALCON `gen_measure_rectangle2`/`gen_measure_arc`），用于测位置、宽度、间距、个数；它只给出扫描线上的点，不拟合直线/圆。要用多把卡尺找直线或圆，请用“找线”“找圆”。
- `ScanStep`（采样间隔，默认1，原图0.1..10px）：沿扫描方向每隔多少像素取一个剖面点。直线卡尺为1px时调用可替换的直线卡尺算法实现，其它间隔使用同一规则的托管采样。

### 边缘对（测宽度）

- `EdgeMode = 边缘对`时（对应HALCON `measure_pairs`）：边缘按扫描距离排序，从近到远找第一个极性符合“边缘极性”的边缘，再向后找第一个极性相反、宽度在`[MinimumPairWidth, MaximumPairWidth]`内的边缘配成一对；配对后从第二个边缘之后继续，不重叠。“边缘极性”为任意时第一个边缘可为任一极性。
- 边缘对模式下卡尺先取两种极性的全部边缘，再配对；`Edges`为全部边缘，`Pairs`为边缘对（`First`/`Second`/`Midpoint`/`Width`），另有`PairCount`、`Width`（第一对）、`Widths`、`MeanWidth`/`MinimumWidth`/`MaximumWidth`、`MeasuredPairCenters`。
- 宽度为两边缘沿扫描路径的距离差：直线为长度，圆弧为弧长；绑定坐标系时宽度范围为业务单位，按尺度换算。
- 结果图：全部边缘为小灰点，每对的两个边缘为青色点并用宽度线连接，中点为黄色；不画文字，点击后状态栏显示宽度。

### 圆弧卡尺

`Shape = Arc`时沿圆弧扫描：圆心`CenterX/CenterY`、半径`Radius`、起始角`StartAngle`与扫描角度`SweepAngle`（度，X轴正向起顺时针，图像Y向下；正为顺时针，绝对值(0,360]）。

- 沿扫描圆弧按采样间隔均匀取点，每点沿**半径方向**取`2×HalfWidth+1`个点（间隔BandSampleStep）求平均；剖面、梯度、峰值插值和间距抑制与直线卡尺相同。
- `Edges[i].Distance`为从起始角开始的弧长，`AngleDegrees`为边缘所在角度；Rising/Falling相对起始角→终止角。
- 采样带内侧不能越过圆心（`Radius ≥ HalfWidth×BandSampleStep`），整条环形采样带必须在图像内。
- 绑定坐标系时圆心、半径、起始角为局部表达，运行时按相似变换换算到原图（角度加坐标系旋转，半径与间隔乘尺度）。
- 圆弧卡尺是 Vision 工具层的托管实现，不经过可替换的`ICaliperMeasurer`算法实现选择。
- RANSAC最多8192点、1024次采样，总距离评估不超过400万；正交重拟合内点集合不稳定、方向不可辨识、重合或证据不足均失败。不是鲁棒圆/圆弧拟合。
- 亚像素插值已用非整数边缘合成真值验证，但不代表现场光学、标定与机械测量精度已经验收。

## 旋转/尺度定位与坐标变换

`MinimumAngleRadians`／`MaximumAngleRadians`定义顺时针角度区间，界面使用度；`MinimumScale`／`MaximumScale`定义0.1..10尺度区间。OpenCV按`AngleStepRadians`／`ScaleStep`采样并包含端点；HALCON资源模型直接使用原生区间。旧候选列表已删除，配置不迁移。制作与搜索范围的关系见[模板制作说明](vision-template-authoring.md)。

旋转使用原图像素边界坐标；仅在调用OpenCV的像素索引矩阵时处理中心偏移。有效模板掩码排除旋转后的空白角；分数为`1 - maskedSqDiff/(65025*validPixelCount)`，不是概率。

`TemplatePoseResult.Transform`提供模板中心、角度、尺度以及正反映射。需要把模板参考坐标换算到原图时，用“构建本帧坐标系”（模板匹配结果方式）＋“点坐标系转换”；Found=false时数值为NaN，构建坐标系明确失败，不会返回虚假的(0,0)。旋转模板的四角按真正变换绘制，不用轴对齐外接框冒充姿态。

OpenCV搜索采样最多4096组，默认保守工作量预算2亿（位置数×模板面积）；资源模板缓存最多512项、64MiB。**搜索前**检查完整预算，超限失败；缩小ROI或搜索范围、增大步长、显式调整预算，不截断搜索后宣称全局最佳。

## 列表结果的用法

连通域、读码、卡尺都会产生列表。节点输出的列表字段可以整体绑定，绑定路径不支持下标（如`Blobs[0]`）。按用途处理：

| 用途 | 做法 |
|---|---|
| 只看数量或是否合格 | 绑定`Count`（读码为“个数”）到“数值比较”节点；读码另有“个数合格”（与期望个数比较）可直接接“判断” |
| 按规则取一个 | 筛选连通域设置排序依据和降序，绑定`First`（首个）；读码设置码制、文本规则和排序，绑定“首个文本”；点集用“选择视觉点”按序号取 |
| 全部都要 | 读码绑定“文本列表”或“合并文本”（按排序、用分隔符连接），可直接写入通讯或MES |

读码的“个数合格”只比较过滤后的数量与期望个数（0表示至少一个），不代替产品判定；原始读取结果`读码结果`保留被过滤掉的码。码位置取引擎定位点的平均值，绑定坐标系时按业务坐标排序；连通域质心排序同理。

## 找线与找圆

- 找线：在图像页画一个可旋转矩形搜索框。卡尺沿框的宽度方向均匀排布，沿高度方向从上到下扫描（框旋转时随之旋转，可设“反向扫描”）；极性按扫描方向判断。
- 找圆：画一个正圆作为期望圆。卡尺沿圆周排布，沿半径方向扫描“搜索长度”；“扫描角度”小于360时只找圆弧。每把卡尺的采样带是圆环扇形（宽度按期望圆上的弧长，扇形外侧更宽），沿圆弧方向求平均，因此找圆固定使用托管扇形采样，“卡尺算法”只对找线生效。
- 每把卡尺按“边缘选择”取一个点（首个/最强/末个），超出图像的卡尺跳过并在摘要中说明；找到的点少于“最少内点”时执行失败。
- 拟合使用固定种子的RANSAC：直线为正交TLS重拟合，圆为代数拟合后几何细化。“内点距离阈值”是点到拟合结果的距离。
- 绑定坐标系后搜索ROI随工件移动旋转，长度参数为业务单位；属性面板换绑坐标系时ROI、长度参数和找圆起始角一并换算。
- 结果`MeasuredLine`（拟合直线）和`MeasuredCenter`（圆心）带帧和坐标来源，可直接接距离节点。
- 图像页使用与卡尺一致的专用图上编辑器（不再用通用ROI工具）：找线画黄色期望直线（拖两端改位置与方向）、青色搜索框与每把卡尺、黄色箭头为各卡尺的搜索方向，白色方块调整搜索长度和卡尺宽度，拖动框内整体平移；找圆画黄色期望圆/圆弧、内外搜索边界与径向卡尺，可拖圆心、半径（黄色菱形）、搜索长度、卡尺宽度、起止角。修改参数即时更新，图上不画文字标签。
- 新建节点带默认搜索范围，首次拿到图像时自动居中；旧配方搜索范围为空时同样补一个居中的默认范围。
- “忽略点数”（对应VisionPro的NumToIgnore）：拟合时按残差从大到小逐个剔除并重新拟合，被剔除的点算忽略点；范围0..卡尺数量−最少内点。
- 结果图：绿色 × 为参与拟合的计算点，红色 × 为忽略点，黄色为拟合直线/圆；卡尺为半透明填充的青色采样带，搜索边界为淡灰色；不画文字，点击后状态栏显示说明。结果另有`Inliers`（与`EdgePoints`同序）、`InlierPoints`、`OutlierPoints`、`OutlierCount`、`CaliperScans`。
- “边缘模式”为边缘对时，每把卡尺按同一配对规则找边缘对（“边缘选择”的最强为两边梯度绝对值之和最大），用中点拟合中心线/中心圆，`EdgePairs`给出各卡尺的边缘对，`MeanWidth`/`MinimumWidth`/`MaximumWidth`为计算点的宽度统计；图上另画青色宽度线。

## 掩膜创建、绑定与显示

掩膜复用ROI编辑器，矩形、旋转矩形、椭圆及闭合多边形均可作为包含／排除区域。有效区域是包含集合并集减排除集合，再与矩形计算范围和可选上游掩膜取交集；空交集保持为空，禁用全部ROI明确报错。普通检测节点无需再建立一份重复的手绘掩膜配置。

1. 只用于一个节点时，在“图像与测量范围”直接绘制ROI，选中需要屏蔽的区域后点击“设为排除”。勾选“显示有效掩膜”检查半透明绿色区域及状态栏像素面积。
2. 多个节点需要共用时，增加“创建区域／掩膜”（`Vision.CreateRegion`），绑定取图节点的同一帧，在其图像页绘制包含／排除ROI。它输出`RegionAnalysisResult`，不需要HALCON/OpenCV算法选择。没有ROI时显式使用全图，也可只绘制排除区域。
3. 下游在PropertyGrid的“上游区域掩膜”选择绑定，将其绑定到创建区域、阈值分割或形态学节点的标准输出。掩膜绑定仅在支持面积范围的节点展示，不能绑定自身。不同输入帧或尺寸的区域在执行时拒绝，预览提示原因并清除旧掩膜叠加。
4. 创建节点可以绑定业务坐标，运行时将局部ROI变换到当前图像再栅格化，输出保留同帧坐标来源。下一帧重新执行创建节点，不能将上一帧的区域直接套用到新图。

模板制作页同样显示真实有效掩膜，“制作掩膜”属性显示有效像素面积或错误。制作预览、模型生成和保存使用相同的包含／排除组合规则，保留孔洞。模板试匹配显示实际搜索掩膜，与模型制作掩膜分别处理；读取新测试图或重设测试条件会清理旧叠加。显示开关只影响画布，不改计算配置、不触发模型重建。当前提供形状ROI绘制及区域输出绑定，不提供灰度掩膜图片导入或笔刷涂抹。

## 宿主算法装配

当前示例从插件包发现引擎，注册ManagedVisionAlgorithmModule与WorkflowVisionAlgorithmBindings，按节点槽位统一运行前准备；不再在宿主中逐个new具体引擎。装配代码见[算法插件说明](../../../DP.Vision/ALGORITHM_PLUGINS.md)。预处理仍由IWorkflowVisionFrameScope接管输出租约。目录冻结后不能在运行中替换服务；几何证据通过共享契约进入FrameEditor及两平台Renderer。

## 验证

掩膜更新回归：视觉／属性Windows179项、视觉节点95项、UI.Shared88项通过，共362项。新增7项覆盖同图ROI变更后的叠加、不同帧拒绝、创建区域节点无厂商引擎执行及JSON保存／PropertyGrid绑定、双平台显示开关、模板孔洞预览与保存一致性，以及全部ROI禁用后的制作拒绝。WinForms/WPF示例复用已构建项目引用，在独立目录构建均0警告／0错误；没有重跑完整Windows套件或生产图像验收。

- 新增算法合成真值/边界数据用例11项（含非整数卡尺、离群点、45°/90°与尺度变化），net48/net8均通过；算法项目合计各57项。
- 新增Workflow集成9项，覆盖JSON、重跑、真实共享示例、能力预检、跨帧失败不提交、卡尺聚合与姿态正反映射；完整Workflow回归653项通过，Windows UI329项。
- 独立Vision完整verify通过（核心92、算法57、SDK边界5，两框架）；原生画布探针和Demo smoke通过。
- Workflow Release、独立WPF Debug/Release零警告/错误。相机现场与WPF物理输入仍不属于这些自动验收。

## 后续仍未实现

独立Region并/差节点、凸度/孔洞数量特征、自动边缘配对策略、鲁棒圆/圆弧、连续姿态细化和多实例、像素重采样后的图像校正/裁剪节点、Lab色差及畸变/手眼标定仍是后续能力。没有以空接口或改名包装声称完成这些功能。

## 测量组的结果与绑定

- **测量项**：每项有稳定标识（`m` + 8 位十六进制，建项时生成、之后不变）、显示名、类型（找线 / 找圆 / 找矩形）和该类型的配置。输入图像与坐标系由测量组统一提供，测量项配置里不保存这两项。
- **结果**：`VisionMeasureGroupResult` 含 `Items`（启用项，按配置顺序）、`AllFound`、`FoundCount`、`FailedCount`、`FailedNames` 和 `Summary`。每项是 `VisionMeasureItemResult`：`Id`、`Name`、`Kind`、`Found`、`Error`，以及实际结果 `Value`（`VisionFindLineResult` / `VisionFindCircleResult` / `VisionFindRectangleResult`）。
- **绑定路径**：`Items.<标识>.<成员>`。信封成员（`Found`、`Name`、`Error`、`Kind`、`Id`）优先；其余成员直接读实际结果，不必写 `.Value`。例如 `Items.m3f9a1c2b.MeasuredLine`、`Items.m3f9a1c2b.Width`、`Items.m3f9a1c2b.Found`。按标识而不按序号，删项、调序不会让绑定静默错位；改名不影响绑定。
- **设计期校验**：节点实现 `IWorkflowDynamicOutputNode`，按当前测量项列出可绑定成员，编译期绑定校验和候选以此为准。删掉或停用的项报 WFB004，把项从找线改成找圆后，绑定 `MeasuredLine` 的下游报 WFB004/WFB005。
- **失败策略**：
  - 全部必须成功：任一项失败，节点走失败出口，消息为“测量项 X：原因”。
  - 允许部分失败：节点成功，失败项 `Found=false`；下游读取它的结果时报“测量项 X 未找到：原因”。画布上失败项的卡尺画成 NG（红），并标“X 未找到”。
- **运行时**：成员路径经过实现 `IWorkflowKeyedOutput` 的对象时，找不到同名公开属性的段按键读取；缺键时用该对象自己的说明作为绑定错误。
- **编辑界面**：左侧“测量项”页按类型新增（找线 / 找圆 / 找矩形）、删除、启用或停用测量项，并显示最近一次运行的逐项结果。选中项在画布上用对应的图上编辑器拖动，其它启用项以淡灰色卡尺线和名称显示。参数页增加“测量项：名称”分组，内容为名称、启用、类型、绑定路径和该项自己的卡尺、边缘与拟合参数。工具栏的卡尺下拉显示选中项的布局，不可切换；要换类型请删除后重新添加。
- **设计器**：数据端口和绑定下拉按测量项展开，例如“左边 · 拟合直线”“孔 · 是否找到”；数据连线按最长的已显示成员匹配。结果页另有“测量项 · 名称”逐项行（摘要或失败原因）。

## 三维（高度图与点云）

工具箱分类“6.Vision3D”。算子契约与引擎实现见 DP.Vision 的 `docs/THREE_D.md`；默认托管实现（`managed.3d-*`），基准面与点云滤波可切换 HALCON。

| 节点 | 输出 | 说明 |
|---|---|---|
| Vision3D.ReadHeightMap 读取高度图 | WorkflowHeightMap | 深度图 TIFF（8/16/32 位整型或浮点）；整型按 Z比例/Z偏移换算，可设无效值；路径可固定或绑定 |
| Vision3D.HeightMapFromImage 深度图转高度图 | WorkflowHeightMap | 图像采集节点送来的 Gray8/Gray16 深度图；行列不变，沿用拍摄来源 |
| Vision3D.ReadPointCloud 读取点云 | WorkflowPointCloud | PLY / PCD / XYZ 文本；有序 PCD 保留行列 |
| Vision3D.PointCloudToHeightMap 点云转高度图 | WorkflowHeightMap | XY 网格重采样，同格取最高点 |
| Vision3D.FilterPointCloud 点云滤波 | WorkflowPointCloud | 裁剪盒 → 体素下采样 → 统计离群点，各步可关 |
| Vision3D.FlattenHeightMap 高度图去倾斜 | WorkflowHeightMap | 减去基准面在各点的高度（竖直差） |
| Vision3D.FitPlane 基准面拟合 | WorkflowPlaneFit | ROI 内 RANSAC + 正交最小二乘；可判平面度、倾角、内点比例 |
| Vision3D.MeasureHeight 高度测量 | WorkflowHeightMeasurement | ROI 内最高/最低/均值/中位数/标准差/峰谷/平面度/体积；可绑定基准面（垂直距离）和参考测量（段差 = 本区域 − 参考区域同一统计量）；上下限与有效比例判 OK/NG |
| Vision3D.HeightThreshold 高度阈值分割 | RegionAnalysisResult | 按高度上下限（含端点）或到基准面的垂直距离选出凸起/凹坑/异物，也可选无效点；输出同帧区域，接 Blob 分析做缺陷计数与尺寸 |
| Vision3D.MeasureProfile 截面轮廓 | WorkflowHeightProfile | 一个可旋转矩形 ROI：沿长边取截面、短边宽度内平均；输出距离—高度曲线与最高/最低/均值/峰谷，可绑定基准面，上下限与有效比例判 OK/NG；WPF 左侧“截面曲线”页 |

- **高度图 = 高度数据 + 同帧显示图**：`WorkflowHeightMap.Display` 是伪彩（或灰度）Bgr24 图像，与高度图同行同列、同 `FrameId`。三维测量节点继承二维分析节点，绑定“输入高度图”时“输入图像”自动改绑到 `<高度图节点>.Display`，所以 ROI 编辑、定位随动、上游区域掩膜、结果叠加和二维节点完全一样；二维节点（模板定位、Blob 等）也可以直接绑定显示图。显示图只影响显示，测量读高度数据。
- **混帧拒绝**：输入图像与高度图、基准面、参考测量必须同帧，否则执行失败。
- **显示**：高度图节点和三维测量节点用通用图像页，另有 WPF“点云”页（旋转/平移/缩放，俯视/斜视/侧视，按高度/强度/RGB 着色，悬停显示坐标）。高度图节点的点云在第一次打开点云页时才在后台转换，流程运行不承担这份开销。点云页叠加：基准面拟合/高度测量高亮 ROI（区域外变暗）并画基准面网格，高度阈值分割高亮分割出的点，截面轮廓画三维截面线，点云滤波画裁剪盒。左侧“截面曲线”页用于截面轮廓和间隙面差（后者另画两侧表面拟合线和左右边缘）。手眼标定也有点云页：基座坐标系下画各组工具位置、相机和各组算出的标定物位置，偏差明显大的组标红，输出“误差最大的组”。文件类参数的选择框带类型过滤，输入文件提交时检查存在。点云预览由帧仓保存（不占像素预算），根运行开始时随上一轮清空。
- **段差的典型接法**：读取高度图 → 基准面拟合（底面 ROI）→ 高度测量 A（参考区域，绑定基准面）→ 高度测量 B（被测区域，绑定基准面 + 参考测量 = A，判定量中位数，设上下限）。
