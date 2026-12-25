using System.Globalization;
using System.Text.Json;

namespace AIUsageMonitor;

/// <summary>
/// Notices when a subscription changes under the panel, from the readings alone (no account API):
/// - structure: the 5-hour window appears or disappears (Claude Max ↔ Ultra, ChatGPT Pro ↔ Plus);
/// - plan name or monthly allowance reported by a credit service (Magnific, Higgsfield) changes;
/// - the weekly cycle restarts long before its renewal time (an upgrade starts a new cycle);
/// - no fresh reading for a long time after there used to be one (account disconnected or plan cancelled?).
/// A structure change must show in two readings in a row before it counts, so one odd reading never alerts.
/// State lives in %LOCALAPPDATA%\AIUsageMonitor\plan-watch.json; nothing is sent anywhere.
/// </summary>
internal sealed class PlanWatcher
{
    public sealed record Change(string Key, string Name, string Kind, string Text, DateTimeOffset At);

    internal sealed class Entry
    {
        public string? Shape { get; set; }
        public string? Pending { get; set; }
        public DateTimeOffset? PendingReading { get; set; }
        /// <summary>When the pending shape was first seen (its reading can be much older).</summary>
        public DateTimeOffset? PendingSeenAt { get; set; }
        public DateTimeOffset? LastFresh { get; set; }
        public double? WeeklyUsed { get; set; }
        /// <summary>The quota group (Antigravity) the weekly figures are of; null where there are no groups.</summary>
        public string? WeeklyGroup { get; set; }
        public DateTimeOffset? WeeklyResetsAt { get; set; }
        public int? ResetCredits { get; set; }
        public DateTimeOffset? CycleRestartAt { get; set; }
        public bool SilenceNotified { get; set; }
    }

    internal sealed class Store
    {
        public Dictionary<string, Entry> Entries { get; set; } = [];
        public List<Change> History { get; set; } = [];
    }

    public static readonly TimeSpan SilenceAfter = TimeSpan.FromHours(36);
    private static readonly CultureInfo Pt = CultureInfo.GetCultureInfo("pt-BR");
    private static Store? _shared;
    private readonly string? _path;
    private readonly Store _store;

    public PlanWatcher(string? path = null)
    {
        _path = path ?? DefaultPath;
        _store = Load(_path);
        if (path is null)
        {
            _shared = _store;
            // What waits for the next writing (see Check) is not lost when the app closes.
            AppDomain.CurrentDomain.ProcessExit += (_, _) => Flush();
        }
    }

    private static string DefaultPath => Path.Combine(ClaudeIntegration.DataDirectory, "plan-watch.json");

    /// <summary>
    /// When the weekly cycle of this account last restarted outside its renewal time (plan change). A renewal time the
    /// user confirmed before that moment belongs to the old plan and must not be used.
    /// </summary>
    public static DateTimeOffset? CycleRestartAt(string key)
    {
        var store = _shared ??= Load(DefaultPath);
        lock (store) return store.Entries.TryGetValue(key, out var e) ? e.CycleRestartAt : null;
    }

    public IReadOnlyList<Change> Recent(string key, DateTimeOffset now, TimeSpan within)
    {
        lock (_store) return _store.History.Where(c => c.Key == key && now - c.At <= within).ToList();
    }

    /// <summary>Every account the panel reads, one key each (the two credit services separately, plus grouped Antigravity).</summary>
    public static IEnumerable<(string Key, string Name, ProviderSnapshot Snapshot)> Accounts(IEnumerable<AgentStatus> agents)
    {
        foreach (var agent in agents)
        {
            if (agent.Id == "antigravity")
            {
                // Watch grouped Antigravity quotas (5h / weekly buckets per model family) for new subscription tiers/groups.
                var all = agent.AllWindows ?? agent.Quota.Windows;
                if (all.Any(w => w.Group is { Length: > 0 } && w.Kind is WindowKind.FiveHour or WindowKind.Weekly))
                    yield return (agent.Id, agent.Name, agent.Quota with { Windows = all });
                continue;
            }
            if (agent.Services is { } services)
                foreach (var (id, snapshot, _) in services) yield return ($"{agent.Id}:{id}", CreditChoice.Name(id), snapshot);
            else yield return (agent.Id, agent.Name.Replace(" Code", "").Replace(" e Work", ""), agent.Quota);
        }
    }

