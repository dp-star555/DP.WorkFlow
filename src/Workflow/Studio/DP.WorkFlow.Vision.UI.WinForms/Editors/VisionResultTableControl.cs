using ModernUI.WinForms;

namespace DP.WorkFlow.Vision.UI.WinForms;

/// <summary>
/// 所有视觉节点共用的左侧“结果表格”页：一行一个实例（连通域、匹配、条码、缺陷……）或一个图形，
/// 列由结果对象自动生成；选中一行时右侧画布用品红色高亮该实例，状态栏显示该行说明。
/// 点列头排序（再点切换升降序）；结果里有多个列表时可切换；可只看 NG 或按列条件筛选；可导出 CSV。
/// 表格用虚拟模式，几千行也只绘制可见行。
/// </summary>
internal sealed class VisionResultTableControl : UserControl
{
    private static ModernTheme Theme => DP.WorkFlow.UI.WinForms.WorkflowWinFormsTheme.Modern;
    private readonly VisionFrameEditorPageModel _model;
    private readonly ModernDataGridView _grid = new()
    {
        Dock = DockStyle.Fill, Theme = Theme, ReadOnly = true, AllowUserToAddRows = false, AllowUserToDeleteRows = false,
        AllowUserToResizeRows = false, MultiSelect = false, SelectionMode = DataGridViewSelectionMode.FullRowSelect,
        RowHeadersVisible = false, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.DisplayedCells, VirtualMode = true
    };
    private readonly ModernCheckbox _ngOnly = new() { Dock = DockStyle.Left, Text = "只看 NG", Width = 90, Theme = Theme };
    private readonly ModernInput _filter = new() { Dock = DockStyle.Fill, Theme = Theme, PlaceholderText = "筛选：面积>100 类别=划痕 或任意文字" };
    private readonly System.Windows.Forms.Timer _filterDelay = new() { Interval = 300 };
    private VisionResultTable _shown = VisionResultTable.Empty;
    private readonly Label _title = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true };
    private readonly ModernSelect _list = new() { Dock = DockStyle.Right, Width = 130, Theme = Theme, DropDownAnimationDuration = 0, Visible = false };
    private readonly ModernButton _export = new() { Dock = DockStyle.Right, Text = "导出 CSV", Width = 90, Theme = Theme };
    private readonly Label _empty = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, Text = "暂无结果\r\n运行流程或点画布工具栏的“运行”后，这里列出每个结果实例。" };
    private bool _syncing;

    public VisionResultTableControl(VisionFrameEditorPageModel model)
    {
        _model = model;
        var header = new Panel { Dock = DockStyle.Top, Height = 34, Padding = new Padding(0, 2, 0, 2) };
        header.Controls.Add(_title); header.Controls.Add(_list); header.Controls.Add(_export);
        var filterBar = new Panel { Dock = DockStyle.Top, Height = 34, Padding = new Padding(0, 2, 0, 2) };
        filterBar.Controls.Add(_filter); filterBar.Controls.Add(_ngOnly);
        var body = new Panel { Dock = DockStyle.Fill };
        body.Controls.Add(_grid); body.Controls.Add(_empty);
        Controls.Add(body); Controls.Add(filterBar); Controls.Add(header);
        // 虚拟模式：单元格按需取值，判定着色按行取。
        _grid.CellValueNeeded += (_, e) =>
        {
            var rows = _shown.Rows;
            if (e.RowIndex < rows.Count && e.ColumnIndex < rows[e.RowIndex].Cells.Count) e.Value = rows[e.RowIndex].Cells[e.ColumnIndex];
        };
        _grid.CellFormatting += (_, e) =>
        {
            if (e.RowIndex < 0 || e.RowIndex >= _shown.Rows.Count || _shown.Rows[e.RowIndex].Passed is not { } passed) return;
            e.CellStyle!.ForeColor = passed ? Color.FromArgb(0x22, 0xC5, 0x5E) : Color.FromArgb(0xEF, 0x44, 0x44);
        };
        // 条件文字停顿 300 ms 后再筛选，避免每个字符都重排几千行。
        _filter.TextChanged += (_, _) => { if (_syncing) return; _filterDelay.Stop(); _filterDelay.Start(); };
        _filterDelay.Tick += (_, _) => { _filterDelay.Stop(); ApplyFilter(); };
        _ngOnly.CheckedChanged += (_, _) => { if (!_syncing) ApplyFilter(); };
        _grid.SelectionChanged += (_, _) =>
        {
            if (_syncing) return;
            int row = _grid.SelectedRows.Count == 1 ? _grid.SelectedRows[0].Index : -1;
            if (row < _model.ResultTable.Rows.Count && ReferenceEquals(_shown, _model.ResultTable)) _model.SelectResultRow(row);
        };
        _grid.ColumnHeaderMouseClick += (_, e) => { if (e.Button == MouseButtons.Left) _model.SortResultTable(e.ColumnIndex); };
        _list.SelectedIndexChanged += (_, _) => { if (!_syncing && _list.SelectedItem is string list) _model.SelectResultList(list); };
        _export.Click += (_, _) => Export();
        _model.ResultTableChanged += OnChanged;
        _model.ResultSelectionChanged += OnSelectionChanged;
        Reload();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { _model.ResultTableChanged -= OnChanged; _model.ResultSelectionChanged -= OnSelectionChanged; _filterDelay.Dispose(); }
        base.Dispose(disposing);
    }

    private void OnChanged(object? sender, EventArgs e)
    {
        if (IsDisposed || !IsHandleCreated) return;
        BeginInvoke(new Action(Reload));
    }

    // 画布上点中实例：选中对应行并滚动到可见处。
    private void OnSelectionChanged(object? sender, EventArgs e)
    {
        if (IsDisposed || !IsHandleCreated) return;
        BeginInvoke(new Action(() =>
        {
            if (IsDisposed) return;
            int row = _model.SelectedResultRow;
            _syncing = true;
            try
            {
                _grid.ClearSelection();
                if (row >= 0 && row < _grid.Rows.Count)
                {
                    _grid.Rows[row].Selected = true;
                    _grid.FirstDisplayedScrollingRowIndex = row;
                }
            }
            finally { _syncing = false; }
        }));
    }

    private void ApplyFilter()
    {
        if (IsDisposed) return;
        _model.FilterResultTable(_ngOnly.Checked, _filter.Text);
    }

    private void Export()
    {
        var table = _model.ResultTable;
        if (table.Rows.Count == 0) return;
        using var dialog = new SaveFileDialog { Title = "导出结果表格", Filter = "CSV 文件|*.csv", FileName = $"{(table.List ?? "结果")}_{DateTime.Now:yyyyMMdd_HHmmss}.csv" };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        try { table.WriteCsv(dialog.FileName); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { MessageBox.Show(this, ex.Message, "导出失败", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
    }

    private void Reload()
    {
        if (IsDisposed) return;
        var table = _model.ResultTable;
        _syncing = true;
        try
        {
            _shown = table;
            _grid.SuspendLayout();
            _grid.RowCount = 0; _grid.Columns.Clear();
            for (int i = 0; i < table.Columns.Count; i++)
            {
                int column = _grid.Columns.Add("c" + i, table.Columns[i]);
                _grid.Columns[column].SortMode = DataGridViewColumnSortMode.Programmatic;
                _grid.Columns[column].HeaderCell.SortGlyphDirection = i != table.SortColumn ? SortOrder.None
                    : table.SortDescending ? SortOrder.Descending : SortOrder.Ascending;
            }
            if (table.Columns.Count > 0) _grid.RowCount = table.Rows.Count;
            _grid.ClearSelection();
            _grid.ResumeLayout();
            _title.Text = _model.ResultFilterError is { } error ? $"{table.Caption}  （{error}）" : table.Caption;
            bool any = table.Rows.Count > 0, filtered = table.Filter is not null;
            _grid.Visible = any; _empty.Visible = !any; _export.Enabled = any;
            _empty.Text = filtered && table.TotalRows > 0 ? "没有满足筛选条件的行" : "暂无结果\r\n运行流程或点画布工具栏的“运行”后，这里列出每个结果实例。";
            var filter = _model.ResultFilter;
            if (_ngOnly.Checked != filter.NgOnly) _ngOnly.Checked = filter.NgOnly;
            _list.Visible = table.Lists.Count > 1;
            if (_list.Visible)
            {
                _list.Items.Clear(); _list.Items.AddRange(table.Lists.Cast<object>().ToArray());
                _list.SelectedItem = table.List;
            }
        }
        finally { _syncing = false; }
    }
}
