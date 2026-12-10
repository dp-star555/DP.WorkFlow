using System.ComponentModel;
using System.Globalization;
using System.Text.Json.Serialization;
using DP.Vision;
using DP.Vision.Algorithms;

namespace DP.WorkFlow;

/// <summary>
/// 深度学习推理节点的公共部分：模型文件、输入尺寸、缩放与通道、归一化和类别名。
/// 模型路径与校验值写在网络实现的初始化配置里（随引擎选择一起准备，换模型即重新加载）；
/// 预处理和后处理由 DP.Vision 中立层统一完成，换引擎（ONNX Runtime、OpenCV DNN、HALCON）结果一致。
/// </summary>
public abstract class DeepVisionNodeModel : AnalyzeVisionFrameNodeModel, IWorkflowVisionAlgorithmNode
{
    /// <summary>网络实现选择。</summary>
    [Browsable(false)]
    public VisionAlgorithmSelection Network { get; set; } = new() { ImplementationId = "onnx.dl-network" };
    /// <inheritdoc/>
    public IReadOnlyList<WorkflowVisionAlgorithmSlot> GetAlgorithmSlots() => new[] { new WorkflowVisionAlgorithmSlot("network", typeof(IDeepNetwork), Network) };

    /// <summary>模型文件（写入网络实现的初始化配置）。</summary>
    [JsonIgnore]
    [WorkflowProperty("模型文件", "ONNX 模型（ONNX Runtime、OpenCV DNN）；HALCON 实现也可用 .hdl。", Category = "模型")]
    [WorkflowPropertyEditor(WorkflowPropertyEditorKeys.FilePath)]
    public string ModelPath { get => Setting("modelPath"); set => SetSetting("modelPath", value); }
    /// <summary>模型 SHA-256（可选）。</summary>
    [JsonIgnore]
    [WorkflowProperty("模型SHA-256", "可选：填了就在加载时校验，防止现场换错模型。", Category = "模型", Advanced = true)]
    public string ModelSha256 { get => Setting("expectedSha256"); set => SetSetting("expectedSha256", value); }
    /// <summary>网络输入宽。</summary>
    [WorkflowProperty("输入宽", "网络输入宽度（像素），按模型填写。", Category = "预处理", Advanced = true)]
    public int InputWidth { get; set; } = 224;
    /// <summary>网络输入高。</summary>
    [WorkflowProperty("输入高", "网络输入高度（像素），按模型填写。", Category = "预处理", Advanced = true)]
    public int InputHeight { get; set; } = 224;
    /// <summary>缩放方式。</summary>
    [WorkflowProperty("缩放方式", "拉伸：直接缩放到输入尺寸；等比填充：保持宽高比，空白填灰（YOLO 系检测/分割模型通常用这个）。", Category = "预处理", Advanced = true)]
    public EDeepResize Resize { get; set; } = EDeepResize.Stretch;
    /// <summary>通道顺序。</summary>
    [WorkflowProperty("通道", "模型训练时的通道顺序；灰度图输入时三通道都取灰度。", Category = "预处理", Advanced = true)]
    public EDeepChannels Channels { get; set; } = EDeepChannels.Rgb;
    /// <summary>像素比例。</summary>
    [WorkflowProperty("像素比例", "先乘这个数：0.003921569（1/255）把像素换到 0..1；模型直接吃 0..255 时填 1。", Category = "预处理", Advanced = true)]
    public double PixelScale { get; set; } = 1.0 / 255;
    /// <summary>均值。</summary>
    [WorkflowProperty("均值", "逗号分隔，每通道一个或全部共用一个（如 0.485,0.456,0.406）；留空为 0。", Category = "预处理", Advanced = true)]
    public string Mean { get; set; } = string.Empty;
    /// <summary>标准差。</summary>
    [WorkflowProperty("标准差", "逗号分隔，每通道一个或全部共用一个（如 0.229,0.224,0.225）；留空为 1。", Category = "预处理", Advanced = true)]
    public string Std { get; set; } = string.Empty;
    /// <summary>类别名。</summary>
    [WorkflowProperty("类别名", "按模型输出顺序，用逗号、分号或换行分隔；缺的类别显示为序号。", Category = "后处理")]
    public string Labels { get; set; } = string.Empty;

