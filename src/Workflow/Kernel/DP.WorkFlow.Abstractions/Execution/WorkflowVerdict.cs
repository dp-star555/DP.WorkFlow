using System.Collections.Concurrent;
using System.Reflection;

namespace DP.WorkFlow;

/// <summary>节点输出自带的判定（OK/NG）。实现它的输出在流程画布的节点卡片上显示 OK/NG。</summary>
public interface IWorkflowVerdictSource
{
    /// <summary>是否合格；没有判定时为空。</summary>
    bool? Passed { get; }
}

/// <summary>
/// 从节点输出读取判定：输出实现 <see cref="IWorkflowVerdictSource"/> 时用它；否则约定公开的
/// <c>bool Passed</c>（或 <c>bool? Passed</c>）属性就是判定，这样算法库的结果类型（缺陷判定、条码等级、成像质量……）
/// 不需要引用流程程序集也能在画布上显示 OK/NG。读取失败按没有判定处理，不影响节点执行。
/// </summary>
public static class WorkflowVerdict
{
    private static readonly ConcurrentDictionary<Type, PropertyInfo?> Properties = new();

    /// <summary>读取判定。</summary>
    /// <param name="output">节点输出。</param>
    /// <returns>合格为 true，不合格为 false，没有判定为空。</returns>
    public static bool? Read(object? output)
    {
        if (output is null) return null;
        if (output is IWorkflowVerdictSource source) return source.Passed;
        var property = Properties.GetOrAdd(output.GetType(), type =>
        {
            var candidate = type.GetProperty("Passed", BindingFlags.Public | BindingFlags.Instance);
            return candidate is { CanRead: true } && candidate.GetIndexParameters().Length == 0
                && (candidate.PropertyType == typeof(bool) || candidate.PropertyType == typeof(bool?)) ? candidate : null;
        });
        if (property is null) return null;
        try { return (bool?)property.GetValue(output); }
        catch (TargetInvocationException) { return null; }
    }
}
