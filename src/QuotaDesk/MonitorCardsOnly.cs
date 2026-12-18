namespace AIUsageMonitor;

/// <summary>
/// Only the cards: the rooms and the characters go away and the quota cards fill a
/// grid, so the panel and the Central's footer take much less room. In the Central, a landscape window gets two columns
/// of three cards on the right and a portrait one three columns of two along the bottom; the panel on its own picks the
/// grid that shows the cards largest in its window.
/// </summary>
internal sealed partial class MonitorForm
{
    private bool _cardsOnly;
    /// <summary>Columns of cards while only the cards show (0 = the rooms are on).</summary>
    private int _grid;

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool CardsOnly
    {
        get => _cardsOnly;
        set
        {
            if (_cardsOnly == value) return;
            _cardsOnly = value;
            PanelSound.Rooms = !value && !Theme.Modern;   // the cast button and the characters' effects follow the rooms
            _plan = null;
            _voxel.ReleaseBuffers();
            ApplySize();
            Invalidate();
            UpdateAnimation();
        }
    }

    /// <summary>
    /// The rooms are off: only the cards, or the modern panel (which never shows the characters). Without the voxel rooms
    /// (art missing) a custom order has no room to keep beside each card, so it shows the cards alone too.
    /// </summary>
    private bool CardsLayout => _cardsOnly || Theme.Modern || _agents.Count > 0 && !Voxel && (Custom || UseColumns);

    /// <summary>Settings → Aparência → Modelo de painel: Escritório voxel 3D or Moderno (minimalista), live.</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool Modern
    {
        get => Theme.Modern;
        set
        {
            if (Theme.Modern == value) return;
            Theme.Modern = value;
            PanelSound.Rooms = !value && !_cardsOnly;
            _plan = null;
            _voxel.ReleaseBuffers();
            ApplySize();
            Invalidate();
            UpdateAnimation();
        }
    }

    // On the panel the title bar must fit above the grid (brand, the Central's button and the row of buttons): with two
    // columns the cards widen a little instead of the Central's button landing on the brand. The footer has no title.
    private float FullTitleMinWidth => BrandRight + 16 + 36 + 10 + ButtonCount * 33 + 4 + WindowGroupGap + 8 + Margin;
    private float TitleMinWidth => CompactHeader ? SingleColumnWidth : FullTitleMinWidth;
    private float GridCell => _inFooter ? (FooterCard >= FooterGridCode ? FooterCard % FooterGridCode : FooterCard > 0 ? FooterCard : GridCard)
        : Math.Max(_gridCellWide, Math.Max(GridCard, (TitleMinWidth - 2 * Margin - (_grid - 1) * CardGap) / Math.Max(1, _grid)));

    /// <summary>
    /// The cards
    /// widen to the window instead of stopping at their own width and being centred. Standalone: set by FitLayout.
    /// </summary>
    private float _gridCellWide;
    /// <summary>Widest a stretched card gets, so the bars and the "Renova em" box keep their proportions.</summary>
    internal const float GridCellMax = 400;
    internal const float GridCellMin = GridCard;
    public int CardCount => ItemCount;
    internal const float CardsMargin = Margin, CardsGap = CardGap;
    /// <summary>The Central's footer code for "only the cards": columns × 1000 + the width of each card.</summary>
    internal const float FooterGridCode = 1000;
    /// <summary>The footer draws rooms (not only the cards): the column on the right then keeps them above their cards.</summary>
    public bool FooterHasRooms => !CardsLayout && Voxel;
    private int GridRows => (ItemCount + _grid - 1) / Math.Max(1, _grid);
    private int GridWidth => (int)Math.Ceiling(2 * Margin + _grid * GridCell + (_grid - 1) * CardGap);
    /// <summary>A card of the grid: 12 units shorter in the modern panel (Theme.BodyLift).</summary>
    private float GridCardHeight => CardHeight - Theme.BodyLift;
    /// <summary>A card's height in the footer's grid, for the Central's sums (CentralFooterFit.GridPicture).</summary>
    internal static float FooterGridCardHeight => CardHeight - Theme.BodyLift;
    private int GridHeight => (int)Math.Ceiling(TitleHeight + GridRows * GridCardHeight + Math.Max(0, GridRows - 1) * CardGap + 16);

    /// <summary>The Central's arrangement turned into columns of cards: the row stays a row, the column on the right is two wide, the rest three.</summary>
    private int FooterGrid => !CardsLayout || ItemCount == 0 ? 0
        : FooterCard >= FooterGridCode ? Math.Clamp((int)(FooterCard / FooterGridCode), 1, ItemCount)
        : FooterCard == 0 ? ItemCount
        : Math.Min(ItemCount, FooterCard is <= -2 and > -3 ? 2 : 3);

    private RectangleF GridSlot(int index)
    {
        var (column, row) = (index % _grid, index / _grid);
        var inRow = Math.Min(_grid, ItemCount - row * _grid);
        var x = Margin + (_grid - inRow) * (GridCell + CardGap) / 2 + column * (GridCell + CardGap);   // a short last row sits in the middle
        return new RectangleF(x, TitleHeight + row * (GridCardHeight + CardGap), GridCell, GridCardHeight);
    }
}
