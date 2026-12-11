using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using ModernUI.Wpf;

namespace DP.WorkFlow.UI.Wpf;

/// <summary>WPF 节点窗口的自定义页面渲染器。</summary>
public interface IWorkflowWpfNodeEditorPageRenderer
{
    /// <summary>与 UI 无关页面描述匹配的稳定渲染器键。</summary>
    string RendererKey { get; }

    /// <summary>渲染器接受的强类型页面模型。</summary>
    Type ModelType { get; }

    /// <summary>为页面创建 WPF 元素。</summary>
    /// <param name="page">UI 无关页面描述。</param>
    FrameworkElement CreateElement(WorkflowNodeEditorPageDescriptor page);
}

/// <summary>渲染器为节点窗口左侧分页贡献的列表页（如视觉 ROI 列表）。</summary>
/// <param name="PanelId">分页稳定标识。</param>
/// <param name="Title">分页标题。</param>
/// <param name="Content">分页内容。</param>
public sealed record WorkflowWpfNodeEditorSidePanel(string PanelId, string Title, FrameworkElement Content);

/// <summary>可选接口：渲染器在右侧主体之外，向左侧分页追加列表页。</summary>
public interface IWorkflowWpfNodeEditorSidePanelRenderer
{
    /// <summary>为页面创建左侧附加分页；没有时返回空序列。</summary>
    /// <param name="page">UI 无关页面描述。</param>
    IEnumerable<WorkflowWpfNodeEditorSidePanel> CreateSidePanels(WorkflowNodeEditorPageDescriptor page);
}

/// <summary>
/// 节点窗口：顶部节点标题卡（图标、标题、类型 · 标识、上次运行状态）；左边分页卡（参数、输入输出、运行结果、渲染器贡献的列表页），
/// 下面是应用 / 确定 / 取消；右边按页面顺序放子画布、脚本、图像等主体卡。没有主体页面时左边一栏占满。
/// 渲染器（视觉、厂商工具等）优先于内置页面类型，可以替换默认页面而不修改本窗口。
/// </summary>
public sealed class WorkflowNodeEditorWindow : ModernWindow
{
    private readonly WorkflowNodeEditorModel _model;
    private readonly IReadOnlyDictionary<string, IWorkflowWpfNodeEditorPageRenderer> _renderers;
    private readonly List<IDisposable> _resources = new();
    private readonly List<WorkflowCanvasWorkspaceControl> _workspaces = new();
    private readonly Button _apply;
    private readonly Button _ok;
    private DispatcherTimer? _readiness;
    private bool _releasing;
    private bool _released;
    private bool? _closingResult;

    /// <summary>用节点编辑模型和平台渲染器创建窗口。</summary>
    /// <param name="model">节点编辑事务模型。</param>
    /// <param name="renderers">宿主页面渲染器。</param>
    /// <param name="owner">所属元素；可为空。</param>
    public WorkflowNodeEditorWindow(WorkflowNodeEditorModel model, IEnumerable<IWorkflowWpfNodeEditorPageRenderer>? renderers = null, DependencyObject? owner = null)
    {
        WorkflowWpfTheme.EnsureResources();
        _model = model ?? throw new ArgumentNullException(nameof(model));
        _renderers = CreateRendererIndex(renderers);
        ValidatePageRenderers(model.Pages, _renderers);
        Title = model.PropertyEditorKey is null
            ? $"节点信息 - {model.Node.Title}"
            : $"{model.Pages.Single(page => page.PropertyEditorKey == model.PropertyEditorKey).Title} - {model.Node.Title}";
        var hasMainContent = model.Pages.Any(page => !IsSidePage(page));
        // 默认尺寸能完整放入 1366×768 工作区。
        Width = hasMainContent ? 1280 : 1040;
        Height = hasMainContent ? 720 : 680;
        MinWidth = hasMainContent ? 900 : 760;
        MinHeight = hasMainContent ? 560 : 480;
        ShowInTaskbar = false;
        Owner = Ui.WindowOf(owner);
        WindowStartupLocation = Owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner;

        _apply = Ui.Button("应用", "check", () => ApplyChanges());
        _ok = Ui.Primary("确定", null, () =>
        {
            if (ApplyChanges()) CloseWith(true);
        });
        _ok.IsDefault = false;
        var cancel = Ui.Button("取消", null, () => CloseWith(false));
        cancel.IsCancel = true;

        if (model.PropertyEditorKey is null)
        {
            // 标题在参数页“基本信息”中编辑；窗口标题跟随编辑副本。
            model.EditingSession.Changed += OnEditingSessionChanged;
            Closed += (_, _) => model.EditingSession.Changed -= OnEditingSessionChanged;
        }
        Content = new Border { Padding = new Thickness(14), Child = CreateWorkspace(Ui.Row(8, _apply, _ok, cancel)) };
        if (model.Pages.Any(page => page.Model is IWorkflowNodeEditorCommitReadiness))
        {
            _readiness = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
            _readiness.Tick += (_, _) => UpdateReadiness();
            UpdateReadiness();
            _readiness.Start();
        }
        Loaded += (_, _) =>
        {
            FitToWorkingArea();
            FindScriptEditor(this)?.FocusEditor();
        };
    }

