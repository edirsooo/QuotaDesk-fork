using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AIUsageMonitor;

/// <summary>
/// Usage over time: every quota window and every creative balance, sampled every 20 minutes (or on a change
/// of a point or more) into one small JSON-lines file per month in %LOCALAPPDATA%\AIUsageMonitor\history. Feeds the
/// history chart, how much of each week was used before it renewed, and the cost/waste estimates.
/// </summary>
internal sealed class UsageHistory
{
    internal sealed record Point(
        [property: JsonPropertyName("t")] DateTimeOffset At,
        [property: JsonPropertyName("k")] string Key,
        [property: JsonPropertyName("u")] double? Used = null,
        [property: JsonPropertyName("c")] double? Credits = null,
        [property: JsonPropertyName("a")] double? Allowance = null,
        [property: JsonPropertyName("r")] DateTimeOffset? ResetsAt = null,
        // Which window it is when one key can hold several (Antigravity's tightest group): a change of group is not a renewal.
        [property: JsonPropertyName("g"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Group = null);

    /// <summary>A window that renewed, with the most of it that was used before the renewal.</summary>
    internal sealed record Cycle(string Key, DateTimeOffset End, double Peak);

    private static readonly TimeSpan Every = TimeSpan.FromMinutes(20);
    private static readonly TimeSpan Soonest = TimeSpan.FromMinutes(5);
    private static readonly JsonSerializerOptions Json = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    private readonly string _folder;
    private readonly object _sync = new();
    private readonly Dictionary<string, Point> _last = [];
    private bool _loaded;
    private int _dropped;
    private string? _lastWriteError;
    private string? _queueWarning;

    public UsageHistory(string? folder = null)
    {
        _folder = folder ?? Path.Combine(ClaudeIntegration.DataDirectory, "history");
    }

    // Loads recent history lazily under _sync so constructing UsageHistory at startup stays off the UI thread.
    private void EnsureLoadedLocked()
    {
        if (_loaded) return;
        _loaded = true;
        // The last point of each series: a restart does not write a duplicate at once.
        foreach (var p in Load(DateTimeOffset.Now.AddDays(-2), DateTimeOffset.Now.AddMinutes(1))) _last[Slot(p)] = p;
    }

    /// <summary>Sentinel identifier for legacy Antigravity points recorded without a group.</summary>
    internal const string LegacyGroup = "__legacy__";

    /// <summary>Shared Antigravity series selection used by both Histórico and Custos.</summary>
    internal static string? AntigravitySeries(IEnumerable<AgentStatus> agents, IEnumerable<Point> points)
    {
        if (agents.FirstOrDefault(a => a.Id == "antigravity") is { } ag && ModelChoice.Current(ag) is { } w) return SeriesOf(w);
        var last = points.LastOrDefault(p => p.Key == "antigravity:model" && p.Used is not null);
        return last is null ? null : last.Group ?? LegacyGroup;
    }

    internal static IReadOnlyList<Point> FilterAntigravitySeries(IEnumerable<Point> points, string? series) => series switch
    {
        null => points.Where(p => p.Key != "antigravity:model").ToList(),
        LegacyGroup => points.Where(p => p.Key != "antigravity:model" || p.Group is null).ToList(),
        _ => points.Where(p => p.Key != "antigravity:model" || p.Group == series).ToList()
    };

    public static string Label(string key)
    {
        var (who, what) = key.IndexOf(':') is var i and > 0 ? (key[..i], key[(i + 1)..]) : (key, "");
        if (who == "credit") return CreditChoice.Name(what);
        var name = who switch { "claude" => "Claude", "codex" => "Codex", "antigravity" => "Antigravity", _ => who };
        return what switch { "weekly" => $"{name} · semanal", "fivehour" => $"{name} · 5 horas", "monthly" => $"{name} · mensal", "model" => $"{name} · grupo", _ => name };
    }

    /// <summary>The points a reading of the panel produces (fresh readings only: a stale one would repeat itself).</summary>
    public static IEnumerable<Point> PointsOf(IReadOnlyList<AgentStatus> agents, DateTimeOffset now)
    {
        foreach (var agent in agents)
        {
            if (agent.Id == "creative")
            {
                foreach (var (id, q, _) in agent.AllServices ?? agent.Services ?? [])
                    if (q.Credits is { } c && q.UpdatedAt is { } at && now - at < TimeSpan.FromHours(36))
                        yield return new(now, "credit:" + id, null, c.Available, c.Allowance, q.RenewsAt);
                continue;
            }
            if (agent.Quota.UpdatedAt is null || agent.Quota.Stale) continue;
            if (agent.Id == "antigravity")
            {
                // Every group and window is recorded under its own series without reordering to the tail.
                var all = agent.AllWindows ?? agent.Quota.Windows;
                foreach (var w in all.Where(w => !w.Waiting && !w.Unavailable && !(w.ResetsAt <= now)))
                    yield return new(now, "antigravity:model", w.UsedPercent, ResetsAt: w.ResetsAt, Group: SeriesOf(w));
                continue;
            }
            foreach (var w in agent.Quota.Windows.Where(w => !w.Waiting && !w.Unavailable))
            {
                var kind = w.Kind switch { WindowKind.Weekly => "weekly", WindowKind.FiveHour => "fivehour", WindowKind.Monthly => "monthly", _ => null };
                if (kind is not null) yield return new(now, $"{agent.Id}:{kind}", w.UsedPercent, ResetsAt: w.ResetsAt);
            }
        }
    }

    /// <summary>
    /// Identity of an Antigravity series: quota group plus window kind, since labels like "5 horas" repeat
    /// across groups. Per-model windows (kind Other) also keep the label, as each model has its own numbers.
    /// </summary>
    internal static string SeriesOf(LimitWindow w) =>
        (w.Group ?? "") + "|" + (w.Kind == WindowKind.Other ? "other|" + w.Label : w.Kind.ToString());

    /// <summary>One sampling slot per series: the key plus the Antigravity group and window.</summary>
    private static string Slot(Point p) => p.Group is null ? p.Key : p.Key + "\u0001" + p.Group;

    // Points not written yet (file locked, disk full): kept in order and written first on the next try,
    // so the last sample before a renewal is not lost. Capped so a long failure cannot grow without end.
    private readonly List<Point> _pending = [];
    private const int PendingMax = 4000;
    public int PendingCount { get { lock (_sync) return _pending.Count; } }
    public int DroppedCount { get { lock (_sync) return _dropped; } }
    public string? LastWriteError { get { lock (_sync) return _lastWriteError; } }
    public string? QueueWarning { get { lock (_sync) return _queueWarning; } }
    public bool QueuePressured { get { lock (_sync) return _pending.Count >= PendingMax * 3 / 4 || _dropped > 0; } }

    /// <summary>Writes what changed (or what has not been written for 20 minutes). Returns how many points were saved.</summary>
    public int Record(IEnumerable<Point> points)
    {
        lock (_sync)
        {
            EnsureLoadedLocked();
            var input = points.ToList();
            var due = new List<Point>();
            // The newest point of each series not yet saved: pending ones count, so they are not queued twice.
            var newest = new Dictionary<string, Point>(_last);
            foreach (var p in _pending) newest[Slot(p)] = p;
            foreach (var p in input)
            {
                if (newest.TryGetValue(Slot(p), out var last))
                {
                    var age = p.At - last.At;
                    var resetChanged = p.ResetsAt != last.ResetsAt;
                    // Real resets (15+ point drop, crossing ResetsAt, or major reset shift) bypass Soonest so renewals are never skipped.
                    var renewed = (last.Used - p.Used >= 15) ||
                        (last.ResetsAt is { } prevR && prevR <= p.At && resetChanged) ||
                        (resetChanged && p.ResetsAt is { } curR && last.ResetsAt is { } oldR && Math.Abs((curR - oldR).TotalMinutes) >= 30) ||
                        (last.ResetsAt is { } cr && cr <= p.At && p.Credits > last.Credits);
                    var moved = Math.Abs((p.Used ?? 0) - (last.Used ?? 0)) >= 1 || p.Credits != last.Credits || p.Allowance != last.Allowance || resetChanged;
                    if (!renewed && (age < Soonest || (age < Every && !moved))) continue;
                }
                due.Add(p);
                newest[Slot(p)] = p;
            }
            _pending.AddRange(due);
            if (_pending.Count > PendingMax) TrimPendingLocked();
            if (_pending.Count == 0) return 0;
            var saved = 0;
            try
            {
                Directory.CreateDirectory(_folder);
                // Write per month idempotently via sibling temp + atomic replace, deduplicating existing keys on retry.
                foreach (var month in _pending.GroupBy(p => FileFor(p.At)).ToList())
                {
                    var batch = month.ToList();
                    var monthPath = month.Key;
                    var existingLines = new List<string>();
                    var existingKeys = new HashSet<(long UtcTicks, string Key, string? Group)>();
                    if (File.Exists(monthPath))
                    {
                        foreach (var rawLine in File.ReadAllLines(monthPath))
                        {
                            existingLines.Add(rawLine);
                            try
                            {
                                if (JsonSerializer.Deserialize<Point>(rawLine, Json) is { } ep)
                                    existingKeys.Add((ep.At.UtcTicks, ep.Key, ep.Group));
                            }
                            catch (JsonException) { }
                        }
                    }
                    var addedCount = 0;
                    foreach (var p in batch)
                    {
                        var id = (p.At.UtcTicks, p.Key, p.Group);
                        if (existingKeys.Add(id))
                        {
                            existingLines.Add(JsonSerializer.Serialize(p, Json));
                            addedCount++;
                        }
                    }
                    if (addedCount > 0 || !File.Exists(monthPath))
                    {
                        var tmpPath = monthPath + ".tmp";
                        File.WriteAllLines(tmpPath, existingLines);
                        File.Move(tmpPath, monthPath, overwrite: true);
                    }
                    foreach (var p in batch) _last[Slot(p)] = p;      // only after the commit
                    _pending.RemoveAll(batch.Contains);
                    saved += addedCount;
                }
                _lastWriteError = null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _lastWriteError = ex.Message;
            }
            return saved;
        }
    }

    private void TrimPendingLocked()
    {
        var droppedHere = 0;
        while (_pending.Count > PendingMax)
        {
            var victim = FindTrimCandidateLocked();
            _pending.RemoveAt(victim);
            _dropped++;
            droppedHere++;
        }
        if (droppedHere > 0)
            _queueWarning = $"Fila do histórico cheia ({PendingMax}): {_dropped} amostras antigas descartadas preservando renovações.";
    }

    private int FindTrimCandidateLocked()
    {
        // Keep the newest tail and protect first/last/peak/renewal boundary points per series whenever possible.
        var critical = new HashSet<int>();
        foreach (var group in _pending.Select((p, idx) => (p, idx)).GroupBy(x => Slot(x.p)))
        {
            var items = group.ToList();
            critical.Add(items[0].idx);
            critical.Add(items[^1].idx);
            var peakIdx = -1;
            var peakUsed = double.MinValue;
            for (var i = 0; i < items.Count; i++)
            {
                var p = items[i].p;
                if (p.Used is { } u && u >= peakUsed) { peakUsed = u; peakIdx = items[i].idx; }
                if (i == 0) continue;
                var prev = items[i - 1].p;
                if (prev.Used - p.Used >= 15 || prev.ResetsAt != p.ResetsAt ||
                    (prev.ResetsAt is { } r && r <= p.At && p.Credits > prev.Credits))
                {
                    critical.Add(items[i - 1].idx);
                    critical.Add(items[i].idx);
                }
            }
            if (peakIdx >= 0) critical.Add(peakIdx);
        }
        for (var i = 0; i < _pending.Count; i++)
            if (!critical.Contains(i)) return i;
        return 0;
    }

    private string FileFor(DateTimeOffset at) => Path.Combine(_folder, $"usage-{at.LocalDateTime:yyyy-MM}.jsonl");

    public IReadOnlyList<Point> Load(DateTimeOffset from, DateTimeOffset to)
    {
        var list = new List<Point>();
        for (var month = new DateTime(from.LocalDateTime.Year, from.LocalDateTime.Month, 1); month <= to.LocalDateTime; month = month.AddMonths(1))
        {
            var file = Path.Combine(_folder, $"usage-{month:yyyy-MM}.jsonl");
            if (!File.Exists(file)) continue;
            string[] lines;
            try { lines = File.ReadAllLines(file); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            foreach (var line in lines)
            {
                try { if (JsonSerializer.Deserialize<Point>(line, Json) is { } p && p.At >= from && p.At <= to) list.Add(p); }
                catch (JsonException) { }   // a line cut by a power loss
            }
        }
        return list.OrderBy(p => p.At).ToList();
    }

    /// <summary>
    /// Windows that renewed in the period and how much of each was used: the highest reading before the reset
    /// (a drop of 15 points or more, or a reset time that passed).
    /// </summary>
    public static IReadOnlyList<Cycle> Cycles(IEnumerable<Point> points, string key)
    {
        var cycles = new List<Cycle>();
        // Each series (Antigravity group and window) keeps its own last point and peak: points of
        // several groups interleave in the file, and one group's numbers never close another group's cycle.
        var series = new Dictionary<string, (Point Previous, double Peak)>(StringComparer.Ordinal);
        foreach (var p in points.Where(p => p.Key == key && p.Used is not null))
        {
            var slot = p.Group ?? LegacyGroup;
            if (!series.TryGetValue(slot, out var s)) { series[slot] = (p, p.Used!.Value); continue; }
            var (previous, peak) = s;
            var renewed = previous.Used - p.Used >= 15 ||
                (previous.ResetsAt is { } r && r <= p.At && p.ResetsAt != previous.ResetsAt);
            if (renewed && peak >= 0) { cycles.Add(new(key, previous.ResetsAt is { } end && end <= p.At ? end : p.At, peak)); peak = -1; }
            series[slot] = (p, Math.Max(peak, p.Used!.Value));
        }
        return cycles.OrderBy(c => c.End).ToList();
    }

    /// <summary>Credits spent per local day (decreases of the balance; refills and purchases are ignored).</summary>
    public static IReadOnlyDictionary<DateOnly, double> SpentPerDay(IEnumerable<Point> points, string key)
    {
        var days = new SortedDictionary<DateOnly, double>();
        Point? previous = null;
        foreach (var p in points.Where(p => p.Key == key && p.Credits is not null))
        {
            if (previous is not null && p.Credits < previous.Credits)
            {
                var day = DateOnly.FromDateTime(p.At.LocalDateTime);
                days[day] = days.GetValueOrDefault(day) + (previous.Credits!.Value - p.Credits!.Value);
            }
            previous = p;
        }
        return days;
    }

    /// <summary>Balance left right before each refill (a rise of the balance after the renewal date): credits that expired unused.</summary>
    public static IReadOnlyList<(DateTimeOffset At, double Left, double? Allowance)> LeftAtRenewals(IEnumerable<Point> points, string key)
    {
        var list = new List<(DateTimeOffset, double, double?)>();
        Point? previous = null;
        foreach (var p in points.Where(p => p.Key == key && p.Credits is not null))
        {
            if (previous is { ResetsAt: { } renew } && renew <= p.At && p.Credits > previous.Credits)
            {
                var left = previous.Allowance is { } a ? Math.Min(previous.Credits!.Value, a) : previous.Credits!.Value;
                list.Add((renew, left, previous.Allowance));
            }
            previous = p;
        }
        return list;
    }

    /// <summary>Average daily spend over the last days with data (null with less than a day of history).</summary>
    public static double? DailyRate(IEnumerable<Point> points, string key, DateTimeOffset now, int days = 7)
    {
        var series = points.Where(p => p.Key == key && p.Credits is not null && p.At >= now.AddDays(-days)).ToList();
        if (series.Count < 2 || series[^1].At - series[0].At < TimeSpan.FromHours(20)) return null;
        var spent = SpentPerDay(series, key).Values.Sum();
        return spent / Math.Max(1, (series[^1].At - series[0].At).TotalDays);
    }

    public static string Day(DateOnly d) => d.ToString("ddd dd/MM", CultureInfo.GetCultureInfo("pt-BR"));
}
