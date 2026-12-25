using System.Text.Json;

namespace AIUsageMonitor;

/// <summary>
/// Detects when a quota window renews, so the tray can raise a Windows notification.
/// - Exact reset times (Codex, Claude statusLine): the renewal happens when that time is reached.
/// - Estimated reset times (Claude desktop history): the renewal is confirmed when the usage drops in a new reading.
/// Nothing fires on the first reading after startup, and each window notifies at most once per hour.
/// </summary>
internal sealed class RenewalWatcher
{
    private sealed record Seen(double Used, DateTimeOffset? ResetsAt, bool Estimated);

    public sealed record Renewal(string AgentId, string AgentName, WindowKind Kind, bool AtExactTime, DateTimeOffset? At);

    private readonly Dictionary<(string, WindowKind), Seen> _seen = [];
    private readonly Dictionary<(string, WindowKind), DateTimeOffset> _lastNotified = [];
    /// <summary>Exact renewals announced before any reading of the new window: older readings are not recorded again.</summary>
    private readonly Dictionary<(string, WindowKind), DateTimeOffset> _awaiting = [];

    public IReadOnlyList<Renewal> Check(IEnumerable<AgentStatus> agents, DateTimeOffset now)
    {
        var result = new List<Renewal>();
        // Antigravity shows the group picked with the mouse wheel; switching groups would read as a renewal.
        foreach (var agent in agents.Where(a => a.Id != "antigravity"))
        foreach (var kind in new[] { WindowKind.FiveHour, WindowKind.Weekly })
        {
            var key = (agent.Id, kind);
            var current = agent.Quota.Find(kind);
            _seen.TryGetValue(key, out var previous);
            Renewal? renewal = null;
            // Read after that renewal, or already with the next exact renewal time.
            bool After(DateTimeOffset renewed) => (current?.SampledAt ?? agent.Quota.UpdatedAt) > renewed || current is { ResetEstimated: false } && current.ResetsAt > now;
            if (previous is not null && previous.Used >= 1)
            {
                if (!previous.Estimated && previous.ResetsAt is { } at && at <= now)
                    renewal = new Renewal(agent.Id, agent.Name, kind, true, at);
                else if (current is not null && current.UsedPercent <= previous.Used - 3 &&
                         (current.UsedPercent <= 2 || previous.Used - current.UsedPercent >= 15))
                    renewal = new Renewal(agent.Id, agent.Name, kind, false, now);
            }
            if (renewal is not null)
            {
                if (!_lastNotified.TryGetValue(key, out var last) || now - last > TimeSpan.FromHours(1)) result.Add(renewal);
                _lastNotified[key] = now;
                // Start fresh: the old window is gone even if the next reading has not arrived yet.
                var fresh = current is not null && (current.ResetsAt is null || current.ResetsAt > now) &&
                    (!renewal.AtExactTime || After(renewal.At!.Value));
                _seen[key] = fresh
                    ? new Seen(current!.UsedPercent, current.ResetsAt, current.ResetEstimated)
                    : new Seen(0, null, true);
                if (!fresh && renewal.AtExactTime) _awaiting[key] = renewal.At!.Value;
                else _awaiting.Remove(key);
                continue;
            }
            if (current is null || (_awaiting.TryGetValue(key, out var renewedAt) && !After(renewedAt))) continue;
            _awaiting.Remove(key);
            _seen[key] = new Seen(current.UsedPercent, current.ResetsAt, current.ResetEstimated);
        }
        return result;
    }

    public static (string Title, string Text) Describe(IReadOnlyList<Renewal> renewals)
    {
        static string Window(WindowKind kind) => kind == WindowKind.Weekly ? "semanal" : "de 5 horas";
        if (renewals.Count == 1)
        {
            var r = renewals[0];
            var name = r.AgentName.Replace(" Code", "");
            var when = r.AtExactTime && r.At is { } at ? $" às {at.LocalDateTime:HH:mm}" : "";
            return ($"Cota renovada · {name}", $"A janela {Window(r.Kind)} do {name} renovou{when}. Cota disponível de novo.");
        }
        var lines = renewals.Select(r => $"{r.AgentName.Replace(" Code", "")}: janela {Window(r.Kind)}");
        return ("Cotas renovadas", string.Join("\n", lines));
    }
}

/// <summary>Small persisted preferences in %LOCALAPPDATA%\AIUsageMonitor\settings.json.</summary>
internal sealed class AppSettings
{
    public bool NotifyRenewals { get; set; } = true;

