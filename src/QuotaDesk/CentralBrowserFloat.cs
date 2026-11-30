using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using Microsoft.Web.WebView2.Core;

namespace AIUsageMonitor;

/// <summary>
/// The chat over the sites: on the "Navegador" tab the
/// last chat used (Claude, Codex or Mesa) floats in the bottom-right corner, so the conversation goes on while the
/// page fills the window. It is the chat tab's own page, moved over the browser and narrowed (no sidebar); "minimize"
/// leaves a small button in the corner, "open" goes back to the chat's own tab.
/// </summary>
internal sealed partial class CentralForm
{
    private string _floatId = "claude";
    private CentralTab? _floated;
    private FloatButton? _floatButton;

    /// <summary>Whether the chat is open over the browser (false: only its button in the corner).</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal bool FloatOpen { get; set; }

    /// <summary>The chat that floated over the browser, if any (for the checks).</summary>
    internal CentralTab? FloatedChat => _floated;
    internal bool FloatButtonShown => _floatButton is { Visible: true };
    /// <summary>Whether the whole name of the corner button is on show (for the checks).</summary>
    internal bool FloatButtonTextFits => _floatButton is { } b && FloatButton.TextWidth(b.Text, b.Height) <= FloatButton.TextArea(b.Width, b.Height).Width;
    private FloatGrip? _floatGrip;

    /// <summary>The corner button's name fits whole at this scale (for the checks).</summary>
    internal static bool FloatNameFits(string text, float scale)
    {
        var height = (int)(40 * scale);
        return FloatButton.TextWidth(text, height) <= FloatButton.TextArea(FloatButton.WidthFor(text, height), height).Width;
    }

    /// <summary>Side by side: the chat in a column on the right and the page beside it, instead of over it.</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal bool FloatSide
    {
        get => _settings.FloatMode == "dock";   // the older "side" is not read: everyone starts with the small pop-up
        set { _settings.FloatMode = value ? "dock" : "float"; if (!_settings.Volatile) _settings.Save(); }
    }

    private void SetUpFloat() => _host.Resize += (_, _) =>
    {
        // Grown or shrunk past what fits both: the chat gives way to its button, and comes back with the room.
        if (IsSite(_current) && FloatOpen && FloatFits != (_floated is not null)) { _ = ArrangeFloatAsync(); return; }
        PlaceFloat();
        PlaceFloatButton();
    };

    private CentralTab FloatTarget() =>
        EnsurePanel(_floatId == "codex" ? "codex" : "claude").Tab;

    private object[] FloatChoices() => SiteAgents.Select(a => (object)new { id = a.Id, title = a.Title }).ToArray();

    /// <summary>Puts the floating chat back in its tab's place (full size, hidden unless its tab is in front).</summary>
    private void LandFloat()
    {
        if (_floatButton is not null) _floatButton.Visible = false;
        if (_floatGrip is not null) _floatGrip.Visible = false;
        FillPage();
        _talkCompact = false;
        if (_floated is not { } tab) return;
        _floated = null;
        PutAway(tab);
    }

    /// <summary>A chat leaves the place over the page. A chat that only exists there keeps its narrow shape.</summary>
    private void PutAway(CentralTab tab)
    {
        if (tab.View is { IsDisposed: false } view)
        {
            view.Visible = ReferenceEquals(_current, tab);
            view.Region?.Dispose();
            view.Region = null;
            view.Dock = DockStyle.Fill;
        }
        // Told "not floating", the little window showed its sidebar for a moment on the next opening.
        if (PanelOf(tab) is null) Post(tab, new { t = "float", on = false });
    }

    /// <summary>The page that gave room to the chat gets its whole place back.</summary>
    private void FillPage()
    {
        if (_floatPage?.View is { IsDisposed: false, Dock: DockStyle.None } page) page.Dock = DockStyle.Fill;
        _floatPage = null;
    }

    /// <summary>The site tab whose page shares the area with the chat.</summary>
    private CentralTab? _floatPage;
    private int _floatGen;

    /// <summary>Docked, the chat goes below the page in a portrait window, or where a column would leave neither of them room.</summary>
    internal bool FloatBottom => FloatSide && FloatTall;
    private bool FloatTall => Height > Width || _host.ClientSize.Width < (int)(720 * _s);

