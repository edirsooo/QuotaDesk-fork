using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace AIUsageMonitor;

/// <summary>
/// The level of one sound (<see cref="SoundChannel"/>) as a slider in the panel's colours: a track, a knob and the
/// percentage beside it. It follows changes made elsewhere (the other slider, the mouse wheel over the speaker button).
/// Dragging, clicking on the track, the wheel and the arrow keys all work.
/// </summary>
internal sealed class VolumeSlider : Control
{
    private const int Min = 5, Max = 100, Step = 5;
    private static Color Accent => Theme.Modern ? Theme.ModernAccent : Color.FromArgb(0, 200, 220);
    private readonly SoundChannel _channel;
    private bool _drag;

    /// <summary>True while the knob is held (the popup that owns the slider must not close then).</summary>
    public bool Dragging => _drag;

    /// <param name="focus">False in the mixer: a click there must not take the keyboard from the chat.</param>
    public VolumeSlider(SoundChannel channel, bool focus = true)
    {
        _channel = channel;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        SetStyle(ControlStyles.Selectable, focus);
        Cursor = Cursors.Hand;
        TabStop = focus;
        AccessibleRole = AccessibleRole.Slider;
        AccessibleName = "Volume: " + channel.Name;
        PanelSound.Changed += Invalidate;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) PanelSound.Changed -= Invalidate;
        base.Dispose(disposing);
    }

    private float S => DeviceDpi / 96f;
    private float Knob => 16 * S;
    /// <summary>Where the knob's centre travels: the percentage takes the right end.</summary>
    private (float From, float To) Travel => (Knob / 2 + 1, Width - 46 * S - Knob / 2);

    private void SetFrom(int x)
    {
        var (from, to) = Travel;
        var t = Math.Clamp((x - from) / Math.Max(1, to - from), 0, 1);
        var value = (int)Math.Round((Min + t * (Max - Min)) / Step) * Step;
        if (!_channel.On()) _channel.Switch(true);   // moving the volume is asking to hear it
        if (value != _channel.Level()) _channel.SetLevel(value);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left || !PanelSound.Available && _channel.Id == "music") return;
        _drag = true;
        Capture = true;
        SetFrom(e.X);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_drag) SetFrom(e.X);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (_drag) _channel.Sample?.Invoke();   // let go: hear the level chosen
        _drag = false;
        Capture = false;
    }

    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        base.OnMouseCaptureChanged(e);
        if (!Capture) _drag = false;
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        Nudge(e.Delta > 0 ? Step : -Step);
        if (e is HandledMouseEventArgs handled) handled.Handled = true;   // the list of settings behind does not scroll
    }

    protected override bool IsInputKey(Keys keyData) => keyData is Keys.Left or Keys.Right || base.IsInputKey(keyData);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyCode == Keys.Left) Nudge(-Step);
        else if (e.KeyCode == Keys.Right) Nudge(Step);
    }

    private void Nudge(int by)
    {
        if (by > 0 && !_channel.On()) { _channel.Switch(true); return; }
        _channel.SetLevel(Math.Clamp(_channel.Level() + by, Min, Max));
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Parent?.BackColor ?? BackColor);
        var works = PanelSound.Available || _channel.Id != "music";
        var on = _channel.On() && works;
        var (from, to) = Travel;
        var t = Math.Clamp((_channel.Level() - Min) / (float)(Max - Min), 0, 1);
        var x = from + t * (to - from);
        var cy = Height / 2f;
        var thick = 6 * S;
        var track = new RectangleF(from - Knob / 2 + 2, cy - thick / 2, to - from + Knob - 4, thick);
        using (var path = Theme.Rounded(track, thick / 2))
        using (var back = new SolidBrush(Theme.Skin(Color.FromArgb(38, 42, 62)))) g.FillPath(back, path);
        var filled = new RectangleF(track.X, track.Y, Math.Max(thick, x - track.X), thick);
        using (var path = Theme.Rounded(filled, thick / 2))
        using (var fill = new SolidBrush(on ? Accent : Color.FromArgb(92, 98, 124))) g.FillPath(fill, path);
        using (var knob = new SolidBrush(on ? Color.FromArgb(232, 246, 250) : Color.FromArgb(150, 156, 180)))
            g.FillEllipse(knob, x - Knob / 2, cy - Knob / 2, Knob, Knob);
        // Sized in pixels for this monitor: a point size answers for the primary screen and came out small at 150%.
        using var font = new Font(Theme.InterfaceFace, 12.5f * S, FontStyle.Bold, GraphicsUnit.Pixel);
        var label = !works ? "—" : on ? _channel.Level() + "%" : "mudo";
        TextRenderer.DrawText(g, label, font, new Rectangle((int)(Width - 44 * S), 0, (int)(44 * S), Height), on ? Theme.Text : Theme.TextFaint,
            TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
    }
}

