using DP.Vision;
using DP.Vision.Algorithms;

namespace DP.WorkFlow.Tests;

/// <summary>深度学习分类/检测/分割节点：模型路径写入网络配置，预处理参数换算，后处理坐标回到原图。</summary>
public sealed class VisionDeepLearningNodeTests
{
    private static WorkflowInput<ImageFrame> Bound() => WorkflowInput<ImageFrame>.FromBinding(new WorkflowBindingKey("file", "$"));

    private static ImageFrame Frame(int width, int height)
    {
        using var image = VisionImage.CopyFrom(new ImageInfo(width, height, EPixelLayout.Gray8), Enumerable.Repeat((byte)128, width * height).ToArray());
        return new ImageFrame("source", image);
    }

    private static Task<NodeExecutionResult> Run(IWorkflowNodeModel node, IWorkflowNodeHandler handler, IDeepNetwork network, ImageFrame frame, out SlotBindings bindings)
    {
        var slots = bindings = new SlotBindings(_ => network);
        var services = new WorkflowServiceProvider().Add<IDeepNetwork>(network).Add<IWorkflowVisionAlgorithmBindings>(slots);
        var key = ((AnalyzeVisionFrameNodeModel)node).Frame;
        return new WorkflowNodeTrialRunner(new WorkflowNodeHandlerCatalog().Register(handler), new WorkflowContext(services))
            .RunAsync(node, new Dictionary<object, object?>(ReferenceEqualityComparer.Instance) { [key] = frame });
    }

    [Fact]
    public void Configuration_WritesModelSettingsAndParsesPreprocessing()
    {
        var node = new DeepClassifyVisionNodeModel { Frame = Bound() };
        Assert.Contains("模型文件为空。", node.ValidateConfiguration());
        node.ModelPath = " model.onnx "; node.ModelSha256 = "";
        Assert.Equal("model.onnx", node.Network.Settings["modelPath"]);
        Assert.False(node.Network.Settings.ContainsKey("expectedSha256"));
        node.Mean = "0.485, 0.456，0.406"; node.Std = "0.5";
        Assert.Empty(node.ValidateConfiguration());
        var p = node.Preprocessing();
        Assert.Equal(new[] { .485, .456, .406 }, p.Mean);
        Assert.Equal(new[] { .5, .5, .5 }, p.Std);
        node.ModelPath = "";
        Assert.False(node.Network.Settings.ContainsKey("modelPath"));

        node.ModelPath = "m.onnx"; node.Std = "0,1,1";
        Assert.Contains(node.ValidateConfiguration(), e => e.StartsWith("预处理参数无效", StringComparison.Ordinal));
        node.Std = ""; node.Mean = "a";
        Assert.Contains(node.ValidateConfiguration(), e => e.StartsWith("预处理参数无效", StringComparison.Ordinal));
        node.Mean = ""; node.InputWidth = 4;
        Assert.Contains(node.ValidateConfiguration(), e => e.StartsWith("预处理参数无效", StringComparison.Ordinal));

        var detect = new DeepDetectVisionNodeModel { Frame = Bound(), ModelPath = "d.onnx", Labels = "a;b\nc" };
        Assert.Equal((640, 640, EDeepResize.Letterbox), (detect.InputWidth, detect.InputHeight, detect.Resize));
        Assert.Equal(new[] { "a", "b", "c" }, detect.LabelList());
        Assert.Empty(detect.ValidateConfiguration());
        detect.Iou = 0; detect.MaximumCount = 0;
        Assert.Equal(2, detect.ValidateConfiguration().Count);
        Assert.Equal("network", Assert.Single(detect.GetAlgorithmSlots()).Name);
    }

    [Fact]
    public async Task Classify_RunsNetworkOnRectangle()
    {
        using var frame = Frame(64, 32);
        var network = new FixedNetwork(new DeepTensor(new[] { 1, 3 }, new[] { 0f, 3f, 1f }));
        var node = new DeepClassifyVisionNodeModel { Id = "cls", Frame = Bound(), ModelPath = "m.onnx", InputWidth = 16, InputHeight = 16, Channels = EDeepChannels.Gray, Labels = "ok,scratch,dent", FullImage = false, X = 8, Y = 4, Width = 32, Height = 16 };
        Assert.Empty(node.ValidateConfiguration());
        var result = await Run(node, new DeepClassifyVisionNodeHandler(), network, frame, out var bindings);
        Assert.True(result.Success, result.Message);
        var classified = Assert.IsType<DeepClassificationResult>(result.Output);
        Assert.Equal("scratch", classified.Label);
        Assert.Equal(EAlgorithmStatus.Completed, classified.Status);
        Assert.Equal(new[] { 1, 1, 16, 16 }, network.Input!.Shape);
        Assert.Equal(128f / 255, network.Input.Data[0], 5);
        Assert.Equal("network", Assert.Single(bindings.Calls));

        node.MinimumScore = .99;
        var low = Assert.IsType<DeepClassificationResult>((await Run(node, new DeepClassifyVisionNodeHandler(), network, frame, out _)).Output);
        Assert.Equal("low_score", low.ReasonCode);
    }

