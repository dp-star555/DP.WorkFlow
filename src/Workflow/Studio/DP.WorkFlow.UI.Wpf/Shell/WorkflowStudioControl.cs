using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ModernUI.Wpf;

namespace DP.WorkFlow.UI.Wpf;

/// <summary>
/// 工作流工作台：画布工作区（命令卡、工具箱、画布、诊断、运行命令）加上文档命令（“文件”菜单、保存）和右侧节点检查器。
/// 双击节点打开节点窗口；导航到子画布时运行按钮运行当前子流程。Ctrl+S 保存。
/// </summary>
public sealed class WorkflowStudioControl : UserControl
{
    private readonly WorkflowCanvasWorkspaceControl _canvas = new();
    private readonly WorkflowPropertyPanel _properties = new();
    private readonly ContextMenu _fileMenu = new();
    private readonly Button _save;
    private WorkflowDesignerSession? _session;
    private WorkflowDesignerNavigator? _navigator;
    private WorkflowStudioRuntimeBinding? _runtimeBinding;
    private WorkflowDocumentWorkspace? _workspace;
    private WorkflowStudioRunCommands? _runCommands;
    private string? _startNodeId;
    private bool _hasToolWindows;
    private readonly List<Window> _toolWindows = new();

    /// <summary>创建工作台。</summary>
    public WorkflowStudioControl()
    {
        var file = Ui.Link("文件 ▾", "file");
        file.Click += (_, _) => Ui.ShowMenu(file, _fileMenu);
        _save = Ui.IconButton("save", "保存（Ctrl+S）", Save);
        _canvas.AddToolbarItem(file);
        _canvas.AddToolbarItem(_save);
        AddFileMenuItem("新建", "plus", NewDocument);
        AddFileMenuItem("打开…", "folder", OpenDocument);
        AddFileMenuItem("保存", "save", () => SaveDocument(false));
        AddFileMenuItem("另存为…", "download", () => SaveDocument(true));

        Inspector = new WorkflowNodeInspectorControl(_properties);
        Inspector.EditRequested += (_, node) => OpenNodeEditor(node);
        _canvas.Inspector = Inspector;
        _canvas.InteractionError += (_, message) => InteractionError?.Invoke(this, message);
        _canvas.RunFaulted += (_, message) => RunFaulted?.Invoke(this, message);
        Designer.NodeEditRequested += (_, node) => OpenNodeEditor(node);
        // 展开区里的节点：属性面板按子流程的入口生成绑定候选。
        Designer.ActiveSessionChanged += (_, _) => _properties.EntryNodeId = Designer.ActiveEntryNodeId ?? _startNodeId;
        _properties.EditError += (_, message) => InteractionError?.Invoke(this, message);
        _properties.PropertyActionRequested += OnPropertyActionRequested;
        Content = _canvas;
        InputBindings.Add(new KeyBinding(new RelayCommand(Save), Key.S, ModifierKeys.Control));
        Unloaded += (_, _) =>
        {
            foreach (var window in _toolWindows) window.Hide();
        };
        UpdateNavigation();
    }

    /// <summary>共用的画布工作区（命令卡、工具箱、画布、诊断）。</summary>
    public WorkflowCanvasWorkspaceControl CanvasWorkspace => _canvas;

    /// <summary>画布。</summary>
    public WorkflowDesignerControl Designer => _canvas.Designer;

    /// <summary>工具箱。</summary>
    public WorkflowToolboxControl Toolbox => _canvas.Toolbox;

    /// <summary>属性面板（检查器的“参数”页）。</summary>
    public WorkflowPropertyPanel Properties => _properties;

    /// <summary>右侧节点检查器。</summary>
    public WorkflowNodeInspectorControl Inspector { get; }

    /// <summary>画布诊断。</summary>
    public WorkflowCanvasDiagnostics Diagnostics => _canvas.Diagnostics;

    /// <summary>“文件”菜单。宿主有自己的流程库时可以清空后放自己的条目，保存用 <see cref="Save"/>。</summary>
    public ContextMenu FileMenu => _fileMenu;

    /// <summary>向“文件”菜单加一个条目。</summary>
    /// <param name="text">文字。</param>
    /// <param name="icon">ModernUI 图标名；可为空。</param>
    /// <param name="action">点击时执行。</param>
    public MenuItem AddFileMenuItem(string text, string? icon, Action action)
    {
        var item = Ui.MenuItem(text, action, icon);
        _fileMenu.Items.Add(item);
        return item;
    }

