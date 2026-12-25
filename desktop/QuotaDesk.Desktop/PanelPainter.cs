using System.Globalization;
using System.Text.RegularExpressions;
using AIUsageMonitor;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace QuotaDesk.Desktop;

/// <summary>What the panel shows at one moment. <see cref="Now"/> is the clock every text and bar is computed with.</summary>
internal sealed record PanelModel(IReadOnlyList<AgentStatus> Agents, DateTimeOffset Now)
{
    /// <summary>A reading asked by the user is on its way.</summary>
    public bool Refreshing { get; init; }
    /// <summary>Claude Code's statusLine is not installed yet: its card, while empty, says where to click.</summary>
    public bool OfferClaudeConnect { get; init; }

    private IReadOnlyList<PanelCard>? _cards;

    /// <summary>
    /// The cards on screen, in order: the tools' cards and the ones the modules add, after the user's choice of order
    /// and of what stays off screen (<see cref="PanelLayout"/>). Not set: every tool, in the order they were read.
    /// <see cref="Agents"/> always has every tool (the tray's gauges and the watchers look at all of them).
    /// </summary>
    public IReadOnlyList<PanelCard> Cards
    {
        get => _cards ??= [.. Agents.Select(a => new PanelCard(a.Id, a, null))];
        init => _cards = value;
    }
}

/// <summary>One card of the panel: a tool's quota card (<see cref="Agent"/>) or one a module draws (<see cref="Extra"/>).</summary>
internal sealed record PanelCard(string Id, AgentStatus? Agent, ModuleCard? Extra);

/// <summary>What the pointer and the clicks changed: which piece is under the pointer and which window each card shows.</summary>
internal sealed class PanelState
{
    public string? Hover { get; set; }
    /// <summary>The period picked by clicking a card that has both (5 hours and weekly).</summary>
    public Dictionary<string, WindowKind> View { get; } = [];
    /// <summary>The "×" in the header: only where the panel is a pop-up without a title bar.</summary>
    public bool ShowClose { get; set; }
    /// <summary>
    /// 0 to 1: how strong the halo of a working tool's dot is at this frame. Null (nothing animates): the halo is drawn
    /// still, as the panel always did. Written by the panel's animator (<see cref="IPanelAnimator"/>), never by a card.
    /// </summary>
    public double? Pulse { get; set; }
    /// <summary>The halos are drawn by the view's own small controls (<see cref="PanelView"/>): the panel leaves them out.</summary>
    public bool HalosApart { get; set; }
}

/// <summary>
/// The modern panel of the Windows app (MonitorForm.PaintAll with Theme.Modern and only the cards), drawn with Avalonia's
/// DrawingContext: same boxes, radii, colours, baselines and words. All numbers below are the Windows ones, in the
/// panel's own units (1 unit = 1 pixel at 100%).
/// </summary>
internal static class PanelPainter
{
    public const double Margin = 16, TitleHeight = 90, CardGap = 14, CardWidth = CardKit.Width;
    /// <summary>A card of the modern grid: 296 minus the 12 units its body is lifted (Theme.BodyLift).</summary>
    public const double CardHeight = CardKit.Height, BodyLift = CardKit.BodyLift, CardRuleY = CardKit.RuleY;
    private const double TitleBaseline = CardKit.TitleBaseline, InfoBaseline = CardKit.InfoBaseline, InfoStep = CardKit.InfoStep;
    private const double QuotaValueGap = 89;

    private static readonly Color Line = CardKit.Line;
    private static readonly Color QuotaUsedInk = Look.Rgb(255, 146, 156);
    private static readonly Color QuotaLeftInk = Look.Rgb(132, 237, 174);
    private static readonly Color LabelInk = CardKit.LabelInk;
    private static readonly Color SoftInk = CardKit.SoftInk;
    private static readonly Color FooterLabelInk = CardKit.FooterLabelInk;

    /// <summary>
    /// Columns of the grid: up to four cards stay in one row; from five on, rows of three (the Windows panel's grid of
    /// cards, MonitorCardsOnly.GridSlot), a short last row in the middle.
    /// </summary>
    public static int Columns(int cards) => cards <= 4 ? Math.Max(1, cards) : 3;

    public static Size SizeFor(int cards)
    {
        var n = Math.Max(1, cards);
        var columns = Columns(n);
        var rows = (n + columns - 1) / columns;
        return new Size(2 * Margin + columns * CardWidth + (columns - 1) * CardGap, TitleHeight + rows * CardHeight + (rows - 1) * CardGap + 16);
    }

