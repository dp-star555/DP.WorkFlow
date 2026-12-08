using DP.Vision;
using DP.Vision.Algorithms;

namespace DP.WorkFlow.Vision.UI;

/// <summary>帧编辑页的通用显示部分：显示开关、结果表格和表格点选高亮。所有视觉节点共用，节点不需要写任何代码。</summary>
public sealed partial class VisionFrameEditorPageModel
{
    private object? _tableFacts;
    private bool _tableBuilt, _sortDescending;
    private string? _tableList;
    private int _sortColumn = -1;

    /// <summary>画布显示开关（按角色和图上文字）；只影响本窗口绘制。</summary>
    public VisionDisplayToggles Display { get; } = new();

    /// <summary>当前结果表格；随运行结果或“运行本节点”的结果刷新。</summary>
    public VisionResultTable ResultTable { get; private set; } = VisionResultTable.Empty;

    /// <summary>当前结果的卡片（判定和关键数值）；没有结果时为空。与表格同时刷新。</summary>
    public VisionResultCard? ResultCard { get; private set; }

    /// <summary>某个视图要显示的结果卡片：只在结果图像上、且“显示”里开着结果卡片时有。</summary>
    /// <param name="view">视图编号。</param>
    public VisionResultCard? ResultCardFor(int view)
    {
        lock (_gate) return view == 1 && Display.ShowCard && ViewOwner(view) is null ? ResultCard : null;
    }

    /// <summary>表格中选中的行；未选中为 -1。</summary>
    public int SelectedResultRow { get; private set; } = -1;

    /// <summary>结果表格换了新结果时发生（可能在后台线程，平台视图自行切回 UI 线程）。</summary>
    public event EventHandler? ResultTableChanged;

    /// <summary>在画布上点中了结果实例，表格应选中 <see cref="SelectedResultRow"/>（-1 表示取消选中）。</summary>
    public event EventHandler? ResultSelectionChanged;

    /// <summary>
    /// 画布点选结果实例：点中表格某行的实例时选中该行（表格随之滚动选中，画布品红高亮）并返回该行说明；
    /// 点在空白处取消选中。只在结果图像上联动。
    /// </summary>
    /// <param name="point">原图坐标。</param><param name="tolerance">原图像素容差。</param>
    /// <returns>选中行的说明；没有点中实例时为空。</returns>
    public string? PickResultRow(PointD point, double tolerance)
    {
        int row;
        lock (_gate)
        {
            row = ResultTable.HitRow(point, tolerance);
            if (row == SelectedResultRow) return row >= 0 ? ResultTable.Rows[row].Detail : null;
            SelectedResultRow = row; _lastKey = null;
        }
        ResultSelectionChanged?.Invoke(this, EventArgs.Empty);
        return row >= 0 ? ResultTable.Rows[row].Detail : null;
    }

    /// <summary>修改一项显示开关并重绘。</summary>
    /// <param name="id">开关标识。</param><param name="visible">是否显示。</param>
    public void SetDisplay(string id, bool visible)
    {
        lock (_gate) if (Display.Set(id, visible)) _lastKey = null;
    }

    /// <summary>选中结果表格的一行：画布高亮该实例，状态栏显示该行说明；-1 取消选中。</summary>
    /// <param name="row">行号。</param>
    public void SelectResultRow(int row)
    {
        lock (_gate)
        {
            if (row < -1 || row >= ResultTable.Rows.Count) throw new ArgumentOutOfRangeException(nameof(row));
            if (row == SelectedResultRow) return;
            SelectedResultRow = row; _lastKey = null;
        }
    }

    /// <summary>选中行的说明；未选中为空。</summary>
    public string SelectedResultDetail
    {
        get { lock (_gate) return SelectedResultRow >= 0 && SelectedResultRow < ResultTable.Rows.Count ? ResultTable.Rows[SelectedResultRow].Detail : ""; }
    }

