using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using ModernUI.Wpf;

namespace DP.WorkFlow.UI.Wpf;

/// <summary>状态色调：中性、强调、成功、警告、错误。颜色取 ModernUI 当前主题。</summary>
public enum WorkflowTone
{
    /// <summary>中性灰。</summary>
    Neutral,
    /// <summary>强调色。</summary>
    Accent,
    /// <summary>成功 / 运行。</summary>
    Success,
    /// <summary>警告 / 暂停 / 提示。</summary>
    Warning,
    /// <summary>错误 / 故障。</summary>
    Error
}

/// <summary>色调对应的 ModernUI 资源键。</summary>
public static class WorkflowTones
{
    /// <summary>文字 / 圆点颜色的资源键。</summary>
    /// <param name="tone">色调。</param>
    public static string Fore(WorkflowTone tone) => tone switch
    {
        WorkflowTone.Accent => ModernKeys.Accent,
        WorkflowTone.Success => ModernKeys.Success,
        WorkflowTone.Warning => ModernKeys.Warning,
        WorkflowTone.Error => ModernKeys.Error,
        _ => ModernKeys.TextMuted
    };

    /// <summary>浅底颜色的资源键。</summary>
    /// <param name="tone">色调。</param>
    public static string Back(WorkflowTone tone) => tone switch
    {
        WorkflowTone.Accent => ModernKeys.AccentSoft,
        WorkflowTone.Success => ModernKeys.SuccessSurface,
        WorkflowTone.Warning => ModernKeys.WarningSurface,
        WorkflowTone.Error => ModernKeys.ErrorSurface,
        _ => ModernKeys.SurfaceAlt
    };

    /// <summary>对应的 ModernUI 状态类别（胶囊、信息条、指标用）。</summary>
    /// <param name="tone">色调。</param>
    public static StatusKind Kind(WorkflowTone tone) => tone switch
    {
        WorkflowTone.Accent => StatusKind.Info,
        WorkflowTone.Success => StatusKind.Success,
        WorkflowTone.Warning => StatusKind.Warning,
        WorkflowTone.Error => StatusKind.Error,
        _ => StatusKind.Neutral
    };
}

/// <summary>构建界面元素的小工具：颜色、字号都挂到 ModernUI 资源上，换主题时自动跟随。</summary>
internal static class Ui
{
    public static T Fore<T>(this T element, string key) where T : FrameworkElement
    {
        element.SetResourceReference(TextElement.ForegroundProperty, key);
        return element;
    }

    public static T Back<T>(this T element, string key) where T : FrameworkElement
    {
        switch (element)
        {
            case Control control: control.SetResourceReference(Control.BackgroundProperty, key); break;
            case Border border: border.SetResourceReference(Border.BackgroundProperty, key); break;
            case Panel panel: panel.SetResourceReference(Panel.BackgroundProperty, key); break;
            case TextBlock text: text.SetResourceReference(TextBlock.BackgroundProperty, key); break;
        }
        return element;
    }

    public static T Styled<T>(this T element, string key) where T : FrameworkElement
    {
        element.SetResourceReference(FrameworkElement.StyleProperty, key);
        return element;
    }

    public static T Tip<T>(this T element, string? tip) where T : FrameworkElement
    {
        element.ToolTip = string.IsNullOrEmpty(tip) ? null : tip;
        return element;
    }

    public static T At<T>(this T element, int row, int column = 0, int columnSpan = 1, int rowSpan = 1) where T : UIElement
    {
        System.Windows.Controls.Grid.SetRow(element, row);
        System.Windows.Controls.Grid.SetColumn(element, column);
        if (columnSpan > 1) System.Windows.Controls.Grid.SetColumnSpan(element, columnSpan);
        if (rowSpan > 1) System.Windows.Controls.Grid.SetRowSpan(element, rowSpan);
        return element;
    }

    public static T Dock<T>(this T element, System.Windows.Controls.Dock dock) where T : UIElement
    {
        DockPanel.SetDock(element, dock);
        return element;
    }