    [Fact]
    public async Task Detect_MapsBoxesBackToImage()
    {
        using var frame = Frame(128, 64);
        // 网络输入 64×64 等比填充：比例 0.5，上下各填 16 行。框中心 (32,32) 宽高 16 → 原图 (48,16) 起 32×32。
        var network = new FixedNetwork(new DeepTensor(new[] { 1, 1, 6 }, new[] { 32f, 32f, 16f, 16f, .1f, .8f }));
        var node = new DeepDetectVisionNodeModel { Id = "det", Frame = Bound(), ModelPath = "d.onnx", InputWidth = 64, InputHeight = 64, Labels = "a,b" };
        var result = await Run(node, new DeepDetectVisionNodeHandler(), network, frame, out _);
        Assert.True(result.Success, result.Message);
        var detected = Assert.Single(Assert.IsType<DeepDetectionResult>(result.Output).Detections);
        Assert.Equal("b", detected.Label);
        Assert.Equal((48d, 16d, 32d, 32d), (detected.X, detected.Y, detected.Width, detected.Height));
        Assert.Equal(new[] { 1, 3, 64, 64 }, network.Input!.Shape);
    }

    [Fact]
    public async Task Detect_InRotatedRectangle_StraightensCropAndMapsBoxesBack()
    {
        using var frame = Frame(128, 64);
        // 矩形 ROI 中心 (64,32)、40×20、顺时针转 90°：摆正后裁图 40×20，网络输入同尺寸（比例 1）。
        // 裁图中心的框 (20,10) 8×4 → 原图中心 (64,32)，方向 +90°。
        var network = new FixedNetwork(new DeepTensor(new[] { 1, 1, 5 }, new[] { 20f, 10f, 8f, 4f, .9f }));
        var node = new DeepDetectVisionNodeModel
        {
            Id = "det", Frame = Bound(), ModelPath = "d.onnx", InputWidth = 40, InputHeight = 20, Labels = "a", Channels = EDeepChannels.Gray,
            Regions = new() { new WorkflowVisionRoi { Shape = EWorkflowVisionRoiShape.Rectangle, CenterX = 64, CenterY = 32, Width = 40, Height = 20, Angle = Math.PI / 2 } }
        };
        Assert.Empty(node.ValidateConfiguration());
        var result = await Run(node, new DeepDetectVisionNodeHandler(), network, frame, out _);
        Assert.True(result.Success, result.Message);
        var detections = Assert.IsType<DeepDetectionResult>(result.Output);
        Assert.Equal("source", detections.FrameId);
        var d = Assert.Single(detections.Detections);
        Assert.Equal(64, d.Center.X, 6); Assert.Equal(32, d.Center.Y, 6);
        Assert.Equal((8d, 4d), (d.Width, d.Height));
        Assert.Equal(Math.PI / 2, d.Angle, 9);
        Assert.Equal(new[] { 1, 1, 20, 40 }, network.Input!.Shape);

        node.Regions.Add(new WorkflowVisionRoi { Shape = EWorkflowVisionRoiShape.Ellipse, CenterX = 10, CenterY = 10, Width = 4, Height = 4 });
        Assert.Contains("范围只能是一个矩形。", node.ValidateConfiguration());
        node.Regions.RemoveAt(1); node.FullImage = false;
        Assert.Contains(node.ValidateConfiguration(), e => e.StartsWith("画了矩形范围时", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Segment_ReturnsRegionsInRange()
    {
        using var frame = Frame(32, 32);
        // 2 类输出 8×8：左半为前景。
        var data = new float[2 * 64];
        for (int i = 0; i < 64; i++) { bool left = i % 8 < 4; data[i] = left ? 0 : 1; data[64 + i] = left ? 1 : 0; }
        var network = new FixedNetwork(new DeepTensor(new[] { 1, 2, 8, 8 }, data));
        var node = new DeepSegmentVisionNodeModel { Id = "seg", Frame = Bound(), ModelPath = "s.onnx", InputWidth = 8, InputHeight = 8, Labels = "defect" };
        var result = await Run(node, new DeepSegmentVisionNodeHandler(), network, frame, out _);
        Assert.True(result.Success, result.Message);
        var segment = Assert.Single(Assert.IsType<DeepSegmentationResult>(result.Output).Segments);
        Assert.Equal("defect", segment.Label);
        Assert.Equal(16 * 32, segment.Area);
    }

    private sealed class FixedNetwork(DeepTensor output) : IDeepNetwork
    {
        public DeepTensor? Input { get; private set; }
        public IReadOnlyList<DeepTensor> Run(DeepTensor input, CancellationToken token = default) { Input = input; return new[] { output }; }
    }

    private sealed class SlotBindings(Func<string, object> create) : IWorkflowVisionAlgorithmBindings
    {
        public List<string> Calls { get; } = new();
        public TResult Invoke<T, TResult>(IWorkflowNodeExecutionContext context, string slot, Func<T, TResult> invoke, CancellationToken cancellationToken) where T : class
        {
            Calls.Add(slot);
            return invoke((T)create(slot));
        }
        public Task<TResult> InvokeAsync<T, TResult>(IWorkflowNodeExecutionContext context, string slot, Func<T, CancellationToken, Task<TResult>> invoke, CancellationToken cancellationToken) where T : class
        {
            Calls.Add(slot);
            return invoke((T)create(slot), cancellationToken);
        }
    }
}
