using DP.Vision;
using DP.Vision.Algorithms;

namespace DP.WorkFlow.Tests;

/// <summary>阈值分割的自动/动态方式、频带滤波、平场校正节点：参数正确传给中立契约，结果进帧仓。</summary>
public sealed class VisionImageCorrectionNodeTests
{
    private static ImageFrame Frame(string id = "source")
    {
        var pixels = Enumerable.Range(0, 40 * 20).Select(i => (byte)(i % 40 < 20 ? 30 : 200)).ToArray();
        using var image = VisionImage.CopyFrom(new ImageInfo(40, 20, EPixelLayout.Gray8), pixels);
        return new ImageFrame(id, image);
    }

    private static WorkflowInput<ImageFrame> Bound() => WorkflowInput<ImageFrame>.FromBinding(new WorkflowBindingKey("file", "$"));

    private static Task<NodeExecutionResult> Run(IWorkflowNodeModel node, IWorkflowNodeHandler handler, WorkflowServiceProvider services, object frameKey, ImageFrame frame) =>
        new WorkflowNodeTrialRunner(new WorkflowNodeHandlerCatalog().Register(handler), new WorkflowContext(services))
            .RunAsync(node, new Dictionary<object, object?>(ReferenceEqualityComparer.Instance) { [frameKey] = frame });

    [Theory]
    [InlineData(EVisionAutoThresholdSelect.Dark, 0, 30)]
    [InlineData(EVisionAutoThresholdSelect.Light, 31, 255)]
    public async Task AutoThreshold_UsesHistogramRuleThenFixedThreshold(EVisionAutoThresholdSelect select, int minimum, int maximum)
    {
        using var frame = Frame();
        var region = new RecordingRegion();
        var node = new ThresholdVisionRegionNodeModel { Id = "threshold", Frame = Bound(), Mode = EVisionThresholdMode.Auto, AutoSelect = select };
        Assert.Empty(node.ValidateConfiguration());
        Assert.Equal(new[] { "algorithm", "histogram" }, node.GetAlgorithmSlots().Select(s => s.Name));
        var services = new WorkflowServiceProvider().Add<IRegionProcessor>(region).Add<IImageHistogramProvider>(new CountingHistogram());
        var result = await Run(node, new ThresholdVisionRegionNodeHandler(), services, node.Frame, frame);
        Assert.True(result.Success, result.Message);
        // 两个灰度级 30/200 各一半：Otsu 并列取最小 → 30。
        Assert.Equal((minimum, maximum), (region.Minimum, region.Maximum));
        Assert.Equal(400, Assert.IsType<RegionAnalysisResult>(result.Output).Area);
    }

    [Fact]
    public async Task AutoThreshold_LightClassEmpty_GivesEmptyRegionWithoutCallingThreshold()
    {
        var pixels = Enumerable.Repeat((byte)255, 64).ToArray();
        using var image = VisionImage.CopyFrom(new ImageInfo(8, 8, EPixelLayout.Gray8), pixels);
        using var frame = new ImageFrame("white", image);
        var region = new RecordingRegion();
        var node = new ThresholdVisionRegionNodeModel { Id = "threshold", Frame = Bound(), Mode = EVisionThresholdMode.Auto, AutoSelect = EVisionAutoThresholdSelect.Light };
        var services = new WorkflowServiceProvider().Add<IRegionProcessor>(region).Add<IImageHistogramProvider>(new CountingHistogram());
        var result = await Run(node, new ThresholdVisionRegionNodeHandler(), services, node.Frame, frame);
        Assert.True(result.Success, result.Message);
        Assert.Equal(0, Assert.IsType<RegionAnalysisResult>(result.Output).Area);
        Assert.Equal(-1, region.Minimum);
    }

