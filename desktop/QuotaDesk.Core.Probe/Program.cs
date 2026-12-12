using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using AIUsageMonitor;

// QuotaDesk.Core.Probe (01/12/2026): the quota picture the core reads on this machine, printed as JSON. It only looks:
// nothing is saved, no window is opened and no port is taken. With --home it reads another folder in place of the
// user's own and asks no other program anything (no Codex CLI, no Antigravity server): only the files in that folder.

string? home = null, clockText = null;
for (var i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--home" when i + 1 < args.Length: home = args[++i]; break;
        case "--agora" when i + 1 < args.Length: clockText = args[++i]; break;
        case "--ajuda" or "--help" or "-h":
            Console.WriteLine("""
                QuotaDesk.Core.Probe: mostra em JSON as cotas que o núcleo do QuotaDesk lê nesta máquina.

                  --home <pasta>   lê essa pasta no lugar da pasta do usuário e não consulta nenhum programa
                                   (nem o Codex CLI, nem o servidor do Antigravity): só os arquivos que estão nela.
                  --agora <data>   usa essa data e hora no lugar do relógio (ISO 8601, ex.: 2026-12-01T12:00:00-03:00).
                                   Com --home, se a pasta tiver quotadesk-exemplo.json, vale o "agora" escrito nele.
                  --ajuda          mostra este texto.

                Nada é gravado. Saída 0 quando alguma cota foi lida, 1 quando nenhuma, 2 em erro de uso.
                """);
            return 0;
        default:
            Console.Error.WriteLine($"Opção desconhecida ou incompleta: {args[i]} (use --ajuda)");
            return 2;
    }
}

Console.OutputEncoding = new UTF8Encoding(false);
var errors = new List<string>();
HostSystem.ReadOnly = true;
if (home is not null)
{
    home = Path.GetFullPath(home);
    if (!Directory.Exists(home)) { Console.Error.WriteLine($"Pasta não encontrada: {home}"); return 2; }
    HostSystem.HomeOverride = home;
    HostSystem.FilesOnly = true;
}

var now = DateTimeOffset.Now;
var clock = "relógio do sistema";
if (clockText is not null)
{
    if (!DateTimeOffset.TryParse(clockText, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out now))
    {
        Console.Error.WriteLine($"Data inválida em --agora: {clockText}");
        return 2;
    }
    clock = "--agora";
}
else if (home is not null && SampleClock(Path.Combine(home, "quotadesk-exemplo.json")) is { } fixedClock)
{
    // Sample data does not age: its own file says which moment it was made for.
    now = fixedClock;
    clock = "quotadesk-exemplo.json";
}

var sources = new List<object>();
var read = 0;

// Claude: the files only (T3 Code's cache, the statusLine's file, the Claude app's history). The app's ClaudeIntegration
// also opens a local port for the hooks and creates the data folder; a look does neither.
Try("Claude", () =>
{
    var quota = ClaudeQuota.Read(now);
    var status = new AgentStatus("claude", "Claude Code", ActivityState.Unknown, true,
        "atividade não lida pelo Probe (vem dos hooks do Claude Code)", "sem hooks", quota);
    sources.Add(Source(status, new
    {
        t3Code = Candidate(T3Usage.ReadClaude(now)),
        statusLine = Candidate(ClaudeQuota.ReadStatusLine(now)),
        appHistory = Candidate(ClaudeQuota.ReadDesktopHistory(now))
    }));
});

// Codex: the session logs (activity and the rate limits Codex itself writes there), then the app server when allowed.
await TryAsync("Codex", async () =>
{
    using var codex = new CodexAgent();
    codex.ReadLogsNow(now);
    if (!HostSystem.FilesOnly)
    {
        // A log that ends in a finished task makes the agent ask the app server by itself, and a reading asked while
        // that one is on its way is dropped: so the answer is waited for (the app server has 60 s to give it).
        var limit = DateTime.UtcNow.AddSeconds(70);
        await codex.RefreshQuotaAsync(true);
        while (true)
        {
            var quota = codex.GetStatus(now).Quota;
            var asking = quota.Error == "Consultando..." ||
                         quota.Source == CodexAgent.LogSource && quota.Note?.Contains("Mostrando a última leitura") != true;
            if (!asking) break;
            if (DateTime.UtcNow > limit) { errors.Add("Codex: o app-server não respondeu a tempo; a cota mostrada é a do log de sessões."); break; }
            await Task.Delay(250);
            await codex.RefreshQuotaAsync(true);
        }
    }
    sources.Add(Source(codex.GetStatus(now), null));
});

// Antigravity: its local server when it is open; otherwise the last reading QuotaDesk saved, marked as old.
await TryAsync("Antigravity", async () =>
{
    using var antigravity = new AntigravityAgent();
    // The agent starts its own first look when created; a look asked meanwhile waits 4 s for it and then gives up.
    var answered = false;
    antigravity.Changed += () => answered = true;
    for (var attempt = 0; attempt < 3 && !answered; attempt++) await antigravity.RefreshQuotaAsync(true);
    sources.Add(Source(antigravity.GetStatus(now), null));
});

object? waits = null;
Try("T3 Code (esperas)", () =>
{
    var path = T3Waits.DatabasePath;
    var list = File.Exists(path) ? T3Waits.Read(path, now) : null;
    waits = new
    {
        database = path,
        exists = File.Exists(path),
        readable = list is not null,
        waiting = list?.Select(w => new { provider = w.Provider, kind = w.Kind, since = DateTimeOffset.FromUnixTimeMilliseconds(w.Since) }).ToList()
    };
});

