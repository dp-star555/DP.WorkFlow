using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using DP.WorkFlow.Persistence.Json;
using ModernUI.Wpf;

namespace DP.WorkFlow.UI.Wpf;

/// <summary>
/// 流程库页（顶部工具条，左边流程表，右边详情和版本）：列出流程目录里的流程（名字、状态、草稿、已发布版本、最近修改、发布人、节点和连线数），可以搜索，
/// 新建、复制、改名、删除、导入、导出、打开设计，查看修改、发布、放弃草稿，查看历史版本、比较、恢复。
/// </summary>
/// <remarks>
/// 状态由宿主给（<see cref="StatusOf"/>），例如“生产中”“已加载”“有诊断”。
/// 设计页编辑的是草稿；新建、复制、导入、恢复也都落成草稿。发布才替换正式文件并记一版（见 <see cref="WorkflowFlowLibrary"/>）。
/// 会改文件的操作在 <see cref="CanEdit"/> 为假时灰掉；改完发 <see cref="FilesChanged"/>，宿主据此重新加载到运行。
/// 列文件是 I/O：只在切到本页、操作之后、点“刷新”时列，不在每秒刷新里列。
/// </remarks>
public sealed class WorkflowFlowLibraryPage : WorkflowPage
{
    private static readonly string[] FilterNames = { "全部", "已发布", "草稿", "有诊断" };
    private readonly WorkflowFlowLibrary _library;
    private readonly TextBox _search = Ui.Search("搜索名称、流程名或修改人", 220);
    private readonly CheckBox _showDeleted = new() { Content = "显示已删除", VerticalAlignment = VerticalAlignment.Center };
    private readonly ListBox _filter = new();
    private readonly DataGrid _table;
    private readonly WorkflowFactList _detail = new();
    private readonly Card _tableCard;
    private readonly Card _detailCard;
    private readonly TextBlock _message = Ui.Caption();
    private readonly Button _open;
    private readonly Button _new;
    private readonly Button _import;
    private readonly Button _publish;
    private readonly Button _more;
    private readonly MenuItem _changes;
    private readonly MenuItem _discard;
    private readonly MenuItem _history;
    private readonly MenuItem _copy;
    private readonly MenuItem _rename;
    private readonly MenuItem _export;
    private readonly MenuItem _delete;
    private readonly ContextMenu _moreMenu = new();
    private IReadOnlyList<WorkflowLibraryEntry> _entries = Array.Empty<WorkflowLibraryEntry>();
    private string _statusSignature = string.Empty;
    private string? _detailKey;
    private bool _canEdit = true;
    private bool _updating;

