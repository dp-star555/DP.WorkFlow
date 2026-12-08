using System.Text;

namespace DP.WorkFlow.Tests;

/// <summary>结果判定、多分支、文本格式化、数据记录节点。</summary>
public sealed class FlowUtilityNodeTests
{
    private sealed record Measured(double Width, bool Found, string Code, string Text, Verdict Judge);

    private sealed record Verdict(bool Passed);

    private static readonly Measured Sample = new(12.345, true, "ABC123", "1.5", new Verdict(false));

    private static WorkflowInput<object?> Bind(string member) => WorkflowInput<object?>.FromBinding(new WorkflowBindingKey("Producer", member));

    /// <summary>生产节点 → 被测节点，执行后返回被测节点输出。</summary>
    private static async Task<(WorkflowRunResult Result, T? Output)> RunAsync<T>(IWorkflowNodeModel node, IWorkflowNodeHandler handler, object? produced = null)
        where T : class
    {
        var producer = new ActionNodeModel { Id = "Producer", Title = "生产", FunctionKey = "Produce" };
        var document = new WorkflowDocument { Name = "测试", EntryNodeId = producer.Id };
        document.Nodes.Add(new WorkflowCanvasNode { Node = producer });
        document.Nodes.Add(new WorkflowCanvasNode { Node = node });
        document.Connections.Add(new WorkflowConnectionModel { FromNodeId = producer.Id, FromPort = WorkflowPorts.Success, ToNodeId = node.Id, ToPort = WorkflowPorts.Input });
        var actions = new WorkflowActionRegistry().Register("Produce", (_, _) => ValueTask.FromResult<object?>(produced ?? Sample));
        var context = new WorkflowContext(new WorkflowServiceProvider().Add<IWorkflowActionRegistry>(actions));
        var handlers = new WorkflowNodeHandlerCatalog().Register(new ActionNodeHandler()).Register(handler);
        var result = await new WorkflowEngine(new WorkflowCompiler().Compile(document), handlers, context).RunAsync();
        return (result, context.TryGetNodeOutput(node.Id, out var raw) ? raw!.Value as T : null);
    }

    [Fact]
    public async Task ResultJudge_AllItemsPass_GoesOk()
    {
        var node = new ResultJudgeNodeModel
        {
            Id = "Judge",
            Title = "判定",
            Items = new()
            {
                new ResultJudgeItem { Name = "宽度", Rule = E_ResultJudgeRule.Range, Minimum = 12, Maximum = 12.5 },
                new ResultJudgeItem { Name = "找到", Rule = E_ResultJudgeRule.IsTrue },
                new ResultJudgeItem { Name = "条码", Rule = E_ResultJudgeRule.TextEquals, Expected = "ABC123" },
                new ResultJudgeItem { Name = "文本数值", Rule = E_ResultJudgeRule.Range, Minimum = 1, Maximum = 2 },
            },
            Value1 = Bind("Width"),
            Value2 = Bind("Found"),
            Value3 = Bind("Code"),
            Value4 = Bind("Text"),
        };

        var (result, output) = await RunAsync<ResultJudgeResult>(node, new ResultJudgeNodeHandler());

        Assert.True(result.Success, result.Message);
        Assert.True(output!.Passed);
        Assert.Equal(4, output.PassedCount);
        Assert.Equal("OK", output.Summary);
    }

    [Fact]
    public async Task ResultJudge_FailingItemsGoNgWithReasons()
    {
        var node = new ResultJudgeNodeModel
        {
            Id = "Judge",
            Title = "判定",
            Items = new()
            {
                new ResultJudgeItem { Name = "宽度", Rule = E_ResultJudgeRule.Range, Maximum = 10 },
                new ResultJudgeItem { Name = "缺陷", Rule = E_ResultJudgeRule.IsTrue },
                new ResultJudgeItem { Name = "条码", Rule = E_ResultJudgeRule.Range, Minimum = 0 },
                new ResultJudgeItem { Name = "停用", Enabled = false, Rule = E_ResultJudgeRule.IsFalse },
            },
            Value1 = Bind("Width"),
            Value2 = Bind("Judge"),
            Value3 = Bind("Code"),
        };

        var (result, output) = await RunAsync<ResultJudgeResult>(node, new ResultJudgeNodeHandler());

        Assert.True(result.Success, result.Message);
        Assert.False(output!.Passed);
        Assert.Equal(3, output.Items.Count);
        Assert.Equal("宽度,缺陷,条码", output.FailedNames);
        Assert.Contains("超出范围", output.Items[0].Reason);
        Assert.Equal("False", output.Items[1].Value); // 对象的 Passed 成员
        Assert.Equal("不是数值", output.Items[2].Reason);
    }

