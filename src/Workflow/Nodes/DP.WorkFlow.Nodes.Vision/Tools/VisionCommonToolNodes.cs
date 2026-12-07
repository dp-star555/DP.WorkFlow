using System.ComponentModel;
using System.Globalization;
using DP.Vision;
using DP.Vision.Algorithms;
using DP.Vision.Tools;

namespace DP.WorkFlow;

// 项目里最常用、但此前没有节点的四个通用工具：灰度统计、区域运算、鲁棒拟合圆、图像存储。

/// <summary>灰度统计结果：范围内 Gray8 的均值、标准差、极值、中位数与完整直方图。</summary>
public sealed class WorkflowVisionGrayStatistics : IVisionDisplayFact, IWorkflowVisionFrameFact
{
    /// <summary>由直方图和统计区域构造。</summary>
    /// <param name="frameId">输入帧。</param><param name="histogram">直方图。</param><param name="region">实际统计区域（原图坐标）。</param>
    public WorkflowVisionGrayStatistics(string frameId, ImageHistogram histogram, RegionGeometry region)
    {
        Guard.NotNull(histogram); Guard.NotNull(region);
        FrameId = frameId; Region = region;
        Histogram = histogram.Counts;
        PixelCount = histogram.Total;
        Mean = histogram.Total == 0 ? 0 : histogram.Mean;
        StandardDeviation = histogram.Total == 0 ? 0 : histogram.StandardDeviation;
        Minimum = histogram.Minimum; Maximum = histogram.Maximum;
        Median = histogram.Total == 0 ? -1 : histogram.Percentile(.5);
    }
    /// <inheritdoc/>
    [DisplayName("图像标识")] public string FrameId { get; }
    /// <summary>统计像素数；为 0 时其余统计无意义。</summary>
    [DisplayName("像素数")] public long PixelCount { get; }
    /// <summary>平均灰度。</summary>
    [DisplayName("平均灰度")] public double Mean { get; }
    /// <summary>总体标准差。</summary>
    [DisplayName("标准差")] public double StandardDeviation { get; }
    /// <summary>最小灰度；没有像素时为 -1。</summary>
    [DisplayName("最小灰度")] public int Minimum { get; }
    /// <summary>最大灰度；没有像素时为 -1。</summary>
    [DisplayName("最大灰度")] public int Maximum { get; }
    /// <summary>中位灰度；没有像素时为 -1。</summary>
    [DisplayName("中位灰度")] public int Median { get; }
    /// <summary>最大减最小。</summary>
    [DisplayName("灰度范围")] public int Range => PixelCount == 0 ? 0 : Maximum - Minimum;
    /// <summary>256 级计数。</summary>
    [DisplayName("直方图")] public IReadOnlyList<long> Histogram { get; }
    /// <summary>实际统计区域。</summary>
    [DisplayName("统计区域")] public RegionGeometry Region { get; }
    /// <inheritdoc/>
    [DisplayName("显示项")]
    public IReadOnlyList<VisionDisplayItem> DisplayItems => new[] { new VisionDisplayItem(Region, EVisionDisplayRole.Region, FormattableString.Invariant($"均值 {Mean:F1}"), Summary) };
    /// <inheritdoc/>
    [DisplayName("摘要")]
    public string Summary => PixelCount == 0 ? "范围内没有像素。"
        : FormattableString.Invariant($"像素 {PixelCount}；均值 {Mean:F2}；标准差 {StandardDeviation:F2}；最小 {Minimum}；最大 {Maximum}；中位 {Median}。");
}

/// <summary>
/// 灰度统计：范围（矩形/ROI/上游掩膜）内 Gray8 的均值、标准差、极值、中位数和直方图。
/// 彩色图按亮度转灰度；16 位图不支持。常用于有无判断、亮度监控和脏污初筛。
/// </summary>
[WorkflowNode("Vision.GrayStatistics", DisplayName = "灰度统计", Category = WorkflowVisionCategories.Inspection, OutputType = typeof(WorkflowVisionGrayStatistics), Icon = "histogram")]
[WorkflowOutputPorts(WorkflowPorts.Success, FailurePort = true)]
public sealed class GrayVisionStatisticsNodeModel : AnalyzeVisionFrameNodeModel, IWorkflowVisionAlgorithmNode
{
    /// <summary>直方图实现选择。</summary>
    [Browsable(false)]
    public VisionAlgorithmSelection Algorithm { get; set; } = new() { ImplementationId = "opencv.histogram" };
    /// <inheritdoc/>
    public IReadOnlyList<WorkflowVisionAlgorithmSlot> GetAlgorithmSlots() => new[] { new WorkflowVisionAlgorithmSlot("algorithm", typeof(IImageHistogramProvider), Algorithm) };
    /// <inheritdoc/>
    public override string NodeType => "Vision.GrayStatistics";
    /// <inheritdoc/>
    public override EWorkflowVisionRange RangeCapability => EWorkflowVisionRange.Region;
}

