using System.ComponentModel;
using DP.Vision;
using DP.Vision.Algorithms;

namespace DP.WorkFlow;

/// <summary>
/// 频带滤波：高斯低通（平滑）、高通（去背景/去光照不均）或带通（突出某一尺度的纹理和缺陷）。
/// 输出 = (低通结果 − 高通平滑结果)×增益 + 偏置；输出新帧，尺寸与坐标不变。
/// </summary>
[WorkflowNode("Vision.FilterImage", DisplayName = "频带滤波", Category = WorkflowVisionCategories.Processing, OutputType = typeof(ImageFrame))]
[WorkflowOutputPorts(WorkflowPorts.Success, FailurePort = true)]
public sealed class FilterVisionImageNodeModel : AnalyzeVisionFrameNodeModel, IWorkflowVisionAlgorithmNode
{
    /// <summary>实现选择。</summary>
    [Browsable(false)]
    public VisionAlgorithmSelection Algorithm { get; set; } = new() { ImplementationId = "opencv.band-pass" };
    /// <inheritdoc/>
    public IReadOnlyList<WorkflowVisionAlgorithmSlot> GetAlgorithmSlots() => new[] { new WorkflowVisionAlgorithmSlot("algorithm", typeof(IImageBandPassFilter), Algorithm) };
    /// <inheritdoc/>
    public override string NodeType => "Vision.FilterImage";

    /// <summary>低通 σ。</summary>
    [WorkflowProperty("低通σ", "高斯平滑的标准差（像素），去掉比它更细的噪声；0 表示不平滑。0 或 0.3..200。", Category = "滤波")]
    public double LowPassSigma { get; set; }
    /// <summary>高通 σ。</summary>
    [WorkflowProperty("高通σ", "减去以该标准差平滑出的背景，去掉比它更大的亮度起伏；取缺陷尺寸的几倍。0 表示不去背景。0 或 大于低通σ 且 ≤200。", Category = "滤波")]
    public double HighPassSigma { get; set; } = 30;
    /// <summary>增益。</summary>
    [WorkflowProperty("增益", "结果乘以该值，放大微弱缺陷。", Category = "滤波")]
    public double Gain { get; set; } = 1;
    /// <summary>偏置。</summary>
    [WorkflowProperty("偏置", "去背景/带通后常设 128，让比背景亮和暗的都能看见；只平滑时设 0。", Category = "滤波")]
    public double Offset { get; set; } = 128;

    /// <inheritdoc/>
    public override IReadOnlyList<string> ValidateConfiguration()
    {
        var errors = base.ValidateConfiguration().ToList();
        if (!FullImage) errors.Add("频带滤波作用于整图，不接受矩形范围。");
        static bool Valid(double sigma) => sigma == 0 || sigma >= .3 && sigma <= 200;
        if (!Valid(LowPassSigma) || !Valid(HighPassSigma)) errors.Add("σ必须为0或0.3..200。");
        else if (LowPassSigma == 0 && HighPassSigma == 0) errors.Add("低通σ和高通σ不能都为0。");
        else if (HighPassSigma > 0 && HighPassSigma <= LowPassSigma) errors.Add("高通σ必须大于低通σ。");
        if (double.IsNaN(Gain) || double.IsInfinity(Gain) || double.IsNaN(Offset) || double.IsInfinity(Offset)) errors.Add("增益和偏置必须为有限数。");
        return errors;
    }
}

/// <summary>执行频带滤波。</summary>
public sealed class FilterVisionImageNodeHandler : WorkflowSideEffectFreeNodeHandler<FilterVisionImageNodeModel>
{
    /// <inheritdoc />
    protected override IEnumerable<WorkflowRuntimeCapabilityRequirement> GetRequiredCapabilities(FilterVisionImageNodeModel node) =>
        new[] { WorkflowRuntimeCapabilityRequirement.Require<IImageBandPassFilter>(), WorkflowRuntimeCapabilityRequirement.Require<IWorkflowVisionFrameScope>() };

    /// <inheritdoc/>
    protected override ValueTask<NodeExecutionResult> ExecuteAsync(FilterVisionImageNodeModel node, IWorkflowNodeExecutionContext context, CancellationToken cancellationToken)
    {
        var input = context.ResolveInput(node.Frame) ?? throw new InvalidOperationException("输入帧为空。");
        using var pixels = WorkflowVisionAlgorithmInvocation.Invoke(context, node.Algorithm, "opencv.band-pass",
            (IImageBandPassFilter algorithm) => algorithm.Filter(input.Image, node.LowPassSigma, node.HighPassSigma, node.Gain, node.Offset, cancellationToken), cancellationToken)
            ?? throw new InvalidOperationException("频带滤波返回空图像。");
        return Polyfill.FromResult(VisionImageOutput.Publish(context, pixels, input.SourceId, cancellationToken));
    }
}

