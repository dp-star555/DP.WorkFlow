using DP.Vision;
using DP.Vision.Algorithms;

namespace DP.WorkFlow.Tests;

/// <summary>几何变换/图像运算节点：参数正确换算成中立契约的输出→输入映射，输出新帧进帧仓。</summary>
public sealed class VisionImageTransformNodeTests
{
    private static ImageFrame Frame(string id, byte value = 10)
    {
        using var image = VisionImage.CopyFrom(new ImageInfo(40, 20, EPixelLayout.Gray8), Enumerable.Repeat(value, 800).ToArray());
        return new ImageFrame(id, image);
    }

    private static async Task<NodeExecutionResult> Run<TNode>(TNode node, IWorkflowNodeHandler handler, WorkflowServiceProvider services, Dictionary<object, object?> inputs)
        where TNode : IWorkflowNodeModel
    {
        var runner = new WorkflowNodeTrialRunner(new WorkflowNodeHandlerCatalog().Register(handler), new WorkflowContext(services));
        return await runner.RunAsync(node, inputs);
    }

    private static TransformVisionImageNodeModel Transform() => new() { Id = "transform", Frame = WorkflowInput<ImageFrame>.FromBinding(new WorkflowBindingKey("file", "$")) };

    private static async Task<(RecordingTransformer Engine, NodeExecutionResult Result)> RunTransform(TransformVisionImageNodeModel node)
    {
        using var frame = Frame("source");
        using var scope = new WorkflowVisionFrameScope();
        var engine = new RecordingTransformer();
        var services = new WorkflowServiceProvider().Add<IImageTransformer>(engine).Add<IWorkflowVisionFrameScope>(scope);
        var result = await Run(node, new TransformVisionImageNodeHandler(), services, new(ReferenceEqualityComparer.Instance) { [node.Frame] = frame });
        return (engine, result);
    }

    [Fact]
    public async Task Upright_UsesCenterAngleAndMagnification()
    {
        var node = Transform();
        node.CenterX = WorkflowInput<double>.FromLiteral(20); node.CenterY = WorkflowInput<double>.FromLiteral(10);
        node.AngleDegrees = WorkflowInput<double>.FromLiteral(90); node.OutputWidth = 8; node.OutputHeight = 4; node.Magnification = 2;
        Assert.Empty(node.ValidateConfiguration());
        var (engine, result) = await RunTransform(node);
        Assert.True(result.Success, result.Message);
        Assert.Equal((8, 4), (engine.Width, engine.Height));
        // 输出中心 → 原图中心；输出 +X 一个像素 → 原图沿 90°（向下）半个像素。
        var center = engine.Transform!.Map(new PointD(4, 2));
        Assert.Equal(20, center.X, 9); Assert.Equal(10, center.Y, 9);
        var right = engine.Transform.Map(new PointD(5, 2));
        Assert.Equal(20, right.X, 9); Assert.Equal(10.5, right.Y, 9);
        var output = Assert.IsType<ImageFrame>(result.Output);
        Assert.NotEqual("source", output.FrameId);
        Assert.Equal(8, output.Image.Info.Width);
    }

    [Fact]
    public async Task Rotate_KeepsSizeAndRotatesAboutImageCenter()
    {
        var node = Transform();
        node.Mode = EVisionImageTransformMode.Rotate; node.AngleDegrees = WorkflowInput<double>.FromLiteral(90);
        var (engine, result) = await RunTransform(node);
        Assert.True(result.Success, result.Message);
        Assert.Equal((40, 20), (engine.Width, engine.Height));
        var center = engine.Transform!.Map(new PointD(20, 10));
        Assert.Equal(20, center.X, 9); Assert.Equal(10, center.Y, 9);
        // 内容顺时针转 90°：输出中心右侧的点取自原图中心上方。
        var right = engine.Transform.Map(new PointD(21, 10));
        Assert.Equal(20, right.X, 9); Assert.Equal(9, right.Y, 9);
    }

    [Fact]
    public async Task Scale_ResizesWholeImage()
    {
        var node = Transform();
        node.Mode = EVisionImageTransformMode.Scale; node.Magnification = .5;
        var (engine, result) = await RunTransform(node);
        Assert.True(result.Success, result.Message);
        Assert.Equal((20, 10), (engine.Width, engine.Height));
        var corner = engine.Transform!.Map(new PointD(20, 10));
        Assert.Equal(40, corner.X, 9); Assert.Equal(20, corner.Y, 9);
    }

