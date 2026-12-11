using System.Text;

namespace DP.WorkFlow.Samples.Cases;

/// <summary>验证结果的文字：结论、用时和 Markdown 报告（含每条检查的实际值）。</summary>
public static class VisionCaseReport
{
    /// <summary>结论的中文名。</summary>
    public static string Verdict(EVisionCaseVerdict verdict) => verdict switch
    {
        EVisionCaseVerdict.Passed => "通过", EVisionCaseVerdict.Failed => "未通过", EVisionCaseVerdict.Error => "出错", _ => "跳过",
    };

    /// <summary>用时：1 秒以内写毫秒，否则写秒。</summary>
    public static string Duration(TimeSpan elapsed) => elapsed.TotalMilliseconds < 1000 ? $"{elapsed.TotalMilliseconds:F0} ms" : $"{elapsed.TotalSeconds:F1} s";

    /// <summary>写 Markdown 报告：总表一行一个案例，再逐个列出检查项。</summary>
    /// <param name="environment">运行环境（报告里写算法引擎）。</param>
    /// <param name="results">结果和验证方式。</param>
    public static string Markdown(VisionCaseEnvironment environment, IEnumerable<(VisionCaseResult Result, EVisionCaseMode Mode)> results)
    {
        if (environment is null) throw new ArgumentNullException(nameof(environment));
        var done = results.ToList();
        var text = new StringBuilder();
        text.AppendLine("# 视觉验证报告").AppendLine();
        text.AppendLine($"时间：{DateTime.Now:yyyy-MM-dd HH:mm:ss}；算法：{string.Join("，", environment.Algorithms.Implementations.GroupBy(i => i.Engine).Select(g => $"{g.Key} {g.Count()}"))}").AppendLine();
        text.AppendLine("| 案例 | 验证方式 | 结论 | 用时 | 说明 |").AppendLine("|---|---|---|---|---|");
        foreach (var (result, mode) in done)
            text.AppendLine($"| {result.Case.Id} {result.Case.Title} | {VisionCaseModes.Name(mode)} | {Verdict(result.Verdict)} | {Duration(result.Elapsed)} | {result.Message.Replace("|", "/")} |");
        foreach (var (result, mode) in done.Where(r => r.Result.Checks.Count > 0))
        {
            text.AppendLine().AppendLine($"## {result.Case.Id} {result.Case.Title}").AppendLine();
            foreach (var check in result.Checks)
                text.AppendLine($"- {(check.Passed ? "✓" : "✗")} {(result.Case.Runs > 1 && mode == EVisionCaseMode.Design ? $"[第 {check.Run + 1} 次] " : "")}{check.Description} → {check.Actual}");
        }
        return text.ToString();
    }
}
