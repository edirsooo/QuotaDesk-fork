using System.Globalization;
using System.Text.Json;
using AIUsageMonitor;

namespace QuotaDesk.Desktop;

/// <summary>
/// The quota picture, kept current by the core's own sources: each one watches its files (Codex session logs, Claude's
/// statusLine file, T3 Code's cache) or asks its local server (Antigravity) and says when something changed. Here the
/// changes are gathered into one <see cref="PanelModel"/>, off the screen's thread. Between changes only a slow clock
/// runs: every 5 seconds while the panel is on screen (countdowns, a tool that stopped), once a minute while it is not.
/// </summary>
internal sealed class Board : IDisposable
{
    private TimeSpan _visibleTick = TimeSpan.FromSeconds(5), _hiddenTick = TimeSpan.FromSeconds(60);

    private readonly List<(string Id, string Name, IAgentSource? Source, string? Problem)> _sources = [];
    private readonly System.Threading.Timer _collect, _clock;
    private readonly object _gate = new();
    private int _refreshing, _disposed;
    private bool _visible;

    /// <summary>Whether Claude's card should offer the connection; looked at once a minute at most.</summary>
    internal ConnectOffer Connect { get; } = new(() => Offer(ClaudeConnect.Check), () => DateTime.UtcNow);

    /// <summary>Raised on a thread of the pool each time the picture was gathered again.</summary>
    public event Action<PanelModel>? Updated;

    public PanelModel Current { get; private set; } = new([], DateTimeOffset.Now);

    public Board()
    {
        _collect = new System.Threading.Timer(_ => Collect());
        _clock = new System.Threading.Timer(_ => Request(0));
        Add("codex", "Codex e Work", () => new CodexAgent());
        Add("claude", "Claude Code", ClaudeSource);
        Add("antigravity", "Antigravity", () => new AntigravityAgent());
        Collect();
        _clock.Change(_hiddenTick, _hiddenTick);
        // The first reading of each tool (Codex asks its app server unless the session log already has the limits).
        _ = Task.Run(() => RefreshAsync(false));
    }

    /// <summary>
    /// A picture that never changes, for the app opened over a folder of sample data ("--home"): no source is created,
    /// so nothing is watched, asked or opened.
    /// </summary>
    public static Board Fixed(PanelModel model) => new(model);

    private readonly PanelModel? _fixed;

    private Board(PanelModel model)
    {
        _collect = new System.Threading.Timer(_ => Collect());
        _clock = new System.Threading.Timer(_ => { });
        _fixed = model;
        Current = model;
    }

    /// <summary>Gathers the picture again soon (the quota group shown on Antigravity's card changed).</summary>
    public void CollectSoon() => Request(0);

    private void Add(string id, string name, Func<IAgentSource> create)
    {
        try
        {
            var source = create();
            source.Changed += () => Request(150);
            _sources.Add((id, name, source, null));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // One tool that cannot start does not take the other cards with it.
            ErrorLog.Write($"{name}: não iniciou", ex);
            _sources.Add((id, name, null, ex.Message));
        }
    }

