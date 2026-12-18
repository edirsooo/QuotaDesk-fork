#if WITH_CENTRAL
using System.Text.Json;

namespace AIUsageMonitor;

/// <summary>
/// The size of the Central's cards without a window (CentralCardsSize), so it also runs on the Mac:
/// on the right the cards take the column's height (the 1920 × 1040 capture at 100% had a band above and another below
/// them), a huge monitor stops at the largest zoom with what is left over under the cards, the choice of columns is the
/// one of before, and the divider's share is clamped, saved, read back and refused when it is not a share.
/// One to three cards alone keep the reading size while automatic, the divider's least is never a
/// strip the scene does not draw, and the automatic footer is compared with the numbers of before the divider.
/// </summary>
internal static class CentralCardsSizeLogicChecks
{
    private const float Gap = 14, Cell = 276, Modern = 284, Office = 296, Pad = 6;
    // What the window has above the column at 100%: its frame (5 + 5), the title (42) and the tabs (40); the address row
    // (38) is kept for even while it is not showing (CentralScene.MissingHeight).
    private const float Chrome = 5 + 5 + 42 + 40, Address = 38;

    private static float Column(float windowHeight, float scale) => windowHeight - (Chrome + Address + 2 * Pad) * scale;
    private static SizeF Grid(int items, int columns, float card) => CentralFooterFit.GridPicture(items, columns, Cell, card, Gap);

    /// <summary>The column of only the cards as it was before the divider: the same sums, stopped at 90% of the cards' size.</summary>
    private static (int Columns, float Zoom) Before(int items, float width, float column, float scale, float card)
    {
        float Zoom(int columns)
        {
            var p = Grid(items, columns, card);
            return Math.Min(Math.Min(column / p.Height, (width * CentralCardsSize.CardsShare(columns) - 2 * Pad * scale) / p.Width), 0.9f * scale);
        }
        var columns = items > 3 && width >= 1100 * scale ? 2 : 1;
        if (items > 1 && Zoom(columns == 2 ? 1 : 2) > Zoom(columns) * 1.15f) columns = columns == 2 ? 1 : 2;
        return (columns, Zoom(columns));
    }

    private static CentralCardsSize.RightChoice Right(int items, float width, float height, float scale, float card, double share = 0)
    {
        var column = Column(height, scale);
        var room = CentralCardsSize.RoomRight(share, width, column, scale, Pad * scale, new[] { 1, 2 }.Select(c => Grid(items, c, card)));
        return CentralCardsSize.CardsRight(items, width, column, scale, Pad * scale, room, c => Grid(items, c, card));
    }

    private static Func<int, float, SizeF> Cards(int items, float card) => (columns, cell) => CentralFooterFit.GridPicture(items, columns, MathF.Floor(cell), card, Gap);

    /// <summary>
    /// The footer of only the cards as CentralScene works it out (RoomNow, FitCards): the least it can have at the window's
    /// width, the height the share gives, the arrangement for it and the footer's height in whole pixels.
    /// </summary>
    private static (float Least, float Room, CentralFooterFit.CardsChoice Fit, int Height) Bottom(int items, float width, float height, float scale, float card, double share, float rooms = 0)
    {
        var (pad, wide, sizeOf) = (Pad * scale, width - 2 * Pad * scale, Cards(items, card));
        var least = CentralFooterFit.LeastBottom(items, wide, scale, pad, Cell, 400, sizeOf);
        var room = CentralCardsSize.RoomBottom(share, height, height - (Chrome + Address) * scale, scale, least);
        var fit = CentralFooterFit.CardsBottom(items, wide, height, rooms, scale, pad, Cell, 400, room > 0 ? float.MaxValue : 0.9f * scale, sizeOf, room);
        return (least, room, fit, CentralCardsSize.Ended(fit.Height, room));
    }