/// <summary>执行灰度统计。</summary>
public sealed class GrayVisionStatisticsNodeHandler : WorkflowSideEffectFreeNodeHandler<GrayVisionStatisticsNodeModel>
{
    /// <inheritdoc />
    protected override IEnumerable<WorkflowRuntimeCapabilityRequirement> GetRequiredCapabilities(GrayVisionStatisticsNodeModel node) =>
        new[] { WorkflowRuntimeCapabilityRequirement.Require<IImageHistogramProvider>() };

    /// <inheritdoc/>
    protected override ValueTask<NodeExecutionResult> ExecuteAsync(GrayVisionStatisticsNodeModel node, IWorkflowNodeExecutionContext context, CancellationToken cancellationToken)
    {
        var frame = context.ResolveInput(node.Frame) ?? throw new InvalidOperationException("输入帧为空。");
        if (frame.Image.Info.Layout == EPixelLayout.Gray16) throw new NotSupportedException("灰度统计只支持8位图像；16位图请先预处理转8位。");
        var range = node.ResolveRange(frame, context, cancellationToken);
        // 彩色图只转换一次整图；Gray8 直接借用，不复制。
        using var gray = frame.Image.Info.Layout == EPixelLayout.Gray8 ? frame.Image.Retain() : VisionImage.ToGray8(frame.Image, cancellationToken);
        var histogram = WorkflowVisionAlgorithmInvocation.Invoke(context, node.Algorithm, "opencv.histogram",
            (IImageHistogramProvider algorithm) => algorithm.Compute(gray, range.Bounds, range.Region, cancellationToken), cancellationToken)
            ?? throw new InvalidOperationException("直方图返回空结果。");
        var result = new WorkflowVisionGrayStatistics(frame.FrameId, histogram, range.ToRegion(cancellationToken));
        return Polyfill.FromResult(NodeExecutionResult.Continue(output: result, projection: WorkflowVisionFrameScope.Stage(context, frame, result)));
    }
}

/// <summary>区域集合运算。</summary>
public enum EVisionRegionSetOperation
{
    /// <summary>A ∪ B。</summary>
    [Description("并集")] Union = 0,
    /// <summary>A ∩ B。</summary>
    [Description("交集")] Intersection = 1,
    /// <summary>A − B。</summary>
    [Description("差集(A−B)")] Difference = 2,
    /// <summary>(A − B) ∪ (B − A)。</summary>
    [Description("对称差")] SymmetricDifference = 3,
    /// <summary>图像范围内不属于 A 的部分，不使用 B。</summary>
    [Description("补集(图内非A)")] Complement = 4
}

/// <summary>
/// 区域运算：两个同帧精确 Region 的并、交、差、对称差，或 A 在图像内的补集。
/// 直接在游程上归并，复杂度与游程数成正比，不渲染成图像，没有引擎差异。
/// </summary>
[WorkflowNode("Vision.RegionSetOperation", DisplayName = "区域运算", Category = WorkflowVisionCategories.Region, OutputType = typeof(RegionAnalysisResult), Icon = "region")]
[WorkflowOutputPorts(WorkflowPorts.Success, FailurePort = true)]
public sealed class RegionVisionSetOperationNodeModel : AnalyzeVisionFrameNodeModel
{
    /// <inheritdoc/>
    public override string NodeType => "Vision.RegionSetOperation";
    /// <summary>区域 A。</summary>
    [WorkflowProperty("区域A", "同帧 RegionAnalysisResult 绑定。", Category = "输入")]
    public WorkflowInput<RegionAnalysisResult> RegionA { get; set; } = WorkflowInput<RegionAnalysisResult>.FromLiteral(null);
    /// <summary>区域 B。</summary>
    [WorkflowProperty("区域B", "同帧 RegionAnalysisResult 绑定；补集不使用。", Category = "输入")]
    public WorkflowInput<RegionAnalysisResult> RegionB { get; set; } = WorkflowInput<RegionAnalysisResult>.FromLiteral(null);
    /// <summary>运算。</summary>
    [WorkflowProperty("运算", "并集、交集、差集(A−B)、对称差或补集。", Category = "运算")]
    public EVisionRegionSetOperation Operation { get; set; }

