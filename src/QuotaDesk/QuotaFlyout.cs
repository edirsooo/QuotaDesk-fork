using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;
using System.Windows.Forms;

namespace AIUsageMonitor;

/// <summary>
/// One tool's quota beside the side dock: each window with its reset, usage bar, slack against the even pace and what
/// the current pace leads to. Hovering a dock ring shows it; clicking the card opens the full panel, the × closes it.
/// Never takes focus.
/// </summary>
internal sealed class QuotaFlyout : Form
{
    private const int W = 330, Pad = 18, Header = 58, Block = 116, CreditBlock = 46, Foot = 10;
    private float _scale = 1;
    private AgentStatus? _agent;
    private DockFlyoutAnchor _anchor;
    public string? AgentId => _agent?.Id;

    public event Action? OpenPanelRequested;

    public QuotaFlyout()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        TopMost = true;
        BackColor = Theme.Skin(Color.FromArgb(5, 10, 16));
        AutoScaleMode = AutoScaleMode.None;
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint, true);
        Cursor = Cursors.Hand;
        MouseClick += (_, e) =>
        {
            if (e.Button != MouseButtons.Left) return;
            Hide();
            if (CloseRect.Contains(e.X / _scale, e.Y / _scale)) return;
            OpenPanelRequested?.Invoke();
        };
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= 0x08000000 | 0x00000080; // WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW
            cp.ClassStyle |= 0x20000;              // CS_DROPSHADOW
            return cp;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        var round = 2; // DWMWCP_ROUND (Windows 11)
        _ = DwmSetWindowAttribute(Handle, 33, ref round, sizeof(int));
    }

    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    private RectangleF CloseRect => new(W - 40, 14, 26, 26);

    protected override void OnDpiChanged(DpiChangedEventArgs e) { e.Cancel = true; base.OnDpiChanged(e); }

    public void ShowFor(AgentStatus agent, DockFlyoutAnchor anchor)
    {
        _agent = agent;
        AccessibleName = QuotaTiming.AccessibleName(agent, DateTimeOffset.Now);
        _anchor = anchor;
        Place();
        if (!Visible) Show();
        Invalidate();
    }

    /// <summary>New readings while it is open (the same tool, refreshed).</summary>
    public void ShowData(IReadOnlyList<AgentStatus> agents)
    {
        if (!Visible || _agent is null) return;
        if (agents.FirstOrDefault(a => a.Id == _agent.Id) is not { } fresh) { HideNow(); return; }
        _agent = fresh;
        AccessibleName = QuotaTiming.AccessibleName(fresh, DateTimeOffset.Now);
        Place();
        Invalidate();
    }

    /// <summary>Previews: the card for <paramref name="agent"/> painted off-screen.</summary>
    internal Bitmap Snapshot(AgentStatus agent, DockFlyoutAnchor? anchor = null)
    {
        _agent = agent;
        var (bounds, scale) = anchor?.Place(ContentSize) ?? (new Rectangle(Point.Empty, ContentSize), 1f);
        _scale = scale;
        var bmp = new Bitmap(bounds.Width, bounds.Height);
        using var g = Graphics.FromImage(bmp);
        g.Clear(BackColor);
        OnPaint(new PaintEventArgs(g, new Rectangle(Point.Empty, bmp.Size)));
        return bmp;
    }

    public void HideNow() => Hide();
    internal Size ContentSize => new(W, LogicalHeight);

    private IReadOnlyList<LimitWindow> Windows(AgentStatus a) =>
        a.Quota.Windows.OrderBy(w => w.Kind switch { WindowKind.FiveHour => 0, WindowKind.Weekly => 1, WindowKind.Monthly => 2, _ => 3 }).ToList();

    private int LogicalHeight
    {
        get
        {
            if (_agent is null) return 120;
            var count = Math.Max(1, Windows(_agent).Count);
            return Header + count * Block + (_agent.Quota.Credits is not null ? CreditBlock : 0) + 22 + Foot;
        }
    }

    private void Place()
    {
        var (bounds, scale) = _anchor.Place(ContentSize);
        _scale = scale;
        if (Bounds != bounds) Bounds = bounds;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.ScaleTransform(_scale, _scale);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        var h = LogicalHeight;
        using (var bg = new SolidBrush(Theme.Skin(Color.FromArgb(10, 13, 22)))) g.FillRectangle(bg, 0, 0, W, h);
        using (var edge = new Pen(Theme.Skin(Color.FromArgb(48, 58, 84)), 2f)) g.DrawRectangle(edge, 1, 1, W - 2, h - 2);
        if (_agent is not { } agent) return;
        var now = DateTimeOffset.Now;
        var look = Theme.Look(agent.Id);

        MonitorForm.PaintLogoTile(g, agent.Id, new RectangleF(Pad, 14, 32, 32), 7, 2);
        var title = agent.Id == "creative" ? CreditChoice.Label : agent.Name;
        Text(g, title, Theme.Font("mono", 17f, FontStyle.Bold), Theme.Text, Pad + 44, 15);
        var sub = agent.Id == "antigravity" ? Windows(agent).FirstOrDefault()?.Group ?? (ModelChoice.Off(agent) ? ModelChoice.Current() : null) : agent.Id == "creative" ? "créditos criativos" : null;
        var stateLine = StateText.Label(agent.State).ToLowerInvariant() + (sub is null ? "" : " · " + sub);
        Text(g, stateLine, Theme.Font("mono", 11.5f), Theme.Label, Pad + 44, 36);
        // ×
        using (var pen = new Pen(Theme.TextFaint, 2f))
        {
            var c = CloseRect;
            g.DrawLine(pen, c.X + 8, c.Y + 8, c.Right - 8, c.Bottom - 8);
            g.DrawLine(pen, c.Right - 8, c.Y + 8, c.X + 8, c.Bottom - 8);
        }

        var y = (float)Header;
        var windows = Windows(agent);
        var old = ReadingLine.Of(agent.Id, agent.Quota, now).Old;
        if (windows.Count == 0)
        {
            Text(g, ModelChoice.Off(agent) ? "indisponível: desativado pelo serviço" : agent.Quota.Error ?? "sem dados de cota", Theme.Font("mono", 12f), Theme.Amber, Pad, y + 8, W - 2 * Pad);
            y += Block;
        }
        foreach (var w in windows)
        {
            PaintWindow(g, w, look, y, now, old);
            y += Block;
        }
        if (agent.Quota.Credits is { } credits)
        {
            Text(g, credits.AvailableLine, Theme.Font("mono", 12f, FontStyle.Bold), Theme.Amber, Pad, y);
            if (credits.UsedLine is { } usedLine) Text(g, usedLine, Theme.Font("mono", 12f, FontStyle.Bold), Theme.Text, Pad, y + 18);
            y += CreditBlock;
        }
        var reading = agent.Quota.UpdatedAt is { } at ? $"leitura {at.LocalDateTime:dd/MM HH:mm}" + (old ? " (antiga)" : "") : "sem leitura";
        Text(g, reading + " · abrir painel", Theme.Font("mono", 10.5f), old ? Theme.Amber : Theme.TextFaint, Pad, y + 2, W - 2 * Pad);
    }

    private void PaintWindow(Graphics g, LimitWindow w, Theme.AgentLook look, float y, DateTimeOffset now, bool old)
    {
        var timing = QuotaTiming.Of(w, now, old);
        var stale = timing.Muted;
        var ink = stale ? Theme.Amber : Theme.Label;
        var font = Theme.Font("mono", 12.5f);
        float room = W - 2 * Pad;
        if (timing.Clock is not null)
        {
            room -= g.MeasureString(timing.Status, font).Width + 6;
            RightText(g, timing.Status, font, ink, W - Pad, y + 2);
        }
        Text(g, timing.Label, Theme.Font("mono", 15f), Theme.Text, Pad, y, Math.Max(1, room));
        Text(g, timing.Clock ?? timing.Status, font, ink, Pad, y + 21, W - 2 * Pad);
        if (w.Unavailable) return;
        y += 20;

        var bar = new RectangleF(Pad, y + 28, W - 2 * Pad, 9);
        using (var track = Theme.Rounded(bar, 4.5f))
        using (var back = new SolidBrush(Theme.Skin(Color.FromArgb(40, 46, 64)))) g.FillPath(back, track);
        var fillWidth = bar.Width * w.UsedRounded / 100f;
        var spent = w.UsedUp;
        var barColor = stale ? Theme.Mix(look.Accent, Theme.TextFaint, 0.55f) : spent ? Theme.Red : look.Accent;
        if (fillWidth > 0.5f)
            using (var fill = Theme.Rounded(new RectangleF(bar.X, bar.Y, Math.Max(9, fillWidth), bar.Height), 4.5f))
            using (var brush = new SolidBrush(barColor)) g.FillPath(brush, fill);
        if (!stale && w.PacePercent(now) is { } pace)
            using (var notch = new SolidBrush(Color.FromArgb(230, 236, 250)))
                g.FillRectangle(notch, bar.X + bar.Width * (float)pace / 100f - 1, bar.Y - 3, 2.5f, bar.Height + 6);

        Text(g, w.UsageText, Theme.Font("mono", 12.5f), Theme.Label, Pad, y + 44);
        if (!stale && w.PaceDelta(now) is { } delta && !(w.UsedUp && delta <= 3))
        {
            var paceText = delta > 3 ? $"{delta:0} pts acima do ritmo" : delta < -3 ? $"{-delta:0} pts de folga" : "no ritmo";
            RightText(g, paceText, Theme.Font("mono", 12.5f), Theme.PaceColor(delta), W - Pad, y + 44);
        }

        var (line, color) = Outlook(w, now, stale);
        if (line is not null)
        {
            using (var dot = new SolidBrush(color)) g.FillEllipse(dot, Pad + 1, y + 70, 8, 8);
            Text(g, line, Theme.Font("mono", 12.5f, FontStyle.Bold), color, Pad + 16, y + 65, W - 2 * Pad - 16);
        }
    }

    /// <summary>What the current pace leads to: lasts until the reset (and how much is left) or runs out before it.</summary>
    private static (string? Line, Color Color) Outlook(LimitWindow w, DateTimeOffset now, bool stale)
    {
        // Used up stays used up until it renews, however old the reading; after the renewal time only a new one can tell.
        if (w.UsedUp && !w.Waiting && !(w.ResetsAt <= now))
            return ($"Esgotado · {(w.Countdown(now) is { } c ? "volta em " + (w.ResetEstimated ? "~" : "") + c : "sem horário de renovação")}", Theme.Red);
        if (stale) return ("Leitura antiga: ritmo não calculado", Theme.Amber);
        if (w.PacePercent(now) is not { } pace || w.ResetsAt is not { } reset || w.Duration is not { } duration || pace < 2 || w.UsedPercent < 1)
            return (null, Theme.TextFaint);
        var start = reset - duration;
        var emptyAt = start + (now - start) * (100 / w.UsedPercent);
        if (emptyAt < reset)
        {
            var left = emptyAt - now;
            var span = left.TotalDays >= 1 ? $"{(int)left.TotalDays}d {left.Hours}h" : left.TotalHours >= 1 ? $"{(int)left.TotalHours}h {left.Minutes:00}min" : $"{Math.Max(1, (int)left.TotalMinutes)}min";
            var when = emptyAt.ToLocalTime().ToString("ddd HH:mm", CultureInfo.GetCultureInfo("pt-BR")).Replace(".", "");
            return ($"Esgota em ~{span} ({when})", Theme.Red);
        }
        return ($"Dura até renovar · sobram ~{Math.Clamp(100 - w.UsedPercent * 100 / pace, 0, 100):0}%", Theme.Green);
    }

    private new static void Text(Graphics g, string text, Font font, Color color, float x, float y, float? width = null)
    {
        using var brush = new SolidBrush(color);
        if (width is { } w)
            using (var format = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
                g.DrawString(text, font, brush, new RectangleF(x, y, w, font.Height + 4), format);
        else g.DrawString(text, font, brush, x, y);
    }

    private static void RightText(Graphics g, string text, Font font, Color color, float right, float y)
    {
        using var brush = new SolidBrush(color);
        g.DrawString(text, font, brush, right - g.MeasureString(text, font).Width, y);
    }
}
