namespace DP.WorkFlow.Samples.Cases;

/// <summary>案例数据：全部由代码生成到数据目录，版本号变化时重新生成。</summary>
public static partial class VisionCaseData
{
    /// <summary>数据版本。</summary>
    public const string Version = "4";

    /// <summary>生成数据（已是当前版本则跳过）。</summary>
    public static void Ensure(string root)
    {
        var stamp = Path.Combine(root, "version.txt");
        if (File.Exists(stamp) && File.ReadAllText(stamp).Trim() == Version) return;
        Directory.CreateDirectory(root);
        Ensure2D(root);
        WorkflowVision3DDemo.EnsureData(Path.Combine(root, "3d"));
        File.WriteAllText(stamp, Version);
    }
}
