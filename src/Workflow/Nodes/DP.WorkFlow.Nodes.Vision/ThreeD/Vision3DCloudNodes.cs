using System.Collections.Concurrent;
using System.ComponentModel;
using System.Globalization;
using DP.Vision;
using DP.Vision.Algorithms;

namespace DP.WorkFlow;

/// <summary>流程中的三维位姿（结果表格一行一个）；欧拉角按固定轴 XYZ（R = Rz·Ry·Rx，度）。</summary>
public sealed class WorkflowPose3D
{
    internal WorkflowPose3D(int index, Pose3D pose, double score = double.NaN)
    {
        Index = index; Pose = pose; Score = score;
        (A, B, C) = pose.ToEuler(EEulerOrder.FixedXYZ);
    }
    /// <summary>序号。</summary>
    [DisplayName("序号")] public int Index { get; }
    /// <summary>得分（没有时为 NaN）。</summary>
    [DisplayName("得分")] public double Score { get; }
    /// <summary>X。</summary>
    [DisplayName("位置X")] public double X => Pose.X;
    /// <summary>Y。</summary>
    [DisplayName("位置Y")] public double Y => Pose.Y;
    /// <summary>Z。</summary>
    [DisplayName("位置Z")] public double Z => Pose.Z;
    /// <summary>绕 X（度）。</summary>
    [DisplayName("A(绕X)")] public double A { get; }
    /// <summary>绕 Y（度）。</summary>
    [DisplayName("B(绕Y)")] public double B { get; }
    /// <summary>绕 Z（度）。</summary>
    [DisplayName("C(绕Z)")] public double C { get; }
    /// <summary>位姿。</summary>
    [DisplayName("位姿")] public Pose3D Pose { get; }
}

/// <summary>
/// 法向估计：每点用近邻协方差的最小特征向量作法向，朝向视点（默认 +Z，即朝传感器）。有序点云按图像窗口取邻域（快），无序点云用 k 近邻。
/// 表面匹配、圆柱拟合、点到面配准需要法向；没有时这些节点会自己估，但重复使用同一份点云时先算一次更快。
/// </summary>
[WorkflowNode("Vision3D.EstimateNormals", DisplayName = "法向估计", Category = WorkflowVision3DCategories.Processing, OutputType = typeof(WorkflowPointCloud))]
[WorkflowOutputPorts(WorkflowPorts.Success, FailurePort = true)]
public sealed class EstimateVisionNormalsNodeModel : WorkflowNodeModel, IWorkflowNodeConfigurationValidator, IWorkflowVisionAlgorithmNode, IWorkflowPointCloudProducerNode
{
    /// <summary>实现选择。</summary>
    [Browsable(false)]
    public VisionAlgorithmSelection Algorithm { get; set; } = new() { ImplementationId = "managed.3d-normals" };
    /// <inheritdoc/>
    public IReadOnlyList<WorkflowVisionAlgorithmSlot> GetAlgorithmSlots() => new[] { new WorkflowVisionAlgorithmSlot("algorithm", typeof(INormalEstimator), Algorithm) };
    /// <inheritdoc/>
    public override string NodeType => "Vision3D.EstimateNormals";
    /// <summary>输入点云。</summary>
    [WorkflowProperty("输入点云", "读取点云或滤波的输出。", Category = "输入")]
    public WorkflowInput<WorkflowPointCloud> Cloud { get; set; } = WorkflowInput<WorkflowPointCloud>.FromLiteral(null);
    /// <summary>近邻数。</summary>
    [WorkflowProperty("近邻数", "3..100；有序点云 12 对应 5×5 窗口。", Category = "法向")]
    public int Neighbors { get; set; } = 12;
    /// <summary>半径。</summary>
    [WorkflowProperty("半径", "大于 0 时只用这个半径内的近邻（世界单位）。", Category = "法向", Advanced = true)]
    public double Radius { get; set; }
    /// <summary>有序点云用图像邻域。</summary>
    [WorkflowProperty("有序点云按行列取邻域", "开启时有序点云用图像窗口（自动排除深度跳变），快很多；关闭时统一用 k 近邻。", Category = "法向", Advanced = true)]
    public bool UseImageNeighbors { get; set; } = true;

    /// <summary>参数。</summary>
    public NormalEstimationOptions Options() => new() { Neighbors = Neighbors, Radius = Radius, UseImageNeighbors = UseImageNeighbors };

    /// <inheritdoc/>
    public IReadOnlyList<string> ValidateConfiguration()
    {
        var errors = new List<string>();
        if (Cloud is not { Source: WorkflowValueSource.Binding, Binding: not null, LiteralValue: null }) errors.Add("输入点云必须为绑定。");
        try { Options().Validate(); } catch (ArgumentException ex) { errors.Add(ex.Message); }
        return errors;
    }
}

/// <summary>执行法向估计。</summary>
public sealed class EstimateVisionNormalsNodeHandler : WorkflowSideEffectFreeNodeHandler<EstimateVisionNormalsNodeModel>
{
    /// <inheritdoc />
    protected override IEnumerable<WorkflowRuntimeCapabilityRequirement> GetRequiredCapabilities(EstimateVisionNormalsNodeModel node) =>
        new[] { WorkflowRuntimeCapabilityRequirement.Require<INormalEstimator>() };

    /// <inheritdoc/>
    protected override ValueTask<NodeExecutionResult> ExecuteAsync(EstimateVisionNormalsNodeModel node, IWorkflowNodeExecutionContext context, CancellationToken cancellationToken)
    {
        var input = context.ResolveInput(node.Cloud) ?? throw new InvalidOperationException("输入点云为空。");
        var estimated = WorkflowVisionAlgorithmInvocation.Invoke(context, node.Algorithm, "managed.3d-normals",
            (INormalEstimator algorithm) => algorithm.Estimate(input.Cloud, node.Options(), cancellationToken), cancellationToken)
            ?? throw new InvalidOperationException("法向估计返回空结果。");
        var result = new WorkflowPointCloud(Guid.NewGuid().ToString("N"), input.SourceId, estimated.Cloud, estimated.Summary);
        return Polyfill.FromResult(NodeExecutionResult.Continue(output: result, projection: WorkflowVisionFrameScope.StagePointCloud(context, result)));
    }
}

