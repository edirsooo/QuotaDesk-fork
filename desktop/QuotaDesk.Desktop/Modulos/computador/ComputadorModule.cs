using System.Runtime.InteropServices;
using AIUsageMonitor;
using Avalonia;
using Avalonia.Controls;

namespace QuotaDesk.Desktop.Modulos.Computador;

/// <summary>
/// Stage 2 module: adds the "pc" card (CPU, GPU, RAM, disks, heavy tasks and sustained alerts) to the macOS/Linux
/// modern panel, reusing QuotaDesk.Core rules (PcSnapshot, PcAlerts, PcLimits, PcText, RenderStatus).
/// </summary>
internal sealed class ComputadorModule : Module
{
    private readonly ComputadorCard _card = new();
    private ModuleHost? _host;
    private PcProbeService? _service;
    private bool _panelVisible;
    private string? _cachedModel;

    public override string Id => "computador";
    public override string Name => "Computador";
    public override int Order => 50;

    public override IEnumerable<ModuleCard> Cards() => [_card];

    public override void Start(ModuleHost host)
    {
        _host = host;
        _panelVisible = IsPanelVisible(host.Panel);
        host.SettingsChanged += OnSettingsChanged;
        host.Panel.PropertyChanged += OnPanelPropertyChanged;

        if (host.Sample)
        {
            // Sample mode (--home): never touch live hardware, never notify, never expose machine name.
            _card.Configure(PcMachineName.DefaultTitle, host.Settings.PcMonitor, PcProbeService.LimitsFrom(host.Settings));
            _card.SetSnapshot(PcSamples.Free(host.Current.Now));
            host.CardsChanged();
            return;
        }

        // Resolve hardware model lazily off-name (never hostname) without blocking Start with slow commands.
        _cachedModel = ReadFastHardwareModel();
        ApplySettings();

        _service = new PcProbeService(() => host.Settings, readOnly: HostSystem.ReadOnly);
        _service.Updated += OnSnapshot;
        _service.Notify += (title, text) => host.Notify(title, text);
        _service.Start(_panelVisible, host.Settings.PcMonitor);
    }

    public override void Stop()
    {
        if (_host is { } host)
        {
            host.SettingsChanged -= OnSettingsChanged;
            host.Panel.PropertyChanged -= OnPanelPropertyChanged;
        }
        if (_service is { } service)
        {
            service.Updated -= OnSnapshot;
            service.Dispose();
            _service = null;
        }
        _host = null;
    }

    /// <summary>
    /// Prepares a synthetic snapshot for "--preview-modulo computador" and returns null so ModulePreviewMode paints
    /// the full panel with the "pc" card alongside Codex, Claude Code and Antigravity. Never exposes real machine info.
    /// </summary>
    public override Window? PreviewWindow(ModulePreview context)
    {
        _card.Configure(PcMachineName.DefaultTitle, available: true, new PcLimits(85, 97, 90, 50));
        _card.SetSnapshot(PcSamples.ForVariant(context.Variant, context.Model.Now));
        return null;
    }

    private void OnSettingsChanged()
    {
        ApplySettings();
        if (_service is { } service)
        {
            service.SetEnabled(_host?.Settings.PcMonitor ?? false);
            // Just turned on again: what the card shows is from before ("Lendo" until the first reading).
            if (service.Current is null) _card.SetSnapshot(null);
        }
        _host?.CardsChanged();
    }

