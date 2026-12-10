using System.IO;
using System.Text;

namespace DP.WorkFlow.Samples.Cases;

/// <summary>
/// 案例用的合成图像：灰度或 RGB 画布，形状按 4×4 子采样抗锯齿（边缘有亚像素位置，卡尺/找边能测到亚像素），
/// 保存为 PGM/PPM（无需编码库，OpenCV 能直接读）。
/// </summary>
public sealed class VisionCaseCanvas
{
    private const int Sub = 4;
    private readonly double[] _r, _g, _b;

    /// <summary>创建并填充背景。</summary>
    public VisionCaseCanvas(int width, int height, double gray) : this(width, height, gray, gray, gray, false) { }

    /// <summary>创建彩色画布。</summary>
    public VisionCaseCanvas(int width, int height, double r, double g, double b) : this(width, height, r, g, b, true) { }

    private VisionCaseCanvas(int width, int height, double r, double g, double b, bool color)
    {
        Width = width; Height = height; IsColor = color;
        _r = Enumerable.Repeat(r, width * height).ToArray();
        _g = Enumerable.Repeat(g, width * height).ToArray();
        _b = Enumerable.Repeat(b, width * height).ToArray();
    }

    /// <summary>宽。</summary>
    public int Width { get; }
    /// <summary>高。</summary>
    public int Height { get; }
    /// <summary>是否彩色。</summary>
    public bool IsColor { get; }

    /// <summary>按覆盖率把形状涂成灰度值。</summary>
    public VisionCaseCanvas Fill(Func<double, double, bool> inside, double gray) => Fill(inside, gray, gray, gray);

    /// <summary>按覆盖率把形状涂成颜色（只在形状外接框里采样）。</summary>
    public VisionCaseCanvas Fill(Func<double, double, bool> inside, double r, double g, double b, (int X0, int Y0, int X1, int Y1)? bounds = null)
    {
        var (x0, y0, x1, y1) = bounds ?? (0, 0, Width, Height);
        x0 = Math.Max(0, x0); y0 = Math.Max(0, y0); x1 = Math.Min(Width, x1); y1 = Math.Min(Height, y1);
        for (int y = y0; y < y1; y++)
            for (int x = x0; x < x1; x++)
            {
                int hits = 0;
                for (int sy = 0; sy < Sub; sy++)
                    for (int sx = 0; sx < Sub; sx++)
                        if (inside(x + (sx + .5) / Sub, y + (sy + .5) / Sub)) hits++;
                if (hits == 0) continue;
                double a = hits / (double)(Sub * Sub);
                int i = y * Width + x;
                _r[i] += (r - _r[i]) * a; _g[i] += (g - _g[i]) * a; _b[i] += (b - _b[i]) * a;
            }
        return this;
    }

    /// <summary>旋转矩形（中心、宽高、角度°）。</summary>
    public VisionCaseCanvas Rect(double cx, double cy, double width, double height, double angleDegrees, double gray) =>
        Rect(cx, cy, width, height, angleDegrees, gray, gray, gray);

    /// <summary>旋转矩形（彩色）。</summary>
    public VisionCaseCanvas Rect(double cx, double cy, double width, double height, double angleDegrees, double r, double g, double b)
    {
        double a = angleDegrees * Math.PI / 180, c = Math.Cos(a), s = Math.Sin(a), reach = (width + height) / 2 + 2;
        return Fill((x, y) =>
        {
            double dx = x - cx, dy = y - cy, u = dx * c + dy * s, v = -dx * s + dy * c;
            return Math.Abs(u) <= width / 2 && Math.Abs(v) <= height / 2;
        }, r, g, b, ((int)(cx - reach), (int)(cy - reach), (int)(cx + reach) + 1, (int)(cy + reach) + 1));
    }

    /// <summary>实心圆。</summary>
    public VisionCaseCanvas Circle(double cx, double cy, double radius, double gray) => Circle(cx, cy, radius, gray, gray, gray);

    /// <summary>实心圆（彩色）。</summary>
    public VisionCaseCanvas Circle(double cx, double cy, double radius, double r, double g, double b) =>
        Fill((x, y) => (x - cx) * (x - cx) + (y - cy) * (y - cy) <= radius * radius, r, g, b,
            ((int)(cx - radius - 2), (int)(cy - radius - 2), (int)(cx + radius) + 3, (int)(cy + radius) + 3));

    /// <summary>圆环。</summary>
    public VisionCaseCanvas Ring(double cx, double cy, double inner, double outer, double gray) =>
        Fill((x, y) => { double d = (x - cx) * (x - cx) + (y - cy) * (y - cy); return d <= outer * outer && d >= inner * inner; }, gray, gray, gray,
            ((int)(cx - outer - 2), (int)(cy - outer - 2), (int)(cx + outer) + 3, (int)(cy + outer) + 3));

    /// <summary>粗线段。</summary>
    public VisionCaseCanvas Line(double x0, double y0, double x1, double y1, double thickness, double gray)
    {
        double dx = x1 - x0, dy = y1 - y0, length = Math.Sqrt(dx * dx + dy * dy);
        return Rect((x0 + x1) / 2, (y0 + y1) / 2, length, thickness, Math.Atan2(dy, dx) * 180 / Math.PI, gray);
    }

    /// <summary>加高斯噪声（固定种子，可复现）。</summary>
    public VisionCaseCanvas Noise(double sigma, int seed)
    {
        var random = new Random(seed);
        for (int i = 0; i < _r.Length; i++)
        {
            double n = Gaussian(random) * sigma;
            if (IsColor) { _r[i] += n; _g[i] += Gaussian(random) * sigma; _b[i] += Gaussian(random) * sigma; }
            else { _r[i] += n; _g[i] = _b[i] = _r[i]; }
        }
        return this;
    }

