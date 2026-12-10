using System.ComponentModel;
using System.Globalization;
using DP.Vision;
using DP.Vision.Algorithms;

namespace DP.WorkFlow;

/// <summary>
/// 高度图滤波：先补洞（行、列方向在两侧有效点之间线性插值，孔长不超过上限才补），再平滑（均值/高斯/中值，只用有效点）。
/// 输出新的高度图（行列不变，ROI 照用）。线激光的零星丢点、斑点噪声先在这里处理，再做阈值、测量。
/// </summary>
[WorkflowNode("Vision3D.FilterHeightMap", DisplayName = "高度图滤波", Category = WorkflowVision3DCategories.Processing, OutputType = typeof(WorkflowHeightMap))]
[WorkflowOutputPorts(WorkflowPorts.Success, FailurePort = true)]
public sealed class FilterVisionHeightMapNodeModel : WorkflowHeightMapProducerNodeModel, IWorkflowVisionAlgorithmNode
{
    /// <summary>实现选择。</summary>
    [Browsable(false)]
    public VisionAlgorithmSelection Algorithm { get; set; } = new() { ImplementationId = "managed.3d-heightmap-filter" };
    /// <inheritdoc/>
    public IReadOnlyList<WorkflowVisionAlgorithmSlot> GetAlgorithmSlots() => new[] { new WorkflowVisionAlgorithmSlot("algorithm", typeof(IHeightMapFilter), Algorithm) };
    /// <inheritdoc/>
    public override string NodeType => "Vision3D.FilterHeightMap";
    /// <summary>输入高度图。</summary>
    [WorkflowProperty("输入高度图", "要滤波的高度图。", Category = "输入")]
    public WorkflowInput<WorkflowHeightMap> HeightMap { get; set; } = WorkflowInput<WorkflowHeightMap>.FromLiteral(null);
    /// <summary>补洞长度。</summary>
    [WorkflowProperty("补洞长度(点)", "行或列方向连续无效点不超过它才补（两侧都要有有效点，贴边缺口不补）；0 表示不补洞。", Category = "补洞")]
    public int MaxHoleSize { get; set; } = 8;
    /// <summary>平滑方式。</summary>
    [WorkflowProperty("平滑", "中值去斑点噪声并保留台阶边缘；均值/高斯更平滑但会磨圆台阶。", Category = "平滑")]
    public EHeightSmoothing Smoothing { get; set; } = EHeightSmoothing.Median;
    /// <summary>窗口。</summary>
    [WorkflowProperty("窗口大小", "奇数；均值/高斯 3..31，中值 3..11。", Category = "平滑")]
    [WorkflowPropertyVisibleWhen(nameof(Smoothing), nameof(EHeightSmoothing.Mean), nameof(EHeightSmoothing.Gaussian), nameof(EHeightSmoothing.Median))]
    public int KernelSize { get; set; } = 3;

    /// <summary>滤波参数。</summary>
    public HeightMapFilterOptions Options() => new() { MaxHoleSize = MaxHoleSize, Smoothing = Smoothing, KernelSize = KernelSize };

    /// <inheritdoc/>
    public override IReadOnlyList<string> ValidateConfiguration()
    {
        var errors = base.ValidateConfiguration().ToList();
        if (HeightMap is not { Source: WorkflowValueSource.Binding, Binding: not null, LiteralValue: null }) errors.Add("输入高度图必须为绑定。");
        try { Options().Validate(); } catch (ArgumentException ex) { errors.Add(ex.Message); }
        return errors;
    }
}

/// <summary>执行高度图滤波。</summary>
public sealed class FilterVisionHeightMapNodeHandler : WorkflowHeightMapProducerNodeHandler<FilterVisionHeightMapNodeModel>
{
    /// <inheritdoc />
    protected override IEnumerable<WorkflowRuntimeCapabilityRequirement> GetRequiredCapabilities(FilterVisionHeightMapNodeModel node) =>
        base.GetRequiredCapabilities(node).Append(WorkflowRuntimeCapabilityRequirement.Require<IHeightMapFilter>());

