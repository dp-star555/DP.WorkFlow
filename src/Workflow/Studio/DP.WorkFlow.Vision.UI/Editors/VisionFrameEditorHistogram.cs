using DP.Vision;
using DP.Vision.Algorithms;
using DP.Vision.UI;

namespace DP.WorkFlow.Vision.UI;

/// <summary>
/// 帧编辑页的通用直方图工具：统计画布当前显示的图像（输入、结果或手动加载的图），范围可选整图、ROI、当前视野；
/// 在直方图上框选一段灰度后，可把这段灰度的像素在图上标出来，用于调阈值和看光照。所有视觉节点共用，节点不需要写代码。
/// 计算在后台线程进行，只有直方图页可见时才计算；结果通过 <see cref="HistogramChanged"/> 通知（可能在后台线程）。
/// </summary>
public sealed partial class VisionFrameEditorPageModel
{
    private IImageSource? _shownImage;
    private string? _shownFrameId;
    private RectD? _visibleRect;
    private string? _histogramKey, _rangeKey;
    private CancellationTokenSource? _histogramWork, _rangeWork;
    private RegionGeometry? _rangeRegion;
    private string? _rangeFrameId;
    private int _rangeVersion;
    private EVisionHistogramScope _histogramScope;
    private bool _histogramActive, _markRange = true;
    private (int Low, int High)? _histogramRange;
    private int _histogramChannel;

    /// <summary>直方图页可见时由平台视图置为 true；不可见时不计算。</summary>
    public bool HistogramActive
    {
        get => _histogramActive;
        set { lock (_gate) { _histogramActive = value; if (!value) _histogramKey = null; } }
    }

    /// <summary>可选的统计范围：可编辑ROI的节点多一项“ROI”。</summary>
    public IReadOnlyList<EVisionHistogramScope> HistogramScopes => CanEdit
        ? new[] { EVisionHistogramScope.Image, EVisionHistogramScope.Roi, EVisionHistogramScope.Visible }
        : new[] { EVisionHistogramScope.Image, EVisionHistogramScope.Visible };

    /// <summary>统计范围。</summary>
    public EVisionHistogramScope HistogramScope
    {
        get => _histogramScope;
        set { lock (_gate) { _histogramScope = value; ClearRangeLocked(); } }
    }

    /// <summary>框选和标出所用的通道（彩色：0 亮度、1 R、2 G、3 B；灰度只有 0）。</summary>
    public int HistogramChannel
    {
        get => _histogramChannel;
        set { lock (_gate) { if (_histogramChannel == value) return; _histogramChannel = Math.Max(0, value); _rangeKey = null; } }
    }

    /// <summary>是否把框选的灰度段在图上标出来。</summary>
    public bool MarkHistogramRange
    {
        get => _markRange;
        set { lock (_gate) { _markRange = value; _rangeKey = null; if (!value) DropRangeRegionLocked(); } }
    }

    /// <summary>最近一次的直方图；还没有算或没有图像时为空。</summary>
    public VisionHistogram? Histogram { get; private set; }

    /// <summary>直方图页的提示（没有图像、计算中、出错原因、框选结果）。</summary>
    public string HistogramStatus { get; private set; } = "还没有图像。";

    /// <summary>框选的灰度段（原始数值，含两端）；未框选为空。</summary>
    public (int Low, int High)? HistogramRange { get { lock (_gate) return _histogramRange; } }

    /// <summary>光标所在像素在各通道的值（与 <see cref="VisionHistogram.Channels"/> 对应）；光标不在图上时为空。</summary>
    public IReadOnlyList<int>? HoverValues { get; private set; }

    /// <summary>光标所在像素的原图坐标说明。</summary>
    public string HoverText { get; private set; } = "";

    /// <summary>直方图、框选结果或光标像素值变化时发生（可能在后台线程，平台视图自行切回 UI 线程）。</summary>
    public event EventHandler? HistogramChanged;

    /// <summary>设置框选的灰度段并在图上标出（若开启）。</summary>
    /// <param name="low">下限（原始数值）。</param><param name="high">上限（原始数值）。</param>
    public void SetHistogramRange(int low, int high)
    {
        lock (_gate) { _histogramRange = (Math.Min(low, high), Math.Max(low, high)); _rangeKey = null; }
        Raise();
    }

    /// <summary>取消框选。</summary>
    public void ClearHistogramRange()
    {
        lock (_gate) ClearRangeLocked();
        Raise();
    }

