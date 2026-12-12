namespace AIUsageMonitor;

/// <summary>Choose column count in logical units, independent of a particular display or window handle.</summary>
internal static class PanelGrid
{
    // Four visible cards make two pairs in automatic mode. A short final row is centred by SideSlot/GridSlot.
    internal static int ColumnsFor(int mode, int count, float available, float header)
    {
        var columns = Math.Min(count, mode is >= 1 and <= 3 ? mode : count == 4 ? 2 : 3);
        while (columns > 1)
        {
            var width = 2 * MonitorForm.CardsMargin + columns * MonitorForm.GridCellMin + (columns - 1) * MonitorForm.CardsGap;
            if (Math.Max(header, width) <= available) break;
            columns--;
        }
        return columns;
    }
}

internal sealed partial class MonitorForm
{
    // -1 preserves the old tray row and free-window sizing. Zero is the adaptive layout.
    // A fixed preference is a maximum: shrinking the window never clips a card horizontally.
    private int _panelColumns = -1;
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public int PanelColumns
    {
        get => _panelColumns;
        set
        {
            var mode = value is >= -1 and <= 3 ? value : 0;
            if (_panelColumns == mode) return;
            _panelColumns = mode;
            _scroll = 0;
            ApplyCards();
        }
    }

    private bool UseColumns => _panelColumns >= 0 && ItemCount > 0;
    private const int SingleColumnWidth = (int)GridCellMax + Margin * 2;
    private bool CompactHeader => !_inFooter && _panelColumns >= 0 && (_grid == 1 || _cells && _side == 1);

    // The compact tray panel chooses its own bounds. A snapped, manually sized or full-screen panel keeps its bounds.
    // Both use the existing drawing, hit testing and drag slots. Compact() still owns the Central's independent layout.
    private Size FitColumns(Size bounds, bool tray)
    {
        var floor = ReadableFloor;
        var natural = PanelScale * DeviceDpi / 96f;
        var count = PanelGrid.ColumnsFor(_panelColumns, ItemCount, bounds.Width / floor, FullTitleMinWidth);
        _columns = 0;
        _gridCellWide = 0;
        _minLogicalWidth = SingleColumnWidth;
        _sideCard = GridCard;
        _grid = CardsLayout ? count : 0;
        _side = _grid == 0 ? count : 0;
        _cells = _side > 0;
        // On a short, wide monitor the room can sit beside its card and save a scroll.
        if (_cells && TotalHeight * floor > bounds.Height &&
            Math.Ceiling(2 * Margin + count * SideCell + (count - 1) * CardGap) * floor <= bounds.Width)
            _cells = false;

        var maxWidthScale = bounds.Width / (float)LogicalWidth;
        var maxHeightScale = bounds.Height / (float)TotalHeight;
        // Leave the full card width readable. Vertical overflow uses the wheel, keyboard and drag edge scrolling.
        var preferredScale = maxHeightScale < floor ? natural : maxHeightScale;
        if (tray)
        {
            var minimum = Math.Max(BaseMinimum.Width / (float)LogicalWidth, BaseMinimum.Height / (float)TotalHeight);
            preferredScale = Math.Max(minimum, Math.Min(natural, preferredScale));
        }
        _scale = Math.Min(maxWidthScale, preferredScale);
        if (!tray && _grid > 0)
            _gridCellWide = Math.Min(GridCellMax, (MathF.Floor(bounds.Width / _scale) - 2 * Margin - (_grid - 1) * CardGap) / _grid);
        if (tray)
            bounds = new Size(Math.Min(bounds.Width, (int)Math.Ceiling(LogicalWidth * _scale)),
                Math.Min(bounds.Height, (int)Math.Ceiling(TotalHeight * _scale)));
        _offset = new PointF(Math.Max(0, (bounds.Width - LogicalWidth * _scale) / 2), ScrollOrCentre(bounds));
        return bounds;
    }

    private void ScrollPanel(float requested)
    {
        var next = Math.Clamp(requested, 0, _scrollMax);
        if (_scroll == next) return;
        _scroll = next;
        _offset = new PointF(_offset.X, -_scroll);
        _hover = _hoverTask = null;
        UpdateTip(null);
        Invalidate();
    }

    private void RevealFocusedPart()
    {
        if (_scrollMax <= 0 || _keyNavId is null) return;
        var parts = KeyParts();
        var focused = KeyNavIndex(parts);
        if (focused >= 0) RevealPart(parts[focused].Rect);
    }

    private void RevealPart(RectangleF part)
    {
        if (_scrollMax <= 0) return;
        var pad = 8 * _scale;
        var top = part.Top * _scale - pad;
        var bottom = part.Bottom * _scale + pad - ClientSize.Height;
        if (top < _scroll || bottom > top) ScrollPanel(top);
        else if (bottom > _scroll) ScrollPanel(bottom);
    }
}
