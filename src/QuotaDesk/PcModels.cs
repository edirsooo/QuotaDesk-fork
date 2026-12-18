using System.Globalization;
using System.Text.Json;

namespace AIUsageMonitor;

internal enum PcVerdict { Free, Busy, Rendering, Limit }

internal enum TaskKind { Render, Export, Heavy }

/// <summary>One monitored drive. Rates are null until two samples exist (or when Windows does not report them).</summary>
internal sealed record DiskReading(string Letter, double TotalGb, double FreeGb, double? ReadBps, double? WriteBps, double? ActivePercent)
{
    public double UsedPercent => TotalGb <= 0 ? 0 : Math.Clamp((TotalGb - FreeGb) / TotalGb * 100, 0, 100);
    public double IoBps => (ReadBps ?? 0) + (WriteBps ?? 0);
}

/// <summary>Processes with the same image name, summed (a browser is dozens of processes).</summary>
internal sealed record ProcUse(string Name, int Count, double CpuPercent, double MemoryMb, double GpuPercent);

/// <summary>One process as the render detection sees it. CPU is a share of the whole machine (0–100).</summary>
internal sealed record ProcInfo(int Pid, int ParentPid, string Name, double CpuPercent, double MemoryMb, long CreateTime, string? CommandLine = null);

/// <summary>
/// A heavy job seen right now. Process-based detection never invents progress: <see cref="Progress"/> and
/// <see cref="Eta"/> exist only when a render script reports them (see <see cref="RenderStatus"/>).
/// </summary>
internal sealed record HeavyTask(TaskKind Kind, string Label, string Process, string? Origin, DateTimeOffset Since,
    string? Title = null, double? Progress = null, TimeSpan? Eta = null, bool EtaEstimated = false, bool FromScript = false)
{
    public string Elapsed(DateTimeOffset now) => PcText.Span(now - Since);

    /// <summary>"Renderizando · ffmpeg" / "Renderizando · Exemplo A · 42%".</summary>
    public string Line => Label + " · " + (Title ?? Process) + (Progress is { } p ? $" · {p * 100:0}%" : "");
}

internal sealed record PcAlert(string Key, string Title, string Text);

internal sealed record PcSample(DateTimeOffset At, double Cpu, double? Gpu, double Ram, double? CpuTemp, double? GpuTemp, double DiskBps);

