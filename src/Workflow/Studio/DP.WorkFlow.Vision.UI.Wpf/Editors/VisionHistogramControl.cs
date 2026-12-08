using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace DP.WorkFlow.Vision.UI.Wpf;

/// <summary>
/// 所有视觉节点共用的左侧“直方图”页：统计画布当前显示的图像（整图 / ROI / 当前视野），
/// 在直方图上按住左键拖动框选灰度段，图上用青色标出这段灰度的像素；双击或右键取消框选。
/// 光标在画布上移动时，直方图上的黄线指出该像素的值。
/// </summary>
internal sealed class VisionHistogramControl : DockPanel
{
    private readonly VisionFrameEditorPageModel _model;
    private readonly ComboBox _scope = new() { MinWidth = 110, Height = 28, Margin = new Thickness(0, 0, 6, 0), VerticalContentAlignment = VerticalAlignment.Center };
    private readonly ComboBox _channel = new() { MinWidth = 80, Height = 28, Margin = new Thickness(0, 0, 6, 0), VerticalContentAlignment = VerticalAlignment.Center };
    private readonly CheckBox _log = new() { Content = "对数", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
    private readonly CheckBox _mark = new() { Content = "在图上标出", IsChecked = true, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _info = new() { Margin = new Thickness(2, 6, 2, 2), TextWrapping = TextWrapping.Wrap, MinHeight = 110 };
    private readonly HistogramChart _chart;
    private VisionHistogram? _shown;
    private bool _syncing;

    public VisionHistogramControl(VisionFrameEditorPageModel model)
    {
        _model = model;
        _chart = new HistogramChart(this) { MinHeight = 140 };
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
        bar.Children.Add(_scope); bar.Children.Add(_channel); bar.Children.Add(_log); bar.Children.Add(_mark);
        SetDock(bar, Dock.Top); Children.Add(bar);
        SetDock(_info, Dock.Bottom); Children.Add(_info);
        Children.Add(_chart);
        foreach (var scope in model.HistogramScopes)
            _scope.Items.Add(new ComboBoxItem { Content = scope switch { EVisionHistogramScope.Roi => "ROI", EVisionHistogramScope.Visible => "当前视野", _ => "整图" }, Tag = scope });
        _scope.SelectedIndex = 0;
        _scope.SelectionChanged += (_, _) =>
        {
            if (_syncing || _scope.SelectedItem is not ComboBoxItem { Tag: EVisionHistogramScope scope }) return;
            _model.HistogramScope = scope; Reload();
        };
        _channel.SelectionChanged += (_, _) =>
        {
            if (_syncing) return;
            _model.HistogramChannel = Math.Max(0, Channel);
            _model.ClearHistogramRange();
        };
        _log.Click += (_, _) => _chart.InvalidateVisual();
        _mark.Click += (_, _) => _model.MarkHistogramRange = _mark.IsChecked == true;
        IsVisibleChanged += (_, _) => _model.HistogramActive = IsVisible;
        Loaded += (_, _) => { _model.HistogramChanged -= OnChanged; _model.HistogramChanged += OnChanged; Reload(); };
        Unloaded += (_, _) => { _model.HistogramChanged -= OnChanged; _model.HistogramActive = false; };
        Reload();
    }

    internal int Channel => VisionHistogramPresenter.ChannelOf(_shown, _channel.SelectedIndex);
    internal bool Logarithmic => _log.IsChecked == true;
    internal VisionHistogram? Shown => _shown;
    internal VisionFrameEditorPageModel Model => _model;
    internal void ShowBin(string text) => _info.Text = Info() + (text.Length > 0 ? Environment.NewLine + text : "");

    private void OnChanged(object? sender, EventArgs e) => Dispatcher.BeginInvoke(new Action(Reload));

    private void Reload()
    {
        var histogram = _model.Histogram;
        if (!ReferenceEquals(histogram, _shown))
        {
            var oldChoices = VisionHistogramPresenter.ChannelChoices(_shown);
            var choices = VisionHistogramPresenter.ChannelChoices(histogram);
            _shown = histogram;
            if (!oldChoices.SequenceEqual(choices) || _channel.Items.Count == 0)
            {
                _syncing = true;
                try { _channel.Items.Clear(); foreach (var c in choices) _channel.Items.Add(c); _channel.SelectedIndex = 0; }
                finally { _syncing = false; }
            }
        }
        _info.Text = Info();
        _chart.InvalidateVisual();
    }

    private string Info()
    {
        var lines = new List<string> { _model.HistogramStatus };
        if (_shown is { } h)
        {
            lines.Add(VisionHistogramPresenter.StatisticsText(h, Channel));
            if (_model.HistogramRange is { } range) lines.Add(VisionHistogramPresenter.RangeText(h, _model.HistogramChannel, range));
        }
        if (_model.HoverText.Length > 0) lines.Add("光标 " + _model.HoverText);
        return string.Join(Environment.NewLine, lines);
    }

    /// <summary>直方图绘图区：柱状（单通道）或折线（全部通道），框选、光标值、均值线。</summary>
    private sealed class HistogramChart : FrameworkElement
    {
        private static readonly Brush Band = Frozen(new SolidColorBrush(Color.FromArgb(60, 0x22, 0xD3, 0xEE)));
        private static readonly Pen Border = Frozen(new Pen(Frozen(new SolidColorBrush(Color.FromRgb(0x94, 0xA3, 0xB8))), 1));
        private static readonly Pen Mean = Frozen(new Pen(Frozen(new SolidColorBrush(Color.FromRgb(0x3B, 0x82, 0xF6))), 1) { DashStyle = DashStyles.Dash });
        private readonly VisionHistogramControl _owner;
        private int? _dragFrom, _dragTo;

        public HistogramChart(VisionHistogramControl owner) { _owner = owner; Focusable = false; }

        private Rect Plot => new(8, 8, Math.Max(1, ActualWidth - 16), Math.Max(1, ActualHeight - 28));

        protected override void OnRender(DrawingContext dc)
        {
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, ActualWidth, ActualHeight)); // 整个区域都能接收鼠标。
            var plot = Plot;
            dc.DrawRectangle(null, Border, plot);
            double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            if (_owner.Shown is not { } h)
            {
                var hint = Text(_owner.Model.HistogramStatus, dpi);
                hint.MaxTextWidth = Math.Max(1, plot.Width - 8);
                dc.DrawText(hint, new Point(plot.X + 4, plot.Y + plot.Height / 2 - hint.Height / 2));
                return;
            }
            int channel = _owner.Channel;
            long peak = VisionHistogramPresenter.Peak(h, channel);
            double bin = plot.Width / 256;
            double X(int i) => plot.X + i * bin;
            double Y(long n) => plot.Bottom - VisionHistogramPresenter.Height(n, peak, _owner.Logarithmic) * (plot.Height - 2);

            (int From, int To)? band = _dragFrom is { } a && _dragTo is { } b ? (Math.Min(a, b), Math.Max(a, b))
                : _owner.Model.HistogramRange is { } r ? (VisionHistogramPresenter.BinOf(h, r.Low), VisionHistogramPresenter.BinOf(h, r.High)) : null;
            if (band is { } s) dc.DrawRectangle(Band, null, new Rect(X(s.From), plot.Y, (s.To - s.From + 1) * bin, plot.Height));

            if (channel >= 0)
            {
                var c = h.Channels[channel];
                var geometry = new StreamGeometry();
                using (var g = geometry.Open())
                    for (int i = 0; i < 256; i++)
                    {
                        long n = c.Counts[i];
                        if (n == 0) continue;
                        double top = Y(n);
                        g.BeginFigure(new Point(X(i), plot.Bottom), true, true);
                        g.PolyLineTo(new[] { new Point(X(i), top), new Point(X(i) + Math.Max(1, bin), top), new Point(X(i) + Math.Max(1, bin), plot.Bottom) }, false, false);
                    }
                geometry.Freeze();
                dc.DrawGeometry(Frozen(new SolidColorBrush(ToColor(c.Color))), null, geometry);
                if (!double.IsNaN(c.Mean))
                {
                    double x = plot.X + c.Mean / (h.MaximumValue + 1) * plot.Width;
                    dc.DrawLine(Mean, new Point(x, plot.Y), new Point(x, plot.Bottom));
                }
            }
            else
                foreach (var c in h.Channels)
                {
                    var line = new StreamGeometry();
                    using (var g = line.Open())
                    {
                        g.BeginFigure(new Point(X(0) + bin / 2, Y(c.Counts[0])), false, false);
                        g.PolyLineTo(Enumerable.Range(1, 255).Select(i => new Point(X(i) + bin / 2, Y(c.Counts[i]))).ToList(), true, false);
                    }
                    line.Freeze();
                    dc.DrawGeometry(null, Frozen(new Pen(Frozen(new SolidColorBrush(ToColor(c.Color))), 1.5)), line);
                }

            if (_owner.Model.HoverValues is { } values && values.Count == h.Channels.Count)
                for (int i = 0; i < values.Count; i++)
                {
                    if (channel >= 0 && i != channel) continue;
                    var color = channel >= 0 ? Color.FromRgb(0xFF, 0xCC, 0x00) : ToColor(h.Channels[i].Color);
                    double x = X(VisionHistogramPresenter.BinOf(h, values[i])) + bin / 2;
                    dc.DrawLine(Frozen(new Pen(Frozen(new SolidColorBrush(color)), 2)), new Point(x, plot.Y), new Point(x, plot.Bottom));
                }

            var zero = Text("0", dpi); var mid = Text(((h.MaximumValue + 1) / 2).ToString(CultureInfo.InvariantCulture), dpi);
            var max = Text(h.MaximumValue.ToString(CultureInfo.InvariantCulture), dpi);
            dc.DrawText(zero, new Point(plot.X, plot.Bottom + 2));
            dc.DrawText(mid, new Point(plot.X + plot.Width / 2 - mid.Width / 2, plot.Bottom + 2));
            dc.DrawText(max, new Point(plot.Right - max.Width, plot.Bottom + 2));
        }

        private FormattedText Text(string text, double dpi) => new(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface(System.Windows.Documents.TextElement.GetFontFamily(_owner), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal), 11, Brushes.Gray, dpi);

        private static Color ToColor(uint argb) => Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb);
        private static T Frozen<T>(T value) where T : Freezable { value.Freeze(); return value; }