    /// <summary>First run on this computer: nothing was saved yet. Shows the welcome window once.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public bool IsNew { get; set; }

    /// <summary>The second cast of characters is showing (legacy boolean; see CastId and Cast).</summary>
    public bool AltCast { get; set; }

    /// <summary>Selected character cast ("personal", "female" or "male").</summary>
    public string? CastId { get; set; }

    /// <summary>Only the quota cards, without the rooms and the characters (panel and the Central's footer).</summary>
    public bool CardsOnly { get; set; }
    /// <summary>order of the cards (CardCatalog ids); null = the default order.</summary>
    public List<string>? CardOrder { get; set; }
    /// <summary>Cards kept off the screen; null = none. The routine and the computer are still switched by their own settings.</summary>
    public List<string>? HiddenCards { get; set; }
    /// <summary>-1 preserves the legacy strip on update. 0 adapts, 1–3 request a column count.</summary>
    public int PanelColumns { get; set; } = -1;
    public Dictionary<string, string>? CardTitles { get; set; }
    /// <summary>"modern" = painel Moderno (minimalista, sem personagens); anything else = Escritório voxel 3D.</summary>
    public string? PanelStyle { get; set; }
    public string? ModernBackground { get; set; }
    public string? ModernAccent { get; set; }

    /// <summary>Balloon when a plan seems to change: 5-hour window comes or goes, new plan or allowance, cycle restart.</summary>
    public bool NotifyPlanChanges { get; set; } = true;

    /// <summary>Balloon when an agent of Habblaud waits for the user. Follows the switch in Habblaud's own settings.</summary>
    public bool NotifyHabblaud { get; set; }

    /// <summary>The computer itself (CPU, GPU, memory, drives, heavy tasks) as a fifth card, a dock ring and alerts.</summary>
    public bool PcMonitor { get; set; } = true;

    /// <summary>Balloon for sustained heat, memory or disk-space trouble (never for a momentary spike).</summary>
    public bool NotifyPcAlerts { get; set; } = true;

    /// <summary>Balloon when a detected render/export ends.</summary>
    public bool NotifyRenderDone { get; set; } = true;

    /// <summary>Null follows ready local volumes. An explicit list keeps the preferred order.</summary>
    public string? PcDisks { get; set; }
    public List<string>? PcHiddenDisks { get; set; }
    /// <summary>PC action ids in visual order. Null adapts to tools found on the machine.</summary>
    public List<string>? PcShortcuts { get; set; }

    /// <summary>The routine: tasks of the day, reminders, goals (its card, its character and its dock gauge).</summary>
    public bool TodoEnabled { get; set; } = true;
    /// <summary>Chime when a reminder's time comes.</summary>
    public bool TodoSound { get; set; } = true;
    /// <summary>Hour (0–6) the routine's day turns: before it, a check mark still counts for the day before.</summary>
    public int TodoDayTurnHour { get; set; } = 4;
    /// <summary>Optional address that receives each reminder as JSON.</summary>
    public string? TodoWebhook { get; set; }

    /// <summary>The panel as the user sized or snapped it (off = the compact panel beside the tray).</summary>
    public bool PanelFree { get; set; }
    public int PanelX { get; set; }
    public int PanelY { get; set; }
    public int PanelWidth { get; set; }
    public int PanelHeight { get; set; }

    /// <summary>the Mac card (read over SSH). Null = on wherever ~/.ssh/config has a "Host mac" entry.</summary>
    public bool? MacMonitor { get; set; }
    /// <summary>The Mac's T3 page (https://<name>.ts.net/); empty = found through Tailscale (MacConfig.T3Url).</summary>
    public string? MacT3Url { get; set; }
    /// <summary>name of the Mac's T3 tab in the Central; empty = "T3 Mac" (MacConfig.T3Name).</summary>
    public string? MacT3Name { get; set; }
    /// <summary>RustDesk ID of the remote PC. The first click asks for the ID.</summary>
    public string? RemotePcId { get; set; }

    /// <summary>Name on the PC card; empty = the model read from the firmware ("Meu PC").</summary>
    public string? PcName { get; set; }

    /// <summary>Review folder the cleanup buttons work with: the sweep moves things there, "empty" deletes its contents.</summary>
#if QUOTADESK_CORE
    public string? CleanupFolder { get; set; }   // the disk cleanup is not part of the cross-platform core
#else
    public string? CleanupFolder { get; set; } = DiskCleanup.DefaultFolder;
#endif