    /// <summary>创建流程库页。</summary>
    /// <param name="library">流程库。</param>
    public WorkflowFlowLibraryPage(WorkflowFlowLibrary library)
    {
        _library = library ?? throw new ArgumentNullException(nameof(library));
        Publisher = new WorkflowDraftPublisher(library);

        _table = Ui.Table(("名称", nameof(Row.Name), "2*"), ("状态", nameof(Row.Status), "*"), ("草稿", nameof(Row.Draft), "80"),
            ("版本", nameof(Row.Version), "70"), ("最近修改", nameof(Row.Modified), "140"), ("修改人", nameof(Row.ModifiedBy), "*"),
            ("节点 / 连线", nameof(Row.Size), "100"));
        ColumnTone(1, nameof(Row.StatusTone));
        ColumnTone(2, nameof(Row.DraftTone));
        var rowStyle = new Style(typeof(DataGridRow), (Style?)TryFindResource(typeof(DataGridRow)));
        rowStyle.Setters.Add(new Setter(ToolTipProperty, new Binding(nameof(Row.Tip))));
        _table.RowStyle = rowStyle;

        // 工具条：新建、导入 | 搜索、分段筛选、显示已删除；右边刷新。
        _new = Ui.Primary("新建流程", "plus", () => NewRequested?.Invoke(this, EventArgs.Empty));
        _import = Ui.Button("导入…", "upload", Import);
        _filter.Styled("Modern.Segmented");
        foreach (var name in FilterNames) _filter.Items.Add(name);
        _filter.SelectedIndex = 0;
        var bar = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        bar.Children.Add(Ui.Link("刷新", "refresh", Reload).Dock(Dock.Right));
        bar.Children.Add(Ui.Row(10, _new, _import, Ui.Separator(), _search, _filter, _showDeleted));

        // 右边详情：标题是流程名和状态，下面一排主要操作（打开设计、发布），其余收进“更多”。
        _open = Ui.Primary("打开设计", "edit", OpenSelected);
        _publish = Ui.Button("发布…", "upload", async () => await PublishAsync());
        _more = Ui.Link("更多 ▾", null, () => Ui.ShowMenu(_more!, _moreMenu));
        _changes = Ui.MenuItem("查看修改", ShowChanges, "search");
        _discard = Ui.MenuItem("放弃草稿…", async () => await DiscardAsync(), "undo");
        _history = Ui.MenuItem("历史版本…", () => { if (Selected is { } entry) ShowHistory(entry); }, "clock");
        _copy = Ui.MenuItem("复制为新流程", () => Edit(entry => Done($"已复制为 {_library.Duplicate(entry.Name)}（草稿，发布后才会加载）")), "copy");
        _rename = Ui.MenuItem("改名…", () => Edit(entry =>
        {
            if (WorkflowInputDialog.Ask(this, "改名", "新名字（也是流程名）：", entry.Name, 100) is not { } name || name == entry.Name) return;
            _library.Rename(entry.Name, name);
            Done($"{entry.Name} 已改名为 {name}", name);
        }), "name");
        _export = Ui.MenuItem("导出…", Export, "download");
        _delete = Ui.MenuItem("删除…", () => Edit(entry =>
        {
            if (!WorkflowMessage.Confirm(this, $"删除流程 {entry.Name}（连同草稿）？已发布的版本历史会保留，之后可以从历史版本恢复。", "删除流程", "删除", danger: true)) return;
            _library.Delete(entry.Name, CurrentUser?.Invoke());
            Done($"已删除 {entry.Name}");
        }), "delete");
        foreach (var item in new object[] { _changes, _discard, _history, new Separator(), _copy, _rename, _export, new Separator(), _delete })
            _moreMenu.Items.Add(item);
        var actions = Ui.Row(8, _open, _publish, _more);
        var actionRow = new Border { Child = actions, BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(0, 0, 0, 10), Margin = new Thickness(0, 0, 0, 8) };
        actionRow.SetResourceReference(Border.BorderBrushProperty, ModernKeys.Line);
        var detailBody = new DockPanel();
        detailBody.Children.Add(actionRow.Dock(Dock.Top));
        detailBody.Children.Add(_detail);

        // 概况和目录写在列表标题里，操作提示放在标题行右边；页面底下不再单独占一行。
        _message.TextTrimming = TextTrimming.CharacterEllipsis;
        _message.MaxWidth = 420;
        _tableCard = Ui.Card("流程", _table, tools: _message, padding: new Thickness(0));
        _detailCard = Section("详情", null, detailBody);
        _detailCard.Margin = new Thickness(10, 0, 0, 0);
        var middle = Ui.Grid("*,380");
        middle.Children.Add(_tableCard.At(0, 0));
        middle.Children.Add(_detailCard.At(0, 1));

        var root = new DockPanel();
        root.Children.Add(bar.Dock(Dock.Top));
        root.Children.Add(middle);
        Content = root;

        _filter.SelectionChanged += (_, _) => { if (!_updating) ShowRows(); };
        _search.TextChanged += (_, _) => ShowRows();
        _showDeleted.Click += (_, _) => Reload();
        _table.SelectionChanged += (_, _) => { if (!_updating) UpdateCommands(); };
        _table.MouseDoubleClick += (_, e) => { if (_table.SelectedItem is not null && e.OriginalSource is not System.Windows.Controls.Primitives.ScrollBar) OpenSelected(); };
        UpdateCommands();
    }

    /// <summary>发布 / 放弃草稿用的发布器：宿主在上面设置检查、准入和操作人。</summary>
    public WorkflowDraftPublisher Publisher { get; }

    /// <summary>流程的状态文字（宿主给，例如“生产中”）；为空时不显示状态。必须快速、无 I/O。</summary>
    public Func<WorkflowLibraryEntry, string?>? StatusOf { get; set; }

