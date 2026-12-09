using System.ComponentModel;
using System.Globalization;
using DP.Vision;
using DP.Vision.Algorithms;

namespace DP.WorkFlow;

/// <summary>
/// 在高度图上画 ROI 的三维分析节点。绑定“输入高度图”后，“输入图像”自动跟随为该高度图的伪彩显示图（同帧、同行列），
/// 因此 ROI 编辑、定位跟随、上游区域掩膜、结果叠加都与二维节点完全一致；算子读取高度数据。
/// </summary>
public abstract class AnalyzeVisionHeightMapNodeModel : AnalyzeVisionFrameNodeModel, IWorkflowPointCloudProducerNode
{
    private WorkflowInput<WorkflowHeightMap> _heightMap = WorkflowInput<WorkflowHeightMap>.FromLiteral(null);

    /// <summary>输入高度图；绑定节点根输出时同步把输入图像绑定到它的显示图。</summary>
    [WorkflowProperty("输入高度图", "绑定读取高度图、深度图转高度图、点云转高度图或去倾斜的输出；输入图像会自动改为它的显示图。", Category = "输入")]
    public WorkflowInput<WorkflowHeightMap> HeightMap
    {
        get => _heightMap;
        set
        {
            _heightMap = value ?? WorkflowInput<WorkflowHeightMap>.FromLiteral(null);
            if (_heightMap is { Source: WorkflowValueSource.Binding, Binding: { IsPublicData: false, MemberPath: "$" } binding })
                Frame = WorkflowInput<ImageFrame>.FromBinding(new WorkflowBindingKey(binding.NodeId, nameof(WorkflowHeightMap.Display)));
        }
    }

    /// <inheritdoc/>
    public override EWorkflowVisionRange RangeCapability => EWorkflowVisionRange.Region;

    /// <inheritdoc/>
    public override IReadOnlyList<string> ValidateConfiguration()
    {
        var errors = base.ValidateConfiguration().ToList();
        if (HeightMap is not { Source: WorkflowValueSource.Binding, Binding: not null, LiteralValue: null }) errors.Add("输入高度图必须为绑定。");
        return errors;
    }

    /// <summary>解析高度图并确认与输入图像同帧。</summary>
    internal WorkflowHeightMap ResolveHeightMap(IWorkflowNodeExecutionContext context, ImageFrame frame)
    {
        var map = context.ResolveInput(HeightMap) ?? throw new InvalidOperationException("输入高度图为空。");
        if (!string.Equals(map.FrameId, frame.FrameId, StringComparison.Ordinal))
            throw new InvalidOperationException("输入图像不是该高度图的显示图；请把输入图像绑定到同一高度图节点的“显示图像”。");
        return map;
    }

    /// <summary>可选绑定是否启用。</summary>
    internal static bool IsBound<T>(WorkflowInput<T>? input) => input is { Source: WorkflowValueSource.Binding, Binding: not null };
    /// <summary>可选绑定是否为“绑定或空值”。</summary>
    internal static bool IsBoundOrEmpty<T>(WorkflowInput<T>? input) where T : class =>
        input is { Source: WorkflowValueSource.Binding, Binding: not null, LiteralValue: null } or { Source: WorkflowValueSource.Literal, LiteralValue: null };
}

/// <summary>
/// 基准面拟合：用 ROI 内的高度点拟合平面（RANSAC 找最大平面，再用内点正交最小二乘精修）。
/// 输出给“高度测量”作基准面（测相对高度）或给“去倾斜”；也可直接判平面度与倾角。
/// </summary>
[WorkflowNode("Vision3D.FitPlane", DisplayName = "基准面拟合", Category = WorkflowVision3DCategories.Measurement, OutputType = typeof(WorkflowPlaneFit))]
[WorkflowOutputPorts(WorkflowPorts.Success, FailurePort = true)]
public sealed class FitVisionPlaneNodeModel : AnalyzeVisionHeightMapNodeModel, IWorkflowVisionAlgorithmNode
{
    /// <summary>实现选择。</summary>
    [Browsable(false)]
    public VisionAlgorithmSelection Algorithm { get; set; } = new() { ImplementationId = "managed.3d-plane-fit" };
    /// <inheritdoc/>
    public IReadOnlyList<WorkflowVisionAlgorithmSlot> GetAlgorithmSlots() => new[] { new WorkflowVisionAlgorithmSlot("algorithm", typeof(IPlaneFitter), Algorithm) };
    /// <inheritdoc/>
    public override string NodeType => "Vision3D.FitPlane";

