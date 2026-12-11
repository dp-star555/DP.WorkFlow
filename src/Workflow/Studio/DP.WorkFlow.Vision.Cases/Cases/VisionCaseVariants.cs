using System.IO;
using DP.Vision.Algorithms;

namespace DP.WorkFlow.Samples.Cases;

/// <summary>
/// 案例的“换实现”变体：同一个流程，把节点的算法槽位换成另一个引擎的实现（例如托管 ↔ OpenCV）再跑一遍，
/// 检查项不变。用来发现“默认实现没问题、换一个实现就出错”的情况。HALCON 实现不参与（需要授权和 Windows）。
/// </summary>
/// <param name="Engine">换成的引擎。</param>
/// <param name="Changes">换了哪些槽位（“节点.槽位：原实现 → 新实现”）。</param>
/// <param name="Apply">在建好的流程上替换实现。</param>
public sealed record VisionCaseVariant(string Engine, IReadOnlyList<string> Changes, Action<WorkflowDocument> Apply)
{
    /// <summary>显示名。</summary>
    public string Name => "换成 " + Engine;

    /// <summary>列出案例可以换的引擎；没有可换的槽位时为空。</summary>
    public static IReadOnlyList<VisionCaseVariant> For(VisionCase item, VisionCaseEnvironment environment)
    {
        var (document, _) = VisionCaseRunner.Build(item, environment.Nodes, environment.DataRoot);
        var slots = Slots(document).ToList();
        var engines = slots.SelectMany(s => Alternatives(environment, s.Slot).Select(d => d.Engine)).Distinct(StringComparer.Ordinal).OrderBy(e => e, StringComparer.Ordinal);
        var variants = new List<VisionCaseVariant>();
        foreach (var engine in engines)
        {
            var plan = slots.Select(s => (s.NodeId, s.Slot, Target: Alternatives(environment, s.Slot).FirstOrDefault(d => d.Engine == engine)))
                .Where(p => p.Target is not null).ToList();
            if (plan.Count == 0) continue;
            var changes = plan.Select(p => $"{p.NodeId}.{p.Slot.Name}：{p.Slot.Selection.ImplementationId} → {p.Target!.ImplementationId}").ToList();
            var targets = plan.Select(p => (p.NodeId, SlotName: p.Slot.Name, Target: p.Target!)).ToList();
            variants.Add(new VisionCaseVariant(engine, changes, doc =>
            {
                foreach (var (nodeId, slotName, target) in targets)
                {
                    var slot = Slots(doc).Single(s => s.NodeId == nodeId && s.Slot.Name == slotName).Slot;
                    var selection = slot.Selection;
                    selection.ImplementationId = target.ImplementationId;
                    // 只保留新实现认识的参数（模型路径等通用参数各实现同名）。
                    var known = new HashSet<string>(target.Parameters.Select(p => p.Id), StringComparer.Ordinal) { "modelPath", "expectedSha256", "templatePath" };
                    foreach (var key in selection.Settings.Keys.Where(k => !known.Contains(k)).ToList()) selection.Settings.Remove(key);
                }
            }));
        }
        return variants;
    }

    private static IEnumerable<(string NodeId, WorkflowVisionAlgorithmSlot Slot)> Slots(WorkflowDocument document) =>
        document.Nodes.Select(n => n.Node).OfType<IWorkflowVisionAlgorithmNode>()
            .SelectMany(node => node.GetAlgorithmSlots().Select(slot => (((IWorkflowNodeModel)node).Id, slot)));

    private static IEnumerable<VisionAlgorithmDescriptor> Alternatives(VisionCaseEnvironment environment, WorkflowVisionAlgorithmSlot slot)
    {
        environment.Algorithms.TryGet(slot.Selection.ImplementationId, out var current);
        return environment.Algorithms.Implementations
            .Where(d => d.ContractType == slot.ContractType && d.ImplementationId != slot.Selection.ImplementationId)
            .Where(d => !d.ImplementationId.StartsWith("halcon.", StringComparison.OrdinalIgnoreCase) && !string.Equals(d.Engine, "HALCON", StringComparison.OrdinalIgnoreCase))
            .Where(d => current is null || d.Engine != current.Engine)
            .Where(d => slot.RequiredFeatures is null || slot.RequiredFeatures.All(f => d.Features.Contains(f)))
            .OrderBy(d => d.ImplementationId, StringComparer.Ordinal);
    }
}