    /// <inheritdoc/>
    protected override ValueTask<NodeExecutionResult> ExecuteAsync(FilterVisionHeightMapNodeModel node, IWorkflowNodeExecutionContext context, CancellationToken cancellationToken)
    {
        var map = context.ResolveInput(node.HeightMap) ?? throw new InvalidOperationException("输入高度图为空。");
        var filtered = WorkflowVisionAlgorithmInvocation.Invoke(context, node.Algorithm, "managed.3d-heightmap-filter",
            (IHeightMapFilter algorithm) => algorithm.Filter(map.HeightMap, node.Options(), cancellationToken), cancellationToken)
            ?? throw new InvalidOperationException("高度图滤波返回空结果。");
        context.Trace("Vision3D.FilterHeightMap", filtered.Summary);
        return Polyfill.FromResult(node.Publish(context, filtered.HeightMap, map.Display.SourceId, cancellationToken));
    }
}

/// <summary>共面度结果。</summary>
public sealed class WorkflowCoplanarity : IWorkflowVisionFrameFact, IVisionDisplayFact
{
    internal WorkflowCoplanarity(string frameId, CoplanarityResult result, IReadOnlyList<string> reasons) { FrameId = frameId; Result = result; Reasons = reasons; }

    /// <summary>引擎结果。</summary>
    [Browsable(false)] internal CoplanarityResult Result { get; }
    /// <inheritdoc/>
    [DisplayName("帧标识")] public string FrameId { get; }
    /// <summary>判定。</summary>
    [DisplayName("判定")] public bool Passed => Reasons.Count == 0;
    /// <summary>NG 原因。</summary>
    [DisplayName("NG原因")] public IReadOnlyList<string> Reasons { get; }
    /// <summary>共面度 = 最大偏差 − 最小偏差。</summary>
    [DisplayName("共面度")] public double Coplanarity => Result.Coplanarity;
    /// <summary>最小偏差。</summary>
    [DisplayName("最小偏差")] public double MinDeviation => Result.MinDeviation;
    /// <summary>最大偏差。</summary>
    [DisplayName("最大偏差")] public double MaxDeviation => Result.MaxDeviation;
    /// <summary>有效特征数。</summary>
    [DisplayName("有效特征数")] public int ValidCount => Result.ValidCount;
    /// <summary>基准平面。</summary>
    [DisplayName("基准平面")] public VisionPlane Plane => Result.Plane;
    /// <summary>特征明细（结果表格一行一个）。</summary>
    [DisplayName("特征")] public IReadOnlyList<CoplanarityFeature> Features => Result.Features;
    /// <summary>单位。</summary>
    [DisplayName("单位")] public string Unit => Result.Unit;
    /// <inheritdoc/>
    [DisplayName("显示图形")] public IReadOnlyList<VisionDisplayItem> DisplayItems
    {
        get { var tone = Passed ? EVisionDisplayTone.Ok : EVisionDisplayTone.Ng; return Result.DisplayItems.Select(i => i.WithTone(tone)).ToArray(); }
    }
    /// <inheritdoc/>
    [DisplayName("摘要")] public string Summary => (Passed ? "OK：" : "NG：" + string.Join("；", Reasons) + "。") + Result.Summary;
}

