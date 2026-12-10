using System.ComponentModel;
using DP.Vision;
using DP.Vision.Algorithms;
using DP.Vision.Tools;

namespace DP.WorkFlow;

/// <summary>
/// 找线、找圆的共同部分：在图像页画的搜索ROI上排布多把卡尺，每把取一个边缘点，再鲁棒拟合。
/// 绑定坐标系后搜索ROI随工件移动旋转，长度类参数为业务单位。
/// </summary>
public abstract class FindVisionShapeNodeModel : AnalyzeVisionFrameNodeModel, IWorkflowVisionAlgorithmNode
{
    /// <inheritdoc/>
    public override bool HasDedicatedRangeEditor => true;
    /// <inheritdoc/>
    public override bool UsesLocalDistances => true;
    /// <inheritdoc/>
    public override string? NoImageHint => "还没有图像：先运行一次流程取图，再在图上调整搜索范围；新建节点已带默认搜索范围，取到图像后自动居中。";
    /// <inheritdoc/>
    public override bool FitPlaceholderRange(int imageWidth, int imageHeight) => FitPlaceholderSearchRoi(imageWidth, imageHeight);
    /// <inheritdoc/>
    public override Action? PrepareCoordinateRemap(VisionLocalRemap remap) => () => ScaleLocal(remap);

    /// <summary>换算卡尺与拟合的长度参数；搜索ROI随 Regions 由调用方换算。派生类追加自己的长度和角度参数。</summary>
    /// <param name="remap">换算规则。</param>
    protected internal virtual void ScaleLocal(VisionLocalRemap remap)
    {
        var ratio = remap.Ratio;
        BandSampleStep *= ratio; MinimumSeparation *= ratio; DistanceThreshold *= ratio; MinimumPairWidth *= ratio; MaximumPairWidth *= ratio;
    }

    /// <summary>卡尺实现选择。</summary>
    [Browsable(false)]
    public VisionAlgorithmSelection CaliperAlgorithm { get; set; } = new() { ImplementationId = "managed.caliper" };
    /// <summary>拟合实现选择。</summary>
    [Browsable(false)]
    public abstract VisionAlgorithmSelection FitterAlgorithm { get; set; }
    /// <summary>拟合能力契约。</summary>
    protected abstract Type FitterContract { get; }
    /// <inheritdoc/>
    public IReadOnlyList<WorkflowVisionAlgorithmSlot> GetAlgorithmSlots() => new[]
    {
        new WorkflowVisionAlgorithmSlot("caliper", typeof(ICaliperMeasurer), CaliperAlgorithm),
        new WorkflowVisionAlgorithmSlot("fitter", FitterContract, FitterAlgorithm)
    };
    /// <inheritdoc/>
    public override EWorkflowVisionRange RangeCapability => EWorkflowVisionRange.Region;
    /// <summary>搜索ROI只定义几何，不叠加区域掩膜。</summary>
    public override bool SupportsRegionMask => false;

