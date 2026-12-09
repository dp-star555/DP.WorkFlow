using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ModernUI.Wpf;

namespace DP.WorkFlow.UI.Wpf;

/// <summary>
/// 运行日志页（只看）：选流程和某一次运行（或“全部流程”：各流程同一次序的运行排在一起，默认最近一次，也能选倒数第几次），把运行按子流程、循环圈、并行分支折叠成树。
/// 成功结束的层自动收起，连续成功的圈合并成“第 a–b 圈”，只展开最近一次失败所在的层和正在运行的那一圈（更早的失败收起，行首红标）；
/// 右边是选中记录的详情（位置、节点、结果、时间、令牌、消息和数据）。
/// </summary>
/// <remarks>
/// 数据来自 <see cref="WorkflowRunLogBook"/>（挂在流程管理的出口上，每个流程保留最近若干次运行，只在内存里）。
/// 日志本设了存储（<see cref="WorkflowRunLogBook.Store"/>）时工具条上有“历史”：查存下来的更早的运行，读回来按同一套规则重建，显示和实时的一样。
/// 表格是虚拟化列表，只按差异替换行，滚动位置和选中不会因刷新跳走。
/// </remarks>
public sealed class WorkflowRunLogPage : WorkflowPage
{
    private const string AllFlows = "全部流程";
    private readonly WorkflowRunLogBook _book;
    private readonly WorkflowRunLogView _view = new() { ControlOnly = true };
    private readonly ComboBox _flowPicker = new() { Width = 160 };
    private readonly ComboBox _runPicker = new() { Width = 280 };
    private readonly ComboBox _filter = new() { Width = 140 };
    private readonly CheckBox _controlOnly = new() { Content = "只看控制步骤", IsChecked = true, VerticalAlignment = VerticalAlignment.Center };
    private readonly CheckBox _follow = Ui.Switch("跟随最新");
    private readonly TextBox _search = Ui.Search("搜索节点、消息或数据", 220);
    private readonly Button _historyButton;
    private readonly Button _backButton;
    private readonly ListBox _table = new() { BorderThickness = new Thickness(0), HorizontalContentAlignment = HorizontalAlignment.Stretch };
    private readonly ObservableCollection<WorkflowRunLogLine> _rows = new();
    private readonly WorkflowFactList _details = new();
    private readonly Card _tableCard;
    private readonly Card _detailsCard;
    private readonly WorkflowStatusLine _status = new();
    private (WorkflowRunLogHistoryEntry Entry, WorkflowRunLog Log)? _historyRun;
    private string _detailsText = string.Empty;
    private IReadOnlyList<WorkflowRunLogSummary> _runs = Array.Empty<WorkflowRunLogSummary>();
    private string _flowsSignature = string.Empty;
    private string? _flow;
    private int _runIndex = -1;
    private long _seenVersion = -1;
    private bool _running;
    private bool _all;
    private bool _pending;
    private bool _updating;