/// <summary>
/// 共面度：每个启用的包含 ROI 是一个特征（引脚、焊球、支脚、螺柱），各取代表高度，与贴合面（JEDEC，器件放在平台上实际接触的平面）、
/// 最小二乘面或给定基准面比较；共面度 = 最大偏差 − 最小偏差。排除 ROI 从每个特征里扣除，定位跟随对所有特征生效。
/// </summary>
[WorkflowNode("Vision3D.Coplanarity", DisplayName = "共面度", Category = WorkflowVision3DCategories.Measurement, OutputType = typeof(WorkflowCoplanarity))]
[WorkflowOutputPorts(WorkflowPorts.Success, FailurePort = true)]
public sealed class MeasureVisionCoplanarityNodeModel : AnalyzeVisionHeightMapNodeModel, IWorkflowVisionAlgorithmNode
{
    /// <summary>实现选择。</summary>
    [Browsable(false)]
    public VisionAlgorithmSelection Algorithm { get; set; } = new() { ImplementationId = "managed.3d-coplanarity" };
    /// <inheritdoc/>
    public IReadOnlyList<WorkflowVisionAlgorithmSlot> GetAlgorithmSlots() => new[] { new WorkflowVisionAlgorithmSlot("algorithm", typeof(ICoplanarityMeasurer), Algorithm) };
    /// <inheritdoc/>
    public override string NodeType => "Vision3D.Coplanarity";

    /// <summary>代表高度。</summary>
    [WorkflowProperty("特征高度", "每个特征取哪个高度作代表；百分位（默认 95%）对飞点不敏感。", Category = "特征")]
    public EFeatureHeight FeatureHeight { get; set; } = EFeatureHeight.Percentile;
    /// <summary>百分位。</summary>
    [WorkflowProperty("百分位(%)", "0..100。", Category = "特征")]
    [WorkflowPropertyVisibleWhen(nameof(FeatureHeight), nameof(EFeatureHeight.Percentile))]
    public double Percentile { get; set; } = 95;
    /// <summary>最少有效点。</summary>
    [WorkflowProperty("最少有效点", "特征区域内有效点少于它视为缺失（判 NG）。", Category = "特征", Advanced = true)]
    public int MinValidPoints { get; set; } = 5;
    /// <summary>基准。</summary>
    [WorkflowProperty("基准", "贴合面：器件放在平台上实际接触的平面（JEDEC）；最小二乘面：所有特征的拟合面；给定平面：绑定的基准面。", Category = "基准")]
    public ECoplanarityReference Reference { get; set; } = ECoplanarityReference.Seating;
    /// <summary>贴合方向。</summary>
    [WorkflowProperty("贴合方向", "特征朝传感器伸出（俯视扫引脚末端）选朝上。", Category = "基准")]
    [WorkflowPropertyVisibleWhen(nameof(Reference), nameof(ECoplanarityReference.Seating))]
    public ESeatingSide SeatingSide { get; set; }
    /// <summary>给定基准面。</summary>
    [WorkflowProperty("基准面", "基准选“给定平面”时绑定同一高度图上的基准面拟合结果。", Category = "基准")]
    [WorkflowPropertyVisibleWhen(nameof(Reference), nameof(ECoplanarityReference.Given))]
    public WorkflowInput<WorkflowPlaneFit> ReferencePlane { get; set; } = WorkflowInput<WorkflowPlaneFit>.FromLiteral(null);
    /// <summary>共面度上限。</summary>
    [WorkflowProperty("共面度上限", "共面度超过它判 NG；0 表示不判。", Category = "判定")]
    public double MaxCoplanarity { get; set; } = .1;
    /// <summary>单点偏差上限。</summary>
    [WorkflowProperty("单点偏差上限", "任一特征偏差的绝对值超过它判 NG；0 表示不判。", Category = "判定", Advanced = true)]
    public double MaxDeviation { get; set; }

    /// <summary>共面度参数。</summary>
    public CoplanarityOptions Options(VisionPlane? plane) => new()
    {
        FeatureHeight = FeatureHeight, Percentile = Percentile, Reference = Reference, SeatingSide = SeatingSide, Plane = plane, MinValidPoints = MinValidPoints
    };

