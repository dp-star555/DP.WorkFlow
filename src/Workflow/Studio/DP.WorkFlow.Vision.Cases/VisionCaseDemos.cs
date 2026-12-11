using System.IO;
using DP.WorkFlow.UI;

namespace DP.WorkFlow.Samples.Cases;

/// <summary>“用自己的数据”入口：在新建的流程里放好读取节点。</summary>
/// <param name="Group">分组。</param><param name="Title">名称（也是新流程名）。</param><param name="Description">说明。</param><param name="Populate">放置节点。</param>
public sealed record VisionCaseDemo(string Group, string Title, string Description, Action<WorkflowDesignerSession> Populate);

/// <summary>“用自己的数据”：新建只含读取节点的流程，再从工具箱拖算子进来。</summary>
public static class VisionCaseDemos
{
    /// <summary>用一张图片：放一个“图像采集”（文件模式）。</summary>
    public static VisionCaseDemo Image(string path) => new("自己的数据", "测试 " + Path.GetFileName(path), path, s =>
    {
        var node = Add<AcquireVisionImageNodeModel>(s, "Vision.AcquireFrame");
        node.FilePath = path;
    });

    /// <summary>用一个图片文件夹：每运行一次读下一张，循环。</summary>
    public static VisionCaseDemo ImageFolder(string folder) => new("自己的数据", "测试 " + Path.GetFileName(folder), folder, s =>
    {
        var node = Add<AcquireVisionImageNodeModel>(s, "Vision.AcquireFrame");
        node.SourceMode = EWorkflowVisionImageSource.Folder; node.FolderPath = folder; node.Loop = true;
    });

    /// <summary>用一张高度图（TIFF）。</summary>
    public static VisionCaseDemo HeightMap(string path) => new("自己的数据", "测试 " + Path.GetFileName(path), path, s =>
    {
        var node = Add<ReadVisionHeightMapNodeModel>(s, "Vision3D.ReadHeightMap");
        node.FilePath = path;
    });

    /// <summary>用一个点云文件。</summary>
    public static VisionCaseDemo PointCloud(string path) => new("自己的数据", "测试 " + Path.GetFileName(path), path, s =>
    {
        var node = Add<ReadVisionPointCloudNodeModel>(s, "Vision3D.ReadPointCloud");
        node.FilePath = path;
    });

    /// <summary>空白流程（只有启动节点）。</summary>
    public static VisionCaseDemo Blank() => new("自己的数据", "空白流程", "", _ => { });

    private static T Add<T>(WorkflowDesignerSession session, string type) where T : class, IWorkflowNodeModel
    {
        var node = session.AddNode(type, 280, 80).Node as T ?? throw new InvalidOperationException($"节点 {type} 未注册。");
        session.Connect("Start", WorkflowPorts.Success, node.Id);
        return node;
    }
}
