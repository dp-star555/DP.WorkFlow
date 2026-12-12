using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using DP.WorkFlow.Persistence.Json;
using ModernUI.Wpf;

namespace DP.WorkFlow.UI.Wpf;

/// <summary>
/// 运行页：左边流程列表（状态、提示、单独启停；给了流程库时还列出没加载的流程并带库操作，见 WorkflowRunPage.Library.cs），中间是所选流程的指标条和只读画布，
/// 右边“故障处理”只在有故障时出来；节点耗时是指标条上的小工具，点一下看当时的最新数据，不实时刷新。轨迹等明细看运行日志页。
/// </summary>
/// <remarks>
/// 画布挂在流程自己的运行宿主上，按界面节拍拉快照（<see cref="WorkflowStudioRuntimeBinding"/>），不拖慢执行线程。
/// 单独启动 / 停止和故障去向都经过 <see cref="Gate"/>（宿主的鉴权和审计）；整线启停由宿主的顶部按钮负责。
/// </remarks>
public sealed partial class WorkflowRunPage : WorkflowPage, IDisposable
{
    private readonly WorkflowRunCenter _center;
    private readonly WorkflowRunCenterOverviewModel _overview;
    private readonly WorkflowNodeCatalog _catalog;
    private readonly Func<WorkflowRunCenterFlow, WorkflowDocument?> _documentOf;
    private readonly WorkflowItemList _flows = new() { EmptyText = "还没有加载流程" };
    private readonly Card _flowsCard;
    private readonly WorkflowMetricStrip _figures = new() { Margin = new Thickness(0, 0, 0, 10) };
    private readonly Card _faultCard;
    private readonly ColumnDefinition _faultColumn = new() { Width = new GridLength(0) };
    private readonly Card _canvasCard;
    private readonly WorkflowStatusLine _status = new();
    private readonly EmptyState _noCanvas = new() { Icon = "flow", Visibility = Visibility.Collapsed };
    private readonly WorkflowRunStatistics _statistics = new();
    private readonly WorkflowFaultWorkbenchModel? _ownedWorkbench;
    private WorkflowTimingWindow? _timingWindow;
    private WorkflowRunCenterFlow? _flow;
    private WorkflowDesignerNavigator? _navigator;
    private WorkflowStudioRuntimeBinding? _binding;
    private IWorkflowOperationGate? _gate;
    private long _observedSequence = -1;
    private bool _hadFault;
    private bool _disposed;

