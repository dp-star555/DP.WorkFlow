using System.ComponentModel;
using System.Globalization;

namespace DP.WorkFlow;

/// <summary>结果判定节点的汇总方式。</summary>
public enum E_ResultJudgeMode
{
    /// <summary>全部启用项合格才算合格。</summary>
    [Description("全部合格")]
    All = 0,
    /// <summary>任一启用项合格即算合格。</summary>
    [Description("任一合格")]
    Any = 1
}

/// <summary>单个判定项的规则。</summary>
public enum E_ResultJudgeRule
{
    /// <summary>数值落在[下限, 上限]内（含边界，空表示不限）。</summary>
    [Description("数值范围")]
    Range = 0,
    /// <summary>值为真（布尔真、非 0 数值，或对象的 Passed 为真）。</summary>
    [Description("为真")]
    IsTrue = 1,
    /// <summary>值为假。</summary>
    [Description("为假")]
    IsFalse = 2,
    /// <summary>文本与期望文本完全相同（区分大小写）。</summary>
    [Description("文本相等")]
    TextEquals = 3,
    /// <summary>有值且不是空白文本（例如读码成功）。</summary>
    [Description("非空")]
    NotEmpty = 4
}

/// <summary>判定表的一行；第 N 行判定“判定值N”绑定的值。</summary>
public sealed class ResultJudgeItem
{
    /// <summary>项目名，出现在判定说明和不合格项里。</summary>
    [DisplayName("名称")] public string Name { get; set; } = "";
    /// <summary>是否参与判定。</summary>
    [DisplayName("启用")] public bool Enabled { get; set; } = true;
    /// <summary>判定规则。</summary>
    [DisplayName("规则")] public E_ResultJudgeRule Rule { get; set; }
    /// <summary>数值下限（含），空为不限。</summary>
    [DisplayName("下限")] public double? Minimum { get; set; }
    /// <summary>数值上限（含），空为不限。</summary>
    [DisplayName("上限")] public double? Maximum { get; set; }
    /// <summary>“文本相等”的期望文本。</summary>
    [DisplayName("期望文本")] public string Expected { get; set; } = "";
}

/// <summary>单项判定结果。</summary>
public sealed record ResultJudgeItemResult(
    [property: DisplayName("项目")] string Name,
    [property: DisplayName("是否合格")] bool Passed,
    [property: DisplayName("实际值")] string Value,
    [property: DisplayName("说明")] string Reason);

/// <summary>结果判定节点的输出。</summary>
public sealed record ResultJudgeResult(
    [property: DisplayName("合格")] bool Passed,
    [property: DisplayName("合格项数")] int PassedCount,
    [property: DisplayName("不合格项数")] int FailedCount,
    [property: DisplayName("不合格项")] string FailedNames,
    [property: DisplayName("判定说明")] string Summary,
    [property: DisplayName("判定明细")] IReadOnlyList<ResultJudgeItemResult> Items);

/// <summary>结果判定节点的出口。</summary>
public static class WorkflowJudgePorts
{
    /// <summary>合格。</summary>
    public const string Ok = "OK";
    /// <summary>不合格。</summary>
    public const string Ng = "NG";
}

/// <summary>
/// 把多个上游结果（尺寸、找到与否、读码内容、缺陷判定……）按判定表汇总成一个 OK/NG：
/// 第 N 行判定“判定值N”绑定的值，合格走 OK，不合格走 NG。
/// 值无法解释（空值、不是数值）时该项不合格，不会被当成合格。
/// </summary>
[WorkflowNode("ResultJudge", DisplayName = "结果判定", Category = "2.Function/判断", OutputType = typeof(ResultJudgeResult), Icon = "verdict")]
[WorkflowOutputPorts(WorkflowJudgePorts.Ok, WorkflowJudgePorts.Ng)]
public sealed class ResultJudgeNodeModel : WorkflowNodeModel, IWorkflowNodeConfigurationValidator
{
    /// <summary>判定值槽位数。</summary>
    public const int SlotCount = 8;

    /// <inheritdoc />
    public override string NodeType => "ResultJudge";

    /// <summary>汇总方式。</summary>
    [WorkflowProperty("汇总方式", "全部合格：所有启用项都合格才走 OK；任一合格：有一项合格就走 OK。", Category = "判定")]
    public E_ResultJudgeMode Mode { get; set; }

