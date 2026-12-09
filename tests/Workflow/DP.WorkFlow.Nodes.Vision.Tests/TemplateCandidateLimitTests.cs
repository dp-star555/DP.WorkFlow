namespace DP.WorkFlow.Tests;

/// <summary>模板定位的最大候选数：默认32，传给搜索选项，越界在配置校验时报错。</summary>
public sealed class TemplateCandidateLimitTests
{
    [Fact]
    public void MaximumCandidates_FlowsIntoSearchOptions_AndIsValidated()
    {
        var node = new LocateVisionTemplatePoseNodeModel();
        Assert.Equal(32, node.MaximumCandidates);
        node.MaximumCandidates = 5;
        Assert.Equal(5, node.OptionsForPreview().MaximumCandidates);
        node.MaximumCandidates = 0;
        Assert.Contains(node.ValidateConfiguration(), e => e.Contains("最大候选数", StringComparison.Ordinal));
        node.MaximumCandidates = 1025;
        Assert.Contains(node.ValidateConfiguration(), e => e.Contains("最大候选数", StringComparison.Ordinal));
    }
}

/// <summary>模板定位的多目标参数：默认1个、重叠0.5，传给搜索选项，越界在配置校验时报错；输出成员有中文名。</summary>
public sealed class TemplateMultipleMatchTests
{
    [Fact]
    public void MaximumMatchesAndOverlap_FlowIntoSearchOptions_AndAreValidated()
    {
        var node = new LocateVisionTemplatePoseNodeModel();
        Assert.Equal(1, node.MaximumMatches);
        Assert.Equal(.5, node.MaximumOverlap);
        node.MaximumMatches = 8; node.MaximumOverlap = .2;
        var options = node.OptionsForPreview();
        Assert.Equal(8, options.MaximumMatches);
        Assert.Equal(.2, options.MaximumOverlap);
        Assert.Equal(32, options.RequiredCandidates);
        node.MaximumMatches = 0;
        Assert.Contains(node.ValidateConfiguration(), e => e.Contains("最大匹配数", StringComparison.Ordinal));
        node.MaximumMatches = 3; node.MaximumOverlap = 1.5;
        Assert.Contains(node.ValidateConfiguration(), e => e.Contains("最大重叠", StringComparison.Ordinal));
    }

    [Fact]
    public void MatchMembers_HaveChineseNames()
    {
        WorkflowVisionOutputNames.EnsureRegistered();
        Assert.Equal("全部匹配", WorkflowOutputDisplayNames.Resolve(typeof(DP.Vision.Algorithms.TemplatePoseResult).GetProperty("Matches")!));
        Assert.Equal("数量", WorkflowOutputDisplayNames.Resolve(typeof(DP.Vision.Algorithms.TemplatePoseResult).GetProperty("Count")!));
        foreach (var property in typeof(DP.Vision.Algorithms.TemplatePoseMatch).GetProperties())
            Assert.NotEqual(property.Name, WorkflowOutputDisplayNames.Resolve(property));
    }
}
