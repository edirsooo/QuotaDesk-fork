using System.Diagnostics;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AIUsageMonitor;

/// <summary>Read-only adapter for the installed Antigravity loopback language server.
/// No OAuth files, prompts, browser scraping or account credentials are used.</summary>
internal sealed class AntigravityAgent : IAgentSource
{
    public string Id => "antigravity";
    public event Action? Changed;
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(10) };
    private readonly CancellationTokenSource _stop = new();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _sync = new();
    private readonly Dictionary<string, double> _lastGroupUsage = new(StringComparer.Ordinal);
    private ProviderSnapshot _quota = ProviderSnapshot.Unavailable("Antigravity", "Abra o Antigravity para consultar a cota.");
    private ActivityState _state = ActivityState.Unknown;
    private string _detail = "Antigravity fechado ou sem sinal local.";
    private DateTimeOffset _lastQuota;
    private int _port, _pid;
    private string? _csrf; // Ephemeral loopback session token, never persisted or logged.
    private bool _foreground;
    private int _postWorkRefreshQueued;
    private long? _lastForced;   // TickCount64 of the last summary asked around the server's ~5 min cache
    private static string CachePath => Path.Combine(ClaudeIntegration.DataDirectory, "antigravity-limits.json");

    public AntigravityAgent()
    {
        try
        {
            if (File.Exists(CachePath) && JsonSerializer.Deserialize<ProviderSnapshot>(File.ReadAllText(CachePath)) is { Name: "Antigravity", UpdatedAt: not null, Windows: { Count: > 0 } } cached &&
                cached.Windows.All(w => !string.IsNullOrWhiteSpace(w.Label) && double.IsFinite(w.UsedPercent) && w.UsedPercent is >= 0 and <= 100))
            {
                _quota = cached with { Stale = true, Note = "Última leitura salva; aguardando o Antigravity atualizar." };
                RecordGroupUsage(cached.Windows, autoSelect: false);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        MacQuota.Start();
        _ = PollAsync();
    }

    public void SetForeground(bool visible) => _foreground = visible;

    public AgentStatus GetStatus(DateTimeOffset now)
    {
        // The card, dock and tray see only the chosen group, so its 5-hour and weekly windows behave like Claude's.
        // Per-model readings (older versions, or a cache saved by them) are folded into families here as well.
        lock (_sync)
        {
            var all = _quota.Windows.Select(w => w.Group is null && w.Kind == WindowKind.Other ? w with { Group = ModelFamily(w.Label) } : w).ToList();
            return new(Id, "Antigravity", _state, false, _detail,
                "Servidor local do Antigravity", _quota with { Windows = ModelChoice.Narrow(all) }) { AllWindows = all };
        }
    }

    private async Task PollAsync()
    {
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                // Anything unexpected is logged and the loop goes on: a stopped loop left the card frozen for good.
                try { await RefreshQuotaAsync(false); }
                catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException) { ErrorLog.Write("Antigravity: leitura", ex); }
                // Slower while Antigravity is closed: there is nothing to read, only its start to notice.
                await Task.Delay(_port == 0 ? (_foreground ? 6000 : 20000) : (_foreground ? 3000 : 10000), _stop.Token);
            }
        }
        catch (OperationCanceledException) { }
    }

    public async Task RefreshQuotaAsync(bool force)
    {
        // When force is true (user clicked refresh or a turn just ended), wait up to 4s instead of dropping the request.
        if (!await _gate.WaitAsync(force ? 4000 : 0)) return;
        try
        {
            if (force) _failedPids = "";
            if (_port == 0 || !Alive()) await DiscoverAsync();
            // closed here, the Antigravity open on the Mac answers (MacQuota, over SSH).
            if (_port == 0 && MacQuota.Antigravity is { } mac) { UseMac(mac.Summary, mac.Activity, mac.At); return; }
            if (_port == 0) throw new IOException("Antigravity fechado. Abra o aplicativo para atualizar a cota.");

            // Read activity first: when a turn is running or just finished, we want a fresh quota reading right away.
            ActivityState prevState;
            lock (_sync) prevState = _state;
            var curState = prevState;
            try
            {
                using var data = await ReadHubActivityAsync();
                curState = ParseActivity(data.RootElement);
                lock (_sync)
                {
                    _state = curState;
                    _detail = curState == ActivityState.Working ? "Execução ativa informada pelo Antigravity."
                        : curState == ActivityState.Waiting ? "Aguardando interação no Antigravity."
                        : curState == ActivityState.Idle ? "Nenhuma execução ativa informada pelo Antigravity."
                        : "Atividade não informada por esta versão do Antigravity.";
                }
            }
            catch (Exception ex) when (ex is HttpRequestException or JsonException or IOException or TaskCanceledException)
            {
                lock (_sync) { _state = ActivityState.Unknown; _detail = "Cota disponível; atividade sem sinal local."; }
            }

            var justFinished = prevState == ActivityState.Working && curState != ActivityState.Working;
            var activeInterval = curState == ActivityState.Working ? TimeSpan.FromSeconds(12) : TimeSpan.FromSeconds(25);
            var hasExpiredWindow = false;
            lock (_sync) hasExpiredWindow = _quota.Stale || _quota.Windows.Count == 0 || _quota.Windows.Any(w => w.ResetsAt is { } r && r <= DateTimeOffset.UtcNow);

            if (force || justFinished || hasExpiredWindow || DateTimeOffset.UtcNow - _lastQuota >= activeInterval)
            {
                var windows = new List<LimitWindow>();
                var suspended = new List<WindowKind>();
                try
                {
                    using var summary = await ReadSummaryAsync(force);
                    windows = ParseQuotaSummary(summary.RootElement, suspended);
                }
                catch (Exception ex) when (ex is HttpRequestException or JsonException or TaskCanceledException or OperationCanceledException)
                {
                    if (_stop.IsCancellationRequested) throw;
                }
                var grouped = windows.Count > 0;
                if (!grouped)
                {
                    using var data = await ReadAsync("GetUserStatus");
                    windows = ParseQuota(data.RootElement);
                }
                if (windows.Count == 0) throw new IOException("O servidor local ainda não informou cotas.");
                // The suggestion is computed under the lock, the quota published, and only then, outside the lock,
                // applied if no manual pick happened meanwhile.
                string? suggested;
                int generation;
                lock (_sync)
                {
                    generation = ModelChoice.Generation;
                    suggested = RecordGroupUsage(windows, autoSelect: true);
                    _quota = new("Antigravity", windows, DateTimeOffset.Now,
                        Source: "Antigravity · servidor local", Note: grouped
                            ? "Cota por grupo de modelos, com limite de 5 horas e semanal; não representa o chat Gemini."
                            : "Cota por modelo (rodinha do mouse para trocar); não representa o chat Gemini.") { Suspended = suspended.Count > 0 ? suspended : null };
                }
                if (suggested is not null) ModelChoice.SelectGroupIf(suggested, generation);
                _lastQuota = DateTimeOffset.UtcNow;
                SaveCache();
            }

            // A turn that just ended often updates its server-side token usage 2–3 seconds later: schedule one follow-up read.
            if (justFinished && Interlocked.Exchange(ref _postWorkRefreshQueued, 1) == 0)
            {
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await Task.Delay(3500, _stop.Token);
                        await RefreshQuotaAsync(true);
                    }
                    catch (OperationCanceledException) { }
                    finally { Interlocked.Exchange(ref _postWorkRefreshQueued, 0); }
                });
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or HttpRequestException or JsonException or TaskCanceledException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // Only drop the discovered port if the process exited or the local HTTP socket refused connection.
            if (!Alive() || ex is HttpRequestException or IOException)
            {
                _port = 0; _csrf = null; _portSeen = default;
            }
            lock (_sync)
            {
                _state = ActivityState.Unknown; _detail = "Antigravity fechado ou sem sinal local.";
                _quota = _quota with { Stale = _quota.Windows.Count > 0, Error = ex is IOException ? ex.Message : "Não foi possível consultar o servidor local do Antigravity." };
            }
        }
        finally
        {
            _gate.Release();
            // the panel is told only when what the card shows changed. A look every 3 s (10 s hidden) that found
            // the same state, or Antigravity still closed, used to make every window collect and repaint each time.
            bool changed;
            lock (_sync)
            {
                changed = Differs(_published, _state, _detail, _quota);
                if (changed) _published = (_state, _detail, _quota);
            }
            if (changed) Changed?.Invoke();
        }
    }

    private DateTimeOffset _macSeen;

    /// <summary>The reading the Mac sent, shown like a local one; a reading already shown is not applied again.</summary>
    private void UseMac(JsonElement? summary, JsonElement? activity, DateTimeOffset at)
    {
        if (at == _macSeen) return;
        var suspended = new List<WindowKind>();
        var windows = summary is { } s ? ParseQuotaSummary(s, suspended) : [];
        if (windows.Count == 0) return;
        _macSeen = at;
        var state = activity is { } a ? ParseActivity(a) : ActivityState.Unknown;
        string? suggested;
        int generation;
        lock (_sync)
        {
            _state = state;
            _detail = state == ActivityState.Working ? "Execução ativa no Antigravity do Mac."
                : state == ActivityState.Waiting ? "Aguardando interação no Antigravity do Mac."
                : state == ActivityState.Idle ? "Nenhuma execução ativa no Antigravity do Mac."
                : "Antigravity do Mac; atividade não informada.";
            generation = ModelChoice.Generation;
            suggested = RecordGroupUsage(windows, autoSelect: true);
            _quota = new("Antigravity", windows, at.ToLocalTime(), Source: "Antigravity · Mac",
                Note: "Lida no Antigravity aberto no Mac; cota por grupo de modelos, com limite de 5 horas e semanal.")
            { Suspended = suspended.Count > 0 ? suspended : null };
        }
        if (suggested is not null) ModelChoice.SelectGroupIf(suggested, generation);
        _lastQuota = DateTimeOffset.UtcNow;
        SaveCache();
    }

    private (ActivityState State, string Detail, ProviderSnapshot Quota)? _published;

    /// <summary>
    /// What the card shows is not what the last notice carried. The lists inside the quota are compared by reference:
    /// a new reading always brings new ones (and a new time), a failed one keeps the ones it had.
    /// </summary>
    internal static bool Differs((ActivityState State, string Detail, ProviderSnapshot Quota)? last, ActivityState state, string detail, ProviderSnapshot quota) =>
        last is not { } seen || seen.State != state || seen.Detail != detail || !seen.Quota.Equals(quota);

    /// <summary>
    /// Tracks usage per quota group ("Gemini", "Claude e GPT", "Gemini 4 Argon"…). When the user switches models inside
    /// Antigravity or a new plan bucket starts spending quota while the previously selected card group stays still,
    /// switches the active card group to the one whose usage just rose.
    /// </summary>
    /// <returns>The group to switch to, if any; the caller applies it outside the lock.</returns>
    private string? RecordGroupUsage(IReadOnlyList<LimitWindow> windows, bool autoSelect)
    {
        string? suggestion = null;
        var sums = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var w in windows.Where(w => !w.Unavailable))
        {
            var g = w.Group ?? ModelFamily(w.Label);
            sums[g] = (sums.TryGetValue(g, out var cur) ? cur : 0) + w.UsedPercent;
        }
        if (autoSelect && _lastGroupUsage.Count > 0 && sums.Count > 1)
        {
            var selected = ModelChoice.Selected;
            var selectedDelta = selected is not null && sums.TryGetValue(selected, out var sNow) && _lastGroupUsage.TryGetValue(selected, out var sOld)
                ? sNow - sOld : 0;
            if (selectedDelta < 0.05)
            {
                string? activeGroup = null;
                var bestDelta = 0.05;
                foreach (var (group, nowVal) in sums)
                {
                    var delta = _lastGroupUsage.TryGetValue(group, out var oldVal) ? nowVal - oldVal : (nowVal > 0 ? nowVal : 0);
                    if (delta > bestDelta) { bestDelta = delta; activeGroup = group; }
                }
                if (activeGroup is not null && activeGroup != selected)
                    suggestion = activeGroup;
            }
        }
        // A group switched off keeps its last usage: coming back is not spending.
        var off = windows.Where(w => w.Unavailable).Select(w => w.Group ?? ModelFamily(w.Label)).ToHashSet(StringComparer.Ordinal);
        foreach (var gone in _lastGroupUsage.Keys.Where(k => !sums.ContainsKey(k) && !off.Contains(k)).ToArray()) _lastGroupUsage.Remove(gone);
        foreach (var (k, v) in sums) _lastGroupUsage[k] = v;
        return suggestion;
    }

    private bool Alive() => ProcessAlive(_pid, "language_server");

    private static int _deniedLogged;

    /// <summary>True while the process with this PID still runs and still has the expected name (PIDs get reused).
    /// Never throws: PID 0 (nothing discovered yet) is the System Idle process, and HasExited on it, on an elevated
    /// Antigravity or on a protected process is "access denied". Then the name check alone decides, logged once per session.</summary>
    internal static bool ProcessAlive(int pid, string expectedName)
    {
        if (pid <= 0) return false;
        try
        {
            using var process = Process.GetProcessById(pid);
            if (!HostSystem.SameProgram(process.ProcessName, expectedName)) return false;
            try { return !process.HasExited; }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or NotSupportedException)
            {
                if (Interlocked.Exchange(ref _deniedLogged, 1) == 0)
                    ErrorLog.Write("Antigravity: sem acesso ao processo, usando PID e nome (aviso único)", ex);
                return true;
            }
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { return false; }
    }

    private void SaveCache()
    {
        if (HostSystem.ReadOnly) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(CachePath)!);
            ProviderSnapshot quota;
            lock (_sync) quota = _quota;
            // Only normalized percentages, labels and renewal times; no raw account response or session token.
            File.WriteAllText(CachePath + ".tmp", JsonSerializer.Serialize(quota));
            File.Move(CachePath + ".tmp", CachePath, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>
    /// Antigravity 2.34 no longer puts the CSRF token on the language server's command line (it reads it
    /// from stdin). Each running hub writes %USERPROFILE%\.gemini\antigravity\daemon\hub_&lt;port&gt;.json with its pid,
    /// HTTP port and token — the file its own sidecars use. The newest file whose pid is a live language_server wins.
    /// </summary>
    internal static (int Pid, int Port, string Token)? FromDaemonFiles(string? folder = null)
    {
        folder ??= Path.Combine(HostSystem.Home, ".gemini", "antigravity", "daemon");
        try
        {
            if (!Directory.Exists(folder)) return null;
            foreach (var file in new DirectoryInfo(folder).EnumerateFiles("hub_*.json").OrderByDescending(f => f.LastWriteTimeUtc).Take(8))
            {
                try
                {
                    using var json = JsonDocument.Parse(File.ReadAllText(file.FullName));
                    var root = json.RootElement;
                    if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("pid", out var pid) || !pid.TryGetInt32(out var id) ||
                        !root.TryGetProperty("httpPort", out var port) || !port.TryGetInt32(out var http) || http is < 1 or > 65535 ||
                        !root.TryGetProperty("csrfToken", out var token) || token.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(token.GetString())) continue;
                    if (ProcessAlive(id, "language_server")) return (id, http, token.GetString()!);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return null;
    }

    private async Task DiscoverAsync()
    {
        _port = 0; _csrf = null;
        if (HostSystem.FilesOnly) return;   // the Probe on sample data: the Antigravity that is really open is not asked
        if (FromDaemonFiles() is { } hub) { (_pid, _port, _csrf) = hub; return; }
        var running = HostSystem.ProcessesNamed("language_server");
        var pids = string.Join(",", running.Select(p => p.Id).Order());
        var direct = new List<(int Pid, string? Path, string? Command)>();
        foreach (var candidate in running.OrderByDescending(p => p.Id))
        {
            string? path = null;
            try { path = candidate.MainModule?.FileName; } catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { }
            direct.Add((candidate.Id, path, HostSystem.CommandLine(candidate.Id)));
            candidate.Dispose();
        }
        if (running.Length == 0) return;
        // Short 10-second backoff if the server just started and has not written its port to the log yet.
        if (pids == _failedPids && DateTime.UtcNow - _failedAt < TimeSpan.FromSeconds(10)) return;
        if (direct.All(d => d.Path is not null && d.Command is not null))
        {
            if (await UseAsync(direct)) return;
            (_failedPids, _failedAt) = (pids, DateTime.UtcNow);
            return;
        }
        // Asking WMI is the Windows way around "access denied"; elsewhere what the system gave above is all there is.
        if (!OperatingSystem.IsWindows()) { (_failedPids, _failedAt) = (pids, DateTime.UtcNow); return; }
        var shell = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32", "WindowsPowerShell", "v1.0", "powershell.exe");
        var start = new ProcessStartInfo(shell) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        start.ArgumentList.Add("-NoProfile"); start.ArgumentList.Add("-NonInteractive"); start.ArgumentList.Add("-Command");
        start.ArgumentList.Add("Get-CimInstance Win32_Process -Filter \"name='language_server.exe'\" | Select-Object ProcessId,ExecutablePath,CommandLine | ConvertTo-Json -Compress");
        using var process = Process.Start(start) ?? throw new IOException("Servidor local indisponível.");
        var outputTask = process.StandardOutput.ReadToEndAsync(_stop.Token);
        var errorTask = process.StandardError.ReadToEndAsync(_stop.Token);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(6));
        try { await process.WaitForExitAsync(timeout.Token); }
        catch { try { process.Kill(); } catch (InvalidOperationException) { } throw; }
        var output = await outputTask; await errorTask;
        if (string.IsNullOrWhiteSpace(output)) { (_failedPids, _failedAt) = (pids, DateTime.UtcNow); return; }
        using var json = JsonDocument.Parse(output);
        var entries = json.RootElement.ValueKind == JsonValueKind.Array ? json.RootElement.EnumerateArray().ToArray() : [json.RootElement];
        var found = entries.Select(e => (
            Pid: e.TryGetProperty("ProcessId", out var id) && id.TryGetInt32(out var n) ? n : 0,
            Path: e.TryGetProperty("ExecutablePath", out var exe) ? exe.GetString() : null,
            Command: e.TryGetProperty("CommandLine", out var cl) ? cl.GetString() : null)).OrderByDescending(e => e.Pid).ToList();
        if (!await UseAsync(found)) (_failedPids, _failedAt) = (pids, DateTime.UtcNow);
    }

    private string _failedPids = "";
    private DateTime _failedAt;
    private (int Pid, long Length, int Port) _portSeen;

    private async Task<bool> UseAsync(List<(int Pid, string? Path, string? Command)> entries)
    {
        var expected = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "antigravity", "resources", "bin", "language_server.exe");
        foreach (var entry in entries)
        {
            if (!IsServer(entry.Path, expected)) continue;
            var command = entry.Command ?? "";
            var token = Regex.Match(command, "--csrf_token(?:=|\\s+)\"?([^\\s\"]+)");
            if (!token.Success) continue;
            var log = Path.Combine(HostSystem.RoamingData, "Antigravity", "logs", "language_server.log");
            if (!File.Exists(log)) continue;
            int port = 0;
            var logLength = new FileInfo(log).Length;
            if (_portSeen.Pid == entry.Pid && _portSeen.Port > 0 && _portSeen.Length == logLength) port = _portSeen.Port;
            else try
            {
                using var stream = new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                if (stream.Length > 256 * 1024)
                {
                    stream.Seek(stream.Length - 256 * 1024, SeekOrigin.Begin);
                    using var tailReader = new StreamReader(stream, System.Text.Encoding.UTF8, true, 4096, leaveOpen: true);
                    var tailMatches = Regex.Matches(await tailReader.ReadToEndAsync(_stop.Token), @"listening on \w+ port at (\d+) for HTTP\b(?!S)");
                    if (tailMatches.Count > 0 && int.TryParse(tailMatches[^1].Groups[1].Value, out var p) && p is >= 1 and <= 65535)
                        port = p;
                }
                if (port == 0)
                {
                    stream.Seek(0, SeekOrigin.Begin);
                    using var fullReader = new StreamReader(stream);
                    var fullMatches = Regex.Matches(await fullReader.ReadToEndAsync(_stop.Token), @"listening on \w+ port at (\d+) for HTTP\b(?!S)");
                    if (fullMatches.Count > 0 && int.TryParse(fullMatches[^1].Groups[1].Value, out var p) && p is >= 1 and <= 65535)
                        port = p;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            if (port == 0) continue;
            _portSeen = (entry.Pid, logLength, port);
            _pid = entry.Pid; _port = port; _csrf = token.Groups[1].Value;
            return true;
        }
        return false;
    }

    /// <summary>
    /// The language server that belongs to the installed Antigravity. On Windows it is one known file. On macOS and Linux
    /// the binary carries the system in its name and sits inside the app,
    /// wherever it was installed: any "language_server*" under a folder named after Antigravity counts.
    /// </summary>
    internal static bool IsServer(string? path, string expected)
    {
        if (OperatingSystem.IsWindows()) return string.Equals(path, expected, StringComparison.OrdinalIgnoreCase);
        return path is not null && Path.GetFileName(path).StartsWith("language_server", StringComparison.OrdinalIgnoreCase)
            && path.Contains("antigravity", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The server keeps the quota summary for ~5 minutes; only a reading the user or a finished turn asked
    /// for goes around it, at most once a minute.
    /// </summary>
    internal static bool MayForce(bool force, long? last, long now) => force && (last is not { } at || now - at >= 60_000);

    private async Task<JsonDocument> ReadSummaryAsync(bool force)
    {
        const string method = "RetrieveUserQuotaSummary";
        if (MayForce(force, _lastForced, Environment.TickCount64))
        {
            _lastForced = Environment.TickCount64;
            try { return await ReadAsync(method, "{\"forceRefresh\":true}"); }
            // A version that does not know the field, or a slow answer: the ordinary reading still works.
            catch (Exception ex) when (!_stop.IsCancellationRequested && ex is HttpRequestException or TaskCanceledException) { }
        }
        return await ReadAsync(method);
    }

    private async Task<JsonDocument> ReadAsync(string method, string body = "{}")
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(8));
        using var request = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{_port}/exa.language_server_pb.LanguageServerService/{method}");
        request.Headers.Add("X-Codeium-Csrf-Token", _csrf);
        request.Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json");
        using var response = await _http.SendAsync(request, timeout.Token);
        response.EnsureSuccessStatusCode();
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync(timeout.Token));
    }

    private async Task<JsonDocument> ReadHubActivityAsync()
    {
        // The 2.18 Hub uses Connect streaming; its initial frame is the current summary snapshot.
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(4));
        using var request = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{_port}/exa.language_server_pb.LanguageServerService/JetboxSubscribeToSummaries");
        request.Headers.Add("X-Codeium-Csrf-Token", _csrf);
        request.Headers.Add("Connect-Protocol-Version", "1");
        request.Content = new ByteArrayContent([0, 0, 0, 0, 2, 123, 125]);
        request.Content.Headers.ContentType = new("application/connect+json");
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound) return await ReadAsync("GetAllCascadeTrajectories");
        response.EnsureSuccessStatusCode();
        using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
        var header = new byte[5];
        await stream.ReadExactlyAsync(header, timeout.Token);
        var size = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(1));
        if (header[0] != 0 || size > 1024 * 1024) throw new HttpRequestException("Unsupported local state frame.");
        var body = new byte[size];
        await stream.ReadExactlyAsync(body, timeout.Token);
        return JsonDocument.Parse(body);
    }

    internal static List<LimitWindow> ParseQuota(JsonElement root)
    {
        var windows = new List<LimitWindow>();
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("userStatus", out var status) || status.ValueKind != JsonValueKind.Object || !status.TryGetProperty("cascadeModelConfigData", out var config) || config.ValueKind != JsonValueKind.Object ||
            !config.TryGetProperty("clientModelConfigs", out var models) || models.ValueKind != JsonValueKind.Array) return windows;
        foreach (var model in models.EnumerateArray())
        {
            if (model.ValueKind != JsonValueKind.Object || !model.TryGetProperty("label", out var label) || label.ValueKind != JsonValueKind.String ||
                !model.TryGetProperty("quotaInfo", out var quota) || quota.ValueKind != JsonValueKind.Object || !quota.TryGetProperty("remainingFraction", out var fraction) ||
                fraction.ValueKind != JsonValueKind.Number || !fraction.TryGetDouble(out var remaining) || !double.IsFinite(remaining) || remaining is < 0 or > 1) continue;
            DateTimeOffset? reset = quota.TryGetProperty("resetTime", out var time) ? LimitParsing.Epoch(time) : null;
            windows.Add(new(label.GetString()!, (1 - remaining) * 100, reset) { Group = ModelFamily(label.GetString()!) });
        }
        return windows.OrderByDescending(w => w.Label.StartsWith("Gemini", StringComparison.OrdinalIgnoreCase)).ThenBy(w => w.Label, StringComparer.Ordinal).ToList();
    }

    /// <summary>Models of each quota group, as the last summary listed them.</summary>
    internal static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string[]> GroupModels = new(StringComparer.Ordinal);

    /// <param name="suspended">Receives the kinds left out for being "disabled": the plan still has them.</param>
    internal static List<LimitWindow> ParseQuotaSummary(JsonElement root, List<WindowKind>? suspended = null)
    {
        var windows = new List<LimitWindow>();
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("response", out var response) || response.ValueKind != JsonValueKind.Object ||
            !response.TryGetProperty("groups", out var groups) || groups.ValueKind != JsonValueKind.Array) return windows;
        foreach (var group in groups.EnumerateArray())
        {
            if (group.ValueKind != JsonValueKind.Object || !group.TryGetProperty("displayName", out var name) || name.ValueKind != JsonValueKind.String ||
                !group.TryGetProperty("buckets", out var buckets) || buckets.ValueKind != JsonValueKind.Array) continue;
            var groupName = GroupName(name.GetString()!);
            // "Models within this group: Gemini 4 Neon, …" — shown in the card's info sheet.
            if (group.TryGetProperty("description", out var about) && about.ValueKind == JsonValueKind.String &&
                Regex.Match(about.GetString()!, @":\s*(.+)$") is { Success: true } list)
                GroupModels[groupName] = list.Groups[1].Value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var disabled = new List<LimitWindow>();
            var enabled = false;
            foreach (var bucket in buckets.EnumerateArray())
            {
                if (bucket.ValueKind != JsonValueKind.Object || !bucket.TryGetProperty("remainingFraction", out var fraction) ||
                    fraction.ValueKind != JsonValueKind.Number || !fraction.TryGetDouble(out var remaining) || !double.IsFinite(remaining) || remaining is < 0 or > 1) continue;
                var window = bucket.TryGetProperty("window", out var w) && w.ValueKind == JsonValueKind.String ? w.GetString() : null;
                var kind = window switch { "5h" => WindowKind.FiveHour, "weekly" => WindowKind.Weekly, _ => WindowKind.Other };
                var label = kind switch
                {
                    WindowKind.FiveHour => "5 horas", WindowKind.Weekly => "Semanal",
                    _ => bucket.TryGetProperty("displayName", out var d) && d.ValueKind == JsonValueKind.String ? d.GetString()! : window ?? "Limite"
                };
                DateTimeOffset? reset = bucket.TryGetProperty("resetTime", out var time) ? LimitParsing.Epoch(time) : null;
                var limit = new LimitWindow(label, (1 - remaining) * 100, reset, kind) { Group = groupName };
                // with the weekly quota at zero the server sends the 5-hour bucket as disabled and full.
                if (bucket.TryGetProperty("disabled", out var off) && off.ValueKind == JsonValueKind.True) { disabled.Add(limit); continue; }
                windows.Add(limit);
                enabled = true;
            }
            // Beside a valid window the disabled one is left out; alone, it keeps its group on the card as unavailable: neither
            // free nor used up (the 100% is never shown, it only keeps it from counting as available).
            if (enabled) suspended?.AddRange(disabled.Select(w => w.Kind).Except(suspended));
            else windows.AddRange(disabled.Select(w => w with { UsedPercent = 100, ResetsAt = null, ResetHint = "desativada pelo serviço", Unavailable = true }));
        }
        return windows;
    }

    /// <summary>Family of a per-model quota (older versions), named like the groups of newer ones.</summary>
    // "Orchestrator (Neon/Carbon/Argon)" are Gemini 4 models too and share the Gemini quota.
    internal static string ModelFamily(string label) =>
        label.StartsWith("Gemini", StringComparison.OrdinalIgnoreCase) || label.StartsWith("Orchestrator", StringComparison.OrdinalIgnoreCase) ? "Gemini"
        : label.Contains("Claude", StringComparison.OrdinalIgnoreCase) || label.Contains("GPT", StringComparison.OrdinalIgnoreCase) ? "Claude e GPT"
        : "Outros";

    /// <summary>"Gemini Models" → "Gemini", "Claude and GPT models" → "Claude e GPT"; unknown names pass through.</summary>
    private static string GroupName(string name) =>
        Regex.Replace(Regex.Replace(name.Trim(), @"\s+models$", "", RegexOptions.IgnoreCase), @"\band\b", "e");

    internal static ActivityState ParseActivity(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object) return ActivityState.Unknown;
        if (!root.TryGetProperty("updates", out var summaries) && !root.TryGetProperty("trajectorySummaries", out summaries) && !root.TryGetProperty("summaries", out summaries)) return root.EnumerateObject().Any() ? ActivityState.Unknown : ActivityState.Idle;
        if (summaries.ValueKind != JsonValueKind.Object) return ActivityState.Unknown;
        var unknown = false;
        var waiting = false;
        foreach (var item in summaries.EnumerateObject())
        {
            if (item.Value.ValueKind != JsonValueKind.Object) { unknown = true; continue; }
            if (item.Value.TryGetProperty("waitingSteps", out var steps) && steps.ValueKind == JsonValueKind.Array && steps.GetArrayLength() > 0)
            { waiting = true; continue; }
            if (!item.Value.TryGetProperty("status", out var status))
            {
                if (item.Value.TryGetProperty("notFullyIdle", out var active) && active.ValueKind == JsonValueKind.False) continue;
                unknown = true; continue;
            }
            var value = status.ValueKind == JsonValueKind.String ? status.GetString() : status.ToString();
            if (value is "RUNNING" or "BUSY" or "CANCELING" or "2" or "3" or "4" ||
                value is "CASCADE_RUN_STATUS_RUNNING" or "CASCADE_RUN_STATUS_BUSY" or "CASCADE_RUN_STATUS_CANCELING" or "CASCADE_STATUS_RUNNING") return ActivityState.Working;
            if (value is not ("IDLE" or "1" or "CASCADE_RUN_STATUS_IDLE" or "CASCADE_STATUS_IDLE" or "CASCADE_STATUS_DONE" or "CASCADE_STATUS_CANCELED")) unknown = true;
        }
        return waiting ? ActivityState.Waiting : unknown ? ActivityState.Unknown : ActivityState.Idle;
    }

    public void Dispose() { _stop.Cancel(); }
}