    /// <summary>判定表。</summary>
    [WorkflowProperty("判定表", "最多 8 行，第 N 行判定“判定值N”绑定的值。数值范围含上下限，空表示不限；为真也接受带“合格(Passed)”的结果对象。", Category = "判定")]
    public List<ResultJudgeItem> Items { get; set; } = new() { new ResultJudgeItem { Name = "项目1" } };

    /// <summary>判定表第 1 行的值。</summary>
    [WorkflowProperty("判定值1", "绑定上游结果，对应判定表第 1 行。", Category = "判定值")]
    public WorkflowInput<object?> Value1 { get; set; } = WorkflowInput<object?>.FromLiteral(null);
    /// <summary>判定表第 2 行的值。</summary>
    [WorkflowProperty("判定值2", "绑定上游结果，对应判定表第 2 行。", Category = "判定值")]
    public WorkflowInput<object?> Value2 { get; set; } = WorkflowInput<object?>.FromLiteral(null);
    /// <summary>判定表第 3 行的值。</summary>
    [WorkflowProperty("判定值3", "绑定上游结果，对应判定表第 3 行。", Category = "判定值")]
    public WorkflowInput<object?> Value3 { get; set; } = WorkflowInput<object?>.FromLiteral(null);
    /// <summary>判定表第 4 行的值。</summary>
    [WorkflowProperty("判定值4", "绑定上游结果，对应判定表第 4 行。", Category = "判定值")]
    public WorkflowInput<object?> Value4 { get; set; } = WorkflowInput<object?>.FromLiteral(null);
    /// <summary>判定表第 5 行的值。</summary>
    [WorkflowProperty("判定值5", "绑定上游结果，对应判定表第 5 行。", Category = "判定值")]
    public WorkflowInput<object?> Value5 { get; set; } = WorkflowInput<object?>.FromLiteral(null);
    /// <summary>判定表第 6 行的值。</summary>
    [WorkflowProperty("判定值6", "绑定上游结果，对应判定表第 6 行。", Category = "判定值")]
    public WorkflowInput<object?> Value6 { get; set; } = WorkflowInput<object?>.FromLiteral(null);
    /// <summary>判定表第 7 行的值。</summary>
    [WorkflowProperty("判定值7", "绑定上游结果，对应判定表第 7 行。", Category = "判定值")]
    public WorkflowInput<object?> Value7 { get; set; } = WorkflowInput<object?>.FromLiteral(null);
    /// <summary>判定表第 8 行的值。</summary>
    [WorkflowProperty("判定值8", "绑定上游结果，对应判定表第 8 行。", Category = "判定值")]
    public WorkflowInput<object?> Value8 { get; set; } = WorkflowInput<object?>.FromLiteral(null);

    /// <summary>第 <paramref name="index"/>（从 0 起）行对应的值槽。</summary>
    public WorkflowInput<object?> Slot(int index) => index switch
    {
        0 => Value1, 1 => Value2, 2 => Value3, 3 => Value4,
        4 => Value5, 5 => Value6, 6 => Value7, 7 => Value8,
        _ => throw new ArgumentOutOfRangeException(nameof(index))
    };

    /// <inheritdoc />
    public IReadOnlyList<string> ValidateConfiguration()
    {
        var errors = new List<string>();
        var items = Items ?? new List<ResultJudgeItem>();
        if (items.Count > SlotCount)
            errors.Add($"判定表最多 {SlotCount} 行。");
        if (!items.Any(item => item is { Enabled: true }))
            errors.Add("判定表至少需要一个启用的项目。");
        for (var i = 0; i < Math.Min(items.Count, SlotCount); i++)
        {
            var item = items[i];
            if (item is not { Enabled: true })
                continue;
            var label = string.IsNullOrWhiteSpace(item.Name) ? $"第 {i + 1} 行" : item.Name;
            if (Slot(i) is not { Source: WorkflowValueSource.Binding, Binding: not null })
                errors.Add($"{label}：判定值{i + 1} 必须绑定上游结果。");
            if (item.Rule == E_ResultJudgeRule.Range)
            {
                if (item.Minimum is null && item.Maximum is null)
                    errors.Add($"{label}：数值范围至少需要下限或上限。");
                else if (item.Minimum is { } min && item.Maximum is { } max && min > max)
                    errors.Add($"{label}：下限大于上限。");
                if (item.Minimum is { } low && double.IsNaN(low) || item.Maximum is { } high && double.IsNaN(high))
                    errors.Add($"{label}：上下限不能是 NaN。");
            }
        }
        return errors;
    }
}

