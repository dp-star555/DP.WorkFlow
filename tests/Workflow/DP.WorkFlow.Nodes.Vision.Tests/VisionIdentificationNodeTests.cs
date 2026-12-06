using DP.Vision;
using DP.Vision.Algorithms;

namespace DP.WorkFlow.Tests;

/// <summary>模板分类与字符验证节点。</summary>
public sealed class VisionIdentificationNodeTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "dp-glyphs-" + Guid.NewGuid().ToString("N"));

    public void Dispose() { if (Directory.Exists(_folder)) Directory.Delete(_folder, true); }

    private static WorkflowInput<ImageFrame> FrameBinding => WorkflowInput<ImageFrame>.FromBinding(new WorkflowBindingKey("file", "$"));

    [Fact]
    public void Classify_LabelsDriveTemplatesAndSlots_AndValidate()
    {
        var node = new ClassifyVisionTemplatesNodeModel { Frame = FrameBinding, Labels = "正面; 反面;反面" };
        Assert.Equal(3, node.Templates.Count);
        Assert.Equal("正面;反面;反面", node.Labels);
        var keep = node.Templates[1].Model;
        node.Labels = "正面;背面";
        Assert.Same(keep, node.Templates[1].Model);
        Assert.Equal("背面", node.Templates[1].Label);
        Assert.Contains("模板 1.正面 没有选择模板清单。", node.ValidateConfiguration());
        foreach (var t in node.Templates) t.Model.Settings["templatePath"] = "x.json";
        Assert.Empty(node.ValidateConfiguration());
        node.Templates[1].Model.ImplementationId = "halcon.template-model";
        Assert.Contains("所有模板须使用同一个匹配实现（不同引擎的分数不能比较）。", node.ValidateConfiguration());
        var slots = node.GetAlgorithmSlots();
        Assert.Equal(new[] { "1.正面", "2.背面" }, slots.Select(s => s.Name));
        Assert.Same(node.Templates[0].Model, slots[0].Selection);
        Assert.Equal(new[] { "translation" }, slots[0].RequiredFeatures);
        node.MaximumAngle = .5;
        Assert.Contains("rotation", node.GetAlgorithmSlots()[0].RequiredFeatures!);
    }

    [Fact]
    public void Classify_TemplatesSurviveJsonRoundTrip()
    {
        var nodes = new WorkflowNodeCatalog().RegisterImageNodes();
        var store = new DP.WorkFlow.Persistence.Json.WorkflowDocumentJsonStore(nodes);
        var node = new ClassifyVisionTemplatesNodeModel { Id = "classify", Frame = FrameBinding, Labels = "A;B", MinimumMargin = .1 };
        node.Templates[0].Model.Settings["templatePath"] = "a/manifest.json";
        node.Templates[1].Model.Settings["templatePath"] = "b/manifest.json";
        var document = new WorkflowDocument { EntryNodeId = "classify" };
        document.Nodes.Add(new WorkflowCanvasNode { Node = node });
        var loaded = Assert.IsType<ClassifyVisionTemplatesNodeModel>(store.Deserialize(store.Serialize(document)).Document.Nodes[0].Node);
        Assert.Equal("A;B", loaded.Labels);
        Assert.Equal("b/manifest.json", loaded.Templates[1].Model.Settings["templatePath"]);
        Assert.Equal(.1, loaded.MinimumMargin);
    }

    [Fact]
    public async Task Classify_PicksBestClassThroughSlots()
    {
        using var image = VisionImage.CopyFrom(new ImageInfo(40, 20, EPixelLayout.Gray8), new byte[800]);
        using var frame = new ImageFrame("source", image);
        var node = new ClassifyVisionTemplatesNodeModel { Id = "classify", Frame = FrameBinding, Labels = "A;B;B", MinimumMargin = .05 };
        var scores = new Dictionary<string, double> { ["1.A"] = .82, ["2.B"] = .90, ["3.B"] = .95 };
        var bindings = new SlotBindings(slot => new Matcher(scores[slot]));
        var run = await new WorkflowNodeTrialRunner(new WorkflowNodeHandlerCatalog().Register(new ClassifyVisionTemplatesNodeHandler()),
                new WorkflowContext(new WorkflowServiceProvider().Add<IWorkflowVisionAlgorithmBindings>(bindings)))
            .RunAsync(node, new Dictionary<object, object?>(ReferenceEqualityComparer.Instance) { [node.Frame] = frame });
        Assert.True(run.Success, run.Message);
        var result = Assert.IsType<TemplateClassificationResult>(run.Output);
        Assert.Equal("B", result.Label);
        Assert.Equal(.95, result.Score, 9);
        Assert.Equal(.13, result.Margin, 9);
        Assert.Equal(new[] { "1.A", "2.B", "3.B" }, bindings.Calls);
    }

    [Fact]
    public async Task Verify_LoadsGlyphLibrary_AndReportsPerCharacter()
    {
        Directory.CreateDirectory(_folder);
        foreach (var name in new[] { "A.png", "U+0062.png", "notes.png" }) File.WriteAllBytes(Path.Combine(_folder, name), new byte[] { 1 });
        using var image = VisionImage.CopyFrom(new ImageInfo(40, 20, EPixelLayout.Gray8), new byte[800]);
        using var frame = new ImageFrame("source", image);
        var node = new VerifyVisionCharactersNodeModel
        {
            Id = "ocv", Frame = FrameBinding, ExpectedText = WorkflowInput<string>.FromLiteral("A b"), GlyphFolder = _folder, Tolerance = 3, MaximumDifference = .2
        };
        Assert.Empty(node.ValidateConfiguration());
        var inspector = new RecordingInspector();
        var reader = new GlyphReader();
        var bindings = new SlotBindings(slot => slot == "reader" ? reader : inspector);
        var runner = new WorkflowNodeTrialRunner(new WorkflowNodeHandlerCatalog().Register(new VerifyVisionCharactersNodeHandler()),
            new WorkflowContext(new WorkflowServiceProvider().Add<IWorkflowVisionAlgorithmBindings>(bindings)));
        var run = await runner.RunAsync(node, new Dictionary<object, object?>(ReferenceEqualityComparer.Instance) { [node.Frame] = frame });
        Assert.True(run.Success, run.Message);
        Assert.Equal("Ab", inspector.Identity);
        Assert.Equal(new[] { "A", "b" }, inspector.Keys);
        Assert.Equal((3, .2, EGlyphBinarization.Midpoint), (inspector.Tolerance, inspector.MaximumDifference, inspector.Binarization));
        var fact = Assert.IsType<WorkflowVisionCharacterVerificationFact>(run.Output);
        Assert.True(fact.Completed);
        Assert.False(fact.Passed);
        Assert.Equal(1, fact.FailedCount);
        Assert.Equal(new[] { "compared", "exceeds_threshold" }, fact.Characters.Select(c => c.Status));
        Assert.Contains("b(exceeds_threshold)", fact.Summary);
        Assert.Equal(new[] { EVisionDisplayTone.Ok, EVisionDisplayTone.Ng }, fact.DisplayItems.Select(d => d.Tone));

        // 同一文件夹再运行不重新读图。
        int reads = reader.Reads;
        await runner.RunAsync(node, new Dictionary<object, object?>(ReferenceEqualityComparer.Instance) { [node.Frame] = frame });
        Assert.Equal(reads, reader.Reads);
    }

    private sealed class SlotBindings(Func<string, object> create) : IWorkflowVisionAlgorithmBindings
    {
        public List<string> Calls { get; } = new();
        public TResult Invoke<T, TResult>(IWorkflowNodeExecutionContext context, string slot, Func<T, TResult> invoke, CancellationToken cancellationToken) where T : class
        {
            Calls.Add(slot);
            return invoke((T)create(slot));
        }
        public Task<TResult> InvokeAsync<T, TResult>(IWorkflowNodeExecutionContext context, string slot, Func<T, CancellationToken, Task<TResult>> invoke, CancellationToken cancellationToken) where T : class
        {
            Calls.Add(slot);
            return invoke((T)create(slot), cancellationToken);
        }
    }

    private sealed class Matcher(double score) : IPreparedVisionTemplateMatcher
    {
        public VisionTemplateDefinition Definition => throw new NotSupportedException();
        public string ModelIdentity => "m";
        public TemplatePoseResult Match(ImageFrame frame, PixelBounds search, TemplatePoseOptions options, RegionGeometry? region = null, CancellationToken token = default) =>
            new(frame.FrameId, "t", score, score >= options.MinimumScore ? new TemplatePoseTransform(10, 10, new PointD(20, 10), 0, 1) : null, new TemplateReference(5, 5, 0, "r"));
    }

    private sealed class GlyphReader : IImageFileReader
    {
        public int Reads { get; private set; }
        public Task<IImageSource> ReadAsync(string path, CancellationToken token = default)
        {
            Reads++;
            return Task.FromResult(VisionImage.CopyFrom(new ImageInfo(4, 4, EPixelLayout.Gray8), new byte[16]));
        }
    }

    private sealed class RecordingInspector : ITextQualityInspector
    {
        public string? Identity { get; private set; }
        public string[] Keys { get; private set; } = Array.Empty<string>();
        public int Tolerance { get; private set; }
        public double MaximumDifference { get; private set; }
        public EGlyphBinarization Binarization { get; private set; }
        public bool RequiresReferences => true;
        public bool RequiresRecognition => true;
        public TextQualityResult Inspect(TextQualityRequest request, CancellationToken token = default)
        {
            Identity = request.Identity; Keys = request.References.Keys.OrderBy(k => k, StringComparer.Ordinal).ToArray();
            Tolerance = request.Tolerance; MaximumDifference = request.MaximumDifference; Binarization = request.References.Values.First().Binarization;
            var patches = new[] { Patch("A", 0, 2), Patch("b", 1, 20) };
            var segmentation = new CharacterSegmentation("provisional", "", "test", 2, patches);
            return new TextQualityResult(segmentation, new[]
            {
                new GlyphQualityEvidence(patches[0], "A", "compared", Comparison(.05)),
                new GlyphQualityEvidence(patches[1], "b", "exceeds_threshold", Comparison(.4)),
            });
        }
        private static IImageSource Small() => VisionImage.CopyFrom(new ImageInfo(2, 2, EPixelLayout.Gray8), new byte[4]);
        private static GlyphComparisonResult Comparison(double difference) => new(EAlgorithmStatus.Completed, "", difference, 1, 1, Small(), Small(), Small());
        private static CharacterPatch Patch(string c, int index, int x) => new(c, index, new PixelBounds(x, 2, 10, 14), VisionImage.CopyFrom(new ImageInfo(2, 2, EPixelLayout.Gray8), new byte[4]), 0);
    }
}
