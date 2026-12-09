using DP.Vision;
using DP.Vision.Algorithms;

namespace DP.WorkFlow.Tests;

/// <summary>成像质量与多帧平均节点：限值换算、清晰度可关、帧输入收集。</summary>
public sealed class VisionImageQualityNodeTests
{
    private static WorkflowInput<ImageFrame> Bound(string node) => WorkflowInput<ImageFrame>.FromBinding(new WorkflowBindingKey(node, "$"));

    private static ImageFrame Frame(string id, byte value)
    {
        using var image = VisionImage.CopyFrom(new ImageInfo(40, 20, EPixelLayout.Gray8), Enumerable.Repeat(value, 800).ToArray());
        return new ImageFrame(id, image);
    }

    private static Task<NodeExecutionResult> Run(IWorkflowNodeModel node, IWorkflowNodeHandler handler, WorkflowServiceProvider services, Dictionary<object, object?> inputs) =>
        new WorkflowNodeTrialRunner(new WorkflowNodeHandlerCatalog().Register(handler), new WorkflowContext(services)).RunAsync(node, inputs);

    [Fact]
    public async Task CheckImageQuality_JudgesExposureAndSharpness()
    {
        using var frame = Frame("source", 100);
        var histogram = new FixedHistogram(); var sharpness = new FixedSharpness();
        var services = new WorkflowServiceProvider().Add<IImageHistogramProvider>(histogram).Add<IImageSharpnessMeter>(sharpness);
        var node = new CheckVisionImageQualityNodeModel { Id = "q", Frame = Bound("file"), MinimumMean = 50, MaximumBrightPercent = 5, MinimumTenengrad = 500 };
        Assert.Empty(node.ValidateConfiguration());
        Assert.Equal(new[] { "histogram", "sharpness" }, node.GetAlgorithmSlots().Select(s => s.Name));
        var limits = node.Limits();
        Assert.Equal((50d, (double?)null, .05, (double?)null, (double?)null, 500d), (limits.MinimumMean!.Value, limits.MaximumMean, limits.MaximumBrightFraction!.Value, limits.MaximumDarkFraction, limits.MinimumLaplacianVariance, limits.MinimumTenengrad!.Value));
        var inputs = new Dictionary<object, object?>(ReferenceEqualityComparer.Instance) { [node.Frame] = frame };
        var result = await Run(node, new CheckVisionImageQualityNodeHandler(), services, inputs);
        Assert.True(result.Success, result.Message);
        var quality = Assert.IsType<ImageQualityResult>(result.Output);
        Assert.False(quality.Passed);
        Assert.Equal(2, quality.Reasons.Count); // 过曝 10% > 5%，Tenengrad 300 < 500
        Assert.Equal(1, sharpness.Calls);
        Assert.Equal(EVisionDisplayTone.Ng, Assert.Single(quality.DisplayItems).Tone);

        node.MeasureSharpness = false; node.MaximumBrightPercent = 100;
        Assert.Equal("histogram", Assert.Single(node.GetAlgorithmSlots()).Name);
        var ok = Assert.IsType<ImageQualityResult>((await Run(node, new CheckVisionImageQualityNodeHandler(), services, inputs)).Output);
        Assert.True(ok.Passed, ok.Summary);
        Assert.Null(ok.Sharpness);
        Assert.Equal(1, sharpness.Calls);

        Assert.Contains("平均灰度限值必须在0..255且下限不大于上限。", new CheckVisionImageQualityNodeModel { MinimumMean = 200, MaximumMean = 100 }.ValidateConfiguration());
    }

    [Fact]
    public async Task AverageImages_CollectsBoundFramesInOrder()
    {
        using var a = Frame("a", 10); using var b = Frame("b", 20); using var c = Frame("c", 40);
        using var scope = new WorkflowVisionFrameScope();
        var averager = new RecordingAverager();
        var node = new AverageVisionImagesNodeModel { Id = "avg", Frame = Bound("a"), Frame2 = Bound("b"), Frame4 = Bound("c") };
        Assert.Empty(node.ValidateConfiguration());
        var services = new WorkflowServiceProvider().Add<IImageAverager>(averager).Add<IWorkflowVisionFrameScope>(scope);
        var inputs = new Dictionary<object, object?>(ReferenceEqualityComparer.Instance) { [node.Frame] = a, [node.Frame2] = b, [node.Frame4] = c };
        var result = await Run(node, new AverageVisionImagesNodeHandler(), services, inputs);
        Assert.True(result.Success, result.Message);
        Assert.Equal(3, averager.Count);
        Assert.NotEqual("a", Assert.IsType<ImageFrame>(result.Output).FrameId);
        Assert.Contains("图像2必须为绑定。", new AverageVisionImagesNodeModel { Frame = Bound("a") }.ValidateConfiguration());
    }

    private sealed class FixedHistogram : IImageHistogramProvider
    {
        public ImageHistogram Compute(IImageSource image, PixelBounds bounds, RegionGeometry? mask = null, CancellationToken token = default)
        {
            var counts = new long[256]; counts[100] = 90; counts[255] = 10;
            return new ImageHistogram(counts);
        }
    }

    private sealed class FixedSharpness : IImageSharpnessMeter
    {
        public int Calls { get; private set; }
        public SharpnessResult Measure(ImageFrame frame, PixelBounds bounds, RegionGeometry? mask = null, CancellationToken token = default)
        {
            Calls++;
            return new SharpnessResult(frame.FrameId, 100, 200, 300);
        }
    }

    private sealed class RecordingAverager : IImageAverager
    {
        public int Count { get; private set; }
        public IImageSource Average(IReadOnlyList<IImageSource> images, CancellationToken token = default)
        {
            Count = images.Count;
            return VisionImage.CopyFrom(images[0].Info, new byte[images[0].Info.ByteLength]);
        }
    }
}