    private static bool Bound(WorkflowInput<RegionAnalysisResult>? input) => input is { Source: WorkflowValueSource.Binding, Binding: not null, LiteralValue: null };

    /// <inheritdoc/>
    public override IReadOnlyList<string> ValidateConfiguration()
    {
        var errors = base.ValidateConfiguration().ToList();
        if (!FullImage) errors.Add("区域运算作用于完整输入区域，不接受矩形范围。");
        if (!Polyfill.IsDefined(Operation)) errors.Add("区域运算无效。");
        if (!Bound(RegionA)) errors.Add("区域A必须为绑定。");
        if (Operation != EVisionRegionSetOperation.Complement && !Bound(RegionB)) errors.Add("区域B必须为绑定。");
        return errors;
    }
}

/// <summary>执行区域运算。</summary>
public sealed class RegionVisionSetOperationNodeHandler : WorkflowSideEffectFreeNodeHandler<RegionVisionSetOperationNodeModel>
{
    /// <summary>运算本体（供测试和其他节点复用）。</summary>
    /// <param name="a">区域 A。</param><param name="b">区域 B，补集时可空。</param><param name="operation">运算。</param>
    /// <param name="width">图宽。</param><param name="height">图高。</param><param name="token">取消。</param>
    public static RegionGeometry Apply(RegionGeometry a, RegionGeometry? b, EVisionRegionSetOperation operation, int width, int height, CancellationToken token = default) => operation switch
    {
        EVisionRegionSetOperation.Union => a.Union(b!, token),
        EVisionRegionSetOperation.Intersection => a.Intersect(b!, token),
        EVisionRegionSetOperation.Difference => a.Subtract(b!, token),
        EVisionRegionSetOperation.SymmetricDifference => a.Subtract(b!, token).Union(b!.Subtract(a, token), token),
        EVisionRegionSetOperation.Complement => a.Complement(width, height, token),
        _ => throw new ArgumentOutOfRangeException(nameof(operation))
    };

    /// <inheritdoc/>
    protected override ValueTask<NodeExecutionResult> ExecuteAsync(RegionVisionSetOperationNodeModel node, IWorkflowNodeExecutionContext context, CancellationToken cancellationToken)
    {
        var frame = context.ResolveInput(node.Frame) ?? throw new InvalidOperationException("输入帧为空。");
        var a = context.ResolveInput(node.RegionA) ?? throw new InvalidOperationException("区域A为空。"); a.ValidateFrame(frame);
        RegionAnalysisResult? b = null;
        if (node.Operation != EVisionRegionSetOperation.Complement)
        {
            b = context.ResolveInput(node.RegionB) ?? throw new InvalidOperationException("区域B为空。");
            b.ValidateFrame(frame);
        }
        var info = frame.Image.Info;
        var region = RegionVisionSetOperationNodeHandler.Apply(a.Region, b?.Region, node.Operation, info.Width, info.Height, cancellationToken);
        var result = new RegionAnalysisResult(frame.FrameId, info.Width, info.Height, region);
        if (a.CoordinateSystem is not null) result = result.InCoordinates(a.CoordinateSystem);
        return Polyfill.FromResult(NodeExecutionResult.Continue(output: result, projection: WorkflowVisionFrameScope.Stage(context, frame, result)));
    }
}

