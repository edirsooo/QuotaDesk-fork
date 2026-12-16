using System.Globalization;
using System.Text.Json;

namespace AIUsageMonitor;

/// <summary>How a service's balance reaches the app.</summary>
internal enum CreditKind
{
    /// <summary>The service's official MCP connection, authorized by the user's own login (Magnific, Higgsfield).</summary>
    Mcp,
    /// <summary>No official balance connection: the number is read from the service's page open in the Central.</summary>
    Page,
    /// <summary>An API key the user pastes (ElevenLabs); its page in the Central is read too when there is no key.</summary>
    ApiKey
}

/// <param name="Short">Letters of the drawn tile when the service has no logo file.</param>
/// <param name="ShownByDefault">On the Criativos card until the user says otherwise.</param>
internal sealed record CreditService(string Id, string Name, CreditKind Kind, string Url, Color Accent, string Short, bool ShownByDefault = true);

internal static class CreditChoice
{
    /// <summary>Every service the app knows, in card order. The Central's Criativos menu lists the same sites.</summary>
    public static readonly IReadOnlyList<CreditService> Catalog =
    [
        new("magnific", "Magnific", CreditKind.Mcp, "https://www.magnific.com/", Color.FromArgb(255, 92, 168), "M"),
        new("higgsfield", "Higgsfield", CreditKind.Mcp, "https://higgsfield.ai/", Color.FromArgb(200, 240, 60), "H"),
        new("flow", "Flow", CreditKind.Page, "https://flow.google.com/", Color.FromArgb(138, 180, 255), "F"),
        new("elevenlabs", "ElevenLabs", CreditKind.ApiKey, "https://elevenlabs.io/app", Color.FromArgb(217, 201, 255), "II"),
        new("heygen", "HeyGen", CreditKind.Page, "https://app.heygen.com/", Color.FromArgb(117, 214, 246), "HG"),
        new("suno", "Suno", CreditKind.Page, "https://suno.com/create", Color.FromArgb(255, 161, 128), "S"),
        new("firefly", "Adobe Firefly", CreditKind.Page, "https://firefly.adobe.com/", Color.FromArgb(255, 112, 92), "Ff"),
        new("kling", "Kling", CreditKind.Page, "https://app.klingai.com/global/", Color.FromArgb(120, 230, 170), "K", false),
        new("runway", "Runway", CreditKind.Page, "https://app.runwayml.com/", Color.FromArgb(225, 228, 236), "R", false),
        new("leonardo", "Leonardo", CreditKind.Page, "https://app.leonardo.ai/", Color.FromArgb(190, 140, 255), "L", false),
    ];

    public static readonly IReadOnlyList<string> All = Catalog.Select(s => s.Id).ToList();
    /// <summary>The services read through their own authorized connection.</summary>
    public static readonly IReadOnlyList<string> Connected = Catalog.Where(s => s.Kind == CreditKind.Mcp).Select(s => s.Id).ToList();
    public static readonly IReadOnlyList<string> ApiKeys = Catalog.Where(s => s.Kind == CreditKind.ApiKey).Select(s => s.Id).ToList();

    private static HashSet<string>? _shown;
    private static IReadOnlyList<string> _options = Compute();
    /// <summary>The services on the card (and walked by the wheel), in catalog order.</summary>
    public static IReadOnlyList<string> Options => _options;
    /// <summary>The user's choice, or null while the defaults apply.</summary>
    public static List<string>? ShownSetting => _shown?.ToList();
    public static bool IsShown(string id) => _options.Contains(id);

    private static HashSet<string>? _inCentral;
    /// <summary>The service's logo is at the top of the Central: its own choice, apart from the card's.</summary>
    public static bool InCentral(string id) => _inCentral?.Contains(id) ?? Service(id).ShownByDefault;
    /// <summary>The user's choice, or null while the defaults apply; an empty list means none.</summary>
    public static List<string>? CentralSetting => _inCentral is { } set ? All.Where(set.Contains).ToList() : null;
    public static event Action? CentralChanged;

    public static void LoadCentral(IEnumerable<string>? ids) => _inCentral = ids?.Where(All.Contains).ToHashSet();

    /// <summary>Shows or hides a service at the top of the Central. False when it could not be saved (nothing changed then).</summary>
    public static bool SetInCentral(string id, bool shown)
    {
        if (!All.Contains(id) || InCentral(id) == shown) return true;
        var before = _inCentral;
        _inCentral = All.Where(x => x == id ? shown : InCentral(x)).ToHashSet();
        if (Persist is { } persist && !persist()) { _inCentral = before; return false; }
        CentralChanged?.Invoke();
        return true;
    }

