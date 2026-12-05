using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AIUsageMonitor;

/// <summary>
/// Local HTTP receiver for Claude Code hooks (127.0.0.1 only). Hook bodies are parsed in memory for
/// session_id, tool_name and notification_type and then discarded; prompts and outputs are never stored.
/// </summary>
internal sealed partial class ClaudeIntegration : IAgentSource
{
    public const int Port = 32871;
    /// <summary>Where QuotaDesk keeps its own files; which folder that is on each system is answered by <see cref="HostSystem"/>.</summary>
    public static string DataDirectory => HostSystem.DataDirectory;

    // A running tool (build, long command) can stay silent for minutes; between tools the transcript keeps moving.
    // A turn interrupted with Esc sends no Stop, so without these the character kept "working" for 10 minutes.
    private static readonly TimeSpan WorkingTimeout = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan QuietTimeout = TimeSpan.FromMinutes(3);
    private static readonly TimeSpan WaitingTimeout = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan SessionForget = TimeSpan.FromHours(2);

    /// <summary>Transcript is the session's own .jsonl path from the hook body; only its write time is read.</summary>
    private sealed record SessionState(ActivityState State, DateTimeOffset At, string Detail, string? Transcript = null, bool ToolRunning = false,
        string? Phase = null, string? Tool = null);

    /// <summary>Latest sign of life: the last hook or the last write to the session transcript.</summary>
    private static DateTimeOffset LastActivity(SessionState s)
    {
        if (s.Transcript is null) return s.At;
        try
        {
            var written = File.GetLastWriteTimeUtc(s.Transcript);
            return written.Year > 2000 && written > s.At.UtcDateTime ? new DateTimeOffset(written) : s.At;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return s.At; }
    }

    private readonly ConcurrentDictionary<string, SessionState> _sessions = new();
    private readonly ConcurrentDictionary<string, (int Count, DateTimeOffset Last)> _eventCounts = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly TcpListener _listener = new(IPAddress.Loopback, Port);
    private readonly FileSystemWatcher? _cacheWatcher;
    private FileSystemWatcher? _desktopWatcher;
    private FileSystemWatcher? _t3Watcher;
    public event Action? Changed;
    public string Id => "claude";
    public Func<object?>? ProviderDiagnostics { get; set; }
    public Func<DateTimeOffset, object?>? BridgePayload { get; set; }
    public Func<JsonElement, bool>? BridgeAction { get; set; }
    public string ListenerError { get; private set; } = "";

    public ClaudeIntegration()
    {
        Directory.CreateDirectory(DataDirectory);
        _cacheWatcher = Watch(DataDirectory, Path.GetFileName(ClaudeQuota.StatusLineCachePath));
        var desktopDir = Path.GetDirectoryName(ClaudeQuota.DesktopHistoryPath)!;
        if (Directory.Exists(desktopDir)) _desktopWatcher = Watch(desktopDir, Path.GetFileName(ClaudeQuota.DesktopHistoryPath));
        try
        {
            _listener.Start();
            _ = Task.Run(AcceptLoopAsync);
        }
        catch (SocketException)
        {
            ListenerError = $"Porta local {Port} ocupada: hooks do Claude indisponíveis.";
        }
    }

    private readonly object _t3WatchGate = new();

    private FileSystemWatcher Watch(string directory, string file, Action? before = null)
    {
        var watcher = new FileSystemWatcher(directory, file)
        {
            NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size,
            EnableRaisingEvents = true
        };
        watcher.Changed += (_, _) => { before?.Invoke(); Changed?.Invoke(); };
        watcher.Created += (_, _) => { before?.Invoke(); Changed?.Invoke(); };
        watcher.Renamed += (_, _) => { before?.Invoke(); Changed?.Invoke(); };
        return watcher;
    }

    public Task RefreshQuotaAsync(bool force)
    {
        if (force) ClaudeQuota.InvalidateCache();
        Changed?.Invoke();
        return Task.CompletedTask;
    }