    /// <summary>创建运行页。</summary>
    /// <param name="center">流程管理。</param>
    /// <param name="catalog">节点目录（画布用）。</param>
    /// <param name="documentOf">取流程的文档；为空或返回空时不显示画布。</param>
    /// <param name="workbench">故障处理模型；为空时新建一个，页面释放时一起释放。</param>
    /// <param name="library">流程库；给了时列表列出库里全部流程并带新建、导入、发布等库操作。</param>
    public WorkflowRunPage(WorkflowRunCenter center, WorkflowNodeCatalog catalog,
        Func<WorkflowRunCenterFlow, WorkflowDocument?>? documentOf = null, WorkflowFaultWorkbenchModel? workbench = null,
        WorkflowFlowLibrary? library = null)
    {
        _library = library;
        if (library is not null) Publisher = new WorkflowDraftPublisher(library);
        _center = center ?? throw new ArgumentNullException(nameof(center));
        _overview = new WorkflowRunCenterOverviewModel(_center);
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        _documentOf = documentOf ?? (_ => null);
        if (workbench is null) _ownedWorkbench = workbench = new WorkflowFaultWorkbenchModel(center);
        Canvas = new WorkflowDesignerControl { ReadOnly = true, AllowDrop = false };
        Workbench = new WorkflowFaultWorkbenchControl { Model = workbench };

        // 左：流程卡 | 中：指标条、画布卡 | 右：故障处理卡（有故障才出来）；最下状态行。卡片之间隔 10。
        var flowsBody = new DockPanel();
        _search.Margin = new Thickness(0, 0, 0, 8);
        flowsBody.Children.Add(_search.Dock(Dock.Top));
        flowsBody.Children.Add(_flows);
        _flowsCard = Section("流程", null, flowsBody);
        _search.TextChanged += (_, _) => RefreshFlows();
        _figures.AddTool(Ui.Link("节点耗时", "clock", ShowTimings).Tip("看当时各节点的耗时（不实时刷新）"));
        _figures.AddTool(Ui.Link("统计清零", "reset", () => { _statistics.Reset(); _observedSequence = -1; ShowFigures(); }));
        var canvasHost = new Grid();
        canvasHost.Children.Add(Canvas);
        canvasHost.Children.Add(_noCanvas);
        _canvasCard = Section("流程画布", "只读", canvasHost);
        _canvasCard.Padding = new Thickness(0);
        var column = new DockPanel();
        if (library is not null)
        {
            BuildLibraryParts();
            column.Children.Add(_libraryBar.Dock(Dock.Top));
        }
        column.Children.Add(_figures.Dock(Dock.Top));
        column.Children.Add(_canvasCard);
        _faultCard = Section("故障处理", null, Workbench);
        _faultCard.Visibility = Visibility.Collapsed;

        var middle = Ui.Grid("260,*,auto");
        middle.ColumnDefinitions[2] = _faultColumn;
        _flowsCard.Margin = new Thickness(0, 0, 10, 0);
        _faultCard.Margin = new Thickness(10, 0, 0, 0);
        middle.Children.Add(_flowsCard.At(0, 0));
        middle.Children.Add(column.At(0, 1));
        middle.Children.Add(_faultCard.At(0, 2));

        var root = new DockPanel();
        root.Children.Add(_status.Dock(Dock.Bottom));
        root.Children.Add(middle);
        Content = root;

        _flows.SelectionChanged += (_, _) => Select();
        _flows.ActionClicked += (_, item) => StartOrStop((string)item.Key);
        Workbench.ActionError += (_, message) => ShowMessage(message);
        Workbench.DecisionRequested += (_, _) => ShowFaultCard(true);
        // 统计和数字跟统一刷新时钟走：每帧看一眼画布会话上的最新快照，序号变了才计数。
        WorkflowRefreshClock.Subscribe(this, OnFrame);
        Canvas.SizeChanged += (_, e) => { if (e.PreviousSize.Width <= 0 && e.NewSize.Width > 0) BeginFit(); };
        if (library is not null) ReloadLibrary();
        else RefreshFlows();
    }

    /// <summary>只读画布。</summary>
    public WorkflowDesignerControl Canvas { get; }

    /// <summary>右栏的故障处理（有故障时才显示）。</summary>
    public WorkflowFaultWorkbenchControl Workbench { get; }

    /// <summary>当前统计。</summary>
    public WorkflowRunStatistics Statistics => _statistics;

    /// <summary>当前看的流程名；没有时为空。</summary>
    public string? FlowName => _flow?.Name;

    /// <summary>故障处理卡是否显示。</summary>
    public bool FaultPanelVisible => _faultCard.Visibility == Visibility.Visible;

    /// <summary>
    /// 操作准入（宿主的鉴权和审计），同时交给故障处理；为空时直接执行。单独启动只等命令发出，不等流程跑完。
    /// </summary>
    public IWorkflowOperationGate? Gate
    {
        get => _gate;
        set
        {
            _gate = value;
            Workbench.Gate = value;
        }
    }

    /// <summary>选中流程在列表里的名字（库里的名字，或只在运行中心里的流程名）；没选时为空。宿主重建页面时用它恢复选中。</summary>
    public string? SelectedName => _flows.SelectedKey is string key && _items.TryGetValue(key, out var item) ? item.Title : null;

    /// <summary>切到指定流程。</summary>
    /// <param name="name">运行中心里的流程名，或流程库里的名字。</param>
    /// <returns>找到时返回 true。</returns>
    public bool ShowFlow(string name)
    {
        RefreshFlows();
        if ((_items.Values.FirstOrDefault(item => item.RunName == name) ?? _items.Values.FirstOrDefault(item => item.Title == name)) is not { } item) return false;
        _flows.SelectedKey = item.Key;
        return true;
    }