    /// <summary>
    /// 按列排序结果表格：点同一列在升序、降序间切换；“#”列保留原序号，图上标签不变。选中行随之取消。
    /// </summary>
    /// <param name="column">列序号；-1 恢复原始顺序。</param>
    public void SortResultTable(int column)
    {
        lock (_gate)
        {
            if (column < -1 || column >= ResultTable.Columns.Count) throw new ArgumentOutOfRangeException(nameof(column));
            _sortDescending = column >= 0 && column == _sortColumn && !_sortDescending;
            _sortColumn = column;
            ArrangeResultTable();
            SelectedResultRow = -1; _lastKey = null;
        }
        ResultTableChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>切换结果表格显示的实例列表（结果里有多个列表时，例如“匹配结果”和“候选”）。</summary>
    /// <param name="list">列表显示名，见 <see cref="VisionResultTable.Lists"/>。</param>
    public void SelectResultList(string list)
    {
        lock (_gate)
        {
            if (!ResultTable.Lists.Contains(list) || list == ResultTable.List) return;
            _tableList = list; _sortColumn = -1; _sortDescending = false;
            RebuildResultTable();
            SelectedResultRow = -1; _lastKey = null;
        }
        ResultTableChanged?.Invoke(this, EventArgs.Empty);
    }

    private void UpdateResultTable(object? facts)
    {
        if (_tableBuilt && ReferenceEquals(facts, _tableFacts)) return;
        _tableBuilt = true; _tableFacts = facts;
        RebuildResultTable();
        SelectedResultRow = -1;
        ResultTableChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>当前表格筛选（只看 NG 和条件文字）；换结果时保留。</summary>
    public VisionResultFilter ResultFilter { get { lock (_gate) return _filter; } }

    /// <summary>筛选条件引用了表格没有的列时的说明；没有问题为空。</summary>
    public string? ResultFilterError { get { lock (_gate) return _filter.Error(ResultTable.Columns); } }

    /// <summary>
    /// 筛选结果表格：只看 NG、按列条件（如“面积&gt;100 类别=划痕”，见 <see cref="VisionResultFilter"/>）。
    /// 画布只能点选到显示中的行；选中行随之取消。
    /// </summary>
    /// <param name="ngOnly">只看 NG。</param><param name="text">条件文字。</param>
    public void FilterResultTable(bool ngOnly, string? text)
    {
        lock (_gate)
        {
            var filter = VisionResultFilter.Parse(ngOnly, text);
            if (filter.NgOnly == _filter.NgOnly && filter.Text == _filter.Text) return;
            _filter = filter;
            ArrangeResultTable();
            SelectedResultRow = -1; _lastKey = null;
        }
        ResultTableChanged?.Invoke(this, EventArgs.Empty);
    }

    private VisionResultFilter _filter = VisionResultFilter.None;
    private VisionResultTable _baseTable = VisionResultTable.Empty;

    // 新结果沿用用户选的列表、排序和筛选（列表不存在时回到元素最多的列表，排序列越界时恢复原顺序）。
    // 反射生成只在结果或列表变化时做一次；排序和筛选在已生成的行上进行。
    private void RebuildResultTable()
    {
        _baseTable = VisionResultTable.From(_tableFacts, _tableList);
        ResultCard = VisionResultCard.From(_tableFacts, _baseTable);
        ArrangeResultTable();
    }

    private void ArrangeResultTable()
    {
        var table = _baseTable;
        if (_sortColumn >= 0 && _sortColumn < table.Columns.Count) table = table.Sorted(_sortColumn, _sortDescending);
        ResultTable = table.Where(_filter);
    }

    // 选中实例用醒目的品红色再画一遍；点画成比普通标记大一倍的 ×。
    private IReadOnlyList<Visual> SelectionVisuals(double unit)
    {
        if (SelectedResultRow < 0 || SelectedResultRow >= ResultTable.Rows.Count) return Array.Empty<Visual>();
        var row = ResultTable.Rows[SelectedResultRow];
        const uint highlight = 0xFFFF2BD6;
        if (row.Highlight is { } geometry) return new[] { new Visual("selected", geometry, highlight, $"#{SelectedResultRow + 1}") };
        if (row.Marker is { } p)
        {
            double r = 10 * Math.Max(1e-6, unit);
            return new[]
            {
                new Visual("selected", new ContourGeometry(new[] { new PointD(p.X - r, p.Y - r), new PointD(p.X + r, p.Y + r) }), highlight, $"#{SelectedResultRow + 1}"),
                new Visual("selected-x", new ContourGeometry(new[] { new PointD(p.X - r, p.Y + r), new PointD(p.X + r, p.Y - r) }), highlight)
            };
        }
        return Array.Empty<Visual>();
    }
}