    /// <summary>当前操作人（记进版本）；为空时不记。和 <see cref="Publisher"/> 的操作人是同一个。</summary>
    public Func<string?>? CurrentUser
    {
        get => Publisher.CurrentUser;
        set => Publisher.CurrentUser = value;
    }

    /// <summary>是否允许改文件（新建、复制、改名、删除、导入、恢复）；宿主按权限和整线状态设置。</summary>
    public bool CanEdit
    {
        get => _canEdit;
        set
        {
            if (_canEdit == value) return;
            _canEdit = value;
            UpdateCommands();
        }
    }

    /// <summary>当前列出的流程（经过筛选）。</summary>
    public IReadOnlyList<WorkflowLibraryEntry> ShownEntries => (_table.ItemsSource as IEnumerable<Row>)?.Select(row => row.Entry).ToArray() ?? Array.Empty<WorkflowLibraryEntry>();

    /// <summary>请求在设计页打开一个流程（界面线程）；参数是已发布的文件路径，从没发布过的流程是草稿路径。</summary>
    public event EventHandler<string>? OpenRequested;

    /// <summary>请求新建流程（界面线程）；宿主在设计页里新建，因为新流程要有入口节点。</summary>
    public event EventHandler? NewRequested;

    /// <summary>流程文件被本页改了（复制、改名、删除、导入、恢复、发布、放弃草稿）之后发生。</summary>
    public event EventHandler? FilesChanged;

    /// <summary>重新列文件。</summary>
    public void Reload()
    {
        try { _entries = _library.List(_showDeleted.IsChecked == true); }
        catch (Exception exception) when (exception is System.IO.IOException or UnauthorizedAccessException)
        {
            _entries = Array.Empty<WorkflowLibraryEntry>();
            ShowMessage(exception.Message);
        }
        _statusSignature = StatusSignature();
        ShowRows();
    }

