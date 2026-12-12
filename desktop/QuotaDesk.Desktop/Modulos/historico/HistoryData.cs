using System.Globalization;
using AIUsageMonitor;

namespace QuotaDesk.Desktop.Modulos.Historico;

/// <summary>
/// Pure rules for the Histórico and Custos window: period ranges, Brazilian Portuguese formatting/parsing independent
/// of the OS locale, chart/cycle/cost aggregation (safe to run off the UI thread) and fictitious synthetic data for
/// previews and self-tests.
/// </summary>
internal static class HistoryFormat
{
    public static readonly CultureInfo Pt = CultureInfo.GetCultureInfo("pt-BR");

    /// <summary>Formats currency in Brazilian format ("R$ 110,50") regardless of the system locale.</summary>
    public static string Money(double value) => Costs.Money(value);

    /// <summary>Formats an editable price with a comma decimal ("110,50") regardless of the system locale.</summary>
    public static string PriceInput(double value) => value.ToString("0.00", Pt);

    /// <summary>Formats a ratio (0..1) as an integer percentage ("18%").</summary>
    public static string SharePercent(double ratio) => ratio.ToString("0%", Pt);

    /// <summary>Formats a 0..100 percentage value ("82%").</summary>
    public static string Percent(double value) => string.Create(Pt, $"{value:0}%");

    public static string FullDate(DateOnly day) => day.ToString("dd/MM/yyyy", Pt);

    public static string TickDate(DateOnly day, int totalDays) =>
        day.ToString(totalDays <= 8 ? "ddd dd" : "dd/MM", Pt);

    public static string CycleEnd(DateTimeOffset at) => at.ToLocalTime().ToString("ddd dd/MM HH:mm", Pt);

    /// <summary>
    /// Parses a monthly price typed in Brazilian format (comma decimal, optional "R$" prefix and valid 3-digit
    /// thousand groups). Empty input clears the price (returns true with null). Returns false on malformed text or
    /// ambiguous dot decimals (e.g. "100.50") so the user never saves a 100x larger number by accident.
    /// </summary>
    public static bool TryParsePrice(string? raw, out double? value)
    {
        value = null;
        if (string.IsNullOrWhiteSpace(raw)) return true;

        var cleaned = raw.Replace("R$", "", StringComparison.OrdinalIgnoreCase)
            .Replace("\u00A0", "", StringComparison.Ordinal)
            .Trim();
        if (cleaned.Length == 0) return true;
        if (cleaned.StartsWith('-') || cleaned.StartsWith('+')) return false;

        // Reject dots that are not valid Brazilian 3-digit thousand separators (e.g. "100.50" or "12.3").
        if (cleaned.Contains('.'))
        {
            var commaIndex = cleaned.IndexOf(',');
            var intPart = commaIndex >= 0 ? cleaned[..commaIndex] : cleaned;
            var decPart = commaIndex >= 0 ? cleaned[(commaIndex + 1)..] : "";
            if (decPart.Contains('.')) return false;
            var groups = intPart.Split('.');
            if (groups.Length < 2 || groups[0].Length is < 1 or > 3 || !groups[0].All(char.IsDigit)) return false;
            for (var i = 1; i < groups.Length; i++)
                if (groups[i].Length != 3 || !groups[i].All(char.IsDigit)) return false;
        }

        if (!double.TryParse(cleaned, NumberStyles.Number, Pt, out var parsed)) return false;
        if (double.IsNaN(parsed) || double.IsInfinity(parsed) || parsed < 0 || parsed >= 100_000) return false;
        value = Math.Round(parsed, 2, MidpointRounding.AwayFromZero);
        return true;
    }
}

/// <summary>
/// Texts and colour rules of this screen. The figures come from the shared <see cref="Costs"/> and <see cref="UsageHistory"/>;
/// the notes are shortened here only (one line each, and without Flow, which exists only in the Windows app).
/// </summary>
internal static class HistoryText
{
    private const string AntigravityPrefix = "Antigravity e Flow · ";
    private const string AntigravityLoosePrefix = "Antigravity e Flow (sem grupo) · ";

