using System.ComponentModel;
using DP.Vision;
using DP.Vision.Algorithms;
using DP.WorkFlow.Vision.UI;

namespace DP.WorkFlow.Tests;

/// <summary>通用结果表格与显示开关：任何结果对象都能生成表格，选中行能定位到原图几何。</summary>
public sealed class VisionResultTableTests
{
    private sealed record Part([property: DisplayName("面积")] long Area, [property: DisplayName("中心")] PointD Center, [property: DisplayName("合格")] bool Ok,
        [property: DisplayName("轮廓")] Geometry Outline);

    private sealed class MultiFact : IVisionDisplayFact
    {
        [DisplayName("实例列表")] public IReadOnlyList<Part> Parts { get; init; } = Array.Empty<Part>();
        [DisplayName("别的列表")] public IReadOnlyList<Part> Few { get; init; } = Array.Empty<Part>();
        [DisplayName("显示项")] public IReadOnlyList<VisionDisplayItem> DisplayItems => Array.Empty<VisionDisplayItem>();
        [DisplayName("摘要")] public string Summary => "";
    }

    [Fact]
    public void MultiInstanceList_BecomesOneRowPerInstanceWithHighlight()
    {
        var box = new RectangleGeometry(new PointD(5, 5), 4, 2);
        var fact = new MultiFact
        {
            Parts = new[] { new Part(8, new PointD(5, 5), true, box), new Part(12, new PointD(1.23456, 2), false, box) },
            Few = new[] { new Part(1, default, true, box) }
        };
        var table = VisionResultTable.From(fact);
        Assert.Equal("实例列表（2）", table.Title);
        Assert.Equal(new[] { "#", "面积", "中心", "合格" }, table.Columns);
        Assert.Equal(new[] { "2", "12", "(1.235, 2)", "否" }, table.Rows[1].Cells);
        Assert.Same(box, table.Rows[0].Highlight);
        Assert.StartsWith("#1：面积 8", table.Rows[0].Detail);
    }

    [Fact]
    public void FactWithoutList_ListsDisplayItems()
    {
        var circle = new RobustCircleResult("f", new PointD(10, 10), 4, new[] { 0, 1, 2 }, .1);
        var table = VisionResultTable.From(circle);
        Assert.Equal("图形（2）", table.Title);
        Assert.Equal(new[] { "#", "类型", "标签", "说明" }, table.Columns);
        Assert.NotNull(table.Rows[0].Highlight);
        Assert.Equal(new PointD(10, 10), table.Rows[1].Marker);
        Assert.Same(VisionResultTable.Empty, VisionResultTable.From(null));
        Assert.Same(VisionResultTable.Empty, VisionResultTable.From(42));
    }

    [Fact]
    public void DisplayToggles_HideRolesAndLabels()
    {
        var toggles = new VisionDisplayToggles();
        Assert.Equal(9, toggles.Items.Count); // 8 个角色（坐标轴合并）+ 图上文字
        Assert.True(toggles.Set(nameof(EVisionDisplayRole.AxisX), false));
        Assert.False(toggles.Shows(EVisionDisplayRole.AxisY));
        Assert.False(toggles.Set(nameof(EVisionDisplayRole.AxisX), false));
        Assert.True(toggles.Set(VisionDisplayToggles.LabelsId, false));
        Assert.False(toggles.ShowLabels);
        Assert.Equal(2, toggles.Version);
        Assert.Throws<ArgumentException>(() => toggles.Set("nope", true));
    }

    [Fact]
    public void PageModel_ExposesSharedDisplayForEveryVisionNode()
    {
        var catalog = new WorkflowNodeCatalog().RegisterImageNodes();
        foreach (var node in catalog.Snapshot().Values.Select(d => d.Factory()).OfType<AnalyzeVisionFrameNodeModel>())
        {
            using var page = new VisionFrameEditorPageModel(node);
            Assert.Same(VisionResultTable.Empty, page.ResultTable);
            page.SetDisplay(nameof(EVisionDisplayRole.Region), false);
            Assert.False(page.Display.Shows(EVisionDisplayRole.Region));
            Assert.Throws<ArgumentOutOfRangeException>(() => page.SelectResultRow(0));
            page.SelectResultRow(-1);
            Assert.Equal("", page.SelectedResultDetail);
        }
    }
}
