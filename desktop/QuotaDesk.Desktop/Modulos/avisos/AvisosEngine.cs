using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using AIUsageMonitor;

namespace QuotaDesk.Desktop.Modulos.Avisos;

internal enum NoticeKind
{
    Renewal,
    PlanChange,
    General
}

/// <summary>One notification ready for native delivery or the lightweight fallback toast.</summary>
internal sealed record NoticeMessage(string Title, string Text, NoticeKind Kind = NoticeKind.General, string? ToolId = null);

/// <summary>
/// Persists recently announced renewals and plan changes so reopening the app never repeats the same notification.
/// Writes only when explicitly allowed (never in sample mode, previews or read-only runs against real user data).
/// </summary>
internal sealed class NoticeMemory
{
    internal sealed class RenewalRecord
    {
        public long? ExactAtUnix { get; set; }
        public long NotifiedAtUnix { get; set; }
    }

    internal sealed class PlanRecord
    {
        public string Text { get; set; } = "";
        public long NotifiedAtUnix { get; set; }
        /// <summary>The announced quota structure, and the reading that showed it (structure changes only).</summary>
        public string? Shape { get; set; }
        public long ReadingMs { get; set; }
        public string? Pending { get; set; }
        public long PendingReadingMs { get; set; }
        /// <summary>Two newer readings showed another structure: the same text afterwards is a new change.</summary>
        public bool Moved { get; set; }
    }

    internal sealed class Store
    {
        public Dictionary<string, RenewalRecord> Renewals { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, PlanRecord> Plans { get; set; } = new(StringComparer.Ordinal);
    }

    private const long RenewalCooldownSeconds = 3600;
    private const long ExactMatchToleranceSeconds = 60;
    private const long PlanRepeatWindowSeconds = 7 * 86400;
    private const long RetentionSeconds = 30 * 86400;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private readonly object _gate = new();
    private readonly string? _path;
    private readonly bool _allowWrite;
    private readonly Store _store;
    private bool _dirty;

    public NoticeMemory(string? path, bool allowWrite)
    {
        _path = path;
        _allowWrite = allowWrite;
        _store = path is { Length: > 0 } ? Load(path) : new Store();
    }

    public static string DefaultPath => Path.Combine(HostSystem.DataDirectory, "avisos-estado.json");

    public bool ShouldNotifyRenewal(RenewalWatcher.Renewal renewal, DateTimeOffset now)
    {
        var key = RenewalKey(renewal);
        var nowUnix = now.ToUnixTimeSeconds();
        lock (_gate)
        {
            if (!_store.Renewals.TryGetValue(key, out var prev)) return true;
            if (renewal.AtExactTime && renewal.At is { } at && prev.ExactAtUnix is { } prevExact &&
                Math.Abs(at.ToUnixTimeSeconds() - prevExact) <= ExactMatchToleranceSeconds)
                return false;
            return Math.Abs(nowUnix - prev.NotifiedAtUnix) >= RenewalCooldownSeconds;
        }
    }

    public void RecordRenewal(RenewalWatcher.Renewal renewal, DateTimeOffset now)
    {
        var key = RenewalKey(renewal);
        var nowUnix = now.ToUnixTimeSeconds();
        lock (_gate)
        {
            _store.Renewals[key] = new RenewalRecord
            {
                ExactAtUnix = renewal.AtExactTime ? renewal.At?.ToUnixTimeSeconds() : null,
                NotifiedAtUnix = nowUnix
            };
            PruneLocked(nowUnix);
            _dirty = true;
        }
    }

    /// <summary>
    /// Follows the readings after each announced structure. <see cref="PlanWatcher"/> announces every change it sees, but
    /// a return it only took as a starting point (its file was lost) is seen here alone. Readings not newer than the
    /// announced one (a cached one on reopening) say nothing, and one odd reading is not a change.
    /// </summary>
    public void ObservePlans(IEnumerable<(string Key, string Name, ProviderSnapshot Snapshot)> accounts, DateTimeOffset now)
    {
        lock (_gate)
            foreach (var (key, _, snapshot) in accounts)
            {
                if (!_store.Plans.TryGetValue($"{key}:{StructureKind}", out var rec) || rec.Moved || rec.Shape is null) continue;
                if (!Says(snapshot, now) || Reading(snapshot) <= rec.ReadingMs) continue;
                var (shape, reading) = (PlanWatcher.ShapeOf(snapshot, rec.Shape), Reading(snapshot));
                if (SameShape(shape, rec.Shape))
                {
                    if (rec.Pending is null) continue;
                    rec.Pending = null;
                }
                else if (rec.Pending != shape) (rec.Pending, rec.PendingReadingMs) = (shape, reading);
                else if (reading > rec.PendingReadingMs) rec.Moved = true;
                else continue;
                _dirty = true;
            }
    }