    /// <summary>内点距离。</summary>
    [WorkflowProperty("内点距离", "到平面的垂直距离不超过它的点算内点，与高度同单位；取噪声的 2~3 倍。", Category = "拟合")]
    public double DistanceThreshold { get; set; } = .05;
    /// <summary>采样次数。</summary>
    [WorkflowProperty("采样次数", "RANSAC 次数 1..10000；离群点越多需要越多。", Category = "拟合", Advanced = true)]
    public int Iterations { get; set; } = 200;
    /// <summary>最少内点。</summary>
    [WorkflowProperty("最少内点", "内点少于它时执行失败。", Category = "拟合", Advanced = true)]
    public int MinimumInliers { get; set; } = 100;
    /// <summary>平面度上限。</summary>
    [WorkflowProperty("平面度上限", "内点峰谷值超过它判 NG；0 表示不判。", Category = "判定")]
    public double MaximumFlatness { get; set; }
    /// <summary>倾角上限。</summary>
    [WorkflowProperty("倾角上限(°)", "相对水平面的倾角超过它判 NG；0 表示不判。", Category = "判定")]
    public double MaximumTiltDegrees { get; set; }
    /// <summary>内点比例下限。</summary>
    [WorkflowProperty("内点比例下限(%)", "内点占 ROI 有效点的比例低于它判 NG（ROI 里混入了非平面区域）；0 表示不判。", Category = "判定", Advanced = true)]
    public double MinimumInlierPercent { get; set; }

    /// <summary>拟合参数。</summary>
    public PlaneFitOptions Options() => new() { DistanceThreshold = DistanceThreshold, Iterations = Iterations, MinimumInliers = MinimumInliers };

    /// <summary>按限值判定，返回 NG 原因。</summary>
    public IReadOnlyList<string> Judge(PlaneFitResult fit)
    {
        var reasons = new List<string>();
        if (MaximumFlatness > 0 && fit.Flatness > MaximumFlatness) reasons.Add(string.Format(CultureInfo.InvariantCulture, "平面度 {0:G4} > {1:G4}", fit.Flatness, MaximumFlatness));
        if (MaximumTiltDegrees > 0 && fit.TiltDegrees > MaximumTiltDegrees) reasons.Add(string.Format(CultureInfo.InvariantCulture, "倾角 {0:F3}° > {1:G4}°", fit.TiltDegrees, MaximumTiltDegrees));
        if (MinimumInlierPercent > 0 && fit.InlierRatio * 100 < MinimumInlierPercent) reasons.Add(string.Format(CultureInfo.InvariantCulture, "内点比例 {0:F1}% < {1:G4}%", fit.InlierRatio * 100, MinimumInlierPercent));
        return reasons;
    }

    /// <inheritdoc/>
    public override IReadOnlyList<string> ValidateConfiguration()
    {
        var errors = base.ValidateConfiguration().ToList();
        if (!(DistanceThreshold > 0) || !Polyfill.IsFinite(DistanceThreshold)) errors.Add("内点距离必须为正。");
        if (Iterations < 1 || Iterations > 10000) errors.Add("采样次数必须在1..10000。");
        if (MinimumInliers < 3) errors.Add("最少内点至少为3。");
        if (!(MaximumFlatness >= 0) || !(MaximumTiltDegrees >= 0) || MaximumTiltDegrees > 90 || !(MinimumInlierPercent >= 0) || MinimumInlierPercent > 100
            || !Polyfill.IsFinite(MaximumFlatness)) errors.Add("判定限值无效。");
        return errors;
    }
}

/// <summary>执行基准面拟合。</summary>
public sealed class FitVisionPlaneNodeHandler : WorkflowSideEffectFreeNodeHandler<FitVisionPlaneNodeModel>
{
    /// <inheritdoc />
    protected override IEnumerable<WorkflowRuntimeCapabilityRequirement> GetRequiredCapabilities(FitVisionPlaneNodeModel node) =>
        new[] { WorkflowRuntimeCapabilityRequirement.Require<IPlaneFitter>() };

