using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace DP.WorkFlow.Vision.UI.Wpf;

/// <summary>
/// 所有视觉节点共用的左侧“结果表格”页：一行一个实例或一个图形，列由结果对象自动生成；
/// 选中一行时右侧画布用品红色高亮该实例，状态栏显示该行说明。
/// 点列头排序（再点切换升降序）；结果里有多个列表时可切换；可只看 NG 或按列条件筛选；可导出 CSV。
/// </summary>
internal sealed class VisionResultTableControl : DockPanel
{
    private readonly VisionFrameEditorPageModel _model;
    private readonly DataGrid _grid = new()
    {
        IsReadOnly = true, AutoGenerateColumns = false, CanUserAddRows = false, CanUserDeleteRows = false, CanUserSortColumns = true,
        SelectionMode = DataGridSelectionMode.Single, SelectionUnit = DataGridSelectionUnit.FullRow, HeadersVisibility = DataGridHeadersVisibility.Column
    };
    private readonly TextBlock _title = new() { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly ComboBox _list = new() { MinWidth = 120, Height = 28, Margin = new Thickness(6, 0, 0, 0), Visibility = Visibility.Collapsed };
    private readonly Button _export = new() { Content = "导出 CSV", Height = 28, Padding = new Thickness(10, 0, 10, 0), Margin = new Thickness(6, 0, 0, 0) };
    private readonly TextBlock _empty = new()
    {
        Text = "暂无结果\n运行流程或点画布工具栏的“运行”后，这里列出每个结果实例。", TextAlignment = TextAlignment.Center,
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
    };
    private readonly CheckBox _ngOnly = new() { Content = "只看 NG", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
    private readonly TextBox _filter = new() { Height = 28, VerticalContentAlignment = VerticalAlignment.Center, ToolTip = "筛选：面积>100 类别=划痕（列名与表头一致），或任意文字；空格分隔，全部满足才显示" };
    private readonly System.Windows.Threading.DispatcherTimer _filterDelay = new() { Interval = TimeSpan.FromMilliseconds(300) };
    private bool _syncing;

    public VisionResultTableControl(VisionFrameEditorPageModel model)
    {
        _model = model;
        var header = new DockPanel { Margin = new Thickness(2, 2, 2, 6) };
        SetDock(_export, Dock.Right); SetDock(_list, Dock.Right);
        header.Children.Add(_export); header.Children.Add(_list); header.Children.Add(_title);
        SetDock(header, Dock.Top);
        Children.Add(header);
        var filterBar = new DockPanel { Margin = new Thickness(2, 0, 2, 6) };
        SetDock(_ngOnly, Dock.Left);
        filterBar.Children.Add(_ngOnly); filterBar.Children.Add(_filter);
        SetDock(filterBar, Dock.Top);
        Children.Add(filterBar);
        // 条件文字停顿 300 ms 后再筛选，避免每个字符都重排几千行。
        _filter.TextChanged += (_, _) => { if (_syncing) return; _filterDelay.Stop(); _filterDelay.Start(); };
        _filterDelay.Tick += (_, _) => { _filterDelay.Stop(); _model.FilterResultTable(_ngOnly.IsChecked == true, _filter.Text); };
        _ngOnly.Checked += (_, _) => { if (!_syncing) _model.FilterResultTable(true, _filter.Text); };
        _ngOnly.Unchecked += (_, _) => { if (!_syncing) _model.FilterResultTable(false, _filter.Text); };
        var body = new Grid();
        body.Children.Add(_grid); body.Children.Add(_empty);
        Children.Add(body);
        _grid.SelectionChanged += (_, _) =>
        {
            if (_syncing) return;
            int row = _grid.SelectedIndex;
            if (row < _model.ResultTable.Rows.Count) _model.SelectResultRow(row);
        };
        // 排序由模型做（数值按大小比较），表格只显示箭头。
        _grid.Sorting += (_, e) => { e.Handled = true; _model.SortResultTable(_grid.Columns.IndexOf(e.Column)); };
        _list.SelectionChanged += (_, _) => { if (!_syncing && _list.SelectedItem is string list) _model.SelectResultList(list); };
        _export.Click += (_, _) => Export();
        Loaded += (_, _) =>
        {
            _model.ResultTableChanged -= OnChanged; _model.ResultTableChanged += OnChanged;
            _model.ResultSelectionChanged -= OnSelectionChanged; _model.ResultSelectionChanged += OnSelectionChanged;
            Reload();
        };
        Unloaded += (_, _) => { _model.ResultTableChanged -= OnChanged; _model.ResultSelectionChanged -= OnSelectionChanged; _filterDelay.Stop(); };
        // 实例带判定时按判定着色：NG 红、OK 绿。
        _grid.LoadingRow += (_, e) =>
        {
            // 行容器会复用：没有判定的行要清掉上一次的颜色。
            if ((e.Row.Item as VisionResultRow)?.Passed is { } passed)
                e.Row.Foreground = new System.Windows.Media.SolidColorBrush(passed ? System.Windows.Media.Color.FromRgb(0x22, 0xC5, 0x5E) : System.Windows.Media.Color.FromRgb(0xEF, 0x44, 0x44));
            else e.Row.ClearValue(Control.ForegroundProperty);
        };
        Reload();
    }

    private void OnChanged(object? sender, EventArgs e) => Dispatcher.BeginInvoke(new Action(Reload));

    // 画布上点中实例：选中对应行并滚动到可见处。
    private void OnSelectionChanged(object? sender, EventArgs e) => Dispatcher.BeginInvoke(new Action(() =>
    {
        int row = _model.SelectedResultRow;
        _syncing = true;
        try
        {
            _grid.SelectedIndex = row < _model.ResultTable.Rows.Count ? row : -1;
            if (_grid.SelectedItem is { } item) _grid.ScrollIntoView(item);
        }
        finally { _syncing = false; }
    }));

    private void Export()
    {
        var table = _model.ResultTable;
        if (table.Rows.Count == 0) return;
        var dialog = new Microsoft.Win32.SaveFileDialog { Title = "导出结果表格", Filter = "CSV 文件|*.csv", FileName = $"{(table.List ?? "结果")}_{DateTime.Now:yyyyMMdd_HHmmss}.csv" };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        try { table.WriteCsv(dialog.FileName); }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException) { MessageBox.Show(Window.GetWindow(this)!, ex.Message, "导出失败", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    private void Reload()
    {
        var table = _model.ResultTable;
        _syncing = true;
        try
        {
            _grid.Columns.Clear();
            for (int i = 0; i < table.Columns.Count; i++)
                _grid.Columns.Add(new DataGridTextColumn
                {
                    Header = table.Columns[i], Binding = new Binding($"Cells[{i}]"), Width = DataGridLength.Auto,
                    SortDirection = i != table.SortColumn ? null : table.SortDescending ? ListSortDirection.Descending : ListSortDirection.Ascending
                });
            _grid.ItemsSource = table.Rows;
            _grid.SelectedIndex = -1;
            _title.Text = _model.ResultFilterError is { } error ? $"{table.Caption}  （{error}）" : table.Caption;
            _empty.Text = table.Filter is not null && table.TotalRows > 0 ? "没有满足筛选条件的行" : "暂无结果\n运行流程或点画布工具栏的“运行”后，这里列出每个结果实例。";
            _ngOnly.IsChecked = _model.ResultFilter.NgOnly;
            _grid.Visibility = table.Rows.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            _empty.Visibility = table.Rows.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
            _export.IsEnabled = table.Rows.Count > 0;
            _list.Visibility = table.Lists.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
            _list.ItemsSource = table.Lists;
            _list.SelectedItem = table.List;
        }
        finally { _syncing = false; }
    }
}
