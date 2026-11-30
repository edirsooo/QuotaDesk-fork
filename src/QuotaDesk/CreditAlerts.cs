using System.Globalization;
using System.Text.Json;

namespace AIUsageMonitor;

/// <summary>
/// Whether a service's page still yields a balance. A page that keeps showing lines about credits that no longer parse
/// means the site changed its layout (or its words): after two separate visits like that, the card says so.
/// </summary>
internal static class ReadHealth
{
    internal sealed record State(DateTimeOffset? FirstFail, DateTimeOffset? LastFail, int Visits, DateTimeOffset? LastRead);

    private static readonly object Sync = new();
    private static readonly TimeSpan NewVisit = TimeSpan.FromMinutes(30);
    private static string Root => Path.Combine(ClaudeIntegration.DataDirectory, "credits");
    private static string PathFor(string id, string? root) => Path.Combine(root ?? Root, id + "-health.json");

    public static State Load(string id, string? root = null)
    {
        try { return File.Exists(PathFor(id, root)) ? JsonSerializer.Deserialize<State>(File.ReadAllText(PathFor(id, root))) ?? new(null, null, 0, null) : new(null, null, 0, null); }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { return new(null, null, 0, null); }
    }

    private static void Save(string id, State state, string? root)
    {
        try
        {
            Directory.CreateDirectory(root ?? Root);
            File.WriteAllText(PathFor(id, root), JsonSerializer.Serialize(state));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>The page showed something about credits that did not parse into a balance.</summary>
    public static void Missed(string id, DateTimeOffset now, string? root = null)
    {
        lock (Sync)
        {
            var s = Load(id, root);
            var visits = s.LastFail is { } last && now - last < NewVisit ? Math.Max(1, s.Visits) : s.Visits + 1;
            Save(id, s with { FirstFail = s.FirstFail ?? now, LastFail = now, Visits = visits }, root);
        }
    }

    /// <summary>A balance was read: any failure streak ends.</summary>
    public static void Read(string id, DateTimeOffset now, string? root = null)
    {
        lock (Sync)
        {
            var s = Load(id, root);
            if (s.FirstFail is null && s.LastRead is { } r && now - r < TimeSpan.FromMinutes(10)) return;   // a burst of good readings: one write
            Save(id, new State(null, null, 0, now), root);
        }
    }

    /// <summary>Broken: two visits (30 min apart) with credit text and no balance since the last good reading.</summary>
    public static bool Broken(string id, string? root = null) => Load(id, root) is { FirstFail: not null, Visits: >= 2 };
}

/// <summary>
/// Heads-ups about creative credits: subscription credits that
/// will be lost at renewal, and readings that stopped working. Shown on the card and sent once (balloon and Telegram).
/// </summary>
internal sealed class CreditAlerts
{
    internal sealed record Expiry(string Id, string Name, double Left, double? Allowance, DateTimeOffset RenewsAt, TimeSpan Remaining);
    internal sealed record Notice(string Key, string Title, string Text, bool Warning);

    private static readonly CultureInfo Pt = CultureInfo.GetCultureInfo("pt-BR");
    private readonly string _path;
    private readonly object _sync = new();
    private readonly HashSet<string> _sent = [];
    private bool _loaded;

    public CreditAlerts(string? path = null)
    {
        _path = path ?? Path.Combine(ClaudeIntegration.DataDirectory, "credits", "alerts-sent.json");
    }

    // Reads alerts-sent.json lazily under _sync so UI construction never blocks on disk I/O.
    private void EnsureLoadedLocked()
    {
        if (_loaded) return;
        _loaded = true;
        try
        {
            if (File.Exists(_path) && JsonSerializer.Deserialize<HashSet<string>>(File.ReadAllText(_path)) is { } saved)
                foreach (var k in saved) _sent.Add(k);
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { }
    }

    /// <summary>Subscription credits still unused this close to the renewal (purchased extras do not expire, so at most the allowance counts).</summary>
    public static Expiry? ExpiryOf(string id, ProviderSnapshot q, DateTimeOffset now, int days)
    {
        if (q.Credits is not { Available: > 0 } c || q.RenewsAt is not { } renews || renews <= now) return null;
        if (q.UpdatedAt is not { } at || now - at > TimeSpan.FromDays(2)) return null;   // an old reading cannot say what is left
        var remaining = renews - now;
        if (remaining > TimeSpan.FromDays(days)) return null;
        var left = c.Allowance is { } whole ? Math.Min(c.Available, whole) : c.Available;
        // A handful of credits is not worth a notification: below 5% of the allowance (or below 1 when it is unknown).
        if (c.Allowance is { } a && a > 0 ? left < a * 0.05 : left < 1) return null;
        return new(id, q.Name, left, c.Allowance, renews, remaining);
    }

    public static string When(TimeSpan remaining, DateTimeOffset at)
    {
        var local = at.LocalDateTime;
        var today = DateTime.Now.Date;
        if (local.Date == today) return $"hoje às {local:HH:mm}";
        if (local.Date == today.AddDays(1)) return $"amanhã às {local:HH:mm}";
        return $"em {Math.Max(1, (int)Math.Round(remaining.TotalDays))} dias ({local.ToString("dd/MM", Pt)})";
    }

    public static string CardLine(Expiry e)
    {
        var days = (e.RenewsAt.LocalDateTime.Date - DateTime.Now.Date).Days;
        var when = days <= 0 ? "VENCE HOJE" : days == 1 ? "VENCE AMANHÃ" : $"VENCE EM {days} DIAS";
        return $"{when} · SOBRAM {CreditFigures.N(e.Left)}";
    }

    /// <summary>Adds the card line to every creative service (and to the one on screen).</summary>
    public static AgentStatus Annotate(AgentStatus agent, DateTimeOffset now, int days, Func<string, bool> broken)
    {
        if (agent.Id != "creative" || agent.Services is not { } services) return agent;
        ProviderSnapshot Mark(string id, ProviderSnapshot q)
        {
            if (broken(id)) return q with { Alert = q.UpdatedAt is null ? "SALDO NÃO ENCONTRADO NA PÁGINA" : "LEITURA FALHOU · SITE MUDOU?", AlertSevere = true };
            if (q.Error is { Length: > 0 } && q.UpdatedAt is { } at && now - at > TimeSpan.FromHours(6))
                return q with { Alert = "LEITURA FALHOU · RECONECTE", AlertSevere = true };
            return ExpiryOf(id, q, now, days) is { } e
                ? q with { Alert = CardLine(e), Note = $"Aviso: renova {When(e.Remaining, e.RenewsAt)} e ainda sobram {CreditFigures.N(e.Left)} créditos da assinatura.\n" + q.Note }
                : q;
        }
        var marked = services.Select(s => (s.Id, Mark(s.Id, s.Snapshot), s.Connected)).ToList();
        var selected = marked.FirstOrDefault(s => s.Id == CreditChoice.Selected);
        return agent with { Quota = selected.Id is null ? agent.Quota : selected.Item2, Services = marked };
    }

    /// <summary>Notices not sent yet: one per service and cycle for expiring credits, one per broken streak.</summary>
    public IReadOnlyList<Notice> Check(AgentStatus? creative, DateTimeOffset now, int days, Func<string, bool> broken,
        Func<string, DateTimeOffset?>? brokenSince = null)
    {
        if (creative?.Services is not { } services) return [];
        var list = new List<Notice>();
        lock (_sync)
        {
            EnsureLoadedLocked();
            foreach (var (id, q, _) in services)
            {
                if (broken(id))
                {
                    var since = brokenSince is not null ? brokenSince(id) : ReadHealth.Load(id).FirstFail;
                    var key = $"broken|{id}|{since:yyyyMMddHHmm}";
                    if (_sent.Add(key))
                        list.Add(new(key, $"Leitura do {q.Name} falhou",
                            $"A página do {q.Name} mostra créditos, mas o QuotaDesk não conseguiu ler o saldo nas últimas visitas. O site pode ter mudado; o cartão mostra a última leitura boa.", true));
                    continue;
                }
                if (ExpiryOf(id, q, now, days) is not { } e) continue;
                var cycleKey = $"expiry|{id}|{e.RenewsAt.UtcDateTime:yyyyMMdd}";
                if (!_sent.Add(cycleKey)) continue;
                var share = e.Allowance is { } a && a > 0 ? $" ({e.Left / a * 100:0}% da franquia)" : "";
                list.Add(new(cycleKey, $"Créditos do {e.Name} vencendo",
                    $"Renova {When(e.Remaining, e.RenewsAt)} e você ainda tem {CreditFigures.N(e.Left)} créditos{share}. O que sobrar da assinatura não passa para o próximo ciclo.", false));
            }
            if (list.Count > 0) Save();
        }
        return list;
    }

    private void Save()
    {
        try
        {
            if (Path.GetDirectoryName(_path) is { Length: > 0 } dir) Directory.CreateDirectory(dir);
            // Keys of the last ~200 notices are enough to never repeat one.
            File.WriteAllText(_path, JsonSerializer.Serialize(_sent.TakeLast(200)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
