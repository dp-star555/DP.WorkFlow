using DP.Vision;
using DP.Vision.Algorithms;

namespace DP.WorkFlow.Tests;

/// <summary>灰度统计、区域运算、鲁棒拟合圆、图像存储四个通用工具节点。</summary>
public sealed class VisionCommonToolNodeTests
{
    private static WorkflowInput<T> Bound<T>(string node) => WorkflowInput<T>.FromBinding(new WorkflowBindingKey(node, "$"));

    private static ImageFrame Frame(string id, int width = 10, int height = 6, Func<int, int, byte>? value = null)
    {
        var info = new ImageInfo(width, height, EPixelLayout.Gray8);
        var pixels = new byte[info.ByteLength];
        for (int y = 0; y < height; y++) for (int x = 0; x < width; x++) pixels[y * info.Stride + x] = value?.Invoke(x, y) ?? (byte)(x * 10);
        using var image = VisionImage.CopyFrom(info, pixels);
        return new ImageFrame(id, image);
    }

    private static RegionGeometry Box(int x, int y, int w, int h) => new(Enumerable.Range(y, h).Select(row => new RegionRun(row, x, x + w)));

    private static Task<NodeExecutionResult> Run(IWorkflowNodeModel node, IWorkflowNodeHandler handler, WorkflowServiceProvider services, Dictionary<object, object?> inputs) =>
        new WorkflowNodeTrialRunner(new WorkflowNodeHandlerCatalog().Register(handler), new WorkflowContext(services)).RunAsync(node, inputs);

    [Fact]
    public async Task GrayStatistics_ReportsExactStatisticsInsideRange()
    {
        using var frame = Frame("g");
        var node = new GrayVisionStatisticsNodeModel { Id = "stat", Frame = Bound<ImageFrame>("file"), FullImage = false, X = 2, Y = 1, Width = 4, Height = 2 };
        Assert.Empty(node.ValidateConfiguration());
        var services = new WorkflowServiceProvider().Add<IImageHistogramProvider>(new ReferenceHistogram());
        var inputs = new Dictionary<object, object?>(ReferenceEqualityComparer.Instance) { [node.Frame] = frame };
        var result = await Run(node, new GrayVisionStatisticsNodeHandler(), services, inputs);
        Assert.True(result.Success, result.Message);
        var stats = Assert.IsType<WorkflowVisionGrayStatistics>(result.Output);
        // x = 2..5 → 灰度 20,30,40,50，各 2 行。
        Assert.Equal(8, stats.PixelCount);
        Assert.Equal(35, stats.Mean, 6);
        Assert.Equal(Math.Sqrt(125), stats.StandardDeviation, 6);
        Assert.Equal((20, 50, 30), (stats.Minimum, stats.Maximum, stats.Range));
        Assert.Equal(8, stats.Region.AreaPixels);
        Assert.Equal(EVisionDisplayRole.Region, Assert.Single(stats.DisplayItems).Role);
        foreach (var property in typeof(WorkflowVisionGrayStatistics).GetProperties())
            Assert.NotEqual(property.Name, WorkflowOutputDisplayNames.Resolve(property));
    }

    [Theory]
    [InlineData(EVisionRegionSetOperation.Union, 12)]
    [InlineData(EVisionRegionSetOperation.Intersection, 4)]
    [InlineData(EVisionRegionSetOperation.Difference, 4)]
    [InlineData(EVisionRegionSetOperation.SymmetricDifference, 8)]
    [InlineData(EVisionRegionSetOperation.Complement, 52)]
    public async Task RegionSetOperation_CombinesRunsExactly(EVisionRegionSetOperation operation, long area)
    {
        using var frame = Frame("r");
        var a = new RegionAnalysisResult("r", 10, 6, Box(0, 0, 4, 2));
        var b = new RegionAnalysisResult("r", 10, 6, Box(2, 0, 4, 2));
        var node = new RegionVisionSetOperationNodeModel { Id = "set", Frame = Bound<ImageFrame>("file"), RegionA = Bound<RegionAnalysisResult>("a"), RegionB = Bound<RegionAnalysisResult>("b"), Operation = operation };
        Assert.Empty(node.ValidateConfiguration());
        var inputs = new Dictionary<object, object?>(ReferenceEqualityComparer.Instance) { [node.Frame] = frame, [node.RegionA] = a, [node.RegionB] = b };
        var result = await Run(node, new RegionVisionSetOperationNodeHandler(), new WorkflowServiceProvider(), inputs);
        Assert.True(result.Success, result.Message);
        Assert.Equal(area, Assert.IsType<RegionAnalysisResult>(result.Output).Area);
    }

