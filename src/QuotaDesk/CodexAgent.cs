using System.Buffers;
using System.Text;
using System.Text.Json;

namespace AIUsageMonitor;

/// <summary>
/// Codex: quota via app-server, activity from the local session logs and the Mac's live T3 sessions.
/// Only the event type markers near the end of the changed file are inspected; message content is not kept.
/// </summary>
internal sealed class CodexAgent : IAgentSource
{
    private static readonly TimeSpan PollVisible = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan PollHidden = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan MinRefreshGap = TimeSpan.FromSeconds(45);
    private static readonly TimeSpan WorkingSilence = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan WaitingTimeout = TimeSpan.FromMinutes(15);
    private const string Approval = "aguardando sua aprovação";

    private readonly FileSystemWatcher? _watcher;
    private readonly System.Threading.Timer _pollTimer;
    private readonly System.Threading.Timer _debounce;
    private readonly object _gate = new();
    private readonly HashSet<string> _dirtyFiles = [];
    private readonly Dictionary<string, (ActivityState State, DateTimeOffset At, string Detail)> _files = [];
    private ProviderSnapshot _quota = ProviderSnapshot.Unavailable("Codex", "Consultando...", "codex app-server");
    private ProviderSnapshot? _server;   // the last answer of the app server that brought limits
    private DateTimeOffset _lastRefresh = DateTimeOffset.MinValue;
    private int _refreshing;
    private bool _visible;
    public event Action? Changed;
    public string Id => "codex";

    public static string SessionsDirectory => Path.Combine(HostSystem.CodexHome, "sessions");

