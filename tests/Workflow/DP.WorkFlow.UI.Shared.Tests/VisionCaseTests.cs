using DP.Vision.Algorithms;
using DP.Vision.OpenCv;
using DP.WorkFlow.Persistence.Json;
using DP.WorkFlow.Samples;
using DP.WorkFlow.Samples.Cases;
using Xunit.Abstractions;

namespace DP.WorkFlow.Tests;

/// <summary>
/// 视觉验证平台的案例库：每个案例按设计结果跑通（缺模型的深度学习/OCR 案例跳过），全部视觉节点都有案例覆盖，
/// 案例流程经 JSON 保存再打开不丢节点。算法用托管 + OpenCV，与测试台加载的插件一致。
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
            var algorithms = VisionAlgorithmCatalog.Compose(new IVisionAlgorithmModule[] { new ManagedVisionAlgorithmModule(), new OpenCvVisionAlgorithmModule() });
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
        if (result.Verdict == EVisionCaseVerdict.Skipped)
        {
            // 只有声明了“缺少模型/实现”的案例可以跳过。
            Assert.NotNull(item.Unavailable?.Invoke(bench.Environment));
            return;
        }
        Assert.True(result.Verdict == EVisionCaseVerdict.Passed,
            result.Message + "\n" + string.Join("\n", result.Checks.Where(c => !c.Passed).Select(c => $"#{c.Run} {c.Description} → {c.Actual}")));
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
