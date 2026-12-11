using System.IO;
using DP.Vision;
using DP.Vision.Algorithms;
using static DP.WorkFlow.Samples.Cases.VisionCaseBuilder;
using static DP.WorkFlow.Samples.Cases.VisionCaseCheck;

namespace DP.WorkFlow.Samples.Cases;

public static partial class VisionCaseLibrary
{
    private const string GroupHeight = "3D 深度图";
    private const string GroupCloud = "3D 点云与机器人";

    private static T Height<T>(VisionCaseBuilder b, string type, string key, string title, string map, params WorkflowVisionRoi[] regions) where T : AnalyzeVisionHeightMapNodeModel
    {
        var node = b.Add<T>(type, key, title);
        node.HeightMap = b.From<WorkflowHeightMap>(map);
        node.Regions.Clear(); node.Regions.AddRange(regions);
        return node;
    }

    private static VisionCaseCheck PoseNear(string key, string member, Func<Pose3D> expected, double tolerance, string label) =>
        new($"{label}：位置误差 < {tolerance} mm", r =>
        {
            var pose = r.Member(key, member) as Pose3D ?? throw new InvalidOperationException("没有位姿。");
            double error = pose.DistanceTo(expected()).Translation;
            return new(error < tolerance, error.ToString("F3") + " mm");
        });

