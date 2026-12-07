using DP.Vision;
using DP.Vision.Algorithms;
using DP.Vision.Tools;

namespace DP.WorkFlow;

/// <summary>显式采样带卡尺（直线或圆弧），参数为原图像素边界坐标。</summary>
[WorkflowNode("Vision.MeasureCaliper", DisplayName = "亚像素采样卡尺", Category = WorkflowVisionCategories.Measurement, OutputType = typeof(VisionCaliperMeasurement), Icon = "caliper")]
[WorkflowOutputPorts(WorkflowPorts.Success, FailurePort = true)]
public sealed class MeasureVisionCaliperNodeModel : AnalyzeVisionFrameNodeModel, IWorkflowVisionAlgorithmNode
{
    /// <inheritdoc/>
    public override bool UsesLocalDistances => true;
    /// <inheritdoc/>
    public override Action? PrepareCoordinateRemap(VisionLocalRemap remap)
    {
        double ratio = remap.Ratio;
        if (Shape == EVisionCaliperShape.Arc)
        {
            // 在原图表达中校验圆弧采样带，避免换算后才发现参数无效。
            var imageCenter = remap.ToImage(CenterX, CenterY);
            _ = new VisionArcCaliperOptions(new PointD(imageCenter.X, imageCenter.Y), Radius * remap.FromScale, StartAngle + (remap.From is null ? 0 : remap.From.RotationRadians * 180 / Math.PI), SweepAngle,
                HalfWidth, MinimumGradient, Polarity, MinimumSeparation * remap.FromScale, BandSampleStep * remap.FromScale);
            var center = remap.Map(CenterX, CenterY);
            double rotation = remap.RotationDeltaDegrees;
            return () =>
            {
                CenterX = center.X; CenterY = center.Y; Radius *= ratio; StartAngle += rotation;
                MinimumSeparation *= ratio; BandSampleStep *= ratio; ScanStep *= ratio; MinimumPairWidth *= ratio; MaximumPairWidth *= ratio;
            };
        }
        // 在原图表达中校验采样带，避免换算后才发现参数无效。
        var imageStart = remap.ToImage(StartX, StartY); var imageEnd = remap.ToImage(EndX, EndY);
        _ = new CaliperOptions(new PointD(imageStart.X, imageStart.Y), new PointD(imageEnd.X, imageEnd.Y), HalfWidth, MinimumGradient,
            Polarity, MinimumSeparation * remap.FromScale, BandSampleStep * remap.FromScale);
        var start = remap.Map(StartX, StartY); var end = remap.Map(EndX, EndY);
        return () =>
        {
            StartX = start.X; StartY = start.Y; EndX = end.X; EndY = end.Y;
            MinimumSeparation *= ratio; BandSampleStep *= ratio; ScanStep *= ratio; MinimumPairWidth *= ratio; MaximumPairWidth *= ratio;
        };
    }

    /// <summary>节点专属实现选择；旧配方缺字段时保持原实现。</summary>
    [System.ComponentModel.Browsable(false)]
    public VisionAlgorithmSelection Algorithm { get; set; } = new() { ImplementationId = "managed.caliper" };

    /// <inheritdoc/>
    public IReadOnlyList<WorkflowVisionAlgorithmSlot> GetAlgorithmSlots() => new[] { new WorkflowVisionAlgorithmSlot("algorithm", typeof(ICaliperMeasurer), Algorithm) };