/// <summary>
/// 鲁棒拟合圆：把同帧卡尺边缘点（或找圆的边缘点）用 RANSAC 拟合圆，剔除离群点后几何细化。
/// 与“鲁棒拟合直线”成对，用于孔、圆弧边的自定义采样拟合。
/// </summary>
[WorkflowNode("Vision.FitRobustCircle", DisplayName = "鲁棒拟合圆", Category = WorkflowVisionCategories.Measurement, OutputType = typeof(RobustCircleResult), Icon = "circle")]
[WorkflowOutputPorts(WorkflowPorts.Success, FailurePort = true)]
public sealed class FitVisionRobustCircleNodeModel : AnalyzeVisionFrameNodeModel, IWorkflowVisionAlgorithmNode
{
    /// <summary>实现选择。</summary>
    [Browsable(false)]
    public VisionAlgorithmSelection Algorithm { get; set; } = new() { ImplementationId = "managed.robust-circle" };
    /// <inheritdoc/>
    public IReadOnlyList<WorkflowVisionAlgorithmSlot> GetAlgorithmSlots() => new[] { new WorkflowVisionAlgorithmSlot("algorithm", typeof(IRobustCircleFitter), Algorithm) };
    /// <inheritdoc/>
    public override string NodeType => "Vision.FitRobustCircle";
    /// <inheritdoc/>
    public override EWorkflowVisionRange RangeCapability => EWorkflowVisionRange.GeometryFacts;
    /// <summary>同帧卡尺输出绑定列表。</summary>
    [WorkflowProperty("卡尺证据列表", "同帧卡尺结果绑定；列表顺序决定内点索引。", Category = "输入")]
    public List<WorkflowInput<VisionCaliperMeasurement>> Samples { get; set; } = new();
    /// <summary>内点距离。</summary>
    [WorkflowProperty("内点距离阈值", "点到圆周的径向距离；原图像素，绑定定位后为业务局部单位。", Category = "拟合")]
    public double DistanceThreshold { get; set; } = .5;
    /// <summary>RANSAC 预算。</summary>
    [WorkflowProperty("采样迭代预算", "1..1024，总距离评估不超过400万。", Category = "拟合", Advanced = true)]
    public int Iterations { get; set; } = 256;
    /// <summary>最少内点。</summary>
    [WorkflowProperty("最少内点", "至少3，证据不足则执行失败。", Category = "拟合", Advanced = true)]
    public int MinimumInliers { get; set; } = 3;
    /// <inheritdoc/>
    public override IReadOnlyList<string> ValidateConfiguration()
    {
        var errors = base.ValidateConfiguration().ToList();
        if (!FullImage || !Polyfill.IsFinite(DistanceThreshold) || DistanceThreshold <= 0 || DistanceThreshold > 1000000
            || Iterations < 1 || Iterations > 1024 || MinimumInliers < 3 || MinimumInliers > 8192) errors.Add("无效鲁棒拟合参数。");
        if (Samples is null || Samples.Count < 1 || Samples.Count > 512 || Samples.Any(s => s is null || s.Source != WorkflowValueSource.Binding || s.Binding is null || s.LiteralValue is not null))
            errors.Add("必须配置1..512个卡尺事实绑定。");
        return errors;
    }
}

/// <summary>执行鲁棒拟合圆；拒绝混帧采样。</summary>
public sealed class FitVisionRobustCircleNodeHandler : WorkflowSideEffectFreeNodeHandler<FitVisionRobustCircleNodeModel>
{
    /// <inheritdoc />
    protected override IEnumerable<WorkflowRuntimeCapabilityRequirement> GetRequiredCapabilities(FitVisionRobustCircleNodeModel node) =>
        new[] { WorkflowRuntimeCapabilityRequirement.Require<IRobustCircleFitter>() };

    /// <inheritdoc/>
    protected override ValueTask<NodeExecutionResult> ExecuteAsync(FitVisionRobustCircleNodeModel node, IWorkflowNodeExecutionContext context, CancellationToken cancellationToken)
    {
        var frame = context.ResolveInput(node.Frame) ?? throw new InvalidOperationException("输入帧为空。");
        var coordinates = node.ResolveCoordinates(frame, context);
        var points = new List<PointD>();
        for (var index = 0; index < node.Samples.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var sample = context.ResolveDynamicInput($"Samples[{index}]", node.Samples[index]) ?? throw new InvalidOperationException("采样为空。");
            if (sample.FrameId != frame.FrameId) throw new InvalidOperationException("禁止混合不同帧的卡尺证据。");
            foreach (var edge in sample.Edges)
            {
                if (points.Count >= 8192) throw new InvalidOperationException("拟合点预算超限。");
                points.Add(edge.Position);
            }
        }
        var result = WorkflowVisionAlgorithmInvocation.Invoke(context, node.Algorithm, "managed.robust-circle",
            (IRobustCircleFitter algorithm) => algorithm.Fit(frame.FrameId, points, node.DistanceThreshold * (coordinates?.SimilarityScale ?? 1), node.Iterations, node.MinimumInliers, cancellationToken), cancellationToken)
            ?? throw new InvalidOperationException("圆拟合返回空结果。");
        if (coordinates is not null) result = result.InCoordinates(coordinates);
        return Polyfill.FromResult(NodeExecutionResult.Continue(output: result, projection: WorkflowVisionFrameScope.Stage(context, frame, result)));
    }
}
