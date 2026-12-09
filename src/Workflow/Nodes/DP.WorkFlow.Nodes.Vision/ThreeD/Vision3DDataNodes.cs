using System.ComponentModel;
using DP.Vision;

namespace DP.WorkFlow;

/// <summary>高度图显示配色。</summary>
public enum EWorkflowHeightPalette
{
    /// <summary>蓝（低）→红（高）。</summary>
    [Description("伪彩")] Jet = 0,
    /// <summary>黑（低）→白（高）。</summary>
    [Description("灰度")] Gray = 1
}

/// <summary>产生高度图的节点：共用显示设置（伪彩图只用于显示和画 ROI，不影响测量）。</summary>
public abstract class WorkflowHeightMapProducerNodeModel : WorkflowNodeModel, IWorkflowNodeConfigurationValidator, IWorkflowPointCloudProducerNode
{
    /// <summary>配色。</summary>
    [WorkflowProperty("配色", "显示图的配色；只影响显示，不影响测量。", Category = "显示")]
    public EWorkflowHeightPalette Palette { get; set; }
    /// <summary>自动色阶。</summary>
    [WorkflowProperty("自动色阶", "开启时取有效高度的 0.5%~99.5% 分位作色阶，个别飞点不会把颜色压扁。", Category = "显示")]
    public bool AutoColorRange { get; set; } = true;
    /// <summary>色阶下限。</summary>
    [WorkflowProperty("色阶下限", "不高于它的点显示为最低色。", Category = "显示")]
    [WorkflowPropertyVisibleWhen(nameof(AutoColorRange), "False")]
    public double ColorLow { get; set; }
    /// <summary>色阶上限。</summary>
    [WorkflowProperty("色阶上限", "不低于它的点显示为最高色。", Category = "显示")]
    [WorkflowPropertyVisibleWhen(nameof(AutoColorRange), "False")]
    public double ColorHigh { get; set; } = 10;

    /// <inheritdoc/>
    public virtual IReadOnlyList<string> ValidateConfiguration()
    {
        var errors = new List<string>();
        if (!Polyfill.IsDefined(Palette)) errors.Add("配色无效。");
        if (!AutoColorRange && (!Polyfill.IsFinite(ColorLow) || !Polyfill.IsFinite(ColorHigh) || ColorLow >= ColorHigh)) errors.Add("色阶下限必须小于上限。");
        return errors;
    }

    /// <summary>发布高度图输出：渲染显示图、登记到帧仓，输出被取代后释放显示图。</summary>
    internal NodeExecutionResult Publish(IWorkflowNodeExecutionContext context, VisionHeightMap map, string sourceId, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var range = map.GetHeightRange();
        using var pixels = HeightMapRendering.ToColorImage(map, Palette == EWorkflowHeightPalette.Gray ? EHeightPalette.Gray : EHeightPalette.Jet,
            AutoColorRange ? null : ColorLow, AutoColorRange ? null : ColorHigh);
        using var frame = new ImageFrame(Guid.NewGuid().ToString("N"), pixels, sourceId);
        token.ThrowIfCancellationRequested();
        var display = context.GetRequiredCapability<IWorkflowVisionFrameScope>().Retain(frame);
        var result = new WorkflowHeightMap(map, display, range, range is null ? 0 : map.CountValid());
        return NodeExecutionResult.Continue(output: result, projection: WorkflowVisionFrameScope.Combine(
            WorkflowVisionFrameScope.StageOutputWithFacts(context, display, result), WorkflowVisionFrameScope.StagePointCloudScene(context, Vision3DScenes.FromHeightMap(result, null, ""))));
    }
}

/// <summary>高度图节点的处理器基类：声明帧仓依赖。</summary>
public abstract class WorkflowHeightMapProducerNodeHandler<TNode> : WorkflowSideEffectFreeNodeHandler<TNode> where TNode : WorkflowHeightMapProducerNodeModel
{
    /// <inheritdoc />
    protected override IEnumerable<WorkflowRuntimeCapabilityRequirement> GetRequiredCapabilities(TNode node) =>
        new[] { WorkflowRuntimeCapabilityRequirement.Require<IWorkflowVisionFrameScope>() };
}