    /// <summary>Name of the subscription; the Google one says what it pays for here, as its note no longer does.</summary>
    public static string ServiceName(Costs.Line line) => line.Id != "antigravity" ? line.Name
        : line.Name + (line.Note.StartsWith(AntigravityLoosePrefix, StringComparison.Ordinal) ? " · Antigravity (sem grupo)" : " · Antigravity");

    public static string ServiceNote(Costs.Line line)
    {
        var note = line.Note;
        foreach (var prefix in new[] { AntigravityLoosePrefix, AntigravityPrefix })
            if (note.StartsWith(prefix, StringComparison.Ordinal)) { note = note[prefix.Length..]; break; }
        if (!note.StartsWith("usou em média ", StringComparison.Ordinal)) return note;
        return note.Replace("usou em média ", "média de ", StringComparison.Ordinal)
            .Replace("% das ", "% nas ", StringComparison.Ordinal)
            .Replace("% dos ", "% nos ", StringComparison.Ordinal);
    }

    /// <summary>
    /// A closed cycle, by the rule of HistoryForm (Windows): 95% or more used is green, 70% or more amber, less is quiet.
    /// The raw peak decides and only the text is rounded, so 94.6% reads "usou 95%" and stays amber, as there.
    /// </summary>
    public static (string Text, Avalonia.Media.Color Color) Renewal(double peak)
    {
        var good = peak >= 95;
        var text = string.Create(HistoryFormat.Pt, $"usou {peak:0}%") + (good ? " · aproveitou bem" : string.Create(HistoryFormat.Pt, $" · sobraram {100 - peak:0}%"));
        return (text, good ? Look.Green : peak >= 70 ? Look.Amber : Look.Dim);
    }
}

internal sealed record PeriodOption(string Id, string Label);

internal static class HistoryPeriod
{
    public static readonly IReadOnlyList<PeriodOption> Options =
    [
        new("7", "7 dias"),
        new("30", "30 dias"),
        new("90", "90 dias"),
        new("mes", "Este mês"),
        new("anterior", "Mês passado"),
    ];

    /// <summary>Computes [From, To] (To exclusive for past month, inclusive of now otherwise) preserving <paramref name="now"/>'s offset.</summary>
    public static (DateTimeOffset From, DateTimeOffset To) Range(string periodId, DateTimeOffset now)
    {
        var today = new DateTimeOffset(now.Year, now.Month, now.Day, 0, 0, 0, now.Offset);
        var monthStart = new DateTimeOffset(now.Year, now.Month, 1, 0, 0, 0, now.Offset);
        return periodId switch
        {
            "30" => (today.AddDays(-29), now),
            "90" => (today.AddDays(-89), now),
            "mes" => (monthStart, now),
            "anterior" => (monthStart.AddMonths(-1), monthStart),
            _ => (today.AddDays(-6), now),
        };
    }

    public static List<DateOnly> Days(DateTimeOffset from, DateTimeOffset to)
    {
        var first = DateOnly.FromDateTime(from.Date);
        var lastTick = to > from ? to.AddTicks(-1) : to;
        var last = DateOnly.FromDateTime(lastTick.Date);
        var list = new List<DateOnly>();
        for (var d = first; d <= last && list.Count < 400; d = d.AddDays(1)) list.Add(d);
        if (list.Count == 0) list.Add(first);
        return list;
    }

    public static int TickStep(int dayCount) => dayCount switch
    {
        <= 8 => 1,
        <= 16 => 2,
        <= 40 => 5,
        <= 95 => 10,
        _ => 30
    };

    public static string RangeSummary(IReadOnlyList<DateOnly> days)
    {
        if (days.Count == 0) return "";
        var span = days.Count == 1
            ? HistoryFormat.FullDate(days[0])
            : $"{HistoryFormat.FullDate(days[0])} a {HistoryFormat.FullDate(days[^1])}";
        return $"{span} · {days.Count} {(days.Count == 1 ? "dia" : "dias")}";
    }
}

internal sealed record SeriesSummary(string Key, string Label, IReadOnlyList<UsageHistory.Point> Points, double? LatestUsed)
{
    public string LegendText => LatestUsed is { } latest
        ? $"{Label} · agora {HistoryFormat.Percent(latest)}"
        : $"{Label} (sem dados)";
}