var picture = new
{
    probe = typeof(HostSystem).Assembly.GetName().Version?.ToString(3),
    system = OperatingSystem.IsWindows() ? "windows" : OperatingSystem.IsMacOS() ? "macos" : OperatingSystem.IsLinux() ? "linux" : "outro",
    systemDescription = RuntimeInformation.OSDescription,
    architecture = RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant(),
    now,
    clock,
    home = HostSystem.Home,
    homeOverride = home is not null,
    filesOnly = HostSystem.FilesOnly,
    paths = new[]
    {
        Place("dataDirectory", HostSystem.DataDirectory, folder: true),
        Place("claudeStatusLine", ClaudeQuota.StatusLineCachePath),
        Place("claudeAppHistory", ClaudeQuota.DesktopHistoryPath),
        Place("t3ClaudeUsage", T3Usage.ClaudePath),
        Place("t3Database", T3Waits.DatabasePath),
        Place("codexSessions", CodexAgent.SessionsDirectory, folder: true),
        Place("codexExecutable", HostSystem.FilesOnly ? null : CodexClient.ResolveExecutable()),
        Place("antigravityCache", Path.Combine(HostSystem.DataDirectory, "antigravity-limits.json")),
        Place("antigravityDaemon", Path.Combine(HostSystem.Home, ".gemini", "antigravity", "daemon"), folder: true)
    },
    sources,
    t3Waits = waits,
    errors
};

Console.WriteLine(JsonSerializer.Serialize(picture, new JsonSerializerOptions
{
    WriteIndented = true,
    Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
}));
return read > 0 ? 0 : 1;

void Try(string what, Action action)
{
    try { action(); }
    catch (Exception ex) when (ex is not OutOfMemoryException) { errors.Add($"{what}: {ex.GetType().Name}: {ex.Message}"); }
}

async Task TryAsync(string what, Func<Task> action)
{
    try { await action(); }
    catch (Exception ex) when (ex is not OutOfMemoryException) { errors.Add($"{what}: {ex.GetType().Name}: {ex.Message}"); }
}

// One tool as the panel's card needs it: the same records and the same calculations the Windows panel uses.
object Source(AgentStatus status, object? candidates)
{
    var quota = status.Quota.WithRenewals(now);
    var agent = status with { Quota = quota };
    var (reading, old) = ReadingLine.Of(status.Id, quota, now);
    if (quota.Windows.Count > 0) read++;
    return new
    {
        id = status.Id,
        name = status.Name,
        found = quota.Windows.Count > 0,
        state = status.State.ToString(),
        stateText = StateText.Label(status.State),
        stateDetail = status.StateDetail,
        stateSource = status.StateSource,
        activityAt = status.ActivityAt,
        quotaSource = quota.Source,
        plan = quota.Plan,
        updatedAt = quota.UpdatedAt,
        reading,
        readingOld = old,
        stale = quota.Stale,
        error = quota.Error,
        note = string.IsNullOrWhiteSpace(quota.Note) ? null : quota.Note.Trim(),
        limitResets = quota.Resets is { } resets ? new { available = resets.Available, nextExpiry = resets.NextExpiry(now) } : null,
        usedUp = Exhaustion.Of(agent, now)?.Label,
        tightest = ModelChoice.Current(agent)?.Label,
        windows = quota.Windows.Select(Window).ToList(),
        // Antigravity: every group, not only the one picked on the card.
        allWindows = status.AllWindows?.Select(Window).ToList(),
        candidates
    };
}

object Window(LimitWindow w) => new
{
    label = w.Label,
    kind = w.Kind.ToString(),
    group = w.Group,
    usedPercent = Math.Round(w.UsedPercent, 2),
    usedRounded = w.UsedRounded,
    remainingPercent = w.RemainingPercent,
    remainingText = w.RemainingText,
    usedUp = w.UsedUp,
    resetsAt = w.ResetsAt,
    resetEstimated = w.ResetEstimated,
    resetText = w.ResetText(now),
    resetClock = w.ResetClock(now),
    countdown = w.Countdown(now),
    pacePercent = Rounded(w.PacePercent(now)),
    paceDelta = Rounded(w.PaceDelta(now)),
    paceForecast = w.PaceForecast(now),
    sampledAt = w.SampledAt,
    waiting = w.Waiting,
    unavailable = w.Unavailable
};

// What each file of Claude said by itself, before the core picks the newest.
object? Candidate(ProviderSnapshot? q) => q is null ? null : new
{
    source = q.Source,
    updatedAt = q.UpdatedAt,
    stale = q.Stale,
    error = q.Error,
    windows = q.Windows.Select(w => new { label = w.Label, usedPercent = Math.Round(w.UsedPercent, 2), resetsAt = w.ResetsAt, resetEstimated = w.ResetEstimated }).ToList()
};

static double? Rounded(double? value) => value is { } v ? Math.Round(v, 1) : null;

static object Place(string name, string? path, bool folder = false) => new
{
    name,
    path,
    exists = path is not null && (folder ? Directory.Exists(path) : File.Exists(path))
};

static DateTimeOffset? SampleClock(string file)
{
    try
    {
        if (!File.Exists(file)) return null;
        using var doc = JsonDocument.Parse(File.ReadAllText(file));
        return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("agora", out var value) &&
               value.ValueKind == JsonValueKind.String &&
               DateTimeOffset.TryParse(value.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) ? at : null;
    }
    catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { return null; }
}
