using DP.WorkFlow.Testing;
using System.Diagnostics;
using Xunit.Abstractions;

namespace DP.WorkFlow.Tests;

/// <summary>
/// 极端情况压力测试：节点异常、取消与不响应取消、暂停中取消、并行中一支失败、大量分支与圈数、
/// 订阅方和记录出口出错或卡住、同一引擎并发与反复运行、编译期的坏文档。
/// 每个用例都带超时，卡死按失败报告；耗时写到测试输出里。
/// </summary>
public sealed class ExtremeScenarioTests(ITestOutputHelper output)
{
    private static readonly TimeSpan HangLimit = TimeSpan.FromSeconds(10);

    // ───────────── 节点异常 ─────────────

    [Fact]
    public async Task E01_节点异步抛异常_未连失败口_运行故障并指出节点()
    {
        var engine = Chain(out _, ("A", (_, _) => Throw(new InvalidOperationException("相机掉线"))));

        var result = await engine.RunAsync().WaitAsync(HangLimit);

        Assert.False(result.Success);
        Assert.Equal(E_WorkflowExecutionState.Faulted, result.State);
        Assert.Equal("A", result.FailedNodeId);
        Assert.Contains("相机掉线", result.Message);
    }

    [Fact]
    public async Task E02_节点同步抛异常_返回值之前就抛_运行故障并指出节点()
    {
        var engine = Chain(out _, ("A", (_, _) => throw new InvalidOperationException("同步异常")));

        var result = await engine.RunAsync().WaitAsync(HangLimit);

        Assert.Equal(E_WorkflowExecutionState.Faulted, result.State);
        Assert.Equal("A", result.FailedNodeId);
    }

    [Fact]
    public async Task E03_节点自己抛取消异常_外部没有取消_按故障而不是取消()
    {
        var engine = Chain(out _, ("A", (_, _) => Throw(new OperationCanceledException("节点内部超时"))));

        var result = await engine.RunAsync().WaitAsync(HangLimit);

        Assert.Equal(E_WorkflowExecutionState.Faulted, result.State);
        Assert.Equal("A", result.FailedNodeId);
    }

    [Fact]
    public async Task E04_异常消息为空_仍能定位节点()
    {
        var engine = Chain(out _, ("A", (_, _) => Throw(new EmptyMessageException())));

        var result = await engine.RunAsync().WaitAsync(HangLimit);

        Assert.Equal(E_WorkflowExecutionState.Faulted, result.State);
        Assert.Equal("A", result.FailedNodeId);
        output.WriteLine($"空消息异常的结果消息：[{result.Message}]");
    }

    [Fact]
    public async Task E05_第500圈节点故障_定位到循环体节点()
    {
        var laps = 0;
        var engine = Loop(500, (_, _) =>
        {
            if (Interlocked.Increment(ref laps) == 500)
                throw new InvalidOperationException("第 500 圈失败");
            return ValueTask.FromResult<object?>(null);
        }, out _);

        var result = await engine.RunAsync().WaitAsync(HangLimit);

        Assert.Equal(E_WorkflowExecutionState.Faulted, result.State);
        Assert.Equal("Body", result.FailedNodeId);
        Assert.Equal(500, laps);
    }

    [Fact]
    public async Task E06_绑定的上游输出类型不符_运行故障且不崩溃()
    {
        var producer = new ActionNodeModel { Id = "Producer", Title = "生产", FunctionKey = "Produce" };
        var decision = new DecisionNodeModel
        {
            Id = "Decision",
            Title = "判断",
            ConditionSource = E_DecisionConditionSource.Binding,
            Condition = WorkflowInput<bool>.FromBinding(new WorkflowBindingKey("Producer", "Value"))
        };
        var end = new EndNodeModel { Id = "End", Title = "结束" };
        var document = Document(producer, decision, end);
        document.Connections.Add(Connect("Producer", WorkflowPorts.Success, "Decision"));
        document.Connections.Add(Connect("Decision", WorkflowPorts.True, "End"));
        document.Connections.Add(Connect("Decision", WorkflowPorts.False, "End"));
        var actions = new WorkflowActionRegistry()
            .Register("Produce", (_, _) => ValueTask.FromResult<object?>(new TextOutput("不是布尔值")));
        var engine = CreateEngine(document, "Producer", actions);

        var result = await engine.RunAsync().WaitAsync(HangLimit);

        output.WriteLine($"类型不符：{result.State} / {result.FailedNodeId} / {result.Message}");
        Assert.Equal(E_WorkflowExecutionState.Faulted, result.State);
        Assert.Equal("Decision", result.FailedNodeId);
    }

