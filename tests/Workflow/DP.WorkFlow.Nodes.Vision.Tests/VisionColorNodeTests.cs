using DP.Vision;
using DP.Vision.Algorithms;

namespace DP.WorkFlow.Tests;

/// <summary>颜色提取、颜色通道、颜色判定节点：参数换算成中立契约，判定用中立 ColorJudge。</summary>
public sealed class VisionColorNodeTests
{
    private static WorkflowInput<ImageFrame> Bound() => WorkflowInput<ImageFrame>.FromBinding(new WorkflowBindingKey("file", "$"));

    /// <summary>左半红 (200,40,45)，右半蓝 (40,50,210)，Bgr24。</summary>
    private static ImageFrame Frame()
    {
        var info = new ImageInfo(40, 20, EPixelLayout.Bgr24);
        var bytes = new byte[info.ByteLength];
        for (int i = 0; i < 800; i++)
        {
            bool left = i % 40 < 20;
            bytes[3 * i] = (byte)(left ? 45 : 210); bytes[3 * i + 1] = (byte)(left ? 40 : 50); bytes[3 * i + 2] = (byte)(left ? 200 : 40);
        }
        using var image = VisionImage.CopyFrom(info, bytes);
        return new ImageFrame("source", image);
    }

    private static Task<NodeExecutionResult> Run(IWorkflowNodeModel node, IWorkflowNodeHandler handler, WorkflowServiceProvider services, object frameKey, ImageFrame frame) =>
        new WorkflowNodeTrialRunner(new WorkflowNodeHandlerCatalog().Register(handler), new WorkflowContext(services))
            .RunAsync(node, new Dictionary<object, object?>(ReferenceEqualityComparer.Instance) { [frameKey] = frame });

    [Fact]
    public async Task ExtractColor_ConvertsLevelsToNeutralRange_AndPassesMask()
    {
        using var frame = Frame();
        var extractor = new RecordingExtractor();
        var node = new ExtractVisionColorNodeModel { Id = "color", Frame = Bound(), HueMinimum = 340, HueMaximum = 20, SaturationMinimum = 51, SaturationMaximum = 255, ValueMinimum = 102 };
        Assert.Empty(node.ValidateConfiguration());
        node.Regions.Add(new WorkflowVisionRoi { Id = "r", CenterX = 20, CenterY = 10, Width = 20, Height = 10 });
        var result = await Run(node, new ExtractVisionColorNodeHandler(), new WorkflowServiceProvider().Add<IColorExtractor>(extractor), node.Frame, frame);
        Assert.True(result.Success, result.Message);
        var range = extractor.Range!;
        Assert.Equal((340d, 20d), (range.HueMin, range.HueMax));
        Assert.Equal(.2, range.SaturationMin, 12); Assert.Equal(1, range.SaturationMax); Assert.Equal(.4, range.ValueMin, 12);
        Assert.Equal((51, 255), HsvLevels.Unit(range.SaturationMin, range.SaturationMax));
        Assert.Equal(200, extractor.Mask!.AreaPixels);
        Assert.IsType<RegionAnalysisResult>(result.Output);

        Assert.Contains("饱和度范围必须在0..255且最小不大于最大。", new ExtractVisionColorNodeModel { SaturationMinimum = 200, SaturationMaximum = 100 }.ValidateConfiguration());
        Assert.Contains("色相必须在0..360°。", new ExtractVisionColorNodeModel { HueMaximum = 400 }.ValidateConfiguration());
    }

    [Fact]
    public async Task ColorChannel_PassesChannel_AndOutputsNewFrame()
    {
        using var frame = Frame();
        using var scope = new WorkflowVisionFrameScope();
        var channel = new RecordingChannel();
        var node = new ColorChannelVisionNodeModel { Id = "channel", Frame = Bound(), Channel = EColorChannel.Saturation };
        Assert.Empty(node.ValidateConfiguration());
        var services = new WorkflowServiceProvider().Add<IColorChannelExtractor>(channel).Add<IWorkflowVisionFrameScope>(scope);
        var result = await Run(node, new ColorChannelVisionNodeHandler(), services, node.Frame, frame);
        Assert.True(result.Success, result.Message);
        Assert.Equal(EColorChannel.Saturation, channel.Channel);
        var output = Assert.IsType<ImageFrame>(result.Output);
        Assert.NotEqual("source", output.FrameId);
        Assert.Equal(EPixelLayout.Gray8, output.Image.Info.Layout);
    }

