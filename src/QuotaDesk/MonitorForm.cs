using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace AIUsageMonitor;

/// <summary>
/// Custom-painted near-square window in the QuotaDesk reference style: pixel title + clock, the pixel office whose
/// window follows the real time of day and weather, and one card per tool (usage %, remaining, time to reset).
/// Click a card to switch between its 5-hour and weekly windows; hover it for every detail.
/// </summary>
internal sealed partial class MonitorForm : Form
{
    private bool HasCreative => _agents.Any(a => a.Id == "creative");
    // The tools' part keeps its width; the computer (when monitored) adds a fifth column on the right.
    private int AgentsWidth => HasCreative ? 1176 : _agents.Count > 2 ? 888 : 600;
    private const int PcWidth = 290, OrgWidth = 290, MacWidth = 290;
    private int LogicalWidth => _grid > 0 ? GridWidth : _side > 0 && _cells ? CellsWidth
        : _side > 0 ? (int)Math.Ceiling(2 * Margin + _side * SideCell + (_side - 1) * CardGap)
        : _columns == 0 ? AgentsWidth + (ShowsTodo ? OrgWidth : 0) + (ShowsPc ? PcWidth : 0) + (ShowsMac ? MacWidth : 0)
        : (int)(2 * Margin + _columns * GridCardNow + (_columns - 1) * CardGap);

    // Side-by-side arrangement: every character's room with its own card to the right of it, in this many columns
    // (0 = off). The room is as tall as the card, a third larger than in the row, so two columns fill a landscape
    // monitor from top to bottom and half of a portrait one from side to side. The card stretches a little to use
    // the width that is left.
    private int _side;
    private float _sideCard = GridCard;
    private const float SideRoomWidth = CardHeight * CreativeVoxelOffice.LogicalWidth / CreativeVoxelOffice.LogicalHeight;
    private const float SideJoin = 8, SideCardMax = 360;
    private float SideCell => SideRoomWidth + SideJoin + _sideCard;
    private int SideRows => (ItemCount + _side - 1) / Math.Max(1, _side);

    /// <summary>The rooms that share a column (a row, when they sit above their cards), as one box each: only rooms and the gaps between them fall inside.</summary>
    private IEnumerable<RectangleF> SideStrips() => Enumerable.Range(0, ItemCount).Select(i => SideSlot(i).Room)
        .GroupBy(room => (int)Math.Round(_cells ? room.Y : room.X)).Select(group => group.Aggregate(RectangleF.Union));

    // Rooms above their cards, slot by slot: the Central's column on the right (two wide and three high), and every
    // arrangement once the cards were reordered or some were hidden, so each character stays with its card.
    private bool _cells;
    // -3: three wide and two high, for a wide window; -4: one column, for one to three cards.
    private int TowerCols => FooterCard <= -4 ? 1 : FooterCard <= -3 ? 3 : 2;
    private float CellWidth => _inFooter && FooterCard > 0 ? FooterCard : CompactHeader ? GridCellMax : GridCard;
    private float CellRoomHeight => CellWidth * CreativeVoxelOffice.LogicalHeight / CreativeVoxelOffice.LogicalWidth;
    private float CellHeight => CellRoomHeight + SideJoin + CardHeight;
    private float CellsContent => _side * CellWidth + (_side - 1) * CardGap;
    // On the panel the title bar must still fit above one or two cards.
    private int CellsWidth => (int)Math.Ceiling(Math.Max(2 * Margin + CellsContent, _inFooter ? 0 : TitleMinWidth));

    private (RectangleF Room, RectangleF Card) SideSlot(int index)
    {
        if (_cells)
        {
            var (tc, tr) = (index % _side, index / _side);
            var inCellRow = Math.Min(_side, ItemCount - tr * _side);
            var width = CellWidth;
            var tx = Margin + (LogicalWidth - 2 * Margin - CellsContent) / 2 + (_side - inCellRow) * (width + CardGap) / 2 + tc * (width + CardGap);
            var ty = TitleHeight + tr * (CellHeight + CardGap);
            return (new RectangleF(tx, ty, width, CellRoomHeight), new RectangleF(tx, ty + CellRoomHeight + SideJoin, width, CardHeight));
        }
        var (column, row) = (index % _side, index / _side);
        var inRow = Math.Min(_side, ItemCount - row * _side);
        var shift = (_side - inRow) * (SideCell + CardGap) / 2;   // a short last row sits in the middle
        var x = Margin + shift + column * (SideCell + CardGap);
        var y = TitleHeight + row * (CardHeight + CardGap);
        return (new RectangleF(x, y, SideRoomWidth, CardHeight), new RectangleF(x + SideRoomWidth + SideJoin, y, _sideCard, CardHeight));
    }

    // Responsive layout. 0 = the classic single row (office strip on top, every card side by side). Otherwise the cards
    // wrap into this many columns and the scene stacks in two pieces: the office, then the studio and the server room.
    // The window picks whichever arrangement shows the panel largest (see FitLayout).
    private int _columns;
    /// <summary>The user sized or snapped the window: it keeps that size and place, and no longer hides on a click outside.</summary>
    private bool _freeSize;
    private const float GridCard = 276, CreativeWidth = 288;

    // Which cards are on screen and in which order (CardCatalog). A slot is a place; what sits in it is a tool (its
    // index in _agents), the routine (TodoItem) or the computer (PcItem). Untouched, the slots are the data's own
    // order and every layout below is the same as before.
    private const int TodoItem = -1, PcItem = -2, MacItem = -3;
    private int[] _slots = [];
    private bool _custom;
    private (int Version, object? Agents, bool Todo, bool Pc, bool Mac) _slotsKey = (-1, null, false, false, false);

    private int[] Slots
    {
        get
        {
            var key = (CardCatalog.Version, (object?)_agents, _todoEnabled, _pcEnabled, _macEnabled);
            if (key == _slotsKey) return _slots;
            var all = Enumerable.Range(0, _agents.Count).ToList();
            if (_todoEnabled) all.Add(TodoItem);
            if (_pcEnabled) all.Add(PcItem);
            if (_macEnabled) all.Add(MacItem);
            var shown = all.Where(item => !CardCatalog.IsHidden(ItemId(item))).ToList();
            if (shown.Count == 0) shown = all.ToList();
            if (CardCatalog.OrderSetting is { } order)
                shown = shown.OrderBy(item => order.IndexOf(ItemId(item)) is var at && at >= 0 ? at : order.Count).ToList();   // stable: unknown tools keep their turn
            _slots = [.. shown];
            _custom = !shown.SequenceEqual(all);
            _slotsKey = key;
            return _slots;
        }
    }

    /// <summary>The cards are not the plain default ones in the default order.</summary>
    private bool Custom => Slots is not null && _custom;
    private string ItemId(int item) => item == TodoItem ? "todo" : item == PcItem ? "pc" : item == MacItem ? "mac" : _agents[item].Id;
    private int SlotOf(int item) => Array.IndexOf(Slots, item);
    private bool ShowsTodo => SlotOf(TodoItem) >= 0;
    private bool ShowsPc => SlotOf(PcItem) >= 0;
    private bool ShowsMac => SlotOf(MacItem) >= 0;
    private IEnumerable<int> VisibleAgents() => Slots.Where(item => item >= 0);

    // Positions in the default order (the stacked arrangement, used only then).
    private int OrgIndex => _agents.Count;
    private int PcIndex => _agents.Count + (_todoEnabled ? 1 : 0);
    private int MacIndex => _agents.Count + (_todoEnabled ? 1 : 0) + (_pcEnabled ? 1 : 0);
    private int ItemCount => Slots.Length;

    /// <summary>
    /// The stacked arrangement, in two sections, each a strip of scene with its own cards right under it:
    /// the office with the coding tools, then the studio, the organizer's corner and the server room with theirs.
    /// So every card sits below the character it belongs to, and six cards make two even rows of three.
    /// </summary>
    private sealed record GridPlan(RectangleF OfficeBox, RectangleF Office, float OfficeScale, RectangleF SideBox, RectangleF Side, float SideScale,
        RectangleF[] Cards, float Total);

    private GridPlan? _plan;
    private string _planKey = "";

    private GridPlan Plan()
    {
        var grid = GridCardNow;
        var wide = grid > GridCard;     // the Central's footer: the rooms fill the columns instead of stopping at their own size
        var key = $"{_columns}|{grid}|{string.Join(',', _agents.Select(a => a.Id))}|{_todoEnabled}|{_pcEnabled}|{_macEnabled}";
        if (_plan is not null && key == _planKey) return _plan;
        var columns = Math.Max(1, _columns);
        var inner = 2 * 0 + columns * grid + (columns - 1) * CardGap;
        var cards = new RectangleF[ItemCount];
        var first = new List<int>();
        var second = new List<int>();
        for (var i = 0; i < _agents.Count; i++) (_agents[i].Id == "creative" ? second : first).Add(i);
        if (_todoEnabled) second.Add(OrgIndex);
        if (_pcEnabled) second.Add(PcIndex);
        if (_macEnabled) second.Add(MacIndex);

        float Rows(List<int> items, float top)
        {
            for (var n = 0; n < items.Count; n++)
            {
                var row = n / columns;
                var inRow = Math.Min(columns, items.Count - row * columns);
                var shift = (columns - inRow) * (grid + CardGap) / 2; // a short last row sits in the middle
                cards[items[n]] = new RectangleF(Margin + shift + n % columns * (grid + CardGap), top + row * (CardHeight + CardGap), grid, CardHeight);
            }
            var rows = (items.Count + columns - 1) / columns;
            return top + rows * CardHeight + Math.Max(0, rows - 1) * CardGap;
        }

        float y = TitleHeight;
        var officeScale = wide ? inner / VoxelOffice.LogicalW : Math.Min(1f, inner / VoxelOffice.LogicalW);
        var officeBox = new RectangleF(Margin, y, inner, VoxelOffice.LogicalH * officeScale + 6);
        var office = new RectangleF(Margin + (inner - VoxelOffice.LogicalW * officeScale) / 2, y + 3, VoxelOffice.LogicalW * officeScale, VoxelOffice.LogicalH * officeScale);
        y = officeBox.Bottom + 14;
        if (first.Count > 0) y = Rows(first, y) + 14;

        var native = (HasCreative ? CreativeWidth : 0) + (_todoEnabled ? OrgWidth : 0) + (_pcEnabled ? PcWidth : 0) + (_macEnabled ? MacWidth : 0);
        var (sideBox, side, sideScale) = (RectangleF.Empty, RectangleF.Empty, 0f);
        if (native > 0)
        {
            sideScale = wide ? inner / native : Math.Min(1f, inner / native);
            sideBox = new RectangleF(Margin, y, inner, VoxelOffice.LogicalH * sideScale + 6);
            side = new RectangleF(Margin + (inner - native * sideScale) / 2, y + 3, native * sideScale, VoxelOffice.LogicalH * sideScale);
            y = Rows(second, sideBox.Bottom + 14) + 14;
        }
        _planKey = key;
        return _plan = new GridPlan(officeBox, office, officeScale, sideBox, side, sideScale, cards, y + 2);
    }

    /// <summary>The scene's boxes: one strip in the classic row, two (office; studio + organizer + server room) when stacked.</summary>
    private IEnumerable<RectangleF> SceneBoxes()
    {
        if (_grid > 0) yield break;   // only the cards: no rooms
        if (_side > 0)
        {
            for (var i = 0; i < ItemCount; i++) yield return SideSlot(i).Room;
            yield break;
        }
        if (_columns == 0) { yield return SceneRect; yield break; }
        var plan = Plan();
        yield return plan.OfficeBox;
        if (!plan.SideBox.IsEmpty) yield return plan.SideBox;
    }

    private RectangleF SidePart(float before, float width)
    {
        if (_columns == 0) return new RectangleF(AgentsWidth - Margin + before, SceneRect.Y, width, SceneRect.Height);
        var plan = Plan();
        return new RectangleF(plan.Side.X + ((HasCreative ? CreativeWidth : 0) + before) * plan.SideScale, plan.Side.Y, width * plan.SideScale, plan.Side.Height);
    }

    private RectangleF OrgSceneRect => !ShowsTodo || _grid > 0 ? RectangleF.Empty : _side > 0 ? SideSlot(SlotOf(TodoItem)).Room : SidePart(0, OrgWidth);
    private RectangleF PcSceneRect => !ShowsPc || _grid > 0 ? RectangleF.Empty : _side > 0 ? SideSlot(SlotOf(PcItem)).Room : SidePart(ShowsTodo ? OrgWidth : 0, PcWidth);
    private RectangleF MacSceneRect => !ShowsMac || _grid > 0 ? RectangleF.Empty : _side > 0 ? SideSlot(SlotOf(MacItem)).Room
        : SidePart((ShowsTodo ? OrgWidth : 0) + (ShowsPc ? PcWidth : 0), MacWidth);

    // Every room is its own block now (see CutBlocks); one logical pixel of overlap only hides the rounding seam.
    private float OrgOverlap => 1;

    /// <summary>Gap between two rooms of the scene, in logical pixels at scale 1.</summary>
    private const float BlockGap = 10f;

    /// <summary>
    /// Each character has a room of their own: the strip inside <paramref name="box"/> is divided at every
    /// <paramref name="cuts"/> x into separate blocks with a gap between them. Every room is then drawn whole inside
    /// its block (a few percent narrower), so nothing of the art is hidden by the gaps.
    /// </summary>
    /// <summary>
    /// With the quota gone, "no ritmo" in green would contradict it. whatever the pace, a quota
    /// at 100% reads ESGOTADO (it read "ACIMA +18" when the use had run ahead); the pace only shows while some is left.
    /// </summary>
    private static bool Spent(LimitWindow? w, double delta) => w is { UsedUp: true, Waiting: false, Unavailable: false };
    private static string PaceText(LimitWindow? w, double delta) => Spent(w, delta) ? "ESGOTADO" : Theme.PaceLabel(delta);
    private static Color PaceTint(LimitWindow? w, double delta) => Spent(w, delta) ? Theme.Red : Theme.PaceColor(delta);

    /// <summary>
    /// The scenes over the cards take the cards' own edges where there is one scene for each column of cards. Columns are read by position, so the cards' order does not matter.
    /// </summary>
    private List<RectangleF> Align(List<RectangleF> blocks)
    {
        var cards = Enumerable.Range(0, _agents.Count).Select(CardRect).ToList();
        if (ShowsTodo) cards.Add(OrgCardRect);
        if (ShowsPc) cards.Add(PcCardRect);
        if (ShowsMac) cards.Add(MacCardRect);
        var columns = cards.Where(c => !c.IsEmpty).DistinctBy(c => (int)Math.Round(c.X)).OrderBy(c => c.X).ToList();
        if (columns.Count != blocks.Count) return blocks;
        for (var i = 0; i < blocks.Count; i++)
            if (Math.Abs(columns[i].X - blocks[i].X) > 16 || Math.Abs(columns[i].Right - blocks[i].Right) > 16) return blocks;
        return [.. blocks.Select((b, i) => new RectangleF(columns[i].X, b.Y, columns[i].Width, b.Height))];
    }

    private static List<RectangleF> Blocks(RectangleF box, RectangleF content, IEnumerable<float> cuts, float gap)
    {
        var edges = cuts.Where(c => c > content.Left + 20 && c < content.Right - 20).OrderBy(c => c).ToList();
        var blocks = new List<RectangleF>();
        var left = Math.Max(box.Left, content.Left);
        for (var i = 0; i <= edges.Count; i++)
        {
            var right = i < edges.Count ? edges[i] : Math.Min(box.Right, content.Right);
            blocks.Add(RectangleF.FromLTRB(left + (i > 0 ? gap / 2 : 0), box.Top, right - (i < edges.Count ? gap / 2 : 0), box.Bottom));
            left = right;
        }
        return blocks;
    }

    /// <summary>Paints the panel background outside the blocks (gaps and rounded corners) and each block's outline.</summary>
    private void CutBlocks(Graphics g, RectangleF box, List<RectangleF> blocks)
    {
        var state = g.Save();
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var region = new Region(RectangleF.Inflate(box, 2, 2));
        var paths = new List<GraphicsPath>();
        foreach (var block in blocks)
        {
            var path = Theme.Rounded(block, 9);
            region.Exclude(path);
            paths.Add(path);
        }
        using (var background = new SolidBrush(Bg)) g.FillRegion(background, region);
        using (var pen = new Pen(Line, 2f))
            foreach (var path in paths) { g.DrawPath(pen, path); path.Dispose(); }
        g.Restore(state);
    }

    // The routine: sixth station of the office (see OrgVoxelOffice) and its card.
    private bool _todoEnabled;
    private TodoView _todo = TodoView.Empty;
    private RectangleF OrgCardRect => !ShowsTodo ? RectangleF.Empty : _grid > 0 ? GridSlot(SlotOf(TodoItem)) : _side > 0 ? SideSlot(SlotOf(TodoItem)).Card : _columns > 0 ? Plan().Cards[OrgIndex]
        : new RectangleF(AgentsWidth - Margin + CardGap, CardTop, OrgWidth - CardGap, CardHeight);
    private string? _hoverTask;

    /// <summary>A task row on the card was clicked: check it.</summary>
    public event Action<string>? TodoToggleRequested;
    public event Action? TodoOpenRequested;

    /// <summary>The focus timer moved: the routine card shows the time left.</summary>
    public void InvalidateTodoCard()
    {
        _sceneRevision++;
        if (ShowsTodo && Visible) Invalidate(Scale(OrgCardRect));
    }

    public void ShowTodo(bool enabled, TodoView view)
    {
        _sceneRevision++;
        var resize = enabled != _todoEnabled;
        (_todoEnabled, _todo) = (enabled, view);
        CardCatalog.SetAvailable(enabled, CardCatalog.PcOn);
        if (resize) { _voxel.ReleaseBuffers(); ApplySize(); Invalidate(); return; }
        if (!Visible || !ShowsTodo) return;
        Invalidate(Scale(OrgCardRect));
        Invalidate(Scale(OrgSceneRect));
    }

    private bool _pcEnabled;
    private PcSnapshot? _pc;
    private IReadOnlyList<PcSample> _pcHistory = [];
    private PcLimits _pcLimits = new(85, 97, 90, 50);
    private RectangleF PcCardRect => !ShowsPc ? RectangleF.Empty : _grid > 0 ? GridSlot(SlotOf(PcItem)) : _side > 0 ? SideSlot(SlotOf(PcItem)).Card : _columns > 0 ? Plan().Cards[PcIndex]
        : new RectangleF(AgentsWidth - Margin + CardGap + (ShowsTodo ? OrgWidth : 0), CardTop, PcWidth - CardGap, CardHeight);
    private bool PcAnimated => ShowsPc && _pc is { } pc && (pc.Task is not null || pc.Verdict is PcVerdict.Rendering or PcVerdict.Limit)
        || MacAnimated;

    // the Mac, read over SSH by MacMonitor; its card closes the row, right of the computer's.
    private bool _macEnabled;
    private MacState _mac = MacState.Unknown;
    private RectangleF MacCardRect => !ShowsMac ? RectangleF.Empty : _grid > 0 ? GridSlot(SlotOf(MacItem)) : _side > 0 ? SideSlot(SlotOf(MacItem)).Card : _columns > 0 ? Plan().Cards[MacIndex]
        : new RectangleF(AgentsWidth - Margin + CardGap + (ShowsTodo ? OrgWidth : 0) + (ShowsPc ? PcWidth : 0), CardTop, MacWidth - CardGap, CardHeight);
    private bool MacAnimated => ShowsMac && _mac.Pc is { } m && (m.Task is not null || m.Verdict is PcVerdict.Rendering or PcVerdict.Limit);
    private string? MacHotButton => _hover is { } h && h.StartsWith("mac:", StringComparison.Ordinal) ? h[4..] : null;
    private void PaintMacCard(Graphics g, bool rest = false) =>
        PcPaint.MacCard(g, MacCardRect, _mac, !rest && _hover is { } h && (h == "mac" || h.StartsWith("mac:", StringComparison.Ordinal) || h == "macinfo"), _frame,
            rest ? null : MacHotButton, !rest && _hover == "macinfo", limits: _pcLimits);

    /// <summary>A shortcut of the Mac's card was used ("tela", "terminal", "arquivos", "t3").</summary>
    public event Action<string>? MacActionRequested;
    public event Action<string>? PcActionRequested;

    /// <summary>New reading of the Mac (or the card switched on/off).</summary>
    public void ShowMac(bool enabled, MacState mac)
    {
        _sceneRevision++;
        var resize = enabled != _macEnabled;
        (_macEnabled, _mac) = (enabled, mac);
        CardCatalog.SetMac(enabled);
        if (resize) { _voxel.ReleaseBuffers(); ApplySize(); Invalidate(); return; }
        if (!Visible || !ShowsMac) return;
        Invalidate(Scale(MacCardRect));
        if (!_animation.Enabled) Invalidate(Scale(MacSceneRect));
    }

    public event Action? PcDetailsRequested;
    /// <summary>Title-bar cleanup buttons: sweep (Claude sorts unused material into the review folder) and empty.</summary>
    public event Action? SweepRequested;
    public event Action? CentralRequested;
    public event Action? EmptyTrashRequested;

    /// <summary>Name on the PC card (the computer's model).</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public string PcName { get; set; } = "PC";

    /// <summary>New reading of the computer (or the feature turned on/off in the settings).</summary>
    public void ShowPc(bool enabled, PcSnapshot? pc, IReadOnlyList<PcSample> history, PcLimits limits)
    {
        _sceneRevision++;
        var resize = enabled != _pcEnabled;
        (_pcEnabled, _pc, _pcHistory, _pcLimits) = (enabled, pc, history, limits);
        CardCatalog.SetAvailable(CardCatalog.TodoOn, enabled);
        if (resize) { _voxel.ReleaseBuffers(); ApplySize(); Invalidate(); return; }
        if (!Visible || !ShowsPc) return;
        Invalidate(Scale(PcCardRect));
        if (!_animation.Enabled) Invalidate(Scale(PcSceneRect));
    }
    private new const int Margin = 16;
    private const int TitleHeight = 90;
    // Three tools get the voxel office (taller, so the characters stay recognizable); otherwise the pixel-art one.
    private bool Voxel => VoxelOffice.Supports(_agents);
    private float SceneHeight => Voxel || HasCreative ? VoxelOffice.LogicalH + 6 : PixelOffice.H * PixelOffice.Zoom + 6;
    private const int CardGap = 14;
    private const int CardHeight = 296;
    private float CardTop => TitleHeight + SceneHeight + 14;
    // Always one row: with four tools each card is ~275 wide, the width the three-card layout already had.
    private int TotalHeight => _grid > 0 ? GridHeight : _side > 0 && _cells ? (int)Math.Ceiling(TitleHeight + SideRows * CellHeight + (SideRows - 1) * CardGap + 16)
        : _side > 0 ? TitleHeight + SideRows * CardHeight + (SideRows - 1) * CardGap + 16
        : _columns == 0 ? (int)CardTop + CardHeight + 16 : (int)Math.Ceiling(Plan().Total);

    /// <summary>Modern text is the Windows face at fractional sizes: grid fitting drops spaces ("LEITURADO"), plain anti-aliasing keeps them.</summary>
    private static TextRenderingHint TextHint => Theme.Modern ? TextRenderingHint.AntiAlias : TextRenderingHint.ClearTypeGridFit;
    private static Color Bg => Theme.Modern ? Theme.ModernBg : Color.FromArgb(5, 10, 16);
    private static Color Line => Theme.Modern ? Theme.ModernEdge : Color.FromArgb(38, 46, 68);

    private readonly PixelOffice _office = new();
    private readonly VoxelOffice _voxel = new();
    private readonly System.Windows.Forms.Timer _animation = new() { Interval = 125 };
    private readonly ToolTip _tips = new() { InitialDelay = 350, AutoPopDelay = 30000, ReshowDelay = 100 };
    private readonly Dictionary<string, WindowKind> _view = [];
    private IReadOnlyList<AgentStatus> _agents = [];
    private int _frame;
    private const float PanelScale = 0.80f;
    private float _scale = PanelScale;
    private string? _hover;
    private string? _lastTip;
    private bool _userMoved;
    private Icon? _windowIcon;
    private SkyState? _sky;
    private DateTime _skyAt;

    public event Action? RefreshRequested;
    public event Action? CreditsSettingsRequested;
    public event Action? SettingsRequested;
    public event Action? HistoryRequested;
    public bool Pinned => TopMost;

    /// <summary>Settings → Geral: a click elsewhere hides the panel (never in full screen or when pinned on top).</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool CloseOnClickOutside { get; set; } = true;

    // Full screen fills the monitor the panel is on; the drawing is scaled to fit and centred (_offset, device pixels).
    private bool _fullscreen;
    private PointF _offset;
    private Rectangle _restoreBounds;
    private Screen? _fullscreenScreen;

    private PointF ToLogical(Point client) => new((client.X - _offset.X) / _scale, (client.Y - _offset.Y) / _scale);

    public void ToggleFullscreen()
    {
        if (_fullscreen) { ExitFullscreen(); return; }
        if (WindowState == FormWindowState.Maximized) { _applying = true; try { WindowState = FormWindowState.Normal; } finally { _applying = false; } }
        _restoreBounds = Bounds;
        _fullscreenScreen = Screen.FromControl(this);
        _fullscreen = true;
        _voxel.ReleaseBuffers(); // the scene is rebuilt at the new size
        ApplySize();
        Invalidate();
    }

    private void ExitFullscreen()
    {
        if (!_fullscreen) return;
        _fullscreen = false;
        _offset = PointF.Empty;
        _voxel.ReleaseBuffers();
        if (_freeSize)
        {
            // A window the user sized goes back to exactly that size and place.
            _applying = true;
            try { Bounds = _restoreBounds; } finally { _applying = false; }
            ApplySize();
        }
        else
        {
            ApplySize();
            SetBounds(_restoreBounds.X, _restoreBounds.Y, Width, Height, BoundsSpecified.Location); // back where it was before full screen
        }
        Invalidate();
    }

