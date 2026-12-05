using System.Drawing.Drawing2D;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace AIUsageMonitor;

/// <summary>
/// QuotaDesk's own notice in the corner of the screen, only while Windows holds its balloons: a program in
/// full screen or "Não incomodar". Never over a full-screen game or a presentation. It takes no focus and does not
/// replace the balloon, which still goes to the Windows list. Also hosts interactive permission asks.
/// </summary>
internal static class NoticePopup
{
    private const int Busy = 2;   // SHQueryUserNotificationState: 3 = full-screen game, 4 = presentation, 5 = accepts, 6 = quiet time
    private const int Most = 3;
    private static readonly List<NoticePopupForm> Open = [];

    /// <summary>The click on the notice: opens what it is about (set by the app).</summary>
    internal static Action<NoticeKind?>? Clicked { get; set; }

    /// <param name="state">What Windows says it would do with a notice; null = could not ask.</param>
    /// <param name="quiet">"Não incomodar": 0 off, 1 priority only, 2 alarms only; null = could not ask.</param>
    internal static bool Held(int? state, uint? quiet) => state is not (3 or 4) && (state is Busy or 6 || quiet is 1 or 2);

    internal static bool HeldNow() => Held(State(), Quiet());

    /// <summary>False only when Windows reports a full-screen game (3) or presentation mode (4).</summary>
    internal static bool MayAskForState(int? state) => state is not (3 or 4);

    internal static bool MayAsk() => MayAskForState(State());

    /// <summary>Strips control and bidi-override characters from agent text and bounds length before measuring.</summary>
    internal static string CleanText(string? raw, bool singleLine = false, int maxChars = 600)
    {
        if (string.IsNullOrEmpty(raw)) return "";
        var sb = new StringBuilder(Math.Min(raw.Length, maxChars));
        var truncated = false;
        for (var i = 0; i < raw.Length; i++)
        {
            var c = raw[i];
            if (IsBidiOrInvisible(c)) continue;
            if (c == '\r')
            {
                if (i + 1 < raw.Length && raw[i + 1] == '\n') i++;
                c = '\n';
            }
            if (c == '\n')
            {
                if (!AppendClean(sb, singleLine ? ' ' : '\n', maxChars)) { truncated = true; break; }
                continue;
            }
            if (c == '\t')
            {
                if (!AppendClean(sb, ' ', maxChars)) { truncated = true; break; }
                continue;
            }
            if (char.IsControl(c)) continue;
            if (!AppendClean(sb, c, maxChars)) { truncated = true; break; }
        }
        var result = sb.ToString().Trim();
        if (truncated && result.Length > 0 && !result.EndsWith('…')) result += "…";
        return result;
    }

    private static bool AppendClean(StringBuilder sb, char c, int maxChars)
    {
        if (sb.Length >= maxChars) return false;
        sb.Append(c);
        return true;
    }

    private static bool IsBidiOrInvisible(char c) =>
        c is (>= '\u202A' and <= '\u202E') or (>= '\u2066' and <= '\u2069') or '\u200E' or '\u200F' or '\u200B'
            or '\u200C' or '\u200D' or '\uFEFF' or '\u061C'
        || CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.Format;

    [DllImport("shell32.dll")] private static extern int SHQueryUserNotificationState(out int state);
    [DllImport("ntdll.dll")] private static extern int NtQueryWnfStateData(ref ulong name, IntPtr type, IntPtr scope, out uint stamp, out uint data, ref uint size);

    private static int? State()
    {
        try { return SHQueryUserNotificationState(out var state) == 0 ? state : null; }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { return null; }
    }

