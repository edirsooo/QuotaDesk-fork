using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using AIUsageMonitor;

namespace QuotaDesk.Desktop.Modulos.Computador;

/// <summary>
/// Reads CPU, memory and disk on macOS primarily via verified Mach/BSD P/Invoke calls against libSystem.B.dylib
/// (host_statistics, host_statistics64, host_page_size, sysctlbyname) and .NET's native DriveInfo (statfs),
/// avoiding spawning subprocesses on every reading. Pure parsers for vm_stat, df -k, sysctl and top are kept as
/// slow-interval fallbacks and unit-tested in SelfTest. GPU/temperature without root privileges remain null ("--").
/// </summary>
internal sealed class MacProbe
{
    private const double BytesPerGb = 1024.0 * 1024.0 * 1024.0;
    private const string LibSystem = "/usr/lib/libSystem.B.dylib";

    // Verified against Apple XNU headers: osfmk/mach/host_info.h & osfmk/mach/machine.h
    internal const int HostCpuLoadInfoFlavor = 3;          // HOST_CPU_LOAD_INFO
    internal const uint HostCpuLoadInfoCount = 4;          // sizeof(host_cpu_load_info_data_t) / sizeof(integer_t)
    internal const int HostVmInfo64Flavor = 4;             // HOST_VM_INFO64
    internal const uint HostVmInfo64Rev1Count = 38;        // 152 / 4 = HOST_VM_INFO64_REV1_COUNT (accepted by all modern XNU)
    private const int KernSuccess = 0;

    /// <summary>XNU struct host_cpu_load_info (osfmk/mach/host_info.h): 4 x natural_t (uint32) = 16 bytes.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct HostCpuLoadInfo
    {
        public uint User;      // CPU_STATE_USER   = 0
        public uint System;    // CPU_STATE_SYSTEM = 1
        public uint Idle;      // CPU_STATE_IDLE   = 2
        public uint Nice;      // CPU_STATE_NICE   = 3
    }

    /// <summary>
    /// XNU struct vm_statistics64 rev1 (osfmk/mach/vm_statistics.h): 152 bytes (38 x integer_t),
    /// identical layout and natural 8-byte alignment on both osx-arm64 and osx-x64 (LP64).
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct VmStatistics64
    {
        public uint FreeCount;
        public uint ActiveCount;
        public uint InactiveCount;
        public uint WireCount;
        public ulong ZeroFillCount;
        public ulong Reactivations;
        public ulong Pageins;
        public ulong Pageouts;
        public ulong Faults;
        public ulong CowFaults;
        public ulong Lookups;
        public ulong Hits;
        public ulong Purges;
        public uint PurgeableCount;
        public uint SpeculativeCount;
        public ulong Decompressions;
        public ulong Compressions;
        public ulong Swapins;
        public ulong Swapouts;
        public uint CompressorPageCount;
        public uint ThrottledCount;
        public uint ExternalPageCount;
        public uint InternalPageCount;
        public ulong TotalUncompressedPagesInCompressor;
    }

    [DllImport(LibSystem)]
    private static extern uint mach_host_self();

    [DllImport(LibSystem)]
    private static extern int host_statistics(uint host, int flavor, ref HostCpuLoadInfo info, ref uint count);

    [DllImport(LibSystem)]
    private static extern int host_statistics64(uint host, int flavor, ref VmStatistics64 info, ref uint count);

    [DllImport(LibSystem)]
    private static extern int host_page_size(uint host, out nuint pageSize);

    [DllImport(LibSystem, CharSet = CharSet.Ansi)]
    private static extern int sysctlbyname(string name, IntPtr oldp, ref nuint oldlenp, IntPtr newp, nuint newlen);

    // Keep one send right for the lifetime of the process, even when a session creates a new probe.
    private static readonly Lazy<uint> HostPort = new(mach_host_self);
    private uint _hostPort;
    private bool _nativeFailed;
    private ulong _totalMemBytes;
    private ulong _pageSize;
    private MacCpuTicks? _prevCpu;
    private IReadOnlyList<DiskReading> _lastDisks = [];
    private DateTimeOffset _lastDisksAt;
    private DateTimeOffset _lastExternalCpuAt;
    private double? _lastExternalCpu;
    private DateTimeOffset _lastExternalMemAt;
    private (double UsedGb, double TotalGb)? _lastExternalMem;