    /// <summary>创建运行日志页。</summary>
    /// <param name="book">运行日志本。</param>
    public WorkflowRunLogPage(WorkflowRunLogBook book)
    {
        _book = book ?? throw new ArgumentNullException(nameof(book));
        foreach (var text in new[] { "全部", "失败与故障", "提示" }) _filter.Items.Add(text);
        _filter.SelectedIndex = 0;
        _follow.IsChecked = true;
        _historyButton = Ui.Link("历史", "search", async () => await OpenHistoryAsync());
        _historyButton.Visibility = Visibility.Collapsed;
        _backButton = Ui.Primary("回到当前", "undo", LeaveHistory);
        _backButton.Visibility = Visibility.Collapsed;

        // 工具条：流程、运行、结果、只看控制步骤、搜索；右边“跟随最新”。
        var bar = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        bar.Children.Add(Ui.Row(12, _historyButton, _backButton, _follow).Dock(Dock.Right));
        bar.Children.Add(Ui.Row(10, _flowPicker, _runPicker, _filter, _controlOnly, _search));

        // 表格：表头 + 虚拟化的行（每行一个自绘的 RunLogRow）。
        _table.ItemsSource = _rows;
        VirtualizingPanel.SetIsVirtualizing(_table, true);
        VirtualizingPanel.SetVirtualizationMode(_table, VirtualizationMode.Recycling);
        ScrollViewer.SetHorizontalScrollBarVisibility(_table, ScrollBarVisibility.Disabled);
        var row = new FrameworkElementFactory(typeof(RunLogRow));
        row.SetBinding(RunLogRow.LineProperty, new Binding());
        _table.ItemTemplate = new DataTemplate { VisualTree = row };
        var itemStyle = new Style(typeof(ListBoxItem), (Style?)TryFindResource(typeof(ListBoxItem)));
        itemStyle.Setters.Add(new Setter(PaddingProperty, new Thickness(0)));
        itemStyle.Setters.Add(new Setter(MinHeightProperty, 0d));
        _table.ItemContainerStyle = itemStyle;
        _table.PreviewMouseLeftButtonDown += OnTablePreviewMouseDown;
        _table.MouseDoubleClick += (_, e) => { if (RowAt(e.OriginalSource as DependencyObject) is { } line) Toggle(line); };
        _table.PreviewKeyDown += OnTableKeyDown;
        _table.SelectionChanged += (_, _) => { if (!_updating) ShowDetails(); };
        _table.PreviewMouseWheel += (_, e) => { if (e.Delta > 0 && _follow.IsChecked == true) _follow.IsChecked = false; };

        var header = Ui.Grid($"*,{RunLogRow.TimeWidth},{RunLogRow.StateWidth},{RunLogRow.ElapsedWidth}");
        header.Margin = new Thickness(0, 0, 0, 0);
        header.Children.Add(HeaderText("位置 · 节点 · 消息", TextAlignment.Left).At(0, 0));
        header.Children.Add(HeaderText("时间", TextAlignment.Left).At(0, 1));
        header.Children.Add(HeaderText("结果", TextAlignment.Left).At(0, 2));
        header.Children.Add(HeaderText("耗时", TextAlignment.Right).At(0, 3));
        var headerBorder = new Border { Child = header, BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(0, 6, 18, 6) };
        headerBorder.SetResourceReference(Border.BorderBrushProperty, ModernKeys.Line);
        var tableBody = new DockPanel();
        tableBody.Children.Add(headerBorder.Dock(Dock.Top));
        tableBody.Children.Add(_table);

        _tableCard = Ui.Card("运行记录", tableBody, tools: Ui.Row(4,
            Ui.Link("自动折叠", null, () => { _view.ResetFolding(); Rebuild(true); }).Tip("恢复自动折叠：成功的层收起，只展开失败和正在运行的"),
            Ui.Link("全部展开", null, () => { _view.Overrides.Clear(); _view.ExpandAll = true; Rebuild(true); })
                .Tip("展开全部层级；手动展开或收起后不再自动改动，点“自动折叠”恢复。")),
            padding: new Thickness(0, 0, 0, 4));
        _detailsCard = Section("选中的记录", null, _details, Ui.Link("复制", "copy", CopyDetails));
        _detailsCard.Margin = new Thickness(10, 0, 0, 0);
        var middle = Ui.Grid("*,380");
        middle.Children.Add(_tableCard.At(0, 0));
        middle.Children.Add(_detailsCard.At(0, 1));

        var root = new DockPanel();
        root.Children.Add(bar.Dock(Dock.Top));
        root.Children.Add(_status.Dock(Dock.Bottom));
        root.Children.Add(middle);
        Content = root;

        _flowPicker.SelectionChanged += (_, _) => { if (!_updating) SelectFlow(_flowPicker.SelectedItem as string); };
        _runPicker.SelectionChanged += (_, _) =>
        {
            if (_updating || (_flow is null && !_all)) return;
            _runIndex = _runPicker.SelectedIndex;
            _follow.IsChecked = _runIndex == _runPicker.Items.Count - 1;
            _view.ResetFolding();
            Rebuild(true);
        };
        _filter.SelectionChanged += (_, _) =>
        {
            // 刷新时改选项文字（带上条数）会让下拉重新选中一次；这时不能再重建。
            if (_updating) return;
            _view.Filter = _filter.SelectedIndex switch { 1 => WorkflowRunLogFilter.Failures, 2 => WorkflowRunLogFilter.Notices, _ => WorkflowRunLogFilter.All };
            Rebuild(true);
        };
        _controlOnly.Click += (_, _) => { _view.ControlOnly = _controlOnly.IsChecked == true; Rebuild(true); };
        _search.TextChanged += (_, _) => { _view.Search = _search.Text; Rebuild(true); };
        _follow.Checked += (_, _) => { if (!_updating) { _runIndex = -1; Rebuild(true); } };
        WorkflowWpfTheme.Changed += (_, _) => _table.Items.Refresh();
        ShowDetails();
    }

    /// <summary>运行日志本。</summary>
    public WorkflowRunLogBook Book => _book;

    /// <summary>正在看的历史运行；看当前记录时为空。</summary>
    public WorkflowRunLogHistoryEntry? HistoryEntry => _historyRun?.Entry;

    /// <summary>当前看的流程名；“全部流程”时为空。</summary>
    public string? FlowName => _flow;

    /// <summary>当前显示的行（快照）。</summary>
    public IReadOnlyList<WorkflowRunLogLine> Lines => _rows.ToArray();