    private static uint? Quiet()
    {
        try
        {
            ulong name = 0x0D83063EA3BF1C75;   // WNF_SHEL_QUIETHOURS_ACTIVE_PROFILE_CHANGED
            uint size = 4;
            return NtQueryWnfStateData(ref name, IntPtr.Zero, IntPtr.Zero, out _, out var value, ref size) == 0 && size == 4 ? value : null;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { return null; }
    }

    /// <summary>Shows the notice if Windows would hold the balloon. Takes over the picture.</summary>
    internal static void ShowIfHeld(Func<Bitmap> icon, NoticeKind? kind, string title, string text)
    {
        if (!Application.MessageLoop || !HeldNow()) return;
        try { Show(icon(), kind, title, text); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or ExternalException or ArgumentException or InvalidOperationException) { }
    }

    internal static NoticePopupForm Show(Bitmap icon, NoticeKind? kind, string title, string text)
    {
        // The screen where the user is; the newest at the bottom, the older ones pushed up.
        var screen = Screen.FromPoint(Cursor.Position);
        while (Open.Count >= Most)
        {
            var victim = Open.FirstOrDefault(f => !f.IsAsk);
            if (victim is null) break;
            Open.Remove(victim);
            victim.Close();
        }
        var form = new NoticePopupForm(icon, title, text);
        if (Open.Count >= Most)
        {
            // Ask popups cannot be knocked down by a regular notice arriving later.
            form.Close();
            form.Dispose();
            return form;
        }
        form.FormClosed += (_, _) => { if (Open.Remove(form)) Arrange(); };
        form.Opened += () => Clicked?.Invoke(kind);
        form.PlaceOn(screen);
        Open.Add(form);
        Arrange();
        form.Show();
        return form;
    }

    internal static NoticePopupForm ShowAsk(Bitmap icon, string key, string title, string text, string? warning, bool more, Action allow, Action deny, Action open)
    {
        var existing = Open.FirstOrDefault(f => f.IsAsk && !f.IsDisposed && string.Equals(f.Key, key, StringComparison.Ordinal));
        if (existing is not null)
        {
            if (!existing.OwnsBitmap(icon)) icon.Dispose();
            return existing;
        }
        var screen = Screen.FromPoint(Cursor.Position);
        while (Open.Count >= Most)
        {
            // Evict common notices first so interactive asks stay up until only asks remain.
            var victim = Open.FirstOrDefault(f => !f.IsAsk) ?? Open[0];
            Open.Remove(victim);
            victim.Close();
        }
        var form = new NoticePopupForm(icon, key, title, text, warning, more, allow, deny, open);
        form.FormClosed += (_, _) => { if (Open.Remove(form)) Arrange(); };
        form.PlaceOn(screen);
        Open.Add(form);
        Arrange();
        form.Show();
        return form;
    }

    internal static void CloseKey(string key)
    {
        foreach (var form in Open.Where(f => f.IsAsk && string.Equals(f.Key, key, StringComparison.Ordinal)).ToList())
            form.Close();
    }

    private static void Arrange()
    {
        foreach (var group in Open.GroupBy(f => f.Screen.DeviceName).ToList())
        {
            var bottom = group.First().Screen.WorkingArea.Bottom;
            foreach (var form in group.Reverse())
            {
                bottom -= form.Height + form.Gap;
                var next = new Point(form.Screen.WorkingArea.Right - form.Width - form.Gap, bottom);
                if (form.Location != next)
                {
                    form.Location = next;
                    form.Repositioned();
                }
            }
        }
    }

    internal static int OpenForTests => Open.Count;
    internal static void CloseAll() { foreach (var f in Open.ToList()) f.Close(); }
}

/// <summary>The notice itself: icon, title and text; 8 s on screen for notices, 45 s with action buttons for asks.</summary>
internal sealed class NoticePopupForm : Form
{
    private const int W = 380, Pad = 14, IconSize = 44, GuardMs = 700;

    private enum HitTarget { None, Body, Close, Allow, Deny, Open }

    private readonly Bitmap _icon;
    private readonly string _key = "";
    private readonly string _title, _text;
    private readonly string? _warning;
    private readonly bool _isAsk, _more;
    private readonly Action? _allow, _deny, _open;
    private readonly System.Windows.Forms.Timer _life = new() { Interval = 250 };
    private float _s = 1;
    private int _left = 8_000, _guardLeft;
    private bool _hover, _overClose, _acted;
    private HitTarget _hoverTarget, _downTarget;
    private RectangleF _allowRect, _denyRect, _openRect;

    internal event Action? Opened;
    internal Screen Screen { get; private set; } = Screen.PrimaryScreen!;
    internal int Gap => Px(14);
    internal bool IsAsk => _isAsk;
    internal string Key => _key;
    internal bool ButtonsArmed => _isAsk && _guardLeft <= 0 && !_acted && !IsDisposed;
    internal int GuardRemainingMs => _guardLeft;

    public NoticePopupForm(Bitmap icon, string title, string text)
    {
        (_icon, _title, _text) = (icon, title, text);
        InitCommon(title, text, 8_000);
    }

    internal NoticePopupForm(Bitmap icon, string key, string title, string text, string? warning, bool more, Action allow, Action deny, Action open)
    {
        _icon = icon;
        _key = key ?? "";
        _title = NoticePopup.CleanText(title, singleLine: true, maxChars: 200);
        _text = NoticePopup.CleanText(text, singleLine: false, maxChars: 600);
        var cleanWarn = NoticePopup.CleanText(warning, singleLine: false, maxChars: 240);
        _warning = cleanWarn.Length == 0 ? null : cleanWarn;
        _isAsk = true;
        _more = more;
        _allow = allow;
        _deny = deny;
        _open = open;
        _guardLeft = GuardMs;
        InitCommon(_title, _text, 45_000);
        _life.Interval = 50;
    }

    private void InitCommon(string title, string text, int lifeMs)
    {
        _left = lifeMs;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        AutoScaleMode = AutoScaleMode.None;
        Text = AccessibleName = title;
        AccessibleDescription = text;
        AccessibleRole = AccessibleRole.Alert;
        BackColor = Back;
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint, true);
        Cursor = Cursors.Hand;
        _life.Tick += (_, _) => TickLife(_life.Interval);
    }

    internal bool OwnsBitmap(Bitmap candidate) => ReferenceEquals(_icon, candidate);

    private void TickLife(int ms)
    {
        if (_isAsk && _guardLeft > 0)
        {
            _guardLeft = Math.Max(0, _guardLeft - ms);
            if (_guardLeft == 0)
            {
                _life.Interval = 250;
                UpdateCursor();
                Invalidate();
            }
        }
        if (!_hover && (_left -= ms) <= 0) Close();
    }