/// <summary>
/// 读取高度图：线激光、结构光软件导出的深度图 TIFF（8/16/32 位整型或浮点）。整型文件按“高度 = 原始值×Z比例 + Z偏移”换算；
/// 本库写出的浮点 TIFF 自带横向间距和单位，读取时自动恢复。
/// </summary>
[WorkflowNode("Vision3D.ReadHeightMap", DisplayName = "读取高度图", Category = WorkflowVision3DCategories.Data, OutputType = typeof(WorkflowHeightMap))]
[WorkflowOutputPorts(WorkflowPorts.Success, FailurePort = true)]
public sealed class ReadVisionHeightMapNodeModel : WorkflowHeightMapProducerNodeModel, IWorkflowFileSequenceNode
{
    /// <inheritdoc/>
    public override string NodeType => "Vision3D.ReadHeightMap";
    /// <summary>来源。</summary>
    [WorkflowProperty("来源", "单个文件，或按文件名顺序逐个读取文件夹（离线回放、没有相机时模拟 3D 相机逐帧出图）。", Category = "输入")]
    public EWorkflow3DFileSource SourceMode { get; set; }
    /// <summary>文件夹。</summary>
    [WorkflowProperty("文件夹", "按文件名排序，每执行一次节点读取下一个高度图；清单变化时从头读取。", Category = "输入")]
    [WorkflowPropertyVisibleWhen(nameof(SourceMode), nameof(EWorkflow3DFileSource.Folder))]
    [WorkflowPropertyEditor(WorkflowPropertyEditorKeys.FolderPath, DialogTitle = "选择深度图文件夹")]
    public string FolderPath { get; set; } = string.Empty;
    /// <summary>文件类型。</summary>
    [WorkflowProperty("文件类型", "用分号分隔扩展名。", Category = "输入", Advanced = true)]
    [WorkflowPropertyVisibleWhen(nameof(SourceMode), nameof(EWorkflow3DFileSource.Folder))]
    public string Extensions { get; set; } = ".tif;.tiff";
    /// <summary>循环读取。</summary>
    [WorkflowProperty("循环读取", "开启后末尾回到第一个；关闭时末尾报错。", Category = "输入")]
    [WorkflowPropertyVisibleWhen(nameof(SourceMode), nameof(EWorkflow3DFileSource.Folder))]
    public bool Loop { get; set; }
    /// <summary>每次运行从头读取。</summary>
    [WorkflowProperty("每次运行从头读取", "关闭时同一宿主的多次运行继续读下一个；开启时每次运行从第一个开始。", Category = "输入")]
    [WorkflowPropertyVisibleWhen(nameof(SourceMode), nameof(EWorkflow3DFileSource.Folder))]
    public bool RestartEachRun { get; set; }
    /// <inheritdoc/>
    [Browsable(false), System.Text.Json.Serialization.JsonIgnore]
    public WorkflowFileSequenceSpec? FileSequence => SourceMode == EWorkflow3DFileSource.Folder ? new(FolderPath, Extensions, Loop, RestartEachRun) : null;
    /// <summary>文件路径。</summary>
    [WorkflowProperty("文件路径", "深度图 TIFF（.tif/.tiff）的完整路径。", Category = "输入")]
    [WorkflowPropertyVisibleWhen(nameof(SourceMode), nameof(EWorkflow3DFileSource.File))]
    [WorkflowPropertyEditor(WorkflowPropertyEditorKeys.FilePath, Filter = "深度图|*.tif;*.tiff|所有文件|*.*", DialogTitle = "选择深度图", CheckExists = true)]
    public string FilePath { get; set; } = string.Empty;
    /// <summary>路径绑定。</summary>
    [WorkflowProperty("路径绑定", "可选：绑定上游输出的路径，非空时代替文件路径。", Category = "输入")]
    [WorkflowPropertyVisibleWhen(nameof(SourceMode), nameof(EWorkflow3DFileSource.File))]
    public WorkflowInput<string> PathInput { get; set; } = WorkflowInput<string>.FromLiteral(null);
    /// <summary>Z 比例。</summary>
    [WorkflowProperty("Z比例", "每个原始值单位对应的高度；浮点文件通常为 1，16 位文件按相机手册填写（例如 0.001）。", Category = "换算")]
    public double ZScale { get; set; } = 1;
    /// <summary>Z 偏移。</summary>
    [WorkflowProperty("Z偏移", "原始值 0 对应的高度。", Category = "换算")]
    public double ZOffset { get; set; }
    /// <summary>是否有无效值。</summary>
    [WorkflowProperty("有无效值", "开启时原始值等于“无效值”的点视为无效（无回波、遮挡）；NaN 总是无效。", Category = "换算")]
    public bool HasInvalidValue { get; set; } = true;
    /// <summary>无效值。</summary>
    [WorkflowProperty("无效值", "常见为 0、-9999 或 -1e6。", Category = "换算")]
    [WorkflowPropertyVisibleWhen(nameof(HasInvalidValue), "True")]
    public double InvalidValue { get; set; }
    /// <summary>列间距。</summary>
    [WorkflowProperty("列间距", "X 方向相邻两列的实际距离；文件自带时忽略。", Category = "换算")]
    public double ScaleX { get; set; } = 1;
    /// <summary>行间距。</summary>
    [WorkflowProperty("行间距", "Y 方向相邻两行的实际距离（线激光为编码器步距）；文件自带时忽略。", Category = "换算")]
    public double ScaleY { get; set; } = 1;
    /// <summary>单位。</summary>
    [WorkflowProperty("单位", "高度与间距的单位，例如 mm、um；文件自带时忽略。", Category = "换算")]
    public string Unit { get; set; } = "mm";

