using System.Globalization;
using System.Text.Json;

namespace AIUsageMonitor;

internal enum ActivityState { Unknown, Idle, Waiting, Working }

internal enum WindowKind { FiveHour, Weekly, Other, Monthly }

/// <summary>A quota window. UsedPercent comes from the tool; ResetsAt may be exact or estimated.</summary>
internal sealed record LimitWindow(string Label, double UsedPercent, DateTimeOffset? ResetsAt,
    WindowKind Kind = WindowKind.Other, bool ResetEstimated = false, string? ResetHint = null)
{
    /// <summary>The reset time of this window has passed: the quota renewed (a new window starts on the next use).</summary>
    public bool Renewed { get; init; }
    public DateTimeOffset? RenewedAt { get; init; }
    /// <summary>Quota group that shares this window (Antigravity: "Gemini", "Claude e GPT"...); null for single-pool tools.</summary>
    public string? Group { get; init; }
    /// <summary>When the percentage was read, if not with the rest of the set (<see cref="ProviderSnapshot.UpdatedAt"/>).</summary>
    public DateTimeOffset? SampledAt { get; init; }
    /// <summary>Its renewal time passed and no reading came since: the percentage is the old one, kept until the next reading.</summary>
    public bool Waiting { get; init; }
    /// <summary>Switched off by the service (Antigravity): there is no usage to show, count or announce.</summary>
    public bool Unavailable { get; init; }
    /// <summary>"25% usado", and "25% usado · a confirmar" while the usage waits for a reading but the renewal ahead is known.</summary>
    public string UsageText => $"{UsedRounded}% usado" + (Waiting && ResetsAt is not null ? " · a confirmar" : "");
    /// <summary>What <see cref="ResetHint"/> says for a window that has no time because it was not used yet.</summary>
    internal const string StartsOnUseHint = "janela inicia no próximo uso";
    /// <summary>
    /// Untouched quota whose window only starts counting at the first use (Antigravity, the Claude's 5 hours). This is
    /// not the monthly allowance without a cycle, nor a window that gives another reason for having no time.
    /// </summary>
    public bool StartsOnUse => ResetsAt is null && UsedRounded == 0 && !Waiting && Kind != WindowKind.Monthly && ResetHint is null or StartsOnUseHint;
    /// <summary>Explicit billing-cycle start. Calendar months must not be treated as 30-day windows.</summary>
    public DateTimeOffset? StartsAt { get; init; }
    /// <summary>
    /// Limit of one model inside the plan (Claude: "Semanal · Fable"), shown beside the plan's own windows. It never
    /// stands for the whole plan: at 100% the other models still work, so it does not make the tool "used up".
    /// </summary>
    public string? Model { get; init; }

    public int UsedRounded => (int)Math.Round(Math.Clamp(UsedPercent, 0, 100));
    public int RemainingPercent => 100 - UsedRounded;
    /// <summary>Really used up: 99.6% is shown as 100% but still has something left.</summary>
    public bool UsedUp => UsedPercent >= 99.95;
    public string RemainingText => $"{RemainingPercent}% restante";

    /// <summary>Length of the window when the tool defines it (5 hours / 7 days); unknown for per-model quotas.</summary>
    public TimeSpan? Duration => Kind switch
    {
        WindowKind.FiveHour => TimeSpan.FromHours(5),
        WindowKind.Weekly => TimeSpan.FromDays(7),
        WindowKind.Monthly when StartsAt is { } start && ResetsAt is { } end && end > start => end - start,
        _ => null
    };

    /// <summary>
    /// Even-pace reference: the percentage that would be used by now if the quota were spent evenly across the window.
    /// Null when the window's start cannot be derived (no reset time or unknown duration).
    /// </summary>
    public double? PacePercent(DateTimeOffset now)
    {
        if (ResetsAt is not { } reset || Duration is not { } duration) return null;
        var left = reset - now;
        if (left <= TimeSpan.Zero || left > duration) return null;
        return (1 - left / duration) * 100;
    }

    /// <summary>Usage minus the even pace, in points: positive = spending faster than the window allows.</summary>
    public double? PaceDelta(DateTimeOffset now) => PacePercent(now) is { } pace ? UsedPercent - pace : null;

    /// <summary>What the current rate leads to: when the quota would run out, or how much would be left at the reset.</summary>
    public string? PaceForecast(DateTimeOffset now)
    {
        if (PacePercent(now) is not { } pace || ResetsAt is not { } reset || Duration is not { } duration || pace < 2 || UsedPercent < 1) return null;
        var start = reset - duration;
        var emptyAt = start + (now - start) * (100 / UsedPercent);
        if (emptyAt < reset)
        {
            var local = emptyAt.ToLocalTime();
            var when = local.Date == now.LocalDateTime.Date ? $"hoje {local:HH:mm}" : local.ToString("ddd dd/MM HH:mm", CultureInfo.GetCultureInfo("pt-BR"));
            return $"nesse ritmo a cota acaba ~{when}, antes de renovar";
        }
        return $"nesse ritmo sobram ~{Math.Clamp(100 - UsedPercent * 100 / pace, 0, 100):0}% na renovação";
    }

    public string? Countdown(DateTimeOffset now)
    {
        if (ResetsAt is null) return null;
        var time = ResetsAt.Value - now;
        if (time <= TimeSpan.Zero) return null;
        if (time.TotalDays >= 1) return $"{(int)time.TotalDays}d {time.Hours}h";
        if (time.TotalHours >= 1) return $"{(int)time.TotalHours}h {time.Minutes:00}min";
        return $"{Math.Max(1, (int)Math.Ceiling(time.TotalMinutes))}min";
    }

    public string ResetText(DateTimeOffset now)
    {
        if (ResetsAt is null) return ResetHint ?? "renovação indisponível";
        var countdown = Countdown(now);
        if (countdown is null) return ResetEstimated ? "renovação estimada já passou" : "renovação pendente";
        return ResetEstimated ? $"renova em ~{countdown}" : $"renova em {countdown}";
    }

    public string? ResetClock(DateTimeOffset now)
    {
        if (ResetsAt is null) return null;
        var local = ResetsAt.Value.ToLocalTime();
        var pt = CultureInfo.GetCultureInfo("pt-BR");
        var text = local.Date == now.LocalDateTime.Date ? $"hoje {local:HH:mm}"
            : local.Date == now.LocalDateTime.Date.AddDays(1) ? $"amanhã {local:HH:mm}"
            : local.ToString("ddd dd/MM HH:mm", pt);
        return ResetEstimated ? "~" + text : text;
    }
}