    public CodexAgent()
    {
        _debounce = new System.Threading.Timer(_ => ProcessDirty());
        _pollTimer = new System.Threading.Timer(async _ => await RefreshQuotaAsync(false), null, PollHidden, PollHidden);
        if (Directory.Exists(SessionsDirectory))
        {
            _watcher = new FileSystemWatcher(SessionsDirectory, "*.jsonl")
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size,
                InternalBufferSize = 16384,
                EnableRaisingEvents = true
            };
            _watcher.Changed += (_, e) => MarkDirty(e.FullPath);
            _watcher.Created += (_, e) => MarkDirty(e.FullPath);
            // Pick up a session that was already running when the monitor started. off the screen's thread;
            // the folder holds every conversation ever had, and walking it all held the opening of the panel. All of
            // it is still walked (a resumed conversation writes to its old file, in an old folder).
            _ = Task.Run(() => MarkRecent(TimeSpan.FromDays(3)));
        }
    }

    private void MarkRecent(TimeSpan within)
    {
        try
        {
            // Windows may not refresh the modified time while Codex keeps the log open, so look at a
            // few recent files and take the time from the events themselves.
            foreach (var file in new DirectoryInfo(SessionsDirectory).EnumerateFiles("*.jsonl", SearchOption.AllDirectories)
                         .Where(f => DateTime.UtcNow - f.LastWriteTimeUtc < within)
                         .OrderByDescending(f => f.LastWriteTimeUtc).Take(12))
                MarkDirty(file.FullName);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ObjectDisposedException) { }
    }

    /// <summary>The session logs read before this returns, whatever their age (the Probe, on files that do not age).</summary>
    internal void ReadLogsNow(DateTimeOffset now)
    {
        if (!Directory.Exists(SessionsDirectory)) return;
        MarkRecent(TimeSpan.MaxValue);
        ProcessDirty(now);
    }

    public void SetForeground(bool visible)
    {
        _visible = visible;
        var period = visible ? PollVisible : PollHidden;
        _pollTimer.Change(period, period);
    }

    private void MarkDirty(string path)
    {
        lock (_gate) _dirtyFiles.Add(path);
        _debounce.Change(700, Timeout.Infinite);
    }

    private void ProcessDirty(DateTimeOffset? at = null)
    {
        string[] files;
        lock (_gate) { files = [.. _dirtyFiles]; _dirtyFiles.Clear(); }
        var completed = false;
        (List<LimitWindow> Windows, DateTimeOffset At, string? Plan)? newest = null;
        foreach (var file in files)
        {
            var result = InspectTail(file, out var limits, at);
            if (limits is { } found && (newest is null || found.At > newest.Value.At)) newest = found;
            if (result is null) continue;
            lock (_gate)
            {
                var had = _files.TryGetValue(file, out var previous);
                _files[file] = result.Value;
                if (result.Value.State == ActivityState.Waiting && (!had || previous.State == ActivityState.Working)) completed = true;
            }
        }
        // Codex writes its own rate limits into the session log on every turn. A reading newer than the
        // card's (or one that replaces a failed app-server read) updates the quota for free, even under a heavy render.
        if (newest is { } log)
            lock (_gate) _quota = FromLog(_quota, log, at ?? DateTimeOffset.Now);
        Changed?.Invoke();
        // A finished task is the moment usage changes: refresh quota (rate limited).
        if (completed) _ = RefreshQuotaAsync(false);
    }

    /// <summary>
    /// The quota after a log reading. only a reading newer than the card's replaces it (the tail of a
    /// resumed conversation can be from yesterday), an old one is shown as out of date, and the plan comes from the log.
    /// </summary>
    internal static ProviderSnapshot FromLog(ProviderSnapshot current, (List<LimitWindow> Windows, DateTimeOffset At, string? Plan) log, DateTimeOffset now)
    {
        if (log.Windows.Count == 0 || (current.Windows.Count > 0 && current.UpdatedAt is { } last && log.At <= last)) return current;
        return new ProviderSnapshot("Codex", log.Windows, log.At, null, LogSource, Stale: now - log.At > TimeSpan.FromMinutes(10),
            Note: log.Windows.Any(w => w.Kind == WindowKind.FiveHour) ? null : "O Codex não informa janela de 5 horas para esta conta.")
            { Resets = current.Resets, Plan = log.Plan ?? current.Plan };
    }

    internal const string LogSource = "log local do Codex";

    /// <summary>
    /// The session log already says what the app server would. Starting `codex app-server` (a process of
    /// its own, ended two seconds later) at the end of every task is skipped while all of this holds: the card shows a
    /// log reading under a minute old, with no window past its renewal; the app server answered less than 5 minutes
    /// ago with the same plan and the same windows (an account with limits per model always asks, the log does not
    /// bring them); and no percentage went down since.
    /// A reading the user asks for always goes to the app server.
    /// </summary>
    internal static bool LogCovers(ProviderSnapshot quota, ProviderSnapshot? server, DateTimeOffset now) =>
        quota.Source == LogSource && !quota.Stale && quota.Error is null && quota.Windows.Count > 0 &&
        quota.UpdatedAt is { } read && now - read < TimeSpan.FromSeconds(60) && read - now < TimeSpan.FromSeconds(60) &&
        quota.Windows.All(w => w.ResetsAt is not { } renews || renews > now) &&
        server is { UpdatedAt: { } asked } && now - asked < TimeSpan.FromMinutes(5) && asked - now < TimeSpan.FromMinutes(1) &&
        server.Plan == quota.Plan && server.Windows.Count == quota.Windows.Count &&
        server.Windows.All(s => quota.Windows.Any(l => l.Label == s.Label && l.Kind == s.Kind && l.UsedPercent >= s.UsedPercent));

    /// <summary>The last "rate_limits" object in a session log tail (with its plan, when written) and the time of its line.</summary>
    internal static (List<LimitWindow> Windows, DateTimeOffset At, string? Plan)? LogLimits(string text) => LogLimits(Encoding.UTF8.GetBytes(text));

    // the tail is searched as the bytes it is read as. Turning up to 96 KB into text on every write of the
    // log (and a new array each time) made megabytes of garbage a minute while Codex worked. Every marker is plain
    // ASCII, which UTF-8 never uses inside another character, so the positions found are the same.
    internal static (List<LimitWindow> Windows, DateTimeOffset At, string? Plan)? LogLimits(ReadOnlyMemory<byte> tail, DateTimeOffset? now = null)
    {
        var text = tail.Span;
        var key = "\"rate_limits\":"u8;
        var at = text.LastIndexOf("\"rate_limits\":{"u8);
        if (at < 0) return null;
        var start = at + key.Length;
        // The object ends where its braces balance (no strings with braces inside this object).
        var depth = 0;
        var end = -1;
        for (var i = start; i < text.Length; i++)
        {
            if (text[i] == (byte)'{') depth++;
            else if (text[i] == (byte)'}' && --depth == 0) { end = i; break; }
        }
        if (end < 0) return null;
        var lineStart = text[..at].LastIndexOf((byte)'\n') + 1;
        if (LastEventTime(text[lineStart..at]) is not { } when) return null;
        try
        {
            using var json = JsonDocument.Parse(tail.Slice(start, end - start + 1));
            return (CodexClient.ParseLogLimits(json.RootElement, now), when, CodexClient.ParseLogPlan(json.RootElement));
        }
        catch (JsonException) { return null; }
    }

    private static (ActivityState State, DateTimeOffset At, string Detail)? InspectTail(string path, out (List<LimitWindow> Windows, DateTimeOffset At, string? Plan)? limits, DateTimeOffset? now = null)
    {
        limits = null;
        byte[]? buffer = null;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 1);
            var length = stream.Length;
            var take = (int)Math.Min(length, 96 * 1024);
            stream.Seek(length - take, SeekOrigin.Begin);
            buffer = ArrayPool<byte>.Shared.Rent(take);
            stream.ReadExactly(buffer, 0, take);
            limits = LogLimits(buffer.AsMemory(0, take), now);
            var text = buffer.AsSpan(0, take);
            var lastWrite = LastEventTime(text) ?? new DateTimeOffset(File.GetLastWriteTimeUtc(path), TimeSpan.Zero);
            var started = text.LastIndexOf("\"type\":\"task_started\""u8);
            var complete = text.LastIndexOf("\"type\":\"task_complete\""u8);
            var aborted = text.LastIndexOf("\"type\":\"turn_aborted\""u8);
            var approval = Math.Max(text.LastIndexOf("_approval_request\""u8), text.LastIndexOf("\"type\":\"request_user_input\""u8));
            var end = Math.Max(complete, aborted);
            if (approval > started && approval > end) return (ActivityState.Waiting, lastWrite, Approval);
            if (started > end) return (ActivityState.Working, lastWrite, "executando tarefa");
            if (end >= 0) return (ActivityState.Waiting, lastWrite, complete > aborted ? "tarefa concluída · aguardando você" : "tarefa interrompida");
            // Tail without markers (very long turn): recent writes still mean work in progress.
            return (ActivityState.Working, lastWrite, "executando tarefa");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
        finally { if (buffer is not null) ArrayPool<byte>.Shared.Return(buffer); }
    }

    private static DateTimeOffset? LastEventTime(ReadOnlySpan<byte> text)
    {
        var key = "\"timestamp\":\""u8;
        var at = text.LastIndexOf(key);
        if (at < 0) return null;
        var value = text[(at + key.Length)..];
        var length = value.IndexOf((byte)'"');
        if (length is <= 0 or >= 40) return null;
        Span<char> chars = stackalloc char[40];
        var written = Encoding.UTF8.GetChars(value[..length], chars);
        return DateTimeOffset.TryParse(chars[..written],
            System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var parsed)
            ? parsed : null;
    }

    public AgentStatus GetStatus(DateTimeOffset now)
    {
        (ActivityState State, DateTimeOffset At, string Detail)? best = null;
        var bestPriority = -1;
        lock (_gate)
        {
            foreach (var key in _files.Keys.ToList())
            {
                var entry = _files[key];
                if (entry.State == ActivityState.Working && now - entry.At > WorkingSilence)
                    entry = (ActivityState.Idle, entry.At, "sem atividade recente");
                else if (entry.State == ActivityState.Waiting && now - entry.At > WaitingTimeout)
                    entry = (ActivityState.Idle, entry.At, "sessão parada");
                if (entry.State == ActivityState.Idle && now - entry.At > TimeSpan.FromHours(2)) { _files.Remove(key); continue; }
                var priority = entry.Detail == Approval ? int.MaxValue : (int)entry.State;
                if (best is null || priority > bestPriority || (priority == bestPriority && entry.At > best.Value.At))
                    (best, bestPriority) = (entry, priority);
            }
        }
        var state = best?.State ?? ActivityState.Idle;
        var detail = best?.Detail ?? "nenhuma tarefa recente";
        var source = _watcher is null ? "pasta de sessões do Codex não encontrada"
            : best is null ? "inferido do log local de sessões" : $"inferido do log local · {LimitParsing.Ago(now - best.Value.At)}";
        // The same quota is spent by Codex and by the Work space (only plain chat does not count).
        var local = new AgentStatus(Id, "Codex e Work", state, true, detail, source, _quota)
            { Phase = detail == Approval ? "needs_user" : null, ActivityAt = best?.At };
#if WITH_CENTRAL
        return WithMac(local, MacMirror.T3Activity);
#else
        return local;
#endif
    }