    /// <summary>Room for the page and the chat together; below it there is only the button.</summary>
    private bool FloatFits => _host.ClientSize.Width >= (int)(300 * _s) && _host.ClientSize.Height >= (int)((FloatBottom ? 460 : 300) * _s);

    /// <summary>Shows the chat (or its button) over the site in front. Minimized, nothing of it is created.</summary>
    internal async Task ArrangeFloatAsync(bool focus = false)
    {
        var gen = ++_floatGen;
        if (!IsSite(_current)) { LandFloat(); return; }
        var page = _current;
        if (!ReferenceEquals(_floatPage, page)) FillPage();
        if (!FloatOpen || !FloatFits) { HideFloat(); ShowFloatButton(); return; }
        CentralTab target;
        try
        {
            target = FloatTarget();
            if (Dead(target)) LetGo(target);
            if (target.View is null || target.Opening is { IsCompleted: false }) await CreateViewAsync(target, navigate: true);
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or IOException or UnauthorizedAccessException or ArgumentException or ObjectDisposedException or WebView2RuntimeNotFoundException)
        {
            if (gen == _floatGen && !IsDisposed) { FloatOpen = false; ShowFloatButton("O chat não abriu · tentar de novo"); }
            return;
        }
        // A newer choice (another tab, the other agent, minimized) was made while this one opened.
        if (gen != _floatGen || IsDisposed || !ReferenceEquals(_current, page) || !FloatOpen || target.View is not { IsDisposed: false } view)
        {
            if (!ReferenceEquals(_floated, target) && target.View is { IsDisposed: false } late) late.Visible = false;
            return;
        }
        // The other chat stays where it is until this one is placed and in sight, so nothing shows through between them.
        var previous = ReferenceEquals(_floated, target) ? null : _floated;
        if (previous is not null) _talkCompact = false;
        _floated = target;
        _floatPage = page;
        if (_floatButton is not null) _floatButton.Visible = false;
        view.Dock = DockStyle.None;
        PlaceFloat();
        view.Visible = true;
        view.BringToFront();
        if (previous is not null) PutAway(previous);
        Wake(target);
        _floatGrip?.BringToFront();
        if (focus) view.Focus();
        PostFloat(focus, appeared: true);
    }

    /// <summary>The chat out of sight, its conversation going on.</summary>
    private void HideFloat()
    {
        var had = _floated?.View is { IsDisposed: false, ContainsFocus: true };
        if (_floated?.View is { IsDisposed: false } view) view.Visible = false;
        if (_floatGrip is not null) _floatGrip.Visible = false;
        _floated = null;
        _talkCompact = false;
        FillPage();
        _refocusButton = had;
    }

    private bool _refocusButton;

    /// <summary>The voice conversation over the browser: the floating chat shrinks to its pill of buttons
    /// in the corner and the page gets the whole window; "open the conversation" brings the chat back.</summary>
    private bool _talkCompact;
    internal bool TalkCompact => _talkCompact;

    private void SetTalkCompact(CentralTab tab, bool on)
    {
        if (!ReferenceEquals(_floated, tab)) on = false;
        if (_talkCompact == on) return;
        _talkCompact = on;
        PlaceFloat();
    }

