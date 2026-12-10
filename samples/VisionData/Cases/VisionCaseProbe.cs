using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;

namespace DP.WorkFlow.Samples.Cases;

/// <summary>一次参数扰动：把某节点的某个参数改成异常值，或把 ROI 改成异常形状。</summary>
/// <param name="NodeId">节点。</param><param name="Property">参数名（ROI 扰动为“ROI”）。</param>
/// <param name="Value">值的说明。</param><param name="Apply">在建好的流程上修改。</param>
public sealed record VisionCaseMutation(string NodeId, string Property, string Value, Action<IWorkflowNodeModel> Apply)
{
    /// <summary>说明。</summary>
    public override string ToString() => $"{NodeId}.{Property} = {Value}";
}

/// <summary>扰动结果。</summary>
public enum EVisionProbeOutcome
{
    /// <summary>照常运行完成（结果可以不对，但没有异常）。</summary>
    Completed,
    /// <summary>被节点或校验明确拒绝，有可读的错误信息。</summary>
    Rejected,
    /// <summary>问题：内部异常（空引用、越界、原生库断言等）、没有错误信息、超时或宿主崩溃。</summary>
    Problem,
    /// <summary>被拒绝了，但错误信息看不懂：没有中文，或是 .NET 默认的英文参数异常文本、JSON 序列化内部信息。</summary>
    Unclear,
}

/// <summary>一次扰动的结果。</summary>
/// <param name="Mutation">扰动。</param><param name="Outcome">结果。</param><param name="Detail">错误信息或说明。</param><param name="Elapsed">用时。</param>
public sealed record VisionCaseProbeResult(VisionCaseMutation Mutation, EVisionProbeOutcome Outcome, string Detail, TimeSpan Elapsed);

/// <summary>
/// 节点异常测试（深度测试）：在每个案例的流程上，把节点参数逐个改成边界值和异常值（0、负数、极大值、NaN、无穷大、空串、
/// 不存在的文件、每个枚举选项、开关反转），ROI 改成图外、零尺寸、清空，然后运行。要求每一次都“要么正常完成，要么给出明确的错误”，
/// 不允许出现空引用、越界、原生库断言、没有信息的失败、超时或崩溃。
/// </summary>
public static class VisionCaseProbe
{
    /// <summary>单次运行的时限。</summary>
    public static TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(30);

    private static readonly HashSet<string> InternalErrors = new(StringComparer.Ordinal)
    {
        "System.NullReferenceException", "System.IndexOutOfRangeException", "System.InvalidCastException",
        "System.Collections.Generic.KeyNotFoundException", "System.DivideByZeroException", "System.OverflowException",
        "System.ArithmeticException", "System.AccessViolationException", "System.OutOfMemoryException",
        "System.StackOverflowException", "System.ObjectDisposedException", "System.NotImplementedException",
        "System.ArgumentNullException", "System.ArrayTypeMismatchException", "System.Runtime.InteropServices.SEHException",
        "System.Runtime.InteropServices.ExternalException", "System.InvalidProgramException", "OpenCvSharp.OpenCVException",
        "System.AggregateException",
    };

    /// <summary>列出案例上的全部扰动。</summary>
    public static IReadOnlyList<VisionCaseMutation> Mutations(VisionCase item, VisionCaseEnvironment environment)
    {
        var (document, _) = VisionCaseRunner.Build(item, environment.Nodes, environment.DataRoot);
        var list = new List<VisionCaseMutation>();
        foreach (var node in document.Nodes.Select(n => n.Node).Where(n => n.NodeType.StartsWith("Vision", StringComparison.Ordinal)))
        {
            foreach (var property in node.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                if (!property.CanRead || !property.CanWrite || property.GetIndexParameters().Length > 0) continue;
                if (property.GetCustomAttribute<WorkflowPropertyAttribute>() is null) continue;
                if (property.GetCustomAttribute<BrowsableAttribute>() is { Browsable: false }) continue;
                foreach (var (value, label) in Values(property, property.GetValue(node)))
                    list.Add(new(node.Id, property.Name, label, n => property.SetValue(n, value)));
            }
            if (node is AnalyzeVisionFrameNodeModel)
            {
                list.Add(new(node.Id, "ROI", "图外矩形", n => Roi(n, new WorkflowVisionRoi { Id = "图外", CenterX = 100000, CenterY = 100000, Width = 20, Height = 20 })));
                list.Add(new(node.Id, "ROI", "零尺寸矩形", n => Roi(n, new WorkflowVisionRoi { Id = "零尺寸", CenterX = 50, CenterY = 50, Width = 0, Height = 0 })));
                list.Add(new(node.Id, "ROI", "清空（整图）", n => Roi(n)));
            }
        }
        return list;
    }

    private static void Roi(IWorkflowNodeModel node, params WorkflowVisionRoi[] regions)
    {
        var analyze = (AnalyzeVisionFrameNodeModel)node;
        analyze.FullImage = true;
        analyze.Regions = regions.ToList();
    }