internal sealed record HistorySnapshot(
    string PeriodId,
    DateTimeOffset From,
    DateTimeOffset To,
    IReadOnlyList<DateOnly> Days,
    IReadOnlyList<UsageHistory.Point> RawPoints,
    IReadOnlyList<SeriesSummary> Series,
    IReadOnlyList<UsageHistory.Cycle> Renewals,
    IReadOnlyList<Costs.Line> CostLines,
    double MonthlyTotal,
    double WasteTotal)
{
    public bool HasAnyPoints => Series.Any(s => s.Points.Count > 0);
}

internal static class HistoryData
{
    public static readonly string[] QuotaKeys = ["claude:weekly", "codex:weekly", "antigravity:model"];

    /// <summary>
    /// Computes the full view snapshot from loaded history points (which include a 35-day lookback before
    /// <paramref name="from"/> so cycles closing inside the range and cost averages are accurate). Pure and safe to
    /// execute on a background thread.
    /// </summary>
    public static HistorySnapshot Build(
        string periodId,
        DateTimeOffset from,
        DateTimeOffset to,
        IReadOnlyList<UsageHistory.Point> allLoadedPoints,
        IReadOnlyList<AgentStatus> agents,
        IReadOnlyDictionary<string, double> prices,
        DateTimeOffset now)
    {
        var agSeries = UsageHistory.AntigravitySeries(agents, allLoadedPoints);
        var filteredAll = UsageHistory.FilterAntigravitySeries(allLoadedPoints, agSeries);
        var inRange = filteredAll.Where(p => p.At >= from && p.At <= to).ToList();
        var days = HistoryPeriod.Days(from, to);

        var series = new List<SeriesSummary>(QuotaKeys.Length);
        foreach (var key in QuotaKeys)
        {
            var pts = inRange.Where(p => p.Key == key && p.Used is not null).ToList();
            double? latest = pts.Count > 0 ? pts[^1].Used : null;
            series.Add(new SeriesSummary(key, UsageHistory.Label(key), pts, latest));
        }

        var renewals = QuotaKeys
            .SelectMany(k => UsageHistory.Cycles(filteredAll, k))
            .Where(c => c.End >= from && c.End <= to)
            .OrderByDescending(c => c.End)
            .ToList();

        var (costLines, monthly, waste) = BuildCosts(agents, allLoadedPoints, prices, now);

        return new HistorySnapshot(periodId, from, to, days, allLoadedPoints, series, renewals, costLines, monthly, waste);
    }

    /// <summary>Recomputes only the AI cost rows and totals (e.g. while the user edits a price field).</summary>
    public static (IReadOnlyList<Costs.Line> Lines, double Monthly, double Waste) BuildCosts(
        IReadOnlyList<AgentStatus> agents,
        IReadOnlyList<UsageHistory.Point> allLoadedPoints,
        IReadOnlyDictionary<string, double> prices,
        DateTimeOffset now)
    {
        // Stage 2 excludes creative credit services: keep only the active AI subscriptions (claude, codex, antigravity).
        var lines = Costs.Lines(agents, allLoadedPoints, prices, now)
            .Where(l => !l.Credit)
            .ToList();
        var (monthly, waste) = Costs.Totals(lines);
        return (lines, monthly, waste);
    }
}

/// <summary>
/// Deterministic fictitious datasets used ONLY by previews and self-tests (never touches real user files or real values).
/// </summary>
internal static class HistorySampleData
{
    public const string SampleAntigravityGroup = "Claude e GPT|Weekly";

    public static Dictionary<string, double> SamplePrices() => new(StringComparer.Ordinal)
    {
        ["claude"] = 110.00,
        ["codex"] = 120.00,
        ["antigravity"] = 96.90,
    };

