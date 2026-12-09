using DP.Vision;
using DP.Vision.Algorithms;
using DP.WorkFlow.Persistence.Json;
using DP.WorkFlow.Samples;
using DP.WorkFlow.UI;

namespace DP.WorkFlow.Tests;

/// <summary>测试台的三维示例：数据能生成，预置流程能编译并按设计的结果跑通（只用托管算法）。</summary>
public sealed class Vision3DDemoTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "dp-3d-demo-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private sealed class NoImages : IImageFileReader
    {
        public Task<IImageSource> ReadAsync(string path, CancellationToken token = default) => throw new NotSupportedException("示例三维流程不读图像。");
    }

    private sealed class Bench : IDisposable
    {
        public readonly WorkflowNodeCatalog Catalog = new WorkflowNodeCatalog().RegisterStandardNodes().RegisterImageNodes();
        public readonly WorkflowVisionFrameScope Scope;
        private readonly WorkflowServiceProvider _services;

        public Bench()
        {
            var acquisition = new WorkflowVisionAcquisitionSession(new NoImages());
            Scope = new WorkflowVisionFrameScope(acquisition);
            var bindings = new WorkflowVisionAlgorithmBindings(new VisionAlgorithmRuntime(VisionAlgorithmCatalog.Compose(new IVisionAlgorithmModule[] { new ManagedVisionAlgorithmModule() })), Scope);
            _services = new WorkflowServiceProvider()
                .Add<IWorkflowVisionFrameScope>(Scope).Add<IWorkflowVisionFolderSource>(acquisition)
                .Add<IWorkflowVisionAlgorithmBindings>(bindings).Add<IWorkflowNodeCapabilityProvider>(bindings)
                .Add<IWorkflowRunPreparationService>(bindings).Add<IWorkflowRunResourceOwner>(Scope);
        }

        public WorkflowDocument Create(Action<WorkflowDesignerSession> populate)
        {
            var workspace = new WorkflowDocumentWorkspace(Catalog);
            var navigator = workspace.New("示例");
            populate(navigator.RootSession);
            // 经 JSON 往返：用户保存后再打开也一样能跑。
            var store = new WorkflowDocumentJsonStore(Catalog);
            return store.Deserialize(store.Serialize(navigator.RootSession.Document)).Document;
        }

        private WorkflowRuntimeHost? _host;
        private WorkflowDocument? _configured;

        public async Task<Func<string, object?>> Run(WorkflowDocument document)
        {
            if (!ReferenceEquals(document, _configured))
            {
                _host?.Dispose();
                _host = new WorkflowRuntimeHost(Catalog, new WorkflowNodeHandlerCatalog().RegisterStandardNodeHandlers().RegisterImageNodeHandlers());
                _host.Configure(document, new WorkflowContext(_services));
                _configured = document;
            }
            var result = await _host!.RunAsync();
            Assert.True(result.Success, result.Message);
            var outputs = _host.Engine!.RunState.NodeOutputs.ToArray();
            return id => outputs.Last(o => o.NodeId == id).Value;
        }

        public void Dispose() { _host?.Dispose(); Scope.Dispose(); }
    }

    private static string Id<T>(WorkflowDocument document) => document.Nodes.Last(n => n.Node is T).Node.Id;

    [Fact]
    public async Task HeightDemo_StepAndPadsMeasureAsDesigned()
    {
        WorkflowVision3DDemo.EnsureData(_root);
        using var bench = new Bench();
        var document = bench.Create(s => WorkflowVision3DDemo.PopulateHeight(s, _root));
        var output = await bench.Run(document);
        var step = Assert.IsType<WorkflowHeightMeasurement>(output(Id<MeasureVisionHeightNodeModel>(document)));
        Assert.True(step.Passed, step.Summary);
        Assert.Equal(.5, step.Median, 2);
        var pads = Assert.IsType<WorkflowCoplanarity>(output(Id<MeasureVisionCoplanarityNodeModel>(document)));
        Assert.True(pads.Passed, pads.Summary);
        Assert.Equal(.02, pads.Coplanarity, 2);
        Assert.NotNull(bench.Scope.CapturePointCloud(Id<MeasureVisionCoplanarityNodeModel>(document)));
    }

    [Fact]
    public async Task GapDemo_GapOneMillimetreFlushPointTwo()
    {
        WorkflowVision3DDemo.EnsureData(_root);
        using var bench = new Bench();
        var document = bench.Create(s => WorkflowVision3DDemo.PopulateGapFlush(s, _root));
        var output = await bench.Run(document);
        var gap = Assert.IsType<WorkflowGapFlush>(output(Id<MeasureVisionGapFlushNodeModel>(document)));
        Assert.True(gap.Passed, gap.Summary);
        Assert.Equal(1, gap.Gap, 1);
        var profile = Assert.IsType<WorkflowHeightProfile>(output(Id<MeasureVisionProfileNodeModel>(document)));
        Assert.True(profile.Passed, profile.Summary);
    }

    [Fact]
    public async Task FolderDemo_ReadsFramesInTurnAndFourthIsNg()
    {
        WorkflowVision3DDemo.EnsureData(_root);
        using var bench = new Bench();
        var document = bench.Create(s => WorkflowVision3DDemo.PopulateFolder(s, _root));
        var verdicts = new List<bool>();
        for (int i = 0; i < 6; i++)
        {
            var output = await bench.Run(document);
            verdicts.Add(Assert.IsType<WorkflowHeightMeasurement>(output(Id<MeasureVisionHeightNodeModel>(document))).Passed);
        }
        Assert.Equal(new[] { true, true, true, false, true, true }, verdicts);
    }

    [Fact]
    public async Task PointCloudAndHandEyeDemos_LocateTheWorkpieceInRobotCoordinates()
    {
        WorkflowVision3DDemo.EnsureData(_root);
        using var bench = new Bench();
        var handEye = bench.Create(s => WorkflowVision3DDemo.PopulateHandEye(s, _root));
        var calibration = Assert.IsType<WorkflowHandEyeCalibration>((await bench.Run(handEye))(Id<CalibrateVisionHandEyeNodeModel>(handEye)));
        Assert.True(calibration.Passed, calibration.Summary);
        Assert.StartsWith("第 7 组", calibration.WorstSamples);
        Assert.Equal(Path.GetFullPath(WorkflowVision3DDemo.HandEyeCalibration(_root)), calibration.SavedPath);

        var document = bench.Create(s => WorkflowVision3DDemo.PopulatePointCloud(s, _root));
        var output = await bench.Run(document);
        var match = Assert.IsType<WorkflowSurfaceMatches>(output(Id<MatchVisionSurfaceNodeModel>(document)));
        Assert.True(match.Passed, match.Summary);
        Assert.True(match.Pose!.DistanceTo(WorkflowVision3DDemo.PartPose).Translation < 1, match.Summary);
        var robot = Assert.IsType<WorkflowRobotPose>(output(Id<VisionPoseToRobotNodeModel>(document)));
        var expected = WorkflowVision3DDemo.CameraInBase * WorkflowVision3DDemo.PartPose;
        Assert.True(robot.Pose.DistanceTo(expected).Translation < 2, robot.Summary);
        var sphere = Assert.IsType<WorkflowPrimitiveFit>(output(Id<FitVisionPrimitiveNodeModel>(document)));
        Assert.True(sphere.Passed, sphere.Summary);
    }

    [Fact]
    public void EnsureData_SkipsWhenCurrent()
    {
        WorkflowVision3DDemo.EnsureData(_root);
        var stamp = File.GetLastWriteTimeUtc(WorkflowVision3DDemo.ScenePointCloud(_root));
        WorkflowVision3DDemo.EnsureData(_root);
        Assert.Equal(stamp, File.GetLastWriteTimeUtc(WorkflowVision3DDemo.ScenePointCloud(_root)));
        Assert.Equal(5, Directory.GetFiles(WorkflowVision3DDemo.HeightMapFolder(_root), "*.tif").Length);
    }
}
