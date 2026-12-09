using System.ComponentModel;
using DP.Vision;
using DP.Vision.Algorithms;

namespace DP.WorkFlow;

/// <summary>一维码最低合格等级。</summary>
public enum EWorkflowBarcodeGrade
{
    /// <summary>D 及以上。</summary>
    [Description("D")]
    D = 1,
    /// <summary>C 及以上。</summary>
    [Description("C")]
    C = 2,
    /// <summary>B 及以上。</summary>
    [Description("B")]
    B = 3,
    /// <summary>A。</summary>
    [Description("A")]
    A = 4
}

/// <summary>
/// 一维码等级：框选一个一维码，按 ISO/IEC 15416 给出总等级与各参数，并按最低等级（及可选期望内容）给出“合格”。
/// 以灰度代替经过标定的反射率，属相对等级；换光源、相机后须重新确认合格线。
/// </summary>
[WorkflowNode("Vision.GradeBarcode", DisplayName = "一维码等级", Category = WorkflowVisionCategories.Inspection, OutputType = typeof(WorkflowVisionBarcodeGradeFact), Icon = "barcode")]
[WorkflowOutputPorts(WorkflowPorts.Success, FailurePort = true)]
public sealed class GradeVisionBarcodeNodeModel : AnalyzeVisionFrameNodeModel, IWorkflowVisionAlgorithmNode
{
    /// <summary>实现选择。</summary>
    [Browsable(false)]
    public VisionAlgorithmSelection Algorithm { get; set; } = new() { ImplementationId = "opencv.barcode-grade" };
    /// <inheritdoc/>
    public IReadOnlyList<WorkflowVisionAlgorithmSlot> GetAlgorithmSlots() => new[] { new WorkflowVisionAlgorithmSlot("grader", typeof(ILinearBarcodeGrader), Algorithm) };
    /// <inheritdoc/>
    public override string NodeType => "Vision.GradeBarcode";
    /// <inheritdoc/>
    public override EWorkflowVisionRange RangeCapability => EWorkflowVisionRange.Region;

    /// <summary>最低合格等级。</summary>
    [WorkflowProperty("最低等级", "总等级不低于它才合格（A≥3.5，B≥2.5，C≥1.5，D≥0.5）。", Category = "判定")]
    public EWorkflowBarcodeGrade MinimumGrade { get; set; } = EWorkflowBarcodeGrade.C;
    /// <summary>期望内容。</summary>
    [WorkflowProperty("期望内容", "非空时码内容必须完全相同才合格；留空不比较内容。", Category = "判定")]
    public string ExpectedText { get; set; } = string.Empty;

    /// <inheritdoc/>
    public override IReadOnlyList<string> ValidateConfiguration()
    {
        var errors = base.ValidateConfiguration().ToList();
        if (!Enum.IsDefined(typeof(EWorkflowBarcodeGrade), MinimumGrade)) errors.Add("最低等级无效。");
        if (ExpectedText is null) errors.Add("期望内容不能为空引用。");
        return errors;
    }
}

/// <summary>一维码等级事实：引擎原始等级结果 + 节点判定。读不到或多码时“合格”为假，不抛异常。</summary>
public sealed class WorkflowVisionBarcodeGradeFact : IWorkflowVisionFrameFact, IVisionDisplayFact
{
    /// <summary>包装等级结果并判定。</summary>
    public WorkflowVisionBarcodeGradeFact(string frameId, LinearBarcodeGradeResult grade, EWorkflowBarcodeGrade minimum, string expectedText)
    {
        FrameId = frameId; Grade = grade;
        bool decoded = grade.Status == EAlgorithmStatus.Completed;
        TextMatched = decoded && (expectedText.Length == 0 || string.Equals(grade.Symbol!.Text, expectedText, StringComparison.Ordinal));
        Passed = decoded && grade.OverallGrade >= (int)minimum - .5 && TextMatched;
        Minimum = minimum;
    }

