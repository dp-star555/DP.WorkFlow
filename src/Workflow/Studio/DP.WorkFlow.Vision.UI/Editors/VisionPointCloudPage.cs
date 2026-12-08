using DP.WorkFlow.UI;

namespace DP.WorkFlow.Vision.UI;

/// <summary>点云节点的查看页：显示本轮运行该节点输出的点云。只读，不修改节点配置。</summary>
public sealed class VisionPointCloudPageProvider(IWorkflowPointCloudPreviewSource? clouds = null) : IWorkflowNodeEditorPageProvider
{
    /// <summary>平台渲染器键。</summary>
    public const string RendererKey = "DP.Vision.PointCloudView";
    /// <inheritdoc/>
    public string ExtensionId => RendererKey;
    /// <inheritdoc/>
    public bool CanProvide(WorkflowNodeEditorContext context) => context.Node is IWorkflowPointCloudProducerNode;
    /// <inheritdoc/>
    public IEnumerable<WorkflowNodeEditorPageDescriptor> CreatePages(WorkflowNodeEditorContext context)
    {
        if (!CanProvide(context)) yield break;
        yield return new WorkflowNodeEditorPageDescriptor("PointCloud", "点云", WorkflowNodeEditorPageKind.Custom, 450,
            new VisionPointCloudPageModel(context.Node.Id, clouds), IconKey: "Image", RendererKey: RendererKey, Priority: 100);
    }
}

/// <summary>点云查看页模型：按节点读取最新点云预览，序号变化时才交给界面重建渲染器。</summary>
public sealed class VisionPointCloudPageModel
{
    private readonly IWorkflowPointCloudPreviewSource? _clouds;
    private long _shown = -1;

    /// <summary>创建模型。</summary>
    /// <param name="nodeId">节点身份。</param><param name="clouds">点云预览源；宿主未提供时页面只显示提示。</param>
    public VisionPointCloudPageModel(string nodeId, IWorkflowPointCloudPreviewSource? clouds)
    {
        NodeId = nodeId ?? throw new ArgumentNullException(nameof(nodeId));
        _clouds = clouds;
    }

    /// <summary>节点身份。</summary>
    public string NodeId { get; }

    /// <summary>当前显示的点云；尚未运行时为空。</summary>
    public WorkflowPointCloud? Current { get; private set; }

    /// <summary>状态文字。</summary>
    public string Status => _clouds is null ? "宿主没有提供点云预览。"
        : Current is null ? "还没有本节点的运行结果，请先运行流程。" : Current.Summary;

    /// <summary>读取最新预览；点云变化（含被撤销）时返回 true。</summary>
    public bool Refresh()
    {
        var preview = _clouds?.CapturePointCloud(NodeId);
        long sequence = preview?.Sequence ?? 0;
        if (sequence == _shown) return false;
        _shown = sequence;
        Current = preview?.Cloud;
        return true;
    }
}
