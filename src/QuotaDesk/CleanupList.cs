using System.Drawing.Drawing2D;
using System.Globalization;

namespace AIUsageMonitor;

/// <summary>
/// The review list of the cleanup window: groups with a tick for the whole group, lines with a tick each, columns for
/// path, reason, size and date. Painted by hand and virtual (only the lines on screen are drawn), so 50 000 lines
/// scroll like 50. Keyboard: arrows, Page Up/Down, Home/End, Space ticks, Left/Right close and open a group.
/// </summary>
internal sealed class CleanupList : Control
{
    public sealed class Group
    {
        public string Key = "";
        public string Title = "";
        public string? Hint;
        public bool Selectable;
        public bool Collapsed;
        public Color Accent = Theme.Cyan;
        public List<Row> Rows = [];
    }

    public sealed class Row
    {
        public CleanupItem? Item;
        public string Text = "", Count = "", Chip = "", Why = "", FullPath = "";
        public long Bytes;
        public DateTime? Date, Access;
        public bool Selectable;
    }

    private const float HeaderH = 26, GroupH = 32, RowH = 28, Bar = 10;
    private static readonly CultureInfo Pt = CultureInfo.GetCultureInfo("pt-BR");
    private List<Group> _groups = [];
    private readonly List<(Group Group, Row? Row)> _flat = [];
    private readonly List<float> _y = [];
    private readonly List<int> _starts = [];
    private float _content, _scroll;
    private int _focus = -1;
    private bool _dragging;
    private float _dragFrom, _dragScroll;
    private readonly Dictionary<string, bool> _collapsed = [];

    public float Zoom = 1;
    public bool ReadOnly;
    public string[] EmptyText = [];
    /// <summary>What divides the folders of a path: '\' on Windows, '/' for the Mac.</summary>
    public char Separator = '\\';
    /// <summary>
    /// The window's own lock for marking everything: the buttons and Ctrl+A ask the same question, so the
    /// shortcut cannot change the ticks while the window is preparing, sending, returning or reading again.
    /// </summary>
    public Func<bool>? CanSetAll;
    private bool _hasDates;
    public event Action? SelectionChanged, FocusChanged;
    private readonly ToolTip _tips = new() { InitialDelay = 500, ReshowDelay = 100, AutoPopDelay = 12000 };
    private int _tipIndex = -1;

    public CleanupList()
    {
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        BackColor = Theme.Skin(Color.FromArgb(14, 17, 30));
        TabStop = true;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _tips.Dispose();
        base.Dispose(disposing);
    }

    public Row? Current => _focus >= 0 && _focus < _flat.Count ? _flat[_focus].Row : null;

    /// <summary>The lines that can be ticked (selectable group, selectable line, with an item).</summary>
    private IEnumerable<Row> Tickable => _groups.Where(g => g.Selectable).SelectMany(g => g.Rows).Where(r => r.Selectable && r.Item is not null);

    /// <summary>
    /// "Selecionar tudo" / "Limpar seleção": every line that can be ticked, in one go. Protected and skipped
    /// groups and lines that are only notes stay as they are. Returns whether anything changed.
    /// </summary>
    public bool SetAll(bool on)
    {
        if (ReadOnly || CanSetAll?.Invoke() == false) return false;
        var changed = false;
        foreach (var r in Tickable)
            if (r.Item!.Checked != on) { r.Item.Checked = on; changed = true; }
        if (!changed) return false;
        Invalidate();
        SelectionChanged?.Invoke();
        return true;
    }

    /// <summary>Ticked lines and their size, and how many lines could be ticked at all.</summary>
    public (int Count, long Bytes, int Tickable) Totals()
    {
        int count = 0, all = 0;
        long bytes = 0;
        foreach (var r in Tickable)
        {
            all++;
            if (r.Item!.Checked) { count++; bytes += r.Bytes; }
        }
        return (count, bytes, all);
    }

    private float LogicalWidth => Width / Zoom;
    private float LogicalHeight => Height / Zoom;
    private float View => LogicalHeight - HeaderH;

