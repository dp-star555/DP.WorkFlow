using DP.Vision;
using DP.Vision.Algorithms;
using DP.WorkFlow.Persistence.Json;

namespace DP.WorkFlow.Tests;

/// <summary>三维节点：高度图带同帧显示图、ROI 测量、基准面、段差、去倾斜、点云读取/滤波/转高度图、混帧拒绝。</summary>
public sealed class Vision3DNodeTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "dpwf3d-" + Guid.NewGuid().ToString("N"));
    private readonly WorkflowVisionFrameScope _scope = new();

    public Vision3DNodeTests() => Directory.CreateDirectory(_folder);

    public void Dispose()
    {
        _scope.Dispose();
        try { Directory.Delete(_folder, true); } catch (IOException) { }
    }

    private static WorkflowInput<T> Bound<T>(string node) => WorkflowInput<T>.FromBinding(new WorkflowBindingKey(node, "$"));

    private WorkflowServiceProvider Services() => new WorkflowServiceProvider()
        .Add<IWorkflowVisionFrameScope>(_scope)
        .Add<IPlaneFitter>(new PlaneFitter())
        .Add<IHeightMeasurer>(new HeightMeasurer())
        .Add<IPointCloudFilter>(new PointCloudFilter())
        .Add<IHeightThresholder>(new HeightThresholder())
        .Add<IHeightProfiler>(new HeightProfiler());

    private Task<NodeExecutionResult> Run(IWorkflowNodeModel node, IWorkflowNodeHandler handler, Dictionary<object, object?>? inputs = null) =>
        new WorkflowNodeTrialRunner(new WorkflowNodeHandlerCatalog().Register(handler), new WorkflowContext(Services()))
            .RunAsync(node, inputs ?? new Dictionary<object, object?>(ReferenceEqualityComparer.Instance));

    private static Dictionary<object, object?> Inputs(params (object Key, object? Value)[] pairs)
    {
        var map = new Dictionary<object, object?>(ReferenceEqualityComparer.Instance);
        foreach (var (key, value) in pairs) map[key] = value;
        return map;
    }

    /// <summary>
    /// 100×60 倾斜底面 z = 1 + 0.01·x + 0.02·y，右侧方块（x 60..89，y 20..39）高出 0.5；左上角 4×4 无效。间距 0.1 mm。
    /// </summary>
    private static VisionHeightMap StepMap()
    {
        int w = 100, h = 60;
        var z = new float[w * h];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                double v = 1 + .01 * x + .02 * y;
                if (x >= 60 && x < 90 && y >= 20 && y < 40) v += .5;
                if (x < 4 && y < 4) v = double.NaN;
                z[y * w + x] = (float)v;
            }
        return VisionHeightMap.FromHeights(w, h, z, .1, .1);
    }

    private static WorkflowVisionRoi Rect(string id, double cx, double cy, double width, double height) =>
        new() { Id = id, Shape = EWorkflowVisionRoiShape.Rectangle, CenterX = cx, CenterY = cy, Width = width, Height = height };

    private async Task<WorkflowHeightMap> ReadStepMap(string id = "h")
    {
        var path = Path.Combine(_folder, id + ".tif");
        HeightMapFile.Write(path, StepMap());
        var node = new ReadVisionHeightMapNodeModel { Id = id, FilePath = path, HasInvalidValue = false };
        Assert.Empty(node.ValidateConfiguration());
        var result = await Run(node, new ReadVisionHeightMapNodeHandler());
        Assert.True(result.Success, result.Message);
        result.Projection?.Commit(1);
        return Assert.IsType<WorkflowHeightMap>(result.Output);
    }

    [Fact]
    public async Task ReadHeightMap_PublishesSameFrameDisplayAndPreview()
    {
        var map = await ReadStepMap();
        Assert.Equal((100, 60), (map.Width, map.Height));
        Assert.Equal(.1, map.ScaleX, 9);
        Assert.Equal(EPixelLayout.Bgr24, map.Display.Image.Info.Layout);
        Assert.Equal((100, 60), (map.Display.Image.Info.Width, map.Display.Image.Info.Height));
        Assert.Equal(map.FrameId, map.Display.FrameId);
        Assert.Equal(100 * 60 - 16, map.ValidCount);
        Assert.Equal(1.04, map.MinHeight, 5); // 左上 4×4 无效，最低点在 (4, 0)
        using var preview = _scope.Capture("h");
        Assert.NotNull(preview);
        Assert.Equal(map.FrameId, preview!.Frame.FrameId);
        Assert.Same(map, preview.Facts);

        Assert.Contains("必须填写文件路径或绑定路径。", new ReadVisionHeightMapNodeModel().ValidateConfiguration());
        Assert.Contains("色阶下限必须小于上限。", new ReadVisionHeightMapNodeModel { FilePath = "a.tif", AutoColorRange = false, ColorLow = 2, ColorHigh = 1 }.ValidateConfiguration());
    }

    [Fact]
    public void BindingHeightMap_FollowsDisplayFrame()
    {
        var node = new MeasureVisionHeightNodeModel { Id = "m", HeightMap = Bound<WorkflowHeightMap>("h") };
        Assert.Equal(new WorkflowBindingKey("h", "Display"), node.Frame.Binding);
        Assert.Empty(node.ValidateConfiguration());
        Assert.Contains("输入高度图必须为绑定。", new MeasureVisionHeightNodeModel { Frame = Bound<ImageFrame>("x") }.ValidateConfiguration());
        Assert.Contains("参考测量不能绑定自身结果。", new MeasureVisionHeightNodeModel { Id = "m", HeightMap = Bound<WorkflowHeightMap>("h"), ReferenceMeasurement = Bound<WorkflowHeightMeasurement>("m") }.ValidateConfiguration());
    }

    [Fact]
    public async Task PlaneHeightAndStep_MeasureRelativeToFittedBase()
    {
        var map = await ReadStepMap();
        // 基准面：方块左边的底面。
        var plane = new FitVisionPlaneNodeModel { Id = "p", HeightMap = Bound<WorkflowHeightMap>("h"), DistanceThreshold = .01, MaximumTiltDegrees = .5 };
        plane.Regions.Add(Rect("base", 30, 30, 40, 40));
        Assert.Empty(plane.ValidateConfiguration());
        var planeResult = await Run(plane, new FitVisionPlaneNodeHandler(), Inputs((plane.Frame, map.Display), (plane.HeightMap, map)));
        Assert.True(planeResult.Success, planeResult.Message);
        var fit = Assert.IsType<WorkflowPlaneFit>(planeResult.Output);
        Assert.Equal(1600, fit.PointCount);
        Assert.Equal(1600, fit.InlierCount);
        Assert.True(fit.Flatness < 1e-4, fit.Summary);
        // 每像素 0.1 mm：斜率 dz/dx = 0.1、dz/dy = 0.2 → 倾角约 12.6°，超出 0.5° 上限。
        Assert.False(fit.Passed);
        Assert.Contains("倾角", fit.Reasons[0]);

        // 方块顶面相对基准面：中位数约 0.5 / √(1 + 0.01 + 0.04)。
        var top = new MeasureVisionHeightNodeModel { Id = "top", HeightMap = Bound<WorkflowHeightMap>("h"), ReferencePlane = Bound<WorkflowPlaneFit>("p"), JudgeLimits = true, Lower = .45, Upper = .5 };
        top.Regions.Add(Rect("top", 75, 30, 20, 16));
        Assert.Empty(top.ValidateConfiguration());
        var topResult = await Run(top, new MeasureVisionHeightNodeHandler(), Inputs((top.Frame, map.Display), (top.HeightMap, map), (top.ReferencePlane, fit)));
        Assert.True(topResult.Success, topResult.Message);
        var measured = Assert.IsType<WorkflowHeightMeasurement>(topResult.Output);
        double expected = .5 / Math.Sqrt(1 + .01 + .04);
        Assert.Equal(expected, measured.Median, 4);
        Assert.Equal(expected, measured.Value, 4);
        Assert.True(measured.RelativeToReference);
        Assert.True(measured.Passed, measured.Summary);
        Assert.Equal(320, measured.ValidCount);
        Assert.Equal(2, measured.DisplayItems.Count);

        // 段差：底面区域作参考测量，判定值 = 顶面中位数 − 底面中位数。
        var baseline = new MeasureVisionHeightNodeModel { Id = "base", HeightMap = Bound<WorkflowHeightMap>("h"), ReferencePlane = Bound<WorkflowPlaneFit>("p") };
        baseline.Regions.Add(Rect("base", 30, 30, 20, 16));
        var baseResult = Assert.IsType<WorkflowHeightMeasurement>((await Run(baseline, new MeasureVisionHeightNodeHandler(),
            Inputs((baseline.Frame, map.Display), (baseline.HeightMap, map), (baseline.ReferencePlane, fit)))).Output);
        Assert.Equal(0, baseResult.Median, 4);
        var step = new MeasureVisionHeightNodeModel { Id = "step", HeightMap = Bound<WorkflowHeightMap>("h"), ReferencePlane = Bound<WorkflowPlaneFit>("p"),
            ReferenceMeasurement = Bound<WorkflowHeightMeasurement>("base"), JudgeLimits = true, Lower = .6, Upper = 1 };
        step.Regions.Add(Rect("top", 75, 30, 20, 16));
        var stepResult = Assert.IsType<WorkflowHeightMeasurement>((await Run(step, new MeasureVisionHeightNodeHandler(),
            Inputs((step.Frame, map.Display), (step.HeightMap, map), (step.ReferencePlane, fit), (step.ReferenceMeasurement, baseResult)))).Output);
        Assert.Equal(expected, stepResult.Value, 4);
        Assert.NotNull(stepResult.ReferenceValue);
        Assert.False(stepResult.Passed);
        Assert.Contains("下限", stepResult.Reasons[0]);
        Assert.All(stepResult.DisplayItems, item => Assert.Equal(EVisionDisplayTone.Ng, item.Tone));
    }

    [Fact]
    public async Task MeasureHeight_RejectsMixedFramesAndMissingData()
    {
        var map = await ReadStepMap("h");
        var other = await ReadStepMap("g");
        var node = new MeasureVisionHeightNodeModel { Id = "m", HeightMap = Bound<WorkflowHeightMap>("h") };
        var mixed = await Assert.ThrowsAsync<InvalidOperationException>(() => Run(node, new MeasureVisionHeightNodeHandler(), Inputs((node.Frame, other.Display), (node.HeightMap, map))));
        Assert.Contains("显示图", mixed.Message);

        // 只覆盖无效角的 ROI：没有有效点判 NG，不报错。
        node.Regions.Add(Rect("hole", 2, 2, 4, 4));
        var empty = Assert.IsType<WorkflowHeightMeasurement>((await Run(node, new MeasureVisionHeightNodeHandler(), Inputs((node.Frame, map.Display), (node.HeightMap, map)))).Output);
        Assert.Equal(0, empty.ValidCount);
        Assert.False(empty.Passed);
        Assert.Equal("区域内没有有效点", Assert.Single(empty.Reasons));
    }

    [Fact]
    public async Task Flatten_RemovesTiltAndKeepsGrid()
    {
        var map = await ReadStepMap();
        var plane = new FitVisionPlaneNodeModel { Id = "p", HeightMap = Bound<WorkflowHeightMap>("h"), DistanceThreshold = .01 };
        plane.Regions.Add(Rect("base", 30, 30, 40, 40));
        var fit = Assert.IsType<WorkflowPlaneFit>((await Run(plane, new FitVisionPlaneNodeHandler(), Inputs((plane.Frame, map.Display), (plane.HeightMap, map)))).Output);
        var flatten = new FlattenVisionHeightMapNodeModel { Id = "f", HeightMap = Bound<WorkflowHeightMap>("h"), ReferencePlane = Bound<WorkflowPlaneFit>("p") };
        Assert.Empty(flatten.ValidateConfiguration());
        var flat = Assert.IsType<WorkflowHeightMap>((await Run(flatten, new FlattenVisionHeightMapNodeHandler(), Inputs((flatten.HeightMap, map), (flatten.ReferencePlane, fit)))).Output);
        Assert.NotEqual(map.FrameId, flat.FrameId);
        Assert.Equal((100, 60), (flat.Width, flat.Height));
        Assert.Equal(0, flat.HeightMap[10, 50], 4);
        Assert.Equal(.5, flat.HeightMap[70, 30], 4); // 去倾斜是竖直差
        Assert.Contains("基准面必须为绑定。", new FlattenVisionHeightMapNodeModel { HeightMap = Bound<WorkflowHeightMap>("h") }.ValidateConfiguration());
    }

    [Fact]
    public async Task HeightMapFromImage_ConvertsGray16AndKeepsSource()
    {
        var raw = new byte[8 * 4 * 2];
        for (int i = 0; i < 32; i++) BitConverter.GetBytes((ushort)(i == 0 ? 0 : 1000 + i)).CopyTo(raw, i * 2);
        using var image = VisionImage.CopyFrom(new ImageInfo(8, 4, EPixelLayout.Gray16), raw);
        using var frame = new ImageFrame("depth", image, "camera-3d");
        var node = new VisionHeightMapFromImageNodeModel { Id = "d", Frame = Bound<ImageFrame>("cam"), ZScale = .001, ZOffset = 2 };
        Assert.Empty(node.ValidateConfiguration());
        var result = await Run(node, new VisionHeightMapFromImageNodeHandler(), Inputs((node.Frame, frame)));
        Assert.True(result.Success, result.Message);
        var map = Assert.IsType<WorkflowHeightMap>(result.Output);
        Assert.True(float.IsNaN(map.HeightMap[0, 0]));
        Assert.Equal(2 + 1.031, map.HeightMap[7, 3], 5);
        Assert.Equal(31, map.ValidCount);
        Assert.Equal("camera-3d", map.Display.SourceId);
    }

    [Fact]
    public async Task PointCloud_ReadFilterAndResampleToHeightMap()
    {
        // 20×20 网格（间距 1）+ 一个远离的飞点。
        var xyz = new List<float>();
        for (int y = 0; y < 20; y++) for (int x = 0; x < 20; x++) xyz.AddRange(new[] { (float)x, y, 5f });
        xyz.AddRange(new[] { 10f, 10f, 500f });
        var path = Path.Combine(_folder, "cloud.ply");
        PointCloudFile.Write(path, VisionPointCloud.Adopt(xyz.ToArray()));

        var read = new ReadVisionPointCloudNodeModel { Id = "r", FilePath = path };
        Assert.Empty(read.ValidateConfiguration());
        var readResult = await Run(read, new ReadVisionPointCloudNodeHandler());
        Assert.True(readResult.Success, readResult.Message);
        readResult.Projection?.Commit(1);
        var cloud = Assert.IsType<WorkflowPointCloud>(readResult.Output);
        Assert.Equal(401, cloud.Count);
        Assert.Same(cloud, _scope.CapturePointCloud("r")?.Cloud);

        var filter = new FilterVisionPointCloudNodeModel { Id = "f", Cloud = Bound<WorkflowPointCloud>("r"), Crop = true, MinZ = 0, MaxZ = 100, MinX = -1, MaxX = 30, MinY = -1, MaxY = 30 };
        Assert.Empty(filter.ValidateConfiguration());
        var filtered = Assert.IsType<WorkflowPointCloud>((await Run(filter, new FilterVisionPointCloudNodeHandler(), Inputs((filter.Cloud, cloud)))).Output);
        Assert.Equal(400, filtered.Count);
        Assert.NotEqual(cloud.FrameId, filtered.FrameId);
        Assert.Contains("裁剪", filtered.Note);

        var resample = new VisionPointCloudToHeightMapNodeModel { Id = "hm", Cloud = Bound<WorkflowPointCloud>("f"), ScaleX = 1 };
        Assert.Empty(resample.ValidateConfiguration());
        var map = Assert.IsType<WorkflowHeightMap>((await Run(resample, new VisionPointCloudToHeightMapNodeHandler(), Inputs((resample.Cloud, filtered)))).Output);
        Assert.Equal((20, 20), (map.Width, map.Height));
        Assert.Equal(400, map.ValidCount);
        Assert.Equal(5, map.MaxHeight, 5);

        Assert.Contains("裁剪盒的最小值不能大于最大值。", new FilterVisionPointCloudNodeModel { Cloud = Bound<WorkflowPointCloud>("r"), Crop = true, MinX = 5, MaxX = 1 }.ValidateConfiguration());
    }

    [Fact]
    public async Task Flow_ReadFitMeasure_CompilesBindsAndSurvivesJsonRoundTrip()
    {
        var path = Path.Combine(_folder, "flow.tif");
        HeightMapFile.Write(path, StepMap());
        var read = new ReadVisionHeightMapNodeModel { Id = "h", FilePath = path, HasInvalidValue = false };
        var plane = new FitVisionPlaneNodeModel { Id = "p", HeightMap = Bound<WorkflowHeightMap>("h"), DistanceThreshold = .01 };
        plane.Regions.Add(Rect("base", 30, 30, 40, 40));
        var top = new MeasureVisionHeightNodeModel { Id = "m", HeightMap = Bound<WorkflowHeightMap>("h"), ReferencePlane = Bound<WorkflowPlaneFit>("p"), JudgeLimits = true, Lower = .4, Upper = .6 };
        top.Regions.Add(Rect("top", 75, 30, 20, 16));
        var document = new WorkflowDocument { Name = "三维", EntryNodeId = read.Id };
        foreach (var node in new IWorkflowNodeModel[] { read, plane, top }) document.Nodes.Add(new WorkflowCanvasNode { Node = node });
        document.Connections.Add(new WorkflowConnectionModel { FromNodeId = "h", FromPort = WorkflowPorts.Success, ToNodeId = "p" });
        document.Connections.Add(new WorkflowConnectionModel { FromNodeId = "p", FromPort = WorkflowPorts.Success, ToNodeId = "m" });

        var catalog = new WorkflowNodeCatalog().RegisterImageNodes();
        var store = new WorkflowDocumentJsonStore(catalog);
        var loaded = store.Deserialize(store.Serialize(document)).Document;
        var measure = Assert.IsType<MeasureVisionHeightNodeModel>(loaded.Nodes.Single(n => n.Node.Id == "m").Node);
        Assert.Equal(new WorkflowBindingKey("h", "Display"), measure.Frame.Binding);
        Assert.Equal(new WorkflowBindingKey("h", "$"), measure.HeightMap.Binding);

        var services = Services().Add<IWorkflowRunPreparationService>(_scope).Add<IWorkflowRunResourceOwner>(_scope);
        var engine = new WorkflowEngine(new WorkflowCompiler(catalog).Compile(loaded), new WorkflowNodeHandlerCatalog().RegisterImageNodeHandlers(), new WorkflowContext(services));
        var result = await engine.RunAsync();
        Assert.True(result.Success, result.Message);
        var measured = Assert.IsType<WorkflowHeightMeasurement>(Assert.Single(engine.RunState.NodeOutputs, o => o.NodeId == "m").Value);
        Assert.True(measured.Passed, measured.Summary);
        Assert.Equal(.5 / Math.Sqrt(1.05), measured.Median, 4);
        using var preview = _scope.Capture("m");
        Assert.Same(measured, preview!.Facts);
    }

    private async Task<(WorkflowHeightMap Map, WorkflowPlaneFit Plane)> MapAndPlane()
    {
        var map = await ReadStepMap();
        var plane = new FitVisionPlaneNodeModel { Id = "p", HeightMap = Bound<WorkflowHeightMap>("h"), DistanceThreshold = .01 };
        plane.Regions.Add(Rect("base", 30, 30, 40, 40));
        var fit = Assert.IsType<WorkflowPlaneFit>((await Run(plane, new FitVisionPlaneNodeHandler(), Inputs((plane.Frame, map.Display), (plane.HeightMap, map)))).Output);
        return (map, fit);
    }

    [Fact]
    public async Task HeightThreshold_SelectsBlockAsSameFrameRegion()
    {
        var (map, fit) = await MapAndPlane();
        var node = new VisionHeightThresholdNodeModel { Id = "t", HeightMap = Bound<WorkflowHeightMap>("h"), ReferencePlane = Bound<WorkflowPlaneFit>("p"), Lower = .3 };
        Assert.Empty(node.ValidateConfiguration());
        var result = await Run(node, new VisionHeightThresholdNodeHandler(), Inputs((node.Frame, map.Display), (node.HeightMap, map), (node.ReferencePlane, fit)));
        Assert.True(result.Success, result.Message);
        var region = Assert.IsType<RegionAnalysisResult>(result.Output);
        Assert.Equal(map.FrameId, region.FrameId);
        Assert.Equal(30 * 20, region.Region.AreaPixels);
        Assert.Equal(new RectD(60, 20, 30, 20), region.Region.Bounds);
        // 点云页场景：高亮分割结果、叠加基准面网格；点云在第一次读取时才由高度图转换。
        result.Projection!.Commit(5);
        var scene = _scope.CapturePointCloud("t")!.Scene;
        Assert.Same(region.Region, scene.Focus);
        Assert.Equal("基准面", Assert.Single(scene.Overlays).Name);
        Assert.False(scene.IsCloudReady);
        Assert.Equal((100, 60), (scene.Cloud.Cloud.Width, scene.Cloud.Cloud.Height));
        Assert.True(scene.IsCloudReady);
        Assert.Equal(map.FrameId, scene.Cloud.FrameId);

        // 无基准面时倾斜底面本身也超过 0.3（z ≥ 1），几乎全选。
        node.ReferencePlane = WorkflowInput<WorkflowPlaneFit>.FromLiteral(null);
        var tilted = Assert.IsType<RegionAnalysisResult>((await Run(node, new VisionHeightThresholdNodeHandler(), Inputs((node.Frame, map.Display), (node.HeightMap, map)))).Output);
        Assert.Equal(100 * 60 - 16, tilted.Region.AreaPixels);
        // 选无效点：左上 4×4。
        node.SelectInvalid = true;
        var holes = Assert.IsType<RegionAnalysisResult>((await Run(node, new VisionHeightThresholdNodeHandler(), Inputs((node.Frame, map.Display), (node.HeightMap, map)))).Output);
        Assert.Equal(16, holes.Region.AreaPixels);

        Assert.Contains("至少启用下限或上限。", new VisionHeightThresholdNodeModel { HeightMap = Bound<WorkflowHeightMap>("h"), UseLower = false }.ValidateConfiguration());
        Assert.Contains("下限不能大于上限。", new VisionHeightThresholdNodeModel { HeightMap = Bound<WorkflowHeightMap>("h"), UseUpper = true, Lower = 1, Upper = 0 }.ValidateConfiguration());
    }

    [Fact]
    public async Task Profile_AcrossStep_MeasuresPeakToValley()
    {
        var (map, fit) = await MapAndPlane();
        var node = new MeasureVisionProfileNodeModel { Id = "s", HeightMap = Bound<WorkflowHeightMap>("h"), ReferencePlane = Bound<WorkflowPlaneFit>("p"), JudgeLimits = true, Lower = .45, Upper = .55 };
        Assert.True(node.FitPlaceholderRange(100, 60));
        Assert.Equal((50d, 30d, 60d), (node.Regions[0].CenterX, node.Regions[0].CenterY, node.Regions[0].Width));
        node.Regions[0].Width = 80; node.Regions[0].Height = 3;
        Assert.False(node.FitPlaceholderRange(100, 60));
        Assert.Empty(node.ValidateConfiguration());
        var result = await Run(node, new MeasureVisionProfileNodeHandler(), Inputs((node.Frame, map.Display), (node.HeightMap, map), (node.ReferencePlane, fit)));
        Assert.True(result.Success, result.Message);
        var profile = Assert.IsType<WorkflowHeightProfile>(result.Output);
        Assert.Equal(81, profile.Points.Count);
        Assert.Equal(8, profile.Length, 6); // 80 像素 × 0.1
        Assert.Equal(.5 / Math.Sqrt(1.05), profile.Max, 3);
        Assert.Equal(0, profile.Min, 3);
        Assert.True(profile.Passed, profile.Summary);
        Assert.Equal(3, profile.DisplayItems.Count);
        // 点云页：截面线在世界坐标里落回绝对高度（相对基准面的高度加回基准面）。
        result.Projection!.Commit(6);
        var scene = _scope.CapturePointCloud("s")!.Scene;
        Assert.Null(scene.Focus);
        var line = scene.Overlays.First(o => o.Name == "截面").Polylines.SelectMany(l => l).ToArray();
        Assert.Equal(81 - 0, line.Length);
        var mid = line[40]; // 像素 (50, 30) 处：底面 z = 1 + 0.01·49.5 + 0.02·29.5
        Assert.Equal(4.95, mid.X, 6);
        Assert.Equal(1 + .01 * 49.5 + .02 * 29.5, mid.Z, 2);
        Assert.Contains(scene.Overlays, o => o.Name == "基准面");

        // 竖直矩形：沿长边（高度方向）取截面。
        var (start, end, band) = MeasureVisionProfileNodeModel.Path(10, 20, 4, 30, 0);
        Assert.Equal((10d, 5d, 10d, 35d, 4d), (start.X, start.Y, end.X, end.Y, band));
        node.Regions.Add(Rect("extra", 10, 10, 4, 4));
        Assert.Contains("截面需要且只需要一个启用的包含矩形 ROI（沿长边取截面，短边为平均带宽）。", node.ValidateConfiguration());
    }

    [Fact]
    public async Task FitPlane_SingleRowRoi_RejectedAsVertical()
    {
        var map = await ReadStepMap();
        var node = new FitVisionPlaneNodeModel { Id = "p", HeightMap = Bound<WorkflowHeightMap>("h"), DistanceThreshold = .01, MinimumInliers = 3 };
        node.Regions.Add(Rect("line", 30, 30.5, 40, 1));
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Run(node, new FitVisionPlaneNodeHandler(), Inputs((node.Frame, map.Display), (node.HeightMap, map))));
        Assert.Contains("接近竖直", error.Message);
    }
}
