using System.ComponentModel;
using System.Globalization;
using DP.Vision;
using DP.Vision.Algorithms;

namespace DP.WorkFlow;

/// <summary>
/// 高度阈值分割：选出高度在下限~上限内的点（或无效点），输出与高度图同帧的区域。
/// 结果就是二维的区域结果，可以直接接连通域筛选、区域运算，或作为其它节点的上游区域掩膜——凸起、凹坑、异物、缺料都这样检。
/// </summary>
[WorkflowNode("Vision3D.HeightThreshold", DisplayName = "高度阈值分割", Category = WorkflowVision3DCategories.Processing, OutputType = typeof(RegionAnalysisResult))]
[WorkflowOutputPorts(WorkflowPorts.Success, FailurePort = true)]
public sealed class VisionHeightThresholdNodeModel : AnalyzeVisionHeightMapNodeModel, IWorkflowVisionAlgorithmNode
{
    /// <summary>实现选择。</summary>
    [Browsable(false)]
    public VisionAlgorithmSelection Algorithm { get; set; } = new() { ImplementationId = "managed.3d-height-threshold" };
    /// <inheritdoc/>
    public IReadOnlyList<WorkflowVisionAlgorithmSlot> GetAlgorithmSlots() => new[] { new WorkflowVisionAlgorithmSlot("algorithm", typeof(IHeightThresholder), Algorithm) };
    /// <inheritdoc/>
    public override string NodeType => "Vision3D.HeightThreshold";

    /// <summary>基准面。</summary>
    [WorkflowProperty("基准面", "可选：绑定同一高度图上的基准面拟合结果；阈值改为到基准面的垂直距离（高于为正）。倾斜放置的工件必须用它。", Category = "输入")]
    public WorkflowInput<WorkflowPlaneFit> ReferencePlane { get; set; } = WorkflowInput<WorkflowPlaneFit>.FromLiteral(null);
    /// <summary>选无效点。</summary>
    [WorkflowProperty("选无效点", "开启时改为选出没有数据的点（无回波、遮挡），用于查缺料或数据缺失；忽略上下限。", Category = "阈值")]
    public bool SelectInvalid { get; set; }
    /// <summary>启用下限。</summary>
    [WorkflowProperty("启用下限", "关闭时下侧不限。", Category = "阈值")]
    [WorkflowPropertyVisibleWhen(nameof(SelectInvalid), "False")]
    public bool UseLower { get; set; } = true;
    /// <summary>下限。</summary>
    [WorkflowProperty("下限", "高度不低于它的点被选中（含边界）；查凸起时填允许的最大高度。", Category = "阈值")]
    [WorkflowPropertyVisibleWhen(nameof(UseLower), "True")]
    public double Lower { get; set; } = .1;
    /// <summary>启用上限。</summary>
    [WorkflowProperty("启用上限", "关闭时上侧不限；查凹坑时只开上限。", Category = "阈值")]
    [WorkflowPropertyVisibleWhen(nameof(SelectInvalid), "False")]
    public bool UseUpper { get; set; }
    /// <summary>上限。</summary>
    [WorkflowProperty("上限", "高度不高于它的点被选中（含边界）。", Category = "阈值")]
    [WorkflowPropertyVisibleWhen(nameof(UseUpper), "True")]
    public double Upper { get; set; } = -.1;

    /// <summary>阈值参数（不含基准面）。</summary>
    public HeightThresholdOptions Options(VisionPlane? reference) => new()
    {
        SelectInvalid = SelectInvalid,
        Lower = !SelectInvalid && UseLower ? Lower : null,
        Upper = !SelectInvalid && UseUpper ? Upper : null,
        Reference = reference
    };

    /// <inheritdoc/>
    public override IReadOnlyList<string> ValidateConfiguration()
    {
        var errors = base.ValidateConfiguration().ToList();
        if (!IsBoundOrEmpty(ReferencePlane)) errors.Add("基准面只能绑定或留空。");
        if (!SelectInvalid)
        {
            if (!UseLower && !UseUpper) errors.Add("至少启用下限或上限。");
            if (UseLower && !Polyfill.IsFinite(Lower) || UseUpper && !Polyfill.IsFinite(Upper)) errors.Add("阈值必须为有限数。");
            if (UseLower && UseUpper && Lower > Upper) errors.Add("下限不能大于上限。");
        }
        return errors;
    }
}

