using System.ComponentModel;
using DP.Vision;
using DP.Vision.Algorithms;

namespace DP.WorkFlow;

/// <summary>旧配方默认绑定图像，新制作使用已发布资源。</summary>
public enum EWorkflowVisionTemplateSource
{
    /// <summary>上游动态模板图像。</summary>
    [Description("绑定模板图像")]
    ImageBinding,
    /// <summary>确定版本的本地模板资源。</summary>
    [Description("节点内制作的模板")]
    Resource
}

/// <summary>节点内模板制作的共同编辑约定，不依赖具体引擎。</summary>
public interface IWorkflowVisionTemplateNode
{
    /// <summary>模板来源模式。</summary>
    EWorkflowVisionTemplateSource TemplateSource { get; set; }
    /// <summary>资源匹配实现与清单引用。</summary>
    VisionAlgorithmSelection ModelAlgorithm { get; set; }
    /// <summary>模板稳定资源身份。</summary>
    string TemplateResourceId { get; set; }
    /// <summary>是否要求旋转或尺度搜索；只做平移时可用只支持平移的模型。</summary>
    bool RequiresPoseSearch { get; }
    /// <summary>制作时的参考定义缓存；运行使用实际加载资源的定义，不以缓存阻止资源替换。</summary>
    VisionTemplateDefinition? TemplateReferenceDefinition { get; set; }
    /// <summary>制作时记录的样图内容身份，仅用于编辑重建与来源追踪。</summary>
    string TemplateSourceHash { get; set; }
    /// <summary>运行时绑定的模板图像输入（不使用模板资源时）。</summary>
    WorkflowInput<ImageFrame> TemplateImage { get; }
    /// <summary>图像页试匹配使用的选项（与运行一致）。</summary>
    /// <param name="parent">父坐标系，可为空。</param>
    TemplatePoseOptions OptionsForPreview(VisionCoordinateSystem? parent = null);
    /// <summary>模板制作区域自检（在样图原位置匹配）使用的选项：不旋转不缩放，其余与运行一致。</summary>
    TemplatePoseOptions SelfTestOptions();
}

/// <summary>共同模型调用，运行前已捕获资源和租约。</summary>
internal static class WorkflowVisionTemplateResource
{
    internal static WorkflowVisionAlgorithmSlot Slot(LocateVisionTemplatePoseNodeModel node) => new("model", typeof(IPreparedVisionTemplateMatcher), node.ModelAlgorithm,
        new[] { "translation" }.Concat(node.RequiresRotation ? ["rotation"] : Array.Empty<string>())
            .Concat(node.RequiresScale ? ["scale"] : Array.Empty<string>()).ToArray());
    internal static IReadOnlyList<string> Validate(IWorkflowVisionTemplateNode node)
    {
        var errors = new List<string>();
        if (!Polyfill.IsDefined(node.TemplateSource)) errors.Add("模板来源未定义。");
        if (node.TemplateSource == EWorkflowVisionTemplateSource.Resource && (node.ModelAlgorithm?.Settings == null
            || !node.ModelAlgorithm.Settings.TryGetValue("templatePath", out var path) || string.IsNullOrWhiteSpace(path))) errors.Add("请在节点内制作模板或选择已发布的模板清单。");
        return errors;
    }
    internal static TemplatePoseResult Match(IWorkflowNodeExecutionContext context,
        ImageFrame frame, PixelBounds bounds, RegionGeometry? region, TemplatePoseOptions options, CancellationToken token)
    {
        var bindings = context.Services.GetService(typeof(IWorkflowVisionAlgorithmBindings)) as IWorkflowVisionAlgorithmBindings
            ?? throw new InvalidOperationException("模板资源需要宿主注册算法绑定服务。");
        return bindings.Invoke<IPreparedVisionTemplateMatcher, TemplatePoseResult>(context, "model",
            matcher => matcher.Match(frame, bounds, options, region, token), token);
    }
}
