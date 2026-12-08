using DP.Vision;
using DP.Vision.Algorithms;
using DP.Vision.UI;
using DP.WorkFlow.UI;

namespace DP.WorkFlow.Vision.UI;

/// <summary>新版帧节点共用页面，不依赖厂商原生视口。</summary>
public sealed class VisionFrameEditorPageProvider(IWorkflowVisionPreviewSource? frames = null, IImageFileReader? reader = null,
    VisionTemplateEditingRuntime? templates = null, WorkflowNodeTrialRunner? runner = null) : IWorkflowNodeEditorPageProvider
{
    /// <summary>两个平台共享的精确Renderer键。</summary>
    public const string RendererKey = "DP.Vision.FrameEditor";
    /// <inheritdoc/>
    public string ExtensionId => RendererKey;
    /// <inheritdoc/>
    public bool CanProvide(WorkflowNodeEditorContext context) => context.Node is AnalyzeVisionFrameNodeModel or AcquireVisionImageNodeModel or WorkflowHeightMapProducerNodeModel;
    /// <inheritdoc/>
    public IEnumerable<WorkflowNodeEditorPageDescriptor> CreatePages(WorkflowNodeEditorContext context)
    {
        if (!CanProvide(context)) yield break;
        var page = new VisionFrameEditorPageModel(context.Node, frames, reader,
            templates, enableTemplateEditing: false, configurationChanged: context.Session.NotifyNodeConfigurationChanged, runner: runner);
        // 参数页或图上编辑改了节点参数：按需实时预览（停顿后自动运行本节点）。
        var session = context.Session;
        EventHandler<WorkflowDesignerChangedEventArgs> changed = (_, e) => { if (e.Kind == WorkflowDesignerChangeKind.Document) page.RequestLivePreview(); };
        session.Changed += changed;
        page.RegisterViewLifetime(() => session.Changed -= changed);
        yield return new WorkflowNodeEditorPageDescriptor("Image", "图像与测量范围",
            WorkflowNodeEditorPageKind.Custom, 450, page, IconKey: "Image", RendererKey: RendererKey, Priority: 100);
        if (context.Node is IWorkflowVisionTemplateNode && context.RequestedPropertyEditor == WorkflowPropertyEditorKeys.VisionTemplateEditor)
            yield return new WorkflowNodeEditorPageDescriptor("Template", "模板制作/选择", WorkflowNodeEditorPageKind.Custom, 460,
                new VisionTemplateAuthoringPageModel(new VisionFrameEditorPageModel(context.Node, frames, reader,
                    templates: templates, templateEditorOnly: true)), IconKey: "Image",
                RendererKey: VisionTemplateAuthoringPageModel.RendererKey, PropertyEditorKey: WorkflowPropertyEditorKeys.VisionTemplateEditor);
    }
}

/// <summary>帧编辑页视图下拉框的一项：稳定编号与显示文字。</summary>
/// <param name="Code">视图编号，传给<see cref="VisionFrameEditorPageModel.Capture"/>。</param>
/// <param name="Text">显示文字。</param>
public sealed record VisionFrameView(int Code, string Text)
{
    /// <inheritdoc/>
    public override string ToString() => Text;
}

/// <summary>共享编辑模型：只改隔离EditingNode；读图/查看预览不隐式修改配置。</summary>
public sealed partial class VisionFrameEditorPageModel : IDisposable, IWorkflowNodeEditorCommitParticipant, IWorkflowNodeEditorPropertyContributor
{
    private readonly IWorkflowNodeModel _node;
    private readonly IWorkflowVisionPreviewSource? _frames;
    private readonly IImageFileReader? _reader;
    private readonly object _gate = new();
    private ImageFrame? _manual;
    private bool _disposed, _loading;
    private long _sequence;
    private string? _lastKey, _resultsKey;
    private (int Width, int Height)? _lastFrameSize;
    private readonly Action? _configurationChanged;
    private double _imagePixelsPerScreenPixel = 1;
    private IReadOnlyList<Visual> _visuals = Array.Empty<Visual>();
    // 显示项的点击说明，按显示项标识查找；没有单独说明的项为结果摘要。
    private IReadOnlyDictionary<string, string> _details = new Dictionary<string, string>();
    private readonly CancellationTokenSource _lifetime = new();
    private readonly List<Action> _releaseViews = new();

    /// <summary>平台视图注册UI线程资源清理；由节点窗口关闭时的页面Dispose触发，不由Tab切换触发。</summary>
    /// <param name="release">幂等释放视图的动作。</param>
    public void RegisterViewLifetime(Action release)
    {
        Guard.NotNull(release);
        if (_disposed) throw new ObjectDisposedException(nameof(VisionFrameEditorPageModel));
        _releaseViews.Add(release);
    }