    /// <summary>卡尺数量。</summary>
    [WorkflowProperty("卡尺数量", "沿搜索范围均匀排布的卡尺数，3..256。", Category = "卡尺")]
    public int CaliperCount { get; set; } = 10;
    /// <summary>每把卡尺的垂直采样半宽。</summary>
    [WorkflowProperty("采样半宽", "每把卡尺垂直于扫描方向的单侧采样步数0..63，实际半宽=半宽×间隔。", Category = "卡尺")]
    public int HalfWidth { get; set; } = 2;
    /// <summary>垂直采样间隔；绑定坐标系时为业务单位。</summary>
    [WorkflowProperty("垂直采样间隔", "原图有效间隔须在0.1..10像素；绑定坐标系时为业务单位。", Category = "卡尺", Advanced = true)]
    public double BandSampleStep { get; set; } = 1;
    /// <summary>最小绝对灰度梯度。</summary>
    [WorkflowProperty("最小梯度", "绝对灰度变化/像素，低于此值不算边缘。", Category = "边缘")]
    public double MinimumGradient { get; set; } = 5;
    /// <summary>边缘极性。</summary>
    [WorkflowProperty("边缘极性", "沿扫描方向判断明暗变化。", Category = "边缘")]
    public ECaliperPolarity Polarity { get; set; }
    /// <summary>每把卡尺取哪条边。</summary>
    [WorkflowProperty("边缘选择", "一把卡尺找到多条边（边缘对模式为多对）时取哪一条（对）。", Category = "边缘")]
    public EVisionEdgeChoice EdgeChoice { get; set; }
    /// <summary>边缘模式。</summary>
    [WorkflowProperty("边缘模式", "单边缘：每把卡尺取一个边缘点拟合；边缘对：每把卡尺取一对相邻、极性相反的边缘，用中点拟合中心线/中心圆并输出各卡尺宽度。边缘对模式下“边缘极性”指第一个边缘。", Category = "边缘", Advanced = true)]
    public EVisionCaliperEdgeMode EdgeMode { get; set; }
    /// <summary>边缘对最小宽度；绑定坐标系时为业务单位。</summary>
    [WorkflowPropertyVisibleWhen(nameof(EdgeMode), nameof(EVisionCaliperEdgeMode.Pair))]
    [WorkflowProperty("最小宽度", "边缘对宽度下限（含）；原图像素，绑定坐标系时为业务单位。", Category = "边缘对")]
    public double MinimumPairWidth { get; set; }
    /// <summary>边缘对最大宽度；绑定坐标系时为业务单位。</summary>
    [WorkflowPropertyVisibleWhen(nameof(EdgeMode), nameof(EVisionCaliperEdgeMode.Pair))]
    [WorkflowProperty("最大宽度", "边缘对宽度上限（含）；原图像素，绑定坐标系时为业务单位。", Category = "边缘对")]
    public double MaximumPairWidth { get; set; } = 1000;
    /// <summary>边缘最小间距；绑定坐标系时为业务单位。</summary>
    [WorkflowProperty("边缘最小间距", "同一把卡尺内梯度强者优先的非极大抑制距离；原图像素，绑定坐标系时为业务单位。", Category = "边缘", Advanced = true)]
    public double MinimumSeparation { get; set; } = 2;
    /// <summary>内点距离阈值；绑定坐标系时为业务单位。</summary>
    [WorkflowProperty("内点距离阈值", "边缘点到拟合结果的距离不超过此值才算内点；原图像素，绑定坐标系时为业务单位。", Category = "拟合")]
    public double DistanceThreshold { get; set; } = 1;
    /// <summary>拟合时剔除的点数。</summary>
    [WorkflowProperty("忽略点数", "拟合时按残差从大到小剔除的点数（逐个剔除并重新拟合），用于排除毛刺、缺口等干扰；被剔除的点显示为忽略点。0..卡尺数量−最少内点。", Category = "拟合", Advanced = true)]
    public int IgnoreCount { get; set; }
    /// <summary>最少内点数。</summary>
    [WorkflowProperty("最少内点", "至少3，内点不足时执行失败。", Category = "拟合", Advanced = true)]
    public int MinimumInliers { get; set; } = 3;

    /// <inheritdoc/>
    public override IReadOnlyList<string> ValidateConfiguration()
    {
        var errors = base.ValidateConfiguration().ToList();
        if (!FullImage) errors.Add("搜索范围只使用图像页绘制的ROI。");
        if (CaliperCount < 3 || CaliperCount > 256) errors.Add("卡尺数量必须为3..256。");
        if (HalfWidth < 0 || HalfWidth > 63) errors.Add("采样半宽必须为0..63。");
        if (!Polyfill.IsFinite(BandSampleStep) || BandSampleStep <= 0) errors.Add("垂直采样间隔必须为正数。");
        if (!Polyfill.IsFinite(MinimumGradient) || MinimumGradient <= 0) errors.Add("最小梯度必须为正数。");
        if (!Polyfill.IsFinite(MinimumSeparation) || MinimumSeparation <= 0) errors.Add("边缘最小间距必须为正数。");
        if (!Polyfill.IsFinite(DistanceThreshold) || DistanceThreshold <= 0) errors.Add("内点距离阈值必须为正数。");
        if (MinimumInliers < 3 || MinimumInliers > CaliperCount) errors.Add("最少内点必须为3到卡尺数量之间。");
        if (IgnoreCount < 0 || IgnoreCount > CaliperCount - MinimumInliers) errors.Add("忽略点数必须为0到（卡尺数量−最少内点）之间。");
        if (!Polyfill.IsDefined(EdgeMode) || !Polyfill.IsFinite(MinimumPairWidth) || !Polyfill.IsFinite(MaximumPairWidth) || MinimumPairWidth < 0 || MaximumPairWidth <= MinimumPairWidth)
            errors.Add("边缘对宽度范围无效：最小宽度 ≥ 0 且小于最大宽度。");
        return errors;
    }