    private string Setting(string key) => Network.Settings.TryGetValue(key, out var value) ? value : string.Empty;

    private void SetSetting(string key, string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) Network.Settings.Remove(key);
        else Network.Settings[key] = value!.Trim();
    }

    /// <summary>类别名列表。</summary>
    public IReadOnlyList<string> LabelList() => (Labels ?? string.Empty)
        .Split(new[] { ',', ';', '，', '；', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim()).Where(s => s.Length > 0).ToArray();

    /// <summary>换算成中立预处理参数；参数无效时抛出。</summary>
    public DeepPreprocessing Preprocessing() => new(InputWidth, InputHeight, Resize, Channels, PixelScale, Numbers(Mean), Numbers(Std));

    private static double[] Numbers(string? text) => (text ?? string.Empty)
        .Split(new[] { ',', ';', '，', '；', ' ' }, StringSplitOptions.RemoveEmptyEntries)
        .Select(s => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : double.NaN).ToArray();

    /// <inheritdoc/>
    public override IReadOnlyList<string> ValidateConfiguration()
    {
        var errors = base.ValidateConfiguration().ToList();
        if (Network is null) { errors.Add("网络实现选择不能为空。"); return errors; }
        if (string.IsNullOrWhiteSpace(ModelPath)) errors.Add("模型文件为空。");
        try { _ = Preprocessing(); }
        catch (ArgumentException ex) { errors.Add("预处理参数无效：" + ex.Message); }
        return errors;
    }

    /// <summary>预处理并推理，返回第一个输出张量。</summary>
    internal DeepTensor Infer(IWorkflowNodeExecutionContext context, ImageFrame frame, PixelBounds bounds, out DeepImageMap map, CancellationToken token)
    {
        var input = DeepVision.Prepare(frame, bounds, Preprocessing(), out map, token);
        var outputs = WorkflowVisionAlgorithmInvocation.Invoke(context, "network", Network, "onnx.dl-network",
            (IDeepNetwork network) =>
            {
                try { return network.Run(input, token); }
                catch (Exception error) when (error is not OperationCanceledException and not InvalidOperationException)
                {
                    // 推理引擎的原文多是英文张量维度信息：先说清楚通常的原因，再附原文。
                    throw new InvalidOperationException($"模型推理失败：输入为 {string.Join("×", input.Shape)}（批×通道×高×宽），请检查“输入宽/高”“通道”是否与模型一致。原因：{error.Message}", error);
                }
            }, token);
        if (outputs is null || outputs.Count == 0) throw new InvalidOperationException("网络没有输出。");
        return outputs[0];
    }
}

/// <summary>深度学习分类：矩形范围裁剪送入分类网络，输出最高类别、分数和各类别分数。</summary>
[WorkflowNode("Vision.DeepClassify", DisplayName = "深度学习分类", Category = WorkflowVisionCategories.Recognition, OutputType = typeof(DeepClassificationResult))]
[WorkflowOutputPorts(WorkflowPorts.Success, FailurePort = true)]
public sealed class DeepClassifyVisionNodeModel : DeepVisionNodeModel
{
    /// <inheritdoc/>
    public override string NodeType => "Vision.DeepClassify";
    /// <inheritdoc/>
    public override EWorkflowVisionRange RangeCapability => EWorkflowVisionRange.Region;
    /// <inheritdoc/>
    public override bool SupportsRegionMask => false;

    /// <summary>是否做 softmax。</summary>
    [WorkflowProperty("Softmax", "模型输出是原始分数（logits）时打开；模型已输出概率时关闭。", Category = "后处理")]
    public bool Softmax { get; set; } = true;
    /// <summary>最低分数。</summary>
    [WorkflowProperty("最低分数", "0..1：最高类别低于它记为未完成（low_score），不给类别。", Category = "后处理")]
    public double MinimumScore { get; set; } = .5;