    private const string StructureKind = "estrutura";

    /// <summary>The same readings PlanWatcher trusts.</summary>
    private static bool Says(ProviderSnapshot s, DateTimeOffset now) =>
        s.UpdatedAt is { } at && !s.Stale && s.Error is null && (s.Windows.Count > 0 || s.Credits is not null) &&
        !(now - at > PlanWatcher.SilenceAfter && s.Windows.Any(w => w.Waiting));

    private static long Reading(ProviderSnapshot s) => s.UpdatedAt!.Value.ToUnixTimeMilliseconds();

    /// <summary>A reading that does not bring the plan name does not say it changed.</summary>
    private static bool SameShape(string a, string b)
    {
        static string[] Parts(string shape, bool plan) =>
            shape.Split('|').Where(p => plan || !p.StartsWith("plano=", StringComparison.Ordinal)).ToArray();
        var named = a.Contains("plano=", StringComparison.Ordinal) && b.Contains("plano=", StringComparison.Ordinal);
        return Parts(a, named).SequenceEqual(Parts(b, named), StringComparer.Ordinal);
    }

    public bool ShouldNotifyPlan(PlanWatcher.Change change, DateTimeOffset now)
    {
        var key = PlanKey(change);
        var nowUnix = now.ToUnixTimeSeconds();
        lock (_gate)
        {
            if (!_store.Plans.TryGetValue(key, out var prev)) return true;
            if (prev.Moved) return true;
            return !(string.Equals(prev.Text, change.Text, StringComparison.Ordinal) &&
                     Math.Abs(nowUnix - prev.NotifiedAtUnix) < PlanRepeatWindowSeconds);
        }
    }

    public void RecordPlan(PlanWatcher.Change change, DateTimeOffset now, ProviderSnapshot? snapshot)
    {
        var structure = change.Kind == StructureKind && snapshot?.UpdatedAt is not null ? snapshot : null;
        var key = PlanKey(change);
        var nowUnix = now.ToUnixTimeSeconds();
        lock (_gate)
        {
            _store.Plans[key] = new PlanRecord
            {
                Text = change.Text,
                NotifiedAtUnix = nowUnix,
                Shape = structure is null ? null : PlanWatcher.ShapeOf(structure),
                ReadingMs = structure is null ? 0 : Reading(structure)
            };
            PruneLocked(nowUnix);
            _dirty = true;
        }
    }

    public void Save()
    {
        if (!_allowWrite || string.IsNullOrWhiteSpace(_path)) return;
        string json;
        lock (_gate)
        {
            if (!_dirty) return;
            json = JsonSerializer.Serialize(_store, JsonOptions);
            _dirty = false;
        }
        try
        {
            if (Path.GetDirectoryName(_path) is { Length: > 0 } dir) Directory.CreateDirectory(dir);
            var temp = _path + "." + Environment.ProcessId + ".tmp";
            File.WriteAllText(temp, json, new UTF8Encoding(false));
            File.Move(temp, _path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            lock (_gate) _dirty = true;
        }
    }

    private void PruneLocked(long nowUnix)
    {
        foreach (var key in _store.Renewals.Where(p => nowUnix - p.Value.NotifiedAtUnix > RetentionSeconds).Select(p => p.Key).ToArray())
            _store.Renewals.Remove(key);
        foreach (var key in _store.Plans.Where(p => nowUnix - p.Value.NotifiedAtUnix > RetentionSeconds).Select(p => p.Key).ToArray())
            _store.Plans.Remove(key);
    }

    private static string RenewalKey(RenewalWatcher.Renewal renewal) => $"{renewal.AgentId}:{renewal.Kind}";
    private static string PlanKey(PlanWatcher.Change change) => $"{change.Key}:{change.Kind}";

    private static Store Load(string path)
    {
        try
        {
            if (!File.Exists(path)) return new Store();
            var parsed = JsonSerializer.Deserialize<Store>(File.ReadAllText(path));
            if (parsed is null) return new Store();
            parsed.Renewals ??= new Dictionary<string, RenewalRecord>(StringComparer.Ordinal);
            parsed.Plans ??= new Dictionary<string, PlanRecord>(StringComparer.Ordinal);
            return parsed;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return new Store();
        }
    }
}

/// <summary>
/// Evaluates quota models with the core's <see cref="PlanWatcher"/> and <see cref="RenewalWatcher"/>, respecting user
/// flags in <see cref="AppSettings"/> and deduplicating across restarts through <see cref="NoticeMemory"/>.
/// </summary>
internal sealed class AvisosEngine
{
    private readonly object _gate = new();
    private readonly PlanWatcher _plans;
    private readonly RenewalWatcher _renewals;
    private readonly NoticeMemory _memory;
    private readonly Action<NoticeMessage> _emit;
    private readonly Action? _requestRefresh;

