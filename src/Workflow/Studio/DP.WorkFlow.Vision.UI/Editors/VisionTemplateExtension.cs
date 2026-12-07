using DP.Vision;
using DP.Vision.Algorithms;
using DP.Vision.UI;

namespace DP.WorkFlow.Vision.UI;

/// <summary>
/// 模板节点的图像页专用部分：模板制作草稿、制作样图/试匹配/测试图像视图，以及按节点搜索配置的试匹配。
/// 由“模板制作/选择”页面（<see cref="VisionTemplateAuthoringPageModel"/>）使用；通用图像页只通过扩展钩子调用它。
/// </summary>
public sealed class VisionTemplateExtension : VisionFrameEditorExtension
{
    private readonly IWorkflowVisionTemplateNode _node;

    /// <summary>挂到模板节点的图像页。</summary>
    /// <param name="page">图像页。</param>
    public VisionTemplateExtension(VisionFrameEditorPageModel page) : base(page)
    {
        _node = page.Node as IWorkflowVisionTemplateNode ?? throw new ArgumentException("不是模板节点。", nameof(page));
        Draft = new VisionTemplateEditorModel(_node, page.TemplateRuntime, page.RetainInputFrame, page.Reader);
    }

    /// <summary>模板制作草稿。</summary>
    public VisionTemplateEditorModel Draft { get; }

    /// <summary>测试图像视图（页面手动读取的图像）。</summary>
    public const int TestImageView = 3;
    /// <summary>模板制作样图视图。</summary>
    public const int SampleView = 4;
    /// <summary>模板试匹配视图。</summary>
    public const int TrialView = 5;

    /// <inheritdoc/>
    public override IEnumerable<VisionFrameView> Views =>
        [new(TestImageView, "测试图像"), new(SampleView, "模板制作样图"), new(TrialView, "模板试匹配")];
    /// <inheritdoc/>
    public override bool OwnsView(int view) => view is SampleView or TrialView
        || view == VisionFrameEditorPageModel.TemplateImageView && _node.TemplateSource == EWorkflowVisionTemplateSource.Resource;
    /// <inheritdoc/>
    public override CanvasFrame? Capture(int view, long sequence) => Draft.Capture(view == TrialView, sequence);
    /// <inheritdoc/>
    public override RoiEditor? CanvasEditor(int view) => view == SampleView ? Draft.Editor : null;
    /// <inheritdoc/>
    public override bool MakesRegions(int view) => view == SampleView;
    /// <inheritdoc/>
    public override string? StatusFor(int view) => view is SampleView or TrialView ? Draft.Status : null;
    /// <inheritdoc/>
    public override int? DefaultView => Page.IsAuthoringCanvas ? SampleView : null;
    /// <inheritdoc/>
    public override bool ShowsMaskToggle => true;
    /// <inheritdoc/>
    public override void OnShowMaskChanged(bool visible) => Draft.ShowMask = visible;
    /// <inheritdoc/>
    public override void PrepareCommit() => Draft.PrepareCommit();
    /// <inheritdoc/>
    public override void Dispose() => Draft.Dispose();

    /// <summary>隔离节点当前保存的模板清单引用。</summary>
    public string TemplateReference => _node.ModelAlgorithm.Settings.GetValueOrDefault("templatePath", "");

    /// <summary>测试输入的可用性及同帧配置检查；不初始化算法。</summary>
    /// <param name="manual">使用手动读取的测试图像。</param>
    public string TestInputIssue(bool manual)
    {
        try
        {
            using var search = Page.ResolveSearch(manual, manual ? "请先读取测试图像。" : "当前没有输入预览，请运行取图或选择样图/测试图像。");
            return Draft.SearchIssue(search.Range.Bounds, _node.OptionsForPreview(search.Parent));
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { return ex.Message; }
    }

    /// <summary>用同帧搜索范围、父坐标和节点运行参数试匹配。</summary>
    /// <param name="manual">使用手动读取的测试图像。</param>
    public async Task TryAsync(bool manual = false)
    {
        using var search = Page.ResolveSearch(manual, "没有试匹配图像，请先读取测试图像或运行输入。");
        await Draft.TryMatchAsync(search.Frame, search.Range.Bounds, _node.OptionsForPreview(search.Parent), search.Range.Region);
    }

    /// <summary>制作样图的整图测试或制作区域自检；不借用运行坐标和掩码。</summary>
    /// <param name="roiSelfTest">只在制作区域内以 0°/1 倍自检。</param>
    public async Task TrySampleAsync(bool roiSelfTest = false)
    {
        using var frame = Draft.RetainSample();
        var (bounds, options) = SampleSearch(frame, roiSelfTest);
        await Draft.TryMatchAsync(frame, bounds, options);
    }

    /// <summary>制作区域自检或样图全图搜索的轻量验证。</summary>
    /// <param name="roiSelfTest">只在制作区域内以 0°/1 倍自检。</param>
    public string SampleTestIssue(bool roiSelfTest)
    {
        try
        {
            using var frame = Draft.RetainSample();
            var (bounds, options) = SampleSearch(frame, roiSelfTest);
            return Draft.SearchIssue(bounds, options);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { return ex.Message; }
    }

    private (PixelBounds Bounds, TemplatePoseOptions Options) SampleSearch(ImageFrame frame, bool roiSelfTest)
    {
        var definition = Draft.BuiltDefinition ?? throw new InvalidOperationException("请先生成模型。");
        var bounds = roiSelfTest ? new PixelBounds(definition.X, definition.Y, definition.Width, definition.Height)
            : new PixelBounds(0, 0, frame.Image.Info.Width, frame.Image.Info.Height);
        return (bounds, roiSelfTest ? _node.SelfTestOptions() : _node.OptionsForPreview());
    }
}