    /// <summary>判定。</summary>
    public IReadOnlyList<string> Judge(CoplanarityResult result)
    {
        var reasons = new List<string>();
        var missing = result.Features.Where(f => !f.IsValid).Select(f => (f.Index + 1).ToString(CultureInfo.InvariantCulture)).ToArray();
        if (missing.Length > 0) reasons.Add("特征缺失：" + string.Join(",", missing));
        if (MaxCoplanarity > 0 && result.Coplanarity > MaxCoplanarity)
            reasons.Add(string.Format(CultureInfo.InvariantCulture, "共面度 {0:G5} > {1:G5}", result.Coplanarity, MaxCoplanarity));
        if (MaxDeviation > 0)
        {
            var over = result.Features.Where(f => f.IsValid && Math.Abs(f.Deviation) > MaxDeviation).Select(f => (f.Index + 1).ToString(CultureInfo.InvariantCulture)).ToArray();
            if (over.Length > 0) reasons.Add(string.Format(CultureInfo.InvariantCulture, "偏差超过 {0:G5}：{1}", MaxDeviation, string.Join(",", over)));
        }
        return reasons;
    }

    /// <inheritdoc/>
    public override IReadOnlyList<string> ValidateConfiguration()
    {
        var errors = base.ValidateConfiguration().ToList();
        if (!FullImage) errors.Add("特征由 ROI 给出，不使用整数矩形范围。");
        if ((Regions?.Count(r => r is { Enabled: true, Exclude: false }) ?? 0) < 3) errors.Add("至少需要 3 个启用的包含 ROI（每个 ROI 一个特征）。");
        if (Reference == ECoplanarityReference.Given ? !IsBound(ReferencePlane) : !IsBoundOrEmpty(ReferencePlane)) errors.Add("给定平面时必须绑定基准面。");
        try { Options(Reference == ECoplanarityReference.Given ? new VisionPlane(0, 0, 1, 0) : null).Validate(); } catch (ArgumentException ex) { errors.Add(ex.Message); }
        if (!(MaxCoplanarity >= 0) || !Polyfill.IsFinite(MaxCoplanarity) || !(MaxDeviation >= 0) || !Polyfill.IsFinite(MaxDeviation)) errors.Add("判定上限不能为负。");
        return errors;
    }

    /// <summary>每个包含 ROI 一个特征区域：扣除排除 ROI、跟随定位、与上游区域相交。</summary>
    internal IReadOnlyList<RegionGeometry> FeatureRegions(ImageFrame frame, IWorkflowNodeExecutionContext context, CancellationToken token)
    {
        var coordinates = ResolveCoordinates(frame, context);
        var excludes = Regions.Where(r => r.Enabled && r.Exclude).Select(r => r.ToGeometry()).ToArray();
        RegionAnalysisResult? mask = null;
        if (!(Mask.Source == WorkflowValueSource.Literal && Mask.LiteralValue is null))
        {
            mask = context.ResolveInput(Mask) ?? throw new InvalidOperationException("绑定区域为空。");
            mask.ValidateFrame(frame);
        }
        var regions = new List<RegionGeometry>();
        foreach (var roi in Regions.Where(r => r.Enabled && !r.Exclude))
        {
            token.ThrowIfCancellationRequested();
            var include = new[] { roi.ToGeometry() };
            var region = coordinates is null ? InspectionMask.Compose(frame.Image, include, excludes, token) : coordinates.ResolveRegion(frame, include, excludes, token);
            regions.Add(mask is null ? region : RegionAnalysisResult.Intersect(region, mask.Region, token));
        }
        return regions;
    }
}

/// <summary>执行共面度。</summary>
public sealed class MeasureVisionCoplanarityNodeHandler : WorkflowSideEffectFreeNodeHandler<MeasureVisionCoplanarityNodeModel>
{
    /// <inheritdoc />
    protected override IEnumerable<WorkflowRuntimeCapabilityRequirement> GetRequiredCapabilities(MeasureVisionCoplanarityNodeModel node) =>
        new[] { WorkflowRuntimeCapabilityRequirement.Require<ICoplanarityMeasurer>() };