    /// <summary>Several notices in a row (a log being written) become one gathering.</summary>
    private void Request(int delayMs)
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        try { _collect.Change(delayMs, Timeout.Infinite); } catch (ObjectDisposedException) { }
    }

    private void Collect()
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        PanelModel model;
        if (_fixed is not null)
        {
            try { Updated?.Invoke(_fixed with { Refreshing = Volatile.Read(ref _refreshing) > 0 }); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { ErrorLog.Write("Painel: atualização", ex); }
            return;
        }
        lock (_gate)
        {
            var now = DateTimeOffset.Now;
            var agents = new List<AgentStatus>(_sources.Count);
            foreach (var (id, name, source, problem) in _sources)
            {
                try
                {
                    if (source is null) { agents.Add(Missing(id, name, problem ?? "indisponível")); continue; }
                    var status = source.GetStatus(now);
                    // A window whose renewal time passed waits for a new reading, as in the Windows panel.
                    agents.Add(status with { Quota = status.Quota.WithRenewals(now) });
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    ErrorLog.Write($"{name}: leitura", ex);
                    agents.Add(Current.Agents.FirstOrDefault(a => a.Id == id) ?? Missing(id, name, ex.Message));
                }
            }
            model = new PanelModel(agents, now) { Refreshing = Volatile.Read(ref _refreshing) > 0, OfferClaudeConnect = OfferConnect() };
            Current = model;
        }
        try { Updated?.Invoke(model); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { ErrorLog.Write("Painel: atualização", ex); }
    }

    /// <summary>Behind the door that asks for the secret; the linked source alone answers any local program.</summary>
    internal static IAgentSource ClaudeSource() => new ClaudeReceiver();

    private static AgentStatus Missing(string id, string name, string problem) =>
        new(id, name, ActivityState.Unknown, false, problem, "", ProviderSnapshot.Unavailable(name, problem));

    private bool OfferConnect() => !OperatingSystem.IsWindows() && Connect.Look();

    /// <summary>The answer kept for a minute, until somebody says it changed (<see cref="Forget"/>). Any thread.</summary>
    internal sealed class ConnectOffer(Func<bool> look, Func<DateTime> clock)
    {
        private readonly object _gate = new();
        private DateTime _at;
        private bool _offer;
        private int _version;

        public bool Look()
        {
            int version;
            lock (_gate)
            {
                if ((clock() - _at).TotalSeconds < 60) return _offer;
                version = _version;
            }
            var offer = look();
            lock (_gate)
                // Forgotten while it looked: this answer may already be old, so the next gathering looks again.
                if (version == _version) (_at, _offer) = (clock(), offer);
            return offer;
        }

        internal int Version { get { lock (_gate) return _version; } }

        public void Forget()
        {
            lock (_gate) { _version++; _at = default; }
        }
    }

    /// <summary>
    /// 01/12/2026: the look at Claude's settings runs inside the gathering, which is called when the app starts and then
    /// on the timer's thread, where an exception ends the whole app. A settings file the check did not foresee costs
    /// the offer (and one entry in the log per minute, the pace of the look), never the panel.
    /// </summary>
    internal static bool Offer(Func<ClaudeConnect.Status> check)
    {
        try { return check().State != ClaudeConnect.State.Connected; }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ErrorLog.Write("Claude: conferência dos ajustes", ex);
            return false;
        }
    }

    /// <summary>After the user connected or disconnected Claude Code: look at the settings again on the next gathering.</summary>
    public void ConnectionChanged()
    {
        Connect.Forget();   // its own lock: the screen never waits for a gathering
        Request(0);
    }

    /// <summary>The panel went on or off screen: the sources and the clock slow down while nobody is looking.</summary>
    public void SetVisible(bool visible)
    {
        if (_visible == visible || Volatile.Read(ref _disposed) != 0) return;
        _visible = visible;
        if (_fixed is not null) return;
        foreach (var (_, _, source, _) in _sources) source?.SetForeground(visible);
        var tick = visible ? _visibleTick : _hiddenTick;
        try { _clock.Change(tick, tick); } catch (ObjectDisposedException) { }
        if (!visible) return;
        Request(0);
        _ = Task.Run(() => RefreshAsync(false));
    }

    /// <summary>Changes the slow refresh clock (called by the settings module). Clamped to safe bounds.</summary>
    public void SetIntervals(TimeSpan visible, TimeSpan hidden)
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        _visibleTick = TimeSpan.FromSeconds(Math.Clamp(visible.TotalSeconds, 2, 300));
        _hiddenTick = TimeSpan.FromSeconds(Math.Clamp(hidden.TotalSeconds, 10, 3600));
        if (_fixed is not null) return;
        var tick = _visible ? _visibleTick : _hiddenTick;
        try { _clock.Change(tick, tick); } catch (ObjectDisposedException) { }
    }

    /// <summary>"Atualizar agora": every tool is asked again, whatever it read last.</summary>
    public void RefreshNow() => _ = Task.Run(() => RefreshAsync(true));

    private async Task RefreshAsync(bool force)
    {
        if (force) { Interlocked.Increment(ref _refreshing); Request(0); }
        try
        {
            var all = Task.WhenAll(_sources.Where(s => s.Source is not null).Select(async s =>
            {
                try { await s.Source!.RefreshQuotaAsync(force); }
                catch (Exception ex) when (ex is not OutOfMemoryException) { ErrorLog.Write($"{s.Name}: atualização", ex); }
            }));
            // The button stops spinning its colour after a while even when a tool takes long to answer.
            await Task.WhenAny(all, Task.Delay(TimeSpan.FromSeconds(force ? 20 : 90)));
        }
        finally
        {
            if (force) Interlocked.Decrement(ref _refreshing);
            Request(0);
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _clock.Dispose();
        _collect.Dispose();
        foreach (var (_, name, source, _) in _sources)
        {
            try { source?.Dispose(); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { ErrorLog.Write($"{name}: encerramento", ex); }
        }
    }

    // ---------------------------------------------------------------- sample data (the modes without a window)

    /// <summary>
    /// The picture read from another folder in place of the user's own, only from its files: no program is started or
    /// asked, no port is opened and nothing is saved (as the Probe does with its own "--home"). The clock is the one
    /// given, or the "agora" written in the folder's quotadesk-exemplo.json, so sample data never ages.
    /// </summary>
    public static async Task<PanelModel> SampleAsync(string home, DateTimeOffset? clock)
    {
        HostSystem.ReadOnly = true;
        HostSystem.FilesOnly = true;
        HostSystem.HomeOverride = Path.GetFullPath(home);
        var sample = ReadSample(Path.Combine(HostSystem.HomeOverride, "quotadesk-exemplo.json"));
        var now = clock ?? sample.Clock ?? DateTimeOffset.Now;
        var agents = new List<AgentStatus>();

        using (var codex = new CodexAgent())
        {
            codex.ReadLogsNow(now);
            agents.Add(codex.GetStatus(now));
        }

        // Claude: the files only. The live integration also opens the local port of the hooks, which a look must not do.
        agents.Add(new AgentStatus("claude", "Claude Code", ActivityState.Idle, false, "nenhuma sessão ativa",
            "hooks do Claude Code · não lidos nos dados de exemplo", ClaudeQuota.Read(now)));

        using (var antigravity = new AntigravityAgent())
        {
            // The agent starts its own first look when created; a look asked meanwhile waits for it and then gives up.
            var answered = false;
            antigravity.Changed += () => answered = true;
            for (var attempt = 0; attempt < 3 && !answered; attempt++) await antigravity.RefreshQuotaAsync(true);
            agents.Add(antigravity.GetStatus(now));
        }

        for (var i = 0; i < agents.Count; i++)
        {
            var agent = agents[i] with { Quota = agents[i].Quota.WithRenewals(now) };
            // Sample folders may say what each tool is doing, to show the states without the tools running.
            // A tool said to be open has a current reading: without this, Antigravity's saved numbers would always be
            // drawn as "closed app, old reading" (in sample mode nobody asks its local server).
            if (sample.States.TryGetValue(agent.Id, out var state))
                agent = agent with
                {
                    State = state, StateEstimated = false,
                    Quota = state == ActivityState.Unknown ? agent.Quota : agent.Quota with { Stale = false, Error = null }
                };
            agents[i] = agent;
        }
        return new PanelModel(agents, now);
    }

    private static (DateTimeOffset? Clock, Dictionary<string, ActivityState> States) ReadSample(string file)
    {
        var states = new Dictionary<string, ActivityState>(StringComparer.Ordinal);
        DateTimeOffset? clock = null;
        try
        {
            if (!File.Exists(file)) return (null, states);
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return (null, states);
            if (root.TryGetProperty("agora", out var value) && value.ValueKind == JsonValueKind.String &&
                DateTimeOffset.TryParse(value.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at)) clock = at;
            if (root.TryGetProperty("estados", out var list) && list.ValueKind == JsonValueKind.Object)
                foreach (var entry in list.EnumerateObject())
                    if (entry.Value.ValueKind == JsonValueKind.String)
                        states[entry.Name] = entry.Value.GetString() switch
                        {
                            "trabalhando" => ActivityState.Working, "aguardando" => ActivityState.Waiting, "ocioso" => ActivityState.Idle, _ => ActivityState.Unknown
                        };
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { }
        return (clock, states);
    }
}
