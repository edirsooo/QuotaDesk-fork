namespace AIUsageMonitor;

/// <summary>
/// How much of the Central the cards take, in sums that need no window, so they also run on the Mac
/// (CentralCardsSizeLogicChecks). Two things asked that day, about a landscape monitor at 100%:
/// <list type="bullet">
/// <item>"fica sobrando em cima e embaixo": on the right the cards alone stopped at 90% of their own size and were centred,
/// so a tall window had an empty band above and another below them. The column now takes the height it really has, up to
/// the share of the window's width the arrangement may take and to <see cref="MaxZoom"/> (<see cref="ZoomRight"/>); what
/// is left over stays under the cards, never above them (<see cref="TopOf"/>).</item>
/// <item>"arrastando essa barrinha de divisão": a divider on the inner edge of the cards. The part of the window chosen
/// with it replaces the built-in share (<see cref="RoomRight"/>, <see cref="RoomBottom"/>); it is saved as a share of the
/// window, one for the right and one for the bottom, and 0 is "automatic" (<see cref="Normalize"/>).</item>
/// </list>
/// Every length is in pixels of the screen; <c>scale</c> is the screen's (1 at 100%).
/// </summary>
internal static class CentralCardsSize
{
    /// <summary>The automatic size stops here (per unit of the screen's scale): a huge monitor does not get giant cards.</summary>
    internal const float MaxZoom = 1.5f;
    /// <summary>The cards' own size, a little under it: beyond it one arrangement is not "larger" than another (the choice of
    /// columns is the one of before , when the cards alone stopped here).</summary>
    internal const float ReadingZoom = 0.9f;
    /// <summary>Up to this many cards alone on the right stay at <see cref="ReadingZoom"/> while the
    /// size is automatic, as before that day. That few seldom reach the bottom of the column: <see cref="MaxZoom"/> only made
    /// them, and the column with them, much larger (one card on 1920 × 1040 at 100%: 444 px of column instead of 272).</summary>
    internal const int FewCards = 3;
    /// <summary>Under this width, in pixels of the screen at any scale, the scene does not draw its picture again
    /// (CentralScene.Next): neither the divider's least nor the column it gives goes under it.</summary>
    internal const int DrawnWidth = 80;
    /// <summary>A saved share outside these is not a size anyone dragged: it becomes "automatic".</summary>
    internal const double MinShare = 0.02, MaxShare = 0.9;
    /// <summary>What the page or the chat beside (above) the cards always keeps, at 100%.</summary>
    internal const float PageWidth = 520, PageHeight = 300;
    /// <summary>The divider's thickness at 100%: the padding between the cards and the page, nothing of a card.</summary>
    internal const float Grip = 6;

    /// <summary>A saved share as it is used: 0 (automatic) for anything that is not a part of the window (NaN, negative, too large).</summary>
    internal static double Normalize(double share) => double.IsFinite(share) && share >= MinShare && share <= MaxShare ? Math.Round(share, 4) : 0;

    /// <summary>The share of the window a size on the screen is (never 0: a size was chosen).</summary>
    internal static double ShareOf(float pixels, float window) =>
        window > 0 && float.IsFinite(pixels) ? Math.Clamp(Math.Round(pixels / (double)window, 4), MinShare, MaxShare) : 0;

    /// <summary>The size on the screen of a saved share (0 for "automatic").</summary>
    internal static float PixelsOf(double share, float window) => Normalize(share) is > 0 and var part ? MathF.Round((float)(part * window)) : 0;

    /// <summary>The widest part of the window the column of only the cards takes by itself: one column of them, or two.</summary>
    internal static float CardsShare(int columns) => columns <= 1 ? 0.26f : 0.37f;

    /// <summary>The largest automatic zoom of that many cards alone on the right, per unit of the screen's scale: the reading
    /// size for <see cref="FewCards"/> or fewer, <see cref="MaxZoom"/> for more (they are the ones that fill the column).</summary>
    internal static float AutoZoom(int items) => items <= FewCards ? ReadingZoom : MaxZoom;