    [Fact]
    public async Task PolarUnwrap_PassesRadiiAndAnglesInRadians()
    {
        var node = Transform();
        node.Mode = EVisionImageTransformMode.PolarUnwrap; node.CenterX = WorkflowInput<double>.FromLiteral(20); node.CenterY = WorkflowInput<double>.FromLiteral(10);
        node.InnerRadius = WorkflowInput<double>.FromLiteral(2); node.OuterRadius = WorkflowInput<double>.FromLiteral(8);
        node.StartAngleDegrees = 90; node.AngleExtentDegrees = 180; node.OutputWidth = 36; node.OutputHeight = 6; node.Border = 7;
        Assert.Empty(node.ValidateConfiguration());
        var (engine, result) = await RunTransform(node);
        Assert.True(result.Success, result.Message);
        var polar = engine.Polar!;
        Assert.Equal((20d, 10d, 2d, 8d, 36, 6, (byte)7), (polar.CenterX, polar.CenterY, polar.InnerRadius, polar.OuterRadius, polar.Width, polar.Height, polar.Border));
        Assert.Equal(Math.PI / 2, polar.StartAngleRadians, 12); Assert.Equal(Math.PI, polar.AngleExtentRadians, 12);
    }

    [Fact]
    public void Validation_RejectsBadSettings()
    {
        var node = Transform();
        node.Mode = EVisionImageTransformMode.PolarUnwrap; node.AngleExtentDegrees = 400; node.Border = 300; node.OutputWidth = 0;
        Assert.Equal(3, node.ValidateConfiguration().Count);
        node = Transform(); node.Mode = EVisionImageTransformMode.Scale; node.Magnification = 0;
        Assert.Single(node.ValidateConfiguration());
    }

    [Fact]
    public async Task Combine_PassesBothImagesAndFormula()
    {
        using var a = Frame("a", 100);
        using var b = Frame("b", 30);
        using var scope = new WorkflowVisionFrameScope();
        var engine = new RecordingArithmetic();
        var node = new CombineVisionImagesNodeModel
        {
            Id = "combine", Frame = WorkflowInput<ImageFrame>.FromBinding(new WorkflowBindingKey("a", "$")),
            FrameB = WorkflowInput<ImageFrame>.FromBinding(new WorkflowBindingKey("b", "$")), Operation = EImageArithmetic.Subtract, Scale = .5, Offset = 128
        };
        Assert.Empty(node.ValidateConfiguration());
        var services = new WorkflowServiceProvider().Add<IImageArithmetic>(engine).Add<IWorkflowVisionFrameScope>(scope);
        var result = await Run(node, new CombineVisionImagesNodeHandler(), services, new(ReferenceEqualityComparer.Instance) { [node.Frame] = a, [node.FrameB] = b });
        Assert.True(result.Success, result.Message);
        Assert.Equal((EImageArithmetic.Subtract, .5, 128d), (engine.Operation, engine.Scale, engine.Offset));
        var output = Assert.IsType<ImageFrame>(result.Output);
        Assert.Equal(163, Pixels(output.Image)[0]);
        Assert.Contains("图像B必须为绑定。", new CombineVisionImagesNodeModel { Frame = node.Frame }.ValidateConfiguration());
    }

    private static byte[] Pixels(IImageSource image)
    {
        var pixels = new byte[image.Info.Width * image.Info.Height];
        image.CopyTo(0, pixels, 0, pixels.Length);
        return pixels;
    }

    private sealed class RecordingTransformer : IImageTransformer
    {
        public ImageAffineTransform? Transform { get; private set; }
        public ImagePolarUnwrapOptions? Polar { get; private set; }
        public int Width { get; private set; }
        public int Height { get; private set; }

        public IImageSource Affine(IImageSource image, ImageAffineTransform outputToInput, int width, int height, EImageInterpolation interpolation = EImageInterpolation.Bilinear, byte border = 0, CancellationToken token = default)
        { Transform = outputToInput; Width = width; Height = height; return Blank(width, height); }

        public IImageSource PolarUnwrap(IImageSource image, ImagePolarUnwrapOptions options, CancellationToken token = default)
        { Polar = options; return Blank(options.Width, options.Height); }

        private static IImageSource Blank(int width, int height) => VisionImage.CopyFrom(new ImageInfo(width, height, EPixelLayout.Gray8), new byte[width * height]);
    }

    private sealed class RecordingArithmetic : IImageArithmetic
    {
        public EImageArithmetic Operation { get; private set; }
        public double Scale { get; private set; }
        public double Offset { get; private set; }

        public IImageSource Combine(IImageSource a, IImageSource b, EImageArithmetic operation, double scale = 1, double offset = 0, CancellationToken token = default)
        {
            Operation = operation; Scale = scale; Offset = offset;
            var left = Pixels(a); var right = Pixels(b);
            var result = left.Select((value, i) => (byte)Math.Max(0, Math.Min(255, Math.Round((value - right[i]) * scale + offset)))).ToArray();
            return VisionImage.CopyFrom(a.Info, result);
        }
    }
}
