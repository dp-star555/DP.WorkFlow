using System.ComponentModel;
using DP.Vision;
using DP.Vision.Algorithms;

namespace DP.WorkFlow;

/// <summary>
/// 成像质量自检：范围内的曝光（平均灰度、过曝/欠曝比例）和清晰度，超出限值即 NG 并给出原因。
/// 用在检测前，光源衰减、曝光漂移、镜头脏污或失焦时报警，而不是让后面的检测静默出错。
/// </summary>
[WorkflowNode("Vision.CheckImageQuality", DisplayName = "成像质量", Category = WorkflowVisionCategories.Inspection, OutputType = typeof(ImageQualityResult))]
[WorkflowOutputPorts(WorkflowPorts.Success, FailurePort = true)]
public sealed class CheckVisionImageQualityNodeModel : AnalyzeVisionFrameNodeModel, IWorkflowVisionAlgorithmNode
{
    /// <summary>直方图实现选择。</summary>
    [Browsable(false)]
    public VisionAlgorithmSelection HistogramAlgorithm { get; set; } = new() { ImplementationId = "opencv.histogram" };
    /// <summary>清晰度实现选择。</summary>
    [Browsable(false)]
    public VisionAlgorithmSelection SharpnessAlgorithm { get; set; } = new() { ImplementationId = "opencv.sharpness" };

    /// <inheritdoc/>
    public IReadOnlyList<WorkflowVisionAlgorithmSlot> GetAlgorithmSlots() => MeasureSharpness
        ? new[]
        {
            new WorkflowVisionAlgorithmSlot("histogram", typeof(IImageHistogramProvider), HistogramAlgorithm),
            new WorkflowVisionAlgorithmSlot("sharpness", typeof(IImageSharpnessMeter), SharpnessAlgorithm)
        }
        : new[] { new WorkflowVisionAlgorithmSlot("histogram", typeof(IImageHistogramProvider), HistogramAlgorithm) };
    /// <inheritdoc/>
    public override string NodeType => "Vision.CheckImageQuality";
    /// <inheritdoc/>
    public override EWorkflowVisionRange RangeCapability => EWorkflowVisionRange.Region;

    /// <summary>平均灰度下限。</summary>
    [WorkflowProperty("平均灰度下限", "低于它判偏暗；0 表示不判。", Category = "曝光")]
    public double MinimumMean { get; set; }
    /// <summary>平均灰度上限。</summary>
    [WorkflowProperty("平均灰度上限", "高于它判偏亮；255 表示不判。", Category = "曝光")]
    public double MaximumMean { get; set; } = 255;
    /// <summary>过曝灰度。</summary>
    [WorkflowProperty("过曝灰度", "灰度不低于它算过曝像素。", Category = "曝光", Advanced = true)]
    public int BrightLevel { get; set; } = 250;
    /// <summary>过曝比例上限。</summary>
    [WorkflowProperty("过曝比例上限(%)", "过曝像素占比超过它判 NG；100 表示不判。", Category = "曝光")]
    public double MaximumBrightPercent { get; set; } = 100;
    /// <summary>欠曝灰度。</summary>
    [WorkflowProperty("欠曝灰度", "灰度不高于它算欠曝像素。", Category = "曝光", Advanced = true)]
    public int DarkLevel { get; set; } = 5;
    /// <summary>欠曝比例上限。</summary>
    [WorkflowProperty("欠曝比例上限(%)", "欠曝像素占比超过它判 NG；100 表示不判。", Category = "曝光")]
    public double MaximumDarkPercent { get; set; } = 100;
    /// <summary>是否测清晰度。</summary>
    [WorkflowProperty("测量清晰度", "测拉普拉斯方差与 Tenengrad（Gray8）。两个值随画面内容变化，先在清晰样图上读数，再按读数的一定比例设下限。", Category = "清晰度")]
    public bool MeasureSharpness { get; set; } = true;
    /// <summary>拉普拉斯方差下限。</summary>
    [WorkflowProperty("拉普拉斯方差下限", "低于它判失焦；0 表示不判。", Category = "清晰度")]
    [WorkflowPropertyVisibleWhen(nameof(MeasureSharpness), "True")]
    public double MinimumLaplacianVariance { get; set; }
    /// <summary>Tenengrad 下限。</summary>
    [WorkflowProperty("Tenengrad下限", "低于它判失焦；0 表示不判。", Category = "清晰度", Advanced = true)]
    [WorkflowPropertyVisibleWhen(nameof(MeasureSharpness), "True")]
    public double MinimumTenengrad { get; set; }