    /// <summary>新建节点的默认搜索ROI标识；拿到第一张图像前用占位尺寸，便于在没有图像时也能通过校验。</summary>
    internal const string DefaultRoiId = "search";

    /// <summary>新建节点的占位搜索ROI（还没有图像时使用）。</summary>
    protected abstract WorkflowVisionRoi PlaceholderRoi();

    /// <summary>按图像尺寸给出合适的默认搜索ROI（居中）。</summary>
    protected abstract WorkflowVisionRoi DefaultRoi(int imageWidth, int imageHeight);

    /// <summary>
    /// 搜索ROI为空或仍是新建时的占位值时，按首张图像尺寸改为居中的默认搜索ROI；用户改过或绑定坐标系时不动。
    /// </summary>
    /// <param name="imageWidth">图像宽度。</param><param name="imageHeight">图像高度。</param>
    /// <returns>修改了搜索ROI时返回 <see langword="true"/>。</returns>
    public bool FitPlaceholderSearchRoi(int imageWidth, int imageHeight)
    {
        if (Coordinates is not null || imageWidth < 8 || imageHeight < 8) return false;
        // 旧配方没有搜索范围时也补一个居中的默认范围，便于直接在图上拖动调整。
        if (Regions is null || Regions.Count == 0) { Regions = new() { DefaultRoi(imageWidth, imageHeight) }; return true; }
        if (Regions.Count != 1 || !SameRoi(Regions[0], PlaceholderRoi())) return false;
        Regions = new() { DefaultRoi(imageWidth, imageHeight) };
        return true;
    }

    private static bool SameRoi(WorkflowVisionRoi a, WorkflowVisionRoi b) => a.Id == b.Id && a.Shape == b.Shape && a.Enabled == b.Enabled
        && a.Exclude == b.Exclude && a.CenterX == b.CenterX && a.CenterY == b.CenterY && a.Width == b.Width && a.Height == b.Height && a.Angle == b.Angle;

    /// <summary>唯一启用的包含ROI，且是指定形状；绑定坐标系时为业务坐标表达。</summary>
    internal T SearchRoi<T>(EWorkflowVisionRoiShape shape, string message) where T : Geometry
    {
        var enabled = Regions?.Where(r => r.Enabled).ToArray() ?? [];
        if (enabled.Length != 1 || enabled[0].Exclude || enabled[0].Shape != shape) throw new InvalidOperationException(message);
        return (T)enabled[0].ToGeometry();
    }

    /// <summary>
    /// 按当前搜索ROI排布的各把卡尺（原图像素），供执行和图像页预览；排布由 Vision 工具层 <see cref="VisionCaliperLayout"/> 完成。
    /// 搜索ROI或参数无效时抛出 <see cref="InvalidOperationException"/>。
    /// </summary>
    /// <param name="coordinates">本帧坐标系；未绑定时为空。</param>
    public IReadOnlyList<VisionCaliperScan> CaliperScans(VisionCoordinateSystem? coordinates = null)
    {
        try { return Layout(coordinates, HalfWidth * BandSampleStep * (coordinates?.SimilarityScale ?? 1)).SelectMany(side => side).ToArray(); }
        catch (ArgumentException error) { throw new InvalidOperationException(error.Message, error); }
    }

    /// <summary>把搜索ROI换算到原图后交给 <see cref="VisionCaliperLayout"/> 排布；找矩形按边分组，其余只有一组。</summary>
    /// <param name="coordinates">本帧坐标系。</param><param name="halfBand">原图单侧带宽。</param>
    internal abstract IReadOnlyList<IReadOnlyList<VisionCaliperScan>> Layout(VisionCoordinateSystem? coordinates, double halfBand);

    /// <summary>节点参数换算到原图后的取点参数；无效时抛出 <see cref="InvalidOperationException"/>。</summary>
    internal VisionCaliperProbeOptions ProbeOptions(VisionCoordinateSystem? coordinates)
    {
        var errors = ValidateConfiguration();
        if (errors.Count > 0) throw new InvalidOperationException(string.Join("；", errors));
        double scale = coordinates?.SimilarityScale ?? 1;
        try
        {
            return new VisionCaliperProbeOptions(HalfWidth, BandSampleStep * scale, MinimumGradient, Polarity, EdgeChoice, EdgeMode,
                MinimumPairWidth * scale, MaximumPairWidth * scale, MinimumSeparation * scale);
        }
        catch (ArgumentException error) { throw new InvalidOperationException(error.Message, error); }
    }

