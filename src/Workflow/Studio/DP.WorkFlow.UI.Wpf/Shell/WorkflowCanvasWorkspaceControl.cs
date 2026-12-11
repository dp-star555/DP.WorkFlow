using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using ModernUI.Wpf;

namespace DP.WorkFlow.UI.Wpf;

/// <summary>
/// 画布工作区（设计页主体）：上面一条命令卡（宿主条目、撤销、重做、路径、“已修改”标记和宿主消息；右边节点属性、适合画布、自动布局、对齐、
/// 公共数据、校验和调试运行），下面工具箱卡 | 画布卡 | 检查器卡。检查器默认浮在画布右侧、鼠标移开自动收起，固定后占一栏。
/// 诊断直接画在画布上，“校验”按钮显示问题条数（有错误时为红色）。
/// 工作台主画布和节点窗口的子画布共用这个控件，差别只在 <see cref="RunCommands"/>、<see cref="Inspector"/> 和宿主加入的条目。
/// </summary>
public sealed class WorkflowCanvasWorkspaceControl : Grid
{
    private readonly SpacedPanel _toolbar = new() { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
    private readonly SpacedPanel _hostTools = new() { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
    private readonly SpacedPanel _hostCommands = new() { Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _undo;
    private readonly Button _redo;
    private readonly TextBlock _breadcrumb = Ui.Bold();
    private readonly Pill _state = new() { Visibility = Visibility.Collapsed, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _message = Ui.Muted();
    private readonly Button _inspectorButton;
    private readonly Button _pinButton;
    private readonly Button _validate;
    private readonly Button _run;
    private readonly Button _pause;
    private readonly Button _resume;
    private readonly Button _stop;
    private readonly Grid _middle = new();
    private readonly Card _inspectorCard;
    private readonly ContentControl _inspectorHost = new() { Focusable = false };
    private readonly DispatcherTimer _autoHide = new() { Interval = TimeSpan.FromMilliseconds(300) };
    private WorkflowPublicDataManifestModel? _publicDataModel;
    private WorkflowPublicDataPage? _publicDataPage;
    private WorkflowPublicDataWindow? _publicDataWindow;
    private WorkflowDesignerSession? _session;
    private IWorkflowCanvasRunCommands? _runCommands;
    private FrameworkElement? _inspector;
    private bool _inspectorPinned;
    private bool _inspectorShown;
    private int _outsideTicks;
    private bool _autoFitPending;
    private bool _autoFitQueued;

    /// <summary>创建画布工作区。</summary>
    public WorkflowCanvasWorkspaceControl()
    {
        WorkflowWpfTheme.EnsureResources();
        Designer = new WorkflowDesignerControl();
        Toolbox = new WorkflowToolboxControl();
        Diagnostics = new WorkflowCanvasDiagnostics();
        Diagnostics.Changed += (_, _) => ShowDiagnostics();

        _undo = Ui.IconButton("undo", "撤销（Ctrl+Z）", () => Session?.Undo());
        _redo = Ui.IconButton("redo", "重做（Ctrl+Y）", () => Session?.Redo());
        _breadcrumb.VerticalAlignment = VerticalAlignment.Center;
        _breadcrumb.Margin = new Thickness(8, 0, 0, 0);
        _breadcrumb.TextTrimming = TextTrimming.CharacterEllipsis;
        _message.VerticalAlignment = VerticalAlignment.Center;
        _message.Margin = new Thickness(12, 0, 0, 0);
        _message.TextTrimming = TextTrimming.CharacterEllipsis;
        _toolbar.Children.Add(_hostTools);
        _toolbar.Children.Add(_undo);
        _toolbar.Children.Add(_redo);
        _toolbar.Children.Add(Ui.Separator());

        _inspectorButton = Ui.Link("节点属性", "columns", ToggleInspector);
        _inspectorButton.Visibility = Visibility.Collapsed;
        var fit = Ui.Link("适合画布", "maximize", FitToView);
        var autoLayout = Ui.Link("自动布局", "grid", () => Session?.AutoLayout());
        var align = Ui.Link("对齐 ▾", "columns");
        align.Click += (_, _) => Ui.ShowMenu(align, CreateAlignMenu());
        var publicData = Ui.Link("公共数据", "database", ShowPublicData);
        _validate = Ui.Link("校验", "check", () => Diagnostics.RefreshDiagnostics());
        _run = Ui.Primary("调试运行", "play", () => _ = RunAsync());
        _pause = Ui.Button("暂停", "pause", () => RunCommands?.Pause());
        _resume = Ui.Button("继续", "resume", () => RunCommands?.Resume());
        _stop = Ui.Danger("停止", "stop", () => RunCommands?.Cancel());
        var commands = Ui.Row(6, _inspectorButton, fit, autoLayout, align, Ui.Separator(), publicData, _hostCommands, _validate, _run, _pause, _resume, _stop);
        commands.VerticalAlignment = VerticalAlignment.Center;

        var left = new DockPanel { LastChildFill = true, VerticalAlignment = VerticalAlignment.Center };
        left.Children.Add(_toolbar.Dock(Dock.Left));
        left.Children.Add(_state.Dock(Dock.Left));
        left.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Children = { _breadcrumb, _message } });
        var commandBar = new DockPanel { Margin = new Thickness(10, 6, 10, 6) };
        commandBar.Children.Add(commands.Dock(Dock.Right));
        commandBar.Children.Add(left);
        var commandCard = new Card { Content = commandBar, Padding = new Thickness(0) };

        var toolboxCard = Ui.Card("工具箱", Toolbox, "拖到画布");
        toolboxCard.Width = 228;
        var canvasCard = new Card { Content = Designer, Padding = new Thickness(0), ClipToBounds = true };
        _pinButton = Ui.Link("固定", "lock", () => InspectorPinned = !InspectorPinned);
        _inspectorCard = Ui.Card("节点属性", _inspectorHost, tools: _pinButton);
        _inspectorCard.Width = 340;
        _inspectorCard.Visibility = Visibility.Collapsed;

        _middle.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _middle.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
        _middle.ColumnDefinitions.Add(new ColumnDefinition());
        _middle.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0) });
        _middle.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _middle.Children.Add(toolboxCard.At(0, 0));
        _middle.Children.Add(canvasCard.At(0, 2));
        _middle.Children.Add(_inspectorCard.At(0, 4));

        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(10) });
        RowDefinitions.Add(new RowDefinition());
        Children.Add(commandCard.At(0));
        Children.Add(_middle.At(2));

        _autoHide.Tick += (_, _) => AutoHideInspector();
        Toolbox.NodeTypeActivated += OnNodeTypeActivated;
        Designer.InteractionError += (_, message) => InteractionError?.Invoke(this, message);
        Designer.ActiveSessionChanged += (_, _) =>
        {
            if (_inspector is WorkflowNodeInspectorControl inspector) inspector.Session = Designer.ActiveSession ?? _session;
        };
        Designer.SizeChanged += (_, _) => QueueAutoFit();
        Loaded += (_, _) => QueueAutoFit();
        Unloaded += (_, _) => _autoHide.Stop();
        UpdateCommands();
    }

    /// <summary>画布。</summary>
    public WorkflowDesignerControl Designer { get; }

    /// <summary>工具箱。</summary>
    public WorkflowToolboxControl Toolbox { get; }

    /// <summary>画布诊断；结果画在画布上。</summary>
    public WorkflowCanvasDiagnostics Diagnostics { get; }

    /// <summary>画布交互或运行入口报错时发生。</summary>
    public event EventHandler<string>? InteractionError;

    /// <summary>运行以故障结束时发生（故障详情在运行日志里）。</summary>
    public event EventHandler<string>? RunFaulted;

    /// <summary>检查器卡的内容；为空时不显示检查器（节点窗口里的子画布）。</summary>
    public FrameworkElement? Inspector
    {
        get => _inspector;
        set
        {
            if (ReferenceEquals(_inspector, value)) return;
            _inspector = value;
            _inspectorHost.Content = value;
            if (value is WorkflowNodeInspectorControl inspector) inspector.Session = _session;
            _inspectorButton.Visibility = value is null ? Visibility.Collapsed : Visibility.Visible;
            _inspectorShown = value is not null && _inspectorPinned;
            PlaceInspector();
        }
    }

    /// <summary>检查器是否固定在画布右边（默认浮出、鼠标移开自动收起）。</summary>
    public bool InspectorPinned
    {
        get => _inspectorPinned;
        set
        {
            if (_inspectorPinned == value) return;
            _inspectorPinned = value;
            _inspectorShown = value && _inspector is not null;
            PlaceInspector();
        }
    }

    /// <summary>检查器当前是否可见。</summary>
    public bool InspectorVisible => _inspectorCard.Visibility == Visibility.Visible;

    /// <summary>浮出检查器。</summary>
    public void ShowInspector()
    {
        if (_inspector is null) return;
        _inspectorShown = true;
        _outsideTicks = 0;
        PlaceInspector();
    }

    /// <summary>路径后面的文档状态标记（例如“已修改”）；为空时不显示。</summary>
    public string? DocumentState
    {
        get => _state.Visibility == Visibility.Visible ? _state.Content as string : null;
        set
        {
            _state.Content = value;
            _state.Kind = StatusKind.Warning;
            _state.Visibility = string.IsNullOrEmpty(value) ? Visibility.Collapsed : Visibility.Visible;
        }
    }

    /// <summary>路径后面的一句提示（保存、发布结果等）；鼠标停留看全文。</summary>
    public string? StatusMessage
    {
        get => string.IsNullOrEmpty(_message.Text) ? null : _message.ToolTip as string;
        set
        {
            var text = value ?? string.Empty;
            _message.Text = text.Length > 60 ? text.Substring(0, 60) + "…" : text;
            _message.ToolTip = text.Length == 0 ? null : text;
        }
    }

    /// <summary>工具栏上的路径文字；为空时不显示。</summary>
    public string? BreadcrumbText
    {
        get => string.IsNullOrEmpty(_breadcrumb.Text) ? null : _breadcrumb.Text;
        set
        {
            _breadcrumb.Text = value ?? string.Empty;
            _breadcrumb.ToolTip = string.IsNullOrEmpty(value) ? null : value;
        }
    }

    /// <summary>命令卡左边、撤销前面的宿主条目（例如“文件”菜单、保存）。</summary>
    public void AddToolbarItem(UIElement item)
    {
        Guard.NotNull(item);
        _hostTools.Children.Add(item);
    }

    /// <summary>命令卡右边、“校验”前面的宿主按钮（例如“发布”）。</summary>
    public void AddCommand(UIElement command)
    {
        Guard.NotNull(command);
        _hostCommands.Children.Add(command);
    }

    /// <summary>画布会话；同时用于工具箱、诊断、检查器和公共数据。</summary>
    public WorkflowDesignerSession? Session
    {
        get => _session;
        set
        {
            if (ReferenceEquals(_session, value)) return;
            if (_session is not null) _session.Changed -= OnSessionChanged;
            _session = value;
            if (_session is not null) _session.Changed += OnSessionChanged;
            Designer.Session = value;
            Toolbox.Session = value;
            Diagnostics.Session = value;
            if (_inspector is WorkflowNodeInspectorControl inspector) inspector.Session = value;
            var oldPublicData = _publicDataModel;
            _publicDataModel = value is null ? null : new WorkflowPublicDataManifestModel(value);
            if (_publicDataPage is not null) _publicDataPage.Model = _publicDataModel;
            oldPublicData?.Dispose();
            _autoFitPending = value is not null;
            QueueAutoFit();
            UpdateCommands();
        }
    }

    /// <summary>运行命令；为空时运行按钮不可用。</summary>
    public IWorkflowCanvasRunCommands? RunCommands
    {
        get => _runCommands;
        set
        {
            if (ReferenceEquals(_runCommands, value)) return;
            if (_runCommands is not null) _runCommands.Changed -= OnRunCommandsChanged;
            _runCommands = value;
            if (_runCommands is not null) _runCommands.Changed += OnRunCommandsChanged;
            UpdateRuntimeCommands();
        }
    }

    /// <summary>运行前刷新诊断，再执行运行命令；故障时通知宿主。</summary>
    public async Task RunAsync()
    {
        if (RunCommands is not { } commands) return;
        Diagnostics.RefreshDiagnostics();
        if (!Diagnostics.CanRun)
        {
            InteractionError?.Invoke(this, "当前流程存在配置或编译错误，不能运行。");
            return;
        }
        try
        {
            var result = await commands.RunAsync();
            if (!result.Success && result.State == E_WorkflowExecutionState.Faulted)
                RunFaulted?.Invoke(this, $"流程运行失败：{result.Message}");
        }
        catch (Exception exception) when (exception is InvalidOperationException or ObjectDisposedException
                                          or NotSupportedException or WorkflowCompilationException)
        {
            InteractionError?.Invoke(this, exception.Message);
        }
    }

    /// <summary>打开公共数据窗口（非模态，不挡画布；已打开时切到前面）。</summary>
    public void ShowPublicData()
    {
        if (_publicDataWindow is { IsLoaded: true } open)
        {
            open.Activate();
            return;
        }
        var page = _publicDataPage = new WorkflowPublicDataPage { Model = _publicDataModel };
        page.UseActivated += (_, use) => RevealNode(use.PlanPath, use.NodeId, $"节点 {use.NodeId}");
        page.EditError += (_, message) => InteractionError?.Invoke(this, message);
        var window = _publicDataWindow = new WorkflowPublicDataWindow(this, page);
        window.Closed += (_, _) =>
        {
            if (!ReferenceEquals(_publicDataWindow, window)) return;
            _publicDataWindow = null;
            _publicDataPage = null;
        };
        window.Show();
    }

    /// <summary>重新读取运行命令的可用性和提示。</summary>
    public void RefreshRunCommands() => UpdateRuntimeCommands();

    /// <summary>让画布适合当前视口。</summary>
    public void FitToView()
    {
        if (Session is null || Designer.ActualWidth <= 0 || Designer.ActualHeight <= 0) return;
        Session.FitToView(Designer.ActualWidth, Designer.ActualHeight);
    }

    /// <summary>关闭公共数据窗口并释放诊断和公共数据模型（宿主关闭时调用）。</summary>
    public void Release()
    {
        Toolbox.NodeTypeActivated -= OnNodeTypeActivated;
        _autoHide.Stop();
        if (_session is not null) _session.Changed -= OnSessionChanged;
        if (_runCommands is not null) _runCommands.Changed -= OnRunCommandsChanged;
        _publicDataWindow?.Close();
        Diagnostics.Dispose();
        _publicDataModel?.Dispose();
        _publicDataModel = null;
    }

    private ContextMenu CreateAlignMenu()
    {
        var menu = new ContextMenu();
        void Add(string text, Action action) => menu.Items.Add(Ui.MenuItem(text, action, enabled: Session?.SelectedNodeIds.Count > 1));
        Add("左对齐", () => Session?.AlignSelectedNodes(WorkflowNodeAlignment.Left));
        Add("水平居中", () => Session?.AlignSelectedNodes(WorkflowNodeAlignment.HorizontalCenter));
        Add("右对齐", () => Session?.AlignSelectedNodes(WorkflowNodeAlignment.Right));
        menu.Items.Add(new Separator());
        Add("顶端对齐", () => Session?.AlignSelectedNodes(WorkflowNodeAlignment.Top));
        Add("垂直居中", () => Session?.AlignSelectedNodes(WorkflowNodeAlignment.VerticalCenter));
        Add("底端对齐", () => Session?.AlignSelectedNodes(WorkflowNodeAlignment.Bottom));
        menu.Items.Add(new Separator());
        Add("水平分布", () => Session?.DistributeSelectedNodes(WorkflowNodeDistribution.Horizontal));
        Add("垂直分布", () => Session?.DistributeSelectedNodes(WorkflowNodeDistribution.Vertical));
        return menu;
    }

    private void ToggleInspector()
    {
        if (InspectorVisible)
        {
            _inspectorPinned = false;
            _inspectorShown = false;
            PlaceInspector();
        }
        else ShowInspector();
    }

    // 固定：占右边一栏；浮出：盖在画布卡右侧（带阴影）。
    private void PlaceInspector()
    {
        var visible = _inspector is not null && _inspectorShown;
        _inspectorCard.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        if (visible && _inspectorPinned)
        {
            SetColumn(_inspectorCard, 4);
            _middle.ColumnDefinitions[3].Width = new GridLength(10);
            _inspectorCard.Effect = null;
            _inspectorCard.Margin = new Thickness(0);
        }
        else
        {
            SetColumn(_inspectorCard, 2);
            _middle.ColumnDefinitions[3].Width = new GridLength(0);
            _inspectorCard.HorizontalAlignment = HorizontalAlignment.Right;
            _inspectorCard.Margin = new Thickness(0, 6, 6, 6);
            _inspectorCard.Effect = new DropShadowEffect { BlurRadius = 16, ShadowDepth = 2, Opacity = 0.22, Color = Colors.Black };
            Panel.SetZIndex(_inspectorCard, 10);
        }
        _pinButton.Content = _inspectorPinned ? "取消固定" : "固定";
        if (visible) _inspectorButton.ClearValue(StyleProperty);
        else _inspectorButton.Styled("Modern.TextButton");
        _outsideTicks = 0;
        if (visible && !_inspectorPinned) _autoHide.Start();
        else _autoHide.Stop();
    }

    private void AutoHideInspector()
    {
        if (!InspectorVisible || _inspectorPinned)
        {
            _autoHide.Stop();
            return;
        }
        var inside = _inspectorCard.IsKeyboardFocusWithin || _inspectorCard.IsMouseOver || _inspectorButton.IsMouseOver
                     || Mouse.LeftButton == MouseButtonState.Pressed || Mouse.RightButton == MouseButtonState.Pressed
                     || _inspectorCard.ContextMenu?.IsOpen == true;
        _outsideTicks = inside ? 0 : _outsideTicks + 1;
        if (_outsideTicks < 2) return;
        _inspectorShown = false;
        PlaceInspector();
    }

    // 会话绑定可能早于布局；延迟到布局完成后适合画布，只消费一次，之后不重置用户视口。
    private void QueueAutoFit()
    {
        if (!_autoFitPending || _autoFitQueued || !IsLoaded) return;
        _autoFitQueued = true;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            _autoFitQueued = false;
            if (!_autoFitPending || Session is null || Designer.ActualWidth <= 0 || Designer.ActualHeight <= 0) return;
            _autoFitPending = false;
            FitToView();
        }), DispatcherPriority.Loaded);
    }

    private void OnNodeTypeActivated(object? sender, WorkflowToolboxItem item)
    {
        if (Session is null) return;
        var center = WorkflowDesignerGeometry.ScreenToCanvas(Session, Designer.ActualWidth / 2d, Designer.ActualHeight / 2d);
        Session.AddNode(item.NodeType, center.X - 90, center.Y - 30);
        Designer.Focus();
    }

    private void OnSessionChanged(object? sender, WorkflowDesignerChangedEventArgs e) => UpdateCommands();

    private void ShowDiagnostics()
    {
        var items = Diagnostics.Items;
        Designer.Diagnostics = items;
        var errors = items.Count(item => item.Severity == WorkflowValidationSeverity.Error);
        _validate.Content = items.Count == 0 ? "校验" : $"校验 · {items.Count}";
        _validate.ToolTip = items.Count == 0 ? "没有发现问题" : $"{errors} 个错误，{items.Count - errors} 个警告；问题标在画布节点上";
        _validate.Styled(errors > 0 ? "Modern.DangerButton" : "Modern.TextButton");
    }

    /// <summary>定位到画布路径下的节点；子画布里的节点选中本画布上包含它的最外层复合节点。</summary>
    private void RevealNode(string planPath, string? nodeId, string what)
    {
        if (_session is not { } session) return;
        var here = WorkflowNoticeLocation.Split(session.NoticePlanPath);
        var there = WorkflowNoticeLocation.Split(planPath);
        if (there.Count < here.Count || !there.Take(here.Count).SequenceEqual(here, StringComparer.Ordinal))
        {
            InteractionError?.Invoke(this, $"{what}，不在当前画布中。");
            return;
        }
        var target = there.Count > here.Count ? there[here.Count] : nodeId;
        if (target is null || !session.Document.Nodes.Any(node => node.Node.Id == target)) return;
        session.SelectedNodeId = target;
        Designer.Focus();
    }

    private void OnRunCommandsChanged(object? sender, EventArgs e)
    {
        if (Dispatcher.CheckAccess()) UpdateRuntimeCommands();
        else Dispatcher.BeginInvoke(new Action(UpdateRuntimeCommands));
    }

    private void UpdateCommands()
    {
        _undo.IsEnabled = Session?.CanUndo == true;
        _redo.IsEnabled = Session?.CanRedo == true;
        UpdateRuntimeCommands();
    }

    private void UpdateRuntimeCommands()
    {
        var commands = RunCommands;
        var state = commands?.State ?? E_WorkflowExecutionState.Idle;
        var active = state is E_WorkflowExecutionState.Running or E_WorkflowExecutionState.Paused;
        _run.Visibility = active ? Visibility.Collapsed : Visibility.Visible;
        _run.IsEnabled = commands?.CanRun == true;
        Modern.SetIcon(_run, "play");
        _run.Content = commands?.RunText ?? "调试运行";
        _run.ToolTip = string.IsNullOrWhiteSpace(commands?.RunToolTip) ? null : commands!.RunToolTip;
        ToolTipService.SetShowOnDisabled(_run, true);
        _pause.Visibility = state == E_WorkflowExecutionState.Running ? Visibility.Visible : Visibility.Collapsed;
        _resume.Visibility = state == E_WorkflowExecutionState.Paused ? Visibility.Visible : Visibility.Collapsed;
        _stop.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
    }
}