    internal void Repositioned()
    {
        if (!_isAsk || _acted || IsDisposed) return;
        ArmGuard();
    }

    private void ArmGuard()
    {
        _guardLeft = GuardMs;
        _downTarget = HitTarget.None;
        _life.Interval = 50;
        UpdateCursor();
        Invalidate();
    }

    /// <summary>Advances the guard and lifetime clocks for deterministic testing.</summary>
    internal void AdvanceWait(int ms)
    {
        if (ms <= 0 || IsDisposed) return;
        TickLife(ms);
    }

    private static Color Back => Theme.Modern ? Theme.ModernRaised : Color.FromArgb(16, 20, 34);
    private static Color Edge => Theme.Modern ? Color.FromArgb(77, 82, 90) : Color.FromArgb(66, 80, 112);

    protected override bool ShowWithoutActivation => true;
    protected override CreateParams CreateParams
    {
        get { var p = base.CreateParams; p.ExStyle |= 0x08000000 | 0x80 | 0x8; return p; }   // no activation, no Alt+Tab, above all
    }

    private int Px(float v) => (int)Math.Round(v * _s);

    [DllImport("shcore.dll")] private static extern int GetDpiForMonitor(IntPtr monitor, int type, out uint x, out uint y);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(POINT p, int flags);
    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }

    /// <summary>Sized for that screen before it exists there: a window moved between scales would be resized by Windows.</summary>
    internal void PlaceOn(Screen screen, float? scale = null)
    {
        Screen = screen;
        uint dpi = 96;
        if (scale is null)
            try { if (GetDpiForMonitor(MonitorFromPoint(new POINT { X = screen.Bounds.X + 10, Y = screen.Bounds.Y + 10 }, 2), 0, out var x, out _) == 0) dpi = x; }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { }
        _s = scale ?? dpi / 96f;
        using var bmp = new Bitmap(1, 1);
        using var g = Graphics.FromImage(bmp);
        if (!_isAsk)
        {
            var text = Lines(g);
            Size = new Size(Px(W), Math.Max(Px(Pad * 2 + IconSize), Px(Pad * 2) + Px(24) + text));
        }
        else
        {
            var (_, _, totalH) = MeasureAskLayout(g);
            Size = new Size(Px(W), Math.Max(Px(Pad * 2 + IconSize), totalH));
            ComputeButtonRects(g, Size.Height);
        }
        using var path = Theme.Rounded(new RectangleF(0, 0, Width, Height), Px(12));
        Region = new Region(path);
        Location = new Point(screen.WorkingArea.Right - Width - Gap, screen.WorkingArea.Bottom - Height - Gap);
    }

    private Font TitleFont => new("Segoe UI Semibold", 15f * _s, FontStyle.Regular, GraphicsUnit.Pixel);
    private Font TextFont => new("Segoe UI", 13.5f * _s, FontStyle.Regular, GraphicsUnit.Pixel);
    private Font WarningFont => new("Segoe UI Semibold", 12.5f * _s, FontStyle.Regular, GraphicsUnit.Pixel);
    private Font AskTextFont => new("Consolas", 12.5f * _s, FontStyle.Regular, GraphicsUnit.Pixel);
    private Font ButtonFont => new("Segoe UI Semibold", 12.5f * _s, FontStyle.Regular, GraphicsUnit.Pixel);
    private float TextLeft => Px(Pad + IconSize + 12);
    private float TextWidth => Px(W) - TextLeft - Px(Pad);
    private int Lines(Graphics g)
    {
        using var font = TextFont;
        var line = font.GetHeight(g);
        var wanted = g.MeasureString(_text, font, new SizeF(TextWidth, 4096), StringFormat.GenericTypographic).Height;
        return (int)Math.Ceiling(Math.Min(wanted, line * 3 + 2));
    }

    private static int MeasureLines(Graphics g, string text, Font font, float width, int maxLines)
    {
        if (string.IsNullOrEmpty(text)) return 0;
        var line = font.GetHeight(g);
        var wanted = g.MeasureString(text, font, new SizeF(Math.Max(1, width), 4096), StringFormat.GenericTypographic).Height;
        return (int)Math.Ceiling(Math.Min(wanted, line * maxLines + 2));
    }

    private (int WarnH, int TextH, int TotalH) MeasureAskLayout(Graphics g)
    {
        var y = Px(Pad + 22);
        var warnH = 0;
        if (!string.IsNullOrEmpty(_warning))
        {
            using var wf = WarningFont;
            warnH = MeasureLines(g, _warning, wf, TextWidth, 2);
            y += warnH + Px(6);
        }
        using var tf = AskTextFont;
        var textH = Math.Max((int)Math.Ceiling(tf.GetHeight(g)), MeasureLines(g, _text, tf, TextWidth, 4));
        y += textH + Px(12) + Px(28) + Px(Pad);
        return (warnH, textH, y);
    }

    private void ComputeButtonRects(Graphics g, int totalHeight)
    {
        var btnH = Px(28);
        var btnY = totalHeight - Px(Pad) - btnH;
        using var font = ButtonFont;
        using var fmt = (StringFormat)StringFormat.GenericTypographic.Clone();
        fmt.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces | StringFormatFlags.NoWrap;
        float Measure(string label, float pad) => (float)Math.Ceiling(g.MeasureString(label, font, 1000, fmt).Width) + Px(pad);

        var openLabel = _more ? "Ver tudo no T3" : "Ver no T3";
        var wAllow = Measure("Aprovar", 22);
        var wDeny = Measure("Recusar", 20);
        var wOpen = Measure(openLabel, 14);

        _allowRect = new RectangleF(TextLeft, btnY, wAllow, btnH);
        _denyRect = new RectangleF(_allowRect.Right + Px(8), btnY, wDeny, btnH);
        var openX = Math.Max(_denyRect.Right + Px(6), Px(W) - Px(Pad) - wOpen);
        var maxOpenW = Math.Max(Px(40), Px(W) - Px(Pad) - openX);
        _openRect = new RectangleF(openX, btnY, Math.Min(wOpen, maxOpenW), btnH);
    }

    private RectangleF CloseBox => new(Width - Px(32), Px(6), Px(26), Px(26));

    protected override void OnShown(EventArgs e) { base.OnShown(e); _life.Start(); }
    protected override void OnPaint(PaintEventArgs e) => Draw(e.Graphics);

    internal void Draw(Graphics g)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAlias;   // grid fit spread the letters apart at 100%
        var bg = _isAsk
            ? (_hoverTarget == HitTarget.Body ? ControlPaint.Light(Back, 0.05f) : Back)
            : (_hover ? ControlPaint.Light(Back, 0.12f) : Back);
        g.Clear(bg);
        using (var path = Theme.Rounded(new RectangleF(0.75f, 0.75f, Width - 1.5f, Height - 1.5f), Px(12)))
        using (var pen = new Pen(Edge, 1.5f)) g.DrawPath(pen, path);
        g.DrawImage(_icon, new RectangleF(Px(Pad), Px(Pad), Px(IconSize), Px(IconSize)));
        using var format = new StringFormat(StringFormat.GenericTypographic) { Trimming = StringTrimming.EllipsisCharacter };
        using (var font = TitleFont)
        using (var ink = new SolidBrush(Color.FromArgb(241, 240, 238)))
        using (var one = new StringFormat(format) { FormatFlags = StringFormatFlags.NoWrap })
            g.DrawString(_title, font, ink, new RectangleF(TextLeft, Px(Pad - 3), TextWidth - Px(22), Px(26)), one);
        if (!_isAsk)
        {
            using var font = TextFont;
            using var ink = new SolidBrush(Color.FromArgb(190, 194, 201));
            using var whole = new StringFormat(format) { FormatFlags = StringFormatFlags.LineLimit };   // whole lines only
            g.DrawString(_text, font, ink, new RectangleF(TextLeft, Px(Pad + 22), TextWidth, Lines(g) + 1), whole);
        }
        else
        {
            DrawAskBody(g, format);
        }
        var c = CloseBox;
        using var cross = new Pen(_overClose ? Color.White : Color.FromArgb(150, 154, 162), 1.6f * _s) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        var (cx, cy, r) = (c.X + c.Width / 2, c.Y + c.Height / 2, 4.5f * _s);
        g.DrawLine(cross, cx - r, cy - r, cx + r, cy + r);
        g.DrawLine(cross, cx + r, cy - r, cx - r, cy + r);
    }

    private void DrawAskBody(Graphics g, StringFormat baseFormat)
    {
        var (warnH, textH, _) = MeasureAskLayout(g);
        ComputeButtonRects(g, Height);
        var y = (float)Px(Pad + 22);
        using var whole = new StringFormat(baseFormat) { FormatFlags = StringFormatFlags.LineLimit };
        if (warnH > 0 && _warning is not null)
        {
            using var wf = WarningFont;
            using var wInk = new SolidBrush(Theme.Amber);
            g.DrawString(_warning, wf, wInk, new RectangleF(TextLeft, y, TextWidth, warnH + 1), whole);
            y += warnH + Px(6);
        }
        using (var tf = AskTextFont)
        using (var tInk = new SolidBrush(Color.FromArgb(212, 216, 224)))
            g.DrawString(_text, tf, tInk, new RectangleF(TextLeft, y, TextWidth, textH + 1), whole);

        var armed = ButtonsArmed;
        using var btnFont = ButtonFont;
        using var center = new StringFormat(StringFormat.GenericTypographic)
        {
            Alignment = StringAlignment.Center,
            LineAlignment = StringAlignment.Center,
            FormatFlags = StringFormatFlags.NoWrap,
            Trimming = StringTrimming.EllipsisCharacter
        };

        // Primary button: Aprovar
        var allowFill = !armed
            ? Color.FromArgb(52, 58, 68)
            : _downTarget == HitTarget.Allow ? Color.FromArgb(24, 112, 210)
            : _hoverTarget == HitTarget.Allow ? Color.FromArgb(56, 162, 255)
            : Color.FromArgb(30, 136, 245);
        var allowInk = armed ? Color.White : Color.FromArgb(135, 140, 150);
        DrawAskButton(g, _allowRect, "Aprovar", btnFont, center, allowFill, null, allowInk);

        // Secondary button: Recusar
        var denyFill = !armed
            ? Color.FromArgb(36, 40, 46)
            : _downTarget == HitTarget.Deny ? Color.FromArgb(44, 48, 56)
            : _hoverTarget == HitTarget.Deny ? Color.FromArgb(62, 67, 75)
            : (Theme.Modern ? Color.FromArgb(50, 54, 60) : Color.FromArgb(28, 34, 56));
        var denyEdge = armed ? Edge : Color.FromArgb(60, 64, 72);
        var denyInk = armed ? Color.FromArgb(232, 234, 238) : Color.FromArgb(120, 125, 134);
        DrawAskButton(g, _denyRect, "Recusar", btnFont, center, denyFill, denyEdge, denyInk);

        // Text button: Ver no T3 / Ver tudo no T3
        Color? openFill = armed && _downTarget == HitTarget.Open ? Color.FromArgb(46, 50, 58)
            : armed && _hoverTarget == HitTarget.Open ? Color.FromArgb(42, 46, 54)
            : null;
        var openInk = !armed ? Color.FromArgb(110, 115, 124) : _hoverTarget == HitTarget.Open ? Color.White : Color.FromArgb(182, 190, 206);
        DrawAskButton(g, _openRect, _more ? "Ver tudo no T3" : "Ver no T3", btnFont, center, openFill, null, openInk);
    }

    private void DrawAskButton(Graphics g, RectangleF rect, string label, Font font, StringFormat fmt, Color? fill, Color? edge, Color ink)
    {
        if (rect.Width <= 1 || rect.Height <= 1) return;
        using var path = Theme.Rounded(rect, Px(7));
        if (fill is { } f)
        {
            using var brush = new SolidBrush(f);
            g.FillPath(brush, path);
        }
        if (edge is { } e)
        {
            using var pen = new Pen(e, Math.Max(1f, _s));
            g.DrawPath(pen, path);
        }
        using var textBrush = new SolidBrush(ink);
        g.DrawString(label, font, textBrush, rect, fmt);
    }

    private HitTarget HitTest(Point location)
    {
        if (CloseBox.Contains(location)) return HitTarget.Close;
        if (!_isAsk) return HitTarget.Body;
        if (_allowRect.Contains(location)) return HitTarget.Allow;
        if (_denyRect.Contains(location)) return HitTarget.Deny;
        if (_openRect.Contains(location)) return HitTarget.Open;
        return HitTarget.Body;
    }

    private void UpdateCursor()
    {
        if (!_isAsk) return;
        var overLockedButton = !ButtonsArmed && _hoverTarget is HitTarget.Allow or HitTarget.Deny or HitTarget.Open;
        Cursor = overLockedButton ? Cursors.Default : Cursors.Hand;
    }

    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e)
    {
        _hover = _overClose = false;
        _hoverTarget = HitTarget.None;
        _downTarget = HitTarget.None;
        _left = Math.Max(_left, 2_500);
        UpdateCursor();
        Invalidate();
        base.OnMouseLeave(e);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var over = CloseBox.Contains(e.Location);
        var target = HitTest(e.Location);
        if (over == _overClose && target == _hoverTarget) return;
        _overClose = over;
        _hoverTarget = target;
        UpdateCursor();
        Invalidate();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (!_isAsk) return;
        HandleAskMouseDown(e.Location, e.Button);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (!_isAsk)
        {
            if (e.Button != MouseButtons.Left) return;
            Press(CloseBox.Contains(e.Location));
            return;
        }
        HandleAskMouseUp(e.Location, e.Button);
    }

    private void HandleAskMouseDown(Point location, MouseButtons button)
    {
        if (button != MouseButtons.Left) { _downTarget = HitTarget.None; return; }
        var target = HitTest(location);
        if (target is HitTarget.Allow or HitTarget.Deny or HitTarget.Open && !ButtonsArmed)
        {
            _downTarget = HitTarget.None;
            return;
        }
        _downTarget = target;
        Invalidate();
    }

    private bool HandleAskMouseUp(Point location, MouseButtons button)
    {
        var down = _downTarget;
        _downTarget = HitTarget.None;
        if (button != MouseButtons.Left || down == HitTarget.None) { Invalidate(); return false; }
        var up = HitTest(location);
        if (up != down) { Invalidate(); return false; }
        if (up == HitTarget.Close) return PressAsk(HitTarget.Close);
        if (up is HitTarget.Allow or HitTarget.Deny or HitTarget.Open && !ButtonsArmed) { Invalidate(); return false; }
        return PressAsk(up);
    }

    private bool PressAsk(HitTarget target)
    {
        if (_acted) return false;
        _acted = true;
        Close();
        switch (target)
        {
            case HitTarget.Allow: _allow?.Invoke(); return true;
            case HitTarget.Deny: _deny?.Invoke(); return true;
            case HitTarget.Open or HitTarget.Body: _open?.Invoke(); return true;
            default: return false;
        }
    }

    /// <summary>Simulates a left click on a button/area ("allow", "deny", "open", "body", "close") for tests.</summary>
    internal bool SimulateClick(string which) => SimulateMouseDownUp(which, which);

    internal bool SimulateMouseDownUp(string downWhich, string upWhich)
    {
        if (!_isAsk)
        {
            if (downWhich != upWhich) return false;
            Press(string.Equals(upWhich, "close", StringComparison.OrdinalIgnoreCase));
            return true;
        }
        var downPt = PointForTarget(downWhich);
        var upPt = PointForTarget(upWhich);
        HandleAskMouseDown(downPt, MouseButtons.Left);
        return HandleAskMouseUp(upPt, MouseButtons.Left);
    }

    private Point PointForTarget(string which)
    {
        static Point Center(RectangleF r) => new((int)Math.Round(r.X + r.Width / 2), (int)Math.Round(r.Y + r.Height / 2));
        return which.ToLowerInvariant() switch
        {
            "allow" => Center(_allowRect),
            "deny" => Center(_denyRect),
            "open" => Center(_openRect),
            "close" => Center(CloseBox),
            _ => new Point(Px(Pad), Height - Px(Pad))
        };
    }

    /// <summary>Closed first: what it opens must not find this window in front of it.</summary>
    internal void Press(bool onClose)
    {
        Close();
        if (!onClose) Opened?.Invoke();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { _life.Dispose(); _icon.Dispose(); }
        base.Dispose(disposing);
    }
}