    public static TextBlock Text(string? text = null, string? style = null, bool wrap = false)
    {
        var block = new TextBlock
        {
            Text = text ?? string.Empty,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = wrap ? TextTrimming.None : TextTrimming.CharacterEllipsis,
            TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap
        };
        if (style is not null) block.Styled(style);
        else block.Fore(ModernKeys.Text);
        return block;
    }

    public static TextBlock Muted(string? text = null, bool wrap = false) => Text(text, "Modern.Muted", wrap);

    public static TextBlock Caption(string? text = null, bool wrap = false) => Text(text, "Modern.Caption", wrap);

    public static TextBlock Bold(string? text = null)
    {
        var block = Text(text);
        block.FontWeight = FontWeights.SemiBold;
        return block;
    }

    public static Button Button(string? text, string? icon = null, Action? click = null, string? style = null, string? tip = null)
    {
        var button = new Button { Content = text };
        if (icon is not null) Modern.SetIcon(button, icon);
        if (style is not null) button.Styled(style);
        if (click is not null) button.Click += (_, _) => click();
        if (tip is not null) button.ToolTip = tip;
        return button;
    }

    public static Button Primary(string text, string? icon = null, Action? click = null) => Button(text, icon, click, "Modern.PrimaryButton");

    public static Button Danger(string text, string? icon = null, Action? click = null) => Button(text, icon, click, "Modern.DangerButton");

    public static Button Link(string text, string? icon = null, Action? click = null) => Button(text, icon, click, "Modern.TextButton");

    public static Button IconButton(string icon, string tip, Action? click = null) => Button(null, icon, click, "Modern.IconButton", tip);

    public static ToggleButton Toggle(string text, string? icon = null)
    {
        var toggle = new ToggleButton { Content = text };
        if (icon is not null) Modern.SetIcon(toggle, icon);
        return toggle;
    }

    public static CheckBox Switch(string text)
    {
        var box = new CheckBox { Content = text, VerticalAlignment = VerticalAlignment.Center };
        return box.Styled("Modern.Switch");
    }

    public static TextBox Search(string placeholder, double width = 200)
    {
        var box = new TextBox { Width = width, VerticalAlignment = VerticalAlignment.Center };
        Modern.SetPlaceholder(box, placeholder);
        Modern.SetIcon(box, "search");
        return box;
    }

    public static Border Separator(bool vertical = true)
    {
        var line = new Border
        {
            Width = vertical ? 1 : double.NaN,
            Height = vertical ? double.NaN : 1,
            Margin = vertical ? new Thickness(6, 6, 6, 6) : new Thickness(0, 6, 0, 6)
        };
        return line.Back(ModernKeys.Line);
    }

    public static SpacedPanel Row(double spacing = 8, params UIElement[] children)
    {
        var panel = new SpacedPanel { Spacing = spacing, VerticalAlignment = VerticalAlignment.Center };
        foreach (var child in children) panel.Children.Add(child);
        return panel;
    }

    public static SpacedPanel Column(double spacing = 8, params UIElement[] children)
    {
        var panel = new SpacedPanel { Spacing = spacing, Orientation = Orientation.Vertical };
        foreach (var child in children) panel.Children.Add(child);
        return panel;
    }

    /// <summary>卡片：标题、副标题、右上角工具和内容。</summary>
    public static Card Card(string? title, UIElement content, string? subtitle = null, object? tools = null, Thickness? padding = null)
    {
        var card = new Card { Header = title, Subtitle = subtitle, Tools = tools, Content = content };
        if (padding is { } value) card.Padding = value;
        return card;
    }

