using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AIUsageMonitor;

/// <summary>
/// Codex without its screen. The tab talks to <c>codex app-server</c>, the same local service the Codex app and the
/// editor extensions use (JSON-RPC lines over the process's pipes): conversations, approvals, compaction, the
/// account's models and the configured connectors all come from Codex itself. One server process stays open while
/// the tab is in use and is closed after ten idle minutes; conversations live in Codex's own files. If the service
/// cannot be started, the tab falls back to one <c>codex exec --json</c> per message.
/// </summary>
internal sealed class CodexChat : ChatBackend
{
    private readonly object _sync = new();
    private readonly string _attachments = Path.Combine(ClaudeIntegration.DataDirectory, "central-anexos");
    // Each waiting request keeps the server it was sent to: only that server's answer or end settles it.
    private readonly ConcurrentDictionary<int, (Process Owner, TaskCompletionSource<JsonElement?> Waiter)> _pending = new();
    private Process? _server, _exec;
    private Task<bool>? _starting;
    private int _id;
    private string? _thread, _turn, _appendixThread;      // the conversation loaded in the server, and its running turn
    private bool _busy, _stopWanted, _legacy, _turnOutcomeSent;
    // The fallback is not for good: the server is tried again a few minutes after it failed.
    private DateTime _legacyAt;
    private System.Threading.Timer? _idle, _stopGuard;
    /// <summary>
    /// The tab's generation: Halt, Dispose and a forced stop move it on, so the continuations of an older
    /// send or compaction (still waiting on the server) drop out instead of starting a turn or ending the new one.
    /// </summary>
    private int _epoch;
    /// <summary>Set once by <see cref="Dispose"/>: no server or fallback process starts after it.</summary>
    private bool _disposed;
    /// <summary>The models (and their efforts) the service listed when the tab opened; empty until it answers.</summary>
    private Dictionary<string, string[]> _liveModels = new(StringComparer.Ordinal);

    internal Func<string?>? ExecutableOverrideForTests { get; set; }