    /// <summary>画布光标移动时调用：读取该像素各通道的值，在直方图上画竖线。</summary>
    /// <param name="point">原图坐标；光标离开画布时为空。</param>
    public void HoverAt(PointD? point)
    {
        IReadOnlyList<int>? values = null; string text = "";
        lock (_gate)
        {
            if (point is { } p && _shownImage is { } image && !_disposed)
            {
                var info = image.Info;
                int x = (int)Math.Floor(p.X), y = (int)Math.Floor(p.Y);
                if (x >= 0 && y >= 0 && x < info.Width && y < info.Height)
                {
                    var pixel = new byte[info.BytesPerPixel];
                    image.CopyTo(y * info.Stride + x * info.BytesPerPixel, pixel, 0, pixel.Length);
                    values = PixelValues(info.Layout, pixel);
                    text = $"({x}, {y}) = " + (values.Count == 1 ? values[0].ToString() : $"亮度 {values[0]}  R {values[1]}  G {values[2]}  B {values[3]}");
                }
            }
        }
        if (Equals(text, HoverText)) return;
        HoverValues = values; HoverText = text;
        Raise();
    }

    /// <summary>由平台视图在每次刷新时调用：需要时在后台重算直方图和框选区域。</summary>
    /// <param name="visible">画布当前可见的原图范围。</param>
    public void UpdateHistogram(RectD? visible)
    {
        lock (_gate)
        {
            _visibleRect = visible;
            if (_disposed || !_histogramActive) return;
            if (_shownImage is null)
            {
                if (Histogram is null && HistogramStatus == "还没有图像。") return;
                Histogram = null; _histogramKey = null; HistogramStatus = "还没有图像。";
                RaiseLater();
                return;
            }
            var info = _shownImage.Info;
            string scopeKey;
            try { scopeKey = ScopeKeyLocked(info); }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { scopeKey = "error:" + ex.Message; }
            string key = $"{_shownFrameId}:{scopeKey}";
            if (key != _histogramKey)
            {
                _histogramKey = key; _rangeKey = null;
                StartHistogramLocked(key);
            }
            string rangeKey = $"{key}:{_histogramChannel}:{_histogramRange}:{_markRange}";
            if (rangeKey != _rangeKey)
            {
                _rangeKey = rangeKey;
                StartRangeLocked(rangeKey);
            }
        }
    }

    // 本页显示了新图像：保留像素供直方图和光标取值。
    private void RememberShown(IImageSource? image, string? frameId)
    {
        if (ReferenceEquals(image, _shownImage) && frameId == _shownFrameId) return;
        var next = image?.Retain();
        _shownImage?.Dispose();
        _shownImage = next; _shownFrameId = frameId;
        if (_rangeFrameId != frameId) DropRangeRegionLocked();
    }

    private string ScopeKeyLocked(ImageInfo info) => _histogramScope switch
    {
        EVisionHistogramScope.Visible => VisibleBounds(info) is { } b ? $"v:{b.X},{b.Y},{b.Width},{b.Height}" : "v:none",
        EVisionHistogramScope.Roi => $"r:{System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(Editor.Document)}",
        _ => "i"
    };

    private PixelBounds? VisibleBounds(ImageInfo info)
    {
        if (_visibleRect is not { } r) return new PixelBounds(0, 0, info.Width, info.Height);
        int x0 = (int)Math.Max(0, Math.Floor(r.X)), y0 = (int)Math.Max(0, Math.Floor(r.Y));
        int x1 = (int)Math.Min(info.Width, Math.Ceiling(r.Right)), y1 = (int)Math.Min(info.Height, Math.Ceiling(r.Bottom));
        return x1 > x0 && y1 > y0 ? new PixelBounds(x0, y0, x1 - x0, y1 - y0) : null;
    }

    // 解析当前范围：矩形 + 可选区域 + 说明。
    private (PixelBounds Bounds, RegionGeometry? Region, string Text) ResolveScopeLocked(ImageInfo info)
    {
        var whole = new PixelBounds(0, 0, info.Width, info.Height);
        switch (_histogramScope)
        {
            case EVisionHistogramScope.Visible:
                var visible = VisibleBounds(info) ?? throw new InvalidOperationException("当前视野里没有图像。");
                return (visible, null, $"当前视野 {visible.Width}×{visible.Height}（{visible.X}, {visible.Y}）");
            case EVisionHistogramScope.Roi:
                if (Editor.Document.Rois.Count == 0) return (whole, null, $"ROI：还没画ROI，按整图 {info.Width}×{info.Height}");
                var region = Editor.Document.ToRegion(info.Width, info.Height);
                if (region.AreaPixels == 0) throw new InvalidOperationException("ROI 的有效区域为空。");
                return (whole, region, $"ROI 有效区域 {region.AreaPixels} 像素");
            default:
                return (whole, null, $"整图 {info.Width}×{info.Height}");
        }
    }

