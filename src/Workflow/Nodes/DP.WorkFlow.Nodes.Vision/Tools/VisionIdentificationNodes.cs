using System.ComponentModel;
using DP.Vision;
using DP.Vision.Algorithms;

namespace DP.WorkFlow;

/// <summary>模板分类的一个模板：类别名与模板模型选择（含模板清单路径）。同一类别可有多个模板。</summary>
public sealed class WorkflowVisionTemplateClass
{
    /// <summary>类别名。</summary>
    public string Label { get; set; } = string.Empty;
    /// <summary>模板模型实现与清单。</summary>
    public VisionAlgorithmSelection Model { get; set; } = new() { ImplementationId = ClassifyVisionTemplatesNodeModel.DefaultModel };
}

/// <summary>
/// 模板分类：每个模板各自在范围内匹配，按类别取最高分；有模板达到最小分数且领先第二名“最小分差”的类别胜出。
/// 模板分数由引擎定义，所有模板须用同一个匹配实现（OpenCV 与 HALCON 的分数不能放在一起比较）。
/// </summary>
[WorkflowNode("Vision.ClassifyTemplates", DisplayName = "模板分类", Category = WorkflowVisionCategories.Recognition, OutputType = typeof(TemplateClassificationResult))]
[WorkflowOutputPorts(WorkflowPorts.Success, FailurePort = true)]
public sealed class ClassifyVisionTemplatesNodeModel : AnalyzeVisionFrameNodeModel, IWorkflowVisionAlgorithmNode
{
    internal const string DefaultModel = "opencv.template-shape-model";

    /// <summary>各模板（与“类别”一一对应），每个模板的实现和清单在算法属性里设置。</summary>
    [Browsable(false)]
    public List<WorkflowVisionTemplateClass> Templates { get; set; } = new();

    /// <summary>类别名列表，按模板顺序，用分号分隔；增删即增删模板。</summary>
    [WorkflowProperty("类别", "按模板顺序的类别名，用分号分隔，例如 正面;反面;反面（同名即同一类别的多个模板）。每个模板的清单在下方算法属性“模板模型匹配（n.类别）”里选择。", Category = "类别")]
    public string Labels
    {
        get => string.Join(";", Templates.Select(t => t.Label));
        set
        {
            var labels = (value ?? string.Empty).Split(';').Select(l => l.Trim()).Where(l => l.Length > 0).ToArray();
            string implementation = Templates.Count > 0 ? Templates[0].Model.ImplementationId : DefaultModel;
            var next = new List<WorkflowVisionTemplateClass>();
            for (int i = 0; i < labels.Length; i++)
            {
                var template = i < Templates.Count ? Templates[i] : new WorkflowVisionTemplateClass { Model = new() { ImplementationId = implementation } };
                template.Label = labels[i];
                next.Add(template);
            }
            Templates = next;
        }
    }

    /// <summary>匹配最小角度。</summary>
    [WorkflowProperty("匹配最小角度", "相对制作样图的角度下限，所有模板相同；上下限相同表示固定角度。", Category = "搜索", DisplayRadiansAsDegrees = true)]
    public double MinimumAngle { get; set; }
    /// <summary>匹配最大角度。</summary>
    [WorkflowProperty("匹配最大角度", "角度上限，跨度最多360°。", Category = "搜索", DisplayRadiansAsDegrees = true)]
    public double MaximumAngle { get; set; }
    /// <summary>匹配最小尺度。</summary>
    [WorkflowProperty("匹配最小尺度", "0.1至10。", Category = "搜索")]
    public double MinimumScale { get; set; } = 1;
    /// <summary>匹配最大尺度。</summary>
    [WorkflowProperty("匹配最大尺度", "0.1至10，不小于最小尺度。", Category = "搜索")]
    public double MaximumScale { get; set; } = 1;
    /// <summary>最小分数。</summary>
    [WorkflowProperty("最小分数", "0..1，由所选引擎定义；类别须有模板达到它才可能胜出。", Category = "判定")]
    public double MinimumScore { get; set; } = .8;
    /// <summary>最小分差。</summary>
    [WorkflowProperty("最小分差", "0..1：胜出类别须领先第二名类别至少这么多，否则判为无法区分。", Category = "判定", Advanced = true)]
    public double MinimumMargin { get; set; } = .05;