    /// <summary>Where card <paramref name="index"/> goes in a panel of <paramref name="cards"/> cards (not given: one row).</summary>
    public static Rect CardRect(int index, int cards = 0)
    {
        if (cards <= 0) return new Rect(Margin + index * (CardWidth + CardGap), TitleHeight, CardWidth, CardHeight);
        var columns = Columns(cards);
        var (column, row) = (index % columns, index / columns);
        var inRow = Math.Min(columns, cards - row * columns);
        var shift = (columns - inRow) * (CardWidth + CardGap) / 2;
        return new Rect(Margin + shift + column * (CardWidth + CardGap), TitleHeight + row * (CardHeight + CardGap), CardWidth, CardHeight);
    }

    public static string[] Buttons(PanelState state) => state.ShowClose ? ["refresh", "menu", "close"] : ["refresh", "menu"];

    public static Rect ButtonBox(double width, int count) => new(width - Margin - 8 - (count * 33 + 4), 14, count * 33 + 4, 28);
    public static Rect ButtonRect(double width, int count, int index) => new(ButtonBox(width, count).X + 2 + index * 33, 14, 32, 28);

    /// <summary>Which piece of the panel is at a point: "refresh", "menu", "close", "card0"… or null.</summary>
    public static string? HitTest(Point p, PanelModel model, PanelState state)
    {
        var count = model.Cards.Count;
        var width = SizeFor(count).Width;
        var buttons = Buttons(state);
        for (var i = 0; i < buttons.Length; i++) if (ButtonRect(width, buttons.Length, i).Contains(p)) return buttons[i];
        for (var i = 0; i < count; i++) if (CardRect(i, count).Contains(p)) return "card" + i.ToString(CultureInfo.InvariantCulture);
        return null;
    }

    public static void Paint(DrawingContext g, PanelModel model, PanelState state, double scale)
    {
        CardKit.Begin(scale);
        var size = SizeFor(model.Cards.Count);
        g.FillRectangle(Look.Brush(Look.Bg), new Rect(size));
        Stroke(g, new Rect(1, 1, size.Width - 2, size.Height - 2), 12, Look.Pen(Look.Edge, 1));
        PaintTitle(g, model, state, size.Width);
        for (var i = 0; i < model.Cards.Count; i++) PaintCard(g, model, state, i);
    }

    // ---------------------------------------------------------------- pieces that follow GDI+'s pen placement (CardKit)

    private static void Stroke(DrawingContext g, Rect r, double radius, IPen pen) => CardKit.Stroke(g, r, radius, pen);

    private static void Fill(DrawingContext g, Rect r, double radius, Color color) => CardKit.Fill(g, r, radius, color);

    private static void Segment(DrawingContext g, IPen pen, double x1, double y1, double x2, double y2) => CardKit.Segment(g, pen, x1, y1, x2, y2);

    // ---------------------------------------------------------------- header

    private static void PaintTitle(DrawingContext g, PanelModel model, PanelState state, double width)
    {
        Mark.Draw(g, new Rect(Margin + 4, 20, 48, 48), Mark.Logo);
        var x = Margin + 68;
        Look.OnBaseline(g, "QuotaDesk", 26, true, Look.Ink, x, 46);
        Look.OnBaseline(g, "Monitor de IA · local", 13, false, Look.Dim, x + 1, 66);

        var buttons = Buttons(state);
        var box = ButtonBox(width, buttons.Length);
        Stroke(g, box, 8, Look.Pen(Look.Edge, 1));
        for (var i = 1; i < buttons.Length; i++)
        {
            var dx = box.X + 2 + i * 33;
            Segment(g, Look.Pen(Look.Edge, 1), dx, box.Y + 6, dx, box.Bottom - 6);
        }
        for (var i = 0; i < buttons.Length; i++) PaintButton(g, ButtonRect(width, buttons.Length, i), buttons[i], state.Hover == buttons[i], model.Refreshing);

        // The clock, as in the Windows header: the day in the quiet ink, the time in the strong one.
        var now = model.Now.LocalDateTime;
        var clock = now.ToString("HH:mm", CultureInfo.InvariantCulture);
        var right = width - Margin - 10;
        Look.OnBaselineRight(g, clock, 24, true, Look.Ink, right, 74);
        var day = now.ToString("ddd, dd/MM", CultureInfo.GetCultureInfo("pt-BR")).Replace(".", "");
        Look.OnBaselineRight(g, char.ToUpperInvariant(day[0]) + day[1..], 13, false, Look.Dim, right - Look.Width(clock, 24, true) - 12, 74);

        Segment(g, Look.Pen(Line, 1), Margin, TitleHeight - 8, width - Margin, TitleHeight - 8);
    }