    /// <summary>
    /// This runs on the screen's thread at every refresh of the panel, and used to turn the whole state into
    /// text each time to see whether it had changed, writing the file there. Now what changed is noticed field by field:
    /// anything a notice depends on goes to the file at once, on another thread; the time of the last reading and the
    /// weekly percentage, which move with every reading and only matter in hours, at most every 2 minutes (and when
    /// the app closes). Nothing changed, nothing is done.
    /// </summary>
    public IReadOnlyList<Change> Check(IEnumerable<AgentStatus> agents, DateTimeOffset now)
    {
        var changes = new List<Change>();
        bool write;
        lock (_store)
        {
            var important = false;
            foreach (var (key, name, snapshot) in Accounts(agents))
            {
                var known = _store.Entries.TryGetValue(key, out var entry);
                var (before, moving) = known ? (Fixed(entry!), Moving(entry!)) : default;
                CheckOne(key, name, snapshot, now, changes);
                entry = _store.Entries[key];
                if (!known || before != Fixed(entry)) important = true;
                else if (moving != Moving(entry)) _waiting = true;
            }
            if (changes.Count > 0)
            {
                _store.History.AddRange(changes);
                if (_store.History.Count > 40) _store.History.RemoveRange(0, _store.History.Count - 40);
                important = true;
            }
            var ticks = Environment.TickCount64;
            write = important || _waiting && (_writtenAt is not { } at || ticks - at >= MovingEvery);
            if (write) (_waiting, _writtenAt) = (false, ticks);
        }
        if (write) SaveSoon();
        return changes;
    }

    private const long MovingEvery = 120_000;
    private bool _waiting;
    private long? _writtenAt;

    /// <summary>What a notice depends on, or that says one was already given.</summary>
    private static (string?, string?, DateTimeOffset?, DateTimeOffset?, string?, DateTimeOffset?, int?, DateTimeOffset?, bool) Fixed(Entry e) =>
        (e.Shape, e.Pending, e.PendingReading, e.PendingSeenAt, e.WeeklyGroup, e.WeeklyResetsAt, e.ResetCredits, e.CycleRestartAt, e.SilenceNotified);

    /// <summary>What moves with every reading.</summary>
    private static (DateTimeOffset?, double?) Moving(Entry e) => (e.LastFresh, e.WeeklyUsed);

    private static bool IsFresh(ProviderSnapshot s) =>
        s.UpdatedAt is not null && !s.Stale && s.Error is null && (s.Windows.Count > 0 || s.Credits is not null);

    private static string? PlanPart(string shape) => shape.Split('|').FirstOrDefault(p => p.StartsWith("plano=", StringComparison.Ordinal));

