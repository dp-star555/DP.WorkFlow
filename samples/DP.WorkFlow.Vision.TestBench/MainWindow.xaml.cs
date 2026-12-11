using System.IO;
using System.Windows;
using DP.Plugins;
using DP.Vision.Algorithms;
using ModernUI.Wpf;
using DP.WorkFlow.Samples.Cases;
using DP.WorkFlow.UI;
using DP.WorkFlow.Vision.UI;
using DP.WorkFlow.Vision.UI.Wpf;

namespace DP.WorkFlow.Samples.TestBench;

/// <summary>
/// 视觉验证平台：与现场宿主同一套装配（插件目录、算法绑定、帧仓、节点窗口扩展），只是不接相机。
/// 左侧是案例清单（勾选运行、解析、检查结果、节点覆盖）和“用自己的数据”入口，右侧是完整的流程编辑器。
/// </summary>
public partial class MainWindow : ModernWindow
{
    private readonly WorkflowDocumentWorkspace _workspace;
    private readonly WorkflowRuntimeHost _runtimeHost;
    private readonly WorkflowStudioRuntimeBinding _runtimeBinding;
    private readonly WorkflowVisionFrameScope _frameScope;
    private readonly VisionAlgorithmRuntime _algorithmRuntime;
    private readonly WorkflowVisionAlgorithmBindings _algorithmBindings;
    private readonly WorkflowVisionAlgorithmDiagnostics _algorithmDiagnostics;
    private readonly VisionCaseBenchPanel _panel;
    private bool _closing;
    private bool _disposed;