    /// <inheritdoc/>
    [DisplayName("图像标识")]
    public string FrameId { get; }
    /// <summary>引擎等级结果（含各参数）。</summary>
    [DisplayName("等级结果")]
    public LinearBarcodeGradeResult Grade { get; }
    /// <summary>码内容；未分级时为空字符串。</summary>
    [DisplayName("内容")]
    public string Text => Grade.Symbol?.Text ?? string.Empty;
    /// <summary>码制；未分级时为空字符串。</summary>
    [DisplayName("码制")]
    public string Format => Grade.Symbol?.Format ?? string.Empty;
    /// <summary>总等级字母。</summary>
    [DisplayName("等级")]
    public string Letter => Grade.Status == EAlgorithmStatus.Completed ? Grade.OverallLetter : "-";
    /// <summary>总等级 0..4。</summary>
    [DisplayName("等级分")]
    public double Score => Grade.OverallGrade;
    /// <summary>各参数，“名称 值 (等级)”。</summary>
    [DisplayName("参数")]
    public IReadOnlyList<string> Parameters => Grade.Parameters.Select(p => p.ToString()).ToArray();
    /// <summary>内容是否符合期望（未设置期望时读到即符合）。</summary>
    [DisplayName("内容符合")]
    public bool TextMatched { get; }
    /// <summary>最低合格等级。</summary>
    [DisplayName("最低等级")]
    public EWorkflowBarcodeGrade Minimum { get; }
    /// <summary>读到唯一的码、等级不低于最低等级且内容符合。</summary>
    [DisplayName("合格")]
    public bool Passed { get; }
    /// <inheritdoc/>
    [DisplayName("摘要")]
    public string Summary => Grade.Status != EAlgorithmStatus.Completed ? Grade.Summary
        : $"{Grade.Summary}，{(Passed ? "合格" : TextMatched ? $"低于 {Minimum}" : "内容不符")}";
    /// <inheritdoc/>
    [DisplayName("显示项")]
    public IReadOnlyList<VisionDisplayItem> DisplayItems => Grade.DisplayItems.Select(item => item.WithTone(Passed ? EVisionDisplayTone.Ok : EVisionDisplayTone.Ng)).ToArray();
}

/// <summary>执行一维码等级。</summary>
public sealed class GradeVisionBarcodeNodeHandler : WorkflowSideEffectFreeNodeHandler<GradeVisionBarcodeNodeModel>
{
    /// <inheritdoc />
    protected override IEnumerable<WorkflowRuntimeCapabilityRequirement> GetRequiredCapabilities(GradeVisionBarcodeNodeModel node) =>
        new[] { WorkflowRuntimeCapabilityRequirement.Require<ILinearBarcodeGrader>() };

    /// <inheritdoc/>
    protected override ValueTask<NodeExecutionResult> ExecuteAsync(GradeVisionBarcodeNodeModel node, IWorkflowNodeExecutionContext context, CancellationToken cancellationToken)
    {
        var frame = context.ResolveInput(node.Frame) ?? throw new InvalidOperationException("输入帧为空。");
        var range = node.ResolveRange(frame, context, cancellationToken);
        var grade = range.Region?.AreaPixels == 0 ? new LinearBarcodeGradeResult("not_decoded")
            : WorkflowVisionAlgorithmInvocation.Invoke(context, "grader", node.Algorithm, "opencv.barcode-grade",
                (ILinearBarcodeGrader grader) => grader.Grade(frame.Image, range.Bounds, range.Region, cancellationToken), cancellationToken)
              ?? throw new InvalidOperationException("一维码等级返回空结果。");
        var fact = new WorkflowVisionBarcodeGradeFact(frame.FrameId, grade, node.MinimumGrade, node.ExpectedText);
        return Polyfill.FromResult(NodeExecutionResult.Continue(output: fact, projection: WorkflowVisionFrameScope.Stage(context, frame, fact)));
    }
}
