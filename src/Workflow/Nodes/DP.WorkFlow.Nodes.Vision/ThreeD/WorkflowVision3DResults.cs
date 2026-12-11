using System.ComponentModel;
using System.Globalization;
using DP.Vision;
using DP.Vision.Algorithms;

namespace DP.WorkFlow;

/// <summary>三维节点在工具箱中的分类：数据（读取、换算）→ 处理（滤波、去倾斜）→ 测量 → 定位 → 手眼。</summary>
public static class WorkflowVision3DCategories
{
    /// <summary>读取与换算。</summary>
    public const string Data = "6.Vision3D/1.数据";
    /// <summary>滤波、去倾斜。</summary>
    public const string Processing = "6.Vision3D/2.处理";
    /// <summary>基准面、高度、段差。</summary>
    public const string Measurement = "6.Vision3D/3.测量";
    /// <summary>聚类、形状拟合、配准、表面匹配。</summary>
    public const string Location = "6.Vision3D/4.定位";
    /// <summary>手眼标定、机器人坐标。</summary>
    public const string Robot = "6.Vision3D/5.手眼";
}

/// <summary>
/// 流程中的高度图：一份高度数据 + 同帧伪彩显示图。显示图与高度图同行同列，二维 ROI、定位跟随、叠加显示都画在显示图上，
/// 算子读高度数据；两者共用 <see cref="FrameId"/>。显示图由本轮运行的帧仓持有，节点输出被取代后释放。
/// </summary>
public sealed class WorkflowHeightMap : IWorkflowVisionFrameFact
{
    internal WorkflowHeightMap(VisionHeightMap map, ImageFrame display, (double Min, double Max)? range, int validCount)
    {
        HeightMap = map; Display = display; ValidCount = validCount;
        MinHeight = range?.Min ?? double.NaN; MaxHeight = range?.Max ?? double.NaN;
    }

    /// <inheritdoc/>
    [DisplayName("帧标识")] public string FrameId => Display.FrameId;
    /// <summary>高度数据。</summary>
    [DisplayName("高度数据")] public VisionHeightMap HeightMap { get; }
    /// <summary>伪彩显示图（Bgr24），与高度图同尺寸、同帧标识；二维节点可以直接绑定它。</summary>
    [DisplayName("显示图像")] public ImageFrame Display { get; }
    /// <summary>列数。</summary>
    [DisplayName("宽度(列)")] public int Width => HeightMap.Width;
    /// <summary>行数。</summary>
    [DisplayName("高度(行)")] public int Height => HeightMap.Height;
    /// <summary>列间距。</summary>
    [DisplayName("列间距")] public double ScaleX => HeightMap.ScaleX;
    /// <summary>行间距。</summary>
    [DisplayName("行间距")] public double ScaleY => HeightMap.ScaleY;
    /// <summary>有效点数。</summary>
    [DisplayName("有效点数")] public int ValidCount { get; }
    /// <summary>有效点比例。</summary>
    [DisplayName("有效比例")] public double ValidRatio => (double)ValidCount / ((long)Width * Height);
    /// <summary>最低高度；没有有效点时为 NaN。</summary>
    [DisplayName("最低高度")] public double MinHeight { get; }
    /// <summary>最高高度；没有有效点时为 NaN。</summary>
    [DisplayName("最高高度")] public double MaxHeight { get; }
    /// <summary>单位。</summary>
    [DisplayName("单位")] public string Unit => HeightMap.Unit;
    /// <inheritdoc/>
    [DisplayName("摘要")] public string Summary => string.Format(CultureInfo.InvariantCulture,
        "高度图 {0}×{1}，间距 {2:G4}×{3:G4}{4}，有效 {5:P1}，高度 {6:G5}..{7:G5}{4}", Width, Height, ScaleX, ScaleY, Unit, ValidRatio, MinHeight, MaxHeight);
}

/// <summary>流程中的点云；每个产生点云的节点给出新的 <see cref="FrameId"/>。</summary>
public sealed class WorkflowPointCloud : IWorkflowVisionFrameFact
{
    internal WorkflowPointCloud(string frameId, string sourceId, VisionPointCloud cloud, string note)
    {
        FrameId = frameId; SourceId = sourceId; Cloud = cloud; Note = note;
        ValidCount = cloud.CountValid();
        Bounds = cloud.GetBounds();
    }