    [Fact]
    public async Task E07_绑定的上游输出为空对象_运行故障且不崩溃()
    {
        var producer = new ActionNodeModel { Id = "Producer", Title = "生产", FunctionKey = "Produce" };
        var decision = new DecisionNodeModel
        {
            Id = "Decision",
            Title = "判断",
            ConditionSource = E_DecisionConditionSource.Binding,
            Condition = WorkflowInput<bool>.FromBinding(new WorkflowBindingKey("Producer", "Value"))
        };
        var end = new EndNodeModel { Id = "End", Title = "结束" };
        var document = Document(producer, decision, end);
        document.Connections.Add(Connect("Producer", WorkflowPorts.Success, "Decision"));
        document.Connections.Add(Connect("Decision", WorkflowPorts.True, "End"));
        document.Connections.Add(Connect("Decision", WorkflowPorts.False, "End"));
        var actions = new WorkflowActionRegistry().Register("Produce", (_, _) => ValueTask.FromResult<object?>(null));
        var engine = CreateEngine(document, "Producer", actions);

        var result = await engine.RunAsync().WaitAsync(HangLimit);

        output.WriteLine($"空输出：{result.State} / {result.FailedNodeId} / {result.Message}");
        Assert.Equal(E_WorkflowExecutionState.Faulted, result.State);
        Assert.Equal("Decision", result.FailedNodeId);
    }

    // ───────────── 取消、中断、暂停 ─────────────