    /// <inheritdoc/>
    protected override ValueTask<NodeExecutionResult> ExecuteAsync(FitVisionPlaneNodeModel node, IWorkflowNodeExecutionContext context, CancellationToken cancellationToken)
    {
        var frame = context.ResolveInput(node.Frame) ?? throw new InvalidOperationException("输入图像为空。");
        var map = node.ResolveHeightMap(context, frame);
        var range = node.ResolveRange(frame, context, cancellationToken);
        var region = range.ToRegion(cancellationToken);
        // 以高度图原点为局部原点取点拟合再平移回世界坐标：偏移大、间距小时单精度世界坐标会丢精度。
        var fit = WorkflowVisionAlgorithmInvocation.Invoke(context, node.Algorithm, "managed.3d-plane-fit",
            (IPlaneFitter algorithm) => HeightMapRegion.FitPlane(algorithm, map.HeightMap, region, node.Options(), cancellationToken), cancellationToken)
            ?? throw new InvalidOperationException("平面拟合返回空结果。");
        // ROI 只有一行/一列（或点在 XY 上近似共线）时最优平面是竖直面，不能当高度基准，下游测量也会拒绝。
        if (fit.Plane.NormalZ < 1e-3)
            throw new InvalidOperationException(string.Format(CultureInfo.InvariantCulture, "拟合出的平面接近竖直（倾角 {0:F1}°）：ROI 的点在 XY 上近似共线，无法作为基准面，请把 ROI 画成有面积的区域。", fit.TiltDegrees));
        var result = new WorkflowPlaneFit(frame.FrameId, fit, node.Judge(fit));
        var scene = Vision3DScenes.FromHeightMap(map, region, "高亮：ROI", Vision3DScenes.Plane(map.HeightMap, fit.Plane));
        return Polyfill.FromResult(NodeExecutionResult.Continue(output: result, projection: Vision3DScenes.Stage(context, frame, result, scene)));
    }
}

/// <summary>
/// 高度测量：ROI 内的最高/最低/均值/中位数/标准差/平面度/体积。绑定基准面时高度为到基准面的垂直距离（去倾斜）；
/// 绑定“参考测量”时判定值 = 本区域统计量 − 参考区域同一统计量，即段差。判定值超出上下限或有效点太少判 NG。
/// </summary>
[WorkflowNode("Vision3D.MeasureHeight", DisplayName = "高度测量", Category = WorkflowVision3DCategories.Measurement, OutputType = typeof(WorkflowHeightMeasurement))]
[WorkflowOutputPorts(WorkflowPorts.Success, FailurePort = true)]
public sealed class MeasureVisionHeightNodeModel : AnalyzeVisionHeightMapNodeModel, IWorkflowVisionAlgorithmNode
{
    /// <summary>实现选择。</summary>
    [Browsable(false)]
    public VisionAlgorithmSelection Algorithm { get; set; } = new() { ImplementationId = "managed.3d-height-measure" };
    /// <inheritdoc/>
    public IReadOnlyList<WorkflowVisionAlgorithmSlot> GetAlgorithmSlots() => new[] { new WorkflowVisionAlgorithmSlot("algorithm", typeof(IHeightMeasurer), Algorithm) };
    /// <inheritdoc/>
    public override string NodeType => "Vision3D.MeasureHeight";