    public static Grid Grid(string columns, string rows = "*")
    {
        var grid = new Grid();
        foreach (var column in columns.Split(','))
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = Length(column.Trim()) });
        foreach (var row in rows.Split(','))
            grid.RowDefinitions.Add(new RowDefinition { Height = Length(row.Trim()) });
        return grid;
    }

    public static GridLength Length(string value) =>
        value == "auto" ? GridLength.Auto
        : value.EndsWith("*", StringComparison.Ordinal)
            ? new GridLength(value.Length == 1 ? 1 : double.Parse(value.TrimEnd('*'), System.Globalization.CultureInfo.InvariantCulture), GridUnitType.Star)
            : new GridLength(double.Parse(value, System.Globalization.CultureInfo.InvariantCulture));

    public static GridSplitter Splitter(bool vertical = true)
    {
        var splitter = new GridSplitter
        {
            Width = vertical ? 8 : double.NaN,
            Height = vertical ? double.NaN : 8,
            HorizontalAlignment = vertical ? HorizontalAlignment.Center : HorizontalAlignment.Stretch,
            VerticalAlignment = vertical ? VerticalAlignment.Stretch : VerticalAlignment.Center,
            ResizeBehavior = GridResizeBehavior.PreviousAndNext,
            Background = Brushes.Transparent,
            Focusable = false
        };
        return splitter;
    }

    public static DataGrid Table(params (string Header, string Path, string Width)[] columns)
    {
        var grid = new DataGrid
        {
            AutoGenerateColumns = false,
            IsReadOnly = true,
            CanUserAddRows = false,
            CanUserDeleteRows = false,
            CanUserResizeRows = false,
            SelectionMode = DataGridSelectionMode.Single,
            HeadersVisibility = DataGridHeadersVisibility.Column
        };
        foreach (var (header, path, width) in columns)
            grid.Columns.Add(Column(header, path, width));
        return grid;
    }

    public static DataGridTextColumn Column(string header, string path, string width = "*")
    {
        var column = new DataGridTextColumn
        {
            Header = header,
            Binding = new Binding(path) { Mode = BindingMode.OneWay },
            Width = width == "auto" ? DataGridLength.Auto
                : width.EndsWith("*", StringComparison.Ordinal)
                    ? new DataGridLength(width.Length == 1 ? 1 : double.Parse(width.TrimEnd('*'), System.Globalization.CultureInfo.InvariantCulture), DataGridLengthUnitType.Star)
                    : new DataGridLength(double.Parse(width, System.Globalization.CultureInfo.InvariantCulture))
        };
        var style = new Style(typeof(TextBlock));
        style.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis));
        style.Setters.Add(new Setter(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center));
        column.ElementStyle = style;
        return column;
    }

    /// <summary>打开右键 / 下拉菜单，放在 <paramref name="target"/> 下方。</summary>
    public static void ShowMenu(FrameworkElement target, ContextMenu menu)
    {
        menu.PlacementTarget = target;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    public static MenuItem MenuItem(string header, Action click, string? icon = null, bool enabled = true)
    {
        var item = new MenuItem { Header = header, IsEnabled = enabled };
        if (icon is not null) item.Icon = new Icon { Kind = icon, Width = 14, Height = 14 };
        item.Click += (_, _) => click();
        return item;
    }

    public static Window? WindowOf(DependencyObject? element) => element is null ? null : Window.GetWindow(element);

    public static void Run(FrameworkElement owner, Action action, Action<string>? error = null)
    {
        try { action(); }
        catch (Exception exception) when (exception is InvalidOperationException or ArgumentException or System.IO.IOException or UnauthorizedAccessException or FormatException)
        {
            if (error is not null) error(exception.Message);
            else WorkflowMessage.Error(owner, exception.Message);
        }
    }
}

/// <summary>统一的消息框（ModernWindow 风格，跟随主题）。</summary>
public static class WorkflowMessage
{
    /// <summary>显示错误。</summary>
    /// <param name="owner">所属元素。</param>
    /// <param name="message">内容。</param>
    /// <param name="title">标题。</param>
    public static void Error(DependencyObject? owner, string message, string title = "无法完成操作") =>
        Show(owner, title, message, StatusKind.Error, "确定", null);

    /// <summary>显示一般提示。</summary>
    /// <param name="owner">所属元素。</param>
    /// <param name="message">内容。</param>
    /// <param name="title">标题。</param>
    public static void Info(DependencyObject? owner, string message, string title = "提示") =>
        Show(owner, title, message, StatusKind.Info, "确定", null);

