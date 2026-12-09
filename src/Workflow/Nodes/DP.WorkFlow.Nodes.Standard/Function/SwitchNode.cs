using System.ComponentModel;
using System.Globalization;
using System.Text.RegularExpressions;

namespace DP.WorkFlow;

/// <summary>多分支节点的匹配方式。</summary>
public enum E_SwitchMatchMode
{
    /// <summary>文本完全相同。</summary>
    [Description("文本相等")]
    Text = 0,
    /// <summary>按数值比较，差值不超过容差即相等。</summary>
    [Description("数值相等")]
    Number = 1,
    /// <summary>数值落在“下限~上限”内（含边界，一侧可空）。</summary>
    [Description("数值区间")]
    Range = 2,
    /// <summary>通配符：* 任意多个字符，? 单个字符。</summary>
    [Description("通配符")]
    Wildcard = 3
}

/// <summary>多分支的一个分支：出口名和它接受的值。</summary>
/// <param name="Port">出口名。</param>
/// <param name="Values">接受的值（原文）。</param>
public sealed record SwitchCase(string Port, IReadOnlyList<string> Values);

/// <summary>多分支节点的输出。</summary>
public sealed record SwitchNodeResult(
    [property: DisplayName("输入值")] string Value,
    [property: DisplayName("命中出口")] string Port,
    [property: DisplayName("是否命中")] bool Matched);

/// <summary>多分支节点的固定出口。</summary>
public static class WorkflowSwitchPorts
{
    /// <summary>所有分支都不匹配时走的出口。</summary>
    public const string Default = "Default";
}

/// <summary>
/// 按一个值分流到多个出口（产品型号、工位号、读码结果、分级结果……）。
/// 分支写成“出口=值1|值2”，用分号或换行分隔；只写“值”时出口名就是这个值。
/// 按顺序取第一个匹配的分支，都不匹配走 Default。
/// </summary>
[WorkflowNode("Switch", DisplayName = "多分支", Category = "2.Function/判断", OutputType = typeof(SwitchNodeResult), Icon = "split")]
[WorkflowOutputPorts]
public sealed class SwitchNodeModel : WorkflowNodeModel, IWorkflowDynamicPortProvider, IWorkflowNodeConfigurationValidator
{
    private static readonly char[] EntrySeparators = { ';', '；', '\r', '\n' };
    private static readonly string[] ReservedPorts = { WorkflowSwitchPorts.Default, WorkflowPorts.Input, WorkflowPorts.Failed };

    /// <inheritdoc />
    public override string NodeType => "Switch";

    /// <summary>要分流的值。</summary>
    [WorkflowProperty("输入值", "固定文本或绑定上游结果；数值按 InvariantCulture 转成文本。", Category = "分支")]
    public WorkflowInput<string?> Value { get; set; } = WorkflowInput<string?>.FromLiteral(string.Empty);

    /// <summary>匹配方式。</summary>
    [WorkflowProperty("匹配方式", "文本相等、数值相等（容差内）、数值区间（写成 下限~上限，含边界，一侧可空）、通配符（* 和 ?）。", Category = "分支")]
    public E_SwitchMatchMode MatchMode { get; set; }

    /// <summary>分支配置。</summary>
    [WorkflowProperty("分支", "每项写成“出口=值1|值2”，分号或换行分隔；只写值时出口名就是值。按顺序取第一个匹配的分支，都不匹配走 Default。", Category = "分支")]
    public string CasesText { get; set; } = "A;B";

    /// <summary>文本、通配符匹配是否忽略大小写。</summary>
    [WorkflowProperty("忽略大小写", "文本相等和通配符匹配时不区分大小写。", Category = "分支")]
    [WorkflowPropertyVisibleWhen(nameof(MatchMode), nameof(E_SwitchMatchMode.Text), nameof(E_SwitchMatchMode.Wildcard))]
    public bool IgnoreCase { get; set; } = true;

    /// <summary>数值相等的容差。</summary>
    [WorkflowProperty("容差", "数值相等时允许的最大差值。", Category = "分支")]
    [WorkflowPropertyVisibleWhen(nameof(MatchMode), nameof(E_SwitchMatchMode.Number))]
    public double Tolerance { get; set; } = 1e-6;

    /// <inheritdoc />
    public IReadOnlyList<WorkflowPortDescriptor> GetPorts(IReadOnlyList<WorkflowPortDescriptor> basePorts) =>
        new[] { WorkflowPortDescriptor.Input(maxConnections: int.MaxValue) }
            .Concat(ParseCases().Select(item => WorkflowPortDescriptor.Output(item.Port)))
            .Concat(new[] { WorkflowPortDescriptor.Output(WorkflowSwitchPorts.Default) })
            .ToArray();