    /// <summary>节点参数换算到原图后的拟合参数。</summary>
    internal VisionShapeFitOptions FitOptions(VisionCoordinateSystem? coordinates)
    {
        try { return new VisionShapeFitOptions(DistanceThreshold * (coordinates?.SimilarityScale ?? 1), IgnoreCount, MinimumInliers); }
        catch (ArgumentException error) { throw new InvalidOperationException(error.Message, error); }
    }

    /// <summary>业务坐标点换算到原图；未绑定坐标系时原样返回。</summary>
    protected static PointD ToImage(PointD point, VisionCoordinateSystem? coordinates)
    {
        if (coordinates is null) return point;
        var image = coordinates.LocalToImage.Map(new Coordinate2D(point.X, point.Y));
        return new PointD(image.X, image.Y);
    }
}

/// <summary>在矩形搜索框内找直线：卡尺沿框的宽度方向排布，沿高度方向扫描。</summary>
[WorkflowNode("Vision.FindLine", DisplayName = "找线", Category = WorkflowVisionCategories.Measurement,
    Description = "在矩形搜索框内排布多把卡尺找边缘点，鲁棒拟合直线。", OutputType = typeof(VisionFindLineResult), Icon = "line")]
[WorkflowOutputPorts(WorkflowPorts.Success, FailurePort = true)]
public sealed class FindVisionLineNodeModel : FindVisionShapeNodeModel
{
    private const string BoxMessage = "请在图像页绘制一个矩形搜索框（只能有一个，且不能是排除ROI）；卡尺沿框的宽度方向排布、沿高度方向扫描。";
    /// <summary>新建时带一个占位搜索框，首次拿到图像时自动居中。</summary>
    public FindVisionLineNodeModel() => Regions = new() { PlaceholderRoi() };
    /// <inheritdoc/>
    public override string NodeType => "Vision.FindLine";
    /// <inheritdoc/>
    protected override WorkflowVisionRoi PlaceholderRoi() => new()
    { Id = DefaultRoiId, Shape = EWorkflowVisionRoiShape.Rectangle, CenterX = 320, CenterY = 240, Width = 240, Height = 80 };
    /// <inheritdoc/>
    protected override WorkflowVisionRoi DefaultRoi(int imageWidth, int imageHeight) => new()
    {
        Id = DefaultRoiId, Shape = EWorkflowVisionRoiShape.Rectangle, CenterX = imageWidth / 2d, CenterY = imageHeight / 2d,
        Width = Math.Round(imageWidth * .5), Height = Math.Round(Math.Max(8, imageHeight * .2))
    };
    /// <inheritdoc/>
    [Browsable(false)]
    public override VisionAlgorithmSelection FitterAlgorithm { get; set; } = new() { ImplementationId = "managed.robust-line" };
    /// <inheritdoc/>
    protected override Type FitterContract => typeof(IRobustLineFitter);
    /// <summary>是否反向扫描。</summary>
    [WorkflowProperty("反向扫描", "默认沿搜索框高度方向从上到下扫描（框旋转时随之旋转）；开启后从下到上。极性按扫描方向判断。", Category = "卡尺")]
    public bool ReverseScan { get; set; }

    /// <inheritdoc/>
    public override IReadOnlyList<string> ValidateConfiguration()
    {
        var errors = base.ValidateConfiguration().ToList();
        try { _ = SearchBox(); } catch (Exception error) when (error is InvalidOperationException or ArgumentException) { errors.Add(error.Message); }
        return errors;
    }

    internal RectangleGeometry SearchBox() => SearchRoi<RectangleGeometry>(EWorkflowVisionRoiShape.Rectangle, BoxMessage);

    internal override IReadOnlyList<IReadOnlyList<VisionCaliperScan>> Layout(VisionCoordinateSystem? coordinates, double halfBand)
    {
        var box = SearchBox();
        double scale = coordinates?.SimilarityScale ?? 1;
        return new[] { VisionCaliperLayout.Line(ToImage(box.Center, coordinates), box.Width * scale, box.Height * scale,
            box.Angle + (coordinates?.RotationRadians ?? 0), CaliperCount, ReverseScan, halfBand) };
    }
}

/// <summary>沿期望圆找圆：卡尺沿圆周排布，沿半径方向扫描。</summary>
[WorkflowNode("Vision.FindCircle", DisplayName = "找圆", Category = WorkflowVisionCategories.Measurement,
    Description = "沿期望圆排布多把径向卡尺找边缘点，鲁棒拟合圆。", OutputType = typeof(VisionFindCircleResult), Icon = "circle")]
