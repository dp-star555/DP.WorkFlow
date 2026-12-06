using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace DP.WorkFlow.Vision.UI.Wpf;

/// <summary>
/// 所有视觉节点共用的左侧“结果表格”页：一行一个实例或一个图形，列由结果对象自动生成；
/// 选中一行时右侧画布用品红色高亮该实例，状态栏显示该行说明。
/// </summary>
internal sealed class VisionResultTableControl : DockPanel
{
    private readonly VisionFrameEditorPageModel _model;
    private readonly DataGrid _grid = new()
    {
        IsReadOnly = true, AutoGenerateColumns = false, CanUserAddRows = false, CanUserDeleteRows = false,
        SelectionMode = DataGridSelectionMode.Single, SelectionUnit = DataGridSelectionUnit.FullRow, HeadersVisibility = DataGridHeadersVisibility.Column
    };
    private readonly TextBlock _title = new() { Margin = new Thickness(2, 2, 2, 6), TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _empty = new()
    {
        Text = "暂无结果\n运行流程或点画布工具栏的“运行”后，这里列出每个结果实例。", TextAlignment = TextAlignment.Center,
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
    };
    private bool _syncing;

    public VisionResultTableControl(VisionFrameEditorPageModel model)
    {
        _model = model;
        SetDock(_title, Dock.Top);
        Children.Add(_title);
        var body = new Grid();
        body.Children.Add(_grid); body.Children.Add(_empty);
        Children.Add(body);
        _grid.SelectionChanged += (_, _) =>
        {
            if (_syncing) return;
            int row = _grid.SelectedIndex;
            if (row < _model.ResultTable.Rows.Count) _model.SelectResultRow(row);
        };
        Loaded += (_, _) => { _model.ResultTableChanged -= OnChanged; _model.ResultTableChanged += OnChanged; Reload(); };
        Unloaded += (_, _) => _model.ResultTableChanged -= OnChanged;
        Reload();
    }

    private void OnChanged(object? sender, EventArgs e) => Dispatcher.BeginInvoke(new Action(Reload));

    private void Reload()
    {
        var table = _model.ResultTable;
        _syncing = true;
        try
        {
            _grid.Columns.Clear();
            for (int i = 0; i < table.Columns.Count; i++)
                _grid.Columns.Add(new DataGridTextColumn { Header = table.Columns[i], Binding = new Binding($"Cells[{i}]"), Width = DataGridLength.Auto });
            _grid.ItemsSource = table.Rows;
            _grid.SelectedIndex = -1;
            _title.Text = table.Title;
            _grid.Visibility = table.Rows.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            _empty.Visibility = table.Rows.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
        }
        finally { _syncing = false; }
    }
}
