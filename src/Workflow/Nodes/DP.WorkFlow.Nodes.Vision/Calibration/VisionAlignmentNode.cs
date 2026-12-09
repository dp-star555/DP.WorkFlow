using System.ComponentModel;
using DP.Vision.Algorithms;

namespace DP.WorkFlow;

/// <summary>对位特征。</summary>
public enum EVisionAlignmentMode
{
    /// <summary>一个点加方向角（如模板定位的中心和角度）。</summary>
    [Description("单点+角度")]
    PointAngle = 0,
    /// <summary>两个点（如两个 Mark）；位置取中点，方向取点1→点2。</summary>
    [Description("两点")]
    TwoPoints = 1
}

/// <summary>多轴平台的一根驱动轴（机械坐标）。</summary>
public sealed class WorkflowAlignmentAxis
{
    /// <summary>名称（如 U、V、W）。</summary>
    public string Name { get; set; } = string.Empty;
    /// <summary>作用点 X。</summary>
    public double X { get; set; }
    /// <summary>作用点 Y。</summary>
    public double Y { get; set; }
    /// <summary>驱动正方向（度，从 +X 转向 +Y）。</summary>
    public double DirectionDegrees { get; set; }
}

/// <summary>对位计算结果：平台补偿量（机械单位、度）与可选的各轴位移。</summary>
public sealed class VisionAlignmentResult
{
    /// <summary>X 补偿。</summary>
    [DisplayName("X补偿")]
    public double DeltaX { get; init; }
    /// <summary>Y 补偿。</summary>
    [DisplayName("Y补偿")]
    public double DeltaY { get; init; }
    /// <summary>θ 补偿（度，已按“θ轴反向”换成平台方向）。</summary>
    [DisplayName("θ补偿")]
    public double DeltaAngle { get; init; }
    /// <summary>两点距离差（当前 − 目标）；单点为 0。</summary>
    [DisplayName("两点距离差")]
    public double SpanDifference { get; init; }
    /// <summary>各轴位移，与轴配置同序。</summary>
    [DisplayName("各轴位移")]
    public IReadOnlyList<double> AxisMoves { get; init; } = Array.Empty<double>();
    /// <summary>第 1 轴位移（没有配置时为 0）。</summary>
    [DisplayName("轴1位移")]
    public double Axis1 => AxisMoves.Count > 0 ? AxisMoves[0] : 0;
    /// <summary>第 2 轴位移。</summary>
    [DisplayName("轴2位移")]
    public double Axis2 => AxisMoves.Count > 1 ? AxisMoves[1] : 0;
    /// <summary>第 3 轴位移。</summary>
    [DisplayName("轴3位移")]
    public double Axis3 => AxisMoves.Count > 2 ? AxisMoves[2] : 0;
}

/// <summary>
/// 对位计算（XYθ / UVW）：把当前特征和示教的目标特征（都是图像坐标）经标定映射到机械坐标，
/// 求平台绕旋转中心转 dθ 再平移 (dX, dY) 后与目标重合的补偿量；可再换算成 UVW 等多轴平台的各轴位移。
/// 标定需绑定“标定（像素→世界）”或“求解仿射标定”的结果，且已拟合旋转中心。
/// </summary>
[WorkflowNode("Vision.ComputeAlignment", DisplayName = "对位计算", Category = WorkflowVisionCategories.Calibration, OutputType = typeof(VisionAlignmentResult))]
[WorkflowOutputPorts(WorkflowPorts.Success, FailurePort = true)]
public sealed class ComputeVisionAlignmentNodeModel : WorkflowNodeModel, IWorkflowNodeConfigurationValidator
{
    /// <inheritdoc/>
    public override string NodeType => "Vision.ComputeAlignment";
    /// <summary>标定结果绑定。</summary>
    public WorkflowInput<IPlaneTransform> Calibration { get; set; } = WorkflowInput<IPlaneTransform>.FromLiteral(null);
    /// <summary>对位特征。</summary>
    [WorkflowProperty("对位特征", "单点+角度（如模板定位的中心和角度）或两点（如两个Mark）。", Category = "对位")]
    public EVisionAlignmentMode Mode { get; set; }
    /// <summary>当前点1 X。</summary>
    public WorkflowInput<double> X1 { get; set; } = WorkflowInput<double>.FromLiteral(0);
    /// <summary>当前点1 Y。</summary>
    public WorkflowInput<double> Y1 { get; set; } = WorkflowInput<double>.FromLiteral(0);
    /// <summary>当前角度（度，图像中顺时针为正，与模板定位一致）；单点模式使用。</summary>
    public WorkflowInput<double> Angle { get; set; } = WorkflowInput<double>.FromLiteral(0);
    /// <summary>当前点2 X；两点模式使用。</summary>
    public WorkflowInput<double> X2 { get; set; } = WorkflowInput<double>.FromLiteral(0);
    /// <summary>当前点2 Y。</summary>
    public WorkflowInput<double> Y2 { get; set; } = WorkflowInput<double>.FromLiteral(0);
    /// <summary>目标点1 X（示教时的图像坐标）。</summary>
    public WorkflowInput<double> TargetX1 { get; set; } = WorkflowInput<double>.FromLiteral(0);
    /// <summary>目标点1 Y。</summary>
    public WorkflowInput<double> TargetY1 { get; set; } = WorkflowInput<double>.FromLiteral(0);
    /// <summary>目标角度（度）。</summary>
    public WorkflowInput<double> TargetAngle { get; set; } = WorkflowInput<double>.FromLiteral(0);
    /// <summary>目标点2 X。</summary>
    public WorkflowInput<double> TargetX2 { get; set; } = WorkflowInput<double>.FromLiteral(0);
    /// <summary>目标点2 Y。</summary>
    public WorkflowInput<double> TargetY2 { get; set; } = WorkflowInput<double>.FromLiteral(0);
    /// <summary>θ 轴反向。</summary>
    [WorkflowProperty("θ轴反向", "平台θ正方向与机械坐标“从+X转向+Y”相反时勾选，输出的θ补偿取反。", Category = "平台")]
    public bool ReverseAngle { get; set; }
    /// <summary>两点距离差上限。</summary>
    [WorkflowProperty("距离差上限", "两点模式：当前两点距离与目标两点距离之差（机械单位）超过它时报错，0 表示不检查。", Category = "对位")]
    public double MaximumSpanDifference { get; set; }
    /// <summary>多轴平台的轴。</summary>
    [WorkflowProperty("平台轴", "可选：UVW/XXY 等平台各驱动轴的作用点和方向（机械坐标，与旋转中心同一坐标系），输出各轴位移。", Category = "平台")]
    public List<WorkflowAlignmentAxis> Axes { get; set; } = new();

