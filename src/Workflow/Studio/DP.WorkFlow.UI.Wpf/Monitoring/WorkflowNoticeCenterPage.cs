using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ModernUI.Wpf;

namespace DP.WorkFlow.UI.Wpf;

/// <summary>
/// 节点提示页：汇总流程管理里所有流程的提示板。
/// 顶部是类别、流程、搜索筛选和“全部确认”；左边按节点分组，中间是提示表，右边是选中提示的详情和“确认此位置”。
/// </summary>
/// <remarks>
/// 提示不中断运行，也不进报警；确认即清除这个位置（画布路径 + 节点）的提示，同一条提示再出现时重新累计。
/// 每次刷新只比较各提示板的版本，变了才重建列表。
/// </remarks>
public sealed class WorkflowNoticeCenterPage : WorkflowPage
{
    private const string AllFlows = "全部流程";
    private readonly WorkflowRunCenter _center;
    private readonly Func<WorkflowRunCenterFlow, WorkflowDocument?> _documentOf;
    private readonly Dictionary<string, WorkflowDocument?> _documents = new(StringComparer.Ordinal);
    private readonly ListBox _categories = new();
    private readonly ComboBox _flowPicker = new() { Width = 170 };
    private readonly TextBox _search = Ui.Search("搜索内容、节点或类别", 240);
    private readonly Button _acknowledgeAll;
    private readonly WorkflowItemList _nodes = new() { EmptyText = "没有提示" };
    private readonly DataGrid _table = Ui.Table(("类别", nameof(Row.Category), "100"), ("流程", nameof(Row.Flow), "1*"), ("节点", nameof(Row.Node), "1*"),
        ("内容", nameof(Row.Message), "3*"), ("次数", nameof(Row.Count), "60"), ("最近出现", nameof(Row.Time), "120"));
    private readonly WorkflowFactList _detail = new();
    private readonly Button _acknowledge;
    private readonly Card _nodesCard;
    private readonly Card _tableCard;
    private readonly WorkflowStatusLine _status = new();
    private IReadOnlyList<Entry> _all = Array.Empty<Entry>();
    private IReadOnlyList<Entry> _shown = Array.Empty<Entry>();
    private string _versions = string.Empty;
    private string _categorySignature = string.Empty;
    private string _flowSignature = string.Empty;
    private bool _updating;