    /// <summary>换算成中立限值；平凡值（0、255、100%）表示不判。</summary>
    public ImageQualityLimits Limits() => new()
    {
        MinimumMean = MinimumMean > 0 ? MinimumMean : null,
        MaximumMean = MaximumMean < 255 ? MaximumMean : null,
        MaximumBrightFraction = MaximumBrightPercent < 100 ? MaximumBrightPercent / 100 : null,
        MaximumDarkFraction = MaximumDarkPercent < 100 ? MaximumDarkPercent / 100 : null,
        BrightLevel = BrightLevel,
        DarkLevel = DarkLevel,
        MinimumLaplacianVariance = MeasureSharpness && MinimumLaplacianVariance > 0 ? MinimumLaplacianVariance : null,
        MinimumTenengrad = MeasureSharpness && MinimumTenengrad > 0 ? MinimumTenengrad : null
    };

    /// <inheritdoc/>
    public override IReadOnlyList<string> ValidateConfiguration()
    {
        var errors = base.ValidateConfiguration().ToList();
        static bool In(double v, double lo, double hi) => !double.IsNaN(v) && v >= lo && v <= hi;
        if (!In(MinimumMean, 0, 255) || !In(MaximumMean, 0, 255) || MinimumMean > MaximumMean) errors.Add("平均灰度限值必须在0..255且下限不大于上限。");
        if (BrightLevel < 0 || BrightLevel > 255 || DarkLevel < 0 || DarkLevel > 255) errors.Add("过曝/欠曝灰度必须在0..255。");
        if (!In(MaximumBrightPercent, 0, 100) || !In(MaximumDarkPercent, 0, 100)) errors.Add("过曝/欠曝比例上限必须在0..100%。");
        if (!In(MinimumLaplacianVariance, 0, double.MaxValue) || !In(MinimumTenengrad, 0, double.MaxValue)) errors.Add("清晰度下限必须为非负有限数。");
        return errors;
    }
}

/// <summary>执行成像质量自检。</summary>
public sealed class CheckVisionImageQualityNodeHandler : WorkflowSideEffectFreeNodeHandler<CheckVisionImageQualityNodeModel>
{
    /// <inheritdoc />
    protected override IEnumerable<WorkflowRuntimeCapabilityRequirement> GetRequiredCapabilities(CheckVisionImageQualityNodeModel node) => node.MeasureSharpness
        ? new[] { WorkflowRuntimeCapabilityRequirement.Require<IImageHistogramProvider>(), WorkflowRuntimeCapabilityRequirement.Require<IImageSharpnessMeter>() }
        : new[] { WorkflowRuntimeCapabilityRequirement.Require<IImageHistogramProvider>() };

    /// <inheritdoc/>
    protected override ValueTask<NodeExecutionResult> ExecuteAsync(CheckVisionImageQualityNodeModel node, IWorkflowNodeExecutionContext context, CancellationToken cancellationToken)
    {
        var frame = context.ResolveInput(node.Frame) ?? throw new InvalidOperationException("输入帧为空。");
        var range = node.ResolveRange(frame, context, cancellationToken);
        var histogram = WorkflowVisionAlgorithmInvocation.Invoke(context, "histogram", node.HistogramAlgorithm, "opencv.histogram",
            (IImageHistogramProvider algorithm) => algorithm.Compute(frame.Image, range.Bounds, range.Region, cancellationToken), cancellationToken)
            ?? throw new InvalidOperationException("直方图返回空结果。");
        SharpnessResult? sharpness = null;
        if (node.MeasureSharpness)
            sharpness = WorkflowVisionAlgorithmInvocation.Invoke(context, "sharpness", node.SharpnessAlgorithm, "opencv.sharpness",
                (IImageSharpnessMeter algorithm) => algorithm.Measure(frame, range.Bounds, range.Region, cancellationToken), cancellationToken)
                ?? throw new InvalidOperationException("清晰度返回空结果。");
        var result = ImageQuality.Judge(frame.FrameId, histogram, sharpness, node.Limits(), range.ToRegion(cancellationToken));
        return Polyfill.FromResult(NodeExecutionResult.Continue(output: result, projection: WorkflowVisionFrameScope.Stage(context, frame, result)));
    }
}

/// <summary>
/// 多帧平均：把同一静止画面的 2..8 帧（同尺寸 Gray8）逐像素平均，噪声约降为 1/√N，用于高精度测量或标定。
/// 输入图像与图像2必须绑定，图像3..8 可选；输出新帧。
/// </summary>
[WorkflowNode("Vision.AverageImages", DisplayName = "多帧平均", Category = WorkflowVisionCategories.Processing, OutputType = typeof(ImageFrame))]
[WorkflowOutputPorts(WorkflowPorts.Success, FailurePort = true)]
public sealed class AverageVisionImagesNodeModel : AnalyzeVisionFrameNodeModel, IWorkflowVisionAlgorithmNode
{
    /// <summary>实现选择。</summary>
    [Browsable(false)]
    public VisionAlgorithmSelection Algorithm { get; set; } = new() { ImplementationId = "opencv.average" };
    /// <inheritdoc/>
    public IReadOnlyList<WorkflowVisionAlgorithmSlot> GetAlgorithmSlots() => new[] { new WorkflowVisionAlgorithmSlot("algorithm", typeof(IImageAverager), Algorithm) };
    /// <inheritdoc/>
    public override string NodeType => "Vision.AverageImages";

