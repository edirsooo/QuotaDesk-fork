using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace AIUsageMonitor;

/// <summary>
/// The creative sites as logo squares on the Central's title bar, right after "QuotaDesk | Central". A lit square has its tab in the row;
/// a click on a dark one adds the tab (and remembers it for the next opening), a click on a lit one closes it. Several
/// can be switched in a row without anything closing. The tab is added without being opened: its page only loads when
/// chosen, so lighting a logo costs no memory until then.
/// </summary>
internal sealed class CreativeShelf : Control
{
    private readonly CentralForm _form;
    private readonly ToolTip _tips = new() { InitialDelay = 300, ReshowDelay = 80, AutoPopDelay = 8000 };
    private int _hover = -1, _tile = 26, _gap = 6;
    private float _s = 1;
    private string? _lastTip;

    private static readonly Lazy<Image?> Magnific = new(() => Load("magnific-logo.png"));
    private static readonly Lazy<Image?> Higgsfield = new(() => Load("higgsfield-logo.png"));
    private static readonly Dictionary<string, Image> Seen = [];
    private static string IconFolder => Path.Combine(ClaudeIntegration.DataDirectory, "central-icones");

    public CreativeShelf(CentralForm form)
    {
        _form = form;
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
        BackColor = Color.Transparent;
        Cursor = Cursors.Hand;
        TabStop = false;
        AccessibleName = "Criativos: clique num logo para mostrar ou tirar a aba";
        AccessibleRole = AccessibleRole.ToolBar;
    }

    private static (string Id, string Title, string Url, Color Accent)[] Sites => CentralForm.TopSites;

    /// <summary>Places the row between the title and the buttons; the squares shrink (down to 18 px) to fit.</summary>
    internal void Fit(int left, int room, int barHeight, float scale)
    {
        _s = scale;
        _gap = (int)Math.Round(6 * scale);
        var n = Sites.Length;
        var wanted = (int)Math.Round(26 * scale);
        var fits = n == 0 ? wanted : (room - _gap * (n - 1)) / n;
        _tile = Math.Max((int)Math.Round(20 * scale), Math.Min(wanted, fits));
        // How many squares fit; when not all, the last place is a "…" with the others.
        var capacity = Math.Max(0, (room + _gap) / (_tile + _gap));
        _shown = capacity >= n ? n : Math.Max(0, capacity - 1);
        var slots = _shown + (_shown < n ? 1 : 0);
        var width = slots * _tile + Math.Max(0, slots - 1) * _gap;
        // with no room for even the "…" the row is hidden (it was "visible" with width 0).
        Visible = slots >= 1 && room >= _tile;
        SetBounds(left, 0, Math.Max(0, Math.Min(width, room)), barHeight);
        // Painted again only when something changed.
        var fitted = (_tile, _gap, _shown, _s, left, room, barHeight);
        if (fitted == _fitted) return;
        _fitted = fitted;
        Invalidate();
    }

    private (int, int, int, float, int, int, int) _fitted;
    private string _lit = "";
    private int _shown;

    /// <summary>The lit logos (those with a tab in the row): painted again only when they changed.</summary>
    internal void SyncLit()
    {
        var lit = string.Join(',', Sites.Where(s => IsOn(s.Id)).Select(s => s.Id));
        if (lit == _lit) return;
        _lit = lit;
        Invalidate();
    }
    private bool HasMore => _shown < Sites.Length;
    private const int MoreIndex = int.MaxValue;

    private RectangleF TileRect(int i) => new(i * (_tile + _gap) + 0.5f, (Height - _tile) / 2f, _tile - 1, _tile - 1);

    private int HitIndex(Point p)
    {
        for (var i = 0; i < _shown; i++) if (RectangleF.Inflate(TileRect(i), _gap / 2f, 4).Contains(p)) return i;
        if (HasMore && RectangleF.Inflate(TileRect(_shown), _gap / 2f, 4).Contains(p)) return MoreIndex;
        return -1;
    }