/// <summary>Limit resets the account can spend (reported by the tool): how many and when the listed ones expire.</summary>
internal sealed record ResetCredits(int Available, IReadOnlyList<DateTimeOffset> Expirations)
{
    /// <summary>Soonest expiry still in the future, if the tool listed one.</summary>
    public DateTimeOffset? NextExpiry(DateTimeOffset now) => Expirations.Where(x => x > now).Cast<DateTimeOffset?>().FirstOrDefault();

    /// <summary>When the count was read, if not with the usage it is shown beside (Claude).</summary>
    public DateTimeOffset? ReadAt { get; init; }

    /// <summary>One was used and nobody read the count since: when the week was first seen empty. The count is then an estimate.</summary>
    public DateTimeOffset? UsedAt { get; init; }

    /// <summary>How many can still be used: one whose date passed does not count, even in a reading from before that.</summary>
    public int Left(DateTimeOffset now) => Math.Max(0, Available - Expirations.Count(e => e <= now));

    /// <summary>The count comes from well before the usage above it: it has to say when, or it looks as new as that one.</summary>
    public DateTimeOffset? OldReading(DateTimeOffset now, DateTimeOffset? usageAt) => ReadAt is { } at && (usageAt ?? now) - at > TimeSpan.FromHours(1) ? at : null;

    private static readonly CultureInfo Plain = CultureInfo.InvariantCulture;