    /// <summary>第 2 帧。</summary>
    [WorkflowProperty("图像2", "必须绑定。", Category = "输入")]
    public WorkflowInput<ImageFrame> Frame2 { get; set; } = WorkflowInput<ImageFrame>.FromLiteral(null);
    /// <summary>第 3 帧。</summary>
    [WorkflowProperty("图像3", "可选。", Category = "输入")]
    public WorkflowInput<ImageFrame> Frame3 { get; set; } = WorkflowInput<ImageFrame>.FromLiteral(null);
    /// <summary>第 4 帧。</summary>
    [WorkflowProperty("图像4", "可选。", Category = "输入")]
    public WorkflowInput<ImageFrame> Frame4 { get; set; } = WorkflowInput<ImageFrame>.FromLiteral(null);
    /// <summary>第 5 帧。</summary>
    [WorkflowProperty("图像5", "可选。", Category = "输入")]
    public WorkflowInput<ImageFrame> Frame5 { get; set; } = WorkflowInput<ImageFrame>.FromLiteral(null);
    /// <summary>第 6 帧。</summary>
    [WorkflowProperty("图像6", "可选。", Category = "输入")]
    public WorkflowInput<ImageFrame> Frame6 { get; set; } = WorkflowInput<ImageFrame>.FromLiteral(null);
    /// <summary>第 7 帧。</summary>
    [WorkflowProperty("图像7", "可选。", Category = "输入")]
    public WorkflowInput<ImageFrame> Frame7 { get; set; } = WorkflowInput<ImageFrame>.FromLiteral(null);
    /// <summary>第 8 帧。</summary>
    [WorkflowProperty("图像8", "可选。", Category = "输入")]
    public WorkflowInput<ImageFrame> Frame8 { get; set; } = WorkflowInput<ImageFrame>.FromLiteral(null);

    /// <summary>除输入图像外的其余帧输入，按顺序。</summary>
    internal IEnumerable<WorkflowInput<ImageFrame>> OtherFrames() => new[] { Frame2, Frame3, Frame4, Frame5, Frame6, Frame7, Frame8 };

    private static bool Bound(WorkflowInput<ImageFrame> input) => input is { Source: WorkflowValueSource.Binding, Binding: not null, LiteralValue: null };
    private static bool Empty(WorkflowInput<ImageFrame> input) => input is { Source: WorkflowValueSource.Literal, LiteralValue: null };

    /// <inheritdoc/>
    public override IReadOnlyList<string> ValidateConfiguration()
    {
        var errors = base.ValidateConfiguration().ToList();
        if (!FullImage) errors.Add("多帧平均作用于整图，不接受矩形范围。");
        if (!Bound(Frame2)) errors.Add("图像2必须为绑定。");
        if (OtherFrames().Skip(1).Any(f => f is null || !Bound(f) && !Empty(f))) errors.Add("图像3..8只能绑定或留空。");
        return errors;
    }
}

/// <summary>执行多帧平均。</summary>
public sealed class AverageVisionImagesNodeHandler : WorkflowSideEffectFreeNodeHandler<AverageVisionImagesNodeModel>
{
    /// <inheritdoc />
    protected override IEnumerable<WorkflowRuntimeCapabilityRequirement> GetRequiredCapabilities(AverageVisionImagesNodeModel node) =>
        new[] { WorkflowRuntimeCapabilityRequirement.Require<IImageAverager>(), WorkflowRuntimeCapabilityRequirement.Require<IWorkflowVisionFrameScope>() };

    /// <inheritdoc/>
    protected override ValueTask<NodeExecutionResult> ExecuteAsync(AverageVisionImagesNodeModel node, IWorkflowNodeExecutionContext context, CancellationToken cancellationToken)
    {
        var first = context.ResolveInput(node.Frame) ?? throw new InvalidOperationException("输入帧为空。");
        var images = new List<IImageSource> { first.Image };
        foreach (var input in node.OtherFrames())
            if (input.Source == WorkflowValueSource.Binding && context.ResolveInput(input) is { } frame) images.Add(frame.Image);
        if (images.Count < 2) throw new InvalidOperationException("多帧平均至少需要两帧。");
        using var pixels = WorkflowVisionAlgorithmInvocation.Invoke(context, node.Algorithm, "opencv.average",
            (IImageAverager algorithm) => algorithm.Average(images, cancellationToken), cancellationToken)
            ?? throw new InvalidOperationException("多帧平均返回空图像。");
        return Polyfill.FromResult(VisionImageOutput.Publish(context, pixels, first.SourceId, cancellationToken));
    }
}