    /// <summary>
    /// The zoom of one arrangement in the column on the right: as tall as the column (<paramref name="columnHeight"/> is
    /// what the picture has, the padding and the address row already out), no wider than <paramref name="room"/> (the
    /// column with its padding) and no larger than <paramref name="maxZoom"/>.
    /// </summary>
    internal static float ZoomRight(SizeF picture, float columnHeight, float room, float pad, float maxZoom)
    {
        if (picture.Width <= 0 || picture.Height <= 0) return 0;
        return Math.Max(0, Math.Min(maxZoom, Math.Min(columnHeight / picture.Height, (room - 2 * pad) / picture.Width)));
    }

    /// <summary>True when the height is what stopped the zoom: the picture goes from the top of the column to its bottom.</summary>
    internal static bool FillsHeight(SizeF picture, float columnHeight, float zoom) => picture.Height > 0 && zoom >= columnHeight / picture.Height - 0.0005f;

    /// <summary>
    /// Where the picture starts in the column on the right: right under the padding (and the height kept for the address
    /// row), never centred, so what is left over when the width or the largest zoom stopped the cards is only under them.
    /// </summary>
    internal static int TopOf(int missingHeight, float pad) => (int)MathF.Round(Math.Max(0, missingHeight) + pad);

    /// <summary>
    /// The narrowest column the divider gives: the arrangement that is still read (<see cref="CentralFooterFit.MinUsefulZoom"/>)
    /// in the least width; in a column too short for any of them to be read, the narrowest one as tall as the column.
    /// never under <see cref="DrawnWidth"/>. In such a short column that narrowest one was a strip
    /// the scene no longer drew (six cards in a 760 × 560 window at 100%: 77 px; the rooms in 1366 × 768 at 125%: 68 px).
    /// </summary>
    internal static float MinWidth(IEnumerable<SizeF> pictures, float columnHeight, float scale, float pad)
    {
        var useful = CentralFooterFit.MinUsefulZoom * scale;
        var all = pictures.Where(p => p.Width > 0 && p.Height > 0).ToList();
        if (all.Count == 0) return Math.Max(DrawnWidth, 2 * pad);
        var read = all.Where(p => columnHeight / p.Height >= useful).ToList();
        return Math.Max(DrawnWidth, (read.Count > 0 ? read.Min(p => p.Width * useful) : all.Min(p => p.Width * Math.Max(0, columnHeight) / p.Height)) + 2 * pad);
    }

    /// <summary>The shortest footer the divider gives the rooms with their cards: the shortest arrangement at the size it is
    /// still read (their zoom follows the height, so the picture is never taller than the footer). The cards alone never go
    /// under that size, so theirs is the height their arrangement needs at the window's width (CentralFooterFit.LeastBottom).</summary>
    internal static float MinHeight(IEnumerable<SizeF> pictures, float scale, float pad)
    {
        var all = pictures.Where(p => p.Width > 0 && p.Height > 0).ToList();
        return (all.Count == 0 ? 0 : all.Min(p => p.Height) * CentralFooterFit.MinUsefulZoom * scale) + 2 * pad;
    }

    /// <summary>A size chosen with the divider, kept between the least the cards are read at and what leaves the page its own
    /// (<paramref name="free"/> is what the cards and the page share; on a window too small for both, the cards' least wins).</summary>
    internal static float Clamp(float size, float free, float keep, float min) => Math.Clamp(size, min, Math.Max(min, free - keep));

    /// <summary>
    /// The width the user's share gives the column on the right, padding included: 0 for "automatic", otherwise the share of
    /// the window's width between <see cref="MinWidth"/> and what leaves the page <see cref="PageWidth"/>.
    /// <paramref name="pictures"/> are the arrangements the column may take, in the panel's units.
    /// </summary>
    internal static float RoomRight(double share, float windowWidth, float columnHeight, float scale, float pad, IEnumerable<SizeF> pictures) =>
        PixelsOf(share, windowWidth) is > 0 and var width
            ? MathF.Round(Clamp(width, windowWidth, PageWidth * scale, MinWidth(pictures, columnHeight, scale, pad))) : 0;

