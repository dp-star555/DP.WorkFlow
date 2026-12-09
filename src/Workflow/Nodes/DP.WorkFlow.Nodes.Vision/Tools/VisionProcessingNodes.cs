using DP.Vision;
using DP.Vision.Algorithms;

namespace DP.WorkFlow;

/// <summary>保持尺寸/坐标系的整图显式预处理。</summary>
[WorkflowNode("Vision.PreprocessImage", DisplayName = "图像预处理", Category = WorkflowVisionCategories.Processing, OutputType = typeof(DP.Vision.ImageFrame))]
[WorkflowOutputPorts(WorkflowPorts.Success, FailurePort = true)]
public sealed class PreprocessVisionImageNodeModel : AnalyzeVisionFrameNodeModel, IWorkflowVisionAlgorithmNode
{
    /// <summary>节点专属实现选择；旧配方缺字段时保持原实现。</summary>
    [System.ComponentModel.Browsable(false)]
    public VisionAlgorithmSelection Algorithm { get; set; } = new() { ImplementationId = "opencv.preprocess" };

    /// <inheritdoc/>
    public IReadOnlyList<WorkflowVisionAlgorithmSlot> GetAlgorithmSlots() => new[] { new WorkflowVisionAlgorithmSlot("algorithm", typeof(IImagePreprocessor), Algorithm) };

    /// <inheritdoc/>
    public override string NodeType => "Vision.PreprocessImage";
    /// <summary>显式操作，非灰度转换操作拒绝彩色输入。</summary>
    [WorkflowProperty("预处理操作", "16位灰度图像须选择“16位转8位”并设置增益，不自动归一化；“彩色转灰度”把彩色按亮度转为8位灰度。", Category = "预处理")]
    public EImagePreprocessing Operation { get; set; }
    /// <summary>核边长3..63奇数。</summary>
    [WorkflowProperty("核边长", "3..63奇数，仅滤波使用。", Category = "预处理")]
    public int KernelSize { get; set; } = 3;
    /// <summary>Gaussian sigma，像素。</summary>
    [WorkflowProperty("高斯标准差", "Gaussian sigma，单位像素。", Category = "预处理")]
    public double Sigma { get; set; } = 1;
    /// <summary>固定增益。</summary>
    [WorkflowProperty("像素增益", "固定增益；16位满量程映射8位可设1/257。", Category = "预处理")]
    public double Gain { get; set; } = 1;
    /// <summary>固定偏置。</summary>
    [WorkflowProperty("像素偏置", "增益后添加，饱和到0..255。", Category = "预处理")]
    public double Offset { get; set; }
    internal ImagePreprocessingOptions Options() => new(Operation, KernelSize, Sigma, Gain, Offset);
    /// <inheritdoc/>
    public override IReadOnlyList<string> ValidateConfiguration()
    {
        var errors = base.ValidateConfiguration().ToList();
        if (!FullImage) errors.Add("预处理仅支持整图，不忽略矩形配置。");
        try { _ = Options(); } catch (ArgumentException ex) { errors.Add(ex.Message); }
        return errors;
    }
}

/// <summary>新像素产生新FrameId，输出交给有界帧仓。</summary>
public sealed class PreprocessVisionImageNodeHandler : WorkflowSideEffectFreeNodeHandler<PreprocessVisionImageNodeModel>
{
    /// <inheritdoc />
    protected override IEnumerable<WorkflowRuntimeCapabilityRequirement> GetRequiredCapabilities(PreprocessVisionImageNodeModel node) =>
        new[] { WorkflowRuntimeCapabilityRequirement.Require<IImagePreprocessor>(), WorkflowRuntimeCapabilityRequirement.Require<IWorkflowVisionFrameScope>() };