    [Fact]
    public async Task RegionSetOperation_RejectsOtherFrameAndRequiresB()
    {
        using var frame = Frame("r");
        var node = new RegionVisionSetOperationNodeModel { Id = "set", Frame = Bound<ImageFrame>("file"), RegionA = Bound<RegionAnalysisResult>("a") };
        Assert.Contains("区域B必须为绑定。", node.ValidateConfiguration());
        node.Operation = EVisionRegionSetOperation.Complement;
        Assert.Empty(node.ValidateConfiguration());
        var inputs = new Dictionary<object, object?>(ReferenceEqualityComparer.Instance) { [node.Frame] = frame, [node.RegionA] = new RegionAnalysisResult("other", 10, 6, Box(0, 0, 1, 1)) };
        await Assert.ThrowsAsync<ArgumentException>(() => Run(node, new RegionVisionSetOperationNodeHandler(), new WorkflowServiceProvider(), inputs));
    }

    [Fact]
    public void FitRobustCircle_ValidatesAndDisplaysResult()
    {
        var node = new FitVisionRobustCircleNodeModel { Frame = Bound<ImageFrame>("file") };
        Assert.Contains("必须配置1..512个卡尺事实绑定。", node.ValidateConfiguration());
        Assert.Equal(typeof(IRobustCircleFitter), Assert.Single(node.GetAlgorithmSlots()).ContractType);
        var points = Enumerable.Range(0, 24).Select(i => new PointD(50 + 10 * Math.Cos(i * Math.PI / 12), 40 + 10 * Math.Sin(i * Math.PI / 12))).ToList();
        points.Add(new PointD(90, 90));
        var circle = new RobustCircleFitter().Fit("f", points, .2, 128, 3);
        Assert.Equal(24, circle.InlierCount);
        Assert.Equal(2, circle.DisplayItems.Count);
        Assert.Contains("半径 10.000", circle.Summary);
    }

    [Fact]
    public void FileNamePattern_ExpandsTokensAndSanitizes()
    {
        var now = new DateTime(2026, 12, 6, 9, 8, 7, 65);
        var path = VisionImageFileNames.Expand(SaveVisionImageNodeModel.DefaultPattern, now, 42, false, "相机1", "f:1");
        Assert.Equal(Path.Combine("20261206", "NG", "090807_065_000042"), path);
        Assert.Equal("相机1_f_1", VisionImageFileNames.Expand("{node}_{frame}", now, 1, true, "相机1", "f:1"));
        Assert.Throws<ArgumentException>(() => VisionImageFileNames.Expand("..", now, 1, true, "n", "f"));
        Assert.Contains("文件名模板不能包含 . 或 .. 目录。", new SaveVisionImageNodeModel { Frame = Bound<ImageFrame>("file"), Folder = Path.GetTempPath(), FileNamePattern = "../x" }.ValidateConfiguration());
    }