/// <summary>执行高度阈值分割。</summary>
public sealed class VisionHeightThresholdNodeHandler : WorkflowSideEffectFreeNodeHandler<VisionHeightThresholdNodeModel>
{
    /// <inheritdoc />
    protected override IEnumerable<WorkflowRuntimeCapabilityRequirement> GetRequiredCapabilities(VisionHeightThresholdNodeModel node) =>
        new[] { WorkflowRuntimeCapabilityRequirement.Require<IHeightThresholder>() };

    /// <inheritdoc/>
    protected override ValueTask<NodeExecutionResult> ExecuteAsync(VisionHeightThresholdNodeModel node, IWorkflowNodeExecutionContext context, CancellationToken cancellationToken)
    {
        var frame = context.ResolveInput(node.Frame) ?? throw new InvalidOperationException("输入图像为空。");
        var map = node.ResolveHeightMap(context, frame);
        var plane = Vision3DInputs.Plane(context, node.ReferencePlane, frame);
        var range = node.ResolveRange(frame, context, cancellationToken);
        var limit = node.FullImage && node.Regions.Count == 0 && range.Region is null ? null : range.ToRegion(cancellationToken);
        var selected = WorkflowVisionAlgorithmInvocation.Invoke(context, node.Algorithm, "managed.3d-height-threshold",
            (IHeightThresholder algorithm) => algorithm.Threshold(map.HeightMap, node.Options(plane), limit, cancellationToken), cancellationToken)
            ?? throw new InvalidOperationException("高度阈值分割返回空结果。");
        var result = new RegionAnalysisResult(frame.FrameId, map.Width, map.Height, selected.Region);
        if (range.Coordinates is not null) result = result.InCoordinates(range.Coordinates);
        var scene = Vision3DScenes.FromHeightMap(map, selected.Region, $"高亮：分割出的 {selected.SelectedCount} 个点", Vision3DScenes.Plane(map.HeightMap, plane));
        return Polyfill.FromResult(NodeExecutionResult.Continue(output: result, projection: Vision3DScenes.Stage(context, frame, result, scene)));
    }
}

/// <summary>截面判定量。</summary>
public enum EProfileStatistic
{
    /// <summary>峰谷值（最高 − 最低）。</summary>
    [Description("峰谷值")] PeakToValley = 0,
    /// <summary>最高。</summary>
    [Description("最高")] Max = 1,
    /// <summary>最低。</summary>
    [Description("最低")] Min = 2,
    /// <summary>均值。</summary>
    [Description("均值")] Mean = 3
}

/// <summary>截面上的一个点（结果表格一行一个）。</summary>
public sealed class WorkflowProfilePoint
{
    public WorkflowProfilePoint(HeightProfileSample sample) { Distance = sample.Distance; Height = sample.Height; Position = sample.Position; }
    /// <summary>沿线距离。</summary>
    [DisplayName("距离")] public double Distance { get; }
    /// <summary>高度；无效为 NaN。</summary>
    [DisplayName("高度值")] public double Height { get; }
    /// <summary>图像坐标，用于点选高亮。</summary>
    [DisplayName("位置")] public PointD Position { get; }
}

/// <summary>截面曲线上的一条辅助线段（如拟合的表面直线），按“距离—高度”坐标。</summary>
/// <param name="FromDistance">起点距离。</param><param name="FromHeight">起点高度。</param><param name="ToDistance">终点距离。</param><param name="ToHeight">终点高度。</param><param name="Label">说明。</param>
public sealed record WorkflowProfileGuide(double FromDistance, double FromHeight, double ToDistance, double ToHeight, string Label);

/// <summary>截面曲线上的一条竖直标记（如找到的边缘）。</summary>
/// <param name="Distance">沿截面距离。</param><param name="Label">标签。</param>
public sealed record WorkflowProfileMarker(double Distance, string Label);