    /// <summary>
    /// The card's line, longest first (the first that fits is used): "RESETS 2 · VENCE 18/12", "RESETS 2 · ATÉ 18/12", "RESETS 2 · 18/12". An
    /// estimate says so, and an old count says when it was read.
    /// </summary>
    public IReadOnlyList<string> CardWords(DateTimeOffset now, DateTimeOffset? usageAt)
    {
        var line = $"RESETS {Left(now)}";
        if (UsedAt is not null) return [line + " · ESTIMADO"];
        var ends = Left(now) > 0 && NextExpiry(now) is { } e ? e.LocalDateTime.ToString("dd/MM", Plain) : null;
        if (OldReading(now, usageAt) is { } at)
        {
            var read = " · LIDO " + at.LocalDateTime.ToString(at.LocalDateTime.Date == now.LocalDateTime.Date ? "HH:mm" : "dd/MM", Plain);
            return ends is null ? [line + read] : [$"{line} · VENCE {ends}{read}", line + read];
        }
        return ends is null ? [line] : [$"{line} · VENCE {ends}", $"{line} · ATÉ {ends}", $"{line} · {ends}"];
    }

    /// <summary>For the details, after the count: the dates, and why the number may not be the one of now.</summary>
    public string Details(DateTimeOffset now, DateTimeOffset? usageAt)
    {
        var parts = new List<string>();
        if (Left(now) > 0)
            parts.Add(NextExpiry(now) is null ? "validade não informada" : "validade: " + string.Join(", ", Expirations.Where(x => x > now).Select(x => x.LocalDateTime.ToString("dd/MM HH:mm", Plain)).Distinct()));
        if (UsedAt is { } used) parts.Add($"estimado: a semana zerou {used.LocalDateTime.ToString(used.LocalDateTime.Date == now.LocalDateTime.Date ? "'às' HH:mm" : "'em' dd/MM 'às' HH:mm", Plain)} sem ser hora de renovar, sinal de reset usado");
        else if (OldReading(now, usageAt) is { } at) parts.Add($"lido em {at.LocalDateTime.ToString("dd/MM HH:mm", Plain)}");
        return string.Join(" · ", parts);
    }
}

/// <summary>Quota data from one tool. Stale data is kept but flagged, never presented as current.</summary>
internal sealed record ProviderSnapshot(string Name, IReadOnlyList<LimitWindow> Windows,
    DateTimeOffset? UpdatedAt, string? Error = null, string? Source = null, bool Stale = false, string? Note = null)
{
    /// <summary>Null when the tool does not report limit resets at all.</summary>
    public ResetCredits? Resets { get; init; }

    /// <summary>Credit-based services (Criativos): the figures the card shows as short lines.</summary>
    public CreditFigures? Credits { get; init; }

    /// <summary>Plan name when the tool reports it (credit services, Codex "planType"); used to notice plan changes.</summary>
    public string? Plan { get; init; }

    /// <summary>Windows the plan has but the service suspended for now (Antigravity): not shown, and not a change of plan.</summary>
    public IReadOnlyList<WindowKind>? Suspended { get; init; }

    /// <summary>Short line the Criativos card shows in place of the usage line: a reading that broke, credits about to expire.</summary>
    public string? Alert { get; init; }
    /// <summary>When the credit cycle renews (credit services), even when the allowance is unknown and no window is drawn.</summary>
    public DateTimeOffset? RenewsAt { get; init; }
    /// <summary>The alert is a problem (red) rather than a heads-up (amber).</summary>
    public bool AlertSevere { get; init; }

    public static ProviderSnapshot Unavailable(string name, string message, string? source = null) =>
        new(name, [], null, message, source);

    public LimitWindow? Find(WindowKind kind) => Windows.FirstOrDefault(x => x.Kind == kind);

    /// <summary>
    /// A window whose reset time already passed waits for a new reading, keeping its last percentage. Only the windows
    /// themselves wait: the set is stale when none of them is current, so a 5-hour window that ended does not
    /// hide a valid weekly one. Applied once, before the panel, the tray icon and the renewal notifications read the data, so they agree.
    /// </summary>
    public ProviderSnapshot WithRenewals(DateTimeOffset now)
    {
        if (!Windows.Any(w => w.ResetsAt is { } r && r <= now)) return this;
        var windows = Windows.Select(w => w.ResetsAt is { } reset && reset <= now
            ? w with { ResetsAt = null, ResetHint = "aguardando nova leitura", Renewed = false, RenewedAt = null, Waiting = true }
            : w).ToList();
        return this with { Windows = windows, Stale = Stale || windows.All(w => w.Waiting),
            Note = "Horário de renovação passou; percentual preservado até uma nova leitura confirmar o uso. " + Note };
    }
}