/// <summary>聚类中的一类（结果表格一行一个）。</summary>
public sealed class WorkflowPointCloudCluster
{
    internal WorkflowPointCloudCluster(int index, PointCloudCluster cluster) { Index = index; Cluster = cluster; }
    [Browsable(false)] internal PointCloudCluster Cluster { get; }
    /// <summary>序号（按点数降序，从 0 开始）。</summary>
    [DisplayName("序号")] public int Index { get; }
    /// <summary>点数。</summary>
    [DisplayName("点数")] public int Count => Cluster.Count;
    /// <summary>质心 X。</summary>
    [DisplayName("质心X")] public double X => Cluster.Centroid.X;
    /// <summary>质心 Y。</summary>
    [DisplayName("质心Y")] public double Y => Cluster.Centroid.Y;
    /// <summary>质心 Z。</summary>
    [DisplayName("质心Z")] public double Z => Cluster.Centroid.Z;
    /// <summary>有向包围盒长。</summary>
    [DisplayName("长")] public double Length => Cluster.Box.Size1;
    /// <summary>有向包围盒宽。</summary>
    [DisplayName("宽")] public double Width => Cluster.Box.Size2;
    /// <summary>有向包围盒高。</summary>
    [DisplayName("高")] public double Height => Cluster.Box.Size3;
    /// <summary>有向包围盒位姿（原点在盒中心，X 沿最长方向）。</summary>
    [DisplayName("位姿")] public Pose3D Pose => Cluster.Box.Pose;
}

/// <summary>聚类结果。</summary>
public sealed class WorkflowPointCloudClusters : IWorkflowVisionFrameFact
{
    internal WorkflowPointCloudClusters(string frameId, PointCloudClusterResult result, WorkflowPointCloud? selected, IReadOnlyList<string> reasons)
    {
        FrameId = frameId; Result = result; Selected = selected; Reasons = reasons;
        Clusters = result.Clusters.Select((c, i) => new WorkflowPointCloudCluster(i, c)).ToArray();
    }
    [Browsable(false)] internal PointCloudClusterResult Result { get; }
    /// <inheritdoc/>
    [DisplayName("帧标识")] public string FrameId { get; }
    /// <summary>判定。</summary>
    [DisplayName("判定")] public bool Passed => Reasons.Count == 0;
    /// <summary>NG 原因。</summary>
    [DisplayName("NG原因")] public IReadOnlyList<string> Reasons { get; }
    /// <summary>类数。</summary>
    [DisplayName("数量")] public int Count => Clusters.Count;
    /// <summary>各类。</summary>
    [DisplayName("聚类")] public IReadOnlyList<WorkflowPointCloudCluster> Clusters { get; }
    /// <summary>选中的一类的点云（按“输出第几类”），给后续形状拟合、匹配用；没有这一类时为空。</summary>
    [DisplayName("选中点云")] public WorkflowPointCloud? Selected { get; }
    /// <summary>选中一类的位姿（有向包围盒）；没有时为空。</summary>
    [DisplayName("选中位姿")] public Pose3D? Pose => Selected is null ? null : Clusters.FirstOrDefault(c => c.Index == SelectedIndex)?.Pose;
    /// <summary>选中的序号。</summary>
    [DisplayName("选中序号")] public int SelectedIndex { get; internal set; }
    /// <summary>噪声点数（所在类太小）。</summary>
    [DisplayName("噪声点数")] public int NoiseCount => Result.NoiseCount;
    /// <summary>摘要。</summary>
    [DisplayName("摘要")] public string Summary => (Passed ? "OK：" : "NG：" + string.Join("；", Reasons) + "。") + Result.Summary;
}

/// <summary>
/// 聚类分割：距离不超过“连接距离”的点归为一类（欧氏连通），按点数降序输出，每类带质心、有向包围盒。
/// 料箱/台面上散放的工件先去掉支撑平面（点云滤波裁剪或高度阈值）再聚类，每类就是一个工件；可判数量、把选中的一类交给形状拟合或匹配。
/// </summary>
[WorkflowNode("Vision3D.ClusterPointCloud", DisplayName = "聚类分割", Category = WorkflowVision3DCategories.Location, OutputType = typeof(WorkflowPointCloudClusters))]
[WorkflowOutputPorts(WorkflowPorts.Success, FailurePort = true)]
public sealed class ClusterVisionPointCloudNodeModel : WorkflowNodeModel, IWorkflowNodeConfigurationValidator, IWorkflowVisionAlgorithmNode, IWorkflowPointCloudProducerNode
{
    /// <summary>实现选择。</summary>
    [Browsable(false)]
    public VisionAlgorithmSelection Algorithm { get; set; } = new() { ImplementationId = "managed.3d-cluster" };
    /// <inheritdoc/>
    public IReadOnlyList<WorkflowVisionAlgorithmSlot> GetAlgorithmSlots() => new[] { new WorkflowVisionAlgorithmSlot("algorithm", typeof(IPointCloudClusterer), Algorithm) };
    /// <inheritdoc/>
    public override string NodeType => "Vision3D.ClusterPointCloud";
    /// <summary>输入点云。</summary>
    [WorkflowProperty("输入点云", "已去掉支撑平面的点云。", Category = "输入")]
    public WorkflowInput<WorkflowPointCloud> Cloud { get; set; } = WorkflowInput<WorkflowPointCloud>.FromLiteral(null);
    /// <summary>连接距离。</summary>
    [WorkflowProperty("连接距离", "两点距离不超过它就连成一类（世界单位）；取点间距的 2~3 倍，小于工件之间的空隙。", Category = "聚类")]
    public double Tolerance { get; set; } = 1;
    /// <summary>最少点数。</summary>
    [WorkflowProperty("最少点数", "点数少于它的类当噪声丢掉。", Category = "聚类")]
    public int MinPoints { get; set; } = 50;
    /// <summary>最多点数。</summary>
    [WorkflowProperty("最多点数", "点数多于它的类丢掉（例如没去干净的台面）；0 表示不限。", Category = "聚类", Advanced = true)]
    public int MaxPoints { get; set; }
    /// <summary>最多类数。</summary>
    [WorkflowProperty("最多类数", "只保留点数最多的前 N 类。", Category = "聚类", Advanced = true)]
    public int MaxClusters { get; set; } = 100;
    /// <summary>输出第几类。</summary>
    [WorkflowProperty("输出第几类", "把第几类（按点数从大到小，从 0 开始）的点云和位姿作为“选中点云/选中位姿”输出。", Category = "输出")]
    public int SelectedIndex { get; set; }
    /// <summary>判定数量。</summary>
    [WorkflowProperty("判定数量", "开启后类数不在下限~上限判 NG。", Category = "判定")]
    public bool JudgeCount { get; set; }
    /// <summary>数量下限。</summary>
    [WorkflowProperty("数量下限", "类数少于它判 NG。", Category = "判定")]
    [WorkflowPropertyVisibleWhen(nameof(JudgeCount), "True")]
    public int MinCount { get; set; } = 1;
    /// <summary>数量上限。</summary>
    [WorkflowProperty("数量上限", "类数多于它判 NG。", Category = "判定")]
    [WorkflowPropertyVisibleWhen(nameof(JudgeCount), "True")]
    public int MaxCount { get; set; } = 1;

