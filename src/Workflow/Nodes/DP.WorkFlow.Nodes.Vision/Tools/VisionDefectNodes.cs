using System.ComponentModel;
using DP.Vision;
using DP.Vision.Algorithms;

namespace DP.WorkFlow;

/// <summary>缺陷判定节点的缺陷来源。</summary>
public enum EVisionDefectSource
{
    /// <summary>上游“分析/筛选连通域”的结果，每个连通域算一个缺陷。</summary>
    [Description("连通域")]
    Blobs,
    /// <summary>上游检测节点直接给出的缺陷集合。</summary>
    [Description("缺陷集合")]
    Defects
}

/// <summary>缺陷等级表的一行；空的条件（0）表示不限制。</summary>
public sealed class WorkflowVisionDefectGradeRow
{
    /// <summary>等级名。</summary>
    [DisplayName("等级")] public string Name { get; set; } = "";
    /// <summary>只匹配该类别；空为任何类别。</summary>
    [DisplayName("类别")] public string Code { get; set; } = "";
    /// <summary>最小面积（像素）。</summary>
    [DisplayName("最小面积")] public double MinimumArea { get; set; }
    /// <summary>最小长度（像素）。</summary>
    [DisplayName("最小长度")] public double MinimumLength { get; set; }
    /// <summary>最小宽度（像素）。</summary>
    [DisplayName("最小宽度")] public double MinimumWidth { get; set; }
    /// <summary>最小对比度（灰度）。</summary>
    [DisplayName("最小对比度")] public double MinimumContrast { get; set; }
    /// <summary>最小异常分数。</summary>
    [DisplayName("最小分数")] public double MinimumScore { get; set; }
    /// <summary>允许个数，超过即不合格。</summary>
    [DisplayName("允许个数")] public int AllowedCount { get; set; }
    /// <summary>允许总面积，负数不限。</summary>
    [DisplayName("允许总面积")] public double AllowedTotalArea { get; set; } = -1;

    internal VisionDefectGrade ToGrade() => new(Name, Code, MinimumArea, MinimumLength, MinimumWidth, MinimumContrast, MinimumScore, AllowedCount, AllowedTotalArea);
}

/// <summary>
/// 把上游检测结果转换为统一缺陷，按等级表分级判定，合格走 OK、不合格或无法判定走 NG。
/// 判定规则与引擎无关；来源检测（连通域、后续的动态阈值/标准样比对/异常检测）各自选择 OpenCV 或 HALCON 实现。
/// </summary>
[WorkflowNode("Vision.JudgeDefects", DisplayName = "缺陷判定", Category = WorkflowVisionCategories.Inspection, OutputType = typeof(VisionDefectJudgement), Icon = "blobs")]
[WorkflowOutputPorts(VisionDefectPorts.Ok, VisionDefectPorts.Ng, FailurePort = true)]
public sealed class JudgeVisionDefectsNodeModel : AnalyzeVisionFrameNodeModel
{
    /// <inheritdoc/>
    public override string NodeType => "Vision.JudgeDefects";
    /// <summary>缺陷来源。</summary>
    [WorkflowProperty("缺陷来源", "连通域：每个连通域算一个缺陷；缺陷集合：上游检测节点直接给出的缺陷。", Category = "输入")]
    public EVisionDefectSource Source { get; set; }
    /// <summary>连通域输入。</summary>
    [WorkflowProperty("连通域输入", "上游连通域结果绑定，必须与输入图像同帧。", Category = "输入")]
    [WorkflowPropertyVisibleWhen(nameof(Source), nameof(EVisionDefectSource.Blobs))]
    public WorkflowInput<BlobAnalysisResult> Blobs { get; set; } = WorkflowInput<BlobAnalysisResult>.FromLiteral(null);
    /// <summary>缺陷集合输入。</summary>
    [WorkflowProperty("缺陷输入", "上游缺陷集合绑定，必须与输入图像同帧。", Category = "输入")]
    [WorkflowPropertyVisibleWhen(nameof(Source), nameof(EVisionDefectSource.Defects))]
    public WorkflowInput<VisionDefectSet> Defects { get; set; } = WorkflowInput<VisionDefectSet>.FromLiteral(null);
    /// <summary>连通域转换时的缺陷类别。</summary>
    [WorkflowProperty("缺陷类别", "连通域转换成缺陷时使用的类别名，等级表的“类别”列按它匹配。", Category = "输入")]
    [WorkflowPropertyVisibleWhen(nameof(Source), nameof(EVisionDefectSource.Blobs))]
    public string Code { get; set; } = "缺陷";
    /// <summary>是否测量灰度。</summary>
    [WorkflowProperty("测量对比度", "在输入图像上测量每个连通域的平均灰度和与周围背景的对比度；等级用到“最小对比度”时必须开启。", Category = "输入")]
    [WorkflowPropertyVisibleWhen(nameof(Source), nameof(EVisionDefectSource.Blobs))]
    public bool MeasureContrast { get; set; } = true;
    /// <summary>背景环宽。</summary>
    [WorkflowProperty("背景环宽", "1..64像素：缺陷外接框向外扩这么多像素（去掉缺陷本身）作为背景。", Category = "输入")]
    [WorkflowPropertyVisibleWhen(nameof(Source), nameof(EVisionDefectSource.Blobs))]
    public int Ring { get; set; } = 3;
    /// <summary>等级表。</summary>
    [WorkflowProperty("等级表", "每行一个等级，严重的放前面；缺陷归入第一个满足全部条件的等级（0表示不限制），都不满足的可忽略。某等级个数超过“允许个数”或总面积超过“允许总面积”（负数不限）即不合格。", Category = "判定")]
    public List<WorkflowVisionDefectGradeRow> Grades { get; set; } = new() { new WorkflowVisionDefectGradeRow { Name = "缺陷" } };

