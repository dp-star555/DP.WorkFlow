using System.ComponentModel;
using System.Globalization;
using DP.Vision;
using DP.Vision.Algorithms;

namespace DP.WorkFlow;

/// <summary>
/// 颜色提取：在范围内选出 HSV 落在给定范围内的像素，输出精确 Region，可接连通域、区域形态学等节点。
/// 色相单位为度，最小大于最大表示跨过 0°（红色如 340..20）；饱和度与明度用 0..255。
/// </summary>
[WorkflowNode("Vision.ExtractColor", DisplayName = "颜色提取", Category = WorkflowVisionCategories.Region, OutputType = typeof(RegionAnalysisResult), Icon = "color")]
[WorkflowOutputPorts(WorkflowPorts.Success, FailurePort = true)]
public sealed class ExtractVisionColorNodeModel : AnalyzeVisionFrameNodeModel, IWorkflowVisionAlgorithmNode
{
    /// <summary>实现选择。</summary>
    [Browsable(false)]
    public VisionAlgorithmSelection Algorithm { get; set; } = new() { ImplementationId = "opencv.color-extract" };
    /// <inheritdoc/>
    public IReadOnlyList<WorkflowVisionAlgorithmSlot> GetAlgorithmSlots() => new[] { new WorkflowVisionAlgorithmSlot("algorithm", typeof(IColorExtractor), Algorithm) };
    /// <inheritdoc/>
    public override string NodeType => "Vision.ExtractColor";
    /// <inheritdoc/>
    public override EWorkflowVisionRange RangeCapability => EWorkflowVisionRange.Region;

    /// <summary>色相下限。</summary>
    [WorkflowProperty("色相最小(°)", "0..360。红 0、黄 60、绿 120、青 180、蓝 240、品红 300；最小大于最大表示跨过 0°。", Category = "颜色范围")]
    public double HueMinimum { get; set; }
    /// <summary>色相上限。</summary>
    [WorkflowProperty("色相最大(°)", "0..360；0..360 表示不限色相（只按饱和度、明度选）。", Category = "颜色范围")]
    public double HueMaximum { get; set; } = 360;
    /// <summary>饱和度下限。</summary>
    [WorkflowProperty("饱和度最小", "0..255，越大颜色越纯；选彩色时一般 ≥ 60，避开灰白。", Category = "颜色范围")]
    public int SaturationMinimum { get; set; } = 60;
    /// <summary>饱和度上限。</summary>
    [WorkflowProperty("饱和度最大", "0..255。", Category = "颜色范围")]
    public int SaturationMaximum { get; set; } = 255;
    /// <summary>明度下限。</summary>
    [WorkflowProperty("明度最小", "0..255，即 max(R,G,B)；暗处颜色不可靠，一般 ≥ 40。", Category = "颜色范围")]
    public int ValueMinimum { get; set; } = 40;
    /// <summary>明度上限。</summary>
    [WorkflowProperty("明度最大", "0..255。", Category = "颜色范围")]
    public int ValueMaximum { get; set; } = 255;

    /// <summary>构造中立范围。</summary>
    internal HsvRange Range() => new(HueMinimum, HueMaximum, SaturationMinimum / 255.0, SaturationMaximum / 255.0, ValueMinimum / 255.0, ValueMaximum / 255.0);

    /// <inheritdoc/>
    public override IReadOnlyList<string> ValidateConfiguration()
    {
        var errors = base.ValidateConfiguration().ToList();
        static bool Degrees(double v) => !double.IsNaN(v) && v >= 0 && v <= 360;
        if (!Degrees(HueMinimum) || !Degrees(HueMaximum)) errors.Add("色相必须在0..360°。");
        if (SaturationMinimum < 0 || SaturationMaximum > 255 || SaturationMinimum > SaturationMaximum) errors.Add("饱和度范围必须在0..255且最小不大于最大。");
        if (ValueMinimum < 0 || ValueMaximum > 255 || ValueMinimum > ValueMaximum) errors.Add("明度范围必须在0..255且最小不大于最大。");
        return errors;
    }
}

/// <summary>执行颜色提取。</summary>
public sealed class ExtractVisionColorNodeHandler : WorkflowSideEffectFreeNodeHandler<ExtractVisionColorNodeModel>
{
    /// <inheritdoc />
    protected override IEnumerable<WorkflowRuntimeCapabilityRequirement> GetRequiredCapabilities(ExtractVisionColorNodeModel node) =>
        new[] { WorkflowRuntimeCapabilityRequirement.Require<IColorExtractor>() };