    /// <inheritdoc/>
    protected override ValueTask<NodeExecutionResult> ExecuteAsync(MeasureVisionCoplanarityNodeModel node, IWorkflowNodeExecutionContext context, CancellationToken cancellationToken)
    {
        var frame = context.ResolveInput(node.Frame) ?? throw new InvalidOperationException("输入图像为空。");
        var map = node.ResolveHeightMap(context, frame);
        var plane = node.Reference == ECoplanarityReference.Given ? Vision3DInputs.Plane(context, node.ReferencePlane, frame) : null;
        var features = node.FeatureRegions(frame, context, cancellationToken);
        var measured = WorkflowVisionAlgorithmInvocation.Invoke(context, node.Algorithm, "managed.3d-coplanarity",
            (ICoplanarityMeasurer algorithm) => algorithm.Measure(map.HeightMap, features, node.Options(plane), cancellationToken), cancellationToken)
            ?? throw new InvalidOperationException("共面度返回空结果。");
        var result = new WorkflowCoplanarity(frame.FrameId, measured, node.Judge(measured));
        var focus = node.ResolveRange(frame, context, cancellationToken).Region;
        var scene = Vision3DScenes.FromHeightMap(map, focus, "高亮：特征区域；网格：" + (node.Reference == ECoplanarityReference.Seating ? "贴合面" : "基准面"), Vision3DScenes.Plane(map.HeightMap, measured.Plane));
        return Polyfill.FromResult(NodeExecutionResult.Continue(output: result, projection: Vision3DScenes.Stage(context, frame, result, scene)));
    }
}

/// <summary>间隙面差结果。</summary>
public sealed class WorkflowGapFlush : IWorkflowVisionFrameFact, IVisionDisplayFact, IWorkflowHeightProfileFact
{
    private IReadOnlyList<WorkflowProfilePoint>? _points;

    internal WorkflowGapFlush(string frameId, GapFlushResult result, HeightProfile profile, IReadOnlyList<string> reasons) { FrameId = frameId; Result = result; Profile = profile; Reasons = reasons; }

    // 截面只给“截面曲线”页用，不进输出端口/结果表格（结果表格会挑最大的列表）。
    IReadOnlyList<WorkflowProfilePoint> IWorkflowHeightProfileFact.Points => _points ??= Profile.Samples.Select(s => new WorkflowProfilePoint(s)).ToArray();
    IReadOnlyList<WorkflowProfileGuide> IWorkflowHeightProfileFact.Guides
    {
        get
        {
            var samples = Profile.Samples;
            if (samples.Count == 0) return Array.Empty<WorkflowProfileGuide>();
            double start = samples[0].Distance, end = samples[samples.Count - 1].Distance, middle = (Result.LeftEdge + Result.RightEdge) / 2;
            WorkflowProfileGuide Line(ProfileLine line, double from, double to, string label) => new(from, line.At(from), to, line.At(to), label);
            // 两条表面直线都延伸到缝隙中点：面差就是中点处两线的高度差。
            return new[] { Line(Result.Left, start, middle, "左表面"), Line(Result.Right, middle, end, "右表面") };
        }
    }
    IReadOnlyList<WorkflowProfileMarker> IWorkflowHeightProfileFact.Markers => new[]
    {
        new WorkflowProfileMarker(Result.LeftEdge, "左边缘"), new WorkflowProfileMarker(Result.RightEdge, "右边缘")
    };

