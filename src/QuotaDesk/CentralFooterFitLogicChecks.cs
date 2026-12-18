namespace AIUsageMonitor;

/// <summary>
/// The Central's footer sums without a window (CentralFooterFit), so they also run on
/// the Mac: the rooms never take the grid's code as their width, the cards alone stay legible and shorter than the rooms'
/// footer in the windows of that round (749 px, 1124 × 1880 at 150%, 1920 × 1040), and an empty program picture is told
/// apart from Orca's real one.
/// </summary>
internal static class CentralFooterFitLogicChecks
{
    private const float Gap = 14, Card = 296, CellMin = 276, CellMax = 400;

    internal static IEnumerable<(string Name, bool Ok)> Run()
    {
        // ---- what the footer draws
        yield return ("rodapé: o painel com personagens manda, mesmo com «só os cartões» marcado", !CentralFooterFit.CardsAlone(true, cardsOnly: true));
        yield return ("rodapé: o painel sem personagens (Moderno) mostra só os cartões", CentralFooterFit.CardsAlone(false, cardsOnly: false));
        yield return ("rodapé: sem resposta do painel, vale a escolha", CentralFooterFit.CardsAlone(null, true) && !CentralFooterFit.CardsAlone(null, false));

        // ---- the grid's code read as a width (the 749 px capture: columns of 3276 units, cards 40 px tall)
        yield return ("rodapé: o código da grade (3 × 1000 + 276) lido como largura é 276", CentralFooterFit.ColumnWidth(3276) == 276);
        yield return ("rodapé: uma largura comum continua a mesma", CentralFooterFit.ColumnWidth(320) == 320 && CentralFooterFit.ColumnWidth(-2) == -2);
        // A room above its card in a column that wide: the card keeps its height next to the room's.
        var room = CentralFooterFit.ColumnWidth(3276) * 0.78f;
        yield return ($"rodapé: com personagens, o cartão não fica esmagado ({Card} contra a sala de {room:0})", Card / (room + 8 + Card) > 0.45f);

        // ---- only the cards along the bottom
        SizeF Picture(int columns, float cell) => CentralFooterFit.GridPicture(6, columns, cell, Card, Gap);
        CentralFooterFit.CardsChoice Fit(float width, float height, float rooms, float scale) =>
            CentralFooterFit.CardsBottom(6, width - 12 * scale, height, rooms, scale, 6 * scale, CellMin, CellMax, 0.9f * scale, Picture);

        foreach (var (name, width, height, rooms, scale) in new[]
                 {
                     ("deitada 1920 × 1040 a 100%", 1904f, 1001f, 393f, 1f),
                     ("deitada 1920 × 1040 a 125%", 1904f, 1001f, 393f, 1.25f),
                     ("em pé 1124 × 1880 a 150%", 1124f, 1840f, 770f, 1.5f),
                     ("em pé 749 a 100%", 749f, 1240f, 520f, 1f),
                     ("larga e baixa 2560 × 900", 2544f, 860f, 330f, 1f),
                 })
        {
            var fit = Fit(width, height, rooms, scale);
            var drawn = Picture(fit.Columns, fit.Cell);
            yield return ($"só os cartões, {name}: menos altura que com personagens ({fit.Height:0} < {rooms:0}, {fit.Columns} colunas)", fit.Height < rooms);
            yield return ($"só os cartões, {name}: cartão legível ({Card * fit.Zoom / scale:0} px de altura, ≥ {Card * CentralFooterFit.MinUsefulZoom:0})",
                fit.Zoom >= CentralFooterFit.MinUsefulZoom * scale - 0.001f);
            yield return ($"só os cartões, {name}: cabe na largura e cada cartão tem a largura mínima",
                drawn.Width * fit.Zoom <= width - 12 * scale + 1 && fit.Cell >= CellMin && fit.Cell <= CellMax);
        }
        // Without the rooms' footer known: no more than the rooms' share of the window.
        var alone = Fit(1904, 1001, 0, 1);
        yield return ($"só os cartões sem medida dos personagens: até {CentralFooterFit.CardsShare:P0} da janela ({alone.Height:0})", alone.Height <= 1001 * CentralFooterFit.CardsShare + 0.5f);
        // Narrower windows take fewer columns, never a card under its width.
        var columns = new[] { 2560f, 1600f, 1100f, 700f, 420f }.Select(w => Fit(w, 1400, 0, 1).Columns).ToList();
        yield return ($"só os cartões: ao estreitar, menos colunas ({string.Join(" → ", columns)})", columns.Zip(columns.Skip(1)).All(p => p.First >= p.Second) && columns[0] == 6 && columns[^1] <= 2);
        // Very short window: the height gives way before the card becomes unreadable.
        var shortWindow = Fit(1904, 420, 160, 1);
        yield return ($"só os cartões numa janela baixa: o cartão não passa do mínimo útil ({shortWindow.Zoom:0.00})", shortWindow.Zoom >= CentralFooterFit.MinUsefulZoom - 0.001f);
    }
}