    /// <inheritdoc/>
    protected override ValueTask<NodeExecutionResult> ExecuteAsync(PreprocessVisionImageNodeModel node, IWorkflowNodeExecutionContext context, CancellationToken cancellationToken)
    {
        var input = context.ResolveInput(node.Frame) ?? throw new InvalidOperationException("输入帧为空。");
        using var pixels = WorkflowVisionAlgorithmInvocation.Invoke(context, node.Algorithm, "opencv.preprocess",
            (IImagePreprocessor algorithm) => algorithm.Process(input.Image, node.Options(), cancellationToken), cancellationToken)
            ?? throw new InvalidOperationException("预处理返回空图像。");
        if (pixels.Info.Width != input.Image.Info.Width || pixels.Info.Height != input.Image.Info.Height || pixels.Info.Layout != EPixelLayout.Gray8)
            throw new InvalidOperationException("预处理返回了错误尺寸或格式。");
        using var frame = new ImageFrame(Guid.NewGuid().ToString("N"), pixels, input.SourceId);
        cancellationToken.ThrowIfCancellationRequested();
        var output = context.GetRequiredCapability<IWorkflowVisionFrameScope>().Retain(frame);
        var projection = WorkflowVisionFrameScope.StageOutput(context, output);
        return Polyfill.FromResult(NodeExecutionResult.Continue(output: output, projection: projection));
    }
}

/// <summary>阈值分割方式。</summary>
public enum EVisionThresholdMode
{
    /// <summary>固定灰度闭区间。</summary>
    [System.ComponentModel.Description("固定区间")]
    Fixed,
    /// <summary>按范围内直方图自动求阈值（Otsu/三角法）。</summary>
    [System.ComponentModel.Description("自动阈值")]
    Auto,
    /// <summary>与局部均值比较（光照不均的表面）。</summary>
    [System.ComponentModel.Description("动态阈值")]
    Dynamic
}

/// <summary>自动阈值取哪一类。</summary>
public enum EVisionAutoThresholdSelect
{
    /// <summary>灰度 ≤ 阈值。</summary>
    [System.ComponentModel.Description("暗类")]
    Dark,
    /// <summary>灰度 &gt; 阈值。</summary>
    [System.ComponentModel.Description("亮类")]
    Light
}

/// <summary>阈值分割产生可绑定精确Region：固定区间、自动阈值或动态阈值。</summary>
[WorkflowNode("Vision.ThresholdRegion", DisplayName = "阈值分割区域", Category = WorkflowVisionCategories.Region, OutputType = typeof(DP.Vision.Algorithms.RegionAnalysisResult))]
[WorkflowOutputPorts(WorkflowPorts.Success, FailurePort = true)]
public sealed class ThresholdVisionRegionNodeModel : AnalyzeVisionFrameNodeModel, IWorkflowVisionAlgorithmNode
{
    /// <summary>节点专属实现选择；旧配方缺字段时保持原实现。</summary>
    [System.ComponentModel.Browsable(false)]
    public VisionAlgorithmSelection Algorithm { get; set; } = new() { ImplementationId = "opencv.region" };
    /// <summary>自动阈值的直方图实现。</summary>
    [System.ComponentModel.Browsable(false)]
    public VisionAlgorithmSelection HistogramAlgorithm { get; set; } = new() { ImplementationId = "opencv.histogram" };
    /// <summary>动态阈值实现。</summary>
    [System.ComponentModel.Browsable(false)]
    public VisionAlgorithmSelection DynamicAlgorithm { get; set; } = new() { ImplementationId = "opencv.dynamic-threshold" };

    /// <inheritdoc/>
    public IReadOnlyList<WorkflowVisionAlgorithmSlot> GetAlgorithmSlots() => Mode switch
    {
        EVisionThresholdMode.Auto => new[]
        {
            new WorkflowVisionAlgorithmSlot("algorithm", typeof(IRegionProcessor), Algorithm),
            new WorkflowVisionAlgorithmSlot("histogram", typeof(IImageHistogramProvider), HistogramAlgorithm)
        },
        EVisionThresholdMode.Dynamic => new[] { new WorkflowVisionAlgorithmSlot("dynamic", typeof(IRegionDynamicThreshold), DynamicAlgorithm) },
        _ => new[] { new WorkflowVisionAlgorithmSlot("algorithm", typeof(IRegionProcessor), Algorithm) }
    };

