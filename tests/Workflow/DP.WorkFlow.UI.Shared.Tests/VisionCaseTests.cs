using DP.Vision.Algorithms;
using DP.Vision.OpenCv;
using DP.Vision.PPOcr.Onnx;
using DP.WorkFlow.Persistence.Json;
using DP.WorkFlow.Samples;
using DP.WorkFlow.Samples.Cases;
using DP.WorkFlow.UI;
using Xunit.Abstractions;

namespace DP.WorkFlow.Tests;

/// <summary>
/// 视觉验证平台的案例库：每个案例按设计结果跑通，全部视觉节点都有案例覆盖，案例流程经 JSON 保存再打开不丢节点；
/// 每个案例换成另一个引擎的实现（托管 ↔ OpenCV ↔ ONNX）也跑通；每个节点的参数改成边界值/异常值后，
/// 要么正常完成、要么给出可读的中文错误，不允许内部异常、超时或崩溃（深度测试）。算法与测试台加载的插件一致（HALCON 除外）。
/// </summary>
public sealed class VisionCaseTests(VisionCaseTests.Bench bench, ITestOutputHelper output) : IClassFixture<VisionCaseTests.Bench>
{
    /// <summary>全部案例共用的节点目录、算法和生成的数据。</summary>
    public sealed class Bench : IDisposable
    {
        public Bench()
        {
            Nodes = new WorkflowNodeCatalog(); Handlers = new WorkflowNodeHandlerCatalog();
            new WorkflowRuntimePluginCatalog(Nodes, Handlers)
                .Register(new WorkflowStandardRuntimePluginModule()).Register(new WorkflowImageRuntimePluginModule())
                .Register(new WorkflowVisionGeometryModule()).Register(new WorkflowVisionBarcodeModule()).Register(new WorkflowVisionTextLineModule())
                .Freeze();
            var algorithms = VisionAlgorithmCatalog.Compose(new IVisionAlgorithmModule[] { new ManagedVisionAlgorithmModule(), new OpenCvVisionAlgorithmModule(), new PPOcrVisionAlgorithmModule() });
            Runtime = new VisionAlgorithmRuntime(algorithms);
            VisionCaseData.Ensure(Root);
            Environment = VisionCaseHosting.Create(Nodes, Handlers, algorithms, Runtime, Root);
        }

        public string Root { get; } = Path.Combine(Path.GetTempPath(), "dp-vision-cases-" + Guid.NewGuid().ToString("N"));
        public WorkflowNodeCatalog Nodes { get; }
        public WorkflowNodeHandlerCatalog Handlers { get; }
        public VisionAlgorithmRuntime Runtime { get; }
        public VisionCaseEnvironment Environment { get; }

