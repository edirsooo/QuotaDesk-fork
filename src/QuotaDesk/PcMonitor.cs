using System.Runtime.InteropServices;
using System.Text;

namespace AIUsageMonitor;

/// <summary>
/// Reads the computer itself: CPU, memory, drives, GPU, temperatures and the heaviest processes. Everything comes from
/// Windows performance counters (PDH), one system call for the process list and the NVIDIA driver's own library
/// (nvml.dll) — no admin rights, no kernel driver, no process started per reading.
/// Cadence: 2 s while a QuotaDesk window shows the numbers, 5 s otherwise (alerts and render detection keep working).
/// </summary>
internal sealed unsafe class PcMonitor : IDisposable
{
    private readonly AppSettings _settings;
    private readonly object _gate = new();
    private readonly System.Threading.Timer _timer;
    private readonly PcAlerts _alerts = new();
    private readonly RenderWatch _renders = new();
    private readonly List<PcSample> _history = [];
    private readonly int _cores = Math.Max(1, Environment.ProcessorCount);
    private volatile bool _foreground;
    private volatile bool _disposed;
    private int _tick;
    private bool _wasForeground;

    /// <summary>Raised on a worker thread after each reading.</summary>
    public event Action? Changed;
    /// <summary>Alerts and "render finished": title, text, warning?</summary>
    public event Action<string, string, bool>? Notice;

    public PcSnapshot? Current { get; private set; }
    public static readonly TimeSpan HistorySpan = TimeSpan.FromMinutes(10);

    public sealed record PcProcSnapshot(int Pid, int ParentPid, string Name, double CpuPercent, double MemoryMb, double GpuPercent);
    private List<PcProcSnapshot> _lastProcesses = [];

    public IReadOnlyList<PcProcSnapshot> LastProcesses()
    {
        lock (_gate) return _lastProcesses.ToArray();
    }

    public static (double UsedGb, double TotalGb, double FreeGb) ReadMemoryGb()
    {
        var memory = new MemoryStatusEx { Length = (uint)sizeof(MemoryStatusEx) };
        if (!GlobalMemoryStatusEx(ref memory) || memory.TotalPhys == 0) return (0, 0, 0);
        var total = memory.TotalPhys / 1073741824d;
        var free = memory.AvailPhys / 1073741824d;
        return (Math.Max(0, total - free), total, free);
    }

    public IReadOnlyList<PcSample> History()
    {
        lock (_history) return _history.ToArray();
    }

    public bool Foreground
    {
        get => _foreground;
        set
        {
            if (_foreground == value) return;
            _foreground = value;
            if (value) try { _timer.Change(0, Timeout.Infinite); } catch (ObjectDisposedException) { }
        }
    }

    public PcMonitor(AppSettings settings)
    {
        _settings = settings;
        _timer = new System.Threading.Timer(_ => Tick(), null, 300, Timeout.Infinite);
    }

    private void Tick()
    {
        try
        {
            lock (_gate)
            {
                if (_disposed) return;
                Sample(DateTimeOffset.Now);
            }
            Changed?.Invoke();
        }
        catch (Exception ex) { ErrorLog.Write("pc-monitor", ex); }
        finally
        {
            try { if (!_disposed) _timer.Change(_foreground ? 2000 : 5000, Timeout.Infinite); } catch (ObjectDisposedException) { }
        }
    }

    /// <summary>One reading right now, for --snapshot and the self-test (waits for the rate counters' second sample).</summary>
    public PcSnapshot ReadNow()
    {
        lock (_gate)
        {
            _foreground = true;
            Sample(DateTimeOffset.Now);
            Thread.Sleep(1100);
            Sample(DateTimeOffset.Now);
            return Current!;
        }
    }

    // ------------------------------------------------------------------ sampling