    /// <summary>引擎结果。</summary>
    [Browsable(false)] internal GapFlushResult Result { get; }
    /// <summary>截面。</summary>
    [Browsable(false)] internal HeightProfile Profile { get; }
    /// <inheritdoc/>
    [DisplayName("帧标识")] public string FrameId { get; }
    /// <summary>判定。</summary>
    [DisplayName("判定")] public bool Passed => Reasons.Count == 0;
    /// <summary>NG 原因。</summary>
    [DisplayName("NG原因")] public IReadOnlyList<string> Reasons { get; }
    /// <summary>间隙。</summary>
    [DisplayName("间隙")] public double Gap => Result.Gap;
    /// <summary>面差（右 − 左）。</summary>
    [DisplayName("面差")] public double Flush => Result.Flush;
    /// <summary>两边缘空间距离。</summary>
    [DisplayName("边缘距离")] public double EdgeDistance => Result.EdgeDistance;
    /// <summary>两表面夹角。</summary>
    [DisplayName("夹角(°)")] public double AngleDegrees => Result.AngleDegrees;
    /// <summary>左表面拟合残差。</summary>
    [DisplayName("左表面RMS")] public double LeftRms => Result.Left.Rms;
    /// <summary>右表面拟合残差。</summary>
    [DisplayName("右表面RMS")] public double RightRms => Result.Right.Rms;
    /// <summary>单位。</summary>
    [DisplayName("单位")] public string Unit => Result.Unit;
    /// <inheritdoc/>
    [DisplayName("显示图形")] public IReadOnlyList<VisionDisplayItem> DisplayItems
    {
        get
        {
            var tone = Passed ? EVisionDisplayTone.Ok : EVisionDisplayTone.Ng;
            return Profile.DisplayItems.Concat(Result.DisplayItems).Select(i => i.WithTone(tone)).ToArray();
        }
    }
    /// <inheritdoc/>
    [DisplayName("摘要")] public string Summary => (Passed ? "OK：" : "NG：" + string.Join("；", Reasons) + "。") + Result.Summary;
}

/// <summary>
/// 间隙面差：沿矩形 ROI 长边取截面（短边宽度内平均），两端各取一段表面拟合直线，向中间找边缘，
/// 输出间隙（两边缘沿截面距离）与面差（中点处右表面 − 左表面）。用于车身钣金、外壳拼缝、门缝等。截面要从左表面横跨缝隙到右表面。
/// </summary>
[WorkflowNode("Vision3D.GapFlush", DisplayName = "间隙面差", Category = WorkflowVision3DCategories.Measurement, OutputType = typeof(WorkflowGapFlush))]
[WorkflowOutputPorts(WorkflowPorts.Success, FailurePort = true)]
public sealed class MeasureVisionGapFlushNodeModel : AnalyzeVisionHeightMapNodeModel, IWorkflowVisionAlgorithmNode, IWorkflowHeightProfileNode
{
    /// <summary>截面实现。</summary>
    [Browsable(false)]
    public VisionAlgorithmSelection ProfileAlgorithm { get; set; } = new() { ImplementationId = "managed.3d-profile" };
    /// <summary>间隙面差实现。</summary>
    [Browsable(false)]
    public VisionAlgorithmSelection Algorithm { get; set; } = new() { ImplementationId = "managed.3d-gap-flush" };
    /// <inheritdoc/>
    public IReadOnlyList<WorkflowVisionAlgorithmSlot> GetAlgorithmSlots() => new[]
    {
        new WorkflowVisionAlgorithmSlot("profile", typeof(IHeightProfiler), ProfileAlgorithm), new WorkflowVisionAlgorithmSlot("algorithm", typeof(IGapFlushMeasurer), Algorithm)
    };
    /// <inheritdoc/>
    public override string NodeType => "Vision3D.GapFlush";

