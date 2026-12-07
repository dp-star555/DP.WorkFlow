using System.ComponentModel;
using System.Globalization;
using DP.Vision;
using DP.Vision.Algorithms;

namespace DP.WorkFlow;

/// <summary>要映射到世界坐标的输入。</summary>
public enum EVisionWorldMapInput
{
    /// <summary>数值：图像 X、Y 和可选角度（如模板定位的中心和角度）。</summary>
    [Description("数值")]
    Numbers = 0,
    /// <summary>几何节点输出的点。</summary>
    [Description("点")]
    Point = 1,
    /// <summary>几何节点输出的直线（两端点）。</summary>
    [Description("直线")]
    Line = 2,
    /// <summary>本帧坐标系：输出其原点和 +X 方向。</summary>
    [Description("坐标系")]
    CoordinateSystem = 3
}

/// <summary>映射到世界坐标的结果。</summary>
public sealed class VisionWorldMapResult
{
    /// <summary>世界 X（直线为端点 1）。</summary>
    [DisplayName("世界X")] public double X { get; init; }
    /// <summary>世界 Y。</summary>
    [DisplayName("世界Y")] public double Y { get; init; }
    /// <summary>世界方向（度，从 +X 转向 +Y）：数值/坐标系为映射后的方向，直线为端点1→端点2。</summary>
    [DisplayName("世界角度")] public double AngleDegrees { get; init; }
    /// <summary>直线端点 2 的世界 X；其他输入为 0。</summary>
    [DisplayName("端点2世界X")] public double X2 { get; init; }
    /// <summary>直线端点 2 的世界 Y。</summary>
    [DisplayName("端点2世界Y")] public double Y2 { get; init; }
    /// <summary>直线的世界长度；其他输入为 0。</summary>
    [DisplayName("世界长度")] public double Length { get; init; }
    /// <summary>单位。</summary>
    [DisplayName("单位")] public string Unit { get; init; } = string.Empty;
    /// <summary>世界坐标名称。</summary>
    [DisplayName("世界坐标")] public string WorldName { get; init; } = string.Empty;
    /// <summary>输入的图像 X（原图像素）。</summary>
    [DisplayName("图像X")] public double ImageX { get; init; }
    /// <summary>输入的图像 Y。</summary>
    [DisplayName("图像Y")] public double ImageY { get; init; }
    /// <summary>说明。</summary>
    [DisplayName("说明")] public string Summary { get; init; } = string.Empty;
}