    private bool _refreshing;
    private string _refreshTip = "Atualizar todas as cotas agora (F5)";
    private readonly System.Windows.Forms.Timer _spin = new() { Interval = 40 };

    /// <summary>Spins the refresh button while quotas are read; when done, its tooltip tells what each tool returned.</summary>
    internal string RefreshTip => _refreshTip;

    public void SetRefreshing(bool on, string? result = null)
    {
        _refreshing = on;
        if (result is not null) _refreshTip = result;
        if (on) _spin.Start(); else _spin.Stop();
        Invalidate(Scale(RefreshRect));
        if (_hover == "refresh") { _lastTip = null; UpdateTip("refresh"); }
    }

    /// <summary>Supplies the sky for a given local time (set by the tray context; previews pass a fixed one).</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public Func<DateTime, SkyState>? SkyProvider { get; set; }

    // Static events: kept to be removed in Dispose (previews and tests create and close many panels).
    private readonly Action _soundChanged, _castChanged, _cardsChanged;

    /// <summary>Cards reordered, hidden or shown: the arrangement is computed again, live.</summary>
    private void ApplyCards()
    {
        if (IsDisposed) return;
        SuppressGesture();   // the cards changed under the pointer
        _sceneRevision++;
        _plan = null;
        _hover = null;
        _info?.Hide();
        _keyNavId = null;
        _voxel.ReleaseBuffers();
        ApplySize();
        Invalidate();
        UpdateAnimation();
    }

