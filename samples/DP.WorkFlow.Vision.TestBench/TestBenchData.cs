using System.IO;

namespace DP.WorkFlow.Samples.TestBench;

/// <summary>案例数据目录（图像、深度图、点云全部由代码生成）：优先放在程序旁边，不可写时放到本机应用数据目录。</summary>
internal static class TestBenchData
{
    public static string Prepare(ICollection<string> problems)
    {
        var candidates = new[]
        {
            Path.Combine(AppContext.BaseDirectory, "TestBenchData"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DP.WorkFlow", "VisionTestBench"),
        };
        foreach (var root in candidates)
        {
            try
            {
                DP.WorkFlow.Samples.Cases.VisionCaseData.Ensure(root);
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