    private IEnumerable<WorkflowInput<double>> Inputs() => new[] { X1, Y1, Angle, X2, Y2, TargetX1, TargetY1, TargetAngle, TargetX2, TargetY2 };

    /// <inheritdoc/>
    public IReadOnlyList<string> ValidateConfiguration()
    {
        var errors = new List<string>();
        if (Calibration is null || Calibration.Source != WorkflowValueSource.Binding || Calibration.Binding is null || Calibration.LiteralValue is not null)
            errors.Add("必须绑定标定结果（需含旋转中心）。");
        if (!Enum.IsDefined(typeof(EVisionAlignmentMode), Mode)) errors.Add("对位特征无效。");
        if (Inputs().Any(i => i is null || i.Validate() is not null)) errors.Add("坐标与角度输入必须有效。");
        if (!Polyfill.IsFinite(MaximumSpanDifference) || MaximumSpanDifference < 0) errors.Add("距离差上限必须≥0。");
        if (Axes is null || Axes.Any(a => a is null || !Polyfill.IsFinite(a.X) || !Polyfill.IsFinite(a.Y) || !Polyfill.IsFinite(a.DirectionDegrees))) errors.Add("平台轴配置无效。");
        return errors;
    }
}

/// <summary>执行对位计算。</summary>
public sealed class ComputeVisionAlignmentNodeHandler : WorkflowSideEffectFreeNodeHandler<ComputeVisionAlignmentNodeModel>
{
    /// <inheritdoc/>
    protected override ValueTask<NodeExecutionResult> ExecuteAsync(ComputeVisionAlignmentNodeModel node, IWorkflowNodeExecutionContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var calibration = context.ResolveInput(node.Calibration) ?? throw new InvalidOperationException("标定结果为空。");
        var center = calibration.RotationCenter ?? throw new InvalidOperationException("标定结果没有旋转中心，请在标定节点中提供旋转轨迹点。");
        Coordinate2D Point(WorkflowInput<double> x, WorkflowInput<double> y) => new(context.ResolveInput(x), context.ResolveInput(y));
        AlignmentCorrection correction;
        if (node.Mode == EVisionAlignmentMode.TwoPoints)
        {
            correction = AlignmentSolver.Solve(
                calibration.Transform(Point(node.X1, node.Y1)), calibration.Transform(Point(node.X2, node.Y2)),
                calibration.Transform(Point(node.TargetX1, node.TargetY1)), calibration.Transform(Point(node.TargetX2, node.TargetY2)), center);
            if (node.MaximumSpanDifference > 0 && Math.Abs(correction.SpanDifference) > node.MaximumSpanDifference)
                throw new InvalidOperationException(FormattableString.Invariant($"两点距离差 {correction.SpanDifference:F4} 超过上限 {node.MaximumSpanDifference:G}。"));
        }
        else
        {
            correction = AlignmentSolver.Solve(
                AlignmentSolver.MapPose(calibration.Transform, Point(node.X1, node.Y1), context.ResolveInput(node.Angle)),
                AlignmentSolver.MapPose(calibration.Transform, Point(node.TargetX1, node.TargetY1), context.ResolveInput(node.TargetAngle)), center);
        }
        var moves = AlignmentSolver.AxisMoves(correction, center, node.Axes.Select(a => new AlignmentAxis(new Coordinate2D(a.X, a.Y), a.DirectionDegrees)).ToArray());
        return Polyfill.FromResult(NodeExecutionResult.Continue(output: new VisionAlignmentResult
        {
            DeltaX = correction.DeltaX, DeltaY = correction.DeltaY, DeltaAngle = node.ReverseAngle ? -correction.DeltaAngleDegrees : correction.DeltaAngleDegrees,
            SpanDifference = correction.SpanDifference, AxisMoves = moves
        }));
    }
}