    /// <inheritdoc/>
    public override string NodeType => "Vision.ThresholdRegion";
    /// <inheritdoc/>
    public override EWorkflowVisionRange RangeCapability => EWorkflowVisionRange.Region;
    /// <summary>分割方式。</summary>
    [WorkflowProperty("分割方式", "固定区间：给定灰度范围；自动阈值：按范围内的直方图求阈值，适合亮度会整体漂移的场景；动态阈值：与周围平均灰度比较，适合光照不均的表面找亮点/暗点。", Category = "分割")]
    public EVisionThresholdMode Mode { get; set; }
    /// <summary>包含的灰度下界。</summary>
    [WorkflowProperty("最小灰度", "分割灰度闭区间下界。", Category = "分割")]
    [WorkflowPropertyVisibleWhen(nameof(Mode), nameof(EVisionThresholdMode.Fixed))]
    public int MinimumGray { get; set; }
    /// <summary>包含的灰度上界。</summary>
    [WorkflowProperty("最大灰度", "分割灰度闭区间上界。", Category = "分割")]
    [WorkflowPropertyVisibleWhen(nameof(Mode), nameof(EVisionThresholdMode.Fixed))]
    public int MaximumGray { get; set; } = 127;
    /// <summary>自动阈值方法。</summary>
    [WorkflowProperty("阈值方法", "最大类间方差：前景、背景两个峰都明显；三角法：大片背景加少量目标。", Category = "分割")]
    [WorkflowPropertyVisibleWhen(nameof(Mode), nameof(EVisionThresholdMode.Auto))]
    public EAutoThresholdMethod AutoMethod { get; set; }
    /// <summary>自动阈值取哪一类。</summary>
    [WorkflowProperty("选取", "暗类：灰度 ≤ 阈值；亮类：灰度 > 阈值。", Category = "分割")]
    [WorkflowPropertyVisibleWhen(nameof(Mode), nameof(EVisionThresholdMode.Auto))]
    public EVisionAutoThresholdSelect AutoSelect { get; set; }
    /// <summary>动态阈值窗口半径。</summary>
    [WorkflowProperty("窗口半径", "像素，1..255，窗口边长 2r+1；应明显大于要找的缺陷。", Category = "分割")]
    [WorkflowPropertyVisibleWhen(nameof(Mode), nameof(EVisionThresholdMode.Dynamic))]
    public int DynamicRadius { get; set; } = 15;
    /// <summary>动态阈值偏差。</summary>
    [WorkflowProperty("偏差", "比周围平均亮/暗至少多少灰度才选取，1..255。", Category = "分割")]
    [WorkflowPropertyVisibleWhen(nameof(Mode), nameof(EVisionThresholdMode.Dynamic))]
    public int DynamicOffset { get; set; } = 20;
    /// <summary>动态阈值选取。</summary>
    [WorkflowProperty("缺陷类型", "亮于背景、暗于背景或两者。", Category = "分割")]
    [WorkflowPropertyVisibleWhen(nameof(Mode), nameof(EVisionThresholdMode.Dynamic))]
    public EDynamicThresholdPolarity DynamicPolarity { get; set; } = EDynamicThresholdPolarity.Dark;
    /// <inheritdoc/>
    public override IReadOnlyList<string> ValidateConfiguration()
    {
        var errors = base.ValidateConfiguration().ToList();
        switch (Mode)
        {
            case EVisionThresholdMode.Fixed:
                if (MinimumGray < 0 || MaximumGray > 255 || MinimumGray > MaximumGray) errors.Add("灰度闭区间必须在0..255。");
                break;
            case EVisionThresholdMode.Auto:
                if (!Enum.IsDefined(typeof(EAutoThresholdMethod), AutoMethod) || !Enum.IsDefined(typeof(EVisionAutoThresholdSelect), AutoSelect)) errors.Add("自动阈值设置无效。");
                break;
            case EVisionThresholdMode.Dynamic:
                if (DynamicRadius < 1 || DynamicRadius > 255) errors.Add("窗口半径必须为1..255。");
                if (DynamicOffset < 1 || DynamicOffset > 255) errors.Add("偏差必须为1..255。");
                break;
            default: errors.Add("分割方式无效。"); break;
        }
        return errors;
    }
}

/// <summary>显式Region分割处理器。</summary>
public sealed class ThresholdVisionRegionNodeHandler : WorkflowSideEffectFreeNodeHandler<ThresholdVisionRegionNodeModel>
{
    /// <inheritdoc />
    protected override IEnumerable<WorkflowRuntimeCapabilityRequirement> GetRequiredCapabilities(ThresholdVisionRegionNodeModel node) => node.Mode switch
    {
        EVisionThresholdMode.Auto => new[] { WorkflowRuntimeCapabilityRequirement.Require<IRegionProcessor>(), WorkflowRuntimeCapabilityRequirement.Require<IImageHistogramProvider>() },
        EVisionThresholdMode.Dynamic => new[] { WorkflowRuntimeCapabilityRequirement.Require<IRegionDynamicThreshold>() },
        _ => new[] { WorkflowRuntimeCapabilityRequirement.Require<IRegionProcessor>() }
    };