    /// <summary>基准面。</summary>
    [WorkflowProperty("基准面", "可选：绑定同一高度图上的基准面拟合结果；高度改为到基准面的垂直距离（高于为正）。", Category = "输入")]
    public WorkflowInput<WorkflowPlaneFit> ReferencePlane { get; set; } = WorkflowInput<WorkflowPlaneFit>.FromLiteral(null);
    /// <summary>参考测量。</summary>
    [WorkflowProperty("参考测量", "可选：绑定同一高度图上另一个高度测量；判定值改为两者同一统计量之差（段差）。", Category = "输入")]
    public WorkflowInput<WorkflowHeightMeasurement> ReferenceMeasurement { get; set; } = WorkflowInput<WorkflowHeightMeasurement>.FromLiteral(null);
    /// <summary>判定量。</summary>
    [WorkflowProperty("判定量", "用哪个统计量判定；段差推荐中位数。", Category = "判定")]
    public EHeightStatistic Statistic { get; set; }
    /// <summary>启用上下限。</summary>
    [WorkflowProperty("判定上下限", "开启后判定值超出下限~上限判 NG。", Category = "判定")]
    public bool JudgeLimits { get; set; }
    /// <summary>下限。</summary>
    [WorkflowProperty("下限", "判定值低于它判 NG。", Category = "判定")]
    [WorkflowPropertyVisibleWhen(nameof(JudgeLimits), "True")]
    public double Lower { get; set; }
    /// <summary>上限。</summary>
    [WorkflowProperty("上限", "判定值高于它判 NG。", Category = "判定")]
    [WorkflowPropertyVisibleWhen(nameof(JudgeLimits), "True")]
    public double Upper { get; set; } = 1;
    /// <summary>有效比例下限。</summary>
    [WorkflowProperty("有效比例下限(%)", "ROI 内有效点（有回波）比例低于它判 NG，避免在缺数据的区域上给出结果；0 表示不判。", Category = "判定", Advanced = true)]
    public double MinimumValidPercent { get; set; } = 50;

    /// <summary>判定。</summary>
    public IReadOnlyList<string> Judge(HeightMeasureResult measured, double value)
    {
        var reasons = new List<string>();
        if (measured.ValidCount == 0) reasons.Add("区域内没有有效点");
        else if (MinimumValidPercent > 0 && measured.ValidRatio * 100 < MinimumValidPercent)
            reasons.Add(string.Format(CultureInfo.InvariantCulture, "有效比例 {0:F1}% < {1:G4}%", measured.ValidRatio * 100, MinimumValidPercent));
        if (JudgeLimits && measured.ValidCount > 0)
        {
            if (double.IsNaN(value)) reasons.Add("判定值无效");
            else if (value < Lower) reasons.Add(string.Format(CultureInfo.InvariantCulture, "{0:G5} < 下限 {1:G5}", value, Lower));
            else if (value > Upper) reasons.Add(string.Format(CultureInfo.InvariantCulture, "{0:G5} > 上限 {1:G5}", value, Upper));
        }
        return reasons;
    }

    /// <inheritdoc/>
    public override IReadOnlyList<string> ValidateConfiguration()
    {
        var errors = base.ValidateConfiguration().ToList();
        if (!IsBoundOrEmpty(ReferencePlane)) errors.Add("基准面只能绑定或留空。");
        if (!IsBoundOrEmpty(ReferenceMeasurement)) errors.Add("参考测量只能绑定或留空。");
        if (ReferenceMeasurement?.Binding is { IsPublicData: false } reference && reference.NodeId == Id) errors.Add("参考测量不能绑定自身结果。");
        if (!Polyfill.IsDefined(Statistic)) errors.Add("判定量无效。");
        if (JudgeLimits && (!Polyfill.IsFinite(Lower) || !Polyfill.IsFinite(Upper) || Lower > Upper)) errors.Add("下限必须不大于上限。");
        if (!(MinimumValidPercent >= 0) || MinimumValidPercent > 100) errors.Add("有效比例下限必须在0..100%。");
        return errors;
    }
}

/// <summary>执行高度测量。</summary>
public sealed class MeasureVisionHeightNodeHandler : WorkflowSideEffectFreeNodeHandler<MeasureVisionHeightNodeModel>
{
    /// <inheritdoc />
    protected override IEnumerable<WorkflowRuntimeCapabilityRequirement> GetRequiredCapabilities(MeasureVisionHeightNodeModel node) =>
        new[] { WorkflowRuntimeCapabilityRequirement.Require<IHeightMeasurer>() };