/// <summary>Everything the UI shows about the computer at one instant. Null = not available on this machine.</summary>
internal sealed record PcSnapshot(DateTimeOffset At, double CpuPercent, double? CpuMhz, double? CpuTempC,
    bool HasGpu, string? GpuName, double? GpuPercent, double? GpuTempC, double? VramUsedMb, double? VramTotalMb, double? GpuWatts, int EncoderSessions,
    double RamUsedGb, double RamTotalGb, IReadOnlyList<DiskReading> Disks, bool? OnBattery, int? BatteryPercent,
    IReadOnlyList<ProcUse> TopCpu, IReadOnlyList<ProcUse> TopMemory, IReadOnlyList<ProcUse> TopGpu,
    HeavyTask? Task, IReadOnlyList<PcAlert> Alerts, PcVerdict Verdict)
{
    public string? GateOwner { get; init; }
    public IReadOnlyList<string> GateQueue { get; init; } = [];
    /// <summary><see cref="GateOwner"/> renders without a ticket of the gate (seen by its engine,
    /// ffmpeg or Blender, among the gate's participants). Between accounts only the name, the start and the engine cross.</summary>
    public bool GateOutside { get; init; }
    /// <summary>Who else renders at the same time without a ticket, the oldest first ("Também: Bruno").</summary>
    public IReadOnlyList<string> GateAlso { get; init; } = [];
    /// <summary>Everybody rendering outside the gate now, for the "?" sheet and the text of the reading.</summary>
    public IReadOnlyList<string> GateOutsiders => GateOutside && GateOwner is { } first ? [first, .. GateAlso] : GateAlso;
    public double RamPercent => RamTotalGb <= 0 ? 0 : Math.Clamp(RamUsedGb / RamTotalGb * 100, 0, 100);
    public double? VramPercent => VramUsedMb is { } u && VramTotalMb is { } t && t > 0 ? Math.Clamp(u / t * 100, 0, 100) : null;

    /// <summary>The drive the user works on (first of the configured list that exists).</summary>
    public DiskReading? MainDisk => Disks.Count > 0 ? Disks[0] : null;

    /// <summary>The resource closest to its limit, for the dock ring.</summary>
    public (string Name, double Percent) Tightest
    {
        get
        {
            var best = ("CPU", CpuPercent);
            if (GpuPercent is { } gpu && gpu > best.Item2) best = ("GPU", gpu);
            if (RamPercent > best.Item2) best = ("RAM", RamPercent);
            return best;
        }
    }

    public string VerdictLabel => Verdict switch
    {
        PcVerdict.Limit => "NO LIMITE",
        PcVerdict.Rendering => Task?.Kind == TaskKind.Export ? "EXPORTANDO" : "RENDERIZANDO",
        PcVerdict.Busy => "OCUPADO",
        _ => "LIVRE"
    };

    public string Advice => Verdict switch
    {
        PcVerdict.Limit => "No limite: evite abrir mais coisas agora",
        PcVerdict.Rendering => CpuPercent < 60 && (GpuPercent ?? 0) < 70 && RamPercent < 80
            ? "Renderizando com folga: dá para seguir em tarefas leves"
            : "Melhor deixar o computador concentrado na renderização",
        PcVerdict.Busy => "Dá para trabalhar; tarefas pesadas vão disputar recursos",
        _ => "Recursos de sobra para trabalhar"
    };

    public static PcVerdict Judge(double cpu, double? gpu, double ram, HeavyTask? task, IReadOnlyList<PcAlert> alerts)
    {
        // A render is supposed to fill the CPU: that is "rendering", not "at the limit".
        var working = task is { Kind: TaskKind.Render or TaskKind.Export };
        if (alerts.Any(a => a.Key != "disk") || ram >= 92 || (cpu >= 92 && !working)) return PcVerdict.Limit;
        if (working) return PcVerdict.Rendering;
        if (cpu >= 50 || (gpu ?? 0) >= 60 || ram >= 80 || task is not null) return PcVerdict.Busy;
        return PcVerdict.Free;
    }
}

internal static class PcText
{
    private static readonly CultureInfo Pt = CultureInfo.GetCultureInfo("pt-BR");