    [Fact]
    public async Task DynamicThreshold_PassesRadiusOffsetPolarity()
    {
        using var frame = Frame();
        var dynamic = new RecordingDynamic();
        var node = new ThresholdVisionRegionNodeModel
        {
            Id = "threshold", Frame = Bound(), Mode = EVisionThresholdMode.Dynamic, DynamicRadius = 7, DynamicOffset = 9, DynamicPolarity = EDynamicThresholdPolarity.Both
        };
        Assert.Empty(node.ValidateConfiguration());
        Assert.Equal("dynamic", Assert.Single(node.GetAlgorithmSlots()).Name);
        var result = await Run(node, new ThresholdVisionRegionNodeHandler(), new WorkflowServiceProvider().Add<IRegionDynamicThreshold>(dynamic), node.Frame, frame);
        Assert.True(result.Success, result.Message);
        Assert.Equal((7, 9, EDynamicThresholdPolarity.Both), (dynamic.Radius, dynamic.Offset, dynamic.Polarity));
        node.DynamicRadius = 0; node.DynamicOffset = 300;
        Assert.Equal(2, node.ValidateConfiguration().Count);
    }

    [Fact]
    public void FixedMode_KeepsSingleSlotForOldRecipes()
    {
        var node = new ThresholdVisionRegionNodeModel();
        Assert.Equal(EVisionThresholdMode.Fixed, node.Mode);
        Assert.Equal("algorithm", Assert.Single(node.GetAlgorithmSlots()).Name);
    }

    [Fact]
    public async Task FilterImage_PassesSigmasGainOffset_AndOutputsNewFrame()
    {
        using var frame = Frame();
        using var scope = new WorkflowVisionFrameScope();
        var filter = new RecordingFilter();
        var node = new FilterVisionImageNodeModel { Id = "filter", Frame = Bound(), LowPassSigma = 1.5, HighPassSigma = 20, Gain = 2, Offset = 100 };
        Assert.Empty(node.ValidateConfiguration());
        var services = new WorkflowServiceProvider().Add<IImageBandPassFilter>(filter).Add<IWorkflowVisionFrameScope>(scope);
        var result = await Run(node, new FilterVisionImageNodeHandler(), services, node.Frame, frame);
        Assert.True(result.Success, result.Message);
        Assert.Equal((1.5, 20d, 2d, 100d), (filter.Low, filter.High, filter.Gain, filter.Offset));
        Assert.NotEqual("source", Assert.IsType<ImageFrame>(result.Output).FrameId);
        Assert.Contains("高通σ必须大于低通σ。", new FilterVisionImageNodeModel { LowPassSigma = 5, HighPassSigma = 3 }.ValidateConfiguration());
        Assert.Contains("低通σ和高通σ不能都为0。", new FilterVisionImageNodeModel { HighPassSigma = 0 }.ValidateConfiguration());
    }

    [Fact]
    public async Task FlatField_BuildsModelOnce_AndRebuildsWhenReferenceChanges()
    {
        var folder = Path.Combine(Path.GetTempPath(), "dp-flat-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            string white = Path.Combine(folder, "white.png"), dark = Path.Combine(folder, "dark.png");
            File.WriteAllBytes(white, new byte[] { 1 }); File.WriteAllBytes(dark, new byte[] { 2 });
            using var frame = Frame();
            using var scope = new WorkflowVisionFrameScope();
            var reader = new ReferenceReader(); var corrector = new RecordingFlatField();
            var node = new FlatFieldVisionImageNodeModel { Id = "flat", Frame = Bound(), WhiteImagePath = white, DarkImagePath = dark, Target = 150, MaximumGain = 3 };
            Assert.Empty(node.ValidateConfiguration());
            var services = new WorkflowServiceProvider().Add<IFlatFieldCorrector>(corrector).Add<IImageFileReader>(reader).Add<IWorkflowVisionFrameScope>(scope);
            for (int run = 0; run < 2; run++)
            {
                var result = await Run(node, new FlatFieldVisionImageNodeHandler(), services, node.Frame, frame);
                Assert.True(result.Success, result.Message);
            }
            Assert.Equal(new[] { white, dark }, reader.Paths);
            Assert.Same(corrector.Models[0], corrector.Models[1]);
            Assert.Equal(150, corrector.Models[0].Target);
            Assert.True(corrector.Models[0].HasDark);
            File.WriteAllBytes(white, new byte[] { 1, 2, 3 });
            Assert.True((await Run(node, new FlatFieldVisionImageNodeHandler(), services, node.Frame, frame)).Success);
            Assert.Equal(4, reader.Paths.Count);
            Assert.NotSame(corrector.Models[0], corrector.Models[2]);
            Assert.Contains("白参考图为空或文件不存在。", new FlatFieldVisionImageNodeModel { WhiteImagePath = Path.Combine(folder, "none.png") }.ValidateConfiguration());
        }
        finally { Directory.Delete(folder, true); }
    }