/// <summary>节点输出带截面曲线：编辑器为它显示“截面曲线”分页。</summary>
public interface IWorkflowHeightProfileNode { }

/// <summary>可在“截面曲线”分页显示的结果。</summary>
public interface IWorkflowHeightProfileFact
{
    /// <summary>截面采样（按距离递增）。</summary>
    IReadOnlyList<WorkflowProfilePoint> Points { get; }
    /// <summary>高度单位。</summary>
    string Unit { get; }
    /// <summary>摘要。</summary>
    string Summary { get; }
    /// <summary>辅助线段。</summary>
    IReadOnlyList<WorkflowProfileGuide> Guides { get; }
    /// <summary>竖直标记。</summary>
    IReadOnlyList<WorkflowProfileMarker> Markers { get; }
}

/// <summary>截面轮廓结果。</summary>
public sealed class WorkflowHeightProfile : IWorkflowVisionFrameFact, IVisionDisplayFact, IWorkflowHeightProfileFact
{
    internal WorkflowHeightProfile(string frameId, HeightProfile profile, EProfileStatistic statistic, IReadOnlyList<string> reasons)
    {
        FrameId = frameId; Profile = profile; Statistic = statistic; Reasons = reasons;
        Points = profile.Samples.Select(s => new WorkflowProfilePoint(s)).ToArray();
    }

    /// <summary>引擎结果。</summary>
    [Browsable(false)] internal HeightProfile Profile { get; }
    /// <inheritdoc/>
    [DisplayName("帧标识")] public string FrameId { get; }
    /// <summary>判定。</summary>
    [DisplayName("判定")] public bool Passed => Reasons.Count == 0;
    /// <summary>NG 原因。</summary>
    [DisplayName("NG原因")] public IReadOnlyList<string> Reasons { get; }
    /// <summary>判定量。</summary>
    [DisplayName("判定量")] public EProfileStatistic Statistic { get; }
    /// <summary>判定值。</summary>
    [DisplayName("判定值")] public double Value => Pick(Profile, Statistic);
    /// <summary>截面长度。</summary>
    [DisplayName("截面长度")] public double Length => Profile.Length;
    /// <summary>有效比例。</summary>
    [DisplayName("有效比例")] public double ValidRatio => Profile.ValidRatio;
    /// <summary>最低。</summary>
    [DisplayName("最低")] public double Min => Profile.Min;
    /// <summary>最高。</summary>
    [DisplayName("最高")] public double Max => Profile.Max;
    /// <summary>均值。</summary>
    [DisplayName("均值")] public double Mean => Profile.Mean;
    /// <summary>峰谷值。</summary>
    [DisplayName("峰谷值")] public double PeakToValley => Profile.PeakToValley;
    /// <summary>是否相对基准面。</summary>
    [DisplayName("相对基准面")] public bool RelativeToReference => Profile.RelativeToReference;
    /// <summary>单位。</summary>
    [DisplayName("单位")] public string Unit => Profile.Unit;
    /// <summary>采样点。</summary>
    [DisplayName("采样点")] public IReadOnlyList<WorkflowProfilePoint> Points { get; }
    IReadOnlyList<WorkflowProfileGuide> IWorkflowHeightProfileFact.Guides => Array.Empty<WorkflowProfileGuide>();
    IReadOnlyList<WorkflowProfileMarker> IWorkflowHeightProfileFact.Markers => Array.Empty<WorkflowProfileMarker>();
    /// <inheritdoc/>
    [DisplayName("显示图形")] public IReadOnlyList<VisionDisplayItem> DisplayItems
    {
        get
        {
            var tone = Passed ? EVisionDisplayTone.Ok : EVisionDisplayTone.Ng;
            return Profile.DisplayItems.Select(item => item.WithTone(tone)).ToArray();
        }
    }
    /// <inheritdoc/>
    [DisplayName("摘要")] public string Summary => (Passed ? "OK：" : "NG：" + string.Join("；", Reasons) + "。") + Profile.Summary;

    internal static double Pick(HeightProfile p, EProfileStatistic statistic) => statistic switch
    {
        EProfileStatistic.Max => p.Max, EProfileStatistic.Min => p.Min, EProfileStatistic.Mean => p.Mean, _ => p.PeakToValley
    };
}

