namespace AIUsageMonitor;

/// <summary>
/// The sums of the Central's footer that need no window, so they also run on the Mac
/// (CentralFooterFitLogicChecks). Two problems of that round live here:
/// <list type="bullet">
/// <item>at 749 px the footer drew the rooms with the code of "only the cards" (columns × 1000 + width): the rooms took
/// that code as a column 3000 units wide and the cards came out as strips 40 px tall. The footer now follows what the
/// panel really draws (<see cref="CardsAlone"/>), and a code of the grid read as a width is always its width
/// (<see cref="ColumnWidth"/>).</item>
/// <item>"only the cards" came out taller than the rooms with their cards (two rows of three at reading size). The
/// cards alone now take the arrangement that shows them largest under a height that is less than the rooms' footer
/// (<see cref="CardsBottom"/>), and never smaller than a useful size.</item>
/// </list>
/// </summary>
internal static class CentralFooterFit
{
    /// <summary>The footer's code for "only the cards" (<see cref="MonitorForm.FooterGridCode"/>).</summary>
    internal const float GridCode = 1000;
    /// <summary>The share of the window the cards alone may take along the bottom while the rooms' footer is not known.</summary>
    internal const float CardsShare = 0.36f;
    /// <summary>With the rooms' footer known (same window), the cards alone take at most this part of its height.</summary>
    internal const float BelowRooms = 0.9f;
    /// <summary>Under this zoom (per unit of the screen's scale) a card is not read: 296 units become 148 px at 100%.</summary>
    internal const float MinUsefulZoom = 0.5f;

    /// <summary>
    /// The footer shows the cards alone: the panel says whether it draws rooms (<paramref name="rooms"/>, null when it
    /// does not say); only then the user's choice (<paramref name="cardsOnly"/>). A choice the panel does not follow yet
    /// (settings from the file, a check that switches the look by hand) can no longer give the rooms the grid's code.
    /// </summary>
    internal static bool CardsAlone(bool? rooms, bool cardsOnly) => rooms is { } drawn ? !drawn : cardsOnly;

    /// <summary>A footer code read as the width of a column: the grid's code (columns × 1000 + width) gives its width.</summary>
    internal static float ColumnWidth(float code) => code >= GridCode ? code % GridCode : code;

    internal readonly record struct CardsChoice(int Columns, float Cell, float Zoom, float Height);

    /// <summary>
    /// Only the cards along the bottom: of one row, three, two or one column, the one that shows the cards largest
    /// (fewer rows win a tie, so the footer is shorter). Each card at least <paramref name="cellMin"/> wide (the zoom gives
    /// way on a very narrow window) and at most <paramref name="cellMax"/>; the footer no taller than
    /// <see cref="CardsShare"/> of the window nor than <see cref="BelowRooms"/> of the rooms' footer when that is known
    /// (<paramref name="roomsHeight"/> &gt; 0), unless that would make the cards smaller than <see cref="MinUsefulZoom"/>.
    /// <paramref name="sizeOf"/> is the footer's picture for a number of columns and a card width, in the panel's units.
    /// Every length on the screen (width, heights, padding) is in pixels. with the divider dragged,
    /// <paramref name="room"/> (the footer's height chosen, CentralCardsSize.RoomBottom) replaces both limits of the height.
    /// </summary>
    internal static CardsChoice CardsBottom(int items, float width, float windowHeight, float roomsHeight, float scale, float pad,
        float cellMin, float cellMax, float maxZoom, Func<int, float, SizeF> sizeOf, float room = 0)
    {
        items = Math.Max(1, items);
        var cap = Math.Max(120 * scale, windowHeight * CardsShare);
        if (roomsHeight > 0) cap = Math.Min(cap, roomsHeight * BelowRooms);
        if (room > 0) cap = room;
        var useful = MinUsefulZoom * scale;
        CardsChoice? best = null;
        foreach (var columns in new[] { items, 3, 2, 1 }.Where(c => c <= items).Distinct())
        {
            var narrow = sizeOf(columns, cellMin);
            if (narrow.Width <= 0 || narrow.Height <= 0) continue;
            var byWidth = width / narrow.Width;
            var byHeight = (cap - 2 * pad) / narrow.Height;
            var zoom = Math.Min(maxZoom, Math.Min(byWidth, byHeight));
            // Too short to read: the height gives way (the width never does).
            if (zoom < useful) zoom = Math.Min(Math.Min(maxZoom, byWidth), useful);
            if (zoom <= 0) continue;
            // At that zoom the cards widen to the whole width, up to their widest.
            var cell = Math.Min(cellMax, cellMin + Math.Max(0, width / zoom - narrow.Width) / columns);
            var height = sizeOf(columns, cell).Height * zoom + 2 * pad;
            var choice = new CardsChoice(columns, MathF.Floor(cell), zoom, height);
            if (best is not { } b || zoom > b.Zoom * 1.02f || zoom >= b.Zoom * 0.98f && height < b.Height) best = choice;
        }
        return best ?? new CardsChoice(1, cellMin, Math.Max(0.01f, Math.Min(maxZoom, width / Math.Max(1, sizeOf(1, cellMin).Width))), 0);
    }

    /// <summary>
    /// The shortest footer the cards alone can have at that width, padding included: what
    /// <see cref="CardsBottom"/> gives when no height is enough for it (the cards at the least size they are read at, in the
    /// arrangement the width lets them be that size). On a narrow or portrait window that is two rows, not one: the
    /// divider's least was one row's, and a footer dragged to anything between the two was shorter than its picture, so
    /// the cards lost their top and their bottom (1080 × 1920 at 150%: 242 px chosen for a picture of 465).
    /// </summary>
    internal static float LeastBottom(int items, float width, float scale, float pad, float cellMin, float cellMax, Func<int, float, SizeF> sizeOf) =>
        CardsBottom(items, width, 0, 0, scale, pad, cellMin, cellMax, float.MaxValue, sizeOf, room: float.Epsilon).Height;

    /// <summary>
    /// The footer's picture of the cards alone in the panel's units (as <c>MonitorForm.SceneStripSize</c> gives it): the
    /// grid of <paramref name="columns"/> cards <paramref name="cell"/> wide and <paramref name="cardHeight"/> tall, the
    /// gap between them, and the 12 × 14 the body adds around it.
    /// </summary>
    internal static SizeF GridPicture(int items, int columns, float cell, float cardHeight, float gap)
    {
        columns = Math.Clamp(columns, 1, Math.Max(1, items));
        var rows = (items + columns - 1) / columns;
        return new SizeF(columns * cell + (columns - 1) * gap + 12, rows * cardHeight + Math.Max(0, rows - 1) * gap + 14);
    }
}