    /// <summary>
    /// Generates realistic fictitious points across <paramref name="days"/> days ending at <paramref name="now"/>,
    /// including weekly resets for Claude, Codex and Antigravity (matching the weekly group in exemplo-home).
    /// </summary>
    public static List<UsageHistory.Point> Generate(DateTimeOffset now, int days, int stepMinutes = 20)
    {
        var start = now.AddDays(-days);
        var points = new List<UsageHistory.Point>(days * (24 * 60 / Math.Max(1, stepMinutes)) * 3 + 64);

        var claudeAnchor = new DateTimeOffset(now.Year, now.Month, now.Day, 18, 0, 0, now.Offset).AddDays(-2);
        var codexAnchor = new DateTimeOffset(now.Year, now.Month, now.Day, 10, 0, 0, now.Offset).AddDays(-4);
        var agAnchor = new DateTimeOffset(now.Year, now.Month, now.Day, 14, 0, 0, now.Offset).AddDays(-1);

        for (var t = start; t <= now; t = t.AddMinutes(stepMinutes))
        {
            // Claude: weekly cycle peaking around 96% (well-used).
            var (cProg, cReset, cCycle) = CycleProgress(t, claudeAnchor, TimeSpan.FromDays(7));
            var cTarget = 94.0 + (Math.Abs(cCycle) % 3) * 2.0; // 94..98%
            var cUsed = Math.Round(Math.Clamp(Curve(cProg) * cTarget, 2, 100), 1);
            points.Add(new UsageHistory.Point(t, "claude:weekly", cUsed, ResetsAt: cReset));

            // Codex: weekly cycle peaking around 76% (moderate slack).
            var (xProg, xReset, xCycle) = CycleProgress(t, codexAnchor, TimeSpan.FromDays(7));
            var xTarget = 73.0 + (Math.Abs(xCycle) % 4) * 2.5; // 73..80.5%
            var xUsed = Math.Round(Math.Clamp(Curve(xProg) * xTarget, 1, 100), 1);
            points.Add(new UsageHistory.Point(t, "codex:weekly", xUsed, ResetsAt: xReset));

            // Antigravity: weekly cycle peaking around 60% (visible room left).
            var (aProg, aReset, aCycle) = CycleProgress(t, agAnchor, TimeSpan.FromDays(7));
            var aTarget = 56.0 + (Math.Abs(aCycle) % 4) * 3.0; // 56..65%
            var aUsed = Math.Round(Math.Clamp(Curve(aProg) * aTarget, 1, 100), 1);
            points.Add(new UsageHistory.Point(t, "antigravity:model", aUsed, ResetsAt: aReset, Group: SampleAntigravityGroup));
        }

        return points;
    }

    /// <summary>Creates fictitious AgentStatus entries matching <see cref="SampleAntigravityGroup"/>.</summary>
    public static IReadOnlyList<AgentStatus> SampleAgents(DateTimeOffset now)
    {
        var claude = new AgentStatus("claude", "Claude Code", ActivityState.Idle, false, "", "",
            new ProviderSnapshot("Claude Code", [new LimitWindow("Semanal", 68, now.AddDays(5), WindowKind.Weekly)], now));
        var codex = new AgentStatus("codex", "Codex", ActivityState.Idle, false, "", "",
            new ProviderSnapshot("Codex", [new LimitWindow("Semanal", 54, now.AddDays(3), WindowKind.Weekly)], now));
        var agWindow = new LimitWindow("Semanal", 42, now.AddDays(6), WindowKind.Weekly) { Group = "Claude e GPT" };
        var ag = new AgentStatus("antigravity", "Antigravity", ActivityState.Idle, false, "", "",
            new ProviderSnapshot("Antigravity", [agWindow], now)) { AllWindows = [agWindow] };
        return [codex, claude, ag];
    }

    private static (double Progress, DateTimeOffset ResetsAt, int CycleIndex) CycleProgress(
        DateTimeOffset t, DateTimeOffset anchor, TimeSpan length)
    {
        var elapsed = (t - anchor).TotalSeconds;
        var span = length.TotalSeconds;
        var cycle = (int)Math.Floor(elapsed / span);
        var pos = elapsed - cycle * span;
        var resetAt = anchor.AddSeconds((cycle + 1) * span);
        return (Math.Clamp(pos / span, 0, 1), resetAt, cycle);
    }

    private static double Curve(double p) =>
        Math.Clamp(p + 0.08 * Math.Sin(p * Math.PI * 2.0), 0, 1);
}