    internal IReadOnlyList<VisionDefectGrade> BuildGrades() => (Grades ?? new()).Where(g => g is not null).Select(g => g.ToGrade()).ToArray();

    /// <inheritdoc/>
    public override IReadOnlyList<string> ValidateConfiguration()
    {
        var errors = base.ValidateConfiguration().ToList();
        if (!FullImage) errors.Add("缺陷判定作用于上游结果，不接受矩形范围。");
        bool bound = Source == EVisionDefectSource.Blobs
            ? Blobs is { Source: WorkflowValueSource.Binding, Binding: not null, LiteralValue: null }
            : Defects is { Source: WorkflowValueSource.Binding, Binding: not null, LiteralValue: null };
        if (!bound) errors.Add(Source == EVisionDefectSource.Blobs ? "连通域输入必须为绑定。" : "缺陷输入必须为绑定。");
        if (Source == EVisionDefectSource.Blobs && string.IsNullOrWhiteSpace(Code)) errors.Add("缺陷类别不能为空。");
        if (Ring < 1 || Ring > 64) errors.Add("背景环宽必须为1..64。");
        if (Grades is null || Grades.Count == 0) errors.Add("等级表至少需要一行。");
        else if (Source == EVisionDefectSource.Blobs && !MeasureContrast && Grades.Any(g => g?.MinimumContrast > 0))
            errors.Add("等级用到最小对比度，请开启“测量对比度”。");
        try { _ = VisionDefectJudge.Judge(new VisionDefectSet("validate", EAlgorithmStatus.Completed, Array.Empty<VisionDefect>()), BuildGrades()); }
        catch (ArgumentException ex) { errors.Add(ex.Message); }
        return errors;
    }
}

/// <summary>缺陷判定节点的出口。</summary>
public static class VisionDefectPorts
{
    /// <summary>合格。</summary>
    public const string Ok = "OK";
    /// <summary>不合格或无法判定。</summary>
    public const string Ng = "NG";
}

/// <summary>执行缺陷判定；来源未完成时走 NG（不能当成合格），执行错误走失败出口。</summary>
public sealed class JudgeVisionDefectsNodeHandler : WorkflowSideEffectFreeNodeHandler<JudgeVisionDefectsNodeModel>
{
    /// <inheritdoc />
    protected override IEnumerable<WorkflowRuntimeCapabilityRequirement> GetRequiredCapabilities(JudgeVisionDefectsNodeModel node) =>
        Array.Empty<WorkflowRuntimeCapabilityRequirement>();

    /// <inheritdoc/>
    protected override ValueTask<NodeExecutionResult> ExecuteAsync(JudgeVisionDefectsNodeModel node, IWorkflowNodeExecutionContext context, CancellationToken cancellationToken)
    {
        var frame = context.ResolveInput(node.Frame) ?? throw new InvalidOperationException("输入帧为空。");
        VisionDefectSet defects;
        if (node.Source == EVisionDefectSource.Blobs)
        {
            var blobs = context.ResolveInput(node.Blobs) ?? throw new InvalidOperationException("连通域输入为空。");
            if (blobs.FrameId != frame.FrameId) throw new InvalidOperationException("连通域与输入图像不是同一帧。");
            defects = VisionDefectSet.FromBlobs(blobs, node.Code, node.MeasureContrast ? frame.Image : null, node.Ring, cancellationToken);
        }
        else
        {
            defects = context.ResolveInput(node.Defects) ?? throw new InvalidOperationException("缺陷输入为空。");
            if (defects.FrameId != frame.FrameId) throw new InvalidOperationException("缺陷集合与输入图像不是同一帧。");
        }
        var judgement = VisionDefectJudge.Judge(defects, node.BuildGrades());
        var projection = WorkflowVisionFrameScope.Stage(context, frame, judgement);
        return Polyfill.FromResult(NodeExecutionResult.Continue(judgement.Passed ? VisionDefectPorts.Ok : VisionDefectPorts.Ng, judgement, projection));
    }
}