    /// <inheritdoc/>
    protected override ValueTask<NodeExecutionResult> ExecuteAsync(ThresholdVisionRegionNodeModel node, IWorkflowNodeExecutionContext context, CancellationToken cancellationToken)
    {
        var frame = context.ResolveInput(node.Frame) ?? throw new InvalidOperationException("输入帧为空。");
        var range = node.ResolveRange(frame, context, cancellationToken); var coordinates = range.Coordinates;
        RegionAnalysisResult result;
        if (node.Mode == EVisionThresholdMode.Dynamic)
            result = WorkflowVisionAlgorithmInvocation.Invoke(context, "dynamic", node.DynamicAlgorithm, "opencv.dynamic-threshold",
                (IRegionDynamicThreshold algorithm) => algorithm.Threshold(frame, range.Bounds, node.DynamicRadius, node.DynamicOffset, node.DynamicPolarity,
                    range.Region, cancellationToken), cancellationToken) ?? throw new InvalidOperationException("动态阈值返回空结果。");
        else
        {
            int minimum = node.MinimumGray, maximum = node.MaximumGray;
            if (node.Mode == EVisionThresholdMode.Auto)
            {
                var histogram = WorkflowVisionAlgorithmInvocation.Invoke(context, "histogram", node.HistogramAlgorithm, "opencv.histogram",
                    (IImageHistogramProvider algorithm) => algorithm.Compute(frame.Image, range.Bounds, range.Region, cancellationToken), cancellationToken)
                    ?? throw new InvalidOperationException("直方图返回空结果。");
                int threshold = histogram.Threshold(node.AutoMethod);
                (minimum, maximum) = node.AutoSelect == EVisionAutoThresholdSelect.Dark ? (0, threshold) : (threshold + 1, 255);
            }
            // 范围内没有像素或亮类为空时阈值区间为空，直接给出空Region。
            result = minimum > maximum || minimum < 0
                ? new RegionAnalysisResult(frame.FrameId, frame.Image.Info.Width, frame.Image.Info.Height, new RegionGeometry(Array.Empty<RegionRun>()))
                : WorkflowVisionAlgorithmInvocation.Invoke(context, node.Algorithm, "opencv.region",
                    (IRegionProcessor algorithm) => algorithm.Threshold(frame, range.Bounds, minimum, maximum, range.Region, cancellationToken), cancellationToken)
                    ?? throw new InvalidOperationException("分割返回空结果。");
        }
        result.ValidateFrame(frame);
        if (coordinates is not null) result = result.InCoordinates(coordinates);
        var projection = WorkflowVisionFrameScope.Stage(context, frame, result);
        return Polyfill.FromResult(NodeExecutionResult.Continue(output: result, projection: projection));
    }
}

/// <summary>已分割Region的形态学；输入帧仅用于身份校验和预览。</summary>
[WorkflowNode("Vision.MorphRegion", DisplayName = "区域形态学", Category = WorkflowVisionCategories.Region, OutputType = typeof(DP.Vision.Algorithms.RegionAnalysisResult))]
[WorkflowOutputPorts(WorkflowPorts.Success, FailurePort = true)]
public sealed class MorphVisionRegionNodeModel : AnalyzeVisionFrameNodeModel, IWorkflowVisionAlgorithmNode
{
    /// <summary>节点专属实现选择；旧配方缺字段时保持原实现。</summary>
    [System.ComponentModel.Browsable(false)]
    public VisionAlgorithmSelection Algorithm { get; set; } = new() { ImplementationId = "opencv.region" };

    /// <inheritdoc/>
    public IReadOnlyList<WorkflowVisionAlgorithmSlot> GetAlgorithmSlots() => new[] { new WorkflowVisionAlgorithmSlot("algorithm", typeof(IRegionProcessor), Algorithm) };

