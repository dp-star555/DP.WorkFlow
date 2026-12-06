using System.ComponentModel;
using DP.Vision;
using DP.Vision.Algorithms;

namespace DP.WorkFlow;

/// <summary>
/// 亚像素轮廓：在范围（矩形∩区域）内提取边缘并连成有序的亚像素轮廓（原图坐标），可接几何拟合或显示。
/// 边缘强度与“边缘线圆测量”相同（3×3 Sobel |Gx|+|Gy|，理想阶跃约为灰度差的4倍）。
/// </summary>
[WorkflowNode("Vision.ExtractContours", DisplayName = "亚像素轮廓", Category = WorkflowVisionCategories.Measurement, OutputType = typeof(ContourExtractionResult))]
[WorkflowOutputPorts(WorkflowPorts.Success, FailurePort = true)]
public sealed class ExtractVisionContoursNodeModel : AnalyzeVisionFrameNodeModel, IWorkflowVisionAlgorithmNode
{
    /// <summary>实现选择。</summary>
    [Browsable(false)]
    public VisionAlgorithmSelection Algorithm { get; set; } = new() { ImplementationId = "opencv.contours" };
    /// <inheritdoc/>
    public IReadOnlyList<WorkflowVisionAlgorithmSlot> GetAlgorithmSlots() => new[] { new WorkflowVisionAlgorithmSlot("algorithm", typeof(IContourExtractor), Algorithm) };
    /// <inheritdoc/>
    public override string NodeType => "Vision.ExtractContours";
    /// <inheritdoc/>
    public override EWorkflowVisionRange RangeCapability => EWorkflowVisionRange.Region;

    /// <summary>低阈值。</summary>
    [WorkflowProperty("低阈值", "边缘强度低阈值（3×3 Sobel |Gx|+|Gy|，理想阶跃约为灰度差×4）；与强边缘相连且不低于它的点保留。", Category = "边缘")]
    public double LowThreshold { get; set; } = 50;
    /// <summary>高阈值。</summary>
    [WorkflowProperty("高阈值", "边缘强度高阈值，不低于低阈值；只有含强于它的点的边缘才输出。", Category = "边缘")]
    public double HighThreshold { get; set; } = 100;
    /// <summary>最少点数。</summary>
    [WorkflowProperty("最少点数", "点数少于它的短轮廓丢弃，≥2。", Category = "边缘")]
    public int MinimumPoints { get; set; } = 10;

    /// <inheritdoc/>
    public override IReadOnlyList<string> ValidateConfiguration()
    {
        var errors = base.ValidateConfiguration().ToList();
        if (double.IsNaN(LowThreshold) || double.IsNaN(HighThreshold) || LowThreshold < 0 || HighThreshold < LowThreshold || double.IsInfinity(HighThreshold))
            errors.Add("阈值必须满足 0 ≤ 低阈值 ≤ 高阈值。");
        if (MinimumPoints < 2) errors.Add("最少点数必须≥2。");
        return errors;
    }
}

/// <summary>执行亚像素轮廓提取。</summary>
public sealed class ExtractVisionContoursNodeHandler : WorkflowSideEffectFreeNodeHandler<ExtractVisionContoursNodeModel>
{
    /// <inheritdoc />
    protected override IEnumerable<WorkflowRuntimeCapabilityRequirement> GetRequiredCapabilities(ExtractVisionContoursNodeModel node) =>
        new[] { WorkflowRuntimeCapabilityRequirement.Require<IContourExtractor>() };

    /// <inheritdoc/>
    protected override ValueTask<NodeExecutionResult> ExecuteAsync(ExtractVisionContoursNodeModel node, IWorkflowNodeExecutionContext context, CancellationToken cancellationToken)
    {
        var frame = context.ResolveInput(node.Frame) ?? throw new InvalidOperationException("输入帧为空。");
        var range = node.ResolveRange(frame, context, cancellationToken);
        var result = WorkflowVisionAlgorithmInvocation.Invoke(context, node.Algorithm, "opencv.contours",
            (IContourExtractor algorithm) => algorithm.Extract(frame, range.Bounds, new ContourOptions(node.LowThreshold, node.HighThreshold, node.MinimumPoints), range.Region, cancellationToken), cancellationToken)
            ?? throw new InvalidOperationException("亚像素轮廓返回空结果。");
        if (result.FrameId != frame.FrameId) throw new InvalidOperationException("轮廓结果与输入帧身份不一致。");
        var projection = WorkflowVisionFrameScope.Stage(context, frame, result);
        return Polyfill.FromResult(NodeExecutionResult.Continue(output: result, projection: projection));
    }
}
