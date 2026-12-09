using System.Globalization;
using System.IO;
using DP.Vision;
using DP.Vision.Algorithms;
using DP.WorkFlow.UI;

namespace DP.WorkFlow.Samples;

/// <summary>
/// 三维示例数据（全部由代码生成，不依赖相机或外部文件）与预置三维流程。示例宿主和测试共用。
/// 单位 mm；高度图像素间距 0.05 mm。
/// </summary>
public static class WorkflowVision3DDemo
{
    /// <summary>数据版本：生成规则变了就加一，旧数据自动重新生成。</summary>
    private const string DataVersion = "1";
    /// <summary>高度图像素间距。</summary>
    public const double PixelSize = .05;

    /// <summary>零件高度图：倾斜底面 + 凸台（高 0.5）+ 4 个焊盘（高 0.30，其中一个 0.32）+ 一个异物凸点，有噪声和缺失点。</summary>
    public static string PartHeightMap(string root) => Path.Combine(root, "part.tif");
    /// <summary>间隙面差高度图：左板高 1.0、右板高 1.2，中间 1.0 mm 宽的缝。</summary>
    public static string GapHeightMap(string root) => Path.Combine(root, "gap.tif");
    /// <summary>模拟相机连续采集的高度图文件夹：凸台高度逐帧变化，第 4 帧超差。</summary>
    public static string HeightMapFolder(string root) => Path.Combine(root, "frames");
    /// <summary>点云场景：桌面 + 工件 + 两个球 + 离群点。</summary>
    public static string ScenePointCloud(string root) => Path.Combine(root, "scene.ply");
    /// <summary>工件模型点云（带朝外法向）。</summary>
    public static string ModelPointCloud(string root) => Path.Combine(root, "model.ply");
    /// <summary>手眼标定数据（眼在手外，12 组，第 7 组录错 2 mm）。</summary>
    public static string HandEyeSamples(string root) => Path.Combine(root, "handeye-samples.txt");
    /// <summary>手眼标定文件（生成时写入真值；手眼标定流程会覆盖）。</summary>
    public static string HandEyeCalibration(string root) => Path.Combine(root, "handeye.txt");

    /// <summary>工件在相机中的真实位姿。</summary>
    public static Pose3D PartPose { get; } = Pose3D.FromEuler(8, 6, 0, 0, 0, 30);
    /// <summary>相机在机器人基座中的真实位姿（眼在手外，朝下看）。</summary>
    public static Pose3D CameraInBase { get; } = Pose3D.FromEuler(420, -30, 650, 180, 0, 90);

    /// <summary>需要时生成示例数据（已是当前版本则跳过）。</summary>
    /// <param name="root">数据目录。</param>
    public static void EnsureData(string root)
    {
        var stamp = Path.Combine(root, "version.txt");
        if (File.Exists(stamp) && File.ReadAllText(stamp).Trim() == DataVersion && File.Exists(HandEyeCalibration(root))) return;
        Directory.CreateDirectory(root);
        HeightMapFile.Write(PartHeightMap(root), Part(.5, 1));
        HeightMapFile.Write(GapHeightMap(root), Gap());
        var frames = HeightMapFolder(root);
        Directory.CreateDirectory(frames);
        var steps = new[] { .50, .52, .48, .58, .51 };
        for (int i = 0; i < steps.Length; i++) HeightMapFile.Write(Path.Combine(frames, $"frame_{i + 1:00}.tif"), Part(steps[i], 10 + i));
        PointCloudFile.Write(ModelPointCloud(root), Workpiece(new Random(1), 20000));
        PointCloudFile.Write(ScenePointCloud(root), Scene());
        File.WriteAllLines(HandEyeSamples(root), HandEyeLines());
        File.WriteAllText(HandEyeCalibration(root), HandEyeCalibrationText.Format(EHandEyeSetup.EyeToHand, CameraInBase) + Environment.NewLine);
        File.WriteAllText(stamp, DataVersion);
    }

