using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace AIUsageMonitor;

/// <summary>
/// Optional edge dock: a thin strip (one track per tool) that opens on hover into a
/// half disc — one round gauge per tool along the arc, and in the middle the reading of the gauge under the pointer
/// (or of whatever is closest to its limit). Hovering a gauge also shows its full card beside the dock; the wheel
/// switches models/services; a click opens the panel. It never takes focus and redraws only when something changes.
/// The window is a per-pixel-alpha layered window, so the disc has a smooth edge over whatever is behind it.
/// </summary>
internal sealed class DockForm : Form
{
    private const int SlimWidth = DockLayout.SlimWidth, SlimCell = DockLayout.SlimCell, SlimPad = DockLayout.SlimPad;
    private readonly System.Windows.Forms.Timer _leave = new() { Interval = 60 };
    private readonly QuotaFlyout _flyout = new();
    private IReadOnlyList<AgentStatus> _agents = [];
    private bool _wide;
    private DockPreferences _options = new();
    private DockMonitor? _monitor;
    private DockLayout _layout;
    private int _hoverIndex = -1;
    private DateTime _hoverSince;
    private DateTime _keepFlyoutUntil;
    private bool _watching;
    private Point? _press;
    private int _pressCenter;
    private double? _dragPosition;
    private ContextMenuStrip? _menu;

    public event Action? OpenRequested;
    public event Action? HideRequested;
    public event Action<DockPreferences>? PreferencesRequested;

    public void Configure(DockPreferences options)
    {
        if (_options == options && _monitor is not null) return;
        _options = options;
        _hoverIndex = -1;
        HideFlyouts();
        RefreshMonitor();
    }

    // The computer: one more gauge after the tools, with its own hover card.
    private readonly PcFlyout _pcFlyout = new();
    private bool _pcEnabled;
    private PcSnapshot? _pc;
    private IReadOnlyList<PcSample> _pcHistory = [];
    private PcLimits _pcLimits = new(85, 97, 90, 50);
    // The routine: a gauge of the day's progress between the tools and the computer.
    private bool _todoEnabled;
    private TodoView _todo = TodoView.Empty;
    private int Cells => _agents.Count + (_todoEnabled ? 1 : 0) + (_pcEnabled ? 1 : 0);
    private bool IsOrg(int index) => _todoEnabled && index == _agents.Count;
    private bool IsPc(int index) => _pcEnabled && index == _agents.Count + (_todoEnabled ? 1 : 0);

    public event Action? TodoOpenRequested;

    public void ShowTodo(bool enabled, TodoView view)
    {
        var resize = enabled != _todoEnabled;
        (_todoEnabled, _todo) = (enabled, view);
        if (resize) { _hoverIndex = -1; HideFlyouts(); Place(); }
        if (Visible) QueueRedraw();
    }

    public event Action? PcDetailsRequested;
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public string PcName { get => _pcFlyout.PcName; set => _pcFlyout.PcName = value; }
    /// <summary>The pointer came to (or left) the dock: the computer's numbers are on screen, so read them faster.</summary>
    public event Action? WatchingChanged;
    public bool Watching => Visible && (_wide || _pcFlyout.Visible);

    public void ShowPc(bool enabled, PcSnapshot? pc, IReadOnlyList<PcSample> history, PcLimits limits)
    {
        var resize = enabled != _pcEnabled;
        (_pcEnabled, _pc, _pcHistory, _pcLimits) = (enabled, pc, history, limits);
        if (resize) { _hoverIndex = -1; HideFlyouts(); Place(); QueueRedraw(); return; }
        if (!enabled || !Visible) return;
        _pcFlyout.ShowData(pc, history, limits);
        QueueRedraw();
    }

