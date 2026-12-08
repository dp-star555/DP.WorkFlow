using System.Globalization;

namespace DP.WorkFlow.Vision.UI;

/// <summary>
/// 结果表格的筛选：“只看 NG”加一行条件文字。条件之间用空格或分号分隔，全部满足才显示：
/// <list type="bullet">
/// <item><c>面积&gt;100</c>、<c>分数&lt;=0.8</c>、<c>类别=划痕</c>、<c>类别!=OK</c>：按列比较，列名与表头一致（不区分大小写）；两边都是数时按大小比较，否则按文字；</item>
/// <item><c>类别:划</c>：该列包含文字；</item>
/// <item>其他文字：任意一列包含该文字。</item>
/// </list>
/// 条件里的列名在当前表格中不存在时，该条件不满足（显示为空表并在 <see cref="Error"/> 里说明）。
/// </summary>
public sealed class VisionResultFilter
{
    private static readonly string[] Operators = { ">=", "<=", "!=", ">", "<", "=", ":" };
    private readonly IReadOnlyList<(string? Column, string Operator, string Value)> _terms;

    private VisionResultFilter(bool ngOnly, string text, IReadOnlyList<(string?, string, string)> terms) { NgOnly = ngOnly; Text = text; _terms = terms; }

    /// <summary>不限制。</summary>
    public static VisionResultFilter None { get; } = new(false, "", Array.Empty<(string?, string, string)>());

    /// <summary>是否只显示判定为 NG 的行。</summary>
    public bool NgOnly { get; }
    /// <summary>条件文字。</summary>
    public string Text { get; }
    /// <summary>是否不限制。</summary>
    public bool IsEmpty => !NgOnly && _terms.Count == 0;

    /// <summary>解析筛选条件。</summary>
    /// <param name="ngOnly">只看 NG。</param><param name="text">条件文字。</param>
    public static VisionResultFilter Parse(bool ngOnly, string? text)
    {
        text = (text ?? "").Trim();
        var terms = new List<(string?, string, string)>();
        foreach (var token in text.Split(new[] { ' ', '\t', ';', '；', ',', '，' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var normalized = token.Replace('＞', '>').Replace('＜', '<').Replace('＝', '=').Replace('：', ':').Replace('！', '!');
            (string?, string, string)? term = null;
            foreach (var op in Operators)
            {
                int at = normalized.IndexOf(op, StringComparison.Ordinal);
                if (at <= 0) continue;
                // 取最靠前的运算符；同一位置取最长的（">=" 优先于 ">"）。
                if (term is { } existing && normalized.IndexOf(existing.Item2, StringComparison.Ordinal) <= at) continue;
                term = (normalized.Substring(0, at).Trim(), op, normalized.Substring(at + op.Length).Trim());
            }
            terms.Add(term ?? (null, ":", normalized));
        }
        return terms.Count == 0 && !ngOnly ? None : new VisionResultFilter(ngOnly, text, terms);
    }

    /// <summary>条件里引用了表格没有的列时的说明；没有问题为空。</summary>
    /// <param name="columns">表格列名。</param>
    public string? Error(IReadOnlyList<string> columns)
    {
        var missing = _terms.Where(t => t.Column is not null && Column(columns, t.Column) < 0).Select(t => t.Column!).Distinct().ToArray();
        return missing.Length == 0 ? null : "没有这一列：" + string.Join("、", missing);
    }

    /// <summary>行是否满足全部条件。</summary>
    /// <param name="columns">表格列名。</param><param name="row">行。</param>
    public bool Matches(IReadOnlyList<string> columns, VisionResultRow row)
    {
        if (NgOnly && row.Passed != false) return false;
        foreach (var (column, op, value) in _terms)
        {
            if (column is null)
            {
                if (!row.Cells.Any(cell => Contains(cell, value))) return false;
                continue;
            }
            int index = Column(columns, column);
            if (index < 0 || index >= row.Cells.Count) return false;
            if (!Compare(row, index, op, value)) return false;
        }
        return true;
    }

    private static int Column(IReadOnlyList<string> columns, string name)
    {
        for (int i = 0; i < columns.Count; i++)
            if (string.Equals(columns[i], name, StringComparison.OrdinalIgnoreCase)) return i;
        return -1;
    }

    private static bool Contains(string cell, string value) => cell.IndexOf(value, StringComparison.OrdinalIgnoreCase) >= 0;

    private static bool Compare(VisionResultRow row, int index, string op, string value)
    {
        string cell = row.Cells[index];
        if (op == ":") return Contains(cell, value);
        double? left = row.Keys is { } keys && index < keys.Count && keys[index] is { } key && IsNumber(key)
            ? Convert.ToDouble(key, CultureInfo.InvariantCulture) : Number(cell);
        double? right = Number(value);
        int order;
        if (left is { } l && right is { } r) order = l.CompareTo(r);
        else if (op is "=" or "!=") order = string.Equals(cell, value, StringComparison.OrdinalIgnoreCase) || BoolText(cell) == BoolText(value) && BoolText(cell) is not null ? 0 : 1;
        else if (op is ">" or "<" or ">=" or "<=" && (left is null || right is null)) return false; // 大小比较只对数值成立
        else order = string.Compare(cell, value, StringComparison.OrdinalIgnoreCase);
        return op switch
        {
            ">" => order > 0, "<" => order < 0, ">=" => order >= 0, "<=" => order <= 0, "=" => order == 0, "!=" => order != 0,
            _ => false
        };
    }

    // 表格把布尔写成“是/否”；条件里也接受 true/false。
    private static bool? BoolText(string text) => text.Trim().ToLowerInvariant() switch
    {
        "是" or "true" or "ok" => true,
        "否" or "false" or "ng" => false,
        _ => null
    };

    private static double? Number(string text) => double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && !double.IsNaN(value) ? value : null;
    private static bool IsNumber(object value) => value is byte or sbyte or short or ushort or int or uint or long or ulong or float or double or decimal;
}