    private IntPtr _query, _cpuUtility, _cpuTime, _cpuPerformance, _cpuFrequency, _thermal;
    private IntPtr _gpuQuery, _gpuEngine, _gpuAdapterMemory;
    private readonly Dictionary<string, (IntPtr Read, IntPtr Write, IntPtr Idle)> _diskCounters = new(StringComparer.OrdinalIgnoreCase);
    private bool _pdhReady, _pdhFailed;
    private long _idlePrev, _totalPrev;
    private List<(string Letter, double Total, double Free)> _space = [];
    private DateTimeOffset _spaceAt;
    private Dictionary<int, double> _gpuByPid = [];
    private double? _gpuCounterPercent, _gpuCounterVramMb;
    private List<ProcUse> _topCpu = [], _topMemory = [], _topGpu = [];
    private HeavyTask? _task;
    private DateTimeOffset _scriptEndedAt;

    private void Sample(DateTimeOffset now)
    {
        EnsurePdh();
        if (_pdhReady) PdhCollectQueryData(_query);

        var cpu = Value(_cpuUtility) ?? Value(_cpuTime) ?? SystemTimesCpu() ?? Current?.CpuPercent ?? 0;
        cpu = Math.Clamp(cpu, 0, 100);
        double? mhz = null;
        if (Value(_cpuFrequency) is { } baseMhz && baseMhz > 0)
            mhz = Value(_cpuPerformance, uncapped: true) is { } perf && perf > 0 ? baseMhz * perf / 100 : baseMhz;
        double? cpuTemp = null;
        foreach (var (_, tenthsKelvin) in Values(_thermal))
        {
            var celsius = tenthsKelvin / 10 - 273.15;
            if (celsius is > 5 and < 125 && (cpuTemp is null || celsius > cpuTemp)) cpuTemp = celsius;
        }

        var memory = new MemoryStatusEx { Length = (uint)sizeof(MemoryStatusEx) };
        double ramTotal = 0, ramUsed = 0;
        if (GlobalMemoryStatusEx(ref memory))
        {
            ramTotal = memory.TotalPhys / 1073741824d;
            ramUsed = (memory.TotalPhys - memory.AvailPhys) / 1073741824d;
        }

        var disks = ReadDisks(now);
        var power = System.Windows.Forms.SystemInformation.PowerStatus;
        bool? onBattery = power.BatteryChargeStatus.HasFlag(System.Windows.Forms.BatteryChargeStatus.NoSystemBattery) ? null
            : power.PowerLineStatus == System.Windows.Forms.PowerLineStatus.Offline;
        int? battery = onBattery is null || power.BatteryLifePercent > 1 ? null : (int)Math.Round(power.BatteryLifePercent * 100);

        // Processes and per-process GPU: every other reading (4 s while shown, 10 s in the background).
        _tick++;
        var wasShown = _wasForeground;
        var deep = _tick % 2 == 0 || Current is null || _foreground != _wasForeground;
        _wasForeground = _foreground;
        // Per-process GPU counters are a thousand instances: in the background they are read only when there is no
        // NVIDIA library to give the total, or when the card is busy enough for its owner to matter.
        // Shown, with the NVIDIA library giving the totals, they only feed the "who is using the card" list: every
        // fourth reading (8 s) is enough for it, and it is the most expensive read of all.
        var gpuDue = _foreground && _nvmlOk && Current is not null && Current.GpuPercent < 80 ? _tick % 4 == 0 || _foreground != wasShown : deep;
        if (gpuDue && (_foreground || !_nvmlOk || Current is null || Current.GpuPercent >= 80)) ReadGpuCounters();
        // On battery the NVIDIA card may be asleep: asking the driver wakes it, so ask less often.
        var nvidia = ReadNvidia(onBattery == true && !_foreground ? TimeSpan.FromSeconds(30) : TimeSpan.Zero, now);
        var hasGpu = nvidia is not null || _gpuCounterPercent is not null;
        var gpuPercent = nvidia?.Percent ?? _gpuCounterPercent;
        var vramUsed = nvidia?.VramUsedMb ?? _gpuCounterVramMb;

        HeavyTask? finished = null;
        if (deep)
        {
            var procs = ReadProcesses(now);
            if (procs is not null)
            {
                if (_foreground || Current is null) BuildTops(procs); // the lists are only shown in open windows
                _lastProcesses = procs.Where(p => p.Pid > 4)
                    .Select(p => new PcProcSnapshot(p.Pid, p.ParentPid, p.Name, p.CpuPercent, p.MemoryMb, _gpuByPid.GetValueOrDefault(p.Pid)))
                    .OrderByDescending(p => p.CpuPercent * 10 + p.MemoryMb / 100)
                    .ToList();
                _task = _renders.Update(procs, nvidia?.Encoders ?? 0, gpuPercent, _gpuByPid, now, out finished);
            }
        }
        var task = _task;
        var (script, ended) = RenderStatus.Scan(now);
        if (script is not null) task = RenderStatus.Apply(script, task, now);
        foreach (var e in ended)
        {
            _scriptEndedAt = now;
            if (_settings.NotifyRenderDone)
                Notice?.Invoke(e.State == "failed" ? "Renderização falhou" : "Renderização concluída",
                    $"{e.Title ?? e.Tool ?? "Tarefa"} · {PcText.Span(e.UpdatedAt - e.StartedAt)}", e.State == "failed");
        }
        // The script already announced this job: the process ending right after is the same event.
        if (finished is not null && _settings.NotifyRenderDone && now - _scriptEndedAt > TimeSpan.FromMinutes(2))
            Notice?.Invoke(finished.Kind == TaskKind.Export ? "Exportação concluída" : "Renderização concluída",
                $"{finished.Process}{(finished.Origin is { } o ? " (via " + o + ")" : "")} · durou {finished.Elapsed(now)}", false);

        var ramPercent = ramTotal <= 0 ? 0 : ramUsed / ramTotal * 100;
        var vramPercent = vramUsed is { } vu && nvidia?.VramTotalMb is { } vt && vt > 0 ? vu / vt * 100 : (double?)null;
        var limits = new PcLimits(_settings.PcGpuTempLimit, _settings.PcCpuTempLimit, _settings.PcRamLimit, _settings.PcDiskFreeGb);
        var active = _alerts.Update(limits, cpuTemp, nvidia?.TempC, ramPercent, vramPercent, disks, now, out var toNotify,
            rendering: task is { Kind: TaskKind.Render or TaskKind.Export });
        if (_settings.NotifyPcAlerts)
            foreach (var alert in toNotify) Notice?.Invoke(alert.Title, alert.Text, true);

        Current = new PcSnapshot(now, cpu, mhz, cpuTemp, hasGpu, nvidia?.Name, gpuPercent, nvidia?.TempC, vramUsed, nvidia?.VramTotalMb,
            nvidia?.Watts, nvidia?.Encoders ?? 0, ramUsed, ramTotal, disks, onBattery, battery, _topCpu, _topMemory, _topGpu, task, active,
            PcSnapshot.Judge(cpu, gpuPercent, ramPercent, task, active));
        lock (_history)
        {
            _history.Add(new PcSample(now, cpu, gpuPercent, ramPercent, cpuTemp, nvidia?.TempC, disks.Sum(d => d.IoBps)));
            var cut = now - HistorySpan;
            var drop = _history.FindIndex(s => s.At >= cut);
            if (drop > 0) _history.RemoveRange(0, drop);
        }
    }