    /// <summary>
    /// What defines the plan as the panel sees it: which time windows exist, or the credit plan and allowance.
    /// Outside the credit services a reading without the plan name does not say it changed: the known one stays.
    /// </summary>
    internal static string ShapeOf(ProviderSnapshot s, string? known = null)
    {
        if (s.Credits is { } c)
            return $"plano={s.Plan?.Trim().ToLowerInvariant() ?? "?"}|franquia={(c.Allowance is { } a ? a.ToString("0", CultureInfo.InvariantCulture) : "?")}";
        var parts = new List<string>();
        // A window the service suspended for now (Antigravity) still belongs to the plan.
        bool Has(WindowKind kind) => s.Find(kind) is not null || s.Suspended?.Contains(kind) == true;
        if (Has(WindowKind.FiveHour)) parts.Add("5h");
        if (Has(WindowKind.Weekly)) parts.Add("semanal");
        if (s.Plan is { Length: > 0 } plan) parts.Add("plano=" + plan.Trim().ToLowerInvariant());
        else if (known is not null && PlanPart(known) is { } keptPlan) parts.Add(keptPlan);
        var groups = s.Windows.Select(w => w.Group).Where(g => !string.IsNullOrWhiteSpace(g)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        if (groups.Length > 0) parts.Add("grupos=" + string.Join(",", groups));
        return string.Join("|", parts);
    }

    private void CheckOne(string key, string name, ProviderSnapshot snapshot, DateTimeOffset now, List<Change> changes)
    {
        if (!_store.Entries.TryGetValue(key, out var e)) _store.Entries[key] = e = new Entry();
        if (!IsFresh(snapshot) || now - snapshot.UpdatedAt > SilenceAfter && snapshot.Windows.Any(w => w.Waiting))
        {
            if (e.LastFresh is { } last && now - last > SilenceAfter && !e.SilenceNotified)
            {
                e.SilenceNotified = true;
                changes.Add(new(key, name, "sem-leitura",
                    $"{name}: nenhuma leitura da cota desde {last.LocalDateTime.ToString("dd/MM HH:mm", Pt)}. " +
                    "Conta desconectada, plano cancelado ou app fechado? Confira e reconecte se precisar.", now));
            }
            return;
        }
        var reading = snapshot.UpdatedAt!.Value;
        e.SilenceNotified = false;
        e.LastFresh = reading;

        // Weekly cycle restarted long before its renewal: an upgrade (or downgrade) starts a fresh cycle.
        // A window whose renewal passed or that the service switched off has no current usage to compare.
        // With several groups (Antigravity) it is always the first one's: another group's figures are never put in its place.
        var first = snapshot.Find(WindowKind.Weekly);
        var week = first is { Waiting: false, Unavailable: false } && !(first.ResetsAt <= now) ? first : null;
        var sameGroup = week?.Group == e.WeeklyGroup;
        var resets = snapshot.Resets?.Available;
        var spentResetCredit = resets is { } r && e.ResetCredits is { } before && r < before; // Codex "reset" credit used
        // a used reset empties the week and keeps its renewal time; a new cycle has another one. A time the user typed (it comes with a
        // hint) is the same before and after, so it says nothing. Only for the services that have resets to use.
        var sameRenewal = key is "claude" or "codex" && week is { ResetsAt: { } renews, ResetEstimated: false, ResetHint: null } && e.WeeklyResetsAt is { } known && (renews - known).Duration() <= TimeSpan.FromMinutes(10);
        if (week is not null && sameGroup && e.WeeklyUsed is { } wasUsed && e.WeeklyResetsAt is { } wasReset && !spentResetCredit && !sameRenewal &&
            wasUsed >= 20 && week.UsedPercent <= 5 && wasUsed - week.UsedPercent >= 15 && wasReset - reading > TimeSpan.FromHours(12))
        {
            e.CycleRestartAt = reading;
            changes.Add(new(key, name, "ciclo",
                $"{name}: o ciclo semanal recomeçou em {reading.LocalDateTime.ToString("dd/MM HH:mm", Pt)}, antes da renovação prevista " +
                $"({wasReset.LocalDateTime.ToString("ddd dd/MM HH:mm", Pt)}). Provável troca de plano; confirme o novo horário de renovação.", now));
        }
        if (week is not null)
        {
            e.WeeklyUsed = week.UsedPercent;
            if (!sameGroup) (e.WeeklyGroup, e.WeeklyResetsAt) = (week.Group, null);
            // Keep the last known renewal while the current reading has none (a cleared anchor is not a new time).
            if (week.ResetsAt is { } at) e.WeeklyResetsAt = at;
            else if (e.WeeklyResetsAt is { } previousReset && previousReset <= reading) e.WeeklyResetsAt = null;
        }
        if (resets is not null) e.ResetCredits = resets;

        var shape = ShapeOf(snapshot, e.Shape);
        // The plan name showing up for the first time is not a change of plan.
        if (e.Shape is null || (snapshot.Credits is null && PlanPart(e.Shape) is null && PlanPart(shape) is not null && shape == WithPlan(e.Shape, PlanPart(shape)!)))
            e.Shape = shape;
        if (shape == e.Shape) { e.Pending = null; e.PendingReading = null; e.PendingSeenAt = null; return; }
        if (e.Pending != shape || e.PendingReading is null) { e.Pending = shape; e.PendingReading = reading; e.PendingSeenAt = now; return; }
        // Wait for a newer reading: the panel checks the same one many times. Only an allowance typed by the user counts
        // on an existing reading, 15s after it was first seen (a page may take days to be read again).
        if (reading <= e.PendingReading &&
            !(snapshot.Credits is { AllowanceManual: true } && OnlyAllowance(e.Shape, shape) && e.PendingSeenAt is { } seen && now - seen >= TimeSpan.FromSeconds(15))) return;
        var old = e.Shape;
        e.Shape = shape;
        e.Pending = null;
        e.PendingReading = null;
        e.PendingSeenAt = null;
        changes.Add(new(key, name, "estrutura", Describe(name, old, shape), now));
    }

    /// <summary>The same shape with the plan name in its place (after the windows, before the groups).</summary>
    private static string WithPlan(string shape, string plan)
    {
        var parts = shape.Split('|', StringSplitOptions.RemoveEmptyEntries).ToList();
        var at = parts.FindIndex(p => p.StartsWith("grupos=", StringComparison.Ordinal));
        parts.Insert(at < 0 ? parts.Count : at, plan);
        return string.Join("|", parts);
    }

    /// <summary>Two credit shapes that differ in nothing but the allowance.</summary>
    private static bool OnlyAllowance(string before, string after)
    {
        static string[] Rest(string shape) => shape.Split('|').Where(p => !p.StartsWith("franquia=", StringComparison.Ordinal)).ToArray();
        return Rest(before).SequenceEqual(Rest(after));
    }

    internal static string Describe(string name, string before, string after)
    {
        static Dictionary<string, string> Parts(string shape) => shape.Split('|', StringSplitOptions.RemoveEmptyEntries)
            .Select(p => p.Split('=', 2)).ToDictionary(p => p[0], p => p.Length > 1 ? p[1] : "sim");
        var a = Parts(before);
        var b = Parts(after);
        var lines = new List<string>();
        if (a.ContainsKey("5h") && !b.ContainsKey("5h"))
            lines.Add(b.ContainsKey("semanal") ? "o limite de 5 horas saiu; agora só há o semanal" : "o limite de 5 horas saiu");
        if (!a.ContainsKey("5h") && b.ContainsKey("5h")) lines.Add("voltou o limite de 5 horas");
        if (a.ContainsKey("semanal") && !b.ContainsKey("semanal")) lines.Add("o limite semanal saiu");
        if (!a.ContainsKey("semanal") && b.ContainsKey("semanal")) lines.Add("passou a ter limite semanal");
        a.TryGetValue("plano", out var planA);
        b.TryGetValue("plano", out var planB);
        if (planA != planB && planB is not null && planB != "?")
        {
            var free = planB is "free" or "gratuito" or "none" or "basic_free";
            lines.Add(free ? $"o plano virou gratuito ({planB}); assinatura cancelada?"
                : planA is null or "?" ? $"plano agora: {planB}" : $"plano mudou de {planA} para {planB}");
        }
        a.TryGetValue("franquia", out var capA);
        b.TryGetValue("franquia", out var capB);
        if (capA != capB && capB is not null)
        {
            static string N(string? v) => v is null or "?" ? "?" : double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) ? CreditFigures.N(n) : v;
            lines.Add(capB == "?" ? "a franquia do ciclo deixou de ser informada" : $"franquia do ciclo: {N(capA)} → {N(capB)} créditos");
        }
        a.TryGetValue("grupos", out var grpA);
        b.TryGetValue("grupos", out var grpB);
        if (grpA != grpB && grpB is not null)
        {
            var setA = (grpA ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
            var setB = grpB.Split(',', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
            var added = setB.Except(setA).ToArray();
            var removed = setA.Except(setB).ToArray();
            if (added.Length > 0) lines.Add($"novo grupo de cota: {string.Join(", ", added)}");
            if (removed.Length > 0) lines.Add($"grupo removido: {string.Join(", ", removed)}");
        }
        if (lines.Count == 0) lines.Add("a estrutura da cota mudou");
        var text = string.Join("; ", lines);
        return $"{name}: {char.ToUpper(text[0], Pt)}{text[1..]}. O plano provavelmente mudou; o painel já se ajustou.";
    }

    /// <summary>Adds the latest plan change (last 7 days) to the card's details.</summary>
    public AgentStatus Annotate(AgentStatus agent, DateTimeOffset now)
    {
        var key = agent.Id == "creative" ? $"creative:{CreditChoice.Selected}" : agent.Id;
        var last = Recent(key, now, TimeSpan.FromDays(7)).LastOrDefault();
        if (last is null) return agent;
        var line = $"Mudança detectada em {last.At.LocalDateTime.ToString("dd/MM HH:mm", Pt)}: {last.Text}";
        return agent with { Quota = agent.Quota with { Note = string.IsNullOrEmpty(agent.Quota.Note) ? line : agent.Quota.Note + "\n" + line } };
    }

    public static (string Title, string Text) Summarize(IReadOnlyList<Change> changes) => changes.Count == 1
        ? (changes[0].Kind == "sem-leitura" ? $"Sem leitura · {changes[0].Name}" : $"Plano mudou · {changes[0].Name}", changes[0].Text)
        : ("Mudanças nos planos", string.Join("\n", changes.Select(c => c.Text)));

    private static Store Load(string path)
    {
        try { return File.Exists(path) ? JsonSerializer.Deserialize<Store>(File.ReadAllText(path)) ?? new Store() : new Store(); }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { return new Store(); }
    }

    private string? _saved;
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };
    private readonly object _fileGate = new(), _queueGate = new();
    private Task _writing = Task.CompletedTask;
    private int _queued;

    /// <summary>How many times the file was really written (tests).</summary>
    internal int Writes { get; private set; }

    /// <summary>One writing after the other, off the screen's thread; the one that waits takes the newest state.</summary>
    private void SaveSoon()
    {
        if (_path is null || Interlocked.Exchange(ref _queued, 1) == 1) return;
        lock (_queueGate)
            _writing = _writing.ContinueWith(_ => { Volatile.Write(ref _queued, 0); Save(); }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
    }

    /// <summary>Everything that still waits goes to the file before this returns (closing the app, tests).</summary>
    internal void Flush()
    {
        Task pending;
        lock (_queueGate) pending = _writing;
        try { pending.Wait(TimeSpan.FromSeconds(5)); } catch (AggregateException) { }
        Save();
    }

    private void Save()
    {
        if (_path is null || HostSystem.ReadOnly) return;
        lock (_fileGate)
        {
            try
            {
                string json;
                lock (_store) json = JsonSerializer.Serialize(_store, Indented);
                if (json == _saved) return;
                if (Path.GetDirectoryName(_path) is { Length: > 0 } dir) Directory.CreateDirectory(dir);
                File.WriteAllText(_path + ".tmp", json);
                File.Move(_path + ".tmp", _path, true);
                // only what reached the file counts as saved. Marked before the writing, a writing that
                // failed (file held by an antivirus or a backup, disk full) was never tried again: the next call saw
                // "nothing new" and the change was lost, even in the last writing when the app closes.
                _saved = json;
                Writes++;
            }
            // Not saved: the next look at the accounts tries again, even if nothing else changes (and so does closing the app).
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                lock (_store) (_waiting, _writtenAt) = (true, null);
            }
        }
    }
}
