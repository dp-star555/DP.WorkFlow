using DP.Vision;
using ModernUI.WinForms;

namespace DP.WorkFlow.Vision.UI.WinForms;

/// <summary>
/// 所有视觉节点共用的左侧“直方图”页：统计画布当前显示的图像（整图 / ROI / 当前视野），
/// 在直方图上按住左键拖动框选灰度段，图上用青色标出这段灰度的像素；双击或右键取消框选。
/// 光标在画布上移动时，直方图上的黄线指出该像素的值。
/// </summary>
internal sealed class VisionHistogramControl : UserControl
{
    private static ModernTheme Theme => DP.WorkFlow.UI.WinForms.WorkflowWinFormsTheme.Modern;
    private readonly VisionFrameEditorPageModel _model;
    private readonly ModernSelect _scope = new() { Size = new Size(120, 30), Theme = Theme, DropDownAnimationDuration = 0 };
    private readonly ModernSelect _channel = new() { Size = new Size(90, 30), Theme = Theme, DropDownAnimationDuration = 0 };
    private readonly ModernCheckbox _log = new() { Text = "对数", Width = 70, Theme = Theme };
    private readonly ModernCheckbox _mark = new() { Text = "在图上标出", Width = 110, Theme = Theme, Checked = true };
    private readonly HistogramChart _chart;
    private readonly Label _info = new() { Dock = DockStyle.Bottom, Height = 132, AutoEllipsis = true, Padding = new Padding(4) };
    private VisionHistogram? _shown;
    private bool _syncing;