    public static string Selected { get; set; } = "magnific";
    public static int Index => Math.Max(0, _options.ToList().IndexOf(Selected));
    public static string Label => Name(Selected);
    public static CreditService Service(string id) => Catalog.FirstOrDefault(s => s.Id == id) ?? Catalog[0];
    public static string Name(string id) => Service(id).Name;
    public static CreditKind Kind(string id) => Service(id).Kind;
    public static event Action? Changed;
    /// <summary>The list of services on the card changed (to be saved).</summary>
    public static event Action? ShownChanged;

    private static IReadOnlyList<string> Compute()
    {
        var list = Catalog.Where(s => _shown?.Contains(s.Id) ?? s.ShownByDefault).Select(s => s.Id).ToList();
        return list.Count > 0 ? list : [Catalog[0].Id];
    }

    /// <summary>Loads the saved choice (null = defaults) without announcing it.</summary>
    public static void LoadShown(IEnumerable<string>? ids)
    {
        _shown = ids?.Where(All.Contains).ToHashSet();
        if (_shown is { Count: 0 }) _shown = null;
        _options = Compute();
        if (!_options.Contains(Selected)) Selected = _options[0];
    }

    /// <summary>
    /// Writes the shown services and the selection together (set by the app). False when the file could not be
    /// written: <see cref="SetShown"/> then puts both back as they were.
    /// </summary>
    public static Func<bool>? Persist { get; set; }

    /// <summary>Shows or hides a service. False when the change could not be saved (nothing changed then).</summary>
    public static bool SetShown(string id, bool shown)
    {
        var shownBefore = _shown;
        var optionsBefore = _options;
        var selectedBefore = Selected;
        var set = _shown is { } s ? new HashSet<string>(s) : _options.ToHashSet();
        if (shown) set.Add(id);
        else if (set.Count > 1) set.Remove(id);
        _shown = set;
        _options = Compute();
        if (!_options.Contains(Selected)) Selected = _options[0];
        // Saved before anyone is told: a failed write never leaves a service on the card, nor a
        // selection in Configurações, that the settings file does not have.
        if (Persist is { } persist && !persist())
        {
            (_shown, _options, Selected) = (shownBefore, optionsBefore, selectedBefore);
            return false;
        }
        ShownChanged?.Invoke();
        if (Selected != selectedBefore) Changed?.Invoke();
        return true;
    }

    public static void Step(int step)
    {
        Selected = _options[((Index + step) % _options.Count + _options.Count) % _options.Count];
        Changed?.Invoke();
    }
}

internal sealed record CreditCycleSettings
{
    public double? Allowance { get; init; }
    public DateTimeOffset? StartsAt { get; init; }
    public DateTimeOffset? ResetsAt { get; init; }
    // A combined wallet cannot measure subscription usage unless the user confirms its contents.
    public bool BalanceIsCycleOnly { get; init; }
    public bool RepeatMonthly { get; init; }

    public (DateTimeOffset? Start, DateTimeOffset? End) Period(DateTimeOffset now)
    {
        if (!RepeatMonthly || StartsAt is null || ResetsAt is not { } anchor || anchor > now)
            return (StartsAt, ResetsAt);
        // Always derive from the original renewal date: Jan 31 -> Feb 28 -> Mar 31.
        var months = Math.Max(0, (now.Year - anchor.Year) * 12 + now.Month - anchor.Month);
        if (anchor.AddMonths(months) <= now) months++;
        return (anchor.AddMonths(months - 1), anchor.AddMonths(months));
    }
}

internal sealed record CreditReading(CreditBalanceFacts Facts, DateTimeOffset At);

/// <summary>The last balance query of one service: running now, when it last worked, when it last failed and why.</summary>
internal sealed record CreditCheck(bool Running, DateTimeOffset? OkAt, DateTimeOffset? FailedAt, string? Reason)
{
    public bool LastFailed => FailedAt is { } failed && (OkAt is null || failed > OkAt);
}

/// <summary>What a query asked for one service did.</summary>
internal enum CreditRefreshResult { Updated, Failed, AlreadyRunning, NotAvailable }

internal static class CreditProjection
{
    /// <summary>
    /// The cycle dates the service gave. A reading saved before that day may have the history's cycle start
    /// without a renewal: one calendar month after it. A monthly cycle that already ended moves on one month at a time
    /// (Rolled: waiting for the refill to show up), instead of vanishing from the card.
    /// </summary>
    public static (DateTimeOffset? Start, DateTimeOffset? End, bool Rolled) ServiceDates(CreditBalanceFacts f, DateTimeOffset now)
    {
        DateTimeOffset? start = f.StartsAt, end = f.ResetsAt;
        if (end is null && start is { } known && f.CycleSource is not null) end = known.AddMonths(1);
        if (start is { } s && end is { } e && e > s && e - s <= TimeSpan.FromDays(40) && now >= e)
        {
            // From the refill itself when known: a start already rolled would slip the day.
            var (from, until) = CreditHistory.Roll(f.CycleAnchor ?? s, now);
            return (from, until, true);
        }
        return (start, end, f.AwaitingRefill);
    }

