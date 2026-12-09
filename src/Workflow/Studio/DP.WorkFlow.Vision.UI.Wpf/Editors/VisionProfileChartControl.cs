using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using DP.Vision;

namespace DP.WorkFlow.Vision.UI.Wpf;

/// <summary>
/// 截面轮廓、间隙面差节点的左侧“截面曲线”页：距离—高度曲线，标出最高/最低点、拟合表面（绿色虚线）和边缘（橙色竖线）；
/// 鼠标在曲线上移动时显示该采样，并在图上用青色十字标出位置。
/// </summary>
internal sealed class VisionProfileChartControl : DockPanel
{
    private readonly VisionProfileExtension _extension;
    private readonly TextBlock _info = new() { Margin = new Thickness(2, 6, 2, 2), TextWrapping = TextWrapping.Wrap, MinHeight = 60 };
    private readonly TextBlock _hover = new() { Margin = new Thickness(2, 0, 2, 2), TextWrapping = TextWrapping.Wrap };
    private readonly ProfileChart _chart;

    public VisionProfileChartControl(VisionProfileExtension extension)
    {
        _extension = extension;
        _chart = new ProfileChart(this) { MinHeight = 180 };
        var footer = new StackPanel();
        footer.Children.Add(_info); footer.Children.Add(_hover);
        SetDock(footer, Dock.Bottom); Children.Add(footer);
        Children.Add(_chart);
        Loaded += (_, _) => { _extension.ProfileChanged -= OnChanged; _extension.ProfileChanged += OnChanged; Reload(); };
        Unloaded += (_, _) => { _extension.ProfileChanged -= OnChanged; _extension.SetHover(null); };
        Reload();
    }

    internal IWorkflowHeightProfileFact? Profile { get; private set; }
    internal VisionProfileExtension Extension => _extension;
    internal void ShowHover(string text) => _hover.Text = text;

    // 结果变化可能在页面锁内通知：异步回到界面线程再读结果。
    private void OnChanged(object? sender, EventArgs e) => Dispatcher.BeginInvoke(new Action(Reload));

    private void Reload()
    {
        Profile = _extension.Profile;
        _info.Text = Profile is null ? "还没有结果：运行节点后显示截面曲线。" : Profile.Summary;
        _hover.Text = "";
        _chart.Reset();
    }

    private sealed class ProfileChart(VisionProfileChartControl owner) : FrameworkElement
    {
        private static readonly Pen Axis = Frozen(new Pen(Frozen(new SolidColorBrush(Color.FromRgb(0x94, 0xA3, 0xB8))), 1));
        private static readonly Pen Grid = Frozen(new Pen(Frozen(new SolidColorBrush(Color.FromArgb(50, 0x94, 0xA3, 0xB8))), 1));
        private static readonly Pen Curve = Frozen(new Pen(Frozen(new SolidColorBrush(Color.FromRgb(0xE8, 0x3E, 0xE8))), 1.5));
        private static readonly Pen CursorPen = Frozen(new Pen(Frozen(new SolidColorBrush(Color.FromRgb(0x22, 0xD3, 0xEE))), 1) { DashStyle = DashStyles.Dash });
        private static readonly Brush High = Frozen(new SolidColorBrush(Color.FromRgb(0xEF, 0x44, 0x44)));
        private static readonly Brush Low = Frozen(new SolidColorBrush(Color.FromRgb(0x3B, 0x82, 0xF6)));
        private static readonly Pen GuidePen = Frozen(new Pen(Frozen(new SolidColorBrush(Color.FromRgb(0x22, 0xC5, 0x5E))), 1.2) { DashStyle = DashStyles.Dash });
        private static readonly Brush MarkerBrush = Frozen(new SolidColorBrush(Color.FromRgb(0xF5, 0x9E, 0x0B)));
        private static readonly Pen MarkerPen = Frozen(new Pen(MarkerBrush, 1.2));
        private VisionProfileChart? _layout;
        private int? _hover;

        public void Reset() { _layout = null; _hover = null; InvalidateVisual(); }

        protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo) { base.OnRenderSizeChanged(sizeInfo); _layout = null; }

