using System.Drawing.Drawing2D;
using System.Drawing.Text;

namespace AIUsageMonitor;

/// <summary>
/// The Central's title-bar buttons (Navegador, Arsenal). In the Moderno look they are
/// fully rounded glass pills with a thin light border; the office look keeps the flat buttons it always had.
/// Colours come from the usual Button properties set by <c>ArrangeTitleButtons</c>.
/// </summary>
internal sealed class PillButton : Button
{
    private bool _hot, _down;

    public PillButton()
    {
        SetStyle(ControlStyles.SupportsTransparentBackColor | ControlStyles.OptimizedDoubleBuffer, true);
    }

    protected override void OnMouseEnter(EventArgs e) { _hot = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hot = _down = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs mevent) { _down = true; Invalidate(); base.OnMouseDown(mevent); }
    protected override void OnMouseUp(MouseEventArgs mevent) { _down = false; Invalidate(); base.OnMouseUp(mevent); }

    protected override void OnPaint(PaintEventArgs pevent)
    {
        if (!Theme.Modern) { base.OnPaint(pevent); return; }
        var g = pevent.Graphics;
        g.Clear(Theme.Skin(Color.FromArgb(9, 11, 19)));   // the title bar's own background (TitleBar.OnPaint)
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAlias;
        var box = new RectangleF(0.75f, 0.75f, Width - 1.5f, Height - 1.5f);
        using var pill = Theme.Rounded(box, box.Height / 2);
        var fill = _down ? Color.FromArgb(36, 39, 44) : _hot ? FlatAppearance.MouseOverBackColor : BackColor;
        using (var brush = new SolidBrush(fill)) g.FillPath(brush, pill);
        // A faint highlight on the upper half: the "glass".
        using (var shine = new LinearGradientBrush(new RectangleF(box.X, box.Y, box.Width, box.Height), Color.FromArgb(22, 255, 255, 255), Color.FromArgb(0, 255, 255, 255), LinearGradientMode.Vertical))
            g.FillPath(shine, pill);
        using (var edge = new Pen(FlatAppearance.BorderColor, 1f)) g.DrawPath(edge, pill);
        TextRenderer.DrawText(g, Text, Font, Rectangle.Round(box), ForeColor, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
        if (Focused && ShowFocusCues)
            using (var focus = new Pen(Color.FromArgb(160, 255, 255, 255), 1f) { DashStyle = DashStyle.Dot })
            using (var inner = Theme.Rounded(RectangleF.Inflate(box, -3, -3), (box.Height - 6) / 2)) g.DrawPath(focus, inner);
    }
}
