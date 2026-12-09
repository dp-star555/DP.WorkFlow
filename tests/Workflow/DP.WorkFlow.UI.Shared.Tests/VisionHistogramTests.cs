using System.Diagnostics;
using DP.Vision;
using DP.Vision.Algorithms;
using DP.WorkFlow.Vision.UI;

namespace DP.WorkFlow.Tests;

/// <summary>画布通用直方图：各像素格式的统计、范围、框选灰度段标出，以及节点窗口里的后台计算。</summary>
public sealed class VisionHistogramTests
{
    private static IImageSource Gray8(int width, int height, Func<int, int, int> value)
    {
        var pixels = new byte[width * height];
        for (int y = 0; y < height; y++) for (int x = 0; x < width; x++) pixels[y * width + x] = (byte)value(x, y);
        return VisionImage.CopyFrom(new ImageInfo(width, height, EPixelLayout.Gray8), pixels);
    }

    [Fact]
    public void Gray8_WholeImageAndRegion()
    {
        using var image = Gray8(16, 4, (x, _) => x * 10); // 每列一个灰度：0,10,...,150
        var all = VisionHistogram.Compute(image, "f", new PixelBounds(0, 0, 16, 4), null, "整图");
        var c = Assert.Single(all.Channels);
        Assert.Equal(64, c.Count);
        Assert.Equal(4, c.Counts[30]);
        Assert.Equal(0, c.Minimum); Assert.Equal(150, c.Maximum);
        Assert.Equal(75, c.Mean, 6);
        Assert.Equal(70, c.Median);
        Assert.Equal(16, all.CountInRange(0, 0, 30)); // 0、10、20、30 四列
        Assert.Equal(1, all.BinWidth); Assert.Equal(255, all.MaximumValue);

        // 区域与矩形取交集：区域是第 1 行的第 2..5 列，矩形从第 3 列开始。
        var region = new RegionGeometry(new[] { new RegionRun(1, 2, 6) });
        var part = VisionHistogram.Compute(image, "f", new PixelBounds(3, 0, 13, 4), region, "ROI");
        Assert.Equal(3, part.Channels[0].Count);
        Assert.Equal(new long[] { 1, 1, 1 }, new[] { 30, 40, 50 }.Select(v => part.Channels[0].Counts[v]));
    }

    [Fact]
    public void Gray16_StatisticsUseRawValues_BinsAre256Wide()
    {
        var values = new[] { 100, 300, 60000, 65535 };
        var bytes = values.SelectMany(v => new[] { (byte)v, (byte)(v >> 8) }).ToArray();
        using var image = VisionImage.CopyFrom(new ImageInfo(4, 1, EPixelLayout.Gray16), bytes);
        var h = VisionHistogram.Compute(image, "f", new PixelBounds(0, 0, 4, 1), null, "整图");
        var c = h.Channels[0];
        Assert.Equal(256, h.BinWidth); Assert.Equal(65535, h.MaximumValue);
        Assert.Equal(100, c.Minimum); Assert.Equal(65535, c.Maximum);
        Assert.Equal(values.Average(), c.Mean, 6);
        Assert.True(c.MedianApproximate);
        Assert.Equal(1, c.Counts[0]); Assert.Equal(1, c.Counts[1]); Assert.Equal(2, c.Counts[234] + c.Counts[255]);
        Assert.Equal((256, 511), VisionHistogramPresenter.ValuesOf(h, 1, 1));
        var marked = VisionHistogram.SelectRange(image, new PixelBounds(0, 0, 4, 1), null, 0, 200, 60000);
        Assert.Equal(2, marked.AreaPixels);
    }

    [Fact]
    public void Color_LumaMatchesGrayConversion_AndChannelsAreSeparate()
    {
        var rgb = new byte[] { 255, 0, 0, 0, 255, 0, 0, 0, 255, 200, 100, 50 };
        foreach (var layout in new[] { EPixelLayout.Rgb24, EPixelLayout.Bgr24 })
        {
            var bytes = layout == EPixelLayout.Rgb24 ? rgb : Enumerable.Range(0, 4).SelectMany(i => new[] { rgb[i * 3 + 2], rgb[i * 3 + 1], rgb[i * 3] }).ToArray();
            using var image = VisionImage.CopyFrom(new ImageInfo(4, 1, layout), bytes);
            using var gray = VisionImage.ToGray8(image);
            var expected = new byte[4]; gray.CopyTo(0, expected, 0, 4);
            var h = VisionHistogram.Compute(image, "f", new PixelBounds(0, 0, 4, 1), null, "整图");
            Assert.Equal(new[] { "亮度", "R", "G", "B" }, h.Channels.Select(c => c.Name));
            foreach (var v in expected) Assert.True(h.Channels[0].Counts[v] > 0, layout.ToString());
            Assert.Equal(2, h.Channels[1].Counts[0]); Assert.Equal(1, h.Channels[1].Counts[255]); Assert.Equal(1, h.Channels[1].Counts[200]);
            Assert.Equal(1, h.Channels[3].Counts[50]);
            // 只标出 R ≥ 200 的像素：第 0 列和第 3 列。
            var marked = VisionHistogram.SelectRange(image, new PixelBounds(0, 0, 4, 1), null, 1, 200, 255);
            Assert.Equal(new[] { (0, 1), (3, 4) }, marked.Runs.Select(r => (r.Start, r.EndExclusive)));
        }
    }

