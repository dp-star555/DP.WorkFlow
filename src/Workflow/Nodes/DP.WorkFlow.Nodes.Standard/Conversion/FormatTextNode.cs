using System.ComponentModel;
using System.Globalization;

namespace DP.WorkFlow;

/// <summary>文本格式化节点的输出。</summary>
public sealed record FormatTextResult([property: DisplayName("文本")] string Text);

/// <summary>
/// 把多个上游结果拼成一段文本（发给 PLC/上位机、显示、存档文件名……）。
/// 模板用 {0}..{7} 引用参数1..参数8，可带 .NET 格式，例如 {1:F3}；{date:yyyyMMdd HHmmss} 为当前时间。
/// 数值一律按 InvariantCulture 格式化，小数点固定为“.”。
/// </summary>
[WorkflowNode("FormatText", DisplayName = "文本格式化", Category = "2.Function/转换", OutputType = typeof(FormatTextResult), Icon = "text")]
public sealed class FormatTextNodeModel : WorkflowNodeModel, IWorkflowNodeConfigurationValidator
{
    /// <summary>参数槽位数。</summary>
    public const int SlotCount = 8;

    /// <inheritdoc />
    public override string NodeType => "FormatText";

    /// <summary>格式模板。</summary>
    [WorkflowProperty("模板", "{0}..{7} 对应参数1..参数8，可带格式如 {1:F3}、{2:D4}；{date:yyyyMMdd} 为当前时间；花括号本身写成 {{ 和 }}。", Category = "格式")]
    public string Template { get; set; } = "{0}";

    /// <summary>参数1，模板中的 {0}。</summary>
    [WorkflowProperty("参数1", "模板中的 {0}；绑定上游结果。", Category = "参数")]
    public WorkflowInput<object?> Arg1 { get; set; } = WorkflowInput<object?>.FromLiteral(null);
    /// <summary>参数2，模板中的 {1}。</summary>
    [WorkflowProperty("参数2", "模板中的 {1}；绑定上游结果。", Category = "参数")]
    public WorkflowInput<object?> Arg2 { get; set; } = WorkflowInput<object?>.FromLiteral(null);
    /// <summary>参数3，模板中的 {2}。</summary>
    [WorkflowProperty("参数3", "模板中的 {2}；绑定上游结果。", Category = "参数")]
    public WorkflowInput<object?> Arg3 { get; set; } = WorkflowInput<object?>.FromLiteral(null);
    /// <summary>参数4，模板中的 {3}。</summary>
    [WorkflowProperty("参数4", "模板中的 {3}；绑定上游结果。", Category = "参数")]
    public WorkflowInput<object?> Arg4 { get; set; } = WorkflowInput<object?>.FromLiteral(null);
    /// <summary>参数5，模板中的 {4}。</summary>
    [WorkflowProperty("参数5", "模板中的 {4}；绑定上游结果。", Category = "参数")]
    public WorkflowInput<object?> Arg5 { get; set; } = WorkflowInput<object?>.FromLiteral(null);
    /// <summary>参数6，模板中的 {5}。</summary>
    [WorkflowProperty("参数6", "模板中的 {5}；绑定上游结果。", Category = "参数")]
    public WorkflowInput<object?> Arg6 { get; set; } = WorkflowInput<object?>.FromLiteral(null);
    /// <summary>参数7，模板中的 {6}。</summary>
    [WorkflowProperty("参数7", "模板中的 {6}；绑定上游结果。", Category = "参数")]
    public WorkflowInput<object?> Arg7 { get; set; } = WorkflowInput<object?>.FromLiteral(null);
    /// <summary>参数8，模板中的 {7}。</summary>
    [WorkflowProperty("参数8", "模板中的 {7}；绑定上游结果。", Category = "参数")]
    public WorkflowInput<object?> Arg8 { get; set; } = WorkflowInput<object?>.FromLiteral(null);

    /// <summary>第 <paramref name="index"/>（从 0 起）个参数槽。</summary>
    public WorkflowInput<object?> Slot(int index) => index switch
    {
        0 => Arg1, 1 => Arg2, 2 => Arg3, 3 => Arg4,
        4 => Arg5, 5 => Arg6, 6 => Arg7, 7 => Arg8,
        _ => throw new ArgumentOutOfRangeException(nameof(index))
    };

    /// <summary>用给定参数和时间生成文本。</summary>
    /// <exception cref="FormatException">模板无效或引用了 {7} 以后的参数。</exception>
    public string Render(IReadOnlyList<object?> args, DateTime now)
    {
        var template = WorkflowValueText.ExpandDate(Template ?? string.Empty, now, escapeBraces: true);
        var values = new object?[SlotCount];
        for (var i = 0; i < SlotCount && i < args.Count; i++)
            values[i] = args[i];
        return string.Format(CultureInfo.InvariantCulture, template, values);
    }

    /// <inheritdoc />
    public IReadOnlyList<string> ValidateConfiguration()
    {
        try
        {
            _ = Render(Array.Empty<object?>(), DateTime.Now);
            return Array.Empty<string>();
        }
        catch (FormatException exception)
        {
            return new[] { "模板无效（占位符只能是 {0}..{7}，花括号本身写成 {{ }}）：" + exception.Message };
        }
    }
}

/// <summary>执行文本格式化。</summary>
public sealed class FormatTextNodeHandler : WorkflowSideEffectFreeNodeHandler<FormatTextNodeModel>
{
    /// <inheritdoc />
    protected override ValueTask<NodeExecutionResult> ExecuteAsync(FormatTextNodeModel node, IWorkflowNodeExecutionContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var args = new object?[FormatTextNodeModel.SlotCount];
        for (var i = 0; i < args.Length; i++)
            args[i] = context.ResolveInput(node.Slot(i));
        string text;
        try
        {
            text = node.Render(args, DateTime.Now);
        }
        catch (FormatException exception)
        {
            throw new InvalidOperationException("文本格式化模板无效：" + exception.Message, exception);
        }
        context.Trace("FormatText", "已生成文本。", new Dictionary<string, object?> { ["Text"] = text });
        return Polyfill.FromResult(NodeExecutionResult.Continue(output: new FormatTextResult(text)));
    }
}