    /// <inheritdoc/>
    public override string NodeType => "Vision.ClassifyTemplates";
    /// <inheritdoc/>
    public override EWorkflowVisionRange RangeCapability => EWorkflowVisionRange.Region;

    /// <summary>槽位名：序号.类别名。</summary>
    internal static string SlotName(int index, string label) => (index + 1).ToString(System.Globalization.CultureInfo.InvariantCulture) + "." + label;

    /// <inheritdoc/>
    public IReadOnlyList<WorkflowVisionAlgorithmSlot> GetAlgorithmSlots()
    {
        var features = new List<string> { "translation" };
        if (MaximumAngle > MinimumAngle) features.Add("rotation");
        if (MaximumScale > MinimumScale) features.Add("scale");
        return Templates.Select((t, i) => new WorkflowVisionAlgorithmSlot(SlotName(i, t.Label), typeof(IPreparedVisionTemplateMatcher), t.Model, features.ToArray())).ToArray();
    }

    internal TemplatePoseOptions Options() => new(MinimumAngle, MaximumAngle, MinimumScale, MaximumScale, MinimumScore);

    /// <inheritdoc/>
    public override IReadOnlyList<string> ValidateConfiguration()
    {
        var errors = base.ValidateConfiguration().ToList();
        if (Templates.Count < 2) errors.Add("至少需要两个模板。");
        if (Templates.Select(t => t.Label).Distinct(StringComparer.Ordinal).Count() < 2) errors.Add("至少需要两个不同的类别。");
        if (Templates.Select(t => t.Model?.ImplementationId).Distinct(StringComparer.Ordinal).Count() > 1) errors.Add("所有模板须使用同一个匹配实现（不同引擎的分数不能比较）。");
        for (int i = 0; i < Templates.Count; i++)
            if (Templates[i].Model?.Settings is not { } settings || !settings.TryGetValue("templatePath", out var path) || string.IsNullOrWhiteSpace(path))
                errors.Add($"模板 {SlotName(i, Templates[i].Label)} 没有选择模板清单。");
        try { _ = Options(); } catch (ArgumentException error) { errors.Add(error.Message); }
        if (double.IsNaN(MinimumMargin) || MinimumMargin < 0 || MinimumMargin > 1) errors.Add("最小分差必须为0..1。");
        return errors;
    }
}

/// <summary>执行模板分类。</summary>
public sealed class ClassifyVisionTemplatesNodeHandler : WorkflowSideEffectFreeNodeHandler<ClassifyVisionTemplatesNodeModel>
{
    /// <inheritdoc />
    protected override IEnumerable<WorkflowRuntimeCapabilityRequirement> GetRequiredCapabilities(ClassifyVisionTemplatesNodeModel node) =>
        new[] { WorkflowRuntimeCapabilityRequirement.Require<IWorkflowVisionAlgorithmBindings>() };

    /// <inheritdoc/>
    protected override ValueTask<NodeExecutionResult> ExecuteAsync(ClassifyVisionTemplatesNodeModel node, IWorkflowNodeExecutionContext context, CancellationToken cancellationToken)
    {
        var frame = context.ResolveInput(node.Frame) ?? throw new InvalidOperationException("输入帧为空。");
        var range = node.ResolveRange(frame, context, cancellationToken);
        var bindings = context.Services.GetService(typeof(IWorkflowVisionAlgorithmBindings)) as IWorkflowVisionAlgorithmBindings
            ?? throw new InvalidOperationException("模板分类需要宿主注册算法绑定服务。");
        var options = node.Options();
        var results = node.Templates.Select((t, i) => (t.Label, bindings.Invoke<IPreparedVisionTemplateMatcher, TemplatePoseResult>(context,
            ClassifyVisionTemplatesNodeModel.SlotName(i, t.Label), matcher => matcher.Match(frame, range.Bounds, options, range.Region, cancellationToken), cancellationToken)
            ?? throw new InvalidOperationException("模板匹配返回空结果。"))).ToArray();
        var classification = TemplateClassification.Classify(frame.FrameId, results, node.MinimumMargin);
        return Polyfill.FromResult(NodeExecutionResult.Continue(output: classification, projection: WorkflowVisionFrameScope.Stage(context, frame, classification)));
    }
}