    private void PlaceFloat()
    {
        if (_floated?.View is not { IsDisposed: false, Dock: DockStyle.None } view) return;
        var page = _floatPage?.View is { IsDisposed: false } p ? p : null;
        var (w, h) = (_host.ClientSize.Width, _host.ClientSize.Height);
        var grip = EnsureGrip();
        var gripWidth = (int)(6 * _s);
        var old = view.Region;
        if (_talkCompact)
        {
            if (page is { Dock: DockStyle.None }) page.Dock = DockStyle.Fill;
            var (pw, ph) = ((int)(272 * _s), (int)(58 * _s));
            view.Bounds = new Rectangle(w - pw - (int)(26 * _s), h - ph - (int)(18 * _s), pw, ph);
            view.Region = new Region(Rounded(new Rectangle(0, 0, pw, ph), ph / 2));
            old?.Dispose();
            grip.Visible = false;
            return;
        }
        if (grip.Across != FloatBottom) { grip.Across = FloatBottom; PostFloat(); }
        if (FloatBottom)
        {
            // Portrait: the whole width, under the page; the line between them is dragged up and down.
            var height = Math.Clamp((int)(_settings.FloatHeight * _s), (int)(230 * _s), Math.Max((int)(230 * _s), h - (int)(220 * _s)));
            view.Region = null;
            view.Bounds = new Rectangle(0, h - height, w, height);
            if (page is not null) { page.Dock = DockStyle.None; page.Bounds = new Rectangle(0, 0, w, Math.Max(0, h - height - gripWidth)); }
            grip.Bounds = new Rectangle(0, h - height - gripWidth, w, gripWidth);
        }
        else if (FloatSide)
        {
            // A column on the right, the page in the rest: the user drags the line between them.
            var width = Math.Clamp((int)(_settings.FloatWidth * _s), (int)(320 * _s), Math.Max((int)(320 * _s), w - (int)(420 * _s)));
            view.Region = null;
            view.Bounds = new Rectangle(w - width, 0, width, h);
            if (page is not null) { page.Dock = DockStyle.None; page.Bounds = new Rectangle(0, 0, Math.Max(0, w - width - gripWidth), h); }
            grip.Bounds = new Rectangle(w - width - gripWidth, 0, gripWidth, h);
        }
        else
        {
            if (page is { Dock: DockStyle.None }) page.Dock = DockStyle.Fill;
            var margin = (int)(14 * _s);
            var right = (int)(26 * _s);   // clear of the page's scrollbar
            var width = Math.Min(Math.Clamp((int)(_settings.PopWidth * _s), (int)(320 * _s), (int)(560 * _s)), w - margin - right);
            // Small on purpose: type, send and close, with the page in sight.
            var height = Math.Min((int)(400 * _s), h - 2 * margin);
            if (width < 200 || height < 200) { view.Visible = false; grip.Visible = false; old?.Dispose(); return; }
            view.Bounds = new Rectangle(w - width - right, h - height - margin, width, height);
            view.Region = new Region(Rounded(new Rectangle(0, 0, width, height), (int)(14 * _s)));
            grip.Bounds = new Rectangle(view.Left, view.Top + (int)(16 * _s), Math.Max(3, gripWidth / 2), height - (int)(32 * _s));
        }
        old?.Dispose();
        grip.Side = FloatSide || FloatBottom;
        grip.Visible = true;
        grip.BringToFront();
    }

    private FloatGrip EnsureGrip()
    {
        if (_floatGrip is { IsDisposed: false } ready) return ready;
        var grip = new FloatGrip { Visible = false };
        grip.Dragged += at =>
        {
            if (FloatBottom) { _settings.FloatHeight = (int)Math.Round((_host.ClientSize.Height - at.Y) / _s); PlaceFloat(); return; }
            var x = at.X;
            // The chat's left edge follows the pointer; its width is kept for the next time.
            var right = FloatSide ? 0 : (int)(26 * _s);
            var wide = (int)Math.Round((_host.ClientSize.Width - right - x) / _s);
            if (FloatSide) _settings.FloatWidth = wide; else _settings.PopWidth = Math.Clamp(wide, 320, 560);
            PlaceFloat();
        };
        grip.Released += () => { if (!_settings.Volatile) _settings.Save(); };
        _host.Controls.Add(grip);
        return _floatGrip = grip;
    }

    /// <summary>Switches the chat between the corner and the column beside the page.</summary>
    internal void ToggleFloatSide()
    {
        FloatSide = !FloatSide;
        if (FloatSide && _settings.FloatWidth < 380) _settings.FloatWidth = 440;
        PlaceFloat();
        PostFloat();
    }

    private readonly ToolTip _floatTip = new() { InitialDelay = 600 };

    /// <summary>The button was dragged to this point of the browser area (its top-left corner).</summary>
    private void MoveFloatButton(Point at)
    {
        if (_floatButton is not { } button) return;
        var edge = (int)(6 * _s);
        var (roomX, roomY) = (_host.ClientSize.Width - button.Width - 2 * edge, _host.ClientSize.Height - button.Height - 2 * edge);
        if (roomX <= 0 || roomY <= 0) return;
        _settings.FloatButtonX = Math.Clamp((at.X - edge) / (double)roomX, 0, 1);
        _settings.FloatButtonY = Math.Clamp((at.Y - edge) / (double)roomY, 0, 1);
        PlaceFloatButton();
    }