    /// <summary>乘以亮度分布（模拟光照不均）。</summary>
    public VisionCaseCanvas Shade(Func<int, int, double> factor)
    {
        for (int y = 0; y < Height; y++)
            for (int x = 0; x < Width; x++) { int i = y * Width + x; double f = factor(x, y); _r[i] *= f; _g[i] *= f; _b[i] *= f; }
        return this;
    }

    /// <summary>取出一块（模板）。</summary>
    public VisionCaseCanvas Crop(int x, int y, int width, int height)
    {
        var crop = IsColor ? new VisionCaseCanvas(width, height, 0, 0, 0) : new VisionCaseCanvas(width, height, 0);
        for (int row = 0; row < height; row++)
            for (int col = 0; col < width; col++)
            {
                int s = (y + row) * Width + x + col, d = row * width + col;
                crop._r[d] = _r[s]; crop._g[d] = _g[s]; crop._b[d] = _b[s];
            }
        return crop;
    }

    /// <summary>逐像素改写灰度（彩色画布三个通道同样改写）：参数为 x、y、原值。</summary>
    public VisionCaseCanvas Map(Func<int, int, double, double> map)
    {
        for (int y = 0; y < Height; y++)
            for (int x = 0; x < Width; x++)
            {
                int i = y * Width + x;
                _r[i] = map(x, y, _r[i]);
                if (IsColor) { _g[i] = map(x, y, _g[i]); _b[i] = map(x, y, _b[i]); } else _g[i] = _b[i] = _r[i];
            }
        return this;
    }

    /// <summary>高斯模糊（模拟失焦）。</summary>
    public VisionCaseCanvas Blur(double sigma)
    {
        int radius = Math.Max(1, (int)Math.Ceiling(sigma * 3));
        var kernel = Enumerable.Range(-radius, 2 * radius + 1).Select(k => Math.Exp(-k * k / (2 * sigma * sigma))).ToArray();
        double sum = kernel.Sum();
        for (int k = 0; k < kernel.Length; k++) kernel[k] /= sum;
        foreach (var channel in IsColor ? new[] { _r, _g, _b } : new[] { _r })
        {
            var temp = new double[channel.Length];
            for (int y = 0; y < Height; y++)
                for (int x = 0; x < Width; x++)
                {
                    double v = 0;
                    for (int k = -radius; k <= radius; k++) v += kernel[k + radius] * channel[y * Width + Math.Max(0, Math.Min(Width - 1, x + k))];
                    temp[y * Width + x] = v;
                }
            for (int y = 0; y < Height; y++)
                for (int x = 0; x < Width; x++)
                {
                    double v = 0;
                    for (int k = -radius; k <= radius; k++) v += kernel[k + radius] * temp[Math.Max(0, Math.Min(Height - 1, y + k)) * Width + x];
                    channel[y * Width + x] = v;
                }
        }
        if (!IsColor) { Array.Copy(_r, _g, _r.Length); Array.Copy(_r, _b, _r.Length); }
        return this;
    }

    /// <summary>某像素的灰度（彩色取红通道）。</summary>
    public double Gray(int x, int y) => _r[y * Width + x];

    /// <summary>复制一份。</summary>
    public VisionCaseCanvas Copy() => Crop(0, 0, Width, Height);

    /// <summary>保存：.bmp 存 24 位 BMP，其他存 PGM（灰度）或 PPM（彩色）。</summary>
    public string Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        if (path.EndsWith(".bmp", StringComparison.OrdinalIgnoreCase)) return SaveBitmap(path);
        using var stream = File.Create(path);
        var header = Encoding.ASCII.GetBytes($"{(IsColor ? "P6" : "P5")}\n{Width} {Height}\n255\n");
        stream.Write(header, 0, header.Length);
        var data = new byte[Width * Height * (IsColor ? 3 : 1)];
        for (int i = 0; i < _r.Length; i++)
        {
            if (IsColor) { data[i * 3] = Clamp(_r[i]); data[i * 3 + 1] = Clamp(_g[i]); data[i * 3 + 2] = Clamp(_b[i]); }
            else data[i] = Clamp(_r[i]);
        }
        stream.Write(data, 0, data.Length);
        return path;
    }

    private string SaveBitmap(string path)
    {
        int stride = (Width * 3 + 3) & ~3;
        var data = new byte[54 + stride * Height];
        void Int(int offset, int value) { data[offset] = (byte)value; data[offset + 1] = (byte)(value >> 8); data[offset + 2] = (byte)(value >> 16); data[offset + 3] = (byte)(value >> 24); }
        data[0] = (byte)'B'; data[1] = (byte)'M'; Int(2, data.Length); Int(10, 54); Int(14, 40); Int(18, Width); Int(22, Height);
        data[26] = 1; data[28] = 24; Int(34, stride * Height);
        for (int y = 0; y < Height; y++)
            for (int x = 0; x < Width; x++)
            {
                int i = y * Width + x, o = 54 + (Height - 1 - y) * stride + x * 3;
                data[o] = Clamp(_b[i]); data[o + 1] = Clamp(_g[i]); data[o + 2] = Clamp(_r[i]);
            }
        File.WriteAllBytes(path, data);
        return path;
    }

    private static byte Clamp(double v) => (byte)Math.Max(0, Math.Min(255, Math.Round(v)));
    internal static double Gaussian(Random random) => Math.Sqrt(-2 * Math.Log(1 - random.NextDouble())) * Math.Cos(2 * Math.PI * random.NextDouble());
}