    private bool IsOn(string id) => _form.FindPage(id) is not null;

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        var radius = _tile * 0.28f;
        if (HasMore)
        {
            // "…": the services that did not fit; lit when one of them has its tab in the row.
            var box = TileRect(_shown);
            using var tile = Theme.Rounded(box, radius);
            using (var fill = new SolidBrush(_hover == MoreIndex ? Color.FromArgb(48, 52, 58) : Color.FromArgb(32, 35, 40))) g.FillPath(fill, tile);
            using (var edge = new Pen(Color.FromArgb(70, 255, 255, 255), 1f)) g.DrawPath(edge, tile);
            var c = new PointF(box.X + box.Width / 2f, box.Y + box.Height / 2f);
            using (var dots = new SolidBrush(Color.FromArgb(220, 230, 232, 238)))
                for (var k = -1; k <= 1; k++) g.FillEllipse(dots, c.X + k * 4.5f * _s - 1.6f * _s, c.Y - 1.6f * _s, 3.2f * _s, 3.2f * _s);
            if (Sites.Skip(_shown).Any(s => IsOn(s.Id)))
                using (var fill = new SolidBrush(Color.FromArgb(235, 240, 242, 246)))
                    g.FillEllipse(fill, c.X - 1.6f * _s, Math.Min(Height - 3.2f * _s - 1, box.Bottom + 3.5f * _s), 3.2f * _s, 3.2f * _s);
        }
        for (var i = 0; i < _shown; i++)
        {
            var (id, _, _, accent) = Sites[i];
            var box = TileRect(i);
            var on = IsOn(id);
            var hot = i == _hover;
            using var tile = Theme.Rounded(box, radius);
            // The logo in its own colours when its tab is in the row; in black and white, quieter but still easy to
            // recognise, when it is not.
            // Smooth corners: the tile is made at its real size and drawn 1:1, never cut by a clip region.
            CreativeLogos.DrawRounded(g, LogoOf(id), box, radius, on ? null : hot ? 0.9f : 0.62f);
            // Lit: a small dot under it, like an open app on a dock.
            if (on)
            {
                var dot = 3.2f * _s;
                using var fill = new SolidBrush(Theme.Modern ? Color.FromArgb(235, 240, 242, 246) : accent);
                g.FillEllipse(fill, box.X + box.Width / 2f - dot / 2f, Math.Min(Height - dot - 1, box.Bottom + 3.5f * _s), dot, dot);
            }
            else if (hot)
            {
                using var edge = new Pen(Color.FromArgb(140, 200, 206, 222), Math.Max(1f, _s));
                g.DrawPath(edge, tile);
            }
        }
    }

    /// <summary>Black and white (luminance weights), dimmed to <paramref name="level"/> and kept opaque.</summary>
    private static ColorMatrix Gray(float level)
    {
        float r = 0.299f * level, g = 0.587f * level, b = 0.114f * level;
        return new ColorMatrix([
            [r, r, r, 0, 0],
            [g, g, g, 0, 0],
            [b, b, b, 0, 0],
            [0, 0, 0, 1, 0],
            [0.04f, 0.04f, 0.04f, 0, 1]
        ]);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var hit = HitIndex(e.Location);
        if (hit == _hover) return;
        _hover = hit;
        Invalidate();
        var tip = hit < 0 ? null : hit == MoreIndex ? "Mais criativos" : Sites[hit].Title + (IsOn(Sites[hit].Id) ? " · clique para tirar a aba" : " · clique para mostrar a aba");
        if (tip == _lastTip) return;
        _lastTip = tip;
        if (tip is null) _tips.Hide(this); else _tips.SetToolTip(this, tip);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        _hover = -1;
        _lastTip = null;
        _tips.Hide(this);
        Invalidate();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button == MouseButtons.Right) { ShowChoice(e.Location); return; }
        if (e.Button != MouseButtons.Left || HitIndex(e.Location) is not (>= 0 and var i)) return;
        if (i == MoreIndex) { ShowMore(); return; }
        var id = Sites[i].Id;
        _form.SetCreativeStartup(id, !IsOn(id));
        // The tip follows the new state at once, the pointer still on the same logo.
        _lastTip = Sites[i].Title + (IsOn(id) ? " · clique para tirar a aba" : " · clique para mostrar a aba");
        _tips.SetToolTip(this, _lastTip);
        Invalidate();
    }

    /// <summary>Right click: which services have a logo here.</summary>
    private void ShowChoice(Point at)
    {
        _choice?.Dispose();
        _choice = AppMenu.Create(_s);
        // the whole bar is editable here, not only the creative sites.
        _form.FillBarTools(_choice, _choice.Items);
        CentralForm.KeepWhileChoosing(_choice);
        _choice.Show(this, at);
    }

    private ContextMenuStrip? _more, _choice;

    /// <summary>The services that did not fit, each with its logo and a check when its tab is in the row.</summary>
    private void ShowMore()
    {
        _more?.Dispose();
        // The app's menu style: the logo, and the check in its own column when the tab is in the row.
        _more = AppMenu.Create(_s);
        _more.ShowCheckMargin = true;
        foreach (var (id, title, _, _) in Sites.Skip(_shown))
        {
            var item = AppMenu.Item(_more, title, () => { _form.SetCreativeStartup(id, !IsOn(id)); Invalidate(); });
            item.Image = LogoOf(id);
            item.Checked = IsOn(id);
            _more.Items.Add(item);
        }
        _more.Show(this, new Point((int)TileRect(_shown).X, Height));
    }

    protected override void Dispose(bool disposing) { if (disposing) { _tips.Dispose(); _more?.Dispose(); _choice?.Dispose(); } base.Dispose(disposing); }

    // ---------------------------------------------------------------- logos

    private static Image LogoOf(string id)
    {
        // The official icons first, then the older bundled logos, then a site's own icon.
        if (CreativeLogos.Get(id) is { } official) return official;
        if (id == "magnific" && Magnific.Value is { } m) return m;
        if (id == "higgsfield" && Higgsfield.Value is { } h) return h;
        lock (Seen)
        {
            if (Seen.TryGetValue(id, out var seen)) return seen;
            var file = Path.Combine(IconFolder, id + ".png");
            if (File.Exists(file))
            {
                try
                {
                    using var source = Image.FromFile(file);
                    return Seen[id] = new Bitmap(source);
                }
                catch (Exception ex) when (ex is IOException or OutOfMemoryException or ArgumentException or UnauthorizedAccessException) { }
            }
        }
        return MonitorForm.ServiceTile(id);
    }

    /// <summary>
    /// The site's own icon, once its page showed it: kept for the logo row (and on disk, for the next opening).
    /// True when it is new for that site.
    /// </summary>
    internal static bool Remember(string id, Image icon)
    {
        if (!CreditChoice.All.Contains(id)) return false;
        lock (Seen)
        {
            if (Seen.ContainsKey(id)) return false;
            var copy = new Bitmap(icon);
            Seen[id] = copy;
            try
            {
                Directory.CreateDirectory(IconFolder);
                copy.Save(Path.Combine(IconFolder, id + ".png"), ImageFormat.Png);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.ExternalException) { }
            return true;
        }
    }

    private static Image? Load(string name)
    {
        try { return MonitorForm.LoadLogo(name); }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException) { return null; }
    }
}