    /// <summary>参数。</summary>
    public PointCloudClusterOptions Options() => new() { Tolerance = Tolerance, MinPoints = MinPoints, MaxPoints = MaxPoints > 0 ? MaxPoints : int.MaxValue, MaxClusters = MaxClusters };

    /// <inheritdoc/>
    public IReadOnlyList<string> ValidateConfiguration()
    {
        var errors = new List<string>();
        if (Cloud is not { Source: WorkflowValueSource.Binding, Binding: not null, LiteralValue: null }) errors.Add("输入点云必须为绑定。");
        if (MaxPoints < 0) errors.Add("最多点数不能为负。");
        try { Options().Validate(); } catch (ArgumentException ex) { errors.Add(ex.Message); }
        if (SelectedIndex < 0) errors.Add("输出第几类不能为负。");
        if (JudgeCount && (MinCount < 0 || MaxCount < MinCount)) errors.Add("数量下限必须不大于上限。");
        return errors;
    }
}

/// <summary>执行聚类分割。</summary>
public sealed class ClusterVisionPointCloudNodeHandler : WorkflowSideEffectFreeNodeHandler<ClusterVisionPointCloudNodeModel>
{
    /// <inheritdoc />
    protected override IEnumerable<WorkflowRuntimeCapabilityRequirement> GetRequiredCapabilities(ClusterVisionPointCloudNodeModel node) =>
        new[] { WorkflowRuntimeCapabilityRequirement.Require<IPointCloudClusterer>() };

    /// <inheritdoc/>
    protected override ValueTask<NodeExecutionResult> ExecuteAsync(ClusterVisionPointCloudNodeModel node, IWorkflowNodeExecutionContext context, CancellationToken cancellationToken)
    {
        var input = context.ResolveInput(node.Cloud) ?? throw new InvalidOperationException("输入点云为空。");
        var clustered = WorkflowVisionAlgorithmInvocation.Invoke(context, node.Algorithm, "managed.3d-cluster",
            (IPointCloudClusterer algorithm) => algorithm.Cluster(input.Cloud, node.Options(), cancellationToken), cancellationToken)
            ?? throw new InvalidOperationException("聚类返回空结果。");
        var reasons = new List<string>();
        if (node.JudgeCount && (clustered.Clusters.Count < node.MinCount || clustered.Clusters.Count > node.MaxCount))
            reasons.Add(string.Format(CultureInfo.InvariantCulture, "数量 {0} 不在 {1}..{2}", clustered.Clusters.Count, node.MinCount, node.MaxCount));
        WorkflowPointCloud? selected = null;
        if (node.SelectedIndex < clustered.Clusters.Count)
            selected = new WorkflowPointCloud(Guid.NewGuid().ToString("N"), input.SourceId, input.Cloud.Select(clustered.Clusters[node.SelectedIndex].Indices), $"第 {node.SelectedIndex} 类");
        var result = new WorkflowPointCloudClusters(input.FrameId, clustered, selected, reasons) { SelectedIndex = node.SelectedIndex };
        var boxes = clustered.Clusters.Take(64).Select((c, i) => PointCloudOverlay.OrientedBox(c.Box.Pose, c.Box.Size1, c.Box.Size2, c.Box.Size3,
            Vision3DClouds.Palette(i), i == node.SelectedIndex ? $"第 {i} 类（选中）" : $"第 {i} 类")).ToArray();
        var scene = new WorkflowPointCloudScene(() => new WorkflowPointCloud(input.FrameId, input.SourceId, Vision3DClouds.ColorClusters(input.Cloud, clustered), "按类着色（灰色为噪声）"),
            overlays: boxes, caption: "按类着色，线框为有向包围盒", coloring: EPointCloudColoring.Rgb);
        return Polyfill.FromResult(NodeExecutionResult.Continue(output: result, projection: WorkflowVisionFrameScope.StagePointCloudScene(context, scene)));
    }
}

/// <summary>形状拟合结果。</summary>
public sealed class WorkflowPrimitiveFit : IWorkflowVisionFrameFact
{
    internal WorkflowPrimitiveFit(string frameId, PrimitiveFitResult result, IReadOnlyList<string> reasons) { FrameId = frameId; Result = result; Reasons = reasons; }
    [Browsable(false)] internal PrimitiveFitResult Result { get; }
    /// <inheritdoc/>
    [DisplayName("帧标识")] public string FrameId { get; }
    /// <summary>判定。</summary>
    [DisplayName("判定")] public bool Passed => Reasons.Count == 0;
    /// <summary>NG 原因。</summary>
    [DisplayName("NG原因")] public IReadOnlyList<string> Reasons { get; }
    /// <summary>形状。</summary>
    [DisplayName("形状")] public EPrimitiveKind Kind => Result.Kind;
    /// <summary>中心 X（球心；圆柱、直线为内点在轴上投影的中点）。</summary>
    [DisplayName("中心X")] public double X => Result.Center.X;
    /// <summary>中心 Y。</summary>
    [DisplayName("中心Y")] public double Y => Result.Center.Y;
    /// <summary>中心 Z。</summary>
    [DisplayName("中心Z")] public double Z => Result.Center.Z;
    /// <summary>轴方向（球没有）。</summary>
    [DisplayName("轴方向")] public Point3D Direction => Result.Direction;
    /// <summary>半径（直线没有）。</summary>
    [DisplayName("半径")] public double Radius => Result.Radius;
    /// <summary>长度（内点沿轴的范围）。</summary>
    [DisplayName("长度")] public double Length => Result.Length;
    /// <summary>内点数。</summary>
    [DisplayName("内点数")] public int InlierCount => Result.InlierCount;
    /// <summary>内点比例。</summary>
    [DisplayName("内点比例")] public double InlierRatio => Result.InlierRatio;
    /// <summary>均方根残差。</summary>
    [DisplayName("RMS残差")] public double Rms => Result.Rms;
    /// <summary>位姿（原点在中心，Z 沿轴）。</summary>
    [DisplayName("位姿")] public Pose3D Pose => Result.Pose;
    /// <summary>摘要。</summary>
    [DisplayName("摘要")] public string Summary => (Passed ? "OK：" : "NG：" + string.Join("；", Reasons) + "。") + Result.Summary;
}

