using System.IO;
using DP.WorkFlow.UI;

namespace DP.WorkFlow.Samples.TestBench;

/// <summary>一条示例或测试入口：在新建的流程里放好节点。</summary>
/// <param name="Group">分组。</param><param name="Title">名称（也是新流程名）。</param><param name="Description">说明。</param><param name="Populate">放置节点。</param>
public sealed record TestBenchDemo(string Group, string Title, string Description, Action<WorkflowDesignerSession> Populate);

/// <summary>测试台的示例与“用自己的数据”入口。</summary>
internal static class TestBenchDemos
{
    public static IReadOnlyList<TestBenchDemo> Create(string data) => new[]
    {
        new TestBenchDemo("二维", "图像处理与 Blob", "预处理 → 阈值 → 形态学 → Blob → 筛选 → 颜色统计。", WorkflowImageDemo.PopulateProcessing),
        new TestBenchDemo("二维", "模板定位与几何测量", "模板定位建坐标系，在局部坐标里取点、连线、测点线距和线线距。", WorkflowImageDemo.PopulateGeometry),
        new TestBenchDemo("二维", "坐标系随动 ROI", "在几何示例基础上，Blob 的 ROI 挂在模板坐标系上随工件移动。", WorkflowImageDemo.PopulateCoordinates),
        new TestBenchDemo("二维", "条码读取", "读一张条码图（需要条码节点插件）。", WorkflowImageDemo.PopulateBarcode),
        new TestBenchDemo("三维", "高度测量、段差与共面度", "高度图滤波 → 拟合底面 → 参考区与凸台段差（判 0.45~0.55）→ 高度阈值分割 → 4 个焊盘共面度。",
            s => WorkflowVision3DDemo.PopulateHeight(s, data)),
        new TestBenchDemo("三维", "截面轮廓与间隙面差", "横跨缝隙取截面：看“截面曲线”页，间隙约 1.0、面差约 0.2。",
            s => WorkflowVision3DDemo.PopulateGapFlush(s, data)),
        new TestBenchDemo("三维", "模拟三维相机连续采集", "读高度图文件夹，每运行一次读下一帧；第 4 帧凸台超差判 NG。",
            s => WorkflowVision3DDemo.PopulateFolder(s, data)),
        new TestBenchDemo("三维", "点云定位与形状拟合", "点云滤波 → 表面匹配找工件 → 转机器人坐标；聚类 → 拟合球（半径 5）。",
            s => WorkflowVision3DDemo.PopulatePointCloud(s, data)),
        new TestBenchDemo("三维", "手眼标定", "眼在手外 12 组数据（第 7 组故意录错），点云页看各组误差；结果写到示例数据里的 handeye.txt。",
            s => WorkflowVision3DDemo.PopulateHandEye(s, data)),
        new TestBenchDemo("空白", "空白流程", "只有开始节点，从左侧工具箱拖节点进来。", _ => { }),
    };

    /// <summary>用一张图片：放一个“图像采集”（文件模式）。</summary>
    public static TestBenchDemo Image(string path) => new("自己的数据", "测试 " + Path.GetFileName(path), path, s =>
    {
        var node = Add<AcquireVisionImageNodeModel>(s, "Vision.AcquireFrame");
        node.FilePath = path;
    });

    /// <summary>用一个图片文件夹：每运行一次读下一张，循环。</summary>
    public static TestBenchDemo ImageFolder(string folder) => new("自己的数据", "测试 " + Path.GetFileName(folder), folder, s =>
    {
        var node = Add<AcquireVisionImageNodeModel>(s, "Vision.AcquireFrame");
        node.SourceMode = EWorkflowVisionImageSource.Folder; node.FolderPath = folder; node.Loop = true;
    });

    /// <summary>用一张高度图（TIFF）。</summary>
    public static TestBenchDemo HeightMap(string path) => new("自己的数据", "测试 " + Path.GetFileName(path), path, s =>
    {
        var node = Add<ReadVisionHeightMapNodeModel>(s, "Vision3D.ReadHeightMap");
        node.FilePath = path;
    });

    /// <summary>用一个点云文件。</summary>
    public static TestBenchDemo PointCloud(string path) => new("自己的数据", "测试 " + Path.GetFileName(path), path, s =>
    {
        var node = Add<ReadVisionPointCloudNodeModel>(s, "Vision3D.ReadPointCloud");
        node.FilePath = path;
    });

    private static T Add<T>(WorkflowDesignerSession session, string type) where T : class, IWorkflowNodeModel
    {
        var node = session.AddNode(type, 280, 80).Node as T ?? throw new InvalidOperationException($"节点 {type} 未注册。");
        session.Connect("Start", WorkflowPorts.Success, node.Id);
        return node;
    }
}
