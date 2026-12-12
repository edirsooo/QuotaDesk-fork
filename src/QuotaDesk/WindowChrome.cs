using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace AIUsageMonitor;

/// <summary>
/// Base of every secondary window (settings, routine, computer details, cleanup): no Windows caption — which came out
/// light grey over the dark panel — but the app's own title bar, a hairline border, rounded corners and a soft shadow.
/// </summary>
internal class DarkForm : Form
{
    public static Color Surface => Theme.Modern ? Theme.ModernBg : Color.FromArgb(12, 14, 24);
    public static Color Edge => Theme.Modern ? Theme.ModernEdge : Color.FromArgb(52, 62, 90);

    internal virtual void RefreshChrome()
    {
        BackColor = Surface;
        ForeColor = Theme.Text;
        Invalidate(true);
    }
    protected TitleBar Bar { get; }

    protected DarkForm(string title)
    {
        Text = "QuotaDesk · " + title;
        FormBorderStyle = FormBorderStyle.None;
        BackColor = Surface;
        ForeColor = Theme.Text;
        // In the taskbar on purpose: a window kept out of it is owned by a hidden window on the primary monitor and
        // inherits that monitor's scale instead of the one it is shown on.
        ShowInTaskbar = true;
        Padding = new Padding(1);
        Bar = new TitleBar(this, title);
        Controls.Add(Bar);
        try { Icon = TrayIconRenderer.CreateIcon(32, TrayIconRenderer.Logo); } catch (Exception ex) when (ex is ExternalException or ArgumentException) { }
        // The hairline lives in the one-pixel padding around the docked content.
        Paint += (_, e) =>
        {
            using var pen = new Pen(Edge);
            e.Graphics.DrawRectangle(pen, 0, 0, ClientSize.Width - 1, ClientSize.Height - 1);
        };
        Resize += (_, _) => Invalidate();
    }

    /// <summary>
    /// "–" next to the X: the secondary windows no longer stay above everything, so each one can also be
    /// put away without being closed. It stays in the taskbar and comes back from there or from the app.
    /// </summary>
    protected void AllowMinimize()
    {
        Bar.MinimizeClick = () => WindowState = FormWindowState.Minimized;
        Bar.MinimizeTip = "Minimizar (fica na barra de tarefas)";
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ClassStyle |= 0x20000;  // CS_DROPSHADOW
            cp.Style |= 0x00020000;    // WS_MINIMIZEBOX: the taskbar button can minimize and restore it
            return cp;
        }
    }

    // The panel's music goes on while any of these windows is on screen.
    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        PanelSound.Window(this, Visible && !IsDisposed);
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        PanelSound.Window(this, false);
        base.OnFormClosed(e);
    }

    // Disposed without being closed (the app exiting, a window replaced): it must not keep the music on.
    protected override void Dispose(bool disposing)
    {
        if (disposing) PanelSound.Window(this, false);
        base.Dispose(disposing);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        var round = 2; // DWMWCP_ROUND (Windows 11); ignored on Windows 10
        _ = DwmSetWindowAttribute(Handle, 33, ref round, sizeof(int));
    }

    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
}

/// <summary>
/// The title bar of a <see cref="DarkForm"/>: logo, title, close button. Drag it to move the window. Everything is
/// measured from the bar's own height, so it stays in proportion at any screen scale.
/// </summary>
internal sealed class TitleBar : Control
{
    private readonly Form _owner;
    private readonly string _title;
    private readonly ToolTip _tips = new() { InitialDelay = 450, ReshowDelay = 100, AutoPopDelay = 9000 };
    private string? _hover, _press, _lastTip;
    public const int LogicalHeight = 42;

    /// <summary>Optional window buttons, drawn to the left of the close one (the Central: to the tray, full screen).</summary>
    public Action? MinimizeClick;
    public Action? MaximizeClick;
    /// <summary>A right click on the full-screen button (the Central lists the monitors).</summary>
    public Action? MaximizeMenu;
    public Func<bool>? IsMaximized;
    public string? MinimizeTip;
    public string? MaximizeTip;
    /// <summary>Optional "to the tray" button, left of minimize.</summary>
    public Action? TrayClick;
    public string? TrayTip;
    /// <summary>What the close button does, when it is more than closing (the Central goes back to the panel).</summary>
    public string? CloseTip;

