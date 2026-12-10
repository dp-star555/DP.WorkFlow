using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using DP.Vision.Algorithms;
using DP.WorkFlow.Samples.Cases;
using Microsoft.Win32;

namespace DP.WorkFlow.Samples.TestBench;

/// <summary>
/// 选择性验证面板：按组列出全部案例，勾选后批量运行（后台、与编辑器互不影响），逐条显示通过/未通过/出错/跳过；
/// 选中一条看解析和检查明细，可以打开到右侧编辑器里查看、单步、改参数；“节点覆盖”页列出每个视觉节点被哪些案例用到。
/// </summary>
internal sealed class CaseBenchPanel : Grid
{
    private static readonly Brush Muted = Frozen(0x64, 0x74, 0x8B);
    private static readonly Brush Pass = Frozen(0x15, 0x80, 0x3D);
    private static readonly Brush Fail = Frozen(0xB9, 0x1C, 0x1C);
    private static readonly Brush Warn = Frozen(0xC2, 0x41, 0x0C);
    private static readonly Brush Busy = Frozen(0x1D, 0x4E, 0xD8);

    private readonly VisionCaseEnvironment _environment;
    private readonly List<Row> _rows = new();
    private readonly TreeView _tree = new() { BorderThickness = new Thickness(0) };
    private readonly TextBox _filter = new() { Margin = new Thickness(0, 0, 0, 6), ToolTip = "按编号、名称、节点类型或节点名筛选" };
    private readonly TextBlock _summary = new() { Foreground = Muted, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 6) };
    private readonly Button _run, _stop;
    private readonly ComboBox _mode = new() { Margin = new Thickness(0, 0, 6, 6), MinWidth = 120, VerticalContentAlignment = VerticalAlignment.Center };
    private readonly ScrollViewer _analysis = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private readonly ScrollViewer _checks = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private readonly TabControl _tabs = new();
    private readonly ListView _coverage = new();
    private readonly Dictionary<VisionCase, IReadOnlyList<string>> _nodeTypes;
    private readonly IReadOnlyDictionary<string, WorkflowNodeDescriptor> _descriptors;
    private CancellationTokenSource? _cancel;
    private Row? _selected;

    /// <summary>请求把案例流程打开到编辑器。</summary>
    public event Func<VisionCase, Task>? OpenCaseRequested;
    /// <summary>请求新建“用自己的数据”的流程。</summary>
    public event EventHandler<TestBenchDemo>? OpenDemoRequested;

    public CaseBenchPanel(VisionCaseEnvironment environment, IReadOnlyList<VisionCase> cases, IReadOnlyList<string> problems)
    {
        _environment = environment;
        _descriptors = environment.Nodes.Snapshot();
        _nodeTypes = cases.ToDictionary(c => c, c => NodeTypes(c));
        Margin = new Thickness(8);
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star), MinHeight = 120 });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(1.2, GridUnitType.Star), MinHeight = 120 });

        var top = new StackPanel();
        top.Children.Add(new TextBlock { Text = "视觉验证案例", FontSize = 15, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 0, 0, 4) });
        top.Children.Add(new TextBlock
        {
            Text = $"{cases.Count} 个案例覆盖 {_nodeTypes.Values.SelectMany(t => t).Distinct().Count(IsVision)} 个视觉节点。勾选要验证的案例后点“运行勾选”；选中一条看解析，或打开到右侧编辑器。",
            Foreground = Muted, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 6)
        });
        var bar = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
        _run = Tool("▶ 运行勾选", RunCheckedAsync, "按顺序在后台运行勾选的案例；编辑器里的流程不受影响。");
        _stop = Tool("■ 停止", () => { _cancel?.Cancel(); return Task.CompletedTask; }, "运行完当前案例后停止。");
        _stop.IsEnabled = false;
        foreach (var mode in new[] { EVisionCaseMode.Design, EVisionCaseMode.OtherEngines, EVisionCaseMode.AbnormalParameters })
            _mode.Items.Add(new ComboBoxItem { Content = VisionCaseModes.Name(mode), Tag = mode, ToolTip = ModeTip(mode) });
        _mode.SelectedIndex = 0;
        _mode.ToolTip = "验证方式：按设计核对结果；换成其他引擎的实现再核对；或逐个注入异常参数做深度测试。";
        bar.Children.Add(_mode); bar.Children.Add(_run); bar.Children.Add(_stop);
        bar.Children.Add(Tool("全选", () => Check(_ => true)));
        bar.Children.Add(Tool("全不选", () => Check(_ => false)));
        bar.Children.Add(Tool("只选未通过", () => Check(r => r.Result is { Verdict: not EVisionCaseVerdict.Passed and not EVisionCaseVerdict.Skipped }), "勾选上次未通过或出错的案例。"));
        bar.Children.Add(Tool("导出报告", ExportReport, "把本次结果写成 Markdown 报告（含每条检查的实际值）。"));
        top.Children.Add(bar);
        top.Children.Add(_filter);
        top.Children.Add(_summary);
        Children.Add(top);

        foreach (var group in cases.GroupBy(c => c.Group))
        {
            var groupBox = new CheckBox { IsChecked = true, VerticalAlignment = VerticalAlignment.Center };
            var groupItem = new TreeViewItem { IsExpanded = true, Header = Line(groupBox, new TextBlock { Text = group.Key, FontWeight = FontWeights.SemiBold }) };
            var members = new List<Row>();
            foreach (var item in group)
            {
                var row = new Row(item);
                row.Item.Selected += (_, e) => { e.Handled = true; Select(row); };
                row.Item.MouseDoubleClick += async (_, e) => { e.Handled = true; await OpenAsync(row.Case); };
                groupItem.Items.Add(row.Item);
                members.Add(row); _rows.Add(row);
            }
            groupBox.Click += (_, _) => { foreach (var row in members) row.Check.IsChecked = groupBox.IsChecked == true; UpdateSummary(); };
            _tree.Items.Add(groupItem);
        }
        foreach (var row in _rows) row.Check.Click += (_, _) => UpdateSummary();
        _filter.TextChanged += (_, _) => ApplyFilter();
        SetRow(_tree, 1);
        Children.Add(_tree);

        var splitter = new GridSplitter { Height = 5, HorizontalAlignment = HorizontalAlignment.Stretch, Background = Frozen(0xE2, 0xE8, 0xF0) };
        SetRow(splitter, 2);
        Children.Add(splitter);

        _tabs.Items.Add(new TabItem { Header = "解析", Content = _analysis });
        _tabs.Items.Add(new TabItem { Header = "检查结果", Content = _checks });
        _tabs.Items.Add(new TabItem { Header = "节点覆盖", Content = _coverage });
        _tabs.Items.Add(new TabItem { Header = "数据与算法", Content = More(problems) });
        SetRow(_tabs, 3);
        Children.Add(_tabs);
        BuildCoverage();
        UpdateSummary();
        if (_rows.Count > 0) _rows[0].Item.IsSelected = true;
    }

    private sealed class Row
    {
        public Row(VisionCase item)
        {
            Case = item;
            Check = new CheckBox { IsChecked = true, VerticalAlignment = VerticalAlignment.Center };
            Status = new TextBlock { Text = "○", Foreground = Muted, Width = 16, TextAlignment = TextAlignment.Center, FontWeight = FontWeights.Bold };
            Title = new TextBlock { Text = item.Id + "  " + item.Title, TextTrimming = TextTrimming.CharacterEllipsis };
            Time = new TextBlock { Foreground = Muted, Margin = new Thickness(6, 0, 0, 0) };
            Item = new TreeViewItem { Header = CaseBenchPanel.Line(Check, Status, Title, Time), ToolTip = item.Summary };
        }
        public VisionCase Case { get; }
        public CheckBox Check { get; }
        public TextBlock Status { get; }
        public TextBlock Title { get; }
        public TextBlock Time { get; }
        public TreeViewItem Item { get; }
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
        var selected = _rows.Where(r => r.Check.IsChecked == true && r.Item.Visibility == Visibility.Visible).ToList();
        if (selected.Count == 0) { MessageBox.Show(Window.GetWindow(this), "没有勾选案例。", "验证", MessageBoxButton.OK, MessageBoxImage.Information); return; }
        _cancel = new CancellationTokenSource();
        var mode = SelectedMode;
        _run.IsEnabled = false; _stop.IsEnabled = true; _mode.IsEnabled = false;
        var watch = Stopwatch.StartNew();
        foreach (var row in selected) Show(row, null, "…", Busy, "等待");
        try
        {
            foreach (var row in selected)
            {
                if (_cancel.IsCancellationRequested) { Show(row, null, "○", Muted, ""); continue; }
                Show(row, null, "…", Busy, "运行中");
                VisionCaseResult result;
                var current = row;
                var progress = new Progress<string>(step => current.Time.Text = "运行中 " + step);
                var token = _cancel.Token;
                try { result = await Task.Run(() => VisionCaseModes.RunAsync(current.Case, _environment, mode, progress, token)); }
                catch (OperationCanceledException) { Show(row, null, "○", Muted, "已停止"); continue; }
                row.Result = result; row.Mode = mode;
                var (glyph, brush) = Glyph(result.Verdict);
                Show(row, result, glyph, brush, result.Verdict == EVisionCaseVerdict.Skipped ? "跳过" : Ms(result.Elapsed));
                if (ReferenceEquals(row, _selected)) ShowDetails(row);
                UpdateSummary();
            }
        }
        finally
        {
            _run.IsEnabled = true; _stop.IsEnabled = false; _mode.IsEnabled = true;
            _cancel.Dispose(); _cancel = null;
            UpdateSummary(watch.Elapsed);
            BuildCoverage();
        }
    }

    private static void Show(Row row, VisionCaseResult? result, string glyph, Brush brush, string time)
    {
        row.Status.Text = glyph; row.Status.Foreground = brush; row.Time.Text = time;
        row.Item.ToolTip = result is null ? row.Case.Summary : row.Case.Summary + "\n" + result.Message;
    }

    private static (string, Brush) Glyph(EVisionCaseVerdict verdict) => verdict switch
    {
        EVisionCaseVerdict.Passed => ("✓", Pass),
        EVisionCaseVerdict.Failed => ("✗", Fail),
        EVisionCaseVerdict.Error => ("!", Warn),
        _ => ("–", Muted),
    };

    private void UpdateSummary(TimeSpan? elapsed = null)
    {
        int Count(EVisionCaseVerdict v) => _rows.Count(r => r.Result?.Verdict == v);
        int checkedCount = _rows.Count(r => r.Check.IsChecked == true);
        var text = $"已勾选 {checkedCount}/{_rows.Count}";
        if (_rows.Any(r => r.Result is not null))
            text += $"；通过 {Count(EVisionCaseVerdict.Passed)}，未通过 {Count(EVisionCaseVerdict.Failed)}，出错 {Count(EVisionCaseVerdict.Error)}，跳过 {Count(EVisionCaseVerdict.Skipped)}";
        if (elapsed is { } e) text += $"；本次用时 {e.TotalSeconds:F1} s";
        _summary.Text = text;
    }

    private Task Check(Func<Row, bool> predicate)
    {
        foreach (var row in _rows) row.Check.IsChecked = predicate(row);
        UpdateSummary();
        return Task.CompletedTask;
    }

    private void ApplyFilter()
    {
        var text = _filter.Text.Trim();
        foreach (TreeViewItem group in _tree.Items)
        {
            bool any = false;
            foreach (TreeViewItem item in group.Items)
            {
                var row = _rows.First(r => ReferenceEquals(r.Item, item));
                bool match = text.Length == 0 || Matches(row.Case, text);
                item.Visibility = match ? Visibility.Visible : Visibility.Collapsed;
                any |= match;
            }
            group.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private bool Matches(VisionCase item, string text) =>
        (item.Id + " " + item.Title + " " + item.Group + " " + item.Summary).IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0
        || _nodeTypes[item].Any(t => t.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0 || DisplayName(t).IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0);

    // ---- 详情 ----

    private void Select(Row row)
    {
        _selected = row;
        ShowDetails(row);
    }

    private void ShowDetails(Row row)
    {
        var item = row.Case;
        var stack = new StackPanel { Margin = new Thickness(6) };
        stack.Children.Add(new TextBlock { Text = item.Id + "  " + item.Title, FontSize = 14, FontWeight = FontWeights.Bold, TextWrapping = TextWrapping.Wrap });
        stack.Children.Add(new TextBlock { Text = item.Summary, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 6) });
        var buttons = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
        buttons.Children.Add(Tool("打开到编辑器", () => OpenAsync(item), "新建流程并放好本案例的节点，可以运行、单步、双击节点看图像页和参数。"));
        buttons.Children.Add(Tool("只运行这个", async () => { foreach (var r in _rows) r.Check.IsChecked = ReferenceEquals(r, row); UpdateSummary(); await RunCheckedAsync(); }));
        stack.Children.Add(buttons);
        stack.Children.Add(new TextBlock
        {
            Text = "用到的节点：" + string.Join("、", _nodeTypes[item].Where(IsVision).Distinct().Select(DisplayName)) + (item.Runs > 1 ? $"；连续运行 {item.Runs} 次" : ""),
            Foreground = Muted, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 6)
        });
        if (item.Unavailable?.Invoke(_environment) is { } reason)
            stack.Children.Add(new TextBlock { Text = "当前不能运行：" + reason, Foreground = Warn, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 6) });
        foreach (var paragraph in item.Analysis.Replace("\r\n", "\n").Split(new[] { "\n\n" }, StringSplitOptions.RemoveEmptyEntries))
            stack.Children.Add(Paragraph(paragraph.Trim()));
        _analysis.Content = stack;

        var checks = new StackPanel { Margin = new Thickness(6) };
        if (row.Result is not { } result)
        {
            checks.Children.Add(new TextBlock { Text = "还没有运行。检查项：", Foreground = Muted });
            foreach (var check in item.Checks)
                checks.Children.Add(new TextBlock { Text = "○ " + (check.Run is int run ? $"[第 {run + 1} 次] " : "") + check.Description, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) });
        }
        else
        {
            var (glyph, brush) = Glyph(result.Verdict);
            checks.Children.Add(new TextBlock { Text = $"[{VisionCaseModes.Name(row.Mode)}] {glyph} {Verdict(result.Verdict)}：{result.Message}（{Ms(result.Elapsed)}）", Foreground = brush, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
            bool runs = item.Runs > 1 && row.Mode == EVisionCaseMode.Design;
            foreach (var outcome in result.Checks)
            {
                var line = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0) };
                line.Inlines.Add(new Run((outcome.Passed ? "✓ " : "✗ ") + (runs ? $"[第 {outcome.Run + 1} 次] " : "")) { Foreground = outcome.Passed ? Pass : Fail, FontWeight = FontWeights.Bold });
                line.Inlines.Add(new Run(outcome.Description));
                line.Inlines.Add(new Run("  → " + outcome.Actual) { Foreground = Muted });
                checks.Children.Add(line);
            }
        }
        _checks.Content = checks;
    }

    private static TextBlock Paragraph(string text)
    {
        var block = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8), LineHeight = 19 };
        if (text.StartsWith("【", StringComparison.Ordinal) && text.IndexOf('】') is int end and > 0)
        {
            block.Inlines.Add(new Run(text.Substring(0, end + 1)) { FontWeight = FontWeights.SemiBold, Foreground = Busy });
            block.Inlines.Add(new Run(text.Substring(end + 1)));
        }
        else block.Text = text;
        return block;
    }

    private async Task OpenAsync(VisionCase item)
    {
        if (OpenCaseRequested is { } open) await open(item);
    }

    // ---- 节点覆盖 ----

    private void BuildCoverage()
    {
        var rows = _descriptors.Values.Where(d => IsVision(d.NodeType)).OrderBy(d => d.Category, StringComparer.Ordinal).ThenBy(d => d.NodeType, StringComparer.Ordinal)
            .Select(d =>
            {
                var users = _rows.Where(r => _nodeTypes[r.Case].Contains(d.NodeType)).ToList();
                string state = users.Count == 0 ? "未覆盖"
                    : users.All(r => r.Result is null) ? "未运行"
                    : users.Any(r => r.Result?.Verdict is EVisionCaseVerdict.Failed or EVisionCaseVerdict.Error) ? "有未通过"
                    : users.Any(r => r.Result?.Verdict == EVisionCaseVerdict.Passed) ? "通过" : "跳过";
                return new CoverageRow(d.DisplayName ?? d.NodeType, d.NodeType, Category(d.Category), string.Join(" ", users.Select(r => r.Case.Id)), state);
            }).ToList();
        var view = new GridView();
        foreach (var (header, path, width) in new[] { ("节点", nameof(CoverageRow.Name), 120.0), ("分类", nameof(CoverageRow.Category), 70.0), ("案例", nameof(CoverageRow.Cases), 110.0), ("状态", nameof(CoverageRow.State), 64.0), ("类型", nameof(CoverageRow.Type), 170.0) })
            view.Columns.Add(new GridViewColumn { Header = header, Width = width, DisplayMemberBinding = new System.Windows.Data.Binding(path) });
        _coverage.View = view;
        _coverage.ItemsSource = rows;
        _coverage.ToolTip = $"{rows.Count(r => r.Cases.Length > 0)}/{rows.Count} 个视觉节点被案例覆盖";
    }

    /// <summary>覆盖表的一行。</summary>
    public sealed record CoverageRow(string Name, string Type, string Category, string Cases, string State);

    // ---- 其他 ----

    private ScrollViewer More(IReadOnlyList<string> problems)
    {
        var stack = new StackPanel { Margin = new Thickness(6) };
        stack.Children.Add(Header("用自己的数据"));
        stack.Children.Add(new TextBlock { Text = "新建只含读取节点的流程，再从工具箱拖算子进来。", Foreground = Muted, TextWrapping = TextWrapping.Wrap });
        stack.Children.Add(Tool("图片…", () => Pick("图像|*.png;*.bmp;*.jpg;*.jpeg;*.tif;*.tiff;*.pgm;*.ppm|所有文件|*.*", TestBenchDemos.Image)));
        stack.Children.Add(Tool("图片文件夹（逐张读取）…", PickImageFolder));
        stack.Children.Add(Tool("深度图 TIFF…", () => Pick("深度图|*.tif;*.tiff|所有文件|*.*", TestBenchDemos.HeightMap)));
        stack.Children.Add(Tool("点云 PLY / PCD / XYZ…", () => Pick("点云文件|*.ply;*.pcd;*.xyz;*.txt;*.csv;*.asc;*.pts|所有文件|*.*", TestBenchDemos.PointCloud)));
        stack.Children.Add(Tool("空白流程", () => { OpenDemoRequested?.Invoke(this, new TestBenchDemo("自己的数据", "空白流程", "", _ => { })); return Task.CompletedTask; }));

        stack.Children.Add(Header("案例数据"));
        stack.Children.Add(new TextBlock { Text = _environment.DataRoot, Foreground = Muted, TextWrapping = TextWrapping.Wrap });
        stack.Children.Add(new TextBlock { Text = "全部由程序生成（含 OCR/深度学习案例用的小模型，在 2d\\deep 下），删掉后重启会重新生成。换成自己的模型：在编辑器里打开案例，把节点里的模型路径（深度学习节点的“模型文件”，OCR 在“算法实现”设置里）指向自己的 .onnx。", Foreground = Muted, TextWrapping = TextWrapping.Wrap });
        stack.Children.Add(Tool("打开数据文件夹", () =>
        {
            Directory.CreateDirectory(_environment.DataRoot);
            Process.Start(new ProcessStartInfo("explorer.exe", "\"" + _environment.DataRoot + "\"") { UseShellExecute = true });
            return Task.CompletedTask;
        }));

        stack.Children.Add(Header("已加载的算法"));
        foreach (var engine in _environment.Algorithms.Implementations.GroupBy(i => i.Engine).OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
            stack.Children.Add(new TextBlock { Text = $"{engine.Key}：{engine.Count()} 个实现" });
        if (!_environment.Algorithms.Implementations.Any(i => i.Engine.IndexOf("halcon", StringComparison.OrdinalIgnoreCase) >= 0))
            stack.Children.Add(new TextBlock { Text = "HALCON：未加载（装了 HALCON 并设置 HALCONROOT 后重新编译即可带上；案例默认用 OpenCV/托管实现，在节点“算法实现”里可切换）。", Foreground = Muted, TextWrapping = TextWrapping.Wrap });
        if (problems.Count > 0)
        {
            stack.Children.Add(Header("启动问题"));
            foreach (var problem in problems) stack.Children.Add(new TextBlock { Text = problem, Foreground = Warn, TextWrapping = TextWrapping.Wrap });
        }
        return new ScrollViewer { Content = stack, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }

    private Task Pick(string filter, Func<string, TestBenchDemo> create)
    {
        var dialog = new OpenFileDialog { Filter = filter, CheckFileExists = true };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true) OpenDemoRequested?.Invoke(this, create(dialog.FileName));
        return Task.CompletedTask;
    }

    private Task PickImageFolder()
    {
        var dialog = new OpenFolderDialog { Title = "选择图片文件夹" };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true) OpenDemoRequested?.Invoke(this, TestBenchDemos.ImageFolder(dialog.FolderName));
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
        var text = new StringBuilder();
        text.AppendLine("# 视觉验证报告").AppendLine();
        text.AppendLine($"时间：{DateTime.Now:yyyy-MM-dd HH:mm:ss}；算法：{string.Join("，", _environment.Algorithms.Implementations.GroupBy(i => i.Engine).Select(g => $"{g.Key} {g.Count()}"))}").AppendLine();
        text.AppendLine("| 案例 | 验证方式 | 结论 | 用时 | 说明 |").AppendLine("|---|---|---|---|---|");
        foreach (var row in done) text.AppendLine($"| {row.Case.Id} {row.Case.Title} | {VisionCaseModes.Name(row.Mode)} | {Verdict(row.Result!.Verdict)} | {Ms(row.Result.Elapsed)} | {row.Result.Message.Replace("|", "/")} |");
        foreach (var row in done.Where(r => r.Result!.Checks.Count > 0))
        {
            text.AppendLine().AppendLine($"## {row.Case.Id} {row.Case.Title}").AppendLine();
            foreach (var check in row.Result!.Checks)
                text.AppendLine($"- {(check.Passed ? "✓" : "✗")} {(row.Case.Runs > 1 && row.Mode == EVisionCaseMode.Design ? $"[第 {check.Run + 1} 次] " : "")}{check.Description} → {check.Actual}");
        }
        File.WriteAllText(dialog.FileName, text.ToString(), new UTF8Encoding(true));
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
    private static string Ms(TimeSpan elapsed) => elapsed.TotalMilliseconds < 1000 ? $"{elapsed.TotalMilliseconds:F0} ms" : $"{elapsed.TotalSeconds:F1} s";
    private static string Verdict(EVisionCaseVerdict verdict) => verdict switch
    {
        EVisionCaseVerdict.Passed => "通过", EVisionCaseVerdict.Failed => "未通过", EVisionCaseVerdict.Error => "出错", _ => "跳过",
    };

    private static StackPanel Line(params UIElement[] children)
    {
        var line = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var child in children)
        {
            if (child is FrameworkElement element && element.Margin == default) element.Margin = new Thickness(0, 0, 4, 0);
            line.Children.Add(child);
        }
        return line;
    }

    private static Button Tool(string text, Func<Task> click, string? tip = null)
    {
        var button = new Button { Content = text, Padding = new Thickness(8, 3, 8, 3), Margin = new Thickness(0, 0, 6, 6), ToolTip = tip };
        button.Click += async (_, _) =>
        {
            try { await click(); }
            catch (Exception ex) { MessageBox.Show(Window.GetWindow(button), ex.Message, "错误", MessageBoxButton.OK, MessageBoxImage.Error); }
        };
        return button;
    }

    private static TextBlock Header(string text) => new() { Text = text, FontSize = 13.5, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 10, 0, 4) };

    private static Brush Frozen(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }
}