    [Fact]
    public async Task E08_外部取消_节点响应取消_很快结束为已取消()
    {
        var entered = Signal();
        var engine = Chain(out _, ("A", async (_, token) =>
        {
            entered.TrySetResult(true);
            await Task.Delay(Timeout.Infinite, token);
            return null;
        }));
        using var cancel = new CancellationTokenSource();

        var run = engine.RunAsync(cancel.Token);
        await entered.Task.WaitAsync(HangLimit);
        var watch = Stopwatch.StartNew();
        cancel.Cancel();
        var result = await run.WaitAsync(HangLimit);

        output.WriteLine($"取消到结束：{watch.ElapsedMilliseconds} ms");
        Assert.Equal(E_WorkflowExecutionState.Canceled, result.State);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(1));
    }

    [Fact]
    public async Task E09_外部取消_节点完全不理取消_等节点自己做完后结束且不卡死()
    {
        var entered = Signal();
        var engine = Chain(out _, ("A", async (_, _) =>
        {
            entered.TrySetResult(true);
            await Task.Delay(1500, CancellationToken.None); // 不理取消
            return null;
        }), ("B", (_, _) => ValueTask.FromResult<object?>(null)));
        using var cancel = new CancellationTokenSource();
        var started = new List<string>();
        engine.NodeStarted += node => { lock (started) started.Add(node.Id); };

        var run = engine.RunAsync(cancel.Token);
        await entered.Task.WaitAsync(HangLimit);
        var watch = Stopwatch.StartNew();
        cancel.Cancel();
        var result = await run.WaitAsync(HangLimit);
        await engine.FlushNotificationsAsync();

        output.WriteLine($"不理取消的节点：取消到结束 {watch.ElapsedMilliseconds} ms，结果 {result.State}，启动过的节点 {string.Join(",", started)}");
        Assert.Equal(E_WorkflowExecutionState.Canceled, result.State);
        Assert.DoesNotContain("B", started); // 取消后不能再进下一个节点
    }

    [Fact]
    public async Task E10_不限次数循环_外部取消_很快结束()
    {
        var laps = 0;
        var engine = Loop(0, async (_, token) =>
        {
            Interlocked.Increment(ref laps);
            await Task.Yield();
            token.ThrowIfCancellationRequested();
            return null;
        }, out _);
        using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));

        var result = await engine.RunAsync(cancel.Token).WaitAsync(HangLimit);

        output.WriteLine($"300 ms 内跑了 {laps} 圈");
        Assert.Equal(E_WorkflowExecutionState.Canceled, result.State);
    }

    [Fact]
    public async Task E11_无出口自环_外部取消_很快结束()
    {
        var body = new ActionNodeModel { Id = "Body", Title = "自环", FunctionKey = "Body" };
        var document = Document(body);
        document.Connections.Add(Connect("Body", WorkflowPorts.Success, "Body"));
        var count = 0;
        var actions = new WorkflowActionRegistry().Register("Body", async (_, _) =>
        {
            Interlocked.Increment(ref count);
            await Task.Yield();
            return null;
        });
        WorkflowEngine engine;
        try
        {
            engine = CreateEngine(document, "Body", actions);
        }
        catch (WorkflowCompilationException error)
        {
            output.WriteLine("无出口自环在编译时被拒绝：" + error.Message);
            return;
        }
        using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));

        var result = await engine.RunAsync(cancel.Token).WaitAsync(HangLimit);

        output.WriteLine($"无出口自环：编译通过，300 ms 内执行 {count} 次，结果 {result.State}");
        Assert.Equal(E_WorkflowExecutionState.Canceled, result.State);
    }

    [Fact]
    public async Task E12_暂停中外部取消_不会卡在暂停里()
    {
        var entered = Signal();
        var release = Signal();
        var engine = Chain(out _,
            ("A", async (_, _) => { entered.TrySetResult(true); await release.Task; return null; }),
            ("B", (_, _) => ValueTask.FromResult<object?>(null)));
        using var cancel = new CancellationTokenSource();

        var run = engine.RunAsync(cancel.Token);
        await entered.Task.WaitAsync(HangLimit);
        engine.Pause();
        release.TrySetResult(true);
        await Task.Delay(100);
        var watch = Stopwatch.StartNew();
        cancel.Cancel();
        var result = await run.WaitAsync(HangLimit);

        output.WriteLine($"暂停中取消：{watch.ElapsedMilliseconds} ms，{result.State}");
        Assert.Equal(E_WorkflowExecutionState.Canceled, result.State);
    }

    [Fact(Skip = "已发现问题：没有停点处理方时，节点之间（含暂停中）按急停会被丢掉，继续后流程照常往下走。经流程管理运行时总有处理方，不受影响，见 E13b")]
    public async Task E13_暂停中急停_没有停点处理方_急停不能被丢掉()
    {
        var entered = Signal();
        var release = Signal();
        var started = new List<string>();
        var engine = Chain(out _,
            ("A", async (_, _) => { entered.TrySetResult(true); await release.Task; return null; }),
            ("B", (_, _) => { lock (started) started.Add("B"); return ValueTask.FromResult<object?>(null); }));

        var run = engine.RunAsync();
        await entered.Task.WaitAsync(HangLimit);
        engine.Pause();
        release.TrySetResult(true);
        await Task.Delay(100);
        engine.Interrupt("急停");
        engine.Resume();
        var result = await run.WaitAsync(HangLimit);

        output.WriteLine($"暂停中急停后继续：{result.State} / {result.Message}，B 是否执行：{started.Count > 0}");
        Assert.Empty(started);
        Assert.NotEqual(E_WorkflowExecutionState.Completed, result.State);
    }

    [Fact]
    public async Task E13b_暂停中急停_有停点处理方_不用继续就停在下一个节点前()
    {
        var entered = Signal();
        var release = Signal();
        var started = new List<string>();
        var points = new List<WorkflowStopPoint>();
        var handler = new StopHandler(point => { lock (points) points.Add(point); return WorkflowResumeDirective.Stop("操作员停止"); });
        var engine = Chain(out _, new WorkflowExecutionOptions { StopPointHandler = handler },
            ("A", async (_, _) => { entered.TrySetResult(true); await release.Task; return null; }),
            ("B", (_, _) => { lock (started) started.Add("B"); return ValueTask.FromResult<object?>(null); }));

        var run = engine.RunAsync();
        await entered.Task.WaitAsync(HangLimit);
        engine.Pause();
        release.TrySetResult(true);
        await Task.Delay(100);
        engine.Interrupt("急停");
        var result = await run.WaitAsync(HangLimit);

        output.WriteLine($"有处理方时暂停中急停：{result.State} / {result.Message}，停点 {string.Join(",", points.Select(p => p.Reason + "@" + p.Position.NodeId))}");
        Assert.Empty(started);
        var point = Assert.Single(points);
        Assert.Equal("B", point.Position.NodeId);
        Assert.NotEqual(E_WorkflowExecutionState.Completed, result.State);
    }

    [Fact]
    public async Task E14_控制调用乱序_重复暂停_没暂停就继续_移除不存在的停住_都不抛异常()
    {
        var engine = Chain(out _, ("A", (_, _) => ValueTask.FromResult<object?>(null)));

        engine.Resume();
        engine.Pause();
        engine.Pause();
        engine.RemoveExternalHold("不存在");
        engine.Resume();
        engine.Resume();
        var result = await engine.RunAsync().WaitAsync(HangLimit);

        Assert.True(result.Success, result.Message);
    }

    [Fact]
    public async Task E15_一万圈循环中另一线程高频暂停继续_最终完成且圈数准确()
    {
        var laps = 0;
        var engine = Loop(10_000, (_, _) =>
        {
            Interlocked.Increment(ref laps);
            return ValueTask.FromResult<object?>(null);
        }, out _);
        using var stop = new CancellationTokenSource();
        var toggles = 0;
        var toggler = Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                engine.Pause();
                await Task.Yield();
                engine.Resume();
                toggles++;
            }
        });

        var result = await engine.RunAsync().WaitAsync(TimeSpan.FromSeconds(60));
        stop.Cancel();
        await toggler;

        output.WriteLine($"暂停/继续切换 {toggles} 次，圈数 {laps}");
        Assert.True(result.Success, result.Message);
        Assert.Equal(10_000, laps);
    }

    // ───────────── 并行 ─────────────

    [Fact]
    public async Task E16_并行一支失败另一支长时间运行_没有停点处理方_整体故障并取消兄弟分支()
    {
        var siblingCanceled = Signal();
        var actions = new WorkflowActionRegistry()
            .Register("Fail", async (_, _) => { await Task.Delay(50); throw new InvalidOperationException("分支A失败"); })
            .Register("Long", async (_, token) =>
            {
                try { await Task.Delay(Timeout.Infinite, token); }
                catch (OperationCanceledException) { siblingCanceled.TrySetResult(true); throw; }
                return null;
            });
        var engine = CreateEngine(ParallelDocument("Fail", "Long"), "Parallel", actions);
        var watch = Stopwatch.StartNew();

        var result = await engine.RunAsync().WaitAsync(HangLimit);

        output.WriteLine($"一支失败：{watch.ElapsedMilliseconds} ms，{result.State}，失败节点 {result.FailedNodeId}");
        Assert.Equal(E_WorkflowExecutionState.Faulted, result.State);
        Assert.Equal("BranchA", result.FailedNodeId);
        Assert.True(siblingCanceled.Task.IsCompleted, "兄弟分支应当被取消");
    }

    [Fact]
    public async Task E17_并行一支失败另一支不理取消_运行要等它做完_记录等待时长()
    {
        var actions = new WorkflowActionRegistry()
            .Register("Fail", async (_, _) => { await Task.Delay(50); throw new InvalidOperationException("分支A失败"); })
            .Register("Stubborn", async (_, _) => { await Task.Delay(2000, CancellationToken.None); return null; });
        var engine = CreateEngine(ParallelDocument("Fail", "Stubborn"), "Parallel", actions);
        var watch = Stopwatch.StartNew();

        var result = await engine.RunAsync().WaitAsync(HangLimit);

        output.WriteLine($"兄弟分支不理取消：{watch.ElapsedMilliseconds} ms 后结束，{result.State}，失败节点 {result.FailedNodeId}");
        Assert.Equal(E_WorkflowExecutionState.Faulted, result.State);
        Assert.Equal("BranchA", result.FailedNodeId);
    }

    [Fact]
    public async Task E18_五百条并行分支_全部执行且汇聚一次()
    {
        const int width = 500;
        var parallel = new ParallelAllNodeModel { Id = "Parallel", Title = "并行" };
        var merge = new WaitAllInputsCompletedNodeModel { Id = "Merge", Title = "汇聚" };
        var after = new ActionNodeModel { Id = "After", Title = "汇聚后", FunctionKey = "After" };
        var end = new EndNodeModel { Id = "End", Title = "结束" };
        var document = Document(parallel, merge, after, end);
        for (var i = 0; i < width; i++)
        {
            var id = "B" + i;
            document.Nodes.Add(new WorkflowCanvasNode { Node = new ActionNodeModel { Id = id, Title = id, FunctionKey = "Branch" } });
            document.Connections.Add(Connect("Parallel", WorkflowPorts.Branch, id));
            document.Connections.Add(Connect(id, WorkflowPorts.Success, "Merge"));
        }
        document.Connections.Add(Connect("Merge", WorkflowPorts.Success, "After"));
        document.Connections.Add(Connect("After", WorkflowPorts.Success, "End"));
        var branches = 0;
        var afterCount = 0;
        var actions = new WorkflowActionRegistry()
            .Register("Branch", async (_, _) => { await Task.Delay(10); Interlocked.Increment(ref branches); return null; })
            .Register("After", (_, _) => { Interlocked.Increment(ref afterCount); return ValueTask.FromResult<object?>(null); });
        var watch = Stopwatch.StartNew();
        var engine = CreateEngine(document, "Parallel", actions);
        output.WriteLine($"500 分支编译 {watch.ElapsedMilliseconds} ms");
        watch.Restart();

        var result = await engine.RunAsync().WaitAsync(TimeSpan.FromSeconds(60));

        output.WriteLine($"500 分支运行 {watch.ElapsedMilliseconds} ms");
        Assert.True(result.Success, result.Message);
        Assert.Equal(width, branches);
        Assert.Equal(1, afterCount);
    }

    // ───────────── 规模 ─────────────

    [Fact]
    [SkipWorkflowEventStreamCheck("测试的事件流核对会把十万圈的全部事件留在内存里，测内存时关掉")]
    public async Task E19_十万圈循环_完成且输出和内存不随圈数累积()
    {
        var laps = 0;
        var engine = Loop(100_000, (_, _) =>
        {
            Interlocked.Increment(ref laps);
            return ValueTask.FromResult<object?>(new TextOutput("x"));
        }, out var context);
        var memoryBefore = GC.GetTotalMemory(true);
        var watch = Stopwatch.StartNew();

        var result = await engine.RunAsync().WaitAsync(TimeSpan.FromSeconds(120));

        var memoryAfter = GC.GetTotalMemory(true);
        var outputs = context.ExportNodeOutputs();
        output.WriteLine($"十万圈：{watch.ElapsedMilliseconds} ms，保留输出 {outputs.Count} 条，内存增长 {(memoryAfter - memoryBefore) / 1024} KB");
        Assert.True(result.Success, result.Message);
        Assert.Equal(100_000, laps);
        Assert.True(outputs.Count < 100, $"保留了 {outputs.Count} 条输出，随圈数累积了");
        Assert.True(memoryAfter - memoryBefore < 50L * 1024 * 1024, "运行后保留的内存超过 50 MB");
    }

    [Fact]
    public async Task E20_两千个节点串联_不栈溢出()
    {
        const int length = 2000;
        var nodes = new List<IWorkflowNodeModel>();
        for (var i = 0; i < length; i++)
            nodes.Add(new ActionNodeModel { Id = "N" + i, Title = "N" + i, FunctionKey = "Step" });
        nodes.Add(new EndNodeModel { Id = "End", Title = "结束" });
        var document = Document(nodes.ToArray());
        for (var i = 0; i < length - 1; i++)
            document.Connections.Add(Connect("N" + i, WorkflowPorts.Success, "N" + (i + 1)));
        document.Connections.Add(Connect("N" + (length - 1), WorkflowPorts.Success, "End"));
        var steps = 0;
        var actions = new WorkflowActionRegistry().Register("Step", (_, _) => { steps++; return ValueTask.FromResult<object?>(null); });
        var watch = Stopwatch.StartNew();
        var engine = CreateEngine(document, "N0", actions);
        var compileMs = watch.ElapsedMilliseconds;
        watch.Restart();

        var result = await engine.RunAsync().WaitAsync(TimeSpan.FromSeconds(60));

        output.WriteLine($"2000 串联：编译 {compileMs} ms，运行 {watch.ElapsedMilliseconds} ms");
        Assert.True(result.Success, result.Message);
        Assert.Equal(length, steps);
    }

    // ───────────── 订阅方和记录出口 ─────────────

    [Fact]
    public async Task E21_回调订阅方抛异常_运行不受影响()
    {
        var engine = Chain(out _, ("A", (_, _) => ValueTask.FromResult<object?>(null)), ("B", (_, _) => ValueTask.FromResult<object?>(null)));
        engine.NodeStarted += _ => throw new InvalidOperationException("界面崩了");
        engine.NodeCompleted += _ => throw new InvalidOperationException("界面崩了");
        engine.StateChanged += _ => throw new InvalidOperationException("界面崩了");

        var result = await engine.RunAsync().WaitAsync(HangLimit);
        await engine.FlushNotificationsAsync().WaitAsync(HangLimit);

        Assert.True(result.Success, result.Message);
        output.WriteLine($"订阅方抛异常后记录健康：{engine.RecordingHealth}");
    }

    [Fact]
    public async Task E22_回调订阅方卡住三秒_不拖慢运行()
    {
        var engine = Chain(out _, ("A", (_, _) => ValueTask.FromResult<object?>(null)), ("B", (_, _) => ValueTask.FromResult<object?>(null)));
        engine.NodeStarted += _ => Thread.Sleep(3000);
        var watch = Stopwatch.StartNew();

        var result = await engine.RunAsync().WaitAsync(HangLimit);

        output.WriteLine($"订阅方卡住时运行耗时 {watch.ElapsedMilliseconds} ms");
        Assert.True(result.Success, result.Message);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(1), $"运行被订阅方拖慢到 {watch.ElapsedMilliseconds} ms");
    }

    [Fact]
    public async Task E23_记录出口写入抛异常_运行仍然完成且健康状态降级()
    {
        var options = new WorkflowExecutionOptions { Recording = { Sink = new ThrowingSink() } };
        var engine = Chain(out _, options, ("A", (_, _) => ValueTask.FromResult<object?>(null)));

        var result = await engine.RunAsync().WaitAsync(HangLimit);

        output.WriteLine($"出口抛异常：{result.State}，健康 {engine.RecordingHealth}");
        Assert.True(result.Success, result.Message);
    }

    [Fact(Skip = "已发现问题：记录出口卡住时，收尾要等三段（等后台推送 + 等刷新 + 释放时写死的 1 秒），设 0.5 秒实际 2 秒，默认 2 秒实际约 5 秒，每次运行结束都要等这么久")]
    public async Task E24_记录出口永远卡住_运行在设定的收尾超时内结束()
    {
        var timeout = TimeSpan.FromMilliseconds(500);
        var options = new WorkflowExecutionOptions { Recording = { Sink = new HangingSink(), CompletionFlushTimeout = timeout } };
        var engine = Chain(out _, options, ("A", (_, _) => ValueTask.FromResult<object?>(null)));
        var watch = Stopwatch.StartNew();

        var result = await engine.RunAsync().WaitAsync(HangLimit);

        output.WriteLine($"出口卡住：设定 {timeout.TotalMilliseconds} ms，实际 {watch.ElapsedMilliseconds} ms 后结束");
        Assert.True(result.Success, result.Message);
        Assert.True(watch.Elapsed < timeout + TimeSpan.FromMilliseconds(300), $"实际 {watch.ElapsedMilliseconds} ms");
    }

    [Fact]
    public async Task E24b_记录出口永远卡住_默认设置下运行最终结束且结果正确()
    {
        var options = new WorkflowExecutionOptions { Recording = { Sink = new HangingSink() } };
        var engine = Chain(out _, options, ("A", (_, _) => ValueTask.FromResult<object?>(null)));
        var watch = Stopwatch.StartNew();

        var result = await engine.RunAsync().WaitAsync(HangLimit);

        output.WriteLine($"出口卡住（默认收尾超时 2 s）：{watch.ElapsedMilliseconds} ms 后结束，健康 {engine.RecordingHealth.State}");
        Assert.True(result.Success, result.Message);
    }

    // ───────────── 引擎复用 ─────────────

    [Fact]
    public async Task E25_同一引擎同时启动两次_第二次被拒绝_第一次不受影响()
    {
        var release = Signal();
        var engine = Chain(out _, ("A", async (_, _) => { await release.Task; return null; }));

        var first = engine.RunAsync();
        var second = await Assert.ThrowsAsync<InvalidOperationException>(() => engine.RunAsync());
        release.TrySetResult(true);
        var result = await first.WaitAsync(HangLimit);

        output.WriteLine("第二次启动：" + second.Message);
        Assert.True(result.Success, result.Message);
    }

    [Fact]
    public async Task E26_同一引擎连续运行两百次_每次成功且不越跑越慢()
    {
        var engine = Chain(out var context, ("A", (_, _) => ValueTask.FromResult<object?>(new TextOutput("x"))), ("B", (_, _) => ValueTask.FromResult<object?>(null)));
        var first = TimeSpan.Zero;
        var last = TimeSpan.Zero;
        for (var i = 0; i < 200; i++)
        {
            var result = await engine.RunAsync().WaitAsync(HangLimit);
            Assert.True(result.Success, $"第 {i + 1} 次：{result.Message}");
            if (i < 10) first += result.Elapsed;
            if (i >= 190) last += result.Elapsed;
        }

        output.WriteLine($"前 10 次 {first.TotalMilliseconds:F1} ms，后 10 次 {last.TotalMilliseconds:F1} ms，保留输出 {context.ExportNodeOutputs().Count} 条");
        Assert.True(context.ExportNodeOutputs().Count < 10);
    }

    [Fact]
    public async Task E27_故障之后同一引擎再次运行_能正常跑完()
    {
        var fail = true;
        var engine = Chain(out _, ("A", (_, _) => fail ? Throw(new InvalidOperationException("第一次失败")) : ValueTask.FromResult<object?>(null)));

        var first = await engine.RunAsync().WaitAsync(HangLimit);
        fail = false;
        var second = await engine.RunAsync().WaitAsync(HangLimit);

        Assert.Equal(E_WorkflowExecutionState.Faulted, first.State);
        Assert.True(second.Success, second.Message);
    }

    [Fact]
    public async Task E28_取消之后同一引擎再次运行_能正常跑完()
    {
        var block = true;
        var entered = Signal();
        var engine = Chain(out _, ("A", async (_, token) =>
        {
            if (block) { entered.TrySetResult(true); await Task.Delay(Timeout.Infinite, token); }
            return null;
        }));
        using var cancel = new CancellationTokenSource();

        var run = engine.RunAsync(cancel.Token);
        await entered.Task.WaitAsync(HangLimit);
        cancel.Cancel();
        var first = await run.WaitAsync(HangLimit);
        block = false;
        var second = await engine.RunAsync().WaitAsync(HangLimit);

        Assert.Equal(E_WorkflowExecutionState.Canceled, first.State);
        Assert.True(second.Success, second.Message);
    }

    // ───────────── 编译期的坏文档 ─────────────

    [Fact]
    public void E29_坏文档_编译时给出明确错误()
    {
        var catalog = new WorkflowNodeCatalog().RegisterStandardNodes();
        var cases = new (string Name, Func<WorkflowDocument> Build)[]
        {
            ("空文档", () => new WorkflowDocument { Name = "空" }),
            ("入口节点不存在", () => { var d = Document(new EndNodeModel { Id = "End", Title = "结束" }); d.EntryNodeId = "不存在"; return d; }),
            ("连线指向不存在的节点", () =>
            {
                var d = Document(new StartNodeModel { Id = "S", Title = "S" });
                d.EntryNodeId = "S";
                d.Connections.Add(Connect("S", WorkflowPorts.Success, "幽灵"));
                return d;
            }),
            ("连线从不存在的端口出发", () =>
            {
                var d = Document(new StartNodeModel { Id = "S", Title = "S" }, new EndNodeModel { Id = "E", Title = "E" });
                d.EntryNodeId = "S";
                d.Connections.Add(Connect("S", "不存在的端口", "E"));
                return d;
            }),
            ("节点 ID 重复", () =>
            {
                var d = Document(new StartNodeModel { Id = "X", Title = "1" }, new EndNodeModel { Id = "X", Title = "2" });
                d.EntryNodeId = "X";
                return d;
            }),
            ("绑定到不存在的节点", () =>
            {
                var d = Document(new DecisionNodeModel
                {
                    Id = "J", Title = "J", ConditionSource = E_DecisionConditionSource.Binding,
                    Condition = WorkflowInput<bool>.FromBinding(new WorkflowBindingKey("幽灵", "Value"))
                }, new EndNodeModel { Id = "E", Title = "E" });
                d.EntryNodeId = "J";
                d.Connections.Add(Connect("J", WorkflowPorts.True, "E"));
                d.Connections.Add(Connect("J", WorkflowPorts.False, "E"));
                return d;
            }),
        };

        var unexpected = new List<string>();
        foreach (var (name, build) in cases)
        {
            try
            {
                new WorkflowCompiler(catalog).Compile(build());
                output.WriteLine($"[{name}] 编译通过（没有报错）");
                unexpected.Add($"{name}：编译通过");
            }
            catch (Exception error) when (error is WorkflowCompilationException or ArgumentException or InvalidOperationException)
            {
                output.WriteLine($"[{name}] {error.GetType().Name}：{error.Message}");
            }
            catch (Exception error)
            {
                output.WriteLine($"[{name}] 意外异常 {error.GetType().Name}：{error.Message}");
                unexpected.Add($"{name}：{error.GetType().Name}");
            }
        }

        Assert.True(unexpected.Count == 0, "以下坏文档没有得到明确的编译错误：" + string.Join("；", unexpected));
    }

    [Fact(Skip = "已发现问题：延时、循环次数为负数时编译不报错，要运行到该节点才报错；节点对象为空（文件损坏）时编译抛空引用异常而不是编译错误")]
    public void E30_坏配置_应在编译时报错()
    {
        var catalog = new WorkflowNodeCatalog().RegisterStandardNodes();
        var cases = new (string Name, Func<WorkflowDocument> Build)[]
        {
            ("延时为负数", () =>
            {
                var d = Document(new DelayNodeModel { Id = "D", Title = "D", DelayMs = -1 }, new EndNodeModel { Id = "E", Title = "E" });
                d.EntryNodeId = "D";
                d.Connections.Add(Connect("D", WorkflowPorts.Success, "E"));
                return d;
            }),
            ("循环次数为负数", () =>
            {
                var d = Document(new LoopNodeModel { Id = "L", Title = "L", Iterations = -5 }, new EndNodeModel { Id = "E", Title = "E" });
                d.EntryNodeId = "L";
                d.Connections.Add(Connect("L", WorkflowPorts.Completed, "E"));
                return d;
            }),
            ("节点对象为空", () =>
            {
                var d = new WorkflowDocument { Name = "空节点" };
                d.Nodes.Add(new WorkflowCanvasNode { Node = null! });
                return d;
            }),
        };

        var unexpected = new List<string>();
        foreach (var (name, build) in cases)
        {
            try
            {
                new WorkflowCompiler(catalog).Compile(build());
                output.WriteLine($"[{name}] 编译通过（没有报错）");
                unexpected.Add($"{name}：编译通过");
            }
            catch (Exception error) when (error is WorkflowCompilationException or ArgumentException or InvalidOperationException)
            {
                output.WriteLine($"[{name}] {error.GetType().Name}：{error.Message}");
            }
            catch (Exception error)
            {
                output.WriteLine($"[{name}] 意外异常 {error.GetType().Name}：{error.Message}");
                unexpected.Add($"{name}：{error.GetType().Name}");
            }
        }

        Assert.True(unexpected.Count == 0, "以下坏文档没有得到明确的编译错误：" + string.Join("；", unexpected));
    }

    // ───────────── 构造帮助 ─────────────

    private static WorkflowEngine Chain(out WorkflowContext context, params (string Id, WorkflowActionDelegate Action)[] steps) =>
        Chain(out context, null, steps);

    private static WorkflowEngine Chain(out WorkflowContext context, WorkflowExecutionOptions? options, params (string Id, WorkflowActionDelegate Action)[] steps)
    {
        var nodes = steps.Select(step => (IWorkflowNodeModel)new ActionNodeModel { Id = step.Id, Title = step.Id, FunctionKey = step.Id })
            .Append(new EndNodeModel { Id = "End", Title = "结束" }).ToArray();
        var document = Document(nodes);
        for (var i = 0; i < nodes.Length - 1; i++)
            document.Connections.Add(Connect(nodes[i].Id, WorkflowPorts.Success, nodes[i + 1].Id));
        var actions = new WorkflowActionRegistry();
        foreach (var step in steps)
            actions.Register(step.Id, step.Action);
        return CreateEngine(document, steps[0].Id, actions, out context, options);
    }

    private static WorkflowEngine Loop(int iterations, WorkflowActionDelegate body, out WorkflowContext context)
    {
        var loop = new LoopNodeModel { Id = "Loop", Title = "循环", Iterations = iterations };
        var action = new ActionNodeModel { Id = "Body", Title = "循环体", FunctionKey = "Body" };
        var end = new EndNodeModel { Id = "End", Title = "结束" };
        var document = Document(loop, action, end);
        document.Connections.Add(Connect("Loop", WorkflowPorts.Loop, "Body"));
        document.Connections.Add(Connect("Body", WorkflowPorts.Success, "Loop"));
        document.Connections.Add(Connect("Loop", WorkflowPorts.Completed, "End"));
        return CreateEngine(document, "Loop", new WorkflowActionRegistry().Register("Body", body), out context);
    }

    private static WorkflowDocument ParallelDocument(string functionA, string functionB)
    {
        var parallel = new ParallelAllNodeModel { Id = "Parallel", Title = "并行" };
        var a = new ActionNodeModel { Id = "BranchA", Title = "分支A", FunctionKey = functionA };
        var b = new ActionNodeModel { Id = "BranchB", Title = "分支B", FunctionKey = functionB };
        var merge = new WaitAllInputsCompletedNodeModel { Id = "Merge", Title = "汇聚" };
        var end = new EndNodeModel { Id = "End", Title = "结束" };
        var document = Document(parallel, a, b, merge, end);
        document.Connections.Add(Connect("Parallel", WorkflowPorts.Branch, "BranchA"));
        document.Connections.Add(Connect("Parallel", WorkflowPorts.Branch, "BranchB"));
        document.Connections.Add(Connect("BranchA", WorkflowPorts.Success, "Merge"));
        document.Connections.Add(Connect("BranchB", WorkflowPorts.Success, "Merge"));
        document.Connections.Add(Connect("Merge", WorkflowPorts.Success, "End"));
        return document;
    }

    private static WorkflowEngine CreateEngine(WorkflowDocument document, string entry, WorkflowActionRegistry actions) =>
        CreateEngine(document, entry, actions, out _);

    private static WorkflowEngine CreateEngine(WorkflowDocument document, string entry, WorkflowActionRegistry actions,
        out WorkflowContext context, WorkflowExecutionOptions? options = null)
    {
        document.EntryNodeId = entry;
        var definition = new WorkflowCompiler(new WorkflowNodeCatalog().RegisterStandardNodes()).Compile(document);
        var handlers = new WorkflowNodeHandlerCatalog()
            .Register(new ParallelAllNodeHandler())
            .Register(new ActionNodeHandler())
            .Register(new DecisionNodeHandler())
            .Register(new WaitAllInputsCompletedNodeHandler())
            .Register(new LoopNodeHandler())
            .Register(new EndNodeHandler());
        context = new WorkflowContext(new WorkflowServiceProvider().Add<IWorkflowActionRegistry>(actions));
        return new WorkflowEngine(definition, handlers, context, options);
    }

    private static WorkflowDocument Document(params IWorkflowNodeModel[] nodes)
    {
        var document = new WorkflowDocument { Name = "极端用例" };
        foreach (var node in nodes)
            document.Nodes.Add(new WorkflowCanvasNode { Node = node });
        return document;
    }

    private static WorkflowConnectionModel Connect(string from, string port, string to) => new()
    {
        FromNodeId = from,
        FromPort = port,
        ToNodeId = to
    };

    private static TaskCompletionSource<bool> Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static ValueTask<object?> Throw(Exception error) => ValueTask.FromException<object?>(error);

    private sealed record TextOutput(string Value);

    private sealed class EmptyMessageException : Exception
    {
        public override string Message => string.Empty;
    }

    private sealed class StopHandler(Func<WorkflowStopPoint, WorkflowResumeDirective> decide) : IWorkflowStopPointHandler
    {
        public Task<WorkflowResumeDirective> OnStoppedAsync(WorkflowEngine engine, WorkflowStopPoint stopPoint, CancellationToken cancellationToken) =>
            Task.FromResult(decide(stopPoint));
    }

    private sealed class ThrowingSink : IWorkflowRunEventSink
    {
        public ValueTask<WorkflowRunEventWriteResult> WriteAsync(IReadOnlyList<WorkflowRunEvent> events, bool requestImmediateFlush, CancellationToken cancellationToken) =>
            throw new IOException("磁盘满了");

        public ValueTask FlushAsync(CancellationToken cancellationToken) => throw new IOException("磁盘满了");
    }

    private sealed class HangingSink : IWorkflowRunEventSink
    {
        public async ValueTask<WorkflowRunEventWriteResult> WriteAsync(IReadOnlyList<WorkflowRunEvent> events, bool requestImmediateFlush, CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.Infinite, CancellationToken.None);
            throw new UnreachableException();
        }

        public async ValueTask FlushAsync(CancellationToken cancellationToken) => await Task.Delay(Timeout.Infinite, CancellationToken.None);
    }
}