        public void Dispose()
        {
            Runtime.Dispose();
            try { Directory.Delete(Root, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    public static TheoryData<string> CaseIds()
    {
        var data = new TheoryData<string>();
        foreach (var item in VisionCaseLibrary.All) data.Add(item.Id);
        return data;
    }

    [Theory]
    [MemberData(nameof(CaseIds))]
    public async Task Case_RunsAsDesigned(string id)
    {
        var item = VisionCaseLibrary.All.Single(c => c.Id == id);
        var result = await VisionCaseRunner.RunAsync(item, bench.Environment);
        output.WriteLine($"{item.Id} {item.Title}: {result.Verdict} {result.Elapsed.TotalMilliseconds:F0} ms {result.Message}");
        foreach (var check in result.Checks) output.WriteLine($"  {(check.Passed ? "✓" : "✗")} #{check.Run} {check.Description} → {check.Actual}");
        // 案例库自带全部数据和合成模型，云端和 CI 上都不允许跳过。
        Assert.True(result.Verdict == EVisionCaseVerdict.Passed,
            result.Message + "\n" + string.Join("\n", result.Checks.Where(c => !c.Passed).Select(c => $"#{c.Run} {c.Description} → {c.Actual}")));
    }

    /// <summary>案例打开时已按连线自上而下自动布局：节点不重叠，连线（循环回边除外）都从上一层指向下一层。</summary>
    [Theory]
    [MemberData(nameof(CaseIds))]
    public void Case_OpensLaidOutTopToBottomWithoutOverlap(string id)
    {
        var item = VisionCaseLibrary.All.Single(c => c.Id == id);
        var (document, _) = VisionCaseRunner.Build(item, bench.Nodes, bench.Root);
        var nodes = document.Nodes.ToList();
        for (var i = 0; i < nodes.Count; i++)
            for (var j = i + 1; j < nodes.Count; j++)
            {
                var a = nodes[i]; var b = nodes[j];
                var overlap = a.X < b.X + b.Width && b.X < a.X + a.Width && a.Y < b.Y + b.Height && b.Y < a.Y + a.Height;
                Assert.False(overlap, $"{item.Id}：{a.Node.Title}（{a.X},{a.Y} {a.Width}×{a.Height}）与 {b.Node.Title}（{b.X},{b.Y}）重叠");
            }
        var byId = nodes.ToDictionary(n => n.Node.Id);
        foreach (var connection in document.Connections)
        {
            var from = byId[connection.FromNodeId]; var to = byId[connection.ToNodeId];
            // 循环体最后一个节点接回循环节点是回边，允许向上。
            if (to.Y <= from.Y && to.Node.NodeType != "Loop")
                Assert.Fail($"{item.Id}：{from.Node.Title} → {to.Node.Title} 不是自上而下（{from.Y} → {to.Y}）");
        }
    }

    public static TheoryData<string, string> Variants()
    {
        using var bench = new Bench();
        var data = new TheoryData<string, string>();
        foreach (var item in VisionCaseLibrary.All)
            foreach (var variant in VisionCaseVariant.For(item, bench.Environment)) data.Add(item.Id, variant.Engine);
        return data;
    }

    [Theory]
    [MemberData(nameof(Variants))]
    public async Task Case_PassesWithOtherEngine(string id, string engine)
    {
        var item = VisionCaseLibrary.All.Single(c => c.Id == id);
        var variant = VisionCaseVariant.For(item, bench.Environment).Single(v => v.Engine == engine);
        foreach (var change in variant.Changes) output.WriteLine(change);
        var result = await VisionCaseRunner.RunAsync(item, bench.Environment, default, variant);
        output.WriteLine($"{result.Verdict} {result.Message}");
        // Linux 精简版 OpenCV 原生库不带 DNN 模块；Windows 上的 OpenCV 运行库带，CI 在 Windows 上验证。
        if (!OperatingSystem.IsWindows() && result.Message.Contains("entry point", StringComparison.OrdinalIgnoreCase)) return;
        Assert.True(result.Verdict == EVisionCaseVerdict.Passed,
            result.Message + "\n" + string.Join("\n", result.Checks.Where(c => !c.Passed).Select(c => $"#{c.Run} {c.Description} → {c.Actual}")));
    }

    [Theory]
    [MemberData(nameof(CaseIds))]
    public async Task Case_SurvivesAbnormalParameters(string id)
    {
        var item = VisionCaseLibrary.All.Single(c => c.Id == id);
        // 与验证平台“异常参数（深度）”方式同一套代码。
        var result = await VisionCaseModes.RunAsync(item, bench.Environment, EVisionCaseMode.AbnormalParameters);
        output.WriteLine($"{item.Id}：{result.Message}");
        Assert.True(result.Verdict == EVisionCaseVerdict.Passed, string.Join("\n", result.Checks.Where(c => !c.Passed).Select(c => c.Description + "：" + c.Actual)));
    }

    [Fact]
    public void PropertyPanels_OpenForEveryNodeTypeAndEveryCaseNode()
    {
        foreach (var descriptor in bench.Nodes.Snapshot().Values)
        {
            var node = descriptor.Factory();
            var error = Record.Exception(() => WorkflowPropertyInspectorModel.CreateEntries(node));
            Assert.True(error is null, $"{descriptor.NodeType} 的参数面板打不开：{error}");
        }
        foreach (var item in VisionCaseLibrary.All)
            foreach (var node in VisionCaseRunner.Build(item, bench.Nodes, bench.Root).Document.Nodes.Select(n => n.Node))
                _ = WorkflowPropertyInspectorModel.CreateEntries(node);
    }

    [Fact]
    public void Library_CoversEveryVisionNodeWithUniqueIds()
    {
        Assert.Equal(VisionCaseLibrary.All.Count, VisionCaseLibrary.All.Select(c => c.Id).Distinct().Count());
        var covered = VisionCaseLibrary.All.SelectMany(c => VisionCaseRunner.Build(c, bench.Nodes, bench.Root).Document.Nodes.Select(n => n.Node.NodeType)).ToHashSet();
        var missing = bench.Nodes.Snapshot().Values.Select(d => d.NodeType).Where(t => t.StartsWith("Vision", StringComparison.Ordinal) && !covered.Contains(t)).ToList();
        Assert.True(missing.Count == 0, "没有案例覆盖：" + string.Join("、", missing));
        Assert.All(VisionCaseLibrary.All, c => Assert.False(string.IsNullOrWhiteSpace(c.Analysis), c.Id + " 缺少解析"));
    }

    [Fact]
    public void Cases_SurviveSaveAndReopen()
    {
        var store = new WorkflowDocumentJsonStore(bench.Nodes);
        foreach (var item in VisionCaseLibrary.All)
        {
            var document = VisionCaseRunner.Build(item, bench.Nodes, bench.Root).Document;
            var reopened = store.Deserialize(store.Serialize(document)).Document;
            Assert.Equal(document.Nodes.Select(n => n.Node.NodeType + "/" + n.Node.Id), reopened.Nodes.Select(n => n.Node.NodeType + "/" + n.Node.Id));
            Assert.Equal(document.Connections.Count, reopened.Connections.Count);
        }
    }

    [Fact]
    public void EnsureData_SkipsWhenCurrent()
    {
        var scene = WorkflowVision3DDemo.ScenePointCloud(Path.Combine(bench.Root, "3d"));
        var stamp = File.GetLastWriteTimeUtc(scene);
        VisionCaseData.Ensure(bench.Root);
        Assert.Equal(stamp, File.GetLastWriteTimeUtc(scene));
        Assert.Equal(5, Directory.GetFiles(WorkflowVision3DDemo.HeightMapFolder(Path.Combine(bench.Root, "3d")), "*.tif").Length);
    }
}