    /// <summary>创建不触发IO和文档修复的页面。</summary>
    /// <param name="node">隔离编辑副本。</param>
    /// <param name="frames">运行预览源。</param>
    /// <param name="reader">显式预览读图能力，可为空。</param>
    /// <param name="templates">宿主模板制作运行时，可为空。</param>
    /// <param name="enableTemplateEditing">是否创建模板制作草稿。</param>
    /// <param name="templateEditorOnly">是否只编辑模板，保留匹配节点搜索范围。</param>
    /// <param name="configurationChanged">图上编辑修改了节点参数后的通知（例如刷新参数页）。</param>
    /// <param name="runner">“运行本节点”使用的试运行器，可为空。</param>
    public VisionFrameEditorPageModel(IWorkflowNodeModel node, IWorkflowVisionPreviewSource? frames = null, IImageFileReader? reader = null,
        VisionTemplateEditingRuntime? templates = null,
        bool enableTemplateEditing = true, bool templateEditorOnly = false, Action? configurationChanged = null, WorkflowNodeTrialRunner? runner = null)
    {
        IsAuthoringCanvas = templateEditorOnly; _runner = runner;
        TemplateEditingEnabled = enableTemplateEditing; TemplateRuntime = templates;
        _configurationChanged = configurationChanged;
        _node = node ?? throw new ArgumentNullException(nameof(node)); _frames = frames; _reader = reader;
        // 专用图上编辑器由注册表按节点给出，本页面不认识具体节点。
        if (!templateEditorOnly) Caliper = VisionCanvasGizmos.Create(node);
        Editor = new RoiEditor();
        LoadEditorFromNode();
        Editor.DocumentChanged += OnDocumentChanged;
        // 专用部分（测量组、模板制作等）由扩展注册表按页面和节点挂上。
        Extensions = VisionFrameEditorExtensions.Create(this);
    }

    /// <summary>挂在本页面上的专用部分。</summary>
    public IReadOnlyList<VisionFrameEditorExtension> Extensions { get; } = Array.Empty<VisionFrameEditorExtension>();

    /// <summary>取指定类型的专用部分，没有时为空。</summary>
    /// <typeparam name="T">扩展类型。</typeparam>
    public T? Extension<T>() where T : VisionFrameEditorExtension => Extensions.OfType<T>().FirstOrDefault();

    /// <summary>编辑中的节点（隔离副本）。</summary>
    public IWorkflowNodeModel Node => _node;
    /// <summary>页面创建时是否要求挂模板制作草稿。</summary>
    public bool TemplateEditingEnabled { get; }
    /// <summary>宿主的模板制作运行时，可为空。</summary>
    public VisionTemplateEditingRuntime? TemplateRuntime { get; }
    /// <summary>宿主的读图能力，可为空。</summary>
    public IImageFileReader? Reader => _reader;
    /// <summary>当前显示用的本帧坐标系（节点绑定坐标系且已同帧定位时）。</summary>
    public VisionCoordinateSystem? DisplayCoordinates => _displayCoordinates;
    /// <summary>最近一次画面的图像尺寸。</summary>
    public (int Width, int Height)? LastFrameSize => _lastFrameSize;
    /// <summary>“模板图像”视图编号（模板节点的模板图像输入）。</summary>
    public const int TemplateImageView = 2;

    /// <summary>扩展切换图上编辑器（如测量组切换选中的测量项）。</summary>
    /// <param name="gizmo">新的编辑器，可为空。</param>
    public void SetCanvasGizmo(IVisionCanvasGizmo? gizmo) => Caliper = gizmo;

    /// <summary>扩展写状态栏。</summary>
    /// <param name="status">状态文字。</param>
    public void ReportStatus(string status) => Status = status ?? "";

    /// <summary>本节点最近的结果：本窗口“运行”的结果优先，其次是最近一次流程运行。</summary>
    public object? LatestFacts()
    {
        lock (_gate)
        {
            if (_disposed) return null;
            using var preview = _frames?.Capture(_node.Id);
            return _trial is { } trial && trial.BaseSequence == preview?.Sequence ? trial.Facts : preview?.Facts;
        }
    }

    /// <summary>上游输入图像（已保留引用，调用者释放）。</summary>
    public ImageFrame RetainInputFrame()
    {
        using var input = CaptureInput(_node as AnalyzeVisionFrameNodeModel ?? throw new InvalidOperationException("此节点没有图像输入。"));
        return input.Frame.Retain();
    }

