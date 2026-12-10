using System.Reflection;
using System.Text.RegularExpressions;

namespace DP.WorkFlow;

/// <summary>
/// 面向操作人员的错误文本：把 .NET 默认的参数异常文本（如 “Specified argument was out of the range of valid values. (Parameter 'width')”）
/// 换成用节点参数中文名表达的提示，其他文本只去掉 “(Parameter 'x')” 尾巴。节点校验和运行失败的信息都经过这里。
/// </summary>
public static class WorkflowErrorText
{
    private static readonly string SuffixStart, SuffixEnd;
    private static readonly (string Text, string Format)[] Defaults;
    private static readonly Regex Suffix;

    static WorkflowErrorText()
    {
        // 默认文本和尾巴格式随运行时语言变化，按当前运行时现取。
        var sample = new ArgumentException("§", "¤").Message;
        int mark = sample.IndexOf('¤');
        SuffixStart = mark > 1 ? sample.Substring(1, mark - 1) : " (Parameter '";
        SuffixEnd = mark > 1 ? sample.Substring(mark + 1) : "')";
        Defaults = new[]
        {
            (new ArgumentOutOfRangeException().Message, "参数“{0}”超出允许范围。"),
            (new ArgumentNullException().Message, "参数“{0}”不能为空。"),
            (new ArgumentException().Message, "参数“{0}”无效。"),
        };
        Suffix = new Regex(Regex.Escape(SuffixStart) + "(?<name>[^'’\\s]+)" + Regex.Escape(SuffixEnd), RegexOptions.CultureInvariant);
    }

    /// <summary>异常的可读文本。</summary>
    /// <param name="exception">异常。</param><param name="owner">参数所属的节点（用于取参数中文名），可空。</param>
    public static string Describe(Exception exception, object? owner = null)
    {
        if (exception is null) throw new ArgumentNullException(nameof(exception));
        return Clean(exception.Message, owner);
    }

    /// <summary>整理一段错误文本。</summary>
    /// <param name="message">原文。</param><param name="owner">参数所属的节点（用于取参数中文名），可空。</param>
    public static string Clean(string? message, object? owner = null)
    {
        if (string.IsNullOrEmpty(message)) return message ?? string.Empty;
        var text = message!;
        foreach (var (defaultText, format) in Defaults)
        {
            if (text.IndexOf(defaultText, StringComparison.Ordinal) < 0) continue;
            text = Regex.Replace(text, Regex.Escape(defaultText) + "(?:" + Suffix + ")?",
                m => string.Format(format, m.Groups["name"].Success ? DisplayName(owner, m.Groups["name"].Value) : "（未注明）"), RegexOptions.CultureInvariant);
        }
        return Suffix.Replace(text, string.Empty);
    }

    private static string DisplayName(object? owner, string name)
    {
        if (owner is not null)
        {
            var property = owner.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
            if (property is not null)
            {
                try
                {
                    if (property.GetCustomAttribute<WorkflowPropertyAttribute>() is { } attribute) return attribute.DisplayName;
                }
                catch (ArgumentException) { }
            }
        }
        return name.ToLowerInvariant() switch
        {
            "width" => "宽度",
            "height" => "高度",
            "x" => "X 坐标",
            "y" => "Y 坐标",
            "radius" => "半径",
            "angle" => "角度",
            _ => name,
        };
    }
}
