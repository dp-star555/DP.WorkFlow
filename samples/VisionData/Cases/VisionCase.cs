using System.Collections;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using DP.Vision.Algorithms;
using DP.WorkFlow.UI;

namespace DP.WorkFlow.Samples.Cases;

/// <summary>
/// 一个验证案例：一条可打开、可运行的视觉流程，带自动检查和解析。
/// 数据全部由代码生成；<see cref="Runs"/> 大于 1 时连续运行（例如文件夹模式逐帧读取）。
/// </summary>
public sealed class VisionCase
{
    /// <summary>创建案例。</summary>
    public VisionCase(string id, string group, string title, string summary, string analysis, Action<VisionCaseBuilder> populate,
        IReadOnlyList<VisionCaseCheck> checks, int runs = 1, Func<VisionCaseEnvironment, string?>? unavailable = null)
    {
        Id = id; Group = group; Title = title; Summary = summary; Analysis = analysis; Populate = populate; Checks = checks;
        Runs = Math.Max(1, runs); Unavailable = unavailable;
    }

    /// <summary>稳定编号，例如 2D-03。</summary>
    public string Id { get; }
    /// <summary>分组。</summary>
    public string Group { get; }
    /// <summary>名称。</summary>
    public string Title { get; }
    /// <summary>一句话说明。</summary>
    public string Summary { get; }
    /// <summary>解析：原理、看哪里、调哪些参数、常见问题（纯文本，空行分段）。</summary>
    public string Analysis { get; }
    /// <summary>放置节点。</summary>
    public Action<VisionCaseBuilder> Populate { get; }
    /// <summary>自动检查。</summary>
    public IReadOnlyList<VisionCaseCheck> Checks { get; }
    /// <summary>连续运行次数。</summary>
    public int Runs { get; }
    /// <summary>当前环境不能运行时给出原因（例如缺模型），能运行返回空。</summary>
    public Func<VisionCaseEnvironment, string?>? Unavailable { get; }
    /// <summary>流程名。</summary>
    public string FlowName => Id + " " + Title;
}

/// <summary>运行案例所需的宿主环境：节点目录、处理器目录、算法目录和服务装配。</summary>
public sealed class VisionCaseEnvironment
{
    /// <summary>创建。</summary>
    /// <param name="nodes">节点目录（已注册全部视觉节点）。</param><param name="handlers">处理器目录。</param>
    /// <param name="algorithms">算法目录。</param><param name="createServices">每次批量验证新建一套运行服务（帧仓、算法绑定等），返回服务和释放器。</param>
    /// <param name="dataRoot">案例数据目录。</param>
    public VisionCaseEnvironment(WorkflowNodeCatalog nodes, WorkflowNodeHandlerCatalog handlers, VisionAlgorithmCatalog algorithms,
        Func<(IServiceProvider Services, IDisposable Lifetime)> createServices, string dataRoot)
    {
        Nodes = nodes; Handlers = handlers; Algorithms = algorithms; CreateServices = createServices; DataRoot = dataRoot;
    }

    /// <summary>节点目录。</summary>
    public WorkflowNodeCatalog Nodes { get; }
    /// <summary>处理器目录。</summary>
    public WorkflowNodeHandlerCatalog Handlers { get; }
    /// <summary>算法目录。</summary>
    public VisionAlgorithmCatalog Algorithms { get; }
    /// <summary>运行服务工厂。</summary>
    public Func<(IServiceProvider Services, IDisposable Lifetime)> CreateServices { get; }
    /// <summary>案例数据目录。</summary>
    public string DataRoot { get; }

    /// <summary>算法目录里是否有某个契约的实现。</summary>
    public bool Has<T>() => Algorithms.Implementations.Any(i => i.ContractType == typeof(T));
}

/// <summary>在新流程里放置案例节点：默认从左到右排开并依次连线。</summary>
public sealed class VisionCaseBuilder
{
    private readonly Dictionary<string, string> _keys = new(StringComparer.Ordinal);
    private string _previous = "Start";
    private int _column;
    private int _row;