    /// <summary>采样间隔。</summary>
    [WorkflowProperty("采样间隔(像素)", "沿截面方向的采样间隔，0.05..100。", Category = "截面", Advanced = true)]
    public double Step { get; set; } = .5;
    /// <summary>表面段长度。</summary>
    [WorkflowProperty("表面段长度", "两端各取多长的截面拟合表面直线（世界单位）；取到缝隙前的平整部分。", Category = "间隙面差")]
    public double SurfaceLength { get; set; } = 2;
    /// <summary>缝隙深度阈值。</summary>
    [WorkflowProperty("边缘深度", "低于表面直线这么多（或缺数据）就算进入缝隙（世界单位）。", Category = "间隙面差")]
    public double GapDepth { get; set; } = .1;
    /// <summary>每段最少点数。</summary>
    [WorkflowProperty("表面最少点数", "表面段有效采样少于它报错。", Category = "间隙面差", Advanced = true)]
    public int MinSurfaceSamples { get; set; } = 5;
    /// <summary>判定间隙。</summary>
    [WorkflowProperty("判定间隙", "开启后间隙超出下限~上限判 NG。", Category = "判定")]
    public bool JudgeGap { get; set; }
    /// <summary>间隙下限。</summary>
    [WorkflowProperty("间隙下限", "间隙小于它判 NG（世界单位）。", Category = "判定")]
    [WorkflowPropertyVisibleWhen(nameof(JudgeGap), "True")]
    public double GapLower { get; set; }
    /// <summary>间隙上限。</summary>
    [WorkflowProperty("间隙上限", "间隙大于它判 NG（世界单位）。", Category = "判定")]
    [WorkflowPropertyVisibleWhen(nameof(JudgeGap), "True")]
    public double GapUpper { get; set; } = 1;
    /// <summary>判定面差。</summary>
    [WorkflowProperty("判定面差", "开启后面差超出下限~上限判 NG。", Category = "判定")]
    public bool JudgeFlush { get; set; }
    /// <summary>面差下限。</summary>
    [WorkflowProperty("面差下限", "面差小于它判 NG（世界单位，可为负）。", Category = "判定")]
    [WorkflowPropertyVisibleWhen(nameof(JudgeFlush), "True")]
    public double FlushLower { get; set; } = -.5;
    /// <summary>面差上限。</summary>
    [WorkflowProperty("面差上限", "面差大于它判 NG（世界单位）。", Category = "判定")]
    [WorkflowPropertyVisibleWhen(nameof(JudgeFlush), "True")]
    public double FlushUpper { get; set; } = .5;

    /// <summary>新建节点的占位截面。</summary>
    public MeasureVisionGapFlushNodeModel()
    {
        Regions.Add(new WorkflowVisionRoi { Id = "profile", Shape = EWorkflowVisionRoiShape.Rectangle, CenterX = 100, CenterY = 50, Width = 160, Height = 5 });
    }

    /// <inheritdoc/>
    [Browsable(false), System.Text.Json.Serialization.JsonIgnore]
    public override bool SupportsRegionMask => false;

    /// <summary>新建节点首次拿到图像时把占位截面移到图像中部。</summary>
    public override bool FitPlaceholderRange(int imageWidth, int imageHeight)
    {
        if (Coordinates is not null || Regions.Count != 1 || Regions[0] is not { Id: "profile", CenterX: 100, CenterY: 50, Width: 160, Height: 5, Angle: 0 } roi) return false;
        roi.CenterX = imageWidth / 2.0; roi.CenterY = imageHeight / 2.0; roi.Width = Math.Max(2, Math.Round(imageWidth * .6)); roi.Height = 5;
        return true;
    }

    /// <summary>间隙面差参数。</summary>
    public GapFlushOptions Options() => new() { SurfaceLength = SurfaceLength, GapDepth = GapDepth, MinSurfaceSamples = MinSurfaceSamples };

    /// <summary>判定。</summary>
    public IReadOnlyList<string> Judge(GapFlushResult result)
    {
        var reasons = new List<string>();
        if (JudgeGap && !(result.Gap >= GapLower && result.Gap <= GapUpper))
            reasons.Add(string.Format(CultureInfo.InvariantCulture, "间隙 {0:G5} 不在 {1:G5}..{2:G5}", result.Gap, GapLower, GapUpper));
        if (JudgeFlush && !(result.Flush >= FlushLower && result.Flush <= FlushUpper))
            reasons.Add(string.Format(CultureInfo.InvariantCulture, "面差 {0:G5} 不在 {1:G5}..{2:G5}", result.Flush, FlushLower, FlushUpper));
        return reasons;
    }

