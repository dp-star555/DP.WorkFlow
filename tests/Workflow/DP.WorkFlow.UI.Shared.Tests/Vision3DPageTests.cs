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
}