    /// <summary>For the checks: the same events a real press, move and release raise on the button.</summary>
    internal Rectangle FloatButtonBounds => _floatButton?.Bounds ?? Rectangle.Empty;
    internal void DragFloatButtonForTests(int dx, int dy) => _floatButton?.DragForTests(dx, dy);
    internal void BusyDragFloatButtonForTests(int dx, int dy) => _floatButton?.BusyDragForTests(dx, dy);
    internal void ResetFloatButtonForTests() => _floatButton?.ResetForTests();

    private void ShowFloatButton(string? text = null)
    {
        if (_floatButton is null)
        {
            _floatButton = new FloatButton { Visible = false };
            _floatButton.Click += (_, _) => OpenFloat();
            _floatButton.Dragged += MoveFloatButton;
            _floatButton.Released += () => { if (!_settings.Volatile) _settings.Save(); };
            _floatButton.Reset += () =>
            {
                _settings.FloatButtonX = _settings.FloatButtonY = null;
                PlaceFloatButton();
                if (!_settings.Volatile) _settings.Save();
            };
            _floatTip.SetToolTip(_floatButton, "Clique para abrir · arraste para mudar de lugar · botão direito volta ao canto");
            _host.Controls.Add(_floatButton);
        }
        UpdateFloatButton(text);
        _floatButton.Visible = true;
        _floatButton.BringToFront();
        if (_refocusButton) { _refocusButton = false; _floatButton.Focus(); }
    }

    internal void OpenFloat()
    {
        if (!IsSite(_current)) return;
        FloatOpen = true;
        _ = ArrangeFloatAsync(focus: true);
        if (!FloatFits) UpdateFloatButton("Aumente a janela para abrir o chat");
    }

    /// <summary>The button says what its conversations are doing while it is all that shows of them.</summary>
    private void UpdateFloatButton(string? text = null)
    {
        if (_floatButton is not { IsDisposed: false } button) return;
        var asks = _sitePanels.Any(p => p.Tab.State == "ask");
        var works = _sitePanels.Any(p => p.Tab.Chat is { Busy: true });
        button.Text = text ?? (asks ? "A IA precisa de você" : works ? "IA trabalhando…" : "Falar com a IA");
        button.Accent = asks ? Theme.Amber : _floatId == "codex" ? Theme.Blue : Theme.Orange;
        PlaceFloatButton();
        button.Invalidate();
    }

    private void PlaceFloatButton()
    {
        if (_floatButton is not { } button) return;
        var height = (int)(40 * _s);
        var width = FloatButton.WidthFor(button.Text, height);
        var margin = (int)(16 * _s);
        var right = (int)(28 * _s);
        var place = new Point(_host.ClientSize.Width - width - right, _host.ClientSize.Height - height - margin);
        if (_settings.FloatButtonX is { } fx && _settings.FloatButtonY is { } fy && double.IsFinite(fx) && double.IsFinite(fy))
        {
            // Kept as a share of the free room, so it stays inside after resizing or changing screens.
            var edge = (int)(6 * _s);
            place = new Point(edge + (int)Math.Round(Math.Clamp(fx, 0, 1) * Math.Max(0, _host.ClientSize.Width - width - 2 * edge)),
                edge + (int)Math.Round(Math.Clamp(fy, 0, 1) * Math.Max(0, _host.ClientSize.Height - height - 2 * edge)));
        }
        // In an area narrower than the button its start, with the icon, stays in sight.
        place = new Point(Math.Max(0, place.X), Math.Max(0, place.Y));
        button.Bounds = new Rectangle(place.X, place.Y, width, height);
    }

    /// <summary>The corner button as it shows, over a given background (for the checks).</summary>
    internal static Bitmap FloatButtonImage(string text, int height, Color accent, bool hover, bool focused) =>
        FloatButton.Draw(text, new Size(FloatButton.WidthFor(text, height), height), accent, hover, focused);
    /// <summary>The button blends with the page through its own transparency, with no window cut.</summary>
    internal bool FloatButtonSmooth => _floatButton is { Smooth: true, Region: null };

