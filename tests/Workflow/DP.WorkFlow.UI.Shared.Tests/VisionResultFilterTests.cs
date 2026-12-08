using System.ComponentModel;
using DP.Vision;
using DP.WorkFlow.Vision.UI;

namespace DP.WorkFlow.Tests;

/// <summary>结果表格筛选：只看 NG、按列比较、包含文字，统计不受筛选影响。</summary>
public sealed class VisionResultFilterTests
{
    private sealed record Defect([property: DisplayName("面积")] long Area, [property: DisplayName("类别")] string Kind, [property: DisplayName("合格")] bool Passed, [property: DisplayName("轮廓")] Geometry Outline);

    private sealed class Fact
    {
        [DisplayName("缺陷")] public IReadOnlyList<Defect> Defects { get; } = new[]
        {
            new Defect(400, "划痕", true, new RectangleGeometry(new PointD(10, 10), 20, 20)),
            new Defect(16, "脏污", false, new RectangleGeometry(new PointD(50, 50), 4, 4)),
            new Defect(150, "划痕", false, new RectangleGeometry(new PointD(90, 90), 9, 9)),
            new Defect(9, "缺口", true, new RectangleGeometry(new PointD(200, 200), 3, 3))
        };
    }

    private static IReadOnlyList<string> Ids(VisionResultTable table) => table.Rows.Select(r => r.Cells[0]).ToArray();

    [Fact]
    public void NgOnly_AndColumnConditions()
    {
        var table = VisionResultTable.From(new Fact());
        Assert.Equal(new[] { "2", "3" }, Ids(table.Where(VisionResultFilter.Parse(true, ""))));
        Assert.Equal(new[] { "1", "3" }, Ids(table.Where(VisionResultFilter.Parse(false, "面积>100"))));
        Assert.Equal(new[] { "3" }, Ids(table.Where(VisionResultFilter.Parse(true, "面积>=150 类别=划痕"))));
        Assert.Equal(new[] { "2", "4" }, Ids(table.Where(VisionResultFilter.Parse(false, "类别!=划痕"))));
        Assert.Equal(new[] { "1", "4" }, Ids(table.Where(VisionResultFilter.Parse(false, "合格=true"))));
        Assert.Equal(new[] { "2" }, Ids(table.Where(VisionResultFilter.Parse(false, "污"))));
        Assert.Equal(new[] { "4" }, Ids(table.Where(VisionResultFilter.Parse(false, "类别：缺；面积＜100"))));
    }

    [Fact]
    public void Filtered_KeepsTotalsAndSortOrder_AndCaptionShowsCount()
    {
        var table = VisionResultTable.From(new Fact()).Sorted(1, true).Where(VisionResultFilter.Parse(false, "类别=划痕"));
        Assert.Equal(new[] { "1", "3" }, Ids(table)); // 面积降序 400、150
        Assert.Equal(4, table.TotalRows);
        Assert.Equal(2, table.OkCount); Assert.Equal(2, table.NgCount);
        Assert.EndsWith("显示 2", table.Caption);
    }

    [Fact]
    public void UnknownColumn_MatchesNothing_AndIsReported()
    {
        var table = VisionResultTable.From(new Fact());
        var filter = VisionResultFilter.Parse(false, "长度>3");
        Assert.Empty(table.Where(filter).Rows);
        Assert.Equal("没有这一列：长度", filter.Error(table.Columns));
        Assert.True(VisionResultFilter.Parse(false, "  ").IsEmpty);
        Assert.Same(table, table.Where(VisionResultFilter.Parse(false, "")));
    }
}
