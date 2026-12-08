using DP.Vision;
using DP.Vision.Algorithms;
using DP.Vision.UI;
using DP.WorkFlow.UI;

namespace DP.WorkFlow.Vision.UI;

/// <summary>
/// 图像页的专用部分（测量组的测量项、模板制作等）。通用图像页只通过这些钩子调用它，不认识具体扩展；
/// 平台层按扩展类型注册左侧分页或内嵌面板（WinForms/WPF 的 <c>VisionFrameEditorPanels</c>）。
/// 画布相关的钩子（<see cref="Key"/>、<see cref="Layers"/>、<see cref="OwnsView"/>、<see cref="Capture"/>、<see cref="OnFrame"/>、<see cref="OnResults"/>）
/// 在页面锁内调用，不能回调页面的加锁成员。
/// </summary>
public abstract class VisionFrameEditorExtension : IDisposable
{
    /// <summary>挂到页面上。</summary>
    /// <param name="page">所属页面。</param>
    protected VisionFrameEditorExtension(VisionFrameEditorPageModel page) => Page = page ?? throw new ArgumentNullException(nameof(page));

    /// <summary>所属页面。</summary>
    public VisionFrameEditorPageModel Page { get; }

    /// <summary>追加到“图展示”下拉的视图（编号由扩展自定，不能与 0、1 冲突）。</summary>
    public virtual IEnumerable<VisionFrameView> Views => Array.Empty<VisionFrameView>();

    /// <summary>由扩展自己生成画面的视图。</summary>
    /// <param name="view">视图编号。</param>
    public virtual bool OwnsView(int view) => false;

    /// <summary>生成自有视图的画面；页面已清空去重键。</summary>
    /// <param name="view">视图编号。</param><param name="sequence">页面统一序号。</param>
    public virtual CanvasFrame? Capture(int view, long sequence) => null;

    /// <summary>自有视图上画布使用的ROI编辑器（如模板制作区域），没有时为空。</summary>
    /// <param name="view">视图编号。</param>
    public virtual RoiEditor? CanvasEditor(int view) => null;

    /// <summary>自有视图上编辑的是可用全部面积工具（含画笔/橡皮）的制作区域。</summary>
    /// <param name="view">视图编号。</param>
    public virtual bool MakesRegions(int view) => false;

    /// <summary>自有视图的状态栏文字；为空时用页面状态，且画面为空时保留上一帧。</summary>
    /// <param name="view">视图编号。</param>
    public virtual string? StatusFor(int view) => null;

    /// <summary>打开页面时的默认视图；为空时用页面规则。</summary>
    public virtual int? DefaultView => null;

    /// <summary>影响画面的配置签名，变化时页面重绘。</summary>
    public virtual string Key => "";

    /// <summary>追加的画布图层（只在可编辑视图上调用）。</summary>
    /// <param name="view">视图编号。</param>
    public virtual IEnumerable<CanvasLayer> Layers(int view) => Array.Empty<CanvasLayer>();

    /// <summary>页面拿到一帧普通图像（输入或结果）。</summary>
    /// <param name="width">图像宽度。</param><param name="height">图像高度。</param>
    public virtual void OnFrame(int width, int height) { }

    /// <summary>节点运行结果（流程运行或本窗口运行）可能变化。</summary>
    public virtual void OnResults() { }

    /// <summary>扩展会切换图上编辑器（页面据此挂上拖动处理，即使当前没有编辑器）。</summary>
    public virtual bool EditsOnCanvas => false;

    /// <summary>“卡尺”下拉的布局；为空时用图上编辑器自己的声明。</summary>
    public virtual IReadOnlyList<VisionCaliperLayoutChoice>? CaliperLayouts => null;

    /// <summary>当前布局（配合 <see cref="CaliperLayouts"/>）。</summary>
    public virtual VisionCaliperLayoutChoice? CaliperLayout => null;

    /// <summary>扩展是否接管布局（接管时下拉不可切换）。</summary>
    public bool OverridesCaliperLayouts => CaliperLayouts is not null;

    /// <summary>工具栏是否显示“有效掩膜”开关。</summary>
    public virtual bool ShowsMaskToggle => false;

    /// <summary>“有效掩膜”开关变化。</summary>
    /// <param name="visible">是否显示。</param>
    public virtual void OnShowMaskChanged(bool visible) { }

    /// <summary>参数页追加的属性。</summary>
    /// <param name="editingNode">编辑副本。</param>
    public virtual IEnumerable<WorkflowPropertyEntry> CreateProperties(IWorkflowNodeModel editingNode) => Array.Empty<WorkflowPropertyEntry>();

    /// <summary>确认节点前写回草稿。</summary>
    public virtual void PrepareCommit() { }

    /// <inheritdoc/>
    public virtual void Dispose() { }
}

/// <summary>
/// 图像页扩展注册表：按页面和节点决定挂哪些专用部分。内置测量组和模板制作；
/// 新的专用部分在宿主启动时 <see cref="Register"/>，不改通用页面。
/// </summary>
public static class VisionFrameEditorExtensions
{
    private static readonly object s_gate = new();
    private static Func<VisionFrameEditorPageModel, VisionFrameEditorExtension?>[] s_factories =
    [
        page => page.IsAuthoringCanvas || page.Node is not MeasureVisionGroupNodeModel ? null : new VisionMeasureGroupExtension(page),
        page => page.TemplateEditingEnabled && page.Node is IWorkflowVisionTemplateNode ? new VisionTemplateExtension(page) : null,
        page => page.IsAuthoringCanvas || page.Node is not MeasureVisionProfileNodeModel ? null : new VisionProfileExtension(page),
    ];

    /// <summary>注册工厂；对不适用的页面返回空。</summary>
    /// <param name="factory">工厂。</param>
    public static void Register(Func<VisionFrameEditorPageModel, VisionFrameEditorExtension?> factory)
    {
        if (factory is null) throw new ArgumentNullException(nameof(factory));
        lock (s_gate) s_factories = [.. s_factories, factory];
    }

    internal static IReadOnlyList<VisionFrameEditorExtension> Create(VisionFrameEditorPageModel page)
    {
        var created = new List<VisionFrameEditorExtension>();
        foreach (var factory in Volatile.Read(ref s_factories))
            if (factory(page) is { } extension) created.Add(extension);
        return created;
    }
}

/// <summary>按节点当前配置解析出的一次搜索：图像、父坐标系和有效范围。调用者释放。</summary>
public sealed class VisionFrameEditorSearch : IDisposable
{
    internal VisionFrameEditorSearch(ImageFrame frame, VisionCoordinateSystem? parent, WorkflowVisionResolvedRange range)
    {
        Frame = frame; Parent = parent; Range = range;
    }
    /// <summary>图像（已保留引用）。</summary>
    public ImageFrame Frame { get; }
    /// <summary>父坐标系，未绑定时为空。</summary>
    public VisionCoordinateSystem? Parent { get; }
    /// <summary>有效范围。</summary>
    public WorkflowVisionResolvedRange Range { get; }
    /// <inheritdoc/>
    public void Dispose() => Frame.Dispose();
}