    private static void PaintButton(DrawingContext g, Rect r, string id, bool hover, bool refreshing)
    {
        if (hover) Fill(g, r.Deflate(2), 6, Look.Alpha(40, id == "close" ? Look.Orange : Look.Blue));
        var color = hover || (id == "refresh" && refreshing) ? (id == "close" ? Look.Orange : Look.Blue) : Look.Rgb(226, 230, 240);
        var pen = Look.Pen(color, 1.9, PenLineCap.Round);
        var (cx, cy) = (r.X + r.Width / 2, r.Y + r.Height / 2);
        switch (id)
        {
            case "refresh":
            {
                // Three quarters of a circle and an arrow head at its end.
                var path = new StreamGeometry();
                using (var c = path.Open())
                {
                    c.BeginFigure(new Point(cx + 6.4, cy - 2.6), false);
                    c.ArcTo(new Point(cx + 4.2, cy + 5.4), new Size(6.9, 6.9), 0, true, SweepDirection.CounterClockwise);
                    c.EndFigure(false);
                    c.BeginFigure(new Point(cx + 2.4, cy - 2.4), false);
                    c.LineTo(new Point(cx + 6.8, cy - 2.4));
                    c.LineTo(new Point(cx + 6.8, cy - 6.8));
                    c.EndFigure(false);
                }
                g.DrawGeometry(null, pen, path);
                break;
            }
            case "menu":
                for (var i = -1; i <= 1; i++) g.DrawLine(pen, new Point(cx - 6.5, cy + i * 5), new Point(cx + 6.5, cy + i * 5));
                break;
            case "close":
                g.DrawLine(pen, new Point(cx - 5.5, cy - 5.5), new Point(cx + 5.5, cy + 5.5));
                g.DrawLine(pen, new Point(cx + 5.5, cy - 5.5), new Point(cx - 5.5, cy + 5.5));
                break;
        }
    }

    // ---------------------------------------------------------------- card

    /// <summary>The window shown in the card: the one picked by clicking, otherwise the one that will block first.</summary>
    internal static (LimitWindow? Main, WindowKind Kind, bool HasBoth) Pick(AgentStatus agent, DateTimeOffset now, IReadOnlyDictionary<string, WindowKind> view)
    {
        var five = agent.Quota.Find(WindowKind.FiveHour);
        var week = agent.Quota.Find(WindowKind.Weekly);
        // Antigravity versions without quota groups report one fraction per model, with no 5-hour/weekly split.
        if (agent.Id == "antigravity" && five is null && week is null) return (ModelChoice.Current(agent), WindowKind.Other, false);
        var both = five is not null && week is not null;
        if (view.TryGetValue(agent.Id, out var chosen) && both) return (chosen == WindowKind.Weekly ? week : five, chosen, true);
        // A renewed window stays on the card until a newer reading confirms it (or at least one hour).
        var justRenewed = new[] { five, week }.FirstOrDefault(w => w is { Renewed: true, RenewedAt: { } at } &&
            (agent.Quota.UpdatedAt is not { } read || at > read || now - at < TimeSpan.FromHours(1)));
        if (justRenewed is not null) return (justRenewed, justRenewed.Kind, both);
        if (five is null && week is null) return (null, WindowKind.Weekly, false);
        if (five is null) return (week, WindowKind.Weekly, false);
        if (week is null) return (five, WindowKind.FiveHour, false);
        // One waiting for a new reading does not take the place of the one that is valid.
        if (five.Waiting != week.Waiting) return five.Waiting ? (week, WindowKind.Weekly, true) : (five, WindowKind.FiveHour, true);
        return week.RemainingPercent < five.RemainingPercent ? (week, WindowKind.Weekly, true) : (five, WindowKind.FiveHour, true);
    }

    private static bool WindowExpired(LimitWindow? quota, DateTimeOffset now) =>
        quota is { ResetsAt: { } at, ResetEstimated: false, Renewed: false } && at <= now;