    /// <inheritdoc/>
    public override string NodeType => "Vision.MeasureCaliper";
    /// <inheritdoc/>
    public override EWorkflowVisionRange RangeCapability => EWorkflowVisionRange.SamplingBand;
    /// <summary>扫描路径形状。</summary>
    [WorkflowProperty("卡尺形状", "单个卡尺：直线卡尺沿起点→终点扫描、垂直方向求平均；圆弧卡尺沿圆弧按起始角→扫描角度扫描、半径方向求平均。找多点拟合直线/圆请用“找线”“找圆”。", Category = "采样带")]
    public EVisionCaliperShape Shape { get; set; }
    /// <summary>起点X。</summary>
    [WorkflowPropertyVisibleWhen(nameof(Shape), nameof(EVisionCaliperShape.Line))]
    [WorkflowProperty("起点X", "原图像素边界坐标；绑定定位后为所选坐标系的局部单位。", Category = "采样带")]
    public double StartX { get; set; } = .5;
    /// <summary>起点Y。</summary>
    [WorkflowPropertyVisibleWhen(nameof(Shape), nameof(EVisionCaliperShape.Line))]
    [WorkflowProperty("起点Y", "原图像素边界坐标；绑定定位后为所选坐标系的局部单位。", Category = "采样带")]
    public double StartY { get; set; } = 2.5;
    /// <summary>终点X。</summary>
    [WorkflowPropertyVisibleWhen(nameof(Shape), nameof(EVisionCaliperShape.Line))]
    [WorkflowProperty("终点X", "与起点同空间，绑定定位后为局部单位；起终点决定扫描方向。", Category = "采样带")]
    public double EndX { get; set; } = 20.5;
    /// <summary>终点Y。</summary>
    [WorkflowPropertyVisibleWhen(nameof(Shape), nameof(EVisionCaliperShape.Line))]
    [WorkflowProperty("终点Y", "与起点同空间，绑定定位后为局部单位；起终点决定扫描方向。", Category = "采样带")]
    public double EndY { get; set; } = 2.5;
    /// <summary>圆弧圆心X。</summary>
    [WorkflowPropertyVisibleWhen(nameof(Shape), nameof(EVisionCaliperShape.Arc))]
    [WorkflowProperty("圆心X", "原图像素边界坐标；绑定定位后为所选坐标系的局部单位。", Category = "采样带")]
    public double CenterX { get; set; } = 50;
    /// <summary>圆弧圆心Y。</summary>
    [WorkflowPropertyVisibleWhen(nameof(Shape), nameof(EVisionCaliperShape.Arc))]
    [WorkflowProperty("圆心Y", "原图像素边界坐标；绑定定位后为所选坐标系的局部单位。", Category = "采样带")]
    public double CenterY { get; set; } = 50;
    /// <summary>扫描圆弧半径。</summary>
    [WorkflowPropertyVisibleWhen(nameof(Shape), nameof(EVisionCaliperShape.Arc))]
    [WorkflowProperty("半径", "扫描圆弧半径，原图像素；绑定定位后为局部单位。采样带以此为中心沿半径方向展开。", Category = "采样带")]
    public double Radius { get; set; } = 30;
    /// <summary>起始角，度。</summary>
    [WorkflowPropertyVisibleWhen(nameof(Shape), nameof(EVisionCaliperShape.Arc))]
    [WorkflowProperty("起始角", "度，从X轴正向起顺时针（图像Y向下）；绑定定位后相对坐标系X轴。", Category = "采样带", Unit = "°")]
    public double StartAngle { get; set; }
    /// <summary>扫描角度范围，度。</summary>
    [WorkflowPropertyVisibleWhen(nameof(Shape), nameof(EVisionCaliperShape.Arc))]
    [WorkflowProperty("扫描角度", "度，绝对值 (0, 360]；正为顺时针、负为逆时针，决定扫描方向与极性方向。", Category = "采样带", Unit = "°")]
    public double SweepAngle { get; set; } = 90;
    /// <summary>沿扫描方向的剖面采样间隔。</summary>
    [WorkflowProperty("采样间隔", "沿扫描方向（直线为起点→终点，圆弧为起始角→终止角）每隔多少像素取一个剖面点，原图 0.1..10，默认 1；绑定定位后为局部单位。", Category = "采样带", Advanced = true)]
    public double ScanStep { get; set; } = 1;
    /// <summary>垂直采样半宽。</summary>
    [WorkflowProperty("采样半宽", "单侧垂直采样步数0..63（圆弧为半径方向），与垂直采样间隔共同决定实际带宽。", Category = "采样带")]
    public int HalfWidth { get; set; } = 2;
    /// <summary>垂直采样间隔；绑定定位时为局部单位。</summary>
    [WorkflowProperty("垂直采样间隔", "半宽为采样步数；实际半宽=半宽×间隔。随定位尺度转换，原图有效间隔必须在0.1..10。", Category = "采样带", Advanced = true)]
    public double BandSampleStep { get; set; } = 1;
    /// <summary>最小绝对灰度梯度/像素。</summary>
    [WorkflowProperty("最小梯度", "绝对灰度变化/像素。", Category = "边缘")]
    public double MinimumGradient { get; set; } = 5;
    /// <summary>极性。</summary>
    [WorkflowProperty("边缘极性", "均沿扫描方向判断明暗变化（直线为起点到终点，圆弧为起始角到终止角）。", Category = "边缘")]
    public ECaliperPolarity Polarity { get; set; }
    /// <summary>边缘最小间距。</summary>
    [WorkflowProperty("边缘最小间距", "梯度强者优先的非极大抑制；原图像素，绑定定位后为局部单位。", Category = "边缘", Advanced = true)]
    public double MinimumSeparation { get; set; } = 2;
    /// <summary>边缘模式。</summary>
    [WorkflowProperty("边缘模式", "单边缘：输出剖面上的各个边缘；边缘对：把相邻、极性相反的两个边缘配成一对，输出中点与宽度（线宽、缝宽、引脚宽等）。边缘对模式下“边缘极性”指第一个边缘。", Category = "边缘", Advanced = true)]
    public EVisionCaliperEdgeMode EdgeMode { get; set; }
    /// <summary>边缘对最小宽度。</summary>
    [WorkflowPropertyVisibleWhen(nameof(EdgeMode), nameof(EVisionCaliperEdgeMode.Pair))]
    [WorkflowProperty("最小宽度", "边缘对宽度下限（含）；原图像素，绑定定位后为局部单位。", Category = "边缘对")]
    public double MinimumPairWidth { get; set; }
    /// <summary>边缘对最大宽度。</summary>
    [WorkflowPropertyVisibleWhen(nameof(EdgeMode), nameof(EVisionCaliperEdgeMode.Pair))]
    [WorkflowProperty("最大宽度", "边缘对宽度上限（含）；原图像素，绑定定位后为局部单位。", Category = "边缘对")]
    public double MaximumPairWidth { get; set; } = 1000;
    internal CaliperOptions Options(VisionCoordinateSystem? coordinates = null)
    {
        PointD Map(double x, double y)
        {
            var point = new Coordinate2D(x, y);
            if (coordinates is not null) point = coordinates.LocalToImage.Map(point);
            return new PointD(point.X, point.Y);
        }
        double scale = coordinates?.SimilarityScale ?? 1;
        // 边缘对模式需要两种极性的边缘，配对时再按“边缘极性”判断第一个边缘。
        return new CaliperOptions(Map(StartX, StartY), Map(EndX, EndY), HalfWidth, MinimumGradient, EdgeMode == EVisionCaliperEdgeMode.Pair ? ECaliperPolarity.Any : Polarity,
            MinimumSeparation * scale, BandSampleStep * scale);
    }
    internal VisionArcCaliperOptions ArcOptions(VisionCoordinateSystem? coordinates = null)
    {
        var center = new Coordinate2D(CenterX, CenterY);
        if (coordinates is not null) center = coordinates.LocalToImage.Map(center);
        double scale = coordinates?.SimilarityScale ?? 1, rotation = coordinates is null ? 0 : coordinates.RotationRadians * 180 / Math.PI;
        return new VisionArcCaliperOptions(new PointD(center.X, center.Y), Radius * scale, StartAngle + rotation, SweepAngle, HalfWidth,
            MinimumGradient, EdgeMode == EVisionCaliperEdgeMode.Pair ? ECaliperPolarity.Any : Polarity, MinimumSeparation * scale, BandSampleStep * scale,
            ScanStep * scale);
    }
    /// <inheritdoc/>
    public override IReadOnlyList<string> ValidateConfiguration()
    {
        var errors = base.ValidateConfiguration().ToList();
        if (!FullImage) errors.Add("卡尺由起终点和带宽定义，不接受额外矩形范围。");
        if (!Polyfill.IsDefined(Shape)) { errors.Add("未知卡尺形状。"); return errors; }
        try
        {
            if (Shape == EVisionCaliperShape.Arc)
            {
                // 局部单位的尺度要到运行时才知道：这里只校验形状，弧长与原图有效间隔在运行时按坐标系尺度校验。
                if (Coordinates is null) _ = ArcOptions();
                else if (!Polyfill.IsFinite(CenterX) || !Polyfill.IsFinite(CenterY) || !Polyfill.IsFinite(Radius) || Radius <= 0
                    || !Polyfill.IsFinite(StartAngle) || !Polyfill.IsFinite(SweepAngle) || Math.Abs(SweepAngle) < 1e-9 || Math.Abs(SweepAngle) > 360
                    || HalfWidth < 0 || HalfWidth > 63 || !Polyfill.IsFinite(BandSampleStep) || BandSampleStep < .01 || BandSampleStep > 100
                    || Radius - HalfWidth * BandSampleStep < 0)
                    throw new ArgumentException("局部圆弧采样带配置无效。");
                if (Coordinates is not null) _ = new CaliperOptions(new PointD(0, 0), new PointD(4, 0), HalfWidth, MinimumGradient, Polarity, MinimumSeparation);
            }
            else if (Coordinates is null) _ = Options();
            else
            {
                _ = new Coordinate2D(StartX, StartY); _ = new Coordinate2D(EndX, EndY);
                if (Math.Abs(StartX) > 1e9 || Math.Abs(StartY) > 1e9 || Math.Abs(EndX) > 1e9 || Math.Abs(EndY) > 1e9
                    || Math.Sqrt(Math.Pow(EndX - StartX, 2) + Math.Pow(EndY - StartY, 2)) < 1e-9
                    || !Polyfill.IsFinite(BandSampleStep) || BandSampleStep < .01 || BandSampleStep > 100)
                    throw new ArgumentException("局部采样带配置无效。");
                _ = new CaliperOptions(new PointD(0, 0), new PointD(4, 0), HalfWidth, MinimumGradient, Polarity, MinimumSeparation);
            }
            if (Coordinates is null ? ScanStep < .1 || ScanStep > 10 || !Polyfill.IsFinite(ScanStep) : !Polyfill.IsFinite(ScanStep) || ScanStep <= 0)
                throw new ArgumentException("采样间隔须为原图 0.1..10 像素。");
            if (!Polyfill.IsDefined(EdgeMode) || !Polyfill.IsFinite(MinimumPairWidth) || !Polyfill.IsFinite(MaximumPairWidth)
                || MinimumPairWidth < 0 || MaximumPairWidth <= MinimumPairWidth)
                throw new ArgumentException("边缘对宽度范围无效：最小宽度 ≥ 0 且小于最大宽度。");
        }
        catch (ArgumentException ex) { errors.Add(ex.Message); }
        return errors;
    }
}

