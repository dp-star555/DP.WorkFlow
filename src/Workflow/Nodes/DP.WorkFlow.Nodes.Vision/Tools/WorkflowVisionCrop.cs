using DP.Vision;
using DP.Vision.Algorithms;

namespace DP.WorkFlow;

/// <summary>
/// 只接受矩形输入的算子（网络分类/检测、字符验证）的范围：
/// 没画 ROI 时就是原图轴对齐矩形（全图或“左/上边界、宽、高”），与以前一致；
/// 画了一个矩形 ROI（可旋转，可跟随定位坐标系）时，按一个原图像素的间距摆正裁出来再交给算子，
/// 结果用 <see cref="CropToImage"/> 换回原图。
/// </summary>
public sealed class WorkflowVisionCrop : IDisposable
{
    private readonly LocatedRoiPreview? _preview;
    private readonly ImageFrame? _cropFrame;

    private WorkflowVisionCrop(ImageFrame frame, PixelBounds bounds, Geometry area, LocatedRoiPreview? preview, ImageFrame? cropFrame)
    {
        Frame = frame; Bounds = bounds; Area = area; _preview = preview; _cropFrame = cropFrame;
    }

    /// <summary>交给算子的图像：原图，或摆正后的裁图。</summary>
    public ImageFrame Frame { get; }
    /// <summary><see cref="Frame"/> 中的矩形范围。</summary>
    public PixelBounds Bounds { get; }
    /// <summary>范围在原图中的几何（显示用）。</summary>
    public Geometry Area { get; }
    /// <summary>裁图坐标到原图坐标；没有摆正裁剪时为空（结果已是原图坐标）。</summary>
    public CoordinateMatrix2D? CropToImage => _preview?.PreviewToImage;

    /// <summary>解析节点范围。</summary>
    /// <param name="node">节点。</param><param name="frame">原图。</param><param name="context">执行上下文。</param>
    /// <param name="interpolation">摆正时的插值。</param><param name="token">取消。</param>
    public static WorkflowVisionCrop Resolve(AnalyzeVisionFrameNodeModel node, ImageFrame frame, IWorkflowNodeExecutionContext context,
        EImageInterpolation interpolation, CancellationToken token)
    {
        Guard.NotNull(node); Guard.NotNull(frame); Guard.NotNull(context);
        var rois = (node.Regions ?? new()).Where(r => r is { Enabled: true }).ToArray();
        if (rois.Length == 0)
        {
            if (node.Coordinates is not null) throw new InvalidOperationException("跟随定位时必须画一个矩形范围。");
            var bounds = node.Bounds(frame);
            return new WorkflowVisionCrop(frame, bounds, Rectangle(bounds), null, null);
        }
        var local = rois[0].ToGeometry() as RectangleGeometry ?? throw new InvalidOperationException("范围必须是矩形。");
        var coordinates = node.ResolveCoordinates(frame, context);
        var image = coordinates is null ? local : coordinates.ToImageGeometry(local) as RectangleGeometry
            ?? throw new InvalidOperationException("定位坐标系含错切或非等比缩放，矩形范围无法摆正；请使用相似变换的坐标系。");
        if (AxisAligned(image, out var exact))
            return new WorkflowVisionCrop(frame, exact, image, null, null);
        var preview = LocatedRoiPreview.Straighten(frame, image, interpolation, token);
        try
        {
            // 裁图是新像素：新帧身份；几何已变，不沿用拍摄来源。
            var cropFrame = new ImageFrame(Guid.NewGuid().ToString("N"), preview.Image, string.Empty);
            return new WorkflowVisionCrop(cropFrame, new PixelBounds(0, 0, preview.Image.Info.Width, preview.Image.Info.Height), image, preview, cropFrame);
        }
        catch
        {
            preview.Dispose();
            throw;
        }
    }

    /// <summary>节点配置检查：最多一个启用的矩形包含 ROI；画了 ROI 时不能再用“左/上边界、宽、高”。</summary>
    public static IEnumerable<string> Validate(AnalyzeVisionFrameNodeModel node)
    {
        var rois = (node.Regions ?? new()).Where(r => r is { Enabled: true }).ToArray();
        if (rois.Length > 1) yield return "范围只能是一个矩形。";
        if (rois.Any(r => r.Exclude || r.Shape != EWorkflowVisionRoiShape.Rectangle)) yield return "范围必须是一个包含矩形（可旋转），不支持排除区域、椭圆或多边形。";
        if (rois.Length > 0 && !node.FullImage) yield return "画了矩形范围时请打开“全图”，范围以画的矩形为准。";
    }

    private static Geometry Rectangle(PixelBounds b) =>
        new RectangleGeometry(new PointD(b.X + b.Width / 2.0, b.Y + b.Height / 2.0), b.Width, b.Height);

    /// <summary>不旋转且边界落在整数像素上时直接用原图范围，结果与不画 ROI 完全一致，不做重采样。</summary>
    private static bool AxisAligned(RectangleGeometry r, out PixelBounds bounds)
    {
        bounds = default;
        // 只认 0°：转了 180° 的工件要摆正（倒过来）再送算子。
        if (Math.Abs(Math.IEEERemainder(r.Angle, 2 * Math.PI)) > 1e-9) return false;
        double x = r.Center.X - r.Width / 2, y = r.Center.Y - r.Height / 2;
        if (Math.Abs(x - Math.Round(x)) > 1e-6 || Math.Abs(y - Math.Round(y)) > 1e-6
            || Math.Abs(r.Width - Math.Round(r.Width)) > 1e-6 || Math.Abs(r.Height - Math.Round(r.Height)) > 1e-6) return false;
        bounds = new PixelBounds((int)Math.Round(x), (int)Math.Round(y), (int)Math.Round(r.Width), (int)Math.Round(r.Height));
        return bounds.Width > 0 && bounds.Height > 0;
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        _cropFrame?.Dispose();
        _preview?.Dispose();
    }
}
