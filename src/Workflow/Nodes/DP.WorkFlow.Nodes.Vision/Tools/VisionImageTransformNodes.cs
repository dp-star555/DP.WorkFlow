using System.ComponentModel;
using DP.Vision;
using DP.Vision.Algorithms;

namespace DP.WorkFlow;

/// <summary>图像几何变换方式。</summary>
public enum EVisionImageTransformMode
{
    /// <summary>以中心和方向截取并摆正一块区域（方向为 0 即普通裁剪）。</summary>
    [Description("摆正/裁剪")]
    Upright,
    /// <summary>整图绕图像中心旋转，尺寸不变。</summary>
    [Description("旋转整图")]
    Rotate,
    /// <summary>整图缩放。</summary>
    [Description("缩放整图")]
    Scale,
    /// <summary>圆环展开成矩形。</summary>
    [Description("极坐标展开")]
    PolarUnwrap
}

/// <summary>
/// 图像几何变换：摆正/裁剪（可绑定模板定位的参考点和角度，把产品转正）、旋转、缩放、极坐标展开（可绑定找圆的圆心）。
/// 输出新图像（新 FrameId），与原图坐标不再一一对应。
/// </summary>
[WorkflowNode("Vision.TransformImage", DisplayName = "图像几何变换", Category = WorkflowVisionCategories.Processing, OutputType = typeof(ImageFrame))]
[WorkflowOutputPorts(WorkflowPorts.Success, FailurePort = true)]
public sealed class TransformVisionImageNodeModel : AnalyzeVisionFrameNodeModel, IWorkflowVisionAlgorithmNode
{
    /// <summary>实现选择。</summary>
    [Browsable(false)]
    public VisionAlgorithmSelection Algorithm { get; set; } = new() { ImplementationId = "opencv.transform" };
    /// <inheritdoc/>
    public IReadOnlyList<WorkflowVisionAlgorithmSlot> GetAlgorithmSlots() => new[] { new WorkflowVisionAlgorithmSlot("algorithm", typeof(IImageTransformer), Algorithm) };
    /// <inheritdoc/>
    public override string NodeType => "Vision.TransformImage";

