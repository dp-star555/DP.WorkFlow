using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using Ellipse = System.Windows.Shapes.Ellipse;
using Shape = System.Windows.Shapes.Shape;
using Microsoft.Win32;
using ModernUI.Wpf;

namespace DP.WorkFlow.Samples.Cases;

/// <summary>
/// 视觉验证面板：按组列出全部案例，勾选后在后台批量运行（与编辑器里打开的流程互不影响），逐条显示通过 / 未通过 / 出错 / 跳过；
/// 选中一条看解析、检查明细，可以打开到流程编辑器里查看、单步、改参数；“节点覆盖”列出每个视觉节点被哪些案例用到。
/// 颜色、字号、控件样式全部取 ModernUI.Wpf 资源，随宿主主题切换。宽度够时左右两栏（列表 | 详情），窄时上下排。
/// </summary>
public sealed class VisionCaseBenchPanel : Grid
{
    /// <summary>左右两栏的最小宽度。</summary>
    public const double WideLayoutWidth = 980;

    private readonly VisionCaseEnvironment _environment;
    private readonly IReadOnlyList<VisionCase> _cases;
    private readonly List<CaseRow> _rows = new();
    private readonly List<GroupRow> _groups = new();
    private readonly ListBox _list = new() { BorderThickness = new Thickness(0), Background = Brushes.Transparent, HorizontalContentAlignment = HorizontalAlignment.Stretch };
    private readonly TextBox _filter = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly ComboBox _mode = new() { Width = 132, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _run, _stop, _more, _openCase;
    private readonly TextBlock _selection = Text(null, "Modern.Caption");
    private readonly TextBlock _progressText = Text(null, "Modern.Caption");
    private readonly ProgressBar _progress = new() { Height = 3, Minimum = 0, Visibility = Visibility.Collapsed, Margin = new Thickness(0, 8, 0, 0) };
    private readonly Pill _passed = Metric(StatusKind.Success), _failed = Metric(StatusKind.Error), _errors = Metric(StatusKind.Warning), _pending = Metric(StatusKind.Neutral);
    private readonly Card _details = new();
    private readonly TabControl _tabs = new();
    private readonly ScrollViewer _analysis = Scroll();
    private readonly ScrollViewer _checks = Scroll();
    private readonly DataGrid _coverage = new()
    {
        AutoGenerateColumns = false, IsReadOnly = true, HeadersVisibility = DataGridHeadersVisibility.Column, CanUserResizeRows = false,
        SelectionMode = DataGridSelectionMode.Single, GridLinesVisibility = DataGridGridLinesVisibility.None, BorderThickness = new Thickness(0)
    };
    private readonly TextBlock _coverageSummary = Text(null, "Modern.Caption");
    private readonly Grid _body = new();
    private readonly Border _listCard;
    private readonly Dictionary<VisionCase, IReadOnlyList<string>> _nodeTypes;
    private readonly IReadOnlyDictionary<string, WorkflowNodeDescriptor> _descriptors;
    private CancellationTokenSource? _cancel;
    private CaseRow? _selected;
    private bool? _wide;

    /// <summary>请求把案例流程打开到编辑器。</summary>
    public event Func<VisionCase, Task>? OpenCaseRequested;

    /// <summary>请求新建“用自己的数据”的流程。</summary>
    public event EventHandler<VisionCaseDemo>? OpenDemoRequested;

    /// <summary>创建面板。</summary>
    /// <param name="environment">运行环境（节点目录、算法、数据目录）。</param>
    /// <param name="cases">案例。</param>
    /// <param name="problems">启动时发现的问题（插件、算法、数据目录），显示在“数据与算法”页。</param>
    public VisionCaseBenchPanel(VisionCaseEnvironment environment, IReadOnlyList<VisionCase> cases, IReadOnlyList<string> problems)
    {
        _environment = environment ?? throw new ArgumentNullException(nameof(environment));
        _cases = cases ?? throw new ArgumentNullException(nameof(cases));
        _descriptors = environment.Nodes.Snapshot();
        _nodeTypes = cases.ToDictionary(c => c, NodeTypes);
        this.Back(ModernKeys.Background);

        _run = Button("运行勾选", "play", RunCheckedAsync, "Modern.PrimaryButton", "按顺序在后台运行勾选的案例；编辑器里的流程不受影响。");
        _stop = Button("停止", "stop", () => { _cancel?.Cancel(); return Task.CompletedTask; }, null, "运行完当前案例后停止。");
        _stop.IsEnabled = false;
        _more = Button(null, "more", ShowMoreMenu, "Modern.IconButton", "全选、全不选、只选未通过、导出报告");
        _openCase = Button(OpenCaseText, "flow", () => _selected is null ? Task.CompletedTask : OpenAsync(_selected.Case), "Modern.PrimaryButton",
            "新建流程并放好本案例的节点：可以运行、单步，双击节点看图像页和参数。");

        foreach (var mode in new[] { EVisionCaseMode.Design, EVisionCaseMode.OtherEngines, EVisionCaseMode.AbnormalParameters })
            _mode.Items.Add(new ComboBoxItem { Content = VisionCaseModes.Name(mode), Tag = mode, ToolTip = ModeTip(mode) });
        _mode.SelectedIndex = 0;
        _mode.ToolTip = "验证方式：按设计核对结果；换成其他引擎的实现再核对；或逐个注入异常参数做深度测试。";
        Modern.SetPlaceholder(_filter, "搜索编号、名称或节点");
        Modern.SetIcon(_filter, "search");
        _filter.TextChanged += (_, _) => ApplyFilter();

        _listCard = BuildListCard();
        BuildDetails(problems);
        BuildRows();
        BuildCoverage();

        Children.Add(_body);
        SizeChanged += (_, e) => ApplyLayout(e.NewSize.Width >= WideLayoutWidth);
        ApplyLayout(false);
        UpdateSummary();
        if (_rows.Count > 0) _list.SelectedItem = _rows[0].Element;
    }

    /// <summary>详情卡上“打开”按钮的文字（宿主可改成“在流程设计中打开”等）。</summary>
    public string OpenCaseText
    {
        get => _openCase?.Content as string ?? "打开到编辑器";
        set { if (_openCase is not null) _openCase.Content = value; }
    }

    /// <summary>当前是否在运行。</summary>
    public bool IsRunning => _cancel is not null;

    /// <summary>选中某个案例（显示它的解析和检查）。</summary>
    /// <param name="id">案例编号，例如 2D-01。</param>
    public void SelectCase(string id)
    {
        var row = _rows.FirstOrDefault(r => string.Equals(r.Case.Id, id, StringComparison.OrdinalIgnoreCase));
        if (row is not null) { _list.SelectedItem = row.Element; _list.ScrollIntoView(row.Element); }
    }

    /// <summary>把案例打开到编辑器（与双击、“打开”按钮相同）。</summary>
    /// <param name="id">案例编号。</param>
    public Task OpenCaseAsync(string id)
    {
        var row = _rows.FirstOrDefault(r => string.Equals(r.Case.Id, id, StringComparison.OrdinalIgnoreCase));
        return row is null ? Task.CompletedTask : OpenAsync(row.Case);
    }

    /// <summary>切换详情页：0 解析、1 检查结果、2 节点覆盖、3 数据与算法。</summary>
    /// <param name="index">页序号。</param>
    public void ShowTab(int index)
    {
        if (index >= 0 && index < _tabs.Items.Count) _tabs.SelectedIndex = index;
    }

    /// <summary>只勾选指定案例并运行（自动化、截图用）。</summary>
    /// <param name="ids">案例编号。</param>
    public Task RunAsync(params string[] ids)
    {
        foreach (var row in _rows) row.Check.IsChecked = ids.Contains(row.Case.Id, StringComparer.OrdinalIgnoreCase);
        UpdateSummary();
        return RunCheckedAsync();
    }

    // ---- 布局 ----

    private Border BuildListCard()
    {
        var header = new StackPanel();
        header.Children.Add(Text("视觉验证", "Modern.PageTitle"));
        var visionNodes = _nodeTypes.Values.SelectMany(t => t).Distinct().Count(IsVision);
        header.Children.Add(Text($"{_cases.Count} 个案例 · 覆盖 {visionNodes} 个视觉节点 · 勾选后运行，选中一条看解析", "Modern.Caption").Margin(0, 2, 0, 12));

        var metrics = new WrapPanel { Margin = new Thickness(0, 0, 0, 12) };
        foreach (var pill in new[] { _passed, _failed, _errors, _pending }) { pill.Margin = new Thickness(0, 0, 6, 4); metrics.Children.Add(pill); }
        header.Children.Add(metrics);

        var commands = new DockPanel { LastChildFill = false };
        commands.Children.Add(_mode.Dock(Dock.Left));
        commands.Children.Add(_run.Dock(Dock.Left).Margin(8, 0, 0, 0));
        commands.Children.Add(_stop.Dock(Dock.Left).Margin(6, 0, 0, 0));
        commands.Children.Add(_more.Dock(Dock.Right));
        header.Children.Add(commands);
        header.Children.Add(_progress);
        header.Children.Add(_progressText.Margin(0, 4, 0, 0));
        _progressText.Visibility = Visibility.Collapsed;
        header.Children.Add(_filter.Margin(0, 12, 0, 6));
        header.Children.Add(_selection.Margin(2, 0, 0, 6));

        var dock = new DockPanel();
        dock.Children.Add(header.Dock(Dock.Top));
        dock.Children.Add(_list);
        _list.SelectionChanged += (_, _) => { if (_list.SelectedItem is FrameworkElement { Tag: CaseRow row }) Select(row); };
        _list.MouseDoubleClick += async (_, e) =>
        {
            if (ItemUnder(e.OriginalSource as DependencyObject) is { Tag: CaseRow row }) { e.Handled = true; await OpenAsync(row.Case); }
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Disabled);
        return new Border { Padding = new Thickness(16, 14, 10, 10), Child = dock };
    }

    private void BuildDetails(IReadOnlyList<string> problems)
    {
        _tabs.Items.Add(new TabItem { Header = "解析", Content = _analysis });
        _tabs.Items.Add(new TabItem { Header = "检查结果", Content = _checks });
        var coverage = new DockPanel();
        coverage.Children.Add(_coverageSummary.Dock(Dock.Top).Margin(2, 8, 0, 8));
        coverage.Children.Add(_coverage);
        _tabs.Items.Add(new TabItem { Header = "节点覆盖", Content = coverage });
        _tabs.Items.Add(new TabItem { Header = "数据与算法", Content = More(problems) });
        _details.Tools = _openCase;
        // TabItem 选中时是半粗体，内容在逻辑树上挂在 TabItem 下会继承它，这里显式改回常规字重。
        foreach (TabItem tab in _tabs.Items)
            if (tab.Content is DependencyObject content) content.SetValue(TextElement.FontWeightProperty, FontWeights.Normal);
        _details.Content = _tabs;
        _details.Padding = new Thickness(14, 4, 14, 12);
    }

    private void ApplyLayout(bool wide)
    {
        if (_wide == wide) return;
        _wide = wide;
        _body.Children.Clear();
        _body.RowDefinitions.Clear();
        _body.ColumnDefinitions.Clear();
        if (wide)
        {
            _body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(420), MinWidth = 320 });
            _body.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _body.ColumnDefinitions.Add(new ColumnDefinition { MinWidth = 420 });
            _body.Children.Add(_listCard.At(0, 0));
            _body.Children.Add(new GridSplitter { Width = 6, HorizontalAlignment = HorizontalAlignment.Stretch, Background = Brushes.Transparent }.At(0, 1));
            _details.Margin = new Thickness(4, 14, 16, 16);
            _body.Children.Add(_details.At(0, 2));
        }
        else
        {
            // 上面的清单卡片自带标题、工具栏和搜索框（约 190 像素），清单本身要留够几行：清单占 3 份、解析占 2 份。
            _body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(3, GridUnitType.Star), MinHeight = 320 });
            _body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            _body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(2, GridUnitType.Star), MinHeight = 180 });
            _body.Children.Add(_listCard.At(0));
            _body.Children.Add(new GridSplitter { Height = 6, HorizontalAlignment = HorizontalAlignment.Stretch, Background = Brushes.Transparent }.At(1));
            _details.Margin = new Thickness(12, 0, 10, 12);
            _body.Children.Add(_details.At(2));
        }
    }

    private void BuildRows()
    {
        foreach (var group in _cases.GroupBy(c => c.Group))
        {
            var members = group.Select(item => new CaseRow(item)).ToList();
            var header = new GroupRow(group.Key, members);
            header.Check.Click += (_, _) => { foreach (var row in members) row.Check.IsChecked = header.Check.IsChecked == true; UpdateSummary(); };
            _groups.Add(header);
            _list.Items.Add(header.Element);
            foreach (var row in members)
            {
                row.Check.Click += (_, _) => UpdateSummary();
                _list.Items.Add(row.Element);
                _rows.Add(row);
            }
        }
    }

    private static ListBoxItem? ItemUnder(DependencyObject? source)
    {
        while (source is not null and not ListBoxItem) source = source is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(source) : LogicalTreeHelper.GetParent(source);
        return source as ListBoxItem;
    }

    private sealed class GroupRow
    {
        public GroupRow(string title, IReadOnlyList<CaseRow> members)
        {
            Members = members;
            Check = new CheckBox { IsChecked = true, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
            var grid = new Grid { Margin = new Thickness(0, 10, 0, 2) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.Children.Add(Check.At(0, 0));
            var name = Text(title);
            name.FontWeight = FontWeights.SemiBold;
            grid.Children.Add(name.At(0, 1));
            grid.Children.Add(Text(members.Count.ToString(CultureInfo.InvariantCulture), "Modern.Caption").At(0, 2));
            Element = new ListBoxItem { Content = grid, Focusable = false, IsHitTestVisible = true, Tag = this };
            Element.PreviewMouseLeftButtonDown += (_, e) => { if (!IsInside(e.OriginalSource as DependencyObject, Check)) e.Handled = true; };
        }

        public IReadOnlyList<CaseRow> Members { get; }
        public CheckBox Check { get; }
        public ListBoxItem Element { get; }
    }

    private static bool IsInside(DependencyObject? source, DependencyObject target)
    {
        for (var node = source; node is not null; node = node is Visual ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node))
            if (ReferenceEquals(node, target)) return true;
        return false;
    }

    private sealed class CaseRow
    {
        public CaseRow(VisionCase item)
        {
            Case = item;
            Check = new CheckBox { IsChecked = true, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
            Dot = new Ellipse { Width = 8, Height = 8, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
            Dot.SetResourceReference(Shape.FillProperty, ModernKeys.LineStrong);
            var id = Text(item.Id, "Modern.Mono");
            id.SetResourceReference(TextBlock.ForegroundProperty, ModernKeys.TextMuted);
            id.Width = 46;
            Title = Text(item.Title);
            Time = Text(null, "Modern.Caption");
            Time.Margin = new Thickness(8, 0, 4, 0);
            var grid = new Grid { MinHeight = 30 };
            foreach (var width in new[] { GridLength.Auto, GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto })
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
            grid.Children.Add(Check.At(0, 0));
            grid.Children.Add(Dot.At(0, 1));
            grid.Children.Add(id.At(0, 2));
            grid.Children.Add(Title.At(0, 3));
            grid.Children.Add(Time.At(0, 4));
            Element = new ListBoxItem { Content = grid, Tag = this, ToolTip = item.Summary, Padding = new Thickness(18, 0, 6, 0) };
        }

        public VisionCase Case { get; }
        public CheckBox Check { get; }
        public Ellipse Dot { get; }
        public TextBlock Title { get; }
        public TextBlock Time { get; }
        public ListBoxItem Element { get; }
        public VisionCaseResult? Result { get; set; }
        public EVisionCaseMode Mode { get; set; }
    }

    private EVisionCaseMode SelectedMode => (_mode.SelectedItem as ComboBoxItem)?.Tag is EVisionCaseMode mode ? mode : EVisionCaseMode.Design;

    private static string ModeTip(EVisionCaseMode mode) => mode switch
    {
        EVisionCaseMode.OtherEngines => "把节点里的算法换成另一个引擎的同类实现（托管 ↔ OpenCV ↔ ONNX，HALCON 除外）再核对设计结果；没有可换实现的案例跳过。",
        EVisionCaseMode.AbnormalParameters => "逐个把参数改成 0、负数、极大值、NaN、空值、错误路径，把 ROI 移出图像或改成零尺寸后运行；每种改法都必须正常完成或给出可读的中文错误。每个案例几十到几百种改法，较慢。",
        _ => "用案例默认的实现运行，逐条核对设计结果。",
    };

    // ---- 运行 ----

    private async Task RunCheckedAsync()
    {
        if (_cancel is not null) return;
        var selected = _rows.Where(r => r.Check.IsChecked == true && r.Element.Visibility == Visibility.Visible).ToList();
        if (selected.Count == 0) { MessageBox.Show(Window.GetWindow(this), "没有勾选案例。", "视觉验证", MessageBoxButton.OK, MessageBoxImage.Information); return; }
        _cancel = new CancellationTokenSource();
        var mode = SelectedMode;
        _run.IsEnabled = false; _stop.IsEnabled = true; _mode.IsEnabled = false;
        _progress.Maximum = selected.Count; _progress.Value = 0; _progress.Visibility = Visibility.Visible; _progressText.Visibility = Visibility.Visible;
        var watch = Stopwatch.StartNew();
        foreach (var row in selected) Show(row, null, ModernKeys.Accent, "等待");
        try
        {
            var index = 0;
            foreach (var row in selected)
            {
                index++;
                if (_cancel.IsCancellationRequested) { Show(row, null, ModernKeys.LineStrong, ""); continue; }
                _progressText.Text = $"正在运行 {index}/{selected.Count}：{row.Case.Id} {row.Case.Title}";
                Show(row, null, ModernKeys.Accent, "运行中");
                VisionCaseResult result;
                var current = row;
                var progress = new Progress<string>(step => current.Time.Text = step);
                var token = _cancel.Token;
                try { result = await Task.Run(() => VisionCaseModes.RunAsync(current.Case, _environment, mode, progress, token)); }
                catch (OperationCanceledException) { Show(row, null, ModernKeys.LineStrong, "已停止"); continue; }
                row.Result = result; row.Mode = mode;
                Show(row, result, VerdictKey(result.Verdict), result.Verdict == EVisionCaseVerdict.Skipped ? "跳过" : Ms(result.Elapsed));
                _progress.Value = index;
                if (ReferenceEquals(row, _selected)) ShowDetails(row);
                UpdateSummary();
            }
        }
        finally
        {
            _run.IsEnabled = true; _stop.IsEnabled = false; _mode.IsEnabled = true;
            _cancel.Dispose(); _cancel = null;
            _progress.Visibility = Visibility.Collapsed;
            _progressText.Text = $"本次 {selected.Count} 个案例，用时 {watch.Elapsed.TotalSeconds:F1} s";
            UpdateSummary();
            BuildCoverage();
        }
    }

    private static void Show(CaseRow row, VisionCaseResult? result, string colorKey, string time)
    {
        row.Dot.SetResourceReference(Shape.FillProperty, colorKey);
        row.Time.Text = time;
        row.Element.ToolTip = result is null ? row.Case.Summary : row.Case.Summary + "\n" + result.Message;
    }

    private static string VerdictKey(EVisionCaseVerdict verdict) => verdict switch
    {
        EVisionCaseVerdict.Passed => ModernKeys.Success,
        EVisionCaseVerdict.Failed => ModernKeys.Error,
        EVisionCaseVerdict.Error => ModernKeys.Warning,
        _ => ModernKeys.LineStrong,
    };

    private static StatusKind VerdictKind(EVisionCaseVerdict verdict) => verdict switch
    {
        EVisionCaseVerdict.Passed => StatusKind.Success,
        EVisionCaseVerdict.Failed => StatusKind.Error,
        EVisionCaseVerdict.Error => StatusKind.Warning,
        _ => StatusKind.Neutral,
    };

    private void UpdateSummary()
    {
        int Count(EVisionCaseVerdict v) => _rows.Count(r => r.Result?.Verdict == v);
        _passed.Content = $"通过 {Count(EVisionCaseVerdict.Passed)}";
        _failed.Content = $"未通过 {Count(EVisionCaseVerdict.Failed)}";
        _errors.Content = $"出错 {Count(EVisionCaseVerdict.Error)}";
        _pending.Content = $"未运行 {_rows.Count(r => r.Result is null)}";
        var skipped = Count(EVisionCaseVerdict.Skipped);
        _selection.Text = $"已勾选 {_rows.Count(r => r.Check.IsChecked == true)} / {_rows.Count}" + (skipped > 0 ? $" · 跳过 {skipped}" : "");
        foreach (var group in _groups)
        {
            var count = group.Members.Count(r => r.Check.IsChecked == true);
            group.Check.IsChecked = count == 0 ? false : count == group.Members.Count ? true : null;
        }
    }

    private Task Check(Func<CaseRow, bool> predicate)
    {
        foreach (var row in _rows) row.Check.IsChecked = predicate(row);
        UpdateSummary();
        return Task.CompletedTask;
    }

    private Task ShowMoreMenu()
    {
        var menu = new ContextMenu { PlacementTarget = _more, Placement = PlacementMode.Bottom };
        void Add(string text, Func<Task> action, string? tip = null)
        {
            var item = new MenuItem { Header = text, ToolTip = tip };
            item.Click += async (_, _) => await Guarded(action);
            menu.Items.Add(item);
        }
        Add("全选", () => Check(_ => true));
        Add("全不选", () => Check(_ => false));
        Add("只选未通过", () => Check(r => r.Result is { Verdict: not EVisionCaseVerdict.Passed and not EVisionCaseVerdict.Skipped }), "勾选上次未通过或出错的案例。");
        menu.Items.Add(new Separator());
        Add("导出报告…", ExportReport, "把本次结果写成 Markdown 报告（含每条检查的实际值）。");
        menu.IsOpen = true;
        return Task.CompletedTask;
    }

    private void ApplyFilter()
    {
        var text = _filter.Text.Trim();
        foreach (var group in _groups)
        {
            var any = false;
            foreach (var row in group.Members)
            {
                var match = text.Length == 0 || Matches(row.Case, text);
                row.Element.Visibility = match ? Visibility.Visible : Visibility.Collapsed;
                any |= match;
            }
            group.Element.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private bool Matches(VisionCase item, string text) =>
        (item.Id + " " + item.Title + " " + item.Group + " " + item.Summary).IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0
        || _nodeTypes[item].Any(t => t.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0 || DisplayName(t).IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0);

    // ---- 详情 ----

    private void Select(CaseRow row)
    {
        _selected = row;
        ShowDetails(row);
    }

    private void ShowDetails(CaseRow row)
    {
        var item = row.Case;
        var title = new StackPanel { Orientation = Orientation.Horizontal };
        var id = Text(item.Id, "Modern.Mono");
        id.SetResourceReference(TextBlock.ForegroundProperty, ModernKeys.Accent);
        id.Margin = new Thickness(0, 0, 8, 0);
        title.Children.Add(id);
        title.Children.Add(Text(item.Title));
        _details.Header = title;
        _details.Subtitle = item.Summary;

        var stack = new StackPanel { Margin = new Thickness(2, 10, 8, 8) };
        var meta = new WrapPanel { Margin = new Thickness(0, 0, 0, 10) };
        meta.Children.Add(Text("用到的节点", "Modern.Caption").Margin(0, 3, 8, 4));
        foreach (var type in _nodeTypes[item].Where(IsVision).Distinct()) meta.Children.Add(Chip(DisplayName(type), type));
        if (item.Runs > 1) meta.Children.Add(Chip($"连续运行 {item.Runs} 次", null));
        stack.Children.Add(meta);
        var run = new Button { Content = "只运行这个", Margin = new Thickness(0, 0, 0, 12), HorizontalAlignment = HorizontalAlignment.Left };
        Modern.SetIcon(run, "play");
        run.Click += async (_, _) => await Guarded(() => RunAsync(item.Id));
        stack.Children.Add(run);
        if (item.Unavailable?.Invoke(_environment) is { } reason)
            stack.Children.Add(new InfoBar { Kind = StatusKind.Warning, Message = "当前不能运行：" + reason, AutoHide = false, Margin = new Thickness(0, 0, 0, 10) });
        foreach (var paragraph in item.Analysis.Replace("\r\n", "\n").Split(new[] { "\n\n" }, StringSplitOptions.RemoveEmptyEntries))
            stack.Children.Add(Paragraph(paragraph.Trim()));
        _analysis.Content = stack;
        _analysis.ScrollToTop();

        var checks = new StackPanel { Margin = new Thickness(2, 10, 8, 8) };
        if (row.Result is not { } result)
        {
            checks.Children.Add(Text($"还没有运行。运行后逐条核对下面 {item.Checks.Count} 项：", "Modern.Muted", true).Margin(0, 0, 0, 8));
            foreach (var check in item.Checks)
                checks.Children.Add(CheckLine(null, (check.Run is int r ? $"[第 {r + 1} 次] " : "") + check.Description, null));
        }
        else
        {
            var banner = new InfoBar
            {
                Kind = VerdictKind(result.Verdict) == StatusKind.Neutral ? StatusKind.Info : VerdictKind(result.Verdict),
                Message = $"{Verdict(result.Verdict)} · {VisionCaseModes.Name(row.Mode)} · {Ms(result.Elapsed)}\n{result.Message}",
                AutoHide = false, Margin = new Thickness(0, 0, 0, 10)
            };
            checks.Children.Add(banner);
            var runs = item.Runs > 1 && row.Mode == EVisionCaseMode.Design;
            foreach (var outcome in result.Checks)
                checks.Children.Add(CheckLine(outcome.Passed, (runs ? $"[第 {outcome.Run + 1} 次] " : "") + outcome.Description, outcome.Actual));
        }
        _checks.Content = checks;
    }

    private static FrameworkElement CheckLine(bool? passed, string description, string? actual)
    {
        var grid = new Grid { Margin = new Thickness(0, 0, 0, 8) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(22) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        var mark = new TextBlock { Text = passed switch { true => "✓", false => "✗", _ => "○" }, FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Top };
        mark.SetResourceReference(TextBlock.ForegroundProperty, passed switch { true => ModernKeys.Success, false => ModernKeys.Error, _ => ModernKeys.TextMuted });
        grid.Children.Add(mark.At(0, 0));
        var text = new StackPanel();
        text.Children.Add(Text(description, null, true));
        if (!string.IsNullOrEmpty(actual))
        {
            var value = Text("实际：" + actual, "Modern.Mono", true);
            value.SetResourceReference(TextBlock.ForegroundProperty, ModernKeys.TextMuted);
            value.Margin = new Thickness(0, 2, 0, 0);
            text.Children.Add(value);
        }
        grid.Children.Add(text.At(0, 1));
        return grid;
    }

    private static FrameworkElement Paragraph(string text)
    {
        var stack = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
        if (text.StartsWith("【", StringComparison.Ordinal) && text.IndexOf('】') is int end and > 0)
        {
            var label = Text(text.Substring(1, end - 1));
            label.FontWeight = FontWeights.SemiBold;
            label.SetResourceReference(TextBlock.ForegroundProperty, ModernKeys.Accent);
            label.SetResourceReference(TextBlock.FontSizeProperty, ModernKeys.FontSizeCaption);
            label.Margin = new Thickness(0, 0, 0, 3);
            stack.Children.Add(label);
            text = text.Substring(end + 1).Trim();
        }
        var body = Text(text, null, true);
        body.LineHeight = 21;
        stack.Children.Add(body);
        return stack;
    }

    private static Border Chip(string text, string? tip)
    {
        var chip = new Border { Padding = new Thickness(8, 2, 8, 2), Margin = new Thickness(0, 0, 6, 6), ToolTip = tip, Child = Text(text, "Modern.Caption") };
        chip.SetResourceReference(Border.BackgroundProperty, ModernKeys.SurfaceAlt);
        chip.SetResourceReference(Border.BorderBrushProperty, ModernKeys.Line);
        chip.SetResourceReference(Border.CornerRadiusProperty, ModernKeys.RadiusSmall);
        chip.BorderThickness = new Thickness(1);
        return chip;
    }

    private async Task OpenAsync(VisionCase item)
    {
        if (OpenCaseRequested is { } open) await Guarded(() => open(item));
    }

    // ---- 节点覆盖 ----

    private void BuildCoverage()
    {
        var rows = _descriptors.Values.Where(d => IsVision(d.NodeType)).OrderBy(d => d.Category, StringComparer.Ordinal).ThenBy(d => d.NodeType, StringComparer.Ordinal)
            .Select(d =>
            {
                var users = _rows.Where(r => _nodeTypes[r.Case].Contains(d.NodeType)).ToList();
                var (state, kind) = users.Count == 0 ? ("未覆盖", StatusKind.Error)
                    : users.All(r => r.Result is null) ? ("未运行", StatusKind.Neutral)
                    : users.Any(r => r.Result?.Verdict is EVisionCaseVerdict.Failed or EVisionCaseVerdict.Error) ? ("有未通过", StatusKind.Warning)
                    : users.Any(r => r.Result?.Verdict == EVisionCaseVerdict.Passed) ? ("通过", StatusKind.Success) : ("跳过", StatusKind.Neutral);
                return new VisionCaseCoverageRow(d.DisplayName ?? d.NodeType, d.NodeType, Category(d.Category), string.Join(" ", users.Select(r => r.Case.Id)), state, kind);
            }).ToList();
        if (_coverage.Columns.Count == 0)
        {
            _coverage.Columns.Add(new DataGridTextColumn { Header = "节点", Binding = new Binding(nameof(VisionCaseCoverageRow.Name)), Width = new DataGridLength(1.2, DataGridLengthUnitType.Star) });
            _coverage.Columns.Add(new DataGridTextColumn { Header = "分类", Binding = new Binding(nameof(VisionCaseCoverageRow.Category)), Width = new DataGridLength(0.8, DataGridLengthUnitType.Star) });
            var pill = new FrameworkElementFactory(typeof(Pill));
            pill.SetBinding(ContentControl.ContentProperty, new Binding(nameof(VisionCaseCoverageRow.State)));
            pill.SetBinding(Pill.KindProperty, new Binding(nameof(VisionCaseCoverageRow.Kind)));
            pill.SetValue(Pill.ShowDotProperty, true);
            pill.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Left);
            pill.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
            _coverage.Columns.Add(new DataGridTemplateColumn { Header = "状态", CellTemplate = new DataTemplate { VisualTree = pill }, Width = new DataGridLength(96) });
            _coverage.Columns.Add(new DataGridTextColumn { Header = "案例", Binding = new Binding(nameof(VisionCaseCoverageRow.Cases)), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
            _coverage.Columns.Add(new DataGridTextColumn { Header = "类型", Binding = new Binding(nameof(VisionCaseCoverageRow.Type)), Width = new DataGridLength(1.4, DataGridLengthUnitType.Star) });
        }
        _coverage.ItemsSource = rows;
        _coverageSummary.Text = $"{rows.Count(r => r.Cases.Length > 0)} / {rows.Count} 个视觉节点被案例覆盖；运行后这里显示每个节点的验证状态。";
    }

    // ---- 数据与算法 ----

    private ScrollViewer More(IReadOnlyList<string> problems)
    {
        var stack = new StackPanel { Margin = new Thickness(2, 10, 8, 8) };
        stack.Children.Add(Section("用自己的数据", "新建只含读取节点的流程，再从工具箱拖算子进来。"));
        var sources = new WrapPanel { Margin = new Thickness(0, 0, 0, 16) };
        sources.Children.Add(Button("图片…", "camera", () => Pick("图像|*.png;*.bmp;*.jpg;*.jpeg;*.tif;*.tiff;*.pgm;*.ppm|所有文件|*.*", VisionCaseDemos.Image)).Margin(0, 0, 6, 6));
        sources.Children.Add(Button("图片文件夹…", "folderOpen", PickImageFolder, null, "每运行一次读下一张，循环。").Margin(0, 0, 6, 6));
        sources.Children.Add(Button("深度图 TIFF…", "file", () => Pick("深度图|*.tif;*.tiff|所有文件|*.*", VisionCaseDemos.HeightMap)).Margin(0, 0, 6, 6));
        sources.Children.Add(Button("点云…", "file", () => Pick("点云文件|*.ply;*.pcd;*.xyz;*.txt;*.csv;*.asc;*.pts|所有文件|*.*", VisionCaseDemos.PointCloud), null, "PLY / PCD / XYZ").Margin(0, 0, 6, 6));
        sources.Children.Add(Button("空白流程", "fileNew", () => { OpenDemoRequested?.Invoke(this, VisionCaseDemos.Blank()); return Task.CompletedTask; }).Margin(0, 0, 6, 6));
        stack.Children.Add(sources);

        stack.Children.Add(Section("案例数据", "全部由程序生成（含 OCR / 深度学习案例用的小模型，在 2d\\deep 下），删掉后重启会重新生成。换成自己的模型：打开案例，把节点里的模型路径指向自己的 .onnx。"));
        var path = Text(_environment.DataRoot, "Modern.Mono", true);
        path.Margin = new Thickness(0, 0, 0, 6);
        stack.Children.Add(path);
        stack.Children.Add(Button("打开数据文件夹", "folderOpen", () =>
        {
            Directory.CreateDirectory(_environment.DataRoot);
            Process.Start(new ProcessStartInfo("explorer.exe", "\"" + _environment.DataRoot + "\"") { UseShellExecute = true });
            return Task.CompletedTask;
        }).Margin(0, 0, 0, 16).Left());

        stack.Children.Add(Section("已加载的算法", null));
        var engines = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
        foreach (var engine in _environment.Algorithms.Implementations.GroupBy(i => i.Engine).OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
            engines.Children.Add(new Pill { Content = $"{engine.Key} · {engine.Count()}", Kind = StatusKind.Info, Margin = new Thickness(0, 0, 6, 6) });
        stack.Children.Add(engines);
        if (!_environment.Algorithms.Implementations.Any(i => i.Engine.IndexOf("halcon", StringComparison.OrdinalIgnoreCase) >= 0))
            stack.Children.Add(Text("HALCON 未加载：装了 HALCON 并设置 HALCONROOT 后重新编译即可带上；案例默认用 OpenCV / 托管实现，在节点“算法实现”里可切换。", "Modern.Muted", true).Margin(0, 0, 0, 16));
        if (problems.Count > 0)
        {
            stack.Children.Add(Section("启动问题", null));
            foreach (var problem in problems)
                stack.Children.Add(new InfoBar { Kind = StatusKind.Warning, Message = problem, AutoHide = false, Margin = new Thickness(0, 0, 0, 6) });
        }
        return Scroll(stack);
    }

    private static FrameworkElement Section(string title, string? description)
    {
        var stack = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };
        var header = Text(title);
        header.FontWeight = FontWeights.SemiBold;
        header.SetResourceReference(TextBlock.FontSizeProperty, ModernKeys.FontSizeCardTitle);
        stack.Children.Add(header);
        if (description is not null) stack.Children.Add(Text(description, "Modern.Muted", true).Margin(0, 2, 0, 0));
        return stack;
    }

    private Task Pick(string filter, Func<string, VisionCaseDemo> create)
    {
        var dialog = new OpenFileDialog { Filter = filter, CheckFileExists = true };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true) OpenDemoRequested?.Invoke(this, create(dialog.FileName));
        return Task.CompletedTask;
    }

    private Task PickImageFolder()
    {
        // 选文件夹：选中文件夹里任意一张图，取它所在的文件夹（net48 与 net8 都可用）。
        var dialog = new OpenFileDialog { Title = "选中文件夹里的任意一张图片", Filter = "图像|*.png;*.bmp;*.jpg;*.jpeg;*.tif;*.tiff;*.pgm;*.ppm|所有文件|*.*", CheckFileExists = true };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true && Path.GetDirectoryName(dialog.FileName) is { } folder)
            OpenDemoRequested?.Invoke(this, VisionCaseDemos.ImageFolder(folder));
        return Task.CompletedTask;
    }

    private Task ExportReport()
    {
        var done = _rows.Where(r => r.Result is not null).ToList();
        if (done.Count == 0) { MessageBox.Show(Window.GetWindow(this), "还没有运行结果。", "导出报告", MessageBoxButton.OK, MessageBoxImage.Information); return Task.CompletedTask; }
        var dialog = new SaveFileDialog
        {
            Filter = "Markdown|*.md", FileName = "视觉验证报告_" + DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture) + ".md",
            InitialDirectory = Path.Combine(_environment.DataRoot, "output")
        };
        Directory.CreateDirectory(dialog.InitialDirectory);
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return Task.CompletedTask;
        File.WriteAllText(dialog.FileName, VisionCaseReport.Markdown(_environment, done.Select(r => (r.Result!, r.Mode))), new UTF8Encoding(true));
        return Task.CompletedTask;
    }

    private IReadOnlyList<string> NodeTypes(VisionCase item)
    {
        try { return VisionCaseRunner.Build(item, _environment.Nodes, _environment.DataRoot).Document.Nodes.Select(n => n.Node.NodeType).ToList(); }
        catch (Exception ex) when (ex is InvalidOperationException or KeyNotFoundException or ArgumentException) { return Array.Empty<string>(); }
    }

    private string DisplayName(string type) => _descriptors.TryGetValue(type, out var d) && !string.IsNullOrEmpty(d.DisplayName) ? d.DisplayName! : type;
    private static bool IsVision(string type) => type.StartsWith("Vision", StringComparison.Ordinal);
    private static string Category(string? category) => category is null ? "" : category.Substring(category.LastIndexOf('/') + 1);
    private static string Ms(TimeSpan elapsed) => VisionCaseReport.Duration(elapsed);
    private static string Verdict(EVisionCaseVerdict verdict) => VisionCaseReport.Verdict(verdict);

    // ---- 小工具 ----

    private static Pill Metric(StatusKind kind) => new() { Kind = kind, ShowDot = true };

    private static ScrollViewer Scroll(UIElement? content = null) => new()
    {
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = content
    };

    private static TextBlock Text(string? text, string? style = null, bool wrap = false)
    {
        var block = new TextBlock
        {
            Text = text ?? string.Empty, VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap, TextTrimming = wrap ? TextTrimming.None : TextTrimming.CharacterEllipsis
        };
        if (style is not null) block.SetResourceReference(StyleProperty, style);
        else block.SetResourceReference(TextBlock.ForegroundProperty, ModernKeys.Text);
        return block;
    }

    private static Button Button(string? text, string? icon, Func<Task> click, string? style = null, string? tip = null)
    {
        var button = new Button { Content = text, ToolTip = tip };
        if (icon is not null) Modern.SetIcon(button, icon);
        if (style is not null) button.SetResourceReference(StyleProperty, style);
        button.Click += async (_, _) => await Guarded(click, button);
        return button;
    }

    private static async Task Guarded(Func<Task> action, DependencyObject? owner = null)
    {
        try { await action(); }
        catch (Exception ex) { MessageBox.Show(owner is null ? null : Window.GetWindow(owner), ex.Message, "视觉验证", MessageBoxButton.OK, MessageBoxImage.Error); }
    }
}

/// <summary>节点覆盖表的一行。</summary>
/// <param name="Name">节点显示名。</param><param name="Type">节点类型键。</param><param name="Category">分类。</param>
/// <param name="Cases">用到它的案例编号。</param><param name="State">验证状态。</param><param name="Kind">状态颜色。</param>
public sealed record VisionCaseCoverageRow(string Name, string Type, string Category, string Cases, string State, StatusKind Kind);

internal static class VisionCasePanelLayout
{
    public static T At<T>(this T element, int row, int column = 0) where T : UIElement
    {
        Grid.SetRow(element, row);
        Grid.SetColumn(element, column);
        return element;
    }

    public static T Dock<T>(this T element, Dock dock) where T : UIElement
    {
        DockPanel.SetDock(element, dock);
        return element;
    }

    public static T Margin<T>(this T element, double left, double top, double right, double bottom) where T : FrameworkElement
    {
        element.Margin = new Thickness(left, top, right, bottom);
        return element;
    }

    public static T Left<T>(this T element) where T : FrameworkElement
    {
        element.HorizontalAlignment = HorizontalAlignment.Left;
        return element;
    }

    public static T Back<T>(this T element, string key) where T : Panel
    {
        element.SetResourceReference(Panel.BackgroundProperty, key);
        return element;
    }
}
