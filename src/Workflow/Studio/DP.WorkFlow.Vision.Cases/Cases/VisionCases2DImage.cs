using System.IO;
using DP.Vision;
using DP.Vision.Algorithms;
using static DP.WorkFlow.Samples.Cases.VisionCaseBuilder;
using static DP.WorkFlow.Samples.Cases.VisionCaseCheck;

namespace DP.WorkFlow.Samples.Cases;

public static partial class VisionCaseLibrary
{
    private const string GroupImage = "2D 采集与图像处理";

    private static IEnumerable<VisionCase> ImageCases()
    {
        yield return new VisionCase("2D-01", GroupImage, "成像质量判定与按结果存图",
            "逐张读 3 张图（清晰、失焦、欠曝），成像质量节点判 OK/NG，只把 NG 图存下来。",
            """
            【场景】产线开机或换型后，先确认相机拍得清楚、亮度合适，再做检测；不合格的图要留档追查。

            【流程】逐张读图（文件夹模式，每运行一次取下一张）→ 成像质量 → 保存图像（条件：只存 NG，判定绑定成像质量的“是否合格”）。

            【原理】亮度看灰度均值和过亮/过暗像素占比；清晰度看拉普拉斯方差（二阶导数的离散程度）和 Tenengrad（梯度能量）。失焦时边缘变缓，两项都会明显下降；欠曝时均值低、暗像素占比高。

            【关键参数】最小均值 60：低于它判欠曝；最小拉普拉斯方差 40：本例失焦图只有 20 左右，清晰图远高于 40。阈值要用自己相机拍的“刚好能接受”的图来定，不同镜头、不同纹理的产品差别很大。

            【看什么】第 1 张 OK；第 2 张清晰度 NG；第 3 张亮度 NG。保存图像节点只在 NG 时写文件（后台队列写盘，不拖慢节拍），文件名按日期/结果/时间分目录。

            【常见问题】清晰度指标与画面内容有关：同一焦距下纹理多的产品数值高。只适合同一产品前后对比，不能跨产品用同一阈值。
            """,
            b =>
            {
                b.Folder("img", b.Data("2d", "quality"), "逐张读图");
                var quality = b.Analyze<CheckVisionImageQualityNodeModel>("Vision.CheckImageQuality", "quality", "成像质量", "img");
                quality.MinimumMean = 60; quality.MinimumLaplacianVariance = 40;
                var save = b.Add<SaveVisionImageNodeModel>("Vision.SaveImage", "save", "保存 NG 图");
                save.Frame = b.From<ImageFrame>("img");
                save.Folder = b.Data("output", "ng-images"); save.Condition = EVisionImageSaveCondition.OnlyNg; save.Background = false;
                save.Passed = b.From<bool>("quality", "Passed");
            },
            new[]
            {
                Ok("quality", "第 1 张（清晰）", run: 0),
                Ng("quality", "第 2 张（失焦）", run: 1),
                Ng("quality", "第 3 张（欠曝）", run: 2),
                Produced("save", "保存图像节点"),
            }, runs: 3);

        yield return new VisionCase("2D-02", GroupImage, "多帧平均降噪",
            "同一场景连拍 4 张（噪声 σ≈18），多帧平均后同一块平坦区域的灰度标准差降到约一半。",
            """
            【场景】暗场、高增益或微弱缺陷时，单帧噪声大；物体静止时可以连拍多张取平均。

            【流程】读 4 张图 → 多帧平均（帧 1 + 帧 2..4）→ 两个灰度统计：原图和平均图上同一块平坦区域。

            【原理】独立噪声平均 N 帧，标准差降为 1/√N：4 帧约降一半，8 帧约降到 35%。信号不变，所以信噪比提高。

            【看什么】平均图区域标准差 ≈ 原图的 0.5 倍；均值几乎不变。

            【注意】物体或相机有移动会产生拖影；帧间曝光要一致。帧数越多越慢，一般 4~8 帧。
            """,
            b =>
            {
                for (int i = 1; i <= 4; i++) b.Image("f" + i, b.Data("2d", "average", $"frame_{i}.pgm"), $"读帧{i}");
                var average = b.Analyze<AverageVisionImagesNodeModel>("Vision.AverageImages", "avg", "多帧平均", "f1");
                average.Frame2 = b.From<ImageFrame>("f2"); average.Frame3 = b.From<ImageFrame>("f3"); average.Frame4 = b.From<ImageFrame>("f4");
                b.NewRow();
                var raw = b.Analyze<GrayVisionStatisticsNodeModel>("Vision.GrayStatistics", "raw", "原图噪声", "f1");
                raw.Regions = new() { Rect("平坦区", 560, 300, 80, 80) };
                var smooth = b.Analyze<GrayVisionStatisticsNodeModel>("Vision.GrayStatistics", "smooth", "平均后噪声", "avg");
                smooth.Regions = new() { Rect("平坦区", 560, 300, 80, 80) };
            },
            new[]
            {
                Range("raw", "StandardDeviation", 14, 22, "原图标准差"),
                new VisionCaseCheck("平均图标准差 ≈ 原图的 0.4~0.6 倍", r =>
                {
                    double ratio = r.Number("smooth", "StandardDeviation") / r.Number("raw", "StandardDeviation");
                    return new(ratio is > .4 and < .6, ratio.ToString("F2"));
                }),
            });

        yield return new VisionCase("2D-03", GroupImage, "预处理链：灰度化、中值去椒盐、反相",
            "彩色图上有大量椒盐噪点：转灰度 → 中值滤波去噪 → 反相；统计显示噪点去掉后灰度更集中。",
            """
            【场景】很多检测前要先把图像变成合适的样子：彩色转灰度、去噪、调对比度、反相（让目标变成亮的）。

            【流程】读彩色图 → 预处理（灰度化）→ 预处理（中值 5×5）→ 预处理（反相）→ 灰度统计（中值前/后各一个）。

            【原理】中值滤波取邻域中位数，孤立的黑白点（椒盐）不会影响中位数，被直接替换；边缘基本保留。高斯滤波对高斯噪声更合适，但会把椒盐“抹开”成小斑。

            【看什么】背景区域标准差：中值前很大（椒盐造成），中值后很小；反相后均值 = 255 − 反相前均值。

            【参数】核尺寸要大于噪点尺寸的 2 倍；太大会把细线、小缺陷也滤掉。“增益偏移”和“16 位转 8 位”在同一节点里，按需选择。
            """,
            b =>
            {
                b.Image("img", b.Data("2d", "preprocess", "salt.ppm"), "读彩色图");
                b.Analyze<PreprocessVisionImageNodeModel>("Vision.PreprocessImage", "gray", "转灰度", "img").Operation = EImagePreprocessing.Grayscale;
                var median = b.Analyze<PreprocessVisionImageNodeModel>("Vision.PreprocessImage", "median", "中值去噪", "gray");
                median.Operation = EImagePreprocessing.Median; median.KernelSize = 5;
                b.Analyze<PreprocessVisionImageNodeModel>("Vision.PreprocessImage", "invert", "反相", "median").Operation = EImagePreprocessing.Invert;
                b.NewRow();
                b.Analyze<GrayVisionStatisticsNodeModel>("Vision.GrayStatistics", "before", "去噪前", "gray").Regions = new() { Rect("背景", 560, 420, 100, 80) };
                b.Analyze<GrayVisionStatisticsNodeModel>("Vision.GrayStatistics", "after", "去噪后", "median").Regions = new() { Rect("背景", 560, 420, 100, 80) };
                b.Analyze<GrayVisionStatisticsNodeModel>("Vision.GrayStatistics", "inverted", "反相后", "invert").Regions = new() { Rect("背景", 560, 420, 100, 80) };
            },
            new[]
            {
                Range("before", "StandardDeviation", 20, 200, "去噪前背景标准差（椒盐）"),
                Range("after", "StandardDeviation", 0, 4, "去噪后背景标准差"),
                new VisionCaseCheck("反相后均值 = 255 − 去噪后均值（±1）", r =>
                {
                    double sum = r.Number("after", "Mean") + r.Number("inverted", "Mean");
                    return new(Math.Abs(sum - 255) <= 1, sum.ToString("F2"));
                }),
            });

        yield return new VisionCase("2D-04", GroupImage, "平场校正（暗角补偿）",
            "镜头暗角让四角比中心暗约 30%；用白场图和暗场图校正后，四角与中心背景亮度一致。",
            """
            【场景】广角镜头、环形光或条形光常有中间亮四周暗；直接用固定阈值，四角会误判。

            【流程】读工件图 → 平场校正（白场图 white.pgm、暗场图 dark.pgm）→ 灰度统计：校正前后各取中心和角落背景。

            【原理】每个像素：校正值 = (原值 − 暗场) / (白场 − 暗场) × 目标亮度。白场是同样光照下拍的均匀白板，暗场是盖住镜头拍的图（传感器本底）。“最大增益”限制了很暗的角落被放大过度（噪声也被放大）。

            【看什么】校正前角落均值明显低于中心；校正后两者相差 < 5 灰度。

            【注意】白场要和检测时同一光源、同一曝光、同一焦距，换光源或调光圈后要重拍；白板要干净无纹理。
            """,
            b =>
            {
                b.Image("img", b.Data("2d", "flat", "part.pgm"), "读工件图");
                var flat = b.Analyze<FlatFieldVisionImageNodeModel>("Vision.FlatFieldCorrect", "flat", "平场校正", "img");
                flat.WhiteImagePath = b.Data("2d", "flat", "white.pgm"); flat.DarkImagePath = b.Data("2d", "flat", "dark.pgm"); flat.Target = 200;
                b.NewRow();
                b.Analyze<GrayVisionStatisticsNodeModel>("Vision.GrayStatistics", "rawCenter", "校正前中心", "img").Regions = new() { Rect("中心", 320, 120, 60, 40) };
                b.Analyze<GrayVisionStatisticsNodeModel>("Vision.GrayStatistics", "rawCorner", "校正前角落", "img").Regions = new() { Rect("角落", 50, 40, 60, 40) };
                b.Analyze<GrayVisionStatisticsNodeModel>("Vision.GrayStatistics", "center", "校正后中心", "flat").Regions = new() { Rect("中心", 320, 120, 60, 40) };
                b.Analyze<GrayVisionStatisticsNodeModel>("Vision.GrayStatistics", "corner", "校正后角落", "flat").Regions = new() { Rect("角落", 50, 40, 60, 40) };
            },
            new[]
            {
                new VisionCaseCheck("校正前角落比中心暗 > 25%", r =>
                {
                    double ratio = r.Number("rawCorner", "Mean") / r.Number("rawCenter", "Mean");
                    return new(ratio < .75, ratio.ToString("F2"));
                }),
                new VisionCaseCheck("校正后角落与中心相差 < 5 灰度", r =>
                {
                    double diff = Math.Abs(r.Number("corner", "Mean") - r.Number("center", "Mean"));
                    return new(diff < 5, diff.ToString("F2"));
                }),
            });

        yield return new VisionCase("2D-05", GroupImage, "频带滤波：去掉缓变背景找划痕",
            "背景有大幅度明暗起伏，划痕只比局部背景暗约 28 灰度；高通后用固定阈值就能分出 2 条划痕。",
            """
            【场景】金属拉丝、注塑件、玻璃等表面背景明暗缓慢变化，细划痕对比度低，固定阈值要么漏检要么把背景暗处也选进来。

            【流程】读图 → 频带滤波（低通 σ=1 去噪，高通 σ=15 去背景，增益 3，偏移 128）→ 阈值分割 0..95 → 连通域分析（最小面积 100）。

            【原理】高通 = 原图 − 大尺度高斯模糊图：大于 σ 尺度的起伏被减掉，划痕这种细结构保留；结果加偏移 128 让背景回到中灰。低通 σ 很小时只去掉像素级噪声。

            【看什么】滤波后背景接近 128 且平坦，两条划痕成为暗线，连通域 2 个。

            【参数】高通 σ 要大于缺陷宽度（本例划痕宽 2.5 像素），小于背景起伏尺度（本例约 90 像素）；增益放大对比度，便于设阈值。
            """,
            b =>
            {
                b.Image("img", b.Data("2d", "band", "scratch.pgm"), "读图");
                var filter = b.Analyze<FilterVisionImageNodeModel>("Vision.FilterImage", "band", "频带滤波", "img");
                filter.LowPassSigma = 1; filter.HighPassSigma = 15; filter.Gain = 3; filter.Offset = 128;
                var threshold = b.Analyze<ThresholdVisionRegionNodeModel>("Vision.ThresholdRegion", "region", "暗线分割", "band");
                threshold.MinimumGray = 0; threshold.MaximumGray = 95;
                var blobs = b.Analyze<AnalyzeVisionBlobsNodeModel>("Vision.AnalyzeBlobs", "blobs", "划痕", "band");
                blobs.Mask = b.From<RegionAnalysisResult>("region"); blobs.MinimumGray = 0; blobs.MaximumGray = 255; blobs.MinimumArea = 100;
                b.NewRow();
                var direct = b.Analyze<ThresholdVisionRegionNodeModel>("Vision.ThresholdRegion", "direct", "对照：原图直接分割", "img");
                direct.MinimumGray = 0; direct.MaximumGray = 110;
            },
            new[]
            {
                Equal("blobs", "Count", 2, "滤波后划痕个数"),
                new VisionCaseCheck("对照：原图直接分割选进大片背景（面积 > 1 万像素）", r =>
                {
                    double area = r.Number("direct", "Area");
                    return new(area > 10000, area.ToString("F0"));
                }),
            });

        yield return new VisionCase("2D-06", GroupImage, "图像差分找多余物",
            "与标准样做绝对差，差值大于 40 的区域就是多出来的东西；本例待测图多了一个点。",
            """
            【场景】位置固定、外观一致的产品（PCB、标签、冲压件），与一张标准样比较最直接。

            【流程】读标准样、读待测图 → 图像运算（绝对差）→ 阈值 40..255 → 连通域（最小面积 20）→ 缺陷判定（连通域来源，任何缺陷都 NG）。

            【原理】绝对差 |A − B| 把两张图相同的部分抵消；噪声差值小，真实差异大。运算还有加、减、乘、最小、最大，以及比例和偏移。

            【看什么】差分图上只有一个亮点；连通域 1 个；缺陷判定 NG，列出缺陷位置与面积。

            【注意】要求两图对齐：有位置偏差时先用模板定位 + 坐标随动，或者改用“差异模型”（2D-20）——它用多张合格样学习允许的波动，比单张标准样稳健。
            """,
            b =>
            {
                b.Image("golden", b.Data("2d", "diff", "golden.pgm"), "读标准样");
                b.Image("test", b.Data("2d", "diff", "test.pgm"), "读待测图");
                var combine = b.Analyze<CombineVisionImagesNodeModel>("Vision.CombineImages", "diff", "绝对差", "test");
                combine.FrameB = b.From<ImageFrame>("golden"); combine.Operation = EImageArithmetic.AbsoluteDifference;
                var threshold = b.Analyze<ThresholdVisionRegionNodeModel>("Vision.ThresholdRegion", "region", "差异区域", "diff");
                threshold.MinimumGray = 40; threshold.MaximumGray = 255;
                var blobs = b.Analyze<AnalyzeVisionBlobsNodeModel>("Vision.AnalyzeBlobs", "blobs", "差异块", "diff");
                blobs.Mask = b.From<RegionAnalysisResult>("region"); blobs.MinimumGray = 0; blobs.MaximumGray = 255; blobs.MinimumArea = 20;
                var judge = b.Add<JudgeVisionDefectsNodeModel>("Vision.JudgeDefects", "judge", "缺陷判定");
                judge.Frame = b.From<ImageFrame>("diff"); judge.Source = EVisionDefectSource.Blobs; judge.Blobs = b.From<BlobAnalysisResult>("blobs");
                judge.Code = "多余物"; judge.Grades = new() { new WorkflowVisionDefectGradeRow { Name = "多余物", AllowedCount = 0 } };
            },
            new[] { Equal("blobs", "Count", 1, "差异块个数"), Ng("judge", "缺陷判定") });

        yield return new VisionCase("2D-07", GroupImage, "极坐标展开与旋转摆正",
            "把环形刻度展开成矩形条带（便于沿圆周检测），并把图像绕中心旋转 30°。",
            """
            【场景】瓶口、轴承端面、O 型圈、表盘刻度等环形目标，展开成直条后可以用直线卡尺、投影、OCR 等处理；旋转用于把倾斜的产品摆正给后续算子。

            【流程】读图 → 几何变换（极坐标展开：中心 320,240，内径 80，外径 150，输出 720×70）→ 几何变换（旋转 30°）。

            【原理】展开：输出图的列对应角度（0~360° 均分 720 列，0.5°/列），行对应半径（内径到外径）。旋转：绕中心按双线性插值重采样，输出尺寸可设。中心、角度、半径都可以绑定上游定位结果（例如找圆的圆心和半径），这样产品偏移后展开位置也跟着走。

            【看什么】展开图 720×70，12 条刻度变成 12 段竖条，第一条（0°）最宽；旋转图刻度整体转了 30°。

            【注意】展开时角度方向与图像坐标一致（Y 向下为顺时针）；外径不要超出图像，否则超出部分填“边界值”。
            """,
            b =>
            {
                b.Image("img", b.Data("2d", "polar", "ring.pgm"), "读环形图");
                var polar = b.Analyze<TransformVisionImageNodeModel>("Vision.TransformImage", "polar", "极坐标展开", "img");
                polar.Mode = EVisionImageTransformMode.PolarUnwrap; polar.CenterX = Value(320.0); polar.CenterY = Value(240.0);
                polar.InnerRadius = Value(80.0); polar.OuterRadius = Value(150.0); polar.OutputWidth = 720; polar.OutputHeight = 70;
                var rotate = b.Analyze<TransformVisionImageNodeModel>("Vision.TransformImage", "rotate", "旋转 30°", "img");
                rotate.Mode = EVisionImageTransformMode.Rotate; rotate.CenterX = Value(320.0); rotate.CenterY = Value(240.0);
                rotate.AngleDegrees = Value(30.0); rotate.OutputWidth = 640; rotate.OutputHeight = 480;
            },
            new[]
            {
                Equal("polar", "Image.Info.Width", 720, "展开图宽"),
                Equal("polar", "Image.Info.Height", 70, "展开图高"),
                Equal("rotate", "Image.Info.Width", 640, "旋转图宽"),
            });
    }
}
