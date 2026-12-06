using DP.Vision;
using DP.Vision.Algorithms;

namespace DP.WorkFlow.Tests;

/// <summary>一维码等级节点：范围与掩码传给中立契约，按最低等级与期望内容判定。</summary>
public sealed class VisionBarcodeGradeNodeTests
{
    private static async Task<(WorkflowVisionBarcodeGradeFact Fact, RecordingGrader Grader)> Run(GradeVisionBarcodeNodeModel node, LinearBarcodeGradeResult result)
    {
        using var image = VisionImage.CopyFrom(new ImageInfo(40, 20, EPixelLayout.Gray8), new byte[800]);
        using var frame = new ImageFrame("source", image);
        var grader = new RecordingGrader(result);
        node.Id = "grade"; node.Frame = WorkflowInput<ImageFrame>.FromBinding(new WorkflowBindingKey("file", "$"));
        var run = await new WorkflowNodeTrialRunner(new WorkflowNodeHandlerCatalog().Register(new GradeVisionBarcodeNodeHandler()),
                new WorkflowContext(new WorkflowServiceProvider().Add<ILinearBarcodeGrader>(grader)))
            .RunAsync(node, new Dictionary<object, object?>(ReferenceEqualityComparer.Instance) { [node.Frame] = frame });
        Assert.True(run.Success, run.Message);
        return (Assert.IsType<WorkflowVisionBarcodeGradeFact>(run.Output), grader);
    }

    private static LinearBarcodeGradeResult Graded(double overall, string text = "SN-1") =>
        new(new BarcodeObservation(text, "CODE_128", new PixelBounds(0, 0, 40, 20), null, "", new[] { new PointD(1, 1), new PointD(30, 1), new PointD(30, 10), new PointD(1, 10) }),
            overall, new[] { new BarcodeGradeParameter(LinearBarcodeGrading.SymbolContrast, 80, 4) }, 10);

    [Fact]
    public async Task JudgesMinimumGradeAndExpectedText()
    {
        var node = new GradeVisionBarcodeNodeModel { MinimumGrade = EWorkflowBarcodeGrade.B, Frame = WorkflowInput<ImageFrame>.FromBinding(new WorkflowBindingKey("file", "$")) };
        Assert.Empty(node.ValidateConfiguration());
        Assert.Equal("grader", Assert.Single(node.GetAlgorithmSlots()).Name);
        var (fact, grader) = await Run(node, Graded(2.6));
        Assert.Equal(new PixelBounds(0, 0, 40, 20), grader.Bounds);
        Assert.Null(grader.Mask);
        Assert.True(fact.Passed, fact.Summary);
        Assert.Equal(("B", "SN-1", "CODE_128"), (fact.Letter, fact.Text, fact.Format));
        Assert.Contains("符号反差", Assert.Single(fact.Parameters));
        Assert.Equal(EVisionDisplayTone.Ok, Assert.Single(fact.DisplayItems).Tone);

        Assert.False((await Run(new GradeVisionBarcodeNodeModel { MinimumGrade = EWorkflowBarcodeGrade.B }, Graded(2.4))).Fact.Passed);
        var wrong = (await Run(new GradeVisionBarcodeNodeModel { ExpectedText = "SN-2" }, Graded(4))).Fact;
        Assert.False(wrong.Passed); Assert.False(wrong.TextMatched); Assert.Contains("内容不符", wrong.Summary);
        Assert.Equal(EVisionDisplayTone.Ng, Assert.Single(wrong.DisplayItems).Tone);
    }

    [Fact]
    public async Task NotDecoded_IsNotPassed()
    {
        var (fact, _) = await Run(new GradeVisionBarcodeNodeModel(), new LinearBarcodeGradeResult("not_decoded"));
        Assert.False(fact.Passed);
        Assert.Equal("-", fact.Letter);
        Assert.Equal("", fact.Text);
        Assert.Contains("未读到", fact.Summary);
    }

    [Fact]
    public async Task RegionRange_PassesMask()
    {
        var node = new GradeVisionBarcodeNodeModel();
        node.Regions.Add(new WorkflowVisionRoi { Id = "r", CenterX = 20, CenterY = 10, Width = 20, Height = 10 });
        var (_, grader) = await Run(node, Graded(4));
        Assert.NotNull(grader.Mask);
        Assert.Equal(200, grader.Mask!.AreaPixels);
    }

    private sealed class RecordingGrader(LinearBarcodeGradeResult result) : ILinearBarcodeGrader
    {
        public PixelBounds Bounds { get; private set; }
        public RegionGeometry? Mask { get; private set; }
        public LinearBarcodeGradeResult Grade(IImageSource frame, PixelBounds bounds, RegionGeometry? mask = null, CancellationToken token = default)
        {
            Bounds = bounds; Mask = mask;
            return result;
        }
    }
}