    /// <summary>按节点当前配置解析一次搜索：输入图像（或手动读取的图像）、同帧父坐标系、上游掩膜与范围。</summary>
    /// <param name="manual">使用手动读取的图像。</param><param name="missing">没有图像时的错误说明。</param>
    public VisionFrameEditorSearch ResolveSearch(bool manual, string missing)
    {
        var node = _node as AnalyzeVisionFrameNodeModel ?? throw new InvalidOperationException("此节点没有图像输入。");
        ImageFrame frame;
        if (manual)
        {
            lock (_gate) frame = _manual?.Retain() ?? throw new InvalidOperationException(missing);
        }
        else
        {
            using var preview = CaptureInput(node);
            frame = preview.Frame?.Retain() ?? throw new InvalidOperationException(missing);
        }
        try
        {
            var parent = node.Coordinates == null ? null : CaptureCoordinates(node.Coordinates, frame);
            using var mask = node.Mask.Binding is { IsPublicData: false } binding ? _frames?.Capture(binding.NodeId) : null;
            var range = node.ResolvePreviewRange(frame, parent, mask?.Facts as RegionAnalysisResult);
            return new VisionFrameEditorSearch(frame, parent, range);
        }
        catch { frame.Dispose(); throw; }
    }

    /// <inheritdoc/>
    public IEnumerable<WorkflowPropertyEntry> CreateProperties(IWorkflowNodeModel editingNode) =>
        _disposed ? Array.Empty<WorkflowPropertyEntry>() : Extensions.SelectMany(e => e.CreateProperties(editingNode)).ToArray();

    /// <summary>生成该视图画面的专用部分；普通视图为空。</summary>
    /// <param name="view">视图编号。</param>
    public VisionFrameEditorExtension? ViewOwner(int view) => Extensions.FirstOrDefault(e => e.OwnsView(view));

    /// <summary>该视图上编辑的是专用部分的制作区域（全部面积工具，含画笔/橡皮）。</summary>
    /// <param name="view">视图编号。</param>
    public bool MakesRegions(int view) => ViewOwner(view)?.MakesRegions(view) == true;

    /// <summary>专用部分在该视图上的ROI编辑器。</summary>
    /// <param name="view">视图编号。</param>
    public RoiEditor? ExtensionEditor(int view) => ViewOwner(view)?.CanvasEditor(view);

    /// <summary>专用部分在该视图上的状态文字；为空表示用页面状态。</summary>
    /// <param name="view">视图编号。</param>
    public string? ExtensionStatus(int view) => ViewOwner(view)?.StatusFor(view);

    /// <summary>是否需要挂上图上拖动处理（有编辑器，或扩展会切换编辑器）。</summary>
    public bool EditsOnCanvas => Caliper is not null || Extensions.Any(e => e.EditsOnCanvas);

    // 按节点当前配置装入ROI编辑器：绑定坐标系时等待同帧定位后再显示局部ROI，不在原图上误画局部数值。
    private void LoadEditorFromNode()
    {
        if (_node is AnalyzeVisionFrameNodeModel { Coordinates: not null }) return;
        if (_node is AnalyzeVisionFrameNodeModel { Regions.Count: > 0 } regionNode)
            Editor.Load(new RoiDocument(regionNode.Regions.Select(r => EditableRoi(regionNode, r, r.ToGeometry()))));
        else if (_node is AnalyzeVisionFrameNodeModel { FullImage: false } analysis && analysis.Width > 0 && analysis.Height > 0)
            Editor.Load(new RoiDocument(new[] { new RoiDefinition("bounds",
                new RectangleGeometry(new PointD(analysis.X + analysis.Width / 2d, analysis.Y + analysis.Height / 2d), analysis.Width, analysis.Height), ERoiConstraint.AxisAligned) }));
    }

    /// <summary>节点ROI转为编辑定义；声明保持正圆的节点（如找圆的期望圆）拖动时不会变成椭圆。</summary>
    private static RoiDefinition EditableRoi(AnalyzeVisionFrameNodeModel node, WorkflowVisionRoi roi, Geometry shape)
    {
        var purpose = roi.Exclude ? ERoiPurpose.Exclude : ERoiPurpose.Include;
        return node.KeepsCircularRegions && shape is EllipseGeometry e && Math.Abs(e.RadiusX - e.RadiusY) <= 1e-6 * Math.Max(e.RadiusX, e.RadiusY)
            ? new RoiDefinition(roi.Id, shape, purpose, roi.Enabled, ERoiConstraint.Circle)
            : new RoiDefinition(roi.Id, shape, purpose, roi.Enabled);
    }

    /// <summary>
    /// 可编辑的ROI、卡尺、找线/找圆搜索范围只在输入图像（及模板测试图像）上显示和拖动；结果图像只显示运行结果。
    /// </summary>
    /// <param name="view">视图编号。</param>
    public static bool ShowsEditableOverlays(int view) => view is 0 or 3;

    /// <summary>打开窗口时的默认视图：已运行出结果时进入结果图像；还没有结果且可编辑范围的节点进入输入图像。</summary>
    public int DefaultView
    {
        get
        {
            bool hasResult;
            lock (_gate)
            {
                using var current = _disposed ? null : _frames?.Capture(_node.Id);
                hasResult = current?.Facts is not null;
            }
            return Extensions.Select(e => e.DefaultView).FirstOrDefault(v => v is not null)
                ?? DefaultViewFor(IsAuthoringCanvas, CanEdit || Caliper is not null, hasResult);
        }
    }