    public DockForm()
    {
        _pcFlyout.OpenDetailsRequested += () => PcDetailsRequested?.Invoke();
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        TopMost = true;
        AutoScaleMode = AutoScaleMode.None;
        Cursor = Cursors.Hand;
        MouseEnter += (_, _) => { if (_press is null && _menu is null) SetWide(true); };
        _flyout.OpenPanelRequested += () => OpenRequested?.Invoke();
        // Enter/leave events are unreliable for a no-activate window that resizes under the cursor:
        // a poll of the pointer position decides (only while the dock is shown).
        _leave.Tick += (_, _) =>
        {
            var pointer = Cursor.Position;
            // A no-activate window can lose mouse messages outside its surface even after requesting capture.
            if (_press is not null)
            {
                if ((Control.MouseButtons & MouseButtons.Left) != 0) MoveDrag(pointer);
                else EndPress(pointer, false);
                return;
            }
            if (_menu is not null) return;
            var inside = _layout.Contains(pointer, Bounds, _wide);
            var index = inside ? IndexAt(PointToClient(pointer)) : -1;
            var onCard = _flyout.Visible && _flyout.Bounds.Contains(pointer) || _pcFlyout.Visible && _pcFlyout.Bounds.Contains(pointer);
            if (index >= 0 || onCard) _keepFlyoutUntil = DateTime.Now.AddMilliseconds(450);
            var keepCard = onCard || DateTime.Now < _keepFlyoutUntil;
            SetWide(inside || keepCard && (_flyout.Visible || _pcFlyout.Visible));
            Hover(inside ? IndexAt(PointToClient(pointer)) : -1);
            // Hover shows the card after a short rest on a gauge; leaving hides it.
            if (_hoverIndex >= 0 && DateTime.Now - _hoverSince > TimeSpan.FromMilliseconds(260) &&
                !IsOrg(_hoverIndex) && (IsPc(_hoverIndex) ? !_pcFlyout.Visible : !_flyout.Visible || _flyout.AgentId != _agents[_hoverIndex].Id))
                ShowFlyout(_hoverIndex);
            // The routine has no side card: its reading is the middle of the disc, and a click opens its window.
            if (IsOrg(_hoverIndex) || _hoverIndex < 0 && !keepCard) HideFlyouts();
            var watching = Watching;
            if (watching != _watching) { _watching = watching; WatchingChanged?.Invoke(); }
            // Quick only with the pointer near the bar or a card open; elsewhere four looks a second are enough.
            var near = Bounds; near.Inflate(160, 160);
            var interval = inside || _flyout.Visible || _pcFlyout.Visible || near.Contains(Cursor.Position) ? 60 : 250;
            if (_leave.Interval != interval) _leave.Interval = interval;
        };
        VisibleChanged += (_, _) =>
        {
            if (Visible) { _drawnKey = null; _leave.Start(); RefreshMonitor(); }
            else
            {
                _leave.Stop(); HideFlyouts();
                _press = null;
                _dragPosition = null;
                Capture = false;
                Cursor = Cursors.Hand;
                _wide = false;
                _hoverIndex = -1;
                // Hidden: no longer watched, said at once so the fast reading cadence stops too.
                if (_watching) { _watching = false; WatchingChanged?.Invoke(); }
            }
        };
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;
        _press = PointToScreen(e.Location);
        _pressCenter = _layout.Center;
        _leave.Interval = 30;
        Capture = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_press is not null) MoveDrag(PointToScreen(e.Location));
        else if (_menu is null) Hover(IndexAt(e.Location));
    }

    private void MoveDrag(Point point)
    {
        if (_press is not { } start) return;
        var threshold = _layout.Horizontal ? SystemInformation.DragSize.Width : SystemInformation.DragSize.Height;
        if (_dragPosition is null && Math.Abs(_layout.Axis(point) - _layout.Axis(start)) < threshold) return;
        var move = _layout.PositionAfterDrag(_pressCenter, start, point);
        if (_dragPosition == move) return;
        _dragPosition = move;
        HideFlyouts();
        _hoverIndex = -1;
        Cursor = _layout.Horizontal ? Cursors.SizeWE : Cursors.SizeNS;
        _wide = false;
        Place();
        Redraw();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        var point = PointToScreen(e.Location);
        if (e.Button == MouseButtons.Right && _press is null) { OpenMenu(point); return; }
        if (e.Button == MouseButtons.Left && _press is not null) EndPress(point, true);
    }

    private void EndPress(Point point, bool allowClick)
    {
        MoveDrag(point);
        var position = _dragPosition;
        _press = null;
        _dragPosition = null;
        Capture = false;
        Cursor = Cursors.Hand;
        if (position is { } moved)
        {
            PreferencesRequested?.Invoke(_options.WithPosition(moved));
            Place();
            Redraw();
            return;
        }
        if (!allowClick || !_layout.Contains(point, Bounds, _wide)) return;
        var cell = IndexAt(PointToClient(point));
        HideFlyouts();
        if (IsPc(cell)) PcDetailsRequested?.Invoke(); else if (IsOrg(cell)) TodoOpenRequested?.Invoke(); else OpenRequested?.Invoke();
    }

    private void OpenMenu(Point point)
    {
        HideFlyouts();
        _hoverIndex = -1;
        var menu = AppMenu.Create(_layout.DpiScale);
        _menu = menu;
        var edges = AppMenu.Submenu(menu, "Borda");
        foreach (var edge in new[] { DockEdge.Left, DockEdge.Right, DockEdge.Top, DockEdge.Bottom })
            edges.DropDownItems.Add(AppMenu.Radio(edges.DropDown, DockPreferences.Label(edge), _options.Edge == edge,
                () => PreferencesRequested?.Invoke(_options with { Edge = edge })));
        menu.Items.Add(edges);
        var sizes = AppMenu.Submenu(menu, "Tamanho");
        foreach (var (label, size) in new[] { ("Pequeno", 70), ("Normal", 100), ("Grande", 150) })
            sizes.DropDownItems.Add(AppMenu.Radio(sizes.DropDown, label, _options.Size == size,
                () => PreferencesRequested?.Invoke(_options with { Size = size })));
        menu.Items.Add(sizes);
        menu.Items.Add(AppMenu.Item(menu, "Esconder o dock", () => HideRequested?.Invoke()));
        menu.Closed += (_, _) => { _menu = null; if (IsHandleCreated && !Disposing) BeginInvoke(menu.Dispose); };
        menu.Show(point);
    }

    private void HideFlyouts()
    {
        _flyout.HideNow();
        _pcFlyout.HideNow();
        _keepFlyoutUntil = DateTime.MinValue;
    }

    /// <summary>
    /// What the dock shows, as text: a data update that leaves it the same draws no new bitmap.
    /// The open disc adds what only it shows: the gauge under the pointer, the middle reading with its
    /// countdown, labels and the computer's two rings, so quota and PC updates that change nothing skip the redraw too.
    /// </summary>
    private string? _drawnKey;
    private bool _redrawPending;
    internal static Func<DateTimeOffset>? ClockOverrideForTests { get; set; }
    internal int RedrawBitmapCountForTests { get; private set; }
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal Point? FixedLocationForTests { get; set; }

    // Immutable render snapshot shared by DrawKey and Paint* so key comparison and painting always agree on the
    // exact same instant, MostUsed target, colors and PC limits.
    private sealed record DockVisualState(
        DateTimeOffset Now,
        bool Wide,
        bool Hidden,
        DockLayout Layout,
        string CastId,
        int HoverIndex,
        int CenterIndex,
        string CreditSelected,
        string CreditLabel,
        IReadOnlyList<AgentStatus> Agents,
        IReadOnlyList<LimitWindow?> ShownWindows,
        bool PcEnabled,
        PcSnapshot? Pc,
        PcLimits PcLimits,
        string PcName,
        bool TodoEnabled,
        TodoView Todo);

    private DockVisualState CaptureVisualState()
    {
        var now = ClockOverrideForTests?.Invoke() ?? DateTimeOffset.Now;
        var shown = _agents.Select(a => Shown(a, now)).ToArray();
        var center = _wide && _hoverIndex >= 0 && _hoverIndex < Cells ? _hoverIndex : MostUsed(now, shown);
        return new DockVisualState(now, _wide, !_wide && _options.AutoHide && _press is null && _menu is null, _layout, Cast.Current, _hoverIndex, center,
            CreditChoice.Selected, CreditChoice.Label, _agents, shown, _pcEnabled, _pc, _pcLimits, PcName, _todoEnabled, _todo);
    }

    private static string DrawKey(DockVisualState s)
    {
        var size = s.Layout.Bounds(s.Wide).Size;
        var key = new System.Text.StringBuilder()
            .Append(s.Hidden ? 'H' : s.Wide ? 'W' : 'S').Append(size.Width).Append('x').Append(size.Height).Append('@').Append(s.Layout.Scale).Append('/').Append(s.Layout.Edge)
            .Append('#').Append(s.CastId).Append('|').Append(s.CenterIndex).Append(Theme.Modern ? $"|M{Theme.Palette.GetHashCode()}" : "|V");
        void Window(LimitWindow? w, Color tone, bool stale)
        {
            if (w is null) { key.Append(":-"); return; }
            key.Append(':').Append(w.UsedRounded).Append(',')
                .Append(tone.ToArgb()).Append(',')
                .Append(!stale && w.PacePercent(s.Now) is { } p ? Math.Round(p).ToString() : "-").Append(',')
                .Append(!stale && w.PaceDelta(s.Now) is { } d ? Theme.PaceColor(d).ToArgb().ToString() : "-");
            if (s.Wide) key.Append(',').Append(w.Kind).Append(',').Append(w.Group ?? w.Label).Append(',').Append(w.ResetEstimated ? '~' : '=').Append(w.Countdown(s.Now));
        }
        for (var i = 0; i < s.Agents.Count; i++)
        {
            var agent = s.Agents[i];
            var look = Theme.Look(agent.Id);
            var stale = agent.Quota.Stale;
            key.Append('|').Append(agent.Id).Append(stale ? 's' : '-');
            if (agent.Quota.Find(WindowKind.FiveHour) is { } five && agent.Quota.Find(WindowKind.Weekly) is { } week)
            {
                Window(five, Tone(look, five, 0f, stale || five.Waiting), stale);
                Window(week, Tone(look, week, 0.35f, stale || week.Waiting), stale);
            }
            else
            {
                var w = s.ShownWindows[i];
                var used = w?.UsedRounded ?? 0;
                var c = w is null ? Theme.TextFaint : stale || w.Waiting ? Theme.Mix(look.Accent, Theme.TextFaint, 0.55f) : used >= 90 ? Theme.Red : look.Accent;
                Window(w, c, stale);
            }
            if (s.Wide) key.Append(',').Append(agent.Quota.Windows.Count).Append(',').Append(agent.Name);
        }
        if (s.PcEnabled)
        {
            var pct = s.Pc?.Tightest.Percent ?? 0;
            var alert = s.Pc is { Alerts.Count: > 0 };
            var slimColor = s.Pc is null ? Theme.TextFaint : alert ? Theme.Red : PcPaint.LoadColor(pct);
            key.Append("|pc").Append(s.Pc is null ? "n" : $"{Math.Round(pct)},{slimColor.ToArgb()},{alert},{s.Pc.Task?.Kind}")
                .Append("|lim").Append(s.PcLimits.GpuTemp).Append(',').Append(s.PcLimits.CpuTemp).Append(',').Append(s.PcLimits.RamPercent).Append(',').Append(s.PcLimits.DiskFreeGb);
            if (s.Wide && s.Pc is { } pc)
            {
                var cpuColor = pc.CpuPercent < 1 ? 0 : PcPaint.LoadColor(pc.CpuPercent, PcPaint.Accent).ToArgb();
                var gpuColor = pc.GpuPercent is not { } gpu || gpu < 1 ? 0 : PcPaint.LoadColor(gpu, Theme.Mix(PcPaint.Accent, Color.White, 0.35f)).ToArgb();
                key.Append(',').Append(pc.Tightest.Item1).Append(',').Append(Math.Round(pc.CpuPercent)).Append(',').Append(cpuColor)
                    .Append(',').Append(pc.GpuPercent is { } gp ? Math.Round(gp).ToString() : "-").Append(',').Append(gpuColor)
                    .Append(',').Append(pc.CpuTempC is { } ct ? Math.Round(ct).ToString() : "-").Append(',').Append(pc.GpuTempC is { } gt ? Math.Round(gt).ToString() : "-")
                    .Append(',').Append(pc.Verdict).Append(',').Append(pc.VerdictLabel).Append(',').Append(s.PcName);
            }
        }
        if (s.TodoEnabled)
        {
            var todoColor = s.Todo.Left == 0 && s.Todo.Total > 0 ? Theme.Green : OrgPaint.Accent;
            key.Append("|todo").Append(s.Todo.Done).Append('/').Append(s.Todo.Total).Append('/').Append(s.Todo.Left).Append(',').Append(todoColor.ToArgb());
            if (s.Wide) key.Append(',').Append(s.Todo.StateLabel).Append(',').Append(s.Todo.NextTime);
        }
        if (s.Wide) key.Append("|hover").Append(s.HoverIndex).Append("|credit").Append(s.CreditSelected).Append(':').Append(s.CreditLabel);
        return key.ToString();
    }

    // ---------------------------------------------------------------- geometry (logical units)

    private int IndexAt(Point client) => _layout.Hit(client, _wide);

    private void Hover(int index)
    {
        if (index == _hoverIndex) return;
        _hoverIndex = index;
        _hoverSince = DateTime.Now;
        if (_wide) Redraw(); // the middle of the disc follows the pointer
    }

    private void ShowFlyout(int index)
    {
        var anchor = _layout.Flyout(index, Bounds, _wide);
        if (IsPc(index))
        {
            _flyout.HideNow();
            _pcFlyout.ShowFor(_pc, _pcHistory, _pcLimits, anchor);
            return;
        }
        _pcFlyout.HideNow();
        _flyout.ShowFor(_agents[index], anchor);
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= 0x08000000 | 0x00000080 | 0x00080000; // WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW | WS_EX_LAYERED
            return cp;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Place();
        Redraw();
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        // Our bounds already use the target monitor's physical pixels.
        e.Cancel = true;
        base.OnDpiChanged(e);
        QueueMonitorRefresh();
    }

    /// <summary>Resolution, main monitor or taskbar changed: the dock goes to the edge of the new work area.</summary>
    protected override void WndProc(ref Message m)
    {
        const int WM_SETTINGCHANGE = 0x1A, WM_DISPLAYCHANGE = 0x7E, SPI_SETWORKAREA = 0x2F;
        base.WndProc(ref m);
        if (m.Msg != WM_DISPLAYCHANGE && !(m.Msg == WM_SETTINGCHANGE && m.WParam == SPI_SETWORKAREA)) return;
        QueueMonitorRefresh();
    }

    private void QueueMonitorRefresh()
    {
        if (!IsHandleCreated || IsDisposed) return;
        // After the message: Windows may still be moving the windows, and the list of screens is renewed by it.
        try { BeginInvoke(() => { if (!IsDisposed) RefreshMonitor(); }); }
        catch (InvalidOperationException) { }
    }

    internal void SetHoverForTests(int index) => Hover(index);
    internal void SetWideForTests(bool wide) => SetWide(wide);
    /// <summary>Disables pointer polling while testing dock redraws.</summary>
    internal void StopPointerPollForTests() => _leave.Stop();

    public void ShowData(IReadOnlyList<AgentStatus> agents)
    {
        var resize = agents.Count != _agents.Count;
        _agents = agents;
        if (resize) { _hoverIndex = -1; HideFlyouts(); Place(); }
        _flyout.ShowData(agents);
        QueueRedraw();
    }

    private void SetWide(bool wide)
    {
        if (_wide == wide) return;
        _wide = wide;
        if (!wide) _hoverIndex = -1;
        Place();
        Redraw();
    }

    private void Place()
    {
        if (_monitor is null) ResolveMonitor();
        var options = _dragPosition is { } moved ? _options.WithPosition(moved) : _options;
        _layout = _layout with { Options = options, Cells = Cells };
        var bounds = _layout.Bounds(_wide);
        if (FixedLocationForTests is { } pos) bounds.Location = pos;
        if (Bounds != bounds) Bounds = bounds;
    }

    private void ResolveMonitor()
    {
        _monitor = DockMonitor.Resolve(DockMonitor.Connected(), _options.Monitor);
        _layout = new DockLayout(_monitor?.Area ?? SystemInformation.WorkingArea, _options, _monitor?.DpiScale ?? 1, Cells);
    }

    private void RefreshMonitor()
    {
        var previous = _layout;
        ResolveMonitor();
        if (previous.Area != _layout.Area || previous.DpiScale != _layout.DpiScale) HideFlyouts();
        Place();
        Redraw();
    }

    // ---------------------------------------------------------------- drawing

    /// <summary>The window closest to running out (for per-model quotas, the tightest model).</summary>
    internal static LimitWindow? Tightest(AgentStatus agent, DateTimeOffset now) =>
        agent.Quota.Windows.Where(w => w.Model is null && (w.ResetsAt is null || w.ResetsAt > now || w.ResetEstimated))
            .OrderBy(w => w.Waiting).ThenBy(w => w.RemainingPercent).FirstOrDefault();

    /// <summary>Antigravity: the model picked on its card, not whichever model happens to be lowest.</summary>
    private new static LimitWindow? Shown(AgentStatus agent, DateTimeOffset now) => agent.Id == "antigravity" ? ModelChoice.Current(agent) : Tightest(agent, now);

    protected override void OnPaint(PaintEventArgs e) { }          // a layered window is pushed whole, never painted
    protected override void OnPaintBackground(PaintEventArgs e) { }

    private void QueueRedraw()
    {
        if (!IsHandleCreated || !Visible) return;
        if (_redrawPending) return;
        _redrawPending = true;
        try
        {
            BeginInvoke(() =>
            {
                _redrawPending = false;
                if (!IsDisposed) Redraw();
            });
        }
        catch (InvalidOperationException) { _redrawPending = false; }
    }

    private void Redraw()
    {
        _redrawPending = false;
        if (!IsHandleCreated || !Visible || Width <= 0 || Height <= 0) return;
        var state = CaptureVisualState();
        var drawn = DrawKey(state);
        if (drawn == _drawnKey) return;   // nothing on the bar or the open disc changed
        _drawnKey = drawn;
        RedrawBitmapCountForTests++;
        using var bitmap = Render(state);
        Push(bitmap);
    }

    private Bitmap Render(DockVisualState state)
    {
        var bounds = state.Layout.Bounds(state.Wide);
        var bitmap = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format32bppPArgb);
        if (state.Hidden) return bitmap;
        using var g = Graphics.FromImage(bitmap);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        var scale = state.Layout.Scale;
        g.ScaleTransform(scale, scale);
        // Match the raster edge after rounding up to whole pixels.
        if (state.Layout.Edge == DockEdge.Right && state.Wide) g.TranslateTransform(bounds.Width / scale - DockLayout.Depth, 0);
        if (state.Layout.Edge == DockEdge.Bottom && state.Wide) g.TranslateTransform(0, bounds.Height / scale - DockLayout.Depth);
        if (state.Wide) PaintDisc(g, state); else PaintSlim(g, state);
        return bitmap;
    }

    /// <summary>Previews: the open disc (optionally with one gauge hovered) painted off-screen.</summary>
    internal Bitmap Snapshot(IReadOnlyList<AgentStatus> agents, bool pcEnabled, PcSnapshot? pc, int hover = -1, TodoView? todo = null)
    {
        using var dock = SnapshotDock(agents, pcEnabled, pc, new DockLayout(new Rectangle(0, 0, 1920, 1080), new(), 1, 0), true, hover, todo);
        var bitmap = new Bitmap(dock.Width, dock.Height, PixelFormat.Format32bppPArgb);
        using var g = Graphics.FromImage(bitmap);
        g.Clear(Color.FromArgb(60, 64, 72));
        g.DrawImageUnscaled(dock, 0, 0);
        return bitmap;
    }

    /// <summary>Previews: the resting pill, four times its size, over a mid-grey "desktop".</summary>
    internal Bitmap SnapshotSlim(IReadOnlyList<AgentStatus> agents, bool pcEnabled, PcSnapshot? pc, TodoView? todo = null)
    {
        using var dock = SnapshotDock(agents, pcEnabled, pc, new DockLayout(new Rectangle(0, 0, 3000, 3000), new(), 4, 0), false, -1, todo);
        var bitmap = new Bitmap(dock.Width + 120, dock.Height + 160, PixelFormat.Format32bppPArgb);
        using var g = Graphics.FromImage(bitmap);
        g.Clear(Color.FromArgb(96, 104, 120));
        g.DrawImageUnscaled(dock, 120, 80);
        return bitmap;
    }

    internal Bitmap SnapshotDock(IReadOnlyList<AgentStatus> agents, bool pcEnabled, PcSnapshot? pc,
        DockLayout layout, bool wide, int hover = -1, TodoView? todo = null)
    {
        (_agents, _pcEnabled, _pc, _hoverIndex, _wide) = (agents, pcEnabled, pc, hover, wide);
        (_todoEnabled, _todo) = (todo is not null, todo ?? TodoView.Empty);
        _options = layout.Options;
        _layout = layout with { Cells = Cells };
        return Render(CaptureVisualState());
    }

    /// <summary>A track with round ends, filled from the bottom.</summary>
    internal static void Capsule(Graphics g, RectangleF track, float fraction, Color back, Color fill)
    {
        using (var path = Theme.Rounded(track, track.Width / 2))
        using (var brush = new SolidBrush(back)) g.FillPath(brush, path);
        var height = track.Height * Math.Clamp(fraction, 0, 1);
        if (height < 0.6f) return;
        height = Math.Max(height, track.Width);   // even a sliver keeps its round ends
        using var filled = Theme.Rounded(new RectangleF(track.X, track.Bottom - height, track.Width, height), track.Width / 2);
        using var color = new SolidBrush(fill);
        g.FillPath(color, filled);
    }

    private void PaintSlim(Graphics g, DockVisualState state)
    {
        var now = state.Now;
        var height = state.Layout.SlimSpan;
        var bounds = state.Layout.Bounds(false);
        var width = (state.Layout.Horizontal ? bounds.Height : bounds.Width) / state.Layout.Scale;
        using var orientation = state.Layout.Edge switch
        {
            DockEdge.Left => new Matrix(-1, 0, 0, 1, SlimWidth, 0),
            DockEdge.Top => new Matrix(0, -1, 1, 0, 0, SlimWidth),
            DockEdge.Bottom => new Matrix(0, 1, 1, 0, 0, width - SlimWidth),
            _ => new Matrix(1, 0, 0, 1, width - SlimWidth, 0)
        };
        g.MultiplyTransform(orientation);
        var trackBack = Theme.Skin(Color.FromArgb(150, 44, 52, 74));
        // A translucent pill, round on the side that faces the screen and flush with the edge on the other.
        using (var pill = Theme.Rounded(new RectangleF(0.5f, 0.5f, SlimWidth + 8, height - 1), 6.5f))
        {
            using (var back = new SolidBrush(Theme.Skin(Color.FromArgb(200, 7, 11, 18)))) g.FillPath(back, pill);
            using var edge = new Pen(Theme.Skin(Color.FromArgb(110, 70, 82, 112)), 1f);
            g.DrawPath(edge, pill);
        }
        RectangleF Track(int index, float x = 3f, float width = 3.6f) => new(x, SlimPad + index * SlimCell + 4, width, SlimCell - 8);
        void Notch(RectangleF track, double pace, Color color)
        {
            using var brush = new SolidBrush(color);
            g.FillRectangle(brush, track.X - 0.8f, track.Bottom - track.Height * (float)pace / 100f - 0.8f, track.Width + 1.6f, 1.6f);
        }
        if (state.PcEnabled) PcPaint.DockCell(g, state.Pc, SlimPad + (state.Agents.Count + (state.TodoEnabled ? 1 : 0)) * SlimCell, SlimCell, 78, false, 0);
        if (state.TodoEnabled)
            Capsule(g, Track(state.Agents.Count), state.Todo.Total == 0 ? 0 : state.Todo.Done / (float)state.Todo.Total, trackBack, state.Todo.Left == 0 && state.Todo.Total > 0 ? Theme.Green : OrgPaint.Accent);
        for (var i = 0; i < state.Agents.Count; i++)
        {
            var agent = state.Agents[i];
            var look = Theme.Look(agent.Id);
            var stale = agent.Quota.Stale;
            // A tool with both windows shows the two: 5 hours on the left, weekly on the right.
            if (agent.Quota.Find(WindowKind.FiveHour) is { } five && agent.Quota.Find(WindowKind.Weekly) is { } week)
            {
                foreach (var (w, x, lighten) in new[] { (five, 2.2f, 0f), (week, 5.4f, 0.35f) })
                {
                    var track = Track(i, x, 2.4f);
                    Capsule(g, track, w.UsedRounded / 100f, trackBack, Tone(look, w, lighten, stale || w.Waiting));
                    if (!stale && w.PaceDelta(now) is { } d && w.PacePercent(now) is { } pace) Notch(track, pace, Theme.PaceColor(d));
                }
                continue;
            }
            var window = state.ShownWindows[i];
            var used = window?.UsedRounded ?? 0;
            var color = window is null ? Theme.TextFaint : stale || window.Waiting ? Theme.Mix(look.Accent, Theme.TextFaint, 0.55f) : used >= 90 ? Theme.Red : look.Accent;
            var bar = Track(i);
            Capsule(g, bar, used / 100f, trackBack, color);
            if (window is not null && !stale && window.PaceDelta(now) is { } delta && window.PacePercent(now) is { } pacePercent) Notch(bar, pacePercent, Theme.PaceColor(delta));
        }
    }

    private static Color Tone(Theme.AgentLook look, LimitWindow w, float lighten, bool stale) =>
        stale ? Theme.Mix(look.Accent, Theme.TextFaint, 0.55f) : w.UsedRounded >= 90 ? Theme.Red : Theme.Mix(look.Accent, Color.White, lighten);

    private void PaintDisc(Graphics g, DockVisualState state)
    {
        var now = state.Now;
        const float Radius = DockLayout.Radius, ItemRadius = DockLayout.ItemRadius;
        var c = state.Layout.DiscCenter;
        var disc = new RectangleF(c.X - Radius, c.Y - Radius, Radius * 2, Radius * 2);
        using (var fill = new SolidBrush(Theme.Skin(Color.FromArgb(10, 13, 22)))) g.FillEllipse(fill, disc);
        using (var rim = new Pen(Theme.Skin(Color.FromArgb(58, 68, 96)), 2f)) g.DrawEllipse(rim, RectangleF.Inflate(disc, -1, -1));
        // A faint rail under the gauges ties them into one arc.
        var rail = new RectangleF(c.X - ItemRadius, c.Y - ItemRadius, ItemRadius * 2, ItemRadius * 2);
        using (var guide = new Pen(Theme.Skin(Color.FromArgb(22, 27, 42)), 2f)) g.DrawEllipse(guide, rail);

        for (var i = 0; i < Cells; i++)
        {
            var p = state.Layout.ItemCenter(i);
            if (i == state.HoverIndex)
                using (var glow = new SolidBrush(Color.FromArgb(46, IsPc(i) ? PcPaint.Accent : IsOrg(i) ? OrgPaint.Accent : Theme.Look(state.Agents[i].Id).Accent)))
                    g.FillEllipse(glow, p.X - 32, p.Y - 32, 64, 64);
            using (var seat = new SolidBrush(Theme.Skin(Color.FromArgb(10, 13, 22)))) g.FillEllipse(seat, p.X - 27, p.Y - 27, 54, 54);
            if (IsPc(i)) PaintPcGauge(g, p);
            else if (IsOrg(i)) OrgPaint.Gauge(g, p, state.Todo);
            else PaintAgentGauge(g, state.Agents[i], state.ShownWindows[i], p, now);
        }
        PaintCenter(g, state);
    }

    private static void PaintAgentGauge(Graphics g, AgentStatus agent, LimitWindow? window, PointF p, DateTimeOffset now)
    {
        var look = Theme.Look(agent.Id);
        var stale = agent.Quota.Stale;
        var outer = new RectangleF(p.X - 24, p.Y - 24, 48, 48);
        // Both windows: 5 hours outside, weekly inside.
        if (agent.Quota.Find(WindowKind.FiveHour) is { } five && agent.Quota.Find(WindowKind.Weekly) is { } week)
        {
            var inner = RectangleF.Inflate(outer, -7, -7);
            foreach (var (w, rect, stroke, lighten, from, to) in new[] { (five, outer, 5f, 0f, 20f, 28f), (week, inner, 4f, 0.35f, 13.5f, 20f) })
            {
                using (var back = new Pen(Theme.Skin(Color.FromArgb(30, 36, 54)), stroke)) g.DrawEllipse(back, rect);
                if (w.UsedRounded > 0)
                    using (var arc = new Pen(Tone(look, w, lighten, stale || w.Waiting), stroke) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                        g.DrawArc(arc, rect, -90, 360f * w.UsedRounded / 100f);
                if (!stale && w.PaceDelta(now) is { } d && w.PacePercent(now) is { } pace) PaceTick(g, p, pace, d, from, to);
            }
            Logo(g, agent.Id, RectangleF.Inflate(inner, -6, -6));
            return;
        }
        var used = window?.UsedRounded ?? 0;
        var color = window is null ? Theme.TextFaint : stale || window.Waiting ? Theme.Mix(look.Accent, Theme.TextFaint, 0.55f) : used >= 90 ? Theme.Red : look.Accent;
        var ring = RectangleF.Inflate(outer, -1, -1);
        using (var back = new Pen(Theme.Skin(Color.FromArgb(30, 36, 54)), 6f)) g.DrawEllipse(back, ring);
        if (used > 0)
            using (var arc = new Pen(color, 6f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                g.DrawArc(arc, ring, -90, 360f * used / 100f);
        if (window is not null && !stale && window.PaceDelta(now) is { } delta && window.PacePercent(now) is { } pacePercent)
            PaceTick(g, p, pacePercent, delta, 17, 28);
        // The service icons fill their whole tile: 3 px smaller keeps them off the ring.
        var inset = agent.Id == "creative" ? -14 : -11;
        Logo(g, agent.Id, RectangleF.Inflate(ring, inset, inset));
    }

    private static void PaceTick(Graphics g, PointF center, double pacePercent, double delta, float from, float to)
    {
        var angle = (-90 + 360 * pacePercent / 100) * Math.PI / 180;
        var (dx, dy) = ((float)Math.Cos(angle), (float)Math.Sin(angle));
        using var outline = new Pen(Theme.Skin(Color.FromArgb(5, 8, 14)), 6f);
        using var tick = new Pen(Theme.PaceColor(delta), 3f);
        g.DrawLine(outline, center.X + dx * (from - 1), center.Y + dy * (from - 1), center.X + dx * (to + 1), center.Y + dy * (to + 1));
        g.DrawLine(tick, center.X + dx * from, center.Y + dy * from, center.X + dx * to, center.Y + dy * to);
    }

    /// <summary>Round badge: the gauges are circles, so the logo inside is one too.</summary>
    private static void Logo(Graphics g, string id, RectangleF box)
    {
        if (MonitorForm.LogoFor(id) is not { } mark) return;
        var saved = g.Save();
        using var circle = new GraphicsPath();
        circle.AddEllipse(box);
        var fullBleed = id == "creative";
        if (!fullBleed)
            using (var white = new SolidBrush(Color.FromArgb(248, 248, 248))) g.FillPath(white, circle);
        g.SetClip(circle, CombineMode.Intersect);
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.DrawImage(mark, fullBleed ? RectangleF.Inflate(box, 1, 1) : RectangleF.Inflate(box, -4, -4));
        g.Restore(saved);
    }

    private void PaintPcGauge(Graphics g, PointF p)
    {
        var outer = new RectangleF(p.X - 24, p.Y - 24, 48, 48);
        var inner = RectangleF.Inflate(outer, -7, -7);
        // CPU outside, GPU inside.
        foreach (var (value, rect, stroke, calm) in new[] { (_pc?.CpuPercent, outer, 5f, PcPaint.Accent), (_pc?.GpuPercent, inner, 4f, Theme.Mix(PcPaint.Accent, Color.White, 0.35f)) })
        {
            using (var back = new Pen(Theme.Skin(Color.FromArgb(30, 36, 54)), stroke)) g.DrawEllipse(back, rect);
            if (value is not { } v || v < 1) continue;
            using var arc = new Pen(PcPaint.LoadColor(v, calm), stroke) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            g.DrawArc(arc, rect, -90, 360f * (float)Math.Clamp(v, 0, 100) / 100f);
        }
        var working = _pc?.Task is { Kind: TaskKind.Render or TaskKind.Export };
        PcPaint.Glyph(g, RectangleF.Inflate(inner, -6, -6), working ? Theme.Orange : PcPaint.Accent, 11);
    }

    /// <summary>The reading in the middle: the gauge under the pointer, otherwise whatever is closest to its limit.</summary>
    private void PaintCenter(Graphics g, DockVisualState state)
    {
        var index = state.CenterIndex;
        if (index < 0) return;
        var now = state.Now;
        string big, name, line1, line2 = "";
        Color accent, bigColor = Theme.Text, line2Color = Theme.Label;
        if (IsOrg(index))
        {
            accent = OrgPaint.Accent;
            name = "Rotina";
            big = state.Todo.Total == 0 ? "--" : $"{state.Todo.Done}/{state.Todo.Total}";
            bigColor = state.Todo.Total == 0 ? Theme.TextFaint : state.Todo.Left == 0 ? Theme.Green : Theme.Text;
            line1 = state.Todo.StateLabel.ToLowerInvariant();
            line2 = state.Todo.NextTime is { } next ? "lembrete " + next : "";
            line2Color = OrgPaint.Accent;
        }
        else if (IsPc(index))
        {
            accent = PcPaint.Accent;
            name = state.PcName == "Computador" ? "PC" : state.PcName;
            if (state.Pc is not { } pc) { big = "--"; line1 = "lendo…"; }
            else
            {
                var (resource, percent) = pc.Tightest;
                big = $"{percent:0}%";
                bigColor = pc.Alerts.Count > 0 ? Theme.Red : percent >= 75 ? PcPaint.LoadColor(percent) : Theme.Text;
                var temp = resource == "GPU" ? pc.GpuTempC : resource == "CPU" ? pc.CpuTempC : null;
                line1 = resource + (temp is { } t ? $" · {t:0}°C" : "");
                line2 = pc.VerdictLabel.ToLowerInvariant();
                line2Color = PcPaint.VerdictColor(pc.Verdict);
            }
        }
        else
        {
            var agent = state.Agents[index];
            accent = Theme.Look(agent.Id).Accent;
            name = agent.Id == "creative" ? state.CreditLabel : agent.Name.Replace(" Code", "").Replace(" e Work", "");
            var week = agent.Quota.Find(WindowKind.Weekly);
            var five = agent.Quota.Find(WindowKind.FiveHour);
            var window = week is not null && five is not null ? week : state.ShownWindows[index];
            if (window is null) { big = "--"; line1 = ModelChoice.Off(agent) ? "indisponível" : agent.Quota.Windows.Count == 0 ? "sem dados" : "sem leitura"; bigColor = Theme.TextFaint; }
            else
            {
                big = $"{window.UsedRounded}%";
                var old = agent.Quota.Stale || window.Waiting;
                var delta = old ? null : window.PaceDelta(now);
                bigColor = old ? Theme.TextDim : window.UsedRounded >= 90 ? Theme.Red : delta is { } d ? Theme.PaceColor(d) : Theme.Text;
                line1 = window.Kind switch
                {
                    WindowKind.FiveHour => "5 horas", WindowKind.Weekly => five is not null ? $"sem. · 5h {five.UsedRounded}%" : "semanal",
                    WindowKind.Monthly => window.Label == "Ciclo" ? "ciclo" : "mensal", _ => window.Group ?? window.Label
                };
                line2 = old ? "leitura antiga" : window.Countdown(now) is { } left ? $"renova {(window.ResetEstimated ? "~" : "")}{left}" : "";
                if (old) line2Color = Theme.Amber;
            }
        }

        var center = state.Layout.DiscCenter;
        var (x, y, align, room) = state.Layout.Edge switch
        {
            DockEdge.Left => (center.X + 14, center.Y, StringAlignment.Near, 96f),
            DockEdge.Top => (center.X, center.Y + 53, StringAlignment.Center, 162f),
            DockEdge.Bottom => (center.X, center.Y - 53, StringAlignment.Center, 162f),
            _ => (center.X - 14, center.Y, StringAlignment.Far, 96f)
        };
        using (var bar = new SolidBrush(accent))
        {
            if (state.Layout.Horizontal)
                g.FillRectangle(bar, x - 32, state.Layout.Edge == DockEdge.Top ? 8 : center.Y - 11, 64, 3);
            else g.FillRectangle(bar, x + (align == StringAlignment.Far ? 5 : -8), y - 34, 3, 68);
        }
        if (Theme.Modern)
        {
            var font = Theme.Font("display", 28f, FontStyle.Bold);
            var width = Theme.TextWidth(g, big, font);
            var right = align == StringAlignment.Far ? x : x + (align == StringAlignment.Center ? width / 2 : width);
            Theme.OnBaselineRight(g, big, font, bigColor, right, y - 15);
        }
        else
        {
            var width = PixelFont.Measure(big, 3, 3, bold: true);
            PixelFont.Draw(g, big, AlignedX(x, width, align), y - 36, 3, bigColor, 3, bold: true);
        }
        Fit(g, name, Theme.Font("mono", 13f, FontStyle.Bold), Theme.Text, x, y - 8, room, align);
        Fit(g, line1, Theme.Font("mono", 10.5f), Theme.Label, x, y + 9, room, align);
        Fit(g, line2, Theme.Font("mono", 10.5f), line2Color, x, y + 24, room, align);
    }

    /// <summary>Index of the gauge with the highest usage (the computer counts by its tightest resource).</summary>
    private int MostUsed(DateTimeOffset now, LimitWindow?[] shown)
    {
        var (best, bestValue) = (-1, -1d);
        for (var i = 0; i < _agents.Count; i++)
        {
            var agent = _agents[i];
            if (agent.Quota.Stale || shown[i] is not { Waiting: false } w) continue;
            if (w.UsedPercent > bestValue) (best, bestValue) = (i, w.UsedPercent);
        }
        if (_pcEnabled && _pc is { } pc && (pc.Tightest.Percent >= 85 || best < 0)) return _agents.Count + (_todoEnabled ? 1 : 0);
        return best >= 0 ? best : Cells > 0 ? 0 : -1;
    }

    private static float AlignedX(float x, float width, StringAlignment align) => align switch
    {
        StringAlignment.Far => x - width, StringAlignment.Center => x - width / 2, _ => x
    };

    private static void Fit(Graphics g, string text, Font font, Color color, float x, float y, float room, StringAlignment align)
    {
        if (text.Length == 0) return;
        while (text.Length > 3 && g.MeasureString(text, font).Width > room + 6) text = text[..^2] + "…";
        using var brush = new SolidBrush(color);
        g.DrawString(text, font, brush, AlignedX(x, g.MeasureString(text, font).Width, align) + (align == StringAlignment.Far ? 3 : 0), y);
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        var index = IndexAt(e.Location);
        if (index < 0 || index >= _agents.Count) return;
        // The wheel walks the same choices as on the panel cards: Antigravity groups/models, Magnific/Higgsfield.
        // The choice is shared, so the panel and the tray follow; the hover card refreshes with the new reading.
        if (_agents[index].Id == "antigravity") ModelChoice.Step(e.Delta > 0 ? -1 : 1);
        else if (_agents[index].Id == "creative") CreditChoice.Step(e.Delta > 0 ? -1 : 1);
    }

    // ---------------------------------------------------------------- layered window

    private void Push(Bitmap bitmap)
    {
        var screen = GetDC(IntPtr.Zero);
        var memory = CreateCompatibleDC(screen);
        var handle = bitmap.GetHbitmap(Color.FromArgb(0));
        var old = SelectObject(memory, handle);
        try
        {
            var size = new Size(bitmap.Width, bitmap.Height);
            var source = Point.Empty;
            var position = new Point(Left, Top);
            var blend = new BlendFunction { BlendOp = 0, SourceConstantAlpha = 255, AlphaFormat = 1 }; // AC_SRC_OVER, per-pixel alpha
            UpdateLayeredWindow(Handle, screen, ref position, ref size, memory, ref source, 0, ref blend, 2); // ULW_ALPHA
        }
        finally
        {
            SelectObject(memory, old);
            DeleteObject(handle);
            DeleteDC(memory);
            ReleaseDC(IntPtr.Zero, screen);
        }
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct BlendFunction { public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat; }

    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr window);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr window, IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr item);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr item);
    [DllImport("user32.dll")]
    private static extern bool UpdateLayeredWindow(IntPtr window, IntPtr destination, ref Point position, ref Size size, IntPtr source,
        ref Point sourcePoint, int colorKey, ref BlendFunction blend, int flags);

    protected override void Dispose(bool disposing)
    {
        if (disposing) { _leave.Dispose(); _menu?.Dispose(); _flyout.Dispose(); _pcFlyout.Dispose(); }
        base.Dispose(disposing);
    }
}
