using System.Reflection;
using DP.Vision.Algorithms;

namespace DP.WorkFlow.Vision.UI;

/// <summary>结果卡片的一行：名称和值。</summary>
/// <param name="Name">输出成员的中文显示名。</param>
/// <param name="Value">格式化后的值。</param>
public sealed record VisionResultCardLine(string Name, string Value);

/// <summary>
/// 画布左上角的结果卡片：判定（OK/NG）或状态，加几个关键数值，固定在屏幕上、不随缩放变化。
/// 和结果表格一样从结果对象反射生成，所有视觉节点共用，节点不需要写代码：
/// 判定取 <see cref="WorkflowVerdict"/>；关键值取结果的标量成员（声明顺序，最多 <see cref="MaximumLines"/> 行）；
/// 有实例列表时第一行是实例数（有逐项判定时附 OK/NG 数）。
/// </summary>
public sealed class VisionResultCard
{
    /// <summary>最多显示的数值行。</summary>
    public const int MaximumLines = 6;
    /// <summary>单个值最多显示的字符数。</summary>
    public const int MaximumValueLength = 32;
    private static readonly HashSet<string> Skipped = new(StringComparer.Ordinal) { "FrameId", "TemplateFrameId", "Status", "Summary", "Passed", "SourceId" };

    private VisionResultCard(bool? passed, string headline, IReadOnlyList<VisionResultCardLine> lines) { Passed = passed; Headline = headline; Lines = lines; }

    /// <summary>判定：OK 为真、NG 为假；没有判定为空。</summary>
    public bool? Passed { get; }
    /// <summary>标题：OK、NG、完成，或未完成时的状态。</summary>
    public string Headline { get; }
    /// <summary>关键数值。</summary>
    public IReadOnlyList<VisionResultCardLine> Lines { get; }
    /// <summary>标题是否表示未完成（没有判定且状态不是完成）。</summary>
    public bool Incomplete { get; private init; }

    /// <summary>由结果对象和其结果表格生成卡片；没有结果时为空。</summary>
    /// <param name="facts">节点结果。</param>
    /// <param name="table">同一结果的表格（用于实例数和 OK/NG 数）；可为空。</param>
    public static VisionResultCard? From(object? facts, VisionResultTable? table = null)
    {
        if (facts is null) return null;
        var passed = WorkflowVerdict.Read(facts);
        var status = StatusText(facts, out bool completed);
        var lines = new List<VisionResultCardLine>();
        if (table is { List: { } list } && table.Rows.Count > 0)
            lines.Add(new VisionResultCardLine(list, table.OkCount + table.NgCount == 0
                ? table.Rows.Count.ToString(System.Globalization.CultureInfo.InvariantCulture)
                : $"{table.Rows.Count}（OK {table.OkCount} / NG {table.NgCount}）"));
        if (!completed && status is not null) lines.Add(new VisionResultCardLine("状态", status));
        foreach (var property in facts.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (lines.Count >= MaximumLines) break;
            if (property.GetIndexParameters().Length > 0 || Skipped.Contains(property.Name) || !IsScalar(property.PropertyType)) continue;
            if (property.GetCustomAttribute<System.ComponentModel.BrowsableAttribute>() is { Browsable: false }) continue;
            object? value;
            try { value = property.GetValue(facts); }
            catch (TargetInvocationException) { continue; }
            if (value is null || value is string { Length: 0 }) continue;
            var text = VisionResultTable.Format(value);
            if (text.Length > MaximumValueLength) text = text.Substring(0, MaximumValueLength - 1) + "…";
            lines.Add(new VisionResultCardLine(WorkflowOutputDisplayNames.Resolve(property), text));
        }
        string headline = passed switch { true => "OK", false => "NG", _ => completed ? "完成" : "未完成" };
        return new VisionResultCard(passed, headline, lines) { Incomplete = passed is null && !completed };
    }

    /// <summary>卡片文字（复制或无图形界面时用）：标题一行，其后每行“名称：值”。</summary>
    public override string ToString() => string.Join(Environment.NewLine, new[] { Headline }.Concat(Lines.Select(l => $"{l.Name}：{l.Value}")));

    // 状态：EAlgorithmStatus 等枚举以 Completed/Ok/Success 为完成；字符串状态为空或 ok/completed 为完成；没有状态成员视为完成。
    private static string? StatusText(object facts, out bool completed)
    {
        completed = true;
        var property = facts.GetType().GetProperty("Status", BindingFlags.Public | BindingFlags.Instance);
        if (property is null || property.GetIndexParameters().Length > 0) return null;
        object? value;
        try { value = property.GetValue(facts); }
        catch (TargetInvocationException) { return null; }
        var text = value?.ToString();
        if (string.IsNullOrWhiteSpace(text)) return null;
        completed = text!.Trim().ToLowerInvariant() is "completed" or "complete" or "ok" or "success" or "succeeded" or "done";
        return value is EAlgorithmStatus algorithm ? AlgorithmStatusText(algorithm) : text;
    }

    private static string AlgorithmStatusText(EAlgorithmStatus status) => status switch
    {
        EAlgorithmStatus.Completed => "完成",
        EAlgorithmStatus.UnsupportedInput => "输入不支持",
        EAlgorithmStatus.InsufficientEvidence => "证据不足",
        EAlgorithmStatus.NotRequested => "未要求",
        _ => status.ToString()
    };

    private static bool IsScalar(Type type)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        return type.IsPrimitive || type.IsEnum || type == typeof(string) || type == typeof(decimal) || type == typeof(DP.Vision.PointD);
    }
}