    [Fact]
    public async Task JudgeColor_PicksNearestReference_OrNoMatch()
    {
        using var frame = Frame();
        var services = new WorkflowServiceProvider().Add<IColorAnalyzer>(new RgbColorAnalyzer());
        var node = new JudgeVisionColorNodeModel { Id = "judge", Frame = Bound(), References = "红=201,41,44；蓝 = 40, 50, 210", MaximumDeltaE = 3 };
        Assert.Empty(node.ValidateConfiguration());
        Assert.Equal("algorithm", Assert.Single(node.GetAlgorithmSlots()).Name);
        node.Regions.Add(new WorkflowVisionRoi { Id = "left", CenterX = 10, CenterY = 10, Width = 10, Height = 10 });
        var result = await Run(node, new JudgeVisionColorNodeHandler(), services, node.Frame, frame);
        Assert.True(result.Success, result.Message);
        var judged = Assert.IsType<ColorJudgeResult>(result.Output);
        Assert.Equal(EAlgorithmStatus.Completed, judged.Status);
        Assert.Equal("红", judged.Label);
        Assert.True(judged.DeltaE < 1);
        Assert.Equal(100, judged.Measured.PixelCount);
        Assert.Equal(EVisionDisplayTone.Ok, Assert.Single(judged.DisplayItems).Tone);

        node.References = "橙=230,140,20";
        var ng = Assert.IsType<ColorJudgeResult>((await Run(node, new JudgeVisionColorNodeHandler(), services, node.Frame, frame)).Output);
        Assert.Equal("no_match", ng.ReasonCode);
        Assert.Equal(EVisionDisplayTone.Ng, Assert.Single(ng.DisplayItems).Tone);
    }

    [Fact]
    public void JudgeColor_ValidatesReferences()
    {
        Assert.Contains("至少需要一个参考颜色。", new JudgeVisionColorNodeModel().ValidateConfiguration());
        Assert.Contains(new JudgeVisionColorNodeModel { References = "红=1,2" }.ValidateConfiguration(), e => e.Contains("格式应为"));
        Assert.Contains(new JudgeVisionColorNodeModel { References = "红=1,2,300" }.ValidateConfiguration(), e => e.Contains("格式应为"));
        Assert.Contains(new JudgeVisionColorNodeModel { References = "红=1,2,3;红=4,5,6" }.ValidateConfiguration(), e => e.Contains("重复"));
        Assert.Contains("最大色差必须在0..100之间且大于0。", new JudgeVisionColorNodeModel { References = "红=1,2,3", MaximumDeltaE = 0 }.ValidateConfiguration());
    }

    [Fact]
    public void JudgeColor_SurvivesJsonRoundTrip()
    {
        var node = new JudgeVisionColorNodeModel { Id = "judge", References = "红=200,40,45", MaximumDeltaE = 2.5, Metric = EColorDifference.Cie76 };
        var json = System.Text.Json.JsonSerializer.Serialize(node);
        var copy = System.Text.Json.JsonSerializer.Deserialize<JudgeVisionColorNodeModel>(json)!;
        Assert.Equal((node.References, node.MaximumDeltaE, node.Metric, "opencv.color"), (copy.References, copy.MaximumDeltaE, copy.Metric, copy.Algorithm.ImplementationId));
    }

    private sealed class RecordingExtractor : IColorExtractor
    {
        public HsvRange? Range { get; private set; }
        public RegionGeometry? Mask { get; private set; }
        public RegionAnalysisResult Extract(ImageFrame frame, PixelBounds bounds, HsvRange range, RegionGeometry? mask = null, CancellationToken token = default)
        {
            Range = range; Mask = mask;
            return new RegionAnalysisResult(frame.FrameId, frame.Image.Info.Width, frame.Image.Info.Height, new RegionGeometry(new[] { new RegionRun(0, 0, 5) }));
        }
    }

    private sealed class RecordingChannel : IColorChannelExtractor
    {
        public EColorChannel Channel { get; private set; }
        public IImageSource Extract(IImageSource image, EColorChannel channel, CancellationToken token = default)
        {
            Channel = channel;
            return VisionImage.CopyFrom(new ImageInfo(image.Info.Width, image.Info.Height, EPixelLayout.Gray8), new byte[image.Info.Width * image.Info.Height]);
        }
    }
}
