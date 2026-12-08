using DP.Vision;
using DP.Vision.Algorithms;

namespace DP.WorkFlow.Tests;

/// <summary>
/// 像素→世界标定：三种点来源（表格、点文件、标定板）、标定点采集、世界坐标映射、对位与本帧坐标系接新标定、相机身份检查。
/// </summary>
public sealed class VisionWorldCalibrationNodeTests
{
    // 图像 Y 向下、机械 Y 向上：world = (100 + 0.05 x, 50 − 0.05 y)，旋转中心在世界 (102, 48)。
    private static Coordinate2D World(double x, double y) => new(100 + .05 * x, 50 - .05 * y);
    private static Coordinate2D ImageOf(Coordinate2D world) => new((world.X - 100) / .05, (50 - world.Y) / .05);

    private static readonly (double X, double Y)[] Grid = { (100, 100), (500, 100), (900, 100), (100, 400), (500, 400), (900, 400), (100, 700), (500, 700), (900, 700) };

    private static IEnumerable<Coordinate2D> RotationTrack() =>
        Enumerable.Range(0, 4).Select(i => ImageOf(new Coordinate2D(102 + 6 * Math.Cos(i * .4), 48 + 6 * Math.Sin(i * .4))));

    private static ImageFrame Frame(string id = "f", int width = 1000, int height = 800, string source = "Cam1")
    {
        using var image = VisionImage.CopyFrom(new ImageInfo(width, height, EPixelLayout.Gray8), new byte[width * height]);
        return new ImageFrame(id, image, source);
    }

    private static WorkflowInput<T> Bound<T>(string node) => WorkflowInput<T>.FromBinding(new WorkflowBindingKey(node, "$"));

    private static CalibrateVisionWorldNodeModel TableNode() => new()
    {
        Id = "cal", Model = ECalibrationModel.Similarity, CameraId = "Cam1", ImageWidth = 1000, ImageHeight = 800,
        Points = Grid.Select(p => { var w = World(p.X, p.Y); return new WorkflowWorldCalibrationPoint { ImageX = p.X, ImageY = p.Y, WorldX = w.X, WorldY = w.Y }; }).ToList(),
        RotationPoints = RotationTrack().Select(p => new WorkflowImageTrackPoint { ImageX = p.X, ImageY = p.Y }).ToList()
    };

    private static async Task<NodeExecutionResult> Run(IWorkflowNodeModel node, IWorkflowNodeHandler handler, Dictionary<object, object?>? inputs = null, WorkflowServiceProvider? services = null) =>
        await new WorkflowNodeTrialRunner(new WorkflowNodeHandlerCatalog().Register(handler), new WorkflowContext(services ?? Services()))
            .RunAsync(node, inputs ?? new Dictionary<object, object?>(ReferenceEqualityComparer.Instance));

    private static WorkflowServiceProvider Services() => new WorkflowServiceProvider().Add<IPointCalibrator>(new PointCalibrator());

    private static Dictionary<object, object?> Inputs(params (object Key, object? Value)[] values)
    {
        var map = new Dictionary<object, object?>(ReferenceEqualityComparer.Instance);
        foreach (var (key, value) in values) map[key] = value;
        return map;
    }

    private static async Task<VisionCalibration> Solve(CalibrateVisionWorldNodeModel node, Dictionary<object, object?>? inputs = null, WorkflowServiceProvider? services = null)
    {
        var result = await Run(node, new CalibrateVisionWorldNodeHandler(), inputs, services);
        Assert.True(result.Success, result.Message);
        return Assert.IsType<VisionCalibration>(result.Output);
    }

    [Fact]
    public async Task Table_SolvesMirroredSimilarityWithRotationCenter_AndChecksConfiguration()
    {
        var node = TableNode();
        Assert.Empty(node.ValidateConfiguration());
        Assert.Equal("algorithm", Assert.Single(node.GetAlgorithmSlots()).Name);
        var calibration = await Solve(node);
        Assert.Equal(("机械坐标", "mm", "Cam1", 1000, 800), (calibration.WorldName, calibration.Unit, calibration.CameraId, calibration.ImageWidth, calibration.ImageHeight));
        Assert.True(calibration.IsAffine);
        var mapped = calibration.Transform(new Coordinate2D(321, 654));
        Assert.Equal(World(321, 654).X, mapped.X, 6); Assert.Equal(World(321, 654).Y, mapped.Y, 6);
        Assert.Equal(102, calibration.RotationCenter!.Value.X, 6); Assert.Equal(48, calibration.RotationCenter!.Value.Y, 6);

        node.MaximumRms = 1e-12;
        node.Points[0].WorldX += .5;
        await Assert.ThrowsAnyAsync<Exception>(() => Run(node, new CalibrateVisionWorldNodeHandler()));

        var bad = TableNode();
        bad.Model = ECalibrationModel.Projective; bad.Points = bad.Points.Take(3).ToList(); bad.RotationPoints = bad.RotationPoints.Take(2).ToList();
        bad.ImageWidth = 0; bad.LensParameters = "1 2 3";
        var errors = bad.ValidateConfiguration();
        Assert.Contains("请填写标定图像尺寸。", errors);
        Assert.Contains("旋转轨迹点至少 3 个。", errors);
        Assert.Contains(errors, e => e.StartsWith("镜头参数无效", StringComparison.Ordinal));
    }