    /// <inheritdoc/>
    [DisplayName("帧标识")] public string FrameId { get; }
    /// <summary>拍摄来源；文件读取时为空。</summary>
    [DisplayName("来源")] public string SourceId { get; }
    /// <summary>点云数据。</summary>
    [DisplayName("点云数据")] public VisionPointCloud Cloud { get; }
    /// <summary>点数（含无效点）。</summary>
    [DisplayName("点数")] public int Count => Cloud.Count;
    /// <summary>有效点数。</summary>
    [DisplayName("有效点数")] public int ValidCount { get; }
    /// <summary>是否有序（按行列排列）。</summary>
    [DisplayName("有序点云")] public bool Organized => Cloud.IsOrganized;
    /// <summary>有效点包围盒；没有有效点时为空。</summary>
    [DisplayName("包围盒")] public Box3D? Bounds { get; }
    /// <summary>单位。</summary>
    [DisplayName("单位")] public string Unit => Cloud.Unit;
    /// <summary>处理说明（例如滤波各步点数）。</summary>
    [DisplayName("处理说明")] public string Note { get; }
    /// <inheritdoc/>
    [DisplayName("摘要")] public string Summary => string.Format(CultureInfo.InvariantCulture, "点云 {0} 点（有效 {1}）{2}{3}",
        Count, ValidCount, Organized ? $"，有序 {Cloud.Width}×{Cloud.Height}" : "", Note.Length == 0 ? "" : "；" + Note);
}

/// <summary>基准面拟合结果，可选平面度/倾角判定。</summary>
public sealed class WorkflowPlaneFit : IWorkflowVisionFrameFact, IVisionDisplayFact
{
    internal WorkflowPlaneFit(string frameId, PlaneFitResult fit, IReadOnlyList<string> reasons)
    {
        FrameId = frameId; Fit = fit; Reasons = reasons;
    }

    /// <summary>引擎结果。</summary>
    [Browsable(false)] internal PlaneFitResult Fit { get; }
    /// <inheritdoc/>
    [DisplayName("帧标识")] public string FrameId { get; }
    /// <summary>判定。</summary>
    [DisplayName("判定")] public bool Passed => Reasons.Count == 0;
    /// <summary>NG 原因。</summary>
    [DisplayName("NG原因")] public IReadOnlyList<string> Reasons { get; }
    /// <summary>平面（n·p = d，法向 Z ≥ 0）。</summary>
    [DisplayName("平面")] public VisionPlane Plane => Fit.Plane;
    /// <summary>参与拟合的点数。</summary>
    [DisplayName("点数")] public int PointCount => Fit.PointCount;
    /// <summary>内点数。</summary>
    [DisplayName("内点数")] public int InlierCount => Fit.InlierCount;
    /// <summary>内点比例。</summary>
    [DisplayName("内点比例")] public double InlierRatio => Fit.InlierRatio;
    /// <summary>内点均方根残差。</summary>
    [DisplayName("RMS残差")] public double RmsError => Fit.RmsError;
    /// <summary>内点峰谷值。</summary>
    [DisplayName("平面度")] public double Flatness => Fit.Flatness;
    /// <summary>相对水平面的倾角（度）。</summary>
    [DisplayName("倾角(°)")] public double TiltDegrees => Fit.TiltDegrees;
    /// <summary>单位。</summary>
    [DisplayName("单位")] public string Unit => Fit.Unit;
    /// <inheritdoc/>
    [DisplayName("显示图形")] public IReadOnlyList<VisionDisplayItem> DisplayItems => Array.Empty<VisionDisplayItem>();
    /// <inheritdoc/>
    [DisplayName("摘要")] public string Summary => (Passed ? "OK：" : "NG：" + string.Join("；", Reasons) + "。") + Fit.Summary;
}

/// <summary>高度测量的判定量。</summary>
public enum EHeightStatistic
{
    /// <summary>中位数，对飞点不敏感，段差推荐。</summary>
    [Description("中位数")] Median = 0,
    /// <summary>均值。</summary>
    [Description("均值")] Mean = 1,
    /// <summary>最高。</summary>
    [Description("最高")] Max = 2,
    /// <summary>最低。</summary>
    [Description("最低")] Min = 3,
    /// <summary>峰谷值。</summary>
    [Description("峰谷值")] PeakToValley = 4,
    /// <summary>平面度（区域自身最小二乘面的峰谷值）。</summary>
    [Description("平面度")] Flatness = 5,
    /// <summary>高于 0 的体积。</summary>
    [Description("体积(凸)")] VolumeAbove = 6,
    /// <summary>低于 0 的体积。</summary>
    [Description("体积(凹)")] VolumeBelow = 7
}

/// <summary>高度测量结果：统计量 + 判定值（可减去参考测量，即段差）+ OK/NG。</summary>
public sealed class WorkflowHeightMeasurement : IWorkflowVisionFrameFact, IVisionDisplayFact
{
    internal WorkflowHeightMeasurement(string frameId, HeightMeasureResult result, EHeightStatistic statistic, double value, double? referenceValue, IReadOnlyList<string> reasons)
    {
        FrameId = frameId; Result = result; Statistic = statistic; Value = value; ReferenceValue = referenceValue; Reasons = reasons;
    }

