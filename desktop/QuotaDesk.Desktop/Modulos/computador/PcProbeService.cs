using AIUsageMonitor;

namespace QuotaDesk.Desktop.Modulos.Computador;

/// <summary>
/// Background sampler for the computer card. Uses direct OS probes (Linux /proc+/sys, macOS Mach/sysctl P/Invoke)
/// without blocking the UI thread, slows down while the panel is hidden, pauses completely when PcMonitor is disabled,
/// and applies core PcAlerts, RenderStatus and PcSnapshot.Judge rules.
/// </summary>
internal sealed class PcProbeService : IDisposable
{
    public static readonly TimeSpan VisibleInterval = TimeSpan.FromMilliseconds(2500);
    public static readonly TimeSpan HiddenInterval = TimeSpan.FromSeconds(15);

    /// <summary>
    /// One stretch of the monitor being on: its own probe and its own alert memory (the Windows app makes a new PcMonitor).
    /// <see cref="Gate"/> is held for the whole reading, which may be slow; the screen's thread never asks for it.
    /// </summary>
    private sealed class Session
    {
        public readonly object Gate = new();
        public Func<DateTimeOffset, bool, RawReading>? Reader;
        public readonly PcAlerts Alerts = new();
        public bool FirstSample = true;
    }

    // Allow a fresh session past a slow old one, but cap the number of reads that can get stuck.
    private readonly SemaphoreSlim _readSlots = new(2, 2);
    // RenderStatus keeps process-wide announcement state.
    private static readonly object TaskGate = new();

    // Only state and clock, held for an instant: nothing is read while it is taken.
    private readonly object _gate = new();
    private readonly Func<AppSettings> _getSettings;
    private readonly Func<Func<DateTimeOffset, bool, RawReading>> _newReader;
    private readonly Func<DateTimeOffset, HeavyTask?> _readTask;
    private readonly Action<string, Exception> _log;
    private readonly bool _readOnly;
    private readonly System.Threading.Timer _timer;

    private Session _session = new();
    private PcSnapshot? _current;
    private bool _started;
    private bool _visible;
    private bool _enabled = true;
    private bool _disposed;
    private int _readingCount;
    private int _taskFailureLogged;

    public PcSnapshot? Current { get { lock (_gate) return _current; } }
    public int ReadingCount => Volatile.Read(ref _readingCount);

    public event Action<PcSnapshot>? Updated;
    public event Action<string, string>? Notify;

    /// <param name="newReader">Makes the reader of each session; by default the probe of this system.</param>
    /// <param name="readTask">The job reported by a render script; by default the render-status folder (nothing when read-only).</param>
    public PcProbeService(
        Func<AppSettings> getSettings,
        bool readOnly = false,
        Func<DateTimeOffset, bool, RawReading>? customReader = null,
        Func<Func<DateTimeOffset, bool, RawReading>>? newReader = null,
        Func<DateTimeOffset, HeavyTask?>? readTask = null,
        Action<string, Exception>? log = null)
    {
        _getSettings = getSettings;
        _readOnly = readOnly;
        _newReader = newReader ?? (customReader is not null ? () => customReader : CreatePlatformReader);
        _readTask = readTask ?? (readOnly ? _ => null : now => ScriptTask(now));
        _log = log ?? ErrorLog.Write;
        _timer = new System.Threading.Timer(_ => Tick(), null, Timeout.Infinite, Timeout.Infinite);
    }

    private static Func<DateTimeOffset, bool, RawReading> CreatePlatformReader()
    {
        if (OperatingSystem.IsLinux())
        {
            var linux = new LinuxProbe();
            return linux.Sample;
        }
        if (OperatingSystem.IsMacOS())
        {
            var mac = new MacProbe();
            return mac.Sample;
        }
        return (_, _) => new RawReading(null, null, null, null, null, null, []);
    }

    public static PcLimits LimitsFrom(AppSettings settings) =>
        new(settings.PcGpuTempLimit, settings.PcCpuTempLimit, settings.PcRamLimit, settings.PcDiskFreeGb);

    public void Start(bool visible, bool enabled)
    {
        lock (_gate)
        {
            if (_disposed) return;
            _started = true;
            _visible = visible;
            _enabled = enabled;
            ScheduleLocked(enabled ? TimeSpan.FromMilliseconds(200) : Timeout.InfiniteTimeSpan);
        }
    }

    public void SetVisible(bool visible)
    {
        lock (_gate)
        {
            if (_disposed || _visible == visible) return;
            _visible = visible;
            if (!_enabled) return;
            // Becoming visible triggers a quick refresh; hiding slows the clock immediately.
            ScheduleLocked(visible ? TimeSpan.FromMilliseconds(150) : HiddenInterval);
        }
    }

