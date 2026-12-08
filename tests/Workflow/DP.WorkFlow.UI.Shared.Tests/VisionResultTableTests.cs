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
        Assert.Equal(10, toggles.Items.Count); // 8 个角色（坐标轴合并）+ 图上文字 + 结果卡片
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

    [Fact]
    public void Sorting_ByNumberNotText_KeepsOriginalIndex_AndCanRestore()
    {
        var box = new RectangleGeometry(new PointD(5, 5), 4, 2);
        var fact = new MultiFact
        {
            Parts = new[] { new Part(9, default, true, box), new Part(100, default, false, box), new Part(20, default, true, box) },
            Few = new[] { new Part(1, default, true, box), new Part(2, default, true, box) }
        };
        var table = VisionResultTable.From(fact);
        Assert.Equal(new[] { "实例列表", "别的列表" }, table.Lists);
        Assert.Equal("实例列表", table.List);
        var ascending = table.Sorted(1, false);
        Assert.Equal(new[] { "9", "20", "100" }, ascending.Rows.Select(r => r.Cells[1])); // 数值比较，不是 "100" < "20"
        Assert.Equal(new[] { "1", "3", "2" }, ascending.Rows.Select(r => r.Cells[0])); // 原序号保留
        Assert.Equal(new[] { "100", "20", "9" }, table.Sorted(1, true).Rows.Select(r => r.Cells[1]));
        Assert.Equal(new[] { "1", "2", "3" }, ascending.Sorted(-1, false).Rows.Select(r => r.Cells[0]));
        var other = VisionResultTable.From(fact, "别的列表");
        Assert.Equal("别的列表（2）", other.Title);
        Assert.Equal("实例列表", VisionResultTable.From(fact, "不存在").List);
    }

    [Fact]
    public void Csv_QuotesSpecialCells_AndWritesUtf8Bom()
    {
        var circle = new RobustCircleResult("f", new PointD(10, 10), 4, new[] { 0, 1, 2 }, .1);
        var table = VisionResultTable.From(circle);
        var csv = table.ToCsv();
        Assert.StartsWith("#,类型,标签,说明\r\n", csv);
        Assert.Contains("\"(10, 10)\"", VisionResultTable.From(new MultiFact { Parts = new[] { new Part(1, new PointD(10, 10), true, new RectangleGeometry(new PointD(5, 5), 4, 2)) } }).ToCsv());
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".csv");
        try
        {
            table.WriteCsv(path);
            var bytes = File.ReadAllBytes(path);
            Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, bytes.Take(3));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void PageModel_SortRejectsColumnOutsideTable()
    {
        using var page = new VisionFrameEditorPageModel(new AnalyzeVisionColorNodeModel());
        Assert.Equal(-1, page.SelectedResultRow);
        Assert.Throws<ArgumentOutOfRangeException>(() => page.SortResultTable(3)); // 空表没有列
    }
}

/// <summary>参数页“常用 / 高级”两级：调优参数标为高级，默认隐藏。</summary>
public sealed class WorkflowAdvancedPropertyTests
{
    [Fact]
    public void TuningParameters_AreAdvanced_CommonOnesAreNot()
    {
        var entries = DP.WorkFlow.UI.WorkflowPropertyInspectorModel.CreateEntries(new LocateVisionTemplatePoseNodeModel());
        Assert.True(entries.Single(e => e.Name == "MaximumWork").IsAdvanced);
        Assert.True(entries.Single(e => e.Name == "AngleStepRadians").IsAdvanced);
        Assert.False(entries.Single(e => e.Name == "MinimumScore").IsAdvanced);
        Assert.False(entries.Single(e => e.Name == "MaximumMatches").IsAdvanced);

        // 每个视觉节点都至少保留一个常用参数可见（高级参数不会把整页藏空）。
        foreach (var node in new WorkflowNodeCatalog().RegisterImageNodes().Snapshot().Values.Select(d => d.Factory()).Where(n => n.NodeType.StartsWith("Vision.", StringComparison.Ordinal)))
        {
            var all = DP.WorkFlow.UI.WorkflowPropertyInspectorModel.CreateEntries(node);
            Assert.Contains(all, e => !e.IsAdvanced && e.Category != "基本信息");
        }
    }
}