/// <summary>
/// 形状拟合：在点云里找球、圆柱或直线（RANSAC 找最大的一个，再几何距离精修）。测球心（标准球、手眼标定）、管件/轴的半径与轴线、棱边方向。
/// 可判半径与内点比例。点云里有多个目标时先聚类，把一类交给这里。
/// </summary>
[WorkflowNode("Vision3D.FitPrimitive", DisplayName = "形状拟合", Category = WorkflowVision3DCategories.Location, OutputType = typeof(WorkflowPrimitiveFit))]
[WorkflowOutputPorts(WorkflowPorts.Success, FailurePort = true)]
public sealed class FitVisionPrimitiveNodeModel : WorkflowNodeModel, IWorkflowNodeConfigurationValidator, IWorkflowVisionAlgorithmNode, IWorkflowPointCloudProducerNode
{
    /// <summary>实现选择。</summary>
    [Browsable(false)]
    public VisionAlgorithmSelection Algorithm { get; set; } = new() { ImplementationId = "managed.3d-primitive-fit" };
    /// <inheritdoc/>
    public IReadOnlyList<WorkflowVisionAlgorithmSlot> GetAlgorithmSlots() => new[] { new WorkflowVisionAlgorithmSlot("algorithm", typeof(IPrimitiveFitter), Algorithm) };
    /// <inheritdoc/>
    public override string NodeType => "Vision3D.FitPrimitive";
    /// <summary>输入点云。</summary>
    [WorkflowProperty("输入点云", "点云或聚类的选中点云。", Category = "输入")]
    public WorkflowInput<WorkflowPointCloud> Cloud { get; set; } = WorkflowInput<WorkflowPointCloud>.FromLiteral(null);
    /// <summary>形状。</summary>
    [WorkflowProperty("形状", "球、圆柱或直线。", Category = "拟合")]
    public EPrimitiveKind Kind { get; set; }
    /// <summary>距离阈值。</summary>
    [WorkflowProperty("距离阈值", "到表面距离不超过它的点算内点（世界单位），约为噪声的 2~3 倍。", Category = "拟合")]
    public double DistanceThreshold { get; set; } = .1;
    /// <summary>最小半径。</summary>
    [WorkflowProperty("最小半径", "0 表示不限；知道大致尺寸时填上可以排除错误形状。", Category = "拟合")]
    [WorkflowPropertyVisibleWhen(nameof(Kind), nameof(EPrimitiveKind.Sphere), nameof(EPrimitiveKind.Cylinder))]
    public double MinRadius { get; set; }
    /// <summary>最大半径。</summary>
    [WorkflowProperty("最大半径", "0 表示不限。", Category = "拟合")]
    [WorkflowPropertyVisibleWhen(nameof(Kind), nameof(EPrimitiveKind.Sphere), nameof(EPrimitiveKind.Cylinder))]
    public double MaxRadius { get; set; }
    /// <summary>最多采样次数。</summary>
    [WorkflowProperty("最多采样次数", "RANSAC 上限；99% 置信度达到后提前结束。", Category = "拟合", Advanced = true)]
    public int MaxIterations { get; set; } = 2000;
    /// <summary>最少内点。</summary>
    [WorkflowProperty("最少内点", "内点少于它报证据不足。", Category = "拟合", Advanced = true)]
    public int MinInliers { get; set; } = 10;
    /// <summary>判定半径。</summary>
    [WorkflowProperty("判定半径", "开启后半径不在下限~上限判 NG。", Category = "判定")]
    [WorkflowPropertyVisibleWhen(nameof(Kind), nameof(EPrimitiveKind.Sphere), nameof(EPrimitiveKind.Cylinder))]
    public bool JudgeRadius { get; set; }
    /// <summary>半径下限。</summary>
    [WorkflowProperty("半径下限", "拟合半径小于它判 NG（世界单位）。", Category = "判定")]
    [WorkflowPropertyVisibleWhen(nameof(JudgeRadius), "True")]
    public double RadiusLower { get; set; }
    /// <summary>半径上限。</summary>
    [WorkflowProperty("半径上限", "拟合半径大于它判 NG（世界单位）。", Category = "判定")]
    [WorkflowPropertyVisibleWhen(nameof(JudgeRadius), "True")]
    public double RadiusUpper { get; set; } = 10;
    /// <summary>内点比例下限。</summary>
    [WorkflowProperty("内点比例下限(%)", "内点占有效点比例低于它判 NG；0 表示不判。", Category = "判定")]
    public double MinInlierPercent { get; set; }

    /// <summary>参数。</summary>
    public PrimitiveFitOptions Options() => new()
    {
        Kind = Kind, DistanceThreshold = DistanceThreshold, MinRadius = Kind == EPrimitiveKind.Line ? 0 : MinRadius, MaxRadius = Kind == EPrimitiveKind.Line ? 0 : MaxRadius,
        MaxIterations = MaxIterations, MinInliers = MinInliers
    };

    /// <summary>判定。</summary>
    public IReadOnlyList<string> Judge(PrimitiveFitResult fit)
    {
        var reasons = new List<string>();
        if (JudgeRadius && Kind != EPrimitiveKind.Line && !(fit.Radius >= RadiusLower && fit.Radius <= RadiusUpper))
            reasons.Add(string.Format(CultureInfo.InvariantCulture, "半径 {0:G5} 不在 {1:G5}..{2:G5}", fit.Radius, RadiusLower, RadiusUpper));
        if (MinInlierPercent > 0 && fit.InlierRatio * 100 < MinInlierPercent)
            reasons.Add(string.Format(CultureInfo.InvariantCulture, "内点比例 {0:F1}% < {1:G4}%", fit.InlierRatio * 100, MinInlierPercent));
        return reasons;
    }

    /// <inheritdoc/>
    public IReadOnlyList<string> ValidateConfiguration()
    {
        var errors = new List<string>();
        if (Cloud is not { Source: WorkflowValueSource.Binding, Binding: not null, LiteralValue: null }) errors.Add("输入点云必须为绑定。");
        try { Options().Validate(); } catch (ArgumentException ex) { errors.Add(ex.Message); }
        if (JudgeRadius && (!Polyfill.IsFinite(RadiusLower) || !Polyfill.IsFinite(RadiusUpper) || RadiusLower > RadiusUpper)) errors.Add("半径下限必须不大于上限。");
        if (!(MinInlierPercent >= 0) || MinInlierPercent > 100) errors.Add("内点比例下限必须在0..100%。");
        return errors;
    }
}

/// <summary>执行形状拟合。</summary>
public sealed class FitVisionPrimitiveNodeHandler : WorkflowSideEffectFreeNodeHandler<FitVisionPrimitiveNodeModel>
{
    /// <inheritdoc />
    protected override IEnumerable<WorkflowRuntimeCapabilityRequirement> GetRequiredCapabilities(FitVisionPrimitiveNodeModel node) =>
        new[] { WorkflowRuntimeCapabilityRequirement.Require<IPrimitiveFitter>() };