    private static GraphicsPath Pill(RectangleF r)
    {
        var path = new GraphicsPath();
        var d = Math.Max(1f, Math.Min(r.Width, r.Height));
        path.AddArc(r.X, r.Y, d, d, 90, 180);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 180);
        path.CloseFigure();
        return path;
    }

    private static GraphicsPath Rounded(Rectangle r, int radius)
    {
        var path = new GraphicsPath();
        var d = Math.Max(2, radius * 2);
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    /// <summary>The line to drag to make the chat wider or narrower (corner or column).</summary>
    private sealed class FloatGrip : Control
    {
        private bool _hover, _down;
        public event Action<Point>? Dragged;
        public event Action? Released;
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public bool Side { get; set; }
        private bool _across;
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public bool Across { get => _across; set { if (_across == value) return; _across = value; Cursor = value ? Cursors.SizeNS : Cursors.SizeWE; Invalidate(); } }

        public FloatGrip()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            Cursor = Cursors.SizeWE;
            AccessibleName = "Arraste para mudar o tamanho do chat";
        }

        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) { _down = true; Capture = true; } base.OnMouseDown(e); }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (_down && Parent is { } host) Dragged?.Invoke(host.PointToClient(PointToScreen(e.Location)));
            base.OnMouseMove(e);
        }
        protected override void OnMouseUp(MouseEventArgs e) { if (_down) { _down = false; Capture = false; Released?.Invoke(); Invalidate(); } base.OnMouseUp(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Side ? Theme.Skin(Color.FromArgb(8, 13, 28)) : Theme.Skin(Color.FromArgb(10, 16, 36)));
            var on = _hover || _down;
            using var pen = new Pen(on ? Theme.Orange : Theme.Skin(Color.FromArgb(Side ? 60 : 0, 90, 110, 150)), Math.Max(2f, Math.Min(Width, Height) / 3f));
            if (Across) g.DrawLine(pen, 0, Height / 2f, Width, Height / 2f);
            else if (Side || on) g.DrawLine(pen, Width / 2f, Side ? 0 : 8, Width / 2f, Height - (Side ? 0 : 8));
        }
    }

    /// <summary>The minimized chat: a round button over the browser with the chat's name; it can be dragged out of the way.</summary>
    private sealed class FloatButton : Control
    {
        private bool _hover, _down, _moved;
        private Point _press, _from;
        public event Action<Point>? Dragged;
        public event Action? Released;
        public event Action? Reset;
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public Color Accent { get; set; } = Theme.Orange;

        public FloatButton()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, true);
            TabStop = true;
            Cursor = Cursors.Hand;
            AccessibleRole = AccessibleRole.PushButton;
            AccessibleName = "Abrir o chat sobre o navegador";
        }

        // The letters come from the button's own height, never from Control.Font: WinForms scales that one again when
        // the window changes screens, and the name was cut to "Falar co..." at 150%.
        private const TextFormatFlags TextFlags = TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;
        private static Font FontFor(int height) => Theme.Font("mono", 11f * height / 40f);
        internal static int TextWidth(string text, int height) => TextRenderer.MeasureText(text, FontFor(height), new Size(int.MaxValue, height), TextFlags).Width;
        internal static Rectangle TextArea(int width, int height)
        {
            var s = height / 40f;
            return new Rectangle((int)(38 * s), 0, width - (int)(46 * s), height);
        }
        internal static int WidthFor(string text, int height) => TextWidth(text, height) + (int)Math.Ceiling(54 * height / 40f);

        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            // Another button during a drag changes nothing.
            if (_down && e.Button != MouseButtons.Left) { base.OnMouseDown(e); return; }
            _moved = false;
            if (e.Button == MouseButtons.Left) { _down = true; _press = PointToScreen(e.Location); _from = Location; Capture = true; }
            else if (e.Button == MouseButtons.Right) Reset?.Invoke();
            base.OnMouseDown(e);
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (_down)
            {
                var now = PointToScreen(e.Location);
                var (dx, dy) = (now.X - _press.X, now.Y - _press.Y);
                // A few pixels of tremble are still a click.
                if (!_moved && Math.Abs(dx) + Math.Abs(dy) > Math.Max(5, Height / 6)) { _moved = true; Cursor = Cursors.SizeAll; }
                if (_moved) Dragged?.Invoke(new Point(_from.X + dx, _from.Y + dy));
            }
            base.OnMouseMove(e);
        }
        // WinForms raises Click before MouseUp: a drag must not open the chat.
        protected override void OnClick(EventArgs e) { if (!_moved) base.OnClick(e); }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (_down && e.Button == MouseButtons.Left) { _down = false; Capture = false; Cursor = Cursors.Hand; if (_moved) Released?.Invoke(); }
            base.OnMouseUp(e);
        }
        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            if (_down && !Capture) { _down = false; Cursor = Cursors.Hand; if (_moved) Released?.Invoke(); }
            base.OnMouseCaptureChanged(e);
        }
        /// <summary>A right click and Enter in the middle of a drag.</summary>
        public void BusyDragForTests(int dx, int dy)
        {
            OnMouseDown(new MouseEventArgs(MouseButtons.Left, 1, 5, 5, 0));
            OnMouseMove(new MouseEventArgs(MouseButtons.Left, 0, 5 + dx, 5 + dy, 0));
            OnMouseDown(new MouseEventArgs(MouseButtons.Right, 1, 5, 5, 0));
            OnKeyDown(new KeyEventArgs(Keys.Enter));
            OnClick(EventArgs.Empty);
            OnMouseUp(new MouseEventArgs(MouseButtons.Left, 1, 5, 5, 0));
        }
        public void DragForTests(int dx, int dy)
        {
            OnMouseDown(new MouseEventArgs(MouseButtons.Left, 1, 5, 5, 0));
            OnMouseMove(new MouseEventArgs(MouseButtons.Left, 0, 5 + dx, 5 + dy, 0));
            OnClick(EventArgs.Empty);
            OnMouseUp(new MouseEventArgs(MouseButtons.Left, 1, 5, 5, 0));
        }
        public void ResetForTests() => OnMouseDown(new MouseEventArgs(MouseButtons.Right, 1, 5, 5, 0));
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode is Keys.Enter or Keys.Space && !_down) { _moved = false; e.Handled = e.SuppressKeyPress = true; OnClick(EventArgs.Empty); }
            base.OnKeyDown(e);
        }
        protected override void OnTextChanged(EventArgs e) { Invalidate(); base.OnTextChanged(e); }

        // A window cut (Region) has no smoothing, and its steps showed on the round border.
        // The button is a layered child window instead: each pixel has its own transparency, and the curve blends with
        // the page under it. Where the system refuses that, the old cut comes back.
        private bool _cut;
        public bool Smooth { get; private set; }

        protected override CreateParams CreateParams
        {
            get { var p = base.CreateParams; if (!_cut) p.ExStyle |= 0x80000; return p; }   // WS_EX_LAYERED
        }

        protected override void CreateHandle()
        {
            try { base.CreateHandle(); }
            catch (System.ComponentModel.Win32Exception) when (!_cut) { _cut = true; base.CreateHandle(); Cut(); }
        }

        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Present(); }
        protected override void OnSizeChanged(EventArgs e) { base.OnSizeChanged(e); if (_cut) Cut(); Present(); }
        protected override void OnInvalidated(InvalidateEventArgs e) { base.OnInvalidated(e); Present(); }
        protected override void OnVisibleChanged(EventArgs e) { base.OnVisibleChanged(e); if (Visible) Present(); }

        private void Present()
        {
            if (_cut || !IsHandleCreated || IsDisposed || Width < 2 || Height < 2) return;
            using var image = Draw(Text, Size, Accent, _hover, Focused);
            if (Smooth = Layer(image)) return;
            _cut = true;
            Cut();
            BeginInvoke(() => { if (!IsDisposed) { UpdateStyles(); Invalidate(); } });
        }

        private void Cut()
        {
            var old = Region;
            using var path = Pill(new RectangleF(0, 0, Width, Height));
            Region = new Region(path);
            old?.Dispose();
        }

        private bool Layer(Bitmap image)
        {
            var screen = GetDC(IntPtr.Zero);
            var memory = CreateCompatibleDC(screen);
            var (handle, old) = (IntPtr.Zero, IntPtr.Zero);
            try
            {
                handle = image.GetHbitmap(Color.FromArgb(0));
                old = SelectObject(memory, handle);
                var size = image.Size;
                var source = Point.Empty;
                var blend = new Blend { Alpha = 255, Format = 1 };   // per-pixel alpha; no position: it stays where it is
                return UpdateLayeredWindow(Handle, screen, IntPtr.Zero, ref size, memory, ref source, 0, ref blend, 2);
            }
            catch (Exception ex) when (ex is ExternalException or ArgumentException or OutOfMemoryException) { return false; }
            finally
            {
                if (old != IntPtr.Zero) SelectObject(memory, old);
                if (handle != IntPtr.Zero) DeleteObject(handle);
                DeleteDC(memory);
                _ = ReleaseDC(IntPtr.Zero, screen);
            }
        }

        [StructLayout(LayoutKind.Sequential, Pack = 1)] private struct Blend { public byte Op, Flags, Alpha, Format; }
        [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr window);
        [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr window, IntPtr dc);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
        [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr item);
        [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr item);
        [DllImport("user32.dll")]
        private static extern bool UpdateLayeredWindow(IntPtr window, IntPtr destination, IntPtr position, ref Size size, IntPtr source,
            ref Point sourcePoint, int colorKey, ref Blend blend, int flags);

        protected override void OnPaintBackground(PaintEventArgs e) { }
        protected override void OnPaint(PaintEventArgs e)
        {
            using var image = Draw(Text, Size, Accent, _hover, Focused);
            e.Graphics.Clear(_cut ? Accent : Parent?.BackColor ?? Theme.Bg);
            e.Graphics.DrawImageUnscaled(image, 0, 0);
        }

        /// <summary>The whole button with its transparency: the accent's pill and, inside it, the dark one — both edges smooth.</summary>
        internal static Bitmap Draw(string text, Size size, Color accent, bool hover, bool focused)
        {
            var (w, h) = (Math.Max(2, size.Width), Math.Max(2, size.Height));
            var s = h / 40f;
            // Drawn opaque first: the letters come out as sharp as in any other control.
            using var face = new Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppRgb);
            using (var g = Graphics.FromImage(face))
            {
                g.Clear(accent);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                var line = Math.Max(2f, (float)Math.Round((focused ? 3f : 1.75f) * s));   // whole pixels: the straight sides stay sharp
                using (var fill = new SolidBrush(hover ? Theme.Skin(Color.FromArgb(24, 34, 62)) : Theme.Skin(Color.FromArgb(14, 21, 42))))
                using (var inside = Pill(new RectangleF(line, line, w - 2 * line, h - 2 * line)))
                    g.FillPath(fill, inside);
                // A speech bubble, then the chat's name.
                using (var brush = new SolidBrush(accent))
                using (var bubble = new GraphicsPath(FillMode.Winding))
                {
                    var (x, y, bw, bh, d) = (15 * s, 12 * s, 17 * s, 13 * s, 8 * s);
                    bubble.AddArc(x, y, d, d, 180, 90);
                    bubble.AddArc(x + bw - d, y, d, d, 270, 90);
                    bubble.AddArc(x + bw - d, y + bh - d, d, d, 0, 90);
                    bubble.AddLine(x + 8 * s, y + bh, x + 3 * s, y + bh + 4.5f * s);
                    bubble.AddLine(x + 3 * s, y + bh + 4.5f * s, x + 3 * s, y + bh - 0.5f * s);
                    bubble.AddArc(x, y + bh - d, d, d, 115, 65);
                    bubble.CloseFigure();
                    g.FillPath(brush, bubble);
                }
                g.PixelOffsetMode = PixelOffsetMode.Default;
                TextRenderer.DrawText(g, text, FontFor(h), TextArea(w, h), Theme.Text, TextFlags | TextFormatFlags.EndEllipsis);
            }
            var image = new Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
            using (var g = Graphics.FromImage(image))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                using var brush = new TextureBrush(face);
                using var outside = Pill(new RectangleF(0, 0, w, h));
                g.FillPath(brush, outside);
            }
            return image;
        }
    }
}