    public AvisosEngine(PlanWatcher plans, RenewalWatcher renewals, NoticeMemory memory,
        Action<NoticeMessage> emit, Action? requestRefresh = null)
    {
        _plans = plans;
        _renewals = renewals;
        _memory = memory;
        _emit = emit;
        _requestRefresh = requestRefresh;
    }

    public void Process(IReadOnlyList<AgentStatus> agents, DateTimeOffset now, AppSettings settings)
    {
        var toEmit = new List<NoticeMessage>();
        var needRefresh = false;

        lock (_gate)
        {
            // Keep both watchers updated even when notifications are muted, matching MonitorContext in the Windows app.
            var accounts = PlanWatcher.Accounts(agents).ToList();
            _memory.ObservePlans(accounts, now);
            var changes = _plans.Check(agents, now);
            if (changes.Count > 0)
            {
                needRefresh = true;
                var freshChanges = changes.Where(c => _memory.ShouldNotifyPlan(c, now)).ToList();
                if (freshChanges.Count > 0)
                {
                    foreach (var change in freshChanges)
                        _memory.RecordPlan(change, now, accounts.FirstOrDefault(a => a.Key == change.Key).Snapshot);
                    if (settings.NotifyPlanChanges)
                    {
                        var (title, text) = PlanWatcher.Summarize(freshChanges);
                        toEmit.Add(new NoticeMessage(title, text, NoticeKind.PlanChange, SingleToolId(freshChanges.Select(c => c.Key))));
                    }
                }
            }

            var renewals = _renewals.Check(agents, now);
            if (renewals.Count > 0)
            {
                if (renewals.Any(r => r.AtExactTime)) needRefresh = true;
                var freshRenewals = renewals.Where(r => _memory.ShouldNotifyRenewal(r, now)).ToList();
                if (freshRenewals.Count > 0)
                {
                    foreach (var renewal in freshRenewals) _memory.RecordRenewal(renewal, now);
                    if (settings.NotifyRenewals)
                    {
                        var (title, text) = RenewalWatcher.Describe(freshRenewals);
                        toEmit.Add(new NoticeMessage(title, text, NoticeKind.Renewal, SingleToolId(freshRenewals.Select(r => r.AgentId))));
                    }
                }
            }

            _memory.Save();
        }

        if (needRefresh) _requestRefresh?.Invoke();
        foreach (var message in toEmit) _emit(message);
    }

    public void Flush()
    {
        lock (_gate)
        {
            _plans.Flush();
            _memory.Save();
        }
    }

    internal static string? SingleToolId(IEnumerable<string> keys)
    {
        string? single = null;
        foreach (var key in keys)
        {
            var id = NormalizeToolId(key);
            if (id is null) return null;
            if (single is null) single = id;
            else if (!string.Equals(single, id, StringComparison.Ordinal)) return null;
        }
        return single;
    }

    internal static string? InferToolId(string title)
    {
        if (string.IsNullOrWhiteSpace(title)) return null;
        if (title.Contains("Codex", StringComparison.OrdinalIgnoreCase)) return "codex";
        if (title.Contains("Claude", StringComparison.OrdinalIgnoreCase)) return "claude";
        if (title.Contains("Antigravity", StringComparison.OrdinalIgnoreCase)) return "antigravity";
        return null;
    }

    private static string? NormalizeToolId(string key) => key switch
    {
        "codex" => "codex",
        "claude" => "claude",
        "antigravity" => "antigravity",
        _ => null
    };
}