[WorkflowOutputPorts(WorkflowPorts.Success, FailurePort = true)]
public sealed class FindVisionCircleNodeModel : FindVisionShapeNodeModel
{
    /// <inheritdoc/>
    public override bool KeepsCircularRegions => true;
    /// <inheritdoc/>
    protected internal override void ScaleLocal(VisionLocalRemap remap)
    {
        base.ScaleLocal(remap);
        SearchLength *= remap.Ratio;
        StartAngle += remap.RotationDeltaDegrees;
    }

    private const string CircleMessage = "请在图像页绘制一个圆形ROI作为期望圆（只能有一个，宽高相等，且不能是排除ROI）。";
    /// <summary>新建时带一个占位期望圆，首次拿到图像时自动居中。</summary>
    public FindVisionCircleNodeModel() => Regions = new() { PlaceholderRoi() };
    /// <inheritdoc/>
    public override string NodeType => "Vision.FindCircle";
    /// <inheritdoc/>
    protected override WorkflowVisionRoi PlaceholderRoi() => new()
    { Id = DefaultRoiId, Shape = EWorkflowVisionRoiShape.Ellipse, CenterX = 320, CenterY = 240, Width = 160, Height = 160 };
    /// <inheritdoc/>
    protected override WorkflowVisionRoi DefaultRoi(int imageWidth, int imageHeight)
    {
        var diameter = Math.Round(Math.Max(SearchLength + 4, Math.Min(imageWidth, imageHeight) * .4));
        return new() { Id = DefaultRoiId, Shape = EWorkflowVisionRoiShape.Ellipse, CenterX = imageWidth / 2d, CenterY = imageHeight / 2d, Width = diameter, Height = diameter };
    }
    /// <inheritdoc/>
    [Browsable(false)]
    public override VisionAlgorithmSelection FitterAlgorithm { get; set; } = new() { ImplementationId = "managed.robust-circle" };
    /// <inheritdoc/>
    protected override Type FitterContract => typeof(IRobustCircleFitter);
    /// <summary>径向搜索长度；绑定坐标系时为业务单位。</summary>
    [WorkflowProperty("搜索长度", "每把卡尺沿半径方向的扫描长度，以期望圆为中心向内外各一半；原图像素，绑定坐标系时为业务单位。", Category = "卡尺")]
    public double SearchLength { get; set; } = 20;
    /// <summary>径向扫描方向。</summary>
    [WorkflowProperty("扫描方向", "极性按扫描方向判断：由内向外时暗圆亮背景的边为“由暗到亮”。", Category = "卡尺")]
    public EVisionFindCircleDirection Direction { get; set; }
    /// <summary>起始角，度。</summary>
    [WorkflowProperty("起始角", "从X轴正向起顺时针（图像Y向下）；绑定坐标系时相对坐标系X轴。", Category = "卡尺", Unit = "°")]
    public double StartAngle { get; set; }
    /// <summary>扫描角度范围，度。</summary>
    [WorkflowProperty("扫描角度", "卡尺覆盖的圆周角度，绝对值 (0, 360]；360为整圆，只找圆弧时缩小。", Category = "卡尺", Unit = "°")]
    public double SweepAngle { get; set; } = 360;

    /// <inheritdoc/>
    public override IReadOnlyList<string> ValidateConfiguration()
    {
        var errors = base.ValidateConfiguration().ToList();
        if (!Polyfill.IsFinite(SearchLength) || SearchLength <= 0) errors.Add("搜索长度必须为正数。");
        if (!Polyfill.IsFinite(StartAngle) || !Polyfill.IsFinite(SweepAngle) || Math.Abs(SweepAngle) < 1e-9 || Math.Abs(SweepAngle) > 360)
            errors.Add("扫描角度绝对值必须在 (0, 360] 内。");
        try
        {
            var circle = ExpectedCircle();
            if (circle.RadiusX - SearchLength / 2 < 0) errors.Add("搜索长度的一半不能超过期望圆半径。");
        }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException) { errors.Add(error.Message); }
        return errors;
    }

    internal EllipseGeometry ExpectedCircle()
    {
        var circle = SearchRoi<EllipseGeometry>(EWorkflowVisionRoiShape.Ellipse, CircleMessage);
        if (Math.Abs(circle.RadiusX - circle.RadiusY) > 1e-6 * Math.Max(circle.RadiusX, circle.RadiusY)) throw new InvalidOperationException(CircleMessage);
        return circle;
    }

    internal override IReadOnlyList<IReadOnlyList<VisionCaliperScan>> Layout(VisionCoordinateSystem? coordinates, double halfBand)
    {
        var circle = ExpectedCircle();
        double scale = coordinates?.SimilarityScale ?? 1;
        return new[] { VisionCaliperLayout.Circle(ToImage(circle.Center, coordinates), circle.RadiusX * scale, SearchLength * scale, Direction,
            StartAngle, SweepAngle, coordinates?.RotationRadians ?? 0, CaliperCount, halfBand) };
    }
}