    /// <summary>确认；返回 true 表示用户选了 <paramref name="confirm"/>。</summary>
    /// <param name="owner">所属元素。</param>
    /// <param name="message">内容。</param>
    /// <param name="title">标题。</param>
    /// <param name="confirm">确认按钮文字。</param>
    /// <param name="danger">确认按钮是否用危险色。</param>
    public static bool Confirm(DependencyObject? owner, string message, string title, string confirm = "确定", bool danger = false) =>
        Show(owner, title, message, danger ? StatusKind.Error : StatusKind.Warning, confirm, "取消", danger) == true;

    /// <summary>三选一：返回 true（是）、false（否）或 null（取消）。</summary>
    /// <param name="owner">所属元素。</param>
    /// <param name="message">内容。</param>
    /// <param name="title">标题。</param>
    /// <param name="yes">“是”按钮文字。</param>
    /// <param name="no">“否”按钮文字。</param>
    public static bool? Ask(DependencyObject? owner, string message, string title, string yes, string no)
    {
        var window = Create(owner, title, message, StatusKind.Warning);
        bool? result = null;
        var footer = (SpacedPanel)window.Footer!;
        footer.Children.Add(Ui.Primary(yes, null, () => { result = true; window.Close(); }));
        footer.Children.Add(Ui.Button(no, null, () => { result = false; window.Close(); }));
        footer.Children.Add(Ui.Button("取消", null, window.Close));
        window.ShowDialog();
        return result;
    }

    private static bool? Show(DependencyObject? owner, string title, string message, StatusKind kind, string ok, string? cancel, bool danger = false)
    {
        var window = Create(owner, title, message, kind);
        var footer = (SpacedPanel)window.Footer!;
        var accept = danger ? Ui.Danger(ok, null, () => window.DialogResult = true) : Ui.Primary(ok, null, () => window.DialogResult = true);
        accept.IsDefault = true;
        footer.Children.Add(accept);
        if (cancel is not null)
        {
            var dismiss = Ui.Button(cancel, null, () => window.DialogResult = false);
            dismiss.IsCancel = true;
            footer.Children.Add(dismiss);
        }
        return window.ShowDialog();
    }

    private static ModernWindow Create(DependencyObject? owner, string title, string message, StatusKind kind)
    {
        var icon = kind switch { StatusKind.Error => "error", StatusKind.Warning => "warning", _ => "info" };
        var glyph = new Icon { Kind = icon, Width = 22, Height = 22, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 1, 12, 0) };
        glyph.SetResourceReference(Icon.ForegroundProperty, kind switch
        {
            StatusKind.Error => ModernKeys.Error,
            StatusKind.Warning => ModernKeys.Warning,
            _ => ModernKeys.Accent
        });
        var text = new TextBox
        {
            Text = message,
            IsReadOnly = true,
            TextWrapping = TextWrapping.Wrap,
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
            Padding = new Thickness(0),
            MaxHeight = 360,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        var body = new DockPanel { Margin = new Thickness(20, 16, 20, 12) };
        body.Children.Add(glyph.Dock(System.Windows.Controls.Dock.Left));
        body.Children.Add(text);
        var window = new ModernWindow
        {
            Title = title,
            Content = body,
            Width = 440,
            SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false,
            ShowMinimize = false,
            ShowMaximize = false,
            Footer = new SpacedPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(16, 10, 16, 12) }
        };
        window.Owner = Ui.WindowOf(owner);
        if (window.Owner is null) window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        return window;
    }
}

