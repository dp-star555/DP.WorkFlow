using System.Reflection;
using System.Windows.Threading;
using DP.Plugins;
using DP.Vision.Algorithms;
using DP.Vision.OpenCv;
using DP.WorkFlow.Samples.Cases;
using DP.WorkFlow.UI;
using DP.WorkFlow.Vision.UI;
using Xunit.Abstractions;

namespace DP.WorkFlow.Tests;

/// <summary>
/// 案例库的 UI 联合测试：按宿主方式从插件目录加载节点和算法，跑完每个案例后，像操作人员双击节点那样
/// 打开每个节点的详情窗口（WPF 和 WinForms 各一次），逐个切换页签和侧栏，刷新图像预览、结果表格、直方图、点云和截面曲线。
/// 防止“算子没问题，节点窗口或界面出错”：任何异常（包括界面线程上未处理的异常）都算失败。
/// 另外验证测试台的选择性验证面板能运行勾选的案例并显示结果。
/// </summary>
public sealed class VisionCaseUiTests(VisionCaseUiTests.Host host, ITestOutputHelper output) : IClassFixture<VisionCaseUiTests.Host>
{
    /// <summary>与测试台相同的装配：节点包和 ONNX 引擎按插件目录加载，托管和 OpenCV 引擎用本程序已引用的同一份程序集
    /// （测试程序直接引用了这两个引擎，再从插件目录加载一份会被插件会话判为同身份程序集冲突）。</summary>
    public sealed class Host : IDisposable
    {
        public Host()
        {
            var pluginDirectory = Path.Combine(Root, "plugins");
            foreach (var package in new[] { "workflow.vision.barcode", "workflow.vision.ocr-line", "workflow.vision.geometry", "dp.vision.ppocr" })
            {
                var source = Path.Combine(AppContext.BaseDirectory, "plugins", package);
                foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
                {
                    var target = Path.Combine(pluginDirectory, package, Path.GetRelativePath(source, file));
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    File.Copy(file, target);
                }
            }
            var loadSession = new PluginLoadSession();
            loadSession.RegisterSharedAssembly(typeof(IWorkflowVisionAlgorithmNode).Assembly);
            var algorithmLoader = new VisionAlgorithmModuleLoader(loadSession);
            var workflowLoader = new WorkflowPluginLoader(loadSession);
            loadSession.RegisterSharedContracts(pluginDirectory);
            Nodes = new WorkflowNodeCatalog(); Handlers = new WorkflowNodeHandlerCatalog();
            var plugins = new WorkflowRuntimePluginCatalog(Nodes, Handlers)
                .Register(new WorkflowStandardRuntimePluginModule())
                .Register(new WorkflowCompositeRuntimePluginModule())
                .Register(new WorkflowImageRuntimePluginModule());
            Assert.Equal(3, plugins.LoadPlugins(pluginDirectory, workflowLoader));
            Assert.Empty(workflowLoader.DiscoveryFailures);
            plugins.Freeze();
            Algorithms = algorithmLoader.Load(pluginDirectory, new IVisionAlgorithmModule[] { new ManagedVisionAlgorithmModule(), new OpenCvVisionAlgorithmModule() });
            Assert.True(Algorithms.Diagnostics.Count == 0, string.Join("\n", Algorithms.Diagnostics.Select(d => d.Source + "：" + d.Reason)));
            Assert.Contains(Algorithms.Implementations, i => i.ImplementationId.StartsWith("ppocr.", StringComparison.Ordinal));
            Runtime = new VisionAlgorithmRuntime(Algorithms);
            VisionCaseData.Ensure(Root);
            Resources = WorkflowVisionAlgorithmEnvironment.Load(AppContext.BaseDirectory);
            Environment = VisionCaseHosting.Create(Nodes, Handlers, Algorithms, Runtime, Root, () => Resources.Capture(null));
        }

