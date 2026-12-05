using System.Drawing.Drawing2D;

namespace AIUsageMonitor;

/// <summary>
/// Reordering by dragging: press a card, move it past a few pixels and drop it on another one's place.
/// A press that does not travel stays the click it always was. The Central's footer uses the same card lookup.
/// </summary>
internal sealed partial class MonitorForm
{
    private string? _dragId, _dropId;
    private Point _dragStart;
    private bool _dragging, _pressed, _suppressed;
    /// <summary>The mouse buttons held right now (the checks replace it).</summary>
    internal Func<MouseButtons> HeldButtons = () => MouseButtons;

    internal bool Dragging => _dragging;
    internal string? DropTargetForTests => _dropId;

    /// <summary>The card at a point of the drawing; <paramref name="rooms"/> also counts the room that goes with it.</summary>
    private string? CardIdAt(PointF p, bool rooms)
    {
        foreach (var item in Slots)
            if (RectOfItem(item).Contains(p)) return ItemId(item);
        if (rooms && _side > 0 && _grid == 0)
            for (var slot = 0; slot < ItemCount; slot++)
                if (SideSlot(slot).Room.Contains(p)) return ItemId(Slots[slot]);
        return null;
    }

    private RectangleF RectOfItem(int item) => item == TodoItem ? OrgCardRect : item == PcItem ? PcCardRect : item == MacItem ? MacCardRect : CardRect(item);

    /// <summary>Where a card is drawn, or empty while it is off screen.</summary>
    internal RectangleF RectOfCard(string id)
    {
        foreach (var item in Slots)
            if (ItemId(item) == id) return RectOfItem(item);
        return RectangleF.Empty;
    }

    /// <summary>The cards on screen, in order.</summary>
    internal IReadOnlyList<string> ShownCards => Slots.Select(ItemId).ToList();

    public string? FooterCardAt(PointF point, bool rooms) =>
        Compact(() => CardIdAt(new PointF(BodyRect.X + point.X, BodyRect.Y + point.Y), rooms));

    public RectangleF FooterCardBounds(string id) => Compact(() =>
    {
        var r = RectOfCard(id);
        if (!r.IsEmpty) r.Offset(-BodyRect.X, -BodyRect.Y);
        return r;
    });

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;
        CancelDrag();
        (_pressed, _suppressed) = (true, false);
        _dragStart = e.Location;
        _dragId = CardIdAt(ToLogical(e.Location), rooms: false);
    }

    private bool DragTo(MouseEventArgs e)
    {
        if (_dragId is null) return false;
        if ((e.Button & MouseButtons.Left) == 0) { _pressed = false; CancelDrag(); return false; }
        if (!_dragging)
        {
            var limit = 8 * DeviceDpi / 96;
            if (Math.Abs(e.X - _dragStart.X) <= limit && Math.Abs(e.Y - _dragStart.Y) <= limit) return false;
            _dragging = true;
            ClearKeyNav();
            UpdateTip(null);
            (_hover, _hoverTask) = (null, null);
        }
        var target = CardIdAt(ToLogical(e.Location), rooms: true);
        _dropId = target == _dragId ? null : target;
        Cursor = Cursors.SizeAll;
        Invalidate();
        return true;
    }

    /// <summary>
    /// The button went up. True when this is not a click: a drag ends here, or the press was given up (Esc, the mouse
    /// taken away, the cards or the window changed under it). The destination is the card under the pointer now.
    /// </summary>
    private bool DropDrag(Point at)
    {
        var (id, dragged, suppressed) = (_dragId, _dragging, _suppressed);
        var target = dragged && !suppressed ? CardIdAt(ToLogical(at), rooms: true) : null;
        (_pressed, _suppressed) = (false, false);
        CancelDrag();
        if (id is not null && target is not null && target != id) CardCatalog.Move(id, target);
        return dragged || suppressed;
    }

    internal void CancelDrag()
    {
        (_dragId, _dropId) = (null, null);
        if (!_dragging) return;
        _dragging = false;
        Cursor = Cursors.Default;
        Invalidate();
    }

    /// <summary>The press under way is given up: letting go of the button does nothing.</summary>
    private void SuppressGesture()
    {
        if (!_pressed && !_dragging) return;
        CancelDrag();
        _suppressed = true;
    }

    /// <summary>Esc during a drag: nothing moves, and letting go of the button does nothing either.</summary>
    private void AbortDrag()
    {
        if (_dragging) SuppressGesture();
    }

    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        base.OnMouseCaptureChanged(e);
        // Taken away with the button still down (another window, a dialog): the gesture is over.
        if (!Capture && (HeldButtons() & MouseButtons.Left) != 0) SuppressGesture();
    }

    private void PaintDrag(Graphics g)
    {
        if (!_dragging || _dragId is null) return;
        PaintDragMarks(g, RectOfCard(_dragId), _dropId is null ? RectangleF.Empty : RectOfCard(_dropId), 1f);
    }

    /// <summary>The card being carried fades under a dashed edge; the place it would go gets a cyan ring.</summary>
    internal static void PaintDragMarks(Graphics g, RectangleF from, RectangleF to, float scale)
    {
        var state = g.Save();
        g.SmoothingMode = SmoothingMode.AntiAlias;
        if (!from.IsEmpty)
        {
            using var path = Theme.Rounded(from, 8 * scale);
            using var veil = new SolidBrush(Color.FromArgb(150, 4, 8, 16));
            using var dashed = new Pen(Color.FromArgb(200, 235, 242, 255), 1.6f * scale) { DashStyle = DashStyle.Dash };
            g.FillPath(veil, path);
            g.DrawPath(dashed, path);
        }
        if (!to.IsEmpty)
        {
            using var path = Theme.Rounded(RectangleF.Inflate(to, -1.5f * scale, -1.5f * scale), 8 * scale);
            using var glow = new SolidBrush(Color.FromArgb(30, Theme.Cyan));
            using var ring = new Pen(Theme.Cyan, 3f * scale);
            g.FillPath(glow, path);
            g.DrawPath(ring, path);
        }
        g.Restore(state);
    }
}