    private void StartHistogramLocked(string key)
    {
        _histogramWork?.Cancel();
        var work = _histogramWork = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        var image = _shownImage!.Retain(); string frameId = _shownFrameId ?? "";
        (PixelBounds Bounds, RegionGeometry? Region, string Text) scope;
        try { scope = ResolveScopeLocked(image.Info); }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            image.Dispose(); Histogram = null; HistogramStatus = ex.Message; RaiseLater(); return;
        }
        HistogramStatus = "正在统计…";
        Task.Run(() =>
        {
            try
            {
                var result = VisionHistogram.Compute(image, frameId, scope.Bounds, scope.Region, scope.Text, work.Token);
                lock (_gate)
                {
                    if (_disposed || _histogramKey != key) return;
                    Histogram = result;
                    if (_histogramChannel >= result.Channels.Count) _histogramChannel = 0;
                    HistogramStatus = $"{result.ScopeText}；{result.Channels[0].Count} 像素；{result.Milliseconds:F1} ms";
                }
                Raise();
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            {
                lock (_gate) { if (_histogramKey != key) return; Histogram = null; HistogramStatus = ex.Message; }
                Raise();
            }
            finally { image.Dispose(); }
        });
    }

    private void StartRangeLocked(string key)
    {
        _rangeWork?.Cancel(); _rangeWork = null;
        if (_histogramRange is not { } range || !_markRange) { DropRangeRegionLocked(); return; }
        var work = _rangeWork = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        var image = _shownImage!.Retain(); string? frameId = _shownFrameId; int channel = _histogramChannel;
        (PixelBounds Bounds, RegionGeometry? Region, string Text) scope;
        try { scope = ResolveScopeLocked(image.Info); }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { image.Dispose(); DropRangeRegionLocked(); return; }
        Task.Run(() =>
        {
            try
            {
                var region = VisionHistogram.SelectRange(image, scope.Bounds, scope.Region, channel, range.Low, range.High, work.Token);
                lock (_gate)
                {
                    if (_disposed || _rangeKey != key) return;
                    _rangeRegion = region; _rangeFrameId = frameId; _rangeVersion++; _lastKey = null;
                }
                Raise();
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            {
                lock (_gate) { if (_rangeKey != key) return; DropRangeRegionLocked(); HistogramStatus = ex.Message; }
                Raise();
            }
            finally { image.Dispose(); }
        });
    }

    private void ClearRangeLocked() { _histogramRange = null; _rangeKey = null; DropRangeRegionLocked(); }

    private void DropRangeRegionLocked()
    {
        if (_rangeRegion is null) return;
        _rangeRegion = null; _rangeFrameId = null; _rangeVersion++; _lastKey = null;
    }

    // 图层：框选灰度段的像素用半透明青色铺在图上；只画在同一帧上。
    private CanvasLayer? HistogramRangeLayer(string frameId)
    {
        if (_rangeRegion is not { } region || _rangeFrameId != frameId || _histogramRange is not { } range) return null;
        return new CanvasLayer("histogram-range", ELayerKind.Annotation,
            new[] { new Visual("histogram-range", region, 0x6022D3EE, $"灰度 {range.Low}~{range.High}：{region.AreaPixels} 像素") }, 15, name: "直方图选中灰度");
    }

    private static IReadOnlyList<int> PixelValues(EPixelLayout layout, byte[] p) => layout switch
    {
        EPixelLayout.Gray8 => new[] { (int)p[0] },
        EPixelLayout.Gray16 => new[] { p[0] | p[1] << 8 },
        EPixelLayout.Bgr24 or EPixelLayout.Bgra32 => LumaRgb(p[2], p[1], p[0]),
        _ => LumaRgb(p[0], p[1], p[2])
    };

    private static int[] LumaRgb(int r, int g, int b) => new[] { (r * 4899 + g * 9617 + b * 1868 + 8192) >> 14, r, g, b };

    private void Raise() => HistogramChanged?.Invoke(this, EventArgs.Empty);
    // 在锁内改了状态：锁外再通知，避免订阅方回调时重入。
    private void RaiseLater() => Task.Run(Raise);

    private void DisposeHistogram()
    {
        _histogramWork?.Cancel(); _rangeWork?.Cancel();
        _shownImage?.Dispose(); _shownImage = null; _rangeRegion = null;
    }
}