        private VisionProfileChart? Layout()
        {
            if (owner.Profile is not { } profile) return null;
            return _layout ??= VisionProfileChart.Build(profile.Points, ActualWidth, ActualHeight, profile.Unit);
        }

        protected override void OnRender(DrawingContext dc)
        {
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, ActualWidth, ActualHeight)); // 整个区域都能接收鼠标。
            if (Layout() is not { } layout) return;
            var (left, top, width, height) = layout.Plot;
            double dip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            foreach (var tick in layout.YTicks)
            {
                dc.DrawLine(Grid, new Point(left, tick.Position), new Point(left + width, tick.Position));
                var text = Text(tick.Text, dip);
                dc.DrawText(text, new Point(left - text.Width - 4, tick.Position - text.Height / 2));
            }
            foreach (var tick in layout.XTicks)
            {
                dc.DrawLine(Grid, new Point(tick.Position, top), new Point(tick.Position, top + height));
                var text = Text(tick.Text, dip);
                dc.DrawText(text, new Point(tick.Position - text.Width / 2, top + height + 4));
            }
            dc.DrawRectangle(null, Axis, new Rect(left, top, width, height));
            var unit = Text(layout.Unit.Length == 0 ? "高度" : "高度/" + layout.Unit, dip);
            dc.DrawText(unit, new Point(left + 4, top + 2));
            var geometry = new StreamGeometry();
            using (var g = geometry.Open())
                foreach (var line in layout.Lines)
                {
                    g.BeginFigure(new Point(line[0].X, line[0].Y), false, false);
                    for (int i = 1; i < line.Count; i++) g.LineTo(new Point(line[i].X, line[i].Y), true, false);
                }
            geometry.Freeze();
            dc.PushClip(new System.Windows.Media.RectangleGeometry(new Rect(left, top, width, height)));
            dc.DrawGeometry(null, Curve, geometry);
            if (owner.Profile is { } profile)
            {
                foreach (var guide in profile.Guides)
                {
                    var a = layout.Map(guide.FromDistance, guide.FromHeight);
                    var b = layout.Map(guide.ToDistance, guide.ToHeight);
                    dc.DrawLine(GuidePen, new Point(a.X, a.Y), new Point(b.X, b.Y));
                }
                foreach (var marker in profile.Markers)
                {
                    double x = layout.Map(marker.Distance, 0).X;
                    if (double.IsNaN(x) || x < left || x > left + width) continue;
                    dc.DrawLine(MarkerPen, new Point(x, top), new Point(x, top + height));
                    var label = Text(marker.Label, dip, MarkerBrush);
                    dc.DrawText(label, new Point(Math.Min(x + 3, left + width - label.Width), top + height - label.Height - 2));
                }
            }
            if (layout.Locate(layout.Highest) is PointD hi) dc.DrawEllipse(High, null, new Point(hi.X, hi.Y), 4, 4);
            if (layout.Locate(layout.Lowest) is PointD lo) dc.DrawEllipse(Low, null, new Point(lo.X, lo.Y), 4, 4);
            if (_hover is int index && layout.Locate(index) is PointD p)
            {
                dc.DrawLine(CursorPen, new Point(p.X, top), new Point(p.X, top + height));
                dc.DrawEllipse(null, CursorPen, new Point(p.X, p.Y), 5, 5);
            }
            dc.Pop();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (Layout() is not { } layout) return;
            var hit = layout.HitTest(e.GetPosition(this).X);
            if (hit == _hover) return;
            _hover = hit;
            owner.ShowHover(hit is int i ? layout.Describe(i) : "");
            owner.Extension.SetHover(hit);
            InvalidateVisual();
        }

        protected override void OnMouseLeave(MouseEventArgs e)
        {
            base.OnMouseLeave(e);
            _hover = null; owner.ShowHover(""); owner.Extension.SetHover(null); InvalidateVisual();
        }

        private static FormattedText Text(string text, double dip, Brush? brush = null) =>
            new(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, new Typeface("Microsoft YaHei UI"), 11, brush ?? Brushes.Gray, dip);

        private static T Frozen<T>(T freezable) where T : Freezable { freezable.Freeze(); return freezable; }
    }
}