    private static VisionHeightMap Part(double step, int seed)
    {
        const int w = 400, h = 300;
        var random = new Random(seed);
        var z = new float[w * h];
        var pads = new[] { (60, 200, .30), (140, 200, .30), (60, 260, .30), (140, 260, .32) };
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                double v = 2 + .0004 * x + .0002 * y;
                if (x >= 230 && x < 330 && y >= 40 && y < 120) v += step;
                foreach (var (cx, cy, top) in pads) if (Sq(x - cx) + Sq(y - cy) < 12 * 12) v += top;
                if (Sq(x - 300) + Sq(y - 230) < 6 * 6) v += .2;
                v += Gaussian(random) * .003;
                if (x >= 20 && x < 30 && y >= 20 && y < 30 || random.NextDouble() < .003) v = double.NaN;
                z[y * w + x] = (float)v;
            }
        return VisionHeightMap.FromHeights(w, h, z, PixelSize, PixelSize);
    }

    private static VisionHeightMap Gap()
    {
        const int w = 300, h = 120;
        var random = new Random(2);
        var z = new float[w * h];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                double v = x < 140 ? 1 + .0002 * x : x < 160 ? .2 : 1.2 - .0001 * (x - 160);
                v += Gaussian(random) * .002;
                z[y * w + x] = (float)v;
            }
        return VisionHeightMap.FromHeights(w, h, z, PixelSize, PixelSize);
    }

    /// <summary>工件：长方体 40×20×10 + 偏心圆柱（不对称，位姿唯一），带朝外法向。</summary>
    private static VisionPointCloud Workpiece(Random random, int count)
    {
        var p = new List<float>(count * 3); var n = new List<float>(count * 3);
        void Add(double x, double y, double z, double nx, double ny, double nz) { p.Add((float)x); p.Add((float)y); p.Add((float)z); n.Add((float)nx); n.Add((float)ny); n.Add((float)nz); }
        for (int i = 0; i < count; i++)
        {
            double a = random.NextDouble(), b = random.NextDouble();
            switch (random.Next(7))
            {
                case 0: Add(-20 + 40 * a, -10 + 20 * b, 10, 0, 0, 1); break;
                case 1: Add(-20 + 40 * a, -10 + 20 * b, 0, 0, 0, -1); break;
                case 2: Add(-20 + 40 * a, -10, 10 * b, 0, -1, 0); break;
                case 3: Add(-20 + 40 * a, 10, 10 * b, 0, 1, 0); break;
                case 4: Add(-20, -10 + 20 * a, 10 * b, -1, 0, 0); break;
                case 5: Add(20, -10 + 20 * a, 10 * b, 1, 0, 0); break;
                default: double t = a * 2 * Math.PI; Add(10 + 5 * Math.Cos(t), 5 * Math.Sin(t), 10 + 15 * b, Math.Cos(t), Math.Sin(t), 0); break;
            }
        }
        return VisionPointCloud.Adopt(p.ToArray(), normals: n.ToArray());
    }

    private static VisionPointCloud Scene()
    {
        var random = new Random(3);
        var points = new List<Point3D>();
        for (double x = -60; x <= 60; x += 1) for (double y = -45; y <= 45; y += 1) points.Add(new Point3D(x, y, Gaussian(random) * .02));
        var part = PartPose.Apply(Workpiece(new Random(4), 20000));
        for (int i = 0; i < part.Count; i++) points.Add(part[i]);
        void Sphere(double cx, double cy, double r, int count)
        {
            for (int i = 0; i < count; i++)
            {
                double u = random.NextDouble() * 2 - 1, t = random.NextDouble() * 2 * Math.PI, s = Math.Sqrt(1 - u * u);
                points.Add(new Point3D(cx + r * s * Math.Cos(t), cy + r * s * Math.Sin(t), r + r * u));
            }
        }
        Sphere(-40, 25, 5, 3000);
        Sphere(40, -28, 4, 2000);
        for (int i = 0; i < 200; i++) points.Add(new Point3D(random.NextDouble() * 120 - 60, random.NextDouble() * 90 - 45, random.NextDouble() * 40));
        return VisionPointCloud.FromPoints(points);
    }

    private static IEnumerable<string> HandEyeLines()
    {
        // 标定物（例如标准球或标定板）装在工具上，相机固定：c_i = X⁻¹ · R_i · Z。
        var objectInTool = Pose3D.FromEuler(5, -8, 120, 0, 0, 0);
        var random = new Random(5);
        yield return "# 机器人 x y z a b c（mm，度，固定轴 XYZ），标定物在相机中 x y z a b c";
        for (int i = 0; i < 12; i++)
        {
            var robot = Pose3D.FromEuler(420 + (random.NextDouble() - .5) * 200, -30 + (random.NextDouble() - .5) * 200, 300 + (random.NextDouble() - .5) * 80,
                180 + (random.NextDouble() - .5) * 40, (random.NextDouble() - .5) * 40, (random.NextDouble() - .5) * 120);
            var camera = CameraInBase.Inverse() * robot * objectInTool;
            var noise = Pose3D.FromEuler(Gaussian(random) * .02, Gaussian(random) * .02, Gaussian(random) * .02, Gaussian(random) * .01, Gaussian(random) * .01, Gaussian(random) * .01);
            camera = noise * camera;
            if (i == 6) camera = Pose3D.FromTranslation(2, 0, 0) * camera;
            yield return WorkflowRobotPoseText.Format(robot, EEulerOrder.FixedXYZ, 4) + "  " + WorkflowRobotPoseText.Format(camera, EEulerOrder.FixedXYZ, 4);
        }
    }

    private static double Sq(double v) => v * v;
    private static double Gaussian(Random random) => Math.Sqrt(-2 * Math.Log(1 - random.NextDouble())) * Math.Cos(2 * Math.PI * random.NextDouble());

    // ---- 预置流程 ----

    /// <summary>高度测量、段差、高度阈值与共面度（零件高度图）。</summary>
    public static void PopulateHeight(WorkflowDesignerSession session, string root)
    {
        var read = Add<ReadVisionHeightMapNodeModel>(session, "Vision3D.ReadHeightMap", 0);
        read.FilePath = PartHeightMap(root); read.HasInvalidValue = false;
        var filter = Add<FilterVisionHeightMapNodeModel>(session, "Vision3D.FilterHeightMap", 1);
        filter.HeightMap = Input<WorkflowHeightMap>(read.Id);
        var map = Input<WorkflowHeightMap>(filter.Id);
        var plane = Map(Add<FitVisionPlaneNodeModel>(session, "Vision3D.FitPlane", 2), map, Rect("底面", 110, 80, 160, 100));
        plane.DistanceThreshold = .02;
        var reference = Map(Add<MeasureVisionHeightNodeModel>(session, "Vision3D.MeasureHeight", 3), map, Rect("参考区", 200, 80, 30, 60));
        reference.ReferencePlane = Input<WorkflowPlaneFit>(plane.Id); reference.Statistic = EHeightStatistic.Median;
        var step = Map(Add<MeasureVisionHeightNodeModel>(session, "Vision3D.MeasureHeight", 4), map, Rect("凸台", 280, 80, 80, 60));
        step.ReferencePlane = Input<WorkflowPlaneFit>(plane.Id); step.ReferenceMeasurement = Input<WorkflowHeightMeasurement>(reference.Id);
        step.Statistic = EHeightStatistic.Median; step.JudgeLimits = true; step.Lower = .45; step.Upper = .55;
        var threshold = Map(Add<VisionHeightThresholdNodeModel>(session, "Vision3D.HeightThreshold", 5), map);
        threshold.ReferencePlane = Input<WorkflowPlaneFit>(plane.Id); threshold.Lower = .1;
        var pads = Map(Add<MeasureVisionCoplanarityNodeModel>(session, "Vision3D.Coplanarity", 6), map,
            Rect("焊盘1", 60, 200, 16, 16), Rect("焊盘2", 140, 200, 16, 16), Rect("焊盘3", 60, 260, 16, 16), Rect("焊盘4", 140, 260, 16, 16));
        pads.MaxCoplanarity = .05;
        Chain(session, read, filter, plane, reference, step, threshold, pads);
    }

    /// <summary>截面轮廓与间隙面差。</summary>
    public static void PopulateGapFlush(WorkflowDesignerSession session, string root)
    {
        var read = Add<ReadVisionHeightMapNodeModel>(session, "Vision3D.ReadHeightMap", 0);
        read.FilePath = GapHeightMap(root); read.HasInvalidValue = false;
        var map = Input<WorkflowHeightMap>(read.Id);
        var profile = Map(Add<MeasureVisionProfileNodeModel>(session, "Vision3D.MeasureProfile", 1), map, Rect("profile", 150, 60, 280, 6));
        profile.Step = 1; profile.JudgeLimits = true; profile.Lower = .5; profile.Upper = 1.2;
        var gap = Map(Add<MeasureVisionGapFlushNodeModel>(session, "Vision3D.GapFlush", 2), map, Rect("截面", 150, 60, 280, 6));
        gap.JudgeGap = true; gap.GapLower = .9; gap.GapUpper = 1.1; gap.JudgeFlush = true; gap.FlushLower = .15; gap.FlushUpper = .25;
        Chain(session, read, profile, gap);
    }

    /// <summary>文件夹模式模拟三维相机连续采集：每运行一次读下一帧，第 4 帧凸台超差判 NG。</summary>
    public static void PopulateFolder(WorkflowDesignerSession session, string root)
    {
        var read = Add<ReadVisionHeightMapNodeModel>(session, "Vision3D.ReadHeightMap", 0);
        read.SourceMode = EWorkflow3DFileSource.Folder; read.FolderPath = HeightMapFolder(root); read.Loop = true; read.HasInvalidValue = false;
        var map = Input<WorkflowHeightMap>(read.Id);
        var plane = Map(Add<FitVisionPlaneNodeModel>(session, "Vision3D.FitPlane", 1), map, Rect("底面", 110, 80, 160, 100));
        plane.DistanceThreshold = .02;
        var step = Map(Add<MeasureVisionHeightNodeModel>(session, "Vision3D.MeasureHeight", 2), map, Rect("凸台", 280, 80, 80, 60));
        step.ReferencePlane = Input<WorkflowPlaneFit>(plane.Id); step.Statistic = EHeightStatistic.Median;
        step.JudgeLimits = true; step.Lower = .45; step.Upper = .55;
        Chain(session, read, plane, step);
    }

    /// <summary>点云：滤波 → 表面匹配定位工件 → 转机器人坐标；聚类 → 拟合球。</summary>
    public static void PopulatePointCloud(WorkflowDesignerSession session, string root)
    {
        var read = Add<ReadVisionPointCloudNodeModel>(session, "Vision3D.ReadPointCloud", 0);
        read.FilePath = ScenePointCloud(root);
        var filter = Add<FilterVisionPointCloudNodeModel>(session, "Vision3D.FilterPointCloud", 1);
        filter.Cloud = Input<WorkflowPointCloud>(read.Id);
        // 去掉桌面（z ≤ 0.5）和稀疏离群点。
        filter.Crop = true; filter.MinX = -100; filter.MaxX = 100; filter.MinY = -100; filter.MaxY = 100; filter.MinZ = .5; filter.MaxZ = 100;
        filter.OutlierNeighbors = 8; filter.OutlierStdRatio = 2;
        var match = Add<MatchVisionSurfaceNodeModel>(session, "Vision3D.SurfaceMatch", 2);
        match.ModelPath = ModelPointCloud(root); match.Scene = Input<WorkflowPointCloud>(filter.Id); match.MinScore = .3;
        var robot = Add<VisionPoseToRobotNodeModel>(session, "Vision3D.PoseToRobot", 3);
        robot.Pose = Input<Pose3D>(match.Id, "Pose"); robot.CalibrationPath = HandEyeCalibration(root);
        var cluster = Add<ClusterVisionPointCloudNodeModel>(session, "Vision3D.ClusterPointCloud", 4);
        cluster.Cloud = Input<WorkflowPointCloud>(filter.Id); cluster.Tolerance = 2; cluster.MinPoints = 500;
        cluster.SelectedIndex = 1; cluster.JudgeCount = true; cluster.MinCount = 3; cluster.MaxCount = 3;
        var sphere = Add<FitVisionPrimitiveNodeModel>(session, "Vision3D.FitPrimitive", 5);
        sphere.Cloud = Input<WorkflowPointCloud>(cluster.Id, "Selected"); sphere.Kind = EPrimitiveKind.Sphere; sphere.DistanceThreshold = .1;
        sphere.JudgeRadius = true; sphere.RadiusLower = 4.9; sphere.RadiusUpper = 5.1;
        Chain(session, read, filter, match, robot, cluster, sphere);
    }

    /// <summary>手眼标定（眼在手外）：结果写到标定文件，点云页看各组误差（第 7 组故意录错）。</summary>
    public static void PopulateHandEye(WorkflowDesignerSession session, string root)
    {
        var calibrate = Add<CalibrateVisionHandEyeNodeModel>(session, "Vision3D.HandEyeCalibrate", 0);
        calibrate.SamplesPath = HandEyeSamples(root); calibrate.Setup = EHandEyeSetup.EyeToHand; calibrate.OutputPath = HandEyeCalibration(root);
        Chain(session, calibrate);
    }

    private static T Add<T>(WorkflowDesignerSession session, string type, int column) where T : class, IWorkflowNodeModel =>
        session.AddNode(type, 280 + 200 * column, 80).Node as T ?? throw new InvalidOperationException($"节点 {type} 不是 {typeof(T).Name}。");

    private static T Map<T>(T node, WorkflowInput<WorkflowHeightMap> map, params WorkflowVisionRoi[] regions) where T : AnalyzeVisionHeightMapNodeModel
    {
        node.HeightMap = map;
        node.Regions.Clear();
        node.Regions.AddRange(regions);
        return node;
    }

    private static WorkflowVisionRoi Rect(string id, double cx, double cy, double width, double height) =>
        new() { Id = id, Shape = EWorkflowVisionRoiShape.Rectangle, CenterX = cx, CenterY = cy, Width = width, Height = height };

    private static WorkflowInput<T> Input<T>(string nodeId, string member = "$") =>
        WorkflowInput<T>.FromBinding(new WorkflowBindingKey(nodeId, member));

    private static void Chain(WorkflowDesignerSession session, params IWorkflowNodeModel[] nodes)
    {
        string previous = "Start";
        foreach (var node in nodes) { session.Connect(previous, WorkflowPorts.Success, node.Id); previous = node.Id; }
    }
}
