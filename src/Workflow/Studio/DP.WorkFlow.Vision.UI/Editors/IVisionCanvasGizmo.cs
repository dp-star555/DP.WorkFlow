using DP.Vision;
using DP.Vision.Algorithms;

namespace DP.WorkFlow.Vision.UI;

/// <summary>
/// 图像页上可拖动编辑节点几何参数的叠加控件（卡尺、找线、找圆）。坐标均为原图像素；
/// 节点绑定坐标系时由页面提供本帧坐标系，控件负责局部 ↔ 原图换算。
/// </summary>
public interface IVisionCanvasGizmo
{
    /// <summary>当前能否在图上显示和拖动。</summary>
    bool IsEditable { get; }
    /// <summary>是否正在拖动。</summary>
    bool IsDragging { get; }
    /// <summary>几何参数签名；变化时预览需要重绘。</summary>
    string Key { get; }
    /// <summary>状态栏中的尺寸说明。</summary>
    string Caption { get; }
    /// <summary>状态栏中的操作提示。</summary>
    string Hint { get; }
    /// <summary>本帧坐标系（节点绑定坐标系时由页面设置）。</summary>
    VisionCoordinateSystem? Coordinates { get; set; }
    /// <summary>生成叠加图形；控制点按屏幕像素固定大小。</summary>
    /// <param name="imagePixelsPerScreenPixel">当前缩放下 1 个屏幕像素对应的原图像素。</param>
    IReadOnlyList<Visual> Visuals(double imagePixelsPerScreenPixel);
    /// <summary>命中测试。</summary>
    /// <param name="point">原图坐标。</param><param name="imagePixelsPerScreenPixel">每屏幕像素对应的原图像素。</param>
    EVisionCaliperHandle? Hit(PointD point, double imagePixelsPerScreenPixel);
    /// <summary>开始拖动。</summary>
    /// <param name="handle">控制点。</param><param name="point">按下位置。</param><param name="imagePixelsPerScreenPixel">每屏幕像素对应的原图像素。</param>
    void BeginDrag(EVisionCaliperHandle handle, PointD point, double imagePixelsPerScreenPixel = 1);
    /// <summary>拖动并写回节点参数。</summary>
    /// <param name="point">当前指针位置。</param><returns>参数发生变化时返回真。</returns>
    bool Drag(PointD point);
    /// <summary>结束拖动。</summary><returns>本次拖动是否修改了参数。</returns>
    bool EndDrag();
    /// <summary>“卡尺”下拉可选的布局；空表示不显示下拉。</summary>
    IReadOnlyList<VisionCaliperLayoutChoice> Layouts { get; }
    /// <summary>当前布局。</summary>
    VisionCaliperLayoutChoice? Layout { get; }
    /// <summary>能否在下拉中切换布局。</summary>
    bool CanSwitchLayout { get; }
    /// <summary>切换布局并保持在图上的位置。</summary>
    /// <param name="layout">目标布局。</param><returns>参数发生变化时返回真。</returns>
    bool SetLayout(EVisionCaliperLayout layout);
}

/// <summary>
/// 节点 → 图上编辑器的注册表。通用图像页只向这里要编辑器，不认识具体节点；
/// 新节点需要专用图上编辑器时注册一个工厂即可（宿主启动时调用 <see cref="Register"/>）。
/// </summary>
public static class VisionCanvasGizmos
{
    private static readonly object s_gate = new();
    private static Func<IWorkflowNodeModel, IVisionCanvasGizmo?>[] s_factories =
    [
        node => node is MeasureVisionCaliperNodeModel caliper ? new VisionCaliperGizmo(caliper) : null,
        node => node is FindVisionShapeNodeModel find ? new VisionFindShapeGizmo(find) : null,
    ];

    /// <summary>注册工厂；后注册的优先。工厂对不认识的节点返回空。</summary>
    /// <param name="factory">为节点创建编辑器的工厂。</param>
    public static void Register(Func<IWorkflowNodeModel, IVisionCanvasGizmo?> factory)
    {
        if (factory is null) throw new ArgumentNullException(nameof(factory));
        lock (s_gate) s_factories = [factory, .. s_factories];
    }

    /// <summary>为节点创建图上编辑器；没有注册的节点返回空。</summary>
    /// <param name="node">节点（编辑副本）。</param>
    public static IVisionCanvasGizmo? Create(IWorkflowNodeModel node)
    {
        foreach (var factory in Volatile.Read(ref s_factories))
            if (factory(node) is { } gizmo) return gizmo;
        return null;
    }
}
