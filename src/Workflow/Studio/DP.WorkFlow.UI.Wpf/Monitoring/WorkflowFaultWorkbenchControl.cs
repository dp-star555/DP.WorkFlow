using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using ModernUI.Wpf;

namespace DP.WorkFlow.UI.Wpf;

/// <summary>
/// 故障处理（运行页右栏，按窄栏竖排）：上面一条故障横幅和概况，中间是各流程停在哪里（画布 / 节点 @ 圈次 [分支]、能否就地恢复），
/// 下面是所选停点所在流程的去向；处理流程没处理完时在这里逐个流程选去向放行、重新运行处理流程或全部停止。
/// 顶部的“查看”可以切到最近结束的会话。
/// </summary>
/// <remarks>
/// 去向是否允许由停点判断，不允许的去向显示为灰色并写明原因。工作台不懂业务：设备是否安全、物料怎么处理由处理流程和业务系统负责。
/// </remarks>
public sealed class WorkflowFaultWorkbenchControl : UserControl
{
    private const string Current = "当前故障";
    private readonly ComboBox _view = new() { Margin = new Thickness(0, 0, 0, 10) };
    private readonly WorkflowBanner _banner = new();
    private readonly WorkflowFactList _facts = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, Margin = new Thickness(0, 8, 0, 0) };
    private readonly TextBlock _stopsTitle = Heading("停在哪里");
    private readonly WorkflowItemList _stops = new() { EmptyText = "没有停下的流程" };
    private readonly TextBlock _optionsTitle = Heading("去向");
    private readonly WorkflowItemList _options = new() { EmptyText = "先在上面选一个停点" };
    private readonly TextBlock _hint = Ui.Caption(wrap: true);
    private readonly Button _release;
    private readonly Button _rerun;
    private readonly Button _stopAll;
    private readonly StackPanel _actions = new();
    private readonly Dictionary<string, WorkflowResumeDirective> _choices = new(StringComparer.Ordinal);
    private Dictionary<Guid, (WorkflowFaultFlowView Flow, WorkflowStopPoint Stop)> _stopsBy = new();
    private IReadOnlyList<WorkflowFaultSession> _history = Array.Empty<WorkflowFaultSession>();
    private WorkflowFaultWorkbenchModel? _model;
    private WorkflowFaultSessionView? _shown;
    private string _signature = string.Empty;
    private bool _rebuilding;
    private bool _canOperate = true;

    /// <summary>初始化故障处理面板。</summary>
    public WorkflowFaultWorkbenchControl()
    {
        _view.Items.Add(Current);
        _view.SelectedIndex = 0;
        _view.SelectionChanged += (_, _) => { if (!_rebuilding) { _signature = string.Empty; RefreshView(); } };

        _release = Ui.Primary("按所选去向放行", "play", Release);
        _rerun = Ui.Button("重新运行处理流程", "refresh", Rerun);
        _stopAll = Ui.Button("全部停止", "stop", StopAll, "Modern.DangerButton");
        foreach (var button in new[] { _release, _rerun, _stopAll })
        {
            button.HorizontalAlignment = HorizontalAlignment.Stretch;
            button.Margin = new Thickness(0, 8, 0, 0);
            _actions.Children.Add(button);
        }
        _hint.Margin = new Thickness(0, 8, 0, 0);
        _actions.Children.Insert(0, _hint);

        _stops.MaxHeight = 156;
        var layout = new DockPanel { LastChildFill = true };
        layout.Children.Add(_view.Dock(Dock.Top));
        layout.Children.Add(_banner.Dock(Dock.Top));
        layout.Children.Add(_facts.Dock(Dock.Top));
        layout.Children.Add(_stopsTitle.Dock(Dock.Top));
        layout.Children.Add(_stops.Dock(Dock.Top));
        layout.Children.Add(_actions.Dock(Dock.Bottom));
        layout.Children.Add(_optionsTitle.Dock(Dock.Top));
        layout.Children.Add(_options);
        Content = layout;

        _stops.SelectionChanged += (_, _) => { if (!_rebuilding) ShowOptions(); };
        _options.SelectionChanged += (_, _) => ChooseOption();
        WorkflowRefreshClock.Subscribe(this, RefreshView);
        WorkflowWpfTheme.Changed += (_, _) => { _signature = string.Empty; RefreshView(); };
        Unloaded += (_, _) => { if (_model is not null) _model.Changed -= OnModelChanged; };
        Loaded += (_, _) =>
        {
            if (_model is not null) { _model.Changed -= OnModelChanged; _model.Changed += OnModelChanged; }
            _signature = string.Empty;
            RefreshView();
        };
        RefreshView();
    }

    /// <summary>获取或设置模型；面板不负责释放模型。</summary>
    public WorkflowFaultWorkbenchModel? Model
    {
        get => _model;
        set
        {
            if (ReferenceEquals(_model, value)) return;
            if (_model is not null) _model.Changed -= OnModelChanged;
            _model = value;
            if (_model is not null) _model.Changed += OnModelChanged;
            _choices.Clear();
            _signature = string.Empty;
            RefreshView();
        }
    }

    /// <summary>操作准入（宿主的鉴权和审计）；为空时直接执行。</summary>
    public IWorkflowOperationGate? Gate { get; set; }

    /// <summary>是否允许操作（放行、重新运行、全部停止）；宿主按权限设置。默认允许。</summary>
    public bool CanOperate
    {
        get => _canOperate;
        set
        {
            if (_canOperate == value) return;
            _canOperate = value;
            UpdateActions();
        }
    }

    /// <summary>当前是否有故障会话。</summary>
    public bool HasCurrentFault => _model?.GetCurrent() is not null;

    /// <summary>出现等待操作员选择的兜底询问时发生（界面线程），宿主可以据此切到这里。</summary>
    public event EventHandler? DecisionRequested;

    /// <summary>操作出错时发生（例如去向不被允许），由宿主显示。</summary>
    public event EventHandler<string>? ActionError;

    private void OnModelChanged(object? sender, EventArgs e) => Dispatcher.BeginInvoke(new Action(() =>
    {
        var wasWaiting = _shown?.Fallback is not null;
        _signature = string.Empty;
        RefreshView();
        if (!wasWaiting && _shown?.Fallback is not null) DecisionRequested?.Invoke(this, EventArgs.Empty);
    }));

    private void RefreshView()
    {
        RebuildViewChoices();
        var view = SelectedView();
        var signature = Signature(view);
        if (signature == _signature) return;
        _signature = signature;
        if (view?.Session.Id != _shown?.Session.Id) _choices.Clear();
        _shown = view;
        if (view is null)
        {
            _banner.Show(WorkflowTone.Success, _model is null ? "未接入流程管理" : "没有故障",
                _model is null ? string.Empty : "流程出故障或业务系统上报故障时，这里显示各流程停在哪里和可选的去向。");
            _facts.Show(Array.Empty<WorkflowFact>());
            _facts.Visibility = Visibility.Collapsed;
        }
        else
        {
            var session = view.Session;
            var fault = session.PrimaryFault;
            var tone = view.Fallback is not null ? WorkflowTone.Error : session.State == WorkflowFaultSessionState.Ended ? WorkflowTone.Neutral : WorkflowTone.Warning;
            _banner.Show(tone, view.StateText, fault.Message + (session.Faults.Count > 1 ? $"（另有 {session.Faults.Count - 1} 条上报）" : string.Empty));
            var facts = new List<WorkflowFact> { new("开始", session.StartedAt.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture)) };
            if (!string.IsNullOrEmpty(fault.Source)) facts.Add(new WorkflowFact("来源", fault.Source));
            if (fault.AlarmCode != 0) facts.Add(new WorkflowFact("报警", fault.AlarmCode.ToString(CultureInfo.InvariantCulture)));
            facts.Add(new WorkflowFact("故障条件", session.ConditionsCleared ? "已消除" : "未消除", Tone: session.ConditionsCleared ? WorkflowTone.Success : WorkflowTone.Warning));
            facts.Add(new WorkflowFact("受影响", string.Join("、", session.AffectedFlows)));
            if (view.Fallback is not null) facts.Add(new WorkflowFact("没处理完", view.Fallback.Failure, Tone: WorkflowTone.Error));
            else if (!string.IsNullOrEmpty(session.LastFailure)) facts.Add(new WorkflowFact("上次没处理完", session.LastFailure!));
            _facts.Show(facts);
            _facts.Visibility = Visibility.Visible;
        }
        RebuildStops(view);
        UpdateActions();
    }

    private void RebuildViewChoices()
    {
        var history = _model?.History ?? Array.Empty<WorkflowFaultSession>();
        if (history.Select(session => session.Id).SequenceEqual(_history.Select(session => session.Id))) return;
        var selectedId = HistorySession?.Id;
        _history = history.ToArray();
        _rebuilding = true;
        try
        {
            _view.Items.Clear();
            _view.Items.Add(Current);
            foreach (var session in _history)
                _view.Items.Add(session.StartedAt.ToLocalTime().ToString("MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + " " + session.PrimaryFault.Message);
            var index = selectedId is null ? -1 : _history.ToList().FindIndex(session => session.Id == selectedId);
            _view.SelectedIndex = index < 0 ? 0 : index + 1;
        }
        finally
        {
            _rebuilding = false;
        }
    }

    private WorkflowFaultSession? HistorySession => _view.SelectedIndex > 0 && _view.SelectedIndex - 1 < _history.Count ? _history[_view.SelectedIndex - 1] : null;

    private WorkflowFaultSessionView? SelectedView() =>
        _model is null ? null
        : HistorySession is { } session ? _model.Describe(session)
        : _model.GetCurrent();

    private static string Signature(WorkflowFaultSessionView? view) => view is null
        ? "-"
        : string.Join("|", view.Session.Id, view.Session.State, view.Session.Attempt, view.Fallback is null ? 0 : 1,
            view.Session.Faults.Count, view.Session.ConditionsCleared,
            string.Join(",", view.Flows.Select(flow => flow.FlowName + ":" + flow.StopPoints.Count + ":" + flow.Directive?.DisplayName)));

    private void RebuildStops(WorkflowFaultSessionView? view)
    {
        var stops = (view?.Flows ?? Array.Empty<WorkflowFaultFlowView>())
            .SelectMany(flow => flow.StopPoints.Select(stop => (Flow: flow, Stop: stop)))
            .ToArray();
        _stopsBy = stops.ToDictionary(item => item.Stop.Id, item => (item.Flow, item.Stop));
        var selected = _stops.SelectedKey;
        _rebuilding = true;
        try
        {
            _stops.Show(stops.Select(item => new WorkflowListItem(
                item.Stop.Id,
                $"{item.Flow.FlowName} · {item.Stop.NodeTitle}",
                item.Stop.Position + (item.Stop.CanRecoverInPlace ? " · 可就地恢复" : string.Empty)
                + (item.Stop.Rejection is null ? string.Empty : " · 上次去向被拒：" + item.Stop.Rejection),
                Badge: ReasonText(item.Stop.Reason),
                BadgeTone: item.Stop.Reason == WorkflowStopReason.Requested ? WorkflowTone.Neutral : WorkflowTone.Error,
                SubtitleTone: item.Stop.Rejection is null ? WorkflowTone.Neutral : WorkflowTone.Error)));
            // 默认选中第一个出故障的停点。
            if (selected is not Guid id || !_stopsBy.ContainsKey(id))
                _stops.SelectedKey = stops.Where(item => item.Stop.Reason != WorkflowStopReason.Requested).Select(item => (object?)item.Stop.Id).FirstOrDefault()
                                     ?? stops.Select(item => (object?)item.Stop.Id).FirstOrDefault();
        }
        finally
        {
            _rebuilding = false;
        }
        ShowOptions();
    }

    private (WorkflowFaultFlowView Flow, WorkflowStopPoint Stop)? SelectedFlowStop =>
        _stops.SelectedKey is Guid id && _stopsBy.TryGetValue(id, out var value) ? value : null;

    private void ShowOptions()
    {
        _rebuilding = true;
        try
        {
            if (SelectedFlowStop is not { } selection)
            {
                _optionsTitle.Text = "去向";
                _options.Show(Array.Empty<WorkflowListItem>());
                return;
            }
            var flow = selection.Flow;
            var deciding = _shown?.Fallback is not null;
            _optionsTitle.Text = deciding
                ? $"{flow.FlowName} 的去向" + (flow.NeedsDirective ? string.Empty : "（不选时照常继续）")
                : $"{flow.FlowName} 的去向：" + (flow.Directive?.DisplayName ?? "处理流程还没给");
            _options.EmptyText = deciding ? "这个停点没有可选的去向" : "去向由处理流程给出；没处理完时才在这里选。";
            _options.Show(flow.Options.Select((option, index) => new WorkflowListItem(index, option.Text,
                option.Allowed ? null : "不能选：" + option.Reason, Enabled: option.Allowed, SubtitleTone: WorkflowTone.Error)));
            var chosen = _choices.TryGetValue(flow.FlowName, out var picked) ? picked : deciding ? null : flow.Directive;
            var chosenIndex = chosen is null ? -1 : flow.Options.ToList().FindIndex(option => SameDirective(option.Directive, chosen));
            _options.SelectedKey = chosenIndex < 0 ? null : chosenIndex;
        }
        finally
        {
            _rebuilding = false;
        }
    }

    private void ChooseOption()
    {
        if (_rebuilding || _shown?.Fallback is null || SelectedFlowStop is not { } selection || _options.SelectedKey is not int index) return;
        var options = selection.Flow.Options;
        if (index < 0 || index >= options.Count || !options[index].Allowed) return;
        _choices[selection.Flow.FlowName] = options[index].Directive;
        UpdateActions();
    }

    private void UpdateActions()
    {
        var deciding = _shown?.Fallback is not null && HistorySession is null;
        _actions.Visibility = deciding ? Visibility.Visible : Visibility.Collapsed;
        _rerun.IsEnabled = _canOperate && _shown?.Fallback?.HasHandler == true;
        _stopAll.IsEnabled = _canOperate;
        var missing = deciding
            ? _shown!.Flows.Where(flow => flow.NeedsDirective && !_choices.ContainsKey(flow.FlowName)).Select(flow => flow.FlowName).ToArray()
            : Array.Empty<string>();
        _release.IsEnabled = _canOperate && deciding && missing.Length == 0;
        _hint.Text = missing.Length > 0 ? "还要给这些流程选去向：" + string.Join("、", missing) : "各流程的去向都选好了。";
        _hint.Fore(missing.Length > 0 ? ModernKeys.Warning : ModernKeys.TextMuted);
    }

    private void Release()
    {
        var choices = new Dictionary<string, WorkflowResumeDirective>(_choices, StringComparer.Ordinal);
        var detail = string.Join("；", choices.Select(pair => pair.Key + "：" + pair.Value.DisplayName));
        Gated(new WorkflowOperation(WorkflowOperationKind.ReleaseFault, "*", detail), () => _model?.Release(choices, ConfirmManualAsync));
    }

    private void Rerun()
    {
        if (WorkflowMessage.Confirm(this, "处理流程会从头再跑一遍。已经回退过的动作不会再回退；请确认现场可以重新处理。", "重新运行处理流程", "重新运行"))
            Gated(new WorkflowOperation(WorkflowOperationKind.RerunFaultHandler, "*"), () => _model?.RerunHandler());
    }

    private void StopAll()
    {
        if (WorkflowMessage.Confirm(this, "停止全部受影响的流程？", "全部停止", "全部停止", danger: true))
            Gated(new WorkflowOperation(WorkflowOperationKind.StopFaultedFlows, "*"), () => _model?.StopAll());
    }

    // 经过宿主的准入：拒绝或出错时显示消息；完成后刷新。
    private async void Gated(WorkflowOperation operation, Action action)
    {
        try
        {
            if (Gate is { } gate) await gate.RunAsync(operation, () => { action(); return Task.CompletedTask; });
            else action();
            _choices.Clear();
        }
        catch (Exception exception) when (Gate is not null ? exception is not OutOfMemoryException : exception is InvalidOperationException)
        {
            ActionError?.Invoke(this, exception.Message);
        }
        _signature = string.Empty;
        RefreshView();
    }

    /// <summary>回退到不支持回退的节点时，在界面线程上问操作员是否已人工处理好。</summary>
    private Task<bool> ConfirmManualAsync(WorkflowExecutionRecordEntry entry, CancellationToken cancellationToken)
    {
        var answer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var registration = cancellationToken.Register(() => answer.TrySetCanceled());
        _ = answer.Task.ContinueWith(_ => registration.Dispose(), TaskScheduler.Default);
        Dispatcher.BeginInvoke(new Action(() => answer.TrySetResult(WorkflowMessage.Confirm(this,
            $"[{entry.FlowName}] “{entry.NodeTitle}”（{entry.Position}）不支持回退。\n请人工处理好后点“确定”；点“取消”则停止回退，回到工作台重新选。",
            "回退再继续"))));
        return answer.Task;
    }

    private static TextBlock Heading(string text)
    {
        var heading = Ui.Bold(text);
        heading.Margin = new Thickness(0, 12, 0, 6);
        heading.TextTrimming = TextTrimming.CharacterEllipsis;
        return heading;
    }

    private static bool SameDirective(WorkflowResumeDirective left, WorkflowResumeDirective right) =>
        left.Kind == right.Kind && string.Equals(left.EntryKey, right.EntryKey, StringComparison.Ordinal);

    private static string ReasonText(WorkflowStopReason reason) => reason switch
    {
        WorkflowStopReason.Fault => "故障",
        WorkflowStopReason.Interrupted => "被中断",
        _ => "被要求停下"
    };
}

/// <summary>提示条（故障横幅等）：按色调的浅底、粗体标题、正文自动换行。</summary>
public sealed class WorkflowBanner : Border
{
    private readonly TextBlock _title = Ui.Bold();
    private readonly TextBlock _message = Ui.Text(wrap: true);
    private WorkflowTone _tone = (WorkflowTone)(-1);

    /// <summary>创建提示条。</summary>
    public WorkflowBanner()
    {
        Padding = new Thickness(12, 10, 12, 10);
        SetResourceReference(CornerRadiusProperty, ModernKeys.Radius);
        _title.TextTrimming = TextTrimming.CharacterEllipsis;
        _message.Margin = new Thickness(0, 2, 0, 0);
        Child = Ui.Column(0, _title, _message);
    }

    /// <summary>当前标题。</summary>
    public string Title => _title.Text;

    /// <summary>当前正文。</summary>
    public string Message => _message.Text;

    /// <summary>当前色调。</summary>
    public WorkflowTone Tone => _tone;

    /// <summary>换内容。</summary>
    /// <param name="tone">色调。</param>
    /// <param name="title">标题。</param>
    /// <param name="message">正文；为空时不显示正文。</param>
    public void Show(WorkflowTone tone, string title, string message)
    {
        _title.Text = title;
        _message.Text = message;
        _message.Visibility = string.IsNullOrEmpty(message) ? Visibility.Collapsed : Visibility.Visible;
        if (_tone == tone) return;
        _tone = tone;
        this.Back(WorkflowTones.Back(tone));
        var fore = tone == WorkflowTone.Neutral ? ModernKeys.Text : WorkflowTones.Fore(tone);
        _title.Fore(fore);
        _message.Fore(fore);
    }
}