/// <summary>
/// 平场校正：用白参考（均匀照明下的空场）和可选暗参考（遮光）消除镜头暗角和照明不均。
/// 参考图在第一次执行时读取并制作模型，文件不变时复用；输出新帧，尺寸与坐标不变。
/// </summary>
[WorkflowNode("Vision.FlatFieldCorrect", DisplayName = "平场校正", Category = WorkflowVisionCategories.Processing, OutputType = typeof(ImageFrame))]
[WorkflowOutputPorts(WorkflowPorts.Success, FailurePort = true)]
public sealed class FlatFieldVisionImageNodeModel : AnalyzeVisionFrameNodeModel, IWorkflowVisionAlgorithmNode
{
    /// <summary>校正实现选择。</summary>
    [Browsable(false)]
    public VisionAlgorithmSelection Algorithm { get; set; } = new() { ImplementationId = "opencv.flat-field" };
    /// <summary>参考图解码实现选择。</summary>
    [Browsable(false)]
    public VisionAlgorithmSelection ReaderAlgorithm { get; set; } = new() { ImplementationId = "opencv.image-read" };
    /// <inheritdoc/>
    public IReadOnlyList<WorkflowVisionAlgorithmSlot> GetAlgorithmSlots() => new[]
    {
        new WorkflowVisionAlgorithmSlot("algorithm", typeof(IFlatFieldCorrector), Algorithm),
        new WorkflowVisionAlgorithmSlot("reader", typeof(IImageFileReader), ReaderAlgorithm)
    };
    /// <inheritdoc/>
    public override string NodeType => "Vision.FlatFieldCorrect";

    /// <summary>白参考文件。</summary>
    [WorkflowProperty("白参考图", "同一相机、同一光源下拍的均匀空场（白板/漫反射板），8位灰度，与检测图同尺寸；多张平均后保存效果更好。", Category = "平场")]
    [WorkflowPropertyEditor(WorkflowPropertyEditorKeys.FilePath, CheckExists = true)]
    public string WhiteImagePath { get; set; } = string.Empty;
    /// <summary>暗参考文件。</summary>
    [WorkflowProperty("暗参考图", "可选：镜头盖住或关光源时拍的图，用于扣除暗电流；留空表示不扣除。", Category = "平场")]
    [WorkflowPropertyEditor(WorkflowPropertyEditorKeys.FilePath)]
    public string DarkImagePath { get; set; } = string.Empty;
    /// <summary>目标灰度。</summary>
    [WorkflowProperty("目标灰度", "校正后均匀区域的灰度，1..255；0 表示取白参考（减暗参考后）的平均灰度。", Category = "平场")]
    public double Target { get; set; }
    /// <summary>增益上限。</summary>
    [WorkflowProperty("增益上限", "单个像素的最大放大倍数，1..64，防止暗角或坏点被放大成噪声。", Category = "平场", Advanced = true)]
    public double MaximumGain { get; set; } = 4;

    /// <inheritdoc/>
    public override IReadOnlyList<string> ValidateConfiguration()
    {
        var errors = base.ValidateConfiguration().ToList();
        if (!FullImage) errors.Add("平场校正作用于整图，不接受矩形范围。");
        if (string.IsNullOrWhiteSpace(WhiteImagePath) || !File.Exists(WhiteImagePath)) errors.Add("白参考图为空或文件不存在。");
        if (!string.IsNullOrWhiteSpace(DarkImagePath) && !File.Exists(DarkImagePath)) errors.Add("暗参考图文件不存在。");
        if (double.IsNaN(Target) || Target < 0 || Target > 255) errors.Add("目标灰度必须为0..255。");
        if (double.IsNaN(MaximumGain) || MaximumGain < 1 || MaximumGain > 64) errors.Add("增益上限必须为1..64。");
        return errors;
    }
}