/// <summary>
/// 截面轮廓：在高度图上画一个矩形（可旋转），沿长边方向取截面，短边宽度内的平行线取平均抑制噪声；
/// 输出“距离—高度”曲线与最高/最低/峰谷/均值，可按上下限判 OK/NG。用于台阶、槽深、焊缝余高、翘曲等截面尺寸。
/// </summary>
[WorkflowNode("Vision3D.MeasureProfile", DisplayName = "截面轮廓", Category = WorkflowVision3DCategories.Measurement, OutputType = typeof(WorkflowHeightProfile))]
[WorkflowOutputPorts(WorkflowPorts.Success, FailurePort = true)]
public sealed class MeasureVisionProfileNodeModel : AnalyzeVisionHeightMapNodeModel, IWorkflowVisionAlgorithmNode, IWorkflowHeightProfileNode
{
    /// <summary>实现选择。</summary>
    [Browsable(false)]
    public VisionAlgorithmSelection Algorithm { get; set; } = new() { ImplementationId = "managed.3d-profile" };
    /// <inheritdoc/>
    public IReadOnlyList<WorkflowVisionAlgorithmSlot> GetAlgorithmSlots() => new[] { new WorkflowVisionAlgorithmSlot("algorithm", typeof(IHeightProfiler), Algorithm) };
    /// <inheritdoc/>
    public override string NodeType => "Vision3D.MeasureProfile";

    /// <summary>基准面。</summary>
    [WorkflowProperty("基准面", "可选：绑定同一高度图上的基准面拟合结果；截面高度改为到基准面的垂直距离。", Category = "输入")]
    public WorkflowInput<WorkflowPlaneFit> ReferencePlane { get; set; } = WorkflowInput<WorkflowPlaneFit>.FromLiteral(null);
    /// <summary>采样间隔。</summary>
    [WorkflowProperty("采样间隔(像素)", "沿截面方向的采样间隔，0.05..100。", Category = "截面", Advanced = true)]
    public double Step { get; set; } = 1;
    /// <summary>判定量。</summary>
    [WorkflowProperty("判定量", "用哪个统计量判定。", Category = "判定")]
    public EProfileStatistic Statistic { get; set; }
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
    [WorkflowProperty("有效比例下限(%)", "截面有效点比例低于它判 NG；0 表示不判。", Category = "判定", Advanced = true)]
    public double MinimumValidPercent { get; set; } = 50;

    /// <summary>新建节点的占位截面（图像中部水平一条，带宽 5 像素）。</summary>
    public MeasureVisionProfileNodeModel()
    {
        Regions.Add(new WorkflowVisionRoi { Id = "profile", Shape = EWorkflowVisionRoiShape.Rectangle, CenterX = 100, CenterY = 50, Width = 160, Height = 5 });
    }

    /// <inheritdoc/>
    [Browsable(false), System.Text.Json.Serialization.JsonIgnore]
    public override bool SupportsRegionMask => false;

    /// <summary>新建节点首次拿到图像时，把占位截面移到图像中部、长度取图宽的 60%。</summary>
    public override bool FitPlaceholderRange(int imageWidth, int imageHeight)
    {
        if (Coordinates is not null || Regions.Count != 1 || Regions[0] is not { Id: "profile", CenterX: 100, CenterY: 50, Width: 160, Height: 5, Angle: 0 } roi) return false;
        roi.CenterX = imageWidth / 2.0; roi.CenterY = imageHeight / 2.0; roi.Width = Math.Max(2, Math.Round(imageWidth * .6)); roi.Height = 5;
        return true;
    }

    /// <summary>截面矩形：唯一启用的包含矩形 ROI。</summary>
    internal WorkflowVisionRoi PathRoi() => Regions.Single(r => r.Enabled && !r.Exclude);

