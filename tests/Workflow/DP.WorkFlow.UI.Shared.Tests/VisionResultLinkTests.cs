using System.ComponentModel;
using DP.Vision;
using DP.Vision.Algorithms;
using DP.WorkFlow.Vision.UI;

namespace DP.WorkFlow.Tests;

/// <summary>结果联动：表格按实例判定着色、标题带 OK/NG 统计、画布点中实例时选中表格行。</summary>
public sealed class VisionResultLinkTests
{
    private sealed record Defect([property: DisplayName("面积")] long Area, [property: DisplayName("合格")] bool Passed, [property: DisplayName("轮廓")] Geometry Outline);

    private sealed class DefectFact : IVisionDisplayFact
    {
        [DisplayName("缺陷")] public IReadOnlyList<Defect> Defects { get; init; } = Array.Empty<Defect>();
        [DisplayName("显示项")] public IReadOnlyList<VisionDisplayItem> DisplayItems => Array.Empty<VisionDisplayItem>();
        [DisplayName("摘要")] public string Summary => "";
    }

    private static DefectFact Fact() => new()
    {
        Defects = new[]
        {
            new Defect(400, true, new RectangleGeometry(new PointD(50, 50), 20, 20)),
            new Defect(16, false, new RectangleGeometry(new PointD(52, 52), 4, 4)),
            new Defect(9, false, new RectangleGeometry(new PointD(200, 200), 3, 3))
        }
    };

    [Fact]
    public void Rows_CarryVerdict_AndCaptionCountsIt()
    {
        var table = VisionResultTable.From(Fact());
        Assert.Equal(new bool?[] { true, false, false }, table.Rows.Select(r => r.Passed));
        Assert.Equal(1, table.OkCount); Assert.Equal(2, table.NgCount);
        Assert.Equal("缺陷（3）  OK 1 / NG 2", table.Caption);

        var display = VisionResultTable.From(new DisplayOnly());
        Assert.Equal(new bool?[] { true, false, null }, display.Rows.Select(r => r.Passed));
    }

    [Fact]
    public void HitRow_PrefersSmallestInstance()
    {
        var table = VisionResultTable.From(Fact());
        Assert.Equal(1, table.HitRow(new PointD(52, 52), 0.5)); // 小缺陷在大框里，取小的。
        Assert.Equal(0, table.HitRow(new PointD(45, 45), 0.5));
        Assert.Equal(2, table.HitRow(new PointD(200, 200), 0.5));
        Assert.Equal(-1, table.HitRow(new PointD(5, 5), 0.5));
    }

    private sealed class DisplayOnly : IVisionDisplayFact
    {
        public IReadOnlyList<VisionDisplayItem> DisplayItems { get; } = new[]
        {
            new VisionDisplayItem(new RectangleGeometry(new PointD(1, 1), 1, 1), EVisionDisplayRole.Result).WithTone(EVisionDisplayTone.Ok),
            new VisionDisplayItem(new RectangleGeometry(new PointD(3, 3), 1, 1), EVisionDisplayRole.Result).WithTone(EVisionDisplayTone.Ng),
            new VisionDisplayItem(new RectangleGeometry(new PointD(5, 5), 1, 1), EVisionDisplayRole.Result)
        };
        public string Summary => "";
    }
}