internal static class NoticePopupChecks
{
    internal static IEnumerable<(string Name, bool Ok)> Run()
    {
        yield return ("aviso próprio: só quando o Windows segura (tela cheia ou Não incomodar)", NoticePopup.Held(2, 0) && NoticePopup.Held(5, 1) && NoticePopup.Held(5, 2) && NoticePopup.Held(6, null) && !NoticePopup.Held(5, 0) && !NoticePopup.Held(5, null));
        yield return ("aviso próprio: nunca por cima de jogo em tela cheia ou apresentação", !NoticePopup.Held(3, 2) && !NoticePopup.Held(4, 2) && !NoticePopup.Held(3, 0));
        yield return ("aviso próprio: sem resposta do Windows, fica só o balão", !NoticePopup.Held(null, null) && !NoticePopup.Held(null, 0) && !NoticePopup.Held(1, 0));
        yield return ("pedir permissão: só bloqueia em jogo em tela cheia (3) ou apresentação (4)",
            !NoticePopup.MayAskForState(3) && !NoticePopup.MayAskForState(4)
            && NoticePopup.MayAskForState(null) && NoticePopup.MayAskForState(1) && NoticePopup.MayAskForState(2) && NoticePopup.MayAskForState(5) && NoticePopup.MayAskForState(6));

        var dirty = "rm \u202Etxt.evilexe\u202C \u2066--force\u2069\u200B\u200E\u200F\x1B[31m\x07";
        var cleaned = NoticePopup.CleanText(dirty);
        yield return ("limpeza tira controles e marcas bidi",
            !cleaned.Contains('\u202E') && !cleaned.Contains('\u202C') && !cleaned.Contains('\u2066') && !cleaned.Contains('\u2069')
            && !cleaned.Contains('\u200B') && !cleaned.Contains('\u200E') && !cleaned.Contains('\u200F')
            && !cleaned.Contains('\x1B') && !cleaned.Contains('\x07') && cleaned.StartsWith("rm ", StringComparison.Ordinal));

        var huge = NoticePopup.CleanText(new string('a', 50_000));
        yield return ("limpeza limita texto gigante sem quebrar", huge.Length <= 601 && huge.EndsWith('…'));

        var allowed = 0; var denied = 0; var opened = 0;
        using var fGuard = new NoticePopupForm(ToolToast.KindBitmap(NoticeKind.Habblaud, 64), "k1", "Título", "git status", "Risco", true, () => allowed++, () => denied++, () => opened++);
        fGuard.PlaceOn(Screen.PrimaryScreen!, 1f);
        var early = fGuard.SimulateClick("allow");
        fGuard.AdvanceWait(400);
        var mid = fGuard.SimulateClick("deny");
        fGuard.AdvanceWait(350);
        var mismatch = fGuard.SimulateMouseDownUp("allow", "deny");
        yield return ("botões não disparam antes de 700 ms nem em botões diferentes", !early && !mid && !mismatch && allowed == 0 && denied == 0 && fGuard.ButtonsArmed);

        var okClick = fGuard.SimulateClick("allow");
        var secondClick = fGuard.SimulateClick("deny");
        yield return ("ação dispara no máximo uma vez", okClick && !secondClick && allowed == 1 && denied == 0 && opened == 0 && fGuard.IsDisposed);

        var xCalls = 0;
        using var fClose = new NoticePopupForm(ToolToast.KindBitmap(NoticeKind.Habblaud, 64), "k2", "Título", "echo ok", null, false, () => xCalls++, () => xCalls++, () => xCalls++);
        fClose.PlaceOn(Screen.PrimaryScreen!, 1f);
        fClose.SimulateClick("close");
        yield return ("X fecha sem chamar nenhuma ação", xCalls == 0 && fClose.IsDisposed);

        var bodyOpen = 0;
        using var fBody = new NoticePopupForm(ToolToast.KindBitmap(NoticeKind.Habblaud, 64), "k3", "Título", "echo ok", null, false, () => { }, () => { }, () => bodyOpen++);
        fBody.PlaceOn(Screen.PrimaryScreen!, 1f);
        fBody.SimulateClick("body");
        yield return ("clicar fora dos botões chama open", bodyOpen == 1 && fBody.IsDisposed);
    }