    /// <summary>保存当前文件（还没有路径时询问保存位置）。</summary>
    public void Save() => SaveDocument(false);

    /// <summary>
    /// 为领域工具加弹出窗口入口：“文件”菜单末尾出现同名条目，点击打开窗口；关闭只隐藏，面板状态和进行中的检查都保留。
    /// </summary>
    public void AddToolWindow(string title, FrameworkElement content, string icon = "settings")
    {
        Guard.NotNullOrWhiteSpace(title);
        Guard.NotNull(content);
        ModernWindow? window = null;
        if (!_hasToolWindows)
        {
            _fileMenu.Items.Add(new Separator());
            _hasToolWindows = true;
        }
        AddFileMenuItem(title + "…", icon, () =>
        {
            if (window is null)
            {
                window = new ModernWindow
                {
                    Title = title,
                    Width = 1100,
                    Height = 640,
                    MinWidth = 640,
                    MinHeight = 360,
                    ShowInTaskbar = false,
                    Owner = Ui.WindowOf(this),
                    WindowStartupLocation = WindowStartupLocation.CenterOwner,
                    Content = new Border { Padding = new Thickness(14), Child = content }
                };
                var current = window;
                current.Closing += (_, e) =>
                {
                    if (!_closingToolWindows)
                    {
                        e.Cancel = true;
                        current.Hide();
                    }
                };
                _toolWindows.Add(current);
                if (current.Owner is { } owner) owner.Closed += (_, _) => CloseToolWindows();
            }
            if (window.IsVisible) window.Activate();
            else window.Show();
        });
    }

    private bool _closingToolWindows;

    private void CloseToolWindows()
    {
        _closingToolWindows = true;
        foreach (var window in _toolWindows) window.Close();
        _toolWindows.Clear();
    }

    /// <summary>文档工作区。</summary>
    public WorkflowDocumentWorkspace? Workspace
    {
        get => _workspace;
        set
        {
            if (ReferenceEquals(_workspace, value)) return;
            if (_workspace is not null)
            {
                _workspace.DocumentChanged -= OnWorkspaceChanged;
                _workspace.DirtyStateChanged -= OnWorkspaceChanged;
            }
            _workspace = value;
            if (_workspace is not null)
            {
                _workspace.DocumentChanged += OnWorkspaceChanged;
                _workspace.DirtyStateChanged += OnWorkspaceChanged;
                Navigator = _workspace.Navigator;
            }
            UpdateNavigation();
        }
    }

    /// <summary>有未保存修改时由宿主确认是否放弃；未设置时拒绝放弃。</summary>
    public Func<bool>? ConfirmDiscardChanges { get; set; }

    /// <summary>运行时绑定。</summary>
    public WorkflowStudioRuntimeBinding? RuntimeBinding
    {
        get => _runtimeBinding;
        set
        {
            if (ReferenceEquals(_runtimeBinding, value)) return;
            _runCommands?.Dispose();
            _runCommands = null;
            if (_runtimeBinding is not null) _runtimeBinding.OperationFailed -= OnBindingOperationFailed;
            _runtimeBinding = value;
            if (_runtimeBinding is not null)
            {
                _runtimeBinding.OperationFailed += OnBindingOperationFailed;
                if (_navigator is not null)
                {
                    _runtimeBinding.SetNavigator(_navigator);
                    _runtimeBinding.RunTarget = _navigator.Depth > 0 ? WorkflowStudioRunTarget.CurrentCanvas : WorkflowStudioRunTarget.RootWorkflow;
                }
                _runCommands = new WorkflowStudioRunCommands(_runtimeBinding, () => Navigator?.Depth > 0 ? "运行当前子流程" : "调试运行");
            }
            _canvas.RunCommands = _runCommands;
        }
    }

    /// <summary>子画布导航器；设置后自动切换会话和入口。</summary>
    public WorkflowDesignerNavigator? Navigator
    {
        get => _navigator;
        set
        {
            if (ReferenceEquals(_navigator, value)) return;
            if (_navigator is not null) _navigator.CurrentChanged -= OnNavigatorChanged;
            _navigator = value;
            Diagnostics.Navigator = value;
            if (_navigator is not null)
            {
                _navigator.CurrentChanged += OnNavigatorChanged;
                _runtimeBinding?.SetNavigator(_navigator);
                ApplyNavigator();
            }
            else UpdateNavigation();
        }
    }