    public static string Span(TimeSpan t)
    {
        if (t < TimeSpan.Zero) t = TimeSpan.Zero;
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours}h {t.Minutes:00}min" : t.TotalMinutes >= 1 ? $"{(int)t.TotalMinutes} min" : $"{Math.Max(1, (int)t.TotalSeconds)} s";
    }

    public static string Gb(double gb) => gb >= 100 ? gb.ToString("0", Pt) : gb.ToString("0.0", Pt);

    public static string Rate(double bytesPerSecond) => bytesPerSecond >= 1024 * 1024 * 1024 ? (bytesPerSecond / 1024 / 1024 / 1024).ToString("0.0", Pt) + " GB/s"
        : bytesPerSecond >= 1024 * 1024 ? (bytesPerSecond / 1024 / 1024).ToString(bytesPerSecond >= 10 * 1024 * 1024 ? "0" : "0.0", Pt) + " MB/s"
        : bytesPerSecond >= 1024 ? (bytesPerSecond / 1024).ToString("0", Pt) + " KB/s" : "0 KB/s";

    public static string Mb(double mb) => mb >= 1024 ? (mb / 1024).ToString("0.0", Pt) + " GB" : mb.ToString("0", Pt) + " MB";

    public static string Temp(double? c) => c is { } v ? $"{v:0}°C" : "--";

    private static string? _machine;

    /// <summary>
    /// The computer's own name for the card: the model family from the firmware without the maker
    /// ("Marca Modelo 15" → "Meu PC"), or "PC" when the firmware says nothing useful.
    /// </summary>
    public static string MachineName(string? custom = null)
    {
        if (!string.IsNullOrWhiteSpace(custom)) return custom.Trim().Length > 14 ? custom.Trim()[..14] : custom.Trim();
        if (!OperatingSystem.IsWindows()) return "Computador";
        if (_machine is not null) return _machine;
        var name = "PC";
        try
        {
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS");
            var maker = key?.GetValue("SystemManufacturer") as string ?? "";
            foreach (var value in new[] { "SystemFamily", "SystemProductName" })
            {
                var text = (key?.GetValue(value) as string ?? "").Trim();
                if (maker.Length > 0 && text.StartsWith(maker, StringComparison.OrdinalIgnoreCase)) text = text[maker.Length..].Trim();
                // "V 15" → "V15": a lone letter followed by the size reads as one model code.
                text = System.Text.RegularExpressions.Regex.Replace(text, @"\b([A-Za-z]) (\d+)\b", "$1$2");
                if (text.Length is < 3 or > 14 || text.Contains("System", StringComparison.OrdinalIgnoreCase) ||
                    text.Contains("O.E.M", StringComparison.OrdinalIgnoreCase) || text.Contains("Default", StringComparison.OrdinalIgnoreCase)) continue;
                name = text;
                break;
            }
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
        return _machine = name;
    }
}

/// <summary>
/// Sustained conditions only: a spike never alerts. Each rule must hold for its whole sustain time, notifies once per
/// episode, and a new episode needs the condition to be gone for a while plus a cooldown since the last notice.
/// </summary>
internal sealed class PcAlerts
{
    private sealed class State
    {
        public DateTimeOffset? Since, ClearSince, Notified;
        public bool Announced;
    }

    private readonly Dictionary<string, State> _states = [];
    private string? _mainVolume;
    private static readonly TimeSpan Release = TimeSpan.FromSeconds(60);

    public IReadOnlyList<PcAlert> Update(PcLimits limits, double? cpuTemp, double? gpuTemp, double ramPercent, double? vramPercent,
        IReadOnlyList<DiskReading> disks, DateTimeOffset now, out IReadOnlyList<PcAlert> toNotify, bool rendering = false)
    {
        var active = new List<PcAlert>();
        var notify = new List<PcAlert>();
        void Rule(string key, bool condition, TimeSpan sustain, TimeSpan cooldown, Func<PcAlert> describe)
        {
            if (!_states.TryGetValue(key, out var s)) _states[key] = s = new State();
            if (condition)
            {
                s.ClearSince = null;
                s.Since ??= now;
                if (now - s.Since < sustain) return;
                var alert = describe();
                active.Add(alert);
                if (s.Announced) return;
                s.Announced = true;
                if (s.Notified is { } last && now - last < cooldown) return;
                s.Notified = now;
                notify.Add(alert);
                return;
            }
            if (s.Since is null) return;
            s.ClearSince ??= now;
            if (now - s.ClearSince < Release) { if (now - s.Since >= sustain) active.Add(describe()); return; }
            s.Since = null; s.ClearSince = null; s.Announced = false;
        }

        var half = TimeSpan.FromMinutes(30);
        Rule("gpu-temp", gpuTemp is { } g && g >= limits.GpuTemp, TimeSpan.FromMinutes(2), half,
            () => new("gpu-temp", "GPU quente", $"GPU em {gpuTemp:0}°C há mais de 2 min (limite {limits.GpuTemp}°C)"));
        // A notebook CPU sits at its thermal ceiling for the whole of a render: expected, so not an alert then.
        Rule("cpu-temp", !rendering && cpuTemp is { } c && c >= limits.CpuTemp, TimeSpan.FromMinutes(3), half,
            () => new("cpu-temp", "CPU quente", $"CPU em {cpuTemp:0}°C há mais de 3 min (limite {limits.CpuTemp}°C)"));
        Rule("ram", ramPercent >= limits.RamPercent, TimeSpan.FromMinutes(2), half,
            () => new("ram", "Memória quase cheia", $"RAM em {ramPercent:0}% há mais de 2 min (limite {limits.RamPercent}%)"));
        Rule("vram", vramPercent is { } v && v >= 95, TimeSpan.FromMinutes(2), half,
            () => new("vram", "Memória de vídeo quase cheia", $"VRAM em {vramPercent:0}% há mais de 2 min"));
        var main = disks.Count > 0 ? disks[0] : null;
        // Never keep the previous disk's warning on a different letter (or dereference an absent disk
        // during the one-minute recovery period). Cooldowns remain independent for each volume.
        if (_mainVolume != main?.Letter)
        {
            if (_mainVolume is { } previous && _states.TryGetValue("disk:" + previous, out var old))
                _states["disk:" + previous] = new State { Notified = old.Notified };
            _mainVolume = main?.Letter;
        }
        if (main is not null)
            Rule("disk:" + main.Letter, main.FreeGb < limits.DiskFreeGb, TimeSpan.Zero, TimeSpan.FromHours(12),
                () => new("disk", $"Pouco espaço no {main.Letter}:", $"{main.Letter}: com {PcText.Gb(main.FreeGb)} GB livres (limite {limits.DiskFreeGb} GB)"));
        toNotify = notify;
        return active;
    }
}

