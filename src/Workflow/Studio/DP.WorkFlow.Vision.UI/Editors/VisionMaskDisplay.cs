namespace DP.WorkFlow.Vision.UI;

public sealed partial class VisionFrameEditorPageModel
{
    private bool _showMask = true;
    /// <summary>仅影响画布显示，不修改节点配置或模型。</summary>
    public bool ShowMask
    {
        get => _showMask;
        set { _showMask = value; foreach (var extension in Extensions) extension.OnShowMaskChanged(value); _lastKey = null; }
    }
    /// <summary>工具栏是否显示“有效掩膜”开关。</summary>
    public bool ShowsMaskToggle => SupportsMaskPreview || Extensions.Any(e => e.ShowsMaskToggle);
    /// <summary>面积范围与模板制作页面展示掩膜预览开关。</summary>
    public bool SupportsMaskPreview => IsAuthoringCanvas || _node is AnalyzeVisionFrameNodeModel { RangeCapability: EWorkflowVisionRange.Region, HasDedicatedRangeEditor: false };
}