/// <summary>单行文字输入对话框。</summary>
public static class WorkflowInputDialog
{
    /// <summary>请用户输入一行文字；取消、或不允许空且为空时返回 null。</summary>
    /// <param name="owner">所属元素。</param>
    /// <param name="title">标题。</param>
    /// <param name="prompt">说明。</param>
    /// <param name="value">初始值。</param>
    /// <param name="maxLength">最大长度。</param>
    /// <param name="allowEmpty">是否允许空。</param>
    public static string? Ask(DependencyObject? owner, string title, string prompt, string value, int maxLength, bool allowEmpty = false)
    {
        var input = new TextBox { Text = value, MaxLength = maxLength, Margin = new Thickness(0, 8, 0, 0) };
        var body = Ui.Column(0, Ui.Muted(prompt, wrap: true), input);
        body.Margin = new Thickness(20, 16, 20, 8);
        var window = new ModernWindow
        {
            Title = title,
            Content = body,
            Width = 420,
            SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false,
            ShowMinimize = false,
            ShowMaximize = false,
            Owner = Ui.WindowOf(owner)
        };
        var ok = Ui.Primary("确定", null, () => window.DialogResult = true);
        ok.IsDefault = true;
        var cancel = Ui.Button("取消", null, () => window.DialogResult = false);
        cancel.IsCancel = true;
        var footer = Ui.Row(8, ok, cancel);
        footer.HorizontalAlignment = HorizontalAlignment.Right;
        footer.Margin = new Thickness(16, 10, 16, 12);
        window.Footer = footer;
        if (window.Owner is null) window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        window.Loaded += (_, _) => { input.Focus(); input.SelectAll(); };
        if (window.ShowDialog() != true) return null;
        var text = input.Text.Trim();
        return text.Length > 0 || allowEmpty ? text : null;
    }
}

/// <summary>
/// 卡片里的列表一行：粗体标题 + 灰色副标题，左边可选状态点，右边可选小标签或图标按钮。
/// </summary>
/// <param name="Key">行标识（选中、按钮事件里用）。</param>
/// <param name="Title">标题。</param>
/// <param name="Subtitle">副标题；为空时单行。</param>
/// <param name="Dot">左边状态点的色调；为空时没有。</param>
/// <param name="Badge">右边小标签；为空时没有。</param>
/// <param name="BadgeTone">小标签的色调。</param>
/// <param name="Action">右边图标按钮的图标名（ModernUI 图标）；为空时没有。</param>
/// <param name="ActionText">图标按钮的说明（悬停提示）。</param>
/// <param name="Enabled">是否可选；不可选的行灰字。</param>
/// <param name="SubtitleTone">副标题色调；Neutral 用灰字。</param>
public sealed record WorkflowListItem(
    object Key,
    string Title,
    string? Subtitle = null,
    WorkflowTone? Dot = null,
    string? Badge = null,
    WorkflowTone BadgeTone = WorkflowTone.Neutral,
    string? Action = null,
    string? ActionText = null,
    bool Enabled = true,
    WorkflowTone SubtitleTone = WorkflowTone.Neutral);

/// <summary>
/// 卡片里的列表（运行页的流程列表、提示中心的按节点、故障的停点和去向）：键盘可上下选择，双击激活，
/// 行右边的图标按钮单独触发 <see cref="ActionClicked"/>；没有行时显示 <see cref="EmptyText"/>。
/// </summary>
public sealed class WorkflowItemList : Grid
{
    private readonly ListBox _list = new() { BorderThickness = new Thickness(0), HorizontalContentAlignment = HorizontalAlignment.Stretch };
    private readonly EmptyState _empty = new() { Icon = "info", VerticalAlignment = VerticalAlignment.Center };
    private IReadOnlyList<WorkflowListItem> _items = Array.Empty<WorkflowListItem>();
    private bool _updating;