    /// <inheritdoc/>
    protected override ValueTask<NodeExecutionResult> ExecuteAsync(FitVisionPrimitiveNodeModel node, IWorkflowNodeExecutionContext context, CancellationToken cancellationToken)
    {
        var input = context.ResolveInput(node.Cloud) ?? throw new InvalidOperationException("输入点云为空。");
        var fit = WorkflowVisionAlgorithmInvocation.Invoke(context, node.Algorithm, "managed.3d-primitive-fit",
            (IPrimitiveFitter algorithm) => algorithm.Fit(input.Cloud, node.Options(), cancellationToken), cancellationToken)
            ?? throw new InvalidOperationException("形状拟合返回空结果。");
        var result = new WorkflowPrimitiveFit(input.FrameId, fit, node.Judge(fit));
        var overlays = new List<PointCloudOverlay>();
        int color = result.Passed ? Vision3DClouds.OkColor : Vision3DClouds.NgColor;
        switch (fit.Kind)
        {
            case EPrimitiveKind.Sphere: overlays.Add(PointCloudOverlay.Sphere(fit.Center, fit.Radius, color, "球")); break;
            case EPrimitiveKind.Cylinder: overlays.Add(PointCloudOverlay.Cylinder(fit.Pose, fit.Radius, fit.Length, color, "圆柱")); break;
            default:
                var d = fit.Direction; double h = fit.Length / 2;
                overlays.Add(PointCloudOverlay.Polyline(new[] { new Point3D(fit.Center.X - d.X * h, fit.Center.Y - d.Y * h, fit.Center.Z - d.Z * h), new Point3D(fit.Center.X + d.X * h, fit.Center.Y + d.Y * h, fit.Center.Z + d.Z * h) }, color, "直线"));
                break;
        }
        overlays.AddRange(Vision3DClouds.Axes(fit.Pose, input.Cloud, ""));
        var scene = new WorkflowPointCloudScene(() => new WorkflowPointCloud(input.FrameId, input.SourceId, Vision3DClouds.Highlight(input.Cloud, fit.Inliers), "内点高亮"),
            overlays: overlays, caption: "橙色为内点", coloring: EPointCloudColoring.Rgb);
        return Polyfill.FromResult(NodeExecutionResult.Continue(output: result, projection: WorkflowVisionFrameScope.StagePointCloudScene(context, scene)));
    }
}

/// <summary>配准结果。</summary>
public sealed class WorkflowRegistration : IWorkflowVisionFrameFact
{
    internal WorkflowRegistration(string frameId, RegistrationResult result, IReadOnlyList<string> reasons)
    {
        FrameId = frameId; Result = result; Reasons = reasons; PoseRow = new WorkflowPose3D(0, result.Pose);
    }
    [Browsable(false)] internal RegistrationResult Result { get; }
    [Browsable(false)] internal WorkflowPose3D PoseRow { get; }
    /// <inheritdoc/>
    [DisplayName("帧标识")] public string FrameId { get; }
    /// <summary>判定。</summary>
    [DisplayName("判定")] public bool Passed => Reasons.Count == 0;
    /// <summary>NG 原因。</summary>
    [DisplayName("NG原因")] public IReadOnlyList<string> Reasons { get; }
    /// <summary>位姿：源（模型）→ 目标（场景）。</summary>
    [DisplayName("位姿")] public Pose3D Pose => Result.Pose;
    /// <summary>X。</summary>
    [DisplayName("位置X")] public double X => PoseRow.X;
    /// <summary>Y。</summary>
    [DisplayName("位置Y")] public double Y => PoseRow.Y;
    /// <summary>Z。</summary>
    [DisplayName("位置Z")] public double Z => PoseRow.Z;
    /// <summary>绕 X（度，固定轴 XYZ）。</summary>
    [DisplayName("A(绕X)")] public double A => PoseRow.A;
    /// <summary>绕 Y。</summary>
    [DisplayName("B(绕Y)")] public double B => PoseRow.B;
    /// <summary>绕 Z。</summary>
    [DisplayName("C(绕Z)")] public double C => PoseRow.C;
    /// <summary>RMS。</summary>
    [DisplayName("RMS")] public double Rms => Result.Rms;
    /// <summary>重合度。</summary>
    [DisplayName("重合度")] public double Fitness => Result.Fitness;
    /// <summary>是否收敛。</summary>
    [DisplayName("收敛")] public bool Converged => Result.Converged;
    /// <summary>摘要。</summary>
    [DisplayName("摘要")] public string Summary => (Passed ? "OK：" : "NG：" + string.Join("；", Reasons) + "。") + Result.Summary;
}

/// <summary>
/// 点云配准（ICP 精配准）：把源点云（模型、上一次扫描）对齐到目标点云（本次扫描），输出 源 → 目标 的位姿。
/// 只做局部精修，初始位姿要大致正确：可以绑定表面匹配、聚类的位姿作初值。用于定位精修、两次扫描拼接、与标准件比对。
/// </summary>
[WorkflowNode("Vision3D.RegisterPointCloud", DisplayName = "点云配准", Category = WorkflowVision3DCategories.Location, OutputType = typeof(WorkflowRegistration))]
[WorkflowOutputPorts(WorkflowPorts.Success, FailurePort = true)]
public sealed class RegisterVisionPointCloudNodeModel : WorkflowNodeModel, IWorkflowNodeConfigurationValidator, IWorkflowVisionAlgorithmNode, IWorkflowPointCloudProducerNode
{
    /// <summary>实现选择。</summary>
    [Browsable(false)]
    public VisionAlgorithmSelection Algorithm { get; set; } = new() { ImplementationId = "managed.3d-register" };
    /// <inheritdoc/>
    public IReadOnlyList<WorkflowVisionAlgorithmSlot> GetAlgorithmSlots() => new[] { new WorkflowVisionAlgorithmSlot("algorithm", typeof(IPointCloudRegistrar), Algorithm) };
    /// <inheritdoc/>
    public override string NodeType => "Vision3D.RegisterPointCloud";
    /// <summary>源。</summary>
    [WorkflowProperty("源点云(模型)", "要移动的点云（模型或参考扫描）；带法向时自动剔除背面对应。", Category = "输入")]
    public WorkflowInput<WorkflowPointCloud> Source { get; set; } = WorkflowInput<WorkflowPointCloud>.FromLiteral(null);
    /// <summary>目标。</summary>
    [WorkflowProperty("目标点云(场景)", "本次扫描。", Category = "输入")]
    public WorkflowInput<WorkflowPointCloud> Target { get; set; } = WorkflowInput<WorkflowPointCloud>.FromLiteral(null);
    /// <summary>初始位姿。</summary>
    [WorkflowProperty("初始位姿", "可选：绑定表面匹配、聚类等节点的位姿；留空为单位位姿（两片点云已大致对齐）。", Category = "输入")]
    public WorkflowInput<Pose3D> InitialPose { get; set; } = WorkflowInput<Pose3D>.FromLiteral(null);
    /// <summary>度量。</summary>
    [WorkflowProperty("误差度量", "点到面收敛快，平面多的工件首选；点到点对边缘、小特征更敏感。", Category = "配准")]
    public ERegistrationMetric Metric { get; set; }
    /// <summary>对应点距离上限。</summary>
    [WorkflowProperty("对应距离上限", "超过它的最近点不参与（世界单位）；取初值偏差的 2~3 倍。", Category = "配准")]
    public double MaxCorrespondenceDistance { get; set; } = 2;
    /// <summary>最多迭代。</summary>
    [WorkflowProperty("最多迭代次数", "ICP 最多迭代这么多次；位姿变化足够小时提前结束。", Category = "配准", Advanced = true)]
    public int MaxIterations { get; set; } = 50;
    /// <summary>法向夹角上限。</summary>
    [WorkflowProperty("法向夹角上限(°)", "源带法向时，法向夹角超过它的对应不参与；0 表示不检查。", Category = "配准", Advanced = true)]
    public double MaxNormalAngle { get; set; } = 60;
    /// <summary>最多源点数。</summary>
    [WorkflowProperty("最多源点数", "源点云等距抽取到这么多点参与计算。", Category = "配准", Advanced = true)]
    public int MaxSourcePoints { get; set; } = 20000;
    /// <summary>RMS 上限。</summary>
    [WorkflowProperty("RMS上限", "配准 RMS 超过它判 NG；0 表示不判。", Category = "判定")]
    public double MaxRms { get; set; }
    /// <summary>重合度下限。</summary>
    [WorkflowProperty("重合度下限(%)", "有对应点的源点比例低于它判 NG；0 表示不判。", Category = "判定")]
    public double MinFitnessPercent { get; set; } = 50;