    /// <summary>
    /// The height the user's share gives the footer, padding included: 0 for "automatic", otherwise the share of the
    /// window's height between <paramref name="least"/> and what leaves the page <see cref="PageHeight"/> of
    /// <paramref name="freeHeight"/> (the window without the title, the tabs and the address row).
    /// <paramref name="least"/> is the shortest footer the cards can have, padding included (<see cref="MinHeight"/> with
    /// the rooms, CentralFooterFit.LeastBottom for the cards alone), in whole pixels upwards: the footer is never a
    /// fraction of a pixel short of its picture.
    /// </summary>
    internal static float RoomBottom(double share, float windowHeight, float freeHeight, float scale, float least) =>
        PixelsOf(share, windowHeight) is > 0 and var height
            ? MathF.Round(Clamp(height, freeHeight, PageHeight * scale, least > 0 && float.IsFinite(least) ? MathF.Ceiling(least) : 0)) : 0;

    internal readonly record struct RightChoice(int Columns, float Zoom, int Width, bool Fills);

    /// <summary>
    /// Only the cards on the right: two columns of them on a wide window with more than three, one column otherwise, and
    /// the other number when it shows the cards clearly larger (15%). By itself (<paramref name="room"/> 0) each takes the
    /// share of the window <see cref="CardsShare"/> gives it, up to <see cref="AutoZoom"/> (<see cref="MaxZoom"/> for four
    /// cards or more, the reading size for fewer), and "larger" stops counting at <see cref="ReadingZoom"/>; with the
    /// divider dragged, the width chosen (<see cref="RoomRight"/>) replaces the share, nothing but the column's height stops
    /// the cards, however few, and an arrangement too small to read gives way to one that is not.
    /// The column ends exactly as wide as its picture (<see cref="RightChoice.Width"/>, padding included; <see cref="ColumnWidth"/>).
    /// <paramref name="sizeOf"/> is the picture of a number of columns, in the panel's units.
    /// </summary>
    internal static RightChoice CardsRight(int items, float windowWidth, float columnHeight, float scale, float pad, float room, Func<int, SizeF> sizeOf)
    {
        items = Math.Max(1, items);
        var manual = room > 0;
        float Zoom(int columns) => ZoomRight(sizeOf(columns), columnHeight, manual ? room : windowWidth * CardsShare(columns), pad, manual ? float.MaxValue : AutoZoom(items) * scale);
        float Seen(float zoom) => manual ? zoom : Math.Min(zoom, ReadingZoom * scale);
        var columns = items > 3 && windowWidth >= 1100 * scale ? 2 : 1;
        if (items > 1)
        {
            var other = columns == 2 ? 1 : 2;
            var (mine, theirs, useful) = (Zoom(columns), Zoom(other), CentralFooterFit.MinUsefulZoom * scale);
            if (Seen(theirs) > Seen(mine) * 1.15f || manual && mine < useful && theirs >= useful) columns = other;
        }
        var (zoom, picture) = (Zoom(columns), sizeOf(columns));
        return new RightChoice(columns, zoom, ColumnWidth(picture.Width * zoom + 2 * pad, room), FillsHeight(picture, columnHeight, zoom));
    }

    /// <summary>
    /// The width in whole pixels of the column on the right for a picture of <paramref name="size"/>, padding included
    /// (<see cref="Ended"/>). with a size chosen on the divider (<paramref name="room"/> &gt; 0) never
    /// under <see cref="DrawnWidth"/>. The column ends at its picture, and in a column too short the picture as tall as it
    /// is narrower than the least the divider gives: the column keeps that least, with the picture in its middle, and is drawn.
    /// </summary>
    internal static int ColumnWidth(float size, float room) => room > 0 ? Math.Max(DrawnWidth, Ended(size, room)) : Ended(size, room);

    /// <summary>
    /// The column's width (or the footer's height) in whole pixels for a picture of <paramref name="size"/>, padding
    /// included: rounded up, but never past the size chosen with the divider (<paramref name="room"/>, 0 = automatic). The
    /// zoom comes from a division, and a hair over the chosen size would otherwise round up to one pixel more of it, which
    /// the next drag would save. only that one pixel is taken off. A picture that needs more than the
    /// size chosen keeps its own size (the cards alone never go under the size they are read at): ended at the size
    /// chosen, the footer was shorter than its picture and the cards were cut off at the top and at the bottom.
    /// </summary>
    internal static int Ended(float size, float room)
    {
        var whole = (int)MathF.Ceiling(size);
        return room > 0 && whole - (int)MathF.Ceiling(room) == 1 ? whole - 1 : whole;
    }
}
