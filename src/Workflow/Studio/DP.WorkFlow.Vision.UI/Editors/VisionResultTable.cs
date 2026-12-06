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
public sealed record VisionResultRow(IReadOnlyList<string> Cells, Geometry? Highlight, PointD? Marker, string Detail);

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

    private VisionResultTable(string title, IReadOnlyList<string> columns, IReadOnlyList<VisionResultRow> rows)
    {
        Title = title; Columns = columns; Rows = rows;
    }

    /// <summary>空表（尚未运行或没有结果）。</summary>
    public static VisionResultTable Empty { get; } = new("暂无结果", Array.Empty<string>(), Array.Empty<VisionResultRow>());

    /// <summary>表格标题，例如“连通域列表（12）”。</summary>
    public string Title { get; }
    /// <summary>列名。</summary>
    public IReadOnlyList<string> Columns { get; }
    /// <summary>行。</summary>
    public IReadOnlyList<VisionResultRow> Rows { get; }

    /// <summary>由结果对象生成表格；不认识的对象返回空表。</summary>
    /// <param name="facts">节点结果。</param>
    public static VisionResultTable From(object? facts)
    {
        if (facts is null) return Empty;
        try { return FromList(facts) ?? FromDisplay(facts) ?? Empty; }
        catch (Exception error) when (error is TargetInvocationException or InvalidOperationException or ArgumentException or NotSupportedException)
        {
            // 结果对象的计算属性抛错时只影响表格，不影响画布。
            return new VisionResultTable("结果表格不可用：" + (error.InnerException ?? error).Message, Array.Empty<string>(), Array.Empty<VisionResultRow>());
        }
    }

    private static VisionResultTable? FromList(object facts)
    {
        (PropertyInfo Property, IList Items, Type Element)? best = null;
        foreach (var property in facts.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (property.GetIndexParameters().Length > 0 || SkippedLists.Contains(property.Name) || property.PropertyType == typeof(string)) continue;
            var element = ElementType(property.PropertyType);
            if (element is null || IsScalar(element) || typeof(Geometry).IsAssignableFrom(element) || element == typeof(VisionDisplayItem)) continue;
            if (ScalarProperties(element).Count == 0) continue;
            if (property.GetValue(facts) is not IEnumerable values) continue;
            var items = values.Cast<object?>().Take(MaximumRows + 1).Where(v => v is not null).ToList();
            if (best is null || items.Count > best.Value.Items.Count) best = (property, items, element);
        }
        if (best is not { } chosen || chosen.Items.Count == 0) return null;
        var columns = ScalarProperties(chosen.Element);
        var rows = chosen.Items.Cast<object>().Take(MaximumRows).Select((item, index) =>
        {
            var cells = new List<string> { (index + 1).ToString(CultureInfo.InvariantCulture) };
            cells.AddRange(columns.Select(c => Format(Read(c, item))));
            var (geometry, marker) = Locate(item);
            var detail = string.Join("；", columns.Select((c, i) => $"{WorkflowOutputDisplayNames.Resolve(c)} {cells[i + 1]}"));
            return new VisionResultRow(cells, geometry, marker, $"#{index + 1}：{detail}");
        }).ToArray();
        string count = chosen.Items.Count > MaximumRows ? $"前{MaximumRows}项" : chosen.Items.Count.ToString(CultureInfo.InvariantCulture);
        return new VisionResultTable($"{WorkflowOutputDisplayNames.Resolve(chosen.Property)}（{count}）",
            new[] { "#" }.Concat(columns.Select(WorkflowOutputDisplayNames.Resolve)).ToArray(), rows);
    }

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
            item.Geometry, item.Marker, item.Detail ?? item.Label ?? VisionDisplayToggles.RoleText(item.Role))).ToArray();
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
    private readonly HashSet<EVisionDisplayRole> _hidden = new();

    /// <summary>是否画图上文字。</summary>
    public bool ShowLabels { get; private set; } = true;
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
            .Append(new VisionDisplayToggle(LabelsId, "图上文字", ShowLabels)).ToArray();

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
