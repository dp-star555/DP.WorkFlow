using System.IO;

namespace DP.WorkFlow.Samples.Cases;

/// <summary>案例数据目录（图像、深度图、点云、小模型全部由代码生成）：依次尝试候选目录，第一个能写的用作数据目录。</summary>
public static class VisionCaseDataRoot
{
    /// <summary>生成（或校验）案例数据，返回数据目录。</summary>
    /// <param name="problems">写不进某个候选目录时记下原因。</param>
    /// <param name="candidates">候选目录；为空时用程序旁边的 TestBenchData，再退到本机应用数据目录。</param>
    public static string Prepare(ICollection<string> problems, params string[] candidates)
    {
        if (problems is null) throw new ArgumentNullException(nameof(problems));
        if (candidates is null || candidates.Length == 0)
            candidates = new[]
            {
                Path.Combine(AppContext.BaseDirectory, "TestBenchData"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DP.WorkFlow", "VisionTestBench"),
            };
        foreach (var root in candidates)
        {
            try
            {
                VisionCaseData.Ensure(root);
                return root;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                problems.Add($"案例数据无法写到 {root}：{ex.Message}");
            }
        }
        return candidates[0];
    }
}
