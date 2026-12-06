using DP.Vision;
using DP.Vision.Algorithms;

namespace DP.WorkFlow.Tests;

/// <summary>缺陷判定节点：连通域转缺陷、测量对比度、按等级表判定，合格走 OK、不合格走 NG。</summary>
public sealed class VisionDefectJudgeNodeTests
{
    // 亮背景 200 上两个暗块（灰度 60）：10×10 与 3×3。
    private static ImageFrame Frame()
    {
        const int width = 80, height = 60;
        var pixels = new byte[width * height];
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
                pixels[y * width + x] = x >= 10 && x < 20 && y >= 10 && y < 20 || x >= 50 && x < 53 && y >= 30 && y < 33 ? (byte)60 : (byte)200;
        using var image = VisionImage.CopyFrom(new ImageInfo(width, height, EPixelLayout.Gray8), pixels);
        return new ImageFrame("defects", image);
    }

    private static RegionGeometry Box(int x, int y, int w, int h) => new(Enumerable.Range(y, h).Select(row => new RegionRun(row, x, x + w)));

    private static JudgeVisionDefectsNodeModel Node() => new()
    {
        Id = "judge", Frame = WorkflowInput<ImageFrame>.FromBinding(new WorkflowBindingKey("file", "$")),
        Blobs = WorkflowInput<BlobAnalysisResult>.FromBinding(new WorkflowBindingKey("blobs", "$")), Code = "黑点",
        Grades = new()
        {
            new WorkflowVisionDefectGradeRow { Name = "严重", MinimumArea = 50, MinimumContrast = 100 },
            new WorkflowVisionDefectGradeRow { Name = "轻微", MinimumArea = 5, AllowedCount = 3 }
        }
    };

    private static async Task<NodeExecutionResult> Run(JudgeVisionDefectsNodeModel node, ImageFrame frame, BlobAnalysisResult blobs)
    {
        var runner = new WorkflowNodeTrialRunner(new WorkflowNodeHandlerCatalog().Register(new JudgeVisionDefectsNodeHandler()), new WorkflowContext(new WorkflowServiceProvider()));
        return await runner.RunAsync(node, new Dictionary<object, object?>(ReferenceEqualityComparer.Instance) { [node.Frame] = frame, [node.Blobs] = blobs });
    }

    [Fact]
    public async Task SevereDefect_GoesToNg_WithGradesAndContrast()
    {
        using var frame = Frame();
        var blobs = new BlobAnalysisResult(frame.FrameId, new[] { new BlobObservation(Box(10, 10, 10, 10)), new BlobObservation(Box(50, 30, 3, 3)) });
        var node = Node();
        Assert.Empty(node.ValidateConfiguration());
        var output = await Run(node, frame, blobs);
        Assert.True(output.Success, output.Message);
        Assert.Equal(VisionDefectPorts.Ng, output.SelectedPortKey);
        var judgement = Assert.IsType<VisionDefectJudgement>(output.Output);
        Assert.Equal(EVisionDefectVerdict.Ng, judgement.Verdict);
        Assert.Equal(new[] { "严重", "轻微" }, judgement.Defects.Select(d => d.Grade));
        Assert.Equal(140, judgement.Defects[0].Contrast, 6);
        Assert.Equal("严重 1 个（允许 0）", judgement.Reason);
    }

    [Fact]
    public async Task OnlyMinorDefects_WithinAllowance_GoToOk()
    {
        using var frame = Frame();
        var blobs = new BlobAnalysisResult(frame.FrameId, new[] { new BlobObservation(Box(50, 30, 3, 3)) });
        var output = await Run(Node(), frame, blobs);
        Assert.Equal(VisionDefectPorts.Ok, output.SelectedPortKey);
        Assert.True(Assert.IsType<VisionDefectJudgement>(output.Output).Passed);
    }

    [Fact]
    public void Validation_RequiresContrastMeasurementAndGrades()
    {
        var node = Node();
        node.MeasureContrast = false;
        Assert.Contains(node.ValidateConfiguration(), e => e.Contains("测量对比度", StringComparison.Ordinal));
        node.Grades.Clear();
        Assert.Contains(node.ValidateConfiguration(), e => e.Contains("至少需要一行", StringComparison.Ordinal));
        node = Node();
        node.Grades.Add(new WorkflowVisionDefectGradeRow { Name = "严重" });
        Assert.Contains(node.ValidateConfiguration(), e => e.Contains("重复", StringComparison.Ordinal));
        node = Node();
        node.Source = EVisionDefectSource.Defects;
        Assert.Contains(node.ValidateConfiguration(), e => e.Contains("缺陷输入必须为绑定", StringComparison.Ordinal));
    }

    [Fact]
    public void OutputMembers_HaveChineseNames()
    {
        WorkflowVisionOutputNames.EnsureRegistered();
        foreach (var type in new[] { typeof(VisionDefectJudgement), typeof(VisionDefect), typeof(VisionDefectGradeSummary), typeof(VisionDefectSet) })
            foreach (var property in type.GetProperties())
                Assert.NotEqual(property.Name, WorkflowOutputDisplayNames.Resolve(property));
        Assert.Equal("异常分数", WorkflowOutputDisplayNames.Resolve(typeof(VisionDefect).GetProperty("Score")!));
        Assert.Equal("匹配分数", WorkflowOutputDisplayNames.Resolve(typeof(TemplatePoseResult).GetProperty("Score")!));
    }
}
