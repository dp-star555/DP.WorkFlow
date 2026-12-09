using System.ComponentModel;
using DP.Vision;
using DP.Vision.Algorithms;

namespace DP.WorkFlow;

/// <summary>
/// 差异模型检测：用良品图建立逐像素的期望灰度和允许偏差，检测图上偏亮、偏暗的区域转成统一缺陷（类别“偏亮”/“偏暗”），
/// 可直接接“缺陷判定”。良品图和检测图必须同样对齐、同尺寸（位置会变的产品先用“图像几何变换”摆正，良品图也取自摆正后的输出）。
/// </summary>
[WorkflowNode("Vision.InspectVariation", DisplayName = "差异模型检测", Category = WorkflowVisionCategories.Inspection, OutputType = typeof(VisionDefectSet), Icon = "blobs")]
[WorkflowOutputPorts(WorkflowPorts.Success, FailurePort = true)]
public sealed class InspectVisionVariationNodeModel : AnalyzeVisionFrameNodeModel, IWorkflowVisionAlgorithmNode
{
    /// <summary>比较实现选择。</summary>
    [Browsable(false)]
    public VisionAlgorithmSelection Algorithm { get; set; } = new() { ImplementationId = "opencv.variation" };
    /// <summary>良品图解码实现选择。</summary>
    [Browsable(false)]
    public VisionAlgorithmSelection ReaderAlgorithm { get; set; } = new() { ImplementationId = "opencv.image-read" };
    /// <inheritdoc/>
    public IReadOnlyList<WorkflowVisionAlgorithmSlot> GetAlgorithmSlots() => new[]
    {
        new WorkflowVisionAlgorithmSlot("algorithm", typeof(IVariationInspector), Algorithm),
        new WorkflowVisionAlgorithmSlot("reader", typeof(IImageFileReader), ReaderAlgorithm)
    };
    /// <inheritdoc/>
    public override string NodeType => "Vision.InspectVariation";
    /// <inheritdoc/>
    public override EWorkflowVisionRange RangeCapability => EWorkflowVisionRange.Region;

    /// <summary>良品图文件夹。</summary>
    [WorkflowProperty("良品图文件夹", "已对齐、与检测图同尺寸的8位灰度良品图。只有1张时按单张金样建模（边缘处容差自动变大），2张及以上按逐像素均值和标准差建模；文件变化后自动重新建模。", Category = "模型")]
    [WorkflowPropertyEditor(WorkflowPropertyEditorKeys.FolderPath)]
    public string TrainingFolder { get; set; } = string.Empty;
    /// <summary>文件类型。</summary>
    [WorkflowProperty("文件类型", "用分号分隔图像扩展名。", Category = "模型", Advanced = true)]
    public string Extensions { get; set; } = ".png;.bmp;.tif;.tiff";
    /// <summary>绝对容差。</summary>
    [WorkflowProperty("绝对容差", "灰度级，0..255：任何像素至少允许偏离这么多，防止平坦区域过敏。", Category = "检测")]
    public double AbsoluteTolerance { get; set; } = 15;
    /// <summary>相对容差。</summary>
    [WorkflowProperty("相对容差", "允许偏差的倍数，0..100：多张良品常取2..4，单张金样常取1..2。实际容差取两者较大值。", Category = "检测")]
    public double RelativeTolerance { get; set; } = 3;
    /// <summary>最小缺陷面积。</summary>
    [WorkflowProperty("最小缺陷面积", "像素，≥1；8连通的偏亮/偏暗块小于它的不算缺陷。", Category = "检测")]
    public int MinimumArea { get; set; } = 10;
    /// <summary>测量对比度。</summary>
    [WorkflowProperty("测量对比度", "测量每个缺陷的平均灰度和与周围背景的对比度，供缺陷判定按对比度分级。", Category = "检测")]
    public bool MeasureContrast { get; set; } = true;

    internal string[] ExtensionList() => (Extensions ?? "").Split(new[] { ';', ',', ' ' }, StringSplitOptions.RemoveEmptyEntries)
        .Select(e => e.StartsWith(".", StringComparison.Ordinal) ? e : "." + e).ToArray();

    /// <inheritdoc/>
    public override IReadOnlyList<string> ValidateConfiguration()
    {
        var errors = base.ValidateConfiguration().ToList();
        if (string.IsNullOrWhiteSpace(TrainingFolder) || !Directory.Exists(TrainingFolder)) errors.Add("良品图文件夹为空或不存在。");
        if (ExtensionList().Length == 0) errors.Add("文件类型不能为空。");
        if (double.IsNaN(AbsoluteTolerance) || AbsoluteTolerance < 0 || AbsoluteTolerance > 255) errors.Add("绝对容差必须为0..255。");
        if (double.IsNaN(RelativeTolerance) || RelativeTolerance < 0 || RelativeTolerance > 100) errors.Add("相对容差必须为0..100。");
        if (MinimumArea < 1) errors.Add("最小缺陷面积必须≥1。");
        return errors;
    }
}