    /// <summary>
    /// New content. Closed/open groups and the focused item are kept across refreshes (the scan adds while you look).
    /// Only the groups that changed are laid out again: a group whose rows are the same as before keeps
    /// its object and its lines, and the lines of the groups before and after the changed ones are not rebuilt.
    /// </summary>
    public void SetGroups(List<Group> groups)
    {
        var focusedItem = Current?.Item;
        var focusedGroup = _focus >= 0 && _focus < _flat.Count && _flat[_focus].Row is null ? _flat[_focus].Group.Key : null;
        var anchorIdx = _scroll > 0 ? IndexAt(HeaderH) : -1;
        var anchorItem = anchorIdx >= 0 && anchorIdx < _flat.Count ? _flat[anchorIdx].Row?.Item : null;
        var anchorGroup = anchorIdx >= 0 && anchorIdx < _flat.Count && _flat[anchorIdx].Row is null ? _flat[anchorIdx].Group.Key : null;
        var anchorOffset = anchorIdx >= 0 && anchorIdx < _y.Count ? _scroll - _y[anchorIdx] : 0f;

        foreach (var g in _groups) _collapsed[g.Key] = g.Collapsed;
        var old = new Dictionary<string, Group>();
        foreach (var g in _groups) old.TryAdd(g.Key, g);
        groups = new List<Group>(groups);
        for (var i = 0; i < groups.Count; i++)
        {
            if (old.TryGetValue(groups[i].Key, out var before) && Same(before, groups[i])) groups[i] = before;
            else if (_collapsed.TryGetValue(groups[i].Key, out var c)) groups[i].Collapsed = c;
        }
        LayOut(groups);
        _hasDates = groups.Any(g => g.Rows.Any(r => r.Date is not null));
        _focus = focusedItem is not null ? _flat.FindIndex(f => f.Row?.Item == focusedItem)
            : focusedGroup is not null ? _flat.FindIndex(f => f.Row is null && f.Group.Key == focusedGroup) : -1;
        if (anchorItem is not null && _flat.FindIndex(f => f.Row?.Item == anchorItem) is var newAnchor and >= 0)
            _scroll = _y[newAnchor] + anchorOffset;
        else if (anchorGroup is not null && _flat.FindIndex(f => f.Row is null && f.Group.Key == anchorGroup) is var newGrp and >= 0)
            _scroll = _y[newGrp] + anchorOffset;
        Clamp();
        Invalidate();
    }

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal float ScrollOffsetForTests { get => _scroll; set { _scroll = value; Clamp(); } }
    internal void FocusRowForTests(int index) { if (index >= 0 && index < _flat.Count) _focus = index; }

    /// <summary>How many groups the last <see cref="SetGroups"/> kept as they were (for the self-test).</summary>
    internal int Reused { get; private set; }
    /// <summary>How many lines the last <see cref="SetGroups"/> laid out again (for the self-test).</summary>
    internal int Relaid { get; private set; }

    private static bool Same(Group a, Group b)
    {
        if (a.Title != b.Title || a.Hint != b.Hint || a.Selectable != b.Selectable || a.Accent != b.Accent || a.Rows.Count != b.Rows.Count) return false;
        for (var i = 0; i < a.Rows.Count; i++)
        {
            Row x = a.Rows[i], y = b.Rows[i];
            if (!ReferenceEquals(x.Item, y.Item) || x.Bytes != y.Bytes || x.Selectable != y.Selectable || x.Date != y.Date || x.Access != y.Access
                || x.Text != y.Text || x.Count != y.Count || x.Chip != y.Chip || x.Why != y.Why || x.FullPath != y.FullPath) return false;
        }
        return true;
    }