    private List<DiskReading> ReadDisks(DateTimeOffset now)
    {
        if (now - _spaceAt > TimeSpan.FromSeconds(30) || _space.Count == 0)
        {
            _spaceAt = now;
            var space = new List<(string, double, double)>();
            try
            {
                foreach (var drive in DriveInfo.GetDrives())
                    if (drive.DriveType == DriveType.Fixed && drive.IsReady)
                        space.Add((drive.Name[..1].ToUpperInvariant(), drive.TotalSize / 1073741824d, drive.AvailableFreeSpace / 1073741824d));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            _space = space;
        }
        // Configured order first (the working drive leads), then nothing else: the card has room for two.
        var wanted = (_settings.PcDisks ?? "E,C").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(l => l[..1].ToUpperInvariant()).Distinct().ToList();
        var chosen = wanted.Select(l => _space.FirstOrDefault(s => s.Letter == l)).Where(s => s.Letter is not null).ToList();
        if (chosen.Count == 0) chosen = _space.Take(2).ToList();
        var result = new List<DiskReading>();
        foreach (var (letter, total, free) in chosen)
        {
            double? read = null, write = null, activePercent = null;
            if (_diskCounters.TryGetValue(letter, out var c))
            {
                read = Value(c.Read, uncapped: true);
                write = Value(c.Write, uncapped: true);
                activePercent = Value(c.Idle) is { } idle ? Math.Clamp(100 - idle, 0, 100) : null;
            }
            result.Add(new DiskReading(letter, total, free, read, write, activePercent));
        }
        return result;
    }

    private void BuildTops(List<ProcInfo> procs)
    {
        var groups = procs.Where(p => p.Pid != 0 && p.Name.Length > 0 && p.Name != "Idle")
            .GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .Select(g => new ProcUse(g.Key, g.Count(), g.Sum(p => p.CpuPercent), g.Sum(p => p.MemoryMb),
                Math.Min(100, g.Sum(p => _gpuByPid.GetValueOrDefault(p.Pid))))).ToList();
        _topCpu = groups.Where(g => g.CpuPercent >= 0.5).OrderByDescending(g => g.CpuPercent).Take(6).ToList();
        _topMemory = groups.OrderByDescending(g => g.MemoryMb).Take(6).ToList();
        _topGpu = groups.Where(g => g.GpuPercent >= 1).OrderByDescending(g => g.GpuPercent).Take(4).ToList();
    }

    // ------------------------------------------------------------------ PDH (performance counters)

    private void EnsurePdh()
    {
        if (_pdhReady || _pdhFailed) return;
        try
        {
            if (PdhOpenQueryW(null, IntPtr.Zero, out _query) != 0) { _pdhFailed = true; return; }
            _cpuUtility = Add(_query, @"\Processor Information(_Total)\% Processor Utility");
            _cpuTime = Add(_query, @"\Processor Information(_Total)\% Processor Time");
            _cpuPerformance = Add(_query, @"\Processor Information(_Total)\% Processor Performance");
            _cpuFrequency = Add(_query, @"\Processor Information(_Total)\Processor Frequency");
            _thermal = Add(_query, @"\Thermal Zone Information(*)\High Precision Temperature");
            foreach (var drive in DriveInfo.GetDrives())
            {
                if (drive.DriveType != DriveType.Fixed) continue;
                var letter = drive.Name[..1].ToUpperInvariant();
                _diskCounters[letter] = (Add(_query, $@"\LogicalDisk({letter}:)\Disk Read Bytes/sec"),
                    Add(_query, $@"\LogicalDisk({letter}:)\Disk Write Bytes/sec"), Add(_query, $@"\LogicalDisk({letter}:)\% Idle Time"));
            }
            PdhCollectQueryData(_query);
            if (PdhOpenQueryW(null, IntPtr.Zero, out _gpuQuery) == 0)
            {
                _gpuEngine = Add(_gpuQuery, @"\GPU Engine(*)\Utilization Percentage");
                _gpuAdapterMemory = Add(_gpuQuery, @"\GPU Adapter Memory(*)\Dedicated Usage");
                PdhCollectQueryData(_gpuQuery);
            }
            _pdhReady = true;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { _pdhFailed = true; }
    }

    private static IntPtr Add(IntPtr query, string path) =>
        PdhAddEnglishCounterW(query, path, IntPtr.Zero, out var counter) == 0 ? counter : IntPtr.Zero;

    private const uint FmtDouble = 0x200, FmtNoCap100 = 0x8000, MoreData = 0x800007D2;

    private double? Value(IntPtr counter, bool uncapped = false)
    {
        if (!_pdhReady || counter == IntPtr.Zero) return null;
        return PdhGetFormattedCounterValue(counter, FmtDouble | (uncapped ? FmtNoCap100 : 0), out _, out var value) == 0 && value.Status <= 1
            && !double.IsNaN(value.Double) ? value.Double : null;
    }

    private IntPtr _arrayBuffer;
    private uint _arraySize;

    private List<(string Name, double Value)> Values(IntPtr counter)
    {
        var result = new List<(string, double)>();
        var (items, count) = RawValues(counter);
        for (var i = 0; i < count; i++)
            if (items[i].Value.Status <= 1 && !double.IsNaN(items[i].Value.Double))
                result.Add((Marshal.PtrToStringUni(items[i].Name) ?? "", items[i].Value.Double));
        return result;
    }

    /// <summary>The counter's instances in the shared buffer: valid until the next call.</summary>
    private (IntPtr Items, int Count) RawValuesPointer(IntPtr counter)
    {
        if (!_pdhReady || counter == IntPtr.Zero) return (IntPtr.Zero, 0);
        var size = _arraySize;
        var status = PdhGetFormattedCounterArrayW(counter, FmtDouble | FmtNoCap100, ref size, out var count, _arrayBuffer);
        if ((uint)status == MoreData)
        {
            if (_arrayBuffer != IntPtr.Zero) Marshal.FreeHGlobal(_arrayBuffer);
            _arraySize = size + 16384;
            _arrayBuffer = Marshal.AllocHGlobal((int)_arraySize);
            size = _arraySize;
            status = PdhGetFormattedCounterArrayW(counter, FmtDouble | FmtNoCap100, ref size, out count, _arrayBuffer);
        }
        return status != 0 ? (IntPtr.Zero, 0) : (_arrayBuffer, (int)count);
    }

    private (nint Address, int Count) _raw;

    private (PdhItemPointer Items, int Count) RawValues(IntPtr counter)
    {
        _raw = RawValuesPointer(counter);
        return (new PdhItemPointer((PdhItem*)_raw.Address), _raw.Count);
    }

    /// <summary>Indexable view over the native array (pointers cannot travel in tuples).</summary>
    private readonly struct PdhItemPointer(PdhItem* first)
    {
        private readonly PdhItem* _first = first;
        public ref PdhItem this[int index] => ref _first[index];
    }

    /// <summary>GPU use per process and (without an NVIDIA card) for the adapter, the way Task Manager adds it up.</summary>
    private void ReadGpuCounters()
    {
        if (!_pdhReady || _gpuQuery == IntPtr.Zero) return;
        PdhCollectQueryData(_gpuQuery);
        var byPid = new Dictionary<int, double>();
        var byEngine = new Dictionary<string, double>();
        // About a thousand instances, nearly all at zero: read them in place, with no string per instance.
        var (items, count) = RawValues(_gpuEngine);
        for (var i = 0; i < count; i++)
        {
            var value = items[i].Value.Double;
            if (items[i].Value.Status > 1 || !(value > 0)) continue;
            // "pid_1_luid_0x00000000_0x00000001_phys_0_eng_0_engtype_3D"
            var name = MemoryMarshal.CreateReadOnlySpanFromNullTerminated((char*)items[i].Name);
            if (!name.StartsWith("pid_", StringComparison.Ordinal)) continue;
            // A notebook also has the integrated GPU (the desktop itself runs there): next to the NVIDIA numbers, only
            // the NVIDIA card's processes belong.
            if (_nvmlOk && _nvidiaLuid is not null && !name.Contains(_nvidiaLuid, StringComparison.OrdinalIgnoreCase)) continue;
            var end = name[4..].IndexOf('_');
            if (end < 0 || !int.TryParse(name.Slice(4, end), out var pid)) continue;
            byPid[pid] = byPid.GetValueOrDefault(pid) + value;
            if (_nvmlOk) continue; // the adapter total comes from the NVIDIA library
            var engine = name[(end + 5)..].ToString();
            byEngine[engine] = byEngine.GetValueOrDefault(engine) + value;
        }
        _gpuByPid = byPid;
        var adapters = Values(_gpuAdapterMemory);
        _gpuCounterPercent = adapters.Count == 0 ? null : Math.Clamp(byEngine.Count == 0 ? 0 : byEngine.Values.Max(), 0, 100);
        _gpuCounterVramMb = adapters.Count == 0 ? null : adapters.Max(a => a.Value) / 1048576d;
    }

    private readonly string? _nvidiaLuid = FindAdapterLuid(0x10DE);

    /// <summary>The adapter's id as it appears in the counter names ("luid_0x00000000_0x00000001"), from the DirectX registry list.</summary>
    private static string? FindAdapterLuid(int vendor)
    {
        try
        {
            using var root = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\DirectX");
            if (root is null) return null;
            foreach (var name in root.GetSubKeyNames())
            {
                using var key = root.OpenSubKey(name);
                if (key?.GetValue("VendorId") is not int id || id != vendor || key.GetValue("AdapterLuid") is not long luid) continue;
                return $"luid_0x{(uint)(luid >> 32):x8}_0x{(uint)luid:x8}";
            }
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
        return null;
    }

    private double? SystemTimesCpu()
    {
        if (!GetSystemTimes(out var idle, out var kernel, out var user)) return null;
        var total = kernel + user;
        var (dIdle, dTotal) = (idle - _idlePrev, total - _totalPrev);
        var first = _totalPrev == 0;
        (_idlePrev, _totalPrev) = (idle, total);
        return first || dTotal <= 0 ? null : (1 - dIdle / (double)dTotal) * 100;
    }

    // ------------------------------------------------------------------ NVIDIA (nvml.dll, shipped with the driver)

    private sealed record Nvidia(string? Name, double Percent, double? TempC, double? VramUsedMb, double? VramTotalMb, double? Watts, int Encoders);

    private bool _nvmlTried, _nvmlOk;
    private IntPtr _nvmlDevice;
    private string? _nvmlName;
    private Nvidia? _nvidiaLast;
    private DateTimeOffset _nvidiaAt;

    private Nvidia? ReadNvidia(TimeSpan minInterval, DateTimeOffset now)
    {
        if (!_nvmlTried)
        {
            _nvmlTried = true;
            try
            {
                // The driver installs it in System32 (notebooks) or under Program Files (older desktop drivers).
                if (!NativeLibrary.TryLoad("nvml.dll", typeof(PcMonitor).Assembly, DllImportSearchPath.System32, out _))
                    NativeLibrary.TryLoad(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"NVIDIA Corporation\NVSMI\nvml.dll"), out _);
                if (nvmlInit_v2() == 0 && nvmlDeviceGetHandleByIndex_v2(0, out _nvmlDevice) == 0)
                {
                    _nvmlOk = true;
                    var buffer = new byte[96];
                    if (nvmlDeviceGetName(_nvmlDevice, buffer, (uint)buffer.Length) == 0)
                        _nvmlName = Encoding.ASCII.GetString(buffer).TrimEnd('\0').Replace("NVIDIA ", "").Replace("GeForce ", "").Replace(" Laptop GPU", "").Trim();
                }
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException) { _nvmlOk = false; }
        }
        if (!_nvmlOk) return null;
        if (_nvidiaLast is not null && now - _nvidiaAt < minInterval) return _nvidiaLast;
        try
        {
            if (nvmlDeviceGetUtilizationRates(_nvmlDevice, out var use) != 0) return _nvidiaLast = null;
            double? temp = nvmlDeviceGetTemperature(_nvmlDevice, 0, out var t) == 0 ? t : null;
            double? used = null, total = null;
            if (nvmlDeviceGetMemoryInfo(_nvmlDevice, out var mem) == 0) { used = mem.Used / 1048576d; total = mem.Total / 1048576d; }
            double? watts = nvmlDeviceGetPowerUsage(_nvmlDevice, out var mw) == 0 ? mw / 1000d : null;
            var encoders = nvmlDeviceGetEncoderStats(_nvmlDevice, out var sessions, out _, out _) == 0 ? (int)sessions : 0;
            _nvidiaAt = now;
            return _nvidiaLast = new Nvidia(_nvmlName, use.Gpu, temp, used, total, watts, encoders);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { _nvmlOk = false; return null; }
    }

    // ------------------------------------------------------------------ processes (one system call)

    private IntPtr _procBuffer;
    private int _procSize = 1 << 20;
    private Dictionary<int, (long Cpu, long Create)> _procPrev = [];
    private DateTimeOffset _procAt;
    private readonly Dictionary<(int Pid, long Create), string?> _commandLines = [];
    private readonly Dictionary<int, (long Create, string Name)> _names = [];

    private List<ProcInfo>? ReadProcesses(DateTimeOffset now)
    {
        if (_procBuffer == IntPtr.Zero) _procBuffer = Marshal.AllocHGlobal(_procSize);
        int status;
        for (var attempt = 0; ; attempt++)
        {
            status = NtQuerySystemInformation(5, _procBuffer, _procSize, out var needed);
            if ((uint)status != 0xC0000004 || attempt >= 3) break; // STATUS_INFO_LENGTH_MISMATCH
            Marshal.FreeHGlobal(_procBuffer);
            _procSize = Math.Max(_procSize * 2, needed + 65536);
            _procBuffer = Marshal.AllocHGlobal(_procSize);
        }
        if (status != 0) return null;

        var elapsed = (now - _procAt).TotalSeconds;
        var firstPass = _procPrev.Count == 0 || elapsed <= 0.2 || elapsed > 60;
        var next = new Dictionary<int, (long, long)>();
        var list = new List<ProcInfo>(512);
        var alive = new HashSet<(int, long)>();
        var p = (byte*)_procBuffer;
        while (true)
        {
            // SYSTEM_PROCESS_INFORMATION, 64-bit layout.
            var nextOffset = *(uint*)p;
            var privateBytes = *(long*)(p + 0x08);
            var create = *(long*)(p + 0x20);
            var cpuTime = *(long*)(p + 0x28) + *(long*)(p + 0x30);
            var nameLength = *(ushort*)(p + 0x38);
            var namePointer = *(char**)(p + 0x40);
            var pid = (int)*(long*)(p + 0x50);
            var parent = (int)*(long*)(p + 0x58);
            // Names are kept per process: the same few hundred strings would otherwise be created on every reading.
            if (!_names.TryGetValue(pid, out var known) || known.Create != create)
            {
                var text = pid == 0 ? "Idle" : namePointer is null || nameLength == 0 ? "" : new string(namePointer, 0, nameLength / 2);
                if (text.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) text = text[..^4];
                _names[pid] = known = (create, string.Intern(text));
            }
            var name = known.Name;
            next[pid] = (cpuTime, create);
            var cpu = 0d;
            if (!firstPass && _procPrev.TryGetValue(pid, out var before) && before.Create == create)
                cpu = Math.Clamp((cpuTime - before.Cpu) / 1e7 / elapsed / _cores * 100, 0, 100);
            string? commandLine = null;
            if (RenderWatch.NeedsCommandLine(name))
            {
                var key = (pid, create);
                alive.Add(key);
                if (!_commandLines.TryGetValue(key, out commandLine)) _commandLines[key] = commandLine = CommandLine(pid);
            }
            list.Add(new ProcInfo(pid, parent, name, cpu, privateBytes / 1048576d, create, commandLine));
            if (nextOffset == 0) break;
            p += nextOffset;
        }
        if (_commandLines.Count > alive.Count)
            foreach (var gone in _commandLines.Keys.Where(k => !alive.Contains(k)).ToList()) _commandLines.Remove(gone);
        if (_names.Count > next.Count + 64)
            foreach (var gone in _names.Keys.Where(k => !next.ContainsKey(k)).ToList()) _names.Remove(gone);
        _procPrev = next;
        _procAt = now;
        return list;
    }

    /// <summary>Command line of another process of the same user (no admin); null when Windows refuses.</summary>
    internal static string? CommandLine(int pid)
    {
        var handle = OpenProcess(0x1000, false, pid); // PROCESS_QUERY_LIMITED_INFORMATION
        if (handle == IntPtr.Zero) return null;
        try
        {
            const int size = 16384;
            var buffer = stackalloc byte[size];
            if (NtQueryInformationProcess(handle, 60, buffer, size, out _) != 0) return null; // ProcessCommandLineInformation
            var length = *(ushort*)buffer;
            var text = *(char**)(buffer + 8);
            return text is null || length == 0 ? null : new string(text, 0, Math.Min(length / 2, 4000));
        }
        finally { CloseHandle(handle); }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Changed = null;
        Notice = null;
        try { _timer.Dispose(); } catch (ObjectDisposedException) { }
        _ = Task.Run(() =>
        {
            lock (_gate)
            {
                if (_query != IntPtr.Zero) { PdhCloseQuery(_query); _query = IntPtr.Zero; }
                if (_gpuQuery != IntPtr.Zero) { PdhCloseQuery(_gpuQuery); _gpuQuery = IntPtr.Zero; }
                if (_arrayBuffer != IntPtr.Zero) { Marshal.FreeHGlobal(_arrayBuffer); _arrayBuffer = IntPtr.Zero; }
                if (_procBuffer != IntPtr.Zero) { Marshal.FreeHGlobal(_procBuffer); _procBuffer = IntPtr.Zero; }
                if (_nvmlOk) { _nvmlOk = false; try { nvmlShutdown(); } catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { } }
            }
        });
    }

    // ------------------------------------------------------------------ native

    [StructLayout(LayoutKind.Explicit, Size = 16)]
    private struct PdhValue { [FieldOffset(0)] public uint Status; [FieldOffset(8)] public double Double; }

    [StructLayout(LayoutKind.Sequential)]
    private struct PdhItem { public IntPtr Name; public PdhValue Value; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        public uint Length, MemoryLoad;
        public ulong TotalPhys, AvailPhys, TotalPageFile, AvailPageFile, TotalVirtual, AvailVirtual, AvailExtendedVirtual;
    }

    [StructLayout(LayoutKind.Sequential)] private struct NvmlUtilization { public uint Gpu, Memory; }
    [StructLayout(LayoutKind.Sequential)] private struct NvmlMemory { public ulong Total, Free, Used; }

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern int PdhOpenQueryW(string? source, IntPtr userData, out IntPtr query);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern int PdhAddEnglishCounterW(IntPtr query, string path, IntPtr userData, out IntPtr counter);
    [DllImport("pdh.dll")] private static extern int PdhCollectQueryData(IntPtr query);
    [DllImport("pdh.dll")] private static extern int PdhGetFormattedCounterValue(IntPtr counter, uint format, out uint type, out PdhValue value);
    [DllImport("pdh.dll")] private static extern int PdhGetFormattedCounterArrayW(IntPtr counter, uint format, ref uint bufferSize, out uint itemCount, IntPtr buffer);
    [DllImport("pdh.dll")] private static extern int PdhCloseQuery(IntPtr query);

    [DllImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx status);
    [DllImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetSystemTimes(out long idle, out long kernel, out long user);
    [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, int pid);
    [DllImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool CloseHandle(IntPtr handle);
    [DllImport("ntdll.dll")] private static extern int NtQuerySystemInformation(int kind, IntPtr buffer, int length, out int needed);
    [DllImport("ntdll.dll")] private static extern int NtQueryInformationProcess(IntPtr process, int kind, byte* buffer, int length, out int needed);

    [DllImport("nvml.dll")] private static extern int nvmlInit_v2();
    [DllImport("nvml.dll")] private static extern int nvmlShutdown();
    [DllImport("nvml.dll")] private static extern int nvmlDeviceGetHandleByIndex_v2(uint index, out IntPtr device);
    [DllImport("nvml.dll")] private static extern int nvmlDeviceGetName(IntPtr device, byte[] name, uint length);
    [DllImport("nvml.dll")] private static extern int nvmlDeviceGetUtilizationRates(IntPtr device, out NvmlUtilization utilization);
    [DllImport("nvml.dll")] private static extern int nvmlDeviceGetTemperature(IntPtr device, int sensor, out uint celsius);
    [DllImport("nvml.dll")] private static extern int nvmlDeviceGetMemoryInfo(IntPtr device, out NvmlMemory memory);
    [DllImport("nvml.dll")] private static extern int nvmlDeviceGetPowerUsage(IntPtr device, out uint milliwatts);
    [DllImport("nvml.dll")] private static extern int nvmlDeviceGetEncoderStats(IntPtr device, out uint sessions, out uint averageFps, out uint averageLatency);
}