/// <summary>
/// 字符验证（OCV）：已知期望文本，逐字与参考字形图比较印刷质量（缺墨、多墨、变形）。
/// 用“文字质量”组合（字符分割 + 字符配对 + 单字比较）；参考图库文件夹里每个字符一张图，命名见 <see cref="GlyphLibrary"/>。
/// 范围是一行文字的轴对齐矩形。
/// </summary>
[WorkflowNode("Vision.VerifyCharacters", DisplayName = "字符验证", Category = WorkflowVisionCategories.Inspection, OutputType = typeof(WorkflowVisionCharacterVerificationFact))]
[WorkflowOutputPorts(WorkflowPorts.Success, FailurePort = true)]
public sealed class VerifyVisionCharactersNodeModel : AnalyzeVisionFrameNodeModel, IWorkflowVisionAlgorithmNode
{
    /// <summary>文字质量组合。</summary>
    [Browsable(false)]
    public VisionAlgorithmSelection Algorithm { get; set; } = new()
    {
        ImplementationId = "managed.text-quality",
        Dependencies = new()
        {
            ["segmenter"] = new() { ImplementationId = "opencv.character-segment" },
            ["matcher"] = new() { ImplementationId = "managed.character-match" },
            ["comparer"] = new() { ImplementationId = "opencv.glyph-compare" },
        }
    };
    /// <summary>参考图解码实现。</summary>
    [Browsable(false)]
    public VisionAlgorithmSelection ReaderAlgorithm { get; set; } = new() { ImplementationId = "opencv.image-read" };
    /// <inheritdoc/>
    public IReadOnlyList<WorkflowVisionAlgorithmSlot> GetAlgorithmSlots() => new[]
    {
        new WorkflowVisionAlgorithmSlot("inspector", typeof(ITextQualityInspector), Algorithm),
        new WorkflowVisionAlgorithmSlot("reader", typeof(IImageFileReader), ReaderAlgorithm)
    };
    /// <inheritdoc/>
    public override string NodeType => "Vision.VerifyCharacters";
    /// <inheritdoc/>
    public override EWorkflowVisionRange RangeCapability => EWorkflowVisionRange.Region;
    /// <inheritdoc/>
    public override bool SupportsRegionMask => false;

    /// <summary>期望文本。</summary>
    [WorkflowProperty("期望文本", "这一行应印的内容（区分大小写，空格不参与比较）；可绑定上游的文本。", Category = "验证")]
    public WorkflowInput<string> ExpectedText { get; set; } = WorkflowInput<string>.FromLiteral(string.Empty);
    /// <summary>参考图库。</summary>
    [WorkflowProperty("参考字形文件夹", "每个字符一张图：文件名就是字符（A.png、7.png），文件名不允许的字符或小写字母用码位命名（U+0061.png）。", Category = "验证")]
    [WorkflowPropertyEditor(WorkflowPropertyEditorKeys.FolderPath)]
    public string GlyphFolder { get; set; } = string.Empty;
    /// <summary>二值化方式。</summary>
    [WorkflowProperty("二值化", "参考图和实际字的墨迹提取方式；中点法不受模糊和对比度影响，推荐。", Category = "验证")]
    public EGlyphBinarization Binarization { get; set; } = EGlyphBinarization.Midpoint;
    /// <summary>固定阈值。</summary>
    [WorkflowProperty("固定阈值", "1..255，二值化为“固定”时灰度低于它算墨迹。", Category = "验证")]
    public int Threshold { get; set; } = 128;
    /// <summary>容差。</summary>
    [WorkflowProperty("边缘容差", "0..8 归一化像素：笔画边缘这么宽以内的差异算印刷波动。", Category = "验证")]
    public int Tolerance { get; set; } = 2;
    /// <summary>最大差异。</summary>
    [WorkflowProperty("最大差异", "0..5：单字计入的缺墨+多墨占参考墨迹的比例超过它即不合格。", Category = "验证")]
    public double MaximumDifference { get; set; } = .15;