    /// <inheritdoc/>
    public override IReadOnlyList<string> ValidateConfiguration()
    {
        var errors = base.ValidateConfiguration().ToList();
        errors.AddRange(WorkflowVisionCrop.Validate(this));
        if (double.IsNaN(MinimumScore) || MinimumScore < 0 || MinimumScore > 1) errors.Add("最低分数必须为0..1。");
        return errors;
    }
}

/// <summary>执行深度学习分类。</summary>
public sealed class DeepClassifyVisionNodeHandler : WorkflowSideEffectFreeNodeHandler<DeepClassifyVisionNodeModel>
{
    /// <inheritdoc />
    protected override IEnumerable<WorkflowRuntimeCapabilityRequirement> GetRequiredCapabilities(DeepClassifyVisionNodeModel node) =>
        new[] { WorkflowRuntimeCapabilityRequirement.Require<IDeepNetwork>() };

    /// <inheritdoc/>
    protected override ValueTask<NodeExecutionResult> ExecuteAsync(DeepClassifyVisionNodeModel node, IWorkflowNodeExecutionContext context, CancellationToken cancellationToken)
    {
        var frame = context.ResolveInput(node.Frame) ?? throw new InvalidOperationException("输入帧为空。");
        // 网络输入是矩形：原图矩形，或画的矩形 ROI 摆正裁出（可跟随定位）。
        using var crop = WorkflowVisionCrop.Resolve(node, frame, context, EImageInterpolation.Bilinear, cancellationToken);
        var output = node.Infer(context, crop.Frame, crop.Bounds, out _, cancellationToken);
        var result = DeepVision.Classify(frame.FrameId, output, node.LabelList(), node.Softmax, node.MinimumScore, crop.Area);
        return Polyfill.FromResult(NodeExecutionResult.Continue(output: result, projection: WorkflowVisionFrameScope.Stage(context, frame, result)));
    }
}

/// <summary>深度学习目标检测（YOLOv8 输出格式）：矩形范围内检出目标框，坐标已换回原图。</summary>
[WorkflowNode("Vision.DeepDetect", DisplayName = "深度学习检测", Category = WorkflowVisionCategories.Recognition, OutputType = typeof(DeepDetectionResult))]
[WorkflowOutputPorts(WorkflowPorts.Success, FailurePort = true)]
public sealed class DeepDetectVisionNodeModel : DeepVisionNodeModel
{
    /// <summary>创建节点；检测模型默认 640×640 等比填充。</summary>
    public DeepDetectVisionNodeModel() { InputWidth = 640; InputHeight = 640; Resize = EDeepResize.Letterbox; }

    /// <inheritdoc/>
    public override string NodeType => "Vision.DeepDetect";
    /// <inheritdoc/>
    public override EWorkflowVisionRange RangeCapability => EWorkflowVisionRange.Region;
    /// <inheritdoc/>
    public override bool SupportsRegionMask => false;

    /// <summary>置信度。</summary>
    [WorkflowProperty("置信度", "0..1：低于它的框丢弃。", Category = "后处理")]
    public double Confidence { get; set; } = .25;
    /// <summary>NMS 交并比。</summary>
    [WorkflowProperty("重叠抑制IoU", "0..1：同类两个框交并比超过它只留分数高的。", Category = "后处理")]
    public double Iou { get; set; } = .45;
    /// <summary>最多目标数。</summary>
    [WorkflowProperty("最多目标数", "1..1000，按分数保留前 N 个。", Category = "后处理")]
    public int MaximumCount { get; set; } = 100;