    /// <summary>创建。</summary>
    public VisionCaseBuilder(WorkflowDesignerSession session, string dataRoot) { Session = session; DataRoot = dataRoot; }

    /// <summary>设计会话。</summary>
    public WorkflowDesignerSession Session { get; }
    /// <summary>案例数据目录。</summary>
    public string DataRoot { get; }
    /// <summary>逻辑名到节点标识。</summary>
    public IReadOnlyDictionary<string, string> Keys => _keys;

    /// <summary>数据文件的完整路径。</summary>
    public string Data(params string[] parts) => Path.Combine(new[] { DataRoot }.Concat(parts).ToArray());

    /// <summary>新起一行（下一个节点仍接在上一个节点后面）。</summary>
    public void NewRow() { _row++; _column = 0; }

    /// <summary>放一个已知模型类型的节点。</summary>
    public T Add<T>(string type, string key, string? title = null) where T : class, IWorkflowNodeModel =>
        Add(type, key, title) as T ?? throw new InvalidOperationException($"节点 {type} 不是 {typeof(T).Name}。");

    /// <summary>放一个节点（插件节点用这个，属性用 <see cref="Set"/> 设置）。</summary>
    public IWorkflowNodeModel Add(string type, string key, string? title = null)
    {
        var node = Session.AddNode(type, 280 + 210 * _column++, 80 + 150 * _row).Node;
        if (title is not null) node.Title = title;
        Session.Connect(_previous, WorkflowPorts.Success, node.Id);
        _previous = node.Id;
        _keys[key] = node.Id;
        return node;
    }

    /// <summary>节点标识。</summary>
    public string Id(string key) => _keys.TryGetValue(key, out var id) ? id : throw new KeyNotFoundException("案例里没有节点 " + key);

    /// <summary>绑定到某节点的输出（或其成员）。</summary>
    public WorkflowInput<T> From<T>(string key, string member = "$") => WorkflowInput<T>.FromBinding(new WorkflowBindingKey(Id(key), member));

    /// <summary>按名称设置属性（插件节点用）。</summary>
    public static void Set(IWorkflowNodeModel node, string name, object? value)
    {
        var property = node.GetType().GetProperty(name, BindingFlags.Public | BindingFlags.Instance)
            ?? throw new InvalidOperationException($"节点 {node.NodeType} 没有属性 {name}。");
        if (value is string text && property.PropertyType.IsEnum) value = Enum.Parse(property.PropertyType, text);
        property.SetValue(node, value);
    }

    /// <summary>按名称把属性设为绑定（插件节点用），属性须是 WorkflowInput&lt;T&gt;。</summary>
    public void Bind(IWorkflowNodeModel node, string name, string key, string member = "$")
    {
        var property = node.GetType().GetProperty(name) ?? throw new InvalidOperationException($"节点 {node.NodeType} 没有属性 {name}。");
        var method = property.PropertyType.GetMethod("FromBinding", BindingFlags.Public | BindingFlags.Static)
            ?? throw new InvalidOperationException($"属性 {name} 不是输入。");
        property.SetValue(node, method.Invoke(null, new object[] { new WorkflowBindingKey(Id(key), member) }));
    }

    /// <summary>矩形 ROI（中心、宽高、角度）。</summary>
    public static WorkflowVisionRoi Rect(string id, double cx, double cy, double width, double height, double angle = 0) =>
        new() { Id = id, Shape = EWorkflowVisionRoiShape.Rectangle, CenterX = cx, CenterY = cy, Width = width, Height = height, Angle = angle };
}

/// <summary>一次运行的输出读取。</summary>
public sealed class VisionCaseRun
{
    private readonly IReadOnlyDictionary<string, string> _keys;
    private readonly IReadOnlyList<WorkflowNodeOutput> _outputs;

    internal VisionCaseRun(int index, IReadOnlyDictionary<string, string> keys, IReadOnlyList<WorkflowNodeOutput> outputs)
    { Index = index; _keys = keys; _outputs = outputs; }

    /// <summary>第几次运行（从 0 数）。</summary>
    public int Index { get; }