    [Fact]
    public void Presenter_ChannelsBinsAndText()
    {
        using var image = Gray8(4, 1, (x, _) => x);
        var h = VisionHistogram.Compute(image, "f", new PixelBounds(0, 0, 4, 1), null, "整图");
        Assert.Equal(new[] { "灰度" }, VisionHistogramPresenter.ChannelChoices(h));
        Assert.Equal(0, VisionHistogramPresenter.ChannelOf(h, 0));
        Assert.Equal(0, VisionHistogramPresenter.BinAt(-5, 256));
        Assert.Equal(255, VisionHistogramPresenter.BinAt(999, 256));
        Assert.Equal(128, VisionHistogramPresenter.BinAt(128.4, 256));
        Assert.Equal(1, VisionHistogramPresenter.Height(10, 10, true), 6);
        Assert.True(VisionHistogramPresenter.Height(1, 1000, true) > VisionHistogramPresenter.Height(1, 1000, false));
        Assert.Contains("选中 灰度 0~1：2 像素（50.00%）", VisionHistogramPresenter.RangeText(h, 0, (0, 1)));
        Assert.Contains("均值 1.50", VisionHistogramPresenter.StatisticsText(h, 0));
    }

    [Fact]
    public async Task EditorPage_ComputesInBackground_MarksRangeAndReadsHoverPixel()
    {
        var node = new WorkflowNodeCatalog().RegisterImageNodes().Snapshot().Values.Select(d => d.Factory()).OfType<AnalyzeVisionFrameNodeModel>()
            .First(n => n.RangeCapability == EWorkflowVisionRange.Region && n is not FindVisionShapeNodeModel);
        using var page = new VisionFrameEditorPageModel(node, reader: new GradientReader(), enableTemplateEditing: false);
        Assert.Contains(EVisionHistogramScope.Roi, page.HistogramScopes);
        await page.LoadImageFileAsync("gradient.png");
        using (var first = page.Capture(0)) Assert.NotNull(first);

        page.HistogramActive = true;
        page.UpdateHistogram(null);
        var histogram = await WaitFor(() => page.Histogram);
        Assert.Equal(64 * 32, histogram.Channels[0].Count);
        Assert.Equal(32, histogram.Channels[0].Counts[10]); // 一列一个灰度

        // 当前视野：只统计可见的左半边。
        page.HistogramScope = EVisionHistogramScope.Visible;
        page.UpdateHistogram(new RectD(-10, -10, 42, 100));
        var visible = await WaitFor(() => page.Histogram is { } h && h.Channels[0].Count == 32 * 32 ? h : null);
        Assert.Equal(0, visible.Channels[0].Counts[40]);

        // 框选 10~19：图上多一层，正好 10 列。
        page.HistogramScope = EVisionHistogramScope.Image;
        page.UpdateHistogram(null);
        page.SetHistogramRange(19, 10);
        page.UpdateHistogram(null);
        var layer = await WaitFor(() =>
        {
            page.UpdateHistogram(null);
            using var frame = page.Capture(0);
            return frame?.Overlay?.Layers.FirstOrDefault(l => l.Id == "histogram-range");
        });
        Assert.Equal(10 * 32, ((RegionGeometry)Assert.Single(layer.Visuals).Geometry).AreaPixels);
        page.ClearHistogramRange();
        using (var cleared = page.Capture(0)) Assert.DoesNotContain(cleared!.Overlay!.Layers, l => l.Id == "histogram-range");

        page.HoverAt(new PointD(12.5, 3.2));
        Assert.Equal(new[] { 12 }, page.HoverValues);
        Assert.Equal("(12, 3) = 12", page.HoverText);
        page.HoverAt(null);
        Assert.Null(page.HoverValues);
    }

    [Fact]
    public void FullImage5MP_IsFastEnoughForInteractiveUse()
    {
        using var gray = Gray8(2448, 2048, (x, y) => (x + y) & 255);
        var bgr = new byte[2448 * 2048 * 3]; new Random(1).NextBytes(bgr);
        using var color = VisionImage.CopyFrom(new ImageInfo(2448, 2048, EPixelLayout.Bgr24), bgr);
        var bounds = new PixelBounds(0, 0, 2448, 2048);
        VisionHistogram.Compute(gray, "w", bounds, null, ""); VisionHistogram.Compute(color, "w", bounds, null, "");
        var watch = Stopwatch.StartNew();
        var g = VisionHistogram.Compute(gray, "g", bounds, null, "");
        double grayMs = watch.Elapsed.TotalMilliseconds; watch.Restart();
        VisionHistogram.Compute(color, "c", bounds, null, "");
        double colorMs = watch.Elapsed.TotalMilliseconds; watch.Restart();
        VisionHistogram.SelectRange(gray, bounds, null, 0, 0, 127);
        double markMs = watch.Elapsed.TotalMilliseconds;
        Console.WriteLine($"5MP histogram: Gray8 {grayMs:F1} ms, Bgr24 {colorMs:F1} ms, mark Gray8 {markMs:F1} ms");
        Assert.Equal(2448L * 2048, g.Channels[0].Count);
        Assert.True(grayMs < 500 && colorMs < 1500, $"{grayMs} / {colorMs}"); // 宽松上限，只防退化；实测值见输出
    }

    private static async Task<T> WaitFor<T>(Func<T?> probe) where T : class
    {
        var watch = Stopwatch.StartNew();
        while (watch.Elapsed < TimeSpan.FromSeconds(10))
        {
            if (probe() is { } value) return value;
            await Task.Delay(10);
        }
        throw new TimeoutException("后台直方图没有完成。");
    }

    private sealed class GradientReader : IImageFileReader
    {
        public Task<IImageSource> ReadAsync(string path, CancellationToken token = default) => Task.FromResult(Gray8(64, 32, (x, _) => x));
    }
}