    /// <inheritdoc/>
    protected override ValueTask<NodeExecutionResult> ExecuteAsync(ExtractVisionColorNodeModel node, IWorkflowNodeExecutionContext context, CancellationToken cancellationToken)
    {
        var frame = context.ResolveInput(node.Frame) ?? throw new InvalidOperationException("输入帧为空。");
        var range = node.ResolveRange(frame, context, cancellationToken); var coordinates = range.Coordinates;
        var hsv = node.Range();
        var result = WorkflowVisionAlgorithmInvocation.Invoke(context, node.Algorithm, "opencv.color-extract",
            (IColorExtractor algorithm) => algorithm.Extract(frame, range.Bounds, hsv, range.Region, cancellationToken), cancellationToken)
            ?? throw new InvalidOperationException("颜色提取返回空结果。");
        result.ValidateFrame(frame);
        if (coordinates is not null) result = result.InCoordinates(coordinates);
        var projection = WorkflowVisionFrameScope.Stage(context, frame, result);
        return Polyfill.FromResult(NodeExecutionResult.Continue(output: result, projection: projection));
    }
}

/// <summary>颜色通道：把彩色图的一个通道（R/G/B/色相/饱和度/明度）取成灰度新帧，让灰度工具在对比度最好的通道上工作。</summary>
[WorkflowNode("Vision.ColorChannel", DisplayName = "颜色通道", Category = WorkflowVisionCategories.Processing, OutputType = typeof(ImageFrame), Icon = "color")]
[WorkflowOutputPorts(WorkflowPorts.Success, FailurePort = true)]
public sealed class ColorChannelVisionNodeModel : AnalyzeVisionFrameNodeModel, IWorkflowVisionAlgorithmNode
{
    /// <summary>实现选择。</summary>
    [Browsable(false)]
    public VisionAlgorithmSelection Algorithm { get; set; } = new() { ImplementationId = "opencv.color-channel" };
    /// <inheritdoc/>
    public IReadOnlyList<WorkflowVisionAlgorithmSlot> GetAlgorithmSlots() => new[] { new WorkflowVisionAlgorithmSlot("algorithm", typeof(IColorChannelExtractor), Algorithm) };
    /// <inheritdoc/>
    public override string NodeType => "Vision.ColorChannel";

    /// <summary>通道。</summary>
    [WorkflowProperty("通道", "红/绿/蓝：原始通道；色相：0..255 对应 0..360°；饱和度：颜色纯度；明度：max(R,G,B)。", Category = "通道")]
    public EColorChannel Channel { get; set; } = EColorChannel.Red;

    /// <inheritdoc/>
    public override IReadOnlyList<string> ValidateConfiguration()
    {
        var errors = base.ValidateConfiguration().ToList();
        if (!FullImage) errors.Add("颜色通道作用于整图，不接受矩形范围。");
        if (!Enum.IsDefined(typeof(EColorChannel), Channel)) errors.Add("通道无效。");
        return errors;
    }
}

/// <summary>执行颜色通道提取。</summary>
public sealed class ColorChannelVisionNodeHandler : WorkflowSideEffectFreeNodeHandler<ColorChannelVisionNodeModel>
{
    /// <inheritdoc />
    protected override IEnumerable<WorkflowRuntimeCapabilityRequirement> GetRequiredCapabilities(ColorChannelVisionNodeModel node) =>
        new[] { WorkflowRuntimeCapabilityRequirement.Require<IColorChannelExtractor>(), WorkflowRuntimeCapabilityRequirement.Require<IWorkflowVisionFrameScope>() };

    /// <inheritdoc/>
    protected override ValueTask<NodeExecutionResult> ExecuteAsync(ColorChannelVisionNodeModel node, IWorkflowNodeExecutionContext context, CancellationToken cancellationToken)
    {
        var input = context.ResolveInput(node.Frame) ?? throw new InvalidOperationException("输入帧为空。");
        using var pixels = WorkflowVisionAlgorithmInvocation.Invoke(context, node.Algorithm, "opencv.color-channel",
            (IColorChannelExtractor algorithm) => algorithm.Extract(input.Image, node.Channel, cancellationToken), cancellationToken)
            ?? throw new InvalidOperationException("颜色通道返回空图像。");
        return Polyfill.FromResult(VisionImageOutput.Publish(context, pixels, input.SourceId, cancellationToken));
    }
}

/// <summary>
/// 颜色判定：范围内 RGB 均值换算 Lab，与参考颜色比色差，最近且不超过最大色差的参考胜出（OK），否则 NG。
/// 参考颜色应在同一相机、同一光源下从良品取样（可先用“统计RGB颜色”节点读出均值）。
/// </summary>
[WorkflowNode("Vision.JudgeColor", DisplayName = "颜色判定", Category = WorkflowVisionCategories.Inspection, OutputType = typeof(ColorJudgeResult), Icon = "color")]
[WorkflowOutputPorts(WorkflowPorts.Success, FailurePort = true)]
public sealed class JudgeVisionColorNodeModel : AnalyzeVisionFrameNodeModel, IWorkflowVisionAlgorithmNode
{
    /// <summary>颜色统计实现选择。</summary>
    [Browsable(false)]
    public VisionAlgorithmSelection Algorithm { get; set; } = new() { ImplementationId = "opencv.color" };
    /// <inheritdoc/>
    public IReadOnlyList<WorkflowVisionAlgorithmSlot> GetAlgorithmSlots() => new[] { new WorkflowVisionAlgorithmSlot("algorithm", typeof(IColorAnalyzer), Algorithm) };
    /// <inheritdoc/>
    public override string NodeType => "Vision.JudgeColor";
    /// <inheritdoc/>
    public override EWorkflowVisionRange RangeCapability => EWorkflowVisionRange.Region;