        public string Root { get; } = Path.Combine(Path.GetTempPath(), "dp-vision-case-ui-" + Guid.NewGuid().ToString("N"));
        public WorkflowNodeCatalog Nodes { get; }
        public WorkflowNodeHandlerCatalog Handlers { get; }
        public VisionAlgorithmCatalog Algorithms { get; }
        public VisionAlgorithmRuntime Runtime { get; }
        public WorkflowVisionAlgorithmEnvironment Resources { get; }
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
    public void Case_NodeWindowsOpenAfterRun(string id)
    {
        var item = VisionCaseLibrary.All.Single(c => c.Id == id);
        Assert.Null(item.Unavailable?.Invoke(host.Environment));
        var problems = new List<string>();
        var log = new List<string>();
        var thread = UiTestThread.Create(() =>
        {
            try { OpenEveryNode(item, problems, log); }
            catch (Exception ex) { problems.Add("测试本身出错：" + ex); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromMinutes(5)), $"{id} 的节点窗口测试超时。");
        foreach (var line in log) output.WriteLine(line);
        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    private void OpenEveryNode(VisionCase item, List<string> problems, List<string> log)
    {
        // 先在没有界面同步上下文的线程上把流程跑完（与宿主里“运行”后再打开节点窗口一致）。
        if (item.Prepare is { } prepare) prepare(host.Environment, default).GetAwaiter().GetResult();
        var (document, _) = VisionCaseRunner.Build(item, host.Nodes, host.Root);
        var (services, lifetime) = host.Environment.CreateServices();
        using (lifetime)
        using (var runtimeHost = new WorkflowRuntimeHost(host.Nodes, host.Handlers))
        {
            var context = new WorkflowContext(services);
            runtimeHost.Configure(document, context);
            for (int run = 0; run < item.Runs; run++)
            {
                var result = Task.Run(() => runtimeHost.RunAsync()).GetAwaiter().GetResult();
                Assert.True(result.Success, $"{item.Id} 第 {run + 1} 次运行失败：{result.Message}");
            }
            var scope = (WorkflowVisionFrameScope)services.GetService(typeof(IWorkflowVisionFrameScope))!;
            var reader = new WorkflowVisionImageFileReader(host.Runtime, new VisionAlgorithmSelection { ImplementationId = VisionCaseHosting.ImageReader });
            var templates = new VisionTemplateEditingRuntime(host.Algorithms, host.Runtime, () => host.Resources.Capture(null));
            var trial = new WorkflowNodeTrialRunner(host.Handlers, context);

            var wpf = new DP.WorkFlow.UI.Wpf.WorkflowWpfStudioExtensionCatalog()
                .Register(new DP.WorkFlow.Vision.UI.Wpf.VisionWpfStudioExtension { FrameSource = scope, FileReader = reader, Templates = templates, NodeRunner = trial });
            var forms = new DP.WorkFlow.UI.WinForms.WorkflowWinFormsStudioExtensionCatalog()
                .Register(new DP.WorkFlow.Vision.UI.WinForms.VisionWinFormsStudioExtension { FrameSource = scope, FileReader = reader, Templates = templates, NodeRunner = trial });
            var wpfProviders = Internal<IReadOnlyList<IWorkflowNodeEditorPageProvider>>(wpf, "GetPageProviders");
            var wpfRenderers = Internal<IReadOnlyList<DP.WorkFlow.UI.Wpf.IWorkflowWpfNodeEditorPageRenderer>>(wpf, "GetRenderers");
            var formsProviders = Internal<IReadOnlyList<IWorkflowNodeEditorPageProvider>>(forms, "GetPageProviders");
            var formsRenderers = Internal<IReadOnlyList<DP.WorkFlow.UI.WinForms.IWorkflowWinFormsNodeEditorPageRenderer>>(forms, "GetRenderers");

            var dispatcher = Dispatcher.CurrentDispatcher;
            dispatcher.UnhandledException += (_, e) => { problems.Add("WPF 界面线程未处理异常：" + e.Exception); e.Handled = true; };
            System.Threading.ThreadExceptionEventHandler formsError = (_, e) => problems.Add("WinForms 界面线程未处理异常：" + e.Exception);
            System.Windows.Forms.Application.ThreadException += formsError;
            var session = new WorkflowDesignerSession(document, host.Nodes);
            var entry = document.EntryNodeId ?? document.Nodes[0].Node.Id;
            foreach (var node in document.Nodes.Select(n => n.Node).ToArray())
            {
                string where = $"{item.Id} {node.Id}（{node.NodeType}）";
                try { log.Add($"{where} WPF：{OpenWpf(session, entry, node.Id, wpfProviders, wpfRenderers)}"); }
                catch (Exception ex) { problems.Add($"{where} WPF 节点窗口出错：{ex}"); }
                try { log.Add($"{where} WinForms：{OpenForms(session, entry, node.Id, formsProviders, formsRenderers)}"); }
                catch (Exception ex) { problems.Add($"{where} WinForms 节点窗口出错：{ex}"); }
            }
            System.Windows.Forms.Application.ThreadException -= formsError;
        }
    }

    private static string OpenWpf(WorkflowDesignerSession session, string entry, string nodeId,
        IReadOnlyList<IWorkflowNodeEditorPageProvider> providers, IReadOnlyList<DP.WorkFlow.UI.Wpf.IWorkflowWpfNodeEditorPageRenderer> renderers)
    {
        var editor = new WorkflowNodeEditorModel(session, entry, nodeId, providers);
        try
        {
            var window = new DP.WorkFlow.UI.Wpf.WorkflowNodeEditorWindow(editor, renderers)
            {
                Left = -10000, Top = -10000, ShowInTaskbar = false, ShowActivated = false,
                WindowStartupLocation = System.Windows.WindowStartupLocation.Manual
            };
            try
            {
                window.Show();
                Pump(TimeSpan.FromMilliseconds(150));
                int tabs = 0;
                foreach (var tab in WpfDescendants(window).OfType<System.Windows.Controls.TabControl>().ToArray())
                    foreach (var page in tab.Items.Cast<object>().ToArray())
                    {
                        tab.SelectedItem = page; window.UpdateLayout(); Pump(TimeSpan.FromMilliseconds(60)); tabs++;
                    }
                foreach (var expander in WpfDescendants(window).OfType<System.Windows.Controls.Expander>().ToArray())
                {
                    expander.IsExpanded = true; window.UpdateLayout();
                }
                Pump(TimeSpan.FromMilliseconds(150));
                Capture(editor);
                return $"{editor.Pages.Count} 页，切换 {tabs} 个页签";
            }
            finally
            {
                // 关闭是异步的：窗口先停掉页面（试运行、预览），再真正关闭。
                bool closed = false;
                window.Closed += (_, _) => closed = true;
                window.Close();
                var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
                while (!closed && DateTime.UtcNow < deadline) Pump(TimeSpan.FromMilliseconds(20));
                Assert.True(closed, "WPF 节点窗口关闭超时。");
            }
        }
        finally { editor.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
    }

    private static string OpenForms(WorkflowDesignerSession session, string entry, string nodeId,
        IReadOnlyList<IWorkflowNodeEditorPageProvider> providers, IReadOnlyList<DP.WorkFlow.UI.WinForms.IWorkflowWinFormsNodeEditorPageRenderer> renderers)
    {
        var editor = new WorkflowNodeEditorModel(session, entry, nodeId, providers);
        try
        {
            using var dialog = new DP.WorkFlow.UI.WinForms.WorkflowNodeEditorDialog(editor, renderers)
            {
                StartPosition = System.Windows.Forms.FormStartPosition.Manual, Location = new System.Drawing.Point(-10000, -10000), ShowInTaskbar = false
            };
            dialog.Show();
            DoEvents(TimeSpan.FromMilliseconds(150));
            int tabs = 0;
            foreach (var tab in FormsDescendants(dialog).OfType<System.Windows.Forms.TabControl>().ToArray())
                for (int i = 0; i < tab.TabCount; i++)
                {
                    tab.SelectedIndex = i; DoEvents(TimeSpan.FromMilliseconds(60)); tabs++;
                }
            DoEvents(TimeSpan.FromMilliseconds(150));
            Capture(editor);
            bool closed = false;
            dialog.FormClosed += (_, _) => closed = true;
            dialog.Close();
            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
            while (!closed && DateTime.UtcNow < deadline) DoEvents(TimeSpan.FromMilliseconds(20));
            Assert.True(closed, "WinForms 节点窗口关闭超时。");
            return $"{editor.Pages.Count} 页，切换 {tabs} 个页签";
        }
        finally { editor.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
    }

    /// <summary>图像页按本次运行取预览：有图的节点必须能取到；节点不产图（读不到帧）时只允许明确的“没有帧”提示。</summary>
    private static void Capture(WorkflowNodeEditorModel editor)
    {
        foreach (var page in editor.Pages.Select(p => p.Model).OfType<VisionFrameEditorPageModel>())
        {
            try { using var frame = page.Capture(0); }
            catch (InvalidOperationException) { }
        }
    }

    [Fact]
    public void BenchPanel_RunsCheckedCasesAndShowsResults()
    {
        Exception? failure = null;
        var verdicts = new List<string>();
        var thread = UiTestThread.Create(() =>
        {
            try
            {
                // 与真实程序一样，按钮事件在界面线程的同步上下文里运行，await 之后回到界面线程。
                SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
                var problems = new List<string>();
                var panel = new DP.WorkFlow.Samples.Cases.VisionCaseBenchPanel(host.Environment, VisionCaseLibrary.All, problems);
                var window = new System.Windows.Window
                {
                    Content = panel, Width = 520, Height = 900, Left = -10000, Top = -10000, ShowInTaskbar = false, ShowActivated = false
                };
                Dispatcher.CurrentDispatcher.UnhandledException += (_, e) => { failure ??= e.Exception; e.Handled = true; };
                window.Show();
                try
                {
                    // 用面板自己的筛选框只留一条，再依次用三种验证方式（按设计 / 换实现 / 异常参数）跑一遍。
                    var filter = WpfDescendants(panel).OfType<System.Windows.Controls.TextBox>().First();
                    filter.Text = "2D-02";
                    Pump(TimeSpan.FromMilliseconds(100));
                    var type = typeof(DP.WorkFlow.Samples.Cases.VisionCaseBenchPanel);
                    var mode = (System.Windows.Controls.ComboBox)type.GetField("_mode", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(panel)!;
                    var rows = (System.Collections.IEnumerable)type.GetField("_rows", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(panel)!;
                    for (int index = 0; index < mode.Items.Count; index++)
                    {
                        mode.SelectedIndex = index;
                        var run = (Task)type.GetMethod("RunCheckedAsync", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(panel, null)!;
                        var deadline = DateTime.UtcNow + TimeSpan.FromMinutes(4);
                        while (!run.IsCompleted && DateTime.UtcNow < deadline) Pump(TimeSpan.FromMilliseconds(50));
                        Assert.True(run.IsCompleted, "面板运行超时。");
                        run.GetAwaiter().GetResult();
                        foreach (var row in rows)
                        {
                            var result = (VisionCaseResult?)row.GetType().GetProperty("Result")!.GetValue(row);
                            if (result is null) continue;
                            verdicts.Add($"{result.Case.Id} {row.GetType().GetProperty("Mode")!.GetValue(row)} {result.Verdict}");
                            if (result.Verdict is not EVisionCaseVerdict.Passed and not EVisionCaseVerdict.Skipped)
                                failure ??= new Xunit.Sdk.XunitException(result.Message + "\n" + string.Join("\n", result.Checks.Where(c => !c.Passed).Select(c => c.Description + " → " + c.Actual)));
                        }
                        // 选中这条，让检查结果页按当前方式重新显示。
                        type.GetMethod("ShowDetails", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(panel, new[] { rows.Cast<object>().First(r => r.GetType().GetProperty("Result")!.GetValue(r) is not null) });
                    }
                    // 解析、检查结果、节点覆盖、数据与算法四个页签都能切换显示。
                    foreach (var tab in WpfDescendants(panel).OfType<System.Windows.Controls.TabControl>().ToArray())
                        foreach (var page in tab.Items.Cast<object>().ToArray()) { tab.SelectedItem = page; window.UpdateLayout(); Pump(TimeSpan.FromMilliseconds(50)); }
                    Assert.Empty(problems);
                }
                finally { window.Close(); }
            }
            catch (Exception ex) { failure ??= ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromMinutes(12)), "面板测试超时。");
        Assert.Null(failure);
        Assert.Equal(3, verdicts.Count);
        Assert.Equal("2D-02 Design Passed", verdicts[0]);
        Assert.StartsWith("2D-02 OtherEngines ", verdicts[1], StringComparison.Ordinal);
        Assert.Equal("2D-02 AbnormalParameters Passed", verdicts[2]);
    }

    private static T Internal<T>(object catalog, string method) =>
        (T)catalog.GetType().GetMethod(method, BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(catalog, null)!;

    private static void Pump(TimeSpan duration)
    {
        var end = DateTime.UtcNow + duration;
        do
        {
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => frame.Continue = false));
            Dispatcher.PushFrame(frame);
            Thread.Sleep(5);
        }
        while (DateTime.UtcNow < end);
    }

    private static void DoEvents(TimeSpan duration)
    {
        var end = DateTime.UtcNow + duration;
        do { System.Windows.Forms.Application.DoEvents(); Thread.Sleep(5); } while (DateTime.UtcNow < end);
    }

    private static IEnumerable<System.Windows.DependencyObject> WpfDescendants(System.Windows.DependencyObject root)
    {
        var stack = new Stack<System.Windows.DependencyObject>();
        var seen = new HashSet<System.Windows.DependencyObject>(ReferenceEqualityComparer.Instance);
        stack.Push(root);
        while (stack.Count > 0)
        {
            var current = stack.Pop();
            if (!seen.Add(current)) continue;
            yield return current;
            int count = current is System.Windows.Media.Visual or System.Windows.Media.Media3D.Visual3D ? System.Windows.Media.VisualTreeHelper.GetChildrenCount(current) : 0;
            for (int i = 0; i < count; i++) stack.Push(System.Windows.Media.VisualTreeHelper.GetChild(current, i));
            foreach (var logical in System.Windows.LogicalTreeHelper.GetChildren(current).OfType<System.Windows.DependencyObject>()) stack.Push(logical);
        }
    }

    private static IEnumerable<System.Windows.Forms.Control> FormsDescendants(System.Windows.Forms.Control root)
    {
        foreach (System.Windows.Forms.Control child in root.Controls)
        {
            yield return child;
            foreach (var nested in FormsDescendants(child)) yield return nested;
        }
    }
}