    /// <summary>默认视图规则：模板制作 4；有结果 1；无结果但可编辑 0；其它 1。</summary>
    /// <param name="templateEditor">是否独立模板编辑。</param>
    /// <param name="editable">是否有可编辑的ROI或卡尺。</param>
    /// <param name="hasResult">节点是否已有运行结果。</param>
    public static int DefaultViewFor(bool templateEditor, bool editable, bool hasResult)
        => templateEditor ? 4 : hasResult || !editable ? 1 : 0;

    /// <summary>卡尺节点的图上编辑器；其他节点为空。</summary>
    public IVisionCanvasGizmo? Caliper { get; private set; }

    /// <summary>当前缩放下 1 个屏幕像素对应的原图像素；由画布在缩放变化时设置，用于固定控制点的屏幕大小。</summary>
    public double ImagePixelsPerScreenPixel
    {
        get => _imagePixelsPerScreenPixel;
        set { if (value > 0 && Math.Abs(value - _imagePixelsPerScreenPixel) > _imagePixelsPerScreenPixel * 0.05) { _imagePixelsPerScreenPixel = value; InvalidatePreview(); } }
    }

    /// <summary>强制下一次 <see cref="Capture"/> 重新生成叠加图形（例如图上拖动修改参数后）。</summary>
    public void InvalidatePreview() { lock (_gate) _lastKey = null; }

    /// <summary>图上编辑结束后通知宿主节点参数已变化。</summary>
    public void NotifyConfigurationChanged() => _configurationChanged?.Invoke();
    /// <summary>独立模板编辑画布，不修改匹配节点的搜索ROI和坐标绑定。</summary>
    public bool IsAuthoringCanvas { get; }
    /// <inheritdoc/>
    public void PrepareCommit() { foreach (var extension in Extensions) extension.PrepareCommit(); }
    /// <summary>共享ROI编辑器，原图坐标。</summary>
    public RoiEditor Editor { get; }
    /// <summary>是否可以修改测量范围。</summary>
    public bool CanEdit => SupportsRegions || _node is AnalyzeVisionFrameNodeModel { RangeCapability: EWorkflowVisionRange.Rectangle };
    /// <summary>根据节点范围能力启用完整面积形状及包含/排除，不维护节点类型白名单；找线/找圆由专用图上编辑器编辑搜索范围。</summary>
    public bool SupportsRegions => IsAuthoringCanvas || _node is AnalyzeVisionFrameNodeModel { RangeCapability: EWorkflowVisionRange.Region, HasDedicatedRangeEditor: false };
    /// <summary>
    /// “区域类型”下拉框的工具。模板制作样图（画布编辑模板制作区域，结果存为ROI文档）可用全部面积形状及画笔/橡皮；
    /// 节点范围只能保存矩形、椭圆和多边形，有面积范围能力时为选择、矩形、旋转矩形、椭圆、多边形，只支持矩形时为选择和矩形。
    /// </summary>
    /// <param name="templateMaking">当前画布是否在编辑模板制作区域。</param>
    public IReadOnlyList<RoiToolChoice> RegionTools(bool templateMaking) => templateMaking
        ? RoiToolChoice.Areas.Where(c => c.Tool is not (ERoiTool.InsertVertex or ERoiTool.DeleteVertex)).ToArray()
        : SupportsRegions
            ? RoiToolChoice.Areas.Where(c => c.Tool is ERoiTool.Select or ERoiTool.Rectangle or ERoiTool.RotatedRectangle or ERoiTool.Ellipse or ERoiTool.Polygon).ToArray()
            : RoiToolChoice.Areas.Where(c => c.Tool is ERoiTool.Select or ERoiTool.Rectangle).ToArray();
    /// <summary>
    /// 视图下拉框的项：0 输入、1 结果；模板节点有 2 模板图像；其余由专用部分追加（如模板制作的 3 测试图像、4 制作样图、5 试匹配）。
    /// 3 号视图固定为页面手动读取的图像。
    /// </summary>
    public IReadOnlyList<VisionFrameView> Views
    {
        get
        {
            var views = new List<VisionFrameView> { new(0, "输入图像"), new(1, "结果图像") };
            if (_node is IWorkflowVisionTemplateNode) views.Add(new(TemplateImageView, "模板图像"));
            views.AddRange(Extensions.SelectMany(e => e.Views));
            return views;
        }
    }
    /// <summary>最近的明确状态或错误。</summary>
    public string Status { get; private set; } = "选择运行输入或结果图像。范围使用原图整数半开矩形。";

