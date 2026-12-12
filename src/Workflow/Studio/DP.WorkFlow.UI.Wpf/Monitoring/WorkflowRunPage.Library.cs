using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using DP.WorkFlow.Persistence.Json;
using ModernUI.Wpf;

namespace DP.WorkFlow.UI.Wpf;

/// <summary>
/// 运行页里的流程库：左边列表列出流程目录里的全部流程（含只有草稿、没加载、已删除的），和运行中心的流程按流程名对上，
/// 已加载的带运行状态和单独启停；所选流程上方一排库操作（打开设计、发布、更多）。新建、导入在列表右上角。
/// </summary>
/// <remarks>
/// 设计页编辑的是草稿；新建、复制、导入、恢复也都落成草稿。发布才替换正式文件并记一版（见 <see cref="WorkflowFlowLibrary"/>）。
/// 会改文件的操作在 <see cref="CanEdit"/> 为假时灰掉；改完发 <see cref="FilesChanged"/>，宿主据此重新加载到运行。
/// 列文件是 I/O：只在强制刷新（切到本页）、操作之后、点“刷新”时列，不在每秒刷新里列。
/// </remarks>
public sealed partial class WorkflowRunPage
{
    // 只在运行中心里、不在流程库里的流程（宿主从别处加载的），标识加前缀，免得和库里的文件名撞上。
    private const string RunOnlyPrefix = "\u0001run:";

    private readonly WorkflowFlowLibrary? _library;
    private readonly TextBox _search = Ui.Search("搜索流程", double.NaN);
    private readonly DockPanel _libraryBar = new() { Margin = new Thickness(0, 0, 0, 10), LastChildFill = true };
    private readonly TextBlock _libraryInfo = Ui.Muted();
    private readonly MenuItem _showDeleted = new() { Header = "显示已删除", IsCheckable = true };
    private readonly ContextMenu _listMenu = new();
    private readonly ContextMenu _moreMenu = new();
    private Button? _new;
    private Button? _import;
    private Button? _open;
    private Button? _publish;
    private Button? _more;
    private MenuItem? _changes;
    private MenuItem? _discard;
    private MenuItem? _history;
    private MenuItem? _copy;
    private MenuItem? _rename;
    private MenuItem? _export;
    private MenuItem? _delete;
    private IReadOnlyList<WorkflowLibraryEntry> _entries = Array.Empty<WorkflowLibraryEntry>();
    private Dictionary<string, FlowItem> _items = new(StringComparer.Ordinal);
    private bool _canEdit = true;

    /// <summary>流程库；为空时运行页只列运行中心里的流程，没有库操作。</summary>
    public WorkflowFlowLibrary? Library => _library;

    /// <summary>发布 / 放弃草稿用的发布器（有流程库时才有）：宿主在上面设置检查、准入和操作人。</summary>
    public WorkflowDraftPublisher? Publisher { get; }

    /// <summary>当前操作人（记进版本）；为空时不记。</summary>
    public Func<string?>? CurrentUser
    {
        get => Publisher?.CurrentUser;
        set { if (Publisher is not null) Publisher.CurrentUser = value; }
    }

    /// <summary>库里的流程对应的运行中心流程名；为空时用已发布文件里写的流程名。必须快速、无 I/O。</summary>
    public Func<WorkflowLibraryEntry, string?>? RunNameOf { get; set; }

    /// <summary>流程加载时的问题（例如“有诊断”）；为空表示没问题。必须快速、无 I/O。</summary>
    public Func<WorkflowLibraryEntry, string?>? IssueOf { get; set; }

    /// <summary>是否允许改文件（新建、复制、改名、删除、导入、发布、放弃草稿、恢复）；宿主按权限和整线状态设置。</summary>
    public bool CanEdit
    {
        get => _canEdit;
        set
        {
            if (_canEdit == value) return;
            _canEdit = value;
            UpdateLibraryCommands();
        }
    }

    /// <summary>请求在设计页打开一个流程（界面线程）；参数是已发布的文件路径，从没发布过的流程是草稿路径。</summary>
    public event EventHandler<string>? OpenRequested;

    /// <summary>请求新建流程（界面线程）；宿主在设计页里新建，因为新流程要有入口节点。</summary>
    public event EventHandler? NewRequested;