    public MonitorForm()
    {
        // Volume or mute changed anywhere (the slider under the button, Settings): the speaker icon follows.
        _soundChanged = () => { _sceneRevision++; if (IsHandleCreated && !IsDisposed) Invalidate(Scale(ButtonBox)); };
        _castChanged = () => { _sceneRevision++; if (IsHandleCreated && !IsDisposed) Invalidate(); };
        PanelSound.Changed += _soundChanged;
        Cast.Changed += _castChanged;
        _cardsChanged = ApplyCards;
        CardCatalog.Changed += _cardsChanged;
        Text = "QuotaDesk";
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        BackColor = Bg;
        AutoScaleMode = AutoScaleMode.None;
        KeyPreview = true;
        MinimumSize = BaseMinimum;
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        _windowIcon = TrayIconRenderer.CreateIcon(32, TrayIconRenderer.Logo);
        Icon = _windowIcon;
        _animation.Tick += (_, _) =>
        {
            _frame++;
            // Stacked, the two scene strips have cards between them: each is painted on its own, so a frame never
            // drags the cards in between into the repaint.
            if (_side > 0)
            {
                // Rooms beside their cards: a paint is clipped to the bounding box of what was invalidated, and a box
                // around all the rooms holds every card too. So each column of rooms (nothing but rooms in it) is
                // painted on its own, and then each pulsing pill and the computer's card on theirs.
                foreach (var strip in SideStrips()) { Invalidate(Scale(strip)); Update(); }
                for (var i = 0; i < _agents.Count; i++)
                    if (_agents[i].State == ActivityState.Working && SlotOf(i) >= 0) { InvalidateStatus(i); Update(); }
                if (PcAnimated && _frame % 2 == 0) { Invalidate(Scale(PcCardRect)); Update(); }
                if (MacAnimated && _frame % 2 == 0) { Invalidate(Scale(MacCardRect)); Update(); }
                return;
            }
            foreach (var box in SceneBoxes())
            {
                Invalidate(Scale(box));
                if (_columns > 0) Update();
            }
            for (var i = 0; i < _agents.Count; i++)
                if (_agents[i].State == ActivityState.Working) InvalidateStatus(i);
            if (PcAnimated && _frame % 2 == 0) Invalidate(Scale(PcCardRect)); // film strip and pulse: half the frame rate is plenty
            if (MacAnimated && _frame % 2 == 0) Invalidate(Scale(MacCardRect));
        };
        _spin.Tick += (_, _) => Invalidate(Scale(RefreshRect));
        _dragScroll.Tick += (_, _) => ScrollDrag(PointToClient(Cursor.Position));
        Activated += (_, _) => _activated = true;
        _focusRetry.Tick += (_, _) => { _focusRetry.Stop(); if (Visible && !_activated && !TopMost) TakeForeground(); };
        VisibleChanged += (_, _) => UpdateAnimation();
        // Hiding (×, Esc, minimize to tray) leaves full screen: the next open is the normal panel again.
        VisibleChanged += (_, _) => { if (!Visible) { ExitFullscreen(); _userCanSize = false; _info?.Hide(); _keyNavId = null; } };
        _idleRelease.Tick += (_, _) => ReleaseIdleMemory();
        // Behave like a tray flyout; the explicit "Sempre visível" option keeps it pinned.
        // A focus change right after opening (the click that opened it, a refused activation) must not close it again.
        // Within that moment it takes the focus back instead, so a later click outside still closes it.
        Deactivate += (_, _) =>
        {
            if (KeyboardInfo is not null) { ClearKeyNav(); _info?.Hide(); }
            if (TopMost || _fullscreen || _freeSize || !CloseOnClickOutside) return;
            if (DateTime.Now - _shownAt > TimeSpan.FromMilliseconds(700))
            {
                // Looked at a moment later, when Windows has already put the new window in front: one of QuotaDesk's
                // own (the sweep question, the empty-bins window, the settings) leaves the panel where it is, so
                // closing that window lands back on the panel instead of on an empty desktop.
                BeginInvoke(() => { if (Visible && ActiveForm != this && !ForegroundIsOurs()) Hide(); });
                return;
            }
            BeginInvoke(() => { if (Visible && ActiveForm != this) TakeForeground(); });
        };
        Resize += (_, _) => UpdateAnimation();
        KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Escape) { if (_dragging) AbortDrag(); else Hide(); }
            if (e.KeyCode == Keys.F5) RefreshRequested?.Invoke();
            if (e.KeyCode == Keys.F11) ToggleFullscreen();
            // Space on the part with the keyboard ring does what a click does (Enter goes through ProcessDialogKey).
            if (e.KeyCode == Keys.Space && e.Modifiers == Keys.None && PressKeyNav()) e.Handled = e.SuppressKeyPress = true;
        };
        ApplySize();
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ClassStyle |= 0x20000; // CS_DROPSHADOW
            // A sizing frame without its drawn border (WM_NCCALCSIZE below): the edges resize, Windows snaps the
            // window to halves and quarters, and a double click on the title maximizes it.
            cp.Style |= 0x00040000 | 0x00010000 | 0x00020000; // WS_THICKFRAME | WS_MAXIMIZEBOX | WS_MINIMIZEBOX
            return cp;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        var round = 2; // DWMWCP_ROUND (Windows 11); ignored on Windows 10
        _ = DwmSetWindowAttribute(Handle, 33, ref round, sizeof(int));
        _scale = DeviceDpi / 96f * PanelScale;
        ApplySize();
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        _scale = e.DeviceDpiNew / 96f * PanelScale;
        ApplySize();
    }

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    [DllImport("user32.dll", EntryPoint = "GetWindowThreadProcessId")] private static extern uint WindowProcess(IntPtr window, out uint processId);

    /// <summary>Is the window in front one of this program's (a dialog, a message box, another QuotaDesk window)?</summary>
    private static bool ForegroundIsOurs()
    {
        var front = GetForegroundWindow();
        if (front == IntPtr.Zero) return false;
        WindowProcess(front, out var process);
        return process == (uint)Environment.ProcessId;
    }

    public void ShowData(IReadOnlyList<AgentStatus> agents)
    {
        _agents = agents;
        _sky = null; // recompute the sky with the new minute/weather
        _sceneRevision++;
        ApplySize();
        UpdateAnimation();
        if ((KeyboardInfo ?? _hover) is { } hover && (hover.StartsWith("card", StringComparison.Ordinal) || hover == "scene" || hover.Contains("info", StringComparison.Ordinal)))
        { _lastTip = null; _info?.Forget(); UpdateTip(hover); }
        Invalidate();
    }

    /// <summary>Previews only: the next paint asks the SkyProvider again instead of reusing the last 30 s reading.</summary>
    internal void ResetSky() { _sky = null; _sceneRevision++; }

    private SkyState CurrentSky()
    {
        var now = DateTime.Now;
        if (_sky is null || (now - _skyAt).TotalSeconds >= 30)
        {
            _sky = SkyProvider?.Invoke(now) ?? SkyService.Compute(now, new AppSettings(), null);
            _skyAt = now;
        }
        return _sky;
    }

    private DateTime _shownAt;

    /// <summary>Shows the window near the notification area unless the user moved it.</summary>
    public void ShowNearTray() => ShowPanel(centered: false);

    /// <summary>Opened from the side dock: in the middle of the screen.</summary>
    public void ShowCentered() => ShowPanel(centered: true);

    private void ShowPanel(bool centered)
    {
        _shownAt = DateTime.Now;
        _userCanSize = false;
        Show();
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        ApplySize(); // the automatic panel takes its natural size again; a sized one refits its layout
        _userCanSize = true;
        if (_freeSize || WindowState == FormWindowState.Maximized) KeepOnScreen(); // stays where the user put it
        else if (centered)
        {
            var area = Screen.FromPoint(Cursor.Position).WorkingArea;
            SetBounds(area.Left + (area.Width - Width) / 2, area.Top + (area.Height - Height) / 2, Width, Height, BoundsSpecified.Location);
        }
        else
        {
            // Dragged to a monitor that is no longer there: back beside the tray instead of off every screen.
            if (_userMoved && OffScreen(Bounds)) _userMoved = false;
            PlaceNearTray();
        }
        // Bring to front even when the request came from the tray, the no-activate dock or a second launch
        // (focus-steal rules): borrow the foreground thread's input for the switch.
        var pinned = TopMost;
        TopMost = true;
        BringToFront();
        _activated = false;
        TakeForeground();
        if (!pinned) TopMost = false;
        _shownAt = DateTime.Now;
        // If Windows refused the focus, no Deactivate would ever come and a click outside could not close it: retry once.
        _focusRetry.Stop();
        _focusRetry.Start();
    }

    private bool _activated;
    private readonly System.Windows.Forms.Timer _focusRetry = new() { Interval = 350 };

    private void TakeForeground() => BringToForeground(this);

    /// <summary>Really in front, even when Windows would only flash the taskbar button (the Central uses it too).</summary>
    internal static void BringToForeground(Form form)
    {
        var foreground = GetForegroundWindow();
        var foreignThread = GetWindowThreadProcessId(foreground, IntPtr.Zero);
        var ownThread = GetCurrentThreadId();
        var attached = foreignThread != 0 && foreignThread != ownThread && AttachThreadInput(ownThread, foreignThread, true);
        SetForegroundWindow(form.Handle);
        form.Activate();
        if (attached) AttachThreadInput(ownThread, foreignThread, false);
    }

    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern void NotifyWinEvent(uint eventId, IntPtr hwnd, int objectId, int childId);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, IntPtr processId);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] private static extern bool AttachThreadInput(uint attach, uint attachTo, bool on);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool IsZoomed(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern int GetSystemMetricsForDpi(int index, uint dpi);
    [StructLayout(LayoutKind.Sequential)] private struct NativeRect { public int Left, Top, Right, Bottom; }

    /// <summary>True when almost nothing of a window in that place would be seen on the monitors connected now.</summary>
    internal static bool OffScreen(Rectangle bounds) => !Screen.AllScreens.Any(s => s.WorkingArea.IntersectsWith(Rectangle.Inflate(bounds, -40, -40)));

    private void PlaceNearTray()
    {
        if (_userMoved) return;
        // The notification area lives on the primary screen's taskbar.
        var area = (Screen.PrimaryScreen ?? Screen.FromControl(this)).WorkingArea;
        SetBounds(area.Right - Width - 12, Math.Max(area.Top + 12, area.Bottom - Height - 12), Width, Height, BoundsSpecified.Location);
    }

    private void UpdateAnimation()
    {
        var run = Visible && WindowState != FormWindowState.Minimized && _agents.Count > 0;
        // Slower frame rate when nobody is working keeps the idle cost negligible.
        _animation.Interval = _agents.Any(a => a.State == ActivityState.Working) ? 125 : 200;
        PanelSound.SetVisible(run);   // music and effects only while the panel is on screen
        // Without rooms (Moderno, only the cards) the frames only serve a working agent's pill and the PC's render
        // strip: with neither, the timer rests instead of waking the panel five times a second.
        var tick = run && (!CardsLayout || _agents.Any(a => a.State == ActivityState.Working) || PcAnimated);
        if (tick && !_animation.Enabled) _animation.Start();
        else if (!tick && _animation.Enabled) _animation.Stop();
        // Hidden for a while: drop the decoded art and hand the memory back. The app lives in the tray most of
        // the day; reopening rebuilds the buffers in one paint.
        // Once released, it stays released until the panel is shown again: restarting the timer on every data update
        // (every 5 s) made it collect and trim every two minutes all day, and the memory came straight back.
        if (run) { _idleRelease.Stop(); _released = false; }
        else if (!_idleRelease.Enabled && !_released) _idleRelease.Start();
    }

    private bool _released;

    private readonly System.Windows.Forms.Timer _idleRelease = new() { Interval = 120_000 };

    /// <summary>
    /// True while another window draws this panel's rooms and cards. The panel is
    /// hidden then, but its art is in use: releasing it made the footer decode everything again and forced a blocking
    /// collection on the window's thread in the middle of a conversation.
    /// </summary>
    public Func<bool>? SceneBorrowed;

    private void ReleaseIdleMemory()
    {
        _idleRelease.Stop();
        if (Visible) return;
        // Not now; the next data update (every few seconds) arms the timer again, so it happens once the footer is gone.
        if (SceneBorrowed?.Invoke() == true) return;
        _released = true;
        _voxel.ReleaseBuffers();
        CreativeVoxelOffice.Release();
        OrgVoxelOffice.Release();
        RoomCats.Release();
        if (!PanelSound.Wanted) PanelSound.Close();   // another QuotaDesk window may still be open, with the music on
        PcPaint.ReleaseScene();
        // (AUD-P1-02): never block the UI STA thread with synchronous GC.Collect / WaitForPendingFinalizers / SetProcessWorkingSetSize.
        _ = Task.Run(() => GC.Collect(2, GCCollectionMode.Optimized, blocking: false));
    }

    private bool _applying, _dpiChanging, _inSizeMove, _userCanSize;
    private Size _autoSize;

    /// <summary>Raised when the user moved, sized or snapped the window (or went back to the automatic size).</summary>
    public event Action? FreeBoundsChanged;
    public bool FreeSize => _freeSize;

    private static Screen? Connected(Screen screen) => Screen.AllScreens.FirstOrDefault(s => s.DeviceName == screen.DeviceName);

    private bool _leavingLostScreen;

    /// <summary>The monitor of the full screen was disconnected: once, after the resize in course, the panel leaves full screen.</summary>
    private void LeaveLostScreen()
    {
        if (_leavingLostScreen || !IsHandleCreated) return;
        _leavingLostScreen = true;
        try
        {
            BeginInvoke(() =>
            {
                _leavingLostScreen = false;
                if (IsDisposed || !_fullscreen || _fullscreenScreen is not { } screen || Connected(screen) is not null) return;
                ExitFullscreen();
                if (_freeSize) KeepOnScreen();
                else if (OffScreen(Bounds)) { _userMoved = false; PlaceNearTray(); }
            });
        }
        catch (InvalidOperationException) { _leavingLostScreen = false; }
    }

    private void ApplySize()
    {
        if (_fullscreen && _fullscreenScreen is { } chosen)
        {
            // Read again by name: a resolution change gives the monitor new bounds, and an unplugged one is gone.
            if (Connected(chosen) is not { } monitor) { LeaveLostScreen(); return; }
            var b = monitor.Bounds;
            _applying = true;
            try { if (Bounds != b) Bounds = b; } finally { _applying = false; }
            FitLayout(b.Size);
            return;
        }
        if (_freeSize) { FitLayout(ClientSize); KeepReadableMinimum(); return; }
        // (revisão): the readable minimum belongs to a window the user sized; back to the compact panel the old
        // floor returns, or Windows would stretch the natural size (an empty strip, and the next resize turned it "free").
        if (MinimumSize != BaseMinimum) MinimumSize = BaseMinimum;
        var area = (_userMoved ? Screen.FromControl(this) : Screen.PrimaryScreen ?? Screen.FromControl(this)).WorkingArea;
        Size size;
        if (UseColumns)
            size = FitColumns(new Size(Math.Max(1, area.Width - 24), Math.Max(1, area.Height - 24)), tray: true);
        else
        {
            // The classic tray row. A reordered room stays directly above its own card.
            _cells = !CardsLayout && Custom && ItemCount > 0;
            (_columns, _side, _grid) = (0, _cells ? ItemCount : 0, CardsLayout ? ItemCount : 0);
            _gridCellWide = 0;
            _offset = PointF.Empty;
            _scroll = _scrollMax = 0;
            _scale = Math.Min(DeviceDpi / 96f * PanelScale,
                Math.Min((area.Width - 24f) / LogicalWidth, (area.Height - 24f) / TotalHeight));
            size = new Size((int)Math.Ceiling(LogicalWidth * _scale), (int)Math.Ceiling(TotalHeight * _scale));
        }
        _autoSize = size;
        if (Size != size)
        {
            // The window has no drawn frame, so window size and client size are the same thing.
            _applying = true;
            try
            {
                Size = size;
                if (UseColumns && _userMoved)
                    Location = new Point(Math.Clamp(Left, area.Left, Math.Max(area.Left, area.Right - Width)),
                        Math.Clamp(Top, area.Top, Math.Max(area.Top, area.Bottom - Height)));
            }
            finally { _applying = false; }
            if (Visible) PlaceNearTray();
        }
    }

    /// <summary>
    /// Picks the arrangement that shows the panel best in <paramref name="size"/>: the single row, the cards in three or
    /// two columns with the scene stacked, or every room beside its card in one to three columns. What counts is how
    /// large things end up on screen, the rooms included (they are a third larger beside the cards): a landscape
    /// monitor and half of a portrait one get two columns of room + card, a whole portrait monitor the three stacked
    /// columns, a wide strip the row. The drawing is then scaled to fit and centred.
    /// </summary>
    // (PAINEL-01): a narrow or short window no longer shrinks the panel into an unreadable miniature. Below
    // ReadableFloor the arrangement that fits the width at a readable size is kept and the rest scrolls vertically
    // (wheel); the minimum window width follows the narrowest arrangement at that size.
    private float ReadableFloor => 0.75f * DeviceDpi / 96f;
    private static readonly Size BaseMinimum = new(380, 320);
    private float _scroll, _scrollMax, _minLogicalWidth;

    /// <summary>Vertical scroll when the content is taller than the window at the readable size; otherwise centred.</summary>
    private float ScrollOrCentre(Size size)
    {
        var content = TotalHeight * _scale;
        _scrollMax = Math.Max(0, content - size.Height);
        _scroll = Math.Clamp(_scroll, 0, _scrollMax);
        return _scrollMax > 0 ? -_scroll : (size.Height - content) / 2;
    }

    private void FitLayout(Size size)
    {
        if (size.Width <= 0 || size.Height <= 0) return;
        if (UseColumns) { FitColumns(size, tray: false); return; }
        var floor = ReadableFloor;
        var natural = Math.Max(floor, DeviceDpi / 96f * PanelScale);
        if (CardsLayout && ItemCount > 0)
        {
            // Only the cards: the grid (one row, three, two or one column) that shows them largest; then the cards widen
            // to the window's width, so no empty bands are left at the sides. Whatever height is left over
            // sits below the grid, and a drag of an edge shrinks the window to it (ShrinkToGrid).
            (_columns, _side, _cells) = (0, 0, false);
            _gridCellWide = 0;
            var (bestGrid, bestFit) = (ItemCount, 0f);
            var (wideGrid, wideFit) = (1, 0f);
            _minLogicalWidth = float.MaxValue;
            foreach (var columns in new[] { ItemCount, 3, 2, 1 }.Distinct().Where(c => c <= ItemCount))
            {
                _grid = columns;
                _minLogicalWidth = Math.Min(_minLogicalWidth, LogicalWidth);
                var fit = Math.Min(size.Width / (float)LogicalWidth, size.Height / (float)TotalHeight);
                if (fit > bestFit * 1.02f) (bestGrid, bestFit) = (columns, fit);
                // Scrolling: the most columns that still fit the width at the readable size.
                if (size.Width / (float)LogicalWidth >= floor && columns > wideGrid) (wideGrid, wideFit) = (columns, size.Width / (float)LogicalWidth);
            }
            if (bestFit >= floor)
            {
                (_grid, _scale) = (bestGrid, bestFit);
                _scroll = _scrollMax = 0;
            }
            else
            {
                _grid = wideGrid;
                _scale = Math.Min(natural, Math.Max(wideFit, size.Width / (float)LogicalWidth));
            }
            _gridCellWide = Math.Min(GridCellMax, (size.Width / _scale - 2 * Margin - (_grid - 1) * CardGap) / _grid);
            _offset = new PointF(Math.Max(0, (size.Width - LogicalWidth * _scale) / 2), bestFit >= floor ? 0 : Math.Min(0, ScrollOrCentre(size)));
            return;
        }
        _grid = 0;
        var options = new List<(int Columns, int Side, bool Cells)>();
        if (Custom && ItemCount > 0)
        {
            // Slot by slot: rooms above their cards (the row, three or two columns, one) or beside them.
            foreach (var columns in new[] { ItemCount, 3, 2, 1 }.Distinct().Where(c => c <= ItemCount)) options.Add((0, columns, true));
            foreach (var side in new[] { 2, 1, 3 })
                if (side <= ItemCount) options.Add((0, side, false));
        }
        else
        {
            options.Add((0, 0, false));
            if (Voxel && ItemCount > 2)
            {
                foreach (var columns in new[] { 3, 2 })
                    if (columns < ItemCount) options.Add((columns, 0, false));
                foreach (var side in new[] { 2, 1, 3 })
                    if (side <= ItemCount) options.Add((0, side, false));
            }
        }
        var (best, bestScale, bestScore) = (options[0], 0f, 0f);
        var (scrolled, scrolledScale, scrolledScore) = (options[0], 0f, 0f);
        _sideCard = GridCard;
        _minLogicalWidth = float.MaxValue;
        foreach (var option in options)
        {
            (_columns, _side, _cells) = option;
            _minLogicalWidth = Math.Min(_minLogicalWidth, LogicalWidth);
            var widthFit = size.Width / (float)LogicalWidth;
            var scale = Math.Min(widthFit, size.Height / (float)TotalHeight);
            var room = _cells ? CellRoomHeight : _side > 0 ? CardHeight : _columns > 0 ? VoxelOffice.LogicalH * Plan().OfficeScale : SceneHeight - 6;
            var score = scale * MathF.Sqrt(room);
            if (score > bestScore * 1.02f) (best, bestScale, bestScore) = (option, scale, score); // near ties keep the earlier arrangement
            // With scrolling the height no longer limits: the width decides, up to the panel's natural size.
            var tall = Math.Min(widthFit, natural);
            if (tall >= floor && tall * MathF.Sqrt(room) > scrolledScore * 1.02f) (scrolled, scrolledScale, scrolledScore) = (option, tall, tall * MathF.Sqrt(room));
        }
        var scroll = bestScale < floor && scrolledScale >= floor;
        (_columns, _side, _cells) = scroll ? scrolled : best;
        _scale = scroll ? scrolledScale : bestScale;
        if (!scroll) _scroll = _scrollMax = 0;
        if (_side > 0 && !_cells)
        {
            // Height decided the scale: the cards take the width that is left, up to a limit.
            var spare = size.Width / _scale - LogicalWidth;
            if (spare > 1) _sideCard = Math.Min(SideCardMax, GridCard + (spare - 1) / _side);
        }
        _offset = new PointF((size.Width - LogicalWidth * _scale) / 2, scroll ? ScrollOrCentre(size) : (size.Height - TotalHeight * _scale) / 2);
    }

    /// <summary>
    /// The smallest window that still shows the narrowest arrangement at the readable size (it was 380x320 pixels at any
    /// screen scale). Deferred: changing it inside a layout pass would resize the window in the middle of it.
    /// </summary>
    private void KeepReadableMinimum()
    {
        if (_fullscreen || !_freeSize || !IsHandleCreated || _minLogicalWidth is <= 0 or float.MaxValue) return;
        var area = Screen.FromControl(this).WorkingArea;
        var wanted = new Size(Math.Min(area.Width, (int)Math.Ceiling(_minLogicalWidth * ReadableFloor)),
            Math.Min(area.Height, (int)Math.Ceiling(320 * DeviceDpi / 96f)));
        if (MinimumSize == wanted) return;
        BeginInvoke(() => { if (!IsDisposed && !_fullscreen && _freeSize) MinimumSize = wanted; });
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        SuppressGesture();
        if (_applying || _dpiChanging || !IsHandleCreated || WindowState == FormWindowState.Minimized) return;
        // Any size we did not set ourselves came from the user: an edge dragged, a snap, a maximize.
        if (!_fullscreen && !_freeSize && _userCanSize && Visible && ClientSize != _autoSize) { _freeSize = true; _userMoved = true; }
        ApplySize();
        RevealFocusedPart();
        Invalidate();
        if (!_fullscreen && !_inSizeMove && _userCanSize) FreeBoundsChanged?.Invoke();
    }

    protected override void OnResizeBegin(EventArgs e) { base.OnResizeBegin(e); _inSizeMove = true; }

    protected override void OnResizeEnd(EventArgs e)
    {
        base.OnResizeEnd(e);
        _inSizeMove = false;
        ShrinkToGrid();
        if (!_fullscreen) FreeBoundsChanged?.Invoke();
    }

    /// <summary>
    /// Only the cards, after the user dragged an edge: the window ends where the grid ends, instead of
    /// keeping an empty strip below it. Snapped, maximized and full-screen windows keep the size Windows gave them.
    /// </summary>
    private void ShrinkToGrid()
    {
        if (!CardsLayout || _fullscreen || !_freeSize || WindowState != FormWindowState.Normal || _grid == 0) return;
        var height = (int)Math.Ceiling(TotalHeight * _scale);
        if (ClientSize.Height <= height + 2) return;
        _applying = true;
        try { Height = height + (Height - ClientSize.Height); } finally { _applying = false; }
        FitLayout(ClientSize);
        Invalidate();
    }

    /// <summary>Start-up: the size and place the user left the window in.</summary>
    public void RestoreFreeBounds(Rectangle bounds)
    {
        _freeSize = true;
        _userMoved = true;
        _applying = true;
        try { Bounds = bounds; } finally { _applying = false; }
        ApplySize();
        Invalidate();
    }

    /// <summary>Settings → Geral: back to the compact panel beside the tray.</summary>
    public void ResetSize()
    {
        if (_fullscreen) ExitFullscreen();
        _applying = true;
        try { if (WindowState != FormWindowState.Normal) WindowState = FormWindowState.Normal; } finally { _applying = false; }
        _freeSize = false;
        _userMoved = false;
        _autoSize = Size.Empty;
        ApplySize();
        if (Visible) PlaceNearTray();
        Invalidate();
        FreeBoundsChanged?.Invoke();
    }

    /// <summary>A saved place may belong to a monitor that is no longer connected.</summary>
    private void KeepOnScreen()
    {
        if (WindowState != FormWindowState.Normal || !OffScreen(Bounds)) return;
        var area = (Screen.PrimaryScreen ?? Screen.FromControl(this)).WorkingArea;
        _applying = true;
        try { Bounds = new Rectangle(area.Left + 40, area.Top + 40, Math.Min(Width, area.Width - 80), Math.Min(Height, area.Height - 80)); }
        finally { _applying = false; }
        ApplySize();
    }

    /// <summary>Previews: the panel as it lays itself out in a window of <paramref name="fit"/> pixels.</summary>
    public Bitmap Snapshot(int frame, Size fit)
    {
        var saved = (_columns, _scale, _offset, _side, _sideCard, _grid, _cells, _gridCellWide, _scroll, _scrollMax, _minLogicalWidth);
        _frame = frame;
        FitLayout(fit);
        var bmp = new Bitmap(fit.Width, fit.Height);
        using (var g = Graphics.FromImage(bmp))
        {
            g.Clear(Bg);
            g.TranslateTransform(_offset.X, _offset.Y);
            g.ScaleTransform(_scale, _scale);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextHint;
            PaintAll(g);
        }
        (_columns, _scale, _offset, _side, _sideCard, _grid, _cells, _gridCellWide, _scroll, _scrollMax, _minLogicalWidth) = saved;
        _voxel.ReleaseBuffers();
        return bmp;
    }

    // ---------------------------------------------------------------- layout

    private RectangleF SceneRect => new(Margin, TitleHeight, LogicalWidth - 2 * Margin, SceneHeight);
    private PointF? _sceneOrigin; // set while a stacked scene piece is painted inside its own transform
    private PointF SceneOrigin => _sceneOrigin ?? new(SceneRect.X + 1, SceneRect.Y + 3);
    private Rectangle Scale(RectangleF r) => Rectangle.Round(new RectangleF(r.X * _scale - 2 + _offset.X, r.Y * _scale - 2 + _offset.Y, r.Width * _scale + 4, r.Height * _scale + 4));

    // Seven buttons, 33 px apart: sweep, empty trash, sound, refresh, settings, full screen, close.
    // With two casts on board there is an eighth, first in the row: the cast switch.
    private static int CastSlot => CastShown ? 1 : 0;
    /// <summary>The cast button only where there are characters (not in the modern panel).</summary>
    private static bool CastShown => Cast.CanSwitch && !Theme.Modern && PanelSound.Rooms;   // only with the rooms on screen
    private static int ActionCount => 6 + CastSlot;   // cast (opt), sweep, trash, sound, refresh, history, gear
    private static int ButtonCount => ActionCount + 2;   // + full, close (separated as window controls)
    private const int WindowGroupGap = 6;
    private RectangleF CastRect => ButtonRect(0);
    private RectangleF ButtonBox => new(LogicalWidth - Margin - 8 - (ButtonCount * 33 + 4 + WindowGroupGap),
        CompactHeader ? 46 : 14, ButtonCount * 33 + 4 + WindowGroupGap, 28);
    private RectangleF ButtonRect(int index) => new(ButtonBox.X + 2 + index * 33 + (index >= ActionCount ? WindowGroupGap : 0), ButtonBox.Y, 32, 28);
    private RectangleF SweepRect => ButtonRect(CastSlot);
    private RectangleF TrashRect => ButtonRect(CastSlot + 1);
    private RectangleF SoundRect => ButtonRect(CastSlot + 2);
    private RectangleF RefreshRect => ButtonRect(CastSlot + 3);
    private RectangleF HistoryRect => ButtonRect(CastSlot + 4);
    private RectangleF GearRect => ButtonRect(CastSlot + 5);
    private RectangleF FullRect => ButtonRect(CastSlot + 6);
    private RectangleF CloseRect => ButtonRect(CastSlot + 7);
    // The Central's button stands apart, left of the box: a labelled pill, or only its icon when the panel is narrow.
    private float BrandRight => Margin + 68 + PixelFont.Measure("QUOTA", 3, 4, bold: true) + 5 + PixelFont.Measure("DESK", 3, 4, bold: true);
    private bool CentralWide => ButtonBox.X - 12 - 108 > BrandRight + 16;
    private RectangleF CentralRect => CompactHeader ? new(Margin, ButtonBox.Y, ButtonBox.X - Margin - 10, 28)
        : CentralWide ? new(ButtonBox.X - 12 - 108, 14, 108, 28) : new(ButtonBox.X - 10 - 36, 14, 36, 28);
    // With three tools, the one used the least stays folded into a narrow card so the other two get the room.
    private const bool FoldSideTool = false; // folded Antigravity card: turned off, the card is always full size
    private const string CompactId = "antigravity";
    private const float CompactWidth = 86;
    private bool _sideExpanded;
    private int CompactIndex
    {
        get
        {
            if (!FoldSideTool || _sideExpanded || _agents.Count != 3) return -1;
            for (var i = 0; i < _agents.Count; i++) if (_agents[i].Id == CompactId) return i;
            return -1;
        }
    }

    private RectangleF CardRect(int index)
    {
        var slot = SlotOf(index);
        if (slot < 0) return RectangleF.Empty;   // hidden
        if (_grid > 0) return GridSlot(slot);
        if (_side > 0) return SideSlot(slot).Card;
        if (_columns > 0) return Plan().Cards[index];
        var count = Math.Max(1, _agents.Count);
        var space = AgentsWidth - 2 * Margin - CardGap * (count - 1);
        var compact = CompactIndex;
        if (compact < 0)
        {
            var width = space / (float)count;
            return new RectangleF(Margin + index * (width + CardGap), CardTop, width, CardHeight);
        }
        var wide = (space - CompactWidth) / (count - 1);
        var x = (float)Margin;
        for (var i = 0; i < index; i++) x += (i == compact ? CompactWidth : wide) + CardGap;
        return new RectangleF(x, CardTop, index == compact ? CompactWidth : wide, CardHeight);
    }

    /// <summary>The status row in whole pixels, never beyond it: an animation frame touches nothing else of the card.</summary>
    private Rectangle StatusPixels(int index)
    {
        var r = StatusRect(index);
        if (r.IsEmpty) return Rectangle.Empty;
        return Rectangle.FromLTRB(
            (int)Math.Ceiling(r.Left * _scale + _offset.X), (int)Math.Ceiling(r.Top * _scale + _offset.Y),
            (int)Math.Floor(r.Right * _scale + _offset.X), (int)Math.Floor(r.Bottom * _scale + _offset.Y));
    }

    /// <summary>How many times the whole panel was painted (a check: a pulse frame must not).</summary>
    internal int FullPaints { get; private set; }

    private void InvalidateStatus(int index)
    {
        // An empty rectangle would invalidate the whole window.
        if (StatusPixels(index) is { Width: > 0, Height: > 0 } row) Invalidate(row);
    }

    /// <summary>
    /// Check: one animation frame of each status row, painted as Windows does it (a buffer with the window's background,
    /// clipped to the piece). Returns how many pixels still show that background.
    /// </summary>
    internal int StatusEdgeLeaks(string? hover = null, string? save = null, int index = -1)
    {
        var leaks = 0;
        var kept = _hover;
        var background = Color.FromArgb(255, 1, 254, 3).ToArgb();   // a colour the panel never uses
        for (var i = 0; i < _agents.Count; i++)
        {
            _hover = hover is null ? null : $"{hover}{i}";
            if (index >= 0 && i != index || SlotOf(i) < 0) continue;
            // The piece Windows was really asked to repaint, as the pulse asks for it.
            var row = Rectangle.Empty;
            void Asked(object? _, InvalidateEventArgs e) => row = e.InvalidRect;
            _ = Handle;
            Invalidated += Asked;
            InvalidateStatus(i);
            Invalidated -= Asked;
            if (row.Width <= 0 || row.Height <= 0) { if (i != CompactIndex) leaks++; continue; }
            using var bmp = new Bitmap(row.Right + 1, row.Bottom + 1);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SetClip(row);
                g.Clear(Color.FromArgb(background));
                using var e = new PaintEventArgs(g, row);
                PaintPanel(e);
            }
            var surface = Theme.CardSurface(hover is not null).ToArgb();
            for (var y = row.Top; y < row.Bottom; y++)
            {
                if (bmp.GetPixel(row.Right - 1, y).ToArgb() != surface) leaks++;
                for (var x = row.Left; x < row.Right; x++) if (bmp.GetPixel(x, y).ToArgb() == background) leaks++;
            }
            for (var x = row.Left; x < row.Right; x++)
                if (bmp.GetPixel(x, row.Top).ToArgb() != surface) leaks++;   // the bottom row may hold the tail of a letter
            if (save is null) continue;
            // The card as it stays on screen: the whole panel with this frame of the pulse over it.
            var full = FullPaints;
            using var whole = new Bitmap(ClientSize.Width, ClientSize.Height);
            DrawToBitmap(whole, ClientRectangle);
            FullPaints = full;
            using (var g = Graphics.FromImage(whole)) g.DrawImage(bmp, row, row, GraphicsUnit.Pixel);
            var card = Rectangle.Intersect(Scale(CardRect(i)), ClientRectangle);
            if (card is { Width: > 0, Height: > 0 }) using (var piece = whole.Clone(card, whole.PixelFormat)) piece.Save($"{save}-{_agents[i].Id}.png");
        }
        _hover = kept;
        return leaks;
    }

    private RectangleF StatusRect(int index)
    {
        if (index == CompactIndex || SlotOf(index) < 0) return RectangleF.Empty;
        return Theme.CardStatusBounds(CardRect(index));
    }

    // ---------------------------------------------------------------- painting

    protected override void OnPaint(PaintEventArgs e)
    {
        PaintPanel(e);
        PaintKeyFocus(e.Graphics);
        PaintScrollMark(e.Graphics);
    }

    /// <summary>A slim mark on the right edge while the panel scrolls, so it is clear there is more below.</summary>
    private void PaintScrollMark(Graphics g)
    {
        if (_scrollMax <= 0) return;
        var saved = g.Save();
        g.ResetTransform();
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var s = DeviceDpi / 96f;
        var track = ClientSize.Height - 8 * s;
        var length = Math.Max(28 * s, track * ClientSize.Height / (ClientSize.Height + _scrollMax));
        var top = 4 * s + (track - length) * (_scroll / _scrollMax);
        using (var mark = Theme.Rounded(new RectangleF(ClientSize.Width - 7 * s, top, 4 * s, length), 2 * s))
        using (var ink = new SolidBrush(Color.FromArgb(150, Theme.Modern ? Theme.ModernText : Color.FromArgb(160, 176, 210))))
            g.FillPath(ink, mark);
        g.Restore(saved);
    }

    // ---------------------------------------------------------------- keyboard
    // The panel is drawn, so Tab had nowhere to go: it now walks the same parts the Narrator lists (Central, Limpeza,
    // Configurações, the cards...), with a cyan ring like the other windows' focus rings; Enter or Space does what a
    // Focus is kept by stable logical part ID so resizing or refreshing cards never shifts the active item.
    private string? _keyNavId;
    private string? KeyboardInfo => _keyNavId is { } id && id.StartsWith("card", StringComparison.Ordinal)
        ? "info" + id[4..] : null;

    private List<(string Id, string Name, RectangleF Rect)> KeyParts() =>
        AccessibleParts().Where(p => p.Rect.Width > 0 && p.Rect.Height > 0).ToList();

    private int KeyNavIndex(List<(string Id, string Name, RectangleF Rect)> parts) =>
        _keyNavId is null ? -1 : parts.FindIndex(p => p.Id == _keyNavId);

    private void MoveKeyNav(int step)
    {
        var parts = KeyParts();
        if (parts.Count == 0) return;
        InvalidateKeyNav(parts);
        var cur = KeyNavIndex(parts);
        var next = cur < 0 ? (step > 0 ? 0 : parts.Count - 1) : (cur + step + parts.Count) % parts.Count;
        _keyNavId = parts[next].Id;
        RevealPart(parts[next].Rect);
        if (Visible && ContainsFocus) UpdateTip(KeyboardInfo);
        InvalidateKeyNav(parts);
        // The Narrator hears the part's name (its child number among every part, empty ones included).
        var id = parts[next].Id;
        var child = AccessibleParts().Select(p => p.Id).ToList().IndexOf(id);
        // Told to Windows directly: WinForms 10.0.12 tests its own "no notifications" switch the wrong way round and
        // stays silent, so the Narrator never heard the Tab.
        if (child >= 0 && IsHandleCreated) NotifyWinEvent(0x8005, Handle, -4, child + 1); // EVENT_OBJECT_FOCUS, OBJID_CLIENT
    }

    private void InvalidateKeyNav(List<(string Id, string Name, RectangleF Rect)> parts)
    {
        var i = KeyNavIndex(parts);
        if (i >= 0) Invalidate(Rectangle.Inflate(Scale(parts[i].Rect), 8, 8));
    }

    private bool PressKeyNav()
    {
        var parts = KeyParts();
        var i = KeyNavIndex(parts);
        if (i < 0) return false;
        RunPartAction(parts[i].Id, pointerInCard: null);
        return true;
    }

    private void ClearKeyNav()
    {
        if (_keyNavId is null) return;
        InvalidateKeyNav(KeyParts());
        _keyNavId = null;
    }

    internal string? KeyNavIdForTests => _keyNavId;
    internal IReadOnlyList<(string Id, string Name, RectangleF Rect)> KeyPartsForTests() => KeyParts();
    internal bool PressDialogKeyForTests(Keys keyData) => ProcessDialogKey(keyData);

    protected override bool ProcessDialogKey(Keys keyData)
    {
        if (_scrollMax > 0 && keyData is Keys.PageDown or Keys.PageUp or Keys.Home or Keys.End)
        {
            ClearKeyNav();
            ScrollPanel(keyData switch
            {
                Keys.Home => 0,
                Keys.End => _scrollMax,
                Keys.PageDown => _scroll + ClientSize.Height * .85f,
                _ => _scroll - ClientSize.Height * .85f,
            });
            return true;
        }
        switch (keyData)
        {
            case Keys.Control | Keys.Left when MoveFocusedCard(-1): return true;
            case Keys.Control | Keys.Right when MoveFocusedCard(1): return true;
            case Keys.Tab or Keys.Right or Keys.Down: MoveKeyNav(1); return true;
            case Keys.Tab | Keys.Shift or Keys.Left or Keys.Up: MoveKeyNav(-1); return true;
            case Keys.Enter or Keys.Space when PressKeyNav(): return true;
        }
        return base.ProcessDialogKey(keyData);
    }

    private void PaintKeyFocus(Graphics g)
    {
        var parts = _keyNavId is not null ? KeyParts() : null;
        var i = parts is null ? -1 : KeyNavIndex(parts);
        if (parts is null || i < 0 || !ContainsFocus) return;
        var saved = g.Save();
        g.ResetTransform();
        g.TranslateTransform(_offset.X, _offset.Y);
        g.ScaleTransform(_scale, _scale);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var ring = Theme.Rounded(RectangleF.Inflate(parts[i].Rect, 2.5f, 2.5f), 7))
        using (var pen = new Pen(Color.FromArgb(200, Theme.Cyan), 1.6f))
            g.DrawPath(pen, ring);
        g.Restore(saved);
    }

    private void PaintPanel(PaintEventArgs e)
    {
        var g = e.Graphics;
        if (_fullscreen || _freeSize) using (var margin = new SolidBrush(Bg)) g.FillRectangle(margin, e.ClipRectangle);
        g.TranslateTransform(_offset.X, _offset.Y);
        g.ScaleTransform(_scale, _scale);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextHint;
        // Animation ticks only invalidate the scene: repaint just that part.
        var clip = new RectangleF((e.ClipRectangle.X - _offset.X) / _scale, (e.ClipRectangle.Y - _offset.Y) / _scale, e.ClipRectangle.Width / _scale, e.ClipRectangle.Height / _scale);
        // A card being dragged dims it and rings the target: every frame repaints the whole panel until it is dropped.
        if (_dragging) { FullPaints++; PaintAll(g); return; }
        var part = 0;
        foreach (var box in SceneBoxes())
        {
            if (_side > 0)
            {
                // One column of rooms asked for a repaint (an animation tick): the scene alone, clipped to it.
                if (SideStrips().Any(strip => RectangleF.Inflate(strip, 3, 3).Contains(clip)))
                {
                    using (var bg = new SolidBrush(Bg)) g.FillRectangle(bg, clip);
                    PaintScene(g);
                    return;
                }
                break;
            }
            if (RectangleF.Inflate(box, 3, 3).Contains(clip))
            {
                using (var bg = new SolidBrush(Bg)) g.FillRectangle(bg, clip);
                PaintScene(g, _columns == 0 ? -1 : part);
                return;
            }
            part++;
        }
        // While a tool is working its status dot pulses too: scene + status rows only, never the whole panel per frame.
        using (var rest = g.Clip.Clone())
        {
            foreach (var box in SceneBoxes()) rest.Exclude(RectangleF.Inflate(box, 3, 3));
            for (var i = 0; i < _agents.Count; i++) if (StatusRect(i) is { IsEmpty: false } row) rest.Exclude(RectangleF.Inflate(row, 0.5f, 0.5f));
            if (ShowsPc) rest.Exclude(RectangleF.Inflate(PcCardRect, 5, 5));
            if (ShowsMac) rest.Exclude(RectangleF.Inflate(MacCardRect, 5, 5));
            if (ShowsTodo) rest.Exclude(RectangleF.Inflate(OrgCardRect, 5, 5));
            if (rest.IsEmpty(g))
            {
                if (ShowsTodo && g.IsVisible(OrgCardRect))
                {
                    using (var bg = new SolidBrush(Bg)) g.FillRectangle(bg, RectangleF.Inflate(OrgCardRect, 5, 5));
                    OrgPaint.Card(g, OrgCardRect, _todo, _hover is "org" or "orginfo", _hoverTask, _frame, _hover == "orginfo");
                }
                if (ShowsPc && g.IsVisible(PcCardRect))
                {
                    using (var bg = new SolidBrush(Bg)) g.FillRectangle(bg, RectangleF.Inflate(PcCardRect, 5, 5));
                    PcPaint.Card(g, PcCardRect, _pc, _pcLimits, _hover is "pc" or "pcinfo", _frame, PcName, _hover == "pcinfo", _hover);
                }
                if (ShowsMac && g.IsVisible(MacCardRect))
                {
                    using (var bg = new SolidBrush(Bg)) g.FillRectangle(bg, RectangleF.Inflate(MacCardRect, 5, 5));
                    PaintMacCard(g);
                }
                var index = 0;
                if (_side > 0)
                {
                    if (SceneBoxes().Any(box => g.IsVisible(box))) PaintScene(g);
                }
                else
                foreach (var box in SceneBoxes())
                {
                    if (g.IsVisible(box))
                    {
                        using (var bg = new SolidBrush(Bg)) g.FillRectangle(bg, RectangleF.Inflate(box, 3, 3));
                        PaintScene(g, _columns == 0 ? -1 : index);
                    }
                    index++;
                }
                foreach (var i in VisibleAgents())
                    if (g.IsVisible(StatusRect(i)))
                    {
                        // The whole piece being repainted takes the card's colour, edges included: what was left out kept
                        // the window's background and showed as a dark rectangle around the status.
                        using (var surface = new SolidBrush(Theme.CardSurface(_hover == $"card{i}" || _hover == $"info{i}")))
                            g.FillRectangle(surface, RectangleF.Inflate(StatusRect(i), 2, 2));
                        PaintStatus(g, _agents[i], Theme.Look(_agents[i].Id), StatusRect(i), _hover == $"card{i}" || _hover == $"info{i}");
                    }
                return;
            }
        }
        FullPaints++;
        PaintAll(g, clipped: !_paintEverything);
    }

    // Checks only: how many times the whole panel's painting drew the rooms, and a tool's card.
    private int _scenePaints, _cardPaints;

    /// <summary>Check: painting only that piece of the window, how many times the rooms and the tools' cards are drawn.</summary>
    internal (int Scene, int Cards) PaintsFor(Rectangle clip)
    {
        var (full, scene, cards) = (FullPaints, _scenePaints, _cardPaints);
        using var piece = new Bitmap(ClientSize.Width, ClientSize.Height);
        using (var g = Graphics.FromImage(piece))
        {
            g.SetClip(clip);
            using var e = new PaintEventArgs(g, clip);
            PaintPanel(e);
        }
        var painted = (_scenePaints - scene, _cardPaints - cards);
        (FullPaints, _scenePaints, _cardPaints) = (full, scene, cards);
        return painted;
    }

    /// <summary>
    /// Check: the window painted piece by piece, as Windows asks for it (squares of <paramref name="tile"/>
    /// pixels, each column of rooms, then what the pointer on each of <paramref name="items"/> repaints). Every piece is
    /// compared, pixel by pixel, with the same piece painted the way the panel did before (nothing left out, rooms
    /// composed and copied every time), and in the usual layout the pieces that go through the whole panel's painting
    /// also with the panel painted at once.
    /// </summary>
    /// <param name="fit">The window size to lay the panel out for (rooms beside or above their cards, stacked...); null = as it is.</param>
    /// <returns>Pieces compared, pixels that differ, and how many rooms, cards and title bars were left out of them.</returns>
    internal (int Pieces, int Diffs, int LeftOut) ClipDiffs(int tile, IEnumerable<string>? items = null, Size? fit = null)
    {
        var layout = (_columns, _scale, _offset, _side, _sideCard, _grid, _cells, _gridCellWide, _scroll, _scrollMax, _minLogicalWidth);
        if (fit is { } size) FitLayout(size);
        try
        {
            var window = new Rectangle(Point.Empty, fit ?? ClientSize);
            var clips = new List<Rectangle>();
            for (var y = 0; tile > 0 && y < window.Height; y += tile)
                for (var x = 0; x < window.Width; x += tile) clips.Add(new Rectangle(x, y, tile, tile));
            if (_side > 0) clips.AddRange(SideStrips().Select(Scale));
            else clips.AddRange(SceneBoxes().Select(Scale));
            foreach (var id in items ?? [])
                if (HoverBox(id) is { IsEmpty: false } box) clips.Add(Scale(box));
            var background = Color.FromArgb(255, 1, 254, 3);   // a colour the panel never uses
            using var piece = new Bitmap(window.Width, window.Height);
            using var plain = new Bitmap(window.Width, window.Height);
            using var whole = new Bitmap(window.Width, window.Height);
            var kept = (FullPaints, _scenePaints, _cardPaints, _leftOut);
            void PaintPiece(Bitmap into, Rectangle clip, bool everything)
            {
                using var g = Graphics.FromImage(into);
                g.SetClip(clip);
                g.Clear(background);
                using var e = new PaintEventArgs(g, clip);
                _paintEverything = _voxel.WholeBaseAlways = everything;
                try { PaintPanel(e); } finally { _paintEverything = _voxel.WholeBaseAlways = false; }
            }
            var rows = (new int[window.Width], new int[window.Width]);
            var farthest = 0;   // largest difference found in one colour channel (0-255)
            // Rooms shrunk into blocks are copied with a scaled DrawImage, and GDI+ rounds that copy differently under
            // a clip. It was already so before, with
            // Windows' own clip. So in those layouts the reference is the same clip painted the old way, and only the
            // usual layout (rooms copied 1:1) is also compared with the panel painted at once.
            // GDI+ may round a channel by one level under a clip. Always require
            // bit-for-bit equality for the optimized and reference paths with the same clip.
            var withWhole = fit is null;
            int Differ(Bitmap one, Bitmap other, Rectangle clip, int tolerance = 0)
            {
                var a = one.LockBits(clip, System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                var b = other.LockBits(clip, System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                try
                {
                    var count = 0;
                    for (var y = 0; y < clip.Height; y++)
                    {
                        Marshal.Copy(a.Scan0 + y * a.Stride, rows.Item1, 0, clip.Width);
                        Marshal.Copy(b.Scan0 + y * b.Stride, rows.Item2, 0, clip.Width);
                        for (var x = 0; x < clip.Width; x++)
                        {
                            if (rows.Item1[x] == rows.Item2[x]) continue;
                            var apart = 0;
                            for (var shift = 0; shift < 32; shift += 8)
                                apart = Math.Max(apart, Math.Abs(((rows.Item1[x] >> shift) & 255) - ((rows.Item2[x] >> shift) & 255)));
                            if (apart <= tolerance) continue;
                            farthest = Math.Max(farthest, apart);
                            count++;
                        }
                    }
                    return count;
                }
                finally { one.UnlockBits(a); other.UnlockBits(b); }
            }
            PaintPiece(whole, window, everything: true);
            var (pieces, diffs, leftOut) = (0, 0, 0);
            foreach (var asked in clips)
            {
                var clip = Rectangle.Intersect(asked, window);
                if (clip.Width <= 0 || clip.Height <= 0) continue;
                var (before, left) = (FullPaints, _leftOut);
                PaintPiece(piece, clip, everything: false);
                var throughAll = FullPaints != before;
                leftOut += _leftOut - left;
                PaintPiece(plain, clip, everything: true);
                pieces++;
                var (fromPlain, fromWhole) = (Differ(piece, plain, clip), throughAll && withWhole ? Differ(piece, whole, clip, tolerance: 1) : 0);
                diffs += fromPlain + fromWhole;
                if (fromPlain + fromWhole > 0 && ClipDiffsSeen.Count < 6)
                    ClipDiffsSeen.Add($"{clip} lado={_side} colunas={_columns} grade={_grid}: {fromPlain} px do mesmo pedaço sem deixar nada de fora, {fromWhole} px do painel inteiro{(throughAll ? "" : " (pintura própria das salas)")}, até {farthest} de 255 num canal");
            }
            (FullPaints, _scenePaints, _cardPaints, _leftOut) = kept;
            return (pieces, diffs, leftOut);
        }
        finally
        {
            if (fit is not null)
            {
                (_columns, _scale, _offset, _side, _sideCard, _grid, _cells, _gridCellWide, _scroll, _scrollMax, _minLogicalWidth) = layout;
                _voxel.ReleaseBuffers();
            }
        }
    }
    // Checks only: paint as before (nothing left out), and how many parts were left out of the pieces painted.
    private bool _paintEverything;
    private int _leftOut;
    /// <summary>Checks only: the first pieces <see cref="ClipDiffs"/> found different, in words.</summary>
    internal List<string> ClipDiffsSeen { get; } = [];

    /// <summary>Check: the pixels repainted when the pointer comes to or leaves that item ("refresh", "card0", "pc"...); empty = none, null = the whole window.</summary>
    internal Rectangle? HoverPixels(string id) => HoverBox(id) is { } box ? box.IsEmpty ? Rectangle.Empty : Scale(box) : null;

    /// <summary>
    /// Identifies what changes on screen when the pointer comes to or leaves that item: the item itself, with room for
    /// its glow. Empty = nothing is drawn differently (the rooms, outside everything); null = not known, the whole window.
    /// </summary>
    private RectangleF? HoverBox(string? id)
    {
        RectangleF Around(RectangleF r, float margin) => r.IsEmpty ? r : RectangleF.Inflate(r, margin, margin);
        if (id is null) return RectangleF.Empty;
        switch (id)
        {
            case "scene" or "orgscene" or "pcscene" or "macscene": return RectangleF.Empty;
            case "mac" or "macinfo": return ShowsMac ? Around(MacCardRect, 6) : null;
            case "close": return Around(CloseRect, 8);
            case "central": return Around(CentralRect, 8);
            case "cast": return Around(CastRect, 8);
            case "sweep": return Around(SweepRect, 8);
            case "trash": return Around(TrashRect, 8);
            case "sound": return Around(SoundRect, 8);
            case "refresh": return Around(RefreshRect, 8);
            case "history": return Around(HistoryRect, 8);
            case "gear": return Around(GearRect, 8);
            case "full": return Around(FullRect, 8);
            case "org" or "orginfo": return ShowsTodo ? Around(OrgCardRect, 6) : null;
            case "pc" or "pcinfo": return ShowsPc ? Around(PcCardRect, 6) : null;
        }
        if (id.StartsWith("pc:", StringComparison.Ordinal)) return ShowsPc ? Around(PcCardRect, 6) : null;
        if (id.StartsWith("mac:", StringComparison.Ordinal)) return ShowsMac ? Around(MacCardRect, 6) : null;
        foreach (var prefix in new[] { "card", "info" })
            if (id.StartsWith(prefix, StringComparison.Ordinal) && int.TryParse(id.AsSpan(prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var index)
                && index >= 0 && index < _agents.Count && CardRect(index) is { IsEmpty: false } card)
                return Around(card, 5);   // the glow is 4 wide; the rooms above start 14 away and stay out of it
        return null;
    }

    /// <summary>The pointer went from one item to another: only those two are painted again, not the whole panel.</summary>
    private void InvalidateHover(string? from, string? to)
    {
        if (!IsHandleCreated) return;
        if (HoverBox(from) is not { } old || HoverBox(to) is not { } now) { Invalidate(); return; }
        if (!old.IsEmpty) Invalidate(Scale(old));
        if (!now.IsEmpty) Invalidate(Scale(now));
    }

    // The panel without its title bar, in the compact layout: the rooms and, under them, the cards.
    private RectangleF BodyRect => new(Margin - 6, TitleHeight - 6, LogicalWidth - 2 * Margin + 12, TotalHeight - TitleHeight - 2);

    private long _sceneRevision = 1;
    internal long SceneRevision => _sceneRevision;
    internal bool IsSceneAnimated => _agents.Any(a => a.State == ActivityState.Working) || PcAnimated || RoomCats.ForceMoving;
    private float _footerCard;

    /// <summary>The Central's footer in two rows of three (rooms with their cards under them) instead of the single row.</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    // 0 = the single row; below 0 = every room beside its own card, in two columns (three rows of room, card, room,
    // card: the cards keep their shape, so their text stays readable); above 0 = two rows of three with columns that wide.
    public float FooterCard
    {
        get => _footerCard;
        set { if (_footerCard != value) { _footerCard = value; _sceneRevision++; } }
    }
    // The footer's arrangement for the code in FooterCard. Untouched cards keep the stacked and side arrangements; the
    // column on the right (-2 and below), and the row or stacked ones with custom cards, put each room above its card.
    private (int Side, int Columns, bool Cells) FooterArrangement
    {
        get
        {
            var count = ItemCount;
            if (CardsLayout || !Voxel || count == 0) return (0, 0, false);
            if (FooterCard <= -2) return (Math.Min(TowerCols, count), 0, true);
            if (!Custom) return (FooterCard < 0 && count > 3 ? 2 : 0, FooterCard > 0 && count > 3 ? 3 : 0, false);
            return FooterCard < 0 ? (Math.Min(2, count), 0, false) : (FooterCard > 0 ? Math.Min(3, count) : count, 0, true);
        }
    }
    private bool _inFooter;
    /// <summary>The column of the stacked arrangement: the panel's own, or the wider one the Central asked for (the rooms grow with it).</summary>
    private float GridCardNow => _inFooter && FooterCard > 0 ? FooterCard : GridCard;

    /// <summary>The footer's size in the single row (0) or in two rows with columns that wide, without changing which is in use.</summary>
    public SizeF SceneStripSizeOf(float card)
    {
        // By the field, not the property. A size asked for is not a change of the scene, and it
        // counted as two of them (there and back): the Central measures the other arrangements at every fit, so the
        // revision was never the one of the picture it kept, and dragging the window's edge or the cards' divider with
        // the cards on the right drew the whole picture at every move (CentralScene.HoldWhileSizing never held).
        var keep = _footerCard;
        _footerCard = card;
        try { return SceneStripSize; }
        finally { _footerCard = keep; }
    }

    /// <summary>Rooms and cards in the compact layout, whatever shape the panel is in (the Central's footer).</summary>
    public SizeF SceneStripSize
    {
        get => Compact(() => BodyRect.Size);
    }

    /// <summary>How often the scene moves on (the same pace as the panel's own animation).</summary>
    public int SceneInterval => _animation.Interval;

    /// <summary>
    /// A picture of the row of rooms at <paramref name="zoom"/>, with the panel's live state. With the panel hidden its
    /// own animation is stopped, so <paramref name="tick"/> moves the frame on.
    /// </summary>
    public Bitmap? SceneStrip(float zoom, bool tick)
    {
        if (IsDisposed || zoom <= 0) return null;
        if (tick && !_animation.Enabled) _frame++;
        return Compact(() =>
        {
            var r = BodyRect;
            var bmp = new Bitmap(Math.Max(1, (int)Math.Ceiling(r.Width * zoom)), Math.Max(1, (int)Math.Ceiling(r.Height * zoom)));
            bmp.SetResolution(96, 96);
            using var g = Graphics.FromImage(bmp);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextHint;
            g.ScaleTransform(zoom, zoom);
            g.TranslateTransform(-r.X, -r.Y);
            using (var bg = new SolidBrush(Bg)) g.FillRectangle(bg, r);
            // Nothing is under the pointer there: the cards are drawn at rest.
            var (hover, hoverTask) = (_hover, _hoverTask);
            (_hover, _hoverTask) = (null, null);
            try
            {
                PaintScene(g);
                foreach (var i in VisibleAgents()) PaintCard(g, _agents[i], i);
                if (ShowsTodo) OrgPaint.Card(g, OrgCardRect, _todo, false, null, _frame);
                if (ShowsPc) PcPaint.Card(g, PcCardRect, _pc, _pcLimits, false, _frame, PcName);
                if (ShowsMac) PaintMacCard(g, rest: true);
            }
            finally { (_hover, _hoverTask) = (hover, hoverTask); }
            return bmp;
        });
    }

    /// <summary>The Central closed with the panel hidden: let go of what its footer made the scene load.</summary>
    public void ReleaseSceneIfHidden() { if (!Visible && !IsDisposed) ReleaseIdleMemory(); }

    public Bitmap Snapshot(int frame) => Snapshot(frame, 1f);

    internal Bitmap Snapshot(int frame, float dpiScale)
    {
        _frame = frame;
        var scale = PanelScale * dpiScale;
        var bmp = new Bitmap((int)Math.Ceiling(LogicalWidth * scale), (int)Math.Ceiling(TotalHeight * scale));
        bmp.SetResolution(96f * dpiScale, 96f * dpiScale);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextHint;
        g.ScaleTransform(scale, scale);
        PaintAll(g);
        return bmp;
    }

    /// <param name="clipped">a repaint of one piece of the window (the refresh button's spin, the item the
    /// pointer came to or left). What lies wholly outside that piece is not drawn at all; what is drawn is drawn as
    /// before, so the piece comes out the same. A margin around each part covers its glow and outline.</param>
    private void PaintAll(Graphics g, bool clipped = false)
    {
        var full = new RectangleF(0, 0, LogicalWidth, TotalHeight);
        bool Shown(RectangleF part)
        {
            if (!clipped || g.IsVisible(part)) return true;
            _leftOut++;
            return false;
        }
        using (var bg = new SolidBrush(Bg)) g.FillRectangle(bg, full);
        if (!Theme.Modern)
            using (var scan = new Pen(Color.FromArgb(6, 160, 180, 255)))
            {
                // Only the lines that reach the piece (they are 4 apart and one wide).
                var band = clipped ? g.VisibleClipBounds : full;
                for (var y = 2; y < TotalHeight; y += 4)
                    if (!clipped || y >= band.Top - 3 && y <= band.Bottom + 3) g.DrawLine(scan, 0, y, LogicalWidth, y);
            }
        using (var path = Theme.Rounded(new RectangleF(1, 1, LogicalWidth - 2, TotalHeight - 2), 12))
        using (var pen = new Pen(Theme.Modern ? Theme.ModernEdge : Color.FromArgb(48, 58, 84), Theme.Modern ? 1f : 2f))
            g.DrawPath(pen, path);

        if (Shown(new RectangleF(0, 0, LogicalWidth, TitleHeight))) PaintTitle(g);
        if (!clipped || SceneBoxes().Any(box => g.IsVisible(RectangleF.Inflate(box, 4, 4)))) { _scenePaints++; PaintScene(g); }
        else _leftOut++;
        foreach (var i in VisibleAgents())
            if (Shown(RectangleF.Inflate(CardRect(i), 12, 12))) { _cardPaints++; PaintCard(g, _agents[i], i); }
        if (ShowsTodo && Shown(RectangleF.Inflate(OrgCardRect, 12, 12))) OrgPaint.Card(g, OrgCardRect, _todo, _hover is "org" or "orginfo", _hoverTask, _frame, _hover == "orginfo");
        if (ShowsPc && Shown(RectangleF.Inflate(PcCardRect, 12, 12))) PcPaint.Card(g, PcCardRect, _pc, _pcLimits, _hover is "pc" or "pcinfo", _frame, PcName, _hover == "pcinfo", _hover);
        if (ShowsMac && Shown(RectangleF.Inflate(MacCardRect, 12, 12))) PaintMacCard(g);
        PaintDrag(g);
    }

    private void PaintTitle(Graphics g)
    {
        if (CompactHeader)
        {
            // In one column the actions sit below the identity, with the clock on the brand line.
            using var logo = TrayIconRenderer.Render(32, TrayIconRenderer.Logo);
            g.DrawImage(logo, Margin + 2, 8, 32, 32);
            if (Theme.Modern)
                Theme.OnBaseline(g, "QuotaDesk", Theme.Font("display", 21f, FontStyle.Bold), Theme.ModernText, Margin + 44, 31);
            else
            {
                PixelFont.Draw(g, "QUOTA", Margin + 44, 16, 2, Color.FromArgb(240, 242, 248), 3, bold: true);
                PixelFont.Draw(g, "DESK", Margin + 48 + PixelFont.Measure("QUOTA", 2, 3, bold: true), 16, 2, Theme.Orange, 3, bold: true);
            }
            var state = g.Save();
            g.TranslateTransform(0, -42);
            PaintClock(g);
            g.Restore(state);
        }
        else
        {
            using var logo = TrayIconRenderer.Render(48, TrayIconRenderer.Logo);
            g.DrawImage(logo, Margin + 4, 20, 48, 48);
            if (Theme.Modern) PaintModernBrand(g);
            else PaintPixelBrand(g);
            PaintClock(g);
        }
        PaintTitleButtons(g);
        using var line = new Pen(Line, Theme.Modern ? 1f : 2f);
        g.DrawLine(line, Margin, TitleHeight - 8, LogicalWidth - Margin, TitleHeight - 8);
    }

    /// <summary>Modern header: the brand in the Windows interface face, no pixel type.</summary>
    private void PaintModernBrand(Graphics g)
    {
        var x = Margin + 68f;
        Theme.OnBaseline(g, "QuotaDesk", Theme.Font("display", 26f, FontStyle.Bold), Theme.ModernText, x, 46);
        Theme.OnBaseline(g, "Monitor de IA · local", Theme.Font("mono", 13f), Theme.ModernDim, x + 1, 66);
    }

    private void PaintPixelBrand(Graphics g)
    {
        // "QUOTA" white + "DESK" orange, chunky pixel type with a hard shadow
        const float scale = 3;
        var x = Margin + 68f;
        var quotaWidth = PixelFont.Measure("QUOTA", scale, 4, bold: true);
        PixelFont.Draw(g, "QUOTADESK", x + 2, 26, scale, Color.FromArgb(0, 0, 0), 4, bold: true);
        PixelFont.Draw(g, "QUOTA", x, 24, scale, Color.FromArgb(240, 242, 248), 4, bold: true);
        PixelFont.Draw(g, "DESK", x + quotaWidth + 4 + 1, 24, scale, Theme.Orange, 4, bold: true);
        const string subtitle = "MONITOR DE IA // LOCAL";
        var titleWidth = quotaWidth + 5 + PixelFont.Measure("DESK", scale, 4, bold: true);
        var subtitleFont = Theme.Font("mono", 12.5f);
        var subtitleGap = Math.Max(0, (titleWidth - g.MeasureString(subtitle, subtitleFont, 1000, StringFormat.GenericTypographic).Width) / (subtitle.Length - 1));
        Tracked(g, subtitle, subtitleFont, Color.FromArgb(180, 190, 218), x, 54, subtitleGap);
    }

    private void PaintTitleButtons(Graphics g)
    {
        var edgeInk = Theme.Modern ? Theme.ModernEdge : Color.FromArgb(56, 64, 90);
        using (var box = Theme.Rounded(ButtonBox, 8))
        using (var pen = new Pen(edgeInk, Theme.Modern ? 1f : 2f))
            g.DrawPath(pen, box);
        using (var divider = new Pen(edgeInk, Theme.Modern ? 1f : 2f))
            for (var i = 1; i < ButtonCount; i++)
            {
                if (i == ActionCount) continue;
                var dx = ButtonBox.X + 2 + i * 33 + (i > ActionCount ? WindowGroupGap : 0);
                g.DrawLine(divider, dx, ButtonBox.Y + 6, dx, ButtonBox.Bottom - 6);
            }
        using (var groupDivider = new Pen(Theme.Modern ? Theme.ModernEdge : Color.FromArgb(88, 100, 134), Theme.Modern ? 1f : 2f))
        {
            var gx = ButtonBox.X + 2 + ActionCount * 33 + WindowGroupGap / 2f;
            g.DrawLine(groupDivider, gx, ButtonBox.Y + 4, gx, ButtonBox.Bottom - 4);
        }
        PaintCentralButton(g);
        if (CastShown) WindowButton(g, CastRect, "cast");
        WindowButton(g, SweepRect, "sweep");
        WindowButton(g, TrashRect, "trash");
        WindowButton(g, SoundRect, "sound");
        WindowButton(g, RefreshRect, "refresh");
        WindowButton(g, HistoryRect, "history");
        WindowButton(g, GearRect, "gear");
        WindowButton(g, FullRect, "full");
        WindowButton(g, CloseRect, "close");
    }

    private void PaintClock(Graphics g)
    {
        var now = DateTime.Now;
        if (Theme.Modern)
        {
            var clockFont = Theme.Font("display", 24f, FontStyle.Bold);
            var clock = now.ToString("HH:mm");
            var right = LogicalWidth - Margin - 10;
            Theme.OnBaselineRight(g, clock, clockFont, Theme.ModernText, right, 74);
            var day = now.ToString("ddd, dd/MM", CultureInfo.GetCultureInfo("pt-BR")).Replace(".", "");
            Theme.OnBaselineRight(g, char.ToUpperInvariant(day[0]) + day[1..], Theme.Font("mono", 13f), Theme.ModernDim, right - Theme.TextWidth(g, clock, clockFont) - 12, 74);
            return;
        }
        var time = now.ToString("HH:mm");
        var timeWidth = PixelFont.Measure(time, 2, 3, bold: true);
        var timeX = LogicalWidth - Margin - 10 - timeWidth;
        PixelFont.Draw(g, time, timeX + 1, 60, 2, Color.FromArgb(90, 40, 10), 3, bold: true);
        PixelFont.Draw(g, time, timeX, 59, 2, Theme.Orange, 3, bold: true);
        var date = now.ToString("ddd, dd/MM", CultureInfo.GetCultureInfo("pt-BR")).Replace(".", "").ToUpperInvariant();
        RightText(g, date, Theme.Font("mono", 12.5f), Color.FromArgb(180, 190, 218), timeX - 12, 62);
    }

    private void PaintCentralButton(Graphics g)
    {
        var r = CentralRect;
        var hover = _hover == "central";
        using (var path = Theme.Rounded(r, 8))
        {
            if (Theme.Modern)
            {
                using (var fill = new SolidBrush(hover ? Theme.ModernSelected : Theme.ModernRaised)) g.FillPath(fill, path);
                using (var edge = new Pen(hover ? Theme.ModernAccent : Theme.ModernEdge, 1f)) g.DrawPath(edge, path);
            }
            else
            {
                using (var fill = new LinearGradientBrush(r, Color.FromArgb(hover ? 110 : 70, Theme.Blue), Color.FromArgb(hover ? 110 : 70, Theme.Orange), 0f)) g.FillPath(fill, path);
                Theme.Glow(g, path, hover ? Color.White : Color.FromArgb(120, 190, 255), 1.6f, hover ? 3 : 2);
            }
        }
        if (CompactHeader)
        {
            using var brush = new SolidBrush(Theme.Modern ? Theme.ModernText : Color.White);
            using var centred = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            g.DrawString(Theme.Modern ? "Central" : "CENTRAL", Theme.Font("mono", 13f, FontStyle.Bold), brush, r, centred);
            return;
        }
        // A chat balloon, then the name.
        var ix = r.X + (CentralWide ? 11 : (r.Width - 16) / 2);
        var iy = r.Y + 7;
        if (Icons.Draw(g, "comment", ix + 8, r.Y + r.Height / 2, 18, Color.White)) { }
        else using (var pen = new Pen(Color.White, 1.8f) { LineJoin = LineJoin.Round })
        using (var balloon = new GraphicsPath())
        {
            balloon.AddLines(new[] { new PointF(ix, iy), new PointF(ix + 16, iy), new PointF(ix + 16, iy + 10), new PointF(ix + 7, iy + 10), new PointF(ix + 3, iy + 14), new PointF(ix + 3, iy + 10), new PointF(ix, iy + 10) });
            balloon.CloseFigure();
            g.DrawPath(pen, balloon);
        }
        if (!CentralWide) return;
        var font = Theme.Font("mono", 13f, FontStyle.Bold);
        using var white = new SolidBrush(Color.White);
        using var format = new StringFormat { LineAlignment = StringAlignment.Center };
        g.DrawString(Theme.Modern ? "Central" : "CENTRAL", font, white, new RectangleF(ix + 22, r.Y + 1, r.Right - ix - 22, r.Height), format);
    }

    private void WindowButton(Graphics g, RectangleF r, string id)
    {
        var hover = _hover == id;
        if (hover)
        {
            using var path = Theme.Rounded(RectangleF.Inflate(r, -2, -2), 6);
            using var fill = new SolidBrush(Color.FromArgb(40, id is "close" or "trash" ? Theme.Orange : Theme.Blue));
            g.FillPath(fill, path);
        }
        var color = hover || (id == "refresh" && _refreshing) ? (id is "close" or "trash" ? Theme.Orange : Theme.Blue) : Color.FromArgb(226, 230, 240);
        using var pen = new Pen(color, 2.4f) { StartCap = LineCap.Square, EndCap = LineCap.Square };
        var cx = r.X + r.Width / 2;
        var cy = r.Y + r.Height / 2;
        var oldMode = g.SmoothingMode;
        // one icon family for every button (Icons.cs); the hand-drawn shapes below stay as the fallback.
        var soundOn = PanelSound.Audible;
        var icon = id switch
        {
            "sweep" => "broom", "trash" => "trash", "cast" => "users", "history" => "stats", "gear" => "settings",
            "refresh" => "refresh", "full" => _fullscreen ? "compress" : "expand", "close" => "cross", "hide" => "minus",
            "sound" => !soundOn ? "volume-mute" : PanelSound.Volume > 35 ? "volume" : "volume-down",
            _ => null
        };
        if (icon is not null && Icons.Has(icon))
        {
            var tint = id == "sound" && !soundOn && !hover ? Color.FromArgb(120, 128, 150) : color;
            if (id == "refresh" && _refreshing)
            {
                var spin = g.Save();
                g.TranslateTransform(cx, cy);
                g.RotateTransform(Environment.TickCount64 % 900 / 900f * 360f);
                Icons.Draw(g, icon, 0, 0, 18, tint);
                g.Restore(spin);
            }
            else Icons.Draw(g, icon, cx, cy, id is "close" or "hide" ? 16 : 18, tint);
            g.SmoothingMode = oldMode;
            return;
        }
        switch (id)
        {
            case "hide":
                g.DrawLine(pen, cx - 8, cy, cx + 8, cy);
                break;
            case "cast":
            {
                // Two little people, tinted according to the active cast (personal / female / male).
                g.SmoothingMode = SmoothingMode.AntiAlias;
                var frontColor = Cast.Current switch
                {
                    Cast.Female => Theme.Orange,
                    Cast.Male => Theme.Blue,
                    _ => Color.FromArgb(120, 128, 150),
                };
                using var back = new SolidBrush(Cast.Alt ? Color.FromArgb(120, 128, 150) : color);
                using var front = new SolidBrush(frontColor);
                g.FillEllipse(back, cx - 9, cy - 9, 8, 8);
                g.FillPie(back, cx - 12, cy, 14, 16, 180, 180);
                using (var gap = new SolidBrush(Bg)) { g.FillEllipse(gap, cx - 1, cy - 7, 11, 11); g.FillPie(gap, cx - 4, cy + 2, 17, 18, 180, 180); }
                g.FillEllipse(front, cx + 0.5f, cy - 5.5f, 8, 8);
                g.FillPie(front, cx - 2.5f, cy + 3.5f, 14, 15, 180, 180);
                break;
            }
            case "history":
            {
                // Three bars of a chart on a base line: history and costs.
                using var bar = new SolidBrush(color);
                g.FillRectangle(bar, cx - 8, cy + 1, 4, 7);
                g.FillRectangle(bar, cx - 2, cy - 7, 4, 15);
                g.FillRectangle(bar, cx + 4, cy - 3, 4, 11);
                break;
            }
            case "sweep":
            {
                // Broom: a slanted handle and a head of bristles.
                using var handle = new Pen(color, 2.4f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
                g.DrawLine(handle, cx + 7, cy - 9, cx - 1, cy - 1);
                using var head = new SolidBrush(color);
                g.FillPolygon(head, new[] { new PointF(cx - 4, cy - 3), new PointF(cx + 2, cy + 3), new PointF(cx - 3, cy + 9), new PointF(cx - 9, cy + 3) });
                using var gap = new Pen(Bg, 1.3f);
                g.DrawLine(gap, cx - 5, cy + 1, cx - 7, cy + 5);
                g.DrawLine(gap, cx - 2, cy + 3, cx - 4, cy + 8);
                break;
            }
            case "trash":
            {
                // Bin: lid, handle and a body with two ribs.
                g.SmoothingMode = SmoothingMode.None;
                using var body = new Pen(color, 2f);
                g.DrawLine(body, cx - 8, cy - 6, cx + 8, cy - 6);
                g.DrawLine(body, cx - 3, cy - 9, cx + 3, cy - 9);
                g.DrawLine(body, cx - 3, cy - 9, cx - 3, cy - 6);
                g.DrawLine(body, cx + 3, cy - 9, cx + 3, cy - 6);
                g.DrawRectangle(body, cx - 6, cy - 6, 12, 15);
                g.DrawLine(body, cx - 2, cy - 2, cx - 2, cy + 6);
                g.DrawLine(body, cx + 2, cy - 2, cx + 2, cy + 6);
                break;
            }
            case "sound":
            {
                // Speaker with two waves; off = dimmed speaker with a cross.
                var on = PanelSound.Audible;
                var tone = on || hover ? color : Color.FromArgb(120, 128, 150);
                using var body = new SolidBrush(tone);
                g.FillPolygon(body, new[] { new PointF(cx - 9, cy - 3), new PointF(cx - 5, cy - 3), new PointF(cx, cy - 8), new PointF(cx, cy + 8), new PointF(cx - 5, cy + 3), new PointF(cx - 9, cy + 3) });
                using var wave = new Pen(tone, 2f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
                if (on)
                {
                    g.DrawArc(wave, cx - 3, cy - 4, 8, 8, -55, 110);
                    if (PanelSound.Volume > 35) g.DrawArc(wave, cx - 6, cy - 8, 16, 16, -50, 100);
                }
                else
                {
                    g.DrawLine(wave, cx + 3, cy - 4, cx + 10, cy + 4);
                    g.DrawLine(wave, cx + 10, cy - 4, cx + 3, cy + 4);
                }
                break;
            }
            case "pin":
                g.SmoothingMode = SmoothingMode.None;
                if (Pinned) using (var fill = new SolidBrush(Color.FromArgb(120, Theme.Blue))) g.FillRectangle(fill, cx - 7, cy - 7, 14, 14);
                g.DrawRectangle(pen, cx - 7, cy - 7, 14, 14);
                break;
            case "full":
            {
                // Four corners: pointing out to enter full screen, pointing in to leave it.
                var (o, n) = _fullscreen ? (3f, 8f) : (8f, 3f);
                foreach (var (sx, sy) in new[] { (-1, -1), (1, -1), (-1, 1), (1, 1) })
                {
                    g.DrawLine(pen, cx + sx * o, cy + sy * n, cx + sx * o, cy + sy * o);
                    g.DrawLine(pen, cx + sx * n, cy + sy * o, cx + sx * o, cy + sy * o);
                }
                break;
            }
            case "gear":
            {
                // Eight square teeth around a ring.
                var state = g.Save();
                g.TranslateTransform(cx, cy);
                using var tooth = new SolidBrush(color);
                for (var i = 0; i < 8; i++)
                {
                    g.FillRectangle(tooth, -2f, -9f, 4f, 4f);
                    g.RotateTransform(45);
                }
                using var ring = new Pen(color, 2.6f);
                g.DrawEllipse(ring, -5.6f, -5.6f, 11.2f, 11.2f);
                g.Restore(state);
                break;
            }
            case "refresh":
            {
                // Circular arrow; it spins while the quotas are being read again.
                var angle = _refreshing ? Environment.TickCount64 % 900 / 900f * 360f : 0f;
                var state = g.Save();
                g.TranslateTransform(cx, cy);
                g.RotateTransform(angle);
                using var arc = new Pen(color, 2.4f) { StartCap = LineCap.Flat, EndCap = LineCap.Flat };
                g.DrawArc(arc, -7, -7, 14, 14, -60, 290);
                // Arrowhead at the arc's end (230°), pointing along the clockwise direction of travel.
                var end = 230f * MathF.PI / 180f;
                var (ex, ey) = (7f * MathF.Cos(end), 7f * MathF.Sin(end));
                var (tx, ty) = (-MathF.Sin(end), MathF.Cos(end));   // tangent, clockwise on screen
                var (nx, ny) = (MathF.Cos(end), MathF.Sin(end));    // outward normal
                using var head = new SolidBrush(color);
                g.FillPolygon(head, new[]
                {
                    new PointF(ex + tx * 4.5f, ey + ty * 4.5f),
                    new PointF(ex + nx * 4f - tx * 1.5f, ey + ny * 4f - ty * 1.5f),
                    new PointF(ex - nx * 4f - tx * 1.5f, ey - ny * 4f - ty * 1.5f)
                });
                g.Restore(state);
                break;
            }
            default:
                g.DrawLine(pen, cx - 7, cy - 7, cx + 7, cy + 7);
                g.DrawLine(pen, cx + 7, cy - 7, cx - 7, cy + 7);
                break;
        }
        g.SmoothingMode = oldMode;
    }

    /// <summary>The organizer's corner; a plain wall when its art is missing.</summary>
    private void PaintOrgScene(Graphics g, RectangleF dest)
    {
        if (OrgVoxelOffice.Render(g, dest, _todo.Done, _todo.Total, _todo.SinceCheck, CurrentSky(), _frame)) return;
        using var wall = new SolidBrush(Color.FromArgb(24, 20, 16));
        g.FillRectangle(wall, dest);
    }

    /// <summary>
    /// Stacked scene: part 0 is the office (scaled to the width), part 1 the studio, the organizer's corner and the
    /// server room side by side; −1 paints both. Each is clipped to its own rounded box.
    /// </summary>
    private void PaintSceneStacked(Graphics g, SkyState sky, int part)
    {
        var plan = Plan();
        if (part is -1 or 0)
        {
            using var clip = Theme.Rounded(plan.OfficeBox, 10);
            var state = g.Save();
            g.SetClip(clip, CombineMode.Intersect);
            using (var back = new SolidBrush(Color.FromArgb(8, 10, 18))) g.FillRectangle(back, plan.OfficeBox);
            var local = new RectangleF(0, 0, VoxelOffice.LogicalW, VoxelOffice.LogicalH);
            var third = plan.Office.Width / 3;
            var officeBlocks = Blocks(plan.OfficeBox, new RectangleF(plan.Office.X, plan.OfficeBox.Y, plan.Office.Width, plan.OfficeBox.Height),
                [plan.Office.X + third, plan.Office.X + 2 * third], BlockGap * plan.OfficeScale);
            officeBlocks = Align(officeBlocks);
            g.TranslateTransform(plan.Office.X, plan.Office.Y);
            g.ScaleTransform(plan.OfficeScale, plan.OfficeScale);
            _sceneOrigin = PointF.Empty;
            _voxel.Render(g, local, _agents, _frame, sky, officeBlocks.Count == 3
                ? [.. officeBlocks.Select(b => new RectangleF((b.X + 1 - plan.Office.X) / plan.OfficeScale, 0, (b.Width - 2) / plan.OfficeScale, VoxelOffice.LogicalH))] : null);
            PaintSpeech(g, local, creativeOnly: false);
            _sceneOrigin = null;
            g.Restore(state);
            CutBlocks(g, plan.OfficeBox, officeBlocks);
        }
        if (part is -1 or 1 && !plan.SideBox.IsEmpty)
        {
            using var clip = Theme.Rounded(plan.SideBox, 10);
            var state = g.Save();
            g.SetClip(clip, CombineMode.Intersect);
            using (var back = new SolidBrush(Color.FromArgb(8, 10, 18))) g.FillRectangle(back, plan.SideBox);
            var sideCuts = new List<float>();
            var edge = plan.Side.X;
            if (HasCreative) { edge += CreativeWidth * plan.SideScale; sideCuts.Add(edge); }
            if (ShowsTodo) { edge += OrgWidth * plan.SideScale; sideCuts.Add(edge); }
            if (ShowsPc && ShowsMac) { edge += PcWidth * plan.SideScale; sideCuts.Add(edge); }
            var sideBlocks = Blocks(plan.SideBox, new RectangleF(plan.Side.X, plan.SideBox.Y, plan.Side.Width, plan.SideBox.Height), sideCuts, BlockGap * plan.SideScale);
            sideBlocks = Align(sideBlocks);
            var sideIndex = 0;
            RectangleF SideRoom()
            {
                var b = sideBlocks[Math.Min(sideIndex++, sideBlocks.Count - 1)];
                return new RectangleF((b.X + 1 - plan.Side.X) / plan.SideScale, 0, (b.Width - 2) / plan.SideScale, VoxelOffice.LogicalH);
            }
            g.TranslateTransform(plan.Side.X, plan.Side.Y);
            g.ScaleTransform(plan.SideScale, plan.SideScale);
            var x = 0f;
            if (_agents.FirstOrDefault(a => a.Id == "creative") is { } creative)
            {
                VoxelOffice.RenderCreativeAlcove(g, SideRoom(), creative, _frame, sky);
                // Her bubble is anchored as if the studio stood right of the office: shift the origin to match.
                _sceneOrigin = new PointF(-VoxelOffice.LogicalW, 0);
                PaintSpeech(g, new RectangleF(0, 0, CreativeWidth, VoxelOffice.LogicalH), creativeOnly: true);
                _sceneOrigin = null;
                x = CreativeWidth;
            }
            if (ShowsTodo) { PaintOrgScene(g, SideRoom()); x += OrgWidth; }
            if (ShowsPc) PcPaint.Scene(g, SideRoom(), _pc, _pcHistory, _pcLimits, _frame, CurrentSky());
            if (ShowsMac) PcPaint.MacScene(g, SideRoom(), _mac, _frame, CurrentSky());
            g.Restore(state);
            CutBlocks(g, plan.SideBox, sideBlocks);
        }
    }

    /// <summary>
    /// One room per slot, beside its card or above it. The office is composed once and its rooms go to their cards'
    /// boxes, in whatever order they are; a hidden tool's room is simply not copied.
    /// </summary>
    private void PaintSceneSide(Graphics g, SkyState sky)
    {
        var rooms = Enumerable.Range(0, ItemCount).Select(i => SideSlot(i).Room).ToArray();
        if (rooms.Length == 0) return;
        static RectangleF Inner(RectangleF r) => r.IsEmpty ? RectangleF.Empty : new(r.X + 1, r.Y, r.Width - 2, r.Height);
        RectangleF RoomOf(int item) => SlotOf(item) is var slot && slot >= 0 ? rooms[slot] : RectangleF.Empty;
        using (var back = new SolidBrush(Color.FromArgb(8, 10, 18)))
            foreach (var room in rooms) g.FillRectangle(back, RectangleF.Inflate(room, 2, 2));
        var zoom = rooms[0].Height / VoxelOffice.LogicalH;
        var third = VoxelOffice.LogicalW / 3;
        var agents = _agents.ToList();
        var office = new[] { "codex", "claude", "antigravity" }.Select(id => agents.FindIndex(a => a.Id == id)).ToArray();
        // an animation tick paints one column of rooms at a time, and every column drew all the rooms (the
        // other columns' clipped away). A room that stands wholly outside the piece being painted is left out.
        bool Seen(RectangleF room)
        {
            if (_paintEverything || room.IsEmpty || g.IsVisible(RectangleF.Inflate(room, 3, 3))) return true;
            _leftOut++;
            return false;
        }
        if (Voxel && office.All(i => i >= 0) && office.Any(i => SlotOf(i) >= 0) && office.Any(i => Seen(RoomOf(i))))
        {
            _voxel.Render(g, new RectangleF(rooms[0].X, rooms[0].Y, rooms[0].Width * 3, rooms[0].Height), _agents, _frame, sky, [.. office.Select(i => Inner(RoomOf(i)))]);
            for (var station = 0; station < office.Length; station++)
            {
                var room = RoomOf(office[station]);
                if (room.IsEmpty) continue;
                var state = g.Save();
                g.SetClip(room, CombineMode.Intersect);
                g.TranslateTransform(room.X - station * third * zoom, room.Y);
                g.ScaleTransform(zoom, zoom);
                _sceneOrigin = PointF.Empty;
                PaintSpeech(g, new RectangleF(station * third, 0, third, VoxelOffice.LogicalH), creativeOnly: false, onlyAgent: office[station]);
                _sceneOrigin = null;
                g.Restore(state);
            }
        }
        var creativeIndex = agents.FindIndex(a => a.Id == "creative");
        if (creativeIndex >= 0 && RoomOf(creativeIndex) is { IsEmpty: false } studio && Seen(studio))
        {
            VoxelOffice.RenderCreativeAlcove(g, Inner(studio), agents[creativeIndex], _frame, sky);
            var state = g.Save();
            g.SetClip(studio, CombineMode.Intersect);
            g.TranslateTransform(studio.X, studio.Y);
            g.ScaleTransform(zoom, zoom);
            _sceneOrigin = new PointF(-VoxelOffice.LogicalW, 0);   // her bubble is anchored as if the studio stood right of the office
            PaintSpeech(g, new RectangleF(0, 0, CreativeWidth, VoxelOffice.LogicalH), creativeOnly: true);
            _sceneOrigin = null;
            g.Restore(state);
        }
        if (ShowsTodo && Seen(RoomOf(TodoItem))) PaintOrgScene(g, Inner(RoomOf(TodoItem)));
        if (ShowsPc && Seen(RoomOf(PcItem))) PcPaint.Scene(g, Inner(RoomOf(PcItem)), _pc, _pcHistory, _pcLimits, _frame, sky);
        if (ShowsMac && Seen(RoomOf(MacItem))) PcPaint.MacScene(g, Inner(RoomOf(MacItem)), _mac, _frame, sky);
        foreach (var room in rooms) CutBlocks(g, room, [room]);
    }

    private void PaintScene(Graphics g, int part = -1)
    {
        if (_grid > 0) return;
        if (_side > 0) { PaintSceneSide(g, CurrentSky()); return; }
        if (_columns > 0) { PaintSceneStacked(g, CurrentSky(), part); return; }
        var r = SceneRect;
        var sky = CurrentSky();
        using var clip = Theme.Rounded(r, 10);
        var state = g.Save();
        g.SetClip(clip);
        var rowBlocks = new List<RectangleF>();
        var rowIndex = 3;
        RectangleF RowRoom(int index)
        {
            var b = rowBlocks[Math.Min(index, rowBlocks.Count - 1)];
            return new RectangleF(b.X + 1, SceneOrigin.Y, b.Width - 2, VoxelOffice.LogicalH);
        }
        if (Voxel)
        {
            var third = VoxelOffice.LogicalW / 3;
            var cuts = new List<float> { SceneOrigin.X + third, SceneOrigin.X + 2 * third, SceneOrigin.X + VoxelOffice.LogicalW };
            if (ShowsTodo) cuts.Add(AgentsWidth - Margin);
            if (ShowsPc) cuts.Add(AgentsWidth - Margin + (ShowsTodo ? OrgWidth : 0));
            if (ShowsMac) cuts.Add(AgentsWidth - Margin + (ShowsTodo ? OrgWidth : 0) + (ShowsPc ? PcWidth : 0));
            rowBlocks = Align(Blocks(r, r, cuts.Distinct(), BlockGap));
        }
        var blocked = Voxel && rowBlocks.Count >= 3;
        if (Voxel)
            _voxel.Render(g, new RectangleF(SceneOrigin.X, SceneOrigin.Y, VoxelOffice.LogicalW, VoxelOffice.LogicalH), _agents, _frame, sky,
                blocked ? [RowRoom(0), RowRoom(1), RowRoom(2)] : null);
        else if (_agents.Count > 0)
            _office.Render(g, new Rectangle((int)SceneOrigin.X, (int)SceneOrigin.Y, (_agents.Count > 2 ? PixelOffice.W : 189) * PixelOffice.Zoom, PixelOffice.H * PixelOffice.Zoom), _agents.Where(a => a.Id != "creative").ToArray(), _frame, sky);
        else
            using (var b = new SolidBrush(Theme.Panel)) g.FillRectangle(b, r);

        if (_agents.FirstOrDefault(a => a.Id == "creative") is { } creative)
            // Overlaps the office plate by one logical pixel: each image is rounded separately when scaled, and an
            // exact butt joint leaves a 1 px column of panel background (a dark line) between the two halves of the room.
            VoxelOffice.RenderCreativeAlcove(g, blocked ? RowRoom(rowIndex++) : new RectangleF(SceneOrigin.X + VoxelOffice.LogicalW - 1, SceneOrigin.Y,
                AgentsWidth - Margin * 2 - VoxelOffice.LogicalW - 1, VoxelOffice.LogicalH), creative, _frame, sky);

        // The organizer's corner, then the computer's server room, close the row on the right (same one-pixel overlap).
        if (ShowsTodo)
            PaintOrgScene(g, blocked ? RowRoom(rowIndex++) : new RectangleF(AgentsWidth - Margin - OrgOverlap, SceneOrigin.Y, OrgWidth + OrgOverlap, SceneHeight - 6));
        if (ShowsPc)
            PcPaint.Scene(g, blocked ? RowRoom(rowIndex++) : new RectangleF(AgentsWidth - Margin - 1 + (ShowsTodo ? OrgWidth : 0), SceneOrigin.Y, PcWidth + 1, SceneHeight - 6), _pc, _pcHistory, _pcLimits, _frame, CurrentSky());
        if (ShowsMac)
            PcPaint.MacScene(g, blocked ? RowRoom(rowIndex++) : new RectangleF(AgentsWidth - Margin - 1 + (ShowsTodo ? OrgWidth : 0) + (ShowsPc ? PcWidth : 0), SceneOrigin.Y, MacWidth + 1, SceneHeight - 6), _mac, _frame, CurrentSky());

        if (!Voxel) // the voxel plate already carries the poster text
        {
            PosterText(g, PixelOffice.LeftPoster, ["CÓDIGO", "LIMPO,", "MENTE", "LEVE"]);
            PosterText(g, PixelOffice.RightPoster, ["MENOS", "TOKENS,", "MAIS", "IDEIAS"]);
        }
        PaintSpeech(g);
        g.Restore(state);
        if (blocked) CutBlocks(g, r, rowBlocks);
        else
            using (var pen = new Pen(Line, 2f)) g.DrawPath(pen, clip);

    }

    // Short decorative lines; "|" separates the two lines of a bubble.
    private static readonly Dictionary<string, string[]> Chatter = new()
    {
        ["codex"] = ["rodando os|testes...", "achei o bug!", "compilando...", "mais um|patch!", "refatorando|o modulo", "lendo o|codigo...", "quase la!", "commit|feito!", "um cafe|e ja volto", "cada pixel|no lugar", "ideia nova!", "so mais|um detalhe"],
        ["claude"] = ["pensando...", "boa ideia!", "escrevendo|codigo...", "revisando|o plano", "deixa|comigo!", "testando|uma ideia", "hmm, e se...", "organizando|arquivos", "vamos por|partes...", "um toque|final!", "cafe ajuda!", "olha o gato!"],
        ["antigravity"] = ["decolando...", "sem|gravidade!", "orbitando|o bug", "agente|em campo", "plano|tracado!", "missao|cumprida!", "ajustando|a rota", "quase em|orbita"],
        ["creative"] = ["mais uma|ideia!", "criando|imagens...", "cor no|projeto!", "quadro|a quadro"],
    };


    /// <summary>
    /// Now and then a working character says something short (max. two lines). The two take turns, so bubbles never
    /// overlap; about 3 s on screen every ~12 s. Purely decorative: it does not reflect what the tool is doing.
    /// </summary>
    private void PaintSpeech(Graphics g, RectangleF? bounds = null, bool? creativeOnly = null, int onlyAgent = -1)
    {
        const int period = 96, visible = 26;
        var area = bounds ?? SceneRect;
        for (var i = 0; i < _agents.Count; i++)
        {
            var agent = _agents[i];
            if (onlyAgent >= 0 && i != onlyAgent) continue;
            if (creativeOnly is { } only && (agent.Id == "creative") != only) continue;
            if (agent.State != ActivityState.Working || !Chatter.TryGetValue(agent.Id, out var lines)) continue;
            var t = _frame + i * (period / Math.Max(1, _agents.Count));
            if (t % period >= visible) continue;
            var text = lines[(int)((uint)(t / period * 2654435761u) % (uint)lines.Length)].Split('|');
            // A real font here: the pixel font at this size falls below one screen pixel per dot and turns to mush.
            var speechFont = Theme.Font("mono", 14f, FontStyle.Bold);
            var textW = text.Max(l => g.MeasureString(l, speechFont, 1000, StringFormat.GenericTypographic).Width);
            var w = (float)Math.Ceiling(textW) + 18;
            var h = text.Length * 17 + 10;
            var headX = SceneOrigin.X + (PixelOffice.StationX(i, _agents.Count(a => a.Id != "creative")) + 18) * PixelOffice.Zoom;
            var headY = SceneOrigin.Y + (PixelOffice.FloorY + 7 - 34) * PixelOffice.Zoom;
            if (Voxel || agent.Id == "creative")
            {
                var head = VoxelOffice.HeadAnchor(agent, i);
                (headX, headY) = (SceneOrigin.X + head.X + 22, SceneOrigin.Y + head.Y + 4);
            }
            var x = (float)Math.Round(Math.Clamp(headX - 6, area.X + 4, Math.Max(area.X + 4, area.Right - w - 4)));
            var y = (float)Math.Round(Math.Max(area.Y + 4, headY - h - 4));
            var ink = Color.FromArgb(12, 13, 22);
            var paper = Color.FromArgb(242, 244, 250);
            var old = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.None;
            using (var outline = new SolidBrush(ink))
            {
                g.FillRectangle(outline, x + 2, y, w - 4, h);
                g.FillRectangle(outline, x, y + 2, w, h - 4);
                g.FillRectangle(outline, x + 1, y + 1, w - 2, h - 2);
                g.FillRectangle(outline, x + 6, y + h, 6, 2);   // tail
                g.FillRectangle(outline, x + 6, y + h + 2, 3, 2);
            }
            using (var fill = new SolidBrush(paper))
            {
                g.FillRectangle(fill, x + 2, y + 2, w - 4, h - 4);
                g.FillRectangle(fill, x + 3, y + 1, w - 6, 1);
                g.FillRectangle(fill, x + 1, y + 3, 1, h - 6);
                g.FillRectangle(fill, x + w - 2, y + 3, 1, h - 6);
                g.FillRectangle(fill, x + 3, y + h - 2, w - 6, 1);
                g.FillRectangle(fill, x + 8, y + h - 2, 3, 2);
            }
            g.SmoothingMode = old;
            for (var l = 0; l < text.Length; l++)
                TextOut(g, text[l], speechFont, l == 0 ? ink : Theme.Mix(ink, Theme.Look(agent.Id).Accent, 0.45f), x + 7, y + 4 + l * 17);
        }
    }

    private void PosterText(Graphics g, Rectangle poster, string[] lines)
    {
        var px = SceneOrigin.X + poster.X * PixelOffice.Zoom;
        var py = SceneOrigin.Y + poster.Y * PixelOffice.Zoom;
        var w = poster.Width * PixelOffice.Zoom;
        for (var i = 0; i < lines.Length; i++)
        {
            var posterFont = Theme.Font("mono", 11f, FontStyle.Bold);
            var lw = g.MeasureString(lines[i], posterFont).Width;
            TextOut(g, lines[i], posterFont, Color.FromArgb(34, 38, 50), px + (w - lw) / 2, py + 8 + i * 12);
        }
    }

    /// <summary>Beyond one missed sample of the Claude app (~15 min), the card shows the age of its number.</summary>
    private static readonly TimeSpan ClaudeSampleAge = ReadingLine.ClaudeFresh;

    private static string ShortName(AgentStatus agent) => agent.Name.Replace(" Code", "");

    /// <summary>
    /// The window shown in the card: the one the user picked by clicking, otherwise the one that will block first.
    /// </summary>
    private (LimitWindow? Main, WindowKind Kind, bool HasBoth) Pick(AgentStatus agent)
    {
        if (agent.Id == "creative") return (agent.Quota.Find(WindowKind.Monthly), WindowKind.Monthly, false);
        var five = agent.Quota.Find(WindowKind.FiveHour);
        var week = agent.Quota.Find(WindowKind.Weekly);
        // Antigravity versions without quota groups report one fraction per model, with no 5-hour/weekly split.
        if (agent.Id == "antigravity" && five is null && week is null) return (ModelChoice.Current(agent), WindowKind.Other, false);
        var both = five is not null && week is not null;
        if (_view.TryGetValue(agent.Id, out var chosen) && both) return (chosen == WindowKind.Weekly ? week : five, chosen, true);
        // A renewed window stays on the card until a newer reading confirms it (or at least one hour), so the renewal
        // is always visible instead of an old percentage.
        var justRenewed = new[] { five, week }.FirstOrDefault(w => w is { Renewed: true, RenewedAt: { } at } &&
            (agent.Quota.UpdatedAt is not { } read || at > read || DateTimeOffset.Now - at < TimeSpan.FromHours(1)));
        if (justRenewed is not null) return (justRenewed, justRenewed.Kind, both);
        if (five is null && week is null) return (null, WindowKind.Weekly, false);
        if (five is null) return (week, WindowKind.Weekly, false);
        if (week is null) return (five, WindowKind.FiveHour, false);
        // One waiting for a new reading does not take the place of the one that is valid.
        if (five.Waiting != week.Waiting) return five.Waiting ? (week, WindowKind.Weekly, true) : (five, WindowKind.FiveHour, true);
        return week.RemainingPercent < five.RemainingPercent ? (week, WindowKind.Weekly, true) : (five, WindowKind.FiveHour, true);
    }

    private void PaintCard(Graphics g, AgentStatus agent, int index)
    {
        var look = Theme.Look(agent.Id);
        var r = CardRect(index);
        var now = DateTimeOffset.Now;
        var hovered = _hover == $"card{index}" || _hover == $"info{index}";

        Theme.PaintCardFrame(g, r, look.Accent, hovered);

        if (index == CompactIndex) { PaintCompactCard(g, agent, look, r, now); return; }

        PaintToolIcon(g, agent.Id, look, r.X + 18, r.Y + 20);
        Theme.PaintCardTitle(g, CardCatalog.Title(agent.Id, agent.Name), r, _hover == $"info{index}");
        PaintStatus(g, agent, look, StatusRect(index), hovered);

        using (var line = new Pen(Line, Theme.Modern ? 1f : 2f)) g.DrawLine(line, r.X + 18, r.Y + Theme.CardRuleY, r.Right - 18, r.Y + Theme.CardRuleY);
        var body = g.Save();
        g.TranslateTransform(0, -Theme.BodyLift);
        try { PaintCardBody(g, agent, look, r, now); }
        finally { g.Restore(body); }
    }

    /// <summary>Everything under the card's header.</summary>
    private void PaintCardBody(Graphics g, AgentStatus agent, Theme.AgentLook look, RectangleF r, DateTimeOffset now)
    {
        var (main, kind, hasBoth) = Pick(agent);
        var resetBox = Theme.FooterBox(r);
        if (agent.Id == "antigravity")
        {
            PaintAntigravityQuota(g, agent, main, kind, look, r, resetBox, now);
            return;
        }

        var x = r.X + 20;
        var right = r.Right - 20;
        var stale = (agent.Quota.Stale || main?.Waiting == true) && main?.Renewed != true;
        var noData = agent.Quota.Windows.Count == 0;
        var labelColor = Color.FromArgb(209, 221, 240);
        var expired = WindowExpired(main, now);

        if (hasBoth)
        {
            var header = Theme.Font("mono", 13f, FontStyle.Bold);
            Theme.OnBaseline(g, "Período", header, labelColor, x, r.Y + TitleBaseline - 2);
            Theme.OnBaselineRight(g, "Usado", header, QuotaUsedInk, right - QuotaValueGap, r.Y + TitleBaseline - 2);
            Theme.OnBaselineRight(g, "Restante", header, QuotaLeftInk, right, r.Y + TitleBaseline - 2);
            PaintQuotaRow(g, new RectangleF(x, r.Y + 110, right - x, 38), "Semanal",
                agent.Quota.Find(WindowKind.Weekly), kind == WindowKind.Weekly, agent.Quota.Stale, true, look, now);
            PaintQuotaRow(g, new RectangleF(x, r.Y + 153, right - x, 38), "5 horas",
                agent.Quota.Find(WindowKind.FiveHour), kind == WindowKind.FiveHour, agent.Quota.Stale, true, look, now);
        }
        else
        {
            var label = kind switch
            {
                WindowKind.Monthly => main?.Label == "Ciclo" ? "Uso do ciclo" : "Uso mensal",
                WindowKind.FiveHour => "Uso de 5 horas",
                WindowKind.Weekly => "Uso semanal",
                _ => "Uso por modelo"
            };
            PaintQuotaRow(g, new RectangleF(x, r.Y + 91, right - x, 77), label, main,
                true, agent.Quota.Stale, false, look, now);
            if (agent.Id == "creative")
            {
                var badgeText = $"‹ {CreditChoice.Index + 1}/{CreditChoice.Options.Count} ›";
                PaintSmallBadge(g, badgeText, Theme.Font("mono", 11.5f, FontStyle.Bold), look.Accent, right, r.Y + (Theme.Modern ? 87 : 90), alignRight: true);
            }
        }

        var paceBadgeW = !expired && !stale && !(agent.Id == "creative" && agent.Quota.AlertSevere) && main?.PaceDelta(now) is { } delta
            ? PaintSmallBadge(g, PaceText(main, delta), Theme.Font("mono", 12f, FontStyle.Bold),
                PaceTint(main, delta), right, r.Y + (hasBoth ? 198 : 177), alignRight: true) + 6
            : 0;

        if (agent.Id == "creative")
        {
            var figures = agent.Quota.Credits;
            // Same order as the other cards: when it was read, then what there is. A failed reading keeps the
            // last balance in sight and says so on the reading line.
            var (reading, old) = ReadingLine.Of("creative", agent.Quota, now, stale);
            var failed = agent.Quota.AlertSevere && figures is not null && agent.Quota.UpdatedAt is not null;
            var first = agent.Quota.UpdatedAt is null ? "CLIQUE PARA CONECTAR" : failed
                ? (agent.Quota.Alert!.Contains("RECONECTE", StringComparison.Ordinal) ? "RECONECTE · " : "SITE MUDOU? · ") + reading.Replace("LEITURA ", "") : reading;
            // "SALDO 30.000 · VENCE EM 3 DIAS": what is there stays in sight; how much of it expires is in the details.
            var second = !failed && agent.Quota.Alert is { } alert
                ? (figures is not null && !agent.Quota.AlertSevere ? $"SALDO {CreditFigures.N(figures.Available)} · {alert.Split(" · ")[0]}" : alert)
                : figures is null ? (agent.Quota.UpdatedAt is null ? "E CONFIGURAR O CICLO" : "SEM LEITURA DO SALDO")
                : figures.UsedLine is null ? figures.AvailableLine + " · CONFIGURE"
                : figures.UsedUnconfirmed ? $"SALDO {CreditFigures.N(figures.Available)} · USO A CONFIRMAR" : figures.CardLine;
            var font = Theme.Font("mono", 13f, FontStyle.Bold);
            var soft = !failed && agent.Quota.Alert is not null ? (agent.Quota.AlertSevere ? CreditAlertRed : Theme.Amber)
                : figures?.UsedLine is null ? Theme.Amber : old ? Theme.Amber : Color.FromArgb(244, 248, 255);
            Theme.OnBaseline(g, first, font, failed ? CreditAlertRed : old ? Theme.Amber : labelColor, x, r.Y + InfoBaseline, right - x - paceBadgeW);
            Theme.OnBaseline(g, second, font, soft, x, r.Y + InfoBaseline + InfoStep, right - x);
        }
        else
        {
            var (freshness, aged) = ReadingLine.Of(agent.Id, agent.Quota, now, stale);
            var width = right - x - paceBadgeW;
            // Same size as the other info lines (RESETS, DISPONÍVEIS, USADOS): 13 px in every card.
            var font = Theme.Font("mono", 13f, FontStyle.Bold);
            Theme.OnBaseline(g, freshness, font, ReadingLine.Failed(agent.Quota) ? FailedInk : stale || aged ? Theme.Amber : labelColor, x,
                r.Y + (hasBoth ? InfoBaseline + InfoStep - 1 : InfoBaseline), width);

            // A model's own limit goes on the right of the same line.
            var modelRoom = 0f;
            if (!hasBoth && agent.Quota.Windows.FirstOrDefault(w => w.Model is not null && (w.ResetsAt is null || w.ResetsAt > now)) is { } model)
            {
                var modelText = $"{model.Model!.ToUpperInvariant()} {model.UsedRounded}%";
                modelRoom = Theme.TextWidth(g, modelText, font) + 10;
                Theme.OnBaselineRight(g, modelText, font, model.UsedUp ? Theme.Red : labelColor, right, r.Y + InfoBaseline + InfoStep);
            }
            if (agent.Quota.Resets is { } resets)
            {
                // One that ended does not count; an old or estimated count says so, in amber.
                var room = right - x - modelRoom;
                var words = resets.CardWords(now, agent.Quota.UpdatedAt);
                var text = words.FirstOrDefault(t => Theme.TextWidth(g, t, font) <= room) ?? words[^1];
                var ink = resets.Left(now) == 0 ? labelColor : resets.UsedAt is null && resets.OldReading(now, agent.Quota.UpdatedAt) is null ? Theme.Green : Theme.Amber;
                // When both quota rows use the available height, account reset counts are still in the card tooltip.
                if (!hasBoth) Theme.OnBaseline(g, text, font, ink, x, r.Y + InfoBaseline + InfoStep, room + 2);   // +2: rounding must not trim it
            }
        }

        // "RENOVA · SEM" was read as "renova sem"; the period is spelled out (the label shrinks when needed).
        var heading = hasBoth ? (kind == WindowKind.Weekly ? "RENOVA · SEMANAL" : "RENOVA · 5 HORAS") : "RENOVA EM";
        // with a failed reading the reason is said once (reading line); the box stays neutral ("--").
        PaintResetBox(g, resetBox, main, noData && !ReadingLine.Failed(agent.Quota), expired, stale, look, now, heading);
    }

    /// <summary>Soft red of "LEITURA FALHOU".</summary>
    private static Color FailedInk => Theme.Mix(Theme.Red, Color.White, 0.25f);

    private static bool WindowExpired(LimitWindow? quota, DateTimeOffset now) =>
        quota is { ResetsAt: { } at, ResetEstimated: false, Renewed: false } && at <= now;

    private static readonly Color QuotaUsedInk = Color.FromArgb(255, 146, 156);
    private static readonly Color CreditAlertRed = Color.FromArgb(255, 120, 120);
    private static readonly Color QuotaLeftInk = Color.FromArgb(132, 237, 174);
    private const int QuotaValueGap = 89;

    // one vertical rhythm for the card body, by
    // baseline. Title 105 · Usado 128 · Restante 150 · bar 160–168 (its pace tick 156–172, 6 px under the numbers) ·
    // info lines 191 and 213 · foot box 228. Labels and numbers of a line share the baseline; every number is 20 px.
    private const float TitleBaseline = 105, InfoBaseline = 191, InfoStep = 22;

    private static void PaintQuotaRow(Graphics g, RectangleF row, string label, LimitWindow? quota,
        bool active, bool stale, bool compact, Theme.AgentLook look, DateTimeOffset now)
    {
        var soft = Color.FromArgb(204, 216, 237);
        var heading = active ? Theme.Mix(look.Accent, Color.White, 0.55f) : soft;
        var labelFont = Theme.Font("mono", 15f, FontStyle.Bold);
        // compact (both periods): label and numbers on one line, bar under it. Otherwise: title, Usado, Restante, bar.
        var lineBase = compact ? row.Y + 19 : row.Y + TitleBaseline - 91;
        Theme.OnBaseline(g, label, labelFont, heading, row.X, lineBase);
        if (compact && active)
        {
            using var mark = new SolidBrush(look.Accent);
            g.FillRectangle(mark, row.X - 6, row.Y + 5, 2, row.Height - 8);
        }

        var expired = WindowExpired(quota, now);
        stale = (stale || quota?.Waiting == true) && quota?.Renewed != true;
        var barHeight = compact ? 7 : 8;
        var bar = new RectangleF(row.X, row.Bottom - barHeight, row.Width, barHeight);
        PaintQuotaBar(g, bar, expired ? null : quota, stale, now);

        if (quota is null || expired)
        {
            var message = expired ? "Aguardando leitura" : "Sem leitura";
            Theme.OnBaselineRight(g, message, Theme.Font("mono", 14f, FontStyle.Bold), Theme.Amber, row.Right, compact ? lineBase : row.Y + 59);
            return;
        }

        // Moderno: percentages 2 px smaller, rows further apart, no rule between.
        var font = Theme.Font("mono", Theme.Modern ? 18f : 20f, FontStyle.Bold);
        var used = $"{quota.UsedRounded}%";
        var remaining = $"{quota.RemainingPercent}%";
        var usedColor = stale ? Theme.Amber : QuotaUsedInk;
        var leftColor = stale ? Theme.Amber : quota.RemainingPercent == 0 ? soft : QuotaLeftInk;
        if (compact)
        {
            Theme.OnBaselineRight(g, used, font, usedColor, row.Right - QuotaValueGap, lineBase);
            Theme.OnBaselineRight(g, remaining, font, leftColor, row.Right, lineBase);
        }
        else if (Theme.Modern)
        {
            var rowFont = Theme.Font("mono", 14f, FontStyle.Bold);
            // Baselines 38 and 58: 4+ units above the pace tick's top (about row.Y + 62).
            Theme.OnBaseline(g, "Usado", rowFont, soft, row.X, row.Y + 38);
            Theme.OnBaseline(g, "Restante", rowFont, soft, row.X, row.Y + 58);
            Theme.OnBaselineRight(g, used, font, usedColor, row.Right, row.Y + 38);
            Theme.OnBaselineRight(g, remaining, font, leftColor, row.Right, row.Y + 58);
        }
        else
        {
            Theme.OnBaseline(g, "Usado", labelFont, soft, row.X, row.Y + 37);
            Theme.OnBaseline(g, "Restante", labelFont, soft, row.X, row.Y + 59);
            Theme.OnBaselineRight(g, used, font, usedColor, row.Right, row.Y + 37);
            Theme.OnBaselineRight(g, remaining, font, leftColor, row.Right, row.Y + 59);
            using var rule = new Pen(Line);
            g.DrawLine(rule, row.X, row.Y + 41.5f, row.Right, row.Y + 41.5f);
        }
    }

    private static void PaintQuotaBar(Graphics g, RectangleF bar, LimitWindow? quota, bool stale, DateTimeOffset now, bool showPace = true)
    {
        using var track = Theme.Rounded(bar, bar.Height / 2);
        if (quota is null)
        {
            using var empty = new SolidBrush(Color.FromArgb(35, 45, 65));
            g.FillPath(empty, track);
            return;
        }

        using var remaining = new SolidBrush(stale ? Color.FromArgb(45, 71, 66) : Color.FromArgb(82, 194, 133));
        using var used = new SolidBrush(stale ? Color.FromArgb(125, 77, 91) : Color.FromArgb(234, 113, 136));
        g.FillPath(remaining, track);
        if (quota.UsedRounded > 0)
        {
            var clip = g.Save();
            g.SetClip(track, CombineMode.Intersect);
            g.FillRectangle(used, bar.X, bar.Y, bar.Width * quota.UsedRounded / 100f, bar.Height);
            g.Restore(clip);
        }

        if (showPace && !stale && quota.PacePercent(now) is { } pace && quota.PaceDelta(now) is { } delta)
        {
            // The ideal-pace tick: white with a dark outline and a little taller than the bar, so it reads on
            // the green and on the pink part alike (in the pace colour it vanished into the green whenever usage was on pace).
            // Flush with the end when it is nearly there: no sliver of the bar left outside the tick.
            var marker = (float)Math.Round(bar.X + bar.Width * (float)pace / 100f);
            var usedEnd = bar.Left + bar.Width * quota.UsedRounded / 100f;
            if (delta > 0 && usedEnd > marker)
            {
                var clip = g.Save();
                g.SetClip(track, CombineMode.Intersect);
                using var above = new SolidBrush(Color.FromArgb(177, 54, 76));
                g.FillRectangle(above, marker, bar.Top, usedEnd - marker, bar.Height);
                g.Restore(clip);
            }
            if (marker - bar.X < 4f) marker = bar.X + 1.25f; else if (bar.Right - marker < 4f) marker = bar.Right - 1.25f;
            var reach = bar.Height >= 8 ? 4f : 3f;
            using var border = new Pen(Color.FromArgb(6, 10, 17), 5.5f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            using var ink = new Pen(Color.FromArgb(248, 250, 255), 2.5f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            g.DrawLine(border, marker, bar.Top - reach, marker, bar.Bottom + reach);
            g.DrawLine(ink, marker, bar.Top - reach, marker, bar.Bottom + reach);
        }
    }

    private const int AntigravityVisibleRows = 3;

    private static string AntigravityGroupKey(LimitWindow window) => window.Group ?? window.Label;

    private static string AntigravityGroupLabel(string group) => group.Equals("Gemini 4 Argon", StringComparison.OrdinalIgnoreCase) ? "Argon" : group;

    // There is room for three legible rows. When the provider adds groups, the list follows the current selection.
    private static IGrouping<string, LimitWindow>[] AntigravityGroups(AgentStatus agent)
    {
        var groups = (agent.AllWindows ?? agent.Quota.Windows).GroupBy(AntigravityGroupKey).ToArray();
        var selection = agent.Quota.Windows.FirstOrDefault() is { } shown ? AntigravityGroupKey(shown) : ModelChoice.Off(agent) ? ModelChoice.Current() : null;
        var selected = selection is null ? -1 : Array.FindIndex(groups, group => group.Key == selection);
        return groups.Skip(Math.Clamp(selected - 1, 0, Math.Max(0, groups.Length - AntigravityVisibleRows)))
            .Take(AntigravityVisibleRows).ToArray();
    }

    /// <summary>Between the title and the info lines, where the other cards have Usado, Restante and the bar.</summary>
    private static RectangleF AntigravityRow(RectangleF card, int row, int rows)
    {
        var height = rows >= AntigravityVisibleRows ? 20 : 25;
        return new(card.X + 17, card.Y + 116 + row * height, card.Width - 34, height);
    }

    private static void PaintAntigravityQuota(Graphics g, AgentStatus agent, LimitWindow? main, WindowKind kind,
        Theme.AgentLook look, RectangleF card, RectangleF resetBox, DateTimeOffset now)
    {
        var x = card.X + 20;
        var right = card.Right - 20;
        // A group the service switched off has no window of its own: the list goes on with the weekly numbers of the others.
        var off = main is null && ModelChoice.Off(agent);
        if (off) kind = agent.AllWindows!.Any(w => w.Kind == WindowKind.Weekly) ? WindowKind.Weekly : agent.AllWindows![0].Kind;
        var period = kind == WindowKind.Weekly ? "Uso semanal" : kind == WindowKind.FiveHour ? "Uso de 5 horas" : "Uso por modelo";
        var labelColor = Color.FromArgb(209, 221, 240);
        var strong = Color.FromArgb(246, 250, 255);
        var expired = main is { ResetsAt: { } at, ResetEstimated: false, Renewed: false } && at <= now;
        var stale = (agent.Quota.Stale || main?.Waiting == true) && main?.Renewed != true;
        // title on top, then the groups, then the reading line with the
        // pace badge, in the same places as Codex, Claude and Criativos. The subtitle became the header of the numbers.
        var periodFont = Theme.Font("mono", 15f, FontStyle.Bold);
        var groups = AntigravityGroups(agent);
        // Three rows end lower than the other cards' bar: the reading line and its badge step down with them.
        var lower = groups.Length >= AntigravityVisibleRows ? 6 : 0;
        var badge = !stale && !expired && main?.PaceDelta(now) is { } delta
            ? PaintSmallBadge(g, PaceText(main, delta), Theme.Font("mono", 12f, FontStyle.Bold), PaceTint(main, delta), right, card.Y + 177 + lower, alignRight: true) + 6
            : 0;
        var (reading, old) = ReadingLine.Of(agent.Id, agent.Quota, now, stale);
        Theme.OnBaseline(g, reading, Theme.Font("mono", 13f, FontStyle.Bold), ReadingLine.Failed(agent.Quota) ? FailedInk : old ? Theme.Amber : labelColor, x, card.Y + InfoBaseline + lower, right - x - badge);
        Theme.OnBaseline(g, period, periodFont, Theme.Mix(look.Accent, Color.White, 0.55f), x, card.Y + TitleBaseline);

        // the numbers are what is LEFT, per quota group (Gemini / Claude e GPT) — "Saldo por modelo" misled.
        var summary = off ? "Indisponível" : main is null ? "Sem leitura" : main.Renewed ? "Renovada" : expired ? "Aguardando" : "Restante";
        Theme.OnBaselineRight(g, summary, Theme.Font("mono", 14f, FontStyle.Bold), main is null || stale || expired ? Theme.Amber : Color.FromArgb(204, 216, 237), right, card.Y + TitleBaseline);

        var selected = main is not null ? AntigravityGroupKey(main) : off ? ModelChoice.Current() : null;
        // Group names and numbers at the sizes of the other cards' rows (labels 15 px, values 20 px), .
        var nameFont = Theme.Font("mono", 15f, FontStyle.Bold);
        var valueFont = Theme.Font("mono", groups.Length >= AntigravityVisibleRows || Theme.Modern ? 18f : 20f, FontStyle.Bold);
        var nameWidth = Math.Min(card.Width - 126, Math.Max(128, card.Width * 0.51f));
        using var separator = new Pen(Color.FromArgb(48, 59, 81));
        for (var i = 0; i < groups.Length; i++)
        {
            var group = groups[i];
            var row = AntigravityRow(card, i, groups.Length);
            var active = group.Key == selected;
            var unavailable = group.All(w => w.Unavailable);
            var window = group.Where(w => w.Kind == kind && !w.Unavailable).OrderBy(w => w.RemainingPercent).FirstOrDefault();
            // A window whose reset already passed is full again (Antigravity closed, nothing read since): 100%, not "—".
            if (window is { ResetsAt: { } reset, ResetEstimated: false, Renewed: false } && reset <= now)
                window = window with { UsedPercent = 0, Renewed = true, RenewedAt = reset };
            if (i > 0) g.DrawLine(separator, row.Left, row.Top, row.Right, row.Top);
            if (active)
            {
                using var band = new SolidBrush(Color.FromArgb(29, look.Accent));
                using var mark = new SolidBrush(look.Accent);
                g.FillRectangle(band, row.X, row.Y + 1, row.Width, row.Height - 2);
                g.FillRectangle(mark, row.Left, row.Top + 3, 3, row.Height - 6);
            }

            var label = AntigravityGroupLabel(group.Key);
            var labelFont = Theme.TextWidth(g, label, nameFont) <= nameWidth - 12 ? nameFont : Theme.Font("mono", 13f, FontStyle.Bold);
            // Name and number share the row's baseline (the number used to sit 1–2 px higher than the name).
            var rowBase = row.Y + row.Height / 2 + 5.5f;
            Theme.OnBaseline(g, label, labelFont, active ? Theme.Mix(look.Accent, Color.White, 0.68f) : labelColor, row.X + 9, rowBase, nameWidth - 12);

            var track = new RectangleF(row.X + nameWidth, row.Y + row.Height / 2 - 3, row.Width - nameWidth - 64, 6);
            var staleReading = (agent.Quota.Stale || window?.Waiting == true) && window?.Renewed != true;
            PaintQuotaBar(g, track, window, staleReading, now, showPace: active);
            var ink = window is null || window.RemainingPercent == 0 ? labelColor : staleReading ? Theme.Amber : QuotaLeftInk;
            if (unavailable) Theme.OnBaselineRight(g, "indisp.", Theme.Font("mono", 13f, FontStyle.Bold), labelColor, right, rowBase);
            else Theme.OnBaselineRight(g, window is null ? "—" : $"{window.RemainingPercent}%", valueFont, ink, right, rowBase + 1);
        }
        PaintResetBox(g, resetBox, main, groups.Length == 0 && !ReadingLine.Failed(agent.Quota), expired, stale, look, now);
    }

    private static float PaintSmallBadge(Graphics g, string text, Font font, Color accent, float anchorX, float y, bool alignRight, float maxWidth = 220f)
    {
        using var fmt = (StringFormat)StringFormat.GenericTypographic.Clone();
        fmt.Trimming = StringTrimming.EllipsisCharacter;
        fmt.FormatFlags = StringFormatFlags.NoWrap;
        fmt.LineAlignment = StringAlignment.Center;
        var measured = g.MeasureString(text, font, 1000, fmt);
        var w = Math.Min(maxWidth, (float)Math.Ceiling(measured.Width) + 16f);
        var h = 19f;
        var bx = alignRight ? anchorX - w : anchorX;
        var rect = new RectangleF(bx, y, w, h);
        using (var path = Theme.Rounded(rect, 5.5f))
        {
            using var fill = new SolidBrush(Color.FromArgb(30, accent));
            g.FillPath(fill, path);
            using var pen = new Pen(Color.FromArgb(115, accent), 1.2f);
            g.DrawPath(pen, path);
        }
        using var brush = new SolidBrush(Theme.Mix(accent, Color.White, 0.25f));
        g.DrawString(text, font, brush, new RectangleF(bx + 7f, y + 0.5f, Math.Max(10f, w - 12f), h - 1f), fmt);
        return w;
    }

    private static readonly Lazy<Image> CodexLogo = new(() => LoadLogo("codex-logo.png"));
    private static readonly Lazy<Image> ClaudeLogo = new(() => LoadLogo("claude-logo.png"));
    private static readonly Lazy<Image> AntigravityLogo = new(() => LoadLogo("antigravity-logo.png"));

    private static readonly Lazy<Image> MagnificLogo = new(() => LoadLogo("magnific-logo.png"));
    private static readonly Lazy<Image> HiggsfieldLogo = new(() => LoadLogo("higgsfield-logo.png"));
    // Flow has no icon file: a dark tile with a film frame and a play mark, drawn once.
    private static readonly Lazy<Image> FlowLogo = new(() =>
    {
        var bmp = new Bitmap(128, 128);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Color.FromArgb(16, 24, 48));
        var accent = Color.FromArgb(138, 180, 255);
        using (var frame = Theme.Rounded(new RectangleF(22, 30, 84, 68), 14))
        using (var pen = new Pen(accent, 8f)) g.DrawPath(pen, frame);
        using var play = new SolidBrush(accent);
        g.FillPolygon(play, new[] { new PointF(52, 46), new PointF(82, 64), new PointF(52, 82) });
        return bmp;
    });

    private static readonly Dictionary<string, Image> ServiceTiles = [];

    /// <summary>
    /// Services without a logo file: a dark tile with the service's letters in its colour (ElevenLabs: its two bars).
    /// Drawn once per service, at 128 px like the logo files.
    /// </summary>
    internal static Image ServiceTile(string id)
    {
        if (CreativeLogos.Get(id) is { } official) return official;   // the official icon when there is one
        lock (ServiceTiles)
        {
            if (ServiceTiles.TryGetValue(id, out var cached)) return cached;
            var service = CreditChoice.Service(id);
            var bmp = new Bitmap(128, 128);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                g.Clear(Color.FromArgb(18, 22, 40));
                using var accent = new SolidBrush(service.Accent);
                if (id == "elevenlabs")
                {
                    using var left = Theme.Rounded(new RectangleF(40, 28, 16, 72), 4);
                    using var right = Theme.Rounded(new RectangleF(72, 28, 16, 72), 4);
                    g.FillPath(accent, left); g.FillPath(accent, right);
                }
                else
                {
                    using var font = new Font("Segoe UI", service.Short.Length > 1 ? 48 : 64, FontStyle.Bold, GraphicsUnit.Pixel);
                    using var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
                    g.DrawString(service.Short, font, accent, new RectangleF(0, 2, 128, 128), format);
                }
            }
            ServiceTiles[id] = bmp;
            return bmp;
        }
    }

    internal static Image? LogoFor(string id) => id switch
    {
        "codex" => CodexLogo.Value, "claude" => ClaudeLogo.Value, "antigravity" => AntigravityLogo.Value,
        "creative" => CreativeLogos.Get(CreditChoice.Selected) ?? CreditChoice.Selected switch
        {
            "higgsfield" => HiggsfieldLogo.Value, "flow" => FlowLogo.Value, "magnific" => MagnificLogo.Value,
            var other => ServiceTile(other)
        },
        _ => null
    };

    /// <summary>
    /// Tool logo in a rounded tile. Codex, Claude and Antigravity marks sit on a white tile; the Magnific and
    /// Higgsfield icons are full tiles with their own background (black / lime), so they fill it.
    /// </summary>
    internal static void PaintLogoTile(Graphics g, string id, RectangleF box, float radius, float inset)
    {
        if (LogoFor(id) is not { } logo) return;
        // The creative icons fill their tile: drawn with smooth corners, not cut by a clip region.
        if (id == "creative") { CreativeLogos.DrawRounded(g, logo, box, radius); return; }
        var saved = g.Save();
        using var tile = Theme.Rounded(box, radius);
        var fullBleed = id == "creative";
        if (!fullBleed)
            using (var white = new SolidBrush(Color.FromArgb(248, 248, 248))) g.FillPath(white, tile);
        g.SetClip(tile, CombineMode.Intersect);
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        // The service icons carry their own rounded corners: draw them slightly larger so the clip hides the edge.
        g.DrawImage(logo, fullBleed ? RectangleF.Inflate(box, 1, 1) : RectangleF.Inflate(box, -inset, -inset));
        g.Restore(saved);
    }

    internal static Image LoadLogo(string name)
    {
        var assembly = typeof(MonitorForm).Assembly;
        var resource = assembly.GetManifestResourceNames().Single(n => n.EndsWith("." + name, StringComparison.Ordinal));
        using var stream = assembly.GetManifestResourceStream(resource)!;
        using var source = Image.FromStream(stream);
        return new Bitmap(source);
    }

    private static void PaintToolIcon(Graphics g, string id, Theme.AgentLook look, float x, float y)
    {
        var box = new RectangleF(x, y, 44, 44);
        if (id is "codex" or "antigravity" or "claude" or "creative")
        {
            PaintLogoTile(g, id, box, 9, 3);
            return;
        }
        switch (id)
        {
            case "codex":
                using (var path = Theme.Rounded(box, 7))
                {
                    using var fill = new SolidBrush(Color.FromArgb(20, look.Accent));
                    g.FillPath(fill, path);
                    using var pen = new Pen(look.Accent, 3f);
                    g.DrawPath(pen, path);
                }
                PixelFont.Draw(g, ">_", x + 9, y + 12, 3, look.Accent, 1, bold: true);
                break;
            case "antigravity":
                var colors = new[] { Color.FromArgb(66, 133, 244), Color.FromArgb(234, 67, 53), Color.FromArgb(251, 188, 5), Color.FromArgb(52, 168, 83) };
                for (var i = 0; i < 4; i++)
                {
                    using var brush = new SolidBrush(colors[i]);
                    g.FillRectangle(brush, x + 7 + i * 8, y + 34 - i * 6, 7, 7 + i * 6);
                }
                PixelFont.Draw(g, "A", x + 13, y + 3, 3, look.Accent, 1, bold: true);
                break;
            case "claude":
                // Sparkle: eight thick rays of alternating length.
                var cx = x + 22; var cy = y + 22;
                using (var pen = new Pen(look.Accent, 4f) { StartCap = LineCap.Flat, EndCap = LineCap.Square })
                    for (var i = 0; i < 8; i++)
                    {
                        var a = i * Math.PI / 4 + Math.PI / 8;
                        var len = i % 2 == 0 ? 21f : 15f;
                        g.DrawLine(pen, cx, cy, cx + (float)Math.Cos(a) * len, cy + (float)Math.Sin(a) * len);
                    }
                break;
            default:
                using (var path = Theme.Rounded(box, 7))
                using (var pen = new Pen(look.Accent, 3f)) g.DrawPath(pen, path);
                PixelFont.Draw(g, id[..1].ToUpperInvariant(), x + 15, y + 12, 3, look.Accent);
                break;
        }
    }

    /// <summary>Folded card: logo, state, a vertical usage bar and the percentage. Click unfolds it.</summary>
    private void PaintCompactCard(Graphics g, AgentStatus agent, Theme.AgentLook look, RectangleF r, DateTimeOffset now)
    {
        var cx = r.X + r.Width / 2;
        PaintToolIcon(g, agent.Id, look, cx - 22, r.Y + 18);

        var stateColor = agent.State switch
        {
            ActivityState.Working => look.Accent, ActivityState.Waiting => Theme.Amber, ActivityState.Idle => look.Accent, _ => Theme.TextFaint
        };
        var state = StateText.Label(agent.State).ToUpperInvariant();
        var stateFont = Theme.Font("mono", 10.5f, FontStyle.Bold);
        var stateWidth = g.MeasureString(state, stateFont).Width;
        TextOut(g, state, stateFont, stateColor, cx - stateWidth / 2, r.Y + 68);

        var (main, _, _) = Pick(agent);
        var stale = agent.Quota.Stale || main?.Waiting == true;
        var track = new RectangleF(cx - 6, r.Y + 96, 12, 132);
        using (var trackPath = Theme.Rounded(track, 6))
        using (var back = new SolidBrush(Color.FromArgb(30, 36, 54)))
            g.FillPath(back, trackPath);
        var used = main?.UsedRounded ?? 0;
        if (main is not null && used > 0)
        {
            var color = stale ? Theme.Mix(look.Accent, Theme.TextFaint, 0.55f) : used >= 90 ? Theme.Red : look.Accent;
            var fill = new RectangleF(track.X, track.Bottom - Math.Max(12, track.Height * used / 100f), track.Width, Math.Max(12, track.Height * used / 100f));
            using var fillPath = Theme.Rounded(fill, 6);
            using var brush = new SolidBrush(color);
            g.FillPath(brush, fillPath);
        }

        var text = main is null ? "--" : $"{used}%";
        var textColor = main is null || stale ? Theme.TextDim : used >= 90 ? Theme.Red : Color.FromArgb(246, 248, 252);
        PixelFont.Draw(g, text, cx - PixelFont.Measure(text, 2, 2, bold: true) / 2, r.Y + 240, 2, textColor, 2, bold: true);
        var hint = Theme.Font("mono", 10.5f);
        var hintText = "abrir ›";
        TextOut(g, hintText, hint, Theme.Mix(look.Accent, Theme.TextFaint, 0.4f), cx - g.MeasureString(hintText, hint).Width / 2, r.Y + 266);
    }

    private void PaintStatus(Graphics g, AgentStatus agent, Theme.AgentLook look, RectangleF area, bool hovered = false)
    {
        var text = agent.Id == "creative" ? CreditChoice.Label
            : agent.Phase == ClaudeIntegration.OutsidePhase ? "Uso fora daqui"
            : Theme.CardStatusLabel(StateText.Label(agent.State)) + (agent.StateEstimated ? " ~" : "");
        var dot = agent.State switch
        {
            ActivityState.Working => Theme.Mix(look.Accent, Color.FromArgb(255, 60, 40), agent.Id == "claude" ? 0.5f : 0f),
            ActivityState.Waiting => Theme.Amber,
            ActivityState.Idle => look.Accent,
            _ => Theme.TextFaint
        };
        var pulse = agent.State == ActivityState.Working ? (float)(0.5 + 0.5 * Math.Sin(_frame * 0.45)) : 0;
        Theme.PaintCardStatus(g, area, text, look.Accent, dot, pulse, Theme.CardSurface(hovered));
    }

    private static void PaintResetBox(Graphics g, RectangleF box, LimitWindow? w, bool noData, bool expired, bool stale,
        Theme.AgentLook look, DateTimeOffset now, string heading = "RENOVA EM")
    {
        if (!Theme.PaintModernFooterBox(g, box))
        using (var path = Theme.Rounded(box, 10))
        {
            var background = Color.FromArgb(17, 27, 43);
            using var fill = new SolidBrush(Theme.Mix(background, look.Accent, 0.075f));
            g.FillPath(fill, path);
            using var pen = new Pen(Theme.Mix(Color.FromArgb(58, 70, 104), look.Accent, 0.30f), 2f);
            g.DrawPath(pen, path);
        }
        var cx = box.X + Theme.FooterIconX; var cy = box.Y + box.Height / 2;
        if (!(Theme.Modern && Icons.Draw(g, "clock", cx, cy, 24, look.Accent)))
        using (var pen = new Pen(look.Accent, 3f) { StartCap = LineCap.Square, EndCap = LineCap.Square })
        {
            g.DrawEllipse(pen, cx - 12, cy - 12, 24, 24);
            g.DrawLine(pen, cx, cy - 6, cx, cy);
            g.DrawLine(pen, cx, cy, cx + 5, cy);
        }
        var x = box.X + Theme.FooterTextX;
        string big, line1 = "", line2 = "";
        var bigColor = Color.FromArgb(250, 252, 255);
        if (noData) { big = "sem dados"; bigColor = Theme.Amber; }
        else if (w is null) { big = "--"; bigColor = Theme.TextFaint; }
        else if (w.Renewed)
        {
            big = "renovada";
            bigColor = Theme.Green;
            line1 = (w.ResetEstimated ? "~" : "") + "às";
            line2 = w.RenewedAt?.ToLocalTime().ToString("HH:mm") ?? "";
        }
        else if (expired) { big = "renovada"; line1 = "aguardando"; line2 = "leitura"; }
        else if (w.Countdown(now) is { } countdown)
        {
            big = (w.ResetEstimated ? "~" : "") + countdown;
            var local = w.ResetsAt!.Value.ToLocalTime();
            var pt = CultureInfo.GetCultureInfo("pt-BR");
            line1 = (w.ResetEstimated ? "~" : "") + (local.Date == now.LocalDateTime.Date ? "Hoje"
                : local.Date == now.LocalDateTime.Date.AddDays(1) ? "Amanhã"
                : pt.TextInfo.ToTitleCase(local.ToString("ddd, dd/MM", pt).Replace(".", "")));
            line2 = local.ToString("HH:mm");
        }
        else if (w.StartsOnUse)
        {
            // Untouched quota (Antigravity): the window only starts counting at the first use.
            big = "cheia";
            bigColor = Theme.Green;
            line1 = "começa";
            line2 = "ao usar";
        }
        else
        {
            big = w.ResetsAt is null ? "--" : "renovando";
            bigColor = Theme.TextDim;
            line1 = w.ResetsAt is null ? "horário" : "";
            line2 = w.ResetsAt is null ? "indisponível" : "";
        }
        if (stale && !noData) bigColor = Theme.Amber;
        if (heading == "RENOVA EM" && big is ("renovada" or "cheia")) heading = "COTA";   // "renova em renovada" read wrong
        // Date and time a bit smaller and kept clear of the divider: the date used
        // to touch or cross the bar ("~Sáb, 19/12").
        var dateFont = Theme.Font("mono", 12f, FontStyle.Bold);
        var timeFont = Theme.Font("mono", 13f, FontStyle.Bold);
        var right = box.Right - 12;
        // the divider and the
        // countdown no longer follow each card's own date. Both come from the widest date the box ever shows, so every
        // card puts the bar in the same place and draws the countdown at the same size.
        var detailsWidth = Math.Max(Theme.TextWidth(g, "~Qua, 00/00", dateFont),
            Math.Max(Theme.TextWidth(g, line1, dateFont), Theme.TextWidth(g, line2, timeFont)));
        var divider = right - detailsWidth - 12;
        if (line1.Length > 0 || line2.Length > 0)
        {
            using var separator = new Pen(Color.FromArgb(72, 87, 121));
            g.DrawLine(separator, divider, box.Y + 10, divider, box.Bottom - 10);
        }

        // label and date on one baseline, countdown and time on another (the same two lines as the other
        // foot boxes); the countdown grows up to 8 px from the divider.
        var available = divider - x - 8;
        var labelFont = Theme.FooterLabelFont;
        if (Theme.TextWidth(g, heading, labelFont) > available) labelFont = Theme.Font("mono", 10f, FontStyle.Bold);
        var top = Theme.FooterLabelBaseline(box);
        var bottom = Theme.FooterMainBaseline(box);
        Theme.OnBaseline(g, heading, labelFont, Theme.FooterLabelInk, x, top);
        PaintCountdown(g, big, bigColor, x, bottom, available);
        Theme.OnBaselineRight(g, line1, dateFont, Color.FromArgb(232, 239, 254), right, top);
        Theme.OnBaselineRight(g, line2, timeFont, Theme.Mix(look.Accent, Color.White, 0.62f), right, bottom);
    }

    private static readonly System.Text.RegularExpressions.Regex CountdownPart = new(@"^(\d+)([a-z]+)$");
    private const float UnitRatio = 0.72f;   // capital units (H, MIN, D): about 3/4 of the digits' height

    /// <summary>
    /// Draws the numbers
    /// at one size in every card, the units smaller on the same baseline right after them, and a short gap between
    /// hours and minutes (the mono font's space was a whole digit wide). One size for "1d 4h", "15h 26min" and "44min";
    /// only a part that cannot fit steps the whole thing down. Words ("renovada", "sem dados") a step smaller.
    /// </summary>
    private static void PaintCountdown(Graphics g, string text, Color color, float x, float baseline, float available)
    {
        var tilde = text.StartsWith('~') && text.Length > 1;
        var parts = (tilde ? text[1..] : text).Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(p => CountdownPart.Match(p)).ToArray();
        var isCountdown = parts.Length > 0 && parts.All(m => m.Success);
        if (!isCountdown)
        {
            var size = 20f;
            while (size > 13 && Theme.TextWidth(g, text, Theme.Font("display", size, FontStyle.Bold)) > available) size -= 1;
            Theme.OnBaseline(g, text, Theme.Font("display", size, FontStyle.Bold), color, x, baseline, available);
            return;
        }
        float Width(float size, bool withTilde, IEnumerable<(string Number, string Unit)> items)
        {
            var big = Theme.Font("display", size, FontStyle.Bold);
            var unit = Theme.Font("display", size * UnitRatio, FontStyle.Bold);
            var list = items.ToArray();
            return (withTilde ? Theme.TextWidth(g, "~", unit) + 1 : 0) + size * 0.3f * (list.Length - 1) +
                   list.Sum(p => Theme.TextWidth(g, p.Number, big) + 1 + Theme.TextWidth(g, p.Unit, unit));
        }
        // The size comes from the widest countdown the box can show, not from this one, so every card matches.
        // 26/11 (2ª rodada): bigger (up to 30 px), units in capitals; the reference is "00H 00MIN" / "~00D 00H", and only
        // a rarer, wider one ("~00H 00MIN") steps itself down.
        var actual = parts.Select(m => (m.Groups[1].Value, m.Groups[2].Value.ToUpperInvariant())).ToArray();
        for (var size = 30f; ; size -= 1f)
        {
            if (size > 15 && (Math.Max(Width(size, false, [("00", "H"), ("00", "MIN")]), Width(size, true, [("00", "D"), ("00", "H")])) > available
                              || Width(size, tilde, actual) > available))
                continue;
            var big = Theme.Font("display", size, FontStyle.Bold);
            var unit = Theme.Font("display", size * UnitRatio, FontStyle.Bold);
            var gap = size * 0.3f;
            var pen = x;
            if (tilde) { Theme.OnBaseline(g, "~", unit, color, pen, baseline); pen += Theme.TextWidth(g, "~", unit) + 1; }
            foreach (var m in parts)
            {
                Theme.OnBaseline(g, m.Groups[1].Value, big, color, pen, baseline);
                pen += Theme.TextWidth(g, m.Groups[1].Value, big) + 1;
                var unitText = m.Groups[2].Value.ToUpperInvariant();
                Theme.OnBaseline(g, unitText, unit, color, pen, baseline);
                pen += Theme.TextWidth(g, unitText, unit) + gap;
            }
            return;
        }
    }

    private static void Tracked(Graphics g, string text, Font font, Color color, float x, float y, float tracking)
    {
        using var brush = new SolidBrush(color);
        using var format = StringFormat.GenericTypographic;
        foreach (var c in text)
        {
            var s = c.ToString();
            g.DrawString(s, font, brush, x, y, format);
            x += (c == ' ' ? font.Size * 0.5f : g.MeasureString(s, font, 100, format).Width) + tracking;
        }
    }

    private static void TextOut(Graphics g, string text, Font font, Color color, float x, float y)
    {
        using var brush = new SolidBrush(color);
        g.DrawString(text, font, brush, x, y);
    }

    private static void RightText(Graphics g, string text, Font font, Color color, float right, float y)
    {
        if (text.Length == 0) return;
        var w = g.MeasureString(text, font).Width;
        TextOut(g, text, font, color, right - w, y);
    }

    // ---------------------------------------------------------------- details tooltip

    private static string Details(AgentStatus agent)
    {
        var now = DateTimeOffset.Now;
        var lines = new List<string>
        {
            agent.Id == "creative" ? $"{agent.Name} · {CreditChoice.Label}" : $"{agent.Name} · {StateText.Label(agent.State)}{(agent.StateEstimated ? " (estimado)" : "")}",
            $"{agent.StateDetail} · {agent.StateSource}",
            ""
        };
        if (agent.Quota.Windows.Count == 0) lines.Add($"Cota: {(ModelChoice.Off(agent) ? $"{ModelChoice.Current()} indisponível, desativado pelo serviço" : agent.Quota.Error ?? "sem dados")}");
        var grouped = agent.Quota.Windows.Any(w => w.Kind != WindowKind.Other);
        if (agent.Id == "antigravity" && agent.Quota.Windows.FirstOrDefault()?.Group is { } group)
            lines.Add($"Grupo: {group} ({ModelChoice.Index + 1} de {ModelChoice.Options.Count}: {string.Join(", ", ModelChoice.Options)})");
        var detailsWindows = agent.Id == "creative" ? new[] { (WindowKind.Monthly, "Mensal") }
            : agent.Id == "antigravity" && !grouped ? Array.Empty<(WindowKind, string)>()
            : new[] { (WindowKind.FiveHour, "5 horas"), (WindowKind.Weekly, "Semanal") };
        foreach (var (kind, label) in detailsWindows)
        {
            if (agent.Quota.Windows.Count == 0) break;
            var w = agent.Quota.Find(kind);
            if (w is null && kind == WindowKind.FiveHour && agent.Id == "claude") continue;   // plan without a 5-hour limit
            if (w is null) { lines.Add($"{label}: não informado por esta ferramenta"); continue; }
            var clock = w.ResetClock(now);
            lines.Add($"{label}: {w.UsedRounded}% usado ({w.RemainingPercent}% restante) · {w.ResetText(now)}" +
                      (clock is null ? "" : $" · {clock}") + (w.ResetsAt is not null && w.ResetHint is { } h ? (w.ResetEstimated ? $" (estimado {h})" : $" ({h})") : ""));
            if (kind == WindowKind.Weekly && agent.Quota.Resets is { } resets)
                lines.Add($"Resets de limite disponíveis: {(resets.Left(now) is var left and > 0 ? left : "nenhum")}" +
                          (resets.Details(now, agent.Quota.UpdatedAt) is { Length: > 0 } more ? " · " + more : ""));
            if (!agent.Quota.Stale && w.PacePercent(now) is { } pace && w.PaceDelta(now) is { } delta)
                lines.Add($"   ritmo: uso uniforme estaria em {pace:0}% · {(delta > 3 ? $"{delta:0} pontos acima" : delta < -3 ? $"{-delta:0} pontos de folga" : "no ritmo")}" +
                          (w.PaceForecast(now) is { } forecast ? $" · {forecast}" : ""));
        }
        foreach (var w in agent.Quota.Windows.Where(w => w.Kind == WindowKind.Other))
            lines.Add($"{w.Label}: {w.UsedRounded}% usado · {w.ResetText(now)}" + (w.Model is null ? "" : " · só este modelo; os outros seguem pelo semanal"));
        lines.Add("");
        if (agent.Quota.UpdatedAt is { } at) lines.Add(ReadingLine.Full(at, now) + (agent.Id == "creative" && ReadingLine.FromPage(agent.Quota) ? $" · só muda quando você abre {CreditChoice.Label} na Central" : ""));
        if (agent.Id == "claude" && agent.Quota.UpdatedAt is { } sampled && now - sampled > ClaudeSampleAge)
            lines.Add("O app do Claude grava o uso a cada ~15 min. Para atualizar na hora, clique com o botão direito no ícone do Claude na bandeja.");
        if (agent.Quota.Source is { } source) lines.Add($"Fonte: {source}");
        if (agent.Quota.Note is { Length: > 0 } note) lines.Add(note);
        if (agent.Quota.Find(WindowKind.FiveHour) is not null && agent.Quota.Find(WindowKind.Weekly) is not null)
            lines.Add(agent.Id == "antigravity" ? "Clique no card para alternar entre 5 horas e semanal."
                : "Clique no card para alternar qual período aparece na caixa de renovação.");
        if (agent.Id == "antigravity" && ModelChoice.Options.Count > 1)
            lines.Add(agent.Quota.Find(WindowKind.FiveHour) is not null && agent.Quota.Find(WindowKind.Weekly) is not null
                ? "Role a rodinha do mouse sobre o card para trocar o grupo de modelos."
                : "Role a rodinha ou clique nas metades do card para trocar o grupo de modelos.");
        if (agent.Id == "creative")
        {
            if (agent.Quota.Stale && agent.Quota.UpdatedAt is { } read) lines.Add($"Leitura de {read.LocalDateTime:dd/MM HH:mm}: desatualizada.");
            lines.Add($"Role a rodinha para alternar entre {string.Join(", ", CreditChoice.Options.Select(CreditChoice.Name))}. Botão direito: conexões e assinatura.");
            if (agent.Quota.Windows.Count == 0) lines.Add(CreditChoice.Kind(CreditChoice.Selected) switch
            {
                CreditKind.Page => $"Clique para informar a franquia mensal; o saldo vem da aba {CreditChoice.Label} da Central.",
                CreditKind.ApiKey => "Clique para colar a chave da API; sem ela, o saldo vem da aba da Central.",
                _ => "Clique para conectar a conta e informar o ciclo da assinatura."
            });
            lines.Add("A marca na barra mostra o gasto uniforme esperado até renovar. Folga e projeção usam o ciclo da assinatura.");
            lines.Add("~ = valor estimado · leitura pela conexão autorizada, sem gerar conteúdo.");
        }
        else lines.Add("~ = valor estimado · cotas lidas localmente, sem prompts e sem credenciais");
        return string.Join("\n", lines).TrimEnd();
    }

    // ---------------------------------------------------------------- input

    private string? HitTest(Point client) => HitTest(ToLogical(client));

    private string? HitTest(PointF p)
    {
        if (CloseRect.Contains(p)) return "close";
        if (CentralRect.Contains(p)) return "central";
        if (CastShown && CastRect.Contains(p)) return "cast";
        if (SweepRect.Contains(p)) return "sweep";
        if (TrashRect.Contains(p)) return "trash";
        if (SoundRect.Contains(p)) return "sound";
        if (RefreshRect.Contains(p)) return "refresh";
        if (HistoryRect.Contains(p)) return "history";
        if (GearRect.Contains(p)) return "gear";
        if (FullRect.Contains(p)) return "full";
        // The "?" after each card title (a little larger than drawn, so it is easy to land on).
        foreach (var i in VisibleAgents())
            if (i != CompactIndex && (RectangleF.Inflate(Theme.CardInfoRect(CardCatalog.Title(_agents[i].Id, _agents[i].Name), CardRect(i)), 4, 4).Contains(p)
                || Theme.FooterBox(Theme.Lifted(CardRect(i))).Contains(p))) return $"info{i}";
        if (ShowsTodo && RectangleF.Inflate(Theme.CardInfoRect(CardCatalog.Name("todo"), OrgCardRect), 4, 4).Contains(p)) return "orginfo";
        if (ShowsPc && RectangleF.Inflate(Theme.CardInfoRect(PcName, PcCardRect), 4, 4).Contains(p)) return "pcinfo";
        foreach (var i in VisibleAgents())
            if (CardRect(i).Contains(p)) return $"card{i}";
        if (ShowsTodo && OrgCardRect.Contains(p)) return "org";
        if (ShowsTodo && OrgSceneRect.Contains(p)) return "orgscene";
        if (ShowsPc && PcCardRect.Contains(p))
        {
            var buttons = PcPaint.PcLayout(PcCardRect).Cells;
            for (var i = 0; i < buttons.Length; i++)
                if (buttons[i].Contains(p)) return "pc:" + PcPaint.PcLabels[i];
            return "pc";
        }
        if (ShowsPc && PcSceneRect.Contains(p)) return "pcscene";
        if (ShowsMac)
        {
            if (RectangleF.Inflate(Theme.CardInfoRect(MacConfig.Name, MacCardRect), 4, 4).Contains(p)) return "macinfo";
            var buttons = PcPaint.MacButtons(MacCardRect);
            for (var b = 0; b < buttons.Length && b < MacActions.Ids.Length; b++)
                if (buttons[b].Contains(p)) return "mac:" + MacActions.Ids[b];
            if (MacCardRect.Contains(p)) return "mac";
            if (MacSceneRect.Contains(p)) return "macscene";
        }
        foreach (var box in SceneBoxes()) if (box.Contains(p)) return "scene";
        return null;
    }

    private static bool IsButton(string? hit) => hit is "close" or "pin" or "hide" or "refresh" or "gear" or "full" or "sweep" or "trash" or "sound" or "central" or "cast" or "history";

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (DragTo(e)) return;
        if (KeyboardInfo is not null) ClearKeyNav();
        var hit = HitTest(e.Location);
        if (hit != _hover)
        {
            var left = _hover;
            _hover = hit;
            Cursor = IsButton(hit) || hit is "pc" or "pcscene" or "org" or "orgscene" || (hit?.StartsWith("card", StringComparison.Ordinal) ?? false)
                || hit?.StartsWith("pc:", StringComparison.Ordinal) == true || hit == "macscene" || (hit?.StartsWith("mac:", StringComparison.Ordinal) ?? false) ? Cursors.Hand : Cursors.Default;
            InvalidateHover(left, hit);   // was the whole panel, rooms included, at every item the pointer crossed
        }
        // On the routine card the row under the pointer lights up: it is the one a click will check.
        var task = hit == "org" ? OrgPaint.TaskAt(OrgCardRect, _todo, ToLogical(e.Location)) : null;
        if (task != _hoverTask) { _hoverTask = task; Invalidate(Scale(OrgCardRect)); }
        UpdateTip(hit);
        if (hit == "sound" && PanelSound.Available) ShowVolume();
    }

    private VolumePopup? _volume;
    private ContextMenuStrip? _soundMenu;

    private void ShowSoundMenu()
    {
        if (SoundButtonOnScreen() is not { } button) return;
        _volume?.Close();
        _soundMenu?.Dispose();
        var menu = _soundMenu = AppMenu.Create(DeviceDpi / 96f);
        SoundMenu.Fill(menu, menu.Items, hold: false, () => { _lastTip = null; Invalidate(Scale(ButtonBox)); });
        menu.Show(new Point(button.Right - menu.PreferredSize.Width, button.Bottom + 4));
    }
    private InfoPopup? _info;

    /// <summary>The speaker button on screen, or null while the panel is hidden.</summary>
    private Rectangle? SoundButtonOnScreen() => Visible && !IsDisposed ? RectangleToScreen(Scale(SoundRect)) : null;

    /// <summary>The volume slider drops under the speaker button while the pointer is there (a click still mutes).</summary>
    private void ShowVolume()
    {
        if (_volume is { IsDisposed: false, Visible: true }) return;
        if (SoundButtonOnScreen() is not { } button) return;
        _volume?.Dispose();
        _volume = new VolumePopup(SoundButtonOnScreen);
        _volume.ShowUnder(this, button, DeviceDpi / 96f);
    }

    private void UpdateTip(string? hit)
    {
        var tip = hit switch
        {
            "close" => "Ocultar na bandeja (Esc)",
            "gear" => "Configurações",
            "history" => "Histórico e custos: uso das cotas e dos créditos por período\ne quanto custa cada assinatura.",
            "cast" => $"Elenco atual: {Cast.Label(Cast.Current)}. Clique para trocar para {Cast.NextLabel()}.",
            "central" => "Central: converse com o Claude e o Codex deste computador\ne abra Gemini, Higgsfield, Magnific e Flow em abas.",
            "sound" => !PanelSound.Available ? "Som indisponível: o Windows não conseguiu tocar neste computador.\nConfira o dispositivo de áudio e abra o QuotaDesk de novo."
                : null,   // the volume box under the button says it all
            "sweep" => "Limpeza: procura nas pastas que você autorizou o que é temporário (renders, caches, cópias automáticas)\ne mostra a lista para você escolher. O destino aparece no plano antes de enviar: a Lixeira do Windows\nou, em disco sem Lixeira, a pasta de revisão desse disco.",   // the plan, not the tip, says where
            "trash" => "Esvaziar a pasta de revisão: apaga de vez o que está nela.\nMostra o que vai sair e pede confirmação antes. A Lixeira do Windows não é mexida.",
            "full" => _fullscreen ? "Sair da tela cheia (F11)" : "Tela cheia neste monitor (F11); não fecha ao clicar fora",
            "refresh" => _refreshing ? "Atualizando as cotas…" : _refreshTip,
            "hide" => "Minimizar para a bandeja",
            "pin" => Pinned ? "Desafixar do topo" : "Manter sempre visível",
            "scene" => CurrentSky().Describe(),
            "pc:Desktop" => "Mostrar a área de trabalho sem fechar os aplicativos",
            "pc:Telas" => "Abrir as configurações de vídeo e dos monitores",
            "pc:Limpar" => "Revisar temporários nas pastas autorizadas",
            "pc:Sistema" => "Abrir informações do sistema no Windows",
            "pc:Remoto" => RemotePc.Tip,
            "pc:Processos" => "Ver os processos que mais usam CPU, GPU e memória, reduzir prioridade ou encerrar",
            "pc:Otimizar" => "Aliviar RAM, CPU e GPU, hibernar abas em 2º plano e limpar temporários nas pastas autorizadas",
            { } m when m.StartsWith("mac:", StringComparison.Ordinal) => MacActions.Tip(m[4..]),
            "macscene" => MacActions.Tip("t3"),
            // the cards no longer pour their details into a tooltip; the "?" opens an organized sheet.
            _ => null
        };
        if (SheetFor(hit) is { } sheet && InfoIconFor(hit!) is { } icon)
        {
            _info ??= new InfoPopup();
            _info.ShowAt(sheet, hit!, RectangleToScreen(Scale(icon)), DeviceDpi / 96f);
        }
        else if (_info is { Visible: true }) _info.Hide();
        if (tip == _lastTip) return;
        _lastTip = tip;
        _tips.SetToolTip(this, tip);
        if (tip is null) _tips.Hide(this);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (_hover is { } left) { _hover = null; InvalidateHover(left, null); }
        UpdateTip(KeyboardInfo);
    }

    /// <summary>Moves through the Antigravity quota groups, or models on versions without groups (wraps around).</summary>
    private void StepModel(int step)
    {
        if (ModelChoice.Options.Count < 2) return;
        ModelChoice.Step(step);
        _lastTip = null;
        Invalidate();
    }

    // Mouse wheel over the Antigravity card walks through its models.
    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        // a panel taller than its window scrolls (except over the speaker, where the wheel is the volume).
        if (_scrollMax > 0 && HitTest(e.Location) != "sound")
        {
            ClearKeyNav();
            ScrollPanel(_scroll - e.Delta * 0.6f * DeviceDpi / 96f);
            return;
        }
        if (HitTest(e.Location) == "sound")
        {
            // The wheel over the speaker is the volume; turning it up also turns the sound on.
            if (e.Delta > 0 && !PanelSound.Audible) PanelSound.ToggleAll();
            else if (!PanelSound.Playing && PanelSound.EffectsLive) PanelSound.EffectsVolume += e.Delta > 0 ? 10 : -10;   // only the effects are heard
            else PanelSound.Volume += e.Delta > 0 ? 10 : -10;
            _lastTip = null;
            UpdateTip("sound");
            Invalidate(Scale(ButtonBox));
            return;
        }
        // a touchpad sends many small steps; one service per full notch (120), not one per event.
        _wheelSum += e.Delta;
        if (Math.Abs(_wheelSum) < 120) return;
        var notch = _wheelSum;
        _wheelSum = 0;
        WheelAt(ToLogical(e.Location), notch);
    }

    private int _wheelSum;

    private void WheelAt(PointF p, int delta)
    {
        // Over the card's "?" the wheel still changes the group or the service.
        if (HitTest(p) is { } hit && (hit.StartsWith("card", StringComparison.Ordinal) || hit.StartsWith("info", StringComparison.Ordinal)) &&
            int.TryParse(hit.AsSpan(4), out var i) && i >= 0 && i < _agents.Count)
        {
            if (_agents[i].Id == "antigravity") StepModel(delta > 0 ? -1 : 1);
            else if (_agents[i].Id == "creative") StepCredits(delta > 0 ? -1 : 1);
        }
    }

    // ---------------------------------------------------------------- the Central's footer
    // The footer shows the rooms and cards in the compact layout; a point of that picture is a point of BodyRect.

    private T Compact<T>(Func<T> action)
    {
        var saved = (_side, _columns, _inFooter, _sideCard, _grid, _cells);
        var (side, columns, cells) = FooterArrangement;
        var grid = FooterGrid;
        (_side, _columns, _inFooter, _sideCard, _grid, _cells) = (side, columns, true, GridCard, grid, cells);
        try { return action(); }
        finally { (_side, _columns, _inFooter, _sideCard, _grid, _cells) = saved; }
    }

    /// <summary>A click on the footer: the same as on the panel's card (5 hours / weekly, next service, routine, computer).</summary>
    public void FooterClick(PointF point, MouseButtons button) =>
        Compact(() => { ClickAt(new PointF(BodyRect.X + point.X, BodyRect.Y + point.Y), button); _sceneRevision++; return 0; });

    public void FooterWheel(PointF point, int delta) =>
        Compact(() => { WheelAt(new PointF(BodyRect.X + point.X, BodyRect.Y + point.Y), delta); _sceneRevision++; return 0; });

    /// <summary>The info sheet of a "?" hit ("info0", "orginfo", "pcinfo"), or null.</summary>
    private InfoSheet? SheetFor(string? hit) => hit switch
    {
        "pcinfo" => InfoSheets.Computer(_pc, PcName),
        "macinfo" => PcPaint.MacSheet(_mac),
        "orginfo" => InfoSheets.Routine(_todo),
        _ when hit is not null && hit.StartsWith("info", StringComparison.Ordinal) &&
               int.TryParse(hit.AsSpan(4), out var i) && i >= 0 && i < _agents.Count => InfoSheets.Agent(_agents[i], ClaudeSampleAge),
        _ => null
    };

    private RectangleF? InfoIconFor(string hit) => hit switch
    {
        "pcinfo" => Theme.CardInfoRect(PcName, PcCardRect),
        "macinfo" => Theme.CardInfoRect(MacConfig.Name, MacCardRect),
        "orginfo" => Theme.CardInfoRect(CardCatalog.Name("todo"), OrgCardRect),
        _ when hit.StartsWith("info", StringComparison.Ordinal) && int.TryParse(hit.AsSpan(4), out var i) && i >= 0 && i < _agents.Count
            => Theme.CardInfoRect(CardCatalog.Title(_agents[i].Id, _agents[i].Name), CardRect(i)),
        _ => null
    };

    /// <summary>The Central's footer: the "?" under the pointer — its sheet, a key, and the icon in footer coordinates.</summary>
    public (InfoSheet Sheet, string Key, RectangleF Icon)? FooterInfo(PointF point) => Compact(() =>
    {
        var p = new PointF(BodyRect.X + point.X, BodyRect.Y + point.Y);
        if (HitTest(p) is not { } hit || SheetFor(hit) is not { } sheet || InfoIconFor(hit) is not { } icon) return ((InfoSheet, string, RectangleF)?)null;
        return (sheet, "footer:" + hit, new RectangleF(icon.X - BodyRect.X, icon.Y - BodyRect.Y, icon.Width, icon.Height));
    });

    /// <summary>Whether a click at that point of the footer does something (the pointer becomes a hand).</summary>
    public bool FooterHot(PointF point) =>
        Compact(() => CardOf(HitTest(new PointF(BodyRect.X + point.X, BodyRect.Y + point.Y))) is { } hit && (hit.StartsWith("card", StringComparison.Ordinal) || hit.StartsWith("pc:", StringComparison.Ordinal) || hit.StartsWith("mac:", StringComparison.Ordinal) || hit is "org" or "pc" or "orgscene" or "pcscene"));
    // (A "?" belongs to its card: a click there does what the card does.)

    private void StepCredits(int step)
    {
        CreditChoice.Step(step);
        _sceneRevision++;
        _lastTip = null;
        UpdateTip(_hover);
        Invalidate();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        // A drag ends here and is not a click; a press that did not travel is the click it always was.
        var dropped = e.Button == MouseButtons.Left && DropDrag(e.Location);
        base.OnMouseUp(e);
        ClearKeyNav();   // the mouse took over: no keyboard ring left on screen
        if (!dropped) ClickAt(ToLogical(e.Location), e.Button);
    }

    // The panel is drawn: without this the Narrator sees one blank window. Each button and card is listed with its
    // name, and "Pressionar" does what a click does.
    protected override AccessibleObject CreateAccessibilityInstance() => new PanelAccessible(this);

    private IEnumerable<(string Id, string Name, RectangleF Rect)> AccessibleParts()
    {
        yield return ("central", "Central", CentralRect);
        if (CastShown) yield return ("cast", $"Trocar elenco (atual: {Cast.Label(Cast.Current)})", CastRect);
        yield return ("sweep", "Limpeza do disco", SweepRect);
        yield return ("trash", "Esvaziar a pasta de revisão", TrashRect);
        yield return ("sound", CardsLayout ? "Música do painel (clique direito: escolher)" : "Som do painel (clique direito: músicas e efeitos)", SoundRect);
        yield return ("refresh", "Atualizar cotas", RefreshRect);
        yield return ("history", "Histórico e custos", HistoryRect);
        yield return ("gear", "Configurações", GearRect);
        yield return ("full", _fullscreen ? "Sair da tela cheia" : "Tela cheia", FullRect);
        yield return ("close", "Ocultar na bandeja", CloseRect);
        // In the order they show on screen.
        foreach (var item in Slots)
        {
            if (item >= 0) yield return ("card" + item, QuotaTiming.AccessibleName(_agents[item], DateTimeOffset.Now), CardRect(item));
            else if (item == PcItem)
            {
                yield return ("pc", "Computador", PcCardRect);
                var cells = PcPaint.PcLayout(PcCardRect).Cells;
                for (var i = 0; i < cells.Length; i++)
                    yield return ("pc:" + PcPaint.PcLabels[i], PcName + ": " + PcPaint.PcLabels[i], cells[i]);
            }
            else if (item == MacItem)
            {
                yield return ("mac", MacConfig.Name, MacCardRect);
                var buttons = PcPaint.MacButtons(MacCardRect);
                for (var b = 0; b < buttons.Length && b < MacActions.Ids.Length; b++)
                    yield return ("mac:" + MacActions.Ids[b], $"{MacConfig.Name}: {MacActions.Label(MacActions.Ids[b])}", buttons[b]);
            }
            else
            {
                yield return ("org", CardCatalog.Name("todo"), OrgCardRect);
                var tasks = OrgPaint.VisibleTasks(_todo);
                for (var t = 0; t < tasks.Count; t++)
                    yield return ("orgtask:" + tasks[t].Id, (tasks[t].Done ? "Desmarcar tarefa: " : "Marcar tarefa: ") + tasks[t].Text, OrgPaint.TaskRect(OrgCardRect, t));
            }
        }
    }

    private sealed class PanelAccessible(MonitorForm form) : ControlAccessibleObject(form)
    {
        public override string Name => "QuotaDesk · painel";
        public override int GetChildCount() => form.AccessibleParts().Count();
        public override AccessibleObject? GetChild(int index) =>
            form.AccessibleParts().Skip(index).Select(p => new PartAccessible(form, this, p.Id, p.Name, p.Rect)).FirstOrDefault();
        // The part under the keyboard ring: what the Narrator asks for when it hears the focus move.
        public override AccessibleObject? GetFocused() =>
            form._keyNavId is { } id && form.AccessibleParts().ToList().FindIndex(p => p.Id == id) is >= 0 and var i ? GetChild(i) : base.GetFocused();
    }

    private sealed class PartAccessible(MonitorForm form, AccessibleObject parent, string id, string name, RectangleF rect) : AccessibleObject
    {
        public override string Name => name;
        public override AccessibleRole Role => AccessibleRole.PushButton;
        public override AccessibleStates State => AccessibleStates.Focusable | (form._keyNavId == id ? AccessibleStates.Focused : AccessibleStates.None);
        public override AccessibleObject Parent => parent;
        public override string DefaultAction => "Pressionar";
        public override Rectangle Bounds => form.RectangleToScreen(form.Scale(rect));
        public override void DoDefaultAction() => form.RunPartAction(id, pointerInCard: null);
    }

    /// <summary>The "?" belongs to its card: a click or the wheel there acts on the card (the sheet is only for hovering).</summary>
    private static string? CardOf(string? hit) => hit switch
    {
        "orginfo" => "org",
        "pcinfo" => "pc",
        "macinfo" => "mac",
        { } h when h.StartsWith("info", StringComparison.Ordinal) => "card" + h[4..],
        _ => hit
    };

    private void ClickAt(PointF p, MouseButtons button)
    {
        var hit = CardOf(HitTest(p));
        if (button == MouseButtons.Right)
        {
            // The speaker: the music's menu (next track, which music, effects, volume), .
            if (hit == "sound") { ShowSoundMenu(); return; }
            if (hit is not null && hit.StartsWith("card", StringComparison.Ordinal) && int.TryParse(hit.AsSpan(4), out var creativeIndex) &&
                creativeIndex < _agents.Count && _agents[creativeIndex].Id == "creative") CreditsSettingsRequested?.Invoke();
            return;
        }
        if (button != MouseButtons.Left || hit is null) return;
        if (hit == "org")
        {
            if (OrgPaint.TaskAt(OrgCardRect, _todo, p) is { } taskId) TodoToggleRequested?.Invoke(taskId);
            else TodoOpenRequested?.Invoke();
            return;
        }
        RunPartAction(hit, p);
    }

    /// <summary>Shared logical dispatcher for mouse clicks, keyboard focus activation, and UI Automation/Narrator.</summary>
    private void RunPartAction(string hit, PointF? pointerInCard)
    {
        if (hit.StartsWith("orgtask:", StringComparison.Ordinal))
        {
            TodoToggleRequested?.Invoke(hit[8..]);
            return;
        }
        if (hit.StartsWith("pc:", StringComparison.Ordinal)) { PcActionRequested?.Invoke(hit[3..]); return; }
        if (hit.StartsWith("mac:", StringComparison.Ordinal))
        {
            MacActionRequested?.Invoke(hit[4..]);
            return;
        }
        if (hit == "macscene") { MacActionRequested?.Invoke("t3"); return; }   // the Mac's room opens its T3
        if (hit == "mac") return;   // the card itself does nothing: its buttons do
        switch (hit)
        {
            case "close":
            case "hide": Hide(); break;
            case "pin": TopMost = !TopMost; Invalidate(); break;
            case "refresh": if (!_refreshing) RefreshRequested?.Invoke(); break;
            case "gear": SettingsRequested?.Invoke(); break;
            case "history": HistoryRequested?.Invoke(); break;
            case "central": CentralRequested?.Invoke(); break;
            case "cast": Cast.Toggle(); _lastTip = null; UpdateTip(hit); Invalidate(); break;
            case "sweep": SweepRequested?.Invoke(); break;
            case "trash": EmptyTrashRequested?.Invoke(); break;
            case "sound":
                // Waiting because the Central is open: the click brings the sound back instead of turning it off.
                PanelSound.ToggleAll();
                _lastTip = null; UpdateTip(hit); Invalidate(Scale(ButtonBox)); break;
            case "full": ToggleFullscreen(); break;
            case "pc":
            case "pcscene": PcDetailsRequested?.Invoke(); break;
            case "org":
            case "orgscene": TodoOpenRequested?.Invoke(); break;
            default:
                if (hit.StartsWith("card", StringComparison.Ordinal) && int.TryParse(hit.AsSpan(4), out var i) && i < _agents.Count)
                {
                    var agent = _agents[i];
                    var (_, kind, both) = Pick(agent);
                    if (agent.Id == "creative")
                    {
                        var needConfig = agent.Quota.Alert is null && agent.Quota.Credits?.UsedLine is null;
                        var configRect = new RectangleF(CardRect(i).X + 12, CardRect(i).Y + InfoBaseline + InfoStep - 15, CardRect(i).Width - 24, 22);
                        if (agent.Quota.Windows.Count == 0 || (needConfig && pointerInCard is { } pt && configRect.Contains(pt)))
                            CreditsSettingsRequested?.Invoke();
                        else
                        {
                            var card = CardRect(i);
                            var step = pointerInCard is { } p && p.X < card.X + card.Width / 2 ? -1 : 1;
                            StepCredits(step);
                        }
                        break;
                    }
                    // The seldom-used tool lives in a narrow card: click opens it; click on its header folds it back.
                    if (i == CompactIndex || (FoldSideTool && agent.Id == CompactId && _sideExpanded && (pointerInCard is null || pointerInCard.Value.Y < CardRect(i).Y + 96)))
                    {
                        _sideExpanded = !_sideExpanded;
                        _lastTip = null; Invalidate();
                    }
                    else if (agent.Id == "antigravity" && !both && ModelChoice.Options.Count > 1)
                    {
                        var card = CardRect(i);
                        var step = pointerInCard is { } p && p.X < card.X + card.Width / 2 ? -1 : 1;
                        StepModel(step);
                    }
                    else if (both)
                    {
                        _view[agent.Id] = kind == WindowKind.Weekly ? WindowKind.FiveHour : WindowKind.Weekly;
                        _lastTip = null;
                        Invalidate();
                    }
                }
                break;
        }
    }

    /// <summary>an updater (Restart Manager) asks the app to close to change its files. False = not now.</summary>
    internal Func<bool>? MayCloseForUpdate;
    /// <summary>The request to close was cancelled, here or by another window: the app goes on.</summary>
    internal Action? CloseCancelled;
    /// <summary>Windows asked to end the session and this window agreed; false again when it gave up.</summary>
    private bool _ending;

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        // a plain "close" sent by another program (taskkill, an installer) asks nobody either, so it gets the same
        // answer. The X and "Sair" come as UserClosing. After a shutdown that was given up the window goes on saying WindowsShutDown.
        var asked = e.CloseReason == CloseReason.TaskManagerClosing || e.CloseReason == CloseReason.WindowsShutDown && !_ending;
        if (asked && MayCloseForUpdate?.Invoke() == false) { e.Cancel = true; return; }
        base.OnFormClosing(e);
    }

    protected override void WndProc(ref Message m)
    {
        const int WM_QUERYENDSESSION = 0x11, WM_ENDSESSION = 0x16;
        const long ENDSESSION_CLOSEAPP = 0x1, ENDSESSION_CRITICAL = 0x40000000;
        // Only the request that can wait: logoff, restart and shutdown go on as before.
        if (m.Msg == WM_QUERYENDSESSION)
        {
            if (((long)m.LParam & (ENDSESSION_CLOSEAPP | ENDSESSION_CRITICAL)) == ENDSESSION_CLOSEAPP && MayCloseForUpdate?.Invoke() == false) { m.Result = IntPtr.Zero; return; }
            _ending = true;
        }
        if (m.Msg == WM_ENDSESSION && m.WParam == IntPtr.Zero) { _ending = false; CloseCancelled?.Invoke(); }
        const int WM_NCHITTEST = 0x84, HTCAPTION = 2, WM_ENTERSIZEMOVE = 0x231, WM_NCCALCSIZE = 0x83, WM_DPICHANGED = 0x2E0;
        const int WM_NCPAINT = 0x85, WM_NCACTIVATE = 0x86, WM_NCUAHDRAWCAPTION = 0xAE, WM_NCUAHDRAWFRAME = 0xAF, WM_DISPLAYCHANGE = 0x7E;
        // The Narrator asks for a UI Automation provider first (WM_GETOBJECT, UiaRootObjectId). The one WinForms gives a Form
        // knows nothing of the drawn parts and showed an empty window; with none, Windows reads our own list.
        if (m.Msg == 0x3D && unchecked((int)(long)m.LParam) == -25) { DefWndProc(ref m); return; }
        if (m.Msg == WM_ENTERSIZEMOVE) _userMoved = true;
        // The window has a sizing frame (edges resize, Windows snaps it) but draws all of itself. Left to Windows,
        // these messages paint the classic white frame and a "QuotaDesk" caption over the panel each time it loses the
        // focus or opens a dialog. Nothing of the frame is ours to draw, so they are answered without painting.
        if (m.Msg is WM_NCPAINT or WM_NCUAHDRAWCAPTION or WM_NCUAHDRAWFRAME) { m.Result = IntPtr.Zero; return; }
        if (m.Msg == WM_NCACTIVATE)
        {
            m.LParam = new IntPtr(-1);   // "do not repaint the frame": the activation itself is still processed
            base.WndProc(ref m);
            return;
        }
        if (m.Msg == WM_NCCALCSIZE && m.WParam != IntPtr.Zero)
        {
            // No drawn frame: the client area is the whole window. Maximized, Windows parks the frame off-screen, so
            // that thickness comes off each side or the panel would spill onto the neighbouring monitor.
            if (IsZoomed(Handle))
            {
                var rect = Marshal.PtrToStructure<NativeRect>(m.LParam);
                var frame = GetSystemMetricsForDpi(32, (uint)DeviceDpi) + GetSystemMetricsForDpi(92, (uint)DeviceDpi); // SM_CXSIZEFRAME + SM_CXPADDEDBORDER
                rect.Left += frame; rect.Top += frame; rect.Right -= frame; rect.Bottom -= frame;
                Marshal.StructureToPtr(rect, m.LParam, false);
            }
            m.Result = IntPtr.Zero;
            return;
        }
        if (m.Msg == WM_DISPLAYCHANGE && (_fullscreen || UseColumns) && IsHandleCreated)
            try { BeginInvoke(() => { if (!IsDisposed) { ApplySize(); Invalidate(); } }); } catch (InvalidOperationException) { }
        if (m.Msg == WM_DPICHANGED)
        {
            _dpiChanging = true;
            try { base.WndProc(ref m); } finally { _dpiChanging = false; }
            return;
        }
        base.WndProc(ref m);
        if (m.Msg == WM_NCHITTEST && (int)m.Result == 1)
        {
            var screen = new Point((short)((long)m.LParam & 0xFFFF), (short)(((long)m.LParam >> 16) & 0xFFFF));
            var client = PointToClient(screen);
            if (!_fullscreen && WindowState == FormWindowState.Normal)
            {
                // Sizing edges: 6 px (scaled) all around; corners resize both ways.
                var edge = Math.Max(5, 6 * DeviceDpi / 96);
                var (left, right) = (client.X < edge, client.X >= ClientSize.Width - edge);
                var (top, bottom) = (client.Y < edge, client.Y >= ClientSize.Height - edge);
                var hit = top ? left ? 13 : right ? 14 : 12 : bottom ? left ? 16 : right ? 17 : 15 : left ? 10 : right ? 11 : 0;
                if (hit != 0) { m.Result = hit; return; }
            }
            if (!_fullscreen && ToLogical(client).Y < TitleHeight - 10 && !IsButton(HitTest(client))) m.Result = HTCAPTION;
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _info?.Dispose();
            _animation.Dispose();
            _idleRelease.Dispose();
            _office.Dispose();
            _voxel.Dispose();
            _tips.Dispose();
            _windowIcon?.Dispose();
            _spin.Dispose();
            _focusRetry.Dispose();
            _dragScroll.Dispose();
            PanelSound.Changed -= _soundChanged;
            Cast.Changed -= _castChanged;
            CardCatalog.Changed -= _cardsChanged;
        }
        base.Dispose(disposing);
    }
}