/// <summary>产生真实采样剖面及梯度峰插值证据。</summary>
public sealed class MeasureVisionCaliperNodeHandler : WorkflowSideEffectFreeNodeHandler<MeasureVisionCaliperNodeModel>
{
    /// <inheritdoc />
    protected override IEnumerable<WorkflowRuntimeCapabilityRequirement> GetRequiredCapabilities(MeasureVisionCaliperNodeModel node) =>
        new[] { WorkflowRuntimeCapabilityRequirement.Require<ICaliperMeasurer>() };

    /// <inheritdoc/>
    protected override ValueTask<NodeExecutionResult> ExecuteAsync(MeasureVisionCaliperNodeModel node, IWorkflowNodeExecutionContext context, CancellationToken cancellationToken)
    {
        var frame = context.ResolveInput(node.Frame) ?? throw new InvalidOperationException("输入帧为空。");
        var coordinates = node.ResolveCoordinates(frame, context);
        double scale = coordinates?.SimilarityScale ?? 1;
        var result = node.Shape == EVisionCaliperShape.Arc
            ? VisionArcCaliper.Measure(frame, node.ArcOptions(coordinates), cancellationToken)
            : VisionLineCaliper.Measure(frame, node.Options(coordinates), node.ScanStep * scale, options => WorkflowVisionAlgorithmInvocation.Invoke(context, node.Algorithm,
                "managed.caliper", (ICaliperMeasurer algorithm) => algorithm.Measure(frame, options, cancellationToken), cancellationToken), cancellationToken);
        result = result.WithEdgeMode(node.EdgeMode, node.Polarity, node.MinimumPairWidth * scale, node.MaximumPairWidth * scale);
        if (coordinates is not null) result = result.InCoordinates(coordinates);
        var projection = WorkflowVisionFrameScope.Stage(context, frame, result);
        return Polyfill.FromResult(NodeExecutionResult.Continue(output: result, projection: projection));
    }
}

