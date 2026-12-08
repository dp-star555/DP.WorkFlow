using System.ComponentModel;
using System.Diagnostics;
using DP.Vision;
using DP.Vision.Algorithms;

namespace DP.WorkFlow.Vision.UI;

/// <summary>直方图的统计范围。</summary>
public enum EVisionHistogramScope
{
    /// <summary>当前显示图像的全部像素。</summary>
    [Description("整图")]
    Image,
    /// <summary>画布上编辑的ROI的有效区域（包含并集减排除并集）；没画ROI时为整图。</summary>
    [Description("ROI")]
    Roi,
    /// <summary>画布当前可见的部分（随缩放、平移变化）。</summary>
    [Description("当前视野")]
    Visible
}

/// <summary>直方图的一个通道：256 个分箱及该通道的统计量（统计量为原始数值，不受分箱影响）。</summary>
public sealed class VisionHistogramChannel
{
    internal VisionHistogramChannel(string name, uint color, long[] counts, long count, double mean, double deviation, int minimum, int maximum, int median, bool medianApproximate)
    {
        Name = name; Color = color; Counts = counts; Count = count; Mean = mean; StandardDeviation = deviation;
        Minimum = minimum; Maximum = maximum; Median = median; MedianApproximate = medianApproximate;
    }

    /// <summary>通道名（灰度、亮度、R、G、B）。</summary>
    public string Name { get; }
    /// <summary>绘制颜色（ARGB）。</summary>
    public uint Color { get; }
    /// <summary>256 个分箱的像素数；8 位图像一箱一个灰度，16 位图像一箱 256 个灰度。</summary>
    public IReadOnlyList<long> Counts { get; }
    /// <summary>参与统计的像素数。</summary>
    public long Count { get; }
    /// <summary>平均值；没有像素时为 NaN。</summary>
    public double Mean { get; }
    /// <summary>总体标准差；没有像素时为 NaN。</summary>
    public double StandardDeviation { get; }
    /// <summary>最小值；没有像素时为 -1。</summary>
    public int Minimum { get; }
    /// <summary>最大值；没有像素时为 -1。</summary>
    public int Maximum { get; }
    /// <summary>中位数；16 位图像按分箱中心近似。</summary>
    public int Median { get; }
    /// <summary>中位数是否为近似值（16 位图像）。</summary>
    public bool MedianApproximate { get; }
}

/// <summary>
/// 画布图像调试用的直方图：任何视觉节点的画布都可以打开，不依赖节点和算法引擎。
/// 8 位图像 256 级；16 位图像分 256 箱（每箱 256 级），统计量仍按原始 16 位值；彩色图像给出亮度和 R、G、B 四个通道，
/// 亮度公式与 <see cref="VisionImage.ToGray8"/> 相同（R 0.299、G 0.587、B 0.114），Alpha 不参与。
/// </summary>
public sealed class VisionHistogram
{
    /// <summary>选中灰度范围时，标出像素的游程上限；超过时只给数量不在图上画（避免画布被碎像素拖慢）。</summary>
    public const int MaximumMarkedRuns = 400_000;

    internal VisionHistogram(string frameId, string scopeText, IReadOnlyList<VisionHistogramChannel> channels, int binWidth, int maximumValue, double milliseconds)
    {
        FrameId = frameId; ScopeText = scopeText; Channels = channels; BinWidth = binWidth; MaximumValue = maximumValue; Milliseconds = milliseconds;
    }

    /// <summary>统计的帧。</summary>
    public string FrameId { get; }
    /// <summary>范围说明（例如“整图 2448×2048”）。</summary>
    public string ScopeText { get; }
    /// <summary>通道；灰度图像只有一个。</summary>
    public IReadOnlyList<VisionHistogramChannel> Channels { get; }
    /// <summary>每个分箱包含的灰度级数：8 位为 1，16 位为 256。</summary>
    public int BinWidth { get; }
    /// <summary>最大可能值：255 或 65535。</summary>
    public int MaximumValue { get; }
    /// <summary>统计耗时（毫秒）。</summary>
    public double Milliseconds { get; }

    /// <summary>某通道落在 [low, high]（原始数值，含两端）内的像素数；16 位按分箱累加。</summary>
    /// <param name="channel">通道序号。</param><param name="low">下限。</param><param name="high">上限。</param>
    public long CountInRange(int channel, int low, int high)
    {
        var counts = Channels[channel].Counts;
        int from = Math.Max(0, Math.Min(low, high)) / BinWidth, to = Math.Min(MaximumValue, Math.Max(low, high)) / BinWidth;
        long sum = 0;
        for (int b = from; b <= to; b++) sum += counts[b];
        return sum;
    }