    public TitleBar(Form owner, string title)
    {
        _owner = owner;
        _title = title;
        Dock = DockStyle.Top;
        Height = LogicalHeight;
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        TabStop = false;
        AccessibleName = "QuotaDesk · " + title;
        AccessibleRole = AccessibleRole.TitleBar;
    }

    // The drawn buttons are invisible to the Narrator and other screen readers unless they are described here.
    protected override AccessibleObject CreateAccessibilityInstance() => new BarAccessible(this);

    private sealed class BarAccessible(TitleBar bar) : ControlAccessibleObject(bar)
    {
        private List<(string Id, string Name)> Buttons()
        {
            var list = new List<(string, string)>();
            if (bar.TrayClick is not null) list.Add(("tray", bar.TrayTip ?? "Guardar na bandeja"));
            if (bar.MinimizeClick is not null) list.Add(("min", bar.MinimizeTip ?? "Minimizar"));
            if (bar.MaximizeClick is not null) list.Add(("max", bar.MaximizeTip ?? "Tela cheia"));
            list.Add(("close", bar.CloseTip ?? "Fechar"));
            return list;
        }
        public override int GetChildCount() => Buttons().Count;
        public override AccessibleObject? GetChild(int index) => index >= 0 && index < Buttons().Count ? new ButtonAccessible(bar, this, Buttons()[index].Id, Buttons()[index].Name) : null;
    }

    private sealed class ButtonAccessible(TitleBar bar, AccessibleObject parent, string id, string name) : AccessibleObject
    {
        public override string Name => name;
        public override AccessibleRole Role => AccessibleRole.PushButton;
        public override AccessibleObject Parent => parent;
        public override string DefaultAction => "Pressionar";
        public override Rectangle Bounds => bar.RectangleToScreen(id switch { "close" => bar.CloseRect, "max" => bar.MaxRect, "tray" => bar.TrayRect, _ => bar.MinRect });
        public override void DoDefaultAction()
        {
            switch (id)
            {
                case "close": bar._owner.Close(); break;
                case "max": bar.MaximizeClick?.Invoke(); break;
                case "tray": bar.TrayClick?.Invoke(); break;
                default: bar.MinimizeClick?.Invoke(); break;
            }
        }
    }

    private Rectangle CloseRect => new(Width - Height - 2, 0, Height + 2, Height);
    private Rectangle MaxRect => MaximizeClick is null ? Rectangle.Empty : new(CloseRect.X - Height, 0, Height, Height);
    private Rectangle MinRect => MinimizeClick is null ? Rectangle.Empty : new(CloseRect.X - Height * (MaximizeClick is null ? 1 : 2), 0, Height, Height);
    /// <summary>Width taken by the window buttons at the right end.</summary>
    private Rectangle TrayRect => TrayClick is null ? Rectangle.Empty
        : new(CloseRect.X - Height * (1 + (MaximizeClick is null ? 0 : 1) + (MinimizeClick is null ? 0 : 1)), 0, Height, Height);
    public int ButtonsWidth => CloseRect.Width + (MaximizeClick is null ? 0 : Height) + (MinimizeClick is null ? 0 : Height) + (TrayClick is null ? 0 : Height);

