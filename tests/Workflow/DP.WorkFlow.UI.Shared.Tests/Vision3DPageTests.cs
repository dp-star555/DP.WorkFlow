using DP.Vision;
using DP.WorkFlow.Vision.UI;

namespace DP.WorkFlow.Tests;

/// <summary>三维节点的页面：高度图节点用图像页显示伪彩图，高度测量可画面积 ROI；点云节点的点云页按预览序号刷新。</summary>
public sealed class Vision3DPageTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "dpwf3dui-" + Guid.NewGuid().ToString("N"));
    private readonly WorkflowVisionFrameScope _scope = new();

    public Vision3DPageTests() => Directory.CreateDirectory(_folder);

    public void Dispose()
    {
        _scope.Dispose();
        try { Directory.Delete(_folder, true); } catch (IOException) { }
    }

    private async Task<NodeExecutionResult> Run(IWorkflowNodeModel node, IWorkflowNodeHandler handler)
    {
        var result = await new WorkflowNodeTrialRunner(new WorkflowNodeHandlerCatalog().Register(handler),
            new WorkflowContext(new WorkflowServiceProvider().Add<IWorkflowVisionFrameScope>(_scope))).RunAsync(node, new Dictionary<object, object?>());
        Assert.True(result.Success, result.Message);
        result.Projection?.Commit(1);
        return result;
    }

    [Fact]
    public async Task HeightMapNode_ShowsDisplayImage_MeasureNodeEditsRegions()
    {
        var path = Path.Combine(_folder, "h.tif");
        HeightMapFile.Write(path, VisionHeightMap.FromHeights(16, 8, Enumerable.Range(0, 128).Select(i => (float)i).ToArray()));
        var read = new ReadVisionHeightMapNodeModel { Id = "h", FilePath = path };
        await Run(read, new ReadVisionHeightMapNodeHandler());

        using (var page = new VisionFrameEditorPageModel(read, _scope, enableTemplateEditing: false))
        {
            Assert.Equal(1, page.DefaultView);
            using var frame = page.Capture(1);
            Assert.NotNull(frame);
            Assert.False(page.CanEdit);
        }

        var measure = new MeasureVisionHeightNodeModel { Id = "m", HeightMap = WorkflowInput<WorkflowHeightMap>.FromBinding(new WorkflowBindingKey("h", "$")) };
        using (var page = new VisionFrameEditorPageModel(measure, _scope, enableTemplateEditing: false))
        {
            Assert.True(page.SupportsRegions);
            // 输入图像 = 高度图节点的显示图。
            using var input = page.Capture(0);
            Assert.NotNull(input);
        }
    }

    [Fact]
    public async Task PointCloudPage_RefreshesOnlyWhenPreviewChanges()
    {
        var path = Path.Combine(_folder, "c.xyz");
        File.WriteAllText(path, "0 0 0\n1 0 0\n0 1 1\n");
        var read = new ReadVisionPointCloudNodeModel { Id = "c", FilePath = path };
        var page = new VisionPointCloudPageModel("c", _scope);
        Assert.True(page.Refresh()); // 首次刷新总是交给界面显示状态
        Assert.Null(page.Current);
        Assert.False(page.Refresh());
        Assert.Contains("请先运行", page.Status);

        await Run(read, new ReadVisionPointCloudNodeHandler());
        Assert.True(page.Refresh());
        Assert.Equal(3, page.Current!.Count);
        Assert.Contains("点云 3 点", page.Status);
        Assert.False(page.Refresh());

        _scope.InvalidateFrom(0);
        Assert.True(page.Refresh());
        Assert.Null(page.Current);
        Assert.Contains("宿主没有提供", new VisionPointCloudPageModel("c", null).Status);
    }

    private static WorkflowProfilePoint[] Points(params double[] heights) =>
        heights.Select((h, i) => new WorkflowProfilePoint(new DP.Vision.Algorithms.HeightProfileSample(i * .5, h, new PointD(10 + i, 20)))).ToArray();

    [Fact]
    public void ProfileChart_BreaksAtInvalidSamples_MarksExtremes_AndHitTests()
    {
        var chart = VisionProfileChart.Build(Points(0, 1, double.NaN, 3, 2, -1), 400, 200, "mm");
        Assert.Equal(2, chart.Lines.Count);
        Assert.Equal(2, chart.Lines[0].Count);
        Assert.Equal(3, chart.Lines[1].Count);
        Assert.Equal((3, 5), (chart.Highest, chart.Lowest));
        Assert.Null(chart.Locate(2));
        var high = chart.Locate(3)!.Value; var low = chart.Locate(5)!.Value;
        Assert.True(high.Y < low.Y, "高处在上");
        Assert.Equal(3, chart.HitTest(high.X + 1));
        Assert.Null(chart.HitTest(-100));
        Assert.Contains("无效", chart.Describe(2));
        Assert.NotEmpty(chart.XTicks);
        Assert.All(chart.YTicks, t => Assert.InRange(t.Position, chart.Plot.Top - 1e-6, chart.Plot.Top + chart.Plot.Height + 1e-6));
    }

    [Fact]
    public void ProfileChart_DecimatesPerPixelColumn_KeepingSpikes()
    {
        var heights = new double[200_000];
        heights[123_457] = 50; // 单点尖峰
        heights[77_777] = -20;
        var chart = VisionProfileChart.Build(Points(heights), 300, 150, "");
        var line = Assert.Single(chart.Lines);
        Assert.InRange(line.Count, 2, 4 * 300);
        double top = line.Min(p => p.Y), bottom = line.Max(p => p.Y);
        Assert.Equal(chart.Locate(123_457)!.Value.Y, top, 6);
        Assert.Equal(chart.Locate(77_777)!.Value.Y, bottom, 6);
        // 单个有效点、全部无效、空截面都不抛异常。
        Assert.Single(VisionProfileChart.Build(Points(double.NaN, 4, double.NaN), 100, 80, "").Lines);
        Assert.Empty(VisionProfileChart.Build(Points(double.NaN, double.NaN), 100, 80, "").Lines);
        Assert.Equal(-1, VisionProfileChart.Build(Array.Empty<WorkflowProfilePoint>(), 0, 0, "").Highest);
    }

    [Fact]
    public async Task PointCloudPage_ConvertsHeightMapSceneInBackground()
    {
        var path = Path.Combine(_folder, "s.tif");
        HeightMapFile.Write(path, VisionHeightMap.FromHeights(8, 4, Enumerable.Range(0, 32).Select(i => (float)i).ToArray()));
        var read = new ReadVisionHeightMapNodeModel { Id = "h", FilePath = path };
        await Run(read, new ReadVisionHeightMapNodeHandler());
        var page = new VisionPointCloudPageModel("h", _scope);
        Assert.False(_scope.CapturePointCloud("h")!.Scene.IsCloudReady);
        var deadline = DateTime.UtcNow.AddSeconds(10);
        bool shown = page.Refresh();
        while (!shown && DateTime.UtcNow < deadline)
        {
            Assert.True(page.IsLoading);
            Assert.Contains("正在由高度图生成点云", page.Status);
            await Task.Delay(10);
            shown = page.Refresh();
        }
        Assert.True(shown);
        Assert.False(page.IsLoading);
        Assert.Equal((8, 4), (page.Current!.Cloud.Width, page.Current.Cloud.Height));
        Assert.False(page.Refresh());
    }
}