    /// <inheritdoc/>
    public override IReadOnlyList<string> ValidateConfiguration()
    {
        var errors = base.ValidateConfiguration().ToList();
        if (!FullImage) errors.Add("截面由矩形 ROI 给出，不使用整数矩形范围。");
        if (Regions is null || Regions.Count(r => r is { Enabled: true, Exclude: false }) != 1 || Regions.Any(r => r is { Enabled: true, Exclude: true })
            || Regions.First(r => r is { Enabled: true, Exclude: false }).Shape != EWorkflowVisionRoiShape.Rectangle)
            errors.Add("截面需要且只需要一个启用的包含矩形 ROI（沿长边取截面，短边为平均带宽）。");
        if (!(Step >= .05) || Step > 100) errors.Add("采样间隔必须在0.05..100像素。");
        try { Options().Validate(); } catch (ArgumentException ex) { errors.Add(ex.Message); }
        if (JudgeGap && (!Polyfill.IsFinite(GapLower) || !Polyfill.IsFinite(GapUpper) || GapLower > GapUpper)) errors.Add("间隙下限必须不大于上限。");
        if (JudgeFlush && (!Polyfill.IsFinite(FlushLower) || !Polyfill.IsFinite(FlushUpper) || FlushLower > FlushUpper)) errors.Add("面差下限必须不大于上限。");
        return errors;
    }
}

/// <summary>执行间隙面差。</summary>
public sealed class MeasureVisionGapFlushNodeHandler : WorkflowSideEffectFreeNodeHandler<MeasureVisionGapFlushNodeModel>
{
    /// <inheritdoc />
    protected override IEnumerable<WorkflowRuntimeCapabilityRequirement> GetRequiredCapabilities(MeasureVisionGapFlushNodeModel node) =>
        new[] { WorkflowRuntimeCapabilityRequirement.Require<IHeightProfiler>(), WorkflowRuntimeCapabilityRequirement.Require<IGapFlushMeasurer>() };

    /// <inheritdoc/>
    protected override ValueTask<NodeExecutionResult> ExecuteAsync(MeasureVisionGapFlushNodeModel node, IWorkflowNodeExecutionContext context, CancellationToken cancellationToken)
    {
        var frame = context.ResolveInput(node.Frame) ?? throw new InvalidOperationException("输入图像为空。");
        var map = node.ResolveHeightMap(context, frame);
        var roi = node.Regions.Single(r => r.Enabled && !r.Exclude);
        var (start, end, band) = MeasureVisionProfileNodeModel.Path(roi.CenterX, roi.CenterY, roi.Width, roi.Height, roi.Angle);
        if (node.ResolveCoordinates(frame, context) is { } coordinates)
        {
            var m = coordinates.LocalToImage;
            PointD Map(PointD p) => new(m.M11 * p.X + m.M12 * p.Y + m.Tx, m.M21 * p.X + m.M22 * p.Y + m.Ty);
            start = Map(start); end = Map(end); band *= coordinates.SimilarityScale;
        }
        var profileOptions = new HeightProfileOptions { Step = node.Step, BandWidth = Math.Max(1, (int)Math.Round(band)) };
        var profile = WorkflowVisionAlgorithmInvocation.Invoke(context, "profile", node.ProfileAlgorithm, "managed.3d-profile",
            (IHeightProfiler algorithm) => algorithm.Extract(map.HeightMap, start, end, profileOptions, cancellationToken), cancellationToken)
            ?? throw new InvalidOperationException("截面轮廓返回空结果。");
        var measured = WorkflowVisionAlgorithmInvocation.Invoke(context, node.Algorithm, "managed.3d-gap-flush",
            (IGapFlushMeasurer algorithm) => algorithm.Measure(profile, node.Options()), cancellationToken)
            ?? throw new InvalidOperationException("间隙面差返回空结果。");
        var result = new WorkflowGapFlush(frame.FrameId, measured, profile, node.Judge(measured));
        var scene = Vision3DScenes.FromHeightMap(map, null, "截面线", Vision3DScenes.ProfileLine(map.HeightMap, profile, null));
        return Polyfill.FromResult(NodeExecutionResult.Continue(output: result, projection: Vision3DScenes.Stage(context, frame, result, scene)));
    }
}