    private void OnPanelPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property != Visual.IsVisibleProperty && e.Property != Window.WindowStateProperty) return;
        if (_host is not { } host) return;
        _panelVisible = IsPanelVisible(host.Panel);
        _service?.SetVisible(_panelVisible);
    }

    private void OnSnapshot(PcSnapshot snapshot)
    {
        var prevVerdict = _card.Snapshot?.Verdict;
        _card.SetSnapshot(snapshot);
        // Repaint immediately when visible or when verdict changes; avoid needless UI redraws while hidden.
        if (_panelVisible || prevVerdict != snapshot.Verdict)
            _host?.CardsChanged();
    }

    private void ApplySettings()
    {
        if (_host is not { } host) return;
        var title = PcMachineName.Resolve(host.Settings.PcName, host.Sample, () => _cachedModel);
        _card.Configure(title, host.Settings.PcMonitor, PcProbeService.LimitsFrom(host.Settings));
    }

    private static bool IsPanelVisible(Window panel) =>
        panel.IsVisible && panel.WindowState != WindowState.Minimized;

    private static string? ReadFastHardwareModel()
    {
        if (OperatingSystem.IsLinux()) return LinuxProbe.ReadHardwareModel();
        if (OperatingSystem.IsMacOS()) return MacProbe.ReadHardwareModel();
        return null;
    }

    // ------------------------------------------------------------------ SelfTest

    public override void SelfTest(ModuleChecks checks)
    {
        TestLinuxParsers(checks);
        TestMacParsersAndStructs(checks);
        TestCoreJudgeAndAlerts(checks);
        TestMachineNameAndFallbacks(checks);
        TestLiveLinuxIfApplicable(checks);
        TestCardRendering(checks);
        TestCardLayoutAndCommand(checks);
        ComputadorChecks.Run(checks);
    }

    private static void TestLinuxParsers(ModuleChecks checks)
    {
        const string stat1 = "cpu  1000 100 300 8000 400 50 50 100 0 0\ncpu0 500 50 150 4000 200 25 25 50 0 0\n";
        const string stat2 = "cpu  1250 100 400 8600 450 50 50 100 0 0\n";
        var t1 = LinuxProbe.ParseProcStat(stat1);
        var t2 = LinuxProbe.ParseProcStat(stat2);
        // Delta: user+250, sys+100, idle+600, iowait+50 => active=350, idleTotal=650, total=1000 => 35.0%
        var cpu = t1 is not null && t2 is not null ? LinuxProbe.ComputeCpuPercent(t1.Value, t2.Value) : null;
        checks.Check("linux /proc/stat delta calcula 35,0%",
            cpu is { } pct && Math.Abs(pct - 35.0) < 0.01,
            cpu is { } v ? $"{v:0.00}%" : "null");
        checks.Check("linux /proc/stat sem avanço ou inválido retorna null (nunca inventa)",
            t1 is not null && LinuxProbe.ComputeCpuPercent(t1.Value, t1.Value) is null && LinuxProbe.ParseProcStat("lixo") is null);

        const string memInfo = """
            MemTotal:       33554432 kB
            MemFree:         2097152 kB
            MemAvailable:   18874368 kB
            Buffers:         1048576 kB
            Cached:          8388608 kB
            """;
        // Total = 32 GB, Avail = 18 GB => Used = 14 GB
        var mem = LinuxProbe.ParseProcMemInfo(memInfo);
        checks.Check("linux /proc/meminfo calcula 14/32 GB com MemAvailable",
            mem is { } m && Math.Abs(m.TotalGb - 32.0) < 0.01 && Math.Abs(m.UsedGb - 14.0) < 0.01,
            mem is { } mv ? $"{mv.UsedGb:0.00}/{mv.TotalGb:0.00} GB" : "null");

        const string memFallback = "MemTotal:       16777216 kB\nMemFree:         4194304 kB\nBuffers:         1048576 kB\nCached:          3145728 kB\n";
        // Total = 16 GB, Avail = 4+1+3 = 8 GB => Used = 8 GB
        var memOld = LinuxProbe.ParseProcMemInfo(memFallback);
        checks.Check("linux /proc/meminfo sem MemAvailable cai para MemFree+Buffers+Cached",
            memOld is { } mo && Math.Abs(mo.TotalGb - 16.0) < 0.01 && Math.Abs(mo.UsedGb - 8.0) < 0.01);

        const string mounts = """
            proc /proc proc rw 0 0
            tmpfs /run tmpfs rw 0 0
            /dev/nvme0n1p2 / ext4 rw 0 0
            /dev/nvme0n1p1 /boot/efi vfat rw 0 0
            192.168.1.5:/share /mnt/nas nfs4 rw 0 0
            /dev/sda1 /home ext4 rw 0 0
            /dev/nvme0n1p2 /var/lib/docker/overlay2 ext4 rw 0 0
            """;
        var parsedMounts = LinuxProbe.ParseProcMounts(mounts);
        var selected = LinuxProbe.SelectPrimaryMounts(parsedMounts);
        checks.Check("linux /proc/mounts filtra NFS/tmpfs/boot e escolhe / e /home",
            selected.Count == 2 && selected[0].MountPoint == "/" && selected[1].MountPoint == "/home",
            string.Join(", ", selected.Select(s => $"{s.Label}={s.MountPoint}")));

        checks.Check("linux /sys temp miligraus e faixa válida",
            LinuxProbe.ParseTemperatureMilliC("58400\n") is { } tc && Math.Abs(tc - 58.4) < 0.01 &&
            LinuxProbe.ParseTemperatureMilliC("-5000") is null && LinuxProbe.ParseTemperatureMilliC("invalido") is null);

        checks.Check("linux /sys drm gpu_busy_percent válido e rejeita lixo",
            LinuxProbe.ParseGpuBusyPercent("47\n") is 47.0 && LinuxProbe.ParseGpuBusyPercent("150") is null);

        const string nvidiaOk = "NVIDIA GeForce RTX 4060, 42, 61, 2048, 8192, 54.35\n";
        var nv = LinuxProbe.ParseNvidiaSmiCsv(nvidiaOk);
        checks.Check("linux nvidia-smi CSV lê nome, carga, temp, VRAM e watts",
            nv is { Name: "NVIDIA GeForce RTX 4060", UtilizationPercent: 42, TempC: 61, VramUsedMb: 2048, VramTotalMb: 8192 } &&
            nv.Watts is { } w && Math.Abs(w - 54.35) < 0.01);

        const string nvidiaPartial = "Tesla T4, [N/A], 55, [Not Supported], 16384, [N/A]\n";
        var nvPartial = LinuxProbe.ParseNvidiaSmiCsv(nvidiaPartial);
        checks.Check("linux nvidia-smi trata [N/A] como null sem exceção",
            nvPartial is { UtilizationPercent: null, TempC: 55, VramUsedMb: null, VramTotalMb: 16384, Watts: null });
    }

    private static void TestMacParsersAndStructs(ModuleChecks checks)
    {
        // Verify exact XNU ABI struct sizes & field offsets (osfmk/mach/vm_statistics.h & host_info.h).
        var cpuSize = Marshal.SizeOf<MacProbe.HostCpuLoadInfo>();
        var vmSize = Marshal.SizeOf<MacProbe.VmStatistics64>();
        var internalOffset = (int)Marshal.OffsetOf<MacProbe.VmStatistics64>(nameof(MacProbe.VmStatistics64.InternalPageCount));
        var compressorOffset = (int)Marshal.OffsetOf<MacProbe.VmStatistics64>(nameof(MacProbe.VmStatistics64.CompressorPageCount));
        checks.Check("macOS ABI: structs Mach conferem com XNU (16 B e 152 B)",
            cpuSize == 16 && vmSize == 152 && compressorOffset == 128 && internalOffset == 140,
            $"cpu={cpuSize}, vm={vmSize}, comp={compressorOffset}, int={internalOffset}");

        // Wrap-around safe uint32 CPU delta.
        var wrapCpu = MacProbe.ComputeCpuPercent(
            new MacCpuTicks(uint.MaxValue - 10, 100, 1000, 0),
            new MacCpuTicks(19, 120, 1050, 0));
        // user=30, sys=20, idle=50 => 50 / 100 = 50%
        checks.Check("macOS CPU ticks trata wrap de uint32 (50,0%)",
            wrapCpu is { } wc && Math.Abs(wc - 50.0) < 0.01,
            wrapCpu is { } wv ? $"{wv:0.00}%" : "null");

        // Activity Monitor formula with 16 KB pages (Apple Silicon):
        // internal=400000, purgeable=50000 => app=350000; wire=100000; compressor=74288 => used=524288 pages * 16384 = 8 GiB of 16 GiB.
        var vmStruct = new MacProbe.VmStatistics64
        {
            InternalPageCount = 400_000,
            PurgeableCount = 50_000,
            WireCount = 100_000,
            CompressorPageCount = 74_288
        };
        var vmCalc = MacProbe.ComputeMemoryFromVmStats(vmStruct, 16384, 16UL * 1024 * 1024 * 1024);
        checks.Check("macOS vm_statistics64 calcula 8/16 GB com página de 16 KB",
            vmCalc is { } vc && Math.Abs(vc.UsedGb - 8.0) < 0.01 && Math.Abs(vc.TotalGb - 16.0) < 0.01,
            vmCalc is { } vv ? $"{vv.UsedGb:0.00}/{vv.TotalGb:0.00} GB" : "null");

        const string vmStatText = """
            Mach Virtual Memory Statistics: (page size of 16384 bytes)
            Pages free:                               100000.
            Pages active:                             320000.
            Pages inactive:                           250000.
            Pages speculative:                         10000.
            Pages wired down:                         120000.
            Pages purgeable:                           20000.
            Anonymous pages:                          424288.
            Pages occupied by compressor:              60000.
            """;
        // app = 424288 - 20000 = 404288; + wired 120000 + compressor 60000 = 584288 pages * 16384 = 8.915... GiB
        var expectedGb = 584_288.0 * 16384.0 / (1024.0 * 1024.0 * 1024.0);
        var vmParsed = MacProbe.ParseVmStat(vmStatText, 16UL * 1024 * 1024 * 1024);
        checks.Check("macOS parser vm_stat calcula memória usada com páginas 16 KB",
            vmParsed is { } vp && Math.Abs(vp.UsedGb - expectedGb) < 0.01 && Math.Abs(vp.TotalGb - 16.0) < 0.01,
            vmParsed is { } vpv ? $"{vpv.UsedGb:0.00}/{vpv.TotalGb:0.00} GB" : "null");

        const string dfText = """
            Filesystem   1024-blocks      Used Available Capacity iused     ifree %iused  Mounted on
            /dev/disk3s5   482797652 250000000 209715200    55%  400000 200000000    0%   /System/Volumes/Data
            """;
        var dfDisks = MacProbe.ParseDfK(dfText);
        checks.Check("macOS parser df -k extrai total e livre em GB",
            dfDisks.Count == 1 && dfDisks[0].Letter == "/" && Math.Abs(dfDisks[0].FreeGb - 200.0) < 0.05 && dfDisks[0].TotalGb > 460.0,
            dfDisks.Count == 1 ? $"{dfDisks[0].Letter} {dfDisks[0].FreeGb:0.0}/{dfDisks[0].TotalGb:0.0} GB" : "vazio");

        const string sysctlText = "hw.memsize: 17179869184\nhw.model: MacBookPro18,3\n";
        var sysctlMap = MacProbe.ParseSysctlOutput(sysctlText);
        checks.Check("macOS parser sysctl extrai hw.memsize e hw.model",
            MacProbe.ParseSysctlMemSize(sysctlText) == 17179869184UL &&
            sysctlMap.GetValueOrDefault("hw.model") == "MacBookPro18,3" &&
            MacProbe.NormalizeAppleModel(sysctlMap["hw.model"]) == "MacBook Pro");

        const string topText = "Processes: 412 total, 3 running, 409 sleeping\nCPU usage: 14.25% user, 6.75% sys, 79.00% idle \n";
        var topCpu = MacProbe.ParseTopCpu(topText);
        checks.Check("macOS parser top -l 1 lê CPU com cultura invariante (21,0%)",
            topCpu is { } tc && Math.Abs(tc - 21.0) < 0.01,
            topCpu is { } tv ? $"{tv:0.00}%" : "null");
    }

    private static void TestCoreJudgeAndAlerts(ModuleChecks checks)
    {
        var now = new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.FromHours(-3));
        var renderTask = new HeavyTask(TaskKind.Render, "Renderizando", "ffmpeg", null, now);
        PcAlert[] ramAlert = [new("ram", "Memória quase cheia", "RAM em 93%")];

        checks.Check("núcleo PcSnapshot.Judge produz Free, Busy, Rendering e Limit",
            PcSnapshot.Judge(15, 10, 40, null, []) == PcVerdict.Free &&
            PcSnapshot.Judge(65, 20, 50, null, []) == PcVerdict.Busy &&
            PcSnapshot.Judge(95, 80, 70, renderTask, []) == PcVerdict.Rendering &&
            PcSnapshot.Judge(95, 20, 70, null, []) == PcVerdict.Limit &&
            PcSnapshot.Judge(20, 10, 50, null, ramAlert) == PcVerdict.Limit);

        // Sustained alert rule: spike at t=0 and t=90s must NOT alert; sustained at t=125s MUST alert once;
        // t=150s still active does NOT re-notify.
        var alerts = new PcAlerts();
        var limits = new PcLimits(GpuTemp: 85, CpuTemp: 97, RamPercent: 90, DiskFreeGb: 50);
        DiskReading[] okDisks = [new("/", 500, 200, null, null, null)];
        var a0 = alerts.Update(limits, null, null, 93, null, okDisks, now, out var n0);
        var a1 = alerts.Update(limits, null, null, 93, null, okDisks, now.AddSeconds(90), out var n1);
        var a2 = alerts.Update(limits, null, null, 93, null, okDisks, now.AddSeconds(125), out var n2);
        var a3 = alerts.Update(limits, null, null, 93, null, okDisks, now.AddSeconds(150), out var n3);
        checks.Check("núcleo PcAlerts exige tempo sustentado e notifica uma vez por episódio",
            a0.Count == 0 && n0.Count == 0 &&
            a1.Count == 0 && n1.Count == 0 &&
            a2.Count == 1 && n2.Count == 1 && n2[0].Key == "ram" &&
            a3.Count == 1 && n3.Count == 0);
    }

    private static void TestMachineNameAndFallbacks(ModuleChecks checks)
    {
        checks.Check("nome da máquina: prévia/amostra usa sempre 'Computador' (sem dado pessoal)",
            PcMachineName.Resolve("MeuPC-Pessoal", isPreviewOrSample: true, () => "MacBook Pro") == "Computador" &&
            PcMachineName.Resolve(null, isPreviewOrSample: true, () => "ThinkPad X1") == "Computador");

        checks.Check("nome da máquina: aceita apelido explícito e filtra modelo genérico",
            PcMachineName.Resolve("Estação", isPreviewOrSample: false) == "Estação" &&
            PcMachineName.Resolve(null, isPreviewOrSample: false, () => "System Product Name") == "Computador" &&
            PcMachineName.CleanHardwareModel("Acer Nitro V 15", "Acer") == "Nitro V15");

        // Probe failure produces "--" (NaN/null), never throws and never invents numbers.
        var now = new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.FromHours(-3));
        using var failingProbe = new PcProbeService(
            () => new AppSettings(),
            readOnly: true,
            customReader: (_, _) => new RawReading(null, null, null, null, null, null, []));
        var snap = failingProbe.SampleOnce(now, allowFirstDeltaWait: false);
        var probeCard = new ComputadorCard();
        probeCard.SetSnapshot(snap);
        var tip = probeCard.Details(now) ?? "";
        checks.Check("falha de sonda não inventa número e mostra '--'",
            double.IsNaN(snap.CpuPercent) && !snap.HasGpu && snap.CpuTempC is null && snap.RamTotalGb == 0 &&
            tip.Contains("CPU: --", StringComparison.Ordinal) && tip.Contains("RAM: --", StringComparison.Ordinal));
    }

    private static void TestLiveLinuxIfApplicable(ModuleChecks checks)
    {
        if (!OperatingSystem.IsLinux()) return;
        var probe = new LinuxProbe();
        var raw = probe.Sample(DateTimeOffset.Now, allowFirstDeltaWait: true);
        var manualMem = LinuxProbe.ParseProcMemInfo(File.ReadAllText("/proc/meminfo"));
        var memClose = raw.RamTotalGb is { } rt && manualMem is { } mm && Math.Abs(rt - mm.TotalGb) < 0.05 &&
                       raw.RamUsedGb is { } ru && Math.Abs(ru - mm.UsedGb) < 0.5;
        checks.Check("sonda Linux real lê /proc/stat, /proc/meminfo e disco '/'",
            raw.CpuPercent is >= 0 and <= 100 && memClose && raw.Disks.Count > 0 && raw.Disks[0].TotalGb > 0,
            $"cpu={raw.CpuPercent:0.0}%, ram={raw.RamUsedGb:0.0}/{raw.RamTotalGb:0.0}GB, discos={raw.Disks.Count}");
    }

    private static void TestCardLayoutAndCommand(ModuleChecks checks)
    {
        var card = new ComputadorCard();
        var now = DateTimeOffset.Now;
        var mac = PcSamples.NoGpu(now);
        card.SetSnapshot(mac);
        var details = card.Details(now) ?? "";
        checks.Check("raiz aparece como Disco e outras montagens preservam o nome",
            details.Contains("Disco:") && ComputadorCard.FormatDiskLabel("home") == "home"
                && ComputadorCard.FormatDiskLabel("X") == "X");
        checks.Check("sem GPU ou sensor, omite métricas indisponíveis e usa veredito no rodapé",
            !details.Contains("GPU") && ComputadorCard.Temperature(null, false) == ""
                && ComputadorCard.Temperature(null, true) == "--"
                && ComputadorCard.ResourceSummary(mac) == mac.VerdictLabel
                && ComputadorCard.ResourceSummary(null) == "aguardando leitura");
        var (first, step) = ComputadorCard.RowLayout(4);
        // The letters of the first row to the hairline, the letters of the last row to the box at the foot.
        checks.Check("três, quatro e cinco linhas têm a mesma folga até o divisor e até o rodapé",
            new[] { 3, 4, 5 }.All(n =>
            {
                var (at, each) = ComputadorCard.RowLayout(n);
                var above = at + ComputadorCard.RowInkTop - (CardKit.RuleY + CardKit.BodyLift);
                var below = CardKit.FooterTop - (at + (n - 1) * each + ComputadorCard.RowInkBottom);
                return Math.Abs(above - below) < 0.001 && above > 15 && each >= 23.5;
            }), $"quatro: {first} + {step}");
        checks.Check("rodapé: o veredito tem o corpo das palavras dos outros cartões (20)",
            new[] { "LIVRE", "OCUPADO", "NO LIMITE" }.All(t => ComputadorCard.SummarySize(t, 180) == 20));
        var halo = new ComputadorCard();
        var atRest = halo.Halo is null;
        halo.SetSnapshot(PcSamples.Free(now));
        atRest &= halo.Halo is null;
        halo.SetSnapshot(PcSamples.Limit(now));
        checks.Check("selo: pulsa no limite e renderizando, parado no resto", atRest && halo.Halo == Look.Red);
        checks.Check("renderização concluída não é notificada (não há chave na tela) e os alertas seguem a chave deles",
            PcProbeService.Notices(new AppSettings { NotifyPcAlerts = false, NotifyRenderDone = true }, PcSamples.Limit(now).Alerts).Count == 0 &&
            PcProbeService.Notices(new AppSettings { NotifyPcAlerts = true, NotifyRenderDone = true }, PcSamples.Limit(now).Alerts) is [{ Key: "ram" }] &&
            !typeof(PcProbeService).GetMethods(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                .SelectMany(m => m.GetParameters()).Any(p => p.ParameterType.ToString().Contains("RenderStatus")));
        DiskReading[] little = [new("/", 500, 28, null, null, null)];
        var raised = new PcAlerts().Update(new PcLimits(85, 97, 90, 50), null, null, 10, null, little, now, out _);
        var said = PcProbeService.Readable(raised, little);
        checks.Check("alerta de disco fala em disco, não em \"/:\"",
            said is [{ Key: "disk", Title: "Pouco espaço no disco" }] && said[0].Text.StartsWith("Disco com 28", StringComparison.Ordinal),
            string.Join(" · ", said.Select(a => a.Title + " | " + a.Text)));
        const string longAlert = "RAM em 94% há mais de 2 min (limite 90%)";
        checks.Check("alerta que não cabe na caixa perde só o limite entre parênteses",
            ComputadorCard.AlertText(longAlert, 180) == "RAM em 94% há mais de 2 min" && ComputadorCard.AlertText(longAlert, 900) == longAlert);
        checks.Check("executor exige caminho absoluto e limite positivo",
            ExternalCommand.Run("top", [], 100) is null
                && ExternalCommand.Run(Path.GetFullPath("top"), [], 0) is null);

        var program = OperatingSystem.IsMacOS() || OperatingSystem.IsLinux() ? "/bin/sleep"
            : Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
        if (File.Exists(program))
        {
            var elapsed = System.Diagnostics.Stopwatch.StartNew();
            var result = ExternalCommand.Run(program, OperatingSystem.IsWindows()
                ? ["-NoProfile", "-Command", "Start-Sleep -Seconds 5"] : ["5"], timeoutMs: 200);
            checks.Check("executor retorna dentro do limite com processo bloqueado",
                result is null && elapsed.ElapsedMilliseconds < 2000, $"{elapsed.ElapsedMilliseconds} ms");
        }

        // The child leaves at once and a grandchild keeps the pipe open: the whole limit passes, and no more than it.
        string tool;
        string[] args;
        if (OperatingSystem.IsWindows())
        {
            var script = Path.Combine(checks.Work, "neto.cmd");
            File.WriteAllText(script, "@echo off\r\nstart /b ping -n 9 127.0.0.1\r\nexit /b 0\r\n");
            (tool, args) = (Path.Combine(Environment.SystemDirectory, "cmd.exe"), ["/d", "/c", script]);
        }
        else (tool, args) = ("/bin/sh", ["-c", "sleep 8 & exit 0"]);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var held = ExternalCommand.Run(tool, args, timeoutMs: 1200);
        checks.Check("executor: neto segurando o pipe não prende (volta no limite)",
            held is null && clock.ElapsedMilliseconds is >= 1000 and < 3500, $"{clock.ElapsedMilliseconds} ms (limite 1200, neto ~8000)");
    }

    private static void TestCardRendering(ModuleChecks checks)
    {
        if (checks.Sample is not { } sample) return;
        var now = sample.Now;
        var card = new ComputadorCard();
        card.Configure(PcMachineName.DefaultTitle, available: true, new PcLimits(85, 97, 90, 50));

        // 1. Default state (with GPU and temperatures).
        card.SetSnapshot(PcSamples.Free(now));
        using (var panel = checks.Panel(sample, [card]))
        {
            var colours = checks.Colours(panel);
            checks.Check("painel com cartão 'pc' renderiza 1178 x 390 com > 200 cores",
                panel.PixelSize.Width == 1178 && panel.PixelSize.Height == 390 && colours > 200,
                $"{panel.PixelSize.Width}x{panel.PixelSize.Height} · {colours} cores");
        }

        // 2. Without GPU or temperature (and with failed metrics): renders cleanly with no exception.
        card.SetSnapshot(PcSamples.NoGpu(now));
        using (var noGpu = checks.Panel(sample, [card]))
            checks.Check("cartão 'pc' sem GPU nem temperatura renderiza limpo", noGpu.PixelSize.Width == 1178 && checks.Colours(noGpu) > 200);

        // 3. Failed/null reading ("--") and null snapshot ("Lendo"): render cleanly.
        card.SetSnapshot(null);
        using (var loading = checks.Panel(sample, [card]))
            checks.Check("cartão 'pc' sem leitura inicial ('Lendo') renderiza limpo", loading.PixelSize.Width == 1178 && checks.Colours(loading) > 200);

        // 4. Respects PcMonitor = false (card disappears from layout -> 3 cards = 888 x 390).
        card.Configure(PcMachineName.DefaultTitle, available: false, new PcLimits(85, 97, 90, 50));
        using (var hidden = checks.Panel(sample, [card]))
            checks.Check("cartão 'pc' com PcMonitor=false sai da grade (888 x 390)",
                hidden.PixelSize.Width == 888 && hidden.PixelSize.Height == 390,
                $"{hidden.PixelSize.Width}x{hidden.PixelSize.Height}");
    }
}