    /// <inheritdoc/>
    public override string NodeType => "Vision.MorphRegion";
    /// <summary>上游Region绑定。</summary>
    [WorkflowProperty("输入区域", "同帧RegionAnalysisResult绑定。", Category = "输入")]
    public WorkflowInput<RegionAnalysisResult> InputRegion { get; set; } = WorkflowInput<RegionAnalysisResult>.FromLiteral(null);
    /// <summary>形态学操作。</summary>
    [WorkflowProperty("形态学操作", "画布外恒为背景；填孔不使用核。", Category = "形态学")]
    public ERegionMorphology Operation { get; set; }
    /// <summary>核形状。</summary>
    [WorkflowProperty("结构元素", "方形、离散椭圆或十字。", Category = "形态学")]
    public ERegionKernel Kernel { get; set; }
    /// <summary>核半径0..31，0恒等；填孔不使用核。</summary>
    [WorkflowProperty("核半径", "0..31，0为恒等；填孔忽略。", Category = "形态学")]
    public int Radius { get; set; } = 1;
    /// <inheritdoc/>
    public override IReadOnlyList<string> ValidateConfiguration()
    {
        var errors = base.ValidateConfiguration().ToList();
        if (InputRegion is null || InputRegion.Source != WorkflowValueSource.Binding || InputRegion.Binding is null || InputRegion.LiteralValue is not null)
            errors.Add("区域输入必须为绑定。");
        if (!FullImage || Radius < 0 || Radius > 31 || !Polyfill.IsDefined(Operation) || !Polyfill.IsDefined(Kernel)) errors.Add("无效形态学参数；操作作用于完整输入Region。");
        return errors;
    }
}

/// <summary>保留FrameId的精确Region处理器。</summary>
public sealed class MorphVisionRegionNodeHandler : WorkflowSideEffectFreeNodeHandler<MorphVisionRegionNodeModel>
{
    /// <inheritdoc />
    protected override IEnumerable<WorkflowRuntimeCapabilityRequirement> GetRequiredCapabilities(MorphVisionRegionNodeModel node) =>
        new[] { WorkflowRuntimeCapabilityRequirement.Require<IRegionProcessor>() };

    /// <inheritdoc/>
    protected override ValueTask<NodeExecutionResult> ExecuteAsync(MorphVisionRegionNodeModel node, IWorkflowNodeExecutionContext context, CancellationToken cancellationToken)
    {
        var frame = context.ResolveInput(node.Frame) ?? throw new InvalidOperationException("输入帧为空。");
        var input = context.ResolveInput(node.InputRegion) ?? throw new InvalidOperationException("输入区域为空。"); input.ValidateFrame(frame);
        var result = WorkflowVisionAlgorithmInvocation.Invoke(context, node.Algorithm, "opencv.region",
            (IRegionProcessor algorithm) => algorithm.Morphology(input, node.Operation, node.Radius, node.Kernel, cancellationToken), cancellationToken)
            ?? throw new InvalidOperationException("形态学返回空结果。");
        result.ValidateFrame(frame);
        if (input.CoordinateSystem is not null) result = result.InCoordinates(input.CoordinateSystem);
        var projection = WorkflowVisionFrameScope.Stage(context, frame, result);
        return Polyfill.FromResult(NodeExecutionResult.Continue(output: result, projection: projection));
    }
}

/// <summary>按明确特征范围筛选连通域，空结果成功。</summary>
[WorkflowNode("Vision.SelectBlobs", DisplayName = "筛选连通域", Category = WorkflowVisionCategories.Inspection, OutputType = typeof(DP.Vision.Algorithms.BlobAnalysisResult), Icon = "blobs")]
[WorkflowOutputPorts(WorkflowPorts.Success, FailurePort = true)]
public sealed class SelectVisionBlobsNodeModel : AnalyzeVisionFrameNodeModel, IWorkflowVisionAlgorithmNode
{
    /// <summary>节点专属实现选择；旧配方缺字段时保持原实现。</summary>
    [System.ComponentModel.Browsable(false)]
    public VisionAlgorithmSelection Algorithm { get; set; } = new() { ImplementationId = "managed.blob-select" };

    /// <inheritdoc/>
    public IReadOnlyList<WorkflowVisionAlgorithmSlot> GetAlgorithmSlots() => new[] { new WorkflowVisionAlgorithmSlot("algorithm", typeof(IBlobSelector), Algorithm) };