    /// <summary>编辑模型。</summary>
    public WorkflowNodeEditorModel Model => _model;

    /// <inheritdoc />
    protected override async void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (e.Cancel || _released) return;
        // 页面（试运行、原生采集等）在 UI 线程仍可用时异步停止，再真正关闭窗口。
        e.Cancel = true;
        if (_releasing) return;
        _releasing = true;
        var result = _closingResult;
        IsEnabled = false;
        _readiness?.Stop();
        foreach (var workspace in _workspaces) workspace.Release();
        foreach (var resource in _resources) resource.Dispose();
        try { await _model.DisposeAsync(); }
        catch (Exception error) { System.Diagnostics.Trace.TraceError(error.ToString()); }
        finally
        {
            _released = true;
            await Dispatcher.BeginInvoke(new Action(() =>
            {
                try
                {
                    if (result is { } dialogResult) DialogResult = dialogResult;
                    else Close();
                }
                catch (InvalidOperationException)
                {
                    Close();
                }
            }));
        }
    }

    private void CloseWith(bool result)
    {
        _closingResult = result;
        try { DialogResult = result; }
        catch (InvalidOperationException) { Close(); }
    }

    private void UpdateReadiness() => _apply.IsEnabled = _ok.IsEnabled = _model.CanApplyChanges;

    private void FitToWorkingArea()
    {
        var area = SystemParameters.WorkArea;
        if (Width <= area.Width - 24 && Height <= area.Height - 24) return;
        Width = Math.Min(Width, Math.Max(MinWidth, area.Width - 24));
        Height = Math.Min(Height, Math.Max(MinHeight, area.Height - 24));
        Left = area.Left + Math.Max(0, (area.Width - Width) / 2);
        Top = area.Top + Math.Max(0, (area.Height - Height) / 2);
    }

    private void OnEditingSessionChanged(object? sender, WorkflowDesignerChangedEventArgs e)
    {
        if (e.Kind == WorkflowDesignerChangeKind.Document) Title = $"节点信息 - {_model.EditingNode.Title}";
    }

    private FrameworkElement CreateWorkspace(FrameworkElement commands)
    {
        commands.HorizontalAlignment = HorizontalAlignment.Right;
        commands.Margin = new Thickness(0, 10, 0, 0);
        if (_model.PropertyEditorKey is { } key)
        {
            var single = new DockPanel();
            single.Children.Add(commands.Dock(Dock.Bottom));
            single.Children.Add(CreatePageElement(_model.Pages.Single(page => page.PropertyEditorKey == key)));
            return single;
        }
        var visible = _model.Pages.Where(page => page.PropertyEditorKey is null).ToArray();
        var mainPages = visible.Where(page => !IsSidePage(page)).ToArray();

        // 先创建主体页面：页面模型可能在控件连接后才为参数页贡献操作按钮。
        var sidePanels = new List<WorkflowWpfNodeEditorSidePanel>();
        var mainElements = mainPages.Select(page =>
        {
            var element = CreatePageElement(page);
            if (ResolveRenderer(page) is IWorkflowWpfNodeEditorSidePanelRenderer sides) sidePanels.AddRange(sides.CreateSidePanels(page));
            return element;
        }).ToArray();
        var panels = new List<WorkflowWpfNodeEditorSidePanel> { Panel(visible.Single(page => page.Kind == WorkflowNodeEditorPageKind.Properties)) };
        if (visible.FirstOrDefault(page => page.Kind == WorkflowNodeEditorPageKind.SubflowInterface) is { } subflowInterface) panels.Add(Panel(subflowInterface));
        if (visible.FirstOrDefault(page => page.Kind == WorkflowNodeEditorPageKind.Results) is { } results) panels.Add(Panel(results));
        if (visible.FirstOrDefault(page => page.Kind == WorkflowNodeEditorPageKind.Diagnostics) is { } diagnostics) panels.Add(Panel(diagnostics));
        panels.AddRange(sidePanels);

        var tabs = new TabControl { Padding = new Thickness(0, 8, 0, 0) };
        foreach (var panel in panels) tabs.Items.Add(new TabItem { Header = panel.Title, Name = SafeName(panel.PanelId), Content = panel.Content });
        tabs.SelectedIndex = 0;
        var left = new DockPanel();
        left.Children.Add(commands.Dock(Dock.Bottom));
        left.Children.Add(new Card { Content = tabs, Padding = new Thickness(10, 8, 10, 10) });

        var header = new Card { Content = CreateHeader(), Padding = new Thickness(14, 10, 14, 10) };
        var root = Ui.Grid("*", "auto,10,*");
        root.Children.Add(header.At(0));
        if (mainPages.Length == 0)
        {
            root.Children.Add(left.At(2));
            return root;
        }
        var body = Ui.Grid("380,10,*");
        body.Children.Add(left.At(0, 0));
        var mainHost = new Grid();
        for (var index = 0; index < mainPages.Length; index++)
        {
            if (index > 0) mainHost.RowDefinitions.Add(new RowDefinition { Height = new GridLength(10) });
            mainHost.RowDefinitions.Add(new RowDefinition());
            var card = Ui.Card(mainPages[index].Title, mainElements[index]);
            mainHost.Children.Add(card.At(index * 2));
        }
        body.Children.Add(mainHost.At(0, 2));
        root.Children.Add(body.At(2));
        return root;

        WorkflowWpfNodeEditorSidePanel Panel(WorkflowNodeEditorPageDescriptor page) => new(page.PageId, page.Title, CreatePageElement(page));
    }

    private FrameworkElement CreateHeader()
    {
        var header = new WorkflowNodeHeader();
        header.Show(_model.Session, _model.Node.Id);
        return header;
    }

    /// <summary>左侧分页里的页面；其余（子画布、脚本、图像等）放右侧主体区。</summary>
    private static bool IsSidePage(WorkflowNodeEditorPageDescriptor page) => page.Kind is WorkflowNodeEditorPageKind.Properties
        or WorkflowNodeEditorPageKind.Diagnostics or WorkflowNodeEditorPageKind.Results or WorkflowNodeEditorPageKind.SubflowInterface;

    private IWorkflowWpfNodeEditorPageRenderer? ResolveRenderer(WorkflowNodeEditorPageDescriptor page) =>
        ResolveRendererKey(page) is { } key && _renderers.TryGetValue(key, out var renderer) ? renderer : null;

    /// <summary>提交编辑副本（一次可撤销操作）；校验失败时提示并返回 false。</summary>
    private bool ApplyChanges()
    {
        try
        {
            // 让正在编辑的文本框先提交。
            if (System.Windows.Input.Keyboard.FocusedElement is TextBox focused)
                focused.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
            _apply.Focus();
            _model.ApplyChanges();
            return true;
        }
        catch (Exception exception) when (exception is InvalidOperationException or ArgumentException or FormatException or OverflowException)
        {
            WorkflowMessage.Info(this, exception.Message, "参数校验失败");
            return false;
        }
    }

    private FrameworkElement CreatePageElement(WorkflowNodeEditorPageDescriptor page)
    {
        if (ResolveRenderer(page) is { } renderer)
        {
            if (!renderer.ModelType.IsInstanceOfType(page.Model))
                throw new InvalidOperationException($"WPF Renderer “{renderer.RendererKey}” requires {renderer.ModelType.FullName}; page “{page.PageId}” provides {page.Model.GetType().FullName}.");
            return renderer.CreateElement(page);
        }
        return page.Kind switch
        {
            WorkflowNodeEditorPageKind.Properties => CreateProperties((WorkflowPropertyEditorPageModel)page.Model),
            WorkflowNodeEditorPageKind.SubWorkflow => CreateSubWorkflow((WorkflowSubWorkflowEditorPageModel)page.Model),
            WorkflowNodeEditorPageKind.Script => new WorkflowCSharpScriptEditorControl { Page = (WorkflowScriptEditorPageModel)page.Model },
            WorkflowNodeEditorPageKind.Diagnostics => CreateDiagnostics((WorkflowScriptEditorPageModel)page.Model),
            WorkflowNodeEditorPageKind.Results => new WorkflowNodeResultsControl((WorkflowNodeResultPageModel)page.Model),
            WorkflowNodeEditorPageKind.SubflowInterface => new WorkflowSubflowInterfaceControl((WorkflowSubflowInterfacePageModel)page.Model),
            _ => throw new InvalidOperationException($"WPF does not support node editor page kind {page.Kind}: {page.PageId}.")
        };
    }

    private FrameworkElement CreateProperties(WorkflowPropertyEditorPageModel page)
    {
        var panel = new WorkflowPropertyPanel
        {
            ChoiceProvider = page.ChoiceProvider,
            Services = page.Services,
            AdditionalProperties = WorkflowNodeEditorPropertyContributors.Compose(page.AdditionalProperties, _model.Pages),
            HideScriptProperty = _model.EditingNode is IWorkflowScriptNode,
            Session = page.Session,
            EntryNodeId = page.EntryNodeId
        };
        panel.EditError += (_, message) => WorkflowMessage.Info(this, message, "参数错误");
        panel.PropertyActionRequested += (_, request) => OpenChild(() => _model.CreatePropertyEditor(request.EditorKey), "属性编辑失败");
        return panel;
    }

    /// <summary>子画布页与主工作台共用画布工作区；“运行”在最近一次运行的基础上单独再执行这个节点。</summary>
    private FrameworkElement CreateSubWorkflow(WorkflowSubWorkflowEditorPageModel page)
    {
        var workspace = new WorkflowCanvasWorkspaceControl();
        // 子画布自己的诊断：检查正在编辑的草稿，启动节点可能稍后才放入。
        workspace.Diagnostics.FollowsDocumentEntry = true;
        workspace.Session = page.Session;
        var commands = new WorkflowSubWorkflowRunCommands(page);
        workspace.RunCommands = commands;
        _resources.Add(commands);
        _workspaces.Add(workspace);
        workspace.Designer.NodeEditRequested += (_, node) => OpenChild(() => _model.CreateSubWorkflowNodeEditor(page, node.Id), "无法打开节点详情");
        workspace.InteractionError += (_, message) => WorkflowMessage.Info(this, message, "子画布");
        return workspace;
    }

    /// <summary>在本窗口之上打开子节点窗口；应用写回草稿，随本窗口确认或取消。</summary>
    private void OpenChild(Func<WorkflowNodeEditorModel> create, string errorTitle)
    {
        WorkflowNodeEditorModel? child = null;
        try
        {
            child = create();
            new WorkflowNodeEditorWindow(child, _renderers.Values, this).ShowDialog();
        }
        catch (Exception exception) when (exception is InvalidOperationException or ArgumentException or NotSupportedException or KeyNotFoundException)
        {
            WorkflowMessage.Info(this, exception.Message, errorTitle);
        }
        finally
        {
            // 子窗口关闭时已释放；创建失败时在这里释放。
            if (child is not null) _ = child.DisposeAsync();
        }
    }

    private static FrameworkElement CreateDiagnostics(WorkflowScriptEditorPageModel page)
    {
        var diagnostics = page.GetDiagnostics();
        if (diagnostics.Count == 0) return new EmptyState { Icon = "check", Title = "未发现脚本诊断" };
        var list = new ListBox { BorderThickness = new Thickness(0) };
        foreach (var item in diagnostics) list.Items.Add(Ui.Text(item, wrap: true));
        return list;
    }

    private static WorkflowCSharpScriptEditorControl? FindScriptEditor(DependencyObject root)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            if (child is WorkflowCSharpScriptEditorControl editor) return editor;
            if (FindScriptEditor(child) is { } nested) return nested;
        }
        return null;
    }

    private static string SafeName(string id)
    {
        var chars = id.Select(c => char.IsLetterOrDigit(c) || c == '_' ? c : '_').ToArray();
        var name = new string(chars);
        return name.Length > 0 && (char.IsLetter(name[0]) || name[0] == '_') ? name : "_" + name;
    }

    private static IReadOnlyDictionary<string, IWorkflowWpfNodeEditorPageRenderer> CreateRendererIndex(IEnumerable<IWorkflowWpfNodeEditorPageRenderer>? renderers)
    {
        var index = new Dictionary<string, IWorkflowWpfNodeEditorPageRenderer>(StringComparer.Ordinal);
        foreach (var renderer in renderers ?? Array.Empty<IWorkflowWpfNodeEditorPageRenderer>())
        {
            if (string.IsNullOrWhiteSpace(renderer.RendererKey)) throw new InvalidOperationException("WPF node editor RendererKey must not be empty.");
            var key = renderer.RendererKey.Trim();
            if (index.ContainsKey(key)) throw new InvalidOperationException($"WPF node editor renderer “{key}” is registered twice.");
            index.Add(key, renderer);
        }
        return index;
    }

    private static string? ResolveRendererKey(WorkflowNodeEditorPageDescriptor page) =>
        string.IsNullOrWhiteSpace(page.RendererKey) ? null : page.RendererKey!.Trim();

    private static void ValidatePageRenderers(IEnumerable<WorkflowNodeEditorPageDescriptor> pages, IReadOnlyDictionary<string, IWorkflowWpfNodeEditorPageRenderer> renderers)
    {
        foreach (var page in pages)
        {
            if (ResolveRendererKey(page) is not { } key) continue;
            if (!renderers.TryGetValue(key, out var renderer))
                throw new InvalidOperationException($"WPF node editor page “{page.PageId}” is missing renderer “{key}”.");
            if (!renderer.ModelType.IsInstanceOfType(page.Model))
                throw new InvalidOperationException($"WPF Renderer “{key}” requires {renderer.ModelType.FullName}; page “{page.PageId}” provides {page.Model.GetType().FullName}.");
        }
    }
}