    /// <inheritdoc/>
    protected override ValueTask<NodeExecutionResult> ExecuteAsync(MeasureVisionHeightNodeModel node, IWorkflowNodeExecutionContext context, CancellationToken cancellationToken)
    {
        var frame = context.ResolveInput(node.Frame) ?? throw new InvalidOperationException("输入图像为空。");
        var map = node.ResolveHeightMap(context, frame);
        VisionPlane? plane = null;
        if (AnalyzeVisionHeightMapNodeModel.IsBound(node.ReferencePlane))
        {
            var fit = context.ResolveInput(node.ReferencePlane) ?? throw new InvalidOperationException("基准面为空。");
            if (fit.FrameId != frame.FrameId) throw new InvalidOperationException("基准面来自另一张高度图，禁止混帧。");
            plane = fit.Plane;
        }
        double? referenceValue = null;
        if (AnalyzeVisionHeightMapNodeModel.IsBound(node.ReferenceMeasurement))
        {
            var reference = context.ResolveInput(node.ReferenceMeasurement) ?? throw new InvalidOperationException("参考测量为空。");
            if (reference.FrameId != frame.FrameId) throw new InvalidOperationException("参考测量来自另一张高度图，禁止混帧。");
            referenceValue = WorkflowHeightMeasurement.Pick(reference.Result, node.Statistic);
        }
        var range = node.ResolveRange(frame, context, cancellationToken);
        var region = range.ToRegion(cancellationToken);
        var measured = WorkflowVisionAlgorithmInvocation.Invoke(context, node.Algorithm, "managed.3d-height-measure",
            (IHeightMeasurer algorithm) => algorithm.Measure(map.HeightMap, region, plane, cancellationToken), cancellationToken)
            ?? throw new InvalidOperationException("高度测量返回空结果。");
        var value = WorkflowHeightMeasurement.Pick(measured, node.Statistic) - (referenceValue ?? 0);
        var result = new WorkflowHeightMeasurement(frame.FrameId, measured, node.Statistic, value, referenceValue, node.Judge(measured, value));
        var scene = Vision3DScenes.FromHeightMap(map, region, "高亮：ROI", Vision3DScenes.Plane(map.HeightMap, plane));
        return Polyfill.FromResult(NodeExecutionResult.Continue(output: result, projection: Vision3DScenes.Stage(context, frame, result, scene)));
    }
}

/// <summary>
/// 去倾斜：每点高度减去基准面在该处的高度（竖直差），输出新的高度图（倾斜放置的工件变“水平”，后续测量、阈值都按相对高度做）。
/// 竖直差与垂直距离相差 cos(倾角) 倍（1° 时约 0.015%）；要严格的垂直距离，在“高度测量”里直接绑定基准面。行列不变，ROI 可以照用。
/// </summary>
[WorkflowNode("Vision3D.FlattenHeightMap", DisplayName = "高度图去倾斜", Category = WorkflowVision3DCategories.Processing, OutputType = typeof(WorkflowHeightMap))]
[WorkflowOutputPorts(WorkflowPorts.Success, FailurePort = true)]
public sealed class FlattenVisionHeightMapNodeModel : WorkflowHeightMapProducerNodeModel
{
    /// <inheritdoc/>
    public override string NodeType => "Vision3D.FlattenHeightMap";
    /// <summary>输入高度图。</summary>
    [WorkflowProperty("输入高度图", "要去倾斜的高度图。", Category = "输入")]
    public WorkflowInput<WorkflowHeightMap> HeightMap { get; set; } = WorkflowInput<WorkflowHeightMap>.FromLiteral(null);
    /// <summary>基准面。</summary>
    [WorkflowProperty("基准面", "同一高度图上的基准面拟合结果。", Category = "输入")]
    public WorkflowInput<WorkflowPlaneFit> ReferencePlane { get; set; } = WorkflowInput<WorkflowPlaneFit>.FromLiteral(null);

    /// <inheritdoc/>
    public override IReadOnlyList<string> ValidateConfiguration()
    {
        var errors = base.ValidateConfiguration().ToList();
        if (HeightMap is not { Source: WorkflowValueSource.Binding, Binding: not null, LiteralValue: null }) errors.Add("输入高度图必须为绑定。");
        if (ReferencePlane is not { Source: WorkflowValueSource.Binding, Binding: not null, LiteralValue: null }) errors.Add("基准面必须为绑定。");
        return errors;
    }
}

