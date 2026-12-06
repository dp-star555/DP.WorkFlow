using ModernUI.WinForms;

namespace DP.WorkFlow.Vision.UI.WinForms;

/// <summary>
/// 所有视觉节点共用的左侧“结果表格”页：一行一个实例（连通域、匹配、条码、缺陷……）或一个图形，
/// 列由结果对象自动生成；选中一行时右侧画布用品红色高亮该实例，状态栏显示该行说明。
/// </summary>
internal sealed class VisionResultTableControl : UserControl
{
    private readonly VisionFrameEditorPageModel _model;
    private readonly ModernDataGridView _grid = new()
    {
        Dock = DockStyle.Fill, Theme = DP.WorkFlow.UI.WinForms.WorkflowWinFormsTheme.Modern, ReadOnly = true, AllowUserToAddRows = false, AllowUserToDeleteRows = false,
        AllowUserToResizeRows = false, MultiSelect = false, SelectionMode = DataGridViewSelectionMode.FullRowSelect,
        RowHeadersVisible = false, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.DisplayedCells
    };
    private readonly Label _title = new() { Dock = DockStyle.Top, Height = 28, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true };
    private readonly Label _empty = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, Text = "暂无结果\r\n运行流程或点画布工具栏的“运行”后，这里列出每个结果实例。" };
    private bool _syncing;

    public VisionResultTableControl(VisionFrameEditorPageModel model)
    {
        _model = model;
        var body = new Panel { Dock = DockStyle.Fill };
        body.Controls.Add(_grid); body.Controls.Add(_empty);
        Controls.Add(body); Controls.Add(_title);
        _grid.SelectionChanged += (_, _) =>
        {
            if (_syncing) return;
            int row = _grid.SelectedRows.Count == 1 ? _grid.SelectedRows[0].Index : -1;
            if (row < _model.ResultTable.Rows.Count) _model.SelectResultRow(row);
        };
        _model.ResultTableChanged += OnChanged;
        Reload();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _model.ResultTableChanged -= OnChanged;
        base.Dispose(disposing);
    }

    private void OnChanged(object? sender, EventArgs e)
    {
        if (IsDisposed || !IsHandleCreated) return;
        BeginInvoke(new Action(Reload));
    }

    private void Reload()
    {
        if (IsDisposed) return;
        var table = _model.ResultTable;
        _syncing = true;
        try
        {
            _grid.SuspendLayout();
            _grid.Rows.Clear(); _grid.Columns.Clear();
            for (int i = 0; i < table.Columns.Count; i++) _grid.Columns.Add("c" + i, table.Columns[i]);
            foreach (var row in table.Rows) _grid.Rows.Add(row.Cells.Cast<object>().ToArray());
            _grid.ClearSelection();
            _grid.ResumeLayout();
            _title.Text = table.Title;
            _grid.Visible = table.Rows.Count > 0; _empty.Visible = table.Rows.Count == 0;
        }
        finally { _syncing = false; }
    }
}
