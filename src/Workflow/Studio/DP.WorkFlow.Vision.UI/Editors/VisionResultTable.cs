using System.Collections;
using System.Globalization;
using System.Reflection;
using DP.Vision;
using DP.Vision.Algorithms;

namespace DP.WorkFlow.Vision.UI;

/// <summary>结果表格的一行：单元格文字、点选时高亮的原图几何和完整说明。</summary>
/// <param name="Cells">与列一一对应的文字。</param>
/// <param name="Highlight">点选时高亮的几何（原图坐标）；没有可定位几何时为空。</param>
/// <param name="Marker">点选时高亮的点；有几何时为空。</param>
/// <param name="Detail">状态栏说明。</param>
/// <param name="Passed">实例的判定（OK 为真、NG 为假）；没有判定时为空。</param>
/// <param name="Keys">与列对应的排序值（数值按大小、文字按字典序）；为空时按单元格文字排序。</param>
public sealed record VisionResultRow(IReadOnlyList<string> Cells, Geometry? Highlight, PointD? Marker, string Detail, IReadOnlyList<IComparable?>? Keys = null, bool? Passed = null);

/// <summary>
/// 所有视觉节点共用的结果表格（对应 VisionMaster “当前结果”、VisionPro LastRun 记录的表格视图）：
/// 不为每个节点写专用表格，而是从结果对象反射生成——
/// <list type="number">
/// <item>结果里有多实例列表（连通域、匹配、条码、缺陷、检测框……）时，取元素最多的那个列表，一行一个实例，列为元素的标量成员；</item>
/// <item>没有列表时，用显示项（每个图形一行：序号、类型、标签、说明）。</item>
/// </list>
/// 列名用输出成员的中文显示名（与“输出”页和下游绑定一致）；行里的几何或点用于点选高亮。
/// </summary>
public sealed class VisionResultTable
{
    /// <summary>最多显示的行数；超出时标题注明，运行事实不截断。</summary>
    public const int MaximumRows = 2000;
    /// <summary>最多显示的列数。</summary>
    public const int MaximumColumns = 12;
    private static readonly HashSet<string> SkippedLists = new(StringComparer.Ordinal) { "DisplayItems", "DisplayGeometry", "Histogram", "Counts", "InlierIndices", "Texts" };

    private VisionResultTable(string title, IReadOnlyList<string> columns, IReadOnlyList<VisionResultRow> rows,
        IReadOnlyList<string>? lists = null, string? list = null, int sortColumn = -1, bool descending = false, IReadOnlyList<VisionResultRow>? original = null)
    {
        Title = title; Columns = columns; Rows = rows; Lists = lists ?? Array.Empty<string>(); List = list; _original = original ?? rows;
        SortColumn = sortColumn; SortDescending = descending;
    }

    private readonly IReadOnlyList<VisionResultRow> _original;

    /// <summary>结果里所有可列成表格的实例列表（显示名）；多于一个时可切换。</summary>
    public IReadOnlyList<string> Lists { get; }
    /// <summary>当前显示的列表（显示名）；显示项表格为空。</summary>
    public string? List { get; }
    /// <summary>排序列；-1 为原始顺序。</summary>
    public int SortColumn { get; }
    /// <summary>是否降序。</summary>
    public bool SortDescending { get; }

    /// <summary>按某列排序后的新表（“#”列保留原序号，便于对照图上标签）；-1 恢复原始顺序。</summary>
    /// <param name="column">列序号。</param><param name="descending">是否降序。</param>
    public VisionResultTable Sorted(int column, bool descending)
    {
        if (column < -1 || column >= Columns.Count) throw new ArgumentOutOfRangeException(nameof(column));
        IReadOnlyList<VisionResultRow> rows = _original;
        if (column >= 0)
        {
            var ordered = _original.Select((row, index) => (row, index)).ToList();
            ordered.Sort((a, b) =>
            {
                int c = CompareKeys(Key(a.row, column), Key(b.row, column));
                if (descending) c = -c;
                return c != 0 ? c : a.index.CompareTo(b.index); // 相等时保持原顺序
            });
            rows = ordered.Select(o => o.row).ToArray();
        }
        return new VisionResultTable(Title, Columns, rows, Lists, List, column, descending, _original);
    }