/// <summary>Everything the UI needs about one tool. New tools only have to produce this record.</summary>
internal sealed record AgentStatus(string Id, string Name, ActivityState State, bool StateEstimated,
    string StateDetail, string StateSource, ProviderSnapshot Quota)
{
    /// <summary>Finer phase than <see cref="State"/> when the source reports it: "needs_user", "error" or "tool".</summary>
    public string? Phase { get; init; }
    /// <summary>Sanitized tool name of the running tool (Claude hooks only), never its arguments.</summary>
    public string? Tool { get; init; }
    /// <summary>When the activity was observed (last hook or session-log write).</summary>
    public DateTimeOffset? ActivityAt { get; init; }
    /// <summary>Every quota window before the card narrows it to one group (Antigravity).</summary>
    public IReadOnlyList<LimitWindow>? AllWindows { get; init; }
    /// <summary>Each credit service separately (Criativos: Magnific and Higgsfield), never summed.</summary>
    public IReadOnlyList<(string Id, ProviderSnapshot Snapshot, bool Connected)>? Services { get; init; }
    /// <summary>Every creative service, shown on the card or not: costs and history do not change when one is hidden.</summary>
    public IReadOnlyList<(string Id, ProviderSnapshot Snapshot, bool Connected)>? AllServices { get; init; }
}

internal interface IAgentSource : IDisposable
{
    string Id { get; }
    event Action? Changed;
    AgentStatus GetStatus(DateTimeOffset now);
    Task RefreshQuotaAsync(bool force);
    void SetForeground(bool visible) { }
}

internal static class Exhaustion
{
    /// <summary>
    /// The window that is used up right now (100%, reset still ahead), or null. Antigravity statuses already carry only
    /// the group picked on its card, so switching to a group with quota left clears it. One that already renewed and
    /// waits for a reading does not count.
    /// When several are spent, the one that renews last is the one that blocks.
    /// </summary>
    public static LimitWindow? Of(AgentStatus agent, DateTimeOffset now) => agent.Quota.Windows
        .Where(w => w.UsedUp && !w.Waiting && !w.Unavailable && w.Model is null && (w.ResetsAt is null || w.ResetsAt > now))
        .OrderByDescending(w => w.ResetsAt ?? DateTimeOffset.MaxValue).FirstOrDefault();
}

internal static class StateText
{
    public static string Label(ActivityState state) => state switch
    {
        ActivityState.Working => "Trabalhando",
        ActivityState.Waiting => "Aguardando",
        ActivityState.Idle => "Ocioso",
        _ => "Sem sinal"
    };
}

internal static class LimitParsing
{
    public static LimitWindow? ParseWindow(JsonElement source, string label, string percentName, WindowKind kind)
    {
        if (source.ValueKind != JsonValueKind.Object || !source.TryGetProperty(percentName, out var percent) ||
            percent.ValueKind != JsonValueKind.Number || !percent.TryGetDouble(out var used) || !double.IsFinite(used))
            return null;
        DateTimeOffset? reset = null;
        if (source.TryGetProperty("resetsAt", out var camel)) reset = Epoch(camel);
        if (reset is null && source.TryGetProperty("resets_at", out var snake)) reset = Epoch(snake);
        return new(label, Math.Clamp(used, 0, 100), reset, kind);
    }