    /// <summary>统计一幅图像在矩形（与可选区域的交集）内的直方图。</summary>
    /// <param name="image">图像。</param><param name="frameId">帧标识。</param><param name="bounds">原图矩形，必须在图内。</param>
    /// <param name="region">可选区域。</param><param name="scopeText">范围说明。</param><param name="token">取消。</param>
    public static VisionHistogram Compute(IImageSource image, string frameId, PixelBounds bounds, RegionGeometry? region, string scopeText, CancellationToken token = default)
    {
        if (image is null) throw new ArgumentNullException(nameof(image));
        if (!bounds.Fits(image)) throw new ArgumentOutOfRangeException(nameof(bounds));
        var watch = Stopwatch.StartNew();
        var info = image.Info;
        int bpp = info.BytesPerPixel;
        var buffer = new byte[bounds.Width * bpp];
        switch (info.Layout)
        {
            case EPixelLayout.Gray8:
            {
                // 四组计数交替累加，避免相邻像素同灰度时对同一计数的读写相互等待（整图约快 2~3 倍）。
                int[] c0 = new int[256], c1 = new int[256], c2 = new int[256], c3 = new int[256];
                var counts = new long[256];
                foreach (var (row, start, end) in Segments(bounds, region, token))
                {
                    int n = end - start, i = 0;
                    image.CopyTo(row * info.Stride + start, buffer, 0, n);
                    for (; i + 4 <= n; i += 4) { c0[buffer[i]]++; c1[buffer[i + 1]]++; c2[buffer[i + 2]]++; c3[buffer[i + 3]]++; }
                    for (; i < n; i++) c0[buffer[i]]++;
                }
                // 一幅图最多 int.MaxValue 字节，每组计数不会溢出 int。
                for (int g = 0; g < 256; g++) counts[g] = (long)c0[g] + c1[g] + c2[g] + c3[g];
                return new VisionHistogram(frameId, scopeText, new[] { FromCounts("灰度", 0xFFCBD5E1, counts) }, 1, 255, watch.Elapsed.TotalMilliseconds);
            }
            case EPixelLayout.Gray16:
            {
                var counts = new long[256];
                long count = 0; double sum = 0, squares = 0; int min = int.MaxValue, max = -1;
                foreach (var (row, start, end) in Segments(bounds, region, token))
                {
                    int n = end - start;
                    image.CopyTo(row * info.Stride + start * 2, buffer, 0, n * 2);
                    long rowSum = 0; double rowSquares = 0;
                    for (int i = 0; i < n; i++)
                    {
                        int v = buffer[2 * i] | buffer[2 * i + 1] << 8;
                        counts[v >> 8]++; rowSum += v; rowSquares += (double)v * v;
                        if (v < min) min = v;
                        if (v > max) max = v;
                    }
                    count += n; sum += rowSum; squares += rowSquares;
                }
                double mean = count == 0 ? double.NaN : sum / count;
                double deviation = count == 0 ? double.NaN : Math.Sqrt(Math.Max(0, squares / count - mean * mean));
                int median = MedianBin(counts, count);
                var channel = new VisionHistogramChannel("灰度", 0xFFCBD5E1, counts, count, mean, deviation,
                    count == 0 ? -1 : min, count == 0 ? -1 : max, median < 0 ? -1 : median * 256 + 128, true);
                return new VisionHistogram(frameId, scopeText, new[] { channel }, 256, 65535, watch.Elapsed.TotalMilliseconds);
            }
            default:
            {
                bool bgr = info.Layout is EPixelLayout.Bgr24 or EPixelLayout.Bgra32;
                int ri = bgr ? 2 : 0, bi = bgr ? 0 : 2;
                long[] luma = new long[256], red = new long[256], green = new long[256], blue = new long[256];
                foreach (var (row, start, end) in Segments(bounds, region, token))
                {
                    int n = end - start;
                    image.CopyTo(row * info.Stride + start * bpp, buffer, 0, n * bpp);
                    for (int i = 0, p = 0; i < n; i++, p += bpp)
                    {
                        int r = buffer[p + ri], g = buffer[p + 1], b = buffer[p + bi];
                        red[r]++; green[g]++; blue[b]++;
                        luma[(r * 4899 + g * 9617 + b * 1868 + 8192) >> 14]++;
                    }
                }
                var channels = new[]
                {
                    FromCounts("亮度", 0xFFCBD5E1, luma), FromCounts("R", 0xFFEF4444, red),
                    FromCounts("G", 0xFF22C55E, green), FromCounts("B", 0xFF3B82F6, blue)
                };
                return new VisionHistogram(frameId, scopeText, channels, 1, 255, watch.Elapsed.TotalMilliseconds);
            }
        }
    }

