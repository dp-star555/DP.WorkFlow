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
/// <param name="Cloud">点云结果。</param><param name="Sequence">单调预览序号。</param><param name="ExecutionSequence">产生本预览的运行输出提交序号。</param>
public sealed record WorkflowPointCloudPreview(WorkflowPointCloud Cloud, long Sequence, long ExecutionSequence);

public sealed partial class WorkflowVisionFrameScope : IWorkflowPointCloudPreviewSource
{
    private readonly Dictionary<string, WorkflowPointCloudPreview> _pointClouds = new(StringComparer.Ordinal);

    /// <summary>
    /// 登记点云输出的预览：提交后界面可以按节点读取点云显示。点云没有像素租约，不计入帧预算；
    /// 同一节点的新输出替换旧预览，根运行开始时随上一轮一起清空。
    /// </summary>
    /// <param name="context">节点执行上下文。</param><param name="cloud">点云结果。</param>
    /// <returns>投影；宿主没有注册帧作用域时为空。</returns>
    public static IWorkflowNodeOutputProjection? StagePointCloud(IWorkflowNodeExecutionContext context, WorkflowPointCloud cloud)
    {
        Guard.NotNull(context); Guard.NotNull(cloud);
        return context.Services.GetService(typeof(IWorkflowVisionFrameScope)) is WorkflowVisionFrameScope scope
            ? new PointCloudProjection(scope, context.Node.Id, cloud) : null;
    }

    /// <inheritdoc/>
    public WorkflowPointCloudPreview? CapturePointCloud(string nodeId)
    {
        lock (_gate) return _disposed ? null : _pointClouds.TryGetValue(nodeId, out var preview) ? preview : null;
    }

    private void PublishPointCloud(string nodeId, WorkflowPointCloud cloud, long executionSequence)
    {
        lock (_gate)
        {
            Guard.NotDisposed(_disposed, this);
            _pointClouds[nodeId] = new WorkflowPointCloudPreview(cloud, ++_sequence, executionSequence);
        }
    }

    private void InvalidatePointCloudsFrom(long executionSequence)
    {
        foreach (var key in _pointClouds.Where(item => item.Value.ExecutionSequence >= executionSequence).Select(item => item.Key).ToArray())
            _pointClouds.Remove(key);
    }

    private sealed class PointCloudProjection(WorkflowVisionFrameScope scope, string nodeId, WorkflowPointCloud cloud) : IWorkflowNodeOutputProjection
    {
        public void Commit(long executionSequence) => scope.PublishPointCloud(nodeId, cloud, executionSequence);
        public void Retire() { }
    }
}
