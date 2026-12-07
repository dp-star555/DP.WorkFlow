using DP.WorkFlow.UI;

namespace DP.WorkFlow.Tests;

/// <summary>参数页的分组顺序、组内声明顺序和“已修改”标记。</summary>
public sealed class WorkflowPropertyArrangementTests
{
    [Fact]
    public void Categories_FollowCommonOrder_EntriesFollowDeclarationOrder()
    {
        var entries = WorkflowPropertyInspectorModel.CreateEntries(new FindVisionCircleNodeModel());
        var categories = entries.Select(e => e.Category).Distinct().ToArray();
        // 基本信息之外，输入在最前；同一组内保持声明顺序（不按名称排序）。
        var input = Array.IndexOf(categories, "输入");
        Assert.True(input >= 0);
        Assert.All(categories.Skip(input + 1), c => Assert.NotEqual("输入", c));
        Assert.Equal(entries.OrderBy(e => e.CategoryOrder).ThenBy(e => e.Order).Select(e => e.Name), entries.Select(e => e.Name));
        var caliper = entries.Where(e => e.Category == "卡尺").Select(e => e.Name).ToArray();
        Assert.True(Array.IndexOf(caliper, nameof(FindVisionShapeNodeModel.CaliperCount)) < Array.IndexOf(caliper, nameof(FindVisionShapeNodeModel.HalfWidth)));
    }

    [Fact]
    public void CategoryRank_PutsInputsFirstAndVerdictsLast()
    {
        Assert.True(WorkflowPropertyInspectorModel.CategoryRank("输入", 5) < WorkflowPropertyInspectorModel.CategoryRank("卡尺", 0));
        Assert.True(WorkflowPropertyInspectorModel.CategoryRank("范围", 9) < WorkflowPropertyInspectorModel.CategoryRank("卡尺", 0));
        Assert.True(WorkflowPropertyInspectorModel.CategoryRank("卡尺", 0) < WorkflowPropertyInspectorModel.CategoryRank("边缘", 1));
        Assert.True(WorkflowPropertyInspectorModel.CategoryRank("边缘", 1) < WorkflowPropertyInspectorModel.CategoryRank("判定", 0));
        Assert.True(WorkflowPropertyInspectorModel.CategoryRank("判定", 0) < WorkflowPropertyInspectorModel.CategoryRank("输出", 0));
    }

    [Fact]
    public void ModifiedParameters_AreMarked_WithDefaultText()
    {
        var node = new FindVisionCircleNodeModel();
        var entries = WorkflowPropertyInspectorModel.CreateEntries(node);
        var count = entries.Single(e => e.Name == nameof(FindVisionShapeNodeModel.CaliperCount));
        Assert.True(count.HasDefault);
        Assert.False(count.IsModified);
        Assert.DoesNotContain(entries, e => e.IsModified);
        count.SetValue(24);
        Assert.True(count.IsModified);
        Assert.Equal("10", count.DefaultText);
        count.SetValue(count.DefaultValue);
        Assert.False(count.IsModified);
        // 输入绑定、标识等不参与比较。
        Assert.False(entries.Single(e => e.Name == nameof(AnalyzeVisionFrameNodeModel.Frame)).HasDefault);
        Assert.False(entries.Single(e => e.Name == nameof(IWorkflowNodeModel.Id)).HasDefault);
    }
}