    /// <summary>
    /// 按条件筛选当前行（保留当前顺序；“#”列仍是原序号）。条件见 <see cref="VisionResultFilter"/>；
    /// 判定统计仍按全部行计算，标题注明显示的行数。
    /// </summary>
    /// <param name="filter">筛选条件；为空或不限制时返回本表。</param>
    public VisionResultTable Where(VisionResultFilter? filter)
    {
        if (filter is null || filter.IsEmpty) return this;
        var rows = Rows.Where(row => filter.Matches(Columns, row)).ToArray();
        return new VisionResultTable(Title, Columns, rows, Lists, List, SortColumn, SortDescending, _original) { Filter = filter };
    }

    /// <summary>当前生效的筛选；未筛选为空。</summary>
    public VisionResultFilter? Filter { get; private init; }
    /// <summary>筛选前的总行数。</summary>
    public int TotalRows => _original.Count;

    private static IComparable? Key(VisionResultRow row, int column) => row.Keys is { } keys && column < keys.Count ? keys[column] : row.Cells[column];

    // 空值排在最后；数值与数值比大小；其余按文字比较。
    private static int CompareKeys(IComparable? a, IComparable? b)
    {
        if (a is null) return b is null ? 0 : 1;
        if (b is null) return -1;
        if (IsNumber(a) && IsNumber(b)) return Convert.ToDouble(a, CultureInfo.InvariantCulture).CompareTo(Convert.ToDouble(b, CultureInfo.InvariantCulture));
        if (a.GetType() == b.GetType()) return a.CompareTo(b);
        return string.CompareOrdinal(a.ToString(), b.ToString());
    }

    private static bool IsNumber(object value) => value is byte or sbyte or short or ushort or int or uint or long or ulong or float or double or decimal;

    /// <summary>导出为 CSV（RFC 4180：含逗号、引号或换行的单元格加引号）；第一行为列名。</summary>
    public string ToCsv()
    {
        var text = new System.Text.StringBuilder();
        text.Append(string.Join(",", Columns.Select(Quote))).Append("\r\n");
        foreach (var row in Rows) text.Append(string.Join(",", row.Cells.Select(Quote))).Append("\r\n");
        return text.ToString();
        static string Quote(string cell) => cell.IndexOfAny(new[] { ',', '"', '\r', '\n' }) >= 0 ? "\"" + cell.Replace("\"", "\"\"") + "\"" : cell;
    }

    /// <summary>写 CSV 文件，UTF-8 带 BOM（Excel 直接打开中文不乱码）。</summary>
    /// <param name="path">文件路径。</param>
    public void WriteCsv(string path) => File.WriteAllText(path, ToCsv(), new System.Text.UTF8Encoding(true));

    /// <summary>空表（尚未运行或没有结果）。</summary>
    public static VisionResultTable Empty { get; } = new("暂无结果", Array.Empty<string>(), Array.Empty<VisionResultRow>());

    /// <summary>表格标题，例如“连通域列表（12）”。</summary>
    public string Title { get; }
    /// <summary>列名。</summary>
    public IReadOnlyList<string> Columns { get; }
    /// <summary>行。</summary>
    public IReadOnlyList<VisionResultRow> Rows { get; }
    /// <summary>判定为 OK 的行数（全部行，不受筛选影响）。</summary>
    public int OkCount => _original.Count(r => r.Passed == true);
    /// <summary>判定为 NG 的行数（全部行，不受筛选影响）。</summary>
    public int NgCount => _original.Count(r => r.Passed == false);
    /// <summary>标题加判定统计，例如“缺陷（12） OK 10 / NG 2”；筛选时注明显示行数，例如“，显示 2”。</summary>
    public string Caption => (OkCount + NgCount == 0 ? Title : $"{Title}  OK {OkCount} / NG {NgCount}") + (Filter is null ? "" : $"  显示 {Rows.Count}");