/// <summary>沿期望矩形四边找矩形：每条边排布“卡尺数量”把卡尺、垂直于边扫描，每边鲁棒拟合直线，相邻两边求交得到角点。</summary>
[WorkflowNode("Vision.FindRectangle", DisplayName = "找矩形", Category = WorkflowVisionCategories.Measurement,
    Description = "沿期望矩形四边各排布多把卡尺找边缘点，每边鲁棒拟合直线，相邻边求交得到四个角点、中心、宽高和角度。", OutputType = typeof(VisionFindRectangleResult), Icon = "rectangle")]
[WorkflowOutputPorts(WorkflowPorts.Success, FailurePort = true)]
public sealed class FindVisionRectangleNodeModel : FindVisionShapeNodeModel
{
    /// <inheritdoc/>
    protected internal override void ScaleLocal(VisionLocalRemap remap) { base.ScaleLocal(remap); SearchLength *= remap.Ratio; }

    private const string BoxMessage = "请在图像页绘制一个矩形ROI作为期望矩形（可旋转；只能有一个，且不能是排除ROI）。";
    /// <summary>四条边的名称，与卡尺、结果中各边的顺序一致（顺时针，图像Y向下）。</summary>
    public static IReadOnlyList<string> SideNames => VisionFindRectangleResult.SideNames;
    /// <summary>新建时带一个占位期望矩形，首次拿到图像时自动居中。</summary>
    public FindVisionRectangleNodeModel() => Regions = new() { PlaceholderRoi() };
    /// <inheritdoc/>
    public override string NodeType => "Vision.FindRectangle";
    /// <inheritdoc/>
    protected override WorkflowVisionRoi PlaceholderRoi() => new()
    { Id = DefaultRoiId, Shape = EWorkflowVisionRoiShape.Rectangle, CenterX = 320, CenterY = 240, Width = 200, Height = 140 };
    /// <inheritdoc/>
    protected override WorkflowVisionRoi DefaultRoi(int imageWidth, int imageHeight) => new()
    {
        Id = DefaultRoiId, Shape = EWorkflowVisionRoiShape.Rectangle, CenterX = imageWidth / 2d, CenterY = imageHeight / 2d,
        Width = Math.Round(Math.Max(SearchLength + 8, imageWidth * .4)), Height = Math.Round(Math.Max(SearchLength + 8, imageHeight * .4))
    };
    /// <inheritdoc/>
    [Browsable(false)]
    public override VisionAlgorithmSelection FitterAlgorithm { get; set; } = new() { ImplementationId = "managed.robust-line" };
    /// <inheritdoc/>
    protected override Type FitterContract => typeof(IRobustLineFitter);
    /// <summary>垂直于边的搜索长度；绑定坐标系时为业务单位。</summary>
    [WorkflowProperty("搜索长度", "每把卡尺垂直于边的扫描长度，以期望边为中心内外各一半；原图像素，绑定坐标系时为业务单位。", Category = "卡尺")]
    public double SearchLength { get; set; } = 20;
    /// <summary>扫描方向。</summary>
    [WorkflowProperty("扫描方向", "由内向外：从矩形内部扫向外部；极性按扫描方向判断，暗矩形亮背景的边为“由暗到亮”。", Category = "卡尺")]
    public EVisionFindCircleDirection Direction { get; set; }

    /// <inheritdoc/>
    public override IReadOnlyList<string> ValidateConfiguration()
    {
        var errors = base.ValidateConfiguration().ToList();
        if (!Polyfill.IsFinite(SearchLength) || SearchLength <= 0) errors.Add("搜索长度必须为正数。");
        else
        {
            try
            {
                var box = ExpectedRectangle();
                if (SearchLength >= Math.Min(box.Width, box.Height)) errors.Add("搜索长度必须小于期望矩形的短边，否则对边的卡尺会互相越过。");
            }
            catch (Exception error) when (error is InvalidOperationException or ArgumentException) { errors.Add(error.Message); }
        }
        return errors;
    }