    public static ProviderSnapshot Snapshot(string id, CreditReading reading, CreditCycleSettings settings, DateTimeOffset now)
    {
        var f = reading.Facts;
        var total = f.TotalPlan is > 0 ? f.TotalPlan : settings.Allowance;
        // A provider's spent counter has priority. Never subtract top-ups from the subscription allowance.
        var estimated = f.Spent is null;
        double? spent = f.Spent;
        var (serviceStart, serviceEnd, rolled) = ServiceDates(f, now);
        // Higgsfield's transactions cover the whole wallet, including bonus-funded work.
        // Reconcile at projection time so saved readings also use the current balance.
        var history = id == "higgsfield" && f.CycleSource is not null && f.Spent is not null && f.TotalPlan is > 0;
        var minimum = history && f.HasExtraCredits;
        if (history && !f.Unconfirmed && !rolled)
        {
            var net = Math.Round(f.TotalPlan!.Value - f.Available, 2);
            spent = net < 0 || (minimum && net == 0) ? null : net;
            estimated = minimum || spent != f.Spent;
        }
        else if (history && spent > total)
            spent = null; // A previous cycle's wallet total is not a monthly usage reading.
        else if (spent is null && total is > 0 && settings.BalanceIsCycleOnly && !f.HasExtraCredits)
            spent = Math.Max(0, total.Value - f.Available);
        var configured = settings.Period(now);
        var serviceEstimated = f.ResetEstimated || rolled || (f.ResetsAt is null && serviceEnd is not null);
        // A renewal typed in the dialog beats an estimate while it is still ahead; the service's start stays.
        var manualEnd = configured.End is { } typed && typed > now ? typed : (DateTimeOffset?)null;
        var useManualEnd = manualEnd is not null && (serviceEnd is null || serviceEstimated);
        var end = useManualEnd ? manualEnd : serviceEnd ?? configured.End;
        // A start typed with that renewal is the cycle typed: the service's start only fills a start left empty.
        var start = useManualEnd && configured.Start is { } typedStart && typedStart < end ? typedStart
            : serviceStart is { } ss && (end is null || ss < end) ? ss : configured.Start;
        var manualDates = serviceStart is null || serviceEnd is null || useManualEnd;
        var validCycle = start is { } s && end is { } e && e > s && s <= now;
        var expired = validCycle && end <= now;
        var beforeCycle = validCycle && reading.At < start;
        var stale = now - reading.At > TimeSpan.FromMinutes(12) || reading.At > now.AddMinutes(1) || expired || beforeCycle;
        string N(double n) => CreditFigures.N(n);
        var pt = CultureInfo.GetCultureInfo("pt-BR");
        string D(DateTimeOffset d) => d.LocalDateTime.ToString("dd/MM/yyyy HH:mm", pt);
        // The card shows only the figures; this note goes to the hover details, one fact per line with its origin.
        var service = f.CycleSource is { } cs ? $"serviço, {cs}" : "serviço";
        // Inherited from an earlier reading: shown, never as if it had been read now.
        // so is the usage of a cycle that moved on a month while the refill has not shown up yet.
        var old = (f.Unconfirmed || rolled) && f.Spent is not null;
        if (f.Unconfirmed) service = "última leitura conhecida; não confirmado agora";
        var fromService = serviceStart is not null && start == serviceStart;
        var renewSource = useManualEnd || serviceEnd is null
            ? settings.RepeatMonthly ? "configuração sua, repetição mensal" : "configuração sua"
            : rolled ? "estimativa: um mês depois do ciclo anterior; aguardando a recarga"
            : serviceEstimated ? (f.CycleSource is not null ? "estimativa: um mês depois da última recarga do plano" : "estimativa") : service;
        var lines = new List<string> { $"Disponíveis: {N(f.Available)} (serviço)" };
        if (total is > 0) lines.Add($"Franquia do ciclo: {N(total.Value)} ({(f.TotalPlan is > 0 ? service : "configuração sua")})");
        else lines.Add("Franquia do ciclo: não informada pelo serviço; configure pelo botão direito.");
        if (spent is { } used) lines.Add($"Usados no ciclo: {(estimated || old ? "~" : "")}{N(used)} ({(estimated ? "estimativa: franquia − saldo" : service)})");
        if (f.Plan is { Length: > 0 }) lines.Add($"Plano: {f.Plan} (serviço; não define a franquia)");
        if (start is { } s0) lines.Add($"Início do ciclo: {D(s0)} ({(fromService ? rolled ? "estimativa: ciclo anterior + 1 mês" : service : "configuração sua")})");
        if (end is { } e0) lines.Add($"Renovação: {D(e0)} ({renewSource})");
        if (rolled) lines.Add("Ciclo renovado pela estimativa: aguardando a nova recarga aparecer no serviço.");
        if (f.PlanRenewsAt is { } plan) lines.Add($"Plano renova em {plan.LocalDateTime.ToString("dd/MM/yyyy", pt)} (serviço; não é a renovação dos créditos)");
        if (history && !old && estimated)
            lines.Add($"Gasto líquido no histórico da carteira: {N(f.Spent!.Value)}. Pode incluir gastos fora da franquia.");
        if (minimum && !old && spent is not null)
            lines.Add("Com extras, franquia menos saldo indica o mínimo usado do plano.");
        if (f.HasExtraCredits) lines.Add("Há créditos extras ou avulsos: o saldo total não equivale à franquia.");
        if (!validCycle) lines.Add("Sem início e renovação do ciclo: a folga não é calculada.");
        if (expired) lines.Add("Ciclo encerrado: confirme as novas datas; o uso é preservado até lá.");
        if (beforeCycle) lines.Add("Leitura anterior ao ciclo configurado; aguardando saldo novo.");
        if (spent is null && total is > 0 && !history) lines.Add("Uso desconhecido: confirme nas configurações que o saldo não inclui extras para estimar pelo saldo.");
        var note = string.Join("\n", lines);
        List<LimitWindow> windows = [];
        if (spent is { } consumed && total is > 0)
        {
            windows.Add(new LimitWindow(validCycle && end - start > TimeSpan.FromDays(35) ? "Ciclo" : "Mensal", Math.Clamp(consumed / total.Value * 100, 0, 100),
                validCycle ? end : null, WindowKind.Monthly, manualDates || serviceEstimated,
                validCycle ? null : "configure o ciclo da assinatura") { StartsAt = validCycle && !old && !minimum ? start : null, Waiting = old });
        }
        var source = CreditChoice.Kind(id) == CreditKind.ApiKey ? "API oficial · consulta da assinatura" : "MCP oficial · consulta de saldo";
        return new(CreditChoice.Name(id), windows, reading.At, Source: source, Stale: stale, Note: note)
            { Credits = new CreditFigures(f.Available, total, spent, estimated) { AllowanceManual = total is not null && f.TotalPlan is not > 0, UsedUnconfirmed = old, UsedMinimum = minimum && !old }, Plan = f.Plan, RenewsAt = validCycle ? end : null };
    }
}

