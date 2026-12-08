using DP.Vision;
using DP.WorkFlow.UI;
using DP.WorkFlow.UI.Wpf;
using System.Windows;

namespace DP.WorkFlow.Vision.UI.Wpf;

/// <summary>图像页内嵌面板的上下文。</summary>
/// <param name="ShowView">切换画布视图。</param>
public sealed record VisionFrameEditorPaneContext(Action<int> ShowView);

/// <summary>可在画布上拾取点的内嵌面板（如模板制作的“在图上设原点/方向”）。</summary>
internal interface IVisionFramePickPane
{
    /// <summary>正在等待图上点击。</summary>
    bool IsPicking { get; }
    /// <summary>接收图上点击（原图坐标）。</summary>
    void Pick(PointD point);
}

/// <summary>
/// 图像页专用部分（<see cref="VisionFrameEditorExtension"/>）在本平台的界面：左侧分页和画布旁的内嵌面板。
/// 通用图像页只遍历这里的注册，不认识具体扩展；新的专用部分在宿主启动时注册。
/// </summary>
public static class VisionFrameEditorPanels
{
    private static readonly object s_gate = new();
    private static (string Id, string Title, Func<VisionFrameEditorExtension, FrameworkElement?> Create)[] s_sidePanels =
    [
        ("MeasureItems", "测量项", e => e is VisionMeasureGroupExtension group ? new VisionMeasureItemListControl(group) : null),
        ("Profile", "截面曲线", e => e is VisionProfileExtension profile ? new VisionProfileChartControl(profile) : null),
    ];
    private static Func<VisionFrameEditorExtension, VisionFrameEditorPaneContext, FrameworkElement?>[] s_panes =
    [
        (e, context) => e is VisionTemplateExtension template ? new VisionTemplateEditorControl(template.Draft, context.ShowView,
            () => template.TryAsync(), async path => { await template.Page.ReadPreviewAsync(path); await template.TryAsync(true); },
            () => template.TemplateReference, template.Page.IsAuthoringCanvas) : null,
    ];

    /// <summary>注册左侧分页；工厂对不适用的扩展返回空。</summary>
    /// <param name="id">分页标识。</param><param name="title">分页标题。</param><param name="create">工厂。</param>
    public static void RegisterSidePanel(string id, string title, Func<VisionFrameEditorExtension, FrameworkElement?> create)
    {
        if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(title) || create is null) throw new ArgumentException("分页标识、标题和工厂不能为空。");
        lock (s_gate) s_sidePanels = [.. s_sidePanels, (id, title, create)];
    }

    /// <summary>注册画布旁的内嵌面板；工厂对不适用的扩展返回空。</summary>
    /// <param name="create">工厂。</param>
    public static void RegisterPane(Func<VisionFrameEditorExtension, VisionFrameEditorPaneContext, FrameworkElement?> create)
    {
        if (create is null) throw new ArgumentNullException(nameof(create));
        lock (s_gate) s_panes = [.. s_panes, create];
    }

    internal static IEnumerable<WorkflowWpfNodeEditorSidePanel> SidePanels(VisionFrameEditorPageModel model)
    {
        foreach (var extension in model.Extensions)
            foreach (var (id, title, create) in Volatile.Read(ref s_sidePanels))
                if (create(extension) is { } control) yield return new WorkflowWpfNodeEditorSidePanel(id, title, control);
    }

    internal static IEnumerable<FrameworkElement> Panes(VisionFrameEditorPageModel model, VisionFrameEditorPaneContext context)
    {
        foreach (var extension in model.Extensions)
            foreach (var create in Volatile.Read(ref s_panes))
                if (create(extension, context) is { } pane) yield return pane;
    }
}