    /// <summary>Takes one reading on macOS without creating subprocesses in the normal P/Invoke path.</summary>
    public RawReading Sample(DateTimeOffset now, bool allowFirstDeltaWait = false)
    {
        EnsureHost();
        var cpu = ReadCpuPercent(now, allowFirstDeltaWait);
        var mem = ReadMemory(now);
        var disks = ReadDisks(now);
        // GPU utilization and thermal sensors are unavailable without root/private frameworks: keep null ("--").
        return new RawReading(cpu, null, null, null, mem?.UsedGb, mem?.TotalGb, disks);
    }

    // ------------------------------------------------------------------ live native readers

    private void EnsureHost()
    {
        if (_hostPort != 0 || _nativeFailed || !OperatingSystem.IsMacOS()) return;
        try
        {
            _hostPort = HostPort.Value;
            if (_hostPort == 0) { _nativeFailed = true; return; }
            if (host_page_size(_hostPort, out var ps) == KernSuccess && ps > 0) _pageSize = ps;
            _totalMemBytes = ReadSysctlUInt64("hw.memsize") ?? 0;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or MarshalDirectiveException)
        {
            _nativeFailed = true;
        }
    }

    private double? ReadCpuPercent(DateTimeOffset now, bool allowFirstDeltaWait)
    {
        if (!_nativeFailed && _hostPort != 0)
        {
            var first = ReadHostCpuTicks();
            if (first is not null)
            {
                if (_prevCpu is null)
                {
                    _prevCpu = first;
                    if (!allowFirstDeltaWait) return null;
                    Thread.Sleep(200);
                    var second = ReadHostCpuTicks();
                    if (second is null) return null;
                    var pct = ComputeCpuPercent(first.Value, second.Value);
                    _prevCpu = second;
                    return pct;
                }
                var deltaPct = ComputeCpuPercent(_prevCpu.Value, first.Value);
                _prevCpu = first;
                return deltaPct;
            }
        }

        // Slow fallback only if Mach native call fails: never runs more often than every 15 s.
        if (now - _lastExternalCpuAt < TimeSpan.FromSeconds(15)) return _lastExternalCpu;
        _lastExternalCpuAt = now;
        var raw = ExternalCommand.Run("/usr/bin/top", ["-l", "1", "-n", "0", "-s", "0"], timeoutMs: 2500);
        _lastExternalCpu = raw is null ? null : ParseTopCpu(raw);
        return _lastExternalCpu;
    }

    private MacCpuTicks? ReadHostCpuTicks()
    {
        try
        {
            var info = new HostCpuLoadInfo();
            var count = HostCpuLoadInfoCount;
            if (host_statistics(_hostPort, HostCpuLoadInfoFlavor, ref info, ref count) != KernSuccess) return null;
            return new MacCpuTicks(info.User, info.System, info.Idle, info.Nice);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or MarshalDirectiveException)
        {
            _nativeFailed = true;
            return null;
        }
    }

    private (double UsedGb, double TotalGb)? ReadMemory(DateTimeOffset now)
    {
        if (!_nativeFailed && _hostPort != 0 && _totalMemBytes > 0 && _pageSize > 0)
        {
            try
            {
                var vm = new VmStatistics64();
                var count = HostVmInfo64Rev1Count;
                if (host_statistics64(_hostPort, HostVmInfo64Flavor, ref vm, ref count) == KernSuccess)
                    return ComputeMemoryFromVmStats(vm, _pageSize, _totalMemBytes);
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or MarshalDirectiveException)
            {
                _nativeFailed = true;
            }
        }

        // Slow fallback only if Mach native call fails.
        if (now - _lastExternalMemAt < TimeSpan.FromSeconds(15)) return _lastExternalMem;
        _lastExternalMemAt = now;
        if (_totalMemBytes == 0)
        {
            var sysctlRaw = ExternalCommand.Run("/usr/sbin/sysctl", ["-n", "hw.memsize"], timeoutMs: 1500);
            _totalMemBytes = sysctlRaw is null ? 0 : ParseSysctlMemSize(sysctlRaw) ?? 0;
        }
        var vmRaw = ExternalCommand.Run("/usr/bin/vm_stat", [], timeoutMs: 1500);
        _lastExternalMem = vmRaw is null ? null : ParseVmStat(vmRaw, _totalMemBytes > 0 ? _totalMemBytes : null);
        return _lastExternalMem;
    }

