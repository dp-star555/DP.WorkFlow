using System.Globalization;
using DP.Vision;
using DP.Vision.UI;

namespace DP.WorkFlow.Vision.UI;

/// <summary>截面曲线的一个刻度。</summary>
/// <param name="Value">数值。</param><param name="Position">屏幕坐标（X 轴为横坐标，Y 轴为纵坐标）。</param><param name="Text">标签。</param>
public sealed record VisionProfileChartTick(double Value, double Position, string Text);

/// <summary>
/// 截面曲线的平台无关布局：绘图区、按无效采样断开的折线、刻度、最高/最低点和悬停查找。WinForms/WPF 只负责按布局画线。
/// 点数远多于绘图区像素时按像素列取最小/最大值抽样，曲线形状（含尖峰）不丢失。
/// </summary>
public sealed class VisionProfileChart
{
    private readonly IReadOnlyList<WorkflowProfilePoint> _points;
    private readonly double _xMin, _xMax, _yMin, _yMax;

    private VisionProfileChart(IReadOnlyList<WorkflowProfilePoint> points, double width, double height, string unit)
    {
        _points = points;
        Unit = unit ?? "";
        const double left = 58, right = 10, top = 10, bottom = 26;
        Plot = (left, top, Math.Max(1, width - left - right), Math.Max(1, height - top - bottom));
        double lo = double.PositiveInfinity, hi = double.NegativeInfinity;
        int lowest = -1, highest = -1;
        for (int i = 0; i < points.Count; i++)
        {
            double h = points[i].Height;
            if (double.IsNaN(h) || double.IsInfinity(h)) continue;
            if (h < lo) { lo = h; lowest = i; }
            if (h > hi) { hi = h; highest = i; }
        }
        Lowest = lowest; Highest = highest;
        _xMin = points.Count == 0 ? 0 : points[0].Distance;
        _xMax = points.Count == 0 ? 1 : points[points.Count - 1].Distance;
        if (!(_xMax > _xMin)) _xMax = _xMin + 1;
        if (lowest < 0) { lo = 0; hi = 1; }
        double pad = hi > lo ? (hi - lo) * .08 : Math.Max(Math.Abs(hi) * .05, 1e-3);
        _yMin = lo - pad; _yMax = hi + pad;
        XTicks = Ticks(_xMin, _xMax, Math.Max(2, (int)(Plot.Width / 80)), X);
        YTicks = Ticks(_yMin, _yMax, Math.Max(2, (int)(Plot.Height / 40)), Y);
        Lines = BuildLines();
    }

    /// <summary>绘图区（左、上、宽、高）。</summary>
    public (double Left, double Top, double Width, double Height) Plot { get; }
    /// <summary>折线，无效采样处断开。</summary>
    public IReadOnlyList<IReadOnlyList<PointD>> Lines { get; }
    /// <summary>横轴刻度（距离）。</summary>
    public IReadOnlyList<VisionProfileChartTick> XTicks { get; }
    /// <summary>纵轴刻度（高度）。</summary>
    public IReadOnlyList<VisionProfileChartTick> YTicks { get; }
    /// <summary>最低采样序号，没有有效采样时为 -1。</summary>
    public int Lowest { get; }
    /// <summary>最高采样序号，没有有效采样时为 -1。</summary>
    public int Highest { get; }
    /// <summary>高度单位。</summary>
    public string Unit { get; }
    /// <summary>采样数。</summary>
    public int Count => _points.Count;

    /// <summary>生成布局。</summary>
    /// <param name="points">截面采样。</param><param name="width">控件宽。</param><param name="height">控件高。</param><param name="unit">单位。</param>
    public static VisionProfileChart Build(IReadOnlyList<WorkflowProfilePoint> points, double width, double height, string unit) =>
        new(points ?? throw new ArgumentNullException(nameof(points)), width, height, unit);

    /// <summary>“距离—高度”坐标在屏幕上的位置（不裁剪）。</summary>
    /// <param name="distance">沿截面距离。</param><param name="height">高度。</param>
    public PointD Map(double distance, double height) => new(X(distance), Y(height));

    /// <summary>采样点在屏幕上的位置；无效采样为空。</summary>
    /// <param name="index">采样序号。</param>
    public PointD? Locate(int index)
    {
        if (index < 0 || index >= _points.Count) return null;
        var p = _points[index];
        return double.IsNaN(p.Height) || double.IsInfinity(p.Height) ? null : new PointD(X(p.Distance), Y(p.Height));
    }

    /// <summary>屏幕横坐标对应的最近采样；绘图区外为空。</summary>
    /// <param name="x">屏幕横坐标。</param>
    public int? HitTest(double x)
    {
        if (_points.Count == 0 || x < Plot.Left - 4 || x > Plot.Left + Plot.Width + 4) return null;
        double d = _xMin + (x - Plot.Left) / Plot.Width * (_xMax - _xMin);
        int lo = 0, hi = _points.Count - 1;
        while (lo < hi) { int mid = (lo + hi) / 2; if (_points[mid].Distance < d) lo = mid + 1; else hi = mid; }
        if (lo > 0 && d - _points[lo - 1].Distance < _points[lo].Distance - d) lo--;
        return lo;
    }

    /// <summary>采样的说明文字。</summary>
    /// <param name="index">采样序号。</param>
    public string Describe(int index)
    {
        if (index < 0 || index >= _points.Count) return "";
        var p = _points[index];
        return string.Format(CultureInfo.InvariantCulture, "#{0}  距离 {1:G5}  高度 {2}  (x {3:F1}, y {4:F1})", index, p.Distance,
            double.IsNaN(p.Height) ? "无效" : p.Height.ToString("G6", CultureInfo.InvariantCulture) + Unit, p.Position.X, p.Position.Y);
    }

