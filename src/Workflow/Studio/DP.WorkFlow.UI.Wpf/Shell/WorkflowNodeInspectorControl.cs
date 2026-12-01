using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ModernUI.Wpf;

namespace DP.WorkFlow.UI.Wpf;

/// <summary>
/// 节点检查器（画布右侧）：节点头（图标、标题、类型 · 标识、运行状态），参数 / 输出 / 提示三个页签，底部“打开节点编辑”。
/// 跟随画布当前操作会话的单选节点；没选或多选时显示说明。
/// </summary>
public sealed class WorkflowNodeInspectorControl : Grid
{
    private readonly WorkflowNodeHeader _header = new();
    private readonly TabControl _tabs = new();
    private readonly TabItem _parametersPage = new() { Header = "参数" };
    private readonly TabItem _resultsPage = new() { Header = "输出" };
    private readonly TabItem _noticesPage = new() { Header = "提示" };
    private readonly DataGrid _notices = Ui.Table(("类别", nameof(NoticeRow.Category), "auto"), ("说明", nameof(NoticeRow.Message), "*"), ("次数", nameof(NoticeRow.Count), "auto"));
    private readonly ObservableCollection<NoticeRow> _noticeRows = new();
    private readonly Button _clearNotices = Ui.Link("确认并清除", "check");
    private readonly Button _openEditor = Ui.Button("打开节点编辑", "edit");
    private readonly EmptyState _empty = new()
    {
        Icon = "info",
        Title = "没有选中节点",
        Description = "在画布上选中一个节点，在这里修改参数。双击节点打开完整的节点编辑。"
    };
    private readonly DockPanel _body = new();
    private WorkflowDesignerSession? _session;
    private string? _nodeId;
    private WorkflowNodeResultPageModel? _resultModel;
    private long _noticeVersion = long.MinValue;

    /// <summary>创建检查器。</summary>
    /// <param name="properties">参数页使用的属性面板。</param>
    public WorkflowNodeInspectorControl(WorkflowPropertyPanel properties)
    {
        Properties = properties ?? throw new ArgumentNullException(nameof(properties));
        _parametersPage.Content = Properties;
        _notices.ItemsSource = _noticeRows;
        var noticeBody = new DockPanel();
        _clearNotices.HorizontalAlignment = HorizontalAlignment.Right;
        _clearNotices.Margin = new Thickness(0, 6, 0, 0);
        noticeBody.Children.Add(_clearNotices.Dock(Dock.Bottom));
        noticeBody.Children.Add(_notices);
        _noticesPage.Content = noticeBody;
        _tabs.Items.Add(_parametersPage);
        _tabs.Items.Add(_resultsPage);
        _tabs.Items.Add(_noticesPage);
        _openEditor.HorizontalAlignment = HorizontalAlignment.Stretch;
        var footer = new Border { Padding = new Thickness(0, 10, 0, 0), BorderThickness = new Thickness(0, 1, 0, 0), Child = _openEditor, Margin = new Thickness(0, 8, 0, 0) };
        footer.SetResourceReference(Border.BorderBrushProperty, ModernKeys.Line);
        _body.Children.Add(_header.Dock(Dock.Top));
        _body.Children.Add(footer.Dock(Dock.Bottom));
        _body.Children.Add(_tabs);
        Children.Add(_body);
        Children.Add(_empty);
        _openEditor.Click += (_, _) => { if (SelectedNode is { } node) EditRequested?.Invoke(this, node); };
        _clearNotices.Click += (_, _) =>
        {
            if (_session is not null && _nodeId is not null) _session.AcknowledgeNodeNotices(_nodeId);
            RefreshNotices(force: true);
        };
        WorkflowRefreshClock.Subscribe(this, () => RefreshNotices(force: false));
        Unloaded += (_, _) => DisposeResults();
        Loaded += (_, _) => ShowNode();
        ShowNode();
    }

    /// <summary>参数页的属性面板。</summary>
    public WorkflowPropertyPanel Properties { get; }

    /// <summary>当前显示的节点；没有时为空。</summary>
    public IWorkflowNodeModel? SelectedNode =>
        _session is null || _nodeId is null ? null : _session.Document.Nodes.FirstOrDefault(item => item.Node.Id == _nodeId)?.Node;

    /// <summary>点“打开节点编辑”时发生。</summary>
    public event EventHandler<IWorkflowNodeModel>? EditRequested;

    /// <summary>跟随的画布会话。</summary>
    public WorkflowDesignerSession? Session
    {
        get => _session;
        set
        {
            if (ReferenceEquals(_session, value)) return;
            if (_session is not null) _session.Changed -= OnSessionChanged;
            _session = value;
            if (_session is not null) _session.Changed += OnSessionChanged;
            Properties.Session = value;
            ShowNode();
        }
    }