    /// <summary>读一次历史运行并显示（和实时记录同一套规则重建）。</summary>
    /// <param name="entry">历史里的一次运行。</param>
    public async Task ShowHistoryAsync(WorkflowRunLogHistoryEntry entry)
    {
        if (_book.Store is not { } store) throw new InvalidOperationException("Run log has no store.");
        Guard.NotNull(entry);
        ShowMessage("正在读取历史运行……");
        var lines = await store.ReadAsync(entry).ConfigureAwait(true);
        _historyRun = (entry, _book.Replay(entry.FlowName, lines));
        _view.ResetFolding();
        SetHistoryMode(true);
        Rebuild(true);
        ShowMessage(string.Empty);
    }

    /// <summary>切到指定流程（看它最近一次运行）。</summary>
    /// <param name="name">流程名。</param>
    /// <returns>有这个流程的记录时返回 true。</returns>
    public bool ShowFlow(string name)
    {
        RefreshFlows();
        var index = _flowPicker.Items.IndexOf(name);
        if (index < 0) return false;
        _flowPicker.SelectedIndex = index;
        return true;
    }

    /// <inheritdoc />
    public override void ShowMessage(string message)
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(new Action(() => ShowMessage(message))); return; }
        _status.Message = message;
    }

    /// <inheritdoc />
    protected override void OnRefresh(bool canOperate, bool force)
    {
        RefreshFlows();
        Rebuild(force);
    }

    private async Task OpenHistoryAsync()
    {
        if (_book.Store is not { } store) return;
        var window = new WorkflowRunLogHistoryWindow(store, _book.Flows, _flow) { Owner = Ui.WindowOf(this) };
        if (window.ShowDialog() != true || window.Result is not { } entry) return;
        try
        {
            await ShowHistoryAsync(entry);
        }
        catch (Exception exception) when (exception is System.IO.IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            ShowMessage("读取历史运行失败：" + exception.Message);
        }
    }

    private void LeaveHistory()
    {
        if (_historyRun is null) return;
        _historyRun = null;
        _view.ResetFolding();
        SetHistoryMode(false);
        Rebuild(true);
    }

    // 看历史时流程、运行、跟随最新都不能动；“回到当前”回到之前看的流程。
    private void SetHistoryMode(bool history)
    {
        _flowPicker.IsEnabled = _runPicker.IsEnabled = _follow.IsEnabled = !history;
        _backButton.Visibility = history ? Visibility.Visible : Visibility.Collapsed;
        _updating = true;
        try { _follow.IsChecked = !history; }
        finally { _updating = false; }
    }

    private void RefreshFlows()
    {
        var names = _book.Flows;
        var signature = string.Join("|", names);
        if (signature == _flowsSignature) return;
        _flowsSignature = signature;
        var selected = _flow;
        _updating = true;
        try
        {
            _flowPicker.Items.Clear();
            if (names.Count > 1) _flowPicker.Items.Add(AllFlows);
            foreach (var name in names) _flowPicker.Items.Add(name);
            // 默认看全部流程；之前选了某个流程就留在它上面。
            var index = selected is null ? -1 : _flowPicker.Items.IndexOf(selected);
            if (index < 0 && names.Count > 0) index = 0;
            _flowPicker.SelectedIndex = index;
        }
        finally
        {
            _updating = false;
        }
        SelectFlow(_flowPicker.SelectedItem as string);
    }

    private void SelectFlow(string? name)
    {
        if (name == AllFlows) name = null;
        var all = name is null && _flowPicker.SelectedItem as string == AllFlows;
        if (name == _flow && (name is not null || all == _all)) return;
        _flow = name;
        _all = all;
        _runIndex = -1;
        _updating = true;
        try { _follow.IsChecked = true; }
        finally { _updating = false; }
        _view.ResetFolding();
        Rebuild(true);
    }

    private bool Following => _follow.IsChecked == true;

    private void Rebuild(bool force)
    {
        _historyButton.Visibility = _book.Store is null ? Visibility.Collapsed : Visibility.Visible;
        var version = _book.Version;
        if (!force)
        {
            // 看历史时内容不会变，新的运行等“回到当前”再看。
            if (_historyRun is not null || (version == _seenVersion && !_running)) return;
            // 不跟随最新时界面不动（看的东西不会被刷走）；只提示有新记录。
            if (!Following)
            {
                if (!_pending && version != _seenVersion) ShowMessage("有新的运行记录；打开“跟随最新”后刷新");
                _pending |= version != _seenVersion;
                return;
            }
        }
        _seenVersion = version;
        _pending = false;
        var now = DateTimeOffset.UtcNow;
        if (_historyRun is { } history)
        {
            ShowHistory(history.Entry, history.Log, now);
            return;
        }
        var flows = _all ? _book.Flows : _flow is null ? Array.Empty<string>() : new[] { _flow };
        var lines = new List<WorkflowRunLogLine>();
        var info = new RunInfo();
        _runs = _flow is null ? Array.Empty<WorkflowRunLogSummary>() : _book.Runs(_flow);
        // 全部流程：按各流程自己的启动次序对齐，选“倒数第几次”。
        var count = _all ? flows.Select(flow => _book.Runs(flow).Count).DefaultIfEmpty(0).Max() : _runs.Count;
        if (Following || _runIndex >= count) _runIndex = count - 1;
        var back = count - 1 - _runIndex;
        RefreshRunPicker(count);
        _running = false;
        foreach (var flow in flows)
        {
            var runs = _all ? _book.Runs(flow) : _runs;
            var index = _all ? runs.Count - 1 - back : _runIndex;
            if (index < 0 || index >= runs.Count) continue;
            var snapshot = _book.Read(flow, index, log => (Lines: _view.Build(log, now), log.EventCount, log.Truncated, log.FaultSessions));
            if (snapshot.Lines is null) continue;
            lines.AddRange(snapshot.Lines);
            _running |= runs[index].Ended is null;
            info = new RunInfo(info.Runs + 1, info.Events + snapshot.EventCount, info.Truncated || snapshot.Truncated,
                info.FaultSessions + snapshot.FaultSessions, info.Failures + runs[index].Failures, info.Notices + runs[index].Notices);
        }
        RefreshFilterCounts(info);
        Show(lines, info);
    }

    private void ShowHistory(WorkflowRunLogHistoryEntry entry, WorkflowRunLog log, DateTimeOffset now)
    {
        _updating = true;
        try
        {
            _runPicker.Items.Clear();
            _runPicker.Items.Add("历史 · " + entry.Started.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + " · " + entry.FlowName);
            _runPicker.SelectedIndex = 0;
        }
        finally
        {
            _updating = false;
        }
        _running = false;
        var lines = _view.Build(log, now);
        var info = new RunInfo(1, log.EventCount, log.Truncated, log.FaultSessions, log.Root.FailureCount, log.Root.NoticeCount);
        RefreshFilterCounts(info);
        Show(lines, info);
    }

    /// <summary>正在看的运行（全部流程时是各流程同一次序那次运行的合计）。</summary>
    private readonly record struct RunInfo(int Runs, long Events, bool Truncated, int FaultSessions, int Failures, int Notices);

    private void RefreshRunPicker(int count)
    {
        _updating = true;
        try
        {
            var texts = _all
                ? Enumerable.Range(0, count).Select(index => count - 1 - index).Select(back => back == 0 ? "各流程最近一次" : $"各流程倒数第 {back + 1} 次").ToArray()
                : _runs.Select(Describe).ToArray();
            if (_runPicker.Items.Count != texts.Length || !texts.Select((text, index) => Equals(_runPicker.Items[index], text)).All(same => same))
            {
                _runPicker.Items.Clear();
                foreach (var text in texts) _runPicker.Items.Add(text);
            }
            _runPicker.SelectedIndex = _runIndex >= 0 && _runIndex < _runPicker.Items.Count ? _runIndex : -1;
        }
        finally
        {
            _updating = false;
        }
    }

    private void RefreshFilterCounts(RunInfo info)
    {
        _updating = true;
        try
        {
            var selected = _filter.SelectedIndex;
            var failures = info.Failures > 0 ? $"失败与故障 {info.Failures}" : "失败与故障";
            var notices = info.Notices > 0 ? $"提示 {info.Notices}" : "提示";
            // 文字没变就不动选项。
            if (!Equals(_filter.Items[1], failures)) _filter.Items[1] = failures;
            if (!Equals(_filter.Items[2], notices)) _filter.Items[2] = notices;
            if (_filter.SelectedIndex != selected) _filter.SelectedIndex = selected;
        }
        finally
        {
            _updating = false;
        }
    }

    private static string Describe(WorkflowRunLogSummary run)
    {
        var text = WorkflowRunLogText.Time(run.Started).Substring(0, 8) + " 开始 · " + WorkflowRunLogText.State(run.State);
        if (run.Ended is { } ended) text += " · " + WorkflowRunLogText.Duration(ended - run.Started);
        return text + " · " + run.Steps.ToString("N0", CultureInfo.InvariantCulture) + " 步";
    }

    private void Show(IReadOnlyList<WorkflowRunLogLine> lines, RunInfo info)
    {
        var selectedKey = SelectedLine()?.Key;
        _updating = true;
        try
        {
            // 只替换不同的行、增减尾部：滚动位置不动，容器尽量复用。
            for (var index = 0; index < lines.Count; index++)
            {
                if (index >= _rows.Count) _rows.Add(lines[index]);
                else if (!Equals(_rows[index], lines[index])) _rows[index] = lines[index];
            }
            while (_rows.Count > lines.Count) _rows.RemoveAt(_rows.Count - 1);
            var selected = selectedKey is null ? null : _rows.FirstOrDefault(line => line.Key == selectedKey);
            _table.SelectedItem = selected;
            if (_rows.Count > 0 && Following)
                Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
                {
                    if (_rows.Count > 0 && Following) _table.ScrollIntoView(_rows[_rows.Count - 1]);
                }));
        }
        finally
        {
            _updating = false;
        }
        ShowDetails();
        if (info.Runs > 0)
        {
            _tableCard.Subtitle = $"{lines.Count.ToString("N0", CultureInfo.InvariantCulture)} 行 · 失败 {info.Failures}";
            var text = (_all ? $"{info.Runs} 个流程共 " : "本次运行 ")
                       + $"{info.Events.ToString("N0", CultureInfo.InvariantCulture)} 条 · 故障会话 {info.FaultSessions}";
            if (info.Truncated) text += $" · 超过 {_book.MaxRowsPerRun.ToString("N0", CultureInfo.InvariantCulture)} 行，后面的不再记";
            _status.Summary = _historyRun is { } history
                ? $"历史运行 · {history.Entry.FlowName} · " + text + "（点“回到当前”看最近的运行）"
                : text + $" · 每个流程只留最近 {_book.MaxRuns} 次启动的记录（启动到停止算一次，重启软件清空"
                  + (_book.Store is null ? "）" : "；更早的点“历史”查）");
        }
        else
        {
            _tableCard.Subtitle = null;
            _status.Summary = _flow is null ? "还没有流程运行过。" : "这个流程还没有运行记录。";
        }
        if (!_pending && _status.Message.StartsWith("有新的运行记录", StringComparison.Ordinal))
            _status.Message = string.Empty;
    }

    private WorkflowRunLogLine? SelectedLine() => _table.SelectedItem as WorkflowRunLogLine;

    private void ShowDetails()
    {
        var line = SelectedLine();
        if (line is null)
        {
            _detailsText = string.Empty;
            _detailsCard.Subtitle = null;
            _details.Show(new[] { new WorkflowFact("在左边选一条记录查看详情") });
            return;
        }
        string Label(string? nodeType, string key) => _book.DataLabel(line.FlowName, nodeType, key);
        _detailsText = WorkflowRunLogText.Details(line, Label).Replace("\r\n", "\n").Replace("\n", Environment.NewLine);
        _detailsCard.Subtitle = line.Title;
        var facts = new List<WorkflowFact>();
        var data = false;
        foreach (var (label, value) in WorkflowRunLogText.DetailRows(line, Label))
        {
            if (label.Length == 0)
            {
                if (!data) facts.Add(WorkflowFact.Group("数据"));
                data = true;
                var split = value.IndexOf(" = ", StringComparison.Ordinal);
                facts.Add(split < 0 ? new WorkflowFact(value) : new WorkflowFact(value.Substring(0, split), value.Substring(split + 3)));
                continue;
            }
            facts.Add(new WorkflowFact(label, value, Tone: label == "结果" ? StateTone(line.State) : null));
        }
        _details.Show(facts);
    }

    private void CopyDetails()
    {
        if (_detailsText.Length == 0) return;
        Clipboard.SetText(_detailsText);
        ShowMessage("已复制选中记录的详情");
    }

    private void Toggle(WorkflowRunLogLine line)
    {
        if (!line.HasChildren) return;
        _view.Toggle(line);
        _updating = true;
        try { _follow.IsChecked = false; }
        finally { _updating = false; }
        Rebuild(true);
    }

    private void OnTableKeyDown(object sender, KeyEventArgs e)
    {
        if (SelectedLine() is not { HasChildren: true } line) return;
        if ((e.Key == Key.Right && !line.Expanded) || (e.Key == Key.Left && line.Expanded))
        {
            Toggle(line);
            e.Handled = true;
        }
    }

    // 点在展开箭头上时展开 / 收起（不用双击）。
    private void OnTablePreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (FindRow(e.OriginalSource as DependencyObject) is not { Line: { HasChildren: true } line } row) return;
        var x = e.GetPosition(row).X;
        var glyph = RunLogRow.GlyphLeft(line);
        if (x >= glyph - 2 && x <= glyph + 18)
        {
            Toggle(line);
            e.Handled = true;
        }
    }

    private static RunLogRow? FindRow(DependencyObject? source)
    {
        while (source is not null and not RunLogRow and not ListBox)
            source = source is Visual ? VisualTreeHelper.GetParent(source) : LogicalTreeHelper.GetParent(source);
        return source as RunLogRow;
    }

    private static WorkflowRunLogLine? RowAt(DependencyObject? source) => FindRow(source)?.Line;

    private static TextBlock HeaderText(string text, TextAlignment alignment)
    {
        var block = Ui.Caption(text);
        block.TextAlignment = alignment;
        block.Margin = new Thickness(alignment == TextAlignment.Right ? 0 : 10, 0, alignment == TextAlignment.Right ? 6 : 0, 0);
        return block;
    }

    internal static WorkflowTone StateTone(WorkflowRunLogState state) => state switch
    {
        WorkflowRunLogState.Succeeded => WorkflowTone.Success,
        WorkflowRunLogState.Failed or WorkflowRunLogState.Interrupted or WorkflowRunLogState.FaultRouted => WorkflowTone.Error,
        WorkflowRunLogState.Running => WorkflowTone.Accent,
        WorkflowRunLogState.Undone => WorkflowTone.Warning,
        _ => WorkflowTone.Neutral
    };

    /// <summary>
    /// 运行日志的一行（自绘）：树形缩进、引导线、展开箭头、种类标记、标题和灰字详情，后面是时间、结果（彩色圆点）、耗时三列。
    /// 选中底色由列表项负责，这里文字颜色不变。
    /// </summary>
    private sealed class RunLogRow : FrameworkElement
    {
        public const double TimeWidth = 100;
        public const double StateWidth = 100;
        public const double ElapsedWidth = 84;
        private const double Indent = 18;
        private const double Glyph = 16;
        private const double Pad = 6;
        private const double RowHeight = 30;

        public static readonly DependencyProperty LineProperty = DependencyProperty.Register(
            nameof(Line), typeof(WorkflowRunLogLine), typeof(RunLogRow),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

        public WorkflowRunLogLine? Line
        {
            get => (WorkflowRunLogLine?)GetValue(LineProperty);
            set => SetValue(LineProperty, value);
        }

        public static double GlyphLeft(WorkflowRunLogLine line) => 4 + line.Depth * Indent;

        protected override Size MeasureOverride(Size availableSize) =>
            new(double.IsInfinity(availableSize.Width) ? 600 : availableSize.Width, RowHeight);

        protected override void OnRender(DrawingContext dc)
        {
            if (Line is not { } line) return;
            var colors = WorkflowWpfTheme.Palette.Colors;
            var width = ActualWidth;
            var height = ActualHeight;
            var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            var family = TextElement.GetFontFamily(this);
            var size = TextElement.GetFontSize(this);
            var regular = new Typeface(family, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
            var bold = new Typeface(family, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
            var text = WorkflowWpfTheme.Brush(colors.Text);
            var muted = WorkflowWpfTheme.Brush(colors.TextMuted);
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, width, height));

            FormattedText Format(string value, Typeface face, Brush brush, double max, double fontSize = 0)
            {
                var formatted = new FormattedText(value, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, face, fontSize > 0 ? fontSize : size, brush, dpi)
                {
                    MaxLineCount = 1,
                    Trimming = TextTrimming.CharacterEllipsis
                };
                if (max > 0) formatted.MaxTextWidth = max;
                return formatted;
            }

            void Draw(FormattedText formatted, double x) => dc.DrawText(formatted, new Point(x, (height - formatted.Height) / 2));

            var firstWidth = Math.Max(0, width - TimeWidth - StateWidth - ElapsedWidth);
            // 时间
            Draw(Format(WorkflowRunLogText.Time(line.Started), regular, muted, TimeWidth - Pad * 2), firstWidth + Pad);
            // 结果：彩色圆点 + 同色文字
            if (line.State != WorkflowRunLogState.None)
            {
                var color = StateBrush(line.State, colors);
                var x = firstWidth + TimeWidth + Pad;
                dc.DrawEllipse(color, null, new Point(x + 3.5, height / 2), 3.5, 3.5);
                Draw(Format(WorkflowRunLogText.State(line.State), regular, color, StateWidth - Pad * 2 - 12), x + 12);
            }
            // 耗时（右对齐）
            if (line.Elapsed is { } elapsed)
            {
                var formatted = Format(WorkflowRunLogText.Duration(elapsed), regular,
                    line.State == WorkflowRunLogState.Running ? WorkflowWpfTheme.Brush(colors.Accent) : text, ElapsedWidth - Pad * 2);
                Draw(formatted, width - Pad - formatted.WidthIncludingTrailingWhitespace);
            }

            dc.PushClip(new RectangleGeometry(new Rect(0, 0, firstWidth, height)));
            // 失败所在的各层：最左边一条红色竖条。
            if (line.HasFailure) dc.DrawRectangle(WorkflowWpfTheme.Brush(colors.Error), null, new Rect(0, 0, 3, height));
            // 每一层一条浅色竖向引导线。
            var guide = new Pen(WorkflowWpfTheme.Brush(colors.Line.Mix(colors.Surface, .35)), 1);
            for (var level = 1; level <= line.Depth; level++)
            {
                var guideX = Math.Round(4 + (level - 1) * Indent + Glyph / 2) + .5;
                dc.DrawLine(guide, new Point(guideX, 0), new Point(guideX, height));
            }
            var left = GlyphLeft(line);
            if (line.HasChildren) DrawChevron(dc, new Rect(left, 0, Glyph, height), line.Expanded, muted);
            left += Glyph + 4;

            // 种类标记：圆角浅底胶囊。
            var tagText = line.IsGroup ? "已合并" : line.Kind == WorkflowRunLogRowKind.Run ? null : WorkflowRunLogText.KindTag(line.Kind);
            if (tagText is not null)
            {
                var (fore, back) = TagColors(line, colors);
                var tag = Format(tagText, regular, fore, 0, size * .86);
                var pillHeight = Math.Min(height - 6, tag.Height + 4);
                var pill = new Rect(left, (height - pillHeight) / 2, tag.WidthIncludingTrailingWhitespace + 12, pillHeight);
                dc.DrawRoundedRectangle(back, null, pill, pillHeight / 2, pillHeight / 2);
                dc.DrawText(tag, new Point(pill.Left + 6, pill.Top + (pill.Height - tag.Height) / 2));
                left = pill.Right + 6;
            }

            // 标题：结构层加粗；合并的圈用浅色。
            var strong = line.Kind is WorkflowRunLogRowKind.Run or WorkflowRunLogRowKind.SubFlow or WorkflowRunLogRowKind.LoopBlock or WorkflowRunLogRowKind.Parallel;
            var title = Format(line.Title, strong ? bold : regular, line.IsGroup ? muted : text, Math.Max(1, firstWidth - left - Pad));
            Draw(title, left);
            left += title.WidthIncludingTrailingWhitespace + 12;
            var detail = line.Detail;
            if (line.NoticeCount > 0 && line.Kind != WorkflowRunLogRowKind.Notice && !line.Expanded && !line.IsGroup)
                detail = (string.IsNullOrEmpty(detail) ? string.Empty : detail + " · ") + $"提示 {line.NoticeCount}";
            else if (line.IsGroup && line.NoticeCount > 0)
                detail += $" · 提示 {line.NoticeCount}";
            if (!string.IsNullOrEmpty(detail) && left < firstWidth - Pad * 3)
                Draw(Format(detail!, regular, muted, firstWidth - left - Pad), left);
            dc.Pop();
        }

        private static void DrawChevron(DrawingContext dc, Rect box, bool expanded, Brush brush)
        {
            const double half = 4;
            var cx = box.Left + box.Width / 2;
            var cy = box.Top + box.Height / 2;
            var points = expanded
                ? new[] { new Point(cx - half, cy - half / 2), new Point(cx, cy + half / 2), new Point(cx + half, cy - half / 2) }
                : new[] { new Point(cx - half / 2, cy - half), new Point(cx + half / 2, cy), new Point(cx - half / 2, cy + half) };
            var geometry = new StreamGeometry();
            using (var context = geometry.Open())
            {
                context.BeginFigure(points[0], false, false);
                context.LineTo(points[1], true, true);
                context.LineTo(points[2], true, true);
            }
            dc.DrawGeometry(null, new Pen(brush, 1.6) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round }, geometry);
        }

        private static Brush StateBrush(WorkflowRunLogState state, WorkflowThemeColors colors) => WorkflowWpfTheme.Brush(state switch
        {
            WorkflowRunLogState.Succeeded => colors.Success,
            WorkflowRunLogState.Failed or WorkflowRunLogState.Interrupted or WorkflowRunLogState.FaultRouted => colors.Error,
            WorkflowRunLogState.Running => colors.Accent,
            WorkflowRunLogState.Undone => colors.Warning,
            _ => colors.TextMuted
        });

        private static (Brush Fore, Brush Back) TagColors(WorkflowRunLogLine line, WorkflowThemeColors colors)
        {
            var (fore, back) = line.Kind switch
            {
                WorkflowRunLogRowKind.Fault => (colors.Error, colors.ErrorSurface),
                WorkflowRunLogRowKind.Recovery or WorkflowRunLogRowKind.Notice => (colors.Warning, colors.WarningSurface),
                WorkflowRunLogRowKind.Message or WorkflowRunLogRowKind.Lifecycle => (colors.TextMuted, colors.SurfaceAlt),
                _ when line.IsGroup => (colors.TextMuted, colors.SurfaceAlt),
                _ => (colors.Accent, colors.AccentSoft)
            };
            return (WorkflowWpfTheme.Brush(fore), WorkflowWpfTheme.Brush(back));
        }
    }
}

