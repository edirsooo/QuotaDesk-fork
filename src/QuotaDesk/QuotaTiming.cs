using System.Globalization;

namespace AIUsageMonitor;

/// <summary>Presentation only. The card still follows CardQuota.Pick; each window keeps its own clock.</summary>
internal readonly record struct QuotaTiming(string Label, string Status, string? Clock, bool Muted)
{
    public string Detail => Clock is null ? Status : $"{Status}\n{Clock}";

    public static QuotaTiming Of(LimitWindow w, DateTimeOffset now, bool old)
    {
        var label = w.Kind switch
        {
            WindowKind.FiveHour => "5 horas",
            WindowKind.Weekly => "Semanal",
            WindowKind.Monthly => w.Label == "Ciclo" ? "Ciclo" : "Mensal",
            _ => w.Label
        };
        if (w.Unavailable) return new(label, "indisponível", null, true);
        if (w.ResetsAt <= now) return new(label, "aguardando nova leitura", null, true);
        if (w.ResetsAt is not { } reset) return new(label, w.ResetHint ?? "horário indisponível", null, old || w.Waiting);

        // Use the zone at the instant of renewal (the current UTC offset can change before then).
        var local = reset.ToLocalTime().ToString("ddd dd/MM/yyyy, HH:mm", CultureInfo.GetCultureInfo("pt-BR")).Replace(".", "");
        var clock = (w.ResetEstimated ? "~" : "") + local + " (local)";
        // Waiting with the renewal still ahead (credit cards): the forecast stays; what is to be confirmed is the usage (UsageText).
        var status = old ? "última previsão" : w.ResetText(now);
        return new(label, status, clock, old || w.Waiting);
    }

    public static string AccessibleName(AgentStatus agent, DateTimeOffset now)
    {
        var q = agent.Quota;
        var state = agent.Id == "creative" ? CreditChoice.Label
            : StateText.Label(agent.State) + (agent.StateEstimated ? " (estimado)" : "");
        var parts = new List<string> { $"{CardCatalog.Title(agent.Id, agent.Name)}, {state}" };
        if (q.Windows.Count == 0) parts.Add("sem dados de cota");
        var old = ReadingLine.Of(agent.Id, q, now).Old;
        if (old && q.Windows.Count > 0) parts.Add(q.UpdatedAt is null ? "sem data de leitura" : "leitura antiga");
        foreach (var w in q.Windows)
        {
            var timing = Of(w, now, old);
            var usage = w.Unavailable ? "" : w.UsageText.Replace(" · ", ", ") + ", ";
            var detail = timing.Detail.Replace("\n", ", ").Replace("~", "aproximadamente ");
            parts.Add($"{timing.Label}, {usage}{detail}");
        }
        return string.Join(". ", parts);
    }
}