    /// <summary>
    /// Reuses any unchanged group segment by key/reference, even between two changed groups
    /// (e.g. A and C change with a large B in the middle), only adjusting offsets for shifted segments.
    /// </summary>
    private void LayOut(List<Group> groups)
    {
        var before = _groups;
        if (_starts.Count != before.Count || before.Count == 0)
        {
            _groups = groups;
            Flatten();
            Reused = 0;
            Relaid = _flat.Count;
            return;
        }
        var oldSpan = new Dictionary<Group, (int Start, int Count)>(ReferenceEqualityComparer.Instance);
        for (var k = 0; k < before.Count; k++)
        {
            var start = _starts[k];
            var end = k + 1 < _starts.Count ? _starts[k + 1] : _flat.Count;
            oldSpan.TryAdd(before[k], (start, end - start));
        }

        var nextFlat = new List<(Group Group, Row? Row)>();
        var nextY = new List<float>();
        var nextStarts = new List<int>(groups.Count);
        var y = 0f;
        var reused = 0;
        var relaid = 0;

        foreach (var g in groups)
        {
            nextStarts.Add(nextFlat.Count);
            if (oldSpan.TryGetValue(g, out var span) && span.Count > 0 && ReferenceEquals(_flat[span.Start].Group, g))
            {
                reused++;
                var oldBaseY = _y[span.Start];
                var shift = y - oldBaseY;
                for (var j = 0; j < span.Count; j++)
                {
                    nextFlat.Add(_flat[span.Start + j]);
                    nextY.Add(_y[span.Start + j] + shift);
                }
                var spanHeight = span.Count == 1
                    ? GroupH
                    : (_y[span.Start + span.Count - 1] - oldBaseY) + (_flat[span.Start + span.Count - 1].Row is null ? GroupH : RowH);
                y += spanHeight;
                continue;
            }
            nextFlat.Add((g, null)); nextY.Add(y); y += GroupH; relaid++;
            if (g.Collapsed) continue;
            foreach (var r in g.Rows) { nextFlat.Add((g, r)); nextY.Add(y); y += RowH; relaid++; }
        }

        _flat.Clear(); _flat.AddRange(nextFlat);
        _y.Clear(); _y.AddRange(nextY);
        _starts.Clear(); _starts.AddRange(nextStarts);
        _content = y;
        _groups = groups;
        Reused = reused;
        Relaid = relaid;
    }

    /// <summary>Where each group's header sits in the flat list.</summary>
    private void Starts()
    {
        _starts.Clear();
        var index = 0;
        foreach (var g in _groups) { _starts.Add(index); index += 1 + (g.Collapsed ? 0 : g.Rows.Count); }
    }

    public void FocusFirstItem()
    {
        _focus = _flat.FindIndex(f => f.Row is not null);
        Invalidate();
        FocusChanged?.Invoke();
    }

    private void Flatten()
    {
        _flat.Clear(); _y.Clear();
        float y = 0;
        foreach (var g in _groups)
        {
            _flat.Add((g, null)); _y.Add(y); y += GroupH;
            if (g.Collapsed) continue;
            foreach (var r in g.Rows) { _flat.Add((g, r)); _y.Add(y); y += RowH; }
        }
        _content = y;
        Starts();
    }

    private void Clamp() => _scroll = Math.Clamp(_scroll, 0, Math.Max(0, _content - View));

    private int IndexAt(float logicalY)
    {
        var y = logicalY - HeaderH + _scroll;
        if (y < 0 || _flat.Count == 0) return -1;
        var i = _y.BinarySearch(y);
        if (i < 0) i = ~i - 1;
        if (i < 0 || i >= _flat.Count) return -1;
        var h = _flat[i].Row is null ? GroupH : RowH;
        return y < _y[i] + h ? i : -1;
    }

    // ---------------------------------------------------------------- painting

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        g.ScaleTransform(Zoom, Zoom);
        var w = LogicalWidth;
        var text = Theme.Font("mono", 12f);
        var bold = Theme.Font("mono", 12f, FontStyle.Bold);
        var small = Theme.Font("mono", 11f);
        var chipFont = Theme.Font("mono", 10.5f);
        using var ink = new SolidBrush(Theme.Text);
        using var dim = new SolidBrush(Theme.TextDim);
        using var faint = new SolidBrush(Theme.TextFaint);
        using var edge = new Pen(Theme.Skin(Color.FromArgb(44, 52, 80)));
        var cols = Columns(w);

        if (_flat.Count == 0)
        {
            var y0 = LogicalHeight / 2 - EmptyText.Length * 11;
            using var center = new StringFormat { Alignment = StringAlignment.Center };
            for (var i = 0; i < EmptyText.Length; i++)
                g.DrawString(EmptyText[i], i == 0 ? bold : text, i == 0 ? ink : dim, new RectangleF(0, y0 + i * 22, w, 22), center);
            g.DrawRectangle(edge, 0, 0, w - 1 / Zoom, LogicalHeight - 1 / Zoom);
            return;
        }

        var first = Math.Max(0, IndexAt(HeaderH));
        if (first < 0) first = 0;
        g.SetClip(new RectangleF(0, HeaderH, w, View));
        for (var i = first; i < _flat.Count; i++)
        {
            var top = HeaderH + _y[i] - _scroll;
            if (top > LogicalHeight) break;
            var (group, row) = _flat[i];
            if (row is null) PaintGroup(g, group, top, w, i == _focus && Current is null, bold, small, dim, cols);
            else PaintRow(g, group, row, top, w, i == _focus, text, small, chipFont, ink, dim, faint, cols);
        }
        g.ResetClip();