    /// <summary>读取设置。</summary>
    public HeightMapReadOptions Options() => new()
    {
        ZScale = ZScale, ZOffset = ZOffset, InvalidValue = HasInvalidValue ? InvalidValue : null,
        ScaleX = ScaleX, ScaleY = ScaleY, Unit = string.IsNullOrWhiteSpace(Unit) ? "mm" : Unit.Trim()
    };

    /// <inheritdoc/>
    public override IReadOnlyList<string> ValidateConfiguration()
    {
        var errors = base.ValidateConfiguration().ToList();
        Vision3DFileSources.Validate(errors, SourceMode, FilePath, PathInput, FolderPath, Extensions);
        if (!Polyfill.IsFinite(ZScale) || ZScale == 0 || !Polyfill.IsFinite(ZOffset)) errors.Add("Z比例必须为非零有限数，Z偏移必须为有限数。");
        if (HasInvalidValue && !Polyfill.IsFinite(InvalidValue)) errors.Add("无效值必须为有限数。");
        if (!(ScaleX > 0) || !(ScaleY > 0) || !Polyfill.IsFinite(ScaleX) || !Polyfill.IsFinite(ScaleY)) errors.Add("列间距和行间距必须为正。");
        return errors;
    }

    internal string ResolvePath(IWorkflowNodeExecutionContext context)
    {
        var bound = PathInput.Source == WorkflowValueSource.Binding ? context.ResolveInput(PathInput) : null;
        var path = string.IsNullOrWhiteSpace(bound) ? FilePath : bound!;
        if (string.IsNullOrWhiteSpace(path)) throw new InvalidOperationException("文件路径为空。");
        return path.Trim();
    }
}

/// <summary>执行读取高度图。</summary>
public sealed class ReadVisionHeightMapNodeHandler : WorkflowHeightMapProducerNodeHandler<ReadVisionHeightMapNodeModel>
{
    /// <inheritdoc />
    protected override IEnumerable<WorkflowRuntimeCapabilityRequirement> GetRequiredCapabilities(ReadVisionHeightMapNodeModel node) =>
        Vision3DFileSources.Requirements(node.SourceMode, base.GetRequiredCapabilities(node));

    /// <inheritdoc/>
    protected override async ValueTask<NodeExecutionResult> ExecuteAsync(ReadVisionHeightMapNodeModel node, IWorkflowNodeExecutionContext context, CancellationToken cancellationToken)
    {
        var options = node.Options();
        var map = await Vision3DFileSources.ReadAsync(context, node.Id, node.SourceMode, () => node.ResolvePath(context), path => HeightMapFile.Read(path, options), cancellationToken).ConfigureAwait(false);
        return node.Publish(context, map, string.Empty, cancellationToken);
    }
}