/// <summary>执行差异模型检测。</summary>
public sealed class InspectVisionVariationNodeHandler : WorkflowSideEffectFreeNodeHandler<InspectVisionVariationNodeModel>
{
    /// <inheritdoc />
    protected override IEnumerable<WorkflowRuntimeCapabilityRequirement> GetRequiredCapabilities(InspectVisionVariationNodeModel node) =>
        new[] { WorkflowRuntimeCapabilityRequirement.Require<IVariationInspector>(), WorkflowRuntimeCapabilityRequirement.Require<IImageFileReader>() };

    /// <inheritdoc/>
    protected override async ValueTask<NodeExecutionResult> ExecuteAsync(InspectVisionVariationNodeModel node, IWorkflowNodeExecutionContext context, CancellationToken cancellationToken)
    {
        var frame = context.ResolveInput(node.Frame) ?? throw new InvalidOperationException("输入帧为空。");
        var range = node.ResolveRange(frame, context, cancellationToken);
        var limits = await VariationModelCache.GetAsync(node, (path, token) => WorkflowVisionAlgorithmInvocation.InvokeAsync(context, "reader", node.ReaderAlgorithm, "opencv.image-read",
            (IImageFileReader reader, CancellationToken cancellation) => reader.ReadAsync(path, cancellation), token), cancellationToken).ConfigureAwait(false);
        var comparison = WorkflowVisionAlgorithmInvocation.Invoke(context, node.Algorithm, "opencv.variation",
            (IVariationInspector algorithm) => algorithm.Compare(frame, limits, range.Bounds, range.Region, cancellationToken), cancellationToken)
            ?? throw new InvalidOperationException("差异模型比较返回空结果。");
        if (comparison.FrameId != frame.FrameId) throw new InvalidOperationException("差异模型结果与输入帧身份不一致。");
        var defects = comparison.ToDefects(minimumArea: node.MinimumArea, image: node.MeasureContrast ? frame.Image : null, token: cancellationToken);
        var projection = WorkflowVisionFrameScope.Stage(context, frame, defects);
        return NodeExecutionResult.Continue(output: defects, projection: projection);
    }
}

/// <summary>
/// 差异模型缓存：按良品文件清单（路径、修改时间、大小）和容差作键，最多保留两个；文件增删或替换后自动重新建模。
/// </summary>
internal static class VariationModelCache
{
    private static readonly object Gate = new();
    private static readonly LinkedList<(string Key, VariationLimits Limits)> Entries = new();
    private const int Capacity = 2;

    public static async Task<VariationLimits> GetAsync(InspectVisionVariationNodeModel node, Func<string, CancellationToken, Task<IImageSource>> read, CancellationToken token)
    {
        if (!Directory.Exists(node.TrainingFolder)) throw new DirectoryNotFoundException("良品图文件夹不存在：" + node.TrainingFolder);
        var extensions = node.ExtensionList();
        var files = Directory.EnumerateFiles(node.TrainingFolder)
            .Where(f => extensions.Any(e => f.EndsWith(e, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(f => f, StringComparer.Ordinal).Select(f => new FileInfo(f)).ToArray();
        if (files.Length == 0) throw new InvalidOperationException("良品图文件夹里没有图像。");
        string key = string.Join("|", files.Select(f => FormattableString.Invariant($"{f.FullName}:{f.LastWriteTimeUtc.Ticks}:{f.Length}")))
            + FormattableString.Invariant($"#{node.AbsoluteTolerance:R}#{node.RelativeTolerance:R}");
        lock (Gate)
            for (var entry = Entries.First; entry is not null; entry = entry.Next)
                if (entry.Value.Key == key) { Entries.Remove(entry); Entries.AddFirst(entry); return entry.Value.Limits; }
        var images = new List<IImageSource>();
        try
        {
            foreach (var file in files) images.Add(await read(file.FullName, token).ConfigureAwait(false));
            var model = images.Count == 1 ? VariationModel.FromGolden(images[0], token) : VariationModel.Train(images, token);
            var limits = model.Prepare(node.AbsoluteTolerance, node.RelativeTolerance);
            lock (Gate)
            {
                Entries.AddFirst((key, limits));
                while (Entries.Count > Capacity) Entries.RemoveLast();
            }
            return limits;
        }
        finally { foreach (var image in images) image.Dispose(); }
    }
}