    /// <summary>参数。</summary>
    public RegistrationOptions Options(Pose3D? initial) => new()
    {
        InitialPose = initial ?? Pose3D.Identity, Metric = Metric, MaxCorrespondenceDistance = MaxCorrespondenceDistance, MaxIterations = MaxIterations,
        MaxNormalAngle = MaxNormalAngle, MaxSourcePoints = MaxSourcePoints
    };

    /// <summary>判定。</summary>
    public IReadOnlyList<string> Judge(RegistrationResult result)
    {
        var reasons = new List<string>();
        if (MaxRms > 0 && !(result.Rms <= MaxRms)) reasons.Add(string.Format(CultureInfo.InvariantCulture, "RMS {0:G4} > {1:G4}", result.Rms, MaxRms));
        if (MinFitnessPercent > 0 && result.Fitness * 100 < MinFitnessPercent) reasons.Add(string.Format(CultureInfo.InvariantCulture, "重合度 {0:F1}% < {1:G4}%", result.Fitness * 100, MinFitnessPercent));
        return reasons;
    }

    /// <inheritdoc/>
    public IReadOnlyList<string> ValidateConfiguration()
    {
        var errors = new List<string>();
        if (Source is not { Source: WorkflowValueSource.Binding, Binding: not null, LiteralValue: null }) errors.Add("源点云必须为绑定。");
        if (Target is not { Source: WorkflowValueSource.Binding, Binding: not null, LiteralValue: null }) errors.Add("目标点云必须为绑定。");
        if (!AnalyzeVisionHeightMapNodeModel.IsBoundOrEmpty(InitialPose)) errors.Add("初始位姿只能绑定或留空。");
        try { Options(null).Validate(); } catch (ArgumentException ex) { errors.Add(ex.Message); }
        if (!(MaxRms >= 0) || !Polyfill.IsFinite(MaxRms)) errors.Add("RMS上限不能为负。");
        if (!(MinFitnessPercent >= 0) || MinFitnessPercent > 100) errors.Add("重合度下限必须在0..100%。");
        return errors;
    }
}

/// <summary>执行点云配准。</summary>
public sealed class RegisterVisionPointCloudNodeHandler : WorkflowSideEffectFreeNodeHandler<RegisterVisionPointCloudNodeModel>
{
    /// <inheritdoc />
    protected override IEnumerable<WorkflowRuntimeCapabilityRequirement> GetRequiredCapabilities(RegisterVisionPointCloudNodeModel node) =>
        new[] { WorkflowRuntimeCapabilityRequirement.Require<IPointCloudRegistrar>() };

    /// <inheritdoc/>
    protected override ValueTask<NodeExecutionResult> ExecuteAsync(RegisterVisionPointCloudNodeModel node, IWorkflowNodeExecutionContext context, CancellationToken cancellationToken)
    {
        var source = context.ResolveInput(node.Source) ?? throw new InvalidOperationException("源点云为空。");
        var target = context.ResolveInput(node.Target) ?? throw new InvalidOperationException("目标点云为空。");
        var initial = AnalyzeVisionHeightMapNodeModel.IsBound(node.InitialPose) ? context.ResolveInput(node.InitialPose) ?? throw new InvalidOperationException("初始位姿为空。") : null;
        var registered = WorkflowVisionAlgorithmInvocation.Invoke(context, node.Algorithm, "managed.3d-register",
            (IPointCloudRegistrar algorithm) => algorithm.Register(source.Cloud, target.Cloud, node.Options(initial), cancellationToken), cancellationToken)
            ?? throw new InvalidOperationException("点云配准返回空结果。");
        var result = new WorkflowRegistration(target.FrameId, registered, node.Judge(registered));
        var scene = new WorkflowPointCloudScene(() => new WorkflowPointCloud(target.FrameId, target.SourceId,
                Vision3DClouds.Merge(target.Cloud, (registered.Pose.Apply(source.Cloud), result.Passed ? Vision3DClouds.OkColor : Vision3DClouds.NgColor)), "灰：目标；彩：配准后的源"),
            overlays: Vision3DClouds.Axes(registered.Pose, target.Cloud, "源"), caption: "灰色为目标，绿色/红色为配准后的源", coloring: EPointCloudColoring.Rgb);
        return Polyfill.FromResult(NodeExecutionResult.Continue(output: result, projection: WorkflowVisionFrameScope.StagePointCloudScene(context, scene)));
    }
}