/// <summary>
/// 映射到世界坐标：用“标定（像素→世界）”的结果把原图像素坐标（点、直线、坐标系或数值）换成世界/机械坐标。
/// 镜头畸变在点上校正；绑定输入图像时会检查图像尺寸、相机和帧身份，防止用错相机的标定。
/// </summary>
[WorkflowNode("Vision.MapToWorld", DisplayName = "映射到世界坐标", Category = WorkflowVisionCategories.Calibration, OutputType = typeof(VisionWorldMapResult), Icon = "calibration")]
[WorkflowOutputPorts(WorkflowPorts.Success, FailurePort = true)]
public sealed class MapVisionToWorldNodeModel : WorkflowNodeModel, IWorkflowNodeConfigurationValidator
{
    /// <inheritdoc/>
    public override string NodeType => "Vision.MapToWorld";
    /// <summary>标定结果。</summary>
    [WorkflowProperty("标定", "绑定“标定（像素→世界）”的输出。", Category = "标定")]
    public WorkflowInput<VisionCalibration> Calibration { get; set; } = WorkflowInput<VisionCalibration>.FromLiteral(null);
    /// <summary>输入图像（可选，用于检查）。</summary>
    [WorkflowProperty("输入图像", "可选但推荐：绑定后检查图像尺寸、相机身份，以及点/线/坐标系是否来自这张图。", Category = "标定")]
    public WorkflowInput<ImageFrame> Frame { get; set; } = WorkflowInput<ImageFrame>.FromLiteral(null);
    /// <summary>输入类型。</summary>
    [WorkflowProperty("输入类型", "数值：X、Y、角度；点/直线：几何节点输出；坐标系：本帧坐标系的原点和 +X 方向。", Category = "输入")]
    public EVisionWorldMapInput Input { get; set; }
    /// <summary>图像 X。</summary>
    [WorkflowProperty("图像X", "原图像素坐标。", Category = "输入")]
    [WorkflowPropertyVisibleWhen(nameof(Input), nameof(EVisionWorldMapInput.Numbers))]
    public WorkflowInput<double> X { get; set; } = WorkflowInput<double>.FromLiteral(0);
    /// <summary>图像 Y。</summary>
    [WorkflowProperty("图像Y", "原图像素坐标。", Category = "输入")]
    [WorkflowPropertyVisibleWhen(nameof(Input), nameof(EVisionWorldMapInput.Numbers))]
    public WorkflowInput<double> Y { get; set; } = WorkflowInput<double>.FromLiteral(0);
    /// <summary>图像角度（度）。</summary>
    [WorkflowProperty("图像角度", "度，图像中顺时针为正（与模板定位一致）；输出换成世界坐标中的方向。", Category = "输入")]
    [WorkflowPropertyVisibleWhen(nameof(Input), nameof(EVisionWorldMapInput.Numbers))]
    public WorkflowInput<double> Angle { get; set; } = WorkflowInput<double>.FromLiteral(0);
    /// <summary>点。</summary>
    [WorkflowProperty("点", "几何节点输出的点。", Category = "输入")]
    [WorkflowPropertyVisibleWhen(nameof(Input), nameof(EVisionWorldMapInput.Point))]
    public WorkflowInput<VisionPoint> Point { get; set; } = WorkflowInput<VisionPoint>.FromLiteral(null);
    /// <summary>直线。</summary>
    [WorkflowProperty("直线", "几何节点输出的直线。", Category = "输入")]
    [WorkflowPropertyVisibleWhen(nameof(Input), nameof(EVisionWorldMapInput.Line))]
    public WorkflowInput<VisionLine> Line { get; set; } = WorkflowInput<VisionLine>.FromLiteral(null);
    /// <summary>坐标系。</summary>
    [WorkflowProperty("坐标系", "“构建本帧坐标系”的输出。", Category = "输入")]
    [WorkflowPropertyVisibleWhen(nameof(Input), nameof(EVisionWorldMapInput.CoordinateSystem))]
    public WorkflowInput<VisionCoordinateSystemResult> CoordinateSystem { get; set; } = WorkflowInput<VisionCoordinateSystemResult>.FromLiteral(null);

    private static bool Bound<T>(WorkflowInput<T>? input) => input is not null && input.Source == WorkflowValueSource.Binding && input.Binding is not null;

    /// <inheritdoc/>
    public IReadOnlyList<string> ValidateConfiguration()
    {
        var errors = new List<string>();
        if (!Bound(Calibration) || Calibration.LiteralValue is not null) errors.Add("必须绑定标定结果。");
        if (Frame is null || (Frame.Source == WorkflowValueSource.Binding && Frame.Binding is null) || Frame.LiteralValue is not null) errors.Add("输入图像只能绑定。");
        switch (Input)
        {
            case EVisionWorldMapInput.Numbers:
                if (new[] { X, Y, Angle }.Any(i => i is null || i.Validate() is not null)) errors.Add("坐标与角度输入必须有效。");
                break;
            case EVisionWorldMapInput.Point: if (!Bound(Point)) errors.Add("请绑定点。"); break;
            case EVisionWorldMapInput.Line: if (!Bound(Line)) errors.Add("请绑定直线。"); break;
            case EVisionWorldMapInput.CoordinateSystem: if (!Bound(CoordinateSystem)) errors.Add("请绑定坐标系。"); break;
            default: errors.Add("输入类型无效。"); break;
        }
        return errors;
    }
}

