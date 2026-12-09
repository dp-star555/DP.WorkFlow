using DP.Vision;
using DP.Vision.Algorithms;

namespace DP.WorkFlow.Tests;

/// <summary>三维节点（第三批）：高度图滤波、共面度、间隙面差、法向、聚类、形状拟合、配准、表面匹配、手眼标定、转机器人坐标、文件夹逐帧读取。</summary>
public sealed class Vision3DLocateNodeTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "dpwf3d-" + Guid.NewGuid().ToString("N"));
    private readonly WorkflowVisionFrameScope _scope = new();
    private readonly WorkflowVisionAcquisitionSession _session = new(new NoImages());

    public Vision3DLocateNodeTests() => Directory.CreateDirectory(_folder);

    public void Dispose()
    {
        _scope.Dispose();
        try { Directory.Delete(_folder, true); } catch (IOException) { }
    }

    private static WorkflowInput<T> Bound<T>(string node, string member = "$") => WorkflowInput<T>.FromBinding(new WorkflowBindingKey(node, member));

    private WorkflowServiceProvider Services() => new WorkflowServiceProvider()
        .Add<IWorkflowVisionFrameScope>(_scope)
        .Add<IWorkflowVisionFolderSource>(_session)
        .Add<IHeightMapFilter>(new HeightMapFilter())
        .Add<ICoplanarityMeasurer>(new CoplanarityMeasurer())
        .Add<IHeightProfiler>(new HeightProfiler())
        .Add<IGapFlushMeasurer>(new GapFlushMeasurer())
        .Add<INormalEstimator>(new NormalEstimator())
        .Add<IPointCloudClusterer>(new PointCloudClusterer())
        .Add<IPrimitiveFitter>(new PrimitiveFitter())
        .Add<IPointCloudRegistrar>(new PointCloudRegistrar())
        .Add<ISurfaceMatcher>(new SurfaceMatcher())
        .Add<IHandEyeCalibrator>(new HandEyeCalibrator());

    private async Task<T> Run<T>(IWorkflowNodeModel node, IWorkflowNodeHandler handler, params (object Key, object? Value)[] inputs)
    {
        var map = new Dictionary<object, object?>(ReferenceEqualityComparer.Instance);
        foreach (var (key, value) in inputs) map[key] = value;
        var result = await new WorkflowNodeTrialRunner(new WorkflowNodeHandlerCatalog().Register(handler), new WorkflowContext(Services())).RunAsync(node, map);
        Assert.True(result.Success, result.Message);
        result.Projection?.Commit(1);
        return Assert.IsType<T>(result.Output);
    }

    private async Task<WorkflowHeightMap> Publish(string id, VisionHeightMap map)
    {
        var path = Path.Combine(_folder, id + ".tif");
        HeightMapFile.Write(path, map);
        var node = new ReadVisionHeightMapNodeModel { Id = id, FilePath = path, HasInvalidValue = false };
        return await Run<WorkflowHeightMap>(node, new ReadVisionHeightMapNodeHandler());
    }

    private static WorkflowVisionRoi Rect(string id, double cx, double cy, double width, double height) =>
        new() { Id = id, Shape = EWorkflowVisionRoiShape.Rectangle, CenterX = cx, CenterY = cy, Width = width, Height = height };

    private async Task<WorkflowPointCloud> Cloud(VisionPointCloud cloud)
    {
        var id = "p" + Guid.NewGuid().ToString("N");
        var path = Path.Combine(_folder, id + ".ply");
        PointCloudFile.Write(path, cloud);
        return await Run<WorkflowPointCloud>(new ReadVisionPointCloudNodeModel { Id = id, FilePath = path }, new ReadVisionPointCloudNodeHandler());
    }

    [Fact]
    public async Task FilterHeightMap_FillsHolesAndPublishesNewFrame()
    {
        int w = 50, h = 30;
        var z = new float[w * h];
        for (int i = 0; i < z.Length; i++) z[i] = i % 7 == 3 ? float.NaN : 2;
        var map = await Publish("h", VisionHeightMap.FromHeights(w, h, z, .1, .1));
        var node = new FilterVisionHeightMapNodeModel { Id = "f", HeightMap = Bound<WorkflowHeightMap>("h"), MaxHoleSize = 2 };
        Assert.Empty(node.ValidateConfiguration());
        var filtered = await Run<WorkflowHeightMap>(node, new FilterVisionHeightMapNodeHandler(), (node.HeightMap, map));
        Assert.Equal(w * h, filtered.ValidCount);
        Assert.NotEqual(map.FrameId, filtered.FrameId);
        Assert.Equal(2, filtered.MaxHeight, 5);
        Assert.Contains("的奇数", string.Join(";", new FilterVisionHeightMapNodeModel { HeightMap = Bound<WorkflowHeightMap>("h"), KernelSize = 4 }.ValidateConfiguration()));
    }

    [Fact]
    public async Task Coplanarity_FourPadsOneRaised()
    {
        int w = 100, h = 60;
        var z = new float[w * h];
        var pads = new[] { (20, 15, 1.0), (70, 15, 1.0), (20, 45, 1.0), (70, 45, 1.05) };
        for (int y = 0; y < h; y++) for (int x = 0; x < w; x++)
            {
                z[y * w + x] = 0;
                foreach (var (cx, cy, top) in pads) if (Math.Abs(x - cx) < 5 && Math.Abs(y - cy) < 5) z[y * w + x] = (float)top;
            }
        var map = await Publish("h", VisionHeightMap.FromHeights(w, h, z, .1, .1));
        var node = new MeasureVisionCoplanarityNodeModel { Id = "c", HeightMap = Bound<WorkflowHeightMap>("h"), MaxCoplanarity = .03 };
        Assert.Contains("至少需要 3 个启用的包含 ROI（每个 ROI 一个特征）。", node.ValidateConfiguration());
        foreach (var (cx, cy, _) in pads) node.Regions.Add(Rect($"p{cx}{cy}", cx + .5, cy + .5, 8, 8));
        Assert.Empty(node.ValidateConfiguration());
        var result = await Run<WorkflowCoplanarity>(node, new MeasureVisionCoplanarityNodeHandler(), (node.Frame, map.Display), (node.HeightMap, map));
        Assert.Equal(4, result.Features.Count);
        Assert.Equal(.05, result.Coplanarity, 3);
        Assert.False(result.Passed);
        Assert.Contains("共面度", result.Reasons[0]);
        Assert.NotEmpty(result.DisplayItems);
        Assert.Contains(_scope.CapturePointCloud("c")!.Scene.Overlays, o => o.Name == "基准面");
        node.Reference = ECoplanarityReference.Given;
        Assert.Contains("给定平面时必须绑定基准面。", node.ValidateConfiguration());
    }

    [Fact]
    public async Task GapFlush_TwoPanels()
    {
        int w = 120, h = 20;
        var z = new float[w * h];
        for (int y = 0; y < h; y++) for (int x = 0; x < w; x++) z[y * w + x] = x < 55 ? 1f : x < 65 ? float.NaN : 1.2f;
        var map = await Publish("h", VisionHeightMap.FromHeights(w, h, z, .1, .1));
        var node = new MeasureVisionGapFlushNodeModel { Id = "g", HeightMap = Bound<WorkflowHeightMap>("h"), JudgeGap = true, GapLower = .9, GapUpper = 1.1, JudgeFlush = true, FlushLower = .15, FlushUpper = .25 };
        node.Regions[0].CenterX = 60; node.Regions[0].CenterY = 10; node.Regions[0].Width = 110; node.Regions[0].Height = 3;
        Assert.Empty(node.ValidateConfiguration());
        var result = await Run<WorkflowGapFlush>(node, new MeasureVisionGapFlushNodeHandler(), (node.Frame, map.Display), (node.HeightMap, map));
        Assert.Equal(1, result.Gap, 1);
        Assert.Equal(.2, result.Flush, 3);
        Assert.True(result.Passed, result.Summary);

        // “截面曲线”页：节点声明有截面，结果给出采样、两条表面拟合线和两条边缘标记（间距即间隙）。
        Assert.IsAssignableFrom<IWorkflowHeightProfileNode>(node);
        var profile = Assert.IsAssignableFrom<IWorkflowHeightProfileFact>(result);
        Assert.True(profile.Points.Count > 100);
        Assert.Equal(2, profile.Guides.Count);
        Assert.Equal(1, profile.Guides[0].FromHeight, 3);
        Assert.Equal(1.2, profile.Guides[1].ToHeight, 3);
        Assert.Equal(profile.Guides[0].ToDistance, profile.Guides[1].FromDistance, 9);
        Assert.Equal(2, profile.Markers.Count);
        Assert.Equal(result.Gap, profile.Markers[1].Distance - profile.Markers[0].Distance, 9);
        // 采样只给曲线页用，不作为输出成员（否则结果表格会改成显示采样）。
        Assert.Null(typeof(WorkflowGapFlush).GetProperty("Points"));
    }

    private static VisionPointCloud Spheres(params (double X, double Y, double Z, double R)[] spheres)
    {
        var random = new Random(3); var p = new List<Point3D>();
        foreach (var (x, y, zc, r) in spheres)
            for (int i = 0; i < 3000; i++)
            {
                double u = random.NextDouble() * 2 - 1, t = random.NextDouble() * 2 * Math.PI, s = Math.Sqrt(1 - u * u);
                p.Add(new Point3D(x + r * s * Math.Cos(t), y + r * s * Math.Sin(t), zc + r * u));
            }
        return VisionPointCloud.FromPoints(p);
    }

    [Fact]
    public async Task NormalsClusterAndSphere()
    {
        var input = await Cloud(Spheres((0, 0, 0, 5), (30, 0, 0, 4)));
        var normals = new EstimateVisionNormalsNodeModel { Id = "n", Cloud = Bound<WorkflowPointCloud>("r") };
        Assert.Empty(normals.ValidateConfiguration());
        var withNormals = await Run<WorkflowPointCloud>(normals, new EstimateVisionNormalsNodeHandler(), (normals.Cloud, input));
        Assert.True(withNormals.Cloud.HasNormals);

        var cluster = new ClusterVisionPointCloudNodeModel { Id = "c", Cloud = Bound<WorkflowPointCloud>("n"), Tolerance = 2, JudgeCount = true, MinCount = 2, MaxCount = 2, SelectedIndex = 1 };
        Assert.Empty(cluster.ValidateConfiguration());
        var clusters = await Run<WorkflowPointCloudClusters>(cluster, new ClusterVisionPointCloudNodeHandler(), (cluster.Cloud, withNormals));
        Assert.True(clusters.Passed, clusters.Summary);
        Assert.Equal(2, clusters.Count);
        Assert.NotNull(clusters.Selected);
        Assert.Equal(3000, clusters.Selected!.Count);
        var scene = _scope.CapturePointCloud("c")!.Scene;
        Assert.Equal(EPointCloudColoring.Rgb, scene.Coloring);
        Assert.True(scene.Cloud.Cloud.HasColors);
        Assert.Equal(2, scene.Overlays.Count);

        var fit = new FitVisionPrimitiveNodeModel { Id = "s", Cloud = Bound<WorkflowPointCloud>("c", "Selected"), Kind = EPrimitiveKind.Sphere, DistanceThreshold = .05, JudgeRadius = true, RadiusLower = 3.9, RadiusUpper = 4.1 };
        Assert.Empty(fit.ValidateConfiguration());
        var sphere = await Run<WorkflowPrimitiveFit>(fit, new FitVisionPrimitiveNodeHandler(), (fit.Cloud, clusters.Selected));
        Assert.True(sphere.Passed, sphere.Summary);
        Assert.Equal(4, sphere.Radius, 3);
        Assert.Equal(30, sphere.X, 2);
        Assert.Contains(_scope.CapturePointCloud("s")!.Scene.Overlays, o => o.Name == "球");
    }

    /// <summary>长方体 40×20×10 + 偏心圆柱（不对称），带朝外法向。</summary>
    private static VisionPointCloud Part(Random random, int count)
    {
        var p = new List<float>(); var n = new List<float>();
        void Add(double x, double y, double z, double nx, double ny, double nz) { p.AddRange(new[] { (float)x, (float)y, (float)z }); n.AddRange(new[] { (float)nx, (float)ny, (float)nz }); }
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

    [Fact]
    public async Task RegisterAndSurfaceMatch_RecoverPose()
    {
        var truth = Pose3D.FromEuler(12, -5, 3, 4, -3, 6);
        var model = Part(new Random(1), 20000);
        var scene = await Cloud(truth.Apply(Part(new Random(2), 40000)));

        var icp = new RegisterVisionPointCloudNodeModel { Id = "i", Source = Bound<WorkflowPointCloud>("m"), Target = Bound<WorkflowPointCloud>("s"), MaxCorrespondenceDistance = 20, MaxIterations = 100 };
        Assert.Empty(icp.ValidateConfiguration());
        var registered = await Run<WorkflowRegistration>(icp, new RegisterVisionPointCloudNodeHandler(), (icp.Source, await Cloud(model)), (icp.Target, scene));
        Assert.True(registered.Passed, registered.Summary);
        Assert.True(registered.Pose.DistanceTo(truth).Translation < .3 && registered.Pose.DistanceTo(truth).RotationDegrees < .5, registered.Summary);

        var path = Path.Combine(_folder, "model.ply");
        PointCloudFile.Write(path, model);
        var match = new MatchVisionSurfaceNodeModel { Id = "sm", ModelPath = path, Scene = Bound<WorkflowPointCloud>("s"), MinScore = .5 };
        Assert.Empty(match.ValidateConfiguration());
        var found = await Run<WorkflowSurfaceMatches>(match, new MatchVisionSurfaceNodeHandler(), (match.Scene, scene));
        Assert.True(found.Passed, found.Summary);
        Assert.True(found.Pose!.DistanceTo(truth).Translation < 1 && found.Pose.DistanceTo(truth).RotationDegrees < 2, found.Summary);
        var view = _scope.CapturePointCloud("sm")!.Scene;
        Assert.Equal(3, view.Overlays.Count); // X/Y/Z 轴
        Assert.True(view.Cloud.Cloud.HasColors);
        // 第二次运行用缓存模型，结果相同。
        var again = await Run<WorkflowSurfaceMatches>(match, new MatchVisionSurfaceNodeHandler(), (match.Scene, scene));
        Assert.Equal(found.Pose.X, again.Pose!.X, 9);

        Assert.Contains("必须填写模型文件。", new MatchVisionSurfaceNodeModel { Scene = Bound<WorkflowPointCloud>("s") }.ValidateConfiguration());
        Assert.Contains("初始位姿只能绑定或留空。", new RegisterVisionPointCloudNodeModel { Source = Bound<WorkflowPointCloud>("m"), Target = Bound<WorkflowPointCloud>("s"), InitialPose = WorkflowInput<Pose3D>.FromLiteral(Pose3D.Identity) }.ValidateConfiguration());
    }

    [Fact]
    public async Task HandEye_CalibrateSaveAndConvertToRobot()
    {
        var x = Pose3D.FromEuler(30, -15, 120, 2, -3, 91); var z = Pose3D.FromEuler(520, 20, -150, 0, 1, 15);
        var random = new Random(4); var lines = new List<string> { "# robot x y z a b c, object-in-camera x y z a b c" };
        var robots = new List<Pose3D>(); var cameras = new List<Pose3D>();
        for (int i = 0; i < 12; i++)
        {
            var robot = Pose3D.FromEuler(500 + (random.NextDouble() - .5) * 300, (random.NextDouble() - .5) * 300, 400, 180 + (random.NextDouble() - .5) * 50, (random.NextDouble() - .5) * 50, (random.NextDouble() - .5) * 90);
            var camera = x.Inverse() * robot.Inverse() * z;
            robots.Add(robot); cameras.Add(camera);
            lines.Add(WorkflowRobotPoseText.Format(robot, EEulerOrder.FixedXYZ, 9) + "," + WorkflowRobotPoseText.Format(camera, EEulerOrder.FixedXYZ, 9));
        }
        var samples = Path.Combine(_folder, "samples.csv"); File.WriteAllLines(samples, lines);
        var output = Path.Combine(_folder, "cal", "handeye.txt");
        var calibrate = new CalibrateVisionHandEyeNodeModel { Id = "he", SamplesPath = samples, OutputPath = output };
        Assert.Empty(calibrate.ValidateConfiguration());
        var cal = await Run<WorkflowHandEyeCalibration>(calibrate, new CalibrateVisionHandEyeNodeHandler());
        Assert.True(cal.Passed, cal.Summary);
        Assert.Equal(12, cal.Samples.Count);
        Assert.True(cal.CameraPose.DistanceTo(x).Translation < 1e-3, cal.Summary);
        Assert.True(File.Exists(output));
        Assert.Equal(Path.GetFullPath(output), cal.SavedPath);
        // 再标一次覆盖旧文件（先写临时文件再替换），不留临时文件。
        await Run<WorkflowHandEyeCalibration>(calibrate, new CalibrateVisionHandEyeNodeHandler());
        Assert.False(File.Exists(output + ".tmp"));
        Assert.Single(Directory.GetFiles(Path.GetDirectoryName(output)!));

        // 相机看到的标定物 → 基座：应回到 Z；再乘抓取偏移。
        var toRobot = new VisionPoseToRobotNodeModel { Id = "r", Pose = Bound<Pose3D>("sm", "Pose"), CalibrationPath = output, RobotPose = WorkflowInput<string>.FromLiteral(WorkflowRobotPoseText.Format(robots[3], EEulerOrder.FixedXYZ, 9)), GraspOffset = "0 0 10 0 0 0" };
        Assert.Empty(toRobot.ValidateConfiguration());
        var robotPose = await Run<WorkflowRobotPose>(toRobot, new VisionPoseToRobotNodeHandler(), (toRobot.Pose, cameras[3]));
        var expected = z * Pose3D.FromTranslation(0, 0, 10);
        Assert.True(robotPose.Pose.DistanceTo(expected).Translation < 1e-3, robotPose.Summary);
        Assert.Equal(6, robotPose.Text.Split(' ').Length);

        Assert.Contains("抓取偏移：机器人位姿需要 6 个数（x y z a b c），现有 2 个：1 2", new VisionPoseToRobotNodeModel { Pose = Bound<Pose3D>("a"), CalibrationPath = output, GraspOffset = "1 2" }.ValidateConfiguration());
        File.WriteAllLines(samples, new[] { "1 2 3" });
        await Assert.ThrowsAsync<FormatException>(() => Run<WorkflowHandEyeCalibration>(calibrate, new CalibrateVisionHandEyeNodeHandler()));
    }

    [Fact]
    public async Task HandEye_PointCloudPageMarksTheBadSample()
    {
        var x = Pose3D.FromEuler(30, -15, 120, 2, -3, 91); var z = Pose3D.FromEuler(520, 20, -150, 0, 1, 15);
        var random = new Random(5); var lines = new List<string>();
        for (int i = 0; i < 12; i++)
        {
            var robot = Pose3D.FromEuler(500 + (random.NextDouble() - .5) * 300, (random.NextDouble() - .5) * 300, 400, 180 + (random.NextDouble() - .5) * 50, (random.NextDouble() - .5) * 50, (random.NextDouble() - .5) * 90);
            var camera = x.Inverse() * robot.Inverse() * z;
            if (i == 5) camera = Pose3D.FromTranslation(15, 0, 0) * camera; // 第 6 组录错。
            lines.Add(WorkflowRobotPoseText.Format(robot, EEulerOrder.FixedXYZ, 9) + " " + WorkflowRobotPoseText.Format(camera, EEulerOrder.FixedXYZ, 9));
        }
        var samples = Path.Combine(_folder, "bad.txt"); File.WriteAllLines(samples, lines);
        var calibrate = new CalibrateVisionHandEyeNodeModel { Id = "he", SamplesPath = samples, MaxTranslationRms = 0, MaxRotationRms = 0 };
        Assert.IsAssignableFrom<IWorkflowPointCloudProducerNode>(calibrate);
        var cal = await Run<WorkflowHandEyeCalibration>(calibrate, new CalibrateVisionHandEyeNodeHandler());
        Assert.StartsWith("第 6 组", cal.WorstSamples);

        var scene = _scope.CapturePointCloud("he")!.Scene;
        Assert.Equal(EPointCloudColoring.Rgb, scene.Coloring);
        Assert.Equal(24, scene.Cloud.Cloud.Count);
        int Color(int i) { var (r, g, b) = scene.Cloud.Cloud.GetColor(i); return (r << 16) | (g << 8) | b; }
        // 前 12 个是工具位置，后 12 个是各组算出的标定物位置：只有第 6 组标红。
        Assert.Equal(new[] { 5 }, Enumerable.Range(0, 12).Where(i => Color(12 + i) == 0xFF4040).ToArray());
        Assert.Contains(scene.Overlays, o => o.Name == "第 6 组误差");
        Assert.Contains(scene.Overlays, o => o.Name == "基座X");
        Assert.Contains("红 1 组", scene.Caption);
    }

    [Fact]
    public void FileEditors_DeclareFiltersAndExistenceChecks()
    {
        WorkflowPropertyEditorAttribute Editor<T>(string property) =>
            typeof(T).GetProperty(property)!.GetCustomAttributes(typeof(WorkflowPropertyEditorAttribute), true).Cast<WorkflowPropertyEditorAttribute>().Single();
        Assert.Contains("*.ply", Editor<ReadVisionPointCloudNodeModel>(nameof(ReadVisionPointCloudNodeModel.FilePath)).Filter);
        Assert.Contains("*.tif", Editor<ReadVisionHeightMapNodeModel>(nameof(ReadVisionHeightMapNodeModel.FilePath)).Filter);
        Assert.Contains("*.pcd", Editor<MatchVisionSurfaceNodeModel>(nameof(MatchVisionSurfaceNodeModel.ModelPath)).Filter);
        Assert.True(Editor<ReadVisionPointCloudNodeModel>(nameof(ReadVisionPointCloudNodeModel.FilePath)).CheckExists);
        Assert.True(Editor<CalibrateVisionHandEyeNodeModel>(nameof(CalibrateVisionHandEyeNodeModel.SamplesPath)).CheckExists);
        Assert.True(Editor<VisionPoseToRobotNodeModel>(nameof(VisionPoseToRobotNodeModel.CalibrationPath)).CheckExists);
        // 保存位置可以是还不存在的新文件。
        Assert.False(Editor<CalibrateVisionHandEyeNodeModel>(nameof(CalibrateVisionHandEyeNodeModel.OutputPath)).CheckExists);
    }

    [Fact]
    public async Task ReadPointCloud_FolderMode_ReadsFilesInOrder()
    {
        var folder = Path.Combine(_folder, "seq"); Directory.CreateDirectory(folder);
        for (int k = 1; k <= 2; k++)
            PointCloudFile.Write(Path.Combine(folder, $"{k:00}.ply"), VisionPointCloud.FromPoints(Enumerable.Range(0, k * 3).Select(i => new Point3D(i, k, 0))));
        File.WriteAllText(Path.Combine(folder, "readme.txt"), "not a cloud");
        var node = new ReadVisionPointCloudNodeModel { Id = "rp", SourceMode = EWorkflow3DFileSource.Folder, FolderPath = folder, Extensions = ".ply" };
        Assert.Empty(node.ValidateConfiguration());
        await _session.PrepareAsync(new WorkflowRunPreparationContext(new IWorkflowNodeModel[] { node }, WorkflowRunScopeKind.Root), default);
        await _session.ReleasePreviousRunAsync(default);
        Assert.Equal(3, (await Run<WorkflowPointCloud>(node, new ReadVisionPointCloudNodeHandler())).Count);
        Assert.Equal(6, (await Run<WorkflowPointCloud>(node, new ReadVisionPointCloudNodeHandler())).Count);
        var end = await Assert.ThrowsAsync<InvalidOperationException>(() => Run<WorkflowPointCloud>(node, new ReadVisionPointCloudNodeHandler()));
        Assert.Contains("文件序列已经结束", end.Message);

        Assert.Contains("必须填写文件夹。", new ReadVisionPointCloudNodeModel { SourceMode = EWorkflow3DFileSource.Folder }.ValidateConfiguration());
        Assert.Empty(new ReadVisionHeightMapNodeModel { SourceMode = EWorkflow3DFileSource.Folder, FolderPath = folder }.ValidateConfiguration());
    }

    private sealed class NoImages : IImageFileReader
    {
        public Task<IImageSource> ReadAsync(string path, CancellationToken token = default) => throw new NotSupportedException();
    }
}