/// <summary>表面匹配结果。</summary>
public sealed class WorkflowSurfaceMatches : IWorkflowVisionFrameFact
{
    internal WorkflowSurfaceMatches(string frameId, SurfaceMatchResult result, IReadOnlyList<string> reasons)
    {
        FrameId = frameId; Result = result; Reasons = reasons;
        Matches = result.Matches.Select((m, i) => new WorkflowPose3D(i, m.Pose, m.Score)).ToArray();
    }
    [Browsable(false)] internal SurfaceMatchResult Result { get; }
    /// <inheritdoc/>
    [DisplayName("帧标识")] public string FrameId { get; }
    /// <summary>判定。</summary>
    [DisplayName("判定")] public bool Passed => Reasons.Count == 0;
    /// <summary>NG 原因。</summary>
    [DisplayName("NG原因")] public IReadOnlyList<string> Reasons { get; }
    /// <summary>数量。</summary>
    [DisplayName("数量")] public int Count => Matches.Count;
    /// <summary>各实例（按得分降序）。</summary>
    [DisplayName("匹配")] public IReadOnlyList<WorkflowPose3D> Matches { get; }
    /// <summary>最佳位姿（模型 → 场景）；没找到时为空。</summary>
    [DisplayName("位姿")] public Pose3D? Pose => Matches.Count == 0 ? null : Matches[0].Pose;
    /// <summary>最佳得分。</summary>
    [DisplayName("得分")] public double Score => Matches.Count == 0 ? 0 : Matches[0].Score;
    /// <summary>摘要。</summary>
    [DisplayName("摘要")] public string Summary => (Passed ? "OK：" : "NG：" + string.Join("；", Reasons) + "。") + Result.Summary;
}

/// <summary>
/// 三维表面匹配：用模型点云（PLY/PCD，CAD 导出或扫描标准件）在场景点云里找工件，输出每个实例的位姿（模型 → 场景）。
/// 点对特征投票 + ICP 精修，任意姿态都能找；单视角扫描只看得到朝向传感器的面，得分上限约为可见面积占比，最低得分要按可见比例设。
/// 料箱/台面先去掉支撑平面。模型按文件缓存，文件改了自动重建。
/// </summary>
[WorkflowNode("Vision3D.SurfaceMatch", DisplayName = "三维表面匹配", Category = WorkflowVision3DCategories.Location, OutputType = typeof(WorkflowSurfaceMatches))]
[WorkflowOutputPorts(WorkflowPorts.Success, FailurePort = true)]
public sealed class MatchVisionSurfaceNodeModel : WorkflowNodeModel, IWorkflowNodeConfigurationValidator, IWorkflowVisionAlgorithmNode, IWorkflowPointCloudProducerNode
{
    /// <summary>实现选择。</summary>
    [Browsable(false)]
    public VisionAlgorithmSelection Algorithm { get; set; } = new() { ImplementationId = "managed.3d-surface-match" };
    /// <inheritdoc/>
    public IReadOnlyList<WorkflowVisionAlgorithmSlot> GetAlgorithmSlots() => new[] { new WorkflowVisionAlgorithmSlot("algorithm", typeof(ISurfaceMatcher), Algorithm) };
    /// <inheritdoc/>
    public override string NodeType => "Vision3D.SurfaceMatch";
    /// <summary>模型文件。</summary>
    [WorkflowProperty("模型文件", "模型点云（.ply/.pcd/.xyz…），与场景同单位；带朝外法向最好，没有时自动估计。", Category = "模型")]
    [WorkflowPropertyEditor(WorkflowPropertyEditorKeys.FilePath, Filter = "点云文件|*.ply;*.pcd;*.xyz;*.txt;*.csv;*.asc;*.pts|所有文件|*.*", DialogTitle = "选择模型点云", CheckExists = true)]
    public string ModelPath { get; set; } = string.Empty;
    /// <summary>采样比例。</summary>
    [WorkflowProperty("采样比例", "模型采样距离 = 直径 × 比例，0.005..0.2；越小越准越慢。", Category = "模型", Advanced = true)]
    public double SamplingRatio { get; set; } = .03;
    /// <summary>场景。</summary>
    [WorkflowProperty("场景点云", "本次扫描（已去掉支撑平面更稳）。", Category = "输入")]
    public WorkflowInput<WorkflowPointCloud> Scene { get; set; } = WorkflowInput<WorkflowPointCloud>.FromLiteral(null);
    /// <summary>最多实例。</summary>
    [WorkflowProperty("最多数量", "最多输出几个实例。", Category = "匹配")]
    public int MaxMatches { get; set; } = 1;
    /// <summary>最低得分。</summary>
    [WorkflowProperty("最低得分", "0..1：模型点在场景里找到同向表面的比例；单视角一般 0.15~0.4。", Category = "匹配")]
    public double MinScore { get; set; } = .2;
    /// <summary>参考点间隔。</summary>
    [WorkflowProperty("参考点间隔", "每隔几个场景采样点取一个参考点投票；越小越稳越慢。", Category = "匹配", Advanced = true)]
    public int ReferenceStep { get; set; } = 5;
    /// <summary>精修。</summary>
    [WorkflowProperty("ICP精修", "投票得到的粗位姿再做 ICP 精修（推荐）。", Category = "匹配", Advanced = true)]
    public bool Refine { get; set; } = true;
    /// <summary>判定数量下限。</summary>
    [WorkflowProperty("数量下限", "找到的实例少于它判 NG；0 表示不判。", Category = "判定")]
    public int MinCount { get; set; } = 1;

    /// <summary>参数。</summary>
    public SurfaceMatchOptions Options() => new() { MaxMatches = MaxMatches, MinScore = MinScore, ReferenceStep = ReferenceStep, Refine = Refine };

    /// <inheritdoc/>
    public IReadOnlyList<string> ValidateConfiguration()
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(ModelPath)) errors.Add("必须填写模型文件。");
        if (Scene is not { Source: WorkflowValueSource.Binding, Binding: not null, LiteralValue: null }) errors.Add("场景点云必须为绑定。");
        try { Options().Validate(); new SurfaceModelOptions { SamplingRatio = SamplingRatio }.Validate(); } catch (ArgumentException ex) { errors.Add(ex.Message); }
        if (MinCount < 0 || MinCount > MaxMatches) errors.Add("数量下限必须在0..最多数量。");
        return errors;
    }
}

/// <summary>执行三维表面匹配。</summary>
public sealed class MatchVisionSurfaceNodeHandler : WorkflowSideEffectFreeNodeHandler<MatchVisionSurfaceNodeModel>
{
    // 模型按（完整路径、修改时间、长度、采样比例、实现）缓存，只留抽稀后的模型（原始点云读完即放）。
    // 点对表随模型常驻，约 8 字节 × 点数²（4000 点约 128 MB）：按点数² 合计封顶，超出时清空重建，多配方切换不会无限占内存。
    private const long MaxCachedPairs = 40_000_000;
    private static readonly ConcurrentDictionary<string, SurfaceModel> Models = new(StringComparer.OrdinalIgnoreCase);
    private static readonly object CacheGate = new();

    /// <inheritdoc />
    protected override IEnumerable<WorkflowRuntimeCapabilityRequirement> GetRequiredCapabilities(MatchVisionSurfaceNodeModel node) =>
        new[] { WorkflowRuntimeCapabilityRequirement.Require<ISurfaceMatcher>() };

