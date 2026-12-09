namespace DP.WorkFlow.Vision.UI.WinForms;

/// <summary>
/// 画布左上角的结果卡片（所有视觉节点共用）：OK/NG 或状态加关键数值，固定在屏幕上、不随缩放变化。
/// 点卡片在“只看判定”和“判定加数值”之间切换；“显示”里可整个关掉。
/// </summary>
internal sealed class VisionResultCardControl : Control
{
    private static readonly Color Background = Color.FromArgb(17, 24, 39), Ok = Color.FromArgb(34, 197, 94), Ng = Color.FromArgb(239, 68, 68),
        Neutral = Color.FromArgb(148, 163, 184), Warning = Color.FromArgb(245, 158, 11), NameColor = Color.FromArgb(156, 163, 175), ValueColor = Color.FromArgb(243, 244, 246);
    private VisionResultCard? _card;
    private bool _collapsed;

    public VisionResultCardControl()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        Visible = false; Cursor = Cursors.Hand; Location = new Point(8, 8);
        Click += (_, _) => { _collapsed = !_collapsed; Relayout(); };
    }

    /// <summary>显示卡片；同一张卡片不重新布局。为空时隐藏。</summary>
    public void Show(VisionResultCard? card)
    {
        if (ReferenceEquals(card, _card)) return;
        _card = card;
        Relayout();
    }

    private int Scale(int value) => (int)Math.Round(value * DeviceDpi / 96.0);

    private Font HeadFont => new(Font.FontFamily, Font.Size + 3, FontStyle.Bold);

    private void Relayout()
    {
        if (_card is not { } card) { Visible = false; return; }
        using var head = HeadFont;
        int pad = Scale(8);
        var headSize = TextRenderer.MeasureText(card.Headline, head);
        int width = headSize.Width + Scale(14), height = headSize.Height;
        if (!_collapsed && card.Lines.Count > 0)
        {
            int names = 0, values = 0;
            foreach (var line in card.Lines)
            {
                var name = TextRenderer.MeasureText(line.Name, Font); var value = TextRenderer.MeasureText(line.Value, Font);
                names = Math.Max(names, name.Width); values = Math.Max(values, value.Width);
                height += Math.Max(name.Height, value.Height);
            }
            width = Math.Max(width, names + values + Scale(10));
        }
        Size = new Size(width + pad * 2, height + pad * 2);
        Visible = true;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        if (_card is not { } card) return;
        var g = e.Graphics;
        g.Clear(Background);
        var tone = card.Passed switch { true => Ok, false => Ng, _ => card.Incomplete ? Warning : Neutral };
        using (var bar = new SolidBrush(tone)) g.FillRectangle(bar, 0, 0, Scale(4), Height);
        using var head = HeadFont;
        int pad = Scale(8), x = pad + Scale(2), y = pad;
        TextRenderer.DrawText(g, card.Headline, head, new Point(x, y), tone, TextFormatFlags.NoPrefix);
        y += TextRenderer.MeasureText(card.Headline, head).Height;
        if (_collapsed) return;
        int nameWidth = card.Lines.Count == 0 ? 0 : card.Lines.Max(l => TextRenderer.MeasureText(l.Name, Font).Width);
        foreach (var line in card.Lines)
        {
            TextRenderer.DrawText(g, line.Name, Font, new Point(x, y), NameColor, TextFormatFlags.NoPrefix);
            TextRenderer.DrawText(g, line.Value, Font, new Point(x + nameWidth + Scale(8), y), ValueColor, TextFormatFlags.NoPrefix);
            y += TextRenderer.MeasureText(line.Name, Font).Height;
        }
    }

    protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); Relayout(); }
    protected override void OnDpiChangedAfterParent(EventArgs e) { base.OnDpiChangedAfterParent(e); Relayout(); }
}