    /// <inheritdoc/>
    public override string NodeType => "Vision.SelectBlobs";
    /// <summary>上游Blob事实绑定。</summary>
    [WorkflowProperty("连通域输入", "上游BlobAnalysisResult绑定，必须同帧。", Category = "输入")]
    public WorkflowInput<BlobAnalysisResult> Blobs { get; set; } = WorkflowInput<BlobAnalysisResult>.FromLiteral(null);
    /// <summary>最小面积。</summary>
    [WorkflowProperty("最小面积", "包含的最小像素面积。", Category = "筛选")]
    public long MinimumArea { get; set; } = 1;
    /// <summary>最大面积。</summary>
    [WorkflowProperty("最大面积", "包含的最大像素面积。", Category = "筛选")]
    public long MaximumArea { get; set; } = 16777216;
    /// <summary>最小栅格圆度。</summary>
    [WorkflowProperty("最小栅格圆度", "4π面积/栅格周长²，包含孔洞边界；不是亚像素圆度。", Category = "筛选")]
    public double MinimumCircularity { get; set; }
    /// <summary>最大长短轴比。</summary>
    [WorkflowProperty("最大轴比", "面积矩等效椭圆长短轴比。", Category = "筛选")]
    public double MaximumElongation { get; set; } = 1000000000;
    /// <summary>选中结果的排序依据。</summary>
    [WorkflowProperty("排序依据", "筛选后按此排序，“首个”即排序第一个；质心按输入结果的业务坐标排序，未定位时按原图坐标。", Category = "排序")]
    public EBlobSortKey SortKey { get; set; }
    /// <summary>是否降序。</summary>
    [WorkflowProperty("降序", "开启后从大到小排序，例如面积降序时“首个”为面积最大的连通域。", Category = "排序")]
    public bool Descending { get; set; }
    internal BlobSelectionOptions Options() => new(MinimumArea, MaximumArea, MinimumCircularity, MaximumElongation, SortKey, Descending);
    /// <inheritdoc/>
    public override IReadOnlyList<string> ValidateConfiguration()
    {
        var errors = base.ValidateConfiguration().ToList();
        if (Blobs is null || Blobs.Source != WorkflowValueSource.Binding || Blobs.Binding is null || Blobs.LiteralValue is not null) errors.Add("Blob输入必须为绑定。");
        if (!FullImage) errors.Add("筛选作用于输入事实，不接受忽略的矩形配置。");
        try { _ = Options(); } catch (ArgumentException ex) { errors.Add(ex.Message); }
        return errors;
    }
}

/// <summary>只选择事实，不重新分割或生成产品判定。</summary>
public sealed class SelectVisionBlobsNodeHandler : WorkflowSideEffectFreeNodeHandler<SelectVisionBlobsNodeModel>
{
    /// <inheritdoc />
    protected override IEnumerable<WorkflowRuntimeCapabilityRequirement> GetRequiredCapabilities(SelectVisionBlobsNodeModel node) =>
        new[] { WorkflowRuntimeCapabilityRequirement.Require<IBlobSelector>() };

    /// <inheritdoc/>
    protected override ValueTask<NodeExecutionResult> ExecuteAsync(SelectVisionBlobsNodeModel node, IWorkflowNodeExecutionContext context, CancellationToken cancellationToken)
    {
        var frame = context.ResolveInput(node.Frame) ?? throw new InvalidOperationException("输入帧为空。");
        var input = context.ResolveInput(node.Blobs) ?? throw new InvalidOperationException("输入事实为空。");
        if (input.FrameId != frame.FrameId) throw new InvalidOperationException("Blob与预览帧不一致。");
        var result = WorkflowVisionAlgorithmInvocation.Invoke(context, node.Algorithm, "managed.blob-select",
            (IBlobSelector algorithm) => algorithm.Select(input, node.Options(), cancellationToken), cancellationToken);
        if (input.CoordinateSystem is not null) result = result.InCoordinates(input.CoordinateSystem);
        var projection = WorkflowVisionFrameScope.Stage(context, frame, result);
        return Polyfill.FromResult(NodeExecutionResult.Continue(output: result, projection: projection));
    }
}
