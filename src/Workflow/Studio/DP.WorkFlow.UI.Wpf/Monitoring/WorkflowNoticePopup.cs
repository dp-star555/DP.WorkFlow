using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using ModernUI.Wpf;

namespace DP.WorkFlow.UI.Wpf;

/// <summary>节点 / 画布提示弹层：按时间倒序列出提示（时间 · 类别 · 次数，内容），底部“确认并清除”。</summary>
internal static class WorkflowNoticePopup
{
    /// <summary>在 <paramref name="target"/> 上的 <paramref name="anchor"/> 处打开弹层，失去焦点自动关闭。</summary>
    public static Popup Show(FrameworkElement target, Rect anchor, string title, IReadOnlyList<WorkflowNotice> notices, Action acknowledge)
    {
        var popup = new Popup
        {
            PlacementTarget = target,
            Placement = PlacementMode.Relative,
            HorizontalOffset = anchor.X,
            VerticalOffset = anchor.Y,
            StaysOpen = false,
            AllowsTransparency = true,
            PopupAnimation = PopupAnimation.Fade
        };
        var total = notices.Sum(notice => notice.Count);
        var header = Ui.Bold($"{title} · {notices.Count} 条提示" + (total > notices.Count ? $"（共出现 {total} 次）" : string.Empty));
        header.Margin = new Thickness(0, 0, 0, 8);
        var rows = new StackPanel();
        foreach (var notice in notices.Reverse())
        {
            var meta = Ui.Caption($"{notice.Timestamp.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture)} · {notice.Category}"
                + (notice.Count > 1 ? $" · {notice.Count} 次" : string.Empty));
            meta.Margin = new Thickness(0, 6, 0, 2);
            var message = Ui.Text(notice.Message, wrap: true);
            message.Margin = new Thickness(0, 0, 0, 6);
            var line = Ui.Separator(vertical: false);
            line.Margin = new Thickness(0);
            rows.Children.Add(meta);
            rows.Children.Add(message);
            rows.Children.Add(line);
        }
        var scroller = new ScrollViewer { Content = rows, MaxHeight = 300, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var acknowledgeButton = Ui.Primary("确认并清除", "check", () =>
        {
            popup.IsOpen = false;
            acknowledge();
        });
        acknowledgeButton.HorizontalAlignment = HorizontalAlignment.Right;
        acknowledgeButton.Margin = new Thickness(0, 10, 0, 0);
        var body = new DockPanel { Width = 380 };
        body.Children.Add(header.Dock(Dock.Top));
        body.Children.Add(acknowledgeButton.Dock(Dock.Bottom));
        body.Children.Add(scroller);
        var border = new Border
        {
            Child = body,
            Padding = new Thickness(14, 12, 14, 12),
            BorderThickness = new Thickness(1),
            Margin = new Thickness(0, 0, 8, 8),
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 14, ShadowDepth = 3, Opacity = .25, Color = Colors.Black }
        };
        border.Back(ModernKeys.Surface);
        border.SetResourceReference(Border.BorderBrushProperty, ModernKeys.Line);
        border.SetResourceReference(Border.CornerRadiusProperty, ModernKeys.RadiusCard);
        popup.Child = border;
        popup.IsOpen = true;
        return popup;
    }
}