/// <summary>
/// The sound mixer: the track playing with play/pause, next and the list of tracks, and one line per sound
/// with its switch and its level. On the panel it drops under the speaker button while the pointer is there; in the
/// Central a click on the speaker opens it. It never takes the focus, so the window behind does not think it was left.
/// </summary>
internal sealed class VolumePopup : Form
{
    private const int W = 340, Pad = 14, HeadH = 50, RowH = 38, FootH = 24;
    private readonly bool _hold;
    private readonly List<(SoundChannel Channel, VolumeSlider Slider)> _rows = [];
    private readonly System.Windows.Forms.Timer _watch = new() { Interval = 120 };
    private readonly ToolTip _tips = new() { ShowAlways = true };   // the box is never the active window
    private readonly Func<Rectangle?> _anchor;
    private ContextMenuStrip? _tracks;
    private string? _hover;
    private long _outsideSince;
    private float _s = 1;

    /// <param name="anchor">The speaker button on screen right now; null when its window is hidden (the box closes).</param>
    /// <param name="hold">Opened from the Central (see <see cref="SoundChannel.All"/>).</param>
    public VolumePopup(Func<Rectangle?> anchor, bool hold = false)
    {
        _anchor = anchor;
        _hold = hold;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.None;
        BackColor = Theme.Modern ? Theme.ModernCard : Theme.Skin(Color.FromArgb(18, 21, 34));
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        foreach (var channel in SoundChannel.All(hold))
        {
            var slider = new VolumeSlider(channel, focus: false);
            _rows.Add((channel, slider));
            Controls.Add(slider);
        }
        _watch.Tick += (_, _) => Watch();
        PanelSound.Changed += Follow;
    }