    /// <summary>创建节点提示页。</summary>
    /// <param name="center">流程管理。</param>
    /// <param name="documentOf">取流程的文档（用来显示节点标题）；为空时只显示节点标识。</param>
    public WorkflowNoticeCenterPage(WorkflowRunCenter center, Func<WorkflowRunCenterFlow, WorkflowDocument?>? documentOf = null)
    {
        _center = center ?? throw new ArgumentNullException(nameof(center));
        _documentOf = documentOf ?? (_ => null);
        _acknowledgeAll = Ui.Primary("全部确认", "check", () => Acknowledge(_shown));
        _acknowledge = Ui.Button("确认此位置", "check", () => { if (Selected is { } entry) Acknowledge(new[] { entry }); });

        // 工具条：类别分段、流程、搜索；右边“全部确认”。
        _categories.Styled("Modern.Segmented");
        var bar = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        bar.Children.Add(_acknowledgeAll.Dock(Dock.Right));
        bar.Children.Add(Ui.Row(12, _categories, _flowPicker, _search));

        _nodesCard = Section("按节点", null, _nodes);
        _nodesCard.Margin = new Thickness(0, 0, 10, 0);
        _tableCard = Ui.Card("提示", _table, padding: new Thickness(0));
        var detailCard = Section("详情", null, _detail, _acknowledge);
        detailCard.Margin = new Thickness(10, 0, 0, 0);
        var categoryStyle = new Style(typeof(TextBlock), ((DataGridTextColumn)_table.Columns[0]).ElementStyle);
        categoryStyle.Setters.Add(new Setter(TextBlock.ForegroundProperty, new DynamicResourceExtension(ModernKeys.Warning)));
        ((DataGridTextColumn)_table.Columns[0]).ElementStyle = categoryStyle;
        var rowStyle = new Style(typeof(DataGridRow), (Style?)TryFindResource(typeof(DataGridRow)));
        rowStyle.Setters.Add(new Setter(ToolTipProperty, new System.Windows.Data.Binding(nameof(Row.Message))));
        _table.RowStyle = rowStyle;

        var middle = Ui.Grid("250,*,330");
        middle.Children.Add(_nodesCard.At(0, 0));
        middle.Children.Add(_tableCard.At(0, 1));
        middle.Children.Add(detailCard.At(0, 2));

        var root = new DockPanel();
        root.Children.Add(bar.Dock(Dock.Top));
        root.Children.Add(_status.Dock(Dock.Bottom));
        root.Children.Add(middle);
        Content = root;

        _categories.SelectionChanged += (_, _) => { if (!_updating) ApplyFilter(); };
        _flowPicker.SelectionChanged += (_, _) => { if (!_updating) ApplyFilter(); };
        _search.TextChanged += (_, _) => ApplyFilter();
        _nodes.SelectionChanged += (_, _) => { if (!_updating) SelectNode(); };
        _table.SelectionChanged += (_, _) => { if (!_updating) ShowDetail(); };
        _table.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Delete && Selected is { } entry) { Acknowledge(new[] { entry }); e.Handled = true; }
        };
        ShowDetail();
    }

    /// <summary>当前显示的提示条数（经过筛选）。</summary>
    public int ShownCount => _shown.Count;

    private Entry? Selected => (_table.SelectedItem as Row)?.Entry;

    /// <inheritdoc />
    public override void ShowMessage(string message)
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(new Action(() => ShowMessage(message))); return; }
        _status.Message = message;
    }

    /// <inheritdoc />
    protected override void OnRefresh(bool canOperate, bool force)
    {
        var versions = string.Join("|", _center.Flows.Select(flow => flow.Name + ":" + flow.Host.Notices.Version.ToString(CultureInfo.InvariantCulture)));
        if (!force && versions == _versions) return;
        _versions = versions;
        _all = _center.Flows
            .SelectMany(flow => flow.Host.Notices.GetAll().Select(notice => new Entry(flow, notice, NodeTitle(flow, notice.NodeId))))
            .OrderByDescending(entry => entry.Notice.Timestamp)
            .ToArray();
        RebuildFilters();
        ApplyFilter();
    }

    private void RebuildFilters()
    {
        _updating = true;
        try
        {
            var groups = _all.GroupBy(entry => entry.Notice.Category).OrderByDescending(group => group.Count()).ToArray();
            var signature = _all.Count + "|" + string.Join("|", groups.Select(group => group.Key + ":" + group.Count()));
            if (signature != _categorySignature)
            {
                _categorySignature = signature;
                var selected = (_categories.SelectedItem as ListBoxItem)?.Tag as string;
                _categories.Items.Clear();
                _categories.Items.Add(new ListBoxItem { Content = $"全部 {_all.Count}", Tag = string.Empty });
                foreach (var group in groups.Take(4))
                    _categories.Items.Add(new ListBoxItem { Content = $"{group.Key} {group.Count()}", Tag = group.Key });
                var index = string.IsNullOrEmpty(selected) ? 0
                    : Math.Max(0, _categories.Items.OfType<ListBoxItem>().ToList().FindIndex(item => Equals(item.Tag, selected)));
                _categories.SelectedIndex = index;
            }
            var flows = _center.Flows.Select(flow => flow.Name).ToArray();
            var flowSignature = string.Join("|", flows);
            if (flowSignature != _flowSignature)
            {
                _flowSignature = flowSignature;
                var selected = _flowPicker.SelectedItem as string;
                _flowPicker.Items.Clear();
                _flowPicker.Items.Add(AllFlows);
                foreach (var name in flows) _flowPicker.Items.Add(name);
                _flowPicker.SelectedIndex = Math.Max(0, selected is null ? 0 : _flowPicker.Items.IndexOf(selected));
            }
        }
        finally
        {
            _updating = false;
        }
    }

    private void ApplyFilter()
    {
        var category = (_categories.SelectedItem as ListBoxItem)?.Tag as string;
        var flow = _flowPicker.SelectedItem as string;
        var text = _search.Text.Trim();
        _shown = _all.Where(entry =>
                (string.IsNullOrEmpty(category) || entry.Notice.Category == category)
                && (flow is null || flow == AllFlows || entry.Flow.Name == flow)
                && (text.Length == 0
                    || entry.Notice.Message.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0
                    || entry.Notice.Category.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0
                    || entry.NodeTitle.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0
                    || (entry.Notice.NodeId ?? string.Empty).IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0))
            .ToArray();
        RebuildNodes();
        SelectNode();
    }

    private void RebuildNodes()
    {
        var groups = _shown.GroupBy(entry => (entry.Flow.Name, entry.Notice.PlanPath, entry.Notice.NodeId))
            .Select(group => new NodeGroup(group.Key, group.First(), group.Sum(entry => entry.Notice.Count)))
            .OrderByDescending(group => group.Count)
            .ToArray();
        _updating = true;
        try
        {
            _nodes.Show(groups.Select(group => new WorkflowListItem(group.Key, group.First.NodeTitle,
                group.First.Flow.Name + (group.Key.NodeId is null ? " · 画布" : " · " + group.Key.NodeId),
                Badge: group.Count.ToString(CultureInfo.InvariantCulture), BadgeTone: WorkflowTone.Warning)));
        }
        finally
        {
            _updating = false;
        }
        _nodesCard.Subtitle = groups.Length == 0 ? "没有提示" : $"{groups.Length} 个位置有提示";
    }

    private void SelectNode() =>
        RebuildTable(_nodes.SelectedKey is ValueTuple<string, string, string?> key ? key : null);

    private void RebuildTable((string Flow, string PlanPath, string? NodeId)? location)
    {
        var key = Selected?.Key;
        var rows = location is { } only
            ? _shown.Where(entry => (entry.Flow.Name, entry.Notice.PlanPath, entry.Notice.NodeId) == only).ToArray()
            : _shown;
        _updating = true;
        try
        {
            var items = rows.Select(entry => new Row(entry)).ToArray();
            _table.ItemsSource = items;
            _table.SelectedItem = key is null ? null : items.FirstOrDefault(row => row.Entry.Key == key);
        }
        finally
        {
            _updating = false;
        }
        var total = _all.Sum(entry => entry.Notice.Count);
        _tableCard.Subtitle = $"{rows.Count} 条";
        _status.Summary = _all.Count == 0
            ? "没有提示。提示在节点右上角累计计数，不中断运行，也不进报警；确认后清零。"
            : $"未确认提示 {_all.Count} 条（共 {total} 次） · 每个位置最多保留 {_center.Flows.FirstOrDefault()?.Host.Notices.MaxPerTarget ?? 50} 条";
        _acknowledgeAll.IsEnabled = _shown.Count > 0;
        ShowDetail();
    }

    private void ShowDetail()
    {
        if (Selected is not { } entry)
        {
            _detail.Show(new[] { new WorkflowFact("选中一条提示查看详情") });
            _acknowledge.IsEnabled = false;
            return;
        }
        var notice = entry.Notice;
        var history = _all.Where(item => item.Flow == entry.Flow && item.Notice.PlanPath == notice.PlanPath && item.Notice.NodeId == notice.NodeId).ToArray();
        var facts = new List<WorkflowFact>
        {
            WorkflowFact.Group(notice.Category, "不影响运行"),
            new(notice.Message, string.Empty, Strong: true),
            new("流程", entry.Flow.Name),
            new("位置", WorkflowNoticeLocation.Describe(notice)),
            new("节点", entry.NodeTitle),
            new("次数", notice.Count.ToString(CultureInfo.InvariantCulture)),
            new("最近出现", notice.Timestamp.ToLocalTime().ToString("MM-dd HH:mm:ss", CultureInfo.InvariantCulture)),
            new("所在运行", notice.RunId.ToString("N").Substring(0, 8)),
            WorkflowFact.Group("这个位置的提示", history.Length.ToString(CultureInfo.InvariantCulture) + " 条")
        };
        facts.AddRange(history.Take(6).Select(item => new WorkflowFact(item.Notice.Message, "× " + item.Notice.Count.ToString(CultureInfo.InvariantCulture))));
        _detail.Show(facts);
        _acknowledge.IsEnabled = true;
    }

    private void Acknowledge(IEnumerable<Entry> entries)
    {
        var cleared = 0;
        foreach (var location in entries.Select(entry => (entry.Flow, entry.Notice.PlanPath, entry.Notice.NodeId)).Distinct().ToArray())
            cleared += location.Flow.Host.Notices.Acknowledge(location.PlanPath, location.NodeId);
        ShowMessage(cleared == 0 ? "没有要确认的提示。" : $"已确认 {cleared} 条提示。");
        RefreshPage(CanOperate, true);
    }

    private string NodeTitle(WorkflowRunCenterFlow flow, string? nodeId)
    {
        if (nodeId is null) return "画布";
        if (!_documents.TryGetValue(flow.Name, out var document))
        {
            try { document = _documentOf(flow); }
            catch (Exception exception) when (exception is System.IO.IOException or UnauthorizedAccessException or InvalidOperationException or System.Text.Json.JsonException)
            {
                document = null;
            }
            _documents[flow.Name] = document;
        }
        var node = document?.Nodes.FirstOrDefault(item => item.Node.Id == nodeId)?.Node;
        return node is null || string.IsNullOrWhiteSpace(node.Title) ? nodeId : node.Title;
    }

    private sealed record Entry(WorkflowRunCenterFlow Flow, WorkflowNotice Notice, string NodeTitle)
    {
        public (string, string, string?, string, string) Key => (Flow.Name, Notice.PlanPath, Notice.NodeId, Notice.Category, Notice.Message);
    }

    private sealed record NodeGroup((string Flow, string PlanPath, string? NodeId) Key, Entry First, int Count);

    /// <summary>提示表的一行。</summary>
    private sealed class Row(Entry entry)
    {
        public Entry Entry { get; } = entry;

        public string Category => Entry.Notice.Category;

        public string Flow => Entry.Flow.Name;

        public string Node => Entry.NodeTitle;

        public string Message => Entry.Notice.Message;

        public string Count => Entry.Notice.Count.ToString(CultureInfo.InvariantCulture);

        public string Time => Entry.Notice.Timestamp.ToLocalTime().ToString("MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
    }
}