    /// <summary>
    /// 范围内某通道值落在 [low, high]（原始数值，含两端）的像素组成的区域，用于在图上标出所选灰度段。
    /// 游程超过 <see cref="MaximumMarkedRuns"/> 时抛出 <see cref="InvalidOperationException"/>。
    /// </summary>
    /// <param name="image">图像。</param><param name="bounds">原图矩形。</param><param name="region">可选区域。</param>
    /// <param name="channel">通道序号，与 <see cref="Channels"/> 一致（彩色：0 亮度、1 R、2 G、3 B）。</param>
    /// <param name="low">下限。</param><param name="high">上限。</param><param name="token">取消。</param>
    public static RegionGeometry SelectRange(IImageSource image, PixelBounds bounds, RegionGeometry? region, int channel, int low, int high, CancellationToken token = default)
    {
        if (image is null) throw new ArgumentNullException(nameof(image));
        if (!bounds.Fits(image)) throw new ArgumentOutOfRangeException(nameof(bounds));
        if (low > high) (low, high) = (high, low);
        var info = image.Info;
        int bpp = info.BytesPerPixel;
        bool bgr = info.Layout is EPixelLayout.Bgr24 or EPixelLayout.Bgra32;
        int ri = bgr ? 2 : 0, bi = bgr ? 0 : 2;
        int channels = info.Layout is EPixelLayout.Gray8 or EPixelLayout.Gray16 ? 1 : 4;
        if (channel < 0 || channel >= channels) throw new ArgumentOutOfRangeException(nameof(channel));
        var buffer = new byte[bounds.Width * bpp];
        var values = new int[bounds.Width];
        var runs = new List<RegionRun>();
        foreach (var (row, start, end) in Segments(bounds, region, token))
        {
            int n = end - start;
            image.CopyTo(row * info.Stride + start * bpp, buffer, 0, n * bpp);
            switch (info.Layout)
            {
                case EPixelLayout.Gray8: for (int i = 0; i < n; i++) values[i] = buffer[i]; break;
                case EPixelLayout.Gray16: for (int i = 0; i < n; i++) values[i] = buffer[2 * i] | buffer[2 * i + 1] << 8; break;
                default:
                    int offset = channel switch { 1 => ri, 2 => 1, 3 => bi, _ => -1 };
                    if (offset >= 0) for (int i = 0, p = offset; i < n; i++, p += bpp) values[i] = buffer[p];
                    else for (int i = 0, p = 0; i < n; i++, p += bpp) values[i] = (buffer[p + ri] * 4899 + buffer[p + 1] * 9617 + buffer[p + bi] * 1868 + 8192) >> 14;
                    break;
            }
            int open = -1;
            for (int i = 0; i < n; i++)
            {
                int v = values[i];
                bool inside = v >= low && v <= high;
                if (inside) { if (open < 0) open = i; }
                else if (open >= 0) { Add(row, start + open, start + i); open = -1; }
            }
            if (open >= 0) Add(row, start + open, end);
        }
        void Add(int row, int from, int to)
        {
            runs.Add(new RegionRun(row, from, to));
            if (runs.Count > MaximumMarkedRuns) throw new InvalidOperationException("所选范围内的像素太碎，不在图上标出（只显示数量）。");
        }
        return new RegionGeometry(runs);
    }

    // 逐行游程：没有区域时为矩形的每一行；有区域时为区域游程与矩形的交集（区域游程按行有序）。
    private static IEnumerable<(int Row, int Start, int End)> Segments(PixelBounds bounds, RegionGeometry? region, CancellationToken token)
    {
        int right = bounds.X + bounds.Width, bottom = bounds.Y + bounds.Height;
        if (region is null)
        {
            for (int y = bounds.Y; y < bottom; y++)
            {
                if ((y & 63) == 0) token.ThrowIfCancellationRequested();
                yield return (y, bounds.X, right);
            }
            yield break;
        }
        int seen = 0;
        foreach (var run in region.Runs)
        {
            if ((++seen & 1023) == 0) token.ThrowIfCancellationRequested();
            if (run.Row < bounds.Y || run.Row >= bottom) continue;
            int start = Math.Max(run.Start, bounds.X), end = Math.Min(run.EndExclusive, right);
            if (end > start) yield return (run.Row, start, end);
        }
    }

    private static VisionHistogramChannel FromCounts(string name, uint color, long[] counts)
    {
        var stats = new ImageHistogram(counts);
        return new VisionHistogramChannel(name, color, counts, stats.Total, stats.Mean, stats.StandardDeviation, stats.Minimum, stats.Maximum,
            stats.Total == 0 ? -1 : stats.Percentile(0.5), false);
    }

    private static int MedianBin(long[] counts, long total)
    {
        if (total == 0) return -1;
        long target = (total + 1) / 2, sum = 0;
        for (int b = 0; b < counts.Length; b++) { sum += counts[b]; if (sum >= target) return b; }
        return counts.Length - 1;
    }
}