    /// <summary>原图坐标落在哪一行的实例上（区域内或标记点附近）；多个命中时取面积最小的，没有命中为 -1。</summary>
    /// <param name="point">原图坐标。</param><param name="tolerance">原图像素容差。</param>
    public int HitRow(PointD point, double tolerance)
    {
        int best = -1; double bestArea = double.MaxValue;
        for (int i = 0; i < Rows.Count; i++)
        {
            var row = Rows[i];
            double area;
            if (row.Highlight is { } geometry && geometry.Contains(point, tolerance)) area = Math.Max(1, geometry.Bounds.Width * geometry.Bounds.Height);
            else if (row.Marker is { } marker && Math.Abs(marker.X - point.X) <= tolerance * 2 && Math.Abs(marker.Y - point.Y) <= tolerance * 2) area = 0;
            else continue;
            if (area < bestArea) { best = i; bestArea = area; }
        }
        return best;
    }

    /// <summary>由结果对象生成表格；不认识的对象返回空表。</summary>
    /// <param name="facts">节点结果。</param>
    /// <param name="list">要显示的列表（显示名，见 <see cref="Lists"/>）；为空或不存在时取元素最多的列表。</param>
    public static VisionResultTable From(object? facts, string? list = null)
    {
        if (facts is null) return Empty;
        try { return FromList(facts, list) ?? FromDisplay(facts) ?? Empty; }
        catch (Exception error) when (error is TargetInvocationException or InvalidOperationException or ArgumentException or NotSupportedException)
        {
            // 结果对象的计算属性抛错时只影响表格，不影响画布。
            return new VisionResultTable("结果表格不可用：" + (error.InnerException ?? error).Message, Array.Empty<string>(), Array.Empty<VisionResultRow>());
        }
    }

    private static VisionResultTable? FromList(object facts, string? wanted)
    {
        (PropertyInfo Property, IList Items, Type Element)? best = null, named = null;
        var lists = new List<string>();
        foreach (var property in facts.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (property.GetIndexParameters().Length > 0 || SkippedLists.Contains(property.Name) || property.PropertyType == typeof(string)) continue;
            var element = ElementType(property.PropertyType);
            if (element is null || IsScalar(element) || typeof(Geometry).IsAssignableFrom(element) || element == typeof(VisionDisplayItem)) continue;
            if (ScalarProperties(element).Count == 0) continue;
            if (property.GetValue(facts) is not IEnumerable values) continue;
            var items = values.Cast<object?>().Take(MaximumRows + 1).Where(v => v is not null).ToList();
            if (items.Count == 0) continue;
            string name = WorkflowOutputDisplayNames.Resolve(property);
            lists.Add(name);
            if (name == wanted) named = (property, items, element);
            if (best is null || items.Count > best.Value.Items.Count) best = (property, items, element);
        }
        if ((named ?? best) is not { } chosen) return null;
        var columns = ScalarProperties(chosen.Element);
        var rows = chosen.Items.Cast<object>().Take(MaximumRows).Select((item, index) =>
        {
            var cells = new List<string> { (index + 1).ToString(CultureInfo.InvariantCulture) };
            cells.AddRange(columns.Select(c => Format(Read(c, item))));
            var (geometry, marker) = Locate(item);
            var detail = string.Join("；", columns.Select((c, i) => $"{WorkflowOutputDisplayNames.Resolve(c)} {cells[i + 1]}"));
            var keys = new List<IComparable?> { index + 1 };
            keys.AddRange(columns.Select(c => SortKey(Read(c, item))));
            // 实例自带判定（IWorkflowVerdictSource 或 Passed 成员）时，表格按判定着色。
            return new VisionResultRow(cells, geometry, marker, $"#{index + 1}：{detail}", keys, WorkflowVerdict.Read(item));
        }).ToArray();
        string count = chosen.Items.Count > MaximumRows ? $"前{MaximumRows}项" : chosen.Items.Count.ToString(CultureInfo.InvariantCulture);
        return new VisionResultTable($"{WorkflowOutputDisplayNames.Resolve(chosen.Property)}（{count}）",
            new[] { "#" }.Concat(columns.Select(WorkflowOutputDisplayNames.Resolve)).ToArray(), rows, lists, WorkflowOutputDisplayNames.Resolve(chosen.Property));
    }