/// <summary>
/// 深度图转高度图：把 3D 相机经图像采集节点送来的 8/16 位深度图换算成高度（高度 = 灰度×Z比例 + Z偏移）。
/// 行列不变，所以标定、定位等二维结果仍然对应同一像素；拍摄来源沿用输入图像。
/// </summary>
[WorkflowNode("Vision3D.HeightMapFromImage", DisplayName = "深度图转高度图", Category = WorkflowVision3DCategories.Data, OutputType = typeof(WorkflowHeightMap), Icon = "convert")]
[WorkflowOutputPorts(WorkflowPorts.Success, FailurePort = true)]
public sealed class VisionHeightMapFromImageNodeModel : WorkflowHeightMapProducerNodeModel
{
    /// <inheritdoc/>
    public override string NodeType => "Vision3D.HeightMapFromImage";
    /// <summary>输入深度图。</summary>
    [WorkflowProperty("输入图像", "Gray8 或 Gray16 深度图。", Category = "输入")]
    public WorkflowInput<ImageFrame> Frame { get; set; } = WorkflowInput<ImageFrame>.FromLiteral(null);
    /// <summary>Z 比例。</summary>
    [WorkflowProperty("Z比例", "每个灰度单位对应的高度，按相机手册填写（例如 0.001 mm）。", Category = "换算")]
    public double ZScale { get; set; } = .001;
    /// <summary>Z 偏移。</summary>
    [WorkflowProperty("Z偏移", "灰度 0 对应的高度。", Category = "换算")]
    public double ZOffset { get; set; }
    /// <summary>是否有无效值。</summary>
    [WorkflowProperty("有无效值", "开启时灰度等于“无效值”的点视为无效。", Category = "换算")]
    public bool HasInvalidValue { get; set; } = true;
    /// <summary>无效值。</summary>
    [WorkflowProperty("无效值", "常见为 0。", Category = "换算")]
    [WorkflowPropertyVisibleWhen(nameof(HasInvalidValue), "True")]
    public int InvalidValue { get; set; }
    /// <summary>列间距。</summary>
    [WorkflowProperty("列间距", "X 方向相邻两列的实际距离。", Category = "换算")]
    public double ScaleX { get; set; } = 1;
    /// <summary>行间距。</summary>
    [WorkflowProperty("行间距", "Y 方向相邻两行的实际距离。", Category = "换算")]
    public double ScaleY { get; set; } = 1;
    /// <summary>单位。</summary>
    [WorkflowProperty("单位", "高度与间距的单位。", Category = "换算")]
    public string Unit { get; set; } = "mm";

    /// <inheritdoc/>
    public override IReadOnlyList<string> ValidateConfiguration()
    {
        var errors = base.ValidateConfiguration().ToList();
        if (Frame is not { Source: WorkflowValueSource.Binding, Binding: not null, LiteralValue: null }) errors.Add("输入图像必须为绑定。");
        if (!Polyfill.IsFinite(ZScale) || ZScale == 0 || !Polyfill.IsFinite(ZOffset)) errors.Add("Z比例必须为非零有限数，Z偏移必须为有限数。");
        if (HasInvalidValue && (InvalidValue < 0 || InvalidValue > 65535)) errors.Add("无效值必须在0..65535。");
        if (!(ScaleX > 0) || !(ScaleY > 0) || !Polyfill.IsFinite(ScaleX) || !Polyfill.IsFinite(ScaleY)) errors.Add("列间距和行间距必须为正。");
        return errors;
    }
}

/// <summary>执行深度图转高度图。</summary>
public sealed class VisionHeightMapFromImageNodeHandler : WorkflowHeightMapProducerNodeHandler<VisionHeightMapFromImageNodeModel>
{
    /// <inheritdoc/>
    protected override ValueTask<NodeExecutionResult> ExecuteAsync(VisionHeightMapFromImageNodeModel node, IWorkflowNodeExecutionContext context, CancellationToken cancellationToken)
    {
        var frame = context.ResolveInput(node.Frame) ?? throw new InvalidOperationException("输入图像为空。");
        var map = VisionHeightMap.FromImage(frame.Image, node.ZScale, node.ZOffset, node.HasInvalidValue ? node.InvalidValue : null,
            node.ScaleX, node.ScaleY, string.IsNullOrWhiteSpace(node.Unit) ? "mm" : node.Unit.Trim());
        return Polyfill.FromResult(node.Publish(context, map, frame.SourceId, cancellationToken));
    }
}

