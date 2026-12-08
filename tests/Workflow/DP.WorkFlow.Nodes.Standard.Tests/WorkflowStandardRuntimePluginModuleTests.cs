namespace DP.WorkFlow.Tests;

public sealed class WorkflowStandardRuntimePluginModuleTests
{
    [Fact]
    public void Register_ContributesACompleteFreezableRuntimeModule()
    {
        var nodes = new WorkflowNodeCatalog();
        var handlers = new WorkflowNodeHandlerCatalog();
        var composition = new WorkflowRuntimePluginCatalog(nodes, handlers)
            .Register(new WorkflowStandardRuntimePluginModule())
            .Freeze();

        Assert.True(composition.IsFrozen);
        Assert.Equal(30, nodes.Snapshot().Count); // WaitSignals 已随运行内信号去掉（R2-d）；新增 ExitLoop（R3-c）；新增结果判定、多分支、文本格式化、数据记录。
        Assert.All(nodes.Snapshot().Values, descriptor =>
            Assert.NotNull(handlers.Resolve(descriptor.Factory())));
        var functionDecision = handlers.ResolveWithRequirements(new DecisionNodeModel());
        Assert.Contains(functionDecision.RequiredCapabilities,
            requirement => requirement.CapabilityType == typeof(IWorkflowConditionRegistry));
        var bindingDecision = handlers.ResolveWithRequirements(new DecisionNodeModel
        {
            ConditionSource = E_DecisionConditionSource.Binding
        });
        Assert.Empty(bindingDecision.RequiredCapabilities);
    }
}