    /// <summary>引擎结果。</summary>
    [Browsable(false)] internal HeightMeasureResult Result { get; }
    /// <inheritdoc/>
    [DisplayName("帧标识")] public string FrameId { get; }
    /// <summary>判定。</summary>
    [DisplayName("判定")] public bool Passed => Reasons.Count == 0;
    /// <summary>NG 原因。</summary>
    [DisplayName("NG原因")] public IReadOnlyList<string> Reasons { get; }
    /// <summary>判定量。</summary>
    [DisplayName("判定量")] public EHeightStatistic Statistic { get; }
    /// <summary>判定值：所选统计量；绑定参考测量时为与参考的差（段差）。</summary>
    [DisplayName("判定值")] public double Value { get; }
    /// <summary>参考测量的同一统计量；未绑定时为空。</summary>
    [DisplayName("参考值")] public double? ReferenceValue { get; }
    /// <summary>区域像素数。</summary>
    [DisplayName("区域点数")] public int RegionCount => Result.RegionCount;
    /// <summary>有效点数。</summary>
    [DisplayName("有效点数")] public int ValidCount => Result.ValidCount;
    /// <summary>有效点比例。</summary>
    [DisplayName("有效比例")] public double ValidRatio => Result.ValidRatio;
    /// <summary>最低。</summary>
    [DisplayName("最低")] public double Min => Result.Min;
    /// <summary>最高。</summary>
    [DisplayName("最高")] public double Max => Result.Max;
    /// <summary>均值。</summary>
    [DisplayName("均值")] public double Mean => Result.Mean;
    /// <summary>中位数。</summary>
    [DisplayName("中位数")] public double Median => Result.Median;
    /// <summary>标准差。</summary>
    [DisplayName("标准差")] public double StandardDeviation => Result.StandardDeviation;
    /// <summary>峰谷值。</summary>
    [DisplayName("峰谷值")] public double PeakToValley => Result.PeakToValley;
    /// <summary>平面度。</summary>
    [DisplayName("平面度")] public double Flatness => Result.Flatness;
    /// <summary>凸体积。</summary>
    [DisplayName("体积(凸)")] public double VolumeAbove => Result.VolumeAbove;
    /// <summary>凹体积。</summary>
    [DisplayName("体积(凹)")] public double VolumeBelow => Result.VolumeBelow;
    /// <summary>是否相对基准面。</summary>
    [DisplayName("相对基准面")] public bool RelativeToReference => Result.RelativeToReference;
    /// <summary>单位。</summary>
    [DisplayName("单位")] public string Unit => Result.Unit;
    /// <inheritdoc/>
    [DisplayName("显示图形")] public IReadOnlyList<VisionDisplayItem> DisplayItems
    {
        get
        {
            if (ValidCount == 0) return Array.Empty<VisionDisplayItem>();
            var tone = Passed ? EVisionDisplayTone.Ok : EVisionDisplayTone.Ng;
            return new[]
            {
                VisionDisplayItem.Point(Result.Highest, EVisionDisplayRole.Result, string.Format(CultureInfo.InvariantCulture, "最高 {0:G5}", Max)).WithTone(tone),
                VisionDisplayItem.Point(Result.Lowest, EVisionDisplayRole.Result, string.Format(CultureInfo.InvariantCulture, "最低 {0:G5}", Min)).WithTone(tone),
            };
        }
    }
    /// <inheritdoc/>
    [DisplayName("摘要")] public string Summary => string.Format(CultureInfo.InvariantCulture, "{0}{1} {2:G5}{3}{4}；",
        Passed ? "OK：" : "NG：" + string.Join("；", Reasons) + "。", ReferenceValue.HasValue ? "段差" : StatisticText(Statistic), Value, ValueUnit,
        ReferenceValue.HasValue ? string.Format(CultureInfo.InvariantCulture, "（参考{0} {1:G5}）", StatisticText(Statistic), ReferenceValue.Value) : "") + Result.Summary;

    /// <summary>判定值的单位：体积为长度单位的立方（mm³）。</summary>
    private string ValueUnit => Statistic is EHeightStatistic.VolumeAbove or EHeightStatistic.VolumeBelow && Unit.Length > 0 ? Unit + "³" : Unit;

    internal static string StatisticText(EHeightStatistic statistic) => statistic switch
    {
        EHeightStatistic.Median => "中位数", EHeightStatistic.Mean => "均值", EHeightStatistic.Max => "最高", EHeightStatistic.Min => "最低",
        EHeightStatistic.PeakToValley => "峰谷值", EHeightStatistic.Flatness => "平面度", EHeightStatistic.VolumeAbove => "凸体积", _ => "凹体积"
    };

    internal static double Pick(HeightMeasureResult r, EHeightStatistic statistic) => statistic switch
    {
        EHeightStatistic.Median => r.Median, EHeightStatistic.Mean => r.Mean, EHeightStatistic.Max => r.Max, EHeightStatistic.Min => r.Min,
        EHeightStatistic.PeakToValley => r.PeakToValley, EHeightStatistic.Flatness => r.Flatness, EHeightStatistic.VolumeAbove => r.VolumeAbove, _ => r.VolumeBelow
    };
}