    private static IEnumerable<VisionCase> ThreeDCases()
    {
        yield return new VisionCase("3D-01", GroupHeight, "深度图：台阶高度、高度阈值、焊盘共面度、拉平",
            "零件深度图（底面倾斜、有噪声和空洞）：滤波补洞，拟合底面，测凸台台阶 0.5 mm，按高度选出凸起区域，测 4 个焊盘共面度，再把整图拉平。",
            """
            【场景】3D 线激光/结构光相机输出的深度图（每个像素是高度），测段差、高度、平面度、共面度（BGA/连接器引脚）。

            【流程】读深度图（TIFF，0.05 mm/像素）→ 深度图滤波（补 ≤ 8 像素的空洞，3×3 中值去噪）→ 拟合平面（底面 ROI，RANSAC，阈值 0.02 mm）→ 测高（参考区）→ 测高（凸台，相对参考区，0.45~0.55 判定）→ 高度阈值（高于底面 0.1 mm）→ 共面度（4 个焊盘，座落面）→ 拉平（减去底面）→ 测高（拉平后的凸台）。

            【原理】底面倾斜时直接用绝对高度会随位置变化，所以先拟合基准面，高度都相对它计算；“相对参考测量”再消除两区域之间的系统差。共面度：每个焊盘取一个特征高度（默认 95 分位），按座落面（JEDEC：器件放在平面上，最低的三个点支撑）算每个焊盘到座落面的距离，最大值为共面度。拉平 = 每个像素减去基准面高度，后续节点可直接用绝对值。

            【看什么】凸台台阶 0.50 mm（OK）；高度阈值选出凸台、焊盘、小凸点；共面度 ≈ 0.02 mm（OK）；拉平后凸台直接测 ≈ 0.5 mm。节点窗口有伪彩色深度图和“点云”页（3D 视图），共面度节点在点云页画出座落面。

            【注意】空洞（无效点）不参与计算；有效点比例低于“最小有效比例”时判失败。滤波核太大会把台阶边缘磨圆，测量 ROI 要离边缘留余量。
            """,
            b =>
            {
                var read = b.Add<ReadVisionHeightMapNodeModel>("Vision3D.ReadHeightMap", "read", "读深度图");
                read.FilePath = b.Data("3d", "part.tif"); read.HasInvalidValue = false;
                var filter = b.Add<FilterVisionHeightMapNodeModel>("Vision3D.FilterHeightMap", "filter", "滤波补洞");
                filter.HeightMap = b.From<WorkflowHeightMap>("read");
                var plane = Height<FitVisionPlaneNodeModel>(b, "Vision3D.FitPlane", "plane", "拟合底面", "filter", Rect("底面", 110, 80, 160, 100));
                plane.DistanceThreshold = .02;
                var reference = Height<MeasureVisionHeightNodeModel>(b, "Vision3D.MeasureHeight", "reference", "参考区高度", "filter", Rect("参考区", 200, 80, 30, 60));
                reference.ReferencePlane = b.From<WorkflowPlaneFit>("plane");
                var step = Height<MeasureVisionHeightNodeModel>(b, "Vision3D.MeasureHeight", "step", "凸台台阶", "filter", Rect("凸台", 280, 80, 80, 60));
                step.ReferencePlane = b.From<WorkflowPlaneFit>("plane"); step.ReferenceMeasurement = b.From<WorkflowHeightMeasurement>("reference");
                step.JudgeLimits = true; step.Lower = .45; step.Upper = .55;
                b.NewRow();
                var threshold = Height<VisionHeightThresholdNodeModel>(b, "Vision3D.HeightThreshold", "raised", "凸起区域", "filter");
                threshold.ReferencePlane = b.From<WorkflowPlaneFit>("plane"); threshold.Lower = .1;
                var pads = Height<MeasureVisionCoplanarityNodeModel>(b, "Vision3D.Coplanarity", "pads", "焊盘共面度", "filter",
                    Rect("焊盘1", 60, 200, 16, 16), Rect("焊盘2", 140, 200, 16, 16), Rect("焊盘3", 60, 260, 16, 16), Rect("焊盘4", 140, 260, 16, 16));
                pads.MaxCoplanarity = .05;
                var flat = b.Add<FlattenVisionHeightMapNodeModel>("Vision3D.FlattenHeightMap", "flat", "拉平");
                flat.HeightMap = b.From<WorkflowHeightMap>("filter"); flat.ReferencePlane = b.From<WorkflowPlaneFit>("plane");
                Height<MeasureVisionHeightNodeModel>(b, "Vision3D.MeasureHeight", "flatStep", "拉平后凸台", "flat", Rect("凸台", 280, 80, 80, 60));
            },
            new[]
            {
                Ok("step", "凸台台阶 0.45~0.55"),
                Range("step", "Median", .49, .51, "台阶中位数（真值 0.5）"),
                Ok("pads", "共面度 ≤ 0.05"),
                Range("pads", "Coplanarity", .01, .03, "共面度（真值 0.02）"),
                Range("flatStep", "Median", .48, .52, "拉平后凸台高度"),
            });

        yield return new VisionCase("3D-02", GroupHeight, "截面曲线与间隙面差",
            "两块板之间有 1 mm 的缝，右板比左板高 0.2 mm：沿一条截面取高度曲线，测缝宽（间隙）和高低差（面差）。",
            """
            【场景】车身/手机中框/外壳装配的间隙面差（Gap & Flush）、密封胶条截面、焊缝截面。

            【流程】读深度图 → 截面曲线（ROI = 细长矩形，沿长边取曲线，短边方向平均；峰谷值判定 0.5~1.2）→ 间隙面差（同一截面；间隙 0.9~1.1，面差 0.15~0.25）。

            【原理】截面曲线把 ROI 沿长度方向按步长取样，每个位置在宽度方向取平均（抑制噪声）。间隙面差在曲线两侧各拟合一段直线（左右表面），用“间隙深度”找出两侧边缘（表面下降超过该深度的位置），间隙 = 两边缘距离，面差 = 右表面在缝中点处相对左表面的高度差。

            【看什么】间隙 ≈ 1.0 mm，面差 ≈ 0.2 mm，两项都 OK；节点窗口的“截面曲线”面板画出曲线、两侧拟合线（绿色虚线）和边缘标记（橙色）。

            【参数】表面长度：两侧各取多长拟合表面（要避开圆角）；间隙深度：低于表面多少算进入缝里。
            """,
            b =>
            {
                var read = b.Add<ReadVisionHeightMapNodeModel>("Vision3D.ReadHeightMap", "read", "读深度图");
                read.FilePath = b.Data("3d", "gap.tif"); read.HasInvalidValue = false;
                var profile = Height<MeasureVisionProfileNodeModel>(b, "Vision3D.MeasureProfile", "profile", "截面曲线", "read", Rect("截面", 150, 60, 280, 6));
                profile.Step = 1; profile.JudgeLimits = true; profile.Lower = .5; profile.Upper = 1.2;
                var gap = Height<MeasureVisionGapFlushNodeModel>(b, "Vision3D.GapFlush", "gap", "间隙面差", "read", Rect("截面", 150, 60, 280, 6));
                gap.JudgeGap = true; gap.GapLower = .9; gap.GapUpper = 1.1; gap.JudgeFlush = true; gap.FlushLower = .15; gap.FlushUpper = .25;
            },
            new[] { Ok("profile", "截面峰谷值"), Ok("gap", "间隙面差"), Range("gap", "Gap", .9, 1.1, "间隙（真值 1.0）"), Range("gap", "Flush", .15, .25, "面差（真值 0.2）") });

        bool[] verdicts = { true, true, true, false, true, true };
        yield return new VisionCase("3D-03", GroupHeight, "逐帧读深度图（模拟 3D 相机连续采集）",
            "文件夹里 5 帧深度图，每运行一次读下一帧（循环）；凸台高度 0.50/0.52/0.48/0.58/0.51，第 4 帧超差 NG。",
            """
            【场景】没有接 3D 相机时，用保存下来的一批深度图回放验证流程；或者离线复判。

            【流程】读深度图（文件夹模式，循环）→ 拟合底面 → 测凸台高度（0.45~0.55 判定）。

            【原理】文件夹模式按文件名排序，每次运行取下一张，到末尾后从头开始（勾“循环”）；勾“每次运行从头开始”则每次都读第一张。点云读取节点有同样的文件夹模式。

            【看什么】连续运行 6 次：OK、OK、OK、NG、OK、OK（第 6 次又回到第 1 帧）。
            """,
            b =>
            {
                var read = b.Add<ReadVisionHeightMapNodeModel>("Vision3D.ReadHeightMap", "read", "逐帧读深度图");
                read.SourceMode = EWorkflow3DFileSource.Folder; read.FolderPath = b.Data("3d", "frames"); read.Loop = true; read.HasInvalidValue = false;
                var plane = Height<FitVisionPlaneNodeModel>(b, "Vision3D.FitPlane", "plane", "拟合底面", "read", Rect("底面", 110, 80, 160, 100));
                plane.DistanceThreshold = .02;
                var step = Height<MeasureVisionHeightNodeModel>(b, "Vision3D.MeasureHeight", "step", "凸台高度", "read", Rect("凸台", 280, 80, 80, 60));
                step.ReferencePlane = b.From<WorkflowPlaneFit>("plane"); step.JudgeLimits = true; step.Lower = .45; step.Upper = .55;
            },
            verdicts.Select((ok, i) => ok ? Ok("step", $"第 {i + 1} 次", i) : Ng("step", $"第 {i + 1} 次（第 4 帧 0.58）", i)).ToList(), runs: 6);

        yield return new VisionCase("3D-04", GroupHeight, "灰度编码深度图转换",
            "有的 3D 相机输出 8/16 位灰度图（灰度 × 系数 = 高度）：转成深度图后，与原生深度图一样测高。",
            """
            【场景】相机 SDK 只给 16 位 PNG/TIFF（或 8 位），需要按相机说明的 Z 系数、偏移换成毫米。

            【流程】读图（普通图像节点）→ 灰度图转深度图（Z = 灰度 × 0.01 + 0，XY 像素当量 0.05 mm，灰度 0 不是无效值）→ 拟合底面 → 测凸台高度。

            【原理】转换后得到与“读深度图”相同的深度图数据（高度 + 伪彩色显示图），后面所有深度图节点通用。“无效值”用于标记相机没测到的点（常见 0 或 65535）。

            【看什么】凸台高度 = (150 − 100) × 0.01 = 0.50 mm。
            """,
            b =>
            {
                b.Image("img", b.Data("3d", "gray-height.pgm"), "读灰度编码图");
                var convert = b.Add<VisionHeightMapFromImageNodeModel>("Vision3D.HeightMapFromImage", "map", "转深度图");
                convert.Frame = b.From<ImageFrame>("img");
                convert.ZScale = .01; convert.HasInvalidValue = false; convert.ScaleX = .05; convert.ScaleY = .05;
                Height<FitVisionPlaneNodeModel>(b, "Vision3D.FitPlane", "plane", "拟合底面", "map", Rect("底面", 60, 150, 60, 200)).DistanceThreshold = .05;
                var step = Height<MeasureVisionHeightNodeModel>(b, "Vision3D.MeasureHeight", "step", "凸台高度", "map", Rect("凸台", 200, 150, 60, 60));
                step.ReferencePlane = b.From<WorkflowPlaneFit>("plane");
            },
            new[] { Range("step", "Median", .48, .52, "凸台高度（0.50）") });

        yield return new VisionCase("3D-05", GroupCloud, "点云：滤波、法向、聚类、拟合球、转深度图",
            "桌面上的工件和两个标准球：裁剪去桌面、去离群点，估计法向，欧氏聚类得到 3 个物体，对选中的球拟合半径 5 mm；点云再投影成深度图。",
            """
            【场景】散乱点云（无序）里分出各个物体，再对每个物体做几何测量；或者把点云转成深度图，用 2D/深度图工具处理。

            【流程】读点云（PLY）→ 点云滤波（裁剪 z > 0.5 去桌面 + 统计离群点去除）→ 估计法向（12 近邻）→ 欧氏聚类（距离 2 mm，≥ 500 点，期望 3 个，选第 2 个）→ 拟合几何体（球，阈值 0.1，半径判定 4.9~5.1）→ 点云转深度图（0.5 mm 网格）。

            【原理】裁剪按坐标范围保留点；统计离群点：每个点到 k 个近邻的平均距离，超过全局均值 + n 倍标准差的删掉；体素降采样（本例未开）每个体素保留一个点。法向由近邻点 PCA 得到（最小特征值方向），朝向相机。聚类：距离小于阈值的点连成一组（k-d 树加速），按点数排序。拟合用 RANSAC 找内点，再最小二乘精化。

            【看什么】聚类 3 个（工件、两个球），按点数排序后第 2 个是 r=5 的球，拟合半径 ≈ 5.00（OK）；法向估计后点云页可以看到法向着色；转出的深度图可接深度图节点。
            """,
            b =>
            {
                var read = b.Add<ReadVisionPointCloudNodeModel>("Vision3D.ReadPointCloud", "read", "读点云");
                read.FilePath = b.Data("3d", "scene.ply");
                var filter = b.Add<FilterVisionPointCloudNodeModel>("Vision3D.FilterPointCloud", "filter", "裁剪 + 去离群点");
                filter.Cloud = b.From<WorkflowPointCloud>("read");
                filter.Crop = true; filter.MinX = -100; filter.MaxX = 100; filter.MinY = -100; filter.MaxY = 100; filter.MinZ = .5; filter.MaxZ = 100;
                filter.OutlierNeighbors = 8; filter.OutlierStdRatio = 2;
                var normals = b.Add<EstimateVisionNormalsNodeModel>("Vision3D.EstimateNormals", "normals", "估计法向");
                normals.Cloud = b.From<WorkflowPointCloud>("filter");
                var cluster = b.Add<ClusterVisionPointCloudNodeModel>("Vision3D.ClusterPointCloud", "cluster", "聚类");
                cluster.Cloud = b.From<WorkflowPointCloud>("filter"); cluster.Tolerance = 2; cluster.MinPoints = 500;
                cluster.SelectedIndex = 1; cluster.JudgeCount = true; cluster.MinCount = 3; cluster.MaxCount = 3;
                b.NewRow();
                var sphere = b.Add<FitVisionPrimitiveNodeModel>("Vision3D.FitPrimitive", "sphere", "拟合球");
                sphere.Cloud = b.From<WorkflowPointCloud>("cluster", "Selected"); sphere.Kind = EPrimitiveKind.Sphere; sphere.DistanceThreshold = .1;
                sphere.JudgeRadius = true; sphere.RadiusLower = 4.9; sphere.RadiusUpper = 5.1;
                var map = b.Add<VisionPointCloudToHeightMapNodeModel>("Vision3D.PointCloudToHeightMap", "map", "转深度图");
                map.Cloud = b.From<WorkflowPointCloud>("filter"); map.ScaleX = .5;
            },
            new[] { Ok("cluster", "聚类个数 = 3"), Ok("sphere", "球半径 4.9~5.1"), Produced("normals", "法向"), Produced("map", "转出的深度图") });

        yield return new VisionCase("3D-06", GroupCloud, "表面匹配定位 + ICP 精配准 + 转机器人坐标",
            "用工件 CAD/扫描模型在场景点云里找工件（6 自由度位姿），ICP 精配准，再经手眼标定换成机器人基座坐标，给出抓取位姿。",
            """
            【场景】3D 引导抓取（无序/半无序上料）：找到工件的位置和姿态，换成机器人坐标发给机器人。

            【流程】读点云 → 点云滤波（去桌面）→ 表面匹配（模型 model.ply，最低分 0.3，带 ICP 精化）→ 读模型点云 → 点云配准（模型 → 场景，初值 = 匹配位姿，点到面 ICP）→ 位姿转机器人（眼在手外标定文件；抓取偏移 0）。

            【原理】表面匹配（PPF）：模型上任意两点及其法向构成“点对特征”，离线建哈希表；在线对场景采样点投票得到候选位姿，再聚类、打分（模型点落在场景表面上的比例）。ICP 精配准：反复找对应点、求最小二乘刚体变换，点到面度量收敛快、精度高。眼在手外：基座←相机 的变换由手眼标定得到，工件在基座下的位姿 = 基座←相机 × 相机←工件，再乘抓取偏移。

            【看什么】匹配位姿与真值的位置误差 < 1 mm；配准后误差更小；机器人坐标与真值误差 < 2 mm，输出 x y z a b c 文本可直接发给机器人。

            【注意】模型和场景单位要一致（mm）；模型点云要有法向（没有时可先“估计法向”）；相似形状/对称件会有多个等价位姿，需要在抓取端处理。
            """,
            b =>
            {
                var read = b.Add<ReadVisionPointCloudNodeModel>("Vision3D.ReadPointCloud", "read", "读场景点云");
                read.FilePath = b.Data("3d", "scene.ply");
                var filter = b.Add<FilterVisionPointCloudNodeModel>("Vision3D.FilterPointCloud", "filter", "去桌面");
                filter.Cloud = b.From<WorkflowPointCloud>("read");
                filter.Crop = true; filter.MinX = -100; filter.MaxX = 100; filter.MinY = -100; filter.MaxY = 100; filter.MinZ = .5; filter.MaxZ = 100;
                filter.OutlierNeighbors = 8; filter.OutlierStdRatio = 2;
                var match = b.Add<MatchVisionSurfaceNodeModel>("Vision3D.SurfaceMatch", "match", "表面匹配");
                match.ModelPath = b.Data("3d", "model.ply"); match.Scene = b.From<WorkflowPointCloud>("filter"); match.MinScore = .3;
                b.NewRow();
                var model = b.Add<ReadVisionPointCloudNodeModel>("Vision3D.ReadPointCloud", "model", "读模型点云");
                model.FilePath = b.Data("3d", "model.ply");
                var register = b.Add<RegisterVisionPointCloudNodeModel>("Vision3D.RegisterPointCloud", "register", "ICP 精配准");
                register.Source = b.From<WorkflowPointCloud>("model"); register.Target = b.From<WorkflowPointCloud>("filter");
                register.InitialPose = b.From<Pose3D>("match", "Pose");
                var robot = b.Add<VisionPoseToRobotNodeModel>("Vision3D.PoseToRobot", "robot", "转机器人坐标");
                robot.Pose = b.From<Pose3D>("register", "Pose"); robot.CalibrationPath = b.Data("3d", "handeye.txt");
            },
            new[]
            {
                Ok("match", "表面匹配"),
                PoseNear("match", "Pose", () => WorkflowVision3DDemo.PartPose, 1, "匹配位姿"),
                PoseNear("register", "Pose", () => WorkflowVision3DDemo.PartPose, .5, "配准位姿"),
                PoseNear("robot", "Pose", () => WorkflowVision3DDemo.CameraInBase * WorkflowVision3DDemo.PartPose, 2, "机器人坐标"),
            });

        yield return new VisionCase("3D-07", GroupCloud, "手眼标定（眼在手外）",
            "12 组“机器人位姿 + 标定物在相机中的位姿”，第 7 组故意录错 2 mm：求相机在基座中的位姿，写标定文件，并指出误差最大的组。",
            """
            【场景】3D 相机引导机器人前，必须知道相机和机器人的相对位置。眼在手外：相机固定，标定物装在机械手末端；眼在手上：相机装在末端，标定物固定。

            【流程】手眼标定（样本文件：每行机器人 x y z a b c + 标定物在相机中 x y z a b c；眼在手外；欧拉角 固定轴 XYZ）→ 写出标定文件 handeye.txt（3D-06 用它）。

            【原理】每两组样本给出一个 AX = XB 方程（A：机器人两次位姿之间的运动，B：相机看到的标定物运动），先解旋转再解平移（最小二乘）。残差 RMS 衡量标定质量；单组误差远大于其他组通常是那组记录错了（位姿没同步、标定物识别错）。

            【看什么】平移 RMS 在允许范围内（OK）；“误差最大的组”第一条是第 7 组；节点窗口的点云页画出基座、相机、各组标定物位置，误差大的组标红。

            【参数】欧拉角顺序要与机器人控制器一致（ABB/KUKA/FANUC 不同）；样本 ≥ 6 组且姿态变化大（特别是旋转），效果才好。
            """,
            b =>
            {
                var calibrate = b.Add<CalibrateVisionHandEyeNodeModel>("Vision3D.HandEyeCalibrate", "handeye", "手眼标定");
                calibrate.SamplesPath = b.Data("3d", "handeye-samples.txt"); calibrate.Setup = EHandEyeSetup.EyeToHand;
                calibrate.OutputPath = b.Data("output", "handeye.txt");
            },
            new[]
            {
                Ok("handeye", "标定"),
                new VisionCaseCheck("误差最大的组 = 第 7 组", r =>
                {
                    var text = r.Member("handeye", "WorstSamples") as string ?? "";
                    return new(text.StartsWith("第 7 组", StringComparison.Ordinal), text.Split('；', '\n')[0]);
                }),
            });
    }
}
