namespace DP.WorkFlow.Tests;

/// <summary>面向操作人员的错误文本：默认英文参数异常换成参数中文名，去掉 “(Parameter 'x')” 尾巴。</summary>
public sealed class WorkflowErrorTextTests
{
    private sealed class Owner
    {
        [WorkflowProperty("最小面积", "小于它的连通域被去掉。")]
        public double MinimumArea { get; set; }
    }

    [Fact]
    public void DefaultArgumentMessages_UseParameterDisplayNames()
    {
        Assert.Equal("参数“最小面积”超出允许范围。", WorkflowErrorText.Describe(new ArgumentOutOfRangeException("minimumArea"), new Owner()));
        Assert.Equal("参数“宽度”超出允许范围。", WorkflowErrorText.Describe(new ArgumentOutOfRangeException("width")));
        Assert.Equal("参数“模型”不能为空。", WorkflowErrorText.Describe(new ArgumentNullException("模型")));
        Assert.Equal("参数“（未注明）”超出允许范围。", WorkflowErrorText.Describe(new ArgumentOutOfRangeException()));
    }

    private sealed class RatioNode : WorkflowNodeModel
    {
        public override string NodeType => "Ratio";
        [WorkflowProperty("比例", "输出乘以它。")]
        public double Ratio { get; set; }
    }

    [Fact]
    public void NonFiniteParameter_IsNamedInsteadOfJsonInternals()
    {
        var document = new WorkflowDocument { Name = "主", EntryNodeId = "R" };
        document.Nodes.Add(new WorkflowCanvasNode { Node = new RatioNode { Id = "R", Ratio = double.NaN } });
        var error = Assert.Throws<InvalidOperationException>(() => WorkflowConfigurationCopy.CopyDocument(document));
        Assert.Contains("“比例”", error.Message);
        Assert.Contains("NaN 或无穷大", error.Message);
        Assert.DoesNotContain("JsonSerializer", error.Message);
    }

    [Fact]
    public void OwnMessages_KeepTextAndDropParameterSuffix()
    {
        Assert.Equal("形状超出原图范围。", WorkflowErrorText.Describe(new ArgumentException("形状超出原图范围。", "shape")));
        Assert.Equal("找线失败。", WorkflowErrorText.Clean("找线失败。"));
        var combined = new ArgumentOutOfRangeException("width").Message + "; " + new ArgumentException("采样间隔无效。", "step").Message;
        Assert.Equal("参数“宽度”超出允许范围。; 采样间隔无效。", WorkflowErrorText.Clean(combined));
    }
}