/// <summary>聚合同帧多个卡尺证据，以RANSAC和正交TLS拟合直线。</summary>
[WorkflowNode("Vision.FitRobustLine", DisplayName = "鲁棒拟合直线", Category = WorkflowVisionCategories.Measurement, OutputType = typeof(DP.Vision.Algorithms.RobustLineResult), Icon = "line")]
[WorkflowOutputPorts(WorkflowPorts.Success, FailurePort = true)]
public sealed class FitVisionRobustLineNodeModel : AnalyzeVisionFrameNodeModel, IWorkflowVisionAlgorithmNode
{
    /// <inheritdoc/>
    public override bool UsesLocalDistances => true;
    /// <inheritdoc/>
    public override Action? PrepareCoordinateRemap(VisionLocalRemap remap)
    {
        var ratio = remap.Ratio;
        return () => DistanceThreshold *= ratio;
    }

    /// <summary>节点专属实现选择；旧配方缺字段时保持原实现。</summary>
    [System.ComponentModel.Browsable(false)]
    public VisionAlgorithmSelection Algorithm { get; set; } = new() { ImplementationId = "managed.robust-line" };

    /// <inheritdoc/>
    public IReadOnlyList<WorkflowVisionAlgorithmSlot> GetAlgorithmSlots() => new[] { new WorkflowVisionAlgorithmSlot("algorithm", typeof(IRobustLineFitter), Algorithm) };

