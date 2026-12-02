using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ModernUI.Wpf;

namespace DP.WorkFlow.UI.Wpf;

/// <summary>
/// 统一的对话框窗口：ModernWindow 外观，内容区 + 底部“确定 / 取消”（可改文字、可加左侧按钮）。
/// <see cref="Validate"/> 返回 false 时不关闭（用于“未编译不能保存”这类检查）。
/// </summary>
public class WorkflowDialogWindow : ModernWindow
{
    private readonly SpacedPanel _leftButtons = new() { Spacing = 8, VerticalAlignment = VerticalAlignment.Center };

    /// <summary>创建对话框。</summary>
    /// <param name="owner">所属元素；可为空。</param>
    /// <param name="title">标题。</param>
    /// <param name="body">内容。</param>
    /// <param name="width">宽度。</param>
    /// <param name="height">高度；NaN 时按内容。</param>
    /// <param name="acceptText">确定按钮文字；为空时只有一个“关闭”按钮。</param>
    public WorkflowDialogWindow(DependencyObject? owner, string title, UIElement body, double width, double height, string? acceptText = "确定")
    {
        Title = title;
        Width = width;
        if (double.IsNaN(height)) SizeToContent = SizeToContent.Height;
        else Height = height;
        MinWidth = Math.Min(width, 420);
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        ShowMinimize = false;
        Owner = Ui.WindowOf(owner);
        if (Owner is null) WindowStartupLocation = WindowStartupLocation.CenterScreen;
        var content = new Border { Child = body, Padding = new Thickness(16, 12, 16, 4) };
        Content = content;
        AcceptButton = Ui.Primary(acceptText ?? "关闭", null, Accept);
        AcceptButton.IsDefault = acceptText is not null;
        CancelButton = Ui.Button("取消", null, () => DialogResult = false);
        CancelButton.IsCancel = true;
        if (acceptText is null)
        {
            CancelButton.Visibility = Visibility.Collapsed;
            AcceptButton.IsCancel = true;
        }
        var right = Ui.Row(8, AcceptButton, CancelButton);
        var footer = new DockPanel { Margin = new Thickness(16, 10, 16, 12), LastChildFill = false };
        footer.Children.Add(right.Dock(Dock.Right));
        footer.Children.Add(_leftButtons.Dock(Dock.Left));
        Footer = footer;
    }

    /// <summary>确定按钮。</summary>
    public Button AcceptButton { get; }

    /// <summary>取消按钮。</summary>
    public Button CancelButton { get; }

    /// <summary>点确定时的检查；返回 false 不关闭。</summary>
    public Func<bool>? Validate { get; set; }

    /// <summary>在底部左侧加按钮。</summary>
    /// <param name="element">按钮等。</param>
    public void AddFooterButton(UIElement element) => _leftButtons.Children.Add(element);

    private void Accept()
    {
        if (Validate?.Invoke() == false) return;
        // 非模态打开时不能设 DialogResult，直接关闭。
        try { DialogResult = true; }
        catch (InvalidOperationException) { Close(); }
    }
}

/// <summary>
/// 选择文件夹。.NET 8 的 WPF 用系统文件夹对话框；4.8 的 WPF 没有它，用打开文件对话框选中文件夹内的占位文件名，取其所在目录。
/// </summary>
public static class WorkflowFolderPicker
{
    /// <summary>显示选择文件夹对话框。</summary>
    /// <param name="owner">所属窗口；可以为空。</param>
    /// <param name="title">对话框标题。</param>
    /// <param name="initialDirectory">初始目录；不存在时由系统决定。</param>
    /// <param name="folder">选中的文件夹。</param>
    public static bool TrySelect(Window? owner, string title, string? initialDirectory, out string folder)
    {
        var initial = !string.IsNullOrWhiteSpace(initialDirectory) && System.IO.Directory.Exists(initialDirectory) ? initialDirectory! : string.Empty;
#if NETFRAMEWORK
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = title,
            CheckFileExists = false,
            CheckPathExists = true,
            ValidateNames = false,
            FileName = "选择此文件夹",
            InitialDirectory = initial
        };
        if (dialog.ShowDialog(owner) == true && System.IO.Path.GetDirectoryName(dialog.FileName) is { Length: > 0 } selected)
        {
            folder = selected;
            return true;
        }
#else
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = title, Multiselect = false, InitialDirectory = initial };
        if (dialog.ShowDialog(owner) == true)
        {
            folder = dialog.FolderName;
            return true;
        }
#endif
        folder = string.Empty;
        return false;
    }
}

/// <summary>
/// 绑定选择窗口：按来源节点 / 公共数据分组的树，可搜索（节点、成员、路径、类型）；
/// 右侧显示选中候选的来源、路径和类型；双击或回车确定。
/// </summary>
public sealed class WorkflowBindingSelectorWindow : WorkflowDialogWindow
{
    private readonly WorkflowBindingTreeModel _model = new();
    private readonly TreeView _tree = new();
    private readonly TextBlock _status = Ui.Caption();
    private readonly WorkflowFactList _details = new();
    private readonly WorkflowBindingKey? _current;
    private readonly TextBox _search = Ui.Search("搜索节点、成员、路径或类型", double.NaN);