    /// <summary>--preview-notice: pictures in both styles and scales, and the window's behaviour. Off the screen.</summary>
    internal static int Shoot(string folder)
    {
        Directory.CreateDirectory(folder);
        var log = new List<string>();
        void Check(string name, bool ok) => log.Add((ok ? "ok   " : "FAIL ") + name);
        var texts = new (string Tag, string Title, string Text)[]
        {
            ("um", "Habblaud · Agente A precisa de você", "Aprovar um comando"),
            ("longo", "Habblaud · " + new string('n', 90), "Texto bem comprido de um agente que explica em detalhes o que precisa, " + string.Join(" ", Enumerable.Repeat("e continua falando mais um pouco", 8))),
            ("linhas", "QuotaDesk · Lembretes", "14:00 Programar posts\n15:30 Ligar para o contador\n18:00 Academia"),
        };
        var askCases = new (string Tag, string Title, string Text, string? Warning, bool More, bool Armed)[]
        {
            ("ask-aviso", "Claude · Permissão de comando", "git push --force-with-lease origin feat/approval-bar", "Altera o histórico remoto no repositório", true, true),
            ("ask-simples", "Codex · Rodar testes", "dotnet test tests/QuotaDesk.Tests.csproj -c Release", null, false, false),
            ("ask-longo", "Antigravity · " + new string('X', 80), "powershell -NoProfile -Command \"Get-ChildItem -Recurse D:\\Exemplo\\App\\dados | Where-Object { $_.Length -gt 1024 } | Select-Object FullName, Length, LastWriteTime\"", "Comando longo com acesso ao disco em várias pastas do projeto e leitura recursiva de metadados", true, true),
        };
        foreach (var modern in new[] { true, false })
            foreach (var scale in new[] { 1f, 1.5f })
            {
                Theme.Modern = modern;
                foreach (var (tag, title, text) in texts)
                {
                    using var form = new NoticePopupForm(ToolToast.KindBitmap(NoticeKind.Habblaud, 64), title, text);
                    form.PlaceOn(Screen.PrimaryScreen!, scale);
                    using var bmp = new Bitmap(form.Width, form.Height);
                    using (var g = Graphics.FromImage(bmp)) form.Draw(g);
                    bmp.Save(Path.Combine(folder, $"aviso-{tag}-{(modern ? "moderno" : "voxel")}-{scale * 100:0}.png"));
                    Check($"tamanho {tag} {scale} ({form.Width}x{form.Height})", form.Width == (int)Math.Round(380 * scale) && form.Height <= 140 * scale);
                }
                foreach (var (tag, title, text, warn, more, armed) in askCases)
                {
                    using var form = new NoticePopupForm(ToolToast.KindBitmap(NoticeKind.Habblaud, 64), tag, title, text, warn, more, () => { }, () => { }, () => { });
                    form.PlaceOn(Screen.PrimaryScreen!, scale);
                    if (armed) form.AdvanceWait(750);
                    using var bmp = new Bitmap(form.Width, form.Height);
                    using (var g = Graphics.FromImage(bmp)) form.Draw(g);
                    bmp.Save(Path.Combine(folder, $"aviso-{tag}-{(modern ? "moderno" : "voxel")}-{scale * 100:0}.png"));
                    Check($"tamanho {tag} {scale} ({form.Width}x{form.Height})", form.Width == (int)Math.Round(380 * scale) && form.Height <= 320 * scale);
                }
            }
        Theme.Modern = true;
        using var host = new Form { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(-30000, -30000), Size = new Size(200, 100) };
        host.Shown += async (_, _) =>
        {
            try
            {
                host.Activate();
                NoticeKind? clicked = null;
                var clicks = 0;
                NoticePopup.Clicked = k => { clicked = k; clicks++; };
                NoticePopupForm New(string t) => NoticePopup.Show(ToolToast.KindBitmap(NoticeKind.Habblaud, 64), NoticeKind.Habblaud, t, "teste");
                var active = Form.ActiveForm;
                var first = New("1");
                await Task.Delay(300);
                Check("não rouba o foco", Form.ActiveForm == active && !first.Focused);
                var area = first.Screen.WorkingArea;
                Check("fica no canto, inteiro na tela", area.Contains(first.Bounds) && area.Right - first.Right < 40 && area.Bottom - first.Bottom < 40);
                var second = New("2"); var third = New("3"); var fourth = New("4");
                await Task.Delay(200);
                Check("no máximo três, e o mais antigo sai", NoticePopup.OpenForTests == 3 && first.IsDisposed);
                Check("empilham sem se cobrir", !second.Bounds.IntersectsWith(third.Bounds) && !third.Bounds.IntersectsWith(fourth.Bounds) && second.Top < third.Top && third.Top < fourth.Top);
                fourth.Press(onClose: true);
                await Task.Delay(100);
                Check("o X fecha sem abrir nada", clicks == 0 && NoticePopup.OpenForTests == 2);
                Check("os outros descem", area.Bottom - third.Bottom < 40);
                third.Press(onClose: false);
                await Task.Delay(100);
                Check("o clique abre o assunto do aviso", clicks == 1 && clicked == NoticeKind.Habblaud && NoticePopup.OpenForTests == 1);
                var shown = System.Diagnostics.Stopwatch.StartNew();
                var alone = New("5");
                while (!alone.IsDisposed && shown.ElapsedMilliseconds < 14_000) await Task.Delay(100);
                Check($"some sozinho ({shown.ElapsedMilliseconds} ms)", alone.IsDisposed && shown.ElapsedMilliseconds is > 7_000 and < 13_000);
                NoticePopup.CloseAll();
                Check("fechar todos não deixa nada", NoticePopup.OpenForTests == 0);

                // Interactive ask behaviour: same key, 700 ms on appear and on reposition, X silent, once-only, protected against common notice.
                var allowCount = 0; var denyCount = 0; var openCount = 0;
                var ask1 = NoticePopup.ShowAsk(ToolToast.KindBitmap(NoticeKind.Habblaud, 64), "req-1", "Claude · Comando", "npm test", "Executa script local", false, () => allowCount++, () => denyCount++, () => openCount++);
                var dup = NoticePopup.ShowAsk(ToolToast.KindBitmap(NoticeKind.Habblaud, 64), "req-1", "Claude · Outro", "outro", null, true, () => { }, () => { }, () => { });
                Check("mesmo key devolve o aviso existente", ReferenceEquals(ask1, dup) && NoticePopup.OpenForTests == 1);
                Check("botões travados nos primeiros 700 ms", !ask1.ButtonsArmed && !ask1.SimulateClick("allow") && allowCount == 0);
                ask1.AdvanceWait(750);
                Check("botões destravam após 700 ms", ask1.ButtonsArmed);

                // Pushing ask1 up by a common notice resets the 700 ms guard, and ask1 is not evicted by common notices.
                var c1 = New("c1");
                Check("mudar de posição por empilhamento trava botões por 700 ms", !ask1.ButtonsArmed && ask1.GuardRemainingMs == 700);
                var c2 = New("c2");
                var c3 = New("c3");
                await Task.Delay(150);
                Check("aviso com botões não cai com aviso comum (comum sai primeiro)", !ask1.IsDisposed && c1.IsDisposed && NoticePopup.OpenForTests == 3);

                // Closing c2 underneath repositions ask1 and re-arms 700 ms guard; X closes silently.
                ask1.AdvanceWait(750);
                c2.Close();
                await Task.Delay(100);
                Check("descer por empilhamento também trava 700 ms", !ask1.ButtonsArmed && ask1.GuardRemainingMs > 0);
                ask1.AdvanceWait(750);
                var fired = ask1.SimulateClick("allow");
                var closedBefore = false;
                var ask2 = NoticePopup.ShowAsk(ToolToast.KindBitmap(NoticeKind.Habblaud, 64), "req-2", "Codex", "echo 1", null, false, () => { }, () => { }, () => { });
                var refAsk2 = ask2;
                NoticePopup.CloseKey("req-2");
                closedBefore = refAsk2.IsDisposed;
                var ask3 = NoticePopup.ShowAsk(ToolToast.KindBitmap(NoticeKind.Habblaud, 64), "req-3", "Codex", "echo 2", null, true,
                    () => allowCount++, () => { closedBefore = closedBefore && NoticePopup.OpenForTests == 1; denyCount++; }, () => openCount++);
                ask3.AdvanceWait(750);
                ask3.SimulateClick("deny");
                ask3.SimulateClick("allow");
                var ask4 = NoticePopup.ShowAsk(ToolToast.KindBitmap(NoticeKind.Habblaud, 64), "req-4", "Codex", "echo 3", null, false, () => allowCount++, () => denyCount++, () => openCount++);
                ask4.SimulateClick("close");
                Check("dispara uma vez só, fecha antes e X não chama nada", fired && allowCount == 1 && denyCount == 1 && openCount == 0 && closedBefore && ask4.IsDisposed);
                NoticePopup.CloseAll();
            }
            catch (Exception ex) { log.Add("FAIL " + ex); }
            host.Close();
        };
        Application.Run(host);
        File.WriteAllLines(Path.Combine(folder, "aviso.txt"), log);
        return log.Any(l => l.StartsWith("FAIL", StringComparison.Ordinal)) ? 1 : 0;
    }
}