    private void OnDocumentChanged(object? sender, RoiDocumentChangedEventArgs e)
    {
        if (IsAuthoringCanvas || _loading || !CanEdit || _node is not AnalyzeVisionFrameNodeModel node) return;
        _lastKey = null;
        if (node.Coordinates is not null && !HasDisplayedCoordinateBinding(node.Coordinates)) { Status = "没有同帧定位预览，不能修改局部ROI。"; return; }
        if (e.After.Rois.Count == 0) { node.FullImage = true; node.Regions.Clear(); RequestLivePreview(); return; }
        try
        {
            if (node.RangeCapability == EWorkflowVisionRange.Rectangle)
            {
                if (e.After.Rois.Count != 1 || e.After.Rois[0] is not { Enabled: true, Purpose: ERoiPurpose.Include, Shape: RectangleGeometry rectangle }
                    || Math.Abs(rectangle.Angle) > 1e-10) throw new ArgumentException("此节点只接受一个启用的轴对齐矩形。");
                var left = checked((int)Math.Floor(rectangle.Center.X - rectangle.Width / 2));
                var top = checked((int)Math.Floor(rectangle.Center.Y - rectangle.Height / 2));
                var right = checked((int)Math.Ceiling(rectangle.Center.X + rectangle.Width / 2));
                var bottom = checked((int)Math.Ceiling(rectangle.Center.Y + rectangle.Height / 2));
                if (left < 0 || top < 0 || right <= left || bottom <= top) throw new ArgumentException("矩形必须位于原图非负范围且宽高为正。");
                node.X = left; node.Y = top; node.Width = right - left; node.Height = bottom - top; node.FullImage = false; node.Regions.Clear();
                Status = "已编辑水平单行矩形；确认节点后提交。";
                RequestLivePreview();
                return;
            }
            var mapped = e.After.Rois.Select(r => VisionCoordinateRebinding.MapRegion(node.Coordinates is null ? r : new RoiDefinition(r.Id,
                _displayCoordinates!.ToLocalGeometry(r.Shape), r.Purpose, r.Enabled))).ToList();
            node.Regions = mapped; node.FullImage = true;
            Status = $"已编辑{mapped.Count}个ROI；包含并集减排除并集，确认节点后提交。";
            RequestLivePreview();
        }
        catch (Exception ex) when (ex is ArgumentException or OverflowException) { Status = ex.Message; }
    }

    /// <summary>显式选择全图，不在打开页面时自动修复。</summary>
    public void UseFullImage()
    {
        if (_node is AnalyzeVisionFrameNodeModel { Coordinates: not null })
            throw new InvalidOperationException("定位随动必须保留显式局部ROI；需要固定全图时请先解除定位。");
        if (CanEdit) Editor.Load(new RoiDocument(Array.Empty<RoiDefinition>()));
    }

    /// <summary>只读文件预览，不执行算法、不更改节点文件路径；模板节点用于试匹配，彩色文件按亮度转换为8位灰度。</summary>
    /// <param name="path">用户显式选择的预览文件。</param>
    public async Task ReadPreviewAsync(string path)
    {
        var token = _lifetime.Token;
        if (_reader is null) throw new InvalidOperationException("宿主未配置文件预览读取器。");
        using var read = await _reader.ReadAsync(path, token).ConfigureAwait(false);
        using var image = _node is IWorkflowVisionTemplateNode ? VisionImage.ToGray8(read, token) : read.Retain();
        lock (_gate)
        {
            if (_disposed) return;
            var next = new ImageFrame(Guid.NewGuid().ToString("N"), image);
            _manual?.Dispose(); _manual = next; _lastKey = null;
        }
    }