    /// <summary>设计会话。</summary>
    public WorkflowDesignerSession? Session
    {
        get => _session;
        set
        {
            if (ReferenceEquals(_session, value)) return;
            _session = value;
            _canvas.Session = value;
            UpdateNavigation();
        }
    }

    /// <summary>流程入口，用于属性面板生成绑定候选。</summary>
    public string? EntryNodeId
    {
        get => _startNodeId;
        set
        {
            _startNodeId = value;
            Diagnostics.EntryNodeId = value;
            _properties.EntryNodeId = Designer.ActiveEntryNodeId ?? value;
        }
    }

    /// <summary>工作台交互出错时发生。</summary>
    public event EventHandler<string>? InteractionError;

    /// <summary>流程运行以故障结束时发生（只用于记录；详情已写入运行监视）。</summary>
    public event EventHandler<string>? RunFaulted;

    /// <summary>节点窗口关闭后发生。</summary>
    public event EventHandler<IWorkflowNodeModel>? NodeEditRequested;

    /// <summary>节点窗口扩展目录；插件应在首次打开节点窗口前注册。</summary>
    public WorkflowWpfStudioExtensionCatalog NodeEditorExtensions { get; } = new();

    /// <summary>从插件目录发现并注册 WPF Studio 模块。</summary>
    /// <param name="pluginRoot">插件包根目录。</param>
    /// <param name="loader">可复用的插件加载器；为空时新建。</param>
    /// <returns>实际注册的模块数量。</returns>
    public int LoadNodeEditorPlugins(string pluginRoot, WorkflowPluginLoader? loader = null)
    {
        var effective = loader ?? new WorkflowPluginLoader();
        var count = NodeEditorExtensions.LoadSharedPlugins(pluginRoot, effective);
        var modules = effective.LoadModules<IWorkflowWpfStudioExtension>(pluginRoot, WorkflowPluginModuleGroups.Wpf);
        foreach (var module in modules) NodeEditorExtensions.Register(module);
        return count + modules.Count;
    }

    /// <summary>重新读取运行按钮的可用性和提示（整线状态、权限变化后）。</summary>
    public void RefreshRunCommands()
    {
        _runCommands?.Refresh();
        _canvas.RefreshRunCommands();
    }

    /// <summary>打开节点窗口（专用页面、子画布、脚本等）；关闭后通知宿主。</summary>
    public void OpenNodeEditor(IWorkflowNodeModel node)
    {
        Guard.NotNull(node);
        // 展开区里的节点用展开区的会话和入口打开。
        var inExpanded = Designer.ActiveSession is { Owner: not null } active && active.Document.Nodes.Any(item => ReferenceEquals(item.Node, node));
        var session = inExpanded ? Designer.ActiveSession : Session;
        var entry = inExpanded ? Designer.ActiveEntryNodeId : EntryNodeId;
        if (session is null || string.IsNullOrWhiteSpace(entry)) return;
        try
        {
            var model = new WorkflowNodeEditorModel(session, entry!, node.Id, NodeEditorExtensions.GetPageProviders(),
                _properties.ChoiceProvider, _properties.AdditionalProperties, services: _properties.Services);
            new WorkflowNodeEditorWindow(model, NodeEditorExtensions.GetRenderers(), this).ShowDialog();
            NodeEditRequested?.Invoke(this, node);
        }
        catch (InvalidOperationException exception)
        {
            InteractionError?.Invoke(this, $"无法打开节点编辑：{exception.Message}");
        }
    }

    /// <summary>关闭工具窗口并释放画布工作区（宿主卸载工作台时调用）。</summary>
    public void Release()
    {
        CloseToolWindows();
        if (_navigator is not null) _navigator.CurrentChanged -= OnNavigatorChanged;
        _runCommands?.Dispose();
        _runCommands = null;
        if (_workspace is not null)
        {
            _workspace.DocumentChanged -= OnWorkspaceChanged;
            _workspace.DirtyStateChanged -= OnWorkspaceChanged;
        }
        _canvas.Release();
    }

    private void NewDocument()
    {
        if (Workspace is null || !CanDiscardCurrentDocument()) return;
        Navigator = Workspace.New();
    }