    private static void PaintCard(DrawingContext g, PanelModel model, PanelState state, int index)
    {
        var card = model.Cards[index];
        var r = CardRect(index, model.Cards.Count);
        var hovered = state.Hover == "card" + index.ToString(CultureInfo.InvariantCulture);
        if (card.Agent is not { } agent)
        {
            // A card of a module: the frame is the panel's, the rest is the module's (with the pieces of CardKit).
            if (card.Extra is not { } extra) return;
            CardKit.Frame(g, r, extra.Accent, hovered);
            try { extra.Paint(g, r, new CardContext(model.Now, hovered, !state.HalosApart ? state.Pulse : Modules.HaloOf(extra) is null ? null : 0)); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { ErrorLog.Write($"Cartão {extra.Id}: desenho", ex); }
            return;
        }
        var accent = Look.Accent(agent.Id);

        CardKit.Frame(g, r, accent, hovered);
        PaintToolIcon(g, agent.Id, CardKit.IconRect(r));
        CardKit.Title(g, r, agent.Name);
        PaintStatus(g, agent, accent, CardKit.StatusRect(r), state.HalosApart ? 0 : state.Pulse);
        CardKit.Rule(g, r);
        using (CardKit.Body(g))
            PaintCardBody(g, model, state, agent, accent, r);
    }

    private static void PaintToolIcon(DrawingContext g, string id, Rect box)
    {
        var tile = Look.Rounded(box, 9);
        g.DrawRectangle(Look.Brush(Look.Rgb(248, 248, 248)), null, tile);
        if (Images.Logo(id) is not { } logo) return;
        using (g.PushClip(tile))
        using (g.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = BitmapInterpolationMode.HighQuality }))
            g.DrawImage(logo, new Rect(logo.Size), box.Deflate(3));
    }

    private static void PaintStatus(DrawingContext g, AgentStatus agent, Color accent, Rect area, double? pulse)
    {
        var text = agent.Phase == ClaudeIntegration.OutsidePhase ? "Uso fora daqui"
            : CardStatusLabel(StateText.Label(agent.State)) + (agent.StateEstimated ? " ~" : "");
        var dot = StatusDot(agent, accent);
        // The Windows panel pulses this halo while the tool works; here it stays still unless an animator gives a pulse.
        CardKit.Status(g, area, text, accent, dot, agent.State == ActivityState.Working, pulse);
    }

    internal static Color StatusDot(AgentStatus agent, Color accent) => agent.State switch
    {
        ActivityState.Working => Look.Mix(accent, Look.Rgb(255, 60, 40), agent.Id == "claude" ? 0.5f : 0f),
        ActivityState.Waiting => Look.Amber,
        ActivityState.Idle => accent,
        _ => Look.TextFaint
    };

    internal static string CardStatusLabel(string text) =>
        text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..].ToLowerInvariant();

    /// <summary>Everything under the card's header; the caller draws it 12 units higher, as the modern panel does.</summary>
    private static void PaintCardBody(DrawingContext g, PanelModel model, PanelState state, AgentStatus agent, Color accent, Rect r)
    {
        var now = model.Now;
        var (main, kind, hasBoth) = Pick(agent, now, state.View);
        var resetBox = CardKit.FooterRect(r);
        if (agent.Id == "antigravity")
        {
            PaintAntigravityQuota(g, agent, main, kind, accent, r, resetBox, now);
            return;
        }

        var x = r.X + 20;
        var right = r.Right - 20;
        var stale = (agent.Quota.Stale || main?.Waiting == true) && main?.Renewed != true;
        var noData = agent.Quota.Windows.Count == 0;
        var expired = WindowExpired(main, now);

        if (hasBoth)
        {
            Look.OnBaseline(g, "Período", 13, true, LabelInk, x, r.Y + TitleBaseline - 2);
            Look.OnBaselineRight(g, "Usado", 13, true, QuotaUsedInk, right - QuotaValueGap, r.Y + TitleBaseline - 2);
            Look.OnBaselineRight(g, "Restante", 13, true, QuotaLeftInk, right, r.Y + TitleBaseline - 2);
            PaintQuotaRow(g, new Rect(x, r.Y + 110, right - x, 38), "Semanal",
                agent.Quota.Find(WindowKind.Weekly), kind == WindowKind.Weekly, agent.Quota.Stale, true, accent, now);
            PaintQuotaRow(g, new Rect(x, r.Y + 153, right - x, 38), "5 horas",
                agent.Quota.Find(WindowKind.FiveHour), kind == WindowKind.FiveHour, agent.Quota.Stale, true, accent, now);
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
            PaintQuotaRow(g, new Rect(x, r.Y + 91, right - x, 77), label, main, true, agent.Quota.Stale, false, accent, now);
        }

        var paceBadgeW = !expired && !stale && main?.PaceDelta(now) is { } delta
            ? PaintSmallBadge(g, Look.PaceText(main, delta), 12, Look.PaceTint(main, delta), right, r.Y + (hasBoth ? 198 : 177)) + 6
            : 0;

        var (freshness, aged) = ReadingLine.Of(agent.Id, agent.Quota, now, stale);
        Look.OnBaseline(g, freshness, 13, true, stale || aged ? Look.Amber : LabelInk, x,
            r.Y + (hasBoth ? InfoBaseline + InfoStep - 1 : InfoBaseline), right - x - paceBadgeW);

        if (!hasBoth)
        {
            if (agent.Quota.Resets is { } resets)
            {
                // The same words as the Windows card; one that ended does not count, and an old or estimated count says so.
                var words = resets.CardWords(now, agent.Quota.UpdatedAt);
                var text = words.FirstOrDefault(w => Look.Width(w, 13, true) <= right - x) ?? words[^1];
                var sure = resets.UsedAt is null && resets.OldReading(now, agent.Quota.UpdatedAt) is null;
                Look.OnBaseline(g, text, 13, true, resets.Left(now) == 0 ? LabelInk : sure ? Look.Green : Look.Amber, x, r.Y + InfoBaseline + InfoStep, right - x);
            }
            else if (noData && agent.Id == "claude" && model.OfferClaudeConnect)
                Look.OnBaseline(g, "CLIQUE PARA CONECTAR", 13, true, Look.Amber, x, r.Y + InfoBaseline + InfoStep, right - x);
        }

        var heading = hasBoth ? (kind == WindowKind.Weekly ? "RENOVA · SEM" : "RENOVA · 5H") : "RENOVA EM";
        PaintResetBox(g, resetBox, main, noData, expired, stale, accent, now, heading);
    }

    private static void PaintQuotaRow(DrawingContext g, Rect row, string label, LimitWindow? quota,
        bool active, bool stale, bool compact, Color accent, DateTimeOffset now)
    {
        var heading = active ? Look.Mix(accent, Look.White, 0.55f) : SoftInk;
        // compact (both periods): label and numbers on one line, bar under it. Otherwise: title, Usado, Restante, bar.
        var lineBase = compact ? row.Y + 19 : row.Y + TitleBaseline - 91;
        Look.OnBaseline(g, label, 15, true, heading, row.X, lineBase);
        if (compact && active) g.FillRectangle(Look.Brush(accent), new Rect(row.X - 6, row.Y + 5, 2, row.Height - 8));

        var expired = WindowExpired(quota, now);
        stale = (stale || quota?.Waiting == true) && quota?.Renewed != true;
        var barHeight = compact ? 7 : 8;
        PaintQuotaBar(g, new Rect(row.X, row.Bottom - barHeight, row.Width, barHeight), expired ? null : quota, stale, now);

        if (quota is null || expired)
        {
            Look.OnBaselineRight(g, expired ? "Aguardando leitura" : "Sem leitura", 14, true, Look.Amber, row.Right, compact ? lineBase : row.Y + 59);
            return;
        }

        var used = $"{quota.UsedRounded}%";
        var remaining = $"{quota.RemainingPercent}%";
        var usedColor = stale ? Look.Amber : QuotaUsedInk;
        var leftColor = stale ? Look.Amber : quota.RemainingPercent == 0 ? SoftInk : QuotaLeftInk;
        if (compact)
        {
            Look.OnBaselineRight(g, used, 18, true, usedColor, row.Right - QuotaValueGap, lineBase);
            Look.OnBaselineRight(g, remaining, 18, true, leftColor, row.Right, lineBase);
        }
        else
        {
            Look.OnBaseline(g, "Usado", 14, true, SoftInk, row.X, row.Y + 38);
            Look.OnBaseline(g, "Restante", 14, true, SoftInk, row.X, row.Y + 58);
            Look.OnBaselineRight(g, used, 18, true, usedColor, row.Right, row.Y + 38);
            Look.OnBaselineRight(g, remaining, 18, true, leftColor, row.Right, row.Y + 58);
        }
    }

    private static void PaintQuotaBar(DrawingContext g, Rect bar, LimitWindow? quota, bool stale, DateTimeOffset now, bool showPace = true)
    {
        var track = Look.Rounded(bar, bar.Height / 2);
        if (quota is null)
        {
            g.DrawRectangle(Look.Brush(Look.Rgb(35, 45, 65)), null, track);
            return;
        }

        g.DrawRectangle(Look.Brush(stale ? Look.Rgb(45, 71, 66) : Look.Rgb(82, 194, 133)), null, track);
        if (quota.UsedRounded > 0)
            using (g.PushClip(track))
                g.FillRectangle(Look.Brush(stale ? Look.Rgb(125, 77, 91) : Look.Rgb(234, 113, 136)), new Rect(bar.X, bar.Y, bar.Width * quota.UsedRounded / 100.0, bar.Height));

        if (showPace && !stale && quota.PacePercent(now) is { } pace && quota.PaceDelta(now) is not null)
        {
            // The ideal-pace tick: white with a dark outline and a little taller than the bar, flush with the end when
            // it is nearly there.
            var marker = Math.Round(bar.X + bar.Width * pace / 100.0);
            if (marker - bar.X < 4) marker = bar.X + 1.25; else if (bar.Right - marker < 4) marker = bar.Right - 1.25;
            var reach = bar.Height >= 8 ? 4.0 : 3.0;
            Segment(g, Look.Pen(Look.Rgb(6, 10, 17), 5.5, PenLineCap.Round), marker, bar.Top - reach, marker, bar.Bottom + reach);
            Segment(g, Look.Pen(Look.Rgb(248, 250, 255), 2.5, PenLineCap.Round), marker, bar.Top - reach, marker, bar.Bottom + reach);
        }
    }

    // ---------------------------------------------------------------- Antigravity: one row per quota group

    private const int AntigravityVisibleRows = 3;

    private static string GroupKey(LimitWindow window) => window.Group ?? window.Label;

    private static string GroupLabel(string group) => group.Equals("Gemini 4 Argon", StringComparison.OrdinalIgnoreCase) ? "Argon" : group;

    // There is room for three legible rows. When the provider adds groups, the list follows the current selection.
    private static IGrouping<string, LimitWindow>[] Groups(AgentStatus agent)
    {
        var groups = (agent.AllWindows ?? agent.Quota.Windows).GroupBy(GroupKey).ToArray();
        var selection = agent.Quota.Windows.FirstOrDefault() is { } shown ? GroupKey(shown) : ModelChoice.Off(agent) ? ModelChoice.Current() : null;
        var selected = selection is null ? -1 : Array.FindIndex(groups, group => group.Key == selection);
        return groups.Skip(Math.Clamp(selected - 1, 0, Math.Max(0, groups.Length - AntigravityVisibleRows)))
            .Take(AntigravityVisibleRows).ToArray();
    }

    private static Rect GroupRow(Rect card, int row, int rows)
    {
        var height = rows >= AntigravityVisibleRows ? 20 : 25;
        return new Rect(card.X + 17, card.Y + 116 + row * height, card.Width - 34, height);
    }

    private static void PaintAntigravityQuota(DrawingContext g, AgentStatus agent, LimitWindow? main, WindowKind kind,
        Color accent, Rect card, Rect resetBox, DateTimeOffset now)
    {
        var x = card.X + 20;
        var right = card.Right - 20;
        // A group the service switched off has no window of its own: the list goes on with the weekly numbers of the others.
        var off = main is null && ModelChoice.Off(agent);
        if (off) kind = agent.AllWindows!.Any(w => w.Kind == WindowKind.Weekly) ? WindowKind.Weekly : agent.AllWindows![0].Kind;
        var period = kind == WindowKind.Weekly ? "Uso semanal" : kind == WindowKind.FiveHour ? "Uso de 5 horas" : "Uso por modelo";
        var expired = main is { ResetsAt: { } at, ResetEstimated: false, Renewed: false } && at <= now;
        var stale = (agent.Quota.Stale || main?.Waiting == true) && main?.Renewed != true;
        var groups = Groups(agent);
        // Three rows end lower than the other cards' bar: the reading line and its badge step down with them.
        var lower = groups.Length >= AntigravityVisibleRows ? 6 : 0;
        var badge = !stale && !expired && main?.PaceDelta(now) is { } delta
            ? PaintSmallBadge(g, Look.PaceText(main, delta), 12, Look.PaceTint(main, delta), right, card.Y + 177 + lower) + 6
            : 0;
        var (reading, old) = ReadingLine.Of(agent.Id, agent.Quota, now, stale);
        Look.OnBaseline(g, reading, 13, true, old ? Look.Amber : LabelInk, x, card.Y + InfoBaseline + lower, right - x - badge);
        Look.OnBaseline(g, period, 15, true, Look.Mix(accent, Look.White, 0.55f), x, card.Y + TitleBaseline);

        // The numbers are what is LEFT, per quota group (Gemini / Claude e GPT).
        var summary = off ? "Indisponível" : main is null ? "Sem leitura" : main.Renewed ? "Renovada" : expired ? "Aguardando" : "Restante";
        Look.OnBaselineRight(g, summary, 14, true, main is null || stale || expired ? Look.Amber : SoftInk, right, card.Y + TitleBaseline);

        var selected = main is not null ? GroupKey(main) : off ? ModelChoice.Current() : null;
        var nameWidth = Math.Min(card.Width - 126, Math.Max(128, card.Width * 0.51));
        var separator = Look.Pen(Look.Rgb(48, 59, 81), 1);
        for (var i = 0; i < groups.Length; i++)
        {
            var group = groups[i];
            var row = GroupRow(card, i, groups.Length);
            var active = group.Key == selected;
            var unavailable = group.All(w => w.Unavailable);
            var window = group.Where(w => w.Kind == kind && !w.Unavailable).OrderBy(w => w.RemainingPercent).FirstOrDefault();
            // A window whose reset already passed is full again (Antigravity closed, nothing read since): 100%, not "—".
            if (window is { ResetsAt: { } reset, ResetEstimated: false, Renewed: false } && reset <= now)
                window = window with { UsedPercent = 0, Renewed = true, RenewedAt = reset };
            if (i > 0) Segment(g, separator, row.Left, row.Top, row.Right, row.Top);
            if (active)
            {
                g.FillRectangle(Look.Brush(Look.Alpha(29, accent)), new Rect(row.X, row.Y + 1, row.Width, row.Height - 2));
                g.FillRectangle(Look.Brush(accent), new Rect(row.Left, row.Top + 3, 3, row.Height - 6));
            }

            var label = GroupLabel(group.Key);
            var labelSize = Look.Width(label, 15, true) <= nameWidth - 12 ? 15 : 13;
            // Name and number share the row's baseline.
            var rowBase = row.Y + row.Height / 2 + 5.5;
            Look.OnBaseline(g, label, labelSize, true, active ? Look.Mix(accent, Look.White, 0.68f) : LabelInk, row.X + 9, rowBase, nameWidth - 12);

            var track = new Rect(row.X + nameWidth, row.Y + row.Height / 2 - 3, row.Width - nameWidth - 64, 6);
            var staleReading = (agent.Quota.Stale || window?.Waiting == true) && window?.Renewed != true;
            PaintQuotaBar(g, track, window, staleReading, now, showPace: active);
            var ink = window is null || window.RemainingPercent == 0 ? LabelInk : staleReading ? Look.Amber : QuotaLeftInk;
            if (unavailable) Look.OnBaselineRight(g, "indisp.", 13, true, LabelInk, right, rowBase);
            else Look.OnBaselineRight(g, window is null ? "—" : $"{window.RemainingPercent}%", 18, true, ink, right, rowBase + 1);
        }
        PaintResetBox(g, resetBox, main, groups.Length == 0, expired, stale, accent, now);
    }

    /// <summary>The small rounded label of the pace ("FOLGA 6"), its right edge at <paramref name="right"/>. Returns its width.</summary>
    private static double PaintSmallBadge(DrawingContext g, string text, double size, Color accent, double right, double y) =>
        CardKit.Badge(g, text, size, accent, right, y);

    // ---------------------------------------------------------------- the box at the foot: RENOVA EM

    private static void PaintResetBox(DrawingContext g, Rect box, LimitWindow? w, bool noData, bool expired, bool stale,
        Color accent, DateTimeOffset now, string heading = "RENOVA EM")
    {
        CardKit.FooterBox(g, box);

        // The clock of the Windows panel (one icon family there): a ring and two hands, in the tool's colour.
        var (cx, cy) = (box.X + 27, box.Y + box.Height / 2);
        var hand = Look.Pen(accent, 2.5, PenLineCap.Round);
        g.DrawEllipse(null, Look.Pen(accent, 2.5), new Point(cx + 0.5, cy), 12.2, 12.2);
        g.DrawLine(hand, new Point(cx + 0.5, cy - 6.4), new Point(cx + 0.5, cy + 0.6));
        g.DrawLine(hand, new Point(cx + 0.5, cy + 0.6), new Point(cx + 6, cy + 0.6));

        var x = box.X + 52;
        string big, line1 = "", line2 = "";
        var bigColor = Look.Rgb(250, 252, 255);
        if (noData) { big = "sem dados"; bigColor = Look.Amber; }
        else if (w is null) { big = "--"; bigColor = Look.TextFaint; }
        else if (w.Renewed)
        {
            big = "renovada";
            bigColor = Look.Green;
            line1 = (w.ResetEstimated ? "~" : "") + "às";
            line2 = w.RenewedAt?.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture) ?? "";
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
            line2 = local.ToString("HH:mm", CultureInfo.InvariantCulture);
        }
        else if (w.ResetsAt is null && w.UsedRounded == 0)
        {
            // Untouched quota (Antigravity): the window only starts counting at the first use.
            big = "cheia";
            bigColor = Look.Green;
            line1 = "começa";
            line2 = "ao usar";
        }
        else
        {
            big = w.ResetsAt is null ? "--" : "renovando";
            bigColor = Look.TextDim;
            line1 = w.ResetsAt is null ? "horário" : "";
            line2 = w.ResetsAt is null ? "indisponível" : "";
        }
        if (stale && !noData) bigColor = Look.Amber;
        if (heading == "RENOVA EM" && big is "renovada" or "cheia") heading = "COTA";   // (pattern: big is one of the two)   // "renova em renovada" read wrong

        // The divider and the countdown come from the widest date the box ever shows, so every card puts the bar in
        // the same place and draws the countdown at the same size.
        var right = box.Right - 12;
        var detailsWidth = Math.Max(Look.Width("~Qua, 00/00", 12, true), Math.Max(Look.Width(line1, 12, true), Look.Width(line2, 13, true)));
        var divider = right - detailsWidth - 12;
        if (line1.Length > 0 || line2.Length > 0)
            Segment(g, Look.Pen(Look.Rgb(72, 87, 121), 1), divider, box.Y + 10, divider, box.Bottom - 10);

        // Label and date on one baseline, countdown and time on another.
        var available = divider - x - 8;
        var labelSize = Look.Width(heading, 11.5, true) > available ? 10 : 11.5;
        var top = box.Y + 19;
        var bottom = box.Bottom - 11;
        Look.OnBaseline(g, heading, labelSize, true, FooterLabelInk, x, top);
        PaintCountdown(g, big, bigColor, x, bottom, available);
        Look.OnBaselineRight(g, line1, 12, true, Look.Rgb(232, 239, 254), right, top);
        Look.OnBaselineRight(g, line2, 13, true, Look.Mix(accent, Look.White, 0.62f), right, bottom);
    }

    private static readonly Regex CountdownPart = new(@"^(\d+)([a-z]+)$", RegexOptions.CultureInvariant);
    private const double UnitRatio = 0.72;   // capital units (H, MIN, D): about 3/4 of the digits' height

    /// <summary>
    /// The numbers at one size in every card, the units smaller on the same baseline right after them, and a short gap
    /// between hours and minutes. Only a part that cannot fit steps the whole thing down. Words ("renovada") a step smaller.
    /// </summary>
    private static void PaintCountdown(DrawingContext g, string text, Color color, double x, double baseline, double available)
    {
        var tilde = text.StartsWith('~') && text.Length > 1;
        var parts = (tilde ? text[1..] : text).Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(p => CountdownPart.Match(p)).ToArray();
        if (parts.Length == 0 || !parts.All(m => m.Success))
        {
            var size = 20.0;
            while (size > 13 && Look.Width(text, size, true) > available) size -= 1;
            Look.OnBaseline(g, text, size, true, color, x, baseline, available);
            return;
        }
        double Width(double size, bool withTilde, IEnumerable<(string Number, string Unit)> items)
        {
            var list = items.ToArray();
            return (withTilde ? Look.Width("~", size * UnitRatio, true) + 1 : 0) + size * 0.3 * (list.Length - 1) +
                   list.Sum(p => Look.Width(p.Number, size, true) + 1 + Look.Width(p.Unit, size * UnitRatio, true));
        }
        // The size comes from the widest countdown the box can show ("00H 00MIN" / "~00D 00H"), not from this one.
        var actual = parts.Select(m => (m.Groups[1].Value, m.Groups[2].Value.ToUpperInvariant())).ToArray();
        for (var size = 30.0; ; size -= 1)
        {
            if (size > 15 && (Math.Max(Width(size, false, [("00", "H"), ("00", "MIN")]), Width(size, true, [("00", "D"), ("00", "H")])) > available
                              || Width(size, tilde, actual) > available))
                continue;
            var unit = size * UnitRatio;
            var gap = size * 0.3;
            var pen = x;
            if (tilde) { Look.OnBaseline(g, "~", unit, true, color, pen, baseline); pen += Look.Width("~", unit, true) + 1; }
            foreach (var (number, unitText) in actual)
            {
                Look.OnBaseline(g, number, size, true, color, pen, baseline);
                pen += Look.Width(number, size, true) + 1;
                Look.OnBaseline(g, unitText, unit, true, color, pen, baseline);
                pen += Look.Width(unitText, unit, true) + gap;
            }
            return;
        }
    }

    // ---------------------------------------------------------------- what a card says when the pointer rests on it

    public static string Details(AgentStatus agent, DateTimeOffset now)
    {
        var lines = new List<string> { $"{agent.Name} · {StateText.Label(agent.State)}{(agent.StateEstimated ? " (estimado)" : "")}" };
        if (!string.IsNullOrWhiteSpace(agent.StateDetail)) lines.Add(agent.StateDetail);
        foreach (var w in agent.Quota.Windows)
            lines.Add($"{w.Label}: {w.UsedRounded}% usado · {w.ResetText(now)}" + (w.PaceForecast(now) is { } forecast ? $" · {forecast}" : ""));
        if (agent.Quota.UpdatedAt is { } at) lines.Add(ReadingLine.Full(at, now));
        if (!string.IsNullOrWhiteSpace(agent.Quota.Plan)) lines.Add($"Plano: {agent.Quota.Plan}");
        if (!string.IsNullOrWhiteSpace(agent.Quota.Source)) lines.Add($"Fonte: {agent.Quota.Source}");
        if (!string.IsNullOrWhiteSpace(agent.Quota.Error)) lines.Add(agent.Quota.Error!);
        return string.Join(Environment.NewLine, lines);
    }
}
