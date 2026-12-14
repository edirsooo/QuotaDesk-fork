using System.Drawing.Drawing2D;
using System.Globalization;

namespace AIUsageMonitor;

/// <summary>
/// History of the quotas and credits, and what the subscriptions cost. Second version the same night:
/// bigger text (the first one was hard to read) and a choice of period — 7 or 30 days, this month, last month, or
/// any two dates.
/// </summary>
internal sealed class HistoryForm : DarkForm
{
    private const float W = 1040, H = 808;
    private readonly UsageHistory _history;
    private readonly Func<IReadOnlyList<AgentStatus>> _agents;
    private readonly AppSettings _settings;
    private readonly Canvas _canvas;
    // tabs, periods, the totals and the costs column heads live in a fixed strip above the scrolling area;
    // only the charts (Histórico) or the rows (Custos) scroll under it.
    private readonly Canvas _header;
    private readonly Panel _scroll;   // the canvas scrolls inside it when the list is taller than the screen
    private readonly List<(string Id, TextBox Box)> _prices = [];
    private string _tab = "Histórico";
    private string _period = "7";
    private DateTime _from, _to;   // local time; _to is exclusive
    private IReadOnlyList<UsageHistory.Point> _points = [];
    private readonly List<(RectangleF Area, Action Click)> _hits = [];
    private readonly List<(RectangleF Area, Action Click)> _headHits = [];
    private static readonly CultureInfo Pt = CultureInfo.GetCultureInfo("pt-BR");