    /// <summary>变换方式。</summary>
    [WorkflowProperty("变换方式", "摆正/裁剪：以中心和方向截取一块并转正；旋转整图；缩放整图；极坐标展开：圆环展开成矩形（列为角度、行为半径）。", Category = "变换")]
    public EVisionImageTransformMode Mode { get; set; }
    /// <summary>中心X。</summary>
    [WorkflowProperty("中心X", "原图像素；可绑定模板定位的参考点X或找圆的圆心X。", Category = "变换")]
    [WorkflowPropertyVisibleWhen(nameof(Mode), nameof(EVisionImageTransformMode.Upright), nameof(EVisionImageTransformMode.PolarUnwrap))]
    public WorkflowInput<double> CenterX { get; set; } = WorkflowInput<double>.FromLiteral(0);
    /// <summary>中心Y。</summary>
    [WorkflowProperty("中心Y", "原图像素；可绑定模板定位的参考点Y或找圆的圆心Y。", Category = "变换")]
    [WorkflowPropertyVisibleWhen(nameof(Mode), nameof(EVisionImageTransformMode.Upright), nameof(EVisionImageTransformMode.PolarUnwrap))]
    public WorkflowInput<double> CenterY { get; set; } = WorkflowInput<double>.FromLiteral(0);
    /// <summary>角度（度）。</summary>
    [WorkflowProperty("角度(°)", "摆正：原图中目标的方向（顺时针为正），可绑定模板定位的参考方向；旋转整图：图像内容顺时针旋转的角度。", Category = "变换")]
    [WorkflowPropertyVisibleWhen(nameof(Mode), nameof(EVisionImageTransformMode.Upright), nameof(EVisionImageTransformMode.Rotate))]
    public WorkflowInput<double> AngleDegrees { get; set; } = WorkflowInput<double>.FromLiteral(0);
    /// <summary>输出宽。</summary>
    [WorkflowProperty("输出宽度", "摆正/裁剪的截取宽度，或极坐标展开的角度方向取样数。", Category = "变换")]
    [WorkflowPropertyVisibleWhen(nameof(Mode), nameof(EVisionImageTransformMode.Upright), nameof(EVisionImageTransformMode.PolarUnwrap))]
    public int OutputWidth { get; set; } = 256;
    /// <summary>输出高。</summary>
    [WorkflowProperty("输出高度", "摆正/裁剪的截取高度，或极坐标展开的半径方向取样数。", Category = "变换")]
    [WorkflowPropertyVisibleWhen(nameof(Mode), nameof(EVisionImageTransformMode.Upright), nameof(EVisionImageTransformMode.PolarUnwrap))]
    public int OutputHeight { get; set; } = 256;
    /// <summary>放大倍数。</summary>
    [WorkflowProperty("放大倍数", "输出像素/原图像素；1为原尺寸，0.5为缩小一半。", Category = "变换")]
    [WorkflowPropertyVisibleWhen(nameof(Mode), nameof(EVisionImageTransformMode.Upright), nameof(EVisionImageTransformMode.Scale))]
    public double Magnification { get; set; } = 1;
    /// <summary>内半径。</summary>
    [WorkflowProperty("内半径", "原图像素，≥0。", Category = "变换")]
    [WorkflowPropertyVisibleWhen(nameof(Mode), nameof(EVisionImageTransformMode.PolarUnwrap))]
    public WorkflowInput<double> InnerRadius { get; set; } = WorkflowInput<double>.FromLiteral(0);
    /// <summary>外半径。</summary>
    [WorkflowProperty("外半径", "原图像素，大于内半径；可绑定找圆的半径。", Category = "变换")]
    [WorkflowPropertyVisibleWhen(nameof(Mode), nameof(EVisionImageTransformMode.PolarUnwrap))]
    public WorkflowInput<double> OuterRadius { get; set; } = WorkflowInput<double>.FromLiteral(100);
    /// <summary>起始角。</summary>
    [WorkflowProperty("起始角(°)", "0°指向右，顺时针为正。", Category = "变换")]
    [WorkflowPropertyVisibleWhen(nameof(Mode), nameof(EVisionImageTransformMode.PolarUnwrap))]
    public double StartAngleDegrees { get; set; }
    /// <summary>角度范围。</summary>
    [WorkflowProperty("角度范围(°)", "(0, 360]，从起始角顺时针展开。", Category = "变换")]
    [WorkflowPropertyVisibleWhen(nameof(Mode), nameof(EVisionImageTransformMode.PolarUnwrap))]
    public double AngleExtentDegrees { get; set; } = 360;
    /// <summary>插值。</summary>
    [WorkflowProperty("插值", "双线性更平滑；最近邻不产生新灰度值。", Category = "变换")]
    public EImageInterpolation Interpolation { get; set; } = EImageInterpolation.Bilinear;
    /// <summary>图外填充。</summary>
    [WorkflowProperty("图外填充灰度", "采样点落在原图外时的灰度，0..255。", Category = "变换")]
    public int Border { get; set; }

    /// <inheritdoc/>
    public override IReadOnlyList<string> ValidateConfiguration()
    {
        var errors = base.ValidateConfiguration().ToList();
        if (!FullImage) errors.Add("几何变换作用于整图，不接受矩形范围。");
        if (Border < 0 || Border > 255) errors.Add("图外填充灰度必须为0..255。");
        if (Mode is EVisionImageTransformMode.Upright or EVisionImageTransformMode.PolarUnwrap && (OutputWidth < 1 || OutputHeight < 1 || OutputWidth > 16384 || OutputHeight > 16384))
            errors.Add("输出尺寸必须为1..16384。");
        if (Mode is EVisionImageTransformMode.Upright or EVisionImageTransformMode.Scale && (double.IsNaN(Magnification) || Magnification < .01 || Magnification > 100))
            errors.Add("放大倍数必须为0.01..100。");
        if (Mode == EVisionImageTransformMode.PolarUnwrap && (AngleExtentDegrees <= 0 || AngleExtentDegrees > 360)) errors.Add("角度范围必须在(0, 360]。");
        return errors;
    }
}