    /// <summary>由矩形得到截面：沿长边，短边为带宽。</summary>
    public static (PointD Start, PointD End, double Band) Path(double cx, double cy, double width, double height, double angle)
    {
        bool alongWidth = width >= height;
        double length = alongWidth ? width : height, band = alongWidth ? height : width;
        double ux = alongWidth ? Math.Cos(angle) : -Math.Sin(angle), uy = alongWidth ? Math.Sin(angle) : Math.Cos(angle);
        return (new PointD(cx - ux * length / 2, cy - uy * length / 2), new PointD(cx + ux * length / 2, cy + uy * length / 2), band);
    }

    /// <summary>判定。</summary>
    public IReadOnlyList<string> Judge(HeightProfile profile)
    {
        var reasons = new List<string>();
        if (profile.ValidCount == 0) reasons.Add("截面上没有有效点");
        else if (MinimumValidPercent > 0 && profile.ValidRatio * 100 < MinimumValidPercent)
            reasons.Add(string.Format(CultureInfo.InvariantCulture, "有效比例 {0:F1}% < {1:G4}%", profile.ValidRatio * 100, MinimumValidPercent));
        if (JudgeLimits && profile.ValidCount > 0)
        {
            double value = WorkflowHeightProfile.Pick(profile, Statistic);
            if (value < Lower) reasons.Add(string.Format(CultureInfo.InvariantCulture, "{0:G5} < 下限 {1:G5}", value, Lower));
            else if (value > Upper) reasons.Add(string.Format(CultureInfo.InvariantCulture, "{0:G5} > 上限 {1:G5}", value, Upper));
        }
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
        if (!IsBoundOrEmpty(ReferencePlane)) errors.Add("基准面只能绑定或留空。");
        if (!(Step >= .05) || Step > 100) errors.Add("采样间隔必须在0.05..100像素。");
        if (!Polyfill.IsDefined(Statistic)) errors.Add("判定量无效。");
        if (JudgeLimits && (!Polyfill.IsFinite(Lower) || !Polyfill.IsFinite(Upper) || Lower > Upper)) errors.Add("下限必须不大于上限。");
        if (!(MinimumValidPercent >= 0) || MinimumValidPercent > 100) errors.Add("有效比例下限必须在0..100%。");
        return errors;
    }
}

/// <summary>执行截面轮廓。</summary>
public sealed class MeasureVisionProfileNodeHandler : WorkflowSideEffectFreeNodeHandler<MeasureVisionProfileNodeModel>
{
    /// <inheritdoc />
    protected override IEnumerable<WorkflowRuntimeCapabilityRequirement> GetRequiredCapabilities(MeasureVisionProfileNodeModel node) =>
        new[] { WorkflowRuntimeCapabilityRequirement.Require<IHeightProfiler>() };

    /// <inheritdoc/>
    protected override ValueTask<NodeExecutionResult> ExecuteAsync(MeasureVisionProfileNodeModel node, IWorkflowNodeExecutionContext context, CancellationToken cancellationToken)
    {
        var frame = context.ResolveInput(node.Frame) ?? throw new InvalidOperationException("输入图像为空。");
        var map = node.ResolveHeightMap(context, frame);
        var plane = Vision3DInputs.Plane(context, node.ReferencePlane, frame);
        var roi = node.PathRoi();
        var (start, end, band) = MeasureVisionProfileNodeModel.Path(roi.CenterX, roi.CenterY, roi.Width, roi.Height, roi.Angle);
        if (node.ResolveCoordinates(frame, context) is { } coordinates)
        {
            // 随动：截面端点按本帧坐标系映射到原图，带宽按相似变换的比例缩放。
            var m = coordinates.LocalToImage;
            PointD Map(PointD p) => new(m.M11 * p.X + m.M12 * p.Y + m.Tx, m.M21 * p.X + m.M22 * p.Y + m.Ty);
            start = Map(start); end = Map(end); band *= coordinates.SimilarityScale;
        }
        var options = new HeightProfileOptions { Step = node.Step, BandWidth = Math.Max(1, (int)Math.Round(band)), Reference = plane };
        var profile = WorkflowVisionAlgorithmInvocation.Invoke(context, node.Algorithm, "managed.3d-profile",
            (IHeightProfiler algorithm) => algorithm.Extract(map.HeightMap, start, end, options, cancellationToken), cancellationToken)
            ?? throw new InvalidOperationException("截面轮廓返回空结果。");
        var result = new WorkflowHeightProfile(frame.FrameId, profile, node.Statistic, node.Judge(profile));
        var scene = Vision3DScenes.FromHeightMap(map, null, "截面线", Vision3DScenes.ProfileLine(map.HeightMap, profile, plane), Vision3DScenes.Plane(map.HeightMap, plane));
        return Polyfill.FromResult(NodeExecutionResult.Continue(output: result, projection: Vision3DScenes.Stage(context, frame, result, scene)));
    }
}