    private static IEnumerable<(object? Value, string Label)> Values(PropertyInfo property, object? current)
    {
        var type = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
        if (type == typeof(bool)) yield return (!(bool)(current ?? false), (!(bool)(current ?? false)).ToString());
        else if (type.IsEnum)
        {
            foreach (var value in Enum.GetValues(type))
                if (!Equals(value, current)) yield return (value, value.ToString()!);
        }
        else if (type == typeof(int)) foreach (var v in new[] { 0, -1, int.MaxValue }) yield return (v, v.ToString(CultureInfo.InvariantCulture));
        else if (type == typeof(long)) foreach (var v in new[] { 0L, -1L, long.MaxValue }) yield return (v, v.ToString(CultureInfo.InvariantCulture));
        else if (type == typeof(double)) foreach (var v in new[] { 0, -1, 1e9, double.NaN, double.PositiveInfinity }) yield return (v, v.ToString(CultureInfo.InvariantCulture));
        else if (type == typeof(float)) foreach (var v in new[] { 0f, -1f, 1e9f, float.NaN }) yield return (v, v.ToString(CultureInfo.InvariantCulture));
        else if (type == typeof(string))
        {
            yield return ("", "空");
            var editor = property.GetCustomAttribute<WorkflowPropertyEditorAttribute>()?.EditorKey;
            yield return (editor is not null && editor.IndexOf("Path", StringComparison.OrdinalIgnoreCase) >= 0
                ? Path.Combine(Path.GetTempPath(), "dp-不存在-" + Guid.NewGuid().ToString("N"), "x.bin") : "不存在的值", "无效值");
        }
    }

    /// <summary>运行一次扰动。</summary>
    public static async Task<VisionCaseProbeResult> RunAsync(VisionCase item, VisionCaseMutation mutation, VisionCaseEnvironment environment, CancellationToken token = default)
    {
        var watch = Stopwatch.StartNew();
        VisionCaseProbeResult Result(EVisionProbeOutcome outcome, string detail) => new(mutation, outcome, detail, watch.Elapsed);
        var (document, _) = VisionCaseRunner.Build(item, environment.Nodes, environment.DataRoot);
        var node = document.Nodes.Single(n => n.Node.Id == mutation.NodeId).Node;
        try { mutation.Apply(node); }
        catch (TargetInvocationException ex) when (ex.InnerException is ArgumentException or InvalidOperationException)
        {
            return Result(EVisionProbeOutcome.Rejected, "参数设置被拒绝：" + ex.InnerException.Message);
        }
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(Timeout);
        var (services, lifetime) = environment.CreateServices();
        try
        {
            using (lifetime)
            using (var host = new WorkflowRuntimeHost(environment.Nodes, environment.Handlers))
            {
                try { host.Configure(document, new WorkflowContext(services)); }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    return Classify(Result, ex.GetType().FullName, ex.Message, "配置");
                }
                var run = host.RunAsync(timeout.Token);
                var finished = await Task.WhenAny(run, Task.Delay(Timeout + TimeSpan.FromSeconds(5), token)).ConfigureAwait(false);
                if (finished != run) return Result(EVisionProbeOutcome.Problem, $"超过 {Timeout.TotalSeconds:F0} s 仍未结束，取消也没有响应");
                var result = await run.ConfigureAwait(false);
                if (result.Success) return Result(EVisionProbeOutcome.Completed, "运行完成");
                if (timeout.IsCancellationRequested && !token.IsCancellationRequested) return Result(EVisionProbeOutcome.Problem, $"超过 {Timeout.TotalSeconds:F0} s");
                var faults = host.Engine?.RunState.Faults ?? Array.Empty<WorkflowNodeFault>();
                var bad = faults.FirstOrDefault(f => f.ExceptionType is not null && InternalErrors.Contains(f.ExceptionType));
                if (bad is not null) return Result(EVisionProbeOutcome.Problem, $"{bad.NodeId}：{bad.ExceptionType}：{bad.Message}");
                if (string.IsNullOrWhiteSpace(result.Message) && faults.All(f => string.IsNullOrWhiteSpace(f.Message)))
                    return Result(EVisionProbeOutcome.Problem, "失败但没有错误信息");
                return Readable(Result, result.Message ?? faults.First().Message);
            }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            return Result(EVisionProbeOutcome.Problem, $"超过 {Timeout.TotalSeconds:F0} s");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return Classify(Result, ex.GetType().FullName, ex.Message, "运行");
        }
    }

    private static VisionCaseProbeResult Classify(Func<EVisionProbeOutcome, string, VisionCaseProbeResult> result, string? type, string message, string stage) =>
        type is not null && InternalErrors.Contains(type) ? result(EVisionProbeOutcome.Problem, $"{stage}时 {type}：{message}")
        : string.IsNullOrWhiteSpace(message) ? result(EVisionProbeOutcome.Problem, $"{stage}失败但没有错误信息（{type}）")
        : Readable(result, message);

    private static VisionCaseProbeResult Readable(Func<EVisionProbeOutcome, string, VisionCaseProbeResult> result, string message)
    {
        bool chinese = message.Any(c => c >= '\u4e00' && c <= '\u9fff');
        // 节点包装出的中文前缀（“节点 X 的配置 Y 无效：”）之后若全是英文，仍然看不懂。
        // “原因：”之后是附带的引擎原文，前面已有中文说明时不算看不懂。
        int cause = message.IndexOf("原因：", StringComparison.Ordinal);
        string head = cause > 0 ? message.Substring(0, cause) : message;
        int colon = head.LastIndexOf('：');
        string tail = colon >= 0 ? head.Substring(colon + 1) : head;
        bool englishTail = tail.Length > 12 && tail.IndexOfAny(new[] { '/', '\\' }) < 0 && !tail.Any(c => c >= '\u4e00' && c <= '\u9fff') && tail.Count(char.IsLetter) > tail.Length / 2;
        bool internals = head.Contains("Specified argument", StringComparison.Ordinal) || head.Contains("JsonSerializer", StringComparison.Ordinal)
            || head.Contains("(Parameter '", StringComparison.Ordinal);
        return chinese && !englishTail && !internals ? result(EVisionProbeOutcome.Rejected, message) : result(EVisionProbeOutcome.Unclear, message);
    }
}