    [Fact]
    public async Task SaveImage_WritesSynchronouslyAndHonoursCondition()
    {
        using var frame = Frame("s");
        var writer = new RecordingWriter();
        var folder = Path.Combine(Path.GetTempPath(), "存图测试-" + Guid.NewGuid().ToString("N"));
        var node = new SaveVisionImageNodeModel { Id = "save", Frame = Bound<ImageFrame>("file"), Passed = Bound<bool>("judge"), Folder = folder, Background = false, Condition = EVisionImageSaveCondition.OnlyNg, Format = EImageFileFormat.Bmp };
        Assert.Empty(node.ValidateConfiguration());
        var handler = new SaveVisionImageNodeHandler(new WorkflowVisionImageSaveQueue(), () => new DateTime(2026, 1, 2, 3, 4, 5), _ => null);
        var services = new WorkflowServiceProvider().Add<IImageFileWriter>(writer);
        var ok = new Dictionary<object, object?>(ReferenceEqualityComparer.Instance) { [node.Frame] = frame, [node.Passed] = true };
        var skipped = Assert.IsType<WorkflowVisionImageSaveResult>((await Run(node, handler, services, ok)).Output);
        Assert.False(skipped.Saved); Assert.Equal("不满足存图条件", skipped.SkipReason); Assert.Empty(writer.Paths);

        var ng = new Dictionary<object, object?>(ReferenceEqualityComparer.Instance) { [node.Frame] = frame, [node.Passed] = false };
        var saved = Assert.IsType<WorkflowVisionImageSaveResult>((await Run(node, handler, services, ng)).Output);
        Assert.True(saved.Saved); Assert.False(saved.Background); Assert.Equal(123, saved.Bytes);
        Assert.Equal(Path.Combine(folder, "20260102", "NG", "030405_000_") , saved.Path.Substring(0, saved.Path.Length - "000001.bmp".Length));
        Assert.EndsWith(".bmp", Assert.Single(writer.Paths));
    }

    [Fact]
    public async Task SaveImage_BackgroundQueueWritesLaterAndReportsFailuresOnNextRun()
    {
        using var frame = Frame("b");
        var writer = new RecordingWriter { Fail = true };
        using var queue = new WorkflowVisionImageSaveQueue();
        var node = new SaveVisionImageNodeModel { Id = "bg", Frame = Bound<ImageFrame>("file"), Folder = Path.GetTempPath(), Format = EImageFileFormat.Bmp, MinimumFreeMegabytes = 1 };
        var handler = new SaveVisionImageNodeHandler(queue, () => DateTime.Now, _ => long.MaxValue);
        var services = new WorkflowServiceProvider().Add<IImageFileWriter>(writer);
        var inputs = new Dictionary<object, object?>(ReferenceEqualityComparer.Instance) { [node.Frame] = frame };
        var first = Assert.IsType<WorkflowVisionImageSaveResult>((await Run(node, handler, services, inputs)).Output);
        Assert.True(first.Background); Assert.True(first.Saved); Assert.Equal(1, first.Pending);
        Assert.True(queue.WaitIdle("bg", TimeSpan.FromSeconds(5)));
        Assert.Single(writer.Paths);
        var second = await Assert.ThrowsAsync<IOException>(() => Run(node, handler, services, inputs));
        Assert.Contains("后台存图有 1 张失败", second.Message);

        var full = new SaveVisionImageNodeHandler(queue, () => DateTime.Now, _ => 10L * 1024 * 1024);
        node.MinimumFreeMegabytes = 100;
        var low = Assert.IsType<WorkflowVisionImageSaveResult>((await Run(node, full, services, inputs)).Output);
        Assert.False(low.Saved); Assert.Contains("低于下限", low.SkipReason);
    }

    private sealed class ReferenceHistogram : IImageHistogramProvider
    {
        public ImageHistogram Compute(IImageSource image, PixelBounds bounds, RegionGeometry? mask = null, CancellationToken token = default) =>
            ImageHistogramChecks.FromRuns(image, bounds, mask ?? Box(bounds.X, bounds.Y, bounds.Width, bounds.Height), token);
    }

    private sealed class RecordingWriter : IImageFileWriter
    {
        public List<string> Paths { get; } = new();
        public bool Fail { get; init; }
        public long Write(IImageSource image, string path, ImageWriteOptions options, CancellationToken token = default)
        {
            lock (Paths) Paths.Add(path);
            if (Fail) throw new IOException("磁盘拔掉了");
            return 123;
        }
    }
}