    /// <summary>捕获要提交到平台画布的新快照，未变化时为空。0输入、1结果、2模板、3测试图像、4模板制作样图、5模板试匹配。</summary>
    /// <param name="view">图像来源。</param>
    /// <returns>调用者拥有的CanvasFrame。</returns>
    public CanvasFrame? Capture(int view)
    {
        lock (_gate)
        {
            if (_disposed) return null;
            var owner = ViewOwner(view);
            if (owner is not null || view == TemplateImageView && _node is IWorkflowVisionTemplateNode { TemplateSource: EWorkflowVisionTemplateSource.Resource })
            {
                // 所有来源投递到同一画布，必须共用页面序号。离开普通预览后也不能沿用其去重键。
                _lastKey = null;
                RememberShown(null, null);
                return owner?.Capture(view, checked(++_sequence));
            }
            string id = _node.Id;
            if (view == 0 && _node is AnalyzeVisionFrameNodeModel a && a.Frame.Binding is { IsPublicData: false } input) id = input.NodeId;
            if (view == TemplateImageView && _node is IWorkflowVisionTemplateNode p && p.TemplateImage.Binding is { IsPublicData: false } poseTemplate) id = poseTemplate.NodeId;
            using var current = view == 3 ? null : _frames?.Capture(id);
            // 本窗口运行的结果在下一次流程运行之前代替“结果图像”；选了文件来源时输入图像为手动图像。
            var trial = view == 1 && _trial is { } t && t.BaseSequence == current?.Sequence ? t : null;
            var manualInput = view == 0 ? ManualInputLocked : null;
            var frame = view == 3 ? _manual : trial?.Frame ?? manualInput ?? current?.Frame;
            if (frame is null)
            {
                RememberShown(null, null);
                CoordinateEditingReady = false;
                if (_node is AnalyzeVisionFrameNodeModel { NoImageHint: { } hint })
                    Status = hint;
                return null;
            }
            // 新建节点的占位范围（如找线/找圆的搜索范围、测量组的测量项）：首次拿到图像时由节点按图像尺寸修正，并同步到ROI编辑器和参数页。
            if (view is 0 or 1 && !IsAuthoringCanvas && _node is AnalyzeVisionFrameNodeModel placeholder
                && placeholder.FitPlaceholderRange(frame.Image.Info.Width, frame.Image.Info.Height))
            {
                _loading = true;
                try { Editor.Cancel(); Editor.Load(new RoiDocument(Array.Empty<RoiDefinition>())); LoadEditorFromNode(); }
                finally { _loading = false; }
                _lastKey = null;
                _configurationChanged?.Invoke();
            }
            _lastFrameSize = (frame.Image.Info.Width, frame.Image.Info.Height);
            foreach (var extension in Extensions) extension.OnFrame(frame.Image.Info.Width, frame.Image.Info.Height);
            UpdateCoordinatePreview(frame, view);
            // 绑定坐标系的卡尺按本帧坐标系换算到原图显示和拖动；没有同帧定位时不显示。
            if (Caliper is not null) Caliper.Coordinates = CoordinateEditingReady ? _displayCoordinates : null;
            var analysis = _node as AnalyzeVisionFrameNodeModel;
            using var maskPreview = analysis?.Mask.Binding is { IsPublicData: false } maskBinding ? _frames?.Capture(maskBinding.NodeId) : null;
            string key = $"{view}:{frame.FrameId}:{current?.Sequence}:{maskPreview?.Sequence}:{analysis?.Mask.Source}:{analysis?.Mask.Binding}:{analysis?.FullImage}:{analysis?.X}:{analysis?.Y}:{analysis?.Width}:{analysis?.Height}:{ShowMask}:{Caliper?.Key}:{_imagePixelsPerScreenPixel:0.###}:{_trialVersion}:{trial is not null}:{manualInput is not null}:{string.Join("|", Extensions.Select(e => e.Key))}:{Display.Version}:{SelectedResultRow}:{_rangeVersion}";
            if (_lastKey == key) return null;
            var resultsKey = $"{current?.Sequence}:{_trialVersion}";
            if (resultsKey != _resultsKey) { _resultsKey = resultsKey; foreach (var extension in Extensions) extension.OnResults(); }
            var facts = view == 1 ? trial is not null ? trial.Facts : current?.Facts : null;
            if (view is 0 or 1) UpdateResultTable(trial is not null ? trial.Facts : current?.Facts);
            _lastKey = key; // 失败的显示包不在定时器中反复分配；切换来源或新帧才重试。
            var (visuals, details) = FactVisuals(facts, frame);
            // 显示预算不是算法结果裁剪；大结果明确拒绝显示并保留完整运行事实。
            var layers = new List<CanvasLayer>();
            string maskStatus = "";
            if (ShowMask && analysis?.RangeCapability == EWorkflowVisionRange.Region && !analysis.HasDedicatedRangeEditor && ShowsEditableOverlays(view))
            {
                // 有效掩膜只随图像、范围、ROI、上游掩膜和坐标系变化；缩放、选中行、显示开关不重算（大图上合成区域是毫秒到几十毫秒）。
                var maskKey = $"{frame.FrameId}:{maskPreview?.Sequence}:{analysis.Mask.Source}:{analysis.Mask.Binding}:{analysis.FullImage}:{analysis.X}:{analysis.Y}:{analysis.Width}:{analysis.Height}:{analysis.AlwaysShowsEffectiveMask}:{(analysis.Coordinates is null ? 0 : System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(_displayCoordinates))}:{RegionsFingerprint(analysis.Regions)}";
                if (_maskCache?.Key != maskKey)
                {
                    CanvasLayer? maskLayer = null;
                    try
                    {
                        // 手动图像有独立帧身份，绑定区域仍严格检查同帧；不把旧掩膜绘制到新图。
                        var range = analysis.ResolvePreviewRange(frame, analysis.Coordinates is null ? null : _displayCoordinates, maskPreview?.Facts as RegionAnalysisResult);
                        var effective = range.ToRegion();
                        if (!analysis.FullImage || analysis.Regions.Count > 0 || analysis.Mask.Binding is not null || analysis.AlwaysShowsEffectiveMask)
                            maskLayer = new CanvasLayer("effective-mask", ELayerKind.Annotation,
                                new[] { new Visual("effective-mask", effective, 0x4022DD88, $"有效掩膜：{effective.AreaPixels}像素") }, -10, name: "有效掩膜");
                        _maskCache = (maskKey, maskLayer, $" 有效掩膜 {effective.AreaPixels}像素；包含并集减排除，再与上游掩膜和矩形范围取交集。");
                    }
                    catch (Exception error) when (error is ArgumentException or InvalidOperationException)
                    { _maskCache = (maskKey, null, " 无法预览掩膜：" + error.Message); }
                }
                if (_maskCache is { } cached) { if (cached.Layer is not null) layers.Add(cached.Layer); maskStatus = cached.Status; }
            }
            layers.Add(new CanvasLayer("facts", ELayerKind.Annotation, visuals));
            if (view == 1 && SelectionVisuals(_imagePixelsPerScreenPixel) is { Count: > 0 } selection)
                layers.Add(new CanvasLayer("selection", ELayerKind.Annotation, selection, 20, name: "选中结果"));
            if (ShowsEditableOverlays(view)) foreach (var extension in Extensions) layers.AddRange(extension.Layers(view));
            if (Caliper is { IsEditable: true } && ShowsEditableOverlays(view))
                layers.Add(new CanvasLayer("caliper", ELayerKind.Annotation, Caliper.Visuals(_imagePixelsPerScreenPixel), 10, name: "卡尺"));
            if (HistogramRangeLayer(frame.FrameId) is { } histogramRange) layers.Add(histogramRange);
            var overlay = new GeometryOverlay(frame.FrameId, layers);
            var canvas = new CanvasFrame(frame.FrameId, ++_sequence, frame.Image, overlay);
            RememberShown(frame.Image, frame.FrameId);
            _visuals = visuals; _details = details; _lastKey = key;
            Status = (trial?.Text ?? (manualInput is not null ? $"手动图像 {ImageSourceText}；" : "")) + Describe(facts, frame) + maskStatus;
            // 卡尺尺寸说明放在状态栏，图上不画文字标签。
            if (Caliper is not null)
                Status += ShowsEditableOverlays(view)
                    ? (Caliper.IsEditable ? " " + Caliper.Caption + "。" : "") + " " + Caliper.Hint
                    : " 切换到“输入图像”可查看和拖动编辑范围。";
            else if (CanEdit && view == 1) Status += " 切换到“输入图像”可查看和编辑ROI。";
            if (_node is AnalyzeVisionFrameNodeModel { Coordinates: { } binding })
                Status += CoordinateEditingReady ? $" {(SupportsRegions ? "ROI" : "几何表达")}使用坐标来源 {binding.System.Binding?.NodeId} 的本帧坐标系 {_displayCoordinates?.Definition.Name} 显示。" : " 当前视图只读，不使用其他帧的定位。";
            if (view == 1 && SelectedResultRow >= 0) Status = "选中 " + SelectedResultDetail + "\r\n" + Status;
            return canvas;
        }
    }