    // 排序值：数值和时间用原值；点按 X 再 Y 无法单值比较，按文字；其余按文字。
    private static IComparable? SortKey(object? value) => value switch
    {
        null => null,
        double d when double.IsNaN(d) => null,
        PointD => VisionResultTable.Format(value),
        IComparable c when value is not string => c,
        _ => VisionResultTable.Format(value)
    };

    private static VisionResultTable? FromDisplay(object facts)
    {
        IReadOnlyList<VisionDisplayItem> items = facts switch
        {
            IVisionDisplayFact display => display.DisplayItems,
            IVisionGeometryFact geometry => geometry.DisplayGeometry.Select(g => new VisionDisplayItem(g, EVisionDisplayRole.Result)).ToArray(),
            _ => Array.Empty<VisionDisplayItem>()
        };
        if (items.Count == 0) return null;
        var rows = items.Take(MaximumRows).Select((item, index) => new VisionResultRow(
            new[] { (index + 1).ToString(CultureInfo.InvariantCulture), VisionDisplayToggles.RoleText(item.Role), item.Label ?? "", item.Detail ?? "" },
            item.Geometry, item.Marker, item.Detail ?? item.Label ?? VisionDisplayToggles.RoleText(item.Role),
            new IComparable?[] { index + 1, VisionDisplayToggles.RoleText(item.Role), item.Label ?? "", item.Detail ?? "" },
            item.Tone switch { EVisionDisplayTone.Ok => true, EVisionDisplayTone.Ng => false, _ => null })).ToArray();
        return new VisionResultTable($"图形（{items.Count}）", new[] { "#", "类型", "标签", "说明" }, rows);
    }