#if WITH_CENTRAL
    // A completed local turn can stay "waiting" for 15 minutes. Only an actual request for the
    // user (on either machine) takes priority over ongoing work. Quotas and their alerts stay local.
    internal static AgentStatus WithMac(AgentStatus local, IReadOnlyList<MacMirror.ActiveThread> activity)
    {
        if (local.Phase is "needs_user" or "error" || activity.Count == 0) return local;
        MacMirror.ActiveThread? selected = null;
        foreach (var item in activity)
        {
            if (item.Provider != "codex") continue;
            if (item.State == "waiting") { selected = item; break; }
            selected ??= item;
        }
        if (selected is null || (selected.State == "working" && local.State == ActivityState.Working)) return local;
        var waiting = selected.State == "waiting";
        return local with
        {
            State = waiting ? ActivityState.Waiting : ActivityState.Working,
            Phase = waiting ? "needs_user" : null,
            StateDetail = waiting ? "aguardando você no T3 do Mac" : "executando tarefa no T3 do Mac",
            StateSource = "T3 Code · Mac",
            StateEstimated = false,
            ActivityAt = DateTimeOffset.FromUnixTimeMilliseconds(selected.Started)
        };
    }
#endif

    public async Task RefreshQuotaAsync(bool force)
    {
        if (HostSystem.FilesOnly) return;   // the Probe on sample data: the session log is all there is to read
        if (!force && DateTimeOffset.Now - _lastRefresh < MinRefreshGap) return;
        if (!force)
        {
            bool covered;
            lock (_gate) covered = LogCovers(_quota, _server, DateTimeOffset.Now);
            if (covered) return;
        }
        if (Interlocked.Exchange(ref _refreshing, 1) == 1) return;
        try
        {
            _lastRefresh = DateTimeOffset.Now;
            var result = await CodexClient.ReadAsync(CancellationToken.None);
            lock (_gate)
            {
                // Keep the last good reading on a transient failure. It only counts as out of date once it is more than
                // 10 minutes old: the session log may have just refreshed it.
                if (result.Windows.Count == 0 && _quota.Windows.Count > 0)
                    _quota = _quota with
                    {
                        Stale = _quota.UpdatedAt is not { } at || DateTimeOffset.Now - at > TimeSpan.FromMinutes(10),
                        Note = $"{result.Error} Mostrando a última leitura."
                    };
                else _quota = result;
                if (result.Windows.Count > 0) _server = result;
            }
            // A failed read is retried in a minute instead of waiting the whole polling period.
            if (result.Windows.Count == 0)
            {
                var period = _visible ? PollVisible : PollHidden;
                try { _pollTimer.Change(TimeSpan.FromMinutes(1), period); } catch (ObjectDisposedException) { }
            }
            Changed?.Invoke();
        }
        // Called from a thread-pool timer: anything that escapes here would end the whole app.
        catch (Exception ex) when (ex is not OutOfMemoryException) { ErrorLog.Write("Codex: leitura da cota", ex); }
        finally { Interlocked.Exchange(ref _refreshing, 0); }
    }

    public void Dispose()
    {
        _watcher?.Dispose();
        _pollTimer.Dispose();
        _debounce.Dispose();
    }
}