/// <summary>三维节点共用的可选输入解析。</summary>
internal static class Vision3DInputs
{
    /// <summary>解析可选基准面并确认同帧；未绑定为空。</summary>
    public static VisionPlane? Plane(IWorkflowNodeExecutionContext context, WorkflowInput<WorkflowPlaneFit> input, ImageFrame frame)
    {
        if (!AnalyzeVisionHeightMapNodeModel.IsBound(input)) return null;
        var fit = context.ResolveInput(input) ?? throw new InvalidOperationException("基准面为空。");
        if (fit.FrameId != frame.FrameId) throw new InvalidOperationException("基准面来自另一张高度图，禁止混帧。");
        return fit.Plane;
    }
}

/// <summary>高度图节点的点云页场景：高度图按需转点云，叠加基准面、截面线等。</summary>
internal static class Vision3DScenes
{
    /// <summary>基准面网格颜色。</summary>
    public const int PlaneColor = 0x00E5FF;
    /// <summary>裁剪盒颜色。</summary>
    public const int BoxColor = 0xFFD000;
    /// <summary>截面线颜色。</summary>
    public const int ProfileColor = 0xFF40FF;

    /// <summary>由高度图生成的场景（点云在点云页第一次显示时才转换）。</summary>
    public static WorkflowPointCloudScene FromHeightMap(WorkflowHeightMap map, RegionGeometry? focus, string caption, params PointCloudOverlay?[] overlays)
    {
        var heightMap = map.HeightMap; string frameId = map.FrameId, sourceId = map.Display.SourceId;
        return new WorkflowPointCloudScene(() => new WorkflowPointCloud(frameId, sourceId, heightMap.ToPointCloud(), "由高度图转换"),
            focus, overlays.Where(o => o is not null)!, caption);
    }

    /// <summary>覆盖整张高度图 XY 范围的基准面网格。</summary>
    public static PointCloudOverlay? Plane(VisionHeightMap map, VisionPlane? plane) => plane is null ? null
        : PointCloudOverlay.PlaneGrid(plane, map.OffsetX, map.OffsetY, map.OffsetX + (map.Width - 1) * map.ScaleX, map.OffsetY + (map.Height - 1) * map.ScaleY, PlaneColor);

    /// <summary>登记二维结果和点云页场景。</summary>
    public static IWorkflowNodeOutputProjection? Stage(IWorkflowNodeExecutionContext context, ImageFrame frame, object result, WorkflowPointCloudScene scene) =>
        WorkflowVisionFrameScope.Combine(WorkflowVisionFrameScope.Stage(context, frame, result), WorkflowVisionFrameScope.StagePointCloudScene(context, scene));

    /// <summary>截面线的三维折线：采样点像素位置换成世界 XY，高度为相对基准面时换回绝对 Z；无效采样断开折线。</summary>
    public static PointCloudOverlay ProfileLine(VisionHeightMap map, HeightProfile profile, VisionPlane? reference)
    {
        var points = new List<Point3D>(profile.Samples.Count);
        foreach (var sample in profile.Samples)
        {
            double x = map.OffsetX + (sample.Position.X - .5) * map.ScaleX, y = map.OffsetY + (sample.Position.Y - .5) * map.ScaleY, h = sample.Height;
            double z = profile.RelativeToReference && reference is not null ? reference.ZAt(x, y) + h / reference.NormalZ : h;
            points.Add(new Point3D(x, y, z));
        }
        return PointCloudOverlay.Polyline(points, ProfileColor, "截面");
    }
}