using System.ComponentModel;
using System.Text.Json.Serialization;
using DP.Vision;
using DP.Vision.Algorithms;

namespace DP.WorkFlow;

// 图像页编辑声明：通用图像页（节点详情页）只读这些声明，不按节点类型判断。
// 新节点需要不同的编辑行为时覆盖这里的成员，不改通用页面。
public abstract partial class AnalyzeVisionFrameNodeModel
{
    /// <summary>搜索范围由专用图上编辑器（如找线/找圆/找矩形）编辑；通用ROI工具和有效掩膜预览不用于此节点。</summary>
    [Browsable(false), JsonIgnore]
    public virtual bool HasDedicatedRangeEditor => false;

    /// <summary>全图且没有ROI时也显示有效掩膜（例如“创建区域”的输出就是掩膜本身）。</summary>
    [Browsable(false), JsonIgnore]
    public virtual bool AlwaysShowsEffectiveMask => false;

    /// <summary>编辑时正圆ROI保持正圆约束（例如找圆的期望圆）。</summary>
    [Browsable(false), JsonIgnore]
    public virtual bool KeepsCircularRegions => false;

    /// <summary>还没有图像时状态栏的提示；为空时用通用提示。</summary>
    [Browsable(false), JsonIgnore]
    public virtual string? NoImageHint => null;

    /// <summary>距离类参数（卡尺间隔、搜索长度、拟合阈值等）使用局部单位，换绑坐标系时按相似变换尺度换算。</summary>
    [Browsable(false), JsonIgnore]
    public virtual bool UsesLocalDistances => false;

    /// <summary>首次拿到图像时，按图像尺寸把新建节点的占位范围改为合适的默认值；用户改过或已绑定坐标系时不动。</summary>
    /// <param name="imageWidth">图像宽度。</param><param name="imageHeight">图像高度。</param>
    /// <returns>修改了配置时返回 <see langword="true"/>。</returns>
    public virtual bool FitPlaceholderRange(int imageWidth, int imageHeight) => false;

    /// <summary>
    /// 换绑坐标系时换算节点自有的局部参数（端点、长度、角度）；面积ROI由调用方统一换算。
    /// 先校验并算好全部新值，返回写入动作；校验失败时抛出且不修改节点。没有要换算的参数时返回空。
    /// </summary>
    /// <param name="remap">换算规则。</param>
    public virtual Action? PrepareCoordinateRemap(VisionLocalRemap remap) => null;
}

/// <summary>换绑坐标系时的局部参数换算：点经旧局部→原图→新局部，长度乘尺度比，角度加旋转差。</summary>
public sealed class VisionLocalRemap
{
    private readonly Func<IEnumerable<WorkflowVisionRoi>, List<WorkflowVisionRoi>> _regions;

    /// <summary>创建换算规则。</summary>
    /// <param name="from">旧坐标系，空为原图。</param><param name="to">新坐标系，空为原图。</param>
    /// <param name="usesLocalDistances">节点距离参数是否使用局部单位（需要相似变换尺度）。</param>
    /// <param name="regions">面积ROI换算（由界面层提供，与节点Regions换算一致）。</param>
    public VisionLocalRemap(VisionCoordinateSystem? from, VisionCoordinateSystem? to, bool usesLocalDistances,
        Func<IEnumerable<WorkflowVisionRoi>, List<WorkflowVisionRoi>> regions)
    {
        From = from; To = to; _regions = regions ?? throw new ArgumentNullException(nameof(regions));
        FromScale = usesLocalDistances && from is not null ? from.SimilarityScale : 1;
        ToScale = usesLocalDistances && to is not null ? to.SimilarityScale : 1;
    }

    /// <summary>旧坐标系，空为原图。</summary>
    public VisionCoordinateSystem? From { get; }
    /// <summary>新坐标系，空为原图。</summary>
    public VisionCoordinateSystem? To { get; }
    /// <summary>旧坐标系一个局部单位对应的原图像素。</summary>
    public double FromScale { get; }
    /// <summary>新坐标系一个局部单位对应的原图像素。</summary>
    public double ToScale { get; }
    /// <summary>长度换算比（旧局部长度乘此值得到新局部长度）。</summary>
    public double Ratio => FromScale / ToScale;
    /// <summary>角度换算（度）：旧局部角度加此值得到新局部角度。</summary>
    public double RotationDeltaDegrees => ((From?.RotationRadians ?? 0) - (To?.RotationRadians ?? 0)) * 180 / Math.PI;

    /// <summary>旧局部点到原图。</summary>
    public Coordinate2D ToImage(double x, double y) => From?.LocalToImage.Map(new Coordinate2D(x, y)) ?? new Coordinate2D(x, y);

    /// <summary>旧局部点到新局部。</summary>
    public Coordinate2D Map(double x, double y)
    {
        var image = ToImage(x, y);
        return To?.ImageToLocal.Map(image) ?? image;
    }

    /// <summary>换算一组面积ROI（不写回）。</summary>
    public List<WorkflowVisionRoi> MapRegions(IEnumerable<WorkflowVisionRoi> regions) => _regions(regions);
}