/// <summary>两个平台共用的直方图页显示逻辑：通道选项、纵轴缩放、坐标换算和说明文字。</summary>
public static class VisionHistogramPresenter
{
    /// <summary>通道下拉框的选项：灰度图只有“灰度”；彩色图为“全部”（叠加四条曲线）加各通道。</summary>
    /// <param name="histogram">直方图。</param>
    public static IReadOnlyList<string> ChannelChoices(VisionHistogram? histogram)
        => histogram is null || histogram.Channels.Count == 1 ? new[] { "灰度" } : new[] { "全部" }.Concat(histogram.Channels.Select(c => c.Name)).ToArray();

    /// <summary>下拉框序号换成通道序号；“全部”为 -1。</summary>
    /// <param name="histogram">直方图。</param><param name="choice">下拉框序号。</param>
    public static int ChannelOf(VisionHistogram? histogram, int choice)
        => histogram is null || histogram.Channels.Count == 1 ? 0 : choice <= 0 ? -1 : Math.Min(choice - 1, histogram.Channels.Count - 1);

    /// <summary>纵轴高度比例（0..1）；对数刻度用 log(1+n)，让小峰也看得见。</summary>
    /// <param name="count">箱内像素数。</param><param name="peak">最高箱的像素数。</param><param name="logarithmic">是否对数刻度。</param>
    public static double Height(long count, long peak, bool logarithmic)
        => peak <= 0 || count <= 0 ? 0 : logarithmic ? Math.Log(1 + count) / Math.Log(1 + peak) : (double)count / peak;

    /// <summary>纵轴的最高箱（所显示通道中的最大值）。</summary>
    /// <param name="histogram">直方图。</param><param name="channel">通道序号，-1 为全部。</param>
    public static long Peak(VisionHistogram histogram, int channel)
        => (channel < 0 ? histogram.Channels : new[] { histogram.Channels[channel] }).SelectMany(c => c.Counts).DefaultIfEmpty(0).Max();

    /// <summary>绘图区横坐标换成分箱序号（0..255）。</summary>
    /// <param name="x">相对绘图区左边的横坐标。</param><param name="width">绘图区宽度。</param>
    public static int BinAt(double x, double width) => width <= 0 ? 0 : (int)Math.Max(0, Math.Min(255, Math.Floor(x / width * 256)));

    /// <summary>原始数值换成分箱序号。</summary>
    public static int BinOf(VisionHistogram histogram, int value) => Math.Max(0, Math.Min(255, value / histogram.BinWidth));

    /// <summary>框选的分箱段换成原始数值范围（含两端）。</summary>
    public static (int Low, int High) ValuesOf(VisionHistogram histogram, int fromBin, int toBin)
    {
        int a = Math.Min(fromBin, toBin), b = Math.Max(fromBin, toBin);
        return (a * histogram.BinWidth, Math.Min(histogram.MaximumValue, b * histogram.BinWidth + histogram.BinWidth - 1));
    }

    /// <summary>分箱说明（光标停在直方图上时）。</summary>
    public static string BinText(VisionHistogram histogram, int channel, int bin)
    {
        var (low, high) = ValuesOf(histogram, bin, bin);
        string value = low == high ? $"灰度 {low}" : $"灰度 {low}~{high}";
        var channels = channel < 0 ? histogram.Channels : new[] { histogram.Channels[channel] };
        return value + "：" + string.Join("  ", channels.Select(c => (channels.Count > 1 ? c.Name + " " : "") + c.Counts[bin].ToString("N0") + " 像素"));
    }

    /// <summary>统计说明（多行）：像素数、均值、标准差、最小、最大、中位数；“全部”时为每个通道一行。</summary>
    public static string StatisticsText(VisionHistogram histogram, int channel)
    {
        var lines = new List<string>();
        foreach (var c in channel < 0 ? histogram.Channels : new[] { histogram.Channels[channel] })
        {
            if (c.Count == 0) { lines.Add($"{c.Name}：范围内没有像素"); continue; }
            lines.Add($"{c.Name}  均值 {c.Mean:F2}  标准差 {c.StandardDeviation:F2}  最小 {c.Minimum}  最大 {c.Maximum}  中位数 {(c.MedianApproximate ? "≈" : "")}{c.Median}");
        }
        lines.Add($"像素数 {histogram.Channels[0].Count:N0}");
        return string.Join(Environment.NewLine, lines);
    }

    /// <summary>框选说明：范围、像素数及占比。</summary>
    public static string RangeText(VisionHistogram histogram, int channel, (int Low, int High) range)
    {
        int c = Math.Max(0, channel);
        long total = histogram.Channels[c].Count, count = histogram.CountInRange(c, range.Low, range.High);
        double percent = total == 0 ? 0 : 100d * count / total;
        return $"选中 {histogram.Channels[c].Name} {range.Low}~{range.High}：{count:N0} 像素（{percent:F2}%）";
    }
}