    public MainWindow()
    {
        InitializeComponent();
        var pluginDirectory = Path.Combine(AppContext.BaseDirectory, "plugins");
        var loadSession = new PluginLoadSession();
        loadSession.RegisterSharedAssembly(typeof(IWorkflowVisionAlgorithmNode).Assembly);
        var algorithmLoader = new VisionAlgorithmModuleLoader(loadSession);
        var workflowLoader = new WorkflowPluginLoader(loadSession);
        loadSession.RegisterSharedContracts(pluginDirectory);

        var catalog = new WorkflowNodeCatalog();
        var handlers = new WorkflowNodeHandlerCatalog();
        var plugins = new WorkflowRuntimePluginCatalog(catalog, handlers)
            .Register(new WorkflowStandardRuntimePluginModule())
            .Register(new WorkflowCompositeRuntimePluginModule())
            .Register(new WorkflowImageRuntimePluginModule());
        plugins.LoadPlugins(pluginDirectory, workflowLoader);
        var startupProblems = workflowLoader.DiscoveryFailures.Select(f => Path.GetFileName(f.AssemblyPath) + "：" + f.Reason).ToList();
        plugins.Freeze();

        var algorithmCatalog = algorithmLoader.Load(pluginDirectory);
        startupProblems.AddRange(algorithmCatalog.Diagnostics.Select(d => d.Source + "：" + d.Reason));
        _algorithmRuntime = new VisionAlgorithmRuntime(algorithmCatalog);
        var fileReader = new WorkflowVisionImageFileReader(_algorithmRuntime, new VisionAlgorithmSelection { ImplementationId = "opencv.image-read" });
        var acquisition = new WorkflowVisionAcquisitionSession(fileReader);
        _frameScope = new WorkflowVisionFrameScope(acquisition);
        _workspace = new WorkflowDocumentWorkspace(catalog);
        var algorithmEnvironment = WorkflowVisionAlgorithmEnvironment.Load(AppContext.BaseDirectory);
        VisionAlgorithmResourceContext Resources() => algorithmEnvironment.Capture(_workspace.CurrentFilePath);
        _algorithmBindings = new WorkflowVisionAlgorithmBindings(_algorithmRuntime, _frameScope, Resources);
        _algorithmDiagnostics = new WorkflowVisionAlgorithmDiagnostics(algorithmCatalog, _algorithmRuntime, _algorithmBindings, Resources);
        _workspace.DocumentChanged += (_, _) => _algorithmDiagnostics.Invalidate();

        var dataRoot = VisionCaseDataRoot.Prepare(startupProblems);
        var cases = VisionCaseLibrary.All;
        _workspace.New(cases[0].FlowName, session => cases[0].Populate(new VisionCaseBuilder(session, dataRoot)));

        Studio.Workspace = _workspace;
        Studio.Diagnostics.Provider = _algorithmDiagnostics;
        Studio.AddToolWindow("插件与算法", new WorkflowVisionAlgorithmPanel(_algorithmDiagnostics,
            () => _workspace.Navigator?.RootDocument, () => _workspace.Navigator?.CurrentSession));
        Studio.NodeEditorExtensions.Register(new VisionWpfStudioExtension
        {
            FrameSource = _frameScope, FileReader = fileReader,
            Templates = new VisionTemplateEditingRuntime(algorithmCatalog, _algorithmRuntime, Resources),
            NodeRunner = new WorkflowNodeTrialRunner(handlers, () => _runtimeBinding?.RunContext ?? throw new InvalidOperationException("运行上下文尚未创建。"))
        });
        Studio.Properties.ChoiceProvider = WorkflowVisionAlgorithmChoices.CreateProvider(algorithmCatalog);
        var algorithmProperties = WorkflowVisionAlgorithmProperties.CreateProvider(algorithmCatalog);
        var coordinateProperties = WorkflowVisionCoordinateProperties.CreateProvider(_frameScope,
            () => _workspace.Navigator?.CurrentSession.Document.Nodes.Select(n => n.Node).ToArray() ?? []);
        Studio.Properties.AdditionalProperties = node => [.. algorithmProperties(node), .. coordinateProperties(node)];

        var services = new WorkflowServiceProvider()
            .Add<IWorkflowActionRegistry>(new WorkflowActionRegistry())
            .Add<IWorkflowVisionFrameScope>(_frameScope)
            .Add<IWorkflowVisionFolderSource>(acquisition)
            .Add<IWorkflowVisionAlgorithmBindings>(_algorithmBindings)
            .Add<IWorkflowNodeCapabilityProvider>(_algorithmBindings)
            .Add<IWorkflowRunPreparationService>(_algorithmBindings)
            .Add<IWorkflowRunResourceOwner>(_frameScope);
        _runtimeHost = new WorkflowRuntimeHost(catalog, handlers);
        _runtimeBinding = new WorkflowStudioRuntimeBinding(_runtimeHost, _workspace.Navigator!)
        { AutoConfigureBeforeRun = true, RunContext = new WorkflowContext(services) };
        Studio.RuntimeBinding = _runtimeBinding;
        _runtimeBinding.RunConfiguring += _algorithmDiagnostics.SetRunBasePath;
        Studio.ConfirmDiscardChanges = ConfirmDiscard;
        Studio.InteractionError += OnInteractionError;

        // 批量验证每次新建自己的帧仓和算法绑定，与编辑器里正在打开的流程互不影响；算法运行时共用（已加载的模型不重复加载）。
        var environment = VisionCaseHosting.Create(catalog, handlers, algorithmCatalog, _algorithmRuntime, dataRoot, Resources);
        var panel = new VisionCaseBenchPanel(environment, cases, startupProblems);
        _panel = panel;
        panel.OpenCaseRequested += async item =>
        {
            if (_workspace.IsDirty && !ConfirmDiscard()) return;
            try
            {
                if (item.Prepare is { } prepare) await Task.Run(() => prepare(environment, CancellationToken.None));
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "案例准备失败：" + ex.Message, "打开案例", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            _workspace.New(item.FlowName, session => item.Populate(new VisionCaseBuilder(session, dataRoot)));
            // 打开后试运行一次：双击节点就能直接看到图像和结果，不用再去找运行按钮。
            try { await _runtimeBinding.RunAsync(); }
            catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException)
            {
                MessageBox.Show(this, "试运行没有完成：" + ex.Message, "打开案例", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        };
        panel.OpenDemoRequested += (_, demo) =>
        {
            if (_workspace.IsDirty && !ConfirmDiscard()) return;
            _workspace.New(demo.Title, demo.Populate);
        };
        Side.Child = panel;
        Closing += OnClosing;
        if (App.ScreenshotDirectory is { } screenshots) Loaded += async (_, _) => await TestBenchScreenshots.CaptureAsync(this, Studio, _panel,
            () => new VisionCaseBenchPanel(environment, cases, startupProblems), screenshots);
    }

    private bool ConfirmDiscard() => MessageBox.Show(this, "当前流程尚未保存，是否放弃修改？", "确认",
        MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes;

    private void OnInteractionError(object? sender, string message) =>
        MessageBox.Show(this, message, "工作流错误", MessageBoxButton.OK, MessageBoxImage.Error);

    private async void OnClosing(object? sender, System.ComponentModel.CancelEventArgs eventArgs)
    {
        if (_disposed) return;
        eventArgs.Cancel = true;
        if (_closing) return;
        _closing = true;
        Studio.IsEnabled = false;
        try { await _runtimeHost.StopAsync(); }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
        _disposed = true;
        Studio.InteractionError -= OnInteractionError;
        Studio.RuntimeBinding = null;
        _runtimeBinding.Dispose(); _runtimeHost.Dispose(); _algorithmDiagnostics.Dispose(); _algorithmBindings.Dispose();
        _algorithmRuntime.Dispose(); _frameScope.Dispose(); _workspace.Dispose();
        _ = Dispatcher.BeginInvoke(new Action(Close));
    }
}