    /// <summary>Where the window's name ends ("QuotaDesk | Central"): the Central puts its creative logos after it.</summary>
    public int TitleEnd()
    {
        using var g = CreateGraphics();
        var unit = Height / (float)LogicalHeight;
        var textX = (int)Math.Round(16 * unit) + (int)Math.Round(20 * unit) + (int)Math.Round(10 * unit);
        float brandWidth;
        if (Theme.Modern) brandWidth = Theme.TextWidth(g, "QuotaDesk", Theme.Font("display", 15f * unit, FontStyle.Bold));
        else
        {
            var pixel = Math.Max(1f, (float)Math.Round(1.6f * unit * 2) / 2);
            brandWidth = PixelFont.Measure("QUOTA", pixel, 2, bold: true) + 2 * pixel + PixelFont.Measure("DESK", pixel, 2, bold: true);
        }
        using var font = Theme.Modern ? new Font("Segoe UI", 13f * unit, GraphicsUnit.Pixel) : new Font(Theme.Mono ?? FontFamily.GenericSansSerif, 13f * unit, GraphicsUnit.Pixel);
        return (int)Math.Ceiling(textX + brandWidth + 12 * unit + g.MeasureString(_title, font).Width);
    }

    private string? Hit(Point p) => CloseRect.Contains(p) ? "close" : MaxRect.Contains(p) ? "max" : MinRect.Contains(p) ? "min" : TrayRect.Contains(p) ? "tray" : null;

