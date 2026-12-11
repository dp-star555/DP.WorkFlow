using System.Diagnostics;

namespace DP.WorkFlow.Samples.Cases;

/// <summary>验证方式。</summary>
public enum EVisionCaseMode
{
    /// <summary>按设计：用案例默认的实现运行，逐条核对设计结果。</summary>
    Design,
    /// <summary>换实现：把节点里的算法换成另一个引擎的同类实现（托管 ↔ OpenCV ↔ ONNX，HALCON 除外）再核对一遍。</summary>
    OtherEngines,
    /// <summary>异常参数（深度）：逐个把参数改成 0、负数、极大值、NaN、空、错误路径，把 ROI 移出图像或改成零尺寸，
    /// 每种改法必须正常完成或给出可读的中文错误，不能出现内部异常、超时或崩溃。</summary>
    AbnormalParameters,
}

/// <summary>按选定方式验证一个案例，结果统一成 <see cref="VisionCaseResult"/>，验证平台和自动化测试共用。</summary>
public static class VisionCaseModes
{
    /// <summary>界面上的名称。</summary>
    public static string Name(EVisionCaseMode mode) => mode switch
    {
        EVisionCaseMode.OtherEngines => "换实现",
        EVisionCaseMode.AbnormalParameters => "异常参数（深度）",
        _ => "按设计",
    };

    /// <summary>运行。<paramref name="progress"/> 报告“第几种 / 共几种”。</summary>
    public static Task<VisionCaseResult> RunAsync(VisionCase item, VisionCaseEnvironment environment, EVisionCaseMode mode,
        IProgress<string>? progress = null, CancellationToken token = default) => mode switch
    {
        EVisionCaseMode.OtherEngines => OtherEnginesAsync(item, environment, progress, token),
        EVisionCaseMode.AbnormalParameters => AbnormalAsync(item, environment, progress, token),
        _ => VisionCaseRunner.RunAsync(item, environment, token),
    };

    private static async Task<VisionCaseResult> OtherEnginesAsync(VisionCase item, VisionCaseEnvironment environment, IProgress<string>? progress, CancellationToken token)
    {
        var watch = Stopwatch.StartNew();
        if (item.Unavailable?.Invoke(environment) is { } reason) return new(item, EVisionCaseVerdict.Skipped, Array.Empty<VisionCaseCheckOutcome>(), TimeSpan.Zero, reason);
        var variants = VisionCaseVariant.For(item, environment);
        if (variants.Count == 0)
            return new(item, EVisionCaseVerdict.Skipped, Array.Empty<VisionCaseCheckOutcome>(), watch.Elapsed, "本案例的算法没有其他引擎的同类实现可换。");
        var checks = new List<VisionCaseCheckOutcome>();
        int passed = 0, failed = 0, errors = 0;
        for (int i = 0; i < variants.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            var variant = variants[i];
            progress?.Report($"{i + 1}/{variants.Count}");
            var result = await VisionCaseRunner.RunAsync(item, environment, token, variant).ConfigureAwait(false);
            string what = variant.Name + "（" + string.Join("；", variant.Changes) + "）";
            switch (result.Verdict)
            {
                case EVisionCaseVerdict.Passed: passed++; checks.Add(new(what, true, "全部检查通过", 0)); break;
                case EVisionCaseVerdict.Skipped: checks.Add(new(what, true, "跳过：" + result.Message, 0)); break;
                default:
                    if (result.Verdict == EVisionCaseVerdict.Error) errors++; else failed++;
                    var bad = result.Checks.Where(c => !c.Passed).Select(c => c.Description + " → " + c.Actual).ToList();
                    checks.Add(new(what, false, bad.Count > 0 ? string.Join("；", bad) : result.Message, 0));
                    break;
            }
        }
        var verdict = errors > 0 ? EVisionCaseVerdict.Error : failed > 0 ? EVisionCaseVerdict.Failed : passed > 0 ? EVisionCaseVerdict.Passed : EVisionCaseVerdict.Skipped;
        return new(item, verdict, checks, watch.Elapsed, $"换了 {variants.Count} 种实现：通过 {passed}，未通过 {failed}，出错 {errors}");
    }

    private static async Task<VisionCaseResult> AbnormalAsync(VisionCase item, VisionCaseEnvironment environment, IProgress<string>? progress, CancellationToken token)
    {
        var watch = Stopwatch.StartNew();
        if (item.Unavailable?.Invoke(environment) is { } reason) return new(item, EVisionCaseVerdict.Skipped, Array.Empty<VisionCaseCheckOutcome>(), TimeSpan.Zero, reason);
        if (item.Prepare is { } prepare) await prepare(environment, token).ConfigureAwait(false);
        var mutations = VisionCaseProbe.Mutations(item, environment);
        var checks = new List<VisionCaseCheckOutcome>();
        var shown = new List<VisionCaseCheckOutcome>();
        int completed = 0, rejected = 0;
        for (int i = 0; i < mutations.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            if (i % 5 == 0) progress?.Report($"{i + 1}/{mutations.Count}");
            var result = await VisionCaseProbe.RunAsync(item, mutations[i], environment, token).ConfigureAwait(false);
            if (result.Outcome == EVisionProbeOutcome.Completed) completed++;
            else if (result.Outcome == EVisionProbeOutcome.Rejected) { rejected++; shown.Add(new($"{mutations[i]}（明确拒绝）", true, result.Detail, 0)); }
            else
            {
                string kind = result.Outcome == EVisionProbeOutcome.Problem ? "内部异常/超时" : "错误信息看不懂";
                checks.Add(new($"{mutations[i]}（{kind}）", false, result.Detail, 0));
            }
        }
        int problems = checks.Count;
        // 有问题的排在前面，再列被拒绝的改法和对应提示，便于检查提示是否说清楚了。
        checks.AddRange(shown);
        checks.Insert(0, new($"{mutations.Count} 种异常改法，每种都应正常完成或给出可读的中文错误", problems == 0,
            $"正常完成 {completed}，明确拒绝 {rejected}，有问题 {problems}", 0));
        return new(item, problems == 0 ? EVisionCaseVerdict.Passed : EVisionCaseVerdict.Failed, checks, watch.Elapsed,
            $"{mutations.Count} 种改法：完成 {completed}，拒绝 {rejected}，问题 {problems}");
    }
}