    private double X(double distance) => Plot.Left + (distance - _xMin) / (_xMax - _xMin) * Plot.Width;
    private double Y(double height) => Plot.Top + (_yMax - height) / (_yMax - _yMin) * Plot.Height;

    private IReadOnlyList<IReadOnlyList<PointD>> BuildLines()
    {
        var lines = new List<IReadOnlyList<PointD>>();
        var current = new List<PointD>();
        // 每个像素列最多保留首、最小、最大、尾四个点：百万采样也只画几千段线，尖峰仍保留。
        int column = int.MinValue; double min = 0, max = 0; int firstI = 0, lastI = 0, minI = 0, maxI = 0;
        void FlushColumn()
        {
            if (column == int.MinValue) return;
            foreach (int i in new[] { firstI, minI, maxI, lastI }.Distinct().OrderBy(i => i))
                current.Add(new PointD(X(_points[i].Distance), Y(_points[i].Height)));
            column = int.MinValue;
        }
        void FlushLine()
        {
            FlushColumn();
            if (current.Count >= 2) lines.Add(current.ToArray());
            else if (current.Count == 1) lines.Add(new[] { current[0], new PointD(current[0].X + 1, current[0].Y) });
            current.Clear();
        }
        for (int i = 0; i < _points.Count; i++)
        {
            double h = _points[i].Height;
            if (double.IsNaN(h) || double.IsInfinity(h)) { FlushLine(); continue; }
            int c = (int)Math.Floor(X(_points[i].Distance));
            if (c != column)
            {
                FlushColumn();
                column = c; min = max = h; firstI = lastI = minI = maxI = i;
                continue;
            }
            lastI = i;
            if (h < min) { min = h; minI = i; }
            if (h > max) { max = h; maxI = i; }
        }
        FlushLine();
        return lines;
    }

    private static IReadOnlyList<VisionProfileChartTick> Ticks(double min, double max, int count, Func<double, double> map)
    {
        double span = max - min;
        if (!(span > 0) || double.IsInfinity(span)) return Array.Empty<VisionProfileChartTick>();
        double raw = span / count, magnitude = Math.Pow(10, Math.Floor(Math.Log10(raw))), norm = raw / magnitude;
        double step = (norm < 1.5 ? 1 : norm < 3 ? 2 : norm < 7 ? 5 : 10) * magnitude;
        var ticks = new List<VisionProfileChartTick>();
        for (double v = Math.Ceiling(min / step) * step; v <= max + step * 1e-9 && ticks.Count < 50; v += step)
        {
            double value = Math.Abs(v) < step * 1e-9 ? 0 : v;
            ticks.Add(new VisionProfileChartTick(value, map(value), value.ToString("G4", CultureInfo.InvariantCulture)));
        }
        return ticks;
    }
}

/// <summary>带截面曲线的节点（截面轮廓、间隙面差）的图像页专用部分：左侧“截面曲线”分页；悬停曲线时在图上标出对应位置。</summary>
public sealed class VisionProfileExtension : VisionFrameEditorExtension
{
    private int? _hover;
    private PointD? _hoverPoint;

    /// <summary>挂到页面上。</summary>
    /// <param name="page">所属页面。</param>
    public VisionProfileExtension(VisionFrameEditorPageModel page) : base(page) { }

    /// <summary>最近一次运行的截面（本窗口运行优先）；没有时为空。</summary>
    public IWorkflowHeightProfileFact? Profile => Page.LatestFacts() as IWorkflowHeightProfileFact;

    /// <summary>运行结果变化。处理器可能在页面锁内被调用，界面应异步刷新。</summary>
    public event EventHandler? ProfileChanged;

    /// <summary>曲线上悬停的采样序号。</summary>
    public int? Hover => _hover;

    /// <inheritdoc/>
    public override string Key => _hover?.ToString(CultureInfo.InvariantCulture) ?? "";

    /// <inheritdoc/>
    public override void OnResults() => ProfileChanged?.Invoke(this, EventArgs.Empty);

    /// <summary>设置悬停采样，图上的标记随之移动（界面线程调用，不在页面锁内）。</summary>
    /// <param name="index">采样序号；为空表示不标。</param>
    public void SetHover(int? index)
    {
        var points = index is null ? null : Profile?.Points;
        if (points is null || index < 0 || index >= points.Count) index = null;
        if (index == _hover) return;
        _hover = index;
        _hoverPoint = index is int i ? points![i].Position : null;
        Page.InvalidatePreview();
    }

    /// <inheritdoc/>
    public override IEnumerable<CanvasLayer> Layers(int view)
    {
        // 在页面锁内调用：只用 SetHover 时记下的位置，不回读页面结果。
        if (_hover is not int index || _hoverPoint is not PointD p) return Array.Empty<CanvasLayer>();
        const double arm = 6;
        var visuals = new[]
        {
            new Visual("profile-hover-h", new ContourGeometry(new[] { new PointD(p.X - arm, p.Y), new PointD(p.X + arm, p.Y) }), VisionColors.Cyan),
            new Visual("profile-hover-v", new ContourGeometry(new[] { new PointD(p.X, p.Y - arm), new PointD(p.X, p.Y + arm) }), VisionColors.Cyan, $"#{index}"),
        };
        return new[] { new CanvasLayer("profile-hover", ELayerKind.Annotation, visuals, 6, name: "截面采样") };
    }
}
