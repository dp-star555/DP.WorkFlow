namespace DP.WorkFlow.Tests;

/// <summary>节点输出的判定（OK/NG）随运行快照发布，流程画布的节点卡片据此显示。</summary>
public sealed class WorkflowVerdictTests
{
    private sealed record Judged(bool Passed);
    private sealed record Optional(bool? Passed);
    private sealed record Plain(int Value);
    private sealed class Explicit : IWorkflowVerdictSource { public bool? Passed => false; public bool Ignored => true; }
    private sealed class Throws { public bool Passed => throw new InvalidOperationException("不可读"); }

    [Fact]
    public void Read_UsesInterfaceOrPassedProperty()
    {
        Assert.True(WorkflowVerdict.Read(new Judged(true)));
        Assert.False(WorkflowVerdict.Read(new Judged(false)));
        Assert.Null(WorkflowVerdict.Read(new Optional(null)));
        Assert.False(WorkflowVerdict.Read(new Explicit()));
        Assert.Null(WorkflowVerdict.Read(new Plain(1)));
        Assert.Null(WorkflowVerdict.Read(null));
        Assert.Null(WorkflowVerdict.Read(new Throws()));
    }

    [Fact]
    public async Task Snapshot_CarriesVerdictOfCompletedNodes()
    {
        var first = new VerdictNode { Id = "First", Output = "ng" };
        var second = new VerdictNode { Id = "Second", Output = "none" };
        var document = new WorkflowDocument { Name = "判定", EntryNodeId = first.Id };
        document.Nodes.Add(new WorkflowCanvasNode { Node = first });
        document.Nodes.Add(new WorkflowCanvasNode { Node = second });
        document.Connections.Add(new WorkflowConnectionModel { FromNodeId = first.Id, FromPort = WorkflowPorts.Success, ToNodeId = second.Id, ToPort = WorkflowPorts.Input });
        var catalog = new WorkflowNodeCatalog().Register<VerdictNode>(1, WorkflowPortDescriptor.Input(), WorkflowPortDescriptor.Output());
        var engine = new WorkflowEngine(new WorkflowCompiler(catalog).Compile(document), new WorkflowNodeHandlerCatalog().Register(new VerdictHandler()));

        var result = await engine.RunAsync();

        Assert.True(result.Success, result.Message);
        var nodes = engine.GetRuntimeSnapshot().Nodes;
        Assert.False(nodes["First"].Passed);
        Assert.Null(nodes["Second"].Passed);
    }

    [WorkflowNode("VerdictTest")]
    private sealed class VerdictNode : WorkflowNodeModel
    {
        public override string NodeType => "VerdictTest";
        public string Output { get; set; } = "";
    }

    private sealed class VerdictHandler : WorkflowNodeHandler<VerdictNode>
    {
        protected override ValueTask<NodeExecutionResult> ExecuteAsync(VerdictNode node, IWorkflowNodeExecutionContext context, CancellationToken cancellationToken) =>
            ValueTask.FromResult(NodeExecutionResult.Continue(output: node.Output == "ng" ? new Judged(false) : new Plain(3)));
    }
}