    /// <summary>创建绑定选择窗口。</summary>
    /// <param name="candidates">兼容的绑定候选。</param>
    /// <param name="current">当前绑定（打开时选中）。</param>
    /// <param name="owner">所属元素。</param>
    public WorkflowBindingSelectorWindow(IEnumerable<WorkflowBindingCandidate> candidates, WorkflowBindingKey? current = null, DependencyObject? owner = null)
        : base(owner, "选择绑定", new Grid(), 760, 600)
    {
        _current = current;
        var body = (Grid)((Border)Content).Child;
        body.ColumnDefinitions.Add(new ColumnDefinition());
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(260) });
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        body.RowDefinitions.Add(new RowDefinition());
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _search.Margin = new Thickness(0, 0, 0, 8);
        body.Children.Add(_search.At(0, 0, 2));
        body.Children.Add(_tree.At(1, 0));
        var detailCard = Ui.Card("选中项", _details);
        detailCard.Margin = new Thickness(10, 0, 0, 0);
        body.Children.Add(detailCard.At(1, 1));
        _status.Margin = new Thickness(0, 8, 0, 0);
        body.Children.Add(_status.At(2, 0, 2));
        _search.TextChanged += (_, _) => _model.Search(_search.Text);
        _search.KeyDown += (_, e) => { if (e.Key == Key.Down) { (_tree.ItemContainerGenerator.ContainerFromIndex(0) as TreeViewItem)?.Focus(); e.Handled = true; } };
        _tree.MouseDoubleClick += (_, e) => { if ((_tree.SelectedItem as TreeViewItem)?.Tag is WorkflowBindingCandidate) { AcceptSelection(); e.Handled = true; } };
        _tree.KeyDown += (_, e) => { if (e.Key == Key.Enter) { AcceptSelection(); e.Handled = true; } };
        _tree.SelectedItemChanged += (_, _) => ShowDetails();
        Validate = () =>
        {
            if ((_tree.SelectedItem as TreeViewItem)?.Tag is not WorkflowBindingCandidate candidate) return false;
            SelectedCandidate = candidate;
            return true;
        };
        _model.Changed += (_, _) => Rebuild();
        _model.SetCandidates(candidates);
        Loaded += (_, _) => Keyboard.Focus(_search);
    }

    /// <summary>选中的候选（确定后有效）。</summary>
    public WorkflowBindingCandidate? SelectedCandidate { get; private set; }

    private void AcceptSelection()
    {
        if ((_tree.SelectedItem as TreeViewItem)?.Tag is not WorkflowBindingCandidate) return;
        AcceptButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
    }

    private void ShowDetails()
    {
        if ((_tree.SelectedItem as TreeViewItem)?.Tag is not WorkflowBindingCandidate candidate)
        {
            _details.Show(new[] { new WorkflowFact("选中一个成员", "") });
            AcceptButton.IsEnabled = false;
            return;
        }
        AcceptButton.IsEnabled = true;
        _details.Show(new[]
        {
            new WorkflowFact("来源", candidate.SourceKind == WorkflowBindingCandidateSourceKind.PublicData ? "公共数据" : candidate.SourceDisplayName ?? candidate.SourceNodeId),
            new WorkflowFact("路径", candidate.DisplayPath),
            new WorkflowFact("成员", candidate.MemberPath),
            new WorkflowFact("类型", WorkflowTypeText.Describe(candidate.ValueType)),
            new WorkflowFact("分类", candidate.Category ?? "—")
        });
    }

    private void Rebuild()
    {
        _tree.Items.Clear();
        TreeViewItem? selected = null;
        foreach (var root in _model.Roots)
            _tree.Items.Add(CreateItem(root, ref selected, depth: 0));
        if (selected is not null)
        {
            selected.IsSelected = true;
            selected.BringIntoView();
        }
        _status.Text = $"{_model.MatchCount} 个兼容候选" + (string.IsNullOrWhiteSpace(_model.SearchText) ? string.Empty : "（已按搜索过滤）");
        ShowDetails();
    }

    private TreeViewItem CreateItem(WorkflowBindingTreeNode source, ref TreeViewItem? selected, int depth)
    {
        var header = source.Candidate is { } candidate
            ? Ui.Row(8, Ui.Text(source.Label), Ui.Caption(WorkflowTypeText.Describe(candidate.ValueType)))
            : (UIElement)Ui.Bold(source.Label);
        var item = new TreeViewItem
        {
            Header = header,
            Tag = source.Candidate,
            IsExpanded = depth == 0 || source.Kind == WorkflowBindingTreeNodeKind.PublicDataGroup || !string.IsNullOrWhiteSpace(_model.SearchText)
        };
        var containsSelection = false;
        foreach (var child in source.Children)
        {
            var previous = selected;
            item.Items.Add(CreateItem(child, ref selected, depth + 1));
            if (!ReferenceEquals(previous, selected) && selected is not null) containsSelection = true;
        }
        if (source.Candidate?.ToBindingKey() == _current) selected = item;
        if (containsSelection) item.IsExpanded = true;
        return item;
    }
}

/// <summary>类型的简短中文说明（绑定选择、公共数据页用）。</summary>
internal static class WorkflowTypeText
{
    public static string Describe(Type? type)
    {
        if (type is null) return "—";
        var underlying = Nullable.GetUnderlyingType(type);
        if (underlying is not null) return Describe(underlying) + "?";
        if (type == typeof(string)) return "文本";
        if (type == typeof(bool)) return "布尔";
        if (type == typeof(int) || type == typeof(long) || type == typeof(short)) return "整数";
        if (type == typeof(double) || type == typeof(float) || type == typeof(decimal)) return "数值";
        if (type == typeof(DateTime) || type == typeof(DateTimeOffset)) return "时间";
        if (type.IsArray) return Describe(type.GetElementType()) + "[]";
        if (type.IsGenericType)
        {
            var name = type.Name;
            var tick = name.IndexOf('`');
            if (tick > 0) name = name.Substring(0, tick);
            return name + "<" + string.Join(", ", type.GetGenericArguments().Select(Describe)) + ">";
        }
        return type.Name;
    }
}