    private void OpenDocument()
    {
        if (Workspace is null || !CanDiscardCurrentDocument()) return;
        var dialog = new Microsoft.Win32.OpenFileDialog { Filter = "DP.WorkFlow JSON (*.json)|*.json|所有文件 (*.*)|*.*", CheckFileExists = true };
        if (dialog.ShowDialog(Ui.WindowOf(this)) != true) return;
        try { Navigator = Workspace.Open(dialog.FileName); }
        catch (Exception exception) when (exception is System.IO.IOException or UnauthorizedAccessException
                                          or InvalidOperationException or System.Text.Json.JsonException)
        {
            InteractionError?.Invoke(this, exception.Message);
        }
    }

    private void SaveDocument(bool saveAs)
    {
        if (Workspace is null) return;
        try
        {
            if (saveAs || string.IsNullOrWhiteSpace(Workspace.CurrentFilePath))
            {
                var dialog = new Microsoft.Win32.SaveFileDialog { Filter = "DP.WorkFlow JSON (*.json)|*.json|所有文件 (*.*)|*.*", DefaultExt = "json", AddExtension = true };
                if (dialog.ShowDialog(Ui.WindowOf(this)) != true) return;
                Workspace.SaveAs(dialog.FileName);
            }
            else Workspace.Save();
        }
        catch (Exception exception) when (exception is System.IO.IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            InteractionError?.Invoke(this, exception.Message);
        }
    }

    private bool CanDiscardCurrentDocument() => Workspace?.IsDirty != true || ConfirmDiscardChanges?.Invoke() == true;

    private void OnWorkspaceChanged(object? sender, EventArgs e)
    {
        if (Workspace?.Navigator is not null && !ReferenceEquals(Navigator, Workspace.Navigator)) Navigator = Workspace.Navigator;
        UpdateNavigation();
    }

    private async void OnPropertyActionRequested(object? sender, WorkflowPropertyActionRequest request)
    {
        // 属性面板可能正显示展开区里的节点：用面板自己的会话和入口。
        var session = _properties.Session ?? Session;
        var entry = _properties.EntryNodeId ?? EntryNodeId;
        if (session is null || string.IsNullOrWhiteSpace(entry)) return;
        WorkflowNodeEditorModel? model = null;
        try
        {
            model = new WorkflowNodeEditorModel(session, entry!, request.NodeId, NodeEditorExtensions.GetPageProviders(),
                _properties.ChoiceProvider, _properties.AdditionalProperties, request.EditorKey, _properties.Services);
            new WorkflowNodeEditorWindow(model, NodeEditorExtensions.GetRenderers(), this).ShowDialog();
        }
        catch (Exception exception) when (exception is InvalidOperationException or ArgumentException or KeyNotFoundException)
        {
            InteractionError?.Invoke(this, $"无法打开属性编辑窗口：{exception.Message}");
        }
        finally
        {
            if (model is not null) await model.DisposeAsync();
        }
    }

    private void OnBindingOperationFailed(object? sender, string message)
    {
        if (Dispatcher.CheckAccess()) InteractionError?.Invoke(this, message);
        else Dispatcher.BeginInvoke(new Action(() => InteractionError?.Invoke(this, message)));
    }

    private void OnNavigatorChanged(object? sender, EventArgs e) => ApplyNavigator();

    private void ApplyNavigator()
    {
        if (Navigator is null) return;
        Session = Navigator.CurrentSession;
        EntryNodeId = Navigator.CurrentEntryNodeId;
        if (_runtimeBinding is not null && _runtimeBinding.State is not (E_WorkflowExecutionState.Running or E_WorkflowExecutionState.Paused))
            _runtimeBinding.RunTarget = Navigator.Depth > 0 ? WorkflowStudioRunTarget.CurrentCanvas : WorkflowStudioRunTarget.RootWorkflow;
        UpdateNavigation();
    }

    private void UpdateNavigation()
    {
        _canvas.BreadcrumbText = Navigator is null ? null : string.Join("  /  ", Navigator.Breadcrumbs.Select(item => item.Title));
        _canvas.DocumentState = Workspace?.IsDirty == true ? "已修改" : null;
        _save.IsEnabled = Workspace is not null;
        _runCommands?.Refresh();
    }

    private sealed class RelayCommand : ICommand
    {
        private readonly Action _execute;

        public RelayCommand(Action execute) => _execute = execute;

        public event EventHandler? CanExecuteChanged
        {
            add { }
            remove { }
        }

        public bool CanExecute(object? parameter) => true;

        public void Execute(object? parameter) => _execute();
    }
}