    public HistoryForm(UsageHistory history, Func<IReadOnlyList<AgentStatus>> agents, AppSettings settings, string tab = "Histórico") : base("Histórico e custos")
    {
        _history = history;
        _agents = agents;
        _settings = settings;
        _tab = tab;
        AutoScaleMode = AutoScaleMode.None;
        StartPosition = FormStartPosition.CenterScreen;
        AllowMinimize();
        FitToScreen();
        // Only the vertical bar: the canvas always takes the width left beside it.
        _scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true, BackColor = Surface };
        // Dark scroll bar, like the other windows.
        _scroll.HandleCreated += (_, _) => SetWindowTheme(_scroll.Handle, "DarkMode_Explorer", null);
        _canvas = new Canvas { Location = Point.Empty, Size = new Size(Px(W), Px(H)), BackColor = Surface };
        _canvas.Paint += (_, e) => PaintBody(e.Graphics);
        _canvas.MouseClick += (_, e) => ClickAt(_hits, e.Location);
        _canvas.MouseMove += (_, e) => _canvas.Cursor = _hits.Any(h => h.Area.Contains(e.Location)) ? Cursors.Hand : Cursors.Default;
        _scroll.Controls.Add(_canvas);
        _scroll.Resize += (_, _) => Layout2();
        _header = new Canvas { Dock = DockStyle.Top, Height = Px(HeadHeight), BackColor = Surface };
        _header.Paint += (_, e) => PaintHeader(e.Graphics);
        _header.MouseClick += (_, e) =>
        {
            var i = _headHits.FindIndex(h => h.Area.Contains(e.Location));
            if (i >= 0) _headFocus = i;   // the keyboard goes on from the pill last clicked
            ClickAt(_headHits, e.Location);
        };
        _header.MouseMove += (_, e) => _header.Cursor = _headHits.Any(h => h.Area.Contains(e.Location)) ? Cursors.Hand : Cursors.Default;
        // the tabs and periods also by keyboard. Tab reaches the strip, the arrows walk the pills, Enter or
        // Space picks one; the ring shows only after a key, so a mouse click does not leave it on screen.
        _header.Keyboard = true;
        _header.TabIndex = 0;
        _header.AccessibleRole = AccessibleRole.PageTabList;
        _header.AccessibleName = "Abas e períodos do histórico";
        _header.AccessibleDescription = "Setas para escolher, Enter ou Espaço para abrir.";
        _header.MouseDown += (_, _) => { _keyFocus = false; _header.Invalidate(); };
        _header.GotFocus += (_, _) => _header.Invalidate();
        _header.LostFocus += (_, _) => _header.Invalidate();
        _header.KeyDown += (_, e) => HeaderKey(e);
        // The wheel over the fixed strip scrolls the area under it.
        _header.MouseWheel += (_, e) =>
        {
            var y = Math.Clamp(-_scroll.AutoScrollPosition.Y - e.Delta, 0, Math.Max(0, _canvas.Height - _scroll.ClientSize.Height));
            _scroll.AutoScrollPosition = new Point(0, y);
        };
        _scroll.TabIndex = 1;
        Controls.Add(_scroll);
        Controls.Add(_header);
        _scroll.BringToFront();
        Bar.SendToBack();
        KeyPreview = true;
        KeyDown += (_, e) => { if (e.KeyCode == Keys.Escape) Close(); };
        SetPeriod("7");
        Shown += (_, _) => { KeepOnScreen(true); Layout2(); ActiveControl = _header; };
        DpiChanged += (_, _) =>
        {
            // After the message: Windows applies its suggested size only when the event returns, over this one.
            try { BeginInvoke(() => { if (!IsDisposed) { FitToScreen(); KeepOnScreen(true); Layout2(); } }); }
            catch (InvalidOperationException) { }
        };
        // a monitor of the same DPI but smaller kept the window taller than its work area (the footer
        // went off-screen). The size and place are fitted again when the window lands on another screen (end of a
        // drag, or Win+Shift+arrow, which moves it without a drag) and when a screen or the taskbar changes.
        ResizeBegin += (_, _) => _moving = true;
        ResizeEnd += (_, _) => { _moving = false; KeepOnScreen(false); };
        LocationChanged += (_, _) => { if (!_moving) KeepOnScreen(false); };
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += ScreensChanged;
        Microsoft.Win32.SystemEvents.UserPreferenceChanged += WorkAreaChanged;
        FormClosed += (_, _) => UnsubscribeSystemEvents();
    }

    [System.Runtime.InteropServices.DllImport("uxtheme.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern int SetWindowTheme(IntPtr window, string? app, string? ids);
    /// <summary>The bar's width on this window's monitor.</summary>
    // Forced previews must use the same DPI before and after creation of the native handle.
    private int BarWidth => SystemInformation.GetVerticalScrollBarWidthForDpi(
        ForcedScale is { } scale ? Math.Max(1, (int)Math.Round(96 * scale)) : DeviceDpi);

    private bool _eventsUnsubscribed;
    private void UnsubscribeSystemEvents()
    {
        if (_eventsUnsubscribed) return;
        _eventsUnsubscribed = true;
        // Unhook in both FormClosed and Dispose so headless previews disposed without closing never leak SystemEvents.
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= ScreensChanged;
        Microsoft.Win32.SystemEvents.UserPreferenceChanged -= WorkAreaChanged;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) UnsubscribeSystemEvents();
        base.Dispose(disposing);
    }

    private bool _moving;
    private string? _screenName;

    private void ScreensChanged(object? sender, EventArgs e) => KeepOnScreenLater();

    private void WorkAreaChanged(object? sender, Microsoft.Win32.UserPreferenceChangedEventArgs e)
    {
        if (e.Category is Microsoft.Win32.UserPreferenceCategory.Desktop or Microsoft.Win32.UserPreferenceCategory.General) KeepOnScreenLater();
    }

    /// <summary>System events may come on another thread and before Windows has moved the window: fitted on its own thread, after.</summary>
    private void KeepOnScreenLater()
    {
        if (IsDisposed || !IsHandleCreated) return;
        try { BeginInvoke(() => KeepOnScreen(true)); }
        catch (InvalidOperationException) { }
    }

    /// <summary>
    /// Never taller or wider than the work area of the screen the window is on, and inside it. Without
    /// <paramref name="force"/> only when that screen changed, so a window the user placed half off a screen stays.
    /// </summary>
    private void KeepOnScreen(bool force)
    {
        if (IsDisposed || !IsHandleCreated || WindowState != FormWindowState.Normal) return;
        var screen = Screen.FromControl(this);
        if (!force && screen.DeviceName == _screenName) return;
        _screenName = screen.DeviceName;
        var area = screen.WorkingArea;
        var w = Math.Min(Width, Math.Max(200, area.Width - 24));
        var h = Math.Min(Height, Math.Max(200, area.Height - 24));
        var x = Math.Clamp(Left, area.Left, Math.Max(area.Left, area.Right - w));
        var y = Math.Clamp(Top, area.Top, Math.Max(area.Top, area.Bottom - h));
        var fitted = new Rectangle(x, y, w, h);
        if (fitted != Bounds) Bounds = fitted;
    }

    // Keyboard on the fixed strip: which pill has the focus, and whether a key brought it there.
    private int _headFocus;
    private bool _keyFocus;

    private void HeaderKey(KeyEventArgs e)
    {
        var count = _headHits.Count;
        if (count == 0) return;
        _headFocus = Math.Clamp(_headFocus, 0, count - 1);
        switch (e.KeyCode)
        {
            case Keys.Left or Keys.Up: _headFocus = (_headFocus - 1 + count) % count; break;
            case Keys.Right or Keys.Down: _headFocus = (_headFocus + 1) % count; break;
            case Keys.Home: _headFocus = 0; break;
            case Keys.End: _headFocus = count - 1; break;
            case Keys.Enter or Keys.Space:
                _keyFocus = true;
                e.Handled = e.SuppressKeyPress = true;
                _headHits[_headFocus].Click();
                _header.Invalidate();
                return;
            default: return;
        }
        _keyFocus = true;
        e.Handled = true;
        _header.Invalidate();
    }

    protected override bool ProcessDialogKey(Keys keyData)
    {
        // Tab or Shift+Tab: the focus moves by keyboard, so the ring may show.
        if ((keyData & Keys.KeyCode) == Keys.Tab) { _keyFocus = true; _header?.Invalidate(); }
        return base.ProcessDialogKey(keyData);
    }

    private static void ClickAt(List<(RectangleF Area, Action Click)> hits, Point at)
    {
        foreach (var (area, click) in hits) if (area.Contains(at)) { click(); break; }
    }

    /// <summary>Height of the fixed strip (logical px): tabs and periods, or on Custos also the totals and the column heads.</summary>
    private float HeadHeight => _tab == "Custos" ? CostTop - 4 : 58;

    // the layout follows the width left for it. Wd is that width in logical px; below MinW the whole drawing
    // shrinks a little (Zoom) instead of showing a horizontal bar.
    private const float MinW = 900;
    private float _zoom = 1;
    private float _wd = W;
    private float G => F * _zoom;
    private float Wd => _wd;
    private int Pg(float v) => (int)Math.Round(v * G);
    /// <summary>Column x in logical px, proportional to the width available.</summary>
    private float Col(int i) => i == 0 ? Cols[0] : Cols[i] * Wd / W;   // the first one keeps the margin of the titles
    /// <summary>The price field never runs into the next column on a narrow window.</summary>
    private float PriceField => Math.Min(PriceW, Col(2) - Col(1) - 12);

    private void Measure()
    {
        // The vertical bar's room is always kept, so showing it never makes the content wider than the view.
        var px = Math.Max(1, (_scroll?.Width ?? Px(W)) - BarWidth);
        var logical = px / F;
        _zoom = logical < MinW ? logical / MinW : 1;
        _wd = px / G;
    }

    /// <summary>The window at its designed size, but never taller or wider than the screen it is on.</summary>
    private void FitToScreen()
    {
        var area = Screen.FromControl(this).WorkingArea;
        Bar.Height = Px(TitleBar.LogicalHeight);   // no automatic scaling here: it stayed 42 px on a 150% screen
        // Room for the vertical scroll bar and the 1 px border, so no horizontal bar appears.
        ClientSize = new Size(Math.Min(Px(W) + BarWidth + Padding.Horizontal + 2, area.Width - 24),
            Math.Min(Px(H) + Bar.Height + Padding.Vertical, area.Height - 24 - (Height - ClientSize.Height)));
    }

    /// <summary>The canvas as tall as what the tab shows: the costs list can be longer than the window.</summary>
    private void SizeCanvas()
    {
        Measure();
        // The same list that places the price boxes sizes the canvas and is painted.
        _costLines = CostLines();
        _costShape = ShapeOf(_costLines);
        var head = HeadHeight;
        var height = _tab == "Custos" ? CostTop - head + _costLines.Count * CostRow + 24 : H - head;
        var headPx = Pg(head);
        if (_header.Height != headPx) _header.Height = headPx;
        var size = new Size(Math.Max(1, (_scroll.Width) - BarWidth), Pg(height));
        if (_canvas.Size != size) _canvas.Size = size;
        if (_scroll.HorizontalScroll.Value != 0) _scroll.AutoScrollPosition = new Point(0, -_scroll.AutoScrollPosition.Y);
    }

    /// <summary>Previews: the scale of another monitor without moving the window there.</summary>
    internal static float? ForcedScale;
    private int Px(float v) => (int)Math.Round(v * F);
    private float F => ForcedScale ?? DeviceDpi / 96f;

    /// <summary>7, 30, "mes" (this month), "anterior" (last month) or "custom" with the dates already in _from/_to.</summary>
    internal void SetPeriod(string period)
    {
        var today = DateTime.Today;
        var month = new DateTime(today.Year, today.Month, 1);
        (_from, _to) = period switch
        {
            "30" => (today.AddDays(-29), DateTime.Now),
            "mes" => (month, DateTime.Now),
            "anterior" => (month.AddMonths(-1), month),
            "custom" => (_from, _to),
            _ => (today.AddDays(-6), DateTime.Now),
        };
        _period = period;
        Reload();
    }

    private void ChooseDates()
    {
        using var dialog = new PeriodDialog(_from.Date, _to.AddTicks(-1).Date) { TopMost = TopMost };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        var (a, b) = dialog.Range;
        _from = a;
        _to = b.AddDays(1) > DateTime.Now ? DateTime.Now : b.AddDays(1);
        SetPeriod("custom");
    }

    private DateTimeOffset From => new(_from);
    private DateTimeOffset To => new(_to);

    /// <summary>The window is called again while open: the same period, with what was recorded since.</summary>
    internal void Reread() => SetPeriod(_period);

    // the month files are read on a worker thread (they were read and parsed on the window's own thread
    // every time it opened, changed period or was called again, and they grow with the history). The window waits a
    // moment for them, so the usual load still opens it complete, as before; a longer one arrives a little later and
    // meanwhile the charts keep the period they had (or say that the history is loading, the first time).
    private sealed record Loaded(int Generation, DateTime From, DateTime To, IReadOnlyList<UsageHistory.Point> Points);
    private readonly object _arrivalSync = new();
    private Loaded? _arrived;              // left by the worker, taken by the window's thread
    private int _loadGeneration;           // only the last period asked for is ever shown
    private bool _ready;                   // a first load was applied
    private DateTime _viewFrom, _viewTo;   // the period of _points: what the charts show (local time; _viewTo is exclusive)
    /// <summary>How long the window's thread waits for the worker before going on without it (ms). Checks: 0 never waits.</summary>
    internal static int LoadWait = 50;
    /// <summary>Checks only: a load is on its way.</summary>
    internal bool Loading => !_ready || _shownGeneration != _loadGeneration;
    private int _shownGeneration;
    /// <summary>Checks only: how many points the charts have.</summary>
    internal int PointCount => _points.Count;

    /// <summary>
    /// Checks only: the scrolling part and the fixed strip painted into a picture, with no window on screen. Returns the
    /// picture's fingerprint: two equal ones are the same picture pixel by pixel.
    /// </summary>
    internal string PaintForChecks()
    {
        using var picture = new Bitmap(Math.Max(1, _canvas.Width), Math.Max(1, _canvas.Height), System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(picture)) { g.Clear(Surface); PaintBody(g); }
        using var strip = new Bitmap(Math.Max(1, _header.Width), Math.Max(1, _header.Height), System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(strip)) { g.Clear(Surface); PaintHeader(g); }
        using var bytes = new MemoryStream();
        picture.Save(bytes, System.Drawing.Imaging.ImageFormat.Png);
        strip.Save(bytes, System.Drawing.Imaging.ImageFormat.Png);
        return $"{picture.Width}x{picture.Height}+{strip.Width}x{strip.Height}:" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes.ToArray()));
    }

    private void Reload()
    {
        var generation = ++_loadGeneration;
        DateTime from = _from, to = _to;
        // 35 days before the start: a cycle that closes inside the period may have begun before it.
        DateTimeOffset first = From.AddDays(-35), last = To.AddMinutes(1);
        var history = _history;
        // Previews draw right after asking: they read here, as always (a check that sets LoadWait to 0 asks for the worker).
        if (ForcedScale is not null && LoadWait > 0) { Apply(new Loaded(generation, from, to, history.Load(first, last))); return; }
        var work = Task.Run(() =>
        {
            IReadOnlyList<UsageHistory.Point> points;
            try { points = history.Load(first, last); }
            catch (Exception) { points = []; }   // never left waiting: an unreadable history shows as an empty one
            return new Loaded(generation, from, to, points);
        });
        if (LoadWait > 0 && work.Wait(LoadWait)) { Apply(work.Result); return; }
        work.ContinueWith(done =>
        {
            lock (_arrivalSync) if (_arrived is null || done.Result.Generation > _arrived.Generation) _arrived = done.Result;
            PostArrived();
        }, TaskScheduler.Default);
        Layout2();
        _canvas?.Invalidate();
    }

    private void Apply(Loaded loaded)
    {
        if (loaded.Generation != _loadGeneration) return;   // another period was asked for meanwhile
        _points = loaded.Points;
        (_viewFrom, _viewTo) = (loaded.From, loaded.To);
        _ready = true;
        _shownGeneration = loaded.Generation;
        Layout2();
        _canvas?.Invalidate();
    }

    /// <summary>From the worker: the window's thread takes the load, now or as soon as the window has a handle.</summary>
    private void PostArrived()
    {
        if (IsDisposed || !IsHandleCreated) return;
        try { BeginInvoke(TakeArrived); }
        catch (InvalidOperationException) { }   // closing
    }

    private void TakeArrived()
    {
        Loaded? loaded;
        lock (_arrivalSync) (loaded, _arrived) = (_arrived, null);
        if (loaded is not null && !IsDisposed) Apply(loaded);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        // A hidden preview may load before its HWND exists. Reconcile docking at the final DPI.
        if (_scroll is not null && _header is not null) { PerformLayout(); Layout2(); }
        bool waiting;
        lock (_arrivalSync) waiting = _arrived is not null;
        if (waiting) BeginInvoke(TakeArrived);
    }

    // the rows of Custos were worked out again (some 25 passes over every point loaded) by each paint of the
    // fixed strip, each paint of the list and each layout, so scrolling or dragging the window's edge did it many times
    // a second. They are kept while nothing they come from changed (agents, history, prices, services on the card), and
    // for 2 s at most, since the projections also move with the clock.
    private IReadOnlyList<Costs.Line>? _lines;
    private (IReadOnlyList<AgentStatus>? Agents, IReadOnlyList<UsageHistory.Point>? Points, IReadOnlyList<string>? Shown, string Prices, long At) _linesOf;
    /// <summary>Checks only: how many times the rows of Custos were worked out.</summary>
    internal int CostBuilds { get; private set; }

    private IReadOnlyList<Costs.Line> CostLines()
    {
        if (!_ready) return [];   // no figure is worked out from a history that has not arrived yet
        var agents = _agents();
        var prices = string.Join(";", _settings.Prices.Select(p => p.Key + "=" + p.Value.ToString("R", CultureInfo.InvariantCulture)));
        var tick = Environment.TickCount64;
        if (_lines is { } kept && ReferenceEquals(_linesOf.Agents, agents) && ReferenceEquals(_linesOf.Points, _points)
            && ReferenceEquals(_linesOf.Shown, CreditChoice.Options) && _linesOf.Prices == prices && tick - _linesOf.At < 2000) return kept;
        CostBuilds++;
        _linesOf = (agents, _points, CreditChoice.Options, prices, tick);
        return _lines = Costs.Lines(agents, _points, _settings.Prices, DateTimeOffset.Now);
    }

    // The rows as laid out: when the live list gains or loses a row, the layout is redone before painting it.
    private IReadOnlyList<Costs.Line> _costLines = [];
    private string _costShape = "";
    private static string ShapeOf(IReadOnlyList<Costs.Line> lines) => string.Join("|", lines.Select(l => l.Id + (l.IncludedIn is null ? "" : "<")));
    private bool _relayoutQueued;

    // Costs table columns (logical px): wider price field avoids clipping "550,00" at 150% DPI.
    private static readonly float[] Cols = [28, 292, 442, 554, 680, 846];
    private const float CostTop = 194, CostRow = 60, PriceW = 128, PriceH = 32;

    /// <summary>Price boxes exist only on the costs tab, one per row, kept in the settings as soon as a value parses.</summary>
    private string _boxesKey = "";

    internal override void RefreshChrome()
    {
        base.RefreshChrome();
        _canvas.BackColor = _header.BackColor = _scroll.BackColor = Surface;
        foreach (var (_, box) in _prices)
        {
            box.BackColor = PriceFill;
            box.ForeColor = Theme.Text;
            box.Font = PriceFont();
        }
        Layout2();
    }

    private Font PriceFont() => new(Theme.Modern ? Theme.InterfaceFace : Theme.Mono ?? FontFamily.GenericMonospace,
        15f * G, GraphicsUnit.Pixel);

    private void Layout2()
    {
        if (_canvas is null || _header is null || _scroll is null) return;
        SizeCanvas();
        _header.Invalidate();
        // Same rows, same tab and same scale: the boxes stay (typing in one is not interrupted), only moved.
        var key = _tab == "Custos" ? $"{_costShape}#{G:0.###}" : "";
        if (key == _boxesKey && _prices.Count > 0) { PlaceBoxes(); return; }
        _boxesKey = key;
        foreach (var (_, box) in _prices) { _canvas.Controls.Remove(box); box.Dispose(); }
        _prices.Clear();
        if (_tab != "Custos") return;
        foreach (var line in _costLines)
        {
            if (line.IncludedIn is not null) continue;   // no price of its own
            var font = PriceFont();
            var box = new TextBox
            {
                // no border (the box is painted round under it), the number right after "R$", centred in height.
                BorderStyle = BorderStyle.None, BackColor = PriceFill, ForeColor = Theme.Text, Font = font,
                TextAlign = HorizontalAlignment.Left,
                Text = line.Price is { } p ? p.ToString("0.00", Pt) : "",
                PlaceholderText = "0,00"
            };
            var id = line.Id;
            // money typed from the right (5 → 0,05; 55000 → 550,00), at most 99.999,99, as the check below.
            // Attached first, so the saving below only ever sees masked text.
            InputMask.Attach(box, MaskKind.Money, max: 99_999.99);
            box.TextChanged += (_, _) =>
            {
                var t = box.Text.Replace("R$", "").Trim();
                if (t.Length == 0) _settings.Prices.Remove(id);
                else if (double.TryParse(t, NumberStyles.Number, Pt, out var v) && v >= 0 && v < 100_000) _settings.Prices[id] = v;
                else return;
                _settings.Save();
                _canvas.Invalidate();
                _header.Invalidate();   // the totals are in the fixed strip
            };
            _canvas.Controls.Add(box);
            _prices.Add((id, box));
        }
        PlaceBoxes();
    }

    /// <summary>Each price box over its row's painted field, in the scrolling canvas (whose top is the strip's bottom).</summary>
    private void PlaceBoxes()
    {
        var head = HeadHeight;
        var y = CostTop - head;
        var index = 0;
        foreach (var line in _costLines)
        {
            if (line.IncludedIn is null && index < _prices.Count)
            {
                var box = _prices[index++].Box;
                box.Bounds = new Rectangle(Pg(Col(1) + 30), Pg(y + 4) + (Pg(PriceH) - box.PreferredHeight) / 2, Pg(PriceField - 36), box.PreferredHeight);
            }
            y += CostRow;
        }
    }

    // Fonts in logical pixels (the canvas is scaled by F).
    // Sizes in logical pixels. The first version used 9–11 px for most text: too small to read.
    private static Font Px13B => Theme.Font("mono", 16f, FontStyle.Bold);
    private static Font Head => Theme.Font("mono", 17f, FontStyle.Bold);
    private static Font Body => Theme.Font("mono", 15f);
    private static Font BodyB => Theme.Font("mono", 15f, FontStyle.Bold);
    private static Font Small => Theme.Font("mono", 13f);

    // Where Hit() files the areas being painted: the fixed strip or the scrolling canvas, shifted by the strip.
    private List<(RectangleF Area, Action Click)> _hitTarget = [];
    private float _hitShift;

    private void Prepare(Graphics g, List<(RectangleF Area, Action Click)> hits, float shift)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        g.ScaleTransform(G, G);
        // Everything is laid out in one page of logical px; the scrolling canvas starts where the strip ends.
        g.TranslateTransform(0, -shift);
        hits.Clear();
        _hitTarget = hits;
        _hitShift = shift;
    }

    private void PaintHeader(Graphics g)
    {
        Prepare(g, _headHits, 0);
        float x = 28;
        foreach (var tab in new[] { "Histórico", "Custos" })
            x = Chip(g, x, 18, tab.ToUpperInvariant(), tab == _tab, Px13B, () =>
            {
                if (_tab == tab) return;
                _tab = tab;
                _scroll.AutoScrollPosition = Point.Empty;
                Layout2();
                _canvas.Invalidate();
            }) + 8;
        if (_tab == "Histórico")
        {
            // Periods, right-aligned.
            var options = new (string Id, string Label)[] { ("7", "7 dias"), ("30", "30 dias"), ("mes", "Este mês"), ("anterior", "Mês passado"), ("custom", "Escolher datas…") };
            var widths = options.Select(o => g.MeasureString(o.Label, BodyB).Width + 22).ToList();
            x = Math.Max(x + 16, Wd - 28 - widths.Sum() - 6 * (options.Length - 1));
            for (var i = 0; i < options.Length; i++)
            {
                var (id, label) = options[i];
                x = Chip(g, x, 18, label, id == _period, BodyB, id == "custom" ? ChooseDates : () => SetPeriod(id)) + 6;
            }
        }
        else PaintCostsHead(g);
    }

    private void PaintBody(Graphics g)
    {
        Prepare(g, _hits, HeadHeight);
        if (_tab == "Histórico") PaintHistory(g);
        else PaintCosts(g);
    }

    /// <summary>A pill button; returns its right edge.</summary>
    private float Chip(Graphics g, float x, float y, string label, bool on, Font font, Action click)
    {
        var w = g.MeasureString(label, font).Width + 22;
        var r = new RectangleF(x, y, w, 34);
        using (var path = Theme.Rounded(r, 8))
        {
            using (var b = new SolidBrush(on ? Theme.Skin(Color.FromArgb(18, 52, 66)) : Theme.Skin(Color.FromArgb(20, 23, 40)))) g.FillPath(b, path);
            using (var p = new Pen(on ? Theme.Cyan : Theme.Skin(Color.FromArgb(48, 54, 84)), on ? 1.6f : 1f)) g.DrawPath(p, path);
        }
        using (var t = new SolidBrush(on ? Theme.Cyan : Theme.Text))
        using (var f = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            g.DrawString(label, font, t, r, f);
        // The keyboard's pill: a ring just outside it, in the same cyan as the other windows' focus rings.
        if (ReferenceEquals(_hitTarget, _headHits) && _headHits.Count == _headFocus && _keyFocus && _header is { Focused: true })
            using (var ring = Theme.Rounded(RectangleF.Inflate(r, 3, 3), 10))
            using (var pen = new Pen(Color.FromArgb(170, Theme.Cyan), 1.4f))
                g.DrawPath(pen, ring);
        Hit(r, click);
        return r.Right;
    }

    private void Hit(RectangleF logical, Action click) =>
        _hitTarget.Add((new RectangleF(logical.X * G, (logical.Y - _hitShift) * G, logical.Width * G, logical.Height * G), click));

    private static Color Ink(string key)
    {
        var who = key.Split(':')[0];
        if (who == "credit") return CreditChoice.Service(key[7..])?.Accent ?? Theme.Amber;
        return Theme.Look(who).Accent;
    }

    private List<DateOnly> Days()
    {
        var first = DateOnly.FromDateTime(_viewFrom.Date);
        var last = DateOnly.FromDateTime(_viewTo.AddTicks(-1).Date);
        var list = new List<DateOnly>();
        for (var d = first; d <= last && list.Count < 400; d = d.AddDays(1)) list.Add(d);
        return list;
    }

    private static int Step(int days) => days <= 8 ? 1 : days <= 16 ? 2 : days <= 40 ? 5 : days <= 90 ? 10 : 30;
    private static string DayFormat(int days) => days <= 8 ? "ddd dd" : "dd/MM";

    // The newest Antigravity series recorded depends only on the points: looked up once per load.
    private IReadOnlyList<UsageHistory.Point>? _recordedOf;
    private string? _recorded;

    /// <summary>The Antigravity series on its card now (group and window), or the newest one recorded.</summary>
    private string? AntigravitySeries()
    {
        if (UsageHistory.AntigravitySeries(_agents(), []) is { } onCard) return onCard;
        if (!ReferenceEquals(_recordedOf, _points)) (_recordedOf, _recorded) = (_points, UsageHistory.AntigravitySeries([], _points));
        return _recorded;
    }

    private static IEnumerable<UsageHistory.Point> OnlySeries(IEnumerable<UsageHistory.Point> points, string? series) =>
        UsageHistory.FilterAntigravitySeries(points, series);

    private static readonly string[] QuotaKeys = ["claude:weekly", "codex:weekly", "antigravity:model"];

    /// <summary>
    /// What the Histórico tab draws, already worked out. Every paint used to filter the series, close the
    /// cycles of three keys and add up the credits per day over all the points loaded; scrolling did all of it again.
    /// It is now done once per load of a period (and again only if the Antigravity series on the card changes); the
    /// paint just draws. The same figures a view on another toolkit will need.
    /// </summary>
    private sealed record HistoryModel(IReadOnlyList<UsageHistory.Point> Source, DateTime ViewFrom, DateTime ViewTo, string? Series,
        DateTimeOffset From, DateTimeOffset To, List<DateOnly> Days,
        List<(string Key, List<UsageHistory.Point> Series, string Name)> Legend, List<UsageHistory.Cycle> Closed,
        List<string> CreditKeys, Dictionary<string, Dictionary<DateOnly, double>> PerDay, double Top);

    private HistoryModel? _model;
    /// <summary>Checks only: how many times the figures of Histórico were worked out.</summary>
    internal int ModelBuilds { get; private set; }

    private HistoryModel Model()
    {
        var series = AntigravitySeries();
        if (_model is { } kept && ReferenceEquals(kept.Source, _points) && kept.ViewFrom == _viewFrom && kept.ViewTo == _viewTo && kept.Series == series) return kept;
        ModelBuilds++;
        var from = new DateTimeOffset(_viewFrom);
        var to = new DateTimeOffset(_viewTo);
        // Every Antigravity group is recorded now: the chart and the renewals show the one on its card.
        var all = OnlySeries(_points, series).ToList();
        var points = all.Where(p => p.At >= from && p.At <= to).ToList();
        var days = Days();
        var legend = QuotaKeys.Select(key =>
        {
            var line = points.Where(p => p.Key == key && p.Used is not null).ToList();
            return (Key: key, Series: line, Name: UsageHistory.Label(key) + (line.Count == 0 ? " (sem dados)" : $" · agora {line[^1].Used:0}%"));
        }).ToList();
        var closed = QuotaKeys.SelectMany(k => UsageHistory.Cycles(all, k)).Where(c => c.End >= from && c.End <= to).OrderByDescending(c => c.End).ToList();
        // Balances differ by orders of magnitude (100 000 characters against 4 000 credits): each service in % of its allowance.
        var allowance = _points.Where(p => p.Key.StartsWith("credit:") && p.Allowance is > 0).GroupBy(p => p.Key).ToDictionary(gr => gr.Key, gr => gr.Last().Allowance!.Value);
        var creditKeys = allowance.Keys.ToList();
        var perDay = creditKeys.ToDictionary(k => k, k => UsageHistory.SpentPerDay(points, k).ToDictionary(d => d.Key, d => d.Value / allowance[k] * 100));
        var top = Math.Max(1, days.Max(d => perDay.Values.Sum(v => v.GetValueOrDefault(d))));
        return _model = new(_points, _viewFrom, _viewTo, series, from, to, days, legend, closed, creditKeys, perDay, top);
    }

    private void PaintHistory(Graphics g)
    {
        using var dim = new SolidBrush(Theme.TextDim);
        // Only until the first load arrives, when it took longer than the window waits for it.
        if (!_ready) { g.DrawString("Carregando o histórico…", Body, dim, 28, 62); return; }
        var model = Model();
        var from = model.From;
        var to = model.To;
        var days = model.Days;
        using var text = new SolidBrush(Theme.Text);
        using var green = new SolidBrush(Theme.Green);

        var range = days.Count == 1 ? days[0].ToString("dd/MM/yyyy", Pt) : $"{days[0].ToString("dd/MM/yyyy", Pt)} a {days[^1].ToString("dd/MM/yyyy", Pt)}";
        g.DrawString($"{range} · {days.Count} {(days.Count == 1 ? "dia" : "dias")}", Body, dim, 28, 62);

        // 1. Quotas of the AIs.
        g.DrawString("COTAS DAS IAS", Head, text, 28, 98);
        g.DrawString("uso da janela semanal · tracejado verde = 95%, cota bem aproveitada", Small, dim, 28 + g.MeasureString("COTAS DAS IAS", Head).Width + 10, 102);
        var chart = new RectangleF(76, 130, Wd - 76 - 32, 186);
        PaintAxes(g, chart, from, to, days.Count, dim);
        using (var dash = new Pen(Color.FromArgb(150, Theme.Green), 1.4f) { DashStyle = DashStyle.Dash })
            g.DrawLine(dash, chart.Left, Y(chart, 95, 100), chart.Right, Y(chart, 95, 100));
        float lx = 76;
        var legend = model.Legend;
        // Three names that do not fit the chart are written smaller.
        var gap = 32f;
        float LegendEnd(Font font) => lx + legend.Sum(l => 20 + g.MeasureString(l.Name, font).Width + gap) - gap;
        var legendFont = LegendEnd(Body) <= chart.Right ? Body : Small;
        if (LegendEnd(legendFont) > chart.Right) gap = 12;
        foreach (var (key, series, name) in legend)
        {
            PaintSeries(g, chart, series.Select(p => (X(chart, p.At, from, to), Y(chart, p.Used!.Value, 100), p.Used!.Value, p.Group)).ToList(), Ink(key));
            using (var b = new SolidBrush(Ink(key))) g.FillRectangle(b, lx, 351, 14, 14);
            g.DrawString(name, legendFont, series.Count == 0 ? dim : text, lx + 20, legendFont == Body ? 346 : 348);
            lx += g.MeasureString(name, legendFont).Width + 20 + gap;
        }

        // 2. Cycles that closed inside the period.
        g.DrawString("JANELAS QUE RENOVARAM", Head, text, 28, 386);
        g.DrawString("quanto foi usado antes de cada renovação", Small, dim, 28 + g.MeasureString("JANELAS QUE RENOVARAM", Head).Width + 10, 390);
        var cy = 416f;
        var closed = model.Closed;
        if (closed.Count == 0) g.DrawString("Nenhuma renovação registrada neste período (o histórico começou a ser gravado há pouco tempo).", Body, dim, 28, cy);
        foreach (var c in closed.Take(5))
        {
            var good = c.Peak >= 95;
            using var ink = new SolidBrush(good ? Theme.Green : c.Peak >= 70 ? Theme.Amber : Theme.TextDim);
            using (var dot = new SolidBrush(Ink(c.Key))) g.FillEllipse(dot, 30, cy + 6, 10, 10);
            g.DrawString(UsageHistory.Label(c.Key), BodyB, text, 48, cy);
            g.DrawString($"renovou {c.End.LocalDateTime.ToString("ddd dd/MM HH:mm", Pt)}", Body, dim, 300, cy);
            g.DrawString($"usou {c.Peak:0}%" + (good ? " · aproveitou bem" : $" · sobraram {100 - c.Peak:0}%"), BodyB, ink, 560, cy);
            cy += 30;
        }
        if (closed.Count > 5) g.DrawString($"+ {closed.Count - 5} renovações mais antigas no período", Small, dim, 48, cy);

        // 3. Creative credits spent per day.
        g.DrawString("CRÉDITOS CRIATIVOS GASTOS POR DIA", Head, text, 28, 600);
        g.DrawString("em % da franquia de cada serviço", Small, dim, 28 + g.MeasureString("CRÉDITOS CRIATIVOS GASTOS POR DIA", Head).Width + 10, 604);
        var bars = new RectangleF(76, 640, Wd - 76 - 32, 98);
        var creditKeys = model.CreditKeys;
        var perDay = model.PerDay;
        var top = model.Top;
        using (var axis = new Pen(Theme.Skin(Color.FromArgb(56, 64, 96)))) g.DrawLine(axis, bars.Left, bars.Bottom, bars.Right, bars.Bottom);
        using (var grid = new Pen(Theme.Skin(Color.FromArgb(30, 36, 58)))) g.DrawLine(grid, bars.Left, bars.Top, bars.Right, bars.Top);
        using (var far = new StringFormat { Alignment = StringAlignment.Far, FormatFlags = StringFormatFlags.NoWrap })
            g.DrawString($"{top:0.#}%", Small, dim, new RectangleF(4, bars.Top - 8, 70, 18), far);
        var slot = bars.Width / days.Count;
        var step = Step(days.Count);
        for (var i = 0; i < days.Count; i++)
        {
            var y = bars.Bottom;
            foreach (var k in creditKeys)
            {
                var v = perDay[k].GetValueOrDefault(days[i]);
                if (v <= 0) continue;
                var h = (float)(v / top * bars.Height);
                using var b = new SolidBrush(Ink(k));
                g.FillRectangle(b, bars.Left + i * slot + slot * 0.18f, y - h, Math.Max(2, slot * 0.64f), h);
                y -= h;
            }
            if (i % step != 0) continue;
            // Centred under its bar, and never past the chart's end.
            var day = days[i].ToString(DayFormat(days.Count), Pt);
            var dayWidth = g.MeasureString(day, Small).Width;
            g.DrawString(day, Small, dim, Math.Clamp(bars.Left + (i + 0.5f) * slot - dayWidth / 2, bars.Left - 4, Math.Max(bars.Left - 4, bars.Right - dayWidth + 4)), bars.Bottom + 6);
        }
        lx = 76;
        foreach (var k in creditKeys.Take(7))
        {
            using (var b = new SolidBrush(Ink(k))) g.FillRectangle(b, lx, 777, 14, 14);
            var name = UsageHistory.Label(k);
            g.DrawString(name, Body, text, lx + 20, 772);
            lx += g.MeasureString(name, Body).Width + 44;
        }
        if (creditKeys.Count == 0) g.DrawString("Sem leituras de crédito com franquia conhecida no período.", Body, dim, 76, 680);
    }

    /// <summary>
    /// The readings change by 1% at a time, and a segment per reading drew a
    /// staircase. Points closer than 6 px are merged, the line is drawn as one smooth path with a soft area under it, and
    /// its last value is marked. A renewal (a drop of 15 points or more) still breaks the line.
    /// </summary>
    private static void PaintSeries(Graphics g, RectangleF chart, List<(float X, float Y, double V, string? Group)> series, Color ink)
    {
        var run = new List<PointF>();
        void Flush()
        {
            if (run.Count >= 2)
            {
                using (var area = new GraphicsPath())
                {
                    area.AddLines(run.ToArray());
                    area.AddLine(run[^1].X, run[^1].Y, run[^1].X, chart.Bottom);
                    area.AddLine(run[^1].X, chart.Bottom, run[0].X, chart.Bottom);
                    area.CloseFigure();
                    using var fill = new LinearGradientBrush(new RectangleF(chart.X, chart.Y - 1, chart.Width, chart.Height + 2), Color.FromArgb(70, ink), Color.FromArgb(0, ink), LinearGradientMode.Vertical);
                    g.FillPath(fill, area);
                }
                using var pen = new Pen(ink, 2.4f) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round };
                using var line = new GraphicsPath();
                line.AddCurve(run.ToArray(), 0.25f);
                g.DrawPath(pen, line);
            }
            run.Clear();
        }
        for (var i = 0; i < series.Count; i++)
        {
            var (x, y, v, group) = series[i];
            // Another Antigravity group or window (or a reading without one) starts its own line: never joined.
            if (i > 0 && (series[i - 1].V - v >= 15 || !string.Equals(series[i - 1].Group, group, StringComparison.Ordinal))) Flush();
            if (run.Count > 0 && x - run[^1].X < 6) { run[^1] = new PointF(run[^1].X, y); continue; }
            run.Add(new PointF(x, y));
        }
        var last = run.Count > 0 ? run[^1] : (PointF?)null;
        Flush();
        if (last is { } end)
        {
            using var dot = new SolidBrush(ink);
            using var ring = new Pen(Theme.Skin(Color.FromArgb(12, 15, 28)), 2f);
            g.FillEllipse(dot, end.X - 4.5f, end.Y - 4.5f, 9, 9);
            g.DrawEllipse(ring, end.X - 4.5f, end.Y - 4.5f, 9, 9);
        }
    }

    private static float X(RectangleF r, DateTimeOffset at, DateTimeOffset from, DateTimeOffset to) =>
        r.Left + (float)((at - from).TotalSeconds / Math.Max(1, (to - from).TotalSeconds)) * r.Width;
    private static float Y(RectangleF r, double v, double top) => r.Bottom - (float)(Math.Clamp(v / top, 0, 1) * r.Height);

    private void PaintAxes(Graphics g, RectangleF r, DateTimeOffset from, DateTimeOffset to, int days, Brush dim)
    {
        using var grid = new Pen(Theme.Skin(Color.FromArgb(32, 38, 62)));
        foreach (var v in new[] { 0, 25, 50, 75, 100 })
        {
            var y = Y(r, v, 100);
            g.DrawLine(grid, r.Left, y, r.Right, y);
            using var far = new StringFormat { Alignment = StringAlignment.Far, FormatFlags = StringFormatFlags.NoWrap };
            g.DrawString($"{v}%", Small, dim, new RectangleF(4, y - 9, 70, 18), far);
        }
        var step = Step(days);
        var start = new DateTimeOffset(from.LocalDateTime.Date, from.Offset);
        for (var i = 0; i <= days; i += step)
        {
            var at = start.AddDays(i);
            if (at > to) break;
            var x = X(r, at, from, to);
            g.DrawLine(grid, x, r.Top, x, r.Bottom);
            if (i < days) g.DrawString(at.LocalDateTime.ToString(DayFormat(days), Pt), Small, dim, x + 2, r.Bottom + 6);
        }
    }

    private static Color PriceFill => Theme.Skin(Color.FromArgb(24, 29, 50));

    /// <summary>
    /// The rows to paint: fresh figures while the rows are the ones laid out; when the live list gained or lost a row, the
    /// laid-out rows are painted and the layout (canvas height, price boxes) is redone right after.
    /// </summary>
    private IReadOnlyList<Costs.Line> PaintedCostLines()
    {
        var lines = CostLines();
        if (ShapeOf(lines) == _costShape) return lines;
        if (!_relayoutQueued && IsHandleCreated)
        {
            _relayoutQueued = true;
            BeginInvoke(() => { _relayoutQueued = false; if (!IsDisposed) { Layout2(); _canvas?.Invalidate(); _header?.Invalidate(); } });
        }
        return _costLines;
    }

    /// <summary>The fixed part of Custos: the two totals, the hint and the column heads.</summary>
    private void PaintCostsHead(Graphics g)
    {
        using var dim = new SolidBrush(Theme.TextDim);
        // Only until the first load arrives: totals of an empty history would be wrong figures.
        if (!_ready) { g.DrawString("Carregando o histórico…", Body, dim, 28, 66); return; }
        var lines = PaintedCostLines();
        var (monthly, waste) = Costs.Totals(lines);
        using var text = new SolidBrush(Theme.Text);
        using var amber = new SolidBrush(Theme.Amber);
        // Two big figures instead of one long line.
        float x = 28;
        var wasteShare = monthly > 0 ? $"{waste / monthly:0%} do que você paga" : "";
        foreach (var (label, value, warn, extra) in new[] { ("ASSINATURAS POR MÊS", Costs.Money(monthly), false, ""), ("DESPERDÍCIO PREVISTO POR MÊS", Costs.Money(waste), waste > 0, wasteShare) })
        {
            g.DrawString(label, Small, dim, x, 66);
            var big = Theme.Font("mono", 28f, FontStyle.Bold);
            g.DrawString(value, big, warn ? amber : text, x, 82);
            if (extra.Length > 0) g.DrawString(extra, Body, warn ? amber : dim, x + g.MeasureString(value, big).Width + 6, 96);
            x += Wd * 360 / W;
        }
        g.DrawString("Digite o preço mensal. Sobra e desperdício também em % (da franquia, da cota e do preço).", Small, dim, 28, 128);
        string[] heads = ["SERVIÇO", "PREÇO/MÊS", "FRANQUIA", "R$/CRÉDITO", "SOBRA PREVISTA", "DESPERDÍCIO"];
        for (var i = 0; i < Cols.Length; i++) g.DrawString(heads[i], Small, dim, Col(i), 162);
        using (var line = new Pen(Theme.Skin(Color.FromArgb(40, 46, 72)))) g.DrawLine(line, 14, 184, Wd - 14, 184);
    }

    /// <summary>The rows of Custos, in the scrolling canvas.</summary>
    private void PaintCosts(Graphics g)
    {
        var lines = PaintedCostLines();
        using var dim = new SolidBrush(Theme.TextDim);
        using var text = new SolidBrush(Theme.Text);
        using var amber = new SolidBrush(Theme.Amber);
        var y = CostTop;
        var index = 0;
        using var faint = new SolidBrush(Color.FromArgb(120, 128, 160));
        using var rowFill = new SolidBrush(Theme.Skin(Color.FromArgb(15, 19, 34)));
        using var rule = new Pen(Theme.Skin(Color.FromArgb(28, 33, 54)));
        using var boxFill = new SolidBrush(PriceFill);
        using var boxEdge = new Pen(Theme.Skin(Color.FromArgb(52, 60, 94)));
        foreach (var l in lines)
        {
            // every other row on a band and a rule between rows, so the eye does not jump to the next one.
            var row = new RectangleF(14, y - 4, Wd - 28, CostRow);
            if (index++ % 2 == 0) using (var band = Theme.Rounded(row, 8)) g.FillPath(rowFill, band);
            g.DrawLine(rule, 14, row.Bottom, Wd - 14, row.Bottom);
            using (var b = new SolidBrush(l.Credit ? CreditChoice.Service(l.Id)?.Accent ?? Theme.Amber : Theme.Look(l.Id).Accent)) g.FillRectangle(b, 20, y + 10, 4, 20);
            g.DrawString(l.Name, BodyB, text, Col(0) + 6, y + 8);
            using (var cut = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
                g.DrawString(l.Note, Small, dim, new RectangleF(Col(0) + 6, y + 37, Col(3) - Col(0) - 14, 20), cut);   // under the price field, so it may be long
            var price = new RectangleF(Col(1), y + 4, PriceField, PriceH);
            if (l.IncludedIn is { } plan)
                using (var f = new StringFormat { LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
                    g.DrawString("no " + plan, Small, dim, new RectangleF(price.X + 2, price.Y, Col(2) - Col(1) - 4, price.Height), f);
            else
            {
                using (var path = Theme.Rounded(price, 7)) { g.FillPath(boxFill, path); g.DrawPath(boxEdge, path); }
                using (var f = new StringFormat { LineAlignment = StringAlignment.Center }) g.DrawString("R$", Small, dim, new RectangleF(price.X + 8, price.Y, 26, price.Height), f);
            }
            g.DrawString(l.Allowance is { } a ? CreditFigures.N(a) : l.Credit ? "—" : "cota", Body, text, Col(2), y + 10);
            g.DrawString(l.PerCredit is { } pc ? (pc < 0.01 ? pc.ToString("C4", Pt) : Costs.Money(pc)) : "—", Body, text, Col(3), y + 10);
            // Amount and, beside it, the share: easier to compare across services of very different sizes.
            var left = l.ProjectedLeft is { } pl ? CreditFigures.N(Math.Round(pl)) : l.Credit ? "—" : "";
            if (left.Length > 0) g.DrawString(left, Body, l.ProjectedLeft > 0 ? amber : text, Col(4), y + 10);
            if (l.Unused is { } u) g.DrawString($"{u:0%}" + (l.Credit ? "" : " da cota"), Small, l.ProjectedLeft > 0 || (!l.Credit && u > 0.05) ? amber : faint, Col(4) + (left.Length > 0 ? g.MeasureString(left, Body).Width + 4 : 0), y + 12);
            else if (left.Length == 0) g.DrawString("—", Body, text, Col(4), y + 10);
            var wasted = l.Waste is { } w ? Costs.Money(w) : "—";
            g.DrawString(wasted, BodyB, l.Waste > 0.5 ? amber : text, Col(5), y + 10);
            if (l.WasteShare is { } ws) g.DrawString($"{ws:0%}", Small, l.Waste > 0.5 ? amber : faint, Col(5) + g.MeasureString(wasted, BodyB).Width + 4, y + 12);
            y += CostRow;
        }
    }

    private sealed class Canvas : Panel
    {
        public Canvas() { DoubleBuffered = true; ResizeRedraw = true; }

        private bool _keyboard;
        /// <summary>Reached with Tab and driven with the arrows, Enter and Space.</summary>
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public bool Keyboard
        {
            get => _keyboard;
            set { _keyboard = value; SetStyle(ControlStyles.Selectable, value); TabStop = value; }
        }

        protected override bool IsInputKey(Keys keyData) =>
            (_keyboard && (keyData & Keys.KeyCode) is Keys.Left or Keys.Right or Keys.Up or Keys.Down or Keys.Home or Keys.End or Keys.Enter or Keys.Space)
            || base.IsInputKey(keyData);

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (_keyboard && !Focused) Focus();
            base.OnMouseDown(e);
        }
    }
}

/// <summary>"Escolher datas…": the first and the last day of the period.</summary>
internal sealed class PeriodDialog : DarkForm
{
    private readonly DateTimePicker _start, _end;

    public PeriodDialog(DateTime from, DateTime to) : base("Escolher período")
    {
        StartPosition = FormStartPosition.CenterParent;
        Font = new Font(Theme.InterfaceFace, 10.5f);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(400, 214 + TitleBar.LogicalHeight);
        KeyPreview = true;
        KeyDown += (_, e) => { if (e.KeyCode == Keys.Escape) { DialogResult = DialogResult.Cancel; Close(); } };
        var body = new Panel { Dock = DockStyle.Fill, BackColor = Surface, Padding = new Padding(24, 18, 24, 18) };
        DateTimePicker Picker(DateTime value, int y) => new()
        {
            Format = DateTimePickerFormat.Custom, CustomFormat = "dd/MM/yyyy", Value = value, Location = new Point(140, y), Width = 220,
            MaxDate = DateTime.Today, MinDate = new DateTime(2026, 1, 1),
            CalendarForeColor = Theme.Text, CalendarMonthBackground = Theme.Skin(Color.FromArgb(22, 26, 44))
        };
        Label Text(string t, int y) => new() { Text = t, AutoSize = true, Location = new Point(24, y + 4), ForeColor = Theme.Text };
        _start = Picker(from < new DateTime(2026, 1, 1) ? DateTime.Today : from, 24);
        _end = Picker(to > DateTime.Today ? DateTime.Today : to, 72);
        var hint = new Label { Text = "O histórico começou a ser gravado há pouco tempo.", AutoSize = false, Location = new Point(24, 116), Size = new Size(352, 22), ForeColor = Theme.TextDim, Font = new Font(Font.FontFamily, 9f) };
        var ok = new DarkButton { Text = "Mostrar", Location = new Point(248, 152), Size = new Size(128, 38), Font = new Font(Font.FontFamily, 10f, FontStyle.Bold) };
        var cancel = new DarkButton { Text = "Cancelar", Location = new Point(108, 152), Size = new Size(128, 38), Font = new Font(Font.FontFamily, 10f) };
        ok.Click += (_, _) =>
        {
            if (_end.Value.Date < _start.Value.Date) (_start.Value, _end.Value) = (_end.Value, _start.Value);
            DialogResult = DialogResult.OK;
            Close();
        };
        cancel.Click += (_, _) => { DialogResult = DialogResult.Cancel; Close(); };
        AcceptButton = ok;
        body.Controls.AddRange([Text("De", 24), _start, Text("Até", 72), _end, hint, cancel, ok]);
        Controls.Add(body);
        body.BringToFront();
        Bar.SendToBack();
    }

    public (DateTime From, DateTime To) Range => (_start.Value.Date, _end.Value.Date);
}