/// <summary>
/// 查历史运行：选日期和流程，查存下来的运行（<see cref="IWorkflowRunLogStore"/>），双击或“打开”在运行日志页里看。
/// </summary>
internal sealed class WorkflowRunLogHistoryWindow : ModernWindow
{
    private const string AllFlows = "全部流程";
    private readonly IWorkflowRunLogStore _store;
    private readonly DateTimePicker _from = new() { Width = 150, ShowTime = false };
    private readonly DateTimePicker _to = new() { Width = 150, ShowTime = false };
    private readonly ComboBox _flow = new() { Width = 200 };
    private readonly Button _find;
    private readonly DataGrid _list = Ui.Table(("开始时间", nameof(HistoryRow.Started), "160"), ("流程", nameof(HistoryRow.Flow), "*"),
        ("结果", nameof(HistoryRow.State), "100"), ("耗时", nameof(HistoryRow.Elapsed), "100"));
    private readonly TextBlock _status = Ui.Caption();
    private readonly Button _open;
    private CancellationTokenSource? _finding;

    public WorkflowRunLogHistoryWindow(IWorkflowRunLogStore store, IEnumerable<string> flows, string? flow)
    {
        _store = store;
        Title = "历史运行";
        Width = 760;
        Height = 520;
        MinWidth = 560;
        MinHeight = 360;
        ShowInTaskbar = false;
        ShowMinimize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        _from.Value = DateTime.Today.AddDays(-6);
        _to.Value = DateTime.Today;
        _flow.Items.Add(AllFlows);
        foreach (var name in flows.Distinct(StringComparer.Ordinal).OrderBy(name => name, StringComparer.Ordinal)) _flow.Items.Add(name);
        _flow.SelectedItem = flow is not null && _flow.Items.Contains(flow) ? flow : AllFlows;
        _find = Ui.Primary("查询", "search", async () => await FindAsync());
        _open = Ui.Primary("打开", null, Accept);
        _open.IsEnabled = false;

        var bar = Ui.Row(8, Ui.Text("从"), _from, Ui.Text("到"), _to, Ui.Text("流程"), _flow, _find);
        bar.Margin = new Thickness(0, 0, 0, 10);
        _status.Margin = new Thickness(0, 8, 0, 0);
        var body = new DockPanel { Margin = new Thickness(16, 12, 16, 4) };
        body.Children.Add(bar.Dock(Dock.Top));
        body.Children.Add(_status.Dock(Dock.Bottom));
        body.Children.Add(_list);
        Content = body;
        var cancel = Ui.Button("取消", null, () => DialogResult = false);
        cancel.IsCancel = true;
        var footer = Ui.Row(8, _open, cancel);
        footer.HorizontalAlignment = HorizontalAlignment.Right;
        footer.Margin = new Thickness(16, 10, 16, 12);
        Footer = footer;

        _list.MouseDoubleClick += (_, _) => Accept();
        _list.SelectionChanged += (_, _) => _open.IsEnabled = Selected is not null;
        Loaded += async (_, _) => await FindAsync();
        Closed += (_, _) => _finding?.Cancel();
    }