/// <summary>执行去倾斜。</summary>
public sealed class FlattenVisionHeightMapNodeHandler : WorkflowHeightMapProducerNodeHandler<FlattenVisionHeightMapNodeModel>
{
    /// <inheritdoc/>
    protected override ValueTask<NodeExecutionResult> ExecuteAsync(FlattenVisionHeightMapNodeModel node, IWorkflowNodeExecutionContext context, CancellationToken cancellationToken)
    {
        var map = context.ResolveInput(node.HeightMap) ?? throw new InvalidOperationException("输入高度图为空。");
        var plane = context.ResolveInput(node.ReferencePlane) ?? throw new InvalidOperationException("基准面为空。");
        if (plane.FrameId != map.FrameId) throw new InvalidOperationException("基准面来自另一张高度图，禁止混帧。");
        return Polyfill.FromResult(node.Publish(context, map.HeightMap.RelativeTo(plane.Plane), map.Display.SourceId, cancellationToken));
    }
}

/// <summary>
/// 点云滤波：去无效点 → 裁剪盒 → 体素下采样（体素内点取质心）→ 统计离群点剔除（k 近邻平均距离超过 μ + 倍数×σ）。
/// 各步可单独关闭；输出无序点云。
/// </summary>
[WorkflowNode("Vision3D.FilterPointCloud", DisplayName = "点云滤波", Category = WorkflowVision3DCategories.Processing, OutputType = typeof(WorkflowPointCloud))]
[WorkflowOutputPorts(WorkflowPorts.Success, FailurePort = true)]
public sealed class FilterVisionPointCloudNodeModel : WorkflowNodeModel, IWorkflowNodeConfigurationValidator, IWorkflowVisionAlgorithmNode, IWorkflowPointCloudProducerNode
{
    /// <summary>实现选择。</summary>
    [Browsable(false)]
    public VisionAlgorithmSelection Algorithm { get; set; } = new() { ImplementationId = "managed.3d-cloud-filter" };
    /// <inheritdoc/>
    public IReadOnlyList<WorkflowVisionAlgorithmSlot> GetAlgorithmSlots() => new[] { new WorkflowVisionAlgorithmSlot("algorithm", typeof(IPointCloudFilter), Algorithm) };
    /// <inheritdoc/>
    public override string NodeType => "Vision3D.FilterPointCloud";
    /// <summary>输入点云。</summary>
    [WorkflowProperty("输入点云", "读取点云或上一级滤波的输出。", Category = "输入")]
    public WorkflowInput<WorkflowPointCloud> Cloud { get; set; } = WorkflowInput<WorkflowPointCloud>.FromLiteral(null);
    /// <summary>裁剪。</summary>
    [WorkflowProperty("裁剪", "只保留包围盒内的点。", Category = "裁剪")]
    public bool Crop { get; set; }
    /// <summary>X 下限。</summary>
    [WorkflowProperty("X最小", "包围盒 X 下限。", Category = "裁剪")]
    [WorkflowPropertyVisibleWhen(nameof(Crop), "True")]
    public double MinX { get; set; } = -100;
    /// <summary>X 上限。</summary>
    [WorkflowProperty("X最大", "包围盒 X 上限。", Category = "裁剪")]
    [WorkflowPropertyVisibleWhen(nameof(Crop), "True")]
    public double MaxX { get; set; } = 100;
    /// <summary>Y 下限。</summary>
    [WorkflowProperty("Y最小", "包围盒 Y 下限。", Category = "裁剪")]
    [WorkflowPropertyVisibleWhen(nameof(Crop), "True")]
    public double MinY { get; set; } = -100;
    /// <summary>Y 上限。</summary>
    [WorkflowProperty("Y最大", "包围盒 Y 上限。", Category = "裁剪")]
    [WorkflowPropertyVisibleWhen(nameof(Crop), "True")]
    public double MaxY { get; set; } = 100;
    /// <summary>Z 下限。</summary>
    [WorkflowProperty("Z最小", "包围盒 Z 下限。", Category = "裁剪")]
    [WorkflowPropertyVisibleWhen(nameof(Crop), "True")]
    public double MinZ { get; set; } = -100;
    /// <summary>Z 上限。</summary>
    [WorkflowProperty("Z最大", "包围盒 Z 上限。", Category = "裁剪")]
    [WorkflowPropertyVisibleWhen(nameof(Crop), "True")]
    public double MaxZ { get; set; } = 100;
    /// <summary>体素边长。</summary>
    [WorkflowProperty("体素边长", "下采样网格边长，与点云同单位；0 表示不下采样。百万级点云先下采样再做离群点会快很多。", Category = "下采样")]
    public double VoxelSize { get; set; }
    /// <summary>近邻数。</summary>
    [WorkflowProperty("离群点近邻数", "统计离群点的 k；0 表示不剔除，常用 8~20。", Category = "离群点")]
    public int OutlierNeighbors { get; set; }
    /// <summary>标准差倍数。</summary>
    [WorkflowProperty("标准差倍数", "平均近邻距离超过 μ + 倍数×σ 的点剔除；越小剔除越多。", Category = "离群点")]
    public double OutlierStdRatio { get; set; } = 2;