    /// <summary>创建列表。</summary>
    public WorkflowItemList()
    {
        ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Disabled);
        _list.Background = Brushes.Transparent;
        Children.Add(_list);
        Children.Add(_empty);
        _list.SelectionChanged += (_, _) =>
        {
            if (_updating) return;
            SelectionChanged?.Invoke(this, EventArgs.Empty);
        };
        _list.MouseDoubleClick += (_, e) =>
        {
            if (ItemAt(e.OriginalSource as DependencyObject) is { Enabled: true } item) ItemActivated?.Invoke(this, item);
        };
        _list.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && SelectedItem is { Enabled: true } item)
            {
                ItemActivated?.Invoke(this, item);
                e.Handled = true;
            }
        };
        UpdateEmpty();
    }

    /// <summary>当前的行。</summary>
    public IReadOnlyList<WorkflowListItem> Items => _items;

    /// <summary>选中行的标识；没选时为空。</summary>
    public object? SelectedKey
    {
        get => SelectedItem?.Key;
        set
        {
            var container = _list.Items.OfType<ListBoxItem>().FirstOrDefault(item => Equals(((WorkflowListItem)item.Tag).Key, value));
            if (ReferenceEquals(_list.SelectedItem, container)) return;
            _list.SelectedItem = container;
            container?.BringIntoView();
        }
    }

    /// <summary>选中的行；没选时为空。</summary>
    public WorkflowListItem? SelectedItem => (_list.SelectedItem as ListBoxItem)?.Tag as WorkflowListItem;

    /// <summary>没有行时居中显示的说明。</summary>
    public string EmptyText
    {
        get => _empty.Title ?? string.Empty;
        set => _empty.Title = value;
    }

    /// <summary>选中变化时发生。</summary>
    public event EventHandler? SelectionChanged;

    /// <summary>点了行右边的图标按钮时发生。</summary>
    public event EventHandler<WorkflowListItem>? ActionClicked;

    /// <summary>双击一行（或选中后回车）时发生。</summary>
    public event EventHandler<WorkflowListItem>? ItemActivated;

    /// <summary>换一组行；内容没变时不动。选中的标识不在新行里时取消选中。</summary>
    /// <param name="items">行。</param>
    public void Show(IEnumerable<WorkflowListItem> items)
    {
        var next = items.ToArray();
        if (next.SequenceEqual(_items)) return;
        var selected = SelectedKey;
        _items = next;
        _updating = true;
        try
        {
            _list.Items.Clear();
            foreach (var item in next)
                _list.Items.Add(CreateRow(item));
            SelectedKey = selected;
        }
        finally
        {
            _updating = false;
        }
        UpdateEmpty();
        if (!Equals(SelectedKey, selected)) SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    private void UpdateEmpty()
    {
        _empty.Visibility = _items.Count == 0 && !string.IsNullOrEmpty(EmptyText) ? Visibility.Visible : Visibility.Collapsed;
        _list.Visibility = _items.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private static WorkflowListItem? ItemAt(DependencyObject? source)
    {
        while (source is not null and not ListBoxItem)
            source = source is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(source) : LogicalTreeHelper.GetParent(source);
        return (source as ListBoxItem)?.Tag as WorkflowListItem;
    }

    private ListBoxItem CreateRow(WorkflowListItem item)
    {
        var grid = Ui.Grid("auto,*,auto,auto");
        grid.MinHeight = item.Subtitle is null ? 30 : 44;
        grid.Margin = new Thickness(2, 3, 0, 3);
        if (item.Dot is { } dot)
        {
            var ellipse = new System.Windows.Shapes.Ellipse { Width = 8, Height = 8, Margin = new Thickness(2, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
            ellipse.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, WorkflowTones.Fore(dot));
            grid.Children.Add(ellipse.At(0, 0));
        }
        var title = Ui.Bold(item.Title);
        if (!item.Enabled) title.Fore(ModernKeys.TextDisabled);
        var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        texts.Children.Add(title);
        if (item.Subtitle is not null)
        {
            var subtitle = Ui.Caption(item.Subtitle);
            if (item.SubtitleTone != WorkflowTone.Neutral) subtitle.Fore(WorkflowTones.Fore(item.SubtitleTone));
            subtitle.Margin = new Thickness(0, 2, 0, 0);
            texts.Children.Add(subtitle);
        }
        texts.ToolTip = item.Subtitle is null ? item.Title : item.Title + Environment.NewLine + item.Subtitle;
        grid.Children.Add(texts.At(0, 1));
        if (item.Badge is not null)
            grid.Children.Add(new Pill { Content = item.Badge, Kind = WorkflowTones.Kind(item.BadgeTone), Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center }.At(0, 2));
        if (item.Action is not null)
        {
            var action = Ui.IconButton(item.Action, item.ActionText ?? string.Empty, () => ActionClicked?.Invoke(this, item));
            action.Margin = new Thickness(6, 0, 0, 0);
            action.IsEnabled = item.Enabled;
            grid.Children.Add(action.At(0, 3));
        }
        return new ListBoxItem { Content = grid, Tag = item, IsEnabled = true, Focusable = true };
    }
}

/// <summary>页面顶部的指标条：左边标题和副标题，中间一排指标，右边灰字和工具按钮。</summary>
public sealed class WorkflowMetricStrip : Border
{
    private readonly TextBlock _title = Ui.Text(null, "Modern.Subtitle");
    private readonly TextBlock _subtitle = Ui.Caption();
    private readonly SpacedPanel _metrics = new() { Spacing = 28, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _note = Ui.Caption();
    private readonly SpacedPanel _tools = new() { Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
    private IReadOnlyList<WorkflowMetric> _shown = Array.Empty<WorkflowMetric>();

    /// <summary>创建指标条。</summary>
    public WorkflowMetricStrip()
    {
        this.Back(ModernKeys.Surface);
        SetResourceReference(BorderBrushProperty, ModernKeys.Line);
        SetResourceReference(CornerRadiusProperty, ModernKeys.RadiusCard);
        BorderThickness = new Thickness(1);
        Padding = new Thickness(18, 10, 12, 10);
        var heading = new StackPanel { VerticalAlignment = VerticalAlignment.Center, MaxWidth = 280, Margin = new Thickness(0, 0, 32, 0) };
        heading.Children.Add(_title);
        heading.Children.Add(_subtitle);
        var grid = Ui.Grid("auto,*,auto,auto");
        grid.Children.Add(heading.At(0, 0));
        grid.Children.Add(_metrics.At(0, 1));
        _note.Margin = new Thickness(16, 0, 16, 0);
        grid.Children.Add(_note.At(0, 2));
        grid.Children.Add(_tools.At(0, 3));
        Child = grid;
    }

    /// <summary>在右边加一个工具按钮。</summary>
    /// <param name="element">按钮等。</param>
    public void AddTool(UIElement element) => _tools.Children.Add(element);

    /// <summary>更新内容；没变时不动。</summary>
    /// <param name="title">标题。</param>
    /// <param name="subtitle">副标题。</param>
    /// <param name="metrics">指标。</param>
    /// <param name="note">右边的灰字。</param>
    public void Show(string title, string subtitle, IReadOnlyList<WorkflowMetric> metrics, string note = "")
    {
        _title.Text = title;
        _subtitle.Text = subtitle;
        _note.Text = note;
        if (metrics.SequenceEqual(_shown)) return;
        _shown = metrics.ToArray();
        _metrics.Children.Clear();
        foreach (var metric in metrics)
        {
            var value = Ui.Text(metric.Value);
            value.FontWeight = FontWeights.SemiBold;
            value.SetResourceReference(TextBlock.FontSizeProperty, ModernKeys.FontSizePageTitle);
            if (metric.Tone != WorkflowTone.Neutral) value.Fore(WorkflowTones.Fore(metric.Tone));
            _metrics.Children.Add(Ui.Column(0, value, Ui.Caption(metric.Caption)));
        }
    }
}

/// <summary>指标条的一项。</summary>
/// <param name="Value">值。</param>
/// <param name="Caption">说明。</param>
/// <param name="Tone">值的色调。</param>
public sealed record WorkflowMetric(string Value, string Caption, WorkflowTone Tone = WorkflowTone.Neutral);

/// <summary>详情列表的一行：名称 + 值；<see cref="Heading"/> 为分组标题。</summary>
/// <param name="Label">名称。</param>
/// <param name="Value">值。</param>
/// <param name="Heading">是否分组标题（值写在右边灰字）。</param>
/// <param name="Strong">是否粗体。</param>
/// <param name="Tone">值的色调；为空时正文色。</param>
public sealed record WorkflowFact(string Label, string Value = "", bool Heading = false, bool Strong = false, WorkflowTone? Tone = null)
{
    /// <summary>分组标题。</summary>
    /// <param name="title">标题。</param>
    /// <param name="note">右边的灰字。</param>
    public static WorkflowFact Group(string title, string note = "") => new(title, note, Heading: true);
}

/// <summary>名称 / 值两列的详情列表；值太长时换行写全；值可选中复制。</summary>
public sealed class WorkflowFactList : ScrollViewer
{
    private readonly Grid _grid = Ui.Grid("auto,*", "auto");
    private IReadOnlyList<WorkflowFact> _facts = Array.Empty<WorkflowFact>();

    /// <summary>创建列表。</summary>
    public WorkflowFactList()
    {
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
        _grid.RowDefinitions.Clear();
        _grid.Margin = new Thickness(0, 0, 4, 0);
        Content = _grid;
    }

    /// <summary>当前的行。</summary>
    public IReadOnlyList<WorkflowFact> Facts => _facts;

    /// <summary>换一组行；没变时不动。</summary>
    /// <param name="facts">行。</param>
    public void Show(IEnumerable<WorkflowFact> facts)
    {
        var next = facts.ToArray();
        if (next.SequenceEqual(_facts)) return;
        _facts = next;
        _grid.Children.Clear();
        _grid.RowDefinitions.Clear();
        for (var index = 0; index < next.Length; index++)
        {
            var fact = next[index];
            _grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var top = fact.Heading && index > 0 ? 14 : 4;
            var label = fact.Heading || fact.Strong ? Ui.Bold(fact.Label) : Ui.Text(fact.Label);
            label.VerticalAlignment = VerticalAlignment.Top;
            label.Margin = new Thickness(0, top, 16, 4);
            label.MaxWidth = 200;
            if (fact.Heading)
            {
                _grid.Children.Add(label.At(index, 0));
                var note = Ui.Caption(fact.Value);
                note.HorizontalAlignment = HorizontalAlignment.Right;
                note.Margin = new Thickness(0, top, 0, 4);
                _grid.Children.Add(note.At(index, 1));
                continue;
            }
            _grid.Children.Add(label.At(index, 0));
            var value = new TextBox
            {
                Text = fact.Value,
                IsReadOnly = true,
                BorderThickness = new Thickness(0),
                Background = Brushes.Transparent,
                Padding = new Thickness(0),
                MinHeight = 0,
                TextWrapping = TextWrapping.Wrap,
                TextAlignment = TextAlignment.Right,
                Margin = new Thickness(0, top, 0, 4),
                FontWeight = fact.Strong ? FontWeights.SemiBold : FontWeights.Normal
            };
            value.SetResourceReference(Control.ForegroundProperty, fact.Tone is { } tone ? WorkflowTones.Fore(tone) : ModernKeys.Text);
            _grid.Children.Add(value.At(index, 1));
        }
    }
}

/// <summary>页面最下面一行状态：左边概况，右边最近一条操作提示。</summary>
public sealed class WorkflowStatusLine : DockPanel
{
    private readonly TextBlock _summary = Ui.Caption();
    private readonly TextBlock _message = Ui.Caption();

    /// <summary>创建状态行。</summary>
    public WorkflowStatusLine()
    {
        Margin = new Thickness(4, 6, 4, 0);
        LastChildFill = true;
        _message.Margin = new Thickness(16, 0, 0, 0);
        Children.Add(_message.Dock(System.Windows.Controls.Dock.Right));
        Children.Add(_summary);
    }

    /// <summary>左边的概况。</summary>
    public string Summary
    {
        get => _summary.Text;
        set => _summary.Text = value ?? string.Empty;
    }

    /// <summary>右边的操作提示。</summary>
    public string Message
    {
        get => _message.Text;
        set
        {
            _message.Text = value ?? string.Empty;
            _message.ToolTip = string.IsNullOrEmpty(value) ? null : value;
        }
    }
}