/// <summary>
/// 点云转高度图：按 XY 网格重采样，同一格取最高点（俯视可见面），没有点的格为无效。
/// 之后可以像二维图像一样画 ROI 做高度测量。
/// </summary>
[WorkflowNode("Vision3D.PointCloudToHeightMap", DisplayName = "点云转高度图", Category = WorkflowVision3DCategories.Data, OutputType = typeof(WorkflowHeightMap), Icon = "convert")]
[WorkflowOutputPorts(WorkflowPorts.Success, FailurePort = true)]
public sealed class VisionPointCloudToHeightMapNodeModel : WorkflowHeightMapProducerNodeModel
{
    /// <inheritdoc/>
    public override string NodeType => "Vision3D.PointCloudToHeightMap";
    /// <summary>输入点云。</summary>
    [WorkflowProperty("输入点云", "读取点云或点云滤波的输出。", Category = "输入")]
    public WorkflowInput<WorkflowPointCloud> Cloud { get; set; } = WorkflowInput<WorkflowPointCloud>.FromLiteral(null);
    /// <summary>X 间距。</summary>
    [WorkflowProperty("列间距", "网格 X 间距，与点云同单位；一般取点间距。太小会出现大量空格。", Category = "重采样")]
    public double ScaleX { get; set; } = .1;
    /// <summary>Y 间距。</summary>
    [WorkflowProperty("行间距", "网格 Y 间距；0 表示与列间距相同。", Category = "重采样")]
    public double ScaleY { get; set; }

    /// <inheritdoc/>
    public override IReadOnlyList<string> ValidateConfiguration()
    {
        var errors = base.ValidateConfiguration().ToList();
        if (Cloud is not { Source: WorkflowValueSource.Binding, Binding: not null, LiteralValue: null }) errors.Add("输入点云必须为绑定。");
        if (!(ScaleX > 0) || !Polyfill.IsFinite(ScaleX) || !(ScaleY >= 0) || !Polyfill.IsFinite(ScaleY)) errors.Add("列间距必须为正，行间距不能为负。");
        return errors;
    }
}

/// <summary>执行点云转高度图。</summary>
public sealed class VisionPointCloudToHeightMapNodeHandler : WorkflowHeightMapProducerNodeHandler<VisionPointCloudToHeightMapNodeModel>
{
    /// <inheritdoc/>
    protected override ValueTask<NodeExecutionResult> ExecuteAsync(VisionPointCloudToHeightMapNodeModel node, IWorkflowNodeExecutionContext context, CancellationToken cancellationToken)
    {
        var cloud = context.ResolveInput(node.Cloud) ?? throw new InvalidOperationException("输入点云为空。");
        var map = VisionHeightMap.FromPointCloud(cloud.Cloud, node.ScaleX, node.ScaleY > 0 ? node.ScaleY : null);
        return Polyfill.FromResult(node.Publish(context, map, cloud.SourceId, cancellationToken));
    }
}