/// <summary>执行平场校正。</summary>
public sealed class FlatFieldVisionImageNodeHandler : WorkflowSideEffectFreeNodeHandler<FlatFieldVisionImageNodeModel>
{
    /// <inheritdoc />
    protected override IEnumerable<WorkflowRuntimeCapabilityRequirement> GetRequiredCapabilities(FlatFieldVisionImageNodeModel node) =>
        new[]
        {
            WorkflowRuntimeCapabilityRequirement.Require<IFlatFieldCorrector>(), WorkflowRuntimeCapabilityRequirement.Require<IImageFileReader>(),
            WorkflowRuntimeCapabilityRequirement.Require<IWorkflowVisionFrameScope>()
        };

    /// <inheritdoc/>
    protected override async ValueTask<NodeExecutionResult> ExecuteAsync(FlatFieldVisionImageNodeModel node, IWorkflowNodeExecutionContext context, CancellationToken cancellationToken)
    {
        var input = context.ResolveInput(node.Frame) ?? throw new InvalidOperationException("输入帧为空。");
        var model = await FlatFieldModelCache.GetAsync(node, (path, token) => WorkflowVisionAlgorithmInvocation.InvokeAsync(context, "reader", node.ReaderAlgorithm, "opencv.image-read",
            (IImageFileReader reader, CancellationToken cancellation) => reader.ReadAsync(path, cancellation), token), cancellationToken).ConfigureAwait(false);
        using var pixels = WorkflowVisionAlgorithmInvocation.Invoke(context, node.Algorithm, "opencv.flat-field",
            (IFlatFieldCorrector algorithm) => algorithm.Correct(input.Image, model, cancellationToken), cancellationToken)
            ?? throw new InvalidOperationException("平场校正返回空图像。");
        return VisionImageOutput.Publish(context, pixels, input.SourceId, cancellationToken);
    }
}

/// <summary>
/// 平场模型缓存：按参考文件路径、修改时间、大小和参数作键，最多保留两个（16MP 的模型约 80 MB）。
/// 文件被替换后自动重新制作；参考图只在制作时读取一次。
/// </summary>
internal static class FlatFieldModelCache
{
    private static readonly object Gate = new();
    private static readonly LinkedList<(string Key, FlatFieldModel Model)> Entries = new();
    private const int Capacity = 2;

    public static async Task<FlatFieldModel> GetAsync(FlatFieldVisionImageNodeModel node, Func<string, CancellationToken, Task<IImageSource>> read, CancellationToken token)
    {
        static string Stamp(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return "-";
            var info = new FileInfo(path);
            if (!info.Exists) throw new FileNotFoundException("平场参考图不存在。", path);
            return FormattableString.Invariant($"{info.FullName}|{info.LastWriteTimeUtc.Ticks}|{info.Length}");
        }
        string key = FormattableString.Invariant($"{Stamp(node.WhiteImagePath)}#{Stamp(node.DarkImagePath)}#{node.Target:R}#{node.MaximumGain:R}");
        lock (Gate)
            for (var entry = Entries.First; entry is not null; entry = entry.Next)
                if (entry.Value.Key == key) { Entries.Remove(entry); Entries.AddFirst(entry); return entry.Value.Model; }
        using var white = await read(node.WhiteImagePath, token).ConfigureAwait(false);
        using var dark = string.IsNullOrWhiteSpace(node.DarkImagePath) ? null : await read(node.DarkImagePath, token).ConfigureAwait(false);
        var model = FlatFieldModel.Create(white, dark, node.Target, node.MaximumGain, token);
        lock (Gate)
        {
            Entries.AddFirst((key, model));
            while (Entries.Count > Capacity) Entries.RemoveLast();
        }
        return model;
    }
}

/// <summary>以新帧为输出的图像节点共用的发布步骤：新 FrameId、进帧仓、登记预览。</summary>
internal static class VisionImageOutput
{
    /// <summary>发布新帧。<paramref name="sourceId"/>：像素几何不变时沿用输入帧的拍摄来源（标定仍适用）；几何改变时传新的来源身份或空。</summary>
    public static NodeExecutionResult Publish(IWorkflowNodeExecutionContext context, IImageSource pixels, string sourceId, CancellationToken token)
    {
        using var frame = new ImageFrame(Guid.NewGuid().ToString("N"), pixels, sourceId);
        token.ThrowIfCancellationRequested();
        var output = context.GetRequiredCapability<IWorkflowVisionFrameScope>().Retain(frame);
        return NodeExecutionResult.Continue(output: output, projection: WorkflowVisionFrameScope.StageOutput(context, output));
    }
}