/// <summary>执行图像几何变换。</summary>
public sealed class TransformVisionImageNodeHandler : WorkflowSideEffectFreeNodeHandler<TransformVisionImageNodeModel>
{
    /// <inheritdoc />
    protected override IEnumerable<WorkflowRuntimeCapabilityRequirement> GetRequiredCapabilities(TransformVisionImageNodeModel node) =>
        new[] { WorkflowRuntimeCapabilityRequirement.Require<IImageTransformer>(), WorkflowRuntimeCapabilityRequirement.Require<IWorkflowVisionFrameScope>() };

    /// <inheritdoc/>
    protected override ValueTask<NodeExecutionResult> ExecuteAsync(TransformVisionImageNodeModel node, IWorkflowNodeExecutionContext context, CancellationToken cancellationToken)
    {
        var input = context.ResolveInput(node.Frame) ?? throw new InvalidOperationException("输入帧为空。");
        var info = input.Image.Info;
        double Value(WorkflowInput<double> v, string name)
        {
            double value = context.ResolveInput(v);
            if (double.IsNaN(value) || double.IsInfinity(value)) throw new InvalidOperationException($"{name}不是有限数。");
            return value;
        }
        const double degree = Math.PI / 180;
        byte border = (byte)Math.Max(0, Math.Min(255, node.Border));
        using var pixels = WorkflowVisionAlgorithmInvocation.Invoke(context, node.Algorithm, "opencv.transform", (IImageTransformer algorithm) =>
        {
            switch (node.Mode)
            {
                case EVisionImageTransformMode.Upright:
                    return algorithm.Affine(input.Image, ImageAffineTransform.Upright(new PointD(Value(node.CenterX, "中心X"), Value(node.CenterY, "中心Y")),
                        Value(node.AngleDegrees, "角度") * degree, node.OutputWidth, node.OutputHeight, 1 / node.Magnification),
                        node.OutputWidth, node.OutputHeight, node.Interpolation, border, cancellationToken);
                case EVisionImageTransformMode.Rotate:
                    return algorithm.Affine(input.Image, ImageAffineTransform.Upright(new PointD(info.Width / 2d, info.Height / 2d), -Value(node.AngleDegrees, "角度") * degree, info.Width, info.Height),
                        info.Width, info.Height, node.Interpolation, border, cancellationToken);
                case EVisionImageTransformMode.Scale:
                {
                    int width = Math.Max(1, (int)Math.Round(info.Width * node.Magnification)), height = Math.Max(1, (int)Math.Round(info.Height * node.Magnification));
                    return algorithm.Affine(input.Image, new ImageAffineTransform((double)info.Width / width, 0, 0, 0, (double)info.Height / height, 0), width, height, node.Interpolation, border, cancellationToken);
                }
                default:
                    return algorithm.PolarUnwrap(input.Image, new ImagePolarUnwrapOptions(Value(node.CenterX, "中心X"), Value(node.CenterY, "中心Y"),
                        Value(node.InnerRadius, "内半径"), Value(node.OuterRadius, "外半径"), node.StartAngleDegrees * degree, node.AngleExtentDegrees * degree,
                        node.OutputWidth, node.OutputHeight, node.Interpolation, border), cancellationToken);
            }
        }, cancellationToken) ?? throw new InvalidOperationException("几何变换返回空图像。");
        // 几何变换后原相机的标定不再适用：不沿用拍摄来源。
        using var frame = new ImageFrame(Guid.NewGuid().ToString("N"), pixels, string.Empty);
        cancellationToken.ThrowIfCancellationRequested();
        var output = context.GetRequiredCapability<IWorkflowVisionFrameScope>().Retain(frame);
        return Polyfill.FromResult(NodeExecutionResult.Continue(output: output, projection: WorkflowVisionFrameScope.StageOutput(context, output)));
    }
}

