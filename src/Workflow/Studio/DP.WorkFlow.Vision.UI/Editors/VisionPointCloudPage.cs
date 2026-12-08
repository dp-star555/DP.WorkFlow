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

/// <summary>
/// 点云查看页模型：按节点读取最新三维场景，序号变化时才交给界面重建渲染器。
/// 高度图节点的点云在后台转换，转换完成前 <see cref="Refresh"/> 保留上一个场景并在状态里提示。
/// </summary>
public sealed class VisionPointCloudPageModel
{
    private readonly IWorkflowPointCloudPreviewSource? _clouds;
    private long _shown = -1, _requested = -1;
    private Task<WorkflowPointCloudPreview>? _pending;
    private string? _error;

    /// <summary>创建模型。</summary>
    /// <param name="nodeId">节点身份。</param><param name="clouds">点云预览源；宿主未提供时页面只显示提示。</param>
    public VisionPointCloudPageModel(string nodeId, IWorkflowPointCloudPreviewSource? clouds)
    {
        NodeId = nodeId ?? throw new ArgumentNullException(nameof(nodeId));
        _clouds = clouds;
    }

    /// <summary>节点身份。</summary>
    public string NodeId { get; }

    /// <summary>当前显示的场景；尚未运行时为空。</summary>
    public WorkflowPointCloudScene? Scene { get; private set; }

    /// <summary>当前显示的点云；尚未运行时为空。</summary>
    public WorkflowPointCloud? Current => Scene?.Cloud;

    /// <summary>正在后台生成新场景的点云。</summary>
    public bool IsLoading => _pending is not null;

    /// <summary>状态文字。</summary>
    public string Status => _clouds is null ? "宿主没有提供点云预览。"
        : _error is not null ? "点云生成失败：" + _error
        : IsLoading ? "正在由高度图生成点云…"
        : Scene is null ? "还没有本节点的运行结果，请先运行流程。"
        : Scene.Caption.Length == 0 ? Scene.Cloud.Summary : Scene.Cloud.Summary + "；" + Scene.Caption;

    /// <summary>读取最新预览；显示的场景变化（含被撤销、后台转换完成）时返回 true。</summary>
    public bool Refresh()
    {
        var preview = _clouds?.CapturePointCloud(NodeId);
        long sequence = preview?.Sequence ?? 0;
        if (sequence != _requested)
        {
            _requested = sequence;
            _pending = null;
            if (preview is null || preview.Scene.IsCloudReady) return Show(preview, sequence);
            var scene = preview.Scene;
            _pending = Task.Run(() => { _ = scene.Cloud; return preview; });
        }
        if (_pending is not { IsCompleted: true } done) return false;
        _pending = null;
        if (done.Status == TaskStatus.RanToCompletion) return Show(done.Result, sequence);
        _error = done.Exception?.GetBaseException().Message ?? "已取消";
        Scene = null; _shown = sequence;
        return true;
    }

    private bool Show(WorkflowPointCloudPreview? preview, long sequence)
    {
        _error = null;
        if (sequence == _shown) return false;
        _shown = sequence;
        Scene = preview?.Scene;
        return true;
    }
}