    public void SetEnabled(bool enabled)
    {
        lock (_gate)
        {
            if (_disposed || _enabled == enabled) return;
            _enabled = enabled;
            if (enabled)
            {
                // Nothing from before the pause counts: not the alert clocks, not the CPU ticks, not a reading still under way.
                _session = new Session();
                _current = null;
            }
            ScheduleLocked(enabled ? TimeSpan.FromMilliseconds(150) : Timeout.InfiniteTimeSpan);
        }
    }

    /// <summary>Executes one synchronous sample, waiting for a reading under way (used by tests and benchmarks).</summary>
    public PcSnapshot SampleOnce(DateTimeOffset now, bool allowFirstDeltaWait = true)
    {
        Session session;
        lock (_gate) session = _session;
        lock (session.Gate)
        {
            _readSlots.Wait();
            try { return Read(session, now, allowFirstDeltaWait); }
            finally { _readSlots.Release(); }
        }
    }

    private void Tick()
    {
        Session session;
        lock (_gate)
        {
            if (_disposed || !_enabled) return;
            session = _session;
        }

        var taken = false;
        try
        {
            // A reading still under way (a slow command, a disk that stopped answering): this tick only comes back later.
            Monitor.TryEnter(session.Gate, ref taken);
            if (taken && _readSlots.Wait(0))
            {
                try { Read(session, DateTimeOffset.Now, true); }
                finally { _readSlots.Release(); }
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _log("Módulo computador: leitura", ex);
        }
        finally
        {
            if (taken) Monitor.Exit(session.Gate);
            lock (_gate)
            {
                // A reading from before the monitor was turned off and on leaves the clock to the new one.
                if (_session == session && _enabled)
                    ScheduleLocked(_visible ? VisibleInterval : HiddenInterval);
            }
        }
    }

    /// <summary>One reading, with the session's own lock held and <c>_gate</c> free; published only if it still counts.</summary>
    private PcSnapshot Read(Session session, DateTimeOffset now, bool allowFirstDeltaWait)
    {
        var settings = _getSettings();
        var reader = session.Reader ??= _newReader();
        var raw = reader(now, allowFirstDeltaWait && session.FirstSample);
        session.FirstSample = false;
        var (snapshot, alertsToNotify) = BuildSnapshot(session, raw, settings, now);
        lock (_gate)
        {
            // Turned off, turned off and on again, or closed while it was being read.
            if (_disposed || !_enabled || _session != session) return snapshot;
            _current = snapshot;
            _readingCount++;
        }
        DispatchEvents(snapshot, settings, alertsToNotify);
        return snapshot;
    }

    private void DispatchEvents(PcSnapshot snapshot, AppSettings settings, IReadOnlyList<PcAlert> alertsToNotify)
    {
        Updated?.Invoke(snapshot);
        if (_readOnly) return;

        foreach (var alert in Notices(settings, alertsToNotify))
            Notify?.Invoke(alert.Title, alert.Text);
    }

    /// <summary>The shared rule writes the disk as on Windows ("no C:"): here it is the card's own name for it.</summary>
    internal static IReadOnlyList<PcAlert> Readable(IReadOnlyList<PcAlert> alerts, IReadOnlyList<DiskReading> disks)
    {
        if (disks.Count == 0 || !alerts.Any(a => a.Key == "disk")) return alerts;
        var mount = disks[0].Letter + ":";
        var name = ComputadorCard.FormatDiskLabel(disks[0].Letter);
        return [.. alerts.Select(a => a.Key != "disk" ? a : a with
        {
            Title = a.Title.Replace(mount, name == "Disco" ? "disco" : name, StringComparison.Ordinal),
            Text = a.Text.StartsWith(mount, StringComparison.Ordinal) ? name + a.Text[mount.Length..] : a.Text
        })];
    }

    /// <summary>
    /// What is told outside the panel. NotifyRenderDone is not looked at: it has no switch on the macOS/Linux screens,
    /// so a notice the person could not turn off is not sent.
    /// </summary>
    internal static IReadOnlyList<PcAlert> Notices(AppSettings settings, IReadOnlyList<PcAlert> alerts) =>
        settings.NotifyPcAlerts ? alerts : [];

    /// <summary>
    /// The job a script reports. The file comes from any program: a date in the future never expires and is left out, and
    /// numbers no render has (an ETA of 1e300 s, a start in the year 1, 4000% done) are dropped, keeping the rest.
    /// </summary>
    internal static HeavyTask? ScriptTask(DateTimeOffset now, string? folder = null)
    {
        var (active, _) = RenderStatus.Scan(now, folder);
        if (active is null || active.UpdatedAt - now > TimeSpan.FromMinutes(1)) return null;
        var longest = TimeSpan.FromDays(30);
        // A copy: RenderStatus keeps the one it read.
        return RenderStatus.Apply(new RenderStatus.Entry
        {
            Title = active.Title,
            Tool = active.Tool,
            State = active.State,
            UpdatedAt = active.UpdatedAt,
            StartedAt = active.StartedAt > active.UpdatedAt || active.UpdatedAt - active.StartedAt > longest ? active.UpdatedAt : active.StartedAt,
            Progress = active.Progress > 1 ? 1 : active.Progress,
            EtaSeconds = active.EtaSeconds is { } eta && eta >= 0 && eta <= longest.TotalSeconds ? eta : null
        }, null, now);
    }

    private (PcSnapshot Snapshot, IReadOnlyList<PcAlert> ToNotify) BuildSnapshot(
        Session session, RawReading raw, AppSettings settings, DateTimeOffset now)
    {
        HeavyTask? task = null;
        try
        {
            lock (TaskGate) task = _readTask(now);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Whatever a script left there never takes the computer's reading down, nor fills the log every tick.
            if (Interlocked.Exchange(ref _taskFailureLogged, 1) == 0) _log("Módulo computador: leitura", ex);
        }

        var cpuForCard = raw.CpuPercent is { } c && double.IsFinite(c) ? Math.Clamp(c, 0, 100) : double.NaN;
        var cpuForJudge = double.IsNaN(cpuForCard) ? 0.0 : cpuForCard;

        var ramTotal = raw.RamTotalGb is { } rt && rt > 0 && double.IsFinite(rt) ? rt : 0.0;
        var ramUsed = raw.RamUsedGb is { } ru && ru >= 0 && double.IsFinite(ru) ? Math.Clamp(ru, 0, ramTotal > 0 ? ramTotal : ru) : 0.0;
        var ramPercent = ramTotal > 0 ? Math.Clamp(ramUsed / ramTotal * 100.0, 0, 100) : 0.0;

        var hasGpu = raw.Gpu is not null;
        double? vramPercent = raw.Gpu is { VramUsedMb: { } vu, VramTotalMb: { } vt } && vt > 0
            ? Math.Clamp(vu / vt * 100.0, 0, 100)
            : null;

        var limits = LimitsFrom(settings);
        var rendering = task is { Kind: TaskKind.Render or TaskKind.Export };
        // During release PcAlerts still describes the main disk, even when the reading is empty.
        IReadOnlyList<DiskReading> disksForAlerts = raw.Disks.Count > 0 ? raw.Disks
            : [new("/", 0, limits.DiskFreeGb, null, null, null)];
        var alerts = session.Alerts.Update(
            limits,
            raw.CpuTempC,
            raw.Gpu?.TempC,
            ramPercent,
            vramPercent,
            disksForAlerts,
            now,
            out var toNotify,
            rendering);

        bool HasReading(PcAlert alert) => alert.Key switch
        {
            "cpu-temp" => raw.CpuTempC is not null,
            "gpu-temp" => raw.Gpu?.TempC is not null,
            "vram" => vramPercent is not null,
            "disk" => raw.Disks.Count > 0,
            _ => true
        };
        alerts = Readable([.. alerts.Where(HasReading)], raw.Disks);
        toNotify = Readable([.. toNotify.Where(HasReading)], raw.Disks);

        var verdict = PcSnapshot.Judge(cpuForJudge, raw.Gpu?.UtilizationPercent, ramPercent, task, alerts);

        var snapshot = new PcSnapshot(
            At: now,
            CpuPercent: cpuForCard,
            CpuMhz: raw.CpuMhz,
            CpuTempC: raw.CpuTempC,
            HasGpu: hasGpu,
            GpuName: raw.Gpu?.Name,
            GpuPercent: raw.Gpu?.UtilizationPercent,
            GpuTempC: raw.Gpu?.TempC,
            VramUsedMb: raw.Gpu?.VramUsedMb,
            VramTotalMb: raw.Gpu?.VramTotalMb,
            GpuWatts: raw.Gpu?.Watts,
            EncoderSessions: 0,
            RamUsedGb: ramUsed,
            RamTotalGb: ramTotal,
            Disks: raw.Disks,
            OnBattery: raw.OnBattery,
            BatteryPercent: raw.BatteryPercent,
            TopCpu: [],
            TopMemory: [],
            TopGpu: [],
            Task: task,
            Alerts: alerts,
            Verdict: verdict);

        return (snapshot, toNotify);
    }

    private void ScheduleLocked(TimeSpan dueTime)
    {
        if (!_started || _disposed) return;
        try { _timer.Change(dueTime, Timeout.InfiniteTimeSpan); }
        catch (ObjectDisposedException) { }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _timer.Dispose();
        }
    }
}