    public int PcGpuTempLimit { get; set; } = 85;
    /// <summary>Some CPUs run hot under load by design; only the edge of its limit is worth an alert.</summary>
    public int PcCpuTempLimit { get; set; } = 97;
    public int PcRamLimit { get; set; } = 90;
    public int PcDiskFreeGb { get; set; } = 50;

    /// <summary>Clicking anywhere outside the panel hides it (full screen and "always on top" never hide).</summary>
    public bool CloseOnClickOutside { get; set; } = true;

    /// <summary>Regular text in the bundled JetBrains Mono; off = the Windows fonts (Cascadia Mono / Segoe UI).</summary>
    public bool BundledFont { get; set; } = true;

    /// <summary>Music and small effects while the panel is open (the speaker button on its title bar).</summary>
    public bool PanelSound { get; set; } = true;
    /// <summary>5–100; 50 is the level the sounds were balanced for.</summary>
    public int PanelVolume { get; set; } = 50;
    /// <summary>the characters' effects, apart from the music (only where there are characters).</summary>
    public bool PanelEffects { get; set; } = true;
    /// <summary>which music plays: "all" (default), "lofi" or "game" (the game tracks).</summary>
    public string? MusicSet { get; set; }
    /// <summary>the music apart from the effects, the effects' own level (null: the same as the music's) and the repeat.</summary>
    public bool PanelMusic { get; set; } = true;
    public int? EffectsVolume { get; set; }
    public bool MusicRepeat { get; set; }

    /// <summary>Dock that expands on hover. Keep the original visibility key for existing installations.</summary>
    public bool SideDock { get; set; } = true;
    private DockPreferences _dock = new();
    public DockPreferences Dock { get => _dock; set => _dock = value ?? new(); }

    /// <summary>Antigravity model shown on its card, the dock and the tray (by name).</summary>
    public string? AntigravityModel { get; set; }
    public string? CreativeProvider { get; set; }
    /// <summary>Services on the Criativos card; null keeps the defaults (CreditChoice.Catalog).</summary>
    public List<string>? CreativeServices { get; set; }
    /// <summary>Services at the top of the Central; null keeps the defaults, an empty list shows none.</summary>
    public List<string>? CentralServices { get; set; }

    /// <summary>Card line and one notice when subscription credits will expire unused.</summary>
    public bool NotifyCreditAlerts { get; set; } = true;
    /// <summary>A sound of its own for each kind of notice, so they can be told apart without looking.</summary>
    public bool NoticeSounds { get; set; } = true;
    public int NoticeVolume { get; set; } = 60;
    /// <summary>How close to the renewal the expiring-credits notice comes (days).</summary>
    public int CreditExpiryDays { get; set; } = 3;
    /// <summary>Monthly price of each subscription in R$ (ids: claude, codex, antigravity and the creative services).</summary>
    public Dictionary<string, double> Prices { get; set; } = [];

    /// <summary>Page for the phone on the local network (http://this-pc:port/?k=key) and the update feed for other PCs.</summary>
    public bool PhoneEnabled { get; set; }
    public int PhonePort { get; set; } = 8790;
    public string? PhoneKey { get; set; }
    /// <summary>Telegram bot: alerts, reminders and a daily summary on the phone; the token is kept apart, protected by Windows.</summary>
    public bool TelegramEnabled { get; set; }
    public long? TelegramChat { get; set; }
    public bool TelegramAlerts { get; set; } = true;
    public bool TelegramReminders { get; set; } = true;
    /// <summary>Hour of the daily summary (0–23); negative = no daily summary.</summary>
    public int TelegramSummaryHour { get; set; } = 8;
    public string? TelegramSummaryDay { get; set; }
    /// <summary>Address of the PC that publishes updates (http://name:port/update/); empty = no automatic update.</summary>
    public string? UpdateSource { get; set; }
    public bool CheckPublicReleases { get; set; } = true;
    public bool AutoUpdate { get; set; } = true;

    /// <summary>QG 3D terminals and "send message" (the read-only view always works).</summary>
    public bool Qg3dInteractive { get; set; } = true;

    /// <summary>QG 3D visual & audio preferences: desk nameplates (off by default), tower sign (up to 16 chars; empty = off), agent nicknames, audio mute and volume (0..100).</summary>
    public bool Qg3dShowDeskNames { get; set; }
    public string Qg3dTowerSign { get; set; } = "";
    public Dictionary<string, string> Qg3dAgentNames { get; set; } = [];
    public bool Qg3dAudioMuted { get; set; }
    public int Qg3dAudioVolume { get; set; } = 70;