    /// <summary>流程文件被本页改了（复制、改名、删除、导入、恢复、发布、放弃草稿）之后发生。</summary>
    public event EventHandler? FilesChanged;

    /// <summary>重新列流程目录。</summary>
    public void ReloadLibrary()
    {
        if (_library is null) return;
        try { _entries = _library.List(_showDeleted.IsChecked); }
        catch (Exception exception) when (exception is System.IO.IOException or UnauthorizedAccessException)
        {
            _entries = Array.Empty<WorkflowLibraryEntry>();
            ShowMessage(exception.Message);
        }
        RefreshFlows();
    }

    // 列表右上角：新建、导入、⋯（显示已删除、刷新）；所选流程上方：打开设计、发布、更多 ▾ 和版本信息。
    private void BuildLibraryParts()
    {
        _new = Ui.IconButton("plus", "新建流程", () => NewRequested?.Invoke(this, EventArgs.Empty));
        _import = Ui.IconButton("upload", "导入流程…", Import);
        Button? list = null;
        list = Ui.IconButton("more", "更多", () => Ui.ShowMenu(list!, _listMenu));
        _showDeleted.Click += (_, _) => ReloadLibrary();
        _listMenu.Items.Add(_showDeleted);
        _listMenu.Items.Add(Ui.MenuItem("刷新", ReloadLibrary, "refresh"));
        _flowsCard.Tools = Ui.Row(2, _new, _import, list);

        _open = Ui.Primary("打开设计", "edit", OpenSelected);
        _publish = Ui.Button("发布…", "upload", async () => await PublishAsync());
        _more = Ui.Link("更多 ▾", null, () => Ui.ShowMenu(_more!, _moreMenu));
        _changes = Ui.MenuItem("查看修改", ShowChanges, "search");
        _discard = Ui.MenuItem("放弃草稿…", async () => await DiscardAsync(), "undo");
        _history = Ui.MenuItem("历史版本…", () => { if (SelectedEntry is { } entry) ShowHistory(entry); }, "clock");
        _copy = Ui.MenuItem("复制为新流程", () => Edit(entry => Done($"已复制为 {_library!.Duplicate(entry.Name)}（草稿，发布后才会加载）")), "copy");
        _rename = Ui.MenuItem("改名…", () => Edit(entry =>
        {
            if (WorkflowInputDialog.Ask(this, "改名", "新名字（也是流程名）：", entry.Name, 100) is not { } name || name == entry.Name) return;
            _library!.Rename(entry.Name, name);
            Done($"{entry.Name} 已改名为 {name}", name);
        }), "name");
        _export = Ui.MenuItem("导出…", Export, "download");
        _delete = Ui.MenuItem("删除…", () => Edit(entry =>
        {
            if (!WorkflowMessage.Confirm(this, $"删除流程 {entry.Name}（连同草稿）？已发布的版本历史会保留，之后可以从历史版本恢复。", "删除流程", "删除", danger: true)) return;
            _library!.Delete(entry.Name, CurrentUser?.Invoke());
            Done($"已删除 {entry.Name}");
        }), "delete");
        foreach (var item in new object[] { _changes, _discard, _history, new Separator(), _copy, _rename, _export, new Separator(), _delete })
            _moreMenu.Items.Add(item);

        _libraryInfo.Margin = new Thickness(12, 0, 0, 0);
        _libraryInfo.HorizontalAlignment = HorizontalAlignment.Right;
        _libraryBar.Children.Add(Ui.Row(8, _open, _publish, _more).Dock(Dock.Left));
        _libraryBar.Children.Add(_libraryInfo);
        _flows.ItemActivated += (_, _) => OpenSelected();
    }

    private WorkflowLibraryEntry? SelectedEntry =>
        _flows.SelectedKey is string key && _items.TryGetValue(key, out var item) ? item.Entry : null;