    internal RectangleGeometry ExpectedRectangle() => SearchRoi<RectangleGeometry>(EWorkflowVisionRoiShape.Rectangle, BoxMessage);

    internal override IReadOnlyList<IReadOnlyList<VisionCaliperScan>> Layout(VisionCoordinateSystem? coordinates, double halfBand)
    {
        var box = ExpectedRectangle();
        double scale = coordinates?.SimilarityScale ?? 1;
        return VisionCaliperLayout.Rectangle(ToImage(box.Center, coordinates), box.Width * scale, box.Height * scale, box.Angle + (coordinates?.RotationRadians ?? 0),
            SearchLength * scale, Direction, CaliperCount, halfBand);
    }
}

/// <summary>找线、找圆、找矩形的测量过程：节点负责搜索ROI、坐标系与参数换算，取点和拟合交给 Vision 工具层 <see cref="VisionShapeFinder"/>；单个节点和测量组共用，拟合槽位名由调用方指定。</summary>
internal static class VisionShapeMeasure
{
    internal static VisionFindLineResult Line(FindVisionShapeNodeModel node, IWorkflowNodeExecutionContext context, ImageFrame frame,
        VisionCoordinateSystem? coordinates, CancellationToken token, string fitterSlot = "fitter")
    {
        var (probe, fit) = (node.ProbeOptions(coordinates), node.FitOptions(coordinates));
        return Finder(node, context, fitterSlot).FindLine(frame, node.CaliperScans(coordinates), probe, fit, coordinates, token);
    }

    internal static VisionFindCircleResult Circle(FindVisionCircleNodeModel node, IWorkflowNodeExecutionContext context, ImageFrame frame,
        VisionCoordinateSystem? coordinates, CancellationToken token, string fitterSlot = "fitter")
    {
        var (probe, fit) = (node.ProbeOptions(coordinates), node.FitOptions(coordinates));
        return Finder(node, context, fitterSlot).FindCircle(frame, node.CaliperScans(coordinates), probe, fit, coordinates, token);
    }

    internal static VisionFindRectangleResult Rectangle(FindVisionRectangleNodeModel node, IWorkflowNodeExecutionContext context, ImageFrame frame,
        VisionCoordinateSystem? coordinates, CancellationToken token, string fitterSlot = "fitter")
    {
        var (probe, fit) = (node.ProbeOptions(coordinates), node.FitOptions(coordinates));
        IReadOnlyList<IReadOnlyList<VisionCaliperScan>> sides;
        try { sides = node.Layout(coordinates, probe.HalfBand); }
        catch (ArgumentException error) { throw new InvalidOperationException(error.Message, error); }
        return Finder(node, context, fitterSlot).FindRectangle(frame, sides, probe, fit, coordinates, token);
    }

    // 工具层只认算子接口；这里把节点的算法槽位（实现选择、依赖与调度）包装成算子交给它。
    private static VisionShapeFinder Finder(FindVisionShapeNodeModel node, IWorkflowNodeExecutionContext context, string fitterSlot) =>
        new(new SlotCaliper(node, context), new SlotLineFitter(node, context, fitterSlot), new SlotCircleFitter(node, context, fitterSlot));

    private sealed class SlotCaliper(FindVisionShapeNodeModel node, IWorkflowNodeExecutionContext context) : ICaliperMeasurer
    {
        public CaliperResult Measure(ImageFrame frame, CaliperOptions options, CancellationToken token = default) =>
            WorkflowVisionAlgorithmInvocation.Invoke(context, "caliper", node.CaliperAlgorithm, "managed.caliper",
                (ICaliperMeasurer measurer) => measurer.Measure(frame, options, token), token);
    }

    private sealed class SlotLineFitter(FindVisionShapeNodeModel node, IWorkflowNodeExecutionContext context, string slot) : IRobustLineFitter
    {
        public RobustLineResult Fit(string frameId, IReadOnlyList<PointD> points, double distanceThreshold = .5, int iterations = 256, int minimumInliers = 3,
            CancellationToken token = default) =>
            WorkflowVisionAlgorithmInvocation.Invoke(context, slot, node.FitterAlgorithm, "managed.robust-line",
                (IRobustLineFitter fitter) => fitter.Fit(frameId, points, distanceThreshold, iterations, minimumInliers, token), token);
    }