    /// <inheritdoc />
    public override void ShowMessage(string message)
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(new Action(() => ShowMessage(message))); return; }
        _message.Text = message;
        _message.ToolTip = string.IsNullOrEmpty(message) ? null : message;
    }

    /// <inheritdoc />
    protected override void OnRefresh(bool canOperate, bool force)
    {
        if (force)
        {
            Reload();
            return;
        }
        // 状态（运行中、已加载）每秒对一次，变了才重画；不重新列文件。
        var signature = StatusSignature();
        if (signature != _statusSignature)
        {
            _statusSignature = signature;
            ShowRows();
        }
        UpdateCommands();
    }

    private string StatusSignature() => StatusOf is { } status ? string.Join("|", _entries.Select(entry => status(entry))) : string.Empty;

    private WorkflowLibraryEntry? Selected => (_table.SelectedItem as Row)?.Entry;

    private void ColumnTone(int column, string tonePath)
    {
        var text = (DataGridTextColumn)_table.Columns[column];
        var style = new Style(typeof(TextBlock), text.ElementStyle);
        foreach (var tone in Enum.GetValues(typeof(WorkflowTone)).Cast<WorkflowTone>())
        {
            var trigger = new DataTrigger { Binding = new Binding(tonePath), Value = tone };
            trigger.Setters.Add(new Setter(TextBlock.ForegroundProperty, new DynamicResourceExtension(tone == WorkflowTone.Neutral ? ModernKeys.TextMuted : WorkflowTones.Fore(tone))));
            style.Triggers.Add(trigger);
        }
        text.ElementStyle = style;
    }

    private void ShowRows(string? select = null)
    {
        var selected = select ?? Selected?.Name;
        var keyword = _search.Text.Trim();
        var filter = _filter.SelectedIndex;
        var shown = _entries.Where(entry => (filter switch
            {
                1 => entry.IsPublished && !entry.IsDeleted,
                2 => !entry.IsDeleted && (entry.HasDraft || !entry.IsPublished),
                3 => entry.Error is not null || (StatusOf?.Invoke(entry)?.Contains("诊断") ?? false),
                _ => true
            }) && (keyword.Length == 0
            || entry.Name.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0
            || (entry.FlowName?.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) ?? -1) >= 0
            || (entry.ModifiedBy?.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) ?? -1) >= 0)).ToArray();
        var rows = shown.Select(entry => new Row(entry, StatusOf?.Invoke(entry))).ToArray();
        _updating = true;
        try
        {
            _table.ItemsSource = rows;
            _table.SelectedItem = rows.FirstOrDefault(row => row.Name == selected);
            if (_table.SelectedItem is { } item) _table.ScrollIntoView(item);
            var drafts = _entries.Count(entry => !entry.IsDeleted && (entry.HasDraft || !entry.IsPublished));
            var live = _entries.Count(entry => !entry.IsDeleted);
            var published = _entries.Count(entry => !entry.IsDeleted && entry.IsPublished);
            var issues = _entries.Count(entry => entry.Error is not null || (StatusOf?.Invoke(entry)?.Contains("诊断") ?? false));
            SetFilterText(0, $"全部 {live}");
            SetFilterText(1, $"已发布 {published}");
            SetFilterText(2, $"草稿 {drafts}");
            SetFilterText(3, $"有诊断 {issues}");
            _tableCard.Subtitle = (keyword.Length == 0
                ? $"{live} 个" + (drafts > 0 ? $" · {drafts} 个有没发布的修改" : string.Empty)
                : $"找到 {shown.Length} 个（共 {_entries.Count} 个）") + " · 目录 " + _library.Directory;
        }
        finally
        {
            _updating = false;
        }
        UpdateCommands();
    }

    private void SetFilterText(int index, string text)
    {
        if (Equals(_filter.Items[index], text)) return;
        var selected = _filter.SelectedIndex;
        _filter.Items[index] = text;
        _filter.SelectedIndex = selected;
    }

    private void ShowDetail(WorkflowLibraryEntry? entry)
    {
        var key = entry is null ? null : $"{entry.Name}|{entry.ModifiedUtc.Ticks}|{entry.Version}|{entry.HasDraft}|{StatusOf?.Invoke(entry)}";
        if (key == _detailKey) return;
        _detailKey = key;
        if (entry is null)
        {
            _detailCard.Header = "详情";
            _detailCard.Subtitle = null;
            _detail.Show(new[] { new WorkflowFact("选中一个流程查看详情和版本") });
            return;
        }
        var status = entry.IsDeleted ? "已删除" : entry.Error is not null ? "读不出" : StatusOf?.Invoke(entry) ?? string.Empty;
        _detailCard.Header = entry.Name;
        _detailCard.Subtitle = status.Length == 0 ? null : status;
        var facts = new List<WorkflowFact>
        {
            new("文件", entry.FilePath is null ? "未发布" : System.IO.Path.GetFileName(entry.FilePath)),
            new("流程名", entry.FlowName ?? "—"),
            new("节点 / 连线", $"{entry.NodeCount} / {entry.ConnectionCount}"),
            new("草稿", entry.IsDeleted ? "—" : !entry.IsPublished ? "未发布" : entry.HasDraft ? "有修改" : "无",
                Tone: entry.HasDraft || !entry.IsPublished ? WorkflowTone.Warning : null),
            new("最近修改", entry.ModifiedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)),
            new("修改人", entry.ModifiedBy ?? "—")
        };
        if (entry.Error is not null) facts.Add(new WorkflowFact("错误", entry.Error, Tone: WorkflowTone.Error));
        IReadOnlyList<WorkflowLibraryVersion> versions;
        try { versions = _library.GetVersions(entry.Name); }
        catch (Exception exception) when (exception is System.IO.IOException or UnauthorizedAccessException or System.IO.InvalidDataException or System.Text.Json.JsonException)
        {
            versions = Array.Empty<WorkflowLibraryVersion>();
        }
        facts.Add(WorkflowFact.Group("版本", versions.Count == 0 ? "还没有发布" : $"{versions.Count} 版"));
        foreach (var version in versions.OrderByDescending(item => item.Version).Take(6))
            facts.Add(new WorkflowFact(
                $"v{version.Version.ToString(CultureInfo.InvariantCulture)}  {version.Note ?? string.Empty}",
                $"{version.SavedBy ?? string.Empty} · {version.SavedUtc.ToLocalTime().ToString("MM-dd HH:mm", CultureInfo.InvariantCulture)}",
                Strong: version.Version == entry.Version));
        _detail.Show(facts);
    }

    private void UpdateCommands()
    {
        var entry = Selected;
        ShowDetail(entry);
        var live = entry is { IsDeleted: false };
        _open.IsEnabled = live && entry!.Error is null;
        _new.IsEnabled = _canEdit;
        _copy.IsEnabled = _canEdit && live;
        _rename.IsEnabled = _canEdit && live;
        _delete.IsEnabled = _canEdit && live;
        _import.IsEnabled = _canEdit;
        _export.IsEnabled = live;
        _history.IsEnabled = entry is not null;
        var hasDraft = live && (entry!.HasDraft || !entry.IsPublished);
        _changes.IsEnabled = hasDraft;
        _publish.IsEnabled = _canEdit && hasDraft && entry!.Error is null;
        _discard.IsEnabled = _canEdit && hasDraft;
        _more.IsEnabled = entry is not null;
    }

    private void OpenSelected()
    {
        if (Selected is { IsDeleted: false, Error: null } entry)
            OpenRequested?.Invoke(this, entry.FilePath ?? _library.DraftPathOf(entry.Name));
    }

    private void ShowChanges()
    {
        if (Selected is not { IsDeleted: false } entry) return;
        Guarded(() => WorkflowTextWindow.Show(this, $"没发布的修改 · {entry.Name}", Publisher.DescribeChanges(entry.Name)));
    }

    private async Task PublishAsync()
    {
        if (!_canEdit || Selected is not { IsDeleted: false } entry) return;
        try
        {
            if (await WorkflowPublishWindow.RunAsync(this, Publisher, entry.Name).ConfigureAwait(true) is { } version)
                Done($"{entry.Name} 已发布为 {WorkflowPublishWindow.Describe(version)}", entry.Name);
        }
        catch (Exception exception) when (exception is System.IO.IOException or UnauthorizedAccessException or InvalidOperationException
                                          or System.IO.InvalidDataException or System.Text.Json.JsonException or System.Security.SecurityException)
        {
            ShowMessage(exception.Message);
            Reload();
        }
    }

    private async Task DiscardAsync()
    {
        if (!_canEdit || Selected is not { IsDeleted: false } entry) return;
        var text = entry.IsPublished
            ? $"放弃 {entry.Name} 没发布的修改，回到已发布的 v{entry.Version}？"
            : $"{entry.Name} 还从没发布过，放弃草稿后这个流程就没了。继续？";
        if (!WorkflowMessage.Confirm(this, text, "放弃草稿", "放弃草稿", danger: true)) return;
        try
        {
            await Publisher.DiscardAsync(entry.Name).ConfigureAwait(true);
            Done($"已放弃 {entry.Name} 的草稿", entry.Name);
        }
        catch (Exception exception) when (exception is System.IO.IOException or UnauthorizedAccessException or InvalidOperationException or System.Security.SecurityException)
        {
            ShowMessage(exception.Message);
            Reload();
        }
    }

    // 改文件的操作：出错显示消息，不让异常冒出去。
    private void Edit(Action<WorkflowLibraryEntry> action)
    {
        if (!_canEdit || Selected is not { IsDeleted: false } entry) return;
        Guarded(() => action(entry));
    }

    private void Guarded(Action action)
    {
        try { action(); }
        catch (Exception exception) when (exception is System.IO.IOException or UnauthorizedAccessException or InvalidOperationException
                                          or ArgumentException or System.IO.InvalidDataException or System.Text.Json.JsonException)
        {
            ShowMessage(exception.Message);
            Reload();
        }
    }

    private void Done(string message, string? select = null)
    {
        ShowMessage(message);
        Reload();
        if (select is not null) ShowRows(select);
        FilesChanged?.Invoke(this, EventArgs.Empty);
    }

    private void Import()
    {
        if (!_canEdit) return;
        var dialog = new Microsoft.Win32.OpenFileDialog { Filter = "流程文件 (*.json)|*.json", CheckFileExists = true, Multiselect = true };
        if (dialog.ShowDialog(Ui.WindowOf(this)) != true) return;
        Guarded(() =>
        {
            var names = new List<string>();
            foreach (var file in dialog.FileNames)
                names.Add(_library.Import(file));
            Done("已导入 " + string.Join("、", names) + "（草稿，发布后才会加载）", names.LastOrDefault());
        });
    }

    private void Export()
    {
        if (Selected is not { IsDeleted: false } entry) return;
        var dialog = new Microsoft.Win32.SaveFileDialog { Filter = "流程文件 (*.json)|*.json", FileName = entry.Name + ".json", OverwritePrompt = true };
        if (dialog.ShowDialog(Ui.WindowOf(this)) != true) return;
        Guarded(() =>
        {
            _library.Export(entry.Name, dialog.FileName);
            ShowMessage($"已导出到 {dialog.FileName}");
        });
    }

    private void ShowHistory(WorkflowLibraryEntry entry)
    {
        var window = new WorkflowFlowHistoryWindow(_library, entry, _canEdit) { Owner = Ui.WindowOf(this) };
        window.ShowDialog();
        if (window.Restored is not { } version) return;
        Done($"{entry.Name} 的草稿已恢复成 v{version}：先在流程设计里看、试运行，确认后再发布；不要就放弃草稿", entry.Name);
        // 恢复的是草稿：直接打开给人看，确认是想要的再发布。
        OpenRequested?.Invoke(this, _library.DraftPathOf(entry.Name));
    }

    /// <summary>流程表的一行。</summary>
    private sealed class Row
    {
        public Row(WorkflowLibraryEntry entry, string? hostStatus)
        {
            Entry = entry;
            Status = entry.IsDeleted ? "已删除" : entry.Error is not null ? "读不出" : hostStatus ?? string.Empty;
            StatusTone = entry.IsDeleted ? WorkflowTone.Neutral
                : entry.Error is not null || Status.Contains("诊断") ? WorkflowTone.Error
                : Status.Contains("运行") || Status.Contains("生产") ? WorkflowTone.Success
                : WorkflowTone.Neutral;
            Draft = entry.IsDeleted ? string.Empty : !entry.IsPublished ? "未发布" : entry.HasDraft ? "有修改" : string.Empty;
            Tip = entry.Error ?? (entry.DraftModifiedUtc is { } draftTime
                ? "草稿保存于 " + draftTime.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)
                : null);
        }

        public WorkflowLibraryEntry Entry { get; }

        public string Name => Entry.Name;

        public string Status { get; }

        public WorkflowTone StatusTone { get; }

        public string Draft { get; }

        public WorkflowTone DraftTone => WorkflowTone.Warning;

        public string Version => Entry.Version == 0 ? "—" : "v" + Entry.Version.ToString(CultureInfo.InvariantCulture);

        public string Modified => Entry.ModifiedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

        public string ModifiedBy => Entry.ModifiedBy ?? string.Empty;

        public string Size => $"{Entry.NodeCount} / {Entry.ConnectionCount}";

        public string? Tip { get; }
    }
}