    /// <inheritdoc/>
    public override IReadOnlyList<string> ValidateConfiguration()
    {
        var errors = base.ValidateConfiguration().ToList();
        errors.AddRange(WorkflowVisionCrop.Validate(this));
        if (ExpectedText is null) errors.Add("期望文本不能为空引用。");
        if (string.IsNullOrWhiteSpace(GlyphFolder) || !Directory.Exists(GlyphFolder)) errors.Add("参考字形文件夹为空或不存在。");
        if (!Enum.IsDefined(typeof(EGlyphBinarization), Binarization)) errors.Add("二值化方式无效。");
        if (Threshold < 1 || Threshold > 255) errors.Add("固定阈值必须为1..255。");
        if (Tolerance < 0 || Tolerance > 8) errors.Add("边缘容差必须为0..8。");
        if (double.IsNaN(MaximumDifference) || MaximumDifference < 0 || MaximumDifference > 5) errors.Add("最大差异必须为0..5。");
        return errors;
    }
}

/// <summary>一个字的验证结果。</summary>
public sealed class WorkflowVisionVerifiedCharacter
{
    internal WorkflowVisionVerifiedCharacter(string character, PixelBounds bounds, string status, double? difference, CoordinateMatrix2D? cropToImage = null)
    {
        Character = character; Bounds = bounds; Status = status; Difference = difference;
        var box = new RectangleGeometry(new PointD(bounds.X + bounds.Width / 2.0, bounds.Y + bounds.Height / 2.0), bounds.Width, bounds.Height);
        if (cropToImage is not null)
        {
            var c = cropToImage.Map(new Coordinate2D(box.Center.X, box.Center.Y));
            double su = Math.Sqrt(cropToImage.M11 * cropToImage.M11 + cropToImage.M21 * cropToImage.M21);
            double sv = Math.Sqrt(cropToImage.M12 * cropToImage.M12 + cropToImage.M22 * cropToImage.M22);
            box = new RectangleGeometry(new PointD(c.X, c.Y), box.Width * su, box.Height * sv, Math.Atan2(cropToImage.M21, cropToImage.M11));
        }
        Box = box;
    }

    /// <summary>字符。</summary>
    [DisplayName("字符")]
    public string Character { get; }
    /// <summary>字在范围图中的位置：没有摆正裁剪时就是原图位置，摆正裁剪时为裁图坐标。</summary>
    [DisplayName("位置")]
    public PixelBounds Bounds { get; }
    /// <summary>字在原图中的框（跟随定位时随范围旋转）。</summary>
    [DisplayName("原图框")]
    public RectangleGeometry Box { get; }
    /// <summary>compared（合格）、exceeds_threshold（超差）、missing_template（缺参考图）或比较未完成的原因。</summary>
    [DisplayName("状态")]
    public string Status { get; }
    /// <summary>差异比；未比较时为空。</summary>
    [DisplayName("差异")]
    public double? Difference { get; }
    /// <summary>是否合格。</summary>
    [DisplayName("合格")]
    public bool Passed => Status == "compared";
}

/// <summary>字符验证事实。分割数与期望字数不符、缺参考图等都记为未完成且不合格，不抛异常。</summary>
public sealed class WorkflowVisionCharacterVerificationFact : IWorkflowVisionFrameFact, IVisionDisplayFact
{
    /// <summary>从文字质量结果提取（结果随后释放）。</summary>
    public WorkflowVisionCharacterVerificationFact(string frameId, string expected, PixelBounds bounds, TextQualityResult quality)
        : this(frameId, expected, bounds, quality, null) { }