        // Column titles stay on top while the list scrolls.
        using (var head = new SolidBrush(Theme.Skin(Color.FromArgb(18, 22, 38)))) g.FillRectangle(head, 0, 0, w, HeaderH);
        var hf = Theme.Font("mono", 10.5f, FontStyle.Bold);
        using var vcenter = new StringFormat { LineAlignment = StringAlignment.Center };
        using var right = new StringFormat { LineAlignment = StringAlignment.Center, Alignment = StringAlignment.Far };
        g.DrawString("ARQUIVO OU PASTA", hf, dim, new RectangleF(cols.Path, 0, 200, HeaderH), vcenter);
        g.DrawString("MOTIVO", hf, dim, new RectangleF(cols.Chip, 0, 200, HeaderH), vcenter);
        g.DrawString("TAMANHO", hf, dim, new RectangleF(cols.Size - 100, 0, 100, HeaderH), right);
        if (_hasDates)   // the report and the Mac have no dates: their width goes to the reason
            g.DrawString("MODIFICADO", hf, dim, new RectangleF(cols.Date, 0, 100, HeaderH), vcenter);
        g.DrawLine(edge, 0, HeaderH, w, HeaderH);

        // Scrollbar.
        if (_content > View)
        {
            var track = new RectangleF(w - Bar, HeaderH + 2, Bar - 3, View - 4);
            var thumbH = Math.Max(24, track.Height * View / _content);
            var thumbY = track.Y + (track.Height - thumbH) * (_scroll / Math.Max(1, _content - View));
            using var tb = new SolidBrush(Theme.Skin(Color.FromArgb(24, 28, 46)));
            using var th = new SolidBrush(_dragging ? Color.FromArgb(120, 130, 170) : Color.FromArgb(80, 90, 128));
            g.FillRectangle(tb, track);
            using var path = Theme.Rounded(new RectangleF(track.X, thumbY, track.Width, thumbH), 3);
            g.FillPath(th, path);
        }
        using (var frame = new Pen(Current is not null || Current == null && ContainsFocus ? Theme.Skin(Color.FromArgb(60, 72, 104)) : Theme.Skin(Color.FromArgb(44, 52, 80))))
            g.DrawRectangle(frame, 0, 0, w - 1 / Zoom, LogicalHeight - 1 / Zoom);
    }

    private readonly record struct Cols(float Check, float Path, float PathEnd, float Chip, float WhyEnd, float Size, float Date, float DateEnd);

    /// <summary>Without dates (the Mac, the report) the size sits against the scrollbar and the reason takes the room.</summary>
    private Cols Columns(float w) => Columns(w, _hasDates);

    internal static (float PathEnd, float WhyEnd, float Size) ColumnsForTests(float w, bool dates) { var c = Columns(w, dates); return (c.PathEnd, c.WhyEnd, c.Size); }

    private static Cols Columns(float w, bool dates)
    {
        var dateEnd = w - Bar - 8;
        var date = dates ? dateEnd - 70 : dateEnd;
        var size = dates ? date - 16 : dateEnd;
        var whyEnd = size - 92;
        var path = 36f;
        var pathEnd = path + (whyEnd - path) * 0.48f;
        return new Cols(12, path, pathEnd, pathEnd + 12, whyEnd, size, date, dateEnd);
    }

    private void PaintGroup(Graphics g, Group group, float top, float w, bool focused, Font bold, Font small, Brush dim, Cols cols)
    {
        using (var back = new SolidBrush(focused ? Theme.Skin(Color.FromArgb(30, 38, 64)) : Theme.Skin(Color.FromArgb(20, 25, 42)))) g.FillRectangle(back, 0, top, w - Bar, GroupH);
        using (var stripe = new SolidBrush(group.Accent)) g.FillRectangle(stripe, 0, top + 6, 3, GroupH - 12);
        if (group.Selectable)
        {
            var ticked = group.Rows.Count(r => r.Item?.Checked == true);
            Box(g, cols.Check, top + (GroupH - 14) / 2, ticked == 0 ? 0 : ticked == group.Rows.Count ? 2 : 1, group.Accent);
        }
        // Arrow: open/closed.
        using (var arrow = new SolidBrush(Theme.TextDim))
        {
            var ax = cols.Path; var ay = top + GroupH / 2;
            PointF[] tri = group.Collapsed ? [new(ax, ay - 5), new(ax + 7, ay), new(ax, ay + 5)] : [new(ax - 1, ay - 3), new(ax + 9, ay - 3), new(ax + 4, ay + 3)];
            g.FillPolygon(arrow, tri);
        }
        var count = group.Rows.Count;
        var bytes = group.Rows.Sum(r => r.Bytes);
        using var ink = new SolidBrush(group.Accent);
        using var vcenter = new StringFormat { LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter };
        var title = group.Title.ToUpper(Pt);
        g.DrawString(title, bold, ink, new RectangleF(cols.Path + 16, top, 520, GroupH), vcenter);
        var tw = g.MeasureString(title, bold).Width;
        var detail = $"· {count:N0} {(count == 1 ? "item" : "itens")}" + (group.Hint is { } h ? $" · {h}" : "");
        g.DrawString(detail, small, dim, new RectangleF(cols.Path + 20 + tw, top, cols.Size - 100 - cols.Path - tw - 20, GroupH), vcenter);
        if (bytes > 0)
        {
            using var right = new StringFormat { LineAlignment = StringAlignment.Center, Alignment = StringAlignment.Far };
            g.DrawString(DiskCleanup.Size(bytes), bold, ink, new RectangleF(cols.Size - 120, top, 120, GroupH), right);
        }
    }

    private void PaintRow(Graphics g, Group group, Row row, float top, float w, bool focused, Font text, Font small, Font chipFont, Brush ink, Brush dim, Brush faint, Cols cols)
    {
        if (focused) using (var back = new SolidBrush(Theme.Skin(Color.FromArgb(26, 34, 58)))) g.FillRectangle(back, 0, top, w - Bar, RowH);
        else if (row.Item?.Checked == true && row.Selectable) using (var back = new SolidBrush(Theme.Skin(Color.FromArgb(17, 24, 40)))) g.FillRectangle(back, 0, top, w - Bar, RowH);
        using (var sep = new Pen(Theme.Skin(Color.FromArgb(24, 29, 48)))) g.DrawLine(sep, 0, top + RowH - 0.5f, w - Bar, top + RowH - 0.5f);
        if (row.Selectable) Box(g, cols.Check, top + (RowH - 14) / 2, row.Item?.Checked == true ? 2 : 0, group.Accent);
        var main = row.Selectable ? ink : dim;
        using var vcenter = new StringFormat { LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter };
        // Path from the authorized folder down; the beginning gives way first, the name and the count stay.
        var countW = row.Count.Length > 0 ? g.MeasureString(row.Count, small).Width + 6 : 0;
        var room = cols.PathEnd - cols.Path - Math.Min(countW, (cols.PathEnd - cols.Path) * 0.45f);
        var shown = g.MeasureString(row.Text, text).Width > room ? FitStart(g, row.Text, text, room, Separator) : row.Text;
        g.DrawString(shown, text, main, new RectangleF(cols.Path, top, room + 4, RowH), vcenter);
        if (countW > 0)
        {
            var x = cols.Path + Math.Min(g.MeasureString(shown, text).Width, room) + 2;
            g.DrawString(row.Count, small, faint, new RectangleF(x, top, cols.PathEnd - x, RowH), vcenter);
        }
        // Reason: a coloured chip with the kind, then the first words of the why.
        var chipW = g.MeasureString(row.Chip, chipFont).Width + 12;
        var chip = new RectangleF(cols.Chip, top + 5, Math.Min(chipW, cols.WhyEnd - cols.Chip), RowH - 10);
        var accent = row.Selectable ? group.Accent : Theme.TextFaint;
        using (var path = Theme.Rounded(chip, 4))
        {
            using var fill = new SolidBrush(Color.FromArgb(34, accent));
            using var pen = new Pen(Color.FromArgb(150, accent));
            g.FillPath(fill, path);
            g.DrawPath(pen, path);
        }
        using (var chipInk = new SolidBrush(row.Selectable ? Theme.Mix(accent, Color.White, 0.35f) : Theme.TextDim))
            g.DrawString(row.Chip, chipFont, chipInk, new RectangleF(chip.X + 5, chip.Y, chip.Width - 6, chip.Height), vcenter);
        var whyX = chip.Right + 8;
        if (whyX < cols.WhyEnd - 20) g.DrawString(row.Why, small, dim, new RectangleF(whyX, top, cols.WhyEnd - whyX, RowH), vcenter);
        using var right = new StringFormat { LineAlignment = StringAlignment.Center, Alignment = StringAlignment.Far, FormatFlags = StringFormatFlags.NoWrap };
        if (row.Bytes > 0 || row.Selectable) g.DrawString(DiskCleanup.Size(row.Bytes), text, main, new RectangleF(cols.Size - 100, top, 100, RowH), right);
        if (row.Date is { } d) g.DrawString(d.ToString("dd/MM/yy", Pt), text, dim, new RectangleF(cols.Date, top, cols.DateEnd - cols.Date, RowH), vcenter);
    }

    /// <summary>0 empty, 1 part of the group, 2 ticked.</summary>
    private static void Box(Graphics g, float x, float y, int state, Color accent)
    {
        var r = new RectangleF(x, y, 14, 14);
        using var path = Theme.Rounded(r, 3);
        if (state == 0)
        {
            using var pen = new Pen(Color.FromArgb(120, 130, 165), 1.2f);
            g.DrawPath(pen, path);
            return;
        }
        using (var fill = new SolidBrush(accent)) g.FillPath(fill, path);
        using var mark = new Pen(Theme.Skin(Color.FromArgb(8, 12, 22)), 2f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        if (state == 1) g.DrawLine(mark, x + 3.5f, y + 7, x + 10.5f, y + 7);
        else g.DrawLines(mark, [new PointF(x + 3, y + 7.5f), new PointF(x + 6, y + 10.5f), new PointF(x + 11, y + 3.8f)]);
    }

    /// <summary>"…\" (or "…/" on the Mac) plus the end of the path that fits: the name of the thing is what matters most.</summary>
    internal static string FitStart(Graphics g, string text, Font font, float width, char separator = '\\')
    {
        var parts = text.Split(separator);
        // A path already shortened in the middle ("~/Projects/…/projeto/quadros") keeps its start, so every line of a
        // group still says where it is; folders after the "…" give way first.
        var mark = Array.IndexOf(parts, "…");
        if (mark > 0)
        {
            var head = string.Join(separator, parts[..(mark + 1)]);
            for (var skip = mark + 2; skip < parts.Length; skip++)
            {
                var candidate = head + separator + string.Join(separator, parts[skip..]);
                if (g.MeasureString(candidate, font).Width <= width) return candidate;
            }
        }
        for (var skip = 1; skip < parts.Length; skip++)
        {
            var candidate = "…" + separator + string.Join(separator, parts[skip..]);
            if (g.MeasureString(candidate, font).Width <= width) return candidate;
        }
        var tail = parts[^1].Length > 0 ? parts[^1] : text;
        for (var n = tail.Length - 1; n > 0; n--)
        {
            var candidate = "…" + tail[^n..];
            if (g.MeasureString(candidate, font).Width <= width) return candidate;
        }
        return "…";
    }

    // ---------------------------------------------------------------- input

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        Focus();
        var x = e.X / Zoom; var y = e.Y / Zoom;
        if (x >= LogicalWidth - Bar - 2 && _content > View)
        {
            _dragging = true; _dragFrom = y; _dragScroll = _scroll;
            var track = View - 4;
            var thumbH = Math.Max(24, track * View / _content);
            var thumbY = HeaderH + 2 + (track - thumbH) * (_scroll / Math.Max(1, _content - View));
            if (y < thumbY || y > thumbY + thumbH) { _scroll = (y - HeaderH - thumbH / 2) / Math.Max(1, track - thumbH) * (_content - View); Clamp(); _dragScroll = _scroll; }
            Invalidate();
            return;
        }
        var i = IndexAt(y);
        if (i < 0) return;
        MoveTo(i);
        var (group, row) = _flat[i];
        var cols = Columns(LogicalWidth);
        if (row is null)
        {
            if (group.Selectable && x < cols.Path - 4) ToggleGroup(group);
            else { group.Collapsed = !group.Collapsed; Reflow(); }
        }
        else if (x < cols.Path - 4) Toggle(row);
    }

    protected override void OnMouseDoubleClick(MouseEventArgs e)
    {
        base.OnMouseDoubleClick(e);
        var i = IndexAt(e.Y / Zoom);
        if (i >= 0 && _flat[i].Row is { } row && e.X / Zoom >= Columns(LogicalWidth).Path - 4) Toggle(row);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!_dragging)
        {
            var at = IndexAt(e.Y / Zoom);
            Cursor = e.X / Zoom < Columns(LogicalWidth).Path - 4 && at >= 0 ? Cursors.Hand : Cursors.Default;
            // The whole path on hover: the line shows only its end.
            if (at != _tipIndex)
            {
                _tipIndex = at;
                _tips.SetToolTip(this, at >= 0 && _flat[at].Row is { FullPath.Length: > 0 } r ? r.FullPath : "");
            }
            return;
        }
        var track = View - 4;
        var thumbH = Math.Max(24, track * View / _content);
        _scroll = _dragScroll + (e.Y / Zoom - _dragFrom) / Math.Max(1, track - thumbH) * (_content - View);
        Clamp();
        Invalidate();
    }

    protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); if (_dragging) { _dragging = false; Invalidate(); } }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        _scroll -= e.Delta / 120f * RowH * 3;
        Clamp();
        Invalidate();
    }

    protected override bool IsInputKey(Keys keyData) =>
        (keyData & Keys.KeyCode) is Keys.Up or Keys.Down or Keys.Left or Keys.Right or Keys.PageUp or Keys.PageDown or Keys.Home or Keys.End or Keys.Space || base.IsInputKey(keyData);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (_flat.Count == 0) return;
        var page = Math.Max(1, (int)(View / RowH) - 1);
        switch (e.KeyCode)
        {
            case Keys.A when e.Control: SetAll(true); break;
            case Keys.Down: MoveTo(Math.Min(_flat.Count - 1, _focus + 1)); break;
            case Keys.Up: MoveTo(Math.Max(0, _focus - 1)); break;
            case Keys.PageDown: MoveTo(Math.Min(_flat.Count - 1, _focus + page)); break;
            case Keys.PageUp: MoveTo(Math.Max(0, _focus - page)); break;
            case Keys.Home: MoveTo(0); break;
            case Keys.End: MoveTo(_flat.Count - 1); break;
            case Keys.Space when _focus >= 0:
                if (_flat[_focus].Row is { } row) Toggle(row); else if (_flat[_focus].Group.Selectable) ToggleGroup(_flat[_focus].Group);
                break;
            case Keys.Left when _focus >= 0:
                var g = _flat[_focus].Group;
                if (!g.Collapsed) { g.Collapsed = true; Reflow(); MoveTo(_flat.FindIndex(f => f.Group == g && f.Row is null)); }
                break;
            case Keys.Right when _focus >= 0 && _flat[_focus].Row is null:
                if (_flat[_focus].Group.Collapsed) { _flat[_focus].Group.Collapsed = false; Reflow(); }
                break;
            default: return;
        }
        e.Handled = true;
    }

    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); if (_focus < 0 && _flat.Count > 0) MoveTo(0); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

    private void MoveTo(int index)
    {
        if (index < 0 || index >= _flat.Count) return;
        _focus = index;
        var top = _y[index];
        var h = _flat[index].Row is null ? GroupH : RowH;
        if (top < _scroll) _scroll = top;
        else if (top + h > _scroll + View) _scroll = top + h - View;
        Clamp();
        Invalidate();
        FocusChanged?.Invoke();
    }

    private void Reflow()
    {
        var keep = _focus >= 0 && _focus < _flat.Count ? _flat[_focus] : default;
        Flatten();
        _focus = keep.Group is null ? -1 : _flat.FindIndex(f => f.Group == keep.Group && f.Row == keep.Row);
        if (_focus < 0 && keep.Group is not null) _focus = _flat.FindIndex(f => f.Group == keep.Group && f.Row is null);
        Clamp();
        Invalidate();
        FocusChanged?.Invoke();
    }

    private void Toggle(Row row)
    {
        if (ReadOnly || !row.Selectable || row.Item is null) return;
        row.Item.Checked = !row.Item.Checked;
        Invalidate();
        SelectionChanged?.Invoke();
    }

    private void ToggleGroup(Group group)
    {
        if (ReadOnly || !group.Selectable) return;
        var on = !group.Rows.All(r => r.Item?.Checked == true);
        foreach (var r in group.Rows) if (r.Item is not null && r.Selectable) r.Item.Checked = on;
        Invalidate();
        SelectionChanged?.Invoke();
    }
}