    private sealed class SlotCircleFitter(FindVisionShapeNodeModel node, IWorkflowNodeExecutionContext context, string slot) : IRobustCircleFitter
    {
        public RobustCircleResult Fit(string frameId, IReadOnlyList<PointD> points, double distanceThreshold = .5, int iterations = 256, int minimumInliers = 3,
            CancellationToken token = default) =>
            WorkflowVisionAlgorithmInvocation.Invoke(context, slot, node.FitterAlgorithm, "managed.robust-circle",
                (IRobustCircleFitter fitter) => fitter.Fit(frameId, points, distanceThreshold, iterations, minimumInliers, token), token);
    }
}


/// <summary>找线：卡尺取点后鲁棒拟合直线。</summary>
public sealed class FindVisionLineNodeHandler : WorkflowSideEffectFreeNodeHandler<FindVisionLineNodeModel>
{
    /// <inheritdoc />
    protected override IEnumerable<WorkflowRuntimeCapabilityRequirement> GetRequiredCapabilities(FindVisionLineNodeModel node) =>
        new[] { WorkflowRuntimeCapabilityRequirement.Require<ICaliperMeasurer>(), WorkflowRuntimeCapabilityRequirement.Require<IRobustLineFitter>() };

    /// <inheritdoc/>
    protected override ValueTask<NodeExecutionResult> ExecuteAsync(FindVisionLineNodeModel node, IWorkflowNodeExecutionContext context, CancellationToken cancellationToken)
    {
        var frame = context.ResolveInput(node.Frame) ?? throw new InvalidOperationException("输入帧为空。");
        var result = VisionShapeMeasure.Line(node, context, frame, node.ResolveCoordinates(frame, context), cancellationToken);
        return Polyfill.FromResult(NodeExecutionResult.Continue(output: result, projection: WorkflowVisionFrameScope.Stage(context, frame, result)));
    }
}

/// <summary>找圆：径向卡尺取点后鲁棒拟合圆。</summary>
public sealed class FindVisionCircleNodeHandler : WorkflowSideEffectFreeNodeHandler<FindVisionCircleNodeModel>
{
    /// <inheritdoc />
    protected override IEnumerable<WorkflowRuntimeCapabilityRequirement> GetRequiredCapabilities(FindVisionCircleNodeModel node) =>
        new[] { WorkflowRuntimeCapabilityRequirement.Require<ICaliperMeasurer>(), WorkflowRuntimeCapabilityRequirement.Require<IRobustCircleFitter>() };

    /// <inheritdoc/>
    protected override ValueTask<NodeExecutionResult> ExecuteAsync(FindVisionCircleNodeModel node, IWorkflowNodeExecutionContext context, CancellationToken cancellationToken)
    {
        var frame = context.ResolveInput(node.Frame) ?? throw new InvalidOperationException("输入帧为空。");
        var result = VisionShapeMeasure.Circle(node, context, frame, node.ResolveCoordinates(frame, context), cancellationToken);
        return Polyfill.FromResult(NodeExecutionResult.Continue(output: result, projection: WorkflowVisionFrameScope.Stage(context, frame, result)));
    }
}

/// <summary>找矩形：四条边各自卡尺取点、鲁棒拟合直线，相邻边求交得到角点。</summary>
public sealed class FindVisionRectangleNodeHandler : WorkflowSideEffectFreeNodeHandler<FindVisionRectangleNodeModel>
{
    /// <inheritdoc />
    protected override IEnumerable<WorkflowRuntimeCapabilityRequirement> GetRequiredCapabilities(FindVisionRectangleNodeModel node) =>
        new[] { WorkflowRuntimeCapabilityRequirement.Require<ICaliperMeasurer>(), WorkflowRuntimeCapabilityRequirement.Require<IRobustLineFitter>() };

    /// <inheritdoc/>
    protected override ValueTask<NodeExecutionResult> ExecuteAsync(FindVisionRectangleNodeModel node, IWorkflowNodeExecutionContext context, CancellationToken cancellationToken)
    {
        var frame = context.ResolveInput(node.Frame) ?? throw new InvalidOperationException("输入帧为空。");
        var result = VisionShapeMeasure.Rectangle(node, context, frame, node.ResolveCoordinates(frame, context), cancellationToken);
        return Polyfill.FromResult(NodeExecutionResult.Continue(output: result, projection: WorkflowVisionFrameScope.Stage(context, frame, result)));
    }
}