/// <summary>
/// 读取点云：PLY（ascii/二进制）、PCD（ascii/binary/binary_compressed）、XYZ/TXT/CSV/ASC/PTS 文本。
/// 有序 PCD 保留行列结构；文件不记录单位，按这里的“单位”解释。
/// </summary>
[WorkflowNode("Vision3D.ReadPointCloud", DisplayName = "读取点云", Category = WorkflowVision3DCategories.Data, OutputType = typeof(WorkflowPointCloud))]
[WorkflowOutputPorts(WorkflowPorts.Success, FailurePort = true)]
public sealed class ReadVisionPointCloudNodeModel : WorkflowNodeModel, IWorkflowNodeConfigurationValidator, IWorkflowPointCloudProducerNode, IWorkflowFileSequenceNode
{
    /// <inheritdoc/>
    public override string NodeType => "Vision3D.ReadPointCloud";
    /// <summary>来源。</summary>
    [WorkflowProperty("来源", "单个文件，或按文件名顺序逐个读取文件夹（离线回放、没有相机时模拟 3D 相机逐帧出图）。", Category = "输入")]
    public EWorkflow3DFileSource SourceMode { get; set; }
    /// <summary>文件夹。</summary>
    [WorkflowProperty("文件夹", "按文件名排序，每执行一次节点读取下一个点云；清单变化时从头读取。", Category = "输入")]
    [WorkflowPropertyVisibleWhen(nameof(SourceMode), nameof(EWorkflow3DFileSource.Folder))]
    [WorkflowPropertyEditor(WorkflowPropertyEditorKeys.FolderPath, DialogTitle = "选择点云文件夹")]
    public string FolderPath { get; set; } = string.Empty;
    /// <summary>文件类型。</summary>
    [WorkflowProperty("文件类型", "用分号分隔扩展名。", Category = "输入", Advanced = true)]
    [WorkflowPropertyVisibleWhen(nameof(SourceMode), nameof(EWorkflow3DFileSource.Folder))]
    public string Extensions { get; set; } = ".ply;.pcd;.xyz;.txt;.csv;.asc;.pts";
    /// <summary>循环读取。</summary>
    [WorkflowProperty("循环读取", "开启后末尾回到第一个；关闭时末尾报错。", Category = "输入")]
    [WorkflowPropertyVisibleWhen(nameof(SourceMode), nameof(EWorkflow3DFileSource.Folder))]
    public bool Loop { get; set; }
    /// <summary>每次运行从头读取。</summary>
    [WorkflowProperty("每次运行从头读取", "关闭时同一宿主的多次运行继续读下一个；开启时每次运行从第一个开始。", Category = "输入")]
    [WorkflowPropertyVisibleWhen(nameof(SourceMode), nameof(EWorkflow3DFileSource.Folder))]
    public bool RestartEachRun { get; set; }
    /// <inheritdoc/>
    [Browsable(false), System.Text.Json.Serialization.JsonIgnore]
    public WorkflowFileSequenceSpec? FileSequence => SourceMode == EWorkflow3DFileSource.Folder ? new(FolderPath, Extensions, Loop, RestartEachRun) : null;
    /// <summary>文件路径。</summary>
    [WorkflowProperty("文件路径", "点云文件完整路径（.ply/.pcd/.xyz/.txt/.csv/.asc/.pts）。", Category = "输入")]
    [WorkflowPropertyVisibleWhen(nameof(SourceMode), nameof(EWorkflow3DFileSource.File))]
    [WorkflowPropertyEditor(WorkflowPropertyEditorKeys.FilePath, Filter = "点云文件|*.ply;*.pcd;*.xyz;*.txt;*.csv;*.asc;*.pts|所有文件|*.*", DialogTitle = "选择点云文件", CheckExists = true)]
    public string FilePath { get; set; } = string.Empty;
    /// <summary>路径绑定。</summary>
    [WorkflowProperty("路径绑定", "可选：绑定上游输出的路径，非空时代替文件路径。", Category = "输入")]
    [WorkflowPropertyVisibleWhen(nameof(SourceMode), nameof(EWorkflow3DFileSource.File))]
    public WorkflowInput<string> PathInput { get; set; } = WorkflowInput<string>.FromLiteral(null);
    /// <summary>格式。</summary>
    [WorkflowProperty("文件格式", "Auto 按扩展名判断。", Category = "输入", Advanced = true)]
    public EPointCloudFileFormat Format { get; set; }
    /// <summary>单位。</summary>
    [WorkflowProperty("单位", "点坐标的单位，例如 mm。", Category = "输入")]
    public string Unit { get; set; } = "mm";

    /// <inheritdoc/>
    public IReadOnlyList<string> ValidateConfiguration()
    {
        var errors = new List<string>();
        Vision3DFileSources.Validate(errors, SourceMode, FilePath, PathInput, FolderPath, Extensions);
        if (!Polyfill.IsDefined(Format)) errors.Add("文件格式无效。");
        return errors;
    }

    internal string ResolvePath(IWorkflowNodeExecutionContext context)
    {
        var bound = PathInput.Source == WorkflowValueSource.Binding ? context.ResolveInput(PathInput) : null;
        var path = string.IsNullOrWhiteSpace(bound) ? FilePath : bound!;
        if (string.IsNullOrWhiteSpace(path)) throw new InvalidOperationException("文件路径为空。");
        return path.Trim();
    }
}