    /// <summary>Real weather from Open-Meteo (off unless the user chose a city).</summary>
    public bool WeatherEnabled { get; set; }
    public string? City { get; set; }
    public double? Latitude { get; set; }
    public double? Longitude { get; set; }

    [System.Text.Json.Serialization.JsonIgnore]
    internal string? CustomPath { get; set; }

    private string FilePath => CustomPath ?? PathOnDisk;
    private static string PathOnDisk => TestInstancePath.Value ?? Path.Combine(ClaudeIntegration.DataDirectory, "settings.json");

    /// <summary>
    /// A review build opened with --test-instance starts from a copy of the real settings and saves there
    /// (%TEMP%\QuotaDesk-test-instance), so moving or resizing its panel never changes the installed app's settings.
    /// </summary>
    private static readonly Lazy<string?> TestInstancePath = new(() =>
    {
        if (!Environment.GetCommandLineArgs().Contains("--test-instance")) return null;
        var folder = Path.Combine(Path.GetTempPath(), "QuotaDesk-test-instance");
        var copy = Path.Combine(folder, "settings.json");
        try
        {
            Directory.CreateDirectory(folder);
            var real = Path.Combine(ClaudeIntegration.DataDirectory, "settings.json");
            if (File.Exists(real)) File.Copy(real, copy, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return copy;
    });

    public static AppSettings Load(string? customPath = null)
    {
        var path = customPath ?? PathOnDisk;
        // A settings file broken halfway (power cut while saving, an edit by hand): the copy of the last good save is
        // used, and the broken one is kept aside instead of being overwritten by the defaults.
        var owed = false;
        var held = false;
        string? problem = null;
        foreach (var candidate in new[] { path, path + ".bak" })
        {
            try
            {
                if (BrokenFile.Read(candidate) is not { } text) continue;
                var loaded = JsonSerializer.Deserialize<AppSettings>(text) ?? new AppSettings();
                if (loaded.PanelColumns is < -1 or > 3) loaded.PanelColumns = 0;
                loaded.CustomPath = customPath;
                (loaded._keepFirst, loaded._held, loaded.LoadProblem) = (owed, held, problem);
                return loaded;
            }
            catch (JsonException) { if (candidate == path) (owed, problem) = (!BrokenFile.TryKeep(path), Problem(false)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { if (candidate == path) (owed, held, problem) = (true, true, Problem(true)); }   // held by another program: it may be good
        }
        // No file at all = a new installation; a file that could not be read is not one.
        return new AppSettings { CustomPath = customPath, PanelColumns = 0, IsNew = !File.Exists(path) && !File.Exists(path + ".bak"), _keepFirst = owed, _held = held, LoadProblem = problem };

        string Problem(bool busy) => BrokenFile.Said("ajustes do QuotaDesk", path, File.Exists(path + ".bak") ? "vieram os da gravação anterior" : "vieram os de fábrica", busy);
    }

    /// <summary>What to tell the person when the settings on disk could not be read; null when all is fine.</summary>
    internal string? LoadProblem { get; private set; }

    /// <summary>The file on disk could not be read and has no copy yet: the next save makes one first, and without it nothing is saved.</summary>
    private bool _keepFirst;
    /// <summary>The file was held by another program and never read: if it turns out to be good, nothing of this session goes over it.</summary>
    private bool _held;

    private static bool Good(string path)
    {
        try { return BrokenFile.Read(path) is { } text && JsonSerializer.Deserialize<AppSettings>(text) is not null; }
        catch (JsonException) { return false; }   // held or without permission goes up: the save fails
    }

    private static readonly object SaveSync = new();
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };
    internal static Func<AppSettings, bool>? SaveOverrideForTests { get; set; }

    /// <summary>False when the file could not be written: a control can then show the saved value again.</summary>
    public bool Save()
    {
        if (SaveOverrideForTests is { } hook && !hook(this)) return false;
        lock (SaveSync)
            try
            {
                var path = FilePath;
                if (Path.GetDirectoryName(path) is { Length: > 0 } dir) Directory.CreateDirectory(dir);
                if (_held && Good(path)) return false;
                _held = false;
                if (_keepFirst) { BrokenFile.Keep(path); _keepFirst = false; }
                // Side copy first, then a swap that keeps the previous file as .bak: never half a file on disk.
                var temp = path + "." + Environment.ProcessId + ".tmp";
                File.WriteAllText(temp, JsonSerializer.Serialize(this, Indented));
                if (File.Exists(path)) File.Replace(temp, path, path + ".bak", ignoreMetadataErrors: true);
                else File.Move(temp, path);
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException) { return false; }
    }
}
