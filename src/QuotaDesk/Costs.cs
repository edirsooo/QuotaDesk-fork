using System.Globalization;

namespace AIUsageMonitor;

/// <summary>
/// What the subscriptions cost. Prices are typed by the user; everything else comes from the readings and the history.
/// </summary>
internal static class Costs
{
    internal sealed record Line(string Id, string Name, bool Credit, double? Price, double? Allowance, double? PerCredit,
        double? Left, DateTimeOffset? RenewsAt, double? ProjectedLeft, double? Waste, string Note)
    {
        /// <summary>Share (0–1) expected to go unused: the AI's weekly quota left, or the credits left at the renewal.</summary>
        public double? Unused { get; init; }
        /// <summary>The waste as a share (0–1) of the price.</summary>
        public double? WasteShare => Waste is { } w && Price is > 0 ? w / Price.Value : null;
        /// <summary>Paid inside another line's plan (no price of its own): that plan's name.</summary>
        public string? IncludedIn { get; init; }
    }

    /// <summary>
    /// Plans that cover more than one service: Flow comes with Google AI Pro, the same plan as
    /// Antigravity, so it has no price of its own; Firefly comes with the whole Adobe Creative Cloud, so its price is
    /// the bundle's and is not turned into a cost per credit or a waste in R$ (only the share left unused).
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string> IncludedIn = new Dictionary<string, string> { ["flow"] = "Google AI Pro" };
    public static readonly IReadOnlyDictionary<string, string> BundleName = new Dictionary<string, string> { ["firefly"] = "Adobe Creative Cloud" };

    public static readonly string[] Ais = ["claude", "codex", "antigravity"];
    private static readonly CultureInfo Pt = CultureInfo.GetCultureInfo("pt-BR");

    public static string Money(double v) => v.ToString("C2", Pt);

    public static string AiName(string id) => id switch { "claude" => "Claude", "codex" => "ChatGPT / Codex", "antigravity" => "Google AI Pro", _ => id };

    private static string PeriodUnit(string id, string? series, int count)
    {
        if (id == "antigravity" && series is not null)
        {
            if (series.EndsWith("|FiveHour", StringComparison.Ordinal))
                return count == 1 ? "da última janela de 5 h" : $"das últimas {count} janelas de 5 h";
            if (series.EndsWith("|Weekly", StringComparison.Ordinal))
                return count == 1 ? "da última semana" : $"das últimas {count} semanas";
            if (series.EndsWith("|Monthly", StringComparison.Ordinal))
                return count == 1 ? "do último ciclo mensal" : $"dos últimos {count} ciclos mensais";
            return count == 1 ? "da última janela" : $"das últimas {count} janelas";
        }
        return count == 1 ? "da última semana" : $"das últimas {count} semanas";
    }

    public static IReadOnlyList<Line> Lines(IReadOnlyList<AgentStatus> agents, IReadOnlyList<UsageHistory.Point> points,
        IReadOnlyDictionary<string, double> prices, DateTimeOffset now)
    {
        var list = new List<Line>();
        var agSeries = UsageHistory.AntigravitySeries(agents, points);
        var agFiltered = UsageHistory.FilterAntigravitySeries(points, agSeries);
        foreach (var id in Ais)
        {
            double? price = prices.TryGetValue(id, out var p) && p > 0 ? p : null;
            var key = id == "antigravity" ? "antigravity:model" : id + ":weekly";
            // Antigravity: shares the same active series selection as Histórico (group + window, or legacy series), never mixing periods.
            var source = id == "antigravity" ? agFiltered : points;
            var cycles = UsageHistory.Cycles(source, key).TakeLast(4).ToList();
            string note;
            double? waste = null, unused = null;
            if (cycles.Count == 0) note = "uso aparece após a 1ª renovação";
            else
            {
                var avg = cycles.Average(c => c.Peak);
                var unit = PeriodUnit(id, agSeries, cycles.Count);
                note = $"usou {(cycles.Count == 1 ? "" : "em média ")}{avg:0}% {unit}" + (avg >= 95 ? " · aproveitou bem" : "");
                unused = Math.Clamp(1 - avg / 100, 0, 1);
                if (price is { } pr) waste = pr * unused.Value;
            }
            if (id == "antigravity")
                note = (agSeries == UsageHistory.LegacyGroup ? "Antigravity e Flow (sem grupo) · " : "Antigravity e Flow · ") + note;
            list.Add(new(id, AiName(id), false, price, null, null, null, null, null, waste, note) { Unused = unused });
        }
        var creative = agents.FirstOrDefault(a => a.Id == "creative");
        foreach (var (id, q, _) in creative?.AllServices ?? creative?.Services ?? [])
        {
            // A service hidden from the card still counts when it has a price or a balance; the others stay out of the table.
            if (!CreditChoice.IsShown(id) && !(prices.TryGetValue(id, out var hp) && hp > 0) && q.Credits is null) continue;
            var included = IncludedIn.GetValueOrDefault(id);
            var bundle = BundleName.ContainsKey(id);
            double? price = included is null && prices.TryGetValue(id, out var p) && p > 0 ? p : null;
            var c = q.Credits;
            var allowance = c?.Allowance;
            double? per = !bundle && price is { } pr && allowance is > 0 ? pr / allowance.Value : null;
            double? left = c is null ? null : allowance is { } a ? Math.Min(c.Available, a) : c.Available;
            double? projected = null;
            var note = "";
            if (left is { } l && q.RenewsAt is { } renews && renews > now)
            {
                var rate = UsageHistory.DailyRate(points, "credit:" + id, now);
                if (rate is null && c is { Used: { } used, UsedUnconfirmed: false })
                {
                    var start = q.Find(WindowKind.Monthly)?.StartsAt ?? renews.AddMonths(-1);
                    var elapsed = (now - start).TotalDays;
                    if (elapsed >= 1) rate = used / elapsed;
                }
                var daysLeft = (renews - now).TotalDays;
                if (rate is { } r)
                {
                    projected = Math.Max(0, l - r * daysLeft);
                    note = $"ritmo ~{CreditFigures.N(Math.Round(r))}/dia · renova {renews.LocalDateTime.ToString("dd/MM", Pt)}";
                }
                else note = $"renova {renews.LocalDateTime.ToString("dd/MM", Pt)} · ritmo aparece com 1 dia de histórico";
            }
            else if (c is null) note = "sem leitura do saldo";
            else note = "renovação desconhecida: configure o ciclo";
            if (UsageHistory.LeftAtRenewals(points, "credit:" + id).LastOrDefault() is { At: var at } last && at != default)
                note += $" · sobraram {CreditFigures.N(last.Left)} em {at.LocalDateTime.ToString("dd/MM", Pt)}";
            double? waste = projected is { } pl && per is { } pc ? pl * pc : null;
            if (included is not null) note = "incluso no " + included + (note.Length > 0 ? " · " + note : "");
            else if (bundle) note = "pacote todo, com o Firefly" + (note.Length > 0 ? " · " + note : "");
            list.Add(new(id, BundleName.GetValueOrDefault(id) ?? q.Name, true, price, allowance, per, left, q.RenewsAt, projected, waste, note)
                { IncludedIn = included, Unused = projected is { } pj && allowance is > 0 ? Math.Clamp(pj / allowance.Value, 0, 1) : null });
        }
        return list;
    }

    public static (double Monthly, double Waste) Totals(IReadOnlyList<Line> lines) =>
        (lines.Sum(l => l.Price ?? 0), lines.Sum(l => l.Waste ?? 0));
}