/// <summary>历史版本（每次发布一版）：列出版本，和已发布的（或上一版）比较，把所选版本恢复成草稿。</summary>
internal sealed class WorkflowFlowHistoryWindow : ModernWindow
{
    private readonly WorkflowFlowLibrary _library;
    private readonly WorkflowLibraryEntry _entry;
    private readonly DataGrid _versions = Ui.Table(("版本", nameof(VersionRow.Version), "70"), ("时间", nameof(VersionRow.Time), "150"),
        ("发布人", nameof(VersionRow.By), "120"), ("说明", nameof(VersionRow.Note), "*"));
    private readonly TextBox _diff = new()
    {
        IsReadOnly = true,
        TextWrapping = TextWrapping.NoWrap,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
        AcceptsReturn = true,
        VerticalContentAlignment = VerticalAlignment.Top
    };
    private readonly Button _compare;
    private readonly Button _comparePrevious;
    private readonly Button _restore;

    public WorkflowFlowHistoryWindow(WorkflowFlowLibrary library, WorkflowLibraryEntry entry, bool canEdit)
    {
        _library = library;
        _entry = entry;
        Title = $"历史版本 · {entry.Name}";
        Width = 820;
        Height = 560;
        MinWidth = 560;
        MinHeight = 360;
        ShowInTaskbar = false;
        ShowMinimize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        _diff.Styled("Modern.CodeBox");

        _restore = Ui.Primary("恢复成草稿", "restore", Restore);
        _compare = Ui.Button("和已发布的比较", null, () => { if (Selected is { } version) ShowDiff($"v{version.Version} → 已发布", version.Version, 0); });
        _comparePrevious = Ui.Button("和上一版比较", null, () =>
        {
            if (Selected is { } version && Previous(version) is { } previous) ShowDiff($"v{previous.Version} → v{version.Version}", previous.Version, version.Version);
        });

        var rows = library.GetVersions(entry.Name).Reverse().Select(version => new VersionRow(version)).ToArray();
        _versions.ItemsSource = rows;
        var grid = Ui.Grid("*", "*,auto,auto,220");
        grid.Margin = new Thickness(16, 12, 16, 8);
        grid.Children.Add(_versions.At(0, 0));
        grid.Children.Add(Ui.Splitter(vertical: false).At(1, 0));
        var buttons = Ui.Row(8, _restore, _compare, _comparePrevious);
        buttons.Margin = new Thickness(0, 0, 0, 8);
        grid.Children.Add(buttons.At(2, 0));
        grid.Children.Add(_diff.At(3, 0));
        Content = grid;
        var close = Ui.Button("关闭", null, Close);
        close.IsCancel = true;
        var footer = Ui.Row(8, close);
        footer.HorizontalAlignment = HorizontalAlignment.Right;
        footer.Margin = new Thickness(16, 10, 16, 12);
        Footer = footer;

        _compare.IsEnabled = entry.IsPublished;
        _restore.IsEnabled = false;
        _comparePrevious.IsEnabled = false;
        _versions.SelectionChanged += (_, _) =>
        {
            _comparePrevious.IsEnabled = Previous(Selected) is not null;
            _compare.IsEnabled = entry.IsPublished && Selected is not null;
            _restore.IsEnabled = canEdit && Selected is not null;
        };
        _diff.Text = rows.Length == 0 ? "还没有历史版本。每次发布会记一版。" : "选一个版本，再点“和已发布的比较”或“和上一版比较”。";
    }

