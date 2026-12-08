using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace DP.WorkFlow.Vision.UI.Wpf;

/// <summary>
/// 画布左上角的结果卡片（所有视觉节点共用）：OK/NG 或状态加关键数值，固定在屏幕上、不随缩放变化。
/// 点卡片在“只看判定”和“判定加数值”之间切换；“显示”里可整个关掉。
/// </summary>
internal sealed class VisionResultCardControl : Border
{
    private static readonly Brush Ok = Frozen(0x22, 0xC5, 0x5E), Ng = Frozen(0xEF, 0x44, 0x44), Neutral = Frozen(0x94, 0xA3, 0xB8),
        Warning = Frozen(0xF5, 0x9E, 0x0B), NameBrush = Frozen(0x9C, 0xA3, 0xAF), ValueBrush = Frozen(0xF3, 0xF4, 0xF6);
    private readonly TextBlock _headline = new() { FontWeight = FontWeights.Bold, FontSize = 16 };
    private readonly Grid _lines = new() { Margin = new Thickness(0, 2, 0, 0) };
    private VisionResultCard? _card;
    private bool _collapsed;

    public VisionResultCardControl()
    {
        HorizontalAlignment = HorizontalAlignment.Left; VerticalAlignment = VerticalAlignment.Top;
        Margin = new Thickness(8); Padding = new Thickness(10, 6, 10, 6); CornerRadius = new CornerRadius(4);
        Background = new SolidColorBrush(Color.FromArgb(0xE6, 0x11, 0x18, 0x27)); BorderThickness = new Thickness(4, 0, 0, 0);
        Visibility = Visibility.Collapsed; Cursor = Cursors.Hand; ToolTip = "点击收起/展开数值；“显示”里可关闭结果卡片";
        _lines.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _lines.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var stack = new StackPanel();
        stack.Children.Add(_headline); stack.Children.Add(_lines);
        Child = stack;
        MouseLeftButtonUp += (_, e) => { _collapsed = !_collapsed; _lines.Visibility = _collapsed ? Visibility.Collapsed : Visibility.Visible; e.Handled = true; };
    }

    /// <summary>显示卡片；同一张卡片不重建。为空时隐藏。</summary>
    public void Show(VisionResultCard? card)
    {
        if (ReferenceEquals(card, _card)) return;
        _card = card;
        if (card is null) { Visibility = Visibility.Collapsed; return; }
        var tone = card.Passed switch { true => Ok, false => Ng, _ => card.Incomplete ? Warning : Neutral };
        BorderBrush = tone; _headline.Foreground = tone; _headline.Text = card.Headline;
        _lines.Children.Clear(); _lines.RowDefinitions.Clear();
        for (int i = 0; i < card.Lines.Count; i++)
        {
            _lines.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Add(new TextBlock { Text = card.Lines[i].Name, Foreground = NameBrush, Margin = new Thickness(0, 1, 10, 1) }, i, 0);
            Add(new TextBlock { Text = card.Lines[i].Value, Foreground = ValueBrush, Margin = new Thickness(0, 1, 0, 1) }, i, 1);
        }
        _lines.Visibility = _collapsed || card.Lines.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        Visibility = Visibility.Visible;
    }

    private void Add(UIElement element, int row, int column)
    {
        Grid.SetRow(element, row); Grid.SetColumn(element, column);
        _lines.Children.Add(element);
    }

    private static Brush Frozen(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }
}