    /// <summary>节点输出；节点没有执行时为空。</summary>
    public object? Output(string key) =>
        _keys.TryGetValue(key, out var id) ? _outputs.LastOrDefault(o => o.NodeId == id)?.Value : throw new KeyNotFoundException("案例里没有节点 " + key);

    /// <summary>节点输出成员（点号分隔的属性路径，列表可用 [i]，Count 也可）。</summary>
    public object? Member(string key, string path)
    {
        object? value = Output(key) ?? throw new InvalidOperationException($"节点 {key} 没有输出（没执行或走了失败口）。");
        foreach (var part in path.Split('.'))
        {
            if (value is null) return null;
            var name = part; int? index = null;
            int bracket = part.IndexOf('[');
            if (bracket >= 0) { name = part.Substring(0, bracket); index = int.Parse(part.Substring(bracket + 1).TrimEnd(']'), CultureInfo.InvariantCulture); }
            if (name.Length > 0)
            {
                var property = value.GetType().GetProperty(name, BindingFlags.Public | BindingFlags.Instance | BindingFlags.NonPublic)
                    ?? throw new InvalidOperationException($"{value.GetType().Name} 没有成员 {name}。");
                value = property.GetValue(value);
            }
            if (index is int i) value = value is IList list ? list[i] : ((IEnumerable)value!).Cast<object?>().ElementAt(i);
        }
        return value;
    }

    /// <summary>数值成员。</summary>
    public double Number(string key, string path) => Convert.ToDouble(Member(key, path), CultureInfo.InvariantCulture);
}

/// <summary>检查结果。</summary>
/// <param name="Passed">是否通过。</param><param name="Actual">实际值说明。</param>
public sealed record VisionCaseCheckResult(bool Passed, string Actual);

/// <summary>一条自动检查。</summary>
/// <param name="Description">检查内容（中文，含预期）。</param><param name="Evaluate">求值。</param><param name="Run">只在第几次运行后检查；为空表示每次。</param>
public sealed record VisionCaseCheck(string Description, Func<VisionCaseRun, VisionCaseCheckResult> Evaluate, int? Run = null)
{
    private static string F(double v) => v.ToString("G5", CultureInfo.InvariantCulture);

    /// <summary>数值在范围内。</summary>
    public static VisionCaseCheck Range(string key, string path, double low, double high, string? label = null, int? run = null) =>
        new($"{label ?? key + "." + path} 在 {F(low)} ~ {F(high)}", r => { double v = r.Number(key, path); return new(v >= low && v <= high, F(v)); }, run);

    /// <summary>成员等于期望值（按文本比较）。</summary>
    public static VisionCaseCheck Equal(string key, string path, object expected, string? label = null, int? run = null) =>
        new($"{label ?? key + "." + path} = {expected}", r =>
        {
            var v = r.Member(key, path);
            string text = Convert.ToString(v, CultureInfo.InvariantCulture) ?? "空";
            return new(string.Equals(text, Convert.ToString(expected, CultureInfo.InvariantCulture), StringComparison.Ordinal), text);
        }, run);

    /// <summary>判定通过（读 Passed 成员）。</summary>
    public static VisionCaseCheck Ok(string key, string? label = null, int? run = null) =>
        new($"{label ?? key} 判 OK", r => { var v = r.Member(key, "Passed"); return new(v is true, v is true ? "OK" : "NG：" + Describe(r, key)); }, run);

    /// <summary>判定不通过（演示 NG）。</summary>
    public static VisionCaseCheck Ng(string key, string? label = null, int? run = null) =>
        new($"{label ?? key} 判 NG", r => { var v = r.Member(key, "Passed"); return new(v is false, v is false ? "NG：" + Describe(r, key) : "OK"); }, run);

    /// <summary>节点有输出（执行成功）。</summary>
    public static VisionCaseCheck Produced(string key, string? label = null, int? run = null) =>
        new($"{label ?? key} 有输出", r => { var v = r.Output(key); return new(v is not null, v is null ? "无输出" : Summary(v)); }, run);

    private static string Describe(VisionCaseRun run, string key) =>
        run.Output(key) is { } value ? Summary(value) : "无输出";