    /// <summary>恢复到的版本；没恢复时为空。</summary>
    public int? Restored { get; private set; }

    private WorkflowLibraryVersion? Selected => (_versions.SelectedItem as VersionRow)?.Source;

    private WorkflowLibraryVersion? Previous(WorkflowLibraryVersion? version) =>
        version is null ? null : _library.GetVersions(_entry.Name).LastOrDefault(item => item.Version < version.Version);

    private void ShowDiff(string title, int older, int newer)
    {
        try
        {
            var diff = WorkflowFlowLibrary.Compare(_library.ReadContent(_entry.Name, older), _library.ReadContent(_entry.Name, newer));
            _diff.Text = WorkflowFlowComparisonText.Describe(title, diff);
        }
        catch (Exception exception) when (exception is System.IO.IOException or UnauthorizedAccessException or System.IO.InvalidDataException or System.Text.Json.JsonException)
        {
            _diff.Text = exception.Message;
        }
    }

    private void Restore()
    {
        if (Selected is not { } version) return;
        var replace = System.IO.File.Exists(_library.DraftPathOf(_entry.Name)) ? "现有的草稿会被替换。" : string.Empty;
        if (!WorkflowMessage.Confirm(this, $"把 v{version.Version} 恢复成 {_entry.Name} 的草稿？{replace}发布后才生效，正在跑的流程不受影响。", "恢复版本", "恢复")) return;
        try
        {
            _library.Restore(_entry.Name, version.Version);
            Restored = version.Version;
            Close();
        }
        catch (Exception exception) when (exception is System.IO.IOException or UnauthorizedAccessException or System.IO.InvalidDataException or System.Text.Json.JsonException)
        {
            _diff.Text = exception.Message;
        }
    }

    private sealed class VersionRow(WorkflowLibraryVersion source)
    {
        public WorkflowLibraryVersion Source { get; } = source;

        public string Version => "v" + Source.Version.ToString(CultureInfo.InvariantCulture);

        public string Time => Source.SavedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

        public string By => Source.SavedBy ?? string.Empty;

        public string Note => Source.Note ?? string.Empty;
    }
}