    private void OnSessionChanged(object? sender, WorkflowDesignerChangedEventArgs e)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(() => OnSessionChanged(sender, e)));
            return;
        }
        switch (e.Kind)
        {
            case WorkflowDesignerChangeKind.Selection:
            case WorkflowDesignerChangeKind.Document when SelectedNode is null || CurrentId() != _nodeId:
                ShowNode();
                break;
            case WorkflowDesignerChangeKind.Document:
            case WorkflowDesignerChangeKind.Runtime:
                _header.Refresh();
                RefreshNotices(force: false);
                break;
        }
    }

    private string? CurrentId() => _session is { } session && session.SelectedNodeIds.Count == 1 ? session.SelectedNodeId : null;

    private void ShowNode()
    {
        var id = CurrentId();
        var changed = id != _nodeId;
        _nodeId = id;
        var node = SelectedNode;
        _body.Visibility = node is null ? Visibility.Collapsed : Visibility.Visible;
        _empty.Visibility = node is null ? Visibility.Visible : Visibility.Collapsed;
        _empty.Title = _session is { SelectedNodeIds.Count: > 1 } ? "选中了多个节点" : "没有选中节点";
        _header.Show(_session, node is null ? null : _nodeId);
        if (changed || node is null)
        {
            DisposeResults();
            if (node is not null && _session is not null)
            {
                _resultModel = new WorkflowNodeResultPageModel(_session, node.Id, _session);
                _resultsPage.Content = new WorkflowNodeResultsControl(_resultModel);
            }
        }
        RefreshNotices(force: true);
    }

    private void DisposeResults()
    {
        _resultsPage.Content = null;
        _resultModel?.Dispose();
        _resultModel = null;
    }

    private void RefreshNotices(bool force)
    {
        var version = _session?.NoticeVersion ?? -1;
        if (!force && version == _noticeVersion) return;
        _noticeVersion = version;
        var notices = _session is not null && _nodeId is not null ? _session.GetNodeNotices(_nodeId) : Array.Empty<WorkflowNotice>();
        _noticeRows.Clear();
        foreach (var notice in notices.Reverse())
            _noticeRows.Add(new NoticeRow(notice.Category, notice.Message, notice.Count.ToString(CultureInfo.InvariantCulture),
                notice.Timestamp.ToLocalTime().ToString("MM-dd HH:mm:ss", CultureInfo.InvariantCulture)));
        _noticesPage.Header = notices.Count == 0 ? "提示" : $"提示 ({notices.Count})";
        _clearNotices.IsEnabled = notices.Count > 0;
        _header.Refresh();
    }

    private sealed record NoticeRow(string Category, string Message, string Count, string Time);
}

/// <summary>检查器、节点编辑窗口顶部的节点头：图标、标题、类型 · 标识、运行状态胶囊。</summary>
internal sealed class WorkflowNodeHeader : Grid
{
    private readonly Border _iconBox = new() { Width = 36, Height = 36, Margin = new Thickness(0, 0, 10, 0) };
    private readonly Image _icon = new() { Width = 20, Height = 20 };
    private readonly TextBlock _title = Ui.Text(null, "Modern.Subtitle");
    private readonly TextBlock _type = Ui.Caption();
    private readonly Pill _badge = new() { ShowDot = true, VerticalAlignment = VerticalAlignment.Center };
    private WorkflowDesignerSession? _session;
    private string? _nodeId;

    public WorkflowNodeHeader()
    {
        Margin = new Thickness(0, 0, 0, 10);
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        ColumnDefinitions.Add(new ColumnDefinition());
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _iconBox.Back(ModernKeys.AccentSoft);
        _iconBox.SetResourceReference(Border.CornerRadiusProperty, ModernKeys.Radius);
        _iconBox.Child = _icon;
        Children.Add(_iconBox.At(0, 0));
        var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        _title.FontWeight = FontWeights.SemiBold;
        texts.Children.Add(_title);
        texts.Children.Add(_type);
        Children.Add(texts.At(0, 1));
        _badge.Margin = new Thickness(8, 0, 0, 0);
        Children.Add(_badge.At(0, 2));
        WorkflowWpfTheme.Changed += (_, _) => Refresh();
    }

    public void Show(WorkflowDesignerSession? session, string? nodeId)
    {
        _session = session;
        _nodeId = nodeId;
        Refresh();
    }

    public void Refresh()
    {
        if (_session is not { } session || _nodeId is null
            || session.Document.Nodes.FirstOrDefault(item => item.Node.Id == _nodeId)?.Node is not { } node)
        {
            Visibility = Visibility.Collapsed;
            return;
        }
        Visibility = Visibility.Visible;
        _title.Text = node.Title;
        var type = session.Catalog.TryGet(node.NodeType, out var descriptor) && descriptor?.DisplayName is { } name ? name : node.NodeType;
        _type.Text = type + " · " + node.Id;
        _type.ToolTip = _type.Text;
        var (text, tone) = Badge(session.GetNodeRuntimeInfo(node.Id));
        _badge.Content = text;
        _badge.Kind = WorkflowTones.Kind(tone);
        var accent = WorkflowWpfTheme.Palette.ButtonFill;
        var drawing = new DrawingGroup();
        using (var context = drawing.Open())
        {
            context.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, 24, 24));
            var bounds = new WorkflowDesignerRect(0, 0, 24, 24);
            context.DrawGeometry(null, WorkflowDesignerControl.IconPen(accent, 24), WorkflowDesignerControl.IconGeometry(session.GetNodeIcon(node), bounds));
        }
        _icon.Source = new DrawingImage(drawing);
    }

    private static (string Text, WorkflowTone Tone) Badge(WorkflowNodeRuntimeInfo? info) => info?.State switch
    {
        E_NodeState.Completed => ("成功", WorkflowTone.Success),
        E_NodeState.Failed => ("失败", WorkflowTone.Error),
        E_NodeState.Running => ("运行中", WorkflowTone.Accent),
        E_NodeState.Canceled => ("已取消", WorkflowTone.Warning),
        _ => ("未运行", WorkflowTone.Neutral)
    };
}