    [Fact]
    public async Task CollectThenFile_WritesPointsAndRecalibratesWhenFileChanges()
    {
        var folder = Path.Combine(Path.GetTempPath(), "dp-ninept-" + Guid.NewGuid().ToString("N"));
        var file = Path.Combine(folder, "points.csv");
        try
        {
            var collect = new CollectVisionCalibrationPointNodeModel
            {
                Id = "collect", PointFile = file, ImageX = Bound<double>("loc"), ImageY = Bound<double>("loc"), WorldX = Bound<double>("axis"), WorldY = Bound<double>("axis"),
                StartNew = Bound<bool>("loop")
            };
            Assert.Empty(collect.ValidateConfiguration());
            WorkflowCalibrationCollectResult? last = null;
            for (int i = 0; i < Grid.Length; i++)
            {
                var w = World(Grid[i].X, Grid[i].Y);
                var r = await Run(collect, new CollectVisionCalibrationPointNodeHandler(), Inputs((collect.ImageX, Grid[i].X), (collect.ImageY, Grid[i].Y), (collect.WorldX, w.X), (collect.WorldY, w.Y), (collect.StartNew, i == 0)));
                Assert.True(r.Success, r.Message);
                last = Assert.IsType<WorkflowCalibrationCollectResult>(r.Output);
            }
            collect.Kind = EVisionCalibrationPointKind.Rotation;
            foreach (var p in RotationTrack())
                last = Assert.IsType<WorkflowCalibrationCollectResult>((await Run(collect, new CollectVisionCalibrationPointNodeHandler(),
                    Inputs((collect.ImageX, p.X), (collect.ImageY, p.Y), (collect.WorldX, 0d), (collect.WorldY, 0d), (collect.StartNew, false)))).Output);
            Assert.Equal((file, 9, 4), (last!.FilePath, last.PointCount, last.RotationCount));

            var node = new CalibrateVisionWorldNodeModel { Id = "cal", PointSource = EVisionCalibrationPointSource.File, PointFile = file, Model = ECalibrationModel.Affine, ImageWidth = 1000, ImageHeight = 800 };
            Assert.Empty(node.ValidateConfiguration());
            var first = await Solve(node);
            Assert.Equal(102, first.RotationCenter!.Value.X, 6);
            Assert.Equal(World(10, 20).Y, first.Transform(new Coordinate2D(10, 20)).Y, 6);

            // 新一轮采集：清空后只写 4 点，标定跟着变。
            collect.Kind = EVisionCalibrationPointKind.Point;
            for (int i = 0; i < 4; i++)
            {
                var g = Grid[i * 2];
                await Run(collect, new CollectVisionCalibrationPointNodeHandler(), Inputs((collect.ImageX, g.X), (collect.ImageY, g.Y), (collect.WorldX, g.X), (collect.WorldY, g.Y), (collect.StartNew, i == 0)));
            }
            var second = await Solve(node);
            Assert.Null(second.RotationCenter);
            Assert.Equal(10, second.Transform(new Coordinate2D(10, 20)).X, 6);

            File.AppendAllText(file, "Q,1,2\r\n");
            await Assert.ThrowsAnyAsync<Exception>(() => Run(node, new CalibrateVisionWorldNodeHandler()));
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
    }

    [Fact]
    public async Task Board_UsesDetectedPointsAndTakesCameraAndSizeFromFrame()
    {
        using var frame = Frame(source: "Cam2");
        var node = new CalibrateVisionWorldNodeModel { Id = "cal", PointSource = EVisionCalibrationPointSource.Board, Frame = Bound<ImageFrame>("img"), Columns = 4, Rows = 3, Pitch = 5, Model = ECalibrationModel.Projective };
        Assert.Empty(node.ValidateConfiguration());
        Assert.Equal(new[] { "algorithm", "detector" }, node.GetAlgorithmSlots().Select(s => s.Name));
        var services = Services().Add<ICalibrationTargetDetector>(new GridDetector());
        var calibration = await Solve(node, Inputs((node.Frame, frame)), services);
        Assert.Equal(("Cam2", 1000, 800, ECalibrationModel.Projective), (calibration.CameraId, calibration.ImageWidth, calibration.ImageHeight, calibration.Model));
        // 板点 i 在图像 (200 + 40c, 100 + 40r)，世界 (5c, 5r)。
        var w = calibration.Transform(new Coordinate2D(260, 180));
        Assert.Equal(7.5, w.X, 6); Assert.Equal(10, w.Y, 6);
        Assert.False(calibration.IsAffine);

        await Assert.ThrowsAsync<InvalidOperationException>(() => Run(node, new CalibrateVisionWorldNodeHandler(), Inputs((node.Frame, frame)), Services().Add<ICalibrationTargetDetector>(new GridDetector { Find = false })));
        Assert.Contains("标定板方式需要绑定输入图像。", new CalibrateVisionWorldNodeModel { PointSource = EVisionCalibrationPointSource.Board }.ValidateConfiguration());
    }

    [Fact]
    public async Task MapToWorld_MapsNumbersPointsLinesAndCoordinateSystems_AndChecksCamera()
    {
        var calibration = await Solve(TableNode());
        using var frame = Frame();
        var node = new MapVisionToWorldNodeModel { Id = "map", Calibration = Bound<VisionCalibration>("cal"), Frame = Bound<ImageFrame>("img"), X = Bound<double>("loc"), Y = Bound<double>("loc"), Angle = Bound<double>("loc") };
        Assert.Empty(node.ValidateConfiguration());
        async Task<VisionWorldMapResult> Map(params (object, object?)[] extra)
        {
            var r = await Run(node, new MapVisionToWorldNodeHandler(), Inputs(extra.Prepend((node.Calibration, calibration)).Prepend((node.Frame, frame)).ToArray()));
            Assert.True(r.Success, r.Message);
            return Assert.IsType<VisionWorldMapResult>(r.Output);
        }

        // 图像中顺时针 30° → 机械 Y 向上时为 −30°。
        var numbers = await Map((node.X, 200d), (node.Y, 300d), (node.Angle, 30d));
        Assert.Equal((World(200, 300).X, World(200, 300).Y), (numbers.X, numbers.Y));
        Assert.Equal(-30, numbers.AngleDegrees, 6);
        Assert.Equal(("mm", "机械坐标", 200d, 300d), (numbers.Unit, numbers.WorldName, numbers.ImageX, numbers.ImageY));

        node.Input = EVisionWorldMapInput.Point; node.Point = Bound<VisionPoint>("pt");
        var point = await Map((node.Point, new VisionPoint("f", new PointD(40, 60))));
        Assert.Equal(World(40, 60).X, point.X, 9);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Run(node, new MapVisionToWorldNodeHandler(), Inputs((node.Calibration, calibration), (node.Frame, frame), (node.Point, new VisionPoint("other", new PointD(40, 60))))));

        node.Input = EVisionWorldMapInput.Line; node.Line = Bound<VisionLine>("ln");
        var line = await Map((node.Line, new VisionLine(new VisionPoint("f", new PointD(100, 100)), new VisionPoint("f", new PointD(100, 300)))));
        Assert.Equal(10, line.Length, 9); Assert.Equal(-90, line.AngleDegrees, 9);
        Assert.Equal(World(100, 300).Y, line.Y2, 9);

        node.Input = EVisionWorldMapInput.CoordinateSystem; node.CoordinateSystem = Bound<VisionCoordinateSystemResult>("cs");
        var system = VisionCoordinateBuilder.FromPose(new VisionCoordinateDefinition("w", "工件", 1, EVisionCoordinateUnit.ReferencePixel), frame, new PointD(400, 200), Math.PI / 6, 1);
        var origin = await Map((node.CoordinateSystem, new VisionCoordinateSystemResult(system)));
        Assert.Equal(World(400, 200).X, origin.X, 9); Assert.Equal(-30, origin.AngleDegrees, 6);

        // 别的相机的图、尺寸不同的图都拒绝。
        node.Input = EVisionWorldMapInput.Numbers;
        using var otherCamera = Frame(source: "Cam9");
        Assert.Contains("Cam9", (await Assert.ThrowsAsync<InvalidOperationException>(() => Run(node, new MapVisionToWorldNodeHandler(), Inputs((node.Calibration, calibration), (node.Frame, otherCamera), (node.X, 0d), (node.Y, 0d), (node.Angle, 0d))))).Message);
        using var smaller = Frame(width: 640, height: 480);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Run(node, new MapVisionToWorldNodeHandler(), Inputs((node.Calibration, calibration), (node.Frame, smaller), (node.X, 0d), (node.Y, 0d), (node.Angle, 0d))));
        Assert.Contains("必须绑定标定结果。", new MapVisionToWorldNodeModel().ValidateConfiguration());
    }

    [Fact]
    public async Task AlignmentAndMapCoordinate_AcceptNewCalibration()
    {
        var calibration = await Solve(TableNode());
        var align = new ComputeVisionAlignmentNodeModel
        {
            Id = "align", Calibration = Bound<IPlaneTransform>("cal"),
            X1 = WorkflowInput<double>.FromLiteral(220), Y1 = WorkflowInput<double>.FromLiteral(310), Angle = WorkflowInput<double>.FromLiteral(4),
            TargetX1 = WorkflowInput<double>.FromLiteral(200), TargetY1 = WorkflowInput<double>.FromLiteral(300), TargetAngle = WorkflowInput<double>.FromLiteral(1.5)
        };
        Assert.Empty(align.ValidateConfiguration());
        var result = await Run(align, new ComputeVisionAlignmentNodeHandler(), Inputs((align.Calibration, calibration)));
        Assert.True(result.Success, result.Message);
        var expected = AlignmentSolver.Solve(calibration.MapPose(new(220, 310), 4), calibration.MapPose(new(200, 300), 1.5), new Coordinate2D(102, 48));
        var output = Assert.IsType<VisionAlignmentResult>(result.Output);
        Assert.Equal(expected.DeltaX, output.DeltaX, 6); Assert.Equal(2.5, output.DeltaAngle, 6);

        var map = new MapVisionCoordinateNodeModel { Id = "map", Calibration = Bound<IPlaneTransform>("cal"), X = WorkflowInput<double>.FromLiteral(500), Y = WorkflowInput<double>.FromLiteral(400), RotationRadians = Math.PI / 2 };
        var mapped = Assert.IsType<Coordinate2D>((await Run(map, new MapVisionCoordinateNodeHandler(), Inputs((map.Calibration, calibration)))).Output);
        // 世界 (125, 30) 绕 (102, 48) 转 90° → (120, 71)。
        Assert.Equal(120, mapped.X, 6); Assert.Equal(71, mapped.Y, 6);
        var affine = CalibrationSolver.SolveAffine(Grid.Select(p => new CalibrationSample(new Coordinate2D(p.X, p.Y), World(p.X, p.Y))).ToArray(), RotationTrack().Select(p => World(p.X, p.Y)).ToArray());
        var legacy = Assert.IsType<Coordinate2D>((await Run(map, new MapVisionCoordinateNodeHandler(), Inputs((map.Calibration, affine)))).Output);
        Assert.Equal(affine.TransformWithRotation(new Coordinate2D(500, 400), Math.PI / 2).X, legacy.X, 9);
    }

    [Fact]
    public async Task CoordinateSystemFromCalibration_IsMillimetreFrameCoordinates()
    {
        var calibration = await Solve(TableNode());
        using var frame = Frame();
        using var scope = new WorkflowVisionFrameScope();
        var node = new BuildVisionCoordinateSystemNodeModel { Id = "cs", Frame = Bound<ImageFrame>("img"), Mode = EVisionCoordinateBuildMode.Calibration, Unit = EVisionCoordinateUnit.Millimeter, Calibration = Bound<VisionCalibration>("cal") };
        Assert.DoesNotContain(node.ValidateConfiguration(), e => e.Contains("标定", StringComparison.Ordinal));
        var r = await Run(node, new BuildVisionCoordinateSystemNodeHandler(), Inputs((node.Frame, frame), (node.Calibration, calibration)), Services().Add<IWorkflowVisionFrameScope>(scope));
        Assert.True(r.Success, r.Message);
        var system = Assert.IsType<VisionCoordinateSystemResult>(r.Output);
        var local = system.CoordinateSystem.ImageToLocal.Map(new Coordinate2D(300, 500));
        Assert.Equal(World(300, 500).X, local.X, 6); Assert.Equal(World(300, 500).Y, local.Y, 6);
        Assert.Equal(calibration.RmsError, system.CalibrationRms);
    }

    [Fact]
    public void CameraIdentity_IsTrimmedAndMarkedAfterUndistortion()
    {
        using var frame = Frame(source: " Top ");
        Assert.Equal("Top", frame.SourceId);
        Assert.Equal("Top/去畸变", UndistortVisionImageNodeHandler.UndistortedSource(frame.SourceId));
        Assert.Equal(string.Empty, UndistortVisionImageNodeHandler.UndistortedSource(string.Empty));
    }

    private sealed class GridDetector : ICalibrationTargetDetector
    {
        public bool Find { get; set; } = true;
        public CalibrationTargetObservation? Detect(IImageSource image, CalibrationTargetSpec spec, CancellationToken token = default) => !Find ? null
            : new CalibrationTargetObservation(spec, Enumerable.Range(0, spec.Count).Select(i => new PointD(200 + 40 * (i % spec.Columns), 100 + 40 * (i / spec.Columns))).ToArray());
    }
}