    [Fact]
    public async Task ResultJudge_AnyModePassesWhenOneItemPasses()
    {
        var node = new ResultJudgeNodeModel
        {
            Id = "Judge",
            Title = "判定",
            Mode = E_ResultJudgeMode.Any,
            Items = new()
            {
                new ResultJudgeItem { Name = "找到", Rule = E_ResultJudgeRule.IsFalse },
                new ResultJudgeItem { Name = "条码", Rule = E_ResultJudgeRule.NotEmpty },
            },
            Value1 = Bind("Found"),
            Value2 = Bind("Code"),
        };

        var (_, output) = await RunAsync<ResultJudgeResult>(node, new ResultJudgeNodeHandler());

        Assert.True(output!.Passed);
        Assert.Equal(1, output.FailedCount);
    }

    [Fact]
    public void ResultJudge_ValidationRequiresBindingsAndBounds()
    {
        var node = new ResultJudgeNodeModel();
        Assert.Contains(node.ValidateConfiguration(), error => error.Contains("必须绑定"));
        Assert.Contains(node.ValidateConfiguration(), error => error.Contains("至少需要下限或上限"));

        node.Value1 = Bind("Width");
        node.Items[0].Minimum = 3;
        node.Items[0].Maximum = 1;
        Assert.Contains(node.ValidateConfiguration(), error => error.Contains("下限大于上限"));

        node.Items[0].Maximum = 5;
        Assert.Empty(node.ValidateConfiguration());

        node.Items[0].Enabled = false;
        Assert.Contains(node.ValidateConfiguration(), error => error.Contains("至少需要一个启用"));
    }

    [Fact]
    public void ResultJudge_NaNAndNullFail()
    {
        var item = new ResultJudgeItem { Rule = E_ResultJudgeRule.Range, Minimum = 0 };
        Assert.False(ResultJudgeNodeHandler.Judge("x", item, double.NaN).Passed);
        Assert.False(ResultJudgeNodeHandler.Judge("x", item, null).Passed);
        Assert.True(ResultJudgeNodeHandler.Judge("x", item, 3).Passed);
        Assert.False(ResultJudgeNodeHandler.Judge("x", new ResultJudgeItem { Rule = E_ResultJudgeRule.TextEquals }, null).Passed);
    }

    [Fact]
    public void Switch_PortsFollowCases()
    {
        var node = new SwitchNodeModel { CasesText = "大=L|XL；小=S\nM;大=XXL;Default=1" };
        var ports = node.GetPorts(Array.Empty<WorkflowPortDescriptor>());

        Assert.Equal(new[] { WorkflowPorts.Input, "大", "小", "M", WorkflowSwitchPorts.Default }, ports.Select(port => port.Key));
        Assert.Equal(new[] { "L", "XL", "XXL" }, node.ParseCases()[0].Values);
        Assert.Contains(node.ValidateConfiguration(), error => error.Contains("保留名"));
    }

    [Theory]
    [InlineData(E_SwitchMatchMode.Text, "a=abc123;b=ABC123", "Code", "a")]
    [InlineData(E_SwitchMatchMode.Wildcard, "x=AB*;y=*", "Code", "x")]
    [InlineData(E_SwitchMatchMode.Number, "一=1;二=12.345", "Width", "二")]
    [InlineData(E_SwitchMatchMode.Range, "小=~10;中=10~12.5;大=12.5~", "Width", "中")]
    [InlineData(E_SwitchMatchMode.Range, "小=~10", "Width", WorkflowSwitchPorts.Default)]
    public async Task Switch_RoutesToFirstMatchingCase(E_SwitchMatchMode mode, string cases, string member, string expectedPort)
    {
        var node = new SwitchNodeModel
        {
            Id = "Switch",
            Title = "分支",
            MatchMode = mode,
            CasesText = cases,
            Value = WorkflowInput<string?>.FromBinding(new WorkflowBindingKey("Producer", member)),
        };

        var (result, output) = await RunAsync<SwitchNodeResult>(node, new SwitchNodeHandler());

        Assert.True(result.Success, result.Message);
        Assert.Equal(expectedPort, output!.Port);
        Assert.Equal(expectedPort != WorkflowSwitchPorts.Default, output.Matched);
    }

    [Fact]
    public void Switch_ValidatesNumbersAndRanges()
    {
        Assert.Contains(new SwitchNodeModel { MatchMode = E_SwitchMatchMode.Number, CasesText = "a=x" }.ValidateConfiguration(), e => e.Contains("不是数值"));
        Assert.Contains(new SwitchNodeModel { MatchMode = E_SwitchMatchMode.Range, CasesText = "a=5~1" }.ValidateConfiguration(), e => e.Contains("下限~上限"));
        Assert.Contains(new SwitchNodeModel { CasesText = " ; " }.ValidateConfiguration(), e => e.Contains("至少需要一个分支"));
        Assert.Empty(new SwitchNodeModel { MatchMode = E_SwitchMatchMode.Range, CasesText = "a=1~;b=~-1.5e3" }.ValidateConfiguration());
    }

