using DP.Vision;

namespace DP.WorkFlow;

/// <summary>迟到订阅者读取节点最新点云结果；点云不可变，快照直接共享引用。</summary>
public interface IWorkflowPointCloudPreviewSource
{
    /// <summary>读取节点最新点云预览，无结果时为空。</summary>
    /// <param name="nodeId">节点身份。</param><returns>预览。</returns>
    WorkflowPointCloudPreview? CapturePointCloud(string nodeId);
}

/// <summary>输出点云的节点；界面据此提供点云查看页。</summary>
public interface IWorkflowPointCloudProducerNode : IWorkflowNodeModel
{
}

/// <summary>点云预览快照。</summary>
/// <param name="Scene">三维场景（点云、关注区域、叠加线框）。</param><param name="Sequence">单调预览序号。</param><param name="ExecutionSequence">产生本预览的运行输出提交序号。</param>
public sealed record WorkflowPointCloudPreview(WorkflowPointCloudScene Scene, long Sequence, long ExecutionSequence)
{
    /// <summary>点云结果（高度图节点在第一次读取时才转换）。</summary>
    public WorkflowPointCloud Cloud => Scene.Cloud;
}

/// <summary>
/// 点云查看页显示的三维场景：点云、关注区域（有序点云的列/行，区域外变暗）和叠加线框（基准面、裁剪盒、截面线）。
/// 高度图节点的点云在界面第一次打开点云页时才由高度图转换，流程运行不承担这份开销。
/// </summary>
public sealed class WorkflowPointCloudScene
{
    private readonly Lazy<WorkflowPointCloud> _cloud;

    /// <summary>直接给出点云。</summary>
    /// <param name="cloud">点云。</param><param name="focus">关注区域。</param><param name="overlays">叠加线框。</param><param name="caption">说明。</param>
    /// <param name="coloring">建议的着色方式（例如聚类结果按 RGB），为空时沿用界面当前选择。</param>
    public WorkflowPointCloudScene(WorkflowPointCloud cloud, RegionGeometry? focus = null, IEnumerable<PointCloudOverlay>? overlays = null, string? caption = null, EPointCloudColoring? coloring = null)
        : this(Constant(cloud), focus, overlays, caption, coloring) => _ = _cloud.Value;

    /// <summary>延迟生成点云。</summary>
    /// <param name="cloud">点云工厂，只调用一次。</param><param name="focus">关注区域。</param><param name="overlays">叠加线框。</param><param name="caption">说明。</param>
    /// <param name="coloring">建议的着色方式，为空时沿用界面当前选择。</param>
    public WorkflowPointCloudScene(Func<WorkflowPointCloud> cloud, RegionGeometry? focus = null, IEnumerable<PointCloudOverlay>? overlays = null, string? caption = null, EPointCloudColoring? coloring = null)
    {
        Coloring = coloring;
        Guard.NotNull(cloud);
        _cloud = new Lazy<WorkflowPointCloud>(cloud, LazyThreadSafetyMode.ExecutionAndPublication);
        Focus = focus;
        Overlays = overlays?.Where(o => o is not null).ToArray() ?? Array.Empty<PointCloudOverlay>();
        Caption = caption ?? "";
    }

    /// <summary>点云。</summary>
    public WorkflowPointCloud Cloud => _cloud.Value;

    private static Func<WorkflowPointCloud> Constant(WorkflowPointCloud cloud)
    {
        Guard.NotNull(cloud);
        return () => cloud;
    }
    /// <summary>点云已生成（读取 <see cref="Cloud"/> 不会触发转换）。</summary>
    public bool IsCloudReady => _cloud.IsValueCreated;
    /// <summary>关注区域，为空表示不突出。</summary>
    public RegionGeometry? Focus { get; }
    /// <summary>叠加线框。</summary>
    public IReadOnlyList<PointCloudOverlay> Overlays { get; }
    /// <summary>建议的着色方式；为空时沿用界面当前选择。</summary>
    public EPointCloudColoring? Coloring { get; }
    /// <summary>场景说明（例如“高亮：ROI”）。</summary>
    public string Caption { get; }
}

public sealed partial class WorkflowVisionFrameScope : IWorkflowPointCloudPreviewSource
{
    private readonly Dictionary<string, WorkflowPointCloudPreview> _pointClouds = new(StringComparer.Ordinal);

    /// <summary>
    /// 登记点云输出的预览：提交后界面可以按节点读取点云显示。点云没有像素租约，不计入帧预算；
    /// 同一节点的新输出替换旧预览，根运行开始时随上一轮一起清空。
    /// </summary>
    /// <param name="context">节点执行上下文。</param><param name="cloud">点云结果。</param>
    /// <returns>投影；宿主没有注册帧作用域时为空。</returns>
    public static IWorkflowNodeOutputProjection? StagePointCloud(IWorkflowNodeExecutionContext context, WorkflowPointCloud cloud) =>
        StagePointCloudScene(context, new WorkflowPointCloudScene(cloud));

    /// <summary>登记三维场景预览（点云可延迟生成），规则同 <see cref="StagePointCloud"/>。</summary>
    /// <param name="context">节点执行上下文。</param><param name="scene">场景。</param>
    /// <returns>投影；宿主没有注册帧作用域时为空。</returns>
    public static IWorkflowNodeOutputProjection? StagePointCloudScene(IWorkflowNodeExecutionContext context, WorkflowPointCloudScene scene)
    {
        Guard.NotNull(context); Guard.NotNull(scene);
        return context.Services.GetService(typeof(IWorkflowVisionFrameScope)) is WorkflowVisionFrameScope scope
            ? new PointCloudProjection(scope, context.Node.Id, scene) : null;
    }

    /// <summary>合并多个投影（任一为空时跳过）。</summary>
    /// <param name="projections">投影。</param><returns>合并后的投影；全部为空时为空。</returns>
    public static IWorkflowNodeOutputProjection? Combine(params IWorkflowNodeOutputProjection?[] projections)
    {
        var present = projections.Where(p => p is not null).Cast<IWorkflowNodeOutputProjection>().ToArray();
        return present.Length switch { 0 => null, 1 => present[0], _ => new CombinedProjection(present) };
    }

    /// <inheritdoc/>
    public WorkflowPointCloudPreview? CapturePointCloud(string nodeId)
    {
        lock (_gate) return _disposed ? null : _pointClouds.TryGetValue(nodeId, out var preview) ? preview : null;
    }

    private void PublishPointCloud(string nodeId, WorkflowPointCloudScene scene, long executionSequence)
    {
        lock (_gate)
        {
            Guard.NotDisposed(_disposed, this);
            _pointClouds[nodeId] = new WorkflowPointCloudPreview(scene, ++_sequence, executionSequence);
        }
    }

    private void InvalidatePointCloudsFrom(long executionSequence)
    {
        foreach (var key in _pointClouds.Where(item => item.Value.ExecutionSequence >= executionSequence).Select(item => item.Key).ToArray())
            _pointClouds.Remove(key);
    }

    private sealed class PointCloudProjection(WorkflowVisionFrameScope scope, string nodeId, WorkflowPointCloudScene scene) : IWorkflowNodeOutputProjection
    {
        public void Commit(long executionSequence) => scope.PublishPointCloud(nodeId, scene, executionSequence);
        public void Retire() { }
    }

    private sealed class CombinedProjection(IWorkflowNodeOutputProjection[] parts) : IWorkflowNodeOutputProjection
    {
        public void Commit(long executionSequence) { foreach (var part in parts) part.Commit(executionSequence); }
        public void Retire() { foreach (var part in parts) part.Retire(); }
    }
}