    /// <summary>按原图坐标拾取实际结果，不把ROI控制点当检测证据。</summary>
    /// <param name="point">原图坐标。</param>
    /// <param name="tolerance">原图像素容差。</param>
    /// <returns>结果说明。</returns>
    public string? Pick(PointD point, double tolerance)
    {
        var hit = _visuals.Reverse().FirstOrDefault(v => v.Geometry.Contains(point, tolerance));
        return hit is null ? null : _details.TryGetValue(hit.Id, out var detail) ? detail : hit.Caption;
    }

    private static string Describe(object? facts, ImageFrame frame) => facts switch
    {
        IWorkflowVisionFrameFact result => result.Summary,
        IVisionDisplayFact result => result.Summary,
        IVisionGeometryFact result => result.Summary,
        ColorAnalysisResult c => $"RGB=({c.Red:F3},{c.Green:F3},{c.Blue:F3})；像素 {c.PixelCount}；Alpha不加权。",
        _ => $"帧 {frame.FrameId}；{frame.Image.Info.Width}×{frame.Image.Info.Height}；{frame.Image.Info.Layout}"
    };

    // 所有结果按显示角色统一配色；结果类型只声明角色，不决定颜色。
    private static uint RoleColor(EVisionDisplayRole role) => role switch
    {
        EVisionDisplayRole.Input => 0xFF94A3B8,
        EVisionDisplayRole.Measurement => 0xFF22D3EE,
        EVisionDisplayRole.Accepted => 0xFF22C55E,
        EVisionDisplayRole.Rejected => 0xFFEF4444,
        EVisionDisplayRole.Model => 0xFFA78BFA,
        EVisionDisplayRole.Region => 0xFF22DD88,
        EVisionDisplayRole.AxisX => 0xFFF87171,
        EVisionDisplayRole.AxisY => 0xFF4ADE80,
        _ => 0xFFFFCC00
    };

    // 颜色优先级：显式颜色 > 判定状态 > 角色；状态同时改几何和标签的颜色。
    private static uint ItemColor(VisionDisplayItem item) => item.Argb ?? item.Tone switch
    {
        EVisionDisplayTone.Ok => 0xFF22C55E,
        EVisionDisplayTone.Warning => 0xFFF59E0B,
        EVisionDisplayTone.Ng => 0xFFEF4444,
        _ => RoleColor(item.Role)
    };

