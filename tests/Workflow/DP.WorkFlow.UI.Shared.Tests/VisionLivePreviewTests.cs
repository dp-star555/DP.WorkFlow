using System.Diagnostics;
using DP.Vision;
using DP.Vision.Algorithms;
using DP.WorkFlow.Vision.UI;

namespace DP.WorkFlow.Tests;

/// <summary>调参实时预览：没有图时不运行；连续修改只跑最后一次；耗时过长自动暂停。</summary>
public sealed class VisionLivePreviewTests
{
    private static VisionFrameEditorPageModel Page(IColorAnalyzer analyzer)
    {
        var services = new WorkflowServiceProvider().Add<IColorAnalyzer>(analyzer);
        var handlers = new WorkflowNodeHandlerCatalog().Register(new AnalyzeVisionColorNodeHandler());
        return new VisionFrameEditorPageModel(new AnalyzeVisionColorNodeModel { Id = "color" }, reader: new Reader(),
            enableTemplateEditing: false, runner: new WorkflowNodeTrialRunner(handlers, new WorkflowContext(services)))
        { LivePreviewDelay = TimeSpan.FromMilliseconds(20) };
    }

    [Fact]
    public async Task Burst_OfChanges_RunsOnceWithLatestParameters()
    {
        var analyzer = new CountingAnalyzer(TimeSpan.Zero);
        using var page = Page(analyzer);
        page.RequestLivePreview();
        Assert.Equal(0, page.LivePreviewRequests); // 还没有输入图像

        await page.LoadImageFileAsync("a.png");
        for (int i = 0; i < 5; i++) page.RequestLivePreview();
        await WaitUntil(() => Shown(page).StartsWith("实时预览", StringComparison.Ordinal));
        await Task.Delay(100);
        Assert.Equal(1, analyzer.Calls); // 停顿内的连续修改合并成一次
        Assert.True(page.LivePreview);

        page.LivePreview = false;
        page.RequestLivePreview();
        await Task.Delay(100);
        Assert.Equal(1, analyzer.Calls);
    }

    [Fact]
    public async Task SlowNode_PausesLivePreview()
    {
        var analyzer = new CountingAnalyzer(TimeSpan.FromMilliseconds(150));
        using var page = Page(analyzer);
        page.LivePreviewBudget = TimeSpan.FromMilliseconds(50);
        await page.LoadImageFileAsync("a.png");
        page.RequestLivePreview();
        await WaitUntil(() => !page.LivePreview);
        Assert.Contains("已暂停实时预览", Shown(page));
        Assert.Equal(1, analyzer.Calls);
    }

    // 结果图像视图的状态栏文字（运行结果在下一次取画面时显示）。
    private static string Shown(VisionFrameEditorPageModel page)
    {
        using var frame = page.Capture(1);
        return page.Status;
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        var watch = Stopwatch.StartNew();
        while (!condition())
        {
            if (watch.Elapsed > TimeSpan.FromSeconds(10)) throw new TimeoutException();
            await Task.Delay(10);
        }
    }

    private sealed class CountingAnalyzer(TimeSpan delay) : IColorAnalyzer
    {
        private readonly RgbColorAnalyzer _inner = new();
        private int _calls;
        public int Calls => Volatile.Read(ref _calls);
        public ColorAnalysisResult Analyze(ImageFrame frame, PixelBounds bounds, CancellationToken token = default, RegionGeometry? regionMask = null)
        {
            Interlocked.Increment(ref _calls);
            if (delay > TimeSpan.Zero) Thread.Sleep(delay);
            return _inner.Analyze(frame, bounds, token, regionMask);
        }
    }

    private sealed class Reader : IImageFileReader
    {
        public Task<IImageSource> ReadAsync(string path, CancellationToken token = default) =>
            Task.FromResult<IImageSource>(VisionImage.CopyFrom(new ImageInfo(4, 4, EPixelLayout.Gray8), Enumerable.Repeat((byte)10, 16).ToArray()));
    }
}