    /// <summary>滤波参数。</summary>
    public PointCloudFilterOptions Options() => new()
    {
        CropBox = Crop ? new Box3D(new Point3D(MinX, MinY, MinZ), new Point3D(MaxX, MaxY, MaxZ)) : null,
        VoxelSize = VoxelSize, OutlierNeighbors = OutlierNeighbors, OutlierStdRatio = OutlierStdRatio
    };

    /// <inheritdoc/>
    public IReadOnlyList<string> ValidateConfiguration()
    {
        var errors = new List<string>();
        if (Cloud is not { Source: WorkflowValueSource.Binding, Binding: not null, LiteralValue: null }) errors.Add("输入点云必须为绑定。");
        if (Crop && (!new[] { MinX, MaxX, MinY, MaxY, MinZ, MaxZ }.All(Polyfill.IsFinite) || MinX > MaxX || MinY > MaxY || MinZ > MaxZ)) errors.Add("裁剪盒的最小值不能大于最大值。");
        if (!(VoxelSize >= 0) || !Polyfill.IsFinite(VoxelSize)) errors.Add("体素边长不能为负。");
        if (OutlierNeighbors < 0 || OutlierNeighbors > 100) errors.Add("离群点近邻数必须在0..100。");
        if (!(OutlierStdRatio > 0) || !Polyfill.IsFinite(OutlierStdRatio)) errors.Add("标准差倍数必须为正。");
        return errors;
    }
}

/// <summary>执行点云滤波。</summary>
public sealed class FilterVisionPointCloudNodeHandler : WorkflowSideEffectFreeNodeHandler<FilterVisionPointCloudNodeModel>
{
    /// <inheritdoc />
    protected override IEnumerable<WorkflowRuntimeCapabilityRequirement> GetRequiredCapabilities(FilterVisionPointCloudNodeModel node) =>
        new[] { WorkflowRuntimeCapabilityRequirement.Require<IPointCloudFilter>() };

    /// <inheritdoc/>
    protected override ValueTask<NodeExecutionResult> ExecuteAsync(FilterVisionPointCloudNodeModel node, IWorkflowNodeExecutionContext context, CancellationToken cancellationToken)
    {
        var input = context.ResolveInput(node.Cloud) ?? throw new InvalidOperationException("输入点云为空。");
        var filtered = WorkflowVisionAlgorithmInvocation.Invoke(context, node.Algorithm, "managed.3d-cloud-filter",
            (IPointCloudFilter algorithm) => algorithm.Filter(input.Cloud, node.Options(), cancellationToken), cancellationToken)
            ?? throw new InvalidOperationException("点云滤波返回空结果。");
        var result = new WorkflowPointCloud(Guid.NewGuid().ToString("N"), input.SourceId, filtered.Cloud, filtered.Summary);
        var box = node.Options().CropBox is Box3D crop ? PointCloudOverlay.Box(crop, Vision3DScenes.BoxColor) : null;
        var scene = new WorkflowPointCloudScene(result, overlays: box is null ? null : new[] { box }, caption: box is null ? null : "裁剪盒");
        return Polyfill.FromResult(NodeExecutionResult.Continue(output: result, projection: WorkflowVisionFrameScope.StagePointCloudScene(context, scene)));
    }
}