        private int BinAt(Point p) => VisionHistogramPresenter.BinAt(p.X - Plot.X, Plot.Width);

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonDown(e);
            if (_owner.Shown is null) return;
            if (e.ClickCount == 2) { _dragFrom = _dragTo = null; _owner.Model.ClearHistogramRange(); return; }
            _dragFrom = _dragTo = BinAt(e.GetPosition(this)); CaptureMouse(); InvalidateVisual();
        }

        protected override void OnMouseRightButtonDown(MouseButtonEventArgs e)
        {
            base.OnMouseRightButtonDown(e);
            _owner.Model.ClearHistogramRange();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (_owner.Shown is not { } h) return;
            int bin = BinAt(e.GetPosition(this));
            if (_dragFrom is not null) { _dragTo = bin; InvalidateVisual(); }
            _owner.ShowBin(VisionHistogramPresenter.BinText(h, _owner.Channel, bin));
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonUp(e);
            ReleaseMouseCapture();
            if (_dragFrom is not { } from || _dragTo is not { } to || _owner.Shown is not { } h) return;
            _dragFrom = _dragTo = null;
            var (low, high) = VisionHistogramPresenter.ValuesOf(h, from, to);
            _owner.Model.HistogramChannel = Math.Max(0, _owner.Channel);
            _owner.Model.SetHistogramRange(low, high);
        }

        protected override void OnMouseLeave(MouseEventArgs e)
        {
            base.OnMouseLeave(e);
            _owner.ShowBin("");
        }
    }
}
