namespace DP.WorkFlow;

/// <summary>表示节点在当前运行中的生命周期状态。</summary>
public enum E_NodeState
{
    /// <summary>尚未执行。</summary>
    Idle,

    /// <summary>正在执行。</summary>
    Running,

    /// <summary>已经成功完成。</summary>
    Completed,

    /// <summary>执行失败。</summary>
    Failed,

    /// <summary>执行被取消。</summary>
    Canceled
}

/// <summary>表示一个节点最近一次执行的不可变运行信息。</summary>
/// <param name="NodeId">画布内节点实例 ID。</param>
/// <param name="State">最近执行实例的生命周期状态。</param>
/// <param name="ExecutionCount">该节点在本轮运行中的执行次数。</param>
/// <param name="ExecutionSequence">最近一次开始执行时的全局节点序号。</param>
/// <param name="StartedAt">最近一次执行开始的 UTC 时间。</param>
/// <param name="CompletedAt">最近一次执行结束的 UTC 时间；运行中为空。</param>
/// <param name="Elapsed">最近一次执行截至快照时刻的耗时。</param>
/// <param name="Message">失败、取消或宿主附加的状态消息。</param>
/// <param name="Passed">最近一次成功执行的输出判定（见 <see cref="WorkflowVerdict"/>）；没有判定或未完成时为空。</param>
public sealed record WorkflowNodeRuntimeInfo(
    string NodeId,
    E_NodeState State,
    int ExecutionCount,
    long ExecutionSequence,
    DateTimeOffset? StartedAt,
    DateTimeOffset? CompletedAt,
    TimeSpan Elapsed,
    string? Message = null,
    bool? Passed = null);

/// <summary>表示当前正在执行或等待调度的路径 Token。</summary>
/// <param name="TokenId">本次运行中唯一的 Token ID。</param>
/// <param name="AncestorTokenIds">从直接父 Token 开始的祖先 Token ID 集合。</param>
/// <param name="ScopeIds">从外到内的并行作用域实例路径。</param>
/// <param name="CurrentNodeId">Token 当前正在执行的节点 ID。</param>
public sealed record WorkflowActiveTokenInfo(
    long TokenId,
    IReadOnlyList<long> AncestorTokenIds,
    IReadOnlyList<long> ScopeIds,
    string? CurrentNodeId);

/// <summary>表示父节点当前或最近一次子流程运行的不可变状态。</summary>
/// <param name="ParentNodeId">拥有该子画布的复合节点 ID。</param>
/// <param name="ParentExecution">触发本次子流程的父节点执行身份。</param>
/// <param name="Snapshot">子引擎最近发布的完整运行快照。</param>
/// <param name="Cycle">循环块当前（或最后）一圈的序号，从 1 开始；普通子流程为 0。</param>
public sealed record WorkflowChildRuntimeInfo(
    string ParentNodeId,
    WorkflowExecutionIdentity ParentExecution,
    WorkflowRuntimeSnapshot Snapshot,
    int Cycle = 0);

/// <summary>表示一次 ParallelAll 派发产生的运行时并行作用域状态。</summary>
/// <param name="RuntimeScopeId">区别循环中多次进入同一并行节点的作用域实例 ID。</param>
/// <param name="ScopeNodeId">静态 ParallelAll 节点 ID。</param>
/// <param name="MergeNodeId">所有分支等待到达的共同汇聚节点 ID。</param>
/// <param name="TotalBranches">本次派发创建的分支总数。</param>
/// <param name="CompletedBranches">已经到达汇聚点的分支数。</param>
/// <param name="IsCompleted">所有分支完成且输出已可向父 Token 暴露时为真；实时集合只保留未完成作用域。</param>
public sealed record WorkflowParallelScopeInfo(
    long RuntimeScopeId,
    string ScopeNodeId,
    string MergeNodeId,
    int TotalBranches,
    int CompletedBranches,
    bool IsCompleted);