    internal static string Summary(object value)
    {
        var summary = value.GetType().GetProperty("Summary")?.GetValue(value) as string;
        return summary ?? Convert.ToString(value, CultureInfo.InvariantCulture) ?? value.GetType().Name;
    }
}

/// <summary>一条检查的结果。</summary>
/// <param name="Description">检查内容。</param><param name="Passed">是否通过。</param><param name="Actual">实际值。</param><param name="Run">第几次运行。</param>
public sealed record VisionCaseCheckOutcome(string Description, bool Passed, string Actual, int Run);

/// <summary>案例验证结果。</summary>
public sealed record VisionCaseResult(VisionCase Case, EVisionCaseVerdict Verdict, IReadOnlyList<VisionCaseCheckOutcome> Checks, TimeSpan Elapsed, string Message);

/// <summary>验证结论。</summary>
public enum EVisionCaseVerdict
{
    /// <summary>全部检查通过。</summary>
    Passed,
    /// <summary>有检查没通过。</summary>
    Failed,
    /// <summary>流程运行出错。</summary>
    Error,
    /// <summary>当前环境不能运行（缺模型等），跳过。</summary>
    Skipped,
}

/// <summary>批量验证：每个案例新建流程、运行并检查；与编辑器里打开的流程互不影响。</summary>
public static class VisionCaseRunner
{
    /// <summary>在新流程里放好案例节点。</summary>
    public static (WorkflowDocument Document, IReadOnlyDictionary<string, string> Keys) Build(VisionCase item, WorkflowNodeCatalog nodes, string dataRoot)
    {
        using var workspace = new WorkflowDocumentWorkspace(nodes);
        var navigator = workspace.New(item.FlowName);
        var builder = new VisionCaseBuilder(navigator.RootSession, dataRoot);
        item.Populate(builder);
        return (navigator.RootSession.Document, builder.Keys);
    }

    /// <summary>运行一个案例。</summary>
    public static async Task<VisionCaseResult> RunAsync(VisionCase item, VisionCaseEnvironment environment, CancellationToken token = default)
    {
        var watch = Stopwatch.StartNew();
        if (item.Unavailable?.Invoke(environment) is { } reason)
            return new(item, EVisionCaseVerdict.Skipped, Array.Empty<VisionCaseCheckOutcome>(), TimeSpan.Zero, reason);
        var outcomes = new List<VisionCaseCheckOutcome>();
        try
        {
            var (document, keys) = Build(item, environment.Nodes, environment.DataRoot);
            var (services, lifetime) = environment.CreateServices();
            using (lifetime)
            using (var host = new WorkflowRuntimeHost(environment.Nodes, environment.Handlers))
            {
                host.Configure(document, new WorkflowContext(services));
                for (int run = 0; run < item.Runs; run++)
                {
                    token.ThrowIfCancellationRequested();
                    var result = await host.RunAsync(token).ConfigureAwait(false);
                    if (!result.Success)
                        return new(item, EVisionCaseVerdict.Error, outcomes, watch.Elapsed, $"第 {run + 1} 次运行失败：{result.Message}");
                    var view = new VisionCaseRun(run, keys, host.Engine!.RunState.NodeOutputs.ToArray());
                    foreach (var check in item.Checks.Where(c => c.Run is null || c.Run == run))
                    {
                        VisionCaseCheckResult evaluated;
                        try { evaluated = check.Evaluate(view); }
                        catch (Exception ex) when (ex is not OperationCanceledException) { evaluated = new(false, "检查出错：" + ex.Message); }
                        outcomes.Add(new(check.Description, evaluated.Passed, evaluated.Actual, run));
                    }
                }
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            return new(item, EVisionCaseVerdict.Error, outcomes, watch.Elapsed, ex.GetType().Name + "：" + ex.Message);
        }
        bool passed = outcomes.All(o => o.Passed);
        return new(item, passed ? EVisionCaseVerdict.Passed : EVisionCaseVerdict.Failed, outcomes, watch.Elapsed,
            passed ? $"{outcomes.Count} 项检查全部通过" : $"{outcomes.Count(o => !o.Passed)} / {outcomes.Count} 项检查未通过");
    }
}