/// <summary>两幅同尺寸灰度图逐像素运算：相加、相减、差的绝对值、相乘、取小、取大，结果 = 运算值×比例+偏置（饱和到0..255）。</summary>
[WorkflowNode("Vision.CombineImages", DisplayName = "图像运算", Category = WorkflowVisionCategories.Processing, OutputType = typeof(ImageFrame))]
[WorkflowOutputPorts(WorkflowPorts.Success, FailurePort = true)]
public sealed class CombineVisionImagesNodeModel : AnalyzeVisionFrameNodeModel, IWorkflowVisionAlgorithmNode
{
    /// <summary>实现选择。</summary>
    [Browsable(false)]
    public VisionAlgorithmSelection Algorithm { get; set; } = new() { ImplementationId = "opencv.arithmetic" };
    /// <inheritdoc/>
    public IReadOnlyList<WorkflowVisionAlgorithmSlot> GetAlgorithmSlots() => new[] { new WorkflowVisionAlgorithmSlot("algorithm", typeof(IImageArithmetic), Algorithm) };
    /// <inheritdoc/>
    public override string NodeType => "Vision.CombineImages";
    /// <summary>第二幅图像。</summary>
    [WorkflowProperty("图像B", "与输入图像同尺寸的8位灰度图绑定；输入图像为A。", Category = "输入")]
    public WorkflowInput<ImageFrame> FrameB { get; set; } = WorkflowInput<ImageFrame>.FromLiteral(null);
    /// <summary>运算。</summary>
    [WorkflowProperty("运算", "相减常配偏置128保留负差；相乘常配比例1/255。", Category = "运算")]
    public EImageArithmetic Operation { get; set; } = EImageArithmetic.AbsoluteDifference;
    /// <summary>比例。</summary>
    [WorkflowProperty("比例", "运算结果乘以该比例。", Category = "运算")]
    public double Scale { get; set; } = 1;
    /// <summary>偏置。</summary>
    [WorkflowProperty("偏置", "乘比例后加上，再饱和到0..255。", Category = "运算")]
    public double Offset { get; set; }

    /// <inheritdoc/>
    public override IReadOnlyList<string> ValidateConfiguration()
    {
        var errors = base.ValidateConfiguration().ToList();
        if (!FullImage) errors.Add("图像运算作用于整图，不接受矩形范围。");
        if (FrameB is not { Source: WorkflowValueSource.Binding, Binding: not null, LiteralValue: null }) errors.Add("图像B必须为绑定。");
        if (double.IsNaN(Scale) || double.IsInfinity(Scale) || double.IsNaN(Offset) || double.IsInfinity(Offset)) errors.Add("比例和偏置必须为有限数。");
        return errors;
    }
}

/// <summary>执行图像运算。</summary>
public sealed class CombineVisionImagesNodeHandler : WorkflowSideEffectFreeNodeHandler<CombineVisionImagesNodeModel>
{
    /// <inheritdoc />
    protected override IEnumerable<WorkflowRuntimeCapabilityRequirement> GetRequiredCapabilities(CombineVisionImagesNodeModel node) =>
        new[] { WorkflowRuntimeCapabilityRequirement.Require<IImageArithmetic>(), WorkflowRuntimeCapabilityRequirement.Require<IWorkflowVisionFrameScope>() };

    /// <inheritdoc/>
    protected override ValueTask<NodeExecutionResult> ExecuteAsync(CombineVisionImagesNodeModel node, IWorkflowNodeExecutionContext context, CancellationToken cancellationToken)
    {
        var a = context.ResolveInput(node.Frame) ?? throw new InvalidOperationException("输入帧为空。");
        var b = context.ResolveInput(node.FrameB) ?? throw new InvalidOperationException("图像B为空。");
        using var pixels = WorkflowVisionAlgorithmInvocation.Invoke(context, node.Algorithm, "opencv.arithmetic",
            (IImageArithmetic algorithm) => algorithm.Combine(a.Image, b.Image, node.Operation, node.Scale, node.Offset, cancellationToken), cancellationToken)
            ?? throw new InvalidOperationException("图像运算返回空图像。");
        using var frame = new ImageFrame(Guid.NewGuid().ToString("N"), pixels, a.SourceId == b.SourceId ? a.SourceId : string.Empty);
        cancellationToken.ThrowIfCancellationRequested();
        var output = context.GetRequiredCapability<IWorkflowVisionFrameScope>().Retain(frame);
        return Polyfill.FromResult(NodeExecutionResult.Continue(output: output, projection: WorkflowVisionFrameScope.StageOutput(context, output)));
    }
}