/// <summary>执行世界坐标映射。</summary>
public sealed class MapVisionToWorldNodeHandler : WorkflowSideEffectFreeNodeHandler<MapVisionToWorldNodeModel>
{
    /// <inheritdoc/>
    protected override ValueTask<NodeExecutionResult> ExecuteAsync(MapVisionToWorldNodeModel node, IWorkflowNodeExecutionContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var calibration = context.ResolveInput(node.Calibration) ?? throw new InvalidOperationException("标定结果为空。");
        var frame = node.Frame.Source == WorkflowValueSource.Binding ? context.ResolveInput(node.Frame) : null;
        if (frame is not null) calibration.ValidateFrame(frame);
        void SameFrame(string factFrameId)
        {
            if (frame is not null && !string.Equals(frame.FrameId, factFrameId, StringComparison.Ordinal))
                throw new InvalidOperationException("输入几何不是来自绑定的输入图像。");
        }
        VisionWorldMapResult Result(Coordinate2D image, AlignmentPose pose, string what) => new()
        {
            X = pose.Position.X, Y = pose.Position.Y, AngleDegrees = pose.AngleDegrees, Unit = calibration.Unit, WorldName = calibration.WorldName,
            ImageX = image.X, ImageY = image.Y,
            Summary = string.Format(CultureInfo.InvariantCulture, "{0} 原图({1:F3}, {2:F3})px → {3}({4:F4}, {5:F4}){6}，{7:F3}°", what, image.X, image.Y,
                calibration.WorldName, pose.Position.X, pose.Position.Y, calibration.Unit, pose.AngleDegrees)
        };
        VisionWorldMapResult output;
        switch (node.Input)
        {
            case EVisionWorldMapInput.Point:
            {
                var point = context.ResolveInput(node.Point) ?? throw new InvalidOperationException("点为空。");
                SameFrame(point.FrameId);
                var image = new Coordinate2D(point.ImagePosition.X, point.ImagePosition.Y);
                output = Result(image, new AlignmentPose(calibration.Transform(image), 0), "点");
                break;
            }
            case EVisionWorldMapInput.Line:
            {
                var line = context.ResolveInput(node.Line) ?? throw new InvalidOperationException("直线为空。");
                SameFrame(line.FrameId);
                var a = new Coordinate2D(line.A.ImagePosition.X, line.A.ImagePosition.Y);
                var b = new Coordinate2D(line.B.ImagePosition.X, line.B.ImagePosition.Y);
                Coordinate2D wa = calibration.Transform(a), wb = calibration.Transform(b);
                double dx = wb.X - wa.X, dy = wb.Y - wa.Y, length = Math.Sqrt(dx * dx + dy * dy);
                var first = Result(a, new AlignmentPose(wa, Math.Atan2(dy, dx) * 180 / Math.PI), "直线");
                output = new VisionWorldMapResult
                {
                    X = first.X, Y = first.Y, AngleDegrees = first.AngleDegrees, X2 = wb.X, Y2 = wb.Y, Length = length,
                    Unit = first.Unit, WorldName = first.WorldName, ImageX = first.ImageX, ImageY = first.ImageY,
                    Summary = string.Format(CultureInfo.InvariantCulture, "直线 {0}({1:F4}, {2:F4})→({3:F4}, {4:F4})，长 {5:F4}{6}",
                        calibration.WorldName, wa.X, wa.Y, wb.X, wb.Y, length, calibration.Unit)
                };
                break;
            }
            case EVisionWorldMapInput.CoordinateSystem:
            {
                var system = (context.ResolveInput(node.CoordinateSystem) ?? throw new InvalidOperationException("坐标系为空。")).CoordinateSystem;
                SameFrame(system.FrameId);
                if (system.ImageWidth != calibration.ImageWidth || system.ImageHeight != calibration.ImageHeight)
                    throw new InvalidOperationException("坐标系所在图像尺寸与标定图像不同。");
                var m = system.LocalToImage;
                var origin = m.Map(new Coordinate2D(0, 0));
                var axis = m.Map(new Coordinate2D(1, 0));
                var imageAngle = Math.Atan2(axis.Y - origin.Y, axis.X - origin.X) * 180 / Math.PI;
                output = Result(origin, calibration.MapPose(origin, imageAngle), "坐标系原点");
                break;
            }
            default:
            {
                var image = new Coordinate2D(context.ResolveInput(node.X), context.ResolveInput(node.Y));
                output = Result(image, calibration.MapPose(image, context.ResolveInput(node.Angle)), "点");
                break;
            }
        }
        context.Trace("MapToWorld", output.Summary);
        return Polyfill.FromResult(NodeExecutionResult.Continue(output: output));
    }
}
