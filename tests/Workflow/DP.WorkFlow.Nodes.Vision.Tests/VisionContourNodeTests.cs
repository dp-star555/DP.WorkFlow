using DP.Vision;
using DP.Vision.Algorithms;

namespace DP.WorkFlow.Tests;

/// <summary>亚像素轮廓节点：参数与范围传给中立契约，结果进帧仓。</summary>
public sealed class VisionContourNodeTests
{
    [Fact]
    public async Task PassesThresholdsBoundsAndMask_AndStagesResult()
    {
        using var image = VisionImage.CopyFrom(new ImageInfo(40, 20, EPixelLayout.Gray8), new byte[800]);
        using var frame = new ImageFrame("source", image);
        var extractor = new RecordingExtractor();
        var node = new ExtractVisionContoursNodeModel
        {
            Id = "contours", Frame = WorkflowInput<ImageFrame>.FromBinding(new WorkflowBindingKey("file", "$")), LowThreshold = 30, HighThreshold = 90, MinimumPoints = 7
        };
        Assert.Empty(node.ValidateConfiguration());
        Assert.Equal("algorithm", Assert.Single(node.GetAlgorithmSlots()).Name);
        var result = await new WorkflowNodeTrialRunner(new WorkflowNodeHandlerCatalog().Register(new ExtractVisionContoursNodeHandler()),
                new WorkflowContext(new WorkflowServiceProvider().Add<IContourExtractor>(extractor)))
            .RunAsync(node, new Dictionary<object, object?>(ReferenceEqualityComparer.Instance) { [node.Frame] = frame });
        Assert.True(result.Success, result.Message);
        Assert.Equal((30d, 90d, 7), (extractor.Options!.LowThreshold, extractor.Options.HighThreshold, extractor.Options.MinimumPoints));
        Assert.Equal(new PixelBounds(0, 0, 40, 20), extractor.Bounds);
        Assert.Equal(1, Assert.IsType<ContourExtractionResult>(result.Output).Count);
        Assert.Contains("阈值必须满足 0 ≤ 低阈值 ≤ 高阈值。", new ExtractVisionContoursNodeModel { LowThreshold = 5, HighThreshold = 1 }.ValidateConfiguration());
    }

    private sealed class RecordingExtractor : IContourExtractor
    {
        public ContourOptions? Options { get; private set; }
        public PixelBounds Bounds { get; private set; }
        public ContourExtractionResult Extract(ImageFrame frame, PixelBounds bounds, ContourOptions options, RegionGeometry? mask = null, CancellationToken token = default)
        {
            Options = options; Bounds = bounds;
            return new ContourExtractionResult(frame.FrameId, new[] { new ContourGeometry(new[] { new PointD(1, 1), new PointD(5, 1), new PointD(5, 4) }) });
        }
    }
}