/// <summary>
/// Every creative subscription shares one character: Magnific and Higgsfield by their own MCP authorization,
/// ElevenLabs by an API key, and the rest from their pages open in the Central. Balance polls never call generation tools.
/// </summary>
internal sealed class CreativeCreditsAgent : IAgentSource
{
    public string Id => "creative";
    public event Action? Changed;
    private readonly string _root;
    private readonly Dictionary<string, CreditMcpClient> _clients;
    private readonly Dictionary<string, CreditCycleSettings> _cycles = [];
    private readonly Dictionary<string, CreditReading> _readings = [];
    private readonly Dictionary<string, string> _errors = [];
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly CancellationTokenSource _stop = new();
    private readonly object _sync = new();
    private DateTimeOffset _lastPoll;
    private readonly string _flowPath;
    private readonly Action _flowChanged;
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(20) };
    // Per service: a query running now, and the outcome of the last ones (shown in the credits dialog).
    private readonly HashSet<string> _running = [];
    private readonly Dictionary<string, (DateTimeOffset? Ok, DateTimeOffset? Failed, string? Reason)> _checks = [];
    private int _polling;

    /// <summary>Self-tests: reads a balance by API key without the network.</summary>
    internal Func<string, CancellationToken, Task<CreditBalanceFacts>>? ReadKeyOverride;
    /// <summary>Previews and self-tests: whether an official connection counts as authorized.</summary>
    internal Func<string, bool>? ConnectedOverride;

    public CreativeCreditsAgent(string? storageRoot = null, bool poll = true)
    {
        _root = storageRoot ?? Path.Combine(ClaudeIntegration.DataDirectory, "credits");
        _clients = CreditChoice.Connected.ToDictionary(id => id, id => new CreditMcpClient(id, _root));
        _flowPath = Path.Combine(_root, "flow-reading.json");
        _flowChanged = () => Changed?.Invoke();
        FlowCredits.Changed += _flowChanged;
        PageCredits.Changed += _flowChanged;
        foreach (var id in CreditChoice.All)
        {
            var cycle = Load<CreditCycleSettings>(id + "-cycle.json");
            _cycles[id] = ValidCycle(cycle) ? cycle! : new();
            if (CreditChoice.Kind(id) != CreditKind.Page && Load<CreditReading>(id + "-reading.json") is { Facts: { } facts } reading &&
                ValidAmount(facts.Available) && (facts.TotalPlan is null || ValidAmount(facts.TotalPlan.Value)) &&
                (facts.Spent is null || ValidAmount(facts.Spent.Value)) && reading.At <= DateTimeOffset.UtcNow.AddMinutes(1))
            { _readings[id] = reading; _errors[id] = "Última leitura salva; aguardando nova consulta."; }
        }
        if (poll) _ = PollAsync();
    }

    private static bool ValidAmount(double n) => double.IsFinite(n) && n >= 0;
    private static bool ValidCycle(CreditCycleSettings? cycle) => cycle is not null &&
        (cycle.Allowance is null || ValidAmount(cycle.Allowance.Value) && cycle.Allowance > 0) &&
        ((cycle.StartsAt is null && cycle.ResetsAt is null) ||
         (cycle.StartsAt is { } start && cycle.ResetsAt is { } end && end > start));

    public CreditCycleSettings GetCycle(string id) { lock (_sync) return _cycles[id]; }
    public bool IsConnected(string id) => CreditChoice.Kind(id) switch
    {
        CreditKind.Mcp => McpConnected(id),
        CreditKind.ApiKey => HasApiKey(id) || PageCredits.Load(id, _root) is not null,
        _ => id == "flow" ? FlowCredits.Load(_flowPath) is not null : PageCredits.Load(id, _root) is not null
    };
    public bool HasApiKey(string id) => ApiKeyStore.Has(_root, id);
    private bool McpConnected(string id) => ConnectedOverride?.Invoke(id) ?? _clients[id].IsConnected;

    /// <summary>The service can be asked for its balance from here (an authorized connection or a saved key).</summary>
    public bool CanQuery(string id) => CreditChoice.Kind(id) switch
    {
        CreditKind.Mcp => McpConnected(id),
        CreditKind.ApiKey => HasApiKey(id),
        _ => false
    };

    public CreditCheck Check(string id)
    {
        lock (_sync)
        {
            var (ok, failed, reason) = _checks.TryGetValue(id, out var c) ? c : default;
            return new(_running.Contains(id), ok, failed, reason);
        }
    }

    /// <summary>Previews: a query outcome without querying.</summary>
    internal void SetCheck(string id, DateTimeOffset? ok, DateTimeOffset? failed, string? reason)
    {
        lock (_sync)
        {
            _checks[id] = (ok, failed, reason);
            if (ok is not null && (failed is null || ok > failed)) _errors.Remove(id);
        }
    }

    private void RecordCheck(string id, bool ok, string? reason = null)
    {
        lock (_sync)
        {
            var (lastOk, lastFailed, lastReason) = _checks.TryGetValue(id, out var c) ? c : default;
            _checks[id] = ok ? (DateTimeOffset.Now, lastFailed, lastReason) : (lastOk, DateTimeOffset.Now, reason);
        }
    }

    private string PageStatus(string id)
    {
        var name = CreditChoice.Name(id);
        return PageCredits.Load(id, _root) is { } page
            ? $"Lido na página do {name} · saldo {CreditFigures.N(page.Available)}" + (page.Total is { } t ? $" de {CreditFigures.N(t)}" : "") +
              $" · leitura {page.At.LocalDateTime:dd/MM HH:mm}" + (page.ResetsAt is { } reset ? $" · renova em {reset.LocalDateTime:dd/MM}" : "") +
              $". Atualiza sempre que a aba {name} da Central mostra o saldo."
            : $"Ainda sem leitura. Abra a aba {name} na Central, entre na conta e deixe visível a parte da página onde aparecem os créditos.";
    }

    public string StatusText(string id)
    {
        if (CreditChoice.Kind(id) == CreditKind.Page && id != "flow") return PageStatus(id);
        if (CreditChoice.Kind(id) == CreditKind.ApiKey)
            lock (_sync)
            {
                if (!HasApiKey(id)) return "Sem chave da API: cole no campo acima (permissão User → Read). " +
                    (PageCredits.Load(id, _root) is null ? "Ou abra a aba ElevenLabs na Central para ler o saldo da página." : PageStatus(id));
                var status = "Chave da API salva";
                if (_readings.TryGetValue(id, out var r)) status += $" · saldo {CreditFigures.N(r.Facts.Available)}" + (r.Facts.TotalPlan is { } t ? $" de {CreditFigures.N(t)}" : "") + $" · leitura {r.At.LocalDateTime:dd/MM HH:mm}";
                if (_errors.TryGetValue(id, out var error)) status += ". " + error;
                return status;
            }
        if (id == "flow")
            return FlowCredits.Load(_flowPath) is { } flow
                ? $"Lido na página do Flow · saldo {flow.Available:N0} · leitura {flow.At.LocalDateTime:dd/MM HH:mm}" +
                  (flow.ResetsAt is { } reset ? $" · renova em {reset.LocalDateTime:dd/MM HH:mm}" : "") + ". Atualiza sempre que a aba Flow da Central mostra o saldo."
                : "Ainda sem leitura. Abra a aba Flow na Central, entre na conta e abra o menu da conta (onde aparecem os créditos).";
        lock (_sync)
        {
            var status = McpConnected(id) ? "Conta autorizada" : "Conta não conectada";
            if (_readings.TryGetValue(id, out var r)) status += $" · saldo {r.Facts.Available:N0} · leitura {r.At.LocalDateTime:dd/MM HH:mm}";
            if (_errors.TryGetValue(id, out var error)) status += ". " + error;
            return status;
        }
    }

    public void SaveCycle(string id, CreditCycleSettings cycle)
    {
        if (cycle.Allowance is { } amount && (!double.IsFinite(amount) || amount <= 0)) throw new ArgumentException("Informe uma cota maior que zero.");
        if ((cycle.StartsAt is null) != (cycle.ResetsAt is null) ||
            (cycle.StartsAt is { } start && cycle.ResetsAt is { } end && end <= start))
            throw new ArgumentException("A renovação deve ser posterior ao início do ciclo.");
        lock (_sync) _cycles[id] = cycle;
        Save(id + "-cycle.json", cycle);
        Changed?.Invoke();
    }

    private Task<CreditBalanceFacts> ReadKeyAsync(string key, CancellationToken token) =>
        ReadKeyOverride?.Invoke(key, token) ?? ElevenLabsApi.ReadAsync(_http, key, token);

    /// <summary>
    /// Checks the new key with the service first and only then replaces the saved one: a key that is refused, or that
    /// cannot be checked now, never touches the key (and the reading) already saved.
    /// </summary>
    public async Task SaveApiKeyAsync(string id, string key, CancellationToken cancellationToken)
    {
        if (CreditChoice.Kind(id) != CreditKind.ApiKey) return;
        key = key.Trim();
        if (key.Length is < 16 or > 512 || key.Any(char.IsWhiteSpace)) throw new CreditConnectionException("Essa não parece uma chave da API. Copie a chave inteira, sem espaços.");
        lock (_sync)
            if (!_running.Add(id)) throw new CreditConnectionException("Já há uma consulta deste serviço em andamento. Aguarde e tente de novo.");
        Changed?.Invoke();
        try
        {
            CreditBalanceFacts facts;
            try { facts = await ReadKeyAsync(key, cancellationToken); }
            catch (CreditConnectionException) { throw; }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            { throw new CreditConnectionException("O serviço não respondeu a tempo. Tente de novo."); }
            catch (Exception ex) when (ex is HttpRequestException or InvalidDataException or IOException or JsonException)
            { throw new CreditConnectionException("Não foi possível conferir a chave agora. Confira a internet e tente de novo."); }
            await _gate.WaitAsync(cancellationToken);
            try
            {
                ApiKeyStore.Save(_root, id, key);
                var reading = new CreditReading(facts, DateTimeOffset.UtcNow);
                lock (_sync) { _readings[id] = reading; _errors.Remove(id); }
                RecordCheck(id, true);
                try { Save(id + "-reading.json", reading); }
                catch (IOException) { } // the reading stays in memory; the next query saves it
            }
            finally { _gate.Release(); }
        }
        finally { lock (_sync) _running.Remove(id); Changed?.Invoke(); }
    }

    public async Task ConnectAsync(string id, CancellationToken cancellationToken)
    {
        if (CreditChoice.Kind(id) != CreditKind.Mcp) return;   // nothing to authorize here: a page or an API key
        await _gate.WaitAsync(cancellationToken);
        try
        {
            await _clients[id].ConnectAsync(cancellationToken);
            await ReadOneAsync(id, cancellationToken);
        }
        finally { _gate.Release(); Changed?.Invoke(); }
    }

    public async Task DisconnectAsync(string id)
    {
        if (id == "flow")
        {
            SavedFile.Remove(_flowPath); // errors reach the dialog instead of a false success
            Changed?.Invoke();
            return;
        }
        if (CreditChoice.Kind(id) == CreditKind.Page) { PageCredits.Forget(id, _root); return; }
        await _gate.WaitAsync(_stop.Token);
        try
        {
            if (CreditChoice.Kind(id) == CreditKind.ApiKey)
            {
                if (!ApiKeyStore.Remove(_root, id)) throw new IOException("Não foi possível remover a chave salva.");
                PageCredits.Forget(id, _root);
            }
            else _clients[id].Disconnect();
            lock (_sync) { _readings.Remove(id); _errors.Remove(id); _checks.Remove(id); }
            var path = Path.Combine(_root, id + "-reading.json");
            SavedFile.Remove(path); //
        }
        finally { _gate.Release(); Changed?.Invoke(); }
    }

    /// <summary>One service's figures as the card shows them, also for services that are not on the card.</summary>
    public ProviderSnapshot Snapshot(string id, DateTimeOffset now)
    {
        lock (_sync) return Quota(id, now);
    }

    public AgentStatus GetStatus(DateTimeOffset now)
    {
        lock (_sync)
        {
            var selected = Quota(CreditChoice.Selected, now);
            // each service is worked out once per call (it was once for the card's list and again for the
            // full one, every 5 s); the card's list takes its entries from the full one.
            (string Id, ProviderSnapshot Snapshot, bool Connected) One(string id) => (id, id == CreditChoice.Selected ? selected : Quota(id, now), IsConnected(id));
            var all = CreditChoice.All.Select(One).ToList();
            return new(Id, "Criativos", selected.Stale || selected.UpdatedAt is null ? ActivityState.Unknown : ActivityState.Idle,
                false, "Monitor de créditos: não informa atividade de geração.", "Consulta de saldo via MCP", selected)
                {
                    Services = CreditChoice.Options.Select(id => all.FindIndex(s => s.Id == id) is var i and >= 0 ? all[i] : One(id)).ToList(),
                    AllServices = all,
                };
        }
    }

    // Called with _sync held.
    private ProviderSnapshot Quota(string id, DateTimeOffset now)
    {
        if (id == "flow")
            return FlowCredits.Load(_flowPath) is { } flow ? FlowCredits.Snapshot(flow, _cycles[id], now)
                : ProviderSnapshot.Unavailable("Flow", "Abra a aba Flow na Central para ler o saldo.", FlowCredits.Source);
        var kind = CreditChoice.Kind(id);
        var name = CreditChoice.Name(id);
        // A page reading stands in while there is no API key (or no reading by the key yet).
        if (kind == CreditKind.Page || (kind == CreditKind.ApiKey && !_readings.ContainsKey(id)))
            return PageCredits.Load(id, _root) is { } page ? PageCredits.Snapshot(id, page, _cycles[id], now)
                : ProviderSnapshot.Unavailable(name, kind == CreditKind.ApiKey
                    ? "Cole a chave da API (botão direito) ou abra a aba na Central para ler o saldo."
                    : $"Abra a aba {name} na Central para ler o saldo.", kind == CreditKind.ApiKey ? "API oficial" : PageCredits.Source);
        var quota = _readings.TryGetValue(id, out var reading)
            ? CreditProjection.Snapshot(id, reading, _cycles[id], now)
            : ProviderSnapshot.Unavailable(CreditChoice.Name(id), "Conecte sua conta e configure o ciclo da assinatura.", "MCP oficial");
        if (_errors.TryGetValue(id, out var error)) quota = quota with { Stale = quota.UpdatedAt is not null, Error = error };
        if (kind == CreditKind.ApiKey ? !HasApiKey(id) : !McpConnected(id))
            quota = quota with { Stale = quota.UpdatedAt is not null, Error = kind == CreditKind.ApiKey ? "Cole a chave da API para atualizar o saldo." : "Conecte sua conta para atualizar o saldo." };
        return quota;
    }

    private async Task PollAsync()
    {
        try
        {
            while (!_stop.IsCancellationRequested)
            { await RefreshQuotaAsync(false); await Task.Delay(TimeSpan.FromMinutes(5), _stop.Token); }
        }
        catch (OperationCanceledException) { }
    }

    /// <summary>Every service that can be asked, one at a time (a poll already running is not started again).</summary>
    public async Task RefreshQuotaAsync(bool force)
    {
        if (Interlocked.Exchange(ref _polling, 1) == 1) return;
        try
        {
            if (!force && DateTimeOffset.UtcNow - _lastPoll < TimeSpan.FromMinutes(4)) return;
            _lastPoll = DateTimeOffset.UtcNow;
            foreach (var id in CreditChoice.All)
                if (CanQuery(id)) await RefreshCoreAsync(id, _stop.Token);
        }
        finally { Volatile.Write(ref _polling, 0); Changed?.Invoke(); }
    }

    /// <summary>
    /// Asks one service only. Waits for a query of another service to finish (the connections are read one at a time);
    /// a query of this same service already running is reported, not repeated.
    /// </summary>
    public async Task<CreditRefreshResult> RefreshOneAsync(string id, CancellationToken cancellationToken)
    {
        if (!CanQuery(id)) return CreditRefreshResult.NotAvailable;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _stop.Token);
        try { return await RefreshCoreAsync(id, linked.Token); }
        catch (OperationCanceledException) when (!_stop.IsCancellationRequested) { return CreditRefreshResult.Failed; }
    }

    private async Task<CreditRefreshResult> RefreshCoreAsync(string id, CancellationToken token)
    {
        lock (_sync)
            if (!_running.Add(id)) return CreditRefreshResult.AlreadyRunning;
        Changed?.Invoke();
        try
        {
            try { await _gate.WaitAsync(token); }
            catch (OperationCanceledException) { RecordCheck(id, false, "tempo esgotado esperando outra consulta"); throw; }
            try { return await ReadOneAsync(id, token) ? CreditRefreshResult.Updated : CreditRefreshResult.Failed; }
            finally { _gate.Release(); }
        }
        finally { lock (_sync) _running.Remove(id); Changed?.Invoke(); }
    }

    /// <summary>Reads one balance and records the outcome; false when it failed (the last reading is kept).</summary>
    private async Task<bool> ReadOneAsync(string id, CancellationToken token)
    {
        CreditReading reading;
        try
        {
            CreditBalanceFacts facts;
            if (CreditChoice.Kind(id) == CreditKind.ApiKey)
            {
                var key = ApiKeyStore.Load(_root, id) ?? throw new CreditConnectionException("a chave salva não pôde ser lida; cole de novo");
                facts = await ReadKeyAsync(key, token);
            }
            else
            {
                var result = await _clients[id].ReadBalanceAsync(token);
                facts = CreditBalanceParsing.Parse(id, result);
                facts = await WithHistoryAsync(id, facts, token);
            }
            reading = new CreditReading(facts, DateTimeOffset.UtcNow);
            lock (_sync) { _readings[id] = reading; _errors.Remove(id); }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            RecordCheck(id, false, "tempo esgotado");
            throw;
        }
        catch (CreditConnectionException ex)
        {
            lock (_sync) _errors[id] = ex.Message;
            RecordCheck(id, false, ex.Message);
            return false;
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidDataException or IOException or UnauthorizedAccessException or InvalidOperationException or JsonException or OperationCanceledException or System.Security.Cryptography.CryptographicException)
        {
            lock (_sync) _errors[id] = "Não foi possível atualizar o saldo. Reconecte a conta se necessário; a última leitura foi preservada.";
            RecordCheck(id, false, ex switch
            {
                HttpRequestException => "o serviço não respondeu",
                OperationCanceledException => "o serviço não respondeu a tempo",
                InvalidDataException or JsonException => "resposta inesperada do serviço",
                InvalidOperationException or System.Security.Cryptography.CryptographicException => "a conexão falhou; reconecte a conta",
                _ => "não foi possível ler o saldo"
            });
            return false;
        }
        RecordCheck(id, true);
        try { Save(id + "-reading.json", reading); }
        catch (IOException) { } // kept in memory; the next reading tries to save again
        return true;
    }

    /// <summary>
    /// Fills allowance, usage and cycle from the service's own credit history when it publishes one (Higgsfield).
    /// Pages back only to the last plan refill:  the renewal is one calendar month after it, so the
    /// refill before it is no longer needed.
    /// </summary>
    private async Task<CreditBalanceFacts> WithHistoryAsync(string id, CreditBalanceFacts facts, CancellationToken token)
    {
        if (id != "higgsfield") return facts;
        CreditBalanceFacts? last = null;
        lock (_sync)
            if (_readings.TryGetValue(id, out var old)) last = old.Facts;
        var items = new List<CreditHistoryItem>();
        long? cursor = null;
        try
        {
            for (var page = 0; page < 6; page++)
            {
                if (await _clients[id].ReadHistoryPageAsync(cursor, token) is not { } result) break;
                var (list, next) = CreditHistory.ParsePage(result);
                items.AddRange(list);
                if (items.Any(CreditHistory.IsPlanRefill) || next is null) break;
                cursor = next;
            }
        }
        catch (InvalidDataException) { } // An unreadable history keeps what is known of the running cycle.
        // a history that failed, or that did not reach the refill this time, never erases the dates already
        // known; past the renewal they move on a month (CreditHistory.Keep).
        var now = DateTimeOffset.UtcNow;
        return CreditHistory.Apply(facts, items, now) ?? CreditHistory.Keep(facts, last, now);
    }

    /// <summary>
    /// The cycle as the service gave it in its last reading (moved on a month when it passed), for the credits dialog:
    /// shown as the example in empty date fields and used as the start when only the renewal is typed.
    /// </summary>
    public (DateTimeOffset? Start, DateTimeOffset? End, double? Allowance, DateTimeOffset? PlanRenews) ServiceCycle(string id, DateTimeOffset now)
    {
        CreditBalanceFacts? f;
        lock (_sync) f = _readings.TryGetValue(id, out var r) ? r.Facts : null;
        if (f is null) return default;
        var (start, end, _) = CreditProjection.ServiceDates(f, now);
        return (start, end, f.TotalPlan is > 0 ? f.TotalPlan : null, f.PlanRenewsAt);
    }

    private T? Load<T>(string file)
    {
        try { var path = Path.Combine(_root, file); return File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllText(path)) : default; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return default; }
    }
    private void Save<T>(string file, T value)
    {
        try
        {
            Directory.CreateDirectory(_root);
            var path = Path.Combine(_root, file);
            File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(value, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(path + ".tmp", path, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { throw new IOException("Não foi possível salvar os dados locais dos créditos."); }
    }
    public void Dispose()
    {
        _stop.Cancel();
        FlowCredits.Changed -= _flowChanged;
        PageCredits.Changed -= _flowChanged;
        _http.Dispose();
        foreach (var client in _clients.Values) client.Dispose();
    }
}