    private DateTimeOffset _lastTranscriptScan;
    private DateTimeOffset? _recentTranscriptWrite;
    private bool _wasTranscriptWorking;
    private FileSystemWatcher? _transcriptWatcher;
    private int _transcriptsTouched = 1, _transcriptWatchBroken;
    private static readonly TimeSpan TranscriptLively = TimeSpan.FromSeconds(60), TranscriptQuietScan = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Detects Claude Code sessions running without HTTP hooks (e.g. `claude -p` from Central or a terminal where hooks
    /// were not triggered) by checking the most recent write time under ~/.claude/projects at most once every 4 seconds.
    /// with no session writing, the folders are walked every 30 seconds instead. A watcher on the folder says
    /// when a session file was touched, and while the last write is under a minute old the 4-second pace stays, so a
    /// session that starts or stops is noticed as fast as before. The walk is still what answers; the watcher only
    /// tells when it is worth walking, and without it (folder on a share, limit of the system) nothing changes.
    /// </summary>
    private DateTimeOffset? RecentTranscriptWrite(DateTimeOffset now)
    {
        var since = now - _lastTranscriptScan;
        if (since < TimeSpan.FromSeconds(4)) return _recentTranscriptWrite;
        if (since < TranscriptQuietScan && _transcriptWatcher is not null && Volatile.Read(ref _transcriptsTouched) == 0 && Volatile.Read(ref _transcriptWatchBroken) == 0 &&
            (_recentTranscriptWrite is not { } last || now - last > TranscriptLively)) return _recentTranscriptWrite;
        _lastTranscriptScan = now;
        try
        {
            var projects = Path.Combine(HostSystem.ClaudeHome, "projects");
            if (!Directory.Exists(projects)) { _recentTranscriptWrite = null; return null; }
            WatchTranscripts(projects);
            // Cleared before the walk: what is written during it asks for the next one.
            Interlocked.Exchange(ref _transcriptsTouched, 0);
            DateTime latestUtc = DateTime.MinValue;
            foreach (var dir in Directory.EnumerateDirectories(projects))
            {
                var dirWrite = Directory.GetLastWriteTimeUtc(dir);
                if (DateTime.UtcNow - dirWrite > TimeSpan.FromHours(6)) continue;
                foreach (var file in Directory.EnumerateFiles(dir, "*.jsonl"))
                {
                    var wt = File.GetLastWriteTimeUtc(file);
                    if (wt > latestUtc) latestUtc = wt;
                }
            }
            _recentTranscriptWrite = latestUtc.Year > 2020 ? new DateTimeOffset(latestUtc, TimeSpan.Zero) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _recentTranscriptWrite = null; }
        var isWorking = _recentTranscriptWrite is { } at && now - at <= TimeSpan.FromSeconds(14);
        if (_wasTranscriptWorking && !isWorking) ClaudeQuota.InvalidateCache();
        _wasTranscriptWorking = isWorking;
        return _recentTranscriptWrite;
    }

    private void WatchTranscripts(string projects)
    {
        lock (_t3WatchGate)
        {
            if (Interlocked.Exchange(ref _transcriptWatchBroken, 0) == 1) { _transcriptWatcher?.Dispose(); _transcriptWatcher = null; }
            if (_transcriptWatcher is not null || _stop.IsCancellationRequested) return;
            FileSystemWatcher? watcher = null;
            try
            {
                watcher = new FileSystemWatcher(projects, "*.jsonl")
                {
                    IncludeSubdirectories = true,
                    NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size
                };
                void Touched(object? sender, EventArgs e) => Volatile.Write(ref _transcriptsTouched, 1);
                watcher.Changed += Touched; watcher.Created += Touched; watcher.Renamed += Touched; watcher.Deleted += Touched;
                // Too many events at once or the folder gone: walk now and start a new watcher on the next look.
                watcher.Error += (_, _) => { Volatile.Write(ref _transcriptsTouched, 1); Volatile.Write(ref _transcriptWatchBroken, 1); };
                watcher.EnableRaisingEvents = true;
                _transcriptWatcher = watcher;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or PlatformNotSupportedException)
            {
                watcher?.Dispose();   // no watcher: every look walks, as it always did
            }
        }
    }

    public AgentStatus GetStatus(DateTimeOffset now)
    {
        var directory = Path.GetDirectoryName(ClaudeQuota.DesktopHistoryPath)!;
        if (Directory.Exists(directory) && _desktopWatcher?.Path != directory)
        {
            _desktopWatcher?.Dispose();
            _desktopWatcher = Watch(directory, "plan-usage-history.json");
        }
        var t3 = Path.GetDirectoryName(T3Usage.ClaudePath)!;
        lock (_t3WatchGate)
            if (_t3Watcher is null && !_stop.IsCancellationRequested && Directory.Exists(t3))
                _t3Watcher = Watch(t3, Path.GetFileName(T3Usage.ClaudePath), ClaudeQuota.InvalidateCache);
        var quota = ClaudeQuota.Read(now);
        var (state, detail, session) = AggregateSession(now);
        var source = ListenerError.Length > 0 ? ListenerError
            : _eventCounts.IsEmpty ? "hooks do Claude Code · nenhum evento recebido ainda"
            : $"hooks do Claude Code · último evento {LimitParsing.Ago(now - _eventCounts.Values.Max(x => x.Last))}";
        // Chat and Cowork do not run Claude Code hooks and leave no real-time local signal. The desktop usage samples
        // (~every 15 min) only say usage rose at some point in the last interval, so they are shown as information,
        // never as the live state.
        if (ClaudeQuota.LastUsageRise is { } rise)
            source += $" · último uso da cota detectado às {rise.LocalDateTime:HH:mm} (chat, Cowork ou Code)";
        var phase = session?.Phase;
        if (UsedOutside(state, ClaudeQuota.LastUsageRise, RecentTranscriptWrite(now), now))
        {
            // the plan's usage rose with no Claude Code working on this computer — the Chrome extension,
            // claude.ai or the app's chat. Shown on the card instead of "Ocioso" (the quota bars already count it).
            phase = OutsidePhase;
            detail = "Uso fora daqui: a cota subiu sem o Claude Code trabalhar neste PC (extensão do navegador, site ou chat do app)";
        }
        return new AgentStatus(Id, "Claude Code", state, false, detail, source, quota)
            { Phase = phase, Tool = session?.Tool, ActivityAt = session is null ? null : LastActivity(session) };
    }

    /// <summary>Card phase: the plan was used elsewhere (browser extension, claude.ai, the app's chat).</summary>
    public const string OutsidePhase = "outside";

    /// <summary>
    /// The plan's usage rose in the last sample (~15 min apart, from the Claude app) while no Claude Code on this
    /// computer wrote anything during that interval, and nothing is working here now.
    /// </summary>
    internal static bool UsedOutside(ActivityState state, DateTimeOffset? rise, DateTimeOffset? localWrite, DateTimeOffset now) =>
        state is ActivityState.Idle or ActivityState.Unknown && rise is { } r && now - r <= TimeSpan.FromMinutes(20) &&
        (localWrite is not { } w || w < r - TimeSpan.FromMinutes(17));

    private (ActivityState, string) Aggregate(DateTimeOffset now) { var (state, detail, _) = AggregateSession(now); return (state, detail); }

    /// <summary>The aggregate state plus the session it came from (for its phase, tool and time).</summary>
    private (ActivityState, string, SessionState?) AggregateSession(DateTimeOffset now)
    {
        foreach (var pair in _sessions)
            if (now - pair.Value.At > SessionForget) _sessions.TryRemove(pair.Key, out _);
        var effective = _sessions.Values.Select(s => s.State switch
        {
            ActivityState.Working when now - LastActivity(s) > (s.ToolRunning ? WorkingTimeout : QuietTimeout) =>
                s with { State = ActivityState.Waiting, Phase = null, Tool = null, Detail = s.ToolRunning ? "sem eventos há mais de 10 min" : "sem atividade há 3 min · resposta encerrada ou interrompida" },
            ActivityState.Waiting when now - s.At > WaitingTimeout => s with { State = ActivityState.Idle, Phase = null, Detail = "sessão parada" },
            _ => s
        }).ToList();
        var working = effective.Where(s => s.State == ActivityState.Working).OrderByDescending(s => s.At).FirstOrDefault();
        if (working is not null)
            return (ActivityState.Working, effective.Count(s => s.State == ActivityState.Working) > 1
                ? $"{effective.Count(s => s.State == ActivityState.Working)} sessões ativas" : working.Detail, working);
        // A session asking for permission outranks one that simply finished.
        var waiting = effective.Where(s => s.State == ActivityState.Waiting).OrderByDescending(s => s.Phase == "needs_user").ThenByDescending(s => s.At).FirstOrDefault();
        if (waiting is not null) return (ActivityState.Waiting, waiting.Detail, waiting);
        if (RecentTranscriptWrite(now) is { } written && now - written <= TimeSpan.FromSeconds(14))
            return (ActivityState.Working, "executando no Claude Code · arquivo de sessão ativo", new SessionState(ActivityState.Working, written, "executando no Claude Code"));
        return (ActivityState.Idle, effective.Count > 0 ? "sessão aberta, sem pedido em andamento" : "nenhuma sessão ativa", effective.OrderByDescending(s => s.At).FirstOrDefault());
    }

    public sealed record HookSessionInfo(string Id, string State, string Detail, string? Phase, string? Tool, long UpdatedAt);

    public HookSessionInfo[] GetLiveHookSessions(DateTimeOffset now)
    {
        foreach (var pair in _sessions)
            if (now - pair.Value.At > SessionForget) _sessions.TryRemove(pair.Key, out _);
        return _sessions.Select(pair =>
        {
            var s = pair.Value;
            var last = LastActivity(s);
            var eff = s.State switch
            {
                ActivityState.Working when now - last > (s.ToolRunning ? WorkingTimeout : QuietTimeout) => ActivityState.Waiting,
                ActivityState.Waiting when now - s.At > WaitingTimeout => ActivityState.Idle,
                _ => s.State
            };
            return new HookSessionInfo(
                pair.Key,
                eff switch
                {
                    ActivityState.Working => "working",
                    ActivityState.Waiting => "waiting",
                    _ => "idle"
                },
                s.Detail,
                s.Phase,
                s.Tool,
                last.ToUnixTimeMilliseconds()
            );
        }).ToArray();
    }

    public string DiagnosticsJson(DateTimeOffset now)
    {
        var (state, detail) = Aggregate(now);
        var quota = ClaudeQuota.Read(now).WithRenewals(now);
        return JsonSerializer.Serialize(new
        {
            state = state.ToString(), detail, sessions = _sessions.Count,
            quotaConfiguration = new { directory = DataDirectory,
                userResetFileExists = File.Exists(Path.Combine(DataDirectory, "claude-renewal.json")),
                portableResetFileExists = File.Exists(Path.Combine(AppContext.BaseDirectory, "claude-renewal.json")) },
            providers = ProviderDiagnostics?.Invoke(),
            quota = new { quota.UpdatedAt, quota.Stale, quota.Error, quota.Note,
                windows = quota.Windows.Select(w => new { kind = w.Kind.ToString(), w.UsedPercent, w.ResetsAt, w.ResetEstimated, w.ResetHint }) },
            events = _eventCounts.ToDictionary(x => x.Key, x => new { x.Value.Count, secondsAgo = (int)(now - x.Value.Last).TotalSeconds })
        });
    }

    private async Task AcceptLoopAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                var client = await _listener.AcceptTcpClientAsync(_stop.Token);
                _ = Task.Run(() => HandleAsync(client));
            }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (SocketException) when (_stop.IsCancellationRequested) { break; }
            catch (SocketException) { await Task.Delay(200); }
        }
    }

    private async Task HandleAsync(TcpClient client)
    {
        using (client)
        {
            try
            {
                var stream = client.GetStream();
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                var header = await ReadHeaderAsync(stream, timeout.Token);
                if (header is null) return;
                var lines = header.Split("\r\n");
                var request = lines[0].Split(' ');
                if (request.Length < 2) { await RespondAsync(stream, 400); return; }
                // Only this computer's own programs. A web page can reach 127.0.0.1 too: through a name
                // that points here (DNS rebinding: the Host is that name) or with a plain form post (it carries the
                // site's Origin). Both are refused; hooks, scripts and browser extensions are not affected.
                string? Seen(string name) => lines.FirstOrDefault(x => x.StartsWith(name + ":", StringComparison.OrdinalIgnoreCase))?.Split(':', 2)[1].Trim();
                var host = Seen("Host");
                if (host is not null && !Regex.IsMatch(host, @"^(127\.0\.0\.1|localhost|\[::1\])(:\d+)?$", RegexOptions.IgnoreCase)) { await RespondAsync(stream, 403); return; }
                if (Seen("Origin") is { Length: > 0 } origin && Regex.IsMatch(origin, "^https?://", RegexOptions.IgnoreCase) &&
                    !Regex.IsMatch(origin, @"^https?://(127\.0\.0\.1|localhost)(:\d+)?$", RegexOptions.IgnoreCase)) { await RespondAsync(stream, 403); return; }
                if (request[0] == "GET" && request[1] == "/status")
                {
                    await RespondAsync(stream, 200, DiagnosticsJson(DateTimeOffset.Now));
                    return;
                }
                if (request[0] == "GET" && request[1] == "/quotadesk/bridge")
                {
                    var payload = BridgePayload?.Invoke(DateTimeOffset.Now) ?? new { ok = false };
                    var json = JsonSerializer.Serialize(payload, new JsonSerializerOptions(JsonSerializerDefaults.Web));
                    await RespondAsync(stream, 200, json);
                    return;
                }
                string? Header(string name) => lines.FirstOrDefault(x => x.StartsWith(name + ":", StringComparison.OrdinalIgnoreCase))?.Split(':', 2)[1].Trim();
                if (request[0] == "POST" && request[1] == "/quotadesk/action")
                {
                    byte[] actionBody;
                    if (string.Equals(Header("Transfer-Encoding"), "chunked", StringComparison.OrdinalIgnoreCase))
                        actionBody = await ReadChunkedAsync(stream, timeout.Token);
                    else
                    {
                        var len = int.TryParse(Header("Content-Length"), out var n) ? n : 0;
                        if (len is < 0 or > 65_536) { await RespondAsync(stream, 413); return; }
                        actionBody = new byte[len];
                        if (len > 0) await stream.ReadExactlyAsync(actionBody, timeout.Token);
                    }
                    var ok = false;
                    if (actionBody.Length > 0 && BridgeAction is not null)
                    {
                        using var doc = JsonDocument.Parse(actionBody);
                        ok = BridgeAction(doc.RootElement);
                    }
                    await RespondAsync(stream, 200, ok ? "{\"ok\":true}" : "{\"ok\":false}");
                    return;
                }
                if (request[0] != "POST" || !request[1].StartsWith("/claude/", StringComparison.Ordinal)) { await RespondAsync(stream, 404); return; }
                byte[] body;
                if (string.Equals(Header("Transfer-Encoding"), "chunked", StringComparison.OrdinalIgnoreCase))
                    body = await ReadChunkedAsync(stream, timeout.Token);
                else
                {
                    var length = int.TryParse(Header("Content-Length"), out var n) ? n : 0;
                    if (length is < 0 or > 4_000_000) { await RespondAsync(stream, 413); return; }
                    body = new byte[length];
                    await stream.ReadExactlyAsync(body, timeout.Token);
                }
                var eventName = request[1]["/claude/".Length..];
                var status = Apply(eventName, body);
                await RespondAsync(stream, status);
            }
            catch (Exception ex) when (ex is IOException or JsonException or OperationCanceledException or InvalidOperationException or FormatException)
            {
                // Hooks are observational: malformed payloads cannot affect Claude's work.
            }
        }
    }

    private int Apply(string eventName, byte[] body)
    {
        if (body.Length == 0) return 400;
        using var json = JsonDocument.Parse(body);
        var root = json.RootElement;
        string? Str(string name) => root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        var session = Str("session_id");
        if (string.IsNullOrWhiteSpace(session) || session.Length > 100) return 400;
        var tool = SafeName(Str("tool_name"));
        SessionState? next = eventName switch
        {
            "SessionStart" => new(ActivityState.Idle, DateTimeOffset.Now, "sessão iniciada"),
            "UserPromptSubmit" => new(ActivityState.Working, DateTimeOffset.Now, "processando pedido"),
            "PreToolUse" => new(ActivityState.Working, DateTimeOffset.Now, tool is null ? "usando ferramenta" : $"usando {tool}", Phase: "tool", Tool: tool),
            "PostToolUse" => new(ActivityState.Working, DateTimeOffset.Now, "processando resultado"),
            "PermissionRequest" => new(ActivityState.Waiting, DateTimeOffset.Now, "aguardando sua permissão", Phase: "needs_user"),
            "Notification" => new(ActivityState.Waiting, DateTimeOffset.Now, Str("notification_type") switch
            {
                "permission_prompt" => "aguardando sua permissão",
                "idle_prompt" => "aguardando sua resposta",
                _ => "aguardando você"
            }, Phase: Str("notification_type") == "permission_prompt" ? "needs_user" : null),
            "Stop" => new(ActivityState.Waiting, DateTimeOffset.Now, "resposta concluída · aguardando você"),
            "StopFailure" => new(ActivityState.Waiting, DateTimeOffset.Now, "turno interrompido por erro", Phase: "error"),
            _ => null
        };
        if (eventName is not ("SessionEnd" or "SessionStart" or "UserPromptSubmit" or "PreToolUse" or "PostToolUse" or
            "PermissionRequest" or "Notification" or "Stop" or "StopFailure")) return 404;
        _eventCounts.AddOrUpdate(eventName, _ => (1, DateTimeOffset.Now), (_, v) => (v.Count + 1, DateTimeOffset.Now));
        if (eventName == "SessionEnd") _sessions.TryRemove(session, out _);
        else if (next is not null)
        {
            var transcript = Str("transcript_path");
            if (transcript is null || transcript.Length > 400 || !Path.IsPathFullyQualified(transcript) ||
                !transcript.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase))
                transcript = _sessions.TryGetValue(session, out var known) ? known.Transcript : null;
            next = next with { Transcript = transcript, ToolRunning = eventName == "PreToolUse" };
            // Notification (idle reminder) must not downgrade a session that is actively working again.
            if (!(eventName == "Notification" && _sessions.TryGetValue(session, out var current) &&
                  current.State == ActivityState.Working && DateTimeOffset.Now - current.At < TimeSpan.FromSeconds(5)))
                _sessions[session] = next;
        }
        Changed?.Invoke();
        return 200;
    }

    private static string? SafeName(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var clean = ToolNameFilter().Replace(value, "");
        if (clean.StartsWith("mcp__", StringComparison.Ordinal)) clean = "MCP";
        return clean.Length == 0 ? null : clean[..Math.Min(24, clean.Length)];
    }

    [GeneratedRegex("[^A-Za-z0-9_]")]
    private static partial Regex ToolNameFilter();

    private static async Task<string?> ReadHeaderAsync(NetworkStream stream, CancellationToken token)
    {
        var header = new List<byte>(1024);
        var one = new byte[1];
        while (header.Count < 16384)
        {
            if (await stream.ReadAsync(one, token) == 0) return null;
            header.Add(one[0]);
            var n = header.Count;
            if (n >= 4 && header[n - 4] == 13 && header[n - 3] == 10 && header[n - 2] == 13 && header[n - 1] == 10)
                return Encoding.ASCII.GetString(header.ToArray(), 0, n - 4);
        }
        return null;
    }

    private static async Task<string> ReadLineAsync(NetworkStream stream, CancellationToken token)
    {
        var bytes = new List<byte>();
        var one = new byte[1];
        while (bytes.Count < 1024)
        {
            if (await stream.ReadAsync(one, token) == 0) throw new IOException("closed");
            if (one[0] == 10) break;
            if (one[0] != 13) bytes.Add(one[0]);
        }
        return Encoding.ASCII.GetString(bytes.ToArray());
    }

    private static async Task<byte[]> ReadChunkedAsync(NetworkStream stream, CancellationToken token)
    {
        using var buffer = new MemoryStream();
        while (true)
        {
            var sizeLine = (await ReadLineAsync(stream, token)).Split(';')[0].Trim();
            var size = Convert.ToInt32(sizeLine, 16);
            if (size == 0) { await ReadLineAsync(stream, token); break; }
            if (buffer.Length + size > 4_000_000) throw new InvalidOperationException("too large");
            var chunk = new byte[size];
            await stream.ReadExactlyAsync(chunk, token);
            buffer.Write(chunk);
            await ReadLineAsync(stream, token);
        }
        return buffer.ToArray();
    }

    private static async Task RespondAsync(NetworkStream stream, int status, string body = "{}")
    {
        var phrase = status switch { 200 => "OK", 403 => "Forbidden", 404 => "Not Found", 413 => "Payload Too Large", _ => "Bad Request" };
        var content = Encoding.UTF8.GetBytes(body);
        var head = Encoding.ASCII.GetBytes($"HTTP/1.1 {status} {phrase}\r\nContent-Type: application/json\r\nContent-Length: {content.Length}\r\nConnection: close\r\n\r\n");
        await stream.WriteAsync(head);
        await stream.WriteAsync(content);
    }

    public void Dispose()
    {
        _stop.Cancel();
        _listener.Stop();
        _cacheWatcher?.Dispose();
        _desktopWatcher?.Dispose();
        lock (_t3WatchGate) { _t3Watcher?.Dispose(); _transcriptWatcher?.Dispose(); }
        _stop.Dispose();
    }
}
