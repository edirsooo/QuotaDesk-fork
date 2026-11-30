using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace AIUsageMonitor;

/// <summary>
/// QuotaDesk's own notice in the corner of the screen, only while Windows holds its balloons: a program in
/// full screen or "Não incomodar". Never over a full-screen game or a presentation. It takes no focus and does not
/// replace the balloon, which still goes to the Windows list.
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
        while (Open.Count >= Most) { var oldest = Open[0]; Open.RemoveAt(0); oldest.Close(); }
        var form = new NoticePopupForm(icon, title, text);
        form.FormClosed += (_, _) => { if (Open.Remove(form)) Arrange(); };
        form.Opened += () => Clicked?.Invoke(kind);
        form.PlaceOn(screen);
        Open.Add(form);
        Arrange();
        form.Show();
        return form;
    }

    private static void Arrange()
    {
        foreach (var group in Open.GroupBy(f => f.Screen.DeviceName).ToList())
        {
            var bottom = group.First().Screen.WorkingArea.Bottom;
            foreach (var form in group.Reverse())
            {
                bottom -= form.Height + form.Gap;
                form.Location = new Point(form.Screen.WorkingArea.Right - form.Width - form.Gap, bottom);
            }
        }
    }

    internal static int OpenForTests => Open.Count;
    internal static void CloseAll() { foreach (var f in Open.ToList()) f.Close(); }
}

/// <summary>The notice itself: icon, title and up to three lines; 8 s on screen, and it waits while the pointer is on it.</summary>
internal sealed class NoticePopupForm : Form
{
    private const int W = 380, Pad = 14, IconSize = 44;
    private readonly Bitmap _icon;
    private readonly string _title, _text;
    private readonly System.Windows.Forms.Timer _life = new() { Interval = 250 };
    private float _s = 1;
    private int _left = 8_000;
    private bool _hover, _overClose;

    internal event Action? Opened;
    internal Screen Screen { get; private set; } = Screen.PrimaryScreen!;
    internal int Gap => Px(14);

    public NoticePopupForm(Bitmap icon, string title, string text)
    {
        (_icon, _title, _text) = (icon, title, text);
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
        _life.Tick += (_, _) => { if (!_hover && (_left -= _life.Interval) <= 0) Close(); };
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
        var text = Lines(g);
        Size = new Size(Px(W), Math.Max(Px(Pad * 2 + IconSize), Px(Pad * 2) + Px(24) + text));
        using var path = Theme.Rounded(new RectangleF(0, 0, Width, Height), Px(12));
        Region = new Region(path);
        Location = new Point(screen.WorkingArea.Right - Width - Gap, screen.WorkingArea.Bottom - Height - Gap);
    }

    private Font TitleFont => new("Segoe UI Semibold", 15f * _s, FontStyle.Regular, GraphicsUnit.Pixel);
    private Font TextFont => new("Segoe UI", 13.5f * _s, FontStyle.Regular, GraphicsUnit.Pixel);
    private float TextLeft => Px(Pad + IconSize + 12);
    private float TextWidth => Px(W) - TextLeft - Px(Pad);
    private int Lines(Graphics g)
    {
        using var font = TextFont;
        var line = font.GetHeight(g);
        var wanted = g.MeasureString(_text, font, new SizeF(TextWidth, 4096), StringFormat.GenericTypographic).Height;
        return (int)Math.Ceiling(Math.Min(wanted, line * 3 + 2));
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
        g.Clear(_hover ? ControlPaint.Light(Back, 0.12f) : Back);
        using (var path = Theme.Rounded(new RectangleF(0.75f, 0.75f, Width - 1.5f, Height - 1.5f), Px(12)))
        using (var pen = new Pen(Edge, 1.5f)) g.DrawPath(pen, path);
        g.DrawImage(_icon, new RectangleF(Px(Pad), Px(Pad), Px(IconSize), Px(IconSize)));
        using var format = new StringFormat(StringFormat.GenericTypographic) { Trimming = StringTrimming.EllipsisCharacter };
        using (var font = TitleFont)
        using (var ink = new SolidBrush(Color.FromArgb(241, 240, 238)))
        using (var one = new StringFormat(format) { FormatFlags = StringFormatFlags.NoWrap })
            g.DrawString(_title, font, ink, new RectangleF(TextLeft, Px(Pad - 3), TextWidth - Px(22), Px(26)), one);
        using (var font = TextFont)
        using (var ink = new SolidBrush(Color.FromArgb(190, 194, 201)))
        using (var whole = new StringFormat(format) { FormatFlags = StringFormatFlags.LineLimit })   // whole lines only
            g.DrawString(_text, font, ink, new RectangleF(TextLeft, Px(Pad + 22), TextWidth, Lines(g) + 1), whole);
        var c = CloseBox;
        using var cross = new Pen(_overClose ? Color.White : Color.FromArgb(150, 154, 162), 1.6f * _s) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        var (cx, cy, r) = (c.X + c.Width / 2, c.Y + c.Height / 2, 4.5f * _s);
        g.DrawLine(cross, cx - r, cy - r, cx + r, cy + r);
        g.DrawLine(cross, cx + r, cy - r, cx - r, cy + r);
    }

    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hover = _overClose = false; _left = Math.Max(_left, 2_500); Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var over = CloseBox.Contains(e.Location);
        if (over == _overClose) return;
        _overClose = over;
        Invalidate();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button != MouseButtons.Left) return;
        Press(CloseBox.Contains(e.Location));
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
    }

    /// <summary>--preview-notice: pictures in both styles and scales, and the window's behaviour. Off the screen.</summary>
    internal static int Shoot(string folder)
    {
        Directory.CreateDirectory(folder);
        var log = new List<string>();
        void Check(string name, bool ok) => log.Add((ok ? "ok   " : "FAIL ") + name);
        var texts = new (string Tag, string Title, string Text)[]
        {
            ("um", "Habblaud · Paulo precisa de você", "Aprovar um comando"),
            ("longo", "Habblaud · " + new string('n', 90), "Texto bem comprido de um agente que explica em detalhes o que precisa, " + string.Join(" ", Enumerable.Repeat("e continua falando mais um pouco", 8))),
            ("linhas", "QuotaDesk · Lembretes", "14:00 Programar posts\n15:30 Ligar para o contador\n18:00 Academia"),
        };
        foreach (var modern in new[] { true, false })
            foreach (var scale in new[] { 1f, 1.5f })
                foreach (var (tag, title, text) in texts)
                {
                    Theme.Modern = modern;
                    using var form = new NoticePopupForm(ToolToast.KindBitmap(NoticeKind.Habblaud, 64), title, text);
                    form.PlaceOn(Screen.PrimaryScreen!, scale);
                    using var bmp = new Bitmap(form.Width, form.Height);
                    using (var g = Graphics.FromImage(bmp)) form.Draw(g);
                    bmp.Save(Path.Combine(folder, $"aviso-{tag}-{(modern ? "moderno" : "voxel")}-{scale * 100:0}.png"));
                    Check($"tamanho {tag} {scale} ({form.Width}x{form.Height})", form.Width == (int)Math.Round(380 * scale) && form.Height <= 140 * scale);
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
            }
            catch (Exception ex) { log.Add("FAIL " + ex); }
            host.Close();
        };
        Application.Run(host);
        File.WriteAllLines(Path.Combine(folder, "aviso.txt"), log);
        return log.Any(l => l.StartsWith("FAIL", StringComparison.Ordinal)) ? 1 : 0;
    }
}
