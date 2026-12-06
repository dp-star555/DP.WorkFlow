using DP.Vision;
using DP.Vision.Algorithms;

namespace DP.WorkFlow.Tests;

/// <summary>差异模型检测节点：按良品文件夹建模（1 张金样 / 多张统计），偏亮偏暗转缺陷，模型按文件缓存。</summary>
public sealed class VisionVariationNodeTests
{
    private const int W = 30, H = 20;

    private static IImageSource Image(Func<int, int, int> value) =>
        VisionImage.CopyFrom(new ImageInfo(W, H, EPixelLayout.Gray8), Enumerable.Range(0, W * H).Select(i => (byte)value(i % W, i / W)).ToArray());

    private sealed class Reader(Func<string, IImageSource> make) : IImageFileReader
    {
        public int Reads { get; private set; }
        public Task<IImageSource> ReadAsync(string path, CancellationToken token = default) { Reads++; return Task.FromResult(make(path)); }
    }

    /// <summary>托管参考比较，代替引擎。</summary>
    private sealed class ManagedInspector : IVariationInspector
    {
        public VariationComparison Compare(ImageFrame frame, VariationLimits limits, PixelBounds bounds, RegionGeometry? mask = null, CancellationToken token = default)
        {
            var pixels = new byte[W * H]; frame.Image.CopyTo(0, pixels, 0, pixels.Length);
            List<RegionRun> Runs(Func<int, byte, bool> hit)
            {
                var runs = new List<RegionRun>();
                for (int y = bounds.Y; y < bounds.Y + bounds.Height; y++)
                    for (int x = bounds.X; x < bounds.X + bounds.Width; x++)
                        if (hit(y * W + x, pixels[y * W + x])) runs.Add(new RegionRun(y, x, x + 1));
                return runs;
            }
            Func<int, byte, bool> bright = limits.IsBrighter, dark = limits.IsDarker;
            return new VariationComparison(frame.FrameId, W, H, Merge(Runs(bright)), Merge(Runs(dark)));
        }
        private static RegionGeometry Merge(List<RegionRun> runs)
        {
            var merged = new List<RegionRun>();
            foreach (var r in runs)
                if (merged.Count > 0 && merged[^1].Row == r.Row && merged[^1].EndExclusive == r.Start) merged[^1] = new RegionRun(r.Row, merged[^1].Start, r.EndExclusive);
                else merged.Add(r);
            return new RegionGeometry(merged);
        }
    }

    [Fact]
    public async Task GoldenThenStatistical_FindsBrightAndDarkDefects_AndCachesModel()
    {
        var folder = Path.Combine(Path.GetTempPath(), "dp-var-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            File.WriteAllBytes(Path.Combine(folder, "a.png"), new byte[] { 1 });
            File.WriteAllBytes(Path.Combine(folder, "notes.txt"), new byte[] { 1 });
            var reader = new Reader(path => Image((x, y) => 100 + (path.EndsWith("b.png") ? 2 : 0)));
            var node = new InspectVisionVariationNodeModel
            {
                Id = "variation", Frame = WorkflowInput<ImageFrame>.FromBinding(new WorkflowBindingKey("file", "$")),
                TrainingFolder = folder, AbsoluteTolerance = 10, RelativeTolerance = 2, MinimumArea = 4
            };
            Assert.Empty(node.ValidateConfiguration());
            using var test = Image((x, y) => x < 3 && y < 3 ? 160 : x >= 20 && x < 22 && y >= 10 && y < 12 ? 40 : x == 29 && y == 19 ? 0 : 100);
            using var frame = new ImageFrame("test", test);
            var services = new WorkflowServiceProvider().Add<IVariationInspector>(new ManagedInspector()).Add<IImageFileReader>(reader);
            var runner = new WorkflowNodeTrialRunner(new WorkflowNodeHandlerCatalog().Register(new InspectVisionVariationNodeHandler()), new WorkflowContext(services));
            async Task<VisionDefectSet> Run()
            {
                var result = await runner.RunAsync(node, new Dictionary<object, object?>(ReferenceEqualityComparer.Instance) { [node.Frame] = frame });
                Assert.True(result.Success, result.Message);
                return Assert.IsType<VisionDefectSet>(result.Output);
            }
            var golden = await Run();
            Assert.Equal(new[] { "偏亮", "偏暗" }, golden.Defects.Select(d => d.Code));        // 单像素暗点小于最小面积
            Assert.Equal(new long[] { 9, 4 }, golden.Defects.Select(d => d.AreaPixels));
            Assert.Equal(60, golden.Defects[0].Contrast, 6);
            await Run();
            Assert.Equal(1, reader.Reads);                                                     // 文件未变，模型复用
            File.WriteAllBytes(Path.Combine(folder, "b.png"), new byte[] { 2 });
            var statistical = await Run();
            Assert.Equal(3, reader.Reads);                                                     // 多了一张，重新按统计建模
            Assert.Equal(2, statistical.Defects.Count);
            Assert.Contains("良品图文件夹为空或不存在。", new InspectVisionVariationNodeModel { TrainingFolder = Path.Combine(folder, "none") }.ValidateConfiguration());
        }
        finally { Directory.Delete(folder, true); }
    }
}