    /// <summary>选中要看的运行。</summary>
    public WorkflowRunLogHistoryEntry? Result { get; private set; }

    private WorkflowRunLogHistoryEntry? Selected => (_list.SelectedItem as HistoryRow)?.Entry;

    private async Task FindAsync()
    {
        _finding?.Cancel();
        var finding = _finding = new CancellationTokenSource();
        var from = (_from.Value ?? DateTime.Today).Date;
        var to = (_to.Value ?? DateTime.Today).Date.AddDays(1);
        var flow = _flow.SelectedItem as string is { } name && name != AllFlows ? name : null;
        _find.IsEnabled = false;
        _status.Text = "正在查询……";
        try
        {
            var entries = await _store.FindAsync(new WorkflowRunLogHistoryQuery(new DateTimeOffset(from), new DateTimeOffset(to), flow), finding.Token).ConfigureAwait(true);
            if (finding.IsCancellationRequested) return;
            _list.ItemsSource = entries.Select(entry => new HistoryRow(entry)).ToArray();
            _status.Text = entries.Count == 0 ? "这段时间没有保存的运行。" : $"共 {entries.Count} 次运行，双击打开。";
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception) when (exception is System.IO.IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            _status.Text = "查询失败：" + exception.Message;
        }
        finally
        {
            _find.IsEnabled = true;
        }
    }

    private void Accept()
    {
        if (Selected is not { } entry) return;
        Result = entry;
        DialogResult = true;
    }

    private sealed class HistoryRow(WorkflowRunLogHistoryEntry entry)
    {
        public WorkflowRunLogHistoryEntry Entry { get; } = entry;

        public string Started => Entry.Started.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

        public string Flow => Entry.FlowName;

        public string State => Entry.State is { } state ? WorkflowRunLogText.State(state) : string.Empty;

        public string Elapsed => Entry.Ended is { } ended ? WorkflowRunLogText.Duration(ended - Entry.Started) : string.Empty;
    }
}