    private IReadOnlyList<DiskReading> ReadDisks(DateTimeOffset now)
    {
        if (_lastDisks.Count > 0 && now - _lastDisksAt < TimeSpan.FromSeconds(15))
            return _lastDisks;

        // .NET's DriveInfo calls SystemNative_GetSpaceInfoForMountPoint (statfs built against Apple SDK for arm64 & x64): zero subprocesses.
        var list = new List<DiskReading>(1);
        foreach (var mount in new[] { "/System/Volumes/Data", "/" })
        {
            try
            {
                if (!Directory.Exists(mount)) continue;
                var drive = new DriveInfo(mount);
                if (!drive.IsReady || drive.TotalSize <= 0) continue;
                var totalGb = drive.TotalSize / BytesPerGb;
                var freeGb = Math.Clamp(drive.AvailableFreeSpace / BytesPerGb, 0, totalGb);
                list.Add(new DiskReading("/", totalGb, freeGb, null, null, null));
                break;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
        }

        if (list.Count == 0)
        {
            var dfRaw = ExternalCommand.Run("/bin/df", ["-k", "/"], timeoutMs: 1500);
            if (dfRaw is not null) list.AddRange(ParseDfK(dfRaw).Take(1));
        }

        _lastDisks = list;
        _lastDisksAt = now;
        return list;
    }

    private static ulong? ReadSysctlUInt64(string name)
    {
        if (!OperatingSystem.IsMacOS()) return null;
        var buffer = Marshal.AllocHGlobal(sizeof(ulong));
        try
        {
            nuint len = sizeof(ulong);
            if (sysctlbyname(name, buffer, ref len, IntPtr.Zero, 0) != 0 || len < sizeof(ulong)) return null;
            return unchecked((ulong)Marshal.ReadInt64(buffer));
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or MarshalDirectiveException)
        {
            return null;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    /// <summary>Reads hardware model via sysctlbyname("hw.model") (never hostname). Returns null if unavailable.</summary>
    public static string? ReadHardwareModel()
    {
        if (!OperatingSystem.IsMacOS()) return null;
        try
        {
            nuint len = 0;
            if (sysctlbyname("hw.model", IntPtr.Zero, ref len, IntPtr.Zero, 0) != 0 || len == 0 || len > 128) return null;
            var buffer = Marshal.AllocHGlobal((int)len);
            try
            {
                if (sysctlbyname("hw.model", buffer, ref len, IntPtr.Zero, 0) != 0) return null;
                var raw = Marshal.PtrToStringUTF8(buffer)?.Trim();
                return NormalizeAppleModel(raw);
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or MarshalDirectiveException)
        {
            return null;
        }
    }

    /// <summary>Turns "MacBookPro18,3" / "Mac15,6" into a concise label without numbers/serials.</summary>
    public static string? NormalizeAppleModel(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var text = raw.Trim();
        if (text.StartsWith("MacBookPro", StringComparison.OrdinalIgnoreCase)) return "MacBook Pro";
        if (text.StartsWith("MacBookAir", StringComparison.OrdinalIgnoreCase)) return "MacBook Air";
        if (text.StartsWith("Macmini", StringComparison.OrdinalIgnoreCase)) return "Mac mini";
        if (text.StartsWith("MacStudio", StringComparison.OrdinalIgnoreCase)) return "Mac Studio";
        if (text.StartsWith("MacPro", StringComparison.OrdinalIgnoreCase)) return "Mac Pro";
        if (text.StartsWith("iMac", StringComparison.OrdinalIgnoreCase)) return "iMac";
        if (text.StartsWith("Mac", StringComparison.OrdinalIgnoreCase)) return "Mac";
        return PcMachineName.CleanHardwareModel(text);
    }

    // ------------------------------------------------------------------ pure math & fallback parsers (tested in SelfTest)

    /// <summary>Computes macOS CPU % from two host_cpu_load_info readings, safely handling 32-bit unsigned wrap-around.</summary>
    public static double? ComputeCpuPercent(MacCpuTicks prev, MacCpuTicks curr)
    {
        ulong user = unchecked(curr.User - prev.User);
        ulong sys = unchecked(curr.System - prev.System);
        ulong idle = unchecked(curr.Idle - prev.Idle);
        ulong nice = unchecked(curr.Nice - prev.Nice);
        var total = user + sys + idle + nice;
        if (total == 0) return null;
        var active = user + sys + nice;
        return Math.Clamp((double)active / total * 100.0, 0.0, 100.0);
    }

    /// <summary>
    /// Computes macOS Memory Used matching Activity Monitor:
    /// App Memory (internal - purgeable) + Wired + Compressed, multiplied by the active page size.
    /// Falls back to Active + Wired + Compressed if internal_page_count is absent.
    /// </summary>
    public static (double UsedGb, double TotalGb)? ComputeMemoryFromVmStats(VmStatistics64 vm, ulong pageSize, ulong totalBytes)
    {
        if (pageSize == 0 || totalBytes == 0) return null;
        ulong appPages = vm.InternalPageCount > 0
            ? (vm.InternalPageCount > vm.PurgeableCount ? vm.InternalPageCount - vm.PurgeableCount : 0UL)
            : vm.ActiveCount;
        var usedPages = appPages + vm.WireCount + vm.CompressorPageCount;
        var usedBytes = usedPages * pageSize;
        if (usedBytes > totalBytes) usedBytes = totalBytes;
        return (usedBytes / BytesPerGb, totalBytes / BytesPerGb);
    }

    /// <summary>Parses macOS <c>vm_stat</c> output into (UsedGb, TotalGb).</summary>
    public static (double UsedGb, double TotalGb)? ParseVmStat(string output, ulong? totalMemoryBytes)
    {
        if (string.IsNullOrWhiteSpace(output)) return null;
        ulong pageSize = 4096;
        ulong active = 0, wired = 0, compressor = 0, anonymous = 0, purgeable = 0, free = 0, inactive = 0, speculative = 0;
        var sawData = false;

        using var reader = new StringReader(output);
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            if (line.Contains("page size of", StringComparison.OrdinalIgnoreCase))
            {
                var idx = line.IndexOf("page size of", StringComparison.OrdinalIgnoreCase);
                var tail = line[(idx + "page size of".Length)..].Trim();
                var sp = tail.IndexOf(' ');
                var token = sp > 0 ? tail[..sp] : tail;
                if (ulong.TryParse(token, NumberStyles.None, CultureInfo.InvariantCulture, out var ps) && ps > 0)
                    pageSize = ps;
                continue;
            }
            var colon = line.IndexOf(':');
            if (colon <= 0) continue;
            var key = line[..colon].Trim();
            var valText = line[(colon + 1)..].Trim().TrimEnd('.');
            if (!ulong.TryParse(valText, NumberStyles.None, CultureInfo.InvariantCulture, out var pages)) continue;
            sawData = true;

            if (key.Equals("Pages active", StringComparison.OrdinalIgnoreCase)) active = pages;
            else if (key.Equals("Pages wired down", StringComparison.OrdinalIgnoreCase)) wired = pages;
            else if (key.Equals("Pages occupied by compressor", StringComparison.OrdinalIgnoreCase)) compressor = pages;
            else if (key.Equals("Anonymous pages", StringComparison.OrdinalIgnoreCase)) anonymous = pages;
            else if (key.Equals("Pages purgeable", StringComparison.OrdinalIgnoreCase)) purgeable = pages;
            else if (key.Equals("Pages free", StringComparison.OrdinalIgnoreCase)) free = pages;
            else if (key.Equals("Pages inactive", StringComparison.OrdinalIgnoreCase)) inactive = pages;
            else if (key.Equals("Pages speculative", StringComparison.OrdinalIgnoreCase)) speculative = pages;
        }

        if (!sawData) return null;
        var appPages = anonymous > 0 ? (anonymous > purgeable ? anonymous - purgeable : 0UL) : active;
        var usedBytes = (appPages + wired + compressor) * pageSize;
        var totalBytes = totalMemoryBytes ?? ((free + active + inactive + wired + speculative + compressor) * pageSize);
        if (totalBytes == 0) return null;
        if (usedBytes > totalBytes) usedBytes = totalBytes;
        return (usedBytes / BytesPerGb, totalBytes / BytesPerGb);
    }

    /// <summary>Parses macOS/POSIX <c>df -k</c> output into DiskReading entries (1024-byte blocks).</summary>
    public static IReadOnlyList<DiskReading> ParseDfK(string output)
    {
        var list = new List<DiskReading>();
        if (string.IsNullOrWhiteSpace(output)) return list;
        using var reader = new StringReader(output);
        var header = reader.ReadLine();
        if (header is null) return list;
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            // macOS df -k has: Filesystem 1024-blocks Used Available Capacity iused ifree %iused Mounted on
            // POSIX df -k has: Filesystem 1024-blocks Used Available Capacity Mounted on
            if (parts.Length < 6) continue;
            if (!ulong.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var blocksKb) ||
                !ulong.TryParse(parts[3], NumberStyles.None, CultureInfo.InvariantCulture, out var availKb) ||
                blocksKb == 0)
                continue;
            // Mount point starts after the last "%"-suffixed column (Capacity or %iused).
            var mountStart = -1;
            for (var i = 4; i < parts.Length - 1; i++)
                if (parts[i].EndsWith('%')) mountStart = i + 1;
            if (mountStart < 0 || mountStart >= parts.Length) continue;
            var mount = string.Join(' ', parts.Skip(mountStart));
            var totalGb = blocksKb / (1024.0 * 1024.0);
            var freeGb = Math.Clamp(availKb / (1024.0 * 1024.0), 0, totalGb);
            var label = mount is "/" or "/System/Volumes/Data" ? "/" : LinuxProbe.ShortMountLabel(mount);
            list.Add(new DiskReading(label, totalGb, freeGb, null, null, null));
        }
        return list;
    }

    /// <summary>Parses <c>sysctl</c> key:value or key=value lines.</summary>
    public static Dictionary<string, string> ParseSysctlOutput(string output)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(output)) return map;
        using var reader = new StringReader(output);
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            var sep = line.IndexOf(':');
            if (sep < 0) sep = line.IndexOf('=');
            if (sep <= 0) continue;
            var key = line[..sep].Trim();
            var value = line[(sep + 1)..].Trim();
            if (key.Length > 0) map[key] = value;
        }
        return map;
    }

    /// <summary>Parses either raw byte count ("17179869184") or "hw.memsize: 17179869184".</summary>
    public static ulong? ParseSysctlMemSize(string output)
    {
        if (string.IsNullOrWhiteSpace(output)) return null;
        var trimmed = output.Trim();
        if (ulong.TryParse(trimmed, NumberStyles.None, CultureInfo.InvariantCulture, out var direct))
            return direct;
        var map = ParseSysctlOutput(output);
        return map.TryGetValue("hw.memsize", out var raw) &&
               ulong.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed)
            ? parsed : null;
    }

    /// <summary>Parses macOS <c>top -l 1</c> CPU usage line ("CPU usage: 12.34% user, 5.67% sys, 81.99% idle").</summary>
    public static double? ParseTopCpu(string output)
    {
        if (string.IsNullOrWhiteSpace(output)) return null;
        using var reader = new StringReader(output);
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            if (!line.StartsWith("CPU usage:", StringComparison.OrdinalIgnoreCase)) continue;
            var segments = line["CPU usage:".Length..].Split(',');
            double? user = null, sys = null, idle = null;
            foreach (var seg in segments)
            {
                var trimmed = seg.Trim();
                var pctIdx = trimmed.IndexOf('%');
                if (pctIdx <= 0) continue;
                if (!ExternalCommand.TryParseDouble(trimmed[..pctIdx], out var val)) continue;
                if (trimmed.Contains("user", StringComparison.OrdinalIgnoreCase)) user = val;
                else if (trimmed.Contains("sys", StringComparison.OrdinalIgnoreCase)) sys = val;
                else if (trimmed.Contains("idle", StringComparison.OrdinalIgnoreCase)) idle = val;
            }
            if (user is not null && sys is not null) return Math.Clamp(user.Value + sys.Value, 0, 100);
            if (idle is not null) return Math.Clamp(100.0 - idle.Value, 0, 100);
        }
        return null;
    }
}