/// <summary>
/// 表示某一时刻工作流运行状态的不可变快照。
/// </summary>
/// <param name="RunId">本次运行 ID；尚未启动时为 <see cref="Guid.Empty"/>。</param>
/// <param name="Sequence">同一引擎内单调递增的快照序号。</param>
/// <param name="Timestamp">创建快照的 UTC 时间。</param>
/// <param name="WorkflowName">编译定义中的流程名称。</param>
/// <param name="ExecutionState">快照时刻的引擎状态。</param>
/// <param name="CurrentNodeId">兼容单节点监视器的代表性活动节点 ID。</param>
/// <param name="ActiveNodeIds">并行运行时全部活动节点 ID。</param>
/// <param name="ActiveTokens">按 Token ID 索引的活动执行路径。</param>
/// <param name="TotalElapsed">本轮运行截至快照时刻的总耗时。</param>
/// <param name="Nodes">按节点 ID 索引的最近一次执行状态。</param>
/// <param name="ParallelScopes">按运行时 Scope ID 索引的并行进度；已完成作用域不再保留。</param>
/// <param name="ActiveChildWorkflows">按父节点执行实例键索引的活动子流程快照。</param>
/// <param name="LatestChildWorkflowByParentNode">每个父节点最近一次完成的子流程快照。</param>
/// <param name="ExternalHoldReasons">当前阻止继续调度的外部条件快照。</param>
/// <param name="Message">触发本快照的可选状态消息。</param>
/// <param name="CurrentFault">当前需要关注的最近一次节点故障；完整故障历史只存在于运行事件中。</param>
/// <param name="CurrentRecovery">当前需要关注的最近一次恢复处理进展；完整历史只存在于运行事件中。</param>
/// <remarks>
/// 快照只表达当前可观察状态，不携带随运行时间增长的输出、故障、恢复或 Trace 历史，
/// 因此单次快照的复制量只随静态节点数、当前并行度和当前活动子流程数变化。
/// </remarks>
public sealed record WorkflowRuntimeSnapshot(
    Guid RunId,
    long Sequence,
    DateTimeOffset Timestamp,
    string WorkflowName,
    E_WorkflowExecutionState ExecutionState,
    string? CurrentNodeId,
    IReadOnlyCollection<string> ActiveNodeIds,
    IReadOnlyDictionary<long, WorkflowActiveTokenInfo> ActiveTokens,
    TimeSpan TotalElapsed,
    IReadOnlyDictionary<string, WorkflowNodeRuntimeInfo> Nodes,
    IReadOnlyDictionary<long, WorkflowParallelScopeInfo> ParallelScopes,
    IReadOnlyDictionary<string, WorkflowChildRuntimeInfo> ActiveChildWorkflows,
    IReadOnlyDictionary<string, WorkflowChildRuntimeInfo> LatestChildWorkflowByParentNode,
    IReadOnlyCollection<string> ExternalHoldReasons,
    string? Message = null,
    WorkflowNodeFault? CurrentFault = null,
    WorkflowRecoveryEvent? CurrentRecovery = null)
{
    /// <summary>按“当前活动优先，其次每个父节点最近一次完成”的顺序枚举子流程状态。</summary>
    /// <returns>活动子流程，以及对没有活动子流程的父节点保留的最近一次完成状态。</returns>
    public IEnumerable<WorkflowChildRuntimeInfo> EnumerateChildWorkflows()
    {
        var activeParents = new HashSet<string>(StringComparer.Ordinal);
        foreach (var child in ActiveChildWorkflows.Values.OrderByDescending(info => info.Snapshot.Sequence))
        {
            activeParents.Add(child.ParentNodeId);
            yield return child;
        }
        foreach (var pair in LatestChildWorkflowByParentNode.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            if (!activeParents.Contains(pair.Key))
                yield return pair.Value;
        }
    }
}

/// <summary>表示内存中当前保留的不可变节点 Trace 批次。</summary>
/// <param name="RunId">这些条目所属的运行 ID。</param>
/// <param name="LastSequence">批次最后一条 Trace 的序号；空批次为零。</param>
/// <param name="Entries">按生成顺序排列且受 MaxTraceEntries 限制的条目。</param>
public sealed record WorkflowTraceBatch(
    Guid RunId,
    long LastSequence,
    IReadOnlyList<WorkflowTraceEntry> Entries)
{
    /// <summary>
    /// 读到本批次为止的位置；下次把它传给 <see cref="WorkflowEngine.GetTraceBatch(bool, WorkflowTraceCursor?)"/>，
    /// 只返回此后新产生的条目。
    /// </summary>
    public WorkflowTraceCursor Cursor { get; init; } = WorkflowTraceCursor.Empty;
}

/// <summary>
/// 增量读取轨迹的位置：每个运行（本层运行、每个子运行）已读到的最后序号。只保留读取时仍可见的运行，
/// 循环成千上万圈也不会无限增长。不可变，可在线程间传递。
/// </summary>
public sealed class WorkflowTraceCursor
{
    private readonly IReadOnlyDictionary<Guid, long> _lastSequences;

    private WorkflowTraceCursor(IReadOnlyDictionary<Guid, long> lastSequences) => _lastSequences = lastSequences;

    /// <summary>尚未读取任何条目的位置。</summary>
    public static WorkflowTraceCursor Empty { get; } = new(new Dictionary<Guid, long>());

    /// <summary>指定运行已读到的最后序号；没有读过为 0。</summary>
    /// <param name="runId">运行 ID。</param>
    public long LastSequence(Guid runId) => _lastSequences.TryGetValue(runId, out var sequence) ? sequence : 0;

    /// <summary>条目是否在此位置之后（尚未读过）。</summary>
    /// <param name="entry">轨迹条目。</param>
    public bool IsNew(WorkflowTraceEntry entry)
    {
        Guard.NotNull(entry);
        return entry.Sequence > LastSequence(entry.RunId);
    }

    /// <summary>运行数（测试和诊断用）。</summary>
    public int RunCount => _lastSequences.Count;

    /// <summary>各运行已读到的最后序号；父引擎据此合并子引擎的读取位置。</summary>
    internal IEnumerable<KeyValuePair<Guid, long>> Runs => _lastSequences;

    /// <summary>
    /// 由本次读取可见的各运行及其最后序号建立新位置；本次不可见（已被有界历史丢弃）的运行不再保留。
    /// </summary>
    /// <param name="visible">本次可见的运行及其当前最后序号。</param>
    internal static WorkflowTraceCursor From(IReadOnlyDictionary<Guid, long> visible) =>
        visible.Count == 0 ? Empty : new WorkflowTraceCursor(visible.ToDictionary(pair => pair.Key, pair => pair.Value));
}