    private (string Key, CanvasLayer? Layer, string Status)? _maskCache;
    private (object? Facts, int DisplayVersion, double Unit, bool HasMarkers, Visual[] Visuals, Dictionary<string, string> Details)? _factsCache;

    // ROI 内容指纹：ROI 是可变对象，按值计算（形状参数和点），几十个 ROI 也只是微秒级。
    private static string RegionsFingerprint(List<WorkflowVisionRoi> regions)
    {
        unchecked
        {
            long hash = 1469598103934665603;
            void Add(long value) => hash = (hash ^ value) * 1099511628211;
            void AddDouble(double value) => Add(BitConverter.DoubleToInt64Bits(value));
            Add(regions.Count);
            foreach (var r in regions)
            {
                Add(StringComparer.Ordinal.GetHashCode(r.Id ?? "")); Add((long)r.Shape); Add(r.Enabled ? 1 : 0); Add(r.Exclude ? 1 : 0);
                AddDouble(r.CenterX); AddDouble(r.CenterY); AddDouble(r.Width); AddDouble(r.Height); AddDouble(r.Angle);
                Add(r.Points.Count);
                foreach (var point in r.Points) { AddDouble(point.X); AddDouble(point.Y); }
            }
            return hash.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
    }

    // 结果图形只随结果对象和显示开关变化；只有含标记点（屏幕上固定大小的 ×）时才随缩放重建。
    private (Visual[] Visuals, Dictionary<string, string> Details) FactVisuals(object? facts, ImageFrame frame)
    {
        double unit = _imagePixelsPerScreenPixel;
        if (_factsCache is { } c && ReferenceEquals(c.Facts, facts) && c.DisplayVersion == Display.Version && (!c.HasMarkers || c.Unit == unit))
            return (c.Visuals, c.Details);
        var shown = Visuals(facts, Describe(facts, frame), unit, Display).Take(10001).ToArray();
        if (shown.Length > 10000) throw new InvalidOperationException("结果超过画布显示预算；未截断运行事实，当前结果不显示叠加。");
        // 显示预算不是算法结果裁剪；大结果明确拒绝显示并保留完整运行事实。
        var visuals = shown.Select(v => v.Visual).ToArray();
        var details = shown.ToDictionary(v => v.Visual.Id, v => v.Detail, StringComparer.Ordinal);
        bool markers = shown.Any(v => v.Visual.Id.EndsWith("-x", StringComparison.Ordinal));
        _factsCache = (facts, Display.Version, unit, markers, visuals, details);
        return (visuals, details);
    }

    /// <summary>
    /// 把结果的显示项画成图层：几何按显式颜色、判定状态、角色的顺序着色，标记点画成约 10 屏幕像素的 ×，图上只写显示项的短标签；
    /// 点击说明取显示项自带说明，没有时为结果摘要。只有显示几何的旧结果按“主结果”画。
    /// </summary>
    private static IEnumerable<(Visual Visual, string Detail)> Visuals(object? facts, string summary, double unit, VisionDisplayToggles toggles)
    {
        var items = facts switch
        {
            IVisionDisplayFact display => display.DisplayItems,
            IVisionGeometryFact geometry => geometry.DisplayGeometry.Select(g => new VisionDisplayItem(g, EVisionDisplayRole.Result)).ToArray(),
            _ => Array.Empty<VisionDisplayItem>()
        };
        double r = 5 * Math.Max(1e-6, unit);
        for (int i = 0; i < items.Count; i++)
        {
            var item = items[i];
            if (!toggles.Shows(item.Role)) continue;
            var (color, detail) = (ItemColor(item), item.Detail ?? summary);
            var label = toggles.ShowLabels ? item.Label : null;
            if (item.Marker is { } p)
            {
                yield return (new Visual($"item-{i}", new ContourGeometry(new[] { new PointD(p.X - r, p.Y - r), new PointD(p.X + r, p.Y + r) }), color, label), detail);
                yield return (new Visual($"item-{i}-x", new ContourGeometry(new[] { new PointD(p.X - r, p.Y + r), new PointD(p.X + r, p.Y - r) }), color), detail);
            }
            else yield return (new Visual($"item-{i}", item.Geometry!, color, label), detail);
        }
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return; _disposed = true;
            try { Interlocked.Exchange(ref _livePending, null)?.Cancel(); } catch (ObjectDisposedException) { }
            _lifetime.Cancel(); DisposeHistogram(); _manual?.Dispose(); _manual = null; _trial?.Frame.Dispose(); _trial = null;
            foreach (var extension in Extensions) extension.Dispose();
            Editor.DocumentChanged -= OnDocumentChanged; Editor.Cancel();
        }
        foreach (var release in _releaseViews) release();
        _releaseViews.Clear();
        _lifetime.Dispose();
    }
}