    public static DateTimeOffset? Epoch(JsonElement value)
    {
        try
        {
            if (value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var seconds))
                return seconds > 100_000_000_000 ? DateTimeOffset.FromUnixTimeMilliseconds(seconds)
                    : DateTimeOffset.FromUnixTimeSeconds(seconds);
            if (value.ValueKind == JsonValueKind.String && DateTimeOffset.TryParse(value.GetString(),
                    CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed))
                return parsed;
        }
        catch (ArgumentOutOfRangeException) { }
        return null;
    }

    public static WindowKind KindForMinutes(int minutes) => minutes switch
    {
        300 => WindowKind.FiveHour, 10080 => WindowKind.Weekly, _ => WindowKind.Other
    };

    public static string LabelForMinutes(int minutes) => minutes switch
    {
        300 => "5 horas", 10080 => "Semanal", 1440 => "24 horas",
        _ when minutes > 0 => $"{minutes.ToString(CultureInfo.InvariantCulture)} min",
        _ => "Limite"
    };

    public static string Ago(TimeSpan span) =>
        span.TotalMinutes < 1 ? "agora" :
        span.TotalHours < 1 ? $"há {(int)span.TotalMinutes} min" :
        span.TotalDays < 1 ? $"há {(int)span.TotalHours}h {span.Minutes:00}min" : $"há {(int)span.TotalDays}d";
}

/// <summary>
/// The Antigravity quota group (or, on versions without groups, the model) picked on its card. Kept by name (the list can
/// change order or gain entries) and shared, so the side dock and the tray show the same choice as the panel.
/// </summary>
internal static class ModelChoice
{
    public static string? Selected { get; set; }
    public static event Action? Changed;
    /// <summary>Names offered by the last reading, in display order.</summary>
    public static IReadOnlyList<string> Options { get; private set; } = [];
    public static int Index
    {
        get
        {
            // no copy of the list on every look (Narrow asks on each reading of the panel).
            var (options, selected) = (Options, Selected ?? "");
            for (var i = 0; i < options.Count; i++) if (options[i] == selected) return i;
            return 0;
        }
    }

    private static string Key(LimitWindow w) => w.Group ?? w.Label;

    /// <summary>The group (or model) on the card, also when the service switched it off and it has no window to show.</summary>
    public static string? Current() => Options.Count > 0 ? Options[Index] : null;

    /// <summary>The chosen group exists, but the service switched all of it off: unavailable, not used up.</summary>
    public static bool Off(AgentStatus agent) =>
        agent.Id == "antigravity" && agent.AllWindows is { Count: > 0 } all && all.Any(w => w.Unavailable) && Narrow(all).Count == 0;

    /// <summary>Only the windows of the chosen group (both its 5-hour and weekly windows), or the chosen model.</summary>
    public static IReadOnlyList<LimitWindow> Narrow(IReadOnlyList<LimitWindow> all)
    {
        Options = all.Select(Key).Distinct().ToList();
        if (Options.Count == 0) return all;
        var chosen = Options[Index];
        return all.Where(w => Key(w) == chosen && !w.Unavailable).ToList();
    }

    /// <summary>The window that limits the chosen group first (for a single model, that model).</summary>
    public static LimitWindow? Current(AgentStatus agent)
    {
        var source = agent.AllWindows is { Count: > 0 } all ? Narrow(all) : agent.Quota.Windows;
        return source.OrderBy(w => w.Waiting).ThenBy(w => w.RemainingPercent).FirstOrDefault();
    }

    /// <summary>Counts every change of the choice: an automatic suggestion computed before a manual pick is dropped.</summary>
    public static int Generation { get { lock (Sync) return _generation; } }
    private static int _generation;
    private static readonly object Sync = new();

    public static void Step(int step)
    {
        lock (Sync)
        {
            if (Options.Count < 2) return;
            Selected = Options[((Index + step) % Options.Count + Options.Count) % Options.Count];
            _generation++;
        }
        Changed?.Invoke();
    }

    public static void SelectGroup(string group)
    {
        lock (Sync)
        {
            if (string.IsNullOrWhiteSpace(group) || Selected == group) return;
            Selected = group;
            _generation++;
        }
        Changed?.Invoke();
    }