    /// <summary>解析分支配置；同名出口合并取值，保留原顺序，保留字出口忽略。</summary>
    public IReadOnlyList<SwitchCase> ParseCases()
    {
        var order = new List<string>();
        var values = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in (CasesText ?? string.Empty).Split(EntrySeparators, StringSplitOptions.RemoveEmptyEntries))
        {
            var entry = raw.Trim();
            if (entry.Length == 0)
                continue;
            var equal = entry.IndexOf('=');
            var port = (equal > 0 ? entry.Substring(0, equal) : entry).Trim();
            var accepted = equal > 0 ? entry.Substring(equal + 1) : entry;
            if (port.Length == 0 || ReservedPorts.Contains(port, StringComparer.OrdinalIgnoreCase))
                continue;
            if (!values.TryGetValue(port, out var list))
            {
                values[port] = list = new List<string>();
                order.Add(port);
            }
            list.AddRange(accepted.Split('|').Select(value => value.Trim()));
        }
        return order.Select(port => new SwitchCase(port, values[port].Distinct(StringComparer.Ordinal).ToArray())).ToArray();
    }

    /// <inheritdoc />
    public IReadOnlyList<string> ValidateConfiguration()
    {
        var errors = new List<string>();
        foreach (var raw in (CasesText ?? string.Empty).Split(EntrySeparators, StringSplitOptions.RemoveEmptyEntries))
        {
            var entry = raw.Trim();
            var equal = entry.IndexOf('=');
            var port = (equal > 0 ? entry.Substring(0, equal) : entry).Trim();
            if (port.Length > 0 && ReservedPorts.Contains(port, StringComparer.OrdinalIgnoreCase))
                errors.Add($"出口名“{port}”是保留名，请换一个。");
        }
        var cases = ParseCases();
        if (cases.Count == 0)
            errors.Add("至少需要一个分支。");
        if (MatchMode == E_SwitchMatchMode.Number && (Tolerance < 0 || double.IsNaN(Tolerance)))
            errors.Add("容差不能为负数。");
        foreach (var item in cases)
        {
            foreach (var value in item.Values)
            {
                if (MatchMode == E_SwitchMatchMode.Number && !double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out _))
                    errors.Add($"分支 {item.Port} 的值“{value}”不是数值。");
                else if (MatchMode == E_SwitchMatchMode.Range && !TryParseRange(value, out _, out _))
                    errors.Add($"分支 {item.Port} 的区间“{value}”格式应为 下限~上限，一侧可空。");
            }
        }
        return errors;
    }

    /// <summary>解析“下限~上限”区间；两侧都空或下限大于上限时失败。</summary>
    public static bool TryParseRange(string text, out double minimum, out double maximum)
    {
        minimum = double.NegativeInfinity;
        maximum = double.PositiveInfinity;
        var separator = text.IndexOf('~');
        if (separator < 0)
            return false;
        var low = text.Substring(0, separator).Trim();
        var high = text.Substring(separator + 1).Trim();
        if (low.Length == 0 && high.Length == 0)
            return false;
        if (low.Length > 0 && !double.TryParse(low, NumberStyles.Float, CultureInfo.InvariantCulture, out minimum))
            return false;
        if (high.Length > 0 && !double.TryParse(high, NumberStyles.Float, CultureInfo.InvariantCulture, out maximum))
            return false;
        return minimum <= maximum;
    }
}

/// <summary>执行多分支。</summary>
public sealed class SwitchNodeHandler : WorkflowSideEffectFreeNodeHandler<SwitchNodeModel>
{
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(1);

    /// <inheritdoc />
    protected override ValueTask<NodeExecutionResult> ExecuteAsync(SwitchNodeModel node, IWorkflowNodeExecutionContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var errors = node.ValidateConfiguration();
        if (errors.Count > 0)
            throw new InvalidOperationException("多分支配置无效：" + string.Join("；", errors));
        var value = context.ResolveInput(node.Value) ?? string.Empty;
        var port = node.ParseCases().FirstOrDefault(item => item.Values.Any(candidate => Matches(node, value, candidate)))?.Port;
        var output = new SwitchNodeResult(value, port ?? WorkflowSwitchPorts.Default, port is not null);
        context.Trace("Switch", $"输入值“{value}”走 {output.Port} 出口。", new Dictionary<string, object?>
        {
            ["Value"] = value,
            ["Port"] = output.Port
        });
        return Polyfill.FromResult(NodeExecutionResult.Continue(output.Port, output));
    }

    private static bool Matches(SwitchNodeModel node, string value, string candidate)
    {
        switch (node.MatchMode)
        {
            case E_SwitchMatchMode.Text:
                return string.Equals(value.Trim(), candidate, node.IgnoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
            case E_SwitchMatchMode.Number:
                return double.TryParse(value.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
                    && double.TryParse(candidate, NumberStyles.Float, CultureInfo.InvariantCulture, out var target)
                    && Math.Abs(number - target) <= node.Tolerance;
            case E_SwitchMatchMode.Range:
                return double.TryParse(value.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var measured)
                    && SwitchNodeModel.TryParseRange(candidate, out var minimum, out var maximum)
                    && measured >= minimum && measured <= maximum;
            case E_SwitchMatchMode.Wildcard:
                var pattern = "^" + Regex.Escape(candidate).Replace("\\*", ".*").Replace("\\?", ".") + "$";
                var options = RegexOptions.CultureInvariant | Polyfill.NonBacktracking;
                if (node.IgnoreCase)
                    options |= RegexOptions.IgnoreCase;
                return Regex.IsMatch(value, pattern, options, RegexTimeout);
            default:
                throw new NotSupportedException($"不支持的匹配方式：{node.MatchMode}。");
        }
    }
}