    /// <inheritdoc/>
    protected override ValueTask<NodeExecutionResult> ExecuteAsync(MatchVisionSurfaceNodeModel node, IWorkflowNodeExecutionContext context, CancellationToken cancellationToken)
    {
        var scene = context.ResolveInput(node.Scene) ?? throw new InvalidOperationException("场景点云为空。");
        var path = Path.GetFullPath(node.ModelPath.Trim());
        var info = new FileInfo(path);
        if (!info.Exists) throw new FileNotFoundException("模型文件不存在。", path);
        var key = string.Join("|", path, info.LastWriteTimeUtc.Ticks.ToString(CultureInfo.InvariantCulture), info.Length.ToString(CultureInfo.InvariantCulture),
            node.SamplingRatio.ToString("R", CultureInfo.InvariantCulture), node.Algorithm.ImplementationId);
        var found = WorkflowVisionAlgorithmInvocation.Invoke(context, node.Algorithm, "managed.3d-surface-match", (ISurfaceMatcher algorithm) =>
        {
            if (!Models.TryGetValue(key, out var model))
            {
                model = algorithm.CreateModel(PointCloudFile.Read(path, EPointCloudFileFormat.Auto, scene.Unit), new SurfaceModelOptions { SamplingRatio = node.SamplingRatio }, cancellationToken);
                lock (CacheGate)
                {
                    long pairs = (long)model.Sampled.Count * model.Sampled.Count;
                    foreach (var cached in Models.Values) pairs += (long)cached.Sampled.Count * cached.Sampled.Count;
                    if (pairs > MaxCachedPairs || Models.Count >= 8) Models.Clear();
                    Models[key] = model;
                }
            }
            return (Model: model, Result: algorithm.Find(model, scene.Cloud, node.Options(), cancellationToken));
        }, cancellationToken);
        var reasons = new List<string>();
        if (node.MinCount > 0 && found.Result.Matches.Count < node.MinCount)
            reasons.Add(string.Format(CultureInfo.InvariantCulture, "找到 {0} 个 < {1}", found.Result.Matches.Count, node.MinCount));
        var result = new WorkflowSurfaceMatches(scene.FrameId, found.Result, reasons);
        var model = found.Model.Sampled;
        var overlays = found.Result.Matches.SelectMany((m, i) => Vision3DClouds.Axes(m.Pose, model, $"#{i} ")).ToArray();
        var view = new WorkflowPointCloudScene(() => new WorkflowPointCloud(scene.FrameId, scene.SourceId,
                Vision3DClouds.Merge(scene.Cloud, found.Result.Matches.Select((m, i) => (m.Pose.Apply(model), Vision3DClouds.Palette(i))).ToArray()), "灰：场景；彩：匹配到的模型"),
            overlays: overlays, caption: "灰色为场景，彩色为按位姿摆放的模型", coloring: EPointCloudColoring.Rgb);
        return Polyfill.FromResult(NodeExecutionResult.Continue(output: result, projection: WorkflowVisionFrameScope.StagePointCloudScene(context, view)));
    }
}

/// <summary>点云结果的显示辅助：着色、合并、坐标轴。</summary>
internal static class Vision3DClouds
{
    public const int OkColor = 0x30D060;
    public const int NgColor = 0xFF4040;
    private const int Gray = 0x9A9A9A;
    private static readonly int[] Colors = { 0xFF6B35, 0x2EC4B6, 0xF7C548, 0x9B5DE5, 0x00BBF9, 0xF15BB5, 0x8AC926, 0xFF924C, 0x4D96FF, 0xC77DFF, 0x06D6A0, 0xEF476F };

    /// <summary>第 i 种区分色。</summary>
    public static int Palette(int i) => Colors[((i % Colors.Length) + Colors.Length) % Colors.Length];

    private static void Put(byte[] rgb, int point, int color) { rgb[point * 3] = (byte)(color >> 16); rgb[point * 3 + 1] = (byte)(color >> 8); rgb[point * 3 + 2] = (byte)color; }

    /// <summary>按类着色（不属于任何类的为灰色）；保留有序结构。</summary>
    public static VisionPointCloud ColorClusters(VisionPointCloud cloud, PointCloudClusterResult clusters)
    {
        var rgb = new byte[cloud.Count * 3];
        for (int i = 0; i < cloud.Count; i++) Put(rgb, i, Gray);
        for (int c = 0; c < clusters.Clusters.Count; c++) foreach (int i in clusters.Clusters[c].Indices) Put(rgb, i, Palette(c));
        return VisionPointCloud.Adopt(cloud.ToPositionArray(), cloud.Width, cloud.Height, colors: rgb, unit: cloud.Unit);
    }

    /// <summary>内点橙色、其余灰色。</summary>
    public static VisionPointCloud Highlight(VisionPointCloud cloud, IReadOnlyList<int> indices)
    {
        var rgb = new byte[cloud.Count * 3];
        for (int i = 0; i < cloud.Count; i++) Put(rgb, i, Gray);
        foreach (int i in indices) Put(rgb, i, Palette(0));
        return VisionPointCloud.Adopt(cloud.ToPositionArray(), cloud.Width, cloud.Height, colors: rgb, unit: cloud.Unit);
    }

    /// <summary>底图灰色，叠加若干彩色点云（合并为无序点云）。</summary>
    public static VisionPointCloud Merge(VisionPointCloud background, params (VisionPointCloud Cloud, int Color)[] parts)
    {
        long total = background.Count + parts.Sum(p => (long)p.Cloud.Count);
        if (total > int.MaxValue / 3) throw new InvalidOperationException("显示点数过多。");
        var xyz = new float[total * 3]; var rgb = new byte[total * 3]; int at = 0;
        void Add(VisionPointCloud cloud, int color)
        {
            cloud.CopyPositions(0, xyz, at * 3, cloud.Count);
            for (int i = 0; i < cloud.Count; i++) Put(rgb, at + i, color);
            at += cloud.Count;
        }
        Add(background, Gray);
        foreach (var (cloud, color) in parts) Add(cloud, color);
        return VisionPointCloud.Adopt(xyz, colors: rgb, unit: background.Unit);
    }

    /// <summary>位姿坐标轴，轴长取参照点云包围盒对角线的 1/5。</summary>
    public static IReadOnlyList<PointCloudOverlay> Axes(Pose3D pose, VisionPointCloud reference, string name)
    {
        var box = reference.GetBounds();
        double length = box is Box3D b ? Math.Sqrt(Square(b.Max.X - b.Min.X) + Square(b.Max.Y - b.Min.Y) + Square(b.Max.Z - b.Min.Z)) / 5 : 1;
        return PointCloudOverlay.PoseAxes(pose, length > 0 && Polyfill.IsFinite(length) ? length : 1, name);
    }

    private static double Square(double v) => v * v;
}