    // 库里的流程按名字列在前面（和运行中心对上的带运行状态），只在运行中心里的跟在后面。
    private IReadOnlyList<FlowItem> MergeFlows(IReadOnlyList<WorkflowRunCenterFlowRow> rows)
    {
        var running = rows.ToDictionary(row => row.Name, StringComparer.Ordinal);
        var claimed = new HashSet<string>(StringComparer.Ordinal);
        var items = new List<FlowItem>();
        if (_library is not null)
        {
            foreach (var entry in _entries)
            {
                var runName = entry.IsDeleted ? null : RunNameOf is { } map ? map(entry) : entry.IsPublished ? entry.FlowName : null;
                var row = runName is not null && running.TryGetValue(runName, out var found) ? found : null;
                if (row is not null) claimed.Add(row.Name);
                items.Add(new FlowItem(entry.Name, entry, row));
            }
        }
        items.AddRange(rows.Where(row => !claimed.Contains(row.Name)).Select(row => new FlowItem(RunOnlyPrefix + row.Name, null, row)));
        var keyword = _search.Text.Trim();
        return keyword.Length == 0 ? items : items.Where(item =>
            item.Title.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0
            || (item.Entry?.FlowName?.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) ?? -1) >= 0
            || (item.Entry?.ModifiedBy?.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) ?? -1) >= 0).ToArray();
    }

    private WorkflowListItem ToListItem(FlowItem item)
    {
        var row = item.Row;
        var entry = item.Entry;
        var parts = new List<string>();
        WorkflowTone tone;
        if (row is not null)
        {
            parts.Add(row.StateText);
            if (row.NoticeCount > 0) parts.Add($"提示 {row.NoticeCount}");
            if (row.RecoveryRound > 0) parts.Add($"恢复 {row.RecoveryRound} 轮");
            if (row.RecordingText.Length > 0) parts.Add(row.RecordingText);
            tone = StateTone(row);
        }
        else if (entry is null) tone = WorkflowTone.Neutral;
        else if (entry.IsDeleted) { parts.Add("已删除"); tone = WorkflowTone.Neutral; }
        else if (entry.Error is not null) { parts.Add("读不出"); tone = WorkflowTone.Error; }
        else { parts.Add(entry.IsPublished ? "未加载" : "未发布"); tone = WorkflowTone.Neutral; }
        if (entry is { IsDeleted: false, Error: null } && IssueOf?.Invoke(entry) is { Length: > 0 } issue)
        {
            parts.Add(issue);
            tone = WorkflowTone.Error;
        }
        if (entry is { IsDeleted: false, IsPublished: true, HasDraft: true }) parts.Add("有未发布的修改");
        var active = row is not null && row.State is E_WorkflowExecutionState.Running or E_WorkflowExecutionState.Paused;
        return new WorkflowListItem(item.Key, item.Title, string.Join(" · ", parts), tone,
            Badge: row is { InFault: true } ? "故障" : null, BadgeTone: WorkflowTone.Error,
            // 没有操作权限的人、没加载的流程不显示单独启停按钮（不是灰掉）。
            Action: row is null || !CanOperate ? null : active ? "stop" : "play",
            ActionText: active ? "停止这个流程" : "启动这个流程",
            SubtitleTone: tone is WorkflowTone.Error or WorkflowTone.Warning ? tone : WorkflowTone.Neutral);
    }

    private void UpdateLibraryCommands()
    {
        if (_library is null || _open is null) return;
        var entry = SelectedEntry;
        _libraryBar.Visibility = entry is null ? Visibility.Collapsed : Visibility.Visible;
        ShowLibraryInfo(entry);
        var live = entry is { IsDeleted: false };
        _open.IsEnabled = live && entry!.Error is null;
        _new!.IsEnabled = _canEdit;
        _import!.IsEnabled = _canEdit;
        _copy!.IsEnabled = _canEdit && live;
        _rename!.IsEnabled = _canEdit && live;
        _delete!.IsEnabled = _canEdit && live;
        _export!.IsEnabled = live;
        _history!.IsEnabled = entry is not null;
        var hasDraft = live && (entry!.HasDraft || !entry.IsPublished);
        _changes!.IsEnabled = hasDraft;
        _publish!.IsEnabled = _canEdit && hasDraft && entry!.Error is null;
        _discard!.IsEnabled = _canEdit && hasDraft;
        _more!.IsEnabled = entry is not null;
    }

    // 版本、发布人、修改时间一行；文件、流程名、节点数放在悬停里。
    private void ShowLibraryInfo(WorkflowLibraryEntry? entry)
    {
        if (entry is null)
        {
            _libraryInfo.Text = string.Empty;
            _libraryInfo.ToolTip = null;
            return;
        }
        var parts = new List<string> { entry.Version == 0 ? "未发布" : "v" + entry.Version.ToString(CultureInfo.InvariantCulture) };
        if (entry.ModifiedBy is { Length: > 0 } by) parts.Add(by);
        parts.Add(entry.ModifiedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture));
        _libraryInfo.Text = string.Join(" · ", parts);
        var tip = new List<string>
        {
            "文件：" + (entry.FilePath is null ? "未发布" : System.IO.Path.GetFileName(entry.FilePath)),
            "流程名：" + (entry.FlowName ?? "—"),
            $"节点 / 连线：{entry.NodeCount} / {entry.ConnectionCount}"
        };
        if (entry.DraftModifiedUtc is { } draft) tip.Add("草稿保存于 " + draft.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture));
        if (entry.Error is not null) tip.Add("错误：" + entry.Error);
        _libraryInfo.ToolTip = string.Join(Environment.NewLine, tip);
    }

    private void OpenSelected()
    {
        if (_library is not null && SelectedEntry is { IsDeleted: false, Error: null } entry)
            OpenRequested?.Invoke(this, entry.FilePath ?? _library.DraftPathOf(entry.Name));
    }

    private void ShowChanges()
    {
        if (Publisher is null || SelectedEntry is not { IsDeleted: false } entry) return;
        Guarded(() => WorkflowTextWindow.Show(this, $"没发布的修改 · {entry.Name}", Publisher.DescribeChanges(entry.Name)));
    }

    private async Task PublishAsync()
    {
        if (!_canEdit || Publisher is null || SelectedEntry is not { IsDeleted: false } entry) return;
        try
        {
            if (await WorkflowPublishWindow.RunAsync(this, Publisher, entry.Name).ConfigureAwait(true) is { } version)
                Done($"{entry.Name} 已发布为 {WorkflowPublishWindow.Describe(version)}", entry.Name);
        }
        catch (Exception exception) when (exception is System.IO.IOException or UnauthorizedAccessException or InvalidOperationException
                                          or System.IO.InvalidDataException or System.Text.Json.JsonException or System.Security.SecurityException)
        {
            ShowMessage(exception.Message);
            ReloadLibrary();
        }
    }

    private async Task DiscardAsync()
    {
        if (!_canEdit || Publisher is null || SelectedEntry is not { IsDeleted: false } entry) return;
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
            ReloadLibrary();
        }
    }

    // 改文件的操作：出错显示消息，不让异常冒出去。
    private void Edit(Action<WorkflowLibraryEntry> action)
    {
        if (!_canEdit || _library is null || SelectedEntry is not { IsDeleted: false } entry) return;
        Guarded(() => action(entry));
    }

    private void Guarded(Action action)
    {
        try { action(); }
        catch (Exception exception) when (exception is System.IO.IOException or UnauthorizedAccessException or InvalidOperationException
                                          or ArgumentException or System.IO.InvalidDataException or System.Text.Json.JsonException)
        {
            ShowMessage(exception.Message);
            ReloadLibrary();
        }
    }

    private void Done(string message, string? select = null)
    {
        ShowMessage(message);
        ReloadLibrary();
        if (select is not null) _flows.SelectedKey = select;
        FilesChanged?.Invoke(this, EventArgs.Empty);
    }

    private void Import()
    {
        if (!_canEdit || _library is null) return;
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
        if (_library is null || SelectedEntry is not { IsDeleted: false } entry) return;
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
        if (_library is null) return;
        var window = new WorkflowFlowHistoryWindow(_library, entry, _canEdit) { Owner = Ui.WindowOf(this) };
        window.ShowDialog();
        if (window.Restored is not { } version) return;
        Done($"{entry.Name} 的草稿已恢复成 v{version}：先在流程设计里看、试运行，确认后再发布；不要就放弃草稿", entry.Name);
        // 恢复的是草稿：直接打开给人看，确认是想要的再发布。
        OpenRequested?.Invoke(this, _library.DraftPathOf(entry.Name));
    }

    /// <summary>列表里的一个流程：库里的文件（可能没加载）和 / 或运行中心里的流程。</summary>
    private sealed record FlowItem(string Key, WorkflowLibraryEntry? Entry, WorkflowRunCenterFlowRow? Row)
    {
        public string Title => Entry?.Name ?? Row!.Name;

        public string? RunName => Row?.Name;
    }
}