    /// <summary>从文字质量结果提取；<paramref name="cropToImage"/> 不为空时结果在摆正裁图上，字框据此换回原图。</summary>
    public WorkflowVisionCharacterVerificationFact(string frameId, string expected, PixelBounds bounds, TextQualityResult quality, CoordinateMatrix2D? cropToImage)
    {
        FrameId = frameId; Expected = expected; Bounds = bounds;
        Completed = quality.Completed; Passed = quality.Passed;
        Segmentation = quality.Segmentation?.Status ?? "none";
        Characters = quality.Glyphs.Select(g => new WorkflowVisionVerifiedCharacter(g.Character.Character, g.Character.Bounds, g.Status,
            g.Comparison?.Status == EAlgorithmStatus.Completed ? g.Comparison.Difference : null, cropToImage)).ToArray();
    }

    /// <inheritdoc/>
    [DisplayName("图像标识")]
    public string FrameId { get; }
    /// <summary>期望文本。</summary>
    [DisplayName("期望文本")]
    public string Expected { get; }
    /// <summary>文字行范围（摆正裁剪时为裁图中的范围）。</summary>
    [DisplayName("范围")]
    public PixelBounds Bounds { get; }
    /// <summary>每个字都完成了比较。</summary>
    [DisplayName("完成")]
    public bool Completed { get; }
    /// <summary>完成且每个字都在最大差异以内。</summary>
    [DisplayName("合格")]
    public bool Passed { get; }
    /// <summary>字符分割状态（provisional 为按期望字数分割成功）。</summary>
    [DisplayName("分割状态")]
    public string Segmentation { get; }
    /// <summary>逐字结果。</summary>
    [DisplayName("字符列表")]
    public IReadOnlyList<WorkflowVisionVerifiedCharacter> Characters { get; }
    /// <summary>不合格字数。</summary>
    [DisplayName("不合格字数")]
    public int FailedCount => Characters.Count(c => !c.Passed);
    /// <summary>最大差异。</summary>
    [DisplayName("最大差异")]
    public double MaximumDifference => Characters.Select(c => c.Difference ?? 0).DefaultIfEmpty(0).Max();
    /// <inheritdoc/>
    [DisplayName("摘要")]
    public string Summary => !Completed && Characters.Count == 0 ? $"“{Expected}”未能按字分割（{Segmentation}）。"
        : Passed ? FormattableString.Invariant($"“{Expected}”字符验证合格，最大差异 {MaximumDifference:F3}。")
        : $"“{Expected}”{FailedCount} 个字不合格：{string.Join("、", Characters.Where(c => !c.Passed).Select(c => c.Character + "(" + c.Status + ")"))}";
    /// <inheritdoc/>
    [DisplayName("显示项")]
    public IReadOnlyList<VisionDisplayItem> DisplayItems => Characters.Select(c => new VisionDisplayItem(c.Box, EVisionDisplayRole.Result, c.Character)
        .WithTone(c.Passed ? EVisionDisplayTone.Ok : EVisionDisplayTone.Ng)).ToArray();
}

/// <summary>执行字符验证。</summary>
public sealed class VerifyVisionCharactersNodeHandler : WorkflowSideEffectFreeNodeHandler<VerifyVisionCharactersNodeModel>
{
    /// <inheritdoc />
    protected override IEnumerable<WorkflowRuntimeCapabilityRequirement> GetRequiredCapabilities(VerifyVisionCharactersNodeModel node) =>
        new[] { WorkflowRuntimeCapabilityRequirement.Require<ITextQualityInspector>(), WorkflowRuntimeCapabilityRequirement.Require<IImageFileReader>() };

