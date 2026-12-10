using System.IO;
using DP.Vision.Algorithms;

namespace DP.WorkFlow.Samples.Cases;

/// <summary>案例运行的服务装配：与现场宿主相同（读图走算法目录里的读图实现、帧仓、算法绑定），每次批量验证新建一套，互不影响。</summary>
public static class VisionCaseHosting
{
    /// <summary>读图实现标识。</summary>
    public const string ImageReader = "opencv.image-read";

    /// <summary>创建运行环境。</summary>
    /// <param name="nodes">节点目录。</param><param name="handlers">处理器目录。</param>
    /// <param name="algorithms">算法目录。</param><param name="runtime">算法运行时（与宿主共用）。</param>
    /// <param name="dataRoot">案例数据目录。</param>
    /// <param name="resources">算法资源上下文（模型目录等），可空。</param>
    public static VisionCaseEnvironment Create(WorkflowNodeCatalog nodes, WorkflowNodeHandlerCatalog handlers, VisionAlgorithmCatalog algorithms,
        VisionAlgorithmRuntime runtime, string dataRoot, Func<VisionAlgorithmResourceContext?>? resources = null) =>
        new(nodes, handlers, algorithms, runtime, () => CreateServices(runtime, resources), dataRoot);

    private static (IServiceProvider, IDisposable) CreateServices(VisionAlgorithmRuntime runtime, Func<VisionAlgorithmResourceContext?>? resources)
    {
        var reader = new WorkflowVisionImageFileReader(runtime, new VisionAlgorithmSelection { ImplementationId = ImageReader });
        var acquisition = new WorkflowVisionAcquisitionSession(reader);
        var scope = new WorkflowVisionFrameScope(acquisition);
        var bindings = resources is null ? new WorkflowVisionAlgorithmBindings(runtime, scope) : new WorkflowVisionAlgorithmBindings(runtime, scope, resources);
        var services = new WorkflowServiceProvider()
            .Add<IWorkflowActionRegistry>(new WorkflowActionRegistry())
            .Add<IWorkflowVisionFrameScope>(scope)
            .Add<IWorkflowVisionFolderSource>(acquisition)
            .Add<IWorkflowVisionAlgorithmBindings>(bindings)
            .Add<IWorkflowNodeCapabilityProvider>(bindings)
            .Add<IWorkflowRunPreparationService>(bindings)
            .Add<IWorkflowRunResourceOwner>(scope);
        return (services, new Lifetime(bindings, scope));
    }

    private sealed class Lifetime(IDisposable bindings, IDisposable scope) : IDisposable
    {
        public void Dispose() { bindings.Dispose(); scope.Dispose(); }
    }
}