    /// <inheritdoc/>
    public override IReadOnlyList<string> ValidateConfiguration()
    {
        var errors = base.ValidateConfiguration().ToList();
        errors.AddRange(WorkflowVisionCrop.Validate(this));
        if (double.IsNaN(Confidence) || Confidence < 0 || Confidence > 1) errors.Add("置信度必须为0..1。");
        if (double.IsNaN(Iou) || Iou <= 0 || Iou > 1) errors.Add("重叠抑制IoU必须在(0,1]。");
        if (MaximumCount < 1 || MaximumCount > 1000) errors.Add("最多目标数必须为1..1000。");
        return errors;
    }
}

/// <summary>执行深度学习检测。</summary>
public sealed class DeepDetectVisionNodeHandler : WorkflowSideEffectFreeNodeHandler<DeepDetectVisionNodeModel>
{
    /// <inheritdoc />
    protected override IEnumerable<WorkflowRuntimeCapabilityRequirement> GetRequiredCapabilities(DeepDetectVisionNodeModel node) =>
        new[] { WorkflowRuntimeCapabilityRequirement.Require<IDeepNetwork>() };

    /// <inheritdoc/>
    protected override ValueTask<NodeExecutionResult> ExecuteAsync(DeepDetectVisionNodeModel node, IWorkflowNodeExecutionContext context, CancellationToken cancellationToken)
    {
        var frame = context.ResolveInput(node.Frame) ?? throw new InvalidOperationException("输入帧为空。");
        using var crop = WorkflowVisionCrop.Resolve(node, frame, context, EImageInterpolation.Bilinear, cancellationToken);
        var output = node.Infer(context, crop.Frame, crop.Bounds, out var map, cancellationToken);
        var result = DeepVision.Detect(frame.FrameId, output, node.LabelList(), map, node.Confidence, node.Iou, node.MaximumCount);
        // 裁图上的框换回原图，框随范围方向旋转。
        if (crop.CropToImage is { } cropToImage) result = DeepVision.MapDetections(result, frame.FrameId, cropToImage);
        return Polyfill.FromResult(NodeExecutionResult.Continue(output: result, projection: WorkflowVisionFrameScope.Stage(context, frame, result)));
    }
}

/// <summary>深度学习语义分割：每个前景类别输出原图坐标的精确区域（范围内、掩码内）。</summary>
[WorkflowNode("Vision.DeepSegment", DisplayName = "深度学习分割", Category = WorkflowVisionCategories.Inspection, OutputType = typeof(DeepSegmentationResult))]
[WorkflowOutputPorts(WorkflowPorts.Success, FailurePort = true)]
public sealed class DeepSegmentVisionNodeModel : DeepVisionNodeModel
{
    /// <inheritdoc/>
    public override string NodeType => "Vision.DeepSegment";
    /// <inheritdoc/>
    public override EWorkflowVisionRange RangeCapability => EWorkflowVisionRange.Region;
}

/// <summary>执行深度学习分割。</summary>
public sealed class DeepSegmentVisionNodeHandler : WorkflowSideEffectFreeNodeHandler<DeepSegmentVisionNodeModel>
{
    /// <inheritdoc />
    protected override IEnumerable<WorkflowRuntimeCapabilityRequirement> GetRequiredCapabilities(DeepSegmentVisionNodeModel node) =>
        new[] { WorkflowRuntimeCapabilityRequirement.Require<IDeepNetwork>() };

    /// <inheritdoc/>
    protected override ValueTask<NodeExecutionResult> ExecuteAsync(DeepSegmentVisionNodeModel node, IWorkflowNodeExecutionContext context, CancellationToken cancellationToken)
    {
        var frame = context.ResolveInput(node.Frame) ?? throw new InvalidOperationException("输入帧为空。");
        var range = node.ResolveRange(frame, context, cancellationToken);
        var output = node.Infer(context, frame, range.Bounds, out var map, cancellationToken);
        var result = DeepVision.Segment(frame.FrameId, output, node.LabelList(), map, range.Region, cancellationToken);
        return Polyfill.FromResult(NodeExecutionResult.Continue(output: result, projection: WorkflowVisionFrameScope.Stage(context, frame, result)));
    }
}