    /// <summary>The automatic pick: applied only when nothing changed the choice since it was computed.</summary>
    public static void SelectGroupIf(string group, int generation)
    {
        lock (Sync)
        {
            if (_generation != generation || string.IsNullOrWhiteSpace(group) || Selected == group) return;
            Selected = group;
            _generation++;
        }
        Changed?.Invoke();
    }
}

/// <summary>
/// The reading line, the same on every card: always "LEITURA" and when. What QuotaDesk asks by itself is old
/// after minutes; a balance read from a site (it only changes when its tab is opened in the Central) is old after hours.
/// </summary>
internal static class ReadingLine
{
    internal static readonly TimeSpan ClaudeFresh = TimeSpan.FromMinutes(20), PageFresh = TimeSpan.FromHours(6);

    internal static bool FromPage(ProviderSnapshot q) => q.Source is { } s && s.StartsWith("Central ·", StringComparison.Ordinal);

    /// <summary>
    /// No reading yet AND an error (Codex CLI não encontrado…) is not "still loading". The card says the
    /// reading failed and points to the "?", where the reason is.
    /// </summary>
    internal static bool Failed(ProviderSnapshot q) => q.UpdatedAt is null && !string.IsNullOrWhiteSpace(q.Error);

    internal static (string Text, bool Old) Of(string agentId, ProviderSnapshot q, DateTimeOffset now, bool? stale = null)
    {
        if (q.UpdatedAt is not { } at) return (Failed(q) ? "LEITURA FALHOU · VEJA O ?" : "AGUARDANDO LEITURA", true);
        var age = now - at;
        var old = (stale ?? q.Stale) || agentId == "claude" && age > ClaudeFresh || agentId == "creative" && FromPage(q) && age > PageFresh;
        var (day, today) = (at.LocalDateTime.Date, now.LocalDateTime.Date);
        return (day >= today ? (old && age >= TimeSpan.FromMinutes(1) ? $"LEITURA {LimitParsing.Ago(age).ToUpperInvariant()}" : $"LEITURA {at.LocalDateTime:HH:mm}")
            : day == today.AddDays(-1) ? $"LEITURA ONTEM {at.LocalDateTime:HH:mm}"
            : $"LEITURA {at.LocalDateTime:dd/MM} · HÁ {(today - day).Days}D", old);
    }

    /// <summary>For the details: with the day when it is not today's.</summary>
    internal static string Full(DateTimeOffset at, DateTimeOffset now) =>
        (at.LocalDateTime.Date == now.LocalDateTime.Date ? $"Leitura de {at.LocalDateTime:HH:mm}" : $"Leitura de {at.LocalDateTime:dd/MM HH:mm}") + $" ({LimitParsing.Ago(now - at)})";
}

internal sealed record CreditFigures(double Available, double? Allowance, double? Used, bool UsedEstimated)
{
    private static readonly System.Globalization.CultureInfo Pt = System.Globalization.CultureInfo.GetCultureInfo("pt-BR");
    /// <summary>The allowance was typed by the user; the service did not report one.</summary>
    public bool AllowanceManual { get; init; }
    /// <summary>The usage is the last one known, not read together with this balance.</summary>
    public bool UsedUnconfirmed { get; init; }
    public bool UsedMinimum { get; init; }
    public static string N(double n) => n.ToString(n % 1 == 0 ? "N0" : "N2", Pt);
    public string AvailableLine => $"DISPONÍVEIS {N(Available)}";
    /// <summary>The card's line: with the allowance when the balance fits in it (bought extras can pass it).</summary>
    public string CardLine => AvailableLine + (Allowance is { } a && Available <= a ? $" DE {N(a)}" : "");
    /// <summary>Null when usage is unknown (no allowance or no counter).</summary>
    public string? UsedLine => Used is { } u ? $"USADOS {(UsedMinimum ? "≥" : UsedEstimated || UsedUnconfirmed ? "~" : "")}{N(u)}" + (Allowance is { } a ? $" / {N(a)}" : "") + (UsedUnconfirmed ? " · A CONFIRMAR" : "") : null;
}