/// <summary>执行读取点云。</summary>
public sealed class ReadVisionPointCloudNodeHandler : WorkflowSideEffectFreeNodeHandler<ReadVisionPointCloudNodeModel>
{
    /// <inheritdoc/>
    protected override IEnumerable<WorkflowRuntimeCapabilityRequirement> GetRequiredCapabilities(ReadVisionPointCloudNodeModel node) =>
        Vision3DFileSources.Requirements(node.SourceMode, base.GetRequiredCapabilities(node));

    /// <inheritdoc/>
    protected override async ValueTask<NodeExecutionResult> ExecuteAsync(ReadVisionPointCloudNodeModel node, IWorkflowNodeExecutionContext context, CancellationToken cancellationToken)
    {
        string unit = string.IsNullOrWhiteSpace(node.Unit) ? "mm" : node.Unit.Trim();
        var cloud = await Vision3DFileSources.ReadAsync(context, node.Id, node.SourceMode, () => node.ResolvePath(context), path => PointCloudFile.Read(path, node.Format, unit), cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        var result = new WorkflowPointCloud(Guid.NewGuid().ToString("N"), string.Empty, cloud, string.Empty);
        return NodeExecutionResult.Continue(output: result, projection: WorkflowVisionFrameScope.StagePointCloud(context, result));
    }
}

/// <summary>三维文件节点的来源。</summary>
public enum EWorkflow3DFileSource
{
    /// <summary>单个文件（或绑定的路径）。</summary>
    [Description("文件")] File = 0,
    /// <summary>按文件名顺序逐个读取文件夹。</summary>
    [Description("文件夹")] Folder = 1
}

/// <summary>三维文件节点共用的来源校验与读取。</summary>
internal static class Vision3DFileSources
{
    public static void Validate(List<string> errors, EWorkflow3DFileSource mode, string filePath, WorkflowInput<string>? pathInput, string folderPath, string extensions)
    {
        if (!Polyfill.IsDefined(mode)) { errors.Add("来源无效。"); return; }
        if (pathInput is null || pathInput.Source == WorkflowValueSource.Binding && pathInput.Binding is null) errors.Add("路径绑定无效。");
        if (mode == EWorkflow3DFileSource.Folder)
        {
            if (string.IsNullOrWhiteSpace(folderPath)) errors.Add("必须填写文件夹。");
            if (string.IsNullOrWhiteSpace(extensions) || Polyfill.SplitTrimmed(extensions, ';').Length == 0) errors.Add("文件类型不能为空。");
            return;
        }
        bool bound = pathInput is { Source: WorkflowValueSource.Binding, Binding: not null };
        if (!bound && string.IsNullOrWhiteSpace(filePath)) errors.Add("必须填写文件路径或绑定路径。");
    }

    public static IEnumerable<WorkflowRuntimeCapabilityRequirement> Requirements(EWorkflow3DFileSource mode, IEnumerable<WorkflowRuntimeCapabilityRequirement> others) =>
        mode == EWorkflow3DFileSource.Folder ? others.Append(WorkflowRuntimeCapabilityRequirement.Require<IWorkflowVisionFolderSource>()) : others;

    /// <summary>文件模式直接读；文件夹模式经运行级冻结清单取下一个文件，读成功才推进。</summary>
    public static async ValueTask<T> ReadAsync<T>(IWorkflowNodeExecutionContext context, string nodeId, EWorkflow3DFileSource mode, Func<string> path, Func<string, T> read, CancellationToken token)
    {
        if (mode != EWorkflow3DFileSource.Folder) return read(path());
        var source = context.GetRequiredCapability<IWorkflowVisionFolderSource>() as IWorkflowFileSequenceSource
            ?? throw new InvalidOperationException("文件夹来源不支持非图像文件，请使用 WorkflowVisionAcquisitionSession。");
        return await source.NextFileAsync(nodeId, (file, cancellation) => { cancellation.ThrowIfCancellationRequested(); return Task.FromResult(read(file)); }, token).ConfigureAwait(false);
    }
}