    /// <summary>参考颜色。</summary>
    [WorkflowProperty("参考颜色", "格式：名称=R,G,B，多个用分号分隔，如“红=200,40,45;橙=230,140,20”。只写一个就是与标准色比较。", Category = "判定")]
    public string References { get; set; } = string.Empty;
    /// <summary>最大色差。</summary>
    [WorkflowProperty("最大色差", "与最近参考的色差不超过它才合格。ΔE2000 约 1 为刚能察觉，2..5 为常用工业公差。", Category = "判定")]
    public double MaximumDeltaE { get; set; } = 5;
    /// <summary>色差公式。</summary>
    [WorkflowProperty("色差公式", "ΔE2000 接近人眼感受（推荐）；ΔE76 为 Lab 直线距离。", Category = "判定")]
    public EColorDifference Metric { get; set; }

    /// <summary>解析参考颜色；格式错误时给出错误文字。</summary>
    internal IReadOnlyList<ColorReference> ParseReferences(out string? error)
    {
        error = null;
        var result = new List<ColorReference>();
        foreach (var entry in (References ?? string.Empty).Split(new[] { ';', '；' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var text = entry.Trim();
            if (text.Length == 0) continue;
            int eq = text.IndexOf('=');
            var name = eq > 0 ? text.Substring(0, eq).Trim() : string.Empty;
            var parts = eq > 0 ? text.Substring(eq + 1).Split(new[] { ',', '，' }) : Array.Empty<string>();
            var rgb = new double[3];
            bool ok = name.Length > 0 && parts.Length == 3;
            for (int i = 0; ok && i < 3; i++)
                ok = double.TryParse(parts[i].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out rgb[i]) && rgb[i] >= 0 && rgb[i] <= 255;
            if (!ok) { error = $"参考颜色“{text}”格式应为 名称=R,G,B（0..255）。"; return Array.Empty<ColorReference>(); }
            if (result.Any(r => r.Name == name)) { error = $"参考颜色名称“{name}”重复。"; return Array.Empty<ColorReference>(); }
            result.Add(ColorReference.FromRgb(name, rgb[0], rgb[1], rgb[2]));
        }
        if (result.Count == 0) error = "至少需要一个参考颜色。";
        return result;
    }

    /// <inheritdoc/>
    public override IReadOnlyList<string> ValidateConfiguration()
    {
        var errors = base.ValidateConfiguration().ToList();
        ParseReferences(out var error);
        if (error is not null) errors.Add(error);
        if (double.IsNaN(MaximumDeltaE) || MaximumDeltaE <= 0 || MaximumDeltaE > 100) errors.Add("最大色差必须在0..100之间且大于0。");
        if (!Enum.IsDefined(typeof(EColorDifference), Metric)) errors.Add("色差公式无效。");
        return errors;
    }
}

/// <summary>执行颜色判定。</summary>
public sealed class JudgeVisionColorNodeHandler : WorkflowSideEffectFreeNodeHandler<JudgeVisionColorNodeModel>
{
    /// <inheritdoc />
    protected override IEnumerable<WorkflowRuntimeCapabilityRequirement> GetRequiredCapabilities(JudgeVisionColorNodeModel node) =>
        new[] { WorkflowRuntimeCapabilityRequirement.Require<IColorAnalyzer>() };

    /// <inheritdoc/>
    protected override ValueTask<NodeExecutionResult> ExecuteAsync(JudgeVisionColorNodeModel node, IWorkflowNodeExecutionContext context, CancellationToken cancellationToken)
    {
        var frame = context.ResolveInput(node.Frame) ?? throw new InvalidOperationException("输入帧为空。");
        var references = node.ParseReferences(out var error);
        if (error is not null) throw new InvalidOperationException(error);
        var range = node.ResolveRange(frame, context, cancellationToken);
        var measured = WorkflowVisionAlgorithmInvocation.Invoke(context, node.Algorithm, "opencv.color",
            (IColorAnalyzer algorithm) => algorithm.Analyze(frame, range.Bounds, cancellationToken, range.Region), cancellationToken)
            ?? throw new InvalidOperationException("颜色统计返回空结果。");
        var result = ColorJudge.Judge(measured, references, node.MaximumDeltaE, node.Metric, range.ToRegion(cancellationToken));
        return Polyfill.FromResult(NodeExecutionResult.Continue(output: result, projection: WorkflowVisionFrameScope.Stage(context, frame, result)));
    }
}