    public VisionHistogramControl(VisionFrameEditorPageModel model)
    {
        _model = model;
        _chart = new HistogramChart(this) { Dock = DockStyle.Fill };
        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 40, WrapContents = false, Padding = new Padding(0, 2, 0, 2) };
        bar.Controls.AddRange(new Control[] { _scope, _channel, _log, _mark });
        Controls.Add(_chart); Controls.Add(_info); Controls.Add(bar);
        foreach (var scope in model.HistogramScopes) _scope.Items.Add(new Choice<EVisionHistogramScope>(scope, ScopeText(scope)));
        _scope.SelectedIndex = 0;
        _scope.SelectedIndexChanged += (_, _) =>
        {
            if (_syncing || _scope.SelectedItem is not Choice<EVisionHistogramScope> choice) return;
            _model.HistogramScope = choice.Value; Reload();
        };
        _channel.SelectedIndexChanged += (_, _) =>
        {
            if (_syncing) return;
            _model.HistogramChannel = Math.Max(0, Channel);
            _model.ClearHistogramRange();
        };
        _log.CheckedChanged += (_, _) => _chart.Invalidate();
        _mark.CheckedChanged += (_, _) => _model.MarkHistogramRange = _mark.Checked;
        _model.HistogramChanged += OnChanged;
        VisibleChanged += (_, _) => _model.HistogramActive = Visible;
        Reload();
    }

    /// <summary>当前显示的通道：-1 为全部。</summary>
    internal int Channel => VisionHistogramPresenter.ChannelOf(_shown, _channel.SelectedIndex);
    internal bool Logarithmic => _log.Checked;
    internal VisionHistogram? Shown => _shown;
    internal VisionFrameEditorPageModel Model => _model;
    internal void ShowBin(string text) { _info.Text = Info() + (text.Length > 0 ? Environment.NewLine + text : ""); }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { _model.HistogramChanged -= OnChanged; _model.HistogramActive = false; }
        base.Dispose(disposing);
    }

    private void OnChanged(object? sender, EventArgs e)
    {
        if (IsDisposed || !IsHandleCreated) return;
        BeginInvoke(new Action(Reload));
    }

    private void Reload()
    {
        if (IsDisposed) return;
        var histogram = _model.Histogram;
        if (!ReferenceEquals(histogram, _shown))
        {
            var oldChoices = VisionHistogramPresenter.ChannelChoices(_shown);
            var choices = VisionHistogramPresenter.ChannelChoices(histogram);
            _shown = histogram;
            if (!oldChoices.SequenceEqual(choices) || _channel.Items.Count == 0)
            {
                _syncing = true;
                try { _channel.Items.Clear(); _channel.Items.AddRange(choices.Cast<object>().ToArray()); _channel.SelectedIndex = 0; }
                finally { _syncing = false; }
            }
        }
        _info.Text = Info();
        _chart.Invalidate();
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

    private static string ScopeText(EVisionHistogramScope scope) => scope switch
    {
        EVisionHistogramScope.Roi => "ROI",
        EVisionHistogramScope.Visible => "当前视野",
        _ => "整图"
    };

    private sealed record Choice<T>(T Value, string Text)
    {
        public override string ToString() => Text;
    }

    /// <summary>直方图绘图区：柱状（单通道）或折线（全部通道），框选、光标值、均值线。</summary>
    private sealed class HistogramChart : Control
    {
        private readonly VisionHistogramControl _owner;
        private int? _dragFrom, _dragTo;

        public HistogramChart(VisionHistogramControl owner)
        {
            _owner = owner;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            MinimumSize = new Size(120, 120);
        }

        private Rectangle Plot => new(8, 8, Math.Max(1, Width - 16), Math.Max(1, Height - 28));

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Theme.Container);
            var plot = Plot;
            using var border = new Pen(Theme.Border);
            g.DrawRectangle(border, plot);
            using var text = new SolidBrush(Theme.TextSecondary);
            if (_owner.Shown is not { } h)
            {
                TextRenderer.DrawText(g, _owner.Model.HistogramStatus, Font, plot, Theme.TextSecondary, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak);
                return;
            }
            int channel = _owner.Channel;
            long peak = VisionHistogramPresenter.Peak(h, channel);
            float binWidth = plot.Width / 256f;
            float X(int bin) => plot.X + bin * binWidth;
            float Y(long count) => plot.Bottom - (float)(VisionHistogramPresenter.Height(count, peak, _owner.Logarithmic) * (plot.Height - 2));

            // 框选段：拖动中用拖动范围，否则用模型里已确认的范围。
            (int From, int To)? band = _dragFrom is { } a && _dragTo is { } b ? (Math.Min(a, b), Math.Max(a, b))
                : _owner.Model.HistogramRange is { } r ? (VisionHistogramPresenter.BinOf(h, r.Low), VisionHistogramPresenter.BinOf(h, r.High)) : null;
            if (band is { } s)
            {
                using var fill = new SolidBrush(Color.FromArgb(60, 0x22, 0xD3, 0xEE));
                g.FillRectangle(fill, X(s.From), plot.Y, (s.To - s.From + 1) * binWidth, plot.Height);
            }

            if (channel >= 0)
            {
                var c = h.Channels[channel];
                using var bar = new SolidBrush(Color.FromArgb(unchecked((int)c.Color)));
                for (int i = 0; i < 256; i++)
                {
                    long n = c.Counts[i];
                    if (n == 0) continue;
                    float top = Y(n);
                    g.FillRectangle(bar, X(i), top, Math.Max(1f, binWidth), plot.Bottom - top);
                }
                DrawMean(g, plot, h, c);
            }
            else
            {
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                foreach (var c in h.Channels)
                {
                    using var pen = new Pen(Color.FromArgb(unchecked((int)c.Color)), 1.5f);
                    g.DrawLines(pen, Enumerable.Range(0, 256).Select(i => new PointF(X(i) + binWidth / 2, Y(c.Counts[i]))).ToArray());
                }
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.Default;
            }

            // 光标所在像素的值：黄线（全部通道时每个通道一条，颜色同通道）。
            if (_owner.Model.HoverValues is { } values && values.Count == h.Channels.Count)
                for (int i = 0; i < values.Count; i++)
                {
                    if (channel >= 0 && i != channel) continue;
                    var color = channel >= 0 ? Color.FromArgb(0xFF, 0xCC, 0x00) : Color.FromArgb(unchecked((int)h.Channels[i].Color));
                    using var pen = new Pen(color, 2);
                    float x = X(VisionHistogramPresenter.BinOf(h, values[i])) + binWidth / 2;
                    g.DrawLine(pen, x, plot.Y, x, plot.Bottom);
                }

            var axis = new Rectangle(plot.X, plot.Bottom + 2, plot.Width, 18);
            TextRenderer.DrawText(g, "0", Font, axis, Theme.TextSecondary, TextFormatFlags.Left);
            TextRenderer.DrawText(g, ((h.MaximumValue + 1) / 2).ToString(), Font, axis, Theme.TextSecondary, TextFormatFlags.HorizontalCenter);
            TextRenderer.DrawText(g, h.MaximumValue.ToString(), Font, axis, Theme.TextSecondary, TextFormatFlags.Right);
        }

        private void DrawMean(Graphics g, Rectangle plot, VisionHistogram h, VisionHistogramChannel c)
        {
            if (double.IsNaN(c.Mean)) return;
            float x = plot.X + (float)(c.Mean / (h.MaximumValue + 1) * plot.Width);
            using var pen = new Pen(Theme.Primary, 1) { DashStyle = System.Drawing.Drawing2D.DashStyle.Dash };
            g.DrawLine(pen, x, plot.Y, x, plot.Bottom);
        }

        private int BinAt(int x) => VisionHistogramPresenter.BinAt(x - Plot.X, Plot.Width);

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (_owner.Shown is null) return;
            if (e.Button == MouseButtons.Right) { _owner.Model.ClearHistogramRange(); return; }
            if (e.Button != MouseButtons.Left) return;
            _dragFrom = _dragTo = BinAt(e.X); Capture = true; Invalidate();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (_owner.Shown is not { } h) return;
            int bin = BinAt(e.X);
            if (_dragFrom is not null) { _dragTo = bin; Invalidate(); }
            _owner.ShowBin(VisionHistogramPresenter.BinText(h, _owner.Channel, bin));
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (_dragFrom is not { } from || _dragTo is not { } to || _owner.Shown is not { } h) return;
            _dragFrom = _dragTo = null; Capture = false;
            var (low, high) = VisionHistogramPresenter.ValuesOf(h, from, to);
            _owner.Model.HistogramChannel = Math.Max(0, _owner.Channel);
            _owner.Model.SetHistogramRange(low, high);
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            base.OnMouseDoubleClick(e);
            _owner.Model.ClearHistogramRange();
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            _owner.ShowBin("");
        }
    }
}