    /// <inheritdoc />
    public override void ShowMessage(string message)
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(new Action(() => ShowMessage(message))); return; }
        _status.Message = message;
    }

    /// <summary>解绑画布、关掉节点耗时窗口，释放自己建的故障处理模型。</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Unbind();
        _timingWindow?.Close();
        _ownedWorkbench?.Dispose();
    }

    /// <inheritdoc />
    protected override void OnRefresh(bool canOperate, bool force)
    {
        if (_disposed) return;
        Workbench.CanOperate = canOperate;
        // 切到本页（强制刷新）时重新列流程目录；每秒刷新只对运行状态。
        if (force && _library is not null) ReloadLibrary();
        else RefreshFlows();
        ShowFigures();
    }

    private void RefreshFlows()
    {
        var rows = _overview.GetRows();
        var items = MergeFlows(rows);
        _items = items.ToDictionary(item => item.Key, StringComparer.Ordinal);
        _flows.Show(items.Select(ToListItem));
        var faults = rows.Count(row => row.InFault || row.State == E_WorkflowExecutionState.Faulted);
        var count = items.Count;
        _flowsCard.Subtitle = count == 0 ? null : faults > 0 ? $"{count} 个 · {faults} 个故障" : $"{count} 个";
        if (_flows.SelectedKey is null && items.Count > 0)
            _flows.SelectedKey = (items.FirstOrDefault(item => item.Row is { InFault: true })
                ?? items.FirstOrDefault(item => item.Row is not null) ?? items[0]).Key;
        // 列表重排后选中项还在时不触发选择变化：这里按最新的行对一次画布和库操作。
        Select();

        // 出故障时右边出来故障处理，处理完收起，画布变宽。
        var hasFault = Workbench.HasCurrentFault;
        if (hasFault != _hadFault) ShowFaultCard(hasFault);
        _hadFault = hasFault;
    }

    private void ShowFaultCard(bool visible)
    {
        if (FaultPanelVisible == visible) return;
        _faultCard.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        _faultColumn.Width = visible ? new GridLength(330) : new GridLength(0);
        BeginFit();
    }

    // 节点耗时：打开时取一次当时的数据，要看最新的点“刷新”；不跟着运行实时刷新。
    private void ShowTimings()
    {
        if (_timingWindow is null)
        {
            _timingWindow = new WorkflowTimingWindow(TimingFacts) { Owner = Ui.WindowOf(this) };
            _timingWindow.Closed += (_, _) => _timingWindow = null;
            _timingWindow.Show();
        }
        else
        {
            _timingWindow.Activate();
        }
        _timingWindow.Reload();
    }

    private (string Title, IReadOnlyList<WorkflowFact> Facts) TimingFacts()
    {
        var interval = _binding?.FrameIntervalMilliseconds ?? WorkflowUiRefresh.FrameIntervalMilliseconds;
        var s = _statistics;
        var snapshot = _navigator?.RootSession.RuntimeSnapshot;
        var facts = new List<WorkflowFact> { WorkflowFact.Group("本次节点耗时") };
        var timings = snapshot?.Nodes.Values
            .Where(node => node.ExecutionCount > 0)
            .OrderByDescending(node => node.Elapsed)
            .ToArray() ?? Array.Empty<WorkflowNodeRuntimeInfo>();
        for (var index = 0; index < timings.Length; index++)
            facts.Add(new WorkflowFact(NodeTitle(timings[index].NodeId), WorkflowDesignerInteraction.FormatElapsed(timings[index].Elapsed), Strong: index == 0));
        if (timings.Length == 0) facts.Add(new WorkflowFact(_flow is null ? "未选择流程" : "还没有节点执行"));
        facts.Add(WorkflowFact.Group("界面同步", s.DisplayLatency is null ? string.Empty : "正常"));
        facts.Add(new WorkflowFact("拉取周期", $"{interval} ms"));
        facts.Add(new WorkflowFact("最新快照", s.LastSequence < 0 ? "—" : "#" + s.LastSequence.ToString(CultureInfo.InvariantCulture)));
        facts.Add(new WorkflowFact("显示延迟", s.DisplayLatency is { } latency ? Milliseconds(latency) : "—"));
        facts.Add(new WorkflowFact("执行线程等界面", "从不"));
        var title = _flow is null ? "节点耗时" : $"节点耗时 · {_flow.Name} · {DateTime.Now:HH:mm:ss}";
        return (title, facts);
    }

    private static WorkflowTone StateTone(WorkflowRunCenterFlowRow row) =>
        row.InFault || row.State == E_WorkflowExecutionState.Faulted ? WorkflowTone.Error
        : row.State == E_WorkflowExecutionState.Running ? WorkflowTone.Success
        : row.State == E_WorkflowExecutionState.Paused ? WorkflowTone.Warning
        : WorkflowTone.Neutral;

    private async void StartOrStop(string key)
    {
        if (!_items.TryGetValue(key, out var item) || item.RunName is not { } name) return;
        if (!CanOperate || _center.GetFlow(name) is not { } flow) return;
        var active = flow.State is E_WorkflowExecutionState.Running or E_WorkflowExecutionState.Paused;
        // 单独停止前确认，免得误点停掉正在跑的流程。
        if (active && !WorkflowMessage.Confirm(this, $"确定停止流程“{name}”？", "停止流程", "停止", danger: true)) return;
        try
        {
            await (Gate ?? WorkflowOperationGates.Direct).RunAsync(new WorkflowOperation(active ? WorkflowOperationKind.StopFlow : WorkflowOperationKind.StartFlow, name),
                () =>
                {
                    if (active) return _overview.Stop(name);
                    _ = Observe(name, _overview.Start(name));
                    return Task.CompletedTask;
                });
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            ShowMessage(exception.Message);
        }
        if (!_disposed) RefreshFlows();
    }

    private async Task Observe(string name, Task<WorkflowRunResult> run)
    {
        try
        {
            var result = await run.ConfigureAwait(false);
            if (!result.Success) ShowMessage($"{name}：{result.Message}");
        }
        catch (Exception exception) when (exception is InvalidOperationException or OperationCanceledException or WorkflowCompilationException)
        {
            ShowMessage($"{name}：{exception.Message}");
        }
    }

    private void Select()
    {
        var item = _flows.SelectedKey is string key && _items.TryGetValue(key, out var found) ? found : null;
        Bind(item?.RunName);
        UpdateLibraryCommands();
    }

    private void Bind(string? name)
    {
        var flow = name is null ? null : _center.GetFlow(name);
        if (flow is null)
        {
            // 没选流程，或选的是库里没加载到运行的流程：不画画布，说明原因。
            if (_flow is not null) Unbind();
            _statistics.Reset();
            _statistics.LoopNodeIds = Array.Empty<string>();
            _observedSequence = -1;
            var entry = SelectedEntry;
            _noCanvas.Title = entry is null ? null : entry.IsDeleted ? "流程已删除，可在“更多 → 历史版本”里恢复。" : "没有加载到运行，发布后加载。";
            Canvas.Session = null;
            Canvas.Visibility = Visibility.Collapsed;
            _noCanvas.Visibility = entry is null ? Visibility.Collapsed : Visibility.Visible;
            ShowFigures();
            return;
        }
        if (ReferenceEquals(flow, _flow)) return;
        Unbind();
        _flow = flow;
        _statistics.Reset();
        _statistics.LoopNodeIds = Array.Empty<string>();
        _observedSequence = -1;
        WorkflowDocument? document = null;
        try { document = _documentOf(flow); }
        catch (Exception exception) when (exception is System.IO.IOException or UnauthorizedAccessException or InvalidOperationException or System.Text.Json.JsonException)
        {
            ShowMessage($"读不出流程 {flow.Name} 的文档：{exception.Message}");
        }
        if (document is not null && !string.IsNullOrWhiteSpace(document.EntryNodeId))
        {
            _statistics.LoopNodeIds = document.Nodes.Where(item => item.Node is IWorkflowLoopNode).Select(item => item.Node.Id).ToArray();
            _navigator = new WorkflowDesignerNavigator(document, _catalog);
            _binding = new WorkflowStudioRuntimeBinding(flow.Host, _navigator);
            Canvas.Session = _navigator.CurrentSession;
            Canvas.Visibility = Visibility.Visible;
            _noCanvas.Visibility = Visibility.Collapsed;
            BeginFit();
        }
        else
        {
            Canvas.Session = null;
            Canvas.Visibility = Visibility.Collapsed;
            _noCanvas.Title = "取不到这个流程的文档，不显示画布。";
            _noCanvas.Visibility = Visibility.Visible;
        }
        ShowFigures();
    }

    private void Unbind()
    {
        Canvas.Session = null;
        _binding?.Dispose();
        _binding = null;
        _navigator = null;
        _flow = null;
    }

    private void BeginFit() => Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
    {
        if (Canvas.Session is { } session && Canvas.ActualWidth > 0 && Canvas.ActualHeight > 0)
            session.FitToView(Canvas.ActualWidth, Canvas.ActualHeight);
    }));

    private void OnFrame()
    {
        if (_navigator?.RootSession.RuntimeSnapshot is { } snapshot && snapshot.Sequence != _observedSequence)
        {
            _statistics.Observe(snapshot, DateTimeOffset.UtcNow);
            _observedSequence = snapshot.Sequence;
        }
        ShowFigures();
    }

    private void ShowFigures()
    {
        var interval = _binding?.FrameIntervalMilliseconds ?? WorkflowUiRefresh.FrameIntervalMilliseconds;
        var note = $"每 {interval} ms 刷新";
        if (_flow is null)
        {
            if (SelectedEntry is { } entry)
                _figures.Show(entry.Name, entry.IsDeleted ? "已删除" : entry.IsPublished ? "未加载" : "未发布", Array.Empty<WorkflowMetric>(), note);
            else
                _figures.Show(_items.Count == 0 ? "没有流程" : "未选择流程", string.Empty, Array.Empty<WorkflowMetric>(), note);
            _status.Summary = string.Empty;
            return;
        }
        var row = _overview.GetRows().FirstOrDefault(item => string.Equals(item.Name, _flow.Name, StringComparison.Ordinal));
        var stateText = row?.StateText ?? _flow.State.ToString();
        var s = _statistics;
        var subtitle = stateText + (row is { RecoveryRound: > 0 } ? $" · 恢复 {row.RecoveryRound} 轮" : string.Empty);
        _figures.Show(_flow.Name, subtitle, new[]
        {
            new WorkflowMetric(s.Runs.ToString("N0", CultureInfo.InvariantCulture), "运行次数"),
            new WorkflowMetric(s.AverageCycle is { } average ? Milliseconds(average) : "—", $"平均节拍（近 {Math.Max(1, s.CycleSamples)} 次）"),
            new WorkflowMetric(s.LastCycle is { } last ? Milliseconds(last) : "—", "最近一圈"),
            new WorkflowMetric(s.Laps.ToString("N0", CultureInfo.InvariantCulture), "圈数"),
            new WorkflowMetric(s.Failed.ToString("N0", CultureInfo.InvariantCulture), "出错", s.Failed > 0 ? WorkflowTone.Error : WorkflowTone.Neutral)
        }, note);
        _canvasCard.Subtitle = _navigator?.RootSession.RuntimeSnapshot is { } snapshot ? $"只读 · 快照 #{snapshot.Sequence}" : "只读";
        _status.Summary = $"{_flow.Name} · {stateText} · 成功 {s.Succeeded} · 出错 {s.Failed} · 取消 {s.Canceled}";
    }

    private string NodeTitle(string nodeId)
    {
        var node = _navigator?.RootSession.Document.Nodes.FirstOrDefault(item => item.Node.Id == nodeId)?.Node;
        return node is null || string.IsNullOrWhiteSpace(node.Title) ? nodeId : node.Title;
    }

    private static string Milliseconds(TimeSpan value) =>
        value.TotalSeconds >= 10 ? value.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture) + " s"
        : value.TotalMilliseconds.ToString("0", CultureInfo.InvariantCulture) + " ms";
}

/// <summary>节点耗时小窗：不实时刷新，点“刷新”取当时最新的数据。</summary>
internal sealed class WorkflowTimingWindow : ModernWindow
{
    private readonly Func<(string Title, IReadOnlyList<WorkflowFact> Facts)> _read;
    private readonly WorkflowFactList _facts = new() { Margin = new Thickness(16, 12, 16, 8) };

    public WorkflowTimingWindow(Func<(string Title, IReadOnlyList<WorkflowFact> Facts)> read)
    {
        _read = read;
        Title = "节点耗时";
        Width = 380;
        Height = 520;
        MinWidth = 300;
        MinHeight = 300;
        ShowInTaskbar = false;
        ShowMinimize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Content = _facts;
        var footer = Ui.Row(8, Ui.Primary("刷新", "refresh", Reload), Ui.Button("关闭", null, Close));
        footer.HorizontalAlignment = HorizontalAlignment.Right;
        footer.Margin = new Thickness(16, 10, 16, 12);
        Footer = footer;
    }

    /// <summary>取一次最新的数据。</summary>
    public void Reload()
    {
        var (title, facts) = _read();
        Title = title;
        _facts.Show(facts);
    }
}
