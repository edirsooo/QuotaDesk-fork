using AIUsageMonitor;

namespace QuotaDesk.Desktop.Modulos.Computador;

/// <summary>
/// Synthetic computer snapshots for "--preview-modulo computador" and "--home" sample mode.
/// Contains zero personal data or real hardware identifiers.
/// </summary>
internal static class PcSamples
{
    public static PcSnapshot? ForVariant(string? variant, DateTimeOffset now) => variant?.ToLowerInvariant() switch
    {
        "ocupado" => Busy(now),
        "sem-gpu" => NoGpu(now),
        "quatro-linhas" => NoGpu(now) with { Disks = Free(now).Disks },
        "limite" or "alerta" => Limit(now),
        "lendo" => null,
        "sem-leitura" => Unread(now),
        "gpu-sem-metricas" => Free(now) with { GpuPercent = null, GpuTempC = null, VramUsedMb = null, VramTotalMb = null, GpuWatts = null },
        _ => Free(now)
    };

    /// <summary>Calm desktop/workstation matching the Windows modern panel reference.</summary>
    public static PcSnapshot Free(DateTimeOffset now)
    {
        DiskReading[] disks =
        [
            new("/", 931.0, 428.0, null, null, null),
            new("home", 476.0, 181.0, null, null, null)
        ];
        return new PcSnapshot(
            At: now,
            CpuPercent: 18,
            CpuMhz: 3200,
            CpuTempC: 58,
            HasGpu: true,
            GpuName: "GPU dedicada",
            GpuPercent: 12,
            GpuTempC: 51,
            VramUsedMb: 1850,
            VramTotalMb: 8192,
            GpuWatts: 22,
            EncoderSessions: 0,
            RamUsedGb: 14.5,
            RamTotalGb: 32,
            Disks: disks,
            OnBattery: false,
            BatteryPercent: null,
            TopCpu: [],
            TopMemory: [],
            TopGpu: [],
            Task: null,
            Alerts: [],
            Verdict: PcSnapshot.Judge(18, 12, 14.5 / 32 * 100, null, []));
    }

    /// <summary>Active render with warm temperatures and progress bar in the footer box.</summary>
    public static PcSnapshot Busy(DateTimeOffset now)
    {
        DiskReading[] disks =
        [
            new("/", 931.0, 142.0, null, null, 34),
            new("home", 476.0, 96.0, null, null, null)
        ];
        var task = new HeavyTask(
            TaskKind.Render,
            "Renderizando",
            "ffmpeg",
            null,
            now.AddMinutes(-3),
            Title: "video-aula",
            Progress: 0.64,
            Eta: TimeSpan.FromMinutes(2),
            EtaEstimated: true,
            FromScript: true);
        return new PcSnapshot(
            At: now,
            CpuPercent: 78,
            CpuMhz: 4100,
            CpuTempC: 84,
            HasGpu: true,
            GpuName: "GPU dedicada",
            GpuPercent: 86,
            GpuTempC: 76,
            VramUsedMb: 5400,
            VramTotalMb: 8192,
            GpuWatts: 118,
            EncoderSessions: 1,
            RamUsedGb: 23.4,
            RamTotalGb: 32,
            Disks: disks,
            OnBattery: false,
            BatteryPercent: null,
            TopCpu: [],
            TopMemory: [],
            TopGpu: [],
            Task: task,
            Alerts: [],
            Verdict: PcSnapshot.Judge(78, 86, 23.4 / 32 * 100, task, []));
    }

    /// <summary>Machine without readable GPU or thermal sensors (typical macOS without root or Linux VM/container).</summary>
    public static PcSnapshot NoGpu(DateTimeOffset now)
    {
        DiskReading[] disks =
        [
            new("/", 460.0, 214.0, null, null, null)
        ];
        return new PcSnapshot(
            At: now,
            CpuPercent: 24,
            CpuMhz: null,
            CpuTempC: null,
            HasGpu: false,
            GpuName: null,
            GpuPercent: null,
            GpuTempC: null,
            VramUsedMb: null,
            VramTotalMb: null,
            GpuWatts: null,
            EncoderSessions: 0,
            RamUsedGb: 8.2,
            RamTotalGb: 16,
            Disks: disks,
            OnBattery: null,
            BatteryPercent: null,
            TopCpu: [],
            TopMemory: [],
            TopGpu: [],
            Task: null,
            Alerts: [],
            Verdict: PcSnapshot.Judge(24, null, 8.2 / 16 * 100, null, []));
    }

    /// <summary>Every probe failed except the disk.</summary>
    public static PcSnapshot Unread(DateTimeOffset now) => NoGpu(now) with
    {
        CpuPercent = double.NaN, RamUsedGb = 0, RamTotalGb = 0, Verdict = PcSnapshot.Judge(0, null, 0, null, [])
    };

    /// <summary>Computer at its limit with sustained RAM alert and low disk space.</summary>
    public static PcSnapshot Limit(DateTimeOffset now)
    {
        DiskReading[] disks =
        [
            new("/", 500.0, 28.0, null, null, null),
            new("home", 476.0, 112.0, null, null, null)
        ];
        PcAlert[] alerts =
        [
            new("ram", "Memória quase cheia", "RAM em 94% há mais de 2 min (limite 90%)")
        ];
        return new PcSnapshot(
            At: now,
            CpuPercent: 93,
            CpuMhz: 3800,
            CpuTempC: 97,
            HasGpu: true,
            GpuName: "GPU dedicada",
            GpuPercent: 62,
            GpuTempC: 79,
            VramUsedMb: 4800,
            VramTotalMb: 8192,
            GpuWatts: 95,
            EncoderSessions: 0,
            RamUsedGb: 30.1,
            RamTotalGb: 32,
            Disks: disks,
            OnBattery: false,
            BatteryPercent: null,
            TopCpu: [],
            TopMemory: [],
            TopGpu: [],
            Task: null,
            Alerts: alerts,
            Verdict: PcSnapshot.Judge(93, 62, 30.1 / 32 * 100, null, alerts));
    }
}
