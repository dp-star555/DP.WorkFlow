using DP.Vision;
using DP.Vision.Algorithms;
using DP.Vision.Tools;
using DP.Vision.UI;

namespace DP.WorkFlow.Vision.UI;

/// <summary>
/// 切换节点的坐标系绑定，并按本帧坐标系换算已保存的范围：面积ROI、卡尺端点（圆弧卡尺为圆心、半径与起始角）及间隔、鲁棒直线距离阈值、找线找圆的长度参数与起始角。
/// 换算经过同一张原图：旧局部（或原图）→ 原图 → 新局部（或原图），图上位置保持不变。
/// 需要节点输入图像和坐标来源已在本轮运行；几何点保持其显式输入空间，不改写数值。
/// </summary>
public static class VisionCoordinateRebinding
{
    /// <summary>绑定或更换坐标来源；同一坐标系的不同来源只改绑定，局部数值保持。</summary>
    /// <param name="node">要修改的节点（属性面板或编辑窗口的副本）。</param>
    /// <param name="sourceNodeId">已成功运行的坐标来源节点。</param>
    /// <param name="frames">本轮运行预览。</param>
    public static void Bind(AnalyzeVisionFrameNodeModel node, string sourceNodeId, IWorkflowVisionPreviewSource frames)
    {
        Guard.NotNull(node); Guard.NotNull(frames);
        if (!node.SupportsCoordinates) throw new InvalidOperationException("此节点不支持坐标系。");
        if (string.IsNullOrWhiteSpace(sourceNodeId) || sourceNodeId == node.Id) throw new InvalidOperationException("请选择其它节点构建的坐标系。");
        using var input = CaptureInput(node, frames);
        using var preview = frames.Capture(sourceNodeId);
        var target = (preview?.Facts as IVisionCoordinateResult)?.CoordinateSystem
            ?? throw new InvalidOperationException("所选坐标系还没有本帧结果，请先运行流程（坐标来源需成功构建）。");
        target.ValidateFrame(input.Frame);
        var current = node.Coordinates is { } binding ? Current(binding, input.Frame, frames) : null;
        if (current is null && node.RangeCapability == EWorkflowVisionRange.Region && !node.Regions.Any(r => r.Enabled && !r.Exclude))
            throw new InvalidOperationException("请先在“图像与测量范围”页绘制包含ROI，再选择坐标系。");
        // 同一坐标系定义的另一来源：局部表达含义相同，只换绑定。
        bool sameDefinition = current is not null && current.Definition.Signature == target.Definition.Signature;
        if (!sameDefinition) Apply(node, current, target);
        node.Coordinates = WorkflowVisionCoordinateBinding.Capture(sourceNodeId, target);
        node.FullImage = true;
    }

    /// <summary>解除坐标系，范围换算回当前原图表达。</summary>
    /// <param name="node">要修改的节点。</param>
    /// <param name="frames">本轮运行预览。</param>
    public static void Unbind(AnalyzeVisionFrameNodeModel node, IWorkflowVisionPreviewSource frames)
    {
        Guard.NotNull(node); Guard.NotNull(frames);
        if (node.Coordinates is not { } binding) return;
        using var input = CaptureInput(node, frames);
        Apply(node, Current(binding, input.Frame, frames), null);
        node.Coordinates = null; node.FullImage = true;
    }

    // 先算出全部新值再一次写入；任何一项失败都不留下半改的配置。面积ROI在这里统一换算，节点自有参数（端点、长度、角度）由节点自己换算。
    private static void Apply(AnalyzeVisionFrameNodeModel node, VisionCoordinateSystem? from, VisionCoordinateSystem? to)
    {
        List<WorkflowVisionRoi> Map(IEnumerable<WorkflowVisionRoi> source) => source.Select(r =>
        {
            var geometry = r.ToGeometry();
            var image = from?.ToImageGeometry(geometry) ?? geometry;
            return MapRegion(new RoiDefinition(r.Id, to?.ToLocalGeometry(image) ?? image, r.Exclude ? ERoiPurpose.Exclude : ERoiPurpose.Include, r.Enabled));
        }).ToList();
        var remap = new VisionLocalRemap(from, to, node.UsesLocalDistances, Map);
        List<WorkflowVisionRoi>? regions = node.RangeCapability != EWorkflowVisionRange.Region ? null : Map(node.Regions);
        var write = node.PrepareCoordinateRemap(remap);
        write?.Invoke();
        if (regions is not null) node.Regions = regions;
    }

    private static WorkflowVisionPreview CaptureInput(AnalyzeVisionFrameNodeModel node, IWorkflowVisionPreviewSource frames)
    {
        if (node.Frame.Binding is not { IsPublicData: false } binding)
            throw new InvalidOperationException("换算范围需要节点图像绑定上游节点；公共数据绑定可运行，但无法确定预览图像。");
        return frames.Capture(binding.NodeId) ?? throw new InvalidOperationException("尚无输入图像结果，请先运行流程。");
    }

    private static VisionCoordinateSystem Current(WorkflowVisionCoordinateBinding binding, ImageFrame frame, IWorkflowVisionPreviewSource frames)
    {
        if (binding.System.Binding is not { IsPublicData: false } source || source.MemberPath != "CoordinateSystem")
            throw new InvalidOperationException("当前坐标系绑定不是直接来自坐标来源节点，无法换算。");
        using var preview = frames.Capture(source.NodeId);
        var system = (preview?.Facts as IVisionCoordinateResult)?.CoordinateSystem
            ?? throw new InvalidOperationException("当前坐标系本帧没有结果，无法换算范围；请先运行流程。");
        binding.Validate(system, frame);
        return system;
    }

    /// <summary>图上ROI转成节点保存的ROI配置。</summary>
    /// <param name="roi">ROI定义。</param><returns>配置项。</returns>
    internal static WorkflowVisionRoi MapRegion(RoiDefinition roi)
    {
        var value = new WorkflowVisionRoi { Id = roi.Id, Enabled = roi.Enabled, Exclude = roi.Purpose == ERoiPurpose.Exclude };
        switch (roi.Shape)
        {
            case RectangleGeometry r:
                value.Shape = EWorkflowVisionRoiShape.Rectangle; value.CenterX = r.Center.X; value.CenterY = r.Center.Y;
                value.Width = r.Width; value.Height = r.Height; value.Angle = r.Angle; break;
            case EllipseGeometry e:
                value.Shape = EWorkflowVisionRoiShape.Ellipse; value.CenterX = e.Center.X; value.CenterY = e.Center.Y;
                value.Width = e.RadiusX * 2; value.Height = e.RadiusY * 2; value.Angle = e.Angle; break;
            case ContourGeometry { Closed: true, Filled: true } c:
                value.Shape = EWorkflowVisionRoiShape.Polygon;
                value.Points = c.Points.Select(p => new WorkflowVisionRoiPoint { X = p.X, Y = p.Y }).ToList(); break;
            default: throw new ArgumentException("开放轮廓或点不能作为面积ROI，未修改节点参数。");
        }
        return value;
    }
}