    /// <inheritdoc/>
    protected override async ValueTask<NodeExecutionResult> ExecuteAsync(VerifyVisionCharactersNodeModel node, IWorkflowNodeExecutionContext context, CancellationToken cancellationToken)
    {
        var frame = context.ResolveInput(node.Frame) ?? throw new InvalidOperationException("输入帧为空。");
        // 原图矩形，或画的矩形 ROI 摆正裁出（可跟随定位）；字符分割和比较都在摆正后的图上做。
        using var crop = WorkflowVisionCrop.Resolve(node, frame, context, EImageInterpolation.Bilinear, cancellationToken);
        var bounds = crop.Bounds;
        var expected = new string((context.ResolveInput(node.ExpectedText) ?? string.Empty).Where(c => !char.IsWhiteSpace(c)).ToArray());
        if (expected.Length == 0) throw new InvalidOperationException("期望文本为空。");
        var glyphs = await GlyphLibraryCache.GetAsync(node.GlyphFolder, (path, token) => WorkflowVisionAlgorithmInvocation.InvokeAsync(context, "reader", node.ReaderAlgorithm, "opencv.image-read",
            (IImageFileReader reader, CancellationToken cancellation) => reader.ReadAsync(path, cancellation), token), cancellationToken).ConfigureAwait(false);
        var images = new List<IImageSource>();
        try
        {
            var references = new Dictionary<string, GlyphTemplate>(StringComparer.Ordinal);
            foreach (var pair in glyphs)
            {
                var image = VisionImage.CopyFrom(pair.Value.Info, pair.Value.Pixels);
                images.Add(image);
                references[pair.Key] = new GlyphTemplate(image, node.Binarization);
            }
            var request = new TextQualityRequest(crop.Frame.Image, bounds, expected, false, references, node.Threshold, node.Tolerance, node.MaximumDifference);
            using var quality = WorkflowVisionAlgorithmInvocation.Invoke(context, "inspector", node.Algorithm, "managed.text-quality",
                (ITextQualityInspector inspector) => inspector.Inspect(request, cancellationToken), cancellationToken)
                ?? throw new InvalidOperationException("文字质量返回空结果。");
            var fact = new WorkflowVisionCharacterVerificationFact(frame.FrameId, expected, bounds, quality, crop.CropToImage);
            return NodeExecutionResult.Continue(output: fact, projection: WorkflowVisionFrameScope.Stage(context, frame, fact));
        }
        finally { foreach (var image in images) image.Dispose(); }
    }
}

/// <summary>参考字形缓存：按文件清单（路径、修改时间、大小）作键，保存像素副本，最多两个文件夹。</summary>
internal static class GlyphLibraryCache
{
    private static readonly object Gate = new();
    private static readonly LinkedList<(string Key, IReadOnlyDictionary<string, (ImageInfo Info, byte[] Pixels)> Glyphs)> Entries = new();
    private const int Capacity = 2;
    private static readonly string[] Extensions = { ".png", ".bmp", ".tif", ".tiff", ".jpg" };

    public static async Task<IReadOnlyDictionary<string, (ImageInfo Info, byte[] Pixels)>> GetAsync(string folder, Func<string, CancellationToken, Task<IImageSource>> read, CancellationToken token)
    {
        if (!Directory.Exists(folder)) throw new DirectoryNotFoundException("参考字形文件夹不存在：" + folder);
        var files = Directory.EnumerateFiles(folder).Where(f => Extensions.Any(e => f.EndsWith(e, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(f => f, StringComparer.Ordinal).Select(f => new FileInfo(f)).ToArray();
        string key = string.Join("|", files.Select(f => FormattableString.Invariant($"{f.FullName}:{f.LastWriteTimeUtc.Ticks}:{f.Length}")));
        lock (Gate)
            for (var entry = Entries.First; entry is not null; entry = entry.Next)
                if (entry.Value.Key == key) { Entries.Remove(entry); Entries.AddFirst(entry); return entry.Value.Glyphs; }
        var glyphs = new Dictionary<string, (ImageInfo, byte[])>(StringComparer.Ordinal);
        foreach (var file in files)
        {
            var character = GlyphLibrary.KeyOf(file.Name);
            if (character is null) continue;
            if (glyphs.ContainsKey(character)) throw new InvalidOperationException($"参考字形文件夹里字符“{character}”有多张图（{file.Name}）。");
            using var image = await read(file.FullName, token).ConfigureAwait(false);
            var pixels = new byte[image.Info.ByteLength];
            image.CopyTo(0, pixels, 0, pixels.Length);
            glyphs.Add(character, (image.Info, pixels));
        }
        if (glyphs.Count == 0) throw new InvalidOperationException("参考字形文件夹里没有按字符命名的图像。");
        lock (Gate)
        {
            Entries.AddFirst((key, glyphs));
            while (Entries.Count > Capacity) Entries.RemoveLast();
        }
        return glyphs;
    }
}