    private sealed class CountingHistogram : IImageHistogramProvider
    {
        public ImageHistogram Compute(IImageSource image, PixelBounds bounds, RegionGeometry? mask = null, CancellationToken token = default)
        {
            var counts = new long[256]; var row = new byte[image.Info.Width];
            for (int y = bounds.Y; y < bounds.Y + bounds.Height; y++)
            {
                image.CopyTo(y * image.Info.Stride, row, 0, row.Length);
                for (int x = bounds.X; x < bounds.X + bounds.Width; x++) counts[row[x]]++;
            }
            return new ImageHistogram(counts);
        }
    }

    private sealed class RecordingRegion : IRegionProcessor
    {
        public int Minimum { get; private set; } = -1;
        public int Maximum { get; private set; } = -1;
        public RegionAnalysisResult Threshold(ImageFrame frame, PixelBounds bounds, int minimumGray, int maximumGray, RegionGeometry? mask = null, CancellationToken token = default)
        {
            Minimum = minimumGray; Maximum = maximumGray;
            var runs = Enumerable.Range(0, frame.Image.Info.Height).Select(y => new RegionRun(y, 0, 20));
            return new RegionAnalysisResult(frame.FrameId, frame.Image.Info.Width, frame.Image.Info.Height, new RegionGeometry(runs));
        }
        public RegionAnalysisResult Morphology(RegionAnalysisResult input, ERegionMorphology operation, int radius = 1, ERegionKernel kernel = ERegionKernel.Rectangle, CancellationToken token = default) => input;
    }

    private sealed class RecordingDynamic : IRegionDynamicThreshold
    {
        public int Radius { get; private set; }
        public int Offset { get; private set; }
        public EDynamicThresholdPolarity Polarity { get; private set; }
        public RegionAnalysisResult Threshold(ImageFrame frame, PixelBounds bounds, int radius, int offset, EDynamicThresholdPolarity polarity, RegionGeometry? mask = null, CancellationToken token = default)
        {
            (Radius, Offset, Polarity) = (radius, offset, polarity);
            return new RegionAnalysisResult(frame.FrameId, frame.Image.Info.Width, frame.Image.Info.Height, new RegionGeometry(Array.Empty<RegionRun>()));
        }
    }

    private sealed class RecordingFilter : IImageBandPassFilter
    {
        public (double Low, double High, double Gain, double Offset) Last;
        public double Low => Last.Low; public double High => Last.High; public double Gain => Last.Gain; public double Offset => Last.Offset;
        public IImageSource Filter(IImageSource image, double lowPassSigma, double highPassSigma, double gain = 1, double offset = 0, CancellationToken token = default)
        {
            Last = (lowPassSigma, highPassSigma, gain, offset);
            return VisionImage.CopyFrom(image.Info, new byte[image.Info.ByteLength]);
        }
    }

    private sealed class RecordingFlatField : IFlatFieldCorrector
    {
        public List<FlatFieldModel> Models { get; } = new();
        public IImageSource Correct(IImageSource image, FlatFieldModel model, CancellationToken token = default)
        {
            Models.Add(model);
            return VisionImage.CopyFrom(image.Info, new byte[image.Info.ByteLength]);
        }
    }

    private sealed class ReferenceReader : IImageFileReader
    {
        public List<string> Paths { get; } = new();
        public Task<IImageSource> ReadAsync(string path, CancellationToken token = default)
        {
            Paths.Add(path);
            byte value = path.EndsWith("dark.png", StringComparison.Ordinal) ? (byte)10 : (byte)200;
            return Task.FromResult(VisionImage.CopyFrom(new ImageInfo(40, 20, EPixelLayout.Gray8), Enumerable.Repeat(value, 800).ToArray()));
        }
    }
}