    public override string? Executable
    {
        get
        {
            if (ExecutableOverrideForTests is { } over) return over();
            var npm = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "npm", "codex.cmd");
            return File.Exists(npm) ? npm : CodexClient.ResolveExecutable();
        }
    }

    /// <summary>Whether this tab is on the fallback (one process per message, no approvals or compaction).</summary>
    public bool Legacy => _legacy;

    public override void Reset(string? sessionId)
    {
        bool busy; lock (_sync) { busy = _busy; _appendixThread = null; }
        if (busy) Stop();
        SessionId = sessionId;
    }

    public override void SystemAppendixChanged()
    {
        lock (_sync) _appendixThread = null;
    }

    // ---------------------------------------------------------------- the server

    /// <summary>
    /// The server open (or starting) for this tab. With <paramref name="epoch"/>, only while that generation is still
    /// the tab's: a continuation left from before a Halt, or anything after Dispose, starts nothing.
    /// </summary>
    private Task<bool> EnsureServerAsync(int? epoch = null)
    {
        Process? stale;
        lock (_sync)
        {
            if (_disposed || (epoch is { } e && e != _epoch)) return Task.FromResult(false);
            // The browser switch changed since the server started: a new one (the conversation resumes) between turns.
            if (IsOpen(_server) && _starting is { } ready && (BridgeGeneration == GrantGeneration || _turn is not null)) return ready;
            stale = IsOpen(_server) ? _server : null;
        }
        // Only the server seen above is closed: one started meanwhile by another call stays.
        if (stale is not null) CloseServer(stale);
        lock (_sync)
        {
            if (_disposed || (epoch is { } e2 && e2 != _epoch)) return Task.FromResult(false);
            if (IsOpen(_server) && _starting is { } again) return again;
            var startEpoch = epoch ?? _epoch;
            // Started on a worker: its first steps (finding the tool, starting the process) no longer run
            // inside _sync, which the window and the reader also take.
            return _starting = Task.Run(() => StartServerAsync(startEpoch));
        }
    }

    /// <summary>A TOML basic string ("…" with escapes), read by Codex's -c as the exact text.</summary>
    internal static string TomlString(string text)
    {
        var sb = new System.Text.StringBuilder(text.Length + 16).Append('"');
        foreach (var c in text)
            sb.Append(c switch
            {
                '"' => "\\\"", '\\' => "\\\\", '\n' => "\\n", '\r' => "\\r", '\t' => "\\t",
                < ' ' or '\u007f' => $"\\u{(int)c:X4}",
                _ => c.ToString(),
            });
        return sb.Append('"').ToString();
    }

    private async Task<bool> StartServerAsync(int startEpoch)
    {
        if (Executable is not { } exe) return false;
        Process process;
        try
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var generation = GrantGeneration;
            // The instructions no longer go on the command line: they travel
            // as "developerInstructions" in thread/start and thread/resume, a JSON field over the pipe, so quotes,
            // line breaks and % reach Codex as written on every launcher, a bare .cmd/.bat included.
            var args = new List<string> { "app-server" };
            Dictionary<string, string>? environment = null;
            if ((SiteGrant ?? BrowserBridge.Current) is { } grant)
            {
                args.AddRange(SiteGrant is null ? BrowserBridge.CodexArgs(grant) : BrowserBridge.CodexSiteArgs(grant));
                environment = new() { [BrowserBridge.TokenVariable] = grant.Token };
                if (SiteGrant is not null && SiteKey is { } payWith)
                {
                    if (payWith() is not { Length: > 0 } key) { OnError(NoKey); return false; }
                    args.AddRange(CodexPayArgs());
                    environment[CodexKeyVariable] = key;
                }
            }
            BridgeGeneration = generation;
            process = Start(exe, args, Directory.Exists(Cwd) ? Cwd : home, environment);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException) { return false; }
        bool valid;
        lock (_sync) { valid = !_disposed && _epoch == startEpoch; if (valid) { _server = process; _thread = null; _turn = null; } }
        // Disposed or halted while it was starting: the process belongs to no tab and ends at once.
        if (!valid) { Kill(process); process.Dispose(); return false; }
        _ = Task.Run(() => ReadAsync(process));
        _ = Task.Run(async () =>
        {
            try { while (await process.StandardError.ReadLineAsync() is not null) { } }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException) { }
        });
        var version = typeof(CodexChat).Assembly.GetName().Version?.ToString(3) ?? "1.0.0";
        var answer = await CallAsync(process, "initialize", new { clientInfo = new { name = "quotadesk", title = "QuotaDesk", version } }, 25);
        if (answer is null)
        {
            // A late start that failed closes only its own process: a newer server started meanwhile stays.
            if (!CloseServer(process)) Kill(process);
            return false;
        }
        // Closed (Halt, Dispose, a newer start) while it initialised: terminate and never hand out as ready.
        bool current; lock (_sync) current = !_disposed && _epoch == startEpoch && ReferenceEquals(_server, process);
        if (!current) { if (!CloseServer(process)) Kill(process); return false; }
        await Queue(process, Json(new { method = "initialized" }));
        return true;
    }

    /// <summary>
    /// Closes the server. With <paramref name="only"/>, only when that process is still the current server and
    /// <paramref name="still"/> (checked under the same lock) holds: an older start, idle timer or stop guard never
    /// closes a newer server. True when something was closed.
    /// </summary>
    private bool CloseServer(Process? only = null, Func<bool>? still = null)
    {
        Process? old;
        lock (_sync)
        {
            if (only is not null && (!ReferenceEquals(_server, only) || (still is not null && !still()))) return false;
            old = _server; _server = null; _starting = null; _thread = null; _turn = null;
            _idle?.Dispose(); _idle = null;
            _stopGuard?.Dispose(); _stopGuard = null;
        }
        if (old is null) return false;
        FailPending(old);
        // killed first (a write blocked on a full pipe fails at once), stdin closed by its own writer after
        // what is queued, and none of it on the window's thread.
        var stdin = _stdin.TryGetValue(old, out var q) ? q : null;
        StdinQueue.Teardown(old, stdin, Kill);
        return true;
    }

    // Each server's stdin has its own ordered writer, outside _sync: the reader, the window and the
    // send no longer wait for each other on a full pipe (see StdinQueue).
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<Process, StdinQueue> _stdin = new();

    private Task<bool> Queue(Process process, string line)
    {
        StdinQueue queue;
        try { queue = _stdin.GetValue(process, p => new StdinQueue(p.StandardInput)); }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException) { return Task.FromResult(false); }
        return queue.Enqueue(line);
    }

    /// <summary>Writes and waits for the result. Background threads only.</summary>
    private bool Write(Process process, string line) => Queue(process, line).GetAwaiter().GetResult();

    /// <summary>Ends the requests still waiting on one server (closed or gone), leaving another server's alone.</summary>
    private void FailPending(Process owner)
    {
        foreach (var (key, entry) in _pending)
            if (ReferenceEquals(entry.Owner, owner) && _pending.TryRemove(key, out _)) entry.Waiter.TrySetResult(null);
        // Its approval requests end with it.
        foreach (var (key, asker) in _approvals)
            if (ReferenceEquals(asker.Owner, owner)) _approvals.TryRemove(key, out _);
    }

    // Each approval request shown on the page, under a name of the app's own that is never reused
    //: the server's raw ids restart with each process, so a card left from an older server
    // could otherwise answer the same id on a newer one. The entry keeps the asking server and its raw id.
    private readonly ConcurrentDictionary<string, (Process Owner, string RawId)> _approvals = new();
    private static int _approvalSeq;

    /// <summary>The request line with its id replaced by the page's name for it.</summary>
    internal static string RenameRequest(string line, string token)
    {
        var node = System.Text.Json.Nodes.JsonNode.Parse(line)!.AsObject();
        node["id"] = token;
        return node.ToJsonString();
    }

    /// <summary>One request and its answer: the "result" (null on an error answer, a closed server or the time limit).</summary>
    private async Task<JsonElement?> CallAsync(Process process, string method, object parameters, int seconds = 60, Action<string>? failed = null)
    {
        var id = Interlocked.Increment(ref _id);
        var waiter = new TaskCompletionSource<JsonElement?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = (process, waiter);
        _errors.TryRemove(id, out _);
        if (!await Queue(process, Json(new { id, method, @params = parameters }))) { _pending.TryRemove(id, out _); return null; }
        var done = await Task.WhenAny(waiter.Task, Task.Delay(TimeSpan.FromSeconds(seconds)));
        _pending.TryRemove(id, out _);
        var result = done == waiter.Task ? waiter.Task.Result : null;
        if (result is null && failed is not null) failed(_errors.TryRemove(id, out var text) ? text : "sem resposta do Codex");
        return result;
    }

    private readonly ConcurrentDictionary<int, string> _errors = new();

    private Task<JsonElement?> CallAsync(string method, object parameters, int seconds = 60, Action<string>? failed = null)
    {
        Process? process; lock (_sync) process = _server;
        return process is null ? Task.FromResult<JsonElement?>(null) : CallAsync(process, method, parameters, seconds, failed);
    }

    // What the page draws; hooks and connector start-up stay here.
    private static readonly HashSet<string> Forwarded =
    [
        "thread/started", "turn/started", "turn/completed", "item/started", "item/completed", "item/agentMessage/delta",
        "error", "warning", "thread/tokenUsage/updated", "thread/compacted", "model/rerouted", "turn/diff/updated",
    ];

    private async Task ReadAsync(Process process)
    {
        try
        {
            while (await process.StandardOutput.ReadLineAsync() is { } line)
            {
                if (line.Length == 0 || line[0] != '{') continue;
                try { Handle(process, line); }
                catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException) { }
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException) { }
        bool mine, wasBusy;
        lock (_sync)
        {
            mine = ReferenceEquals(_server, process);
            wasBusy = mine && _busy;
            if (mine)
            {
                _server = null; _starting = null; _thread = null; _turn = null; _busy = false;
                // Its timers and the continuation that was waiting on it end with it.
                _idle?.Dispose(); _idle = null;
                _stopGuard?.Dispose(); _stopGuard = null;
                if (wasBusy) _epoch++;
            }
        }
        FailPending(process);   // only this server's requests; a newer server's stay waiting
        if (!mine) return;
        try { process.Dispose(); } catch (Exception ex) when (ex is InvalidOperationException) { }   // ended by itself: its handle goes too
        if (wasBusy) { OnError("O Codex parou antes de terminar a resposta."); bool emit; lock (_sync) { emit = !_turnOutcomeSent; _turnOutcomeSent = true; } if (emit) OnTurnOutcome(false); OnRunning(false); }
    }

    private void Handle(Process process, string line)
    {
        using var doc = JsonDocument.Parse(line);
        var root = doc.RootElement;
        var method = root.TryGetProperty("method", out var m) ? m.GetString() : null;
        var hasId = root.TryGetProperty("id", out var id);
        if (method is null)
        {
            // An answer counts only from the server the request was sent to.
            if (!hasId || id.ValueKind != JsonValueKind.Number || !id.TryGetInt32(out var key) || !_pending.TryGetValue(key, out var entry) || !ReferenceEquals(entry.Owner, process)) return;
            var waiter = entry.Waiter;
            if (root.TryGetProperty("result", out var result)) waiter.TrySetResult(result.Clone());
            else
            {
                if (root.TryGetProperty("error", out var error) && error.TryGetProperty("message", out var text)) _errors[key] = text.GetString() ?? "";
                waiter.TrySetResult(null);
            }
            return;
        }
        // A server already replaced or closed: its late events and approval requests do not reach the page; the
        // identity is checked before any request is shown or answered.
        bool live; lock (_sync) live = ReferenceEquals(_server, process);
        if (!live) return;
        if (hasId)
        {
            // The service asks something of the user. Approvals go to the page; the rest is declined here so the turn moves on.
            var extra = method is "item/commandExecution/requestApproval" or "item/fileChange/requestApproval";
            if (extra && SiteGrant is not null) _ = Queue(process, "{\"id\":" + id.GetRawText() + ",\"result\":{\"decision\":\"decline\"}}");
            else if (extra)
            {
                // The card's answer goes only to the server that asked: ids restart with each process, so
                // the page sees a name never reused, mapped back to this server's raw id.
                var token = "a" + Interlocked.Increment(ref _approvalSeq);
                _approvals["\"" + token + "\""] = (process, id.GetRawText());
                OnLine(RenameRequest(line, token));
            }
            // The reader never waits on stdin: it must keep draining stdout.
            else if (method == "item/permissions/requestApproval") _ = Queue(process, "{\"id\":" + id.GetRawText() + ",\"result\":{\"permissions\":{}}}");
            else _ = Queue(process, "{\"id\":" + id.GetRawText() + ",\"error\":{\"code\":-32601,\"message\":\"not supported by this client\"}}");
            return;
        }
        var thread = root.TryGetProperty("params", out var p) && p.ValueKind == JsonValueKind.Object && p.TryGetProperty("threadId", out var t) ? t.GetString() : null;
        string? current; lock (_sync) current = _thread;
        if (thread is not null && current is not null && thread != current) return;      // another conversation's echo
        switch (method)
        {
            case "turn/started":
                var turn = p.GetProperty("turn").GetProperty("id").GetString();
                bool stop; lock (_sync) { if (!ReferenceEquals(_server, process) || _disposed) return; _turn = turn; _turnOutcomeSent = false; stop = _stopWanted; }
                if (stop) Interrupt();
                break;
            case "turn/completed":
                var completedId = p.TryGetProperty("turn", out var turnObj) && turnObj.ValueKind == JsonValueKind.Object &&
                    turnObj.TryGetProperty("id", out var tidEl) ? tidEl.GetString() : null;
                var status = turnObj.ValueKind == JsonValueKind.Object && turnObj.TryGetProperty("status", out var stEl) && stEl.ValueKind == JsonValueKind.String
                    ? stEl.GetString() : null;
                // (item 17): emit explicit outcome ("completed" => true, "failed"/"interrupted" => false, else unknown).
                bool? outcome = status switch { "completed" => true, "failed" or "interrupted" => false, _ => null };
                bool accept, emitOutcome;
                lock (_sync)
                {
                    // (item 9): accept terminal turn/completed only for the live server and active turn.
                    accept = ReferenceEquals(_server, process) && !_disposed && _busy &&
                        (completedId is null || _turn is null || completedId == _turn);
                    if (accept) { _turn = null; _busy = false; _stopWanted = false; _stopGuard?.Dispose(); _stopGuard = null; }
                    emitOutcome = accept && !_turnOutcomeSent;
                    if (emitOutcome) _turnOutcomeSent = true;
                }
                if (!accept) return;
                OnLine(line);
                if (emitOutcome) OnTurnOutcome(outcome);
                OnRunning(false);
                RestartIdle();
                return;
        }
        if (Forwarded.Contains(method)) OnLine(line);
    }

    private void RestartIdle()
    {
        lock (_sync)
        {
            _idle?.Dispose(); _idle = null;
            // The idle close belongs to the server open now: a newer one, or one in a turn, is left alone.
            if (_server is not { } server) return;
            _idle = new System.Threading.Timer(_ => CloseServer(server, () => !_busy), null, TimeSpan.FromMinutes(10), Timeout.InfiniteTimeSpan);
        }
    }

    // ---------------------------------------------------------------- the conversation

    private (string Sandbox, string Approval, object Policy) Permissions() => Mode switch
    {
        "full" => ("danger-full-access", "never", new { type = "dangerFullAccess" }),
        "read-only" => ("read-only", "on-request", new { type = "readOnly" }),
        "untrusted" => ("workspace-write", "untrusted", new { type = "workspaceWrite" }),
        _ => ("workspace-write", "on-request", new { type = "workspaceWrite" }),
    };

    /// <summary>Loads the conversation into the server (a saved one is resumed, otherwise a new one starts).</summary>
    private async Task<bool> EnsureThreadAsync()
    {
        string? loaded; lock (_sync) loaded = _thread;
        if (loaded is not null && loaded == SessionId) return true;
        var (sandbox, approvalPolicy, _) = Permissions();
        var model = Model is { Length: > 0 } ? Model : null;
        string? problem = null;
        // The fixed instructions travel here as JSON, exactly as written, on every launcher.
        var developerInstructions = SiteGrant is null ? BrowserBridge.Instructions : BrowserBridge.SiteText;
        var answer = SessionId is { Length: > 0 } saved
            ? await CallAsync("thread/resume", new { threadId = saved, cwd = Cwd, model, sandbox, approvalPolicy, developerInstructions, excludeTurns = true }, 90, e => problem = e)
            : await CallAsync("thread/start", new { cwd = Cwd, model, sandbox, approvalPolicy, developerInstructions }, 90, e => problem = e);
        if (answer is not { } result || !result.TryGetProperty("thread", out var thread) || !thread.TryGetProperty("id", out var id))
        {
            OnError("O Codex não abriu a conversa: " + (problem ?? "sem resposta"));
            return false;
        }
        // Who pays is confirmed by Codex's own answer before any message goes.
        if (SiteGrant is not null && (result.TryGetProperty("modelProvider", out var by) && by.GetString() == CodexProvider) != SiteKey is not null)
        { OnError("O Codex abriu a conversa com outra forma de pagamento. Nada foi enviado; comece uma conversa nova."); return false; }
        SessionId = id.GetString();
        lock (_sync) _thread = SessionId;
        OnLine(Json(new { method = "thread/started", @params = new { thread = new { id = SessionId } } }));
        return true;
    }

    /// <summary>Permission modes this tab passes to Codex (the selector's list); null means the default one.</summary>
    internal static readonly string[] ModeIds = ["workspace-write", "full", "untrusted", "read-only"];

    /// <summary>
    /// Why a mode, model or effort would not be sent to Codex as is, or null when they are fine. The model
    /// is checked against the models Codex listed (live when the tab opened, otherwise its cache), when it listed any.
    /// </summary>
    internal static string? TurnProblem(string? mode, string? model, string? effort, IReadOnlyCollection<string> knownModels, IReadOnlyCollection<string> knownEfforts)
    {
        if (mode is { Length: > 0 } && !ModeIds.Contains(mode)) return $"O modo de permissão \"{mode}\" não é conhecido. Escolha outro no seletor de permissão e envie de novo.";
        if (!SafeModelId(model)) return "O nome do modelo escolhido não é válido. Escolha outro no seletor de modelo e envie de novo.";
        if (model is { Length: > 0 } && knownModels.Count > 0 && !knownModels.Contains(model)) return $"O modelo \"{model}\" não está na lista do Codex desta conta. Escolha outro no seletor de modelo e envie de novo.";
        // The efforts Codex listed for the model win over the fixed list, which lacks newer ones such as "ultra".
        if (effort is { Length: > 0 } && (knownEfforts.Count > 0 ? !knownEfforts.Contains(effort) : !EffortIds.Contains(effort)))
            return $"O esforço \"{effort}\" não vale para este modelo do Codex. Escolha outro no seletor de esforço e envie de novo.";
        return null;
    }

    private string? TurnProblem()
    {
        Dictionary<string, string[]> live; lock (_sync) live = _liveModels;
        var (mode, model, effort) = (Mode, Model, Effort);
        IReadOnlyCollection<string> models = live.Count > 0 ? live.Keys : Models().Select(m => m.Id).ToArray();
        IReadOnlyCollection<string> efforts = model is { Length: > 0 } && live.TryGetValue(model, out var listed) && listed.Length > 0 ? listed
            : model is { Length: > 0 } ? EffortsOf(model) : [];
        return TurnProblem(mode, model, effort, models, efforts);
    }

    private bool Owns(int epoch) { lock (_sync) return _epoch == epoch; }

    public override void Send(string text, IReadOnlyList<ChatImage> images)
    {
        if (Executable is null) { OnError("O Codex não foi encontrado neste computador. Instale com: npm install -g @openai/codex"); OnRunning(false); return; }
        if (!Directory.Exists(Cwd)) { OnError("A pasta do projeto não existe mais: " + Cwd); OnRunning(false); return; }
        // The turn is reserved before anything is prepared: a second message at the same time (a handoff,
        // /compact, a send) is refused out loud WITHOUT OnRunning(true), leaving running under the active turn (item 16).
        int epoch;
        bool busy, disposed;
        lock (_sync)
        {
            disposed = _disposed;
            busy = _busy;
            if (!disposed && !busy) { _busy = true; _stopWanted = false; }
            epoch = _epoch;
        }
        if (disposed) return;
        if (busy)
        {
            const string msg = "O Codex ainda está respondendo a outra mensagem; esta não foi enviada. Envie de novo quando ele terminar.";
            OnError(msg);
            OnInfo(Json(new { t = "sendRefused", text = msg, busy = true }));
            return;
        }
        // Mode, model and effort checked against the known lists before the server or the fallback starts.
        if (TurnProblem() is { } refused) { OnError(refused); Finish(epoch); return; }
        List<string> paths;
        try { paths = SaveImages(images); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException) { OnError("Não foi possível preparar a imagem anexada."); Finish(epoch); return; }
        lock (_sync) { _idle?.Dispose(); _idle = null; _turnOutcomeSent = false; }
        OnRunning(true);
        _ = Task.Run(async () =>
        {
            var effectiveText = text;
            if (SystemAppendix is { Length: > 0 } sys)
            {
                var key = SessionId ?? "new";
                bool prepend;
                lock (_sync) { prepend = _appendixThread != key; if (prepend) _appendixThread = key; }
                if (prepend) effectiveText = sys.Trim() + "\n\n" + text;
            }
            // After every wait, the send goes on only if nothing (Parar, closing the tab, the server ending) moved the
            // generation on: an older continuation never starts a turn nor ends a newer one.
            if (!_legacy || DateTime.UtcNow - _legacyAt > TimeSpan.FromMinutes(3))
            {
                var started = await EnsureServerAsync(epoch);
                if (!Owns(epoch)) return;
                _legacy = !started; if (_legacy) _legacyAt = DateTime.UtcNow;
            }
            // The site chat only answers with its restricted server: the reserve mode would open every other tool.
            if (_legacy && SiteGrant is not null) { _legacy = false; OnError("O Codex não abriu no modo restrito deste chat. Nada foi enviado."); Finish(epoch); return; }
            if (_legacy) { SendExec(effectiveText, paths, epoch); return; }
            var opened = await EnsureThreadAsync();
            if (!Owns(epoch)) return;
            if (!opened) { Finish(epoch); return; }
            lock (_sync) _appendixThread = SessionId;
            var input = new List<object>();
            foreach (var path in paths) input.Add(new { type = "localImage", path });
            input.Add(new { type = "text", text = effectiveText.Length > 0 ? effectiveText : "Veja a imagem anexada." });
            var (_, approvalPolicy, sandboxPolicy) = Permissions();
            string? problem = null;
            var answer = await CallAsync("turn/start", new
            {
                threadId = SessionId, input, approvalPolicy, sandboxPolicy,
                model = Model is { Length: > 0 } ? Model : null, effort = Effort is { Length: > 0 } ? Effort : null,
            }, 90, e => problem = e);
            if (answer is null && Owns(epoch)) { OnError("O Codex não aceitou a mensagem: " + (problem ?? "sem resposta")); Finish(epoch); }
        });
    }

    /// <summary>Ends the turn reserved under <paramref name="epoch"/>; an older generation's end changes nothing.</summary>
    private void Finish(int epoch)
    {
        bool emit;
        lock (_sync) { if (_epoch != epoch) return; _busy = false; _turn = null; _stopWanted = false; emit = !_turnOutcomeSent; _turnOutcomeSent = true; }
        if (emit) OnTurnOutcome(false);
        OnRunning(false);
        RestartIdle();
    }

    private List<string> SaveImages(IReadOnlyList<ChatImage> images)
    {
        var paths = new List<string>();
        if (images.Count == 0) return paths;
        Directory.CreateDirectory(_attachments);
        // Codex reads the picture from a file; the copies of past messages are not kept for long.
        foreach (var stale in new DirectoryInfo(_attachments).EnumerateFiles("img-*").Where(f => f.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-3)))
            try { stale.Delete(); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        foreach (var image in images)
        {
            var ext = image.MediaType switch { "image/jpeg" => ".jpg", "image/webp" => ".webp", "image/gif" => ".gif", _ => ".png" };
            var path = Path.Combine(_attachments, "img-" + Guid.NewGuid().ToString("N")[..12] + ext);
            File.WriteAllBytes(path, Convert.FromBase64String(image.Data));
            paths.Add(path);
        }
        return paths;
    }

    private void Interrupt()
    {
        string? thread, turn; lock (_sync) { thread = _thread; turn = _turn; }
        if (thread is null || turn is null) return;
        _ = CallAsync("turn/interrupt", new { threadId = thread, turnId = turn }, 10);
    }

    public override void Stop()
    {
        if (_legacy)
        {
            Process? process; lock (_sync) { process = _exec; _exec = null; _busy = false; _turnOutcomeSent = true; }
            if (process is null) return;
            Kill(process);
            OnError("Interrompido.");
            OnTurnOutcome(false);
            OnRunning(false);
            return;
        }
        int epoch;
        lock (_sync) { if (!_busy) return; _stopWanted = true; epoch = _epoch; }
        Interrupt();
        // An interrupt that is not honoured: close the service; the conversation is kept and reopens on the next message.
        // The guard belongs to this turn's generation: a newer turn (or server) is left alone.
        lock (_sync)
        {
            _stopGuard?.Dispose();
            _stopGuard = new System.Threading.Timer(_ =>
            {
                Process? server; bool emit;
                lock (_sync)
                {
                    if (!_busy || _epoch != epoch) return;
                    _epoch++; _busy = false; _stopWanted = false; emit = !_turnOutcomeSent; _turnOutcomeSent = true;
                    server = _server;
                }
                if (server is not null) CloseServer(server);
                OnError("Interrompido.");
                if (emit) OnTurnOutcome(false);
                OnRunning(false);
            }, null, TimeSpan.FromSeconds(8), Timeout.InfiniteTimeSpan);
        }
    }

    public override void Halt()
    {
        Process? exec; bool was, emit;
        // The generation moves on first, so whatever was waiting on the old server drops out.
        lock (_sync) { _epoch++; exec = _exec; _exec = null; was = _busy; _busy = false; _stopWanted = false; emit = was && !_turnOutcomeSent; if (was) _turnOutcomeSent = true; }
        Kill(exec);
        CloseServer();
        if (was) { OnError("Interrompido."); if (emit) OnTurnOutcome(false); OnRunning(false); }
    }

    public override bool Alive { get { lock (_sync) return IsOpen(_server) || IsOpen(_exec); } }
    public override bool Busy { get { lock (_sync) return _busy; } }

    /// <summary>The page's answer to an approval card: allow once, allow for the rest of the conversation, or deny.</summary>
    public override void Permission(string requestId, bool allow, JsonElement? input, string? message)
    {
        if (!Regex.IsMatch(requestId, "^(-?\\d+|\"[\\w.:-]+\")$")) return;
        // A card left from a server that has since closed (Parar, a new model, a crash) answers nothing: the same id
        // on the new server would approve a request the user never saw.
        // The page's name for the card maps back to the asking server and its own raw id.
        if (!_approvals.TryRemove(requestId, out var asked)) return;
        Process? process; lock (_sync) process = _server;
        if (!ReferenceEquals(asked.Owner, process) || !IsOpen(asked.Owner)) return;
        var decision = !allow ? "decline" : message == "session" ? "acceptForSession" : "accept";
        Write(asked.Owner, "{\"id\":" + asked.RawId + ",\"result\":{\"decision\":\"" + decision + "\"}}");
    }

    /// <summary>The info message that tells the page a /compact was refused, echoed with requestId.</summary>
    internal static string CompactRefusedInfo(string text, string? requestId = null, bool busy = true) =>
        Json(new { t = "compactRefused", id = requestId, text, busy });

    /// <summary>Codex's own /compact: the conversation is summarised to free its context.</summary>
    public override void Compact(string? requestId = null)
    {
        if (_legacy || SessionId is null)
        {
            var why = _legacy ? "Compactar não está disponível neste modo do Codex." : "Ainda não há conversa para compactar.";
            OnError(why);
            OnInfo(CompactRefusedInfo(why, requestId, busy: false));
            return;
        }
        // Busy with a turn: refused out loud with correlation id. Only compactRefused is emitted;
        // no Error and no Running(true), so the real turn keeps sole control of Running.
        bool busy, disposed;
        int epoch;
        lock (_sync)
        {
            disposed = _disposed;
            busy = _busy;
            if (!disposed && !busy) { _busy = true; _stopWanted = false; }
            epoch = _epoch;
        }
        if (disposed) return;
        if (busy)
        {
            OnInfo(CompactRefusedInfo("O Codex está respondendo agora; compacte quando ele terminar.", requestId, busy: true));
            return;
        }
        lock (_sync) { _idle?.Dispose(); _idle = null; _turnOutcomeSent = false; }
        OnInfo(Json(new { t = "compactAck", id = requestId, ok = true }));
        OnRunning(true);
        _ = Task.Run(async () =>
        {
            var ready = await EnsureServerAsync(epoch) && Owns(epoch) && await EnsureThreadAsync();
            if (!Owns(epoch)) return;
            if (!ready) { Finish(epoch); return; }
            string? problem = null;
            if (await CallAsync("thread/compact/start", new { threadId = SessionId }, 60, e => problem = e) is null && Owns(epoch))
            {
                OnError("O Codex não compactou a conversa: " + (problem ?? "sem resposta"));
                Finish(epoch);
            }
        });
    }

    /// <summary>The tab was opened: the account's models and efforts, as the service lists them now.</summary>
    public override void Warm()
    {
        // The generation at the call: a Warm still pending after a Halt or Dispose starts no server.
        int epoch; lock (_sync) { if (_disposed) return; epoch = _epoch; }
        _ = Task.Run(() => WarmAsync(epoch));
    }

    private async Task WarmAsync(int epoch)
    {
        if (_legacy || Executable is null) return;
        if (!await EnsureServerAsync(epoch))
        {
            // Only a real failure to start sends the tab to the fallback, not a stop or close meanwhile.
            bool gone; lock (_sync) gone = _disposed || _epoch != epoch;
            if (!gone) { _legacy = true; _legacyAt = DateTime.UtcNow; }
            return;
        }
        if (!Owns(epoch)) return;
        bool busy; lock (_sync) busy = _busy;
        if (!busy) RestartIdle();
        if (await CallAsync("model/list", new { }, 30) is not { } result || !result.TryGetProperty("data", out var data)) return;
        var models = new List<object>();
        foreach (var model in data.EnumerateArray())
        {
            if (model.TryGetProperty("hidden", out var hidden) && hidden.ValueKind == JsonValueKind.True) continue;
            var slug = model.GetProperty("model").GetString();
            var efforts = model.TryGetProperty("supportedReasoningEfforts", out var list)
                ? list.EnumerateArray().Select(e => e.GetProperty("reasoningEffort").GetString()).ToArray() : [];
            models.Add(new
            {
                id = slug, label = model.TryGetProperty("displayName", out var name) ? name.GetString() ?? slug : slug,
                hint = model.TryGetProperty("description", out var d) ? d.GetString() : null, efforts,
                effort = model.TryGetProperty("defaultReasoningEffort", out var de) ? de.GetString() : null,
                isDefault = model.TryGetProperty("isDefault", out var def) && def.ValueKind == JsonValueKind.True,
            });
        }
        // Kept for the check before each turn: the model and effort sent must be ones listed here.
        var known = new Dictionary<string, string[]>(StringComparer.Ordinal);
        foreach (var model in data.EnumerateArray())
            if (model.TryGetProperty("model", out var slug) && slug.GetString() is { Length: > 0 } id)
                known[id] = model.TryGetProperty("supportedReasoningEfforts", out var list) && list.ValueKind == JsonValueKind.Array
                    ? list.EnumerateArray().Select(e => e.TryGetProperty("reasoningEffort", out var r) ? r.GetString() ?? "" : "").Where(e => e.Length > 0).ToArray() : [];
        if (known.Count > 0) lock (_sync) _liveModels = known;
        if (models.Count > 0) OnInfo(Json(new { t = "models", items = models, live = true }));
    }

    /// <summary>The connectors (MCP servers) Codex is set up with, and whether each is signed in.</summary>
    public override void Connectors() => _ = Task.Run(async () =>
    {
        int epoch; lock (_sync) epoch = _epoch;
        if (_legacy || !await EnsureServerAsync(epoch)) { OnInfo(Json(new { t = "connectors", items = Array.Empty<object>(), note = "Indisponível neste modo do Codex." })); return; }
        var result = await CallAsync("mcpServerStatus/list", new { detail = "toolsAndAuthOnly" }, 90);
        var items = new List<object>();
        if (result is { } r && r.TryGetProperty("data", out var data))
            foreach (var server in data.EnumerateArray())
            {
                var auth = server.TryGetProperty("authStatus", out var a) ? a.GetString() : null;
                var tools = server.TryGetProperty("tools", out var t) && t.ValueKind == JsonValueKind.Object ? t.EnumerateObject().Count() : 0;
                items.Add(new { name = server.GetProperty("name").GetString(), status = auth == "notLoggedIn" ? "needs-auth" : tools > 0 ? "connected" : "idle", tools });
            }
        OnInfo(Json(new { t = "connectors", items }));
    });

    // ---------------------------------------------------------------- fallback: one `codex exec` per message

    private void SendExec(string text, List<string> images, int epoch)
    {
        if (!Owns(epoch) || SiteGrant is not null) return;   // stopped while the server was being tried
        var args = new List<string> { "exec" };
        if (SessionId is { Length: > 0 } id) { args.Add("resume"); args.Add(id); }
        args.AddRange(["--json", "--skip-git-repo-check", "-c", "check_for_update_on_startup=false"]);
        // `codex exec` cannot ask before acting: with "ask first" chosen it may only read, and the user is told why.
        if (Mode == "untrusted") OnInfo(Json(new { t = "hint", kind = "err", text = "O Codex está no modo reserva, que não pede aprovação: nesta mensagem ele só pode ler os arquivos." }));
        if (Mode == "full") args.Add("--dangerously-bypass-approvals-and-sandbox");
        else { args.Add("-c"); args.Add("sandbox_mode=" + (Mode is "read-only" or "untrusted" ? "read-only" : "workspace-write")); }
        if (Effort is { Length: > 0 }) { args.Add("-c"); args.Add("model_reasoning_effort=" + Effort); }
        if (Model is { Length: > 0 }) { args.Add("-m"); args.Add(Model); }
        foreach (var image in images) { args.Add("-i"); args.Add(image); }
        Process process;
        try { process = Start(Executable!, args, Cwd); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException) { OnError("Não foi possível iniciar o Codex: " + ex.Message); Finish(epoch); return; }
        bool owned;
        lock (_sync) { owned = _epoch == epoch; if (owned) _exec = process; }
        // Stopped while it was starting: this process belongs to no turn and goes at once.
        if (!owned) { Kill(process); process.Dispose(); return; }
        _ = Task.Run(async () =>
        {
            var errors = new System.Collections.Concurrent.ConcurrentQueue<string>();
            var ended = false;
            bool? execOutcome = null;
            var drain = Task.Run(async () =>
            {
                try
                {
                    while (await process.StandardError.ReadLineAsync() is { } line)
                        if (line.Trim().Length > 0 && !line.Contains("rmcp::", StringComparison.Ordinal)) { errors.Enqueue(line.Length > 400 ? line[..400] : line); while (errors.Count > 6) errors.TryDequeue(out _); }
                }
                catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException) { }
            });
            try
            {
                await process.StandardInput.WriteAsync(text.Length > 0 ? text : "Veja a imagem anexada.");
                process.StandardInput.Close();
                while (await process.StandardOutput.ReadLineAsync() is { } line)
                {
                    if (line.Length == 0 || line[0] != '{') continue;
                    if (line.StartsWith("{\"type\":\"thread.started\"", StringComparison.Ordinal) &&
                        Regex.Match(line, "\"thread_id\":\"([^\"]+)\"") is { Success: true } m) SessionId = m.Groups[1].Value;
                    if (line.StartsWith("{\"type\":\"turn.completed\"", StringComparison.Ordinal)) { ended = true; execOutcome = true; }
                    else if (line.StartsWith("{\"type\":\"turn.failed\"", StringComparison.Ordinal)) { ended = true; execOutcome = false; }
                    OnLine(line);
                }
                await process.WaitForExitAsync();
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException) { }
            // Always waited for, so the tab is never left spinning after a broken pipe.
            try { await drain; } catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException) { }
            bool mine; lock (_sync) { mine = ReferenceEquals(_exec, process); if (mine) { _exec = null; _busy = false; } }
            if (mine && !ended) OnError(errors.Count > 0 ? "O Codex parou: " + string.Join("\n", errors) : "O Codex parou antes de terminar a resposta.");
            if (mine) { OnTurnOutcome(ended ? execOutcome : false); OnRunning(false); }
            process.Dispose();
        });
    }

    // ---------------------------------------------------------------- what Codex keeps on disk

    /// <summary>The models this account may use, as Codex itself last listed them.</summary>
    public static List<ChatChoice> Models()
    {
        var list = new List<ChatChoice>();
        try
        {
            var path = Path.Combine(Home, "models_cache.json");
            if (!File.Exists(path)) return list;
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            foreach (var m in doc.RootElement.GetProperty("models").EnumerateArray())
                if (m.TryGetProperty("slug", out var slug) && (!m.TryGetProperty("visibility", out var v) || v.GetString() == "list"))
                    list.Add(new ChatChoice(slug.GetString()!, m.TryGetProperty("display_name", out var n) ? n.GetString() ?? slug.GetString()! : slug.GetString()!));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or KeyNotFoundException or InvalidOperationException) { }
        return list;
    }

    /// <summary>The effort levels Codex lists for one model (empty when unknown).</summary>
    public static List<string> EffortsOf(string model)
    {
        var list = new List<string>();
        try
        {
            var path = Path.Combine(Home, "models_cache.json");
            if (!File.Exists(path)) return list;
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            foreach (var m in doc.RootElement.GetProperty("models").EnumerateArray())
                if (m.TryGetProperty("slug", out var slug) && slug.GetString() == model && m.TryGetProperty("supported_reasoning_levels", out var levels))
                    foreach (var l in levels.EnumerateArray())
                        if (l.TryGetProperty("effort", out var e) && e.GetString() is { Length: > 0 } name) list.Add(name);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or KeyNotFoundException or InvalidOperationException) { }
        return list;
    }

    /// <summary>The model named in Codex's own settings, when the account may use it.</summary>
    /// <summary>The reasoning effort set in Codex's own configuration, when there is one.</summary>
    public static string? ConfiguredEffort()
    {
        try
        {
            var path = Path.Combine(Home, "config.toml");
            if (!File.Exists(path)) return null;
            foreach (var line in File.ReadLines(path))
            {
                if (line.TrimStart().StartsWith('[')) break;
                if (Regex.Match(line, "^\\s*model_reasoning_effort\\s*=\\s*\"([^\"]+)\"") is { Success: true } m) return m.Groups[1].Value;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return null;
    }

    public static string? ConfiguredModel()
    {
        try
        {
            var path = Path.Combine(Home, "config.toml");
            if (!File.Exists(path)) return null;
            foreach (var line in File.ReadLines(path))
            {
                if (line.TrimStart().StartsWith('[')) break;
                if (Regex.Match(line, "^\\s*model\\s*=\\s*\"([^\"]+)\"") is { Success: true } m) return m.Groups[1].Value;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return null;
    }

    internal static string Home => Environment.GetEnvironmentVariable("CODEX_HOME") is { Length: > 0 } home ? home
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex");

    public override void Dispose()
    {
        // Invalidated before anything is closed: no continuation of this tab acts after it.
        // Permanent: a Warm, a send or a connector list still pending starts no server after this.
        Process? exec; lock (_sync) { _disposed = true; _epoch++; exec = _exec; _exec = null; _busy = false; }
        Kill(exec);
        CloseServer();
    }
}