internal readonly record struct PcLimits(int GpuTemp, int CpuTemp, int RamPercent, int DiskFreeGb);

/// <summary>
/// Recognises rendering by what is really running. Three levels of certainty, each named as such on screen:
/// a render tool is running (ffmpeg, Blender in background, headless Chrome drawing frames); an editor is running
/// while the GPU video encoder has a session open; or simply one program holding the machine for a minute.
/// </summary>
internal sealed class RenderWatch
{
    private static readonly Dictionary<string, string> Direct = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ffmpeg"] = "ffmpeg", ["aerender"] = "After Effects (aerender)", ["HandBrakeCLI"] = "HandBrake", ["chrome-headless-shell"] = "Chrome headless",
        ["remotion"] = "Remotion", ["melt"] = "Shotcut (melt)", ["SvtAv1EncApp"] = "SVT-AV1", ["x264"] = "x264", ["x265"] = "x265",
        ["Adobe Media Encoder"] = "Media Encoder"
    };

    private static readonly Dictionary<string, string> Editors = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Resolve"] = "DaVinci Resolve", ["CapCut"] = "CapCut", ["Adobe Premiere Pro"] = "Premiere Pro", ["AfterFX"] = "After Effects",
        ["blender"] = "Blender", ["HandBrake"] = "HandBrake", ["shotcut"] = "Shotcut", ["kdenlive"] = "Kdenlive", ["vegas"] = "Vegas",
        ["obs64"] = "OBS"
    };

    private static readonly (string Name, string Label)[] Origins =
    [
        ("claude", "Claude Code"), ("codex", "Codex"), ("ChatGPT", "Codex"), ("Antigravity", "Antigravity"), ("Code", "VS Code"), ("Cursor", "Cursor")
    ];

    private static readonly HashSet<string> Ignored = new(StringComparer.OrdinalIgnoreCase) { "Idle", "System", "Memory Compression", "QuotaDesk", "" };

    private static readonly TimeSpan Grace = TimeSpan.FromSeconds(25);
    private readonly Dictionary<string, (double Cpu, ProcInfo First)> _cpuByName = new(StringComparer.OrdinalIgnoreCase);
    private HeavyTask? _current;
    private DateTimeOffset _lastSeen;
    private string? _pendingKey;
    private int _pendingCount;
    private string? _heavyName;
    private DateTimeOffset _heavySince;
    private DateTimeOffset _gpuSince;
    private bool _gpuHot;

    /// <summary>True when the command line needs a look to tell a render from an open editor/browser.</summary>
    public static bool NeedsCommandLine(string name) => name.Equals("blender", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("chrome", StringComparison.OrdinalIgnoreCase) || name.Equals("msedge", StringComparison.OrdinalIgnoreCase);

    public HeavyTask? Update(IReadOnlyList<ProcInfo> procs, int encoderSessions, double? gpuPercent, IReadOnlyDictionary<int, double> gpuByPid,
        DateTimeOffset now, out HeavyTask? finished)
    {
        finished = null;
        var found = Detect(procs, encoderSessions, gpuPercent, gpuByPid, now);

        // A render pipeline alternates tools (frames in Chrome, then ffmpeg): as long as some render/export step is
        // present it is the same job, and it only ends after a pause with none.
        if (found is not null)
        {
            var key = found.Value.Kind + "|" + found.Value.Process;
            var sameClass = _current is not null && IsWork(_current.Kind) == IsWork(found.Value.Kind);
            if (_current is not null && sameClass)
            {
                _lastSeen = now;
                if (_current.Process != found.Value.Process || _current.Kind != found.Value.Kind)
                    _current = _current with { Kind = found.Value.Kind, Label = found.Value.Label, Process = found.Value.Process, Origin = found.Value.Origin ?? _current.Origin };
                return _current;
            }
            // New job: a render tool must be there on two readings in a row (ffmpeg also runs for one-second probes).
            if (_pendingKey == key) _pendingCount++; else { _pendingKey = key; _pendingCount = 1; }
            var needed = found.Value.Kind == TaskKind.Heavy ? 1 : 2;
            if (_pendingCount >= needed && (_current is null || IsWork(found.Value.Kind)))
            {
                if (_current is not null) finished = Finish(_current, now);
                _current = new HeavyTask(found.Value.Kind, found.Value.Label, found.Value.Process, found.Value.Origin, found.Value.Since ?? now);
                _lastSeen = now;
                _pendingKey = null; _pendingCount = 0;
            }
            return _current;
        }

        _pendingKey = null; _pendingCount = 0;
        if (_current is null) return null;
        if (now - _lastSeen < Grace) return _current;
        finished = Finish(_current, now);
        _current = null;
        return null;
    }

    private static bool IsWork(TaskKind kind) => kind is TaskKind.Render or TaskKind.Export;

    /// <summary>Worth a "finished" notice only for real render/export jobs that lasted a while.</summary>
    private HeavyTask? Finish(HeavyTask task, DateTimeOffset now) =>
        IsWork(task.Kind) && _lastSeen - task.Since >= TimeSpan.FromSeconds(45) ? task : null;

    private (TaskKind Kind, string Label, string Process, string? Origin, DateTimeOffset? Since)? Detect(IReadOnlyList<ProcInfo> procs,
        int encoderSessions, double? gpuPercent, IReadOnlyDictionary<int, double> gpuByPid, DateTimeOffset now)
    {
        // Runs every few seconds for as long as the app lives: one pass over the list, the lookup table only when needed.
        Dictionary<int, ProcInfo>? lookup = null;
        Dictionary<int, ProcInfo> ByPid()
        {
            if (lookup is not null) return lookup;
            lookup = new Dictionary<int, ProcInfo>(procs.Count);
            foreach (var p in procs) lookup[p.Pid] = p;
            return lookup;
        }
        string? Origin(ProcInfo p)
        {
            var byPid = ByPid();
            var current = p;
            for (var depth = 0; depth < 10; depth++)
            {
                if (!byPid.TryGetValue(current.ParentPid, out var parent) || parent.CreateTime > current.CreateTime || parent.Pid == current.Pid) return null;
                foreach (var (name, label) in Origins)
                    if (parent.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) return label;
                current = parent;
            }
            return null;
        }

        // 1. Render tools.
        Dictionary<string, (double Cpu, ProcInfo First)>? found = null, editorUse = null;
        _cpuByName.Clear();
        foreach (var p in procs)
        {
            if (p.CpuPercent >= 0.5 && !Ignored.Contains(p.Name))
                _cpuByName[p.Name] = _cpuByName.TryGetValue(p.Name, out var sum) ? (sum.Cpu + p.CpuPercent, sum.First) : (p.CpuPercent, p);
            if (Editors.TryGetValue(p.Name, out var editorName))
            {
                editorUse ??= [];
                editorUse[editorName] = editorUse.TryGetValue(editorName, out var use) ? (use.Cpu + p.CpuPercent, use.First) : (p.CpuPercent, p);
            }
            string? display = null;
            if (Direct.TryGetValue(p.Name, out var d)) display = d;
            // Python's imageio-ffmpeg ships its own binary ("ffmpeg-win-x86_64-v7.1"): same tool, other file name.
            else if (p.Name.StartsWith("ffmpeg", StringComparison.OrdinalIgnoreCase)) display = "ffmpeg";
            else if (p.CommandLine is { } cmd)
            {
                if (p.Name.Equals("blender", StringComparison.OrdinalIgnoreCase) && (cmd.Contains(" -b ") || cmd.Contains(" --background") || cmd.EndsWith(" -b", StringComparison.Ordinal)))
                    display = "Blender";
                else if (cmd.Contains("--headless") && !cmd.Contains("--type=")) display = "Chrome headless";
            }
            if (display is null) continue;
            found ??= [];
            found[display] = found.TryGetValue(display, out var e) ? (e.Cpu + p.CpuPercent, e.First) : (p.CpuPercent, p);
        }
        var direct = found ?? [];
        // Headless Chrome is also plain automation: it counts only while it is really drawing (with its children).
        if (direct.ContainsKey("Chrome headless"))
        {
            var roots = procs.Where(p => p.CommandLine is { } c && c.Contains("--headless") && !c.Contains("--type=") || p.Name.Equals("chrome-headless-shell", StringComparison.OrdinalIgnoreCase))
                .Select(p => p.Pid).ToHashSet();
            var cpu = procs.Where(p => roots.Contains(p.Pid) || roots.Contains(p.ParentPid)).Sum(p => p.CpuPercent);
            if (cpu < 6 && direct.Count == 1) direct.Remove("Chrome headless");
        }
        if (direct.Count > 0)
        {
            var (name, entry) = direct.OrderByDescending(kv => kv.Key == "ffmpeg" ? 1 : 0).ThenByDescending(kv => kv.Value.Cpu).Select(kv => (kv.Key, kv.Value)).First();
            var label = name == "Chrome headless" ? "Renderizando quadros" : "Renderizando";
            return (TaskKind.Render, label, name, Origin(entry.First), null);
        }

        // 2. An editor with the GPU encoder in use.
        if (encoderSessions > 0 && editorUse is not null)
        {
            var exporting = editorUse.Where(e => e.Value.Cpu >= 2).OrderByDescending(e => e.Value.Cpu).FirstOrDefault();
            if (exporting.Key is not null)
                return (TaskKind.Export, exporting.Key == "OBS" ? "Gravando" : "Exportando vídeo", exporting.Key, Origin(exporting.Value.First), null);
        }

        // 3. One program holding the CPU (≥ 40% of the machine) or the GPU (≥ 85%) for a minute.
        (string? Name, double Cpu, ProcInfo? First) top = default;
        foreach (var (name, use) in _cpuByName)
            if (use.Cpu > top.Cpu) top = (name, use.Cpu, use.First);
        if (top.Name is not null && top.First is not null && top.Cpu >= 40)
        {
            if (!string.Equals(_heavyName, top.Name, StringComparison.OrdinalIgnoreCase)) { _heavyName = top.Name; _heavySince = now; }
            if (now - _heavySince >= TimeSpan.FromSeconds(60))
                return (TaskKind.Heavy, "Carga pesada", Editors.GetValueOrDefault(top.Name, top.Name), Origin(top.First), _heavySince);
        }
        else _heavyName = null;

        if (gpuPercent is >= 85)
        {
            if (!_gpuHot) { _gpuHot = true; _gpuSince = now; }
            if (now - _gpuSince >= TimeSpan.FromSeconds(60) && gpuByPid.Count > 0)
            {
                var pid = gpuByPid.OrderByDescending(kv => kv.Value).First().Key;
                if (ByPid().TryGetValue(pid, out var owner) && !Ignored.Contains(owner.Name))
                    return (TaskKind.Heavy, "GPU em carga", Editors.GetValueOrDefault(owner.Name, owner.Name), Origin(owner), _gpuSince);
            }
        }
        else _gpuHot = false;
        return null;
    }
}