    [Fact]
    public async Task FormatText_UsesInvariantFormatsAndDate()
    {
        var node = new FormatTextNodeModel
        {
            Id = "Format",
            Title = "格式化",
            Template = "{date:yyyy}|{0:F2}|{1}|{2}|{{x}}",
            Arg1 = Bind("Width"),
            Arg2 = Bind("Found"),
            Arg3 = Bind("Code"),
        };

        var (result, output) = await RunAsync<FormatTextResult>(node, new FormatTextNodeHandler());

        Assert.True(result.Success, result.Message);
        Assert.Equal($"{DateTime.Now.Year}|12.35|True|ABC123|{{x}}", output!.Text);
    }

    [Fact]
    public void FormatText_RejectsBadTemplates()
    {
        Assert.NotEmpty(new FormatTextNodeModel { Template = "{8}" }.ValidateConfiguration());
        Assert.NotEmpty(new FormatTextNodeModel { Template = "{0" }.ValidateConfiguration());
        Assert.NotEmpty(new FormatTextNodeModel { Template = "{date:yyyy" }.ValidateConfiguration());
        Assert.Empty(new FormatTextNodeModel { Template = "{date}_{7:D3}" }.ValidateConfiguration());
    }

    [Fact]
    public async Task WriteCsv_AppendsRowsWithHeaderOnce()
    {
        var directory = Path.Combine(Path.GetTempPath(), "wf-csv-" + Guid.NewGuid().ToString("N"));
        try
        {
            var node = new WriteCsvNodeModel
            {
                Id = "Csv",
                Title = "记录",
                FilePath = Path.Combine(directory, "sub", "{date:yyyyMMdd}.csv"),
                Columns = "宽度, 条码,文本",
                AddTimestamp = false,
                DecimalPlaces = 1,
                Value1 = Bind("Width"),
                Value2 = Bind("Code"),
                Value3 = Bind("Text"),
            };
            var produced = Sample with { Code = "A,\"B\"" };

            var (first, output) = await RunAsync<WriteCsvResult>(node, new WriteCsvNodeHandler(), produced);
            var (second, _) = await RunAsync<WriteCsvResult>(node, new WriteCsvNodeHandler(), produced);

            Assert.True(first.Success, first.Message);
            Assert.True(second.Success, second.Message);
            Assert.EndsWith(DateTime.Now.ToString("yyyyMMdd") + ".csv", output!.FilePath);
            var bytes = File.ReadAllBytes(output.FilePath);
            Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, bytes.Take(3));
            var lines = Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
            Assert.Equal(new[] { "宽度,条码,文本", "12.3,\"A,\"\"B\"\"\",1.5", "12.3,\"A,\"\"B\"\"\",1.5" }, lines);
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void WriteCsv_ValidatesColumnsAndBindings()
    {
        var node = new WriteCsvNodeModel { Columns = "a,b" , Value1 = Bind("Width") };
        Assert.Contains(node.ValidateConfiguration(), error => error.Contains("值2 必须绑定"));
        node.Value2 = Bind("Code");
        Assert.Empty(node.ValidateConfiguration());
        node.Columns = "1,2,3,4,5,6,7,8,9";
        Assert.Contains(node.ValidateConfiguration(), error => error.Contains("最多 8 列"));
        node.Columns = "a,b";
        node.DecimalPlaces = 16;
        Assert.Contains(node.ValidateConfiguration(), error => error.Contains("小数位数"));
    }

    [Fact]
    public void NewNodes_AreDiscoveredWithPorts()
    {
        var catalog = new WorkflowNodeCatalog().RegisterStandardNodes();
        Assert.Equal(new[] { WorkflowPorts.Input, "OK", "NG" }, catalog.GetOrThrow("ResultJudge").Ports.Select(port => port.Key));
        Assert.Equal(new[] { WorkflowPorts.Input, WorkflowPorts.Success, WorkflowPorts.Failed }, catalog.GetOrThrow("WriteCsv").Ports.Select(port => port.Key));
        Assert.NotNull(catalog.GetOrThrow("FormatText"));
        Assert.NotNull(catalog.GetOrThrow("Switch"));
        var handlers = new WorkflowNodeHandlerCatalog().RegisterStandardNodeHandlers();
        Assert.NotNull(handlers.ResolveWithRequirements(new WriteCsvNodeModel()));
    }
}