/// <summary>执行结果判定；绑定取不到值时按流程错误处理，值无法解释时该项不合格。</summary>
public sealed class ResultJudgeNodeHandler : WorkflowSideEffectFreeNodeHandler<ResultJudgeNodeModel>
{
    /// <inheritdoc />
    protected override ValueTask<NodeExecutionResult> ExecuteAsync(ResultJudgeNodeModel node, IWorkflowNodeExecutionContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var errors = node.ValidateConfiguration();
        if (errors.Count > 0)
            throw new InvalidOperationException("结果判定配置无效：" + string.Join("；", errors));
        var items = node.Items;
        var results = new List<ResultJudgeItemResult>();
        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            if (item is not { Enabled: true })
                continue;
            var value = context.ResolveInput(node.Slot(i));
            var name = string.IsNullOrWhiteSpace(item.Name) ? $"项目{i + 1}" : item.Name.Trim();
            results.Add(Judge(name, item, value));
        }
        var passedCount = results.Count(result => result.Passed);
        var failed = results.Where(result => !result.Passed).ToArray();
        var passed = node.Mode == E_ResultJudgeMode.All ? failed.Length == 0 : passedCount > 0;
        var summary = passed ? "OK" : "NG：" + string.Join("；", failed.Select(result => result.Name + " " + result.Reason));
        var output = new ResultJudgeResult(passed, passedCount, failed.Length, string.Join(",", failed.Select(result => result.Name)), summary, results);
        var port = passed ? WorkflowJudgePorts.Ok : WorkflowJudgePorts.Ng;
        context.Trace("ResultJudge", $"结果判定为 {port}。", new Dictionary<string, object?>
        {
            ["Passed"] = passed,
            ["FailedNames"] = output.FailedNames
        });
        return Polyfill.FromResult(NodeExecutionResult.Continue(port, output));
    }

    /// <summary>按单行规则判定一个值。</summary>
    public static ResultJudgeItemResult Judge(string name, ResultJudgeItem item, object? value)
    {
        Guard.NotNull(item);
        var text = WorkflowValueText.Format(value);
        switch (item.Rule)
        {
            case E_ResultJudgeRule.Range:
                if (!WorkflowValueText.TryGetDouble(value, out var number) || double.IsNaN(number))
                    return new(name, false, text, value is null ? "无值" : "不是数值");
                var range = $"[{Bound(item.Minimum)}, {Bound(item.Maximum)}]";
                var inside = (item.Minimum is not { } min || number >= min) && (item.Maximum is not { } max || number <= max);
                return new(name, inside, text, inside ? "在范围 " + range + " 内" : "超出范围 " + range);
            case E_ResultJudgeRule.IsTrue:
            case E_ResultJudgeRule.IsFalse:
                if (!WorkflowValueText.TryGetBool(value, out var flag))
                    return new(name, false, text, value is null ? "无值" : "不是真/假值");
                var expected = item.Rule == E_ResultJudgeRule.IsTrue;
                return new(name, flag == expected, flag ? "True" : "False", flag == expected ? "符合" : expected ? "为假" : "为真");
            case E_ResultJudgeRule.TextEquals:
                var equal = value is not null && string.Equals(text, item.Expected ?? string.Empty, StringComparison.Ordinal);
                return new(name, equal, text, equal ? "相同" : $"不等于“{item.Expected}”");
            case E_ResultJudgeRule.NotEmpty:
                var present = !string.IsNullOrWhiteSpace(text);
                return new(name, present, text, present ? "有值" : "为空");
            default:
                throw new NotSupportedException($"不支持的判定规则：{item.Rule}。");
        }
    }

    private static string Bound(double? value) => value is { } number ? number.ToString(CultureInfo.InvariantCulture) : "不限";
}