    /// <inheritdoc/>
    public override string NodeType => "Vision.FitRobustLine";
    /// <inheritdoc/>
    public override EWorkflowVisionRange RangeCapability => EWorkflowVisionRange.GeometryFacts;
    /// <summary>同帧卡尺输出绑定列表，顺序决定点索引。</summary>
    [WorkflowProperty("卡尺证据列表", "同帧卡尺结果绑定；列表顺序决定内点索引。", Category = "输入")]
    public List<WorkflowInput<VisionCaliperMeasurement>> Samples { get; set; } = new();
    /// <summary>内点距离，像素。</summary>
    [WorkflowProperty("内点距离阈值", "正交距离；原图像素，绑定定位后为业务局部单位。", Category = "拟合")]
    public double DistanceThreshold { get; set; } = .5;
    /// <summary>RANSAC预算。</summary>
    [WorkflowProperty("采样迭代预算", "1..1024，总距离评估不超过400万。", Category = "拟合", Advanced = true)]
    public int Iterations { get; set; } = 256;
    /// <summary>最小内点数。</summary>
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

/// <summary>拒绝混帧采样和超过预算的证据，失败不提交输出。</summary>
public sealed class FitVisionRobustLineNodeHandler : WorkflowSideEffectFreeNodeHandler<FitVisionRobustLineNodeModel>
{
    /// <inheritdoc />
    protected override IEnumerable<WorkflowRuntimeCapabilityRequirement> GetRequiredCapabilities(FitVisionRobustLineNodeModel node) =>
        new[] { WorkflowRuntimeCapabilityRequirement.Require<IRobustLineFitter>() };

    /// <inheritdoc/>
    protected override ValueTask<NodeExecutionResult> ExecuteAsync(FitVisionRobustLineNodeModel node, IWorkflowNodeExecutionContext context, CancellationToken cancellationToken)
    {
        var frame = context.ResolveInput(node.Frame) ?? throw new InvalidOperationException("输入帧为空。");
        var coordinates = node.ResolveCoordinates(frame, context);
        var points = new List<PointD>();
        for (var index = 0; index < node.Samples.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            // 集合元素不是节点模型的顶层输入属性，必须用显式动态键，不能伪装成静态输入槽。
            var sample = context.ResolveDynamicInput($"Samples[{index}]", node.Samples[index])
                ?? throw new InvalidOperationException("采样为空。");
            if (sample.FrameId != frame.FrameId) throw new InvalidOperationException("禁止混合不同帧的卡尺证据。");
            foreach (var edge in sample.Edges)
            {
                if (points.Count >= 8192) throw new InvalidOperationException("拟合点预算超限。");
                points.Add(edge.Position);
            }
        }
        var result = WorkflowVisionAlgorithmInvocation.Invoke(context, node.Algorithm, "managed.robust-line",
            (IRobustLineFitter algorithm) => algorithm.Fit(frame.FrameId, points, node.DistanceThreshold * (coordinates?.SimilarityScale ?? 1), node.Iterations, node.MinimumInliers, cancellationToken), cancellationToken);
        if (coordinates is not null) result = result.InCoordinates(coordinates);
        var projection = WorkflowVisionFrameScope.Stage(context, frame, result);
        return Polyfill.FromResult(NodeExecutionResult.Continue(output: result, projection: projection));
    }
}