    internal static IEnumerable<(string Name, bool Ok)> Run()
    {
        // ---- 1600 × 860 at 100%, the Moderno's six cards: two columns of three from the top of the column to its bottom
        {
            var (column, fit) = (Column(860, 1), Right(6, 1600, 860, 1, Modern));
            var picture = Grid(6, fit.Columns, Modern);
            yield return ($"1600 × 860 a 100%: 2 colunas × 3 linhas ({fit.Columns} colunas, zoom {fit.Zoom:0.000})", fit.Columns == 2 && picture.Height > picture.Width);
            yield return ($"1600 × 860 a 100%: os cartões vão de cima a baixo da coluna (sobra {column - picture.Height * fit.Zoom:0.0} px)",
                fit.Fills && Math.Abs(column - picture.Height * fit.Zoom) < 0.5f);
            yield return ($"1600 × 860 a 100%: largura dentro da parte da janela ({fit.Width} px de {1600 * CentralCardsSize.CardsShare(2):0})",
                fit.Width <= 1600 * CentralCardsSize.CardsShare(2) + 0.5f && fit.Width == (int)MathF.Ceiling(picture.Width * fit.Zoom + 2 * Pad));
        }

        // ---- the capture (a 1920 × 1040 window at 100%): a band above the cards and another below them
        {
            var column = Column(1040, 1);
            var (was, fit) = (Before(6, 1920, column, 1, Modern), Right(6, 1920, 1040, 1, Modern));
            var picture = Grid(6, 2, Modern);
            var (left, leftNow) = (column - picture.Height * was.Zoom, column - picture.Height * fit.Zoom);
            yield return ($"1920 × 1040 a 100%, antes: parava em 90% e sobravam {left:0} px, metade em cima e metade embaixo", was.Columns == 2 && Math.Abs(was.Zoom - 0.9f) < 0.001f && left > 80);
            yield return ($"1920 × 1040 a 100%, agora: os cartões ocupam a altura (sobra {leftNow:0.0} px) e ficam maiores ({fit.Zoom:0.000} contra {was.Zoom:0.000})",
                fit.Columns == 2 && fit.Fills && leftNow < 0.5f && fit.Zoom > was.Zoom * 1.1f);
            yield return ($"1920 × 1040 a 100%: a coluna cabe na parte da janela ({fit.Width} px de {1920 * CentralCardsSize.CardsShare(2):0})", fit.Width <= 1920 * CentralCardsSize.CardsShare(2));
        }

        // ---- acabamento : one to three cards alone. That few seldom reach the bottom of the column: taking its
        // height only took them to the largest zoom, much larger cards in a much wider column with the band under them still
        // there. While the size is automatic they stay at the reading size, as before; four or more still take the height.
        foreach (var (width, height, items, columns, zoom, wide) in new[] { (1600f, 860f, 1, 1, 0.9f, 272), (1600f, 860f, 2, 1, 0.9f, 272), (1600f, 860f, 3, 1, 0.8031f, 244),
            (1920f, 1040f, 1, 1, 0.9f, 272), (1920f, 1040f, 2, 1, 0.9f, 272), (1920f, 1040f, 3, 1, 0.9f, 272) })
        {
            var column = Column(height, 1);
            var (was, fit) = (Before(items, width, column, 1, Modern), Right(items, width, height, 1, Modern));
            // What the column's height and the largest zoom alone gave them .
            var grown = CentralCardsSize.ZoomRight(Grid(items, columns, Modern), column, width * CentralCardsSize.CardsShare(columns), Pad, CentralCardsSize.MaxZoom);
            yield return ($"{width:0} × {height:0} a 100%, {items} {(items == 1 ? "cartão sozinho" : "cartões sozinhos")}: tamanho de leitura, como antes ({fit.Columns} coluna, zoom {fit.Zoom:0.000}, {fit.Width} px; "
                + $"sem o limite, zoom {grown:0.000} e {MathF.Ceiling(Grid(items, columns, Modern).Width * grown + 2 * Pad):0} px)",
                fit.Columns == columns && Math.Abs(fit.Zoom - zoom) < 0.0005f && fit.Width == wide && fit.Zoom <= CentralCardsSize.ReadingZoom + 0.0005f
                && was.Columns == columns && Math.Abs(was.Zoom - zoom) < 0.0005f && grown >= fit.Zoom - 0.0005f);
        }
        foreach (var (width, height, zoom) in new[] { (1600f, 860f, 1.0035f), (1920f, 1040f, 1.2083f) })
        {
            var (was, fit) = (Before(4, width, Column(height, 1), 1, Modern), Right(4, width, height, 1, Modern));
            yield return ($"{width:0} × {height:0} a 100%, 4 cartões sozinhos: continuam crescendo além do tamanho de leitura (2 colunas, zoom {fit.Zoom:0.000} contra {was.Zoom:0.000} de antes)",
                fit.Columns == 2 && was.Columns == 2 && Math.Abs(fit.Zoom - zoom) < 0.0005f && Math.Abs(was.Zoom - 0.9f) < 0.0005f && fit.Width <= width * CentralCardsSize.CardsShare(2) + 1);
        }
        {
            var (one, wider, thinner) = (Right(1, 1920, 1040, 1, Modern), Right(1, 1920, 1040, 1, Modern, 0.3), Right(1, 1920, 1040, 1, Modern, 0.1));
            yield return ($"1920 × 1040 a 100%, 1 cartão sozinho: sem o limite a coluna ia de {one.Width} para 444 px sem chegar ao fim da altura",
                CentralCardsSize.ZoomRight(Grid(1, 1, Modern), Column(1040, 1), 1920 * CentralCardsSize.CardsShare(1), Pad, CentralCardsSize.MaxZoom) == CentralCardsSize.MaxZoom
                && MathF.Ceiling(Grid(1, 1, Modern).Width * CentralCardsSize.MaxZoom + 2 * Pad) == 444 && one.Width == 272 && !one.Fills);
            yield return ($"1 cartão sozinho com o divisor: o tamanho escolhido vale sobre o de leitura, para mais ({wider.Width} px, zoom {wider.Zoom:0.000}) e para menos ({thinner.Width} px, zoom {thinner.Zoom:0.000})",
                wider.Width == 576 && wider.Zoom > CentralCardsSize.MaxZoom && thinner.Width == 192 && thinner.Zoom < CentralCardsSize.ReadingZoom && thinner.Zoom >= CentralFooterFit.MinUsefulZoom);
            yield return ("o maior zoom automático: o de leitura até 3 cartões, o máximo de 4 em diante",
                new[] { 0, 1, 2, 3 }.All(n => CentralCardsSize.AutoZoom(n) == CentralCardsSize.ReadingZoom) && new[] { 4, 5, 6, 12 }.All(n => CentralCardsSize.AutoZoom(n) == CentralCardsSize.MaxZoom));
        }

        // ---- 1920 × 1008 at 125% and 150% (the screen that was already right): nothing smaller than before
        foreach (var scale in new[] { 1.25f, 1.5f })
            foreach (var (look, card) in new[] { ("Moderno", Modern), ("só os cartões", Office) })
            {
                var (was, fit) = (Before(6, 1920, Column(1008, scale), scale, card), Right(6, 1920, 1008, scale, card));
                yield return ($"1920 × 1008 a {scale:P0}, {look}: mesmas colunas e cartões não menores ({fit.Columns} colunas, {fit.Zoom:0.000} ≥ {was.Zoom:0.000})",
                    fit.Columns == was.Columns && fit.Zoom >= was.Zoom - 0.0005f && fit.Fills);
            }
        // With the rooms (about the panel's pictures: one, two and three columns of a room over its card): the same sums
        // with the share of each arrangement; only the largest zoom is new, and it is not reached there.
        foreach (var scale in new[] { 1.25f, 1.5f })
            foreach (var (name, tower, share) in new[] { ("1 coluna", new SizeF(288, 3198), 0.26f), ("2 colunas", new SizeF(578, 1599), 0.34f), ("3 colunas", new SizeF(868, 1066), 0.44f) })
            {
                var column = Column(1008, scale);
                var was = Math.Min(column / tower.Height, (1920 * share - 2 * Pad * scale) / tower.Width);
                var now = CentralCardsSize.ZoomRight(tower, column, 1920 * share, Pad * scale, CentralCardsSize.MaxZoom * scale);
                yield return ($"1920 × 1008 a {scale:P0}, personagens em {name}: o mesmo zoom de antes ({now:0.000})", Math.Abs(now - was) < 0.0005f);
            }

        // ---- 3840 × 2160 at 100%: the largest zoom holds, and what is left over is under the cards
        {
            var (column, fit) = (Column(2160, 1), Right(6, 3840, 2160, 1, Modern));
            var picture = Grid(6, fit.Columns, Modern);
            yield return ($"3840 × 2160 a 100%: o zoom para no máximo ({fit.Zoom:0.00} = {CentralCardsSize.MaxZoom:0.00}), sem cartões gigantes",
                fit.Columns == 2 && Math.Abs(fit.Zoom - CentralCardsSize.MaxZoom) < 0.0005f && !fit.Fills);
            var top = CentralCardsSize.TopOf((int)Address, Pad);
            var under = Column(2160, 1) + Address + 2 * Pad - top - picture.Height * fit.Zoom;
            yield return ($"3840 × 2160 a 100%: ancorado no alto (começa em {top} px, logo abaixo do endereço) e a sobra de {under:0} px fica só embaixo",
                top == (int)(Address + Pad) && under > 600 && column - picture.Height * fit.Zoom > 600);
            yield return ($"3840 × 2160 a 100%: a coluna é da largura do desenho ({fit.Width} px), não da parte da janela", fit.Width == (int)MathF.Ceiling(picture.Width * fit.Zoom + 2 * Pad) && fit.Width < 3840 * 0.3f);
        }
        yield return ("o alto da coluna: só a margem, com ou sem a altura do endereço, em qualquer escala",
            CentralCardsSize.TopOf(0, 6) == 6 && CentralCardsSize.TopOf(38, 6) == 44 && CentralCardsSize.TopOf(57, 9) == 66 && CentralCardsSize.TopOf(-5, 6) == 6);

        // ---- narrow and short windows, every number of cards: the columns of before, never wider than the share
        {
            var (same, few, inside, total) = (true, true, true, 0);
            foreach (var (width, height) in new[] { (760f, 560f), (900f, 1500f), (1100f, 700f), (1280f, 720f), (1366f, 728f), (1600f, 860f), (1920f, 1040f), (2560f, 1400f), (3840f, 2160f) })
                foreach (var scale in new[] { 1f, 1.25f, 1.5f })
                    foreach (var card in new[] { Modern, Office })
                        for (var items = 1; items <= 6; items++)
                        {
                            var (was, fit) = (Before(items, width, Column(height, scale), scale, card), Right(items, width, height, scale, card));
                            total++;
                            same &= fit.Columns == was.Columns && fit.Zoom >= was.Zoom - 0.0005f;
                            few &= items > CentralCardsSize.FewCards || Math.Abs(fit.Zoom - was.Zoom) < 0.0005f;
                            inside &= fit.Width <= width * CentralCardsSize.CardsShare(fit.Columns) + 1 && fit.Zoom <= CentralCardsSize.MaxZoom * scale + 0.0005f
                                && Grid(items, fit.Columns, card).Height * fit.Zoom <= Column(height, scale) + 0.5f;
                        }
            yield return ($"{total} janelas, escalas e quantidades de cartões: as colunas de antes, cartões nunca menores", same);
            yield return ($"{total / 2} dessas janelas, com 1 a 3 cartões: exatamente o tamanho de antes, em qualquer escala e nos dois visuais", few);
            yield return ($"{total} janelas: nunca mais largo que a parte da janela, nem mais alto que a coluna, nem acima do zoom máximo", inside);
        }
        {
            var narrow = Right(6, 900, 1500, 1, Modern);
            yield return ($"janela estreita (900 × 1500): uma coluna, da altura da coluna ou da parte da janela ({narrow.Width} px, zoom {narrow.Zoom:0.000})",
                narrow.Columns == 1 && narrow.Width <= 900 * CentralCardsSize.CardsShare(1) + 1 && narrow.Zoom >= CentralFooterFit.MinUsefulZoom);
            var least = Right(6, 760, 560, 1, Modern);
            yield return ($"janela mínima (760 × 560): duas colunas mostram os cartões maiores e a página fica com {760 - least.Width} px", least.Columns == 2 && 760 - least.Width >= 440);
        }
        yield return ("um desenho sem tamanho ou uma coluna sem espaço não dão zoom",
            CentralCardsSize.ZoomRight(SizeF.Empty, 800, 500, Pad, 1.5f) == 0 && CentralCardsSize.ZoomRight(new SizeF(578, 894), 800, 8, Pad, 1.5f) == 0);

        // ---- the divider: a share of the window, clamped
        yield return ("tamanho salvo: 0 é automático; uma parte da janela fica como está (4 casas)",
            CentralCardsSize.Normalize(0) == 0 && CentralCardsSize.Normalize(0.31) == 0.31 && CentralCardsSize.Normalize(0.3123456) == 0.3123);
        yield return ("tamanho salvo inválido vira automático: NaN, infinito, negativo, pequeno demais, grande demais",
            new[] { double.NaN, double.PositiveInfinity, double.NegativeInfinity, -0.2, -1e9, 0.001, 0.95, 1, 7, 1e300 }.All(v => CentralCardsSize.Normalize(v) == 0));
        {
            var exact = true;
            foreach (var window in new[] { 760f, 1280f, 1600f, 1920f, 2560f, 3840f, 5120f })
                for (var pixels = 160f; pixels <= window * 0.85f; pixels += 7)
                    exact &= CentralCardsSize.PixelsOf(CentralCardsSize.ShareOf(pixels, window), window) == pixels;
            yield return ("ida e volta: pixels → parte da janela → os mesmos pixels, de 760 a 5120 px", exact);
            yield return ("ida e volta: um tamanho escolhido nunca vira «automático», nem numa janela enorme; sem janela não há parte",
                CentralCardsSize.ShareOf(10, 5120) == CentralCardsSize.MinShare && CentralCardsSize.ShareOf(5000, 5120) == CentralCardsSize.MaxShare
                && CentralCardsSize.ShareOf(300, 0) == 0 && CentralCardsSize.PixelsOf(0, 1920) == 0 && CentralCardsSize.PixelsOf(double.NaN, 1920) == 0);
        }
        {
            var column = Column(1040, 1);
            var pictures = new[] { Grid(6, 1, Modern), Grid(6, 2, Modern) };
            float Room(double share, float width = 1920, float height = 1040, float scale = 1) =>
                CentralCardsSize.RoomRight(share, width, Column(height, scale), scale, Pad * scale, new[] { Grid(6, 1, Modern), Grid(6, 2, Modern) });
            yield return ("divisor à direita: sem tamanho escolhido, vale o automático", Room(0) == 0 && Room(double.NaN) == 0);
            yield return ($"divisor à direita: 30% de 1920 são {Room(0.3):0} px", Room(0.3) == 576);
            yield return ($"divisor à direita: a página fica com pelo menos {CentralCardsSize.PageWidth:0} px ({Room(0.9):0} px de 1920; a 150%, {Room(0.9, 1920, 1008, 1.5f):0})",
                Room(0.9) == 1920 - CentralCardsSize.PageWidth && Room(0.9, 1920, 1008, 1.5f) == 1920 - CentralCardsSize.PageWidth * 1.5f);
            var least = CentralCardsSize.MinWidth(pictures, column, 1, Pad);
            yield return ($"divisor à direita: o mínimo é o cartão no menor tamanho que se lê ({Room(0.02):0} px = {Cell + 12:0} × {CentralFooterFit.MinUsefulZoom} + margens)",
                Room(0.02) == least && least == (Cell + 12) * CentralFooterFit.MinUsefulZoom + 2 * Pad);
            // A short window: six cards in one column are not read at any width; the least is the two columns'.
            var shortLeast = CentralCardsSize.MinWidth(pictures, Column(860, 1), 1, Pad);
            yield return ($"divisor à direita, janela baixa: o mínimo é o das duas colunas ({shortLeast:0} px)", shortLeast == Grid(6, 2, Modern).Width * CentralFooterFit.MinUsefulZoom + 2 * Pad);
            yield return ("divisor à direita, janela estreita demais: o mínimo dos cartões vale sobre o da página", Room(0.5, 600, 1040) == least);

            // A column too short for any arrangement to be read. The least was the narrowest one as
            // tall as the column: a strip under the 80 px at which the scene stops drawing (CentralScene.Next), so the cards
            // dragged there were not drawn any more. The least stops at that width, and so does the column it gives.
            {
                var (low, cards) = (Column(560, 1), new[] { Grid(6, 1, Office), Grid(6, 2, Office) });
                var strip = cards.Min(p => p.Width * low / p.Height) + 2 * Pad;   // the least as it was
                var (floor, fit) = (CentralCardsSize.MinWidth(cards, low, 1, Pad), Right(6, 760, 560, 1, Office, 0.02));
                yield return ($"divisor à direita, coluna baixa demais (760 × 560 a 100%, só os cartões): o mínimo era uma tira de {strip:0} px, que a cena não desenha; agora é {floor:0} px e a coluna fica com {fit.Width} px",
                    cards.All(p => low / p.Height < CentralFooterFit.MinUsefulZoom) && MathF.Ceiling(strip) == 77 && floor == CentralCardsSize.DrawnWidth && fit.Width == CentralCardsSize.DrawnWidth
                    && Grid(6, fit.Columns, Office).Width * fit.Zoom + 2 * Pad <= fit.Width && Right(6, 760, 560, 1, Office, CentralCardsSize.ShareOf(fit.Width, 760)).Width == fit.Width);
                // The rooms (about the panel's pictures), 1366 × 768 at 125%: the column as CentralScene.FitWidth ends it.
                var (tall, pad, towers) = (Column(768, 1.25f), Pad * 1.25f, new[] { new SizeF(288, 3198), new SizeF(578, 1599), new SizeF(868, 1066) });
                var sliver = towers.Min(p => p.Width * tall / p.Height) + 2 * pad;
                var room = CentralCardsSize.RoomRight(0.02, 1366, tall, 1.25f, pad, towers);
                var ends = towers.Select(p => CentralCardsSize.ColumnWidth(p.Width * CentralCardsSize.ZoomRight(p, tall, room, pad, float.MaxValue) + 2 * pad, room)).ToList();
                yield return ($"divisor à direita, coluna baixa demais (1366 × 768 a 125%, personagens): o mínimo era {sliver:0} px; agora é {room:0} px, com qualquer arranjo",
                    towers.All(p => tall / p.Height < CentralFooterFit.MinUsefulZoom * 1.25f) && MathF.Round(sliver) == 68 && room == CentralCardsSize.DrawnWidth && ends.All(w => w == CentralCardsSize.DrawnWidth));
                yield return ("divisor à direita: sem desenho nenhum, o mínimo também é a largura que a cena desenha",
                    CentralCardsSize.MinWidth([], 500, 1, Pad) == CentralCardsSize.DrawnWidth && CentralCardsSize.MinWidth([SizeF.Empty], 500, 1.5f, Pad * 1.5f) == CentralCardsSize.DrawnWidth);
                yield return ("largura da coluna: o piso de 80 px só vale com um tamanho escolhido, e nunca passa dele; no automático é a do desenho",
                    CentralCardsSize.ColumnWidth(76.7f, 80) == 80 && CentralCardsSize.ColumnWidth(49.6f, 0) == 50 && CentralCardsSize.ColumnWidth(480.0001f, 480) == 480
                    && CentralCardsSize.ColumnWidth(431.4f, 480) == 432 && CentralCardsSize.ColumnWidth(480.0001f, 0) == 481);
                // Every window, scale, number of cards and size of the divider: a column the scene draws, never wider than asked.
                var (drawn, tries) = (true, 0);
                foreach (var (width, height) in new[] { (760f, 560f), (900f, 600f), (1100f, 620f), (1280f, 720f), (1366f, 728f), (1600f, 860f), (1920f, 1040f), (3840f, 2160f) })
                    foreach (var scale in new[] { 1f, 1.25f, 1.5f })
                        foreach (var card in new[] { Modern, Office })
                            for (var items = 1; items <= 6; items++)
                                for (var share = 0.02; share <= 0.9; share += 0.04)
                                {
                                    var asked = CentralCardsSize.RoomRight(share, width, Column(height, scale), scale, Pad * scale, new[] { 1, 2 }.Select(c => Grid(items, c, card)));
                                    var got = Right(items, width, height, scale, card, share).Width;
                                    tries++;
                                    drawn &= asked >= CentralCardsSize.DrawnWidth && got >= CentralCardsSize.DrawnWidth && got <= asked + 0.5f;
                                }
                yield return ($"divisor à direita, {tries} tamanhos (também em janelas baixas): a coluna nunca fica mais estreita que os {CentralCardsSize.DrawnWidth} px que a cena desenha", drawn);
            }

            var chosen = Right(6, 1920, 1040, 1, Modern, 0.25);
            yield return ($"divisor à direita em 25%: a coluna termina na largura escolhida ({chosen.Width} px) e os cartões encolhem ({chosen.Zoom:0.000})",
                chosen.Width == 480 && chosen.Columns == 2 && !chosen.Fills && Math.Abs(chosen.Zoom - (480 - 2 * Pad) / Grid(6, 2, Modern).Width) < 0.0005f);
            var wide = Right(6, 1920, 1040, 1, Modern, 0.6);
            yield return ($"divisor à direita em 60%: a altura manda e a coluna fica da largura do desenho ({wide.Width} px, não {Room(0.6):0})",
                wide.Fills && wide.Width < Room(0.6) && wide.Width == (int)MathF.Ceiling(Grid(6, 2, Modern).Width * wide.Zoom + 2 * Pad));
            var huge = Right(6, 3840, 2160, 1, Modern, 0.3);
            yield return ($"divisor à direita num monitor enorme: o tamanho escolhido passa do zoom automático ({huge.Zoom:0.00} > {CentralCardsSize.MaxZoom:0.00})",
                huge.Zoom > CentralCardsSize.MaxZoom && huge.Width <= 3840 * 0.3f + 1);
            var thin = Right(6, 1920, 1040, 1, Modern, 0.02);
            yield return ($"divisor à direita no mínimo: uma coluna que ainda se lê ({thin.Columns} coluna, zoom {thin.Zoom:0.000}, {thin.Width} px)",
                thin.Columns == 1 && thin.Zoom >= CentralFooterFit.MinUsefulZoom - 0.001f && thin.Width <= least + 1);

            // Every size the divider can give: never wider than asked, read whenever the column allows it, and what is
            // saved (the width that came out) gives the same column again.
            var (inside, read, again, sizes) = (true, true, true, 0);
            foreach (var (width, height) in new[] { (900f, 1500f), (1366f, 728f), (1600f, 860f), (1920f, 1040f), (2560f, 1400f), (3840f, 2160f) })
                foreach (var scale in new[] { 1f, 1.5f })
                    for (var items = 1; items <= 6; items++)
                        for (var share = 0.04; share <= 0.8; share += 0.02)
                        {
                            var grids = new[] { Grid(items, 1, Modern), Grid(items, 2, Modern) };
                            var asked = CentralCardsSize.RoomRight(share, width, Column(height, scale), scale, Pad * scale, grids);
                            var fit = Right(items, width, height, scale, Modern, share);
                            sizes++;
                            inside &= fit.Width <= asked + 0.5f && Grid(items, fit.Columns, Modern).Height * fit.Zoom <= Column(height, scale) + 0.5f;
                            var canRead = grids.Any(p => Column(height, scale) / p.Height >= CentralFooterFit.MinUsefulZoom * scale);
                            read &= !canRead || fit.Zoom >= CentralFooterFit.MinUsefulZoom * scale - 0.001f;
                            var saved = CentralCardsSize.ShareOf(fit.Width, width);
                            var back = Right(items, width, height, scale, Modern, saved);
                            again &= !canRead || back.Columns == fit.Columns && Math.Abs(back.Width - fit.Width) <= 1 && back.Width <= fit.Width;
                        }
            yield return ("divisor: a largura em pixels inteiros arredonda para cima, mas nunca passa do tamanho escolhido",
                CentralCardsSize.Ended(480.0001f, 480) == 480 && CentralCardsSize.Ended(479.2f, 480) == 480 && CentralCardsSize.Ended(431.4f, 480) == 432
                && CentralCardsSize.Ended(480.0001f, 0) == 481 && CentralCardsSize.Ended(312.6f, 312) == 312);
            yield return ($"divisor à direita, {sizes} tamanhos: nunca mais largo que o pedido nem mais alto que a coluna", inside);
            yield return ($"divisor à direita, {sizes} tamanhos: os cartões continuam legíveis sempre que a coluna deixa", read);
            yield return ($"divisor à direita, {sizes} tamanhos: o que foi salvo reabre do mesmo tamanho", again);
        }

        // ---- the divider along the bottom
        {
            var free = 1040 - Chrome - Address;
            float Room(double share) => Bottom(6, 1920, 1040, 1, Modern, share).Room;
            yield return ($"divisor embaixo: 30% de 1040 são {Room(0.3):0} px; sem escolha, automático", Room(0.3) == 312 && Room(0) == 0);
            yield return ($"divisor embaixo: a página fica com pelo menos {CentralCardsSize.PageHeight:0} px de altura ({Room(0.9):0} px)", Room(0.9) == free - CentralCardsSize.PageHeight);
            yield return ($"divisor embaixo: numa janela larga o mínimo é uma fileira no menor tamanho que se lê ({Room(0.02):0} px)", Room(0.02) == MathF.Round((Modern + 14) * CentralFooterFit.MinUsefulZoom + 2 * Pad));

            var (auto, taller) = (Bottom(6, 1920, 1040, 1, Modern, 0, 393).Fit, Bottom(6, 1920, 1040, 1, Modern, 0.3, 393).Fit);
            yield return ($"divisor embaixo em 30%: o rodapé termina na altura escolhida ({taller.Height:0} px) e os cartões crescem ({taller.Zoom:0.000} contra {auto.Zoom:0.000})",
                Math.Abs(taller.Height - 312) < 1 && taller.Zoom > auto.Zoom && auto.Zoom <= 0.9f + 0.0005f);
            var most = Bottom(6, 1920, 1040, 1, Modern, 0.9, 393).Fit;
            yield return ($"divisor embaixo no máximo: nunca mais alto que o pedido ({most.Height:0} de {Room(0.9):0} px)", most.Height <= Room(0.9) + 0.5f && most.Zoom >= taller.Zoom);
            var least = Bottom(6, 1920, 1040, 1, Modern, 0.02, 393).Fit;
            yield return ($"divisor embaixo no mínimo: os cartões continuam legíveis ({least.Zoom:0.000})", least.Zoom >= CentralFooterFit.MinUsefulZoom - 0.001f && least.Height <= Room(0.02) + 0.5f);
            // Against numbers, not against itself (this check compared one call with the same call).
            // They are what CentralFooterFit.CardsBottom gave BEFORE the divider existed (commit c0acb06, where there was no
            // size to choose), worked out by that code for each window: columns, the card's width, zoom and the footer's height.
            var before = new (int Items, float Width, float Height, float Scale, float Card, float Rooms, int Columns, float Cell, float Zoom, float Footer)[]
            {
                (6, 1920, 1040, 1, Modern, 393, 6, 339, 0.9f, 280.2f),
                (6, 1600, 860, 1, Modern, 0, 6, 280, 0.9f, 280.2f),
                (6, 1366, 728, 1, Office, 0, 6, 276, 0.7790564f, 253.50748f),
                (6, 1080, 1920, 1.5f, Modern, 0, 3, 300, 1.1295302f, 691.2f),
                (6, 860, 900, 1, Modern, 0, 3, 400, 0.52348995f, 324),
                (6, 1920, 1008, 1.5f, Office, 0, 6, 276, 1.0943613f, 357.252f),
                (6, 1920, 1008, 1.25f, Modern, 500, 6, 276, 1.0960875f, 341.63406f),
                (4, 1280, 720, 1.25f, Office, 0, 4, 387, 0.78774196f, 259.2f),
                (3, 1920, 1040, 1, Modern, 0, 3, 400, 0.9f, 280.2f),
                (1, 760, 560, 1, Office, 0, 1, 400, 0.6116129f, 201.6f),
            };
            var changed = before.Where(w => Bottom(w.Items, w.Width, w.Height, w.Scale, w.Card, 0, w.Rooms) is var now && !(now.Room == 0 && now.Fit.Columns == w.Columns && now.Fit.Cell == w.Cell
                && Math.Abs(now.Fit.Zoom - w.Zoom) < 0.0005f && Math.Abs(now.Fit.Height - w.Footer) < 0.05f))
                .Select(w => $"{w.Items} em {w.Width:0} × {w.Height:0} a {w.Scale:P0}").ToList();
            yield return ($"divisor embaixo: sem tamanho escolhido, o rodapé automático é o de antes do divisor em {before.Length} janelas (colunas, largura do cartão, zoom e altura){(changed.Count > 0 ? ": mudou em " + string.Join(", ", changed) : "")}",
                changed.Count == 0);
        }

        // ---- revisão : a narrow or portrait window, where one row of cards is not read. The divider's least was
        // one row's, the cards never go under the size they are read at, so they took two rows in a footer of one: cut off.
        {
            // The portrait monitor at 150%, the Moderno's six cards.
            var pad = Pad * 1.5f;
            var row = MathF.Round(CentralCardsSize.MinHeight([Grid(6, 6, Modern)], 1.5f, pad));
            var was = CentralFooterFit.CardsBottom(6, 1080 - 2 * pad, 1920, 0, 1.5f, pad, Cell, 400, float.MaxValue, Cards(6, Modern), row);
            yield return ($"1080 × 1920 a 150%, antes: o mínimo era uma fileira ({row:0} px) para um desenho de {was.Height:0} px em {was.Columns} colunas; {was.Height - row:0} px de cartão cortados",
                row == 242 && was.Columns == 3 && Math.Abs(was.Height - 465) < 0.5f && Math.Min((int)MathF.Ceiling(was.Height), (int)row) < was.Height - 200);
            var now = Bottom(6, 1080, 1920, 1.5f, Modern, 0.02);
            yield return ($"1080 × 1920 a 150%, agora: o mínimo é a altura das duas fileiras que ainda se leem ({now.Room:0} px, zoom {now.Fit.Zoom:0.000}) e o rodapé é desse tamanho ({now.Height} px)",
                now.Room == 465 && now.Fit.Columns == 3 && Math.Abs(now.Fit.Zoom - 0.75f) < 0.0005f && now.Height == 465 && now.Fit.Height <= now.Height + 0.01f);
            var auto = Bottom(6, 1080, 1920, 1.5f, Modern, 0);
            yield return ($"1080 × 1920 a 150%: o rodapé automático é o de antes ({auto.Height} px), e do mínimo até ele nada é cortado",
                // (The numbers of before the divider, c0acb06, as in the table above; it was compared with the same call.)
                auto.Room == 0 && auto.Height == 692 && auto.Fit.Columns == 3 && auto.Fit.Cell == 300 && Math.Abs(auto.Fit.Zoom - 1.1295302f) < 0.0005f && Math.Abs(auto.Fit.Height - 691.2f) < 0.05f
                && Enumerable.Range(0, auto.Height).All(pixels => Bottom(6, 1080, 1920, 1.5f, Modern, CentralCardsSize.ShareOf(pixels, 1920)) is var b && b.Fit.Height <= b.Height + 0.01f && b.Height <= b.Room));
        }
        foreach (var (width, height, scale, look, card) in new[] { (1200f, 1920f, 1.5f, "Moderno", Modern), (860f, 900f, 1f, "Moderno", Modern), (1050f, 1680f, 1.25f, "Moderno", Modern),
            (960f, 1040f, 1.25f, "Moderno", Modern), (1280f, 1000f, 1.5f, "só os cartões", Office) })
        {
            var pad = Pad * scale;
            var row = MathF.Round(CentralCardsSize.MinHeight([Grid(6, 6, card)], scale, pad));
            var was = CentralFooterFit.CardsBottom(6, width - 2 * pad, height, 0, scale, pad, Cell, 400, float.MaxValue, Cards(6, card), row);
            var now = Bottom(6, width, height, scale, card, 0.02);
            yield return ($"{width:0} × {height:0} a {scale:P0}, {look}: o mínimo de uma fileira ({row:0} px) cortava o desenho de {was.Height:0} px; agora o mínimo é {now.Room:0} px e o rodapé tem {now.Height} px",
                was.Height > row + 100 && now.Room >= was.Height - 0.5f && now.Room < was.Height + 1 && now.Fit.Height <= now.Height + 0.01f && now.Height <= now.Room && now.Fit.Zoom >= CentralFooterFit.MinUsefulZoom * scale - 0.001f);
        }
        {
            // Every height the divider can give, on wide, narrow and portrait windows: the footer is never shorter than its
            // picture nor taller than asked, the cards are read whenever the width lets them, under the least nothing
            // would fit, and what is saved (the height that came out) gives the same footer again. (Read: within the 2% by
            // which CardsBottom takes fewer rows as the same size, as the automatic footer always did.)
            var (whole, inside, read, least, again, sizes) = (true, true, true, true, true, 0);
            foreach (var (width, height) in new[] { (760f, 560f), (860f, 900f), (900f, 1500f), (960f, 1040f), (1050f, 1680f), (1080f, 1920f), (1200f, 1920f), (1280f, 1000f), (1366f, 728f),
                (1600f, 860f), (1920f, 1040f), (2560f, 1400f), (3840f, 2160f) })
                foreach (var scale in new[] { 1f, 1.25f, 1.5f })
                    foreach (var card in new[] { Modern, Office })
                        for (var items = 1; items <= 6; items++)
                        {
                            var (pad, wide, useful) = (Pad * scale, width - 2 * Pad * scale, CentralFooterFit.MinUsefulZoom * scale);
                            var canRead = new[] { items, 3, 2, 1 }.Where(c => c <= items).Any(c => wide / Cards(items, card)(c, Cell).Width >= useful);
                            for (var share = 0.02; share <= 0.9; share += 0.02)
                            {
                                var b = Bottom(items, width, height, scale, card, share);
                                sizes++;
                                whole &= b.Height >= b.Fit.Height - 0.01f && b.Height < b.Fit.Height + 1;
                                inside &= b.Fit.Height <= b.Room + 0.01f && b.Height <= b.Room && b.Room >= b.Least;
                                read &= !canRead || b.Fit.Zoom >= useful * 0.98f - 0.001f;
                                var back = Bottom(items, width, height, scale, card, CentralCardsSize.ShareOf(b.Height, height));
                                again &= back.Fit.Columns == b.Fit.Columns && Math.Abs(back.Height - b.Height) <= 1 && back.Height <= b.Height;
                            }
                            // Half the least: the cards do not get smaller, so their picture is the least one still.
                            var under = CentralFooterFit.CardsBottom(items, wide, height, 0, scale, pad, Cell, 400, float.MaxValue, Cards(items, card), Bottom(items, width, height, scale, card, 0.02).Least / 2);
                            least &= Math.Abs(under.Height - Bottom(items, width, height, scale, card, 0.02).Least) < 0.01f;
                        }
            yield return ($"divisor embaixo, {sizes} tamanhos: o rodapé nunca é mais baixo que o desenho dos cartões (nada cortado)", whole);
            yield return ($"divisor embaixo, {sizes} tamanhos: nunca mais alto que o pedido, e o pedido nunca abaixo do mínimo", inside);
            yield return ($"divisor embaixo, {sizes} tamanhos: os cartões continuam legíveis sempre que a largura deixa", read);
            yield return ("divisor embaixo: abaixo do mínimo os cartões não encolhem mais, por isso ele é o mínimo", least);
            yield return ($"divisor embaixo, {sizes} tamanhos: o que foi salvo reabre do mesmo tamanho", again);
            yield return ("divisor embaixo: sem largura não há mínimo, e um mínimo impossível não vira tamanho",
                CentralFooterFit.LeastBottom(6, 0, 1, Pad, Cell, 400, Cards(6, Modern)) == 0 && CentralCardsSize.RoomBottom(0.3, 1040, 900, 1, float.NaN) == 312
                && CentralCardsSize.RoomBottom(0.3, 1040, 900, 1, -5) == 312 && CentralCardsSize.RoomBottom(0, 1040, 900, 1, 161) == 0);
            yield return ("divisor: só o pixel do arredondamento é tirado; um desenho que precisa de mais fica do tamanho dele",
                CentralCardsSize.Ended(465.2f, 242) == 466 && CentralCardsSize.Ended(465f, 465) == 465 && CentralCardsSize.Ended(465.0001f, 465) == 465 && CentralCardsSize.Ended(467.5f, 465) == 468);
        }

        // ---- what is saved (central.json) and what a backup carries
        {
            var fresh = CentralSettings.FromJson("{}");
            yield return ("ajustes: sem nada salvo, os dois tamanhos são automáticos", fresh.CardsSizeRight == 0 && fresh.CardsSizeBottom == 0 && fresh.CardsSize("right") == 0 && fresh.CardsSize("bottom") == 0);
            var read = CentralSettings.FromJson("{\"CardsSizeRight\":0.31,\"CardsSizeBottom\":0.28}");
            yield return ("ajustes: um tamanho para a direita e outro para baixo, lidos do arquivo", read.CardsSize("right") == 0.31 && read.CardsSize("bottom") == 0.28);
            var bad = CentralSettings.FromJson("{\"CardsSizeRight\":-0.4,\"CardsSizeBottom\":12}");
            yield return ("ajustes: negativo ou fora da faixa no arquivo vira automático", bad.CardsSizeRight == 0 && bad.CardsSizeBottom == 0);
            var tiny = CentralSettings.FromJson("{\"CardsSizeRight\":0.0001,\"CardsSizeBottom\":0.95}");
            yield return ("ajustes: pequeno demais ou quase a janela inteira vira automático", tiny.CardsSizeRight == 0 && tiny.CardsSizeBottom == 0);
            double overflow;
            try { overflow = CentralSettings.FromJson("{\"CardsSizeRight\":1e999}").CardsSizeRight; }
            catch (JsonException) { overflow = 0; }
            yield return ("ajustes: um número impossível no arquivo não vira tamanho", overflow == 0);
            var direct = new CentralSettings { Volatile = true, CardsSizeRight = double.NaN, CardsSizeBottom = double.PositiveInfinity };
            string json;
            try { json = JsonSerializer.Serialize(direct); }
            catch (ArgumentException) { json = ""; }
            yield return ("ajustes: NaN nunca chega ao arquivo (o ajuste vira automático antes de gravar)", direct.CardsSizeRight == 0 && direct.CardsSizeBottom == 0 && json.Contains("\"CardsSizeRight\":0", StringComparison.Ordinal));

            var settings = new CentralSettings { Volatile = true };
            var hook = CentralSettings.SaveOverrideForTests;
            var checks = new List<(string, bool)>();
            try
            {
                CentralSettings.SaveOverrideForTests = null;
                checks.Add(("ajustes: o tamanho escolhido é gravado por lado", settings.TrySetCardsSize("right", 0.3333333) && settings.CardsSizeRight == 0.3333
                    && settings.CardsSizeBottom == 0 && settings.TrySetCardsSize("bottom", 0.25) && settings.CardsSizeBottom == 0.25 && settings.CardsSizeRight == 0.3333));
                var saved = CentralSettings.FromJson(JsonSerializer.Serialize(settings));
                checks.Add(("ajustes: ida e volta pelo arquivo, os dois tamanhos iguais", saved.CardsSizeRight == 0.3333 && saved.CardsSizeBottom == 0.25));
                CentralSettings.SaveOverrideForTests = _ => false;
                checks.Add(("ajustes: falha ao gravar mantém o tamanho anterior", !settings.TrySetCardsSize("right", 0.5) && settings.CardsSizeRight == 0.3333
                    && !settings.TrySetCardsSize("bottom", 0) && settings.CardsSizeBottom == 0.25));
                checks.Add(("ajustes: pedir o tamanho que já está salvo não grava de novo", settings.TrySetCardsSize("right", 0.3333)));
                CentralSettings.SaveOverrideForTests = null;
                checks.Add(("ajustes: voltar ao automático grava 0 só naquele lado", settings.TrySetCardsSize("right", 0) && settings.CardsSizeRight == 0 && settings.CardsSizeBottom == 0.25));
                checks.Add(("ajustes: um tamanho inválido pedido vira automático", settings.TrySetCardsSize("bottom", double.NaN) && settings.CardsSizeBottom == 0));
            }
            finally { CentralSettings.SaveOverrideForTests = hook; }
            foreach (var check in checks) yield return check;

            yield return ("texto do aviso de falha ao gravar o tamanho", CardCatalog.SizeSaveFailedText.Contains("tamanho dos cartões", StringComparison.Ordinal) && CardCatalog.SizeSaveFailedText.EndsWith("Nada mudou.", StringComparison.Ordinal));
        }
    }
}
#endif
