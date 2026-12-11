using DP.Vision;
using DP.Vision.Algorithms;
using static DP.WorkFlow.Samples.Cases.VisionCaseBuilder;
using static DP.WorkFlow.Samples.Cases.VisionCaseCheck;
using T = DP.WorkFlow.Samples.Cases.VisionCase3DTruth;

namespace DP.WorkFlow.Samples.Cases;

/// <summary>常用三维应用：锡膏检测、板翘曲、元件缺件浮高、胶线、销钉、箱体尺寸。</summary>
public static partial class VisionCaseLibrary
{
    private const string GroupApplication = "3D 常用应用";

    /// <summary>深度图分析节点读的显示图（连通域等二维节点用它作输入图像）。</summary>
    private static T2 OnHeightMap<T2>(VisionCaseBuilder b, string type, string key, string title, string map) where T2 : AnalyzeVisionFrameNodeModel
    {
        var node = b.Add<T2>(type, key, title);
        node.Frame = b.From<ImageFrame>(map, nameof(WorkflowHeightMap.Display));
        return node;
    }

    private static IEnumerable<VisionCase> ThreeDApplicationCases()
    {
        static WorkflowVisionRoi Paste(int i, string name) => Rect(name, T.PasteCenters[i].X, T.PasteCenters[i].Y, T.PasteWidth + 8, T.PasteHeight + 8);

        yield return new VisionCase("3D-08", GroupApplication, "锡膏检测（SPI）：体积、高度、漏印、少锡",
            "PCB 上 8 块锡膏（1.2 × 0.8 mm，厚 0.12 mm），第 3 块少锡（只有一半厚），第 6 块漏印：拟合板面，按高度分出锡膏，数出块数，再逐块量体积。",
            $"""
            【场景】SMT 印刷后的锡膏检测（SPI）：每块焊盘上的锡膏体积、高度、面积、偏移；少锡/漏印/连锡会导致虚焊或短路。同样的流程可用于点胶点、凸点（Bump）检测。

            【流程】读深度图 → 拟合板面（整图 RANSAC，锡膏是离群点）→ 高度阈值（高出板面 0.04 mm 的点）→ 连通域（以阈值区域为掩码，面积 ≥ 50 像素）→ 高度测量 × 3（焊盘 1/3/6：体积(凸)，相对板面，判定 0.09~0.14 mm³）。

            【原理】体积(凸) = Σ（高出基准面的高度 × 像素面积），像素面积 = 0.05 × 0.05 mm²；所以基准面一定要拟合准（板面倾斜、翘曲都会直接变成体积误差）。高度阈值把“高于板面”的点选出来，连通域把它们分块计数，漏印的焊盘不会出现在结果里。

            【看什么】连通域 7 块（8 块里漏印 1 块）；焊盘 1 体积 ≈ {T.PasteVolume:F3} mm³（OK）；焊盘 3 少锡 ≈ 一半（NG）；焊盘 6 漏印 ≈ 0（NG）。点云页能看到 3D 形貌。

            【参数】实际生产里每块焊盘一个 ROI，体积判定一般按钢网开口体积的 70%~130%；高度阈值要高于板面噪声和阻焊层厚度，低于最薄锡膏。
            """,
            b =>
            {
                var read = b.Add<ReadVisionHeightMapNodeModel>("Vision3D.ReadHeightMap", "read", "读深度图");
                read.FilePath = b.Data("3d", "spi.tif"); read.HasInvalidValue = false;
                Height<FitVisionPlaneNodeModel>(b, "Vision3D.FitPlane", "board", "拟合板面", "read", Rect("板面", 200, 150, 390, 290)).DistanceThreshold = .02;
                var paste = Height<VisionHeightThresholdNodeModel>(b, "Vision3D.HeightThreshold", "paste", "锡膏区域", "read");
                paste.ReferencePlane = b.From<WorkflowPlaneFit>("board"); paste.Lower = .04;
                var blobs = OnHeightMap<AnalyzeVisionBlobsNodeModel>(b, "Vision.AnalyzeBlobs", "blobs", "锡膏分块", "read");
                blobs.Mask = b.From<RegionAnalysisResult>("paste"); blobs.MinimumGray = 0; blobs.MaximumGray = 255; blobs.MinimumArea = 50;
                b.NewRow();
                foreach (var (key, index, title) in new[] { ("pad1", 0, "焊盘 1 体积"), ("pad3", 2, "焊盘 3 体积"), ("pad6", 5, "焊盘 6 体积") })
                {
                    var volume = Height<MeasureVisionHeightNodeModel>(b, "Vision3D.MeasureHeight", key, title, "read", Paste(index, "焊盘 " + (index + 1)));
                    volume.ReferencePlane = b.From<WorkflowPlaneFit>("board"); volume.Statistic = EHeightStatistic.VolumeAbove;
                    volume.JudgeLimits = true; volume.Lower = .09; volume.Upper = .14;
                }
            },
            new[]
            {
                Equal("blobs", "Count", 7, "锡膏块数（漏印 1 块）"),
                Ok("pad1", "焊盘 1 体积 OK"),
                Range("pad1", "Value", T.PasteVolume * .95, T.PasteVolume * 1.05, $"焊盘 1 体积（真值 {T.PasteVolume:F4}）"),
                Ng("pad3", "焊盘 3 少锡 NG"),
                Range("pad3", "Value", T.PasteVolume * .45, T.PasteVolume * .55, "焊盘 3 体积 ≈ 一半"),
                Ng("pad6", "焊盘 6 漏印 NG"),
                Range("pad6", "Value", 0, .01, "焊盘 6 体积 ≈ 0"),
            });

        bool[] flat = { true, false };
        yield return new VisionCase("3D-09", GroupApplication, "板翘曲 / 平面度（逐块来料）",
            $"两块板依次进来，都放得不水平（倾斜约 0.6°）：第 1 块翘曲 {T.Warps[0]} mm（OK），第 2 块 {T.Warps[1]} mm（NG）。平面度要去掉倾斜再算，否则“放歪”也会被当成翘曲。",
            """
            【场景】PCB/FPC、玻璃盖板、钣金件、电池壳来料的翘曲（Warpage）和平面度检测；回流焊前后的板弯板翘。

            【流程】读深度图（文件夹模式，每次一块）→ 拟合基准面（看倾角，≤ 2° OK）→ 高度测量（平面度，≤ 0.1 mm 判定）→ 高度测量（峰谷值，不判定，对比用）。

            【原理】平面度 = 区域内的点到其“最小二乘平面”的最大正偏差 − 最大负偏差，与零件怎么摆放无关；峰谷值 = 最高 − 最低，包含了倾斜。本例倾斜 0.0005 mm/像素 × 400 像素 ≈ 0.2 mm，所以第 1 块峰谷值远大于平面度。基准面拟合给出倾角（相对水平面），可用来判断放置是否到位。

            【看什么】第 1 次运行：平面度 ≈ 0.05（OK），峰谷值 ≈ 0.22（含倾斜）；第 2 次：平面度 ≈ 0.19（NG）。点云页的 3D 视图能看到碗形翘曲。

            【注意】翘曲标准有的按“对角线长度的百分比”给（IPC-A-610：0.75%），换算成 mm 再填上下限；ROI 要避开板边倒角和元件。
            """,
            b =>
            {
                var read = b.Add<ReadVisionHeightMapNodeModel>("Vision3D.ReadHeightMap", "read", "逐块读深度图");
                read.SourceMode = EWorkflow3DFileSource.Folder; read.FolderPath = b.Data("3d", "warp"); read.Loop = true; read.HasInvalidValue = false;
                var plane = Height<FitVisionPlaneNodeModel>(b, "Vision3D.FitPlane", "plane", "基准面与倾角", "read", Rect("板面", 200, 150, 380, 280));
                plane.DistanceThreshold = 1; plane.MaximumTiltDegrees = 2;
                var flatness = Height<MeasureVisionHeightNodeModel>(b, "Vision3D.MeasureHeight", "flatness", "平面度", "read", Rect("板面", 200, 150, 380, 280));
                flatness.Statistic = EHeightStatistic.Flatness; flatness.JudgeLimits = true; flatness.Lower = 0; flatness.Upper = .1;
                var pv = Height<MeasureVisionHeightNodeModel>(b, "Vision3D.MeasureHeight", "pv", "峰谷值（含倾斜）", "read", Rect("板面", 200, 150, 380, 280));
                pv.Statistic = EHeightStatistic.PeakToValley;
            },
            flat.Select((ok, i) => ok ? Ok("flatness", "第 1 块平面度 OK", i) : Ng("flatness", "第 2 块平面度 NG", i))
                .Append(Ok("plane", "倾角 ≤ 2°", 0))
                .Append(Range("flatness", "Value", .02, .06, "第 1 块平面度", 0))
                .Append(Range("flatness", "Value", .14, .22, "第 2 块平面度", 1))
                .Append(new VisionCaseCheck("峰谷值比平面度大 0.1 以上（倾斜被算进去了）", r => new(r.Number("pv", "Value") > r.Number("flatness", "Value") + .1,
                    $"{r.Number("pv", "Value"):F3} vs {r.Number("flatness", "Value"):F3}"), 0))
                .ToList(), runs: 2);

        static WorkflowVisionRoi Chip(int i) => Rect("元件 " + (i + 1), T.ChipCenters[i].X, T.ChipCenters[i].Y, T.ChipWidth - 8, T.ChipHeight - 8);
        yield return new VisionCase("3D-10", GroupApplication, "元件缺件、浮高、错件（贴片后检测）",
            "6 个片式元件（2.0 × 1.2 mm，高 0.8 mm）：第 2 个缺件，第 5 个一端翘起（浮高/立碑前兆），第 6 个高度只有 0.5（错件）。只用高度就能把三种缺陷都找出来。",
            """
            【场景】贴片/回流后的 3D AOI：缺件、浮高、立碑、错件（厚度不同）、极性反（有凸台的元件）；连接器/屏蔽罩的浮高。2D 图像对“浮高”和“同色错件”很难判断，3D 高度最直接。

            【流程】读深度图 → 深度图滤波 → 拟合板面 → 高度阈值（高出板面 0.7~0.9 mm，即“高度正确的元件”）→ 连通域 → 按面积筛选（≥ 860 像素，约整颗元件的 90%）→ 3 个高度测量：元件 1 中位数（0.7~0.9）、元件 2 中位数（缺件）、元件 5 峰谷值（≤ 0.1 判定，看是否翘起）。

            【原理】阈值带只选“高度对”的点：缺件没有点，错件（0.5）整颗落在带外，翘起的元件只有一部分落在带内，面积筛选再把它去掉，所以最后数到的就是“合格的元件数”。单颗元件上：中位数判断高度（有没有、厚度对不对），峰谷值/平面度判断是否平贴。

            【看什么】筛选后 3 颗（6 颗里 3 颗有问题）；元件 1 高度 ≈ 0.80（OK）；元件 2 ≈ 0（NG，缺件）；元件 5 峰谷值 ≈ 0.3（NG，浮高）。

            【参数】ROI 比元件小一圈，避开边缘斜坡；阈值带宽度要大于高度噪声和元件公差。
            """,
            b =>
            {
                var read = b.Add<ReadVisionHeightMapNodeModel>("Vision3D.ReadHeightMap", "read", "读深度图");
                read.FilePath = b.Data("3d", "chips.tif"); read.HasInvalidValue = false;
                var filter = b.Add<FilterVisionHeightMapNodeModel>("Vision3D.FilterHeightMap", "filter", "滤波");
                filter.HeightMap = b.From<WorkflowHeightMap>("read");
                Height<FitVisionPlaneNodeModel>(b, "Vision3D.FitPlane", "board", "拟合板面", "filter", Rect("板面", 200, 150, 390, 290)).DistanceThreshold = .03;
                var band = Height<VisionHeightThresholdNodeModel>(b, "Vision3D.HeightThreshold", "band", "高度正确的区域", "filter");
                band.ReferencePlane = b.From<WorkflowPlaneFit>("board"); band.Lower = .7; band.UseUpper = true; band.Upper = .9;
                b.NewRow();
                var blobs = OnHeightMap<AnalyzeVisionBlobsNodeModel>(b, "Vision.AnalyzeBlobs", "blobs", "元件分块", "filter");
                blobs.Mask = b.From<RegionAnalysisResult>("band"); blobs.MinimumGray = 0; blobs.MaximumGray = 255; blobs.MinimumArea = 100;
                var select = OnHeightMap<SelectVisionBlobsNodeModel>(b, "Vision.SelectBlobs", "select", "整颗元件", "filter");
                select.Blobs = b.From<BlobAnalysisResult>("blobs"); select.MinimumArea = 860;
                b.NewRow();
                var chip1 = Height<MeasureVisionHeightNodeModel>(b, "Vision3D.MeasureHeight", "chip1", "元件 1 高度", "filter", Chip(0));
                chip1.ReferencePlane = b.From<WorkflowPlaneFit>("board"); chip1.JudgeLimits = true; chip1.Lower = .7; chip1.Upper = .9;
                var chip2 = Height<MeasureVisionHeightNodeModel>(b, "Vision3D.MeasureHeight", "chip2", "元件 2 高度（缺件）", "filter", Chip(1));
                chip2.ReferencePlane = b.From<WorkflowPlaneFit>("board"); chip2.JudgeLimits = true; chip2.Lower = .7; chip2.Upper = .9;
                var chip5 = Height<MeasureVisionHeightNodeModel>(b, "Vision3D.MeasureHeight", "chip5", "元件 5 是否平贴", "filter", Chip(4));
                chip5.ReferencePlane = b.From<WorkflowPlaneFit>("board"); chip5.Statistic = EHeightStatistic.PeakToValley;
                chip5.JudgeLimits = true; chip5.Lower = 0; chip5.Upper = .1;
            },
            new[]
            {
                Equal("select", "Count", 3, "整颗、高度正确的元件 = 3"),
                Ok("chip1", "元件 1 OK"),
                Range("chip1", "Value", .78, .82, "元件 1 高度（0.80）"),
                Ng("chip2", "元件 2 缺件 NG"),
                Range("chip2", "Value", -.02, .02, "元件 2 高度 ≈ 0"),
                Ng("chip5", "元件 5 浮高 NG"),
                Range("chip5", "Value", .25, .4, "元件 5 一端翘起（峰谷值）"),
            });

        yield return new VisionCase("3D-11", GroupApplication, "胶线检测：胶高、断胶、胶量",
            $"一条直胶线（高 {T.BeadHeight} mm，宽 1.5 mm），中间断了 1 mm：截面曲线量胶高，高度阈值 + 连通域找断胶，体积量胶量。",
            $"""
            【场景】点胶/涂胶（手机中框、电池包、车灯、挡风玻璃）后检测胶高、胶宽、断胶、溢胶和胶量；焊缝外观同理。

            【流程】读深度图 → 拟合基准面（胶线两侧各一条 ROI）→ 截面曲线（横跨胶线，最高值相对基准面，0.5~0.7 判定）→ 高度阈值（高出 0.2 mm，限定在胶线 ROI）→ 连通域（数段数：1 段正常，≥ 2 段即断胶）→ 高度测量（胶线 ROI 的体积(凸)）。

            【原理】截面曲线横跨胶线取样，峰值就是胶高，曲线在阈值处的宽度就是胶宽（截面面板可以直接看）。胶线连续时阈值区域是一整块，断开处高度回到基准面，连通域变成两块；断胶位置 = 两块之间的空隙。胶量 = 体积(凸)，等于截面积 × 长度。

            【看什么】胶高 ≈ 0.60（OK）；连通域 2 块（断胶，NG）；胶量 ≈ {T.BeadVolume:F2} mm³（抛物线截面积 2/3 × 高 × 宽 × 有胶长度 15 mm）。

            【注意】真实胶线是曲线，实际做法是沿轨迹每隔一段放一条截面（或用定位跟随让 ROI 跟着产品走）；基准面 ROI 要离胶线足够远，避开溢胶。
            """,
            b =>
            {
                var read = b.Add<ReadVisionHeightMapNodeModel>("Vision3D.ReadHeightMap", "read", "读深度图");
                read.FilePath = b.Data("3d", "bead.tif"); read.HasInvalidValue = false;
                Height<FitVisionPlaneNodeModel>(b, "Vision3D.FitPlane", "plane", "拟合基准面", "read", Rect("上侧", 200, 35, 380, 40), Rect("下侧", 200, 165, 380, 40)).DistanceThreshold = .02;
                var profile = Height<MeasureVisionProfileNodeModel>(b, "Vision3D.MeasureProfile", "profile", "胶高（截面）", "read", Rect("截面", 120, 100, 6, 80));
                profile.ReferencePlane = b.From<WorkflowPlaneFit>("plane"); profile.Statistic = EProfileStatistic.Max;
                profile.JudgeLimits = true; profile.Lower = .5; profile.Upper = .7;
                b.NewRow();
                var bead = Height<VisionHeightThresholdNodeModel>(b, "Vision3D.HeightThreshold", "bead", "胶线区域", "read", Rect("胶线", 200, 100, 360, 50));
                bead.ReferencePlane = b.From<WorkflowPlaneFit>("plane"); bead.Lower = .2;
                var blobs = OnHeightMap<AnalyzeVisionBlobsNodeModel>(b, "Vision.AnalyzeBlobs", "segments", "胶线段数", "read");
                blobs.Mask = b.From<RegionAnalysisResult>("bead"); blobs.MinimumGray = 0; blobs.MaximumGray = 255; blobs.MinimumArea = 100;
                var volume = Height<MeasureVisionHeightNodeModel>(b, "Vision3D.MeasureHeight", "volume", "胶量", "read", Rect("胶线", 200, 100, 360, 50));
                volume.ReferencePlane = b.From<WorkflowPlaneFit>("plane"); volume.Statistic = EHeightStatistic.VolumeAbove;
            },
            new[]
            {
                Ok("profile", "胶高 0.5~0.7"),
                Range("profile", "Value", .57, .63, $"胶高（真值 {T.BeadHeight}）"),
                Equal("segments", "Count", 2, "胶线断成 2 段（断胶）"),
                Range("volume", "Value", T.BeadVolume * .95, T.BeadVolume * 1.05, $"胶量（真值 {T.BeadVolume:F2} mm³）"),
            });

        yield return new VisionCase("3D-12", GroupApplication, "销钉：直径、垂直度、高度（圆柱拟合）",
            $"底板上一根销钉（直径 {2 * T.PinRadius} mm，长 {T.PinLength} mm），向一侧歪了 {T.PinTiltDegrees}°：裁掉底板，圆柱拟合得到直径和轴线方向，轴线与底板法向的夹角就是垂直度误差。",
            """
            【场景】压装销钉、PIN 针、螺柱、轴类零件的直径、垂直度/歪斜、露出高度；管路、圆柱电芯的位置和方向（抓取）。

            【流程】读点云 → 点云滤波（裁剪 z ≥ 1 mm，去掉底板）→ 形状拟合（圆柱，半径 1~10，内点阈值 0.05，半径判定 2.95~3.05）。本例底板就是 z = 0 平面，轴方向与 Z 轴的夹角即垂直度误差。

            【原理】圆柱拟合先用带法向的点对采样得到候选轴线（两点法向的叉乘就是轴向），按“到圆柱面距离 ≤ 阈值”数内点，最多的候选再用几何距离最小二乘精修。结果给出轴上一点、轴方向、半径和内点沿轴的长度。垂直度 = 轴方向与底板法向的夹角（底板不水平时，先拟合底板平面再算夹角）。

            【看什么】半径 ≈ 3.00（OK）；轴线倾斜 ≈ 4.0°；内点沿轴长度 ≈ 19 mm（裁掉了底部 1 mm）。顶面的点不是圆柱内点，拟合时自动排除。

            【注意】点云只覆盖圆柱一侧（单相机）时也能拟合，但半径误差会变大，可用“最小/最大半径”约束；阈值要大于点云噪声的 3 倍左右。
            """,
            b =>
            {
                var read = b.Add<ReadVisionPointCloudNodeModel>("Vision3D.ReadPointCloud", "read", "读点云");
                read.FilePath = b.Data("3d", "pin.ply");
                var crop = b.Add<FilterVisionPointCloudNodeModel>("Vision3D.FilterPointCloud", "crop", "去掉底板");
                crop.Cloud = b.From<WorkflowPointCloud>("read");
                crop.Crop = true; crop.MinX = -50; crop.MaxX = 50; crop.MinY = -50; crop.MaxY = 50; crop.MinZ = 1; crop.MaxZ = 100;
                var pin = b.Add<FitVisionPrimitiveNodeModel>("Vision3D.FitPrimitive", "pin", "拟合销钉（圆柱）");
                pin.Cloud = b.From<WorkflowPointCloud>("crop"); pin.Kind = EPrimitiveKind.Cylinder; pin.DistanceThreshold = .05;
                pin.MinRadius = 1; pin.MaxRadius = 10; pin.JudgeRadius = true; pin.RadiusLower = 2.95; pin.RadiusUpper = 3.05;
            },
            new[]
            {
                Ok("pin", "直径判定"),
                Range("pin", "Radius", 2.97, 3.03, $"半径（真值 {T.PinRadius}）"),
                Near("轴线倾斜（°）", r => TiltDegrees((Point3D)r.Member("pin", "Direction")!), T.PinTiltDegrees, .3),
                Range("pin", "Length", 17.5, 20.5, "内点沿轴长度"),
            });

        yield return new VisionCase("3D-13", GroupApplication, "箱体尺寸与体积（物流 / 拆垛）",
            $"相机从上往下拍地面上的两个箱子：大箱 {T.BoxLength}×{T.BoxWidth}×{T.BoxHeight} mm（转了 {T.BoxYaw}°）和一个小包裹。聚类分出箱子，最小外接框给长宽；点云转深度图后相对地面量高；长×宽×高得体积。",
            """
            【场景】物流称重量方（DWS）、拆码垛前的箱体尺寸与位置、来料尺寸复核；托盘上货物的超高/超宽检测。

            【流程】读点云 → 点云滤波（裁掉 z < 20 mm 的地面）→ 聚类（距离 8 mm，≥ 200 点；按点数排序，第 1 个是大箱）→ 点云转深度图（4 mm 网格）→ 拟合地面（两块地面 ROI）→ 高度测量（大箱顶面中位数，相对地面）。

            【原理】俯视相机只看得到箱子顶面：聚类结果的“长/宽”来自顶面点的最小外接框（OBB），与箱子在地上怎么转都无关；高度来自顶面到地面的距离（地面可能不水平，所以先拟合地面）。点云转深度图后可以像图像一样画 ROI，深度图的像素 = (x − 最小 x) / 间距。

            【看什么】聚类 2 个（大箱 + 小包裹）；大箱长 ≈ 300、宽 ≈ 200（顶面采样 2 mm，误差在 ±4 mm 内）；箱高 ≈ 150；体积 ≈ 9.0 L。选中的聚类在点云页有外接框和坐标轴，可直接作为抓取位姿。

            【注意】箱子贴在一起时聚类会把它们连成一块，需要更小的聚类距离或按顶面高度分层；软包/变形箱用顶面的 95 分位高度更稳。
            """,
            b =>
            {
                var read = b.Add<ReadVisionPointCloudNodeModel>("Vision3D.ReadPointCloud", "read", "读点云");
                read.FilePath = b.Data("3d", "boxes.ply");
                var crop = b.Add<FilterVisionPointCloudNodeModel>("Vision3D.FilterPointCloud", "crop", "去掉地面");
                crop.Cloud = b.From<WorkflowPointCloud>("read");
                crop.Crop = true; crop.MinX = -1000; crop.MaxX = 1000; crop.MinY = -1000; crop.MaxY = 1000; crop.MinZ = 20; crop.MaxZ = 2000;
                var cluster = b.Add<ClusterVisionPointCloudNodeModel>("Vision3D.ClusterPointCloud", "boxes", "分出箱子");
                cluster.Cloud = b.From<WorkflowPointCloud>("crop"); cluster.Tolerance = 8; cluster.MinPoints = 200;
                cluster.JudgeCount = true; cluster.MinCount = 2; cluster.MaxCount = 2;
                b.NewRow();
                var map = b.Add<VisionPointCloudToHeightMapNodeModel>("Vision3D.PointCloudToHeightMap", "map", "转深度图");
                map.Cloud = b.From<WorkflowPointCloud>("read"); map.ScaleX = 4;
                Height<FitVisionPlaneNodeModel>(b, "Vision3D.FitPlane", "floor", "拟合地面", "map", Rect("地面 1", 15, 15, 20, 20), Rect("地面 2", 140, 110, 16, 20)).DistanceThreshold = 2;
                var height = Height<MeasureVisionHeightNodeModel>(b, "Vision3D.MeasureHeight", "height", "箱高", "map", Rect("箱顶", 80, 60, 30, 30));
                height.ReferencePlane = b.From<WorkflowPlaneFit>("floor");
            },
            new[]
            {
                Ok("boxes", "聚类 2 个"),
                Range("boxes", "Clusters[0].Length", T.BoxLength - 4, T.BoxLength + 4, $"大箱长（{T.BoxLength}）"),
                Range("boxes", "Clusters[0].Width", T.BoxWidth - 4, T.BoxWidth + 4, $"大箱宽（{T.BoxWidth}）"),
                Range("height", "Value", T.BoxHeight - 1, T.BoxHeight + 1, $"箱高（{T.BoxHeight}）"),
                Near("体积（L）", r => r.Number("boxes", "Clusters[0].Length") * r.Number("boxes", "Clusters[0].Width") * r.Number("height", "Value") / 1e6,
                    T.BoxLength * T.BoxWidth * T.BoxHeight / 1e6, .4),
            });
    }

    private static double TiltDegrees(Point3D direction)
    {
        double norm = Math.Sqrt(direction.X * direction.X + direction.Y * direction.Y + direction.Z * direction.Z);
        return Math.Acos(Math.Min(1, Math.Abs(direction.Z) / norm)) * 180 / Math.PI;
    }
}