/// <summary>
/// Optional contract for render scripts: one small JSON per job in %LOCALAPPDATA%\AIUsageMonitor\render-status.
/// Written by "QuotaDesk.exe --render-status &lt;id&gt; &lt;0..1|done|failed&gt; [title] [etaSeconds]" or by any script directly.
/// This is the only source of progress and remaining time: nothing is guessed from CPU load.
/// </summary>
internal static class RenderStatus
{
    public sealed class Entry
    {
        public string? Title { get; set; }
        public string? Tool { get; set; }
        public double Progress { get; set; }
        public double? EtaSeconds { get; set; }
        public string State { get; set; } = "running";
        public DateTimeOffset StartedAt { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
    }

    public static string Folder => Path.Combine(ClaudeIntegration.DataDirectory, "render-status");
    private static readonly TimeSpan Fresh = TimeSpan.FromMinutes(3);
    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true };

    /// <summary>Command-line entry: returns the process exit code.</summary>
    public static int Write(string[] args, string? folder = null)
    {
        // --render-status <id> <progress|done|failed> [title] [etaSeconds]
        if (args.Length < 3) return 2;
        var dir = folder ?? Folder;
        var id = string.Concat(args[1].Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '-'));
        if (id.Length == 0) return 2;
        var path = Path.Combine(dir, id + ".json");
        var now = DateTimeOffset.Now;
        var entry = Read(path) is { State: "running" } old && now - old.UpdatedAt < TimeSpan.FromHours(12) ? old : new Entry { StartedAt = now };
        var value = args[2].Trim().ToLowerInvariant();
        if (value is "done" or "failed") { entry.State = value; if (value == "done") entry.Progress = 1; }
        else if (double.TryParse(value.TrimEnd('%').Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var p))
        {
            entry.State = "running";
            entry.Progress = Math.Clamp(value.EndsWith('%') || p > 1 ? p / 100 : p, 0, 1);
        }
        else return 2;
        if (args.Length > 3 && args[3].Length > 0) entry.Title = args[3].Length > 40 ? args[3][..40] : args[3];
        entry.EtaSeconds = args.Length > 4 && double.TryParse(args[4].Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var eta) ? eta : null;
        entry.UpdatedAt = now;
        try
        {
            Directory.CreateDirectory(dir);
            File.WriteAllText(path, JsonSerializer.Serialize(entry, Json));
            return 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return 1; }
    }

    private static Entry? Read(string path)
    {
        try { return File.Exists(path) ? JsonSerializer.Deserialize<Entry>(File.ReadAllText(path), Json) : null; }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { return null; }
    }

    private static readonly HashSet<string> Announced = [];

    // every reading of the computer opened and parsed every file of the folder again. A file is now read
    // again only when its date or size changed; the listing of the folder already brings both. One written in the last
    // seconds is not kept (a disk that dates files in steps of 2 s could hide a second write), and nobody changes an Entry.
    private static readonly Dictionary<string, (DateTime Written, long Length, Entry Entry)> Parsed = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Checks only: how many files were opened and parsed by <see cref="Scan"/>.</summary>
    internal static int Reads { get; private set; }

    private static Entry? ReadChanged(FileInfo info, string file)
    {
        DateTime written;
        long length;
        try { (written, length) = (info.LastWriteTimeUtc, info.Length); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return Read(file); }
        lock (Parsed)
            if (Parsed.TryGetValue(file, out var kept) && kept.Written == written && kept.Length == length) return kept.Entry;
        Reads++;
        var entry = Read(file);
        lock (Parsed)
        {
            if (entry is not null && DateTime.UtcNow - written > TimeSpan.FromSeconds(5)) Parsed[file] = (written, length, entry);
            else Parsed.Remove(file);
        }
        return entry;
    }

    /// <summary>The job being reported now (if any) and the ones that just ended.</summary>
    public static (Entry? Active, IReadOnlyList<Entry> Ended) Scan(DateTimeOffset now, string? folder = null)
    {
        var dir = folder ?? Folder;
        Entry? active = null;
        var ended = new List<Entry>();
        if (!Directory.Exists(dir)) return (null, ended);
        FileInfo[] files;
        try { files = new DirectoryInfo(dir).GetFiles("*.json"); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return (null, ended); }
        lock (Parsed)
        {
            // What left the folder leaves the memory too.
            var gone = Parsed.Keys.Where(key => string.Equals(Path.GetDirectoryName(key), dir, StringComparison.OrdinalIgnoreCase)
                && !files.Any(f => string.Equals(Path.Combine(dir, f.Name), key, StringComparison.OrdinalIgnoreCase))).ToList();
            foreach (var key in gone) Parsed.Remove(key);
        }
        foreach (var info in files)
        {
            var file = Path.Combine(dir, info.Name);   // as Directory.GetFiles named it: the key of what was announced
            if (ReadChanged(info, file) is not { } e) continue;
            var age = now - e.UpdatedAt;
            if (e.State == "running")
            {
                if (age < Fresh && (active is null || e.UpdatedAt > active.UpdatedAt)) active = e;
                else if (age > TimeSpan.FromHours(24)) TryDelete(file);
                continue;
            }
            var key = file + "|" + e.UpdatedAt.ToUnixTimeMilliseconds();
            if (age < TimeSpan.FromMinutes(2) && Announced.Add(key)) ended.Add(e);
            else if (age > TimeSpan.FromHours(1)) TryDelete(file);
        }
        return (active, ended);
    }

    private static void TryDelete(string file)
    {
        try { File.Delete(file); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        lock (Parsed) Parsed.Remove(file);
    }

    /// <summary>
    /// Remaining time: what the script said, or — from its own progress — elapsed × (rest ÷ done). Below 5% of
    /// progress the ratio swings too much to mean anything, so nothing is shown.
    /// </summary>
    public static (TimeSpan? Eta, bool Estimated) Eta(Entry e, DateTimeOffset now)
    {
        if (e.EtaSeconds is { } given) return (TimeSpan.FromSeconds(Math.Max(0, given - (now - e.UpdatedAt).TotalSeconds)), false);
        if (e.Progress is < 0.05 or >= 1) return (null, false);
        var elapsed = e.UpdatedAt - e.StartedAt;
        if (elapsed < TimeSpan.FromSeconds(10)) return (null, false);
        var total = elapsed.TotalSeconds / e.Progress;
        return (TimeSpan.FromSeconds(Math.Max(0, total - (now - e.StartedAt).TotalSeconds)), true);
    }

    public static HeavyTask Apply(Entry e, HeavyTask? detected, DateTimeOffset now)
    {
        var (eta, estimated) = Eta(e, now);
        var title = e.Title is { Length: > 0 } t ? t : null;
        return detected is { Kind: TaskKind.Render or TaskKind.Export }
            ? detected with { Title = title, Progress = e.Progress >= 0 ? e.Progress : null, Eta = eta, EtaEstimated = estimated, FromScript = true, Since = e.StartedAt < detected.Since ? e.StartedAt : detected.Since }
            : new HeavyTask(TaskKind.Render, "Renderizando", e.Tool ?? "script", null, e.StartedAt, title, e.Progress >= 0 ? e.Progress : null, eta, estimated, true);
    }
}