    protected override void Dispose(bool disposing) { if (disposing) _tips.Dispose(); base.Dispose(disposing); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        using (var back = new SolidBrush(Theme.Skin(Color.FromArgb(9, 11, 19)))) g.FillRectangle(back, ClientRectangle);
        using (var line = new Pen(Theme.Skin(Color.FromArgb(30, 36, 54)))) g.DrawLine(line, 0, Height - 1, Width, Height - 1);

        var unit = Height / (float)LogicalHeight;
        var logoSize = (int)Math.Round(20 * unit);
        var left = (int)Math.Round(16 * unit);
        using (var logo = TrayIconRenderer.Render(Math.Max(16, logoSize * 2), TrayIconRenderer.Logo))
        {
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.DrawImage(logo, left, (Height - logoSize) / 2, logoSize, logoSize);
        }
        // "QUOTADESK" in the panel's own lettering, then the window's name.
        var pixel = Math.Max(1f, (float)Math.Round(1.6f * unit * 2) / 2);
        var textX = left + logoSize + (int)Math.Round(10 * unit);
        var brandY = (Height - PixelFont.Height(pixel)) / 2f;
        float brandWidth;
        if (Theme.Modern)
        {
            var brandFont = Theme.Font("display", 15f * unit, FontStyle.Bold);
            brandWidth = Theme.TextWidth(g, "QuotaDesk", brandFont);
            Theme.OnBaseline(g, "QuotaDesk", brandFont, Theme.ModernText, textX, Height / 2f + Theme.Ascent(brandFont) / 2f - 1);
        }
        else
        {
            var quota = PixelFont.Measure("QUOTA", pixel, 2, bold: true);
            PixelFont.Draw(g, "QUOTA", textX, brandY, pixel, Theme.Skin(Color.FromArgb(240, 242, 248)), 2, bold: true);
            PixelFont.Draw(g, "DESK", textX + quota + 2 * pixel, brandY, pixel, Theme.Orange, 2, bold: true);
            brandWidth = quota + 2 * pixel + PixelFont.Measure("DESK", pixel, 2, bold: true);
        }
        using (var font = (Theme.Modern ? new Font("Segoe UI", 13f * unit, GraphicsUnit.Pixel) : new Font(Theme.Mono ?? FontFamily.GenericSansSerif, 13f * unit, GraphicsUnit.Pixel)))
        using (var dim = new SolidBrush(Theme.Label))
        using (var format = new StringFormat { LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
        {
            var x = textX + brandWidth + 12 * unit;
            using (var separator = new Pen(Theme.Skin(Color.FromArgb(56, 64, 90)), Math.Max(1f, unit)))
                g.DrawLine(separator, x - 6 * unit, Height * 0.3f, x - 6 * unit, Height * 0.7f);
            g.DrawString(_title, font, dim, new RectangleF(x, 0, Width - ButtonsWidth - x - 8 * unit, Height), format);
        }

        var close = CloseRect;
        var hoverClose = _hover == "close";
        if (hoverClose)
            using (var fill = new SolidBrush(_press == "close" ? Theme.Skin(Color.FromArgb(200, 60, 40)) : Theme.Skin(Color.FromArgb(232, 72, 48)))) g.FillRectangle(fill, close);
        var c = new PointF(close.X + close.Width / 2f, close.Height / 2f);
        var arm = 5.5f * unit;
        if (!Icons.Draw(g, "cross", c.X, c.Y, 13 * unit, hoverClose ? Color.White : Theme.Skin(Color.FromArgb(200, 206, 222))))
        using (var pen = new Pen(hoverClose ? Color.White : Theme.Skin(Color.FromArgb(200, 206, 222)), Math.Max(1.4f, 1.6f * unit)) { StartCap = LineCap.Round, EndCap = LineCap.Round })
        {
            g.DrawLine(pen, c.X - arm, c.Y - arm, c.X + arm, c.Y + arm);
            g.DrawLine(pen, c.X + arm, c.Y - arm, c.X - arm, c.Y + arm);
        }
        foreach (var (id, r) in new[] { ("max", MaxRect), ("min", MinRect), ("tray", TrayRect) })
        {
            if (r.IsEmpty) continue;
            var hot = _hover == id;
            if (hot)
                using (var fill = new SolidBrush(_press == id ? Theme.Skin(Color.FromArgb(44, 52, 80)) : Theme.Skin(Color.FromArgb(34, 40, 62)))) g.FillRectangle(fill, r);
            using var pen = new Pen(hot ? Color.White : Theme.Skin(Color.FromArgb(200, 206, 222)), Math.Max(1.3f, 1.5f * unit)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
            var k = new PointF(r.X + r.Width / 2f, r.Height / 2f);
            // the same icon family as the panel (Icons.cs); the lines below are the fallback.
            var glyph = id switch { "min" => "minus", "tray" => "inbox-in", _ => IsMaximized?.Invoke() == true ? "window-restore" : "square" };
            if (Icons.Draw(g, glyph, k.X, k.Y, 14 * unit, hot ? Color.White : Theme.Skin(Color.FromArgb(200, 206, 222)))) continue;
            if (id == "min") g.DrawLine(pen, k.X - 6 * unit, k.Y + 4 * unit, k.X + 6 * unit, k.Y + 4 * unit);
            else if (id == "tray")
            {
                // An arrow going down into a tray.
                g.DrawLine(pen, k.X, k.Y - 6 * unit, k.X, k.Y + 1 * unit);
                g.DrawLines(pen, [new PointF(k.X - 3.5f * unit, k.Y - 2.5f * unit), new PointF(k.X, k.Y + 1 * unit), new PointF(k.X + 3.5f * unit, k.Y - 2.5f * unit)]);
                g.DrawLines(pen, [new PointF(k.X - 6.5f * unit, k.Y + 1.5f * unit), new PointF(k.X - 6.5f * unit, k.Y + 5.5f * unit), new PointF(k.X + 6.5f * unit, k.Y + 5.5f * unit), new PointF(k.X + 6.5f * unit, k.Y + 1.5f * unit)]);
            }
            else if (IsMaximized?.Invoke() == true)
            {
                g.DrawRectangle(pen, k.X - 6 * unit, k.Y - 3 * unit, 9 * unit, 8 * unit);
                g.DrawLines(pen, [new PointF(k.X - 3 * unit, k.Y - 6 * unit), new PointF(k.X + 6 * unit, k.Y - 6 * unit), new PointF(k.X + 6 * unit, k.Y + 2 * unit)]);
            }
            else g.DrawRectangle(pen, k.X - 5.5f * unit, k.Y - 4.5f * unit, 11 * unit, 9 * unit);
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var hover = Hit(e.Location);
        if (hover != _hover) { _hover = hover; Invalidate(); }
        var tip = hover switch { "close" => CloseTip ?? "Fechar", "max" => MaximizeTip, "min" => MinimizeTip, "tray" => TrayTip, _ => null };
        if (tip == _lastTip) return;
        _lastTip = tip;
        _tips.SetToolTip(this, tip);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (_hover is not null || _press is not null) { _hover = _press = null; Invalidate(); }
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        var hit = Hit(e.Location);
        if (e.Button == MouseButtons.Right && hit == "max") { MaximizeMenu?.Invoke(); return; }
        if (e.Button != MouseButtons.Left) return;
        if (hit is not null) { _press = hit; Invalidate(); return; }
        // Two clicks on the bar: full screen and back (the second press arrives here, not as a double click of the frame).
        if (e.Clicks == 2 && MaximizeClick is not null) { MaximizeClick(); return; }
        // Hand the drag to Windows: the window moves (and snaps) like any other.
        ReleaseCapture();
        SendMessage(_owner.Handle, 0xA1, 2, 0); // WM_NCLBUTTONDOWN, HTCAPTION
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        var click = _press is not null && Hit(e.Location) == _press ? _press : null;
        _press = null;
        Invalidate();
        switch (click)
        {
            case "close": _owner.Close(); break;
            case "max": MaximizeClick?.Invoke(); break;
            case "min": _hover = null; MinimizeClick?.Invoke(); break;
            case "tray": _hover = null; TrayClick?.Invoke(); break;
        }
    }

    [DllImport("user32.dll")] private static extern bool ReleaseCapture();
    [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr window, int message, nint wParam, nint lParam);
}

/// <summary>Dark drawing for the Windows controls that ignore the app's colours.</summary>
internal static class DarkPaint
{
    /// <summary>Over a disabled button, after its own drawing: Windows writes the text in a dark grey that cannot be read here.</summary>
    public static void Disabled(Button button, Graphics g, Color fill, Color edge, Color text)
    {
        if (button.Enabled) return;
        var r = button.ClientRectangle;
        using (var back = new SolidBrush(fill)) g.FillRectangle(back, r);
        using (var pen = new Pen(edge)) g.DrawRectangle(pen, 0, 0, r.Width - 1, r.Height - 1);
        TextRenderer.DrawText(g, button.Text, button.Font, r, text,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
    }
}

/// <summary>A label whose text starts exactly at its left edge: Windows insets it by a few pixels that grow with the font, so lines of two sizes never shared a margin.</summary>
internal sealed class PlainLabel : Label
{
    protected override void OnPaint(PaintEventArgs e)
    {
        var flags = TextFormatFlags.NoPadding | TextFormatFlags.WordBreak;
        if (!UseMnemonic) flags |= TextFormatFlags.NoPrefix;
        if (TextAlign is ContentAlignment.TopCenter or ContentAlignment.MiddleCenter or ContentAlignment.BottomCenter) flags |= TextFormatFlags.HorizontalCenter;
        else if (TextAlign is ContentAlignment.TopRight or ContentAlignment.MiddleRight or ContentAlignment.BottomRight) flags |= TextFormatFlags.Right;
        var r = ClientRectangle;
        if (TextAlign is ContentAlignment.MiddleLeft or ContentAlignment.MiddleCenter or ContentAlignment.MiddleRight)
        {
            var height = TextRenderer.MeasureText(e.Graphics, Text, Font, r.Size, flags).Height;
            if (height < r.Height) r = new Rectangle(r.X, r.Y + (r.Height - height) / 2, r.Width, height);
        }
        TextRenderer.DrawText(e.Graphics, Text, Font, r, ForeColor, flags);
    }
}

/// <summary>A check box that can be seen on the dark windows: the flat one of Windows drew a black tick on black.</summary>
internal sealed class DarkCheckBox : CheckBox
{
    public DarkCheckBox() =>
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        using (var back = new SolidBrush(BackColor)) g.FillRectangle(back, ClientRectangle);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        // Sized from the text, so it is in proportion on any screen scale.
        var line = TextRenderer.MeasureText(g, "Ag", Font, Size.Empty, TextFormatFlags.NoPadding).Height;
        var side = Math.Max(12, (int)Math.Round(line * 0.82f));
        var box = new RectangleF(0.5f, (Height - side) / 2 + 0.5f, side - 1, side - 1);
        var ink = Enabled ? (Theme.Modern ? Theme.ModernAccent : Color.FromArgb(0, 200, 220)) : Color.FromArgb(70, 78, 104);
        using (var path = Theme.Rounded(box, side * 0.18f))
        {
            using (var fill = new SolidBrush(Checked ? ink : Theme.Skin(Color.FromArgb(22, 25, 40)))) g.FillPath(fill, path);
            using (var edge = new Pen(Checked ? ink : Focused ? (Theme.Modern ? Theme.ModernAccent : Color.FromArgb(0, 200, 220)) : Color.FromArgb(96, 106, 138))) g.DrawPath(edge, path);
        }
        if (Checked)
            using (var tick = new Pen(Color.FromArgb(8, 16, 22), Math.Max(1.6f, side * 0.13f)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                g.DrawLines(tick, [new PointF(box.X + side * 0.24f, box.Y + side * 0.50f), new PointF(box.X + side * 0.42f, box.Y + side * 0.68f), new PointF(box.X + side * 0.74f, box.Y + side * 0.28f)]);
        var left = side + (int)Math.Round(side * 0.6f);
        var r = new Rectangle(left, 0, Math.Max(1, Width - left), Height);
        TextRenderer.DrawText(g, Text, Font, r, Enabled ? ForeColor : Theme.TextDim,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
        if (!Focused || !ShowFocusCues) return;
        using var dots = new Pen(Color.FromArgb(120, Theme.Text)) { DashStyle = DashStyle.Dot };
        g.SmoothingMode = SmoothingMode.None;
        g.DrawRectangle(dots, left - 3, 0, Width - left + 2, Height - 1);
    }
}

/// <summary>A drop-down whose frame and arrow are dark too: Windows drew them light grey around the owner-drawn text.</summary>
internal sealed class DarkComboBox : ComboBox
{
    protected override void WndProc(ref Message m)
    {
        const int WM_PAINT = 0x0F, WM_PRINT = 0x317, WM_PRINTCLIENT = 0x318;
        // Kept from before: the message's own DC (a print or a capture) comes in WParam; 0 is the window itself.
        var (what, dc) = (m.Msg, m.WParam);
        base.WndProc(ref m);
        if (what is not (WM_PAINT or WM_PRINT or WM_PRINTCLIENT) || !IsHandleCreated) return;
        if (dc != 0) { using var g = Graphics.FromHdc(dc); Dress(g); }
        else if (what == WM_PAINT) { using var g = Graphics.FromHwnd(Handle); Dress(g); }
    }

    private void Dress(Graphics g)
    {
        var arrow = SystemInformation.GetHorizontalScrollBarArrowWidthForDpi(DeviceDpi);
        var area = new Rectangle(Width - arrow - 2, 1, arrow + 1, Height - 2);
        using (var back = new SolidBrush(BackColor)) g.FillRectangle(back, area);
        // The flat frame of Windows is three lines, one of them in the text's colour.
        using (var inner = new Pen(BackColor)) { g.DrawRectangle(inner, 1, 1, Width - 3, Height - 3); g.DrawRectangle(inner, 2, 2, Width - 5, Height - 5); }
        using (var edge = new Pen(Theme.Modern ? (Focused ? Theme.ModernAccent : Theme.ModernEdge) : Focused ? Color.FromArgb(96, 106, 138) : Color.FromArgb(44, 52, 76))) g.DrawRectangle(edge, 0, 0, Width - 1, Height - 1);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var (cx, cy, r) = (area.X + area.Width / 2f, Height / 2f, arrow * 0.24f);
        using var ink = new SolidBrush(Enabled ? Theme.TextDim : Theme.TextFaint);
        g.FillPolygon(ink, [new PointF(cx - r, cy - r / 2), new PointF(cx + r, cy - r / 2), new PointF(cx, cy + r / 2)]);
    }
}