    /// <summary>The lines shown, for the checks.</summary>
    internal IEnumerable<string> Lines => _rows.Select(r => r.Channel.Id);

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= 0x08000000 | 0x80 | 0x8;   // no activation, tool window, on top (the TopMost property would activate it)
            return cp;
        }
    }

    private void Follow()
    {
        if (!IsDisposed) Invalidate();
    }

    /// <summary>Size, lines and rounded corners for a monitor's scale (also used alone by the layout previews).</summary>
    internal void Arrange(float scale)
    {
        _s = scale;
        int Px(float v) => (int)Math.Round(v * scale);
        Size = new Size(Px(W), Px(Pad + HeadH + _rows.Count * RowH + FootH + 8));
        for (var i = 0; i < _rows.Count; i++)
        {
            var y = Pad + HeadH + i * RowH;
            _rows[i].Slider.Bounds = new Rectangle(Px(Pad + 124), Px(y + 4), Width - Px(Pad * 2 + 124), Px(30));
        }
        using var path = Theme.Rounded(new RectangleF(0, 0, Width, Height), Px(10));
        Region = new Region(path);
    }

    /// <summary>Shows the box under the button, inside the screen the button is on.</summary>
    public void ShowUnder(IWin32Window owner, Rectangle button, float scale)
    {
        int Px(float v) => (int)Math.Round(v * scale);
        Arrange(scale);
        var area = Screen.FromRectangle(button).WorkingArea;
        var x = Math.Clamp(button.X + button.Width / 2 - Width / 2, area.Left + 4, Math.Max(area.Left + 4, area.Right - Width - 4));
        var y = button.Bottom + Px(4);
        if (y + Height > area.Bottom - 4) y = button.Top - Height - Px(4);
        Location = new Point(x, y);
        _outsideSince = 0;
        if (!Visible) Show(owner);
        _watch.Start();
    }

    private void Watch()
    {
        if (_anchor() is not { } button) { Close(); return; }
        if (_rows.Any(r => r.Slider.Dragging) || _tracks is { Visible: true }) { _outsideSince = 0; return; }
        // The button, the box and the strip between them count as "still here".
        var zone = Rectangle.Union(Rectangle.Inflate(button, 4, 4), Rectangle.Inflate(Bounds, 8, 8));
        var inside = Rectangle.Inflate(button, 4, 4).Contains(Cursor.Position) || Rectangle.Inflate(Bounds, 8, 8).Contains(Cursor.Position) ||
                     (zone.Contains(Cursor.Position) && Cursor.Position.Y >= button.Bottom && Cursor.Position.Y <= Top);
        if (inside) { _outsideSince = 0; return; }
        if (_outsideSince == 0) _outsideSince = Environment.TickCount64;
        else if (Environment.TickCount64 - _outsideSince > 450) Close();
    }

    // ---------------------------------------------------------------- the track

    private RectangleF PlayRect => new(Pad, Pad, 36, 36);
    private RectangleF ListRect => new(W - Pad - 32, Pad + 2, 32, 32);
    private RectangleF LoopRect => new(W - Pad - 32 - 34, Pad + 2, 32, 32);
    private RectangleF NextRect => new(W - Pad - 32 - 68, Pad + 2, 32, 32);

    private static RectangleF SwitchRect(int row) => new(Pad, Pad + HeadH + row * RowH + 8, 38, 22);
    private bool Works(int row) => PanelSound.Available || _rows[row].Channel.Id != "music";

    private string? Hit(Point p)
    {
        var q = new PointF(p.X / _s, p.Y / _s);
        // The name counts as the switch: a larger target.
        for (var i = 0; i < _rows.Count; i++)
            if (Works(i) && new RectangleF(Pad - 4, Pad + HeadH + i * RowH + 2, 124, 34).Contains(q)) return "switch" + i;
        if (!PanelSound.Available) return PlayRect.Contains(q) ? "play" : null;   // press again: another try
        if (PanelSound.MixerSilent && new RectangleF(PlayRect.Right + 10, Pad - 1, NextRect.Left - PlayRect.Right - 16, 38).Contains(q)) return "mixer";
        return PlayRect.Contains(q) ? "play" : NextRect.Contains(q) ? "next" : LoopRect.Contains(q) ? "loop" : ListRect.Contains(q) ? "list" : null;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var hit = Hit(e.Location);
        if (hit == _hover) return;
        _hover = hit;
        Cursor = hit is null ? Cursors.Default : Cursors.Hand;
        _tips.SetToolTip(this, hit switch
        {
            "mixer" => "O QuotaDesk está em zero no mixer de volume do Windows. Clique para devolver o som.",
            "play" => !PanelSound.Available ? "Tentar tocar de novo" : PanelSound.Playing ? "Pausar a música" : "Tocar a música",
            "next" => "Próxima música",
            "loop" => PanelSound.Repeat ? "Repetindo esta música: clique para voltar à lista" : "Repetir esta música",
            "list" => "Escolher a música",
            { } s when s.StartsWith("switch", StringComparison.Ordinal) => _rows[s[^1] - '0'].Channel.Hint,
            _ => null
        });
        Invalidate();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (_hover is null) return;
        _hover = null;
        Invalidate();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button == MouseButtons.Left) Press(Hit(e.Location));
    }

    internal void Press(string? part)
    {
        switch (part)
        {
            case "mixer": PanelSound.Unsilence(); break;
            case "play": PanelSound.SwitchMusic(!PanelSound.Playing, _hold); break;
            case "next": if (!PanelSound.Playing) PanelSound.SwitchMusic(true, _hold); PanelSound.Next(); break;
            case { } s when s.StartsWith("switch", StringComparison.Ordinal):
                var channel = _rows[s[^1] - '0'].Channel;
                channel.Switch(!channel.On());
                break;
            case "loop": PanelSound.Repeat = !PanelSound.Repeat; break;
            case "list":
                _tracks?.Dispose();
                _tracks = AppMenu.Create(_s);
                SoundMenu.FillTracks(_tracks, _tracks.Items, _hold);
                _tracks.Show(this, new Point((int)(ListRect.Right * _s) - _tracks.PreferredSize.Width, (int)((ListRect.Bottom + 4) * _s)));
                break;
        }
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(BackColor);
        using (var path = Theme.Rounded(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), 10 * _s))
        using (var edge = new Pen(DarkForm.Edge)) g.DrawPath(edge, path);
        Font Face(float px, FontStyle style = FontStyle.Regular) => Theme.Modern ? new Font("Segoe UI", px * _s, style, GraphicsUnit.Pixel)
            : new Font(Theme.InterfaceFace, (px - 1) * _s, style, GraphicsUnit.Pixel);
        Rectangle Box(float x, float y, float w, float h) => new((int)(x * _s), (int)(y * _s), (int)(w * _s), (int)(h * _s));
        const TextFormatFlags Flags = TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine;

        using (var title = Face(14.5f, FontStyle.Bold))
        using (var small = Face(12.5f))
        {
            var left = PlayRect.Right + 10;
            var room = NextRect.Left - left - 6;
            var name = !PanelSound.Available ? "A música não tocou" : PanelSound.MixerSilent ? "Sem som no Windows" : PanelSound.NowPlaying ?? "Música";
            TextRenderer.DrawText(g, name, title, Box(left, Pad - 1, room, 21), Theme.Text, Flags);
            TextRenderer.DrawText(g, !PanelSound.Available ? "Clique para tentar" : PanelSound.MixerSilent ? "Clique para devolver" : PanelSound.Playing ? "Tocando" : "Pausada", small, Box(left, Pad + 19, room, 18), Theme.TextDim, Flags);
            for (var i = 0; i < _rows.Count; i++)
                TextRenderer.DrawText(g, _rows[i].Channel.Name, small, Box(Pad + 48, Pad + HeadH + i * RowH + 4, 74, 30), _rows[i].Channel.On() ? Theme.Text : Theme.TextFaint, Flags);
            var hint = _hold ? "Vale para a música e os sons da Central" : PanelSound.Audible ? "Clique no alto-falante: silenciar tudo" : "Clique no alto-falante: ligar o som";
            using var foot = Face(12f);
            TextRenderer.DrawText(g, hint, foot, Box(0, Pad + HeadH + _rows.Count * RowH + 2, W, FootH), Theme.TextDim, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }

        var state = g.Save();
        g.ScaleTransform(_s, _s);
        var accent = Theme.Modern ? Theme.ModernAccent : Color.FromArgb(0, 200, 220);
        Color Tone(string id) => !PanelSound.Available ? Theme.Skin(Color.FromArgb(80, 86, 108)) : _hover == id ? Color.White : Color.FromArgb(188, 196, 216);
        using (var disc = new SolidBrush(!PanelSound.Available && _hover != "play" ? Theme.Skin(Color.FromArgb(70, 78, 104)) : _hover == "play" ? ControlPaint.Light(accent, 0.3f) : accent)) g.FillEllipse(disc, PlayRect);
        for (var i = 0; i < _rows.Count; i++)
        {
            var on = Works(i) && _rows[i].Channel.On();
            var sw = SwitchRect(i);
            using (var path = Theme.Rounded(sw, sw.Height / 2))
            using (var fill = new SolidBrush(on ? accent : _hover == "switch" + i ? Theme.Skin(Color.FromArgb(54, 60, 84)) : Theme.Skin(Color.FromArgb(38, 42, 62)))) g.FillPath(fill, path);
            var knob = sw.Height - 8;
            using var dot = new SolidBrush(on ? Theme.Skin(Color.FromArgb(14, 22, 36)) : Color.FromArgb(150, 156, 180));
            g.FillEllipse(dot, on ? sw.Right - knob - 4 : sw.X + 4, sw.Y + 4, knob, knob);
        }
        var c = new PointF(PlayRect.X + 18, PlayRect.Y + 18);
        using (var ink = new SolidBrush(Theme.Skin(Color.FromArgb(12, 18, 30))))
            if (PanelSound.Playing) { g.FillRectangle(ink, c.X - 6.5f, c.Y - 7, 4.5f, 14); g.FillRectangle(ink, c.X + 2, c.Y - 7, 4.5f, 14); }
            else g.FillPolygon(ink, [new PointF(c.X - 5, c.Y - 8), new PointF(c.X + 9, c.Y), new PointF(c.X - 5, c.Y + 8)]);
        foreach (var (id, r) in new[] { ("next", NextRect), ("loop", LoopRect), ("list", ListRect) })
            if (_hover == id)
                using (var path = Theme.Rounded(r, 7))
                using (var glow = new SolidBrush(Color.FromArgb(26, 255, 255, 255))) g.FillPath(glow, path);
        var n = new PointF(NextRect.X + 16, NextRect.Y + 16);
        using (var ink = new SolidBrush(Tone("next")))
        {
            g.FillPolygon(ink, [new PointF(n.X - 7, n.Y - 7), new PointF(n.X + 4, n.Y), new PointF(n.X - 7, n.Y + 7)]);
            g.FillRectangle(ink, n.X + 4.5f, n.Y - 7, 2.6f, 14);
        }
        var l = new PointF(LoopRect.X + 16, LoopRect.Y + 16);
        using (var pen = new Pen(PanelSound.Repeat && PanelSound.Available ? accent : Tone("loop"), 1.9f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
        using (var ink = new SolidBrush(pen.Color))
        {
            g.DrawArc(pen, l.X - 8, l.Y - 6, 16, 12, 200, 130);
            g.DrawArc(pen, l.X - 8, l.Y - 6, 16, 12, 20, 130);
            g.FillPolygon(ink, [new PointF(l.X + 9.5f, l.Y - 6), new PointF(l.X + 9, l.Y + 0.5f), new PointF(l.X + 3.5f, l.Y - 2)]);
            g.FillPolygon(ink, [new PointF(l.X - 9.5f, l.Y + 6), new PointF(l.X - 9, l.Y - 0.5f), new PointF(l.X - 3.5f, l.Y + 2)]);
        }
        var m = new PointF(ListRect.X + 16, ListRect.Y + 16);
        using (var pen = new Pen(Tone("list"), 2f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            for (var i = -1; i <= 1; i++) { g.DrawLine(pen, m.X - 3.5f, m.Y + i * 5.5f, m.X + 7.5f, m.Y + i * 5.5f); g.DrawLine(pen, m.X - 7.5f, m.Y + i * 5.5f, m.X - 7.4f, m.Y + i * 5.5f); }
        g.Restore(state);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { PanelSound.Changed -= Follow; _watch.Dispose(); _tips.Dispose(); _tracks?.Dispose(); }
        base.Dispose(disposing);
    }
}
