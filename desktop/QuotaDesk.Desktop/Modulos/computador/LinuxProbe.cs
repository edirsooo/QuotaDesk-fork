using System.Globalization;
using System.Text.RegularExpressions;
using AIUsageMonitor;

namespace QuotaDesk.Desktop.Modulos.Computador;

/// <summary>
/// Reads CPU, memory, disks, temperature and GPU on Linux directly from /proc, /sys and DriveInfo (statvfs),
/// avoiding process creation on every tick. Only nvidia-smi (when installed) uses an external process, throttled
/// to a long interval with a strict timeout.
/// </summary>
internal sealed class LinuxProbe
{
    private const double BytesPerGb = 1024.0 * 1024.0 * 1024.0;
    private const double KbPerGb = 1024.0 * 1024.0;

    private static readonly HashSet<string> LocalFileSystems = new(StringComparer.OrdinalIgnoreCase)
    {
        "ext4", "ext3", "ext2", "xfs", "btrfs", "zfs", "f2fs", "reiserfs", "jfs",
        "vfat", "exfat", "ntfs", "ntfs3", "fuseblk", "overlay", "apfs"
    };

    private const double MaxVramMb = 4 * 1024 * 1024;

    private static readonly string[] PreferredHwmonNames = ["coretemp", "k10temp", "zenpower", "cpu_thermal", "soc_thermal", "acpitz"];
    private static readonly string[] PreferredThermalTypes = ["x86_pkg_temp", "TCPU", "cpu-thermal", "cpu_thermal", "soc_thermal", "soc-thermal", "acpitz"];
    private static readonly Regex NumberedCpuZone = new(@"\A(?:cpu[0-9]*(?:[-_][0-9]+)*|(?:big|little)?core[0-9]*)[-_]thermal\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly TimeSpan NvidiaInterval = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan NvidiaRetry = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan NvidiaBackoff = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan TemperatureSearch = TimeSpan.FromMinutes(5);

    private readonly string _root;
    private readonly Func<string?>? _nvidiaSmi;
    private readonly Func<string, (double TotalGb, double FreeGb)?> _space;
    private readonly int _spaceTimeoutMs;
    private const int MaxSpaceReads = 4;
    private static readonly object SpaceGate = new();
    private static readonly Dictionary<(string Root, string Mount), Task<(double TotalGb, double FreeGb)?>> _spaceUnderWay = new();

    private LinuxCpuTicks? _prevCpu;
    private string? _cpuTempPath;
    private DateTimeOffset? _cpuTempSearchedAt;
    private string? _drmBusyPath;
    private string? _drmTempPath;
    private bool _drmSearched;
    private string? _nvidiaSmiPath;
    private bool _nvidiaChecked;
    private DateTimeOffset _lastNvidiaAt;
    private TimeSpan _nvidiaWait;
    private int _nvidiaFailures;
    private GpuReading? _lastNvidia;
    private DateTimeOffset _lastMountsAt;
    private IReadOnlyList<(string Label, string MountPoint)> _cachedMounts = [];
    private IReadOnlyList<DiskReading> _lastDisks = [];
    private DateTimeOffset _lastDisksAt;

    /// <param name="root">Checks only: a folder that stands for "/".</param>
    /// <param name="nvidiaSmi">Checks only: stands for running nvidia-smi.</param>
    /// <param name="space">Checks only: stands for statvfs.</param>
    public LinuxProbe(string root = "", Func<string?>? nvidiaSmi = null,
        Func<string, (double TotalGb, double FreeGb)?>? space = null, int spaceTimeoutMs = 1000)
    {
        _root = root;
        _nvidiaSmi = nvidiaSmi;
        _space = space ?? Space;
        _spaceTimeoutMs = spaceTimeoutMs;
    }

    /// <summary>Takes one reading on Linux. Returns null metrics whenever a source is unavailable.</summary>
    public RawReading Sample(DateTimeOffset now, bool allowFirstDeltaWait = false)
    {
        var cpu = ReadCpuPercent(allowFirstDeltaWait);
        var mem = ReadMemory();
        var disks = ReadDisks(now);
        var cpuTemp = ReadCpuTemp(now);
        var gpu = ReadGpu(now);
        return new RawReading(cpu, null, cpuTemp, gpu, mem?.UsedGb, mem?.TotalGb, disks);
    }

    // ------------------------------------------------------------------ live readers

    private double? ReadCpuPercent(bool allowFirstDeltaWait)
    {
        var first = ReadProcStat();
        if (first is null) return null;

        if (_prevCpu is null)
        {
            _prevCpu = first;
            if (!allowFirstDeltaWait) return null;
            Thread.Sleep(200);
            var second = ReadProcStat();
            if (second is null) return null;
            var initial = ComputeCpuPercent(first.Value, second.Value);
            _prevCpu = second;
            return initial;
        }

        var pct = ComputeCpuPercent(_prevCpu.Value, first.Value);
        _prevCpu = first;
        return pct;
    }

    private LinuxCpuTicks? ReadProcStat()
    {
        try
        {
            using var reader = new StreamReader(_root + "/proc/stat");
            var line = reader.ReadLine();
            return line is null ? null : ParseProcStat(line);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private (double UsedGb, double TotalGb)? ReadMemory()
    {
        try
        {
            return ParseProcMemInfo(File.ReadAllText(_root + "/proc/meminfo"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    internal IReadOnlyList<DiskReading> ReadDisks(DateTimeOffset now)
    {
        // Disk capacity changes slowly; refresh space every 15 s and mount list every 60 s.
        if (_lastDisks.Count > 0 && Within(now, _lastDisksAt, TimeSpan.FromSeconds(15)))
            return _lastDisks;

        if (_cachedMounts.Count == 0 || now - _lastMountsAt > TimeSpan.FromSeconds(60))
        {
            _cachedMounts = DiscoverMountPoints();
            _lastMountsAt = now;
        }

        _lastDisks = [];
        if (SpaceInTime("/") is not { } root) return [];

        var result = new List<DiskReading>(2) { new("/", root.TotalGb, root.FreeGb, null, null, null) };
        foreach (var (label, mount) in _cachedMounts.Skip(1))
        {
            if (SpaceInTime(mount) is { } space)
                result.Add(new DiskReading(label, space.TotalGb, space.FreeGb, null, null, null));
        }

        // A missed disk can reappear on the next sample.
        if (result.Count == _cachedMounts.Count)
        {
            _lastDisks = result;
            _lastDisksAt = now;
        }
        return result;
    }

    private static (double TotalGb, double FreeGb)? Space(string mount)
    {
        try
        {
            var drive = new DriveInfo(mount);
            if (!drive.IsReady || drive.TotalSize <= 0) return null;
            var totalGb = drive.TotalSize / BytesPerGb;
            return (totalGb, Math.Clamp(drive.AvailableFreeSpace / BytesPerGb, 0, totalGb));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    /// <summary>
    /// statvfs of a disk that stopped answering (FUSE) never comes back and cannot be called off: it is asked on another
    /// thread, waited for a moment, and not asked again while that one is still hanging. The other readings go on.
    /// </summary>
    private (double TotalGb, double FreeGb)? SpaceInTime(string mount)
    {
        Task<(double TotalGb, double FreeGb)?> task;
        lock (SpaceGate)
        {
            foreach (var key in _spaceUnderWay.Keys.Where(key => _spaceUnderWay[key].IsCompleted).ToArray())
            {
                // Observe faults even when the reader timed out.
                _ = _spaceUnderWay[key].Exception;
                _spaceUnderWay.Remove(key);
            }

            var target = (_root, mount);
            // Leave a slot for root when old secondary mounts stop responding.
            if (_spaceUnderWay.ContainsKey(target) || _spaceUnderWay.Count >= MaxSpaceReads ||
                (mount != "/" && _spaceUnderWay.Keys.Count(key => key.Mount != "/") >= MaxSpaceReads - 1))
                return null;

            task = Task.Run(() => _space(mount));
            _spaceUnderWay.Add(target, task);
        }

        try { return task.Wait(_spaceTimeoutMs) ? task.Result : null; }
        catch (AggregateException) { return null; }
    }

    private IReadOnlyList<(string Label, string MountPoint)> DiscoverMountPoints()
    {
        try
        {
            var mounts = ParseProcMounts(File.ReadAllText(_root + "/proc/mounts"));
            return SelectPrimaryMounts(mounts);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [("/", "/")];
        }
    }

    internal double? ReadCpuTemp(DateTimeOffset now)
    {
        // Not found (a driver still loading, a sensor that failed just then): looked for again, now and then.
        if (_cpuTempPath is null && (_cpuTempSearchedAt is not { } at || !Within(now, at, TemperatureSearch)))
        {
            _cpuTempPath = FindCpuTempPath();
            _cpuTempSearchedAt = now;
        }
        if (_cpuTempPath is null) return null;
        try
        {
            return ParseTemperatureMilliC(File.ReadAllText(_cpuTempPath));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private string? FindCpuTempPath() =>
        BestSensor(_root + "/sys/class/hwmon", "hwmon*", "name", "temp1_input",
            name => Array.FindIndex(PreferredHwmonNames, n => n.Equals(name, StringComparison.OrdinalIgnoreCase)))
        ?? BestSensor(_root + "/sys/class/thermal", "thermal_zone*", "type", "temp", ThermalPriority);

    /// <summary>Only a zone that is known to be the CPU's: Wi-Fi, battery or disk zones are never shown as its temperature.</summary>
    internal static int ThermalPriority(string type)
    {
        var at = Array.FindIndex(PreferredThermalTypes, t => t.Equals(type, StringComparison.OrdinalIgnoreCase));
        // ARM boards number them: "cpu0-thermal", "cpu-1-0-thermal", "bigcore0-thermal".
        return at >= 0 ? at : NumberedCpuZone.IsMatch(type) ? PreferredThermalTypes.Length : -1;
    }

    private static string? BestSensor(string root, string pattern, string nameFile, string tempFile, Func<string, int> priority)
    {
        (int Priority, string Path)? best = null;
        try
        {
            if (!Directory.Exists(root)) return null;
            // Sorted: the same machine always ends up with the same sensor.
            foreach (var dir in Directory.EnumerateDirectories(root, pattern).Order(StringComparer.Ordinal))
            {
                // One sensor that fails (a zone of a radio that is off answers ENODATA) does not take the others down.
                try
                {
                    var prio = priority(File.ReadAllText(Path.Combine(dir, nameFile)).Trim());
                    if (prio < 0 || best is { } b && b.Priority <= prio) continue;
                    var path = Path.Combine(dir, tempFile);
                    if (ParseTemperatureMilliC(File.ReadAllText(path)) is not null) best = (prio, path);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return best?.Path;
    }

    internal GpuReading? ReadGpu(DateTimeOffset now)
    {
        // A dedicated NVIDIA that answers comes first: in a laptop with two, the DRM metric is the integrated one's.
        var nvidia = ReadNvidia(now);
        return nvidia is not null && HasMetrics(nvidia) ? nvidia : ReadDrm() ?? nvidia;
    }

    /// <summary>Direct sysfs DRM metric (AMD / Intel): zero subprocesses.</summary>
    private GpuReading? ReadDrm()
    {
        if (!_drmSearched)
        {
            (_drmBusyPath, _drmTempPath) = FindDrmGpuPaths();
            _drmSearched = true;
        }
        if (_drmBusyPath is null) return null;
        try
        {
            var busy = ParseGpuBusyPercent(File.ReadAllText(_drmBusyPath));
            double? temp = null;
            if (_drmTempPath is not null)
            {
                try { temp = ParseTemperatureMilliC(File.ReadAllText(_drmTempPath)); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
            return busy is not null || temp is not null ? new GpuReading("GPU", busy, temp, null, null, null) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>
    /// Optional nvidia-smi: only when present and never waking a suspended card; every 10 s, 30 s after a first failure
    /// and 5 min after the next ones. A failure leaves the card's row with no numbers: an old one is not a reading.
    /// </summary>
    private GpuReading? ReadNvidia(DateTimeOffset now)
    {
        if (!_nvidiaChecked)
        {
            _nvidiaSmiPath = _nvidiaSmi is not null ? "" : FindNvidiaSmi();
            _nvidiaChecked = true;
        }
        if (_nvidiaSmiPath is null) return null;
        if (NvidiaSuspended())
        {
            _nvidiaWait = TimeSpan.Zero;
            return _lastNvidia = Emptied(_lastNvidia);
        }
        if (Within(now, _lastNvidiaAt, _nvidiaWait)) return _lastNvidia;

        var raw = _nvidiaSmi is not null ? _nvidiaSmi() : ExternalCommand.Run(_nvidiaSmiPath,
            ["--query-gpu=name,utilization.gpu,temperature.gpu,memory.used,memory.total,power.draw", "--format=csv,noheader,nounits"],
            timeoutMs: 1500);
        _lastNvidiaAt = now;
        if (raw is not null && ParseNvidiaSmiCsv(raw) is { } parsed && HasMetrics(parsed))
        {
            _nvidiaFailures = 0;
            _nvidiaWait = NvidiaInterval;
            return _lastNvidia = parsed;
        }
        _nvidiaWait = ++_nvidiaFailures == 1 ? NvidiaRetry : NvidiaBackoff;
        return _lastNvidia = Emptied(_lastNvidia);
    }

    private static bool HasMetrics(GpuReading gpu) =>
        gpu.UtilizationPercent is not null || gpu.TempC is not null || gpu.VramUsedMb is not null || gpu.Watts is not null;

    private static GpuReading? Emptied(GpuReading? gpu) => gpu is null ? null
        : gpu with { UtilizationPercent = null, TempC = null, VramUsedMb = null, VramTotalMb = null, Watts = null };

    /// <summary>A clock set back never makes something read "in the future" last.</summary>
    private static bool Within(DateTimeOffset now, DateTimeOffset at, TimeSpan span) => now >= at && now - at < span;

    /// <summary>
    /// True when an NVIDIA display device sleeps (runtime power management): nvidia-smi would wake it. A card without
    /// that management says "unsupported" or has no such file, and is awake.
    /// </summary>
    private bool NvidiaSuspended()
    {
        try
        {
            var root = _root + "/sys/bus/pci/devices";
            if (!Directory.Exists(root)) return false;
            foreach (var device in Directory.EnumerateDirectories(root))
            {
                try
                {
                    // Class 03 is display: the card's audio function (04) and USB port sleep on their own.
                    if (ReadFirstLine(Path.Combine(device, "vendor"))?.Trim() != "0x10de" ||
                        ReadFirstLine(Path.Combine(device, "class"))?.Trim().StartsWith("0x03", StringComparison.Ordinal) != true) continue;
                    if (ReadFirstLine(Path.Combine(device, "power", "runtime_status"))?.Trim() is "suspended" or "suspending") return true;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return false;
    }

    private (string? BusyPath, string? TempPath) FindDrmGpuPaths()
    {
        try
        {
            var drmRoot = _root + "/sys/class/drm";
            if (!Directory.Exists(drmRoot)) return (null, null);
            foreach (var card in Directory.EnumerateDirectories(drmRoot, "card*"))
            {
                var name = Path.GetFileName(card);
                if (name.Contains('-')) continue;   // skip connectors like card0-HDMI-A-1
                var busy = Path.Combine(card, "device", "gpu_busy_percent");
                if (!File.Exists(busy)) continue;
                string? temp = null;
                var hwmonDir = Path.Combine(card, "device", "hwmon");
                if (Directory.Exists(hwmonDir))
                {
                    foreach (var hm in Directory.EnumerateDirectories(hwmonDir, "hwmon*"))
                    {
                        var t = Path.Combine(hm, "temp1_input");
                        if (File.Exists(t)) { temp = t; break; }
                    }
                }
                return (busy, temp);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return (null, null);
    }

    private string? FindNvidiaSmi()
    {
        foreach (var path in new[] { "/usr/bin/nvidia-smi", "/usr/local/bin/nvidia-smi", "/bin/nvidia-smi" })
            if (File.Exists(_root + path)) return _root + path;
        return null;
    }

    /// <summary>Reads hardware family/product from DMI sysfs (never hostname). Safe to return null.</summary>
    public static string? ReadHardwareModel(string root = "")
    {
        try
        {
            var dmi = root + "/sys/devices/virtual/dmi/id";
            if (!Directory.Exists(dmi)) return null;
            var vendor = ReadFirstLine(Path.Combine(dmi, "sys_vendor"));
            foreach (var file in PcMachineName.IsLenovo(vendor) ? ["product_family"] : new[] { "product_family", "product_name" })
            {
                var clean = PcMachineName.CleanHardwareModel(ReadFirstLine(Path.Combine(dmi, file)), vendor);
                if (clean is not null) return clean;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return null;
    }

    private static string? ReadFirstLine(string path)
    {
        if (!File.Exists(path)) return null;
        using var r = new StreamReader(path);
        return r.ReadLine();
    }

    // ------------------------------------------------------------------ pure parsers (tested in SelfTest)

    /// <summary>Parses the aggregate "cpu ..." line from /proc/stat.</summary>
    public static LinuxCpuTicks? ParseProcStat(string content)
    {
        if (string.IsNullOrWhiteSpace(content)) return null;
        using var reader = new StringReader(content);
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            if (!line.StartsWith("cpu ", StringComparison.Ordinal)) continue;
            var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 5) return null;
            if (!ulong.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var user) ||
                !ulong.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var nice) ||
                !ulong.TryParse(parts[3], NumberStyles.None, CultureInfo.InvariantCulture, out var sys) ||
                !ulong.TryParse(parts[4], NumberStyles.None, CultureInfo.InvariantCulture, out var idle))
                return null;
            ulong ParseOpt(int idx) => idx < parts.Length && ulong.TryParse(parts[idx], NumberStyles.None, CultureInfo.InvariantCulture, out var v) ? v : 0;
            return new LinuxCpuTicks(user, nice, sys, idle, ParseOpt(5), ParseOpt(6), ParseOpt(7), ParseOpt(8));
        }
        return null;
    }

    /// <summary>Computes CPU utilization % (0..100) from two /proc/stat snapshots, or null if delta is invalid.</summary>
    public static double? ComputeCpuPercent(LinuxCpuTicks prev, LinuxCpuTicks curr)
    {
        if (curr.Total <= prev.Total) return null;
        var totalDelta = curr.Total - prev.Total;
        var idleDelta = curr.IdleTotal >= prev.IdleTotal ? curr.IdleTotal - prev.IdleTotal : 0UL;
        if (idleDelta > totalDelta) idleDelta = totalDelta;
        var active = totalDelta - idleDelta;
        return Math.Clamp((double)active / totalDelta * 100.0, 0.0, 100.0);
    }

    /// <summary>Parses /proc/meminfo into (UsedGb, TotalGb) using MemTotal and MemAvailable (fallback: MemFree+Buffers+Cached).</summary>
    public static (double UsedGb, double TotalGb)? ParseProcMemInfo(string content)
    {
        if (string.IsNullOrWhiteSpace(content)) return null;
        ulong? totalKb = null, availableKb = null, freeKb = null, buffersKb = null, cachedKb = null, sReclaimableKb = null;
        using var reader = new StringReader(content);
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            var colon = line.IndexOf(':');
            if (colon <= 0) continue;
            var key = line.AsSpan(0, colon);
            var rest = line[(colon + 1)..].Trim();
            var space = rest.IndexOf(' ');
            var numText = space > 0 ? rest[..space] : rest;
            if (!ulong.TryParse(numText, NumberStyles.None, CultureInfo.InvariantCulture, out var kb)) continue;

            if (key.SequenceEqual("MemTotal")) totalKb = kb;
            else if (key.SequenceEqual("MemAvailable")) availableKb = kb;
            else if (key.SequenceEqual("MemFree")) freeKb = kb;
            else if (key.SequenceEqual("Buffers")) buffersKb = kb;
            else if (key.SequenceEqual("Cached")) cachedKb = kb;
            else if (key.SequenceEqual("SReclaimable")) sReclaimableKb = kb;
        }

        if (totalKb is not { } total || total == 0) return null;
        ulong avail;
        if (availableKb is { } a) avail = a;
        else if (freeKb is { } f) avail = f + (buffersKb ?? 0) + (cachedKb ?? 0) + (sReclaimableKb ?? 0);
        else return null;

        if (avail > total) avail = total;
        var usedKb = total - avail;
        return (usedKb / KbPerGb, total / KbPerGb);
    }

    /// <summary>Parses Linux /proc/mounts and keeps only local real block/overlay filesystems (never NFS/SMB/tmpfs).</summary>
    public static IReadOnlyList<(string Device, string MountPoint, string FsType)> ParseProcMounts(string content)
    {
        var list = new List<(string Device, string MountPoint, string FsType)>();
        if (string.IsNullOrWhiteSpace(content)) return list;
        using var reader = new StringReader(content);
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 3) continue;
            var device = parts[0];
            var mount = UnescapeMountPath(parts[1]);
            var fs = parts[2];
            if (!LocalFileSystems.Contains(fs)) continue;
            // A container's layers are overlay too: the only one that is this machine's disk is "/".
            if (fs.Equals("overlay", StringComparison.OrdinalIgnoreCase) && mount != "/") continue;
            if (IgnoredFolders.Any(f => IsUnder(mount, f)) && !IsUnder(mount, "/run/media")) continue;
            list.Add((device, mount, fs));
        }
        return list;
    }

    private static readonly string[] IgnoredFolders =
    [
        "/boot", "/efi", "/snap", "/proc", "/sys", "/dev", "/run", "/etc", "/var/lib/docker", "/var/lib/containerd", "/var/lib/containers"
    ];

    /// <summary>By whole folder: "/dev" is not the start of "/devel".</summary>
    private static bool IsUnder(string path, string folder) =>
        path.StartsWith(folder, StringComparison.Ordinal) && (path.Length == folder.Length || path[folder.Length] == '/');

    /// <summary>Picks up to 2 distinct local mounts: root "/" first, then a second data/home mount on another device.</summary>
    public static IReadOnlyList<(string Label, string MountPoint)> SelectPrimaryMounts(
        IReadOnlyList<(string Device, string MountPoint, string FsType)> mounts)
    {
        var chosen = new List<(string Label, string MountPoint)>(2) { ("/", "/") };
        var seenDevices = new HashSet<string>(StringComparer.Ordinal);
        var root = mounts.FirstOrDefault(m => m.MountPoint == "/");
        if (!string.IsNullOrEmpty(root.MountPoint)) seenDevices.Add(root.Device);

        // Prefer /home, then /data or shortest mount point on a different device.
        var extras = mounts
            .Where(m => m.MountPoint != "/" && !seenDevices.Contains(m.Device))
            .OrderBy(m => m.MountPoint == "/home" ? 0 : IsUnder(m.MountPoint, "/mnt") || IsUnder(m.MountPoint, "/media") || IsUnder(m.MountPoint, "/run/media") ? 2 : 1)
            .ThenBy(m => m.MountPoint.Length);

        foreach (var extra in extras)
        {
            if (chosen.Count >= 2) break;
            if (!seenDevices.Add(extra.Device)) continue;
            chosen.Add((ShortMountLabel(extra.MountPoint), extra.MountPoint));
        }

        return chosen;
    }

    public static string ShortMountLabel(string mountPoint)
    {
        if (string.IsNullOrWhiteSpace(mountPoint) || mountPoint == "/") return "/";
        var trimmed = mountPoint.TrimEnd('/');
        if (trimmed.Length <= 5) return trimmed;
        var leaf = Path.GetFileName(trimmed);
        return string.IsNullOrEmpty(leaf) ? "/" : leaf.Length > 5 ? leaf[..5] : leaf;
    }

    private static string UnescapeMountPath(string path) =>
        path.Replace(@"\040", " ", StringComparison.Ordinal)
            .Replace(@"\011", "\t", StringComparison.Ordinal)
            .Replace(@"\012", "\n", StringComparison.Ordinal)
            .Replace(@"\134", "\\", StringComparison.Ordinal);

    /// <summary>Parses sysfs millidegree Celsius file (e.g. "58000" -> 58.0°C). Returns null if out of realistic bounds.</summary>
    public static double? ParseTemperatureMilliC(string content)
    {
        if (!ExternalCommand.TryParseDouble(content, out var raw)) return null;
        var celsius = raw > 1000 ? raw / 1000.0 : raw;
        return celsius is > 5.0 and < 125.0 ? celsius : null;
    }

    /// <summary>Parses sysfs gpu_busy_percent (0..100).</summary>
    public static double? ParseGpuBusyPercent(string content)
    {
        if (!ExternalCommand.TryParseDouble(content, out var pct)) return null;
        return pct is >= 0 and <= 100 ? pct : null;
    }

    /// <summary>
    /// Parses one CSV line from:
    /// <c>nvidia-smi --query-gpu=name,utilization.gpu,temperature.gpu,memory.used,memory.total,power.draw --format=csv,noheader,nounits</c>
    /// </summary>
    public static GpuReading? ParseNvidiaSmiCsv(string content)
    {
        if (string.IsNullOrWhiteSpace(content)) return null;
        using var reader = new StringReader(content);
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            var cols = line.Split(',');
            if (cols.Length != 6) continue;   // a comma too many would give each number to the next column
            var name = cols[0].Trim();
            if (name.Length == 0 || name.StartsWith("NVIDIA-SMI", StringComparison.OrdinalIgnoreCase)) continue;
            double? util = ExternalCommand.TryParseDouble(cols[1], out var u) && u is >= 0 and <= 100 ? u : null;
            double? temp = ExternalCommand.TryParseDouble(cols[2], out var t) && t is > 5 and < 125 ? t : null;
            double? vramUsed = ExternalCommand.TryParseDouble(cols[3], out var vu) && vu is >= 0 and < MaxVramMb ? vu : null;
            double? vramTotal = ExternalCommand.TryParseDouble(cols[4], out var vt) && vt is > 0 and < MaxVramMb ? vt : null;
            if (vramUsed > vramTotal) vramUsed = null;
            double? watts = ExternalCommand.TryParseDouble(cols[5], out var w) && w is >= 0 and < 5000 ? w : null;
            return new GpuReading(name, util, temp, vramUsed, vramTotal, watts);
        }
        return null;
    }
}
