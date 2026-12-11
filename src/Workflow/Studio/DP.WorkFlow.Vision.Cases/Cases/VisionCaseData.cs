using System.IO;
namespace DP.WorkFlow.Samples.Cases;

/// <summary>案例数据：全部由代码生成到数据目录，版本号变化时重新生成。</summary>
public static partial class VisionCaseData
{
    /// <summary>数据版本。</summary>
    public const string Version = "7";

    /// <summary>生成数据（已是当前版本则跳过）。</summary>
    public static void Ensure(string root)
    {
        var stamp = Path.Combine(root, "version.txt");
        if (File.Exists(stamp) && File.ReadAllText(stamp).Trim() == Version) return;
        Directory.CreateDirectory(root);
        Ensure2D(root);
        EnsureModels(root);
        WorkflowVision3DDemo.EnsureData(Path.Combine(root, "3d"));
        Ensure3DApps(root);
        // 8 位灰度编码的深度图（灰度 × 0.01 mm）：底面 1.0 mm，凸台 1.5 mm。
        new VisionCaseCanvas(400, 300, 100).Rect(200, 150, 100, 100, 0, 150).Noise(.4, 200).Save(Path.Combine(root, "3d", "gray-height.pgm"));
        File.WriteAllText(stamp, Version);
    }
}