    private static Type? ElementType(Type type)
    {
        if (type.IsArray) return type.GetElementType();
        var enumerable = type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IEnumerable<>) ? type
            : type.GetInterfaces().FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IEnumerable<>));
        return enumerable?.GetGenericArguments()[0];
    }

    private static bool IsScalar(Type type)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        return type.IsPrimitive || type.IsEnum || type == typeof(string) || type == typeof(decimal) || type == typeof(PointD) || type == typeof(DateTime) || type == typeof(TimeSpan);
    }

    private static IReadOnlyList<PropertyInfo> ScalarProperties(Type type) => type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
        .Where(p => p.GetIndexParameters().Length == 0 && IsScalar(p.PropertyType) && p.Name is not ("FrameId" or "TemplateFrameId" or "Status" or "Summary"))
        .Take(MaximumColumns).ToArray();

    private static object? Read(PropertyInfo property, object item)
    {
        try { return property.GetValue(item); }
        catch (TargetInvocationException) { return "—"; }
    }

    private static (Geometry?, PointD?) Locate(object item)
    {
        foreach (var property in item.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
            if (property.GetIndexParameters().Length == 0 && typeof(Geometry).IsAssignableFrom(property.PropertyType) && Read(property, item) is Geometry geometry)
                return (geometry, null);
        foreach (var property in item.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
            if (property.GetIndexParameters().Length == 0 && (Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType) == typeof(PointD) && Read(property, item) is PointD point)
                return (null, point);
        return (null, null);
    }

    /// <summary>单元格文字：小数保留 3 位，点写成 (x, y)，布尔写成 是/否。</summary>
    /// <param name="value">值。</param>
    public static string Format(object? value) => value switch
    {
        null => "",
        bool b => b ? "是" : "否",
        double d => double.IsNaN(d) ? "—" : d.ToString("0.###", CultureInfo.InvariantCulture),
        float f => f.ToString("0.###", CultureInfo.InvariantCulture),
        PointD p => string.Format(CultureInfo.InvariantCulture, "({0:0.###}, {1:0.###})", p.X, p.Y),
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? ""
    };
}

/// <summary>画布显示开关的一项。</summary>
/// <param name="Id">稳定标识：角色名或 <see cref="VisionDisplayToggles.LabelsId"/>。</param>
/// <param name="Text">显示文字。</param>
/// <param name="Visible">是否显示。</param>
public sealed record VisionDisplayToggle(string Id, string Text, bool Visible);

/// <summary>
/// 画布“显示”开关：按显示角色（主结果、参考、测量线、内点、离群点、模型、区域、坐标轴）和图上文字分别开关。
/// 所有节点共用同一组开关；只改变本窗口的绘制，不改结果、不写入节点配置。
/// </summary>
public sealed class VisionDisplayToggles
{
    /// <summary>“图上文字”开关的标识。</summary>
    public const string LabelsId = "labels";
    /// <summary>“结果卡片”开关的标识。</summary>
    public const string CardId = "card";
    private readonly HashSet<EVisionDisplayRole> _hidden = new();

    /// <summary>是否画图上文字。</summary>
    public bool ShowLabels { get; private set; } = true;
    /// <summary>是否在结果图像左上角显示结果卡片。</summary>
    public bool ShowCard { get; private set; } = true;
    /// <summary>每次修改递增，用于画布去重键。</summary>
    public int Version { get; private set; }

    /// <summary>角色的中文名。</summary>
    /// <param name="role">角色。</param>
    public static string RoleText(EVisionDisplayRole role) => role switch
    {
        EVisionDisplayRole.Result => "主结果",
        EVisionDisplayRole.Input => "参考/输入",
        EVisionDisplayRole.Measurement => "测量线",
        EVisionDisplayRole.Accepted => "内点",
        EVisionDisplayRole.Rejected => "离群点",
        EVisionDisplayRole.Model => "模型轮廓",
        EVisionDisplayRole.Region => "区域",
        EVisionDisplayRole.AxisX or EVisionDisplayRole.AxisY => "坐标轴",
        _ => role.ToString()
    };

    /// <summary>当前开关（坐标轴 X/Y 合为一项）。</summary>
    public IReadOnlyList<VisionDisplayToggle> Items =>
        Polyfill.GetEnumValues<EVisionDisplayRole>().Where(r => r != EVisionDisplayRole.AxisY)
            .Select(r => new VisionDisplayToggle(r.ToString(), RoleText(r), !_hidden.Contains(r)))
            .Append(new VisionDisplayToggle(LabelsId, "图上文字", ShowLabels))
            .Append(new VisionDisplayToggle(CardId, "结果卡片", ShowCard)).ToArray();

    /// <summary>角色是否显示。</summary>
    /// <param name="role">角色。</param>
    public bool Shows(EVisionDisplayRole role) => !_hidden.Contains(role);

    /// <summary>设置一项开关。</summary>
    /// <param name="id">开关标识。</param><param name="visible">是否显示。</param>
    /// <returns>是否有变化。</returns>
    public bool Set(string id, bool visible)
    {
        bool changed;
        if (id == LabelsId) { changed = ShowLabels != visible; ShowLabels = visible; }
        else if (id == CardId) { changed = ShowCard != visible; ShowCard = visible; }
        else if (Enum.TryParse(id, out EVisionDisplayRole role))
        {
            changed = visible ? _hidden.Remove(role) : _hidden.Add(role);
            if (role == EVisionDisplayRole.AxisX) { if (visible) _hidden.Remove(EVisionDisplayRole.AxisY); else _hidden.Add(EVisionDisplayRole.AxisY); }
        }
        else throw new ArgumentException("未知显示开关：" + id, nameof(id));
        if (changed) Version++;
        return changed;
    }
}
