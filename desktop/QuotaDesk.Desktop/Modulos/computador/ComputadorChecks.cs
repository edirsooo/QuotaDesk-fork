using System.Diagnostics;
using System.Globalization;
using AIUsageMonitor;

namespace QuotaDesk.Desktop.Modulos.Computador;

/// <summary>The module's checks against slow, broken and hostile sources (made-up /proc and /sys, stand-in commands).</summary>
internal static class ComputadorChecks
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 10, 0, 0, TimeSpan.FromHours(-3));

    private static RawReading Raw(double ram = 8) => new(20, null, null, null, ram, 16, []);

    public static void Run(ModuleChecks checks)
    {
        SlowReading(checks);
        TurnedOffAndOn(checks);
        RenderReadIsSerialized(checks);
        StalledSessionsAreBounded(checks);
        ReaderStartsOnBackgroundThread(checks);
        RenderFiles(checks);
        Nvidia(checks);
        Gpus(checks);
        Mounts(checks);
        RootDiskUnavailable(checks);
        StalledMountsAreBounded(checks);
        Sensors(checks);
        Titles(checks);
        Unread(checks);
        HostileTool(checks);
    }

    private static void Put(string root, string path, string text)
    {
        var file = Path.Combine(root, path.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, text);
    }

    private static string Folder(ModuleChecks checks, string name)
    {
        var folder = Path.Combine(checks.Work, name);
        Directory.CreateDirectory(folder);
        return folder;
    }

    // ------------------------------------------------------------------ clock and lock

    private static void SlowReading(ModuleChecks checks)
    {
        static long Ms(Action action)
        {
            var clock = Stopwatch.StartNew();
            action();
            return clock.ElapsedMilliseconds;
        }

        // The screen's thread against a reading that takes up to 3 s.
        foreach (var what in new[] { "SetVisible", "SetEnabled", "Dispose" })
        {
            using var reading = new ManualResetEventSlim();
            using var release = new ManualResetEventSlim();
            using var done = new ManualResetEventSlim();
            var published = 0;
            var entered = 0;
            var service = new PcProbeService(() => new AppSettings(), readOnly: true, customReader: (_, _) =>
            {
                Interlocked.Increment(ref entered);
                reading.Set();
                release.Wait(3000);
                done.Set();
                return Raw();
            });
            service.Updated += _ => Interlocked.Increment(ref published);
            service.Start(visible: false, enabled: true);
            var began = reading.Wait(5000);
            var ms = Ms(() =>
            {
                if (what == "SetVisible") service.SetVisible(true);
                else if (what == "SetEnabled") service.SetEnabled(false);
                else service.Dispose();
            });
            // SetVisible asks for a tick in 150 ms: it finds the other reading and does not start a second one.
            if (what == "SetVisible") Thread.Sleep(500);
            var together = Volatile.Read(ref entered);
            var early = Volatile.Read(ref published);
            release.Set();
            done.Wait(5000);
            for (var i = 0; i < 100 && what == "SetVisible" && Volatile.Read(ref published) == 0; i++) Thread.Sleep(10);
            if (what != "SetVisible") Thread.Sleep(150);
            var after = Volatile.Read(ref published);
            service.Dispose();
            checks.Check($"leitura de 3 s em curso: {what} volta em menos de 100 ms",
                began && ms < 100 && early == 0, $"{ms} ms");
            if (what == "SetVisible")
                checks.Check("leitura em curso: o relógio não começa outra e a que termina é publicada", together == 1 && after == 1, $"{together} juntas, {after} publicada(s)");
            else
                checks.Check($"leitura que termina depois de {what} não é publicada", after == 0 && service.Current is null, $"{after}");
        }

        // Off and on again in the middle of a reading: the old one is thrown away and the new one does not wait for it.
        using (var firstIn = new ManualResetEventSlim())
        using (var free = new ManualResetEventSlim())
        using (var oldDone = new ManualResetEventSlim())
        using (var fresh = new ManualResetEventSlim())
        {
            var made = 0;
            var seen = new List<double>();
            using var service = new PcProbeService(() => new AppSettings(), readOnly: true, newReader: () =>
            {
                var mine = Interlocked.Increment(ref made);
                return (_, _) =>
                {
                    if (mine > 1) return Raw(2);
                    firstIn.Set();
                    free.Wait(3000);
                    oldDone.Set();
                    return Raw(15);
                };
            });
            service.Updated += s => { lock (seen) seen.Add(s.RamUsedGb); fresh.Set(); };
            service.Start(visible: true, enabled: true);
            firstIn.Wait(5000);
            service.SetEnabled(false);
            service.SetEnabled(true);
            var came = fresh.Wait(1500);
            free.Set();
            oldDone.Wait(5000);
            Thread.Sleep(150);
            double[] all;
            lock (seen) all = [.. seen];
            checks.Check("desligar e religar no meio da leitura: a nova não espera a velha, e a velha é descartada",
                came && all.Length > 0 && all.All(r => r == 2), string.Join(", ", all));
        }
    }

    private static void TurnedOffAndOn(ModuleChecks checks)
    {
        var made = 0;
        var firsts = new List<bool>();
        using var service = new PcProbeService(() => new AppSettings(), readOnly: true, newReader: () =>
        {
            made++;
            return (_, first) => { firsts.Add(first); return Raw(15.9); };
        });
        service.SampleOnce(Now);
        service.SampleOnce(Now.AddSeconds(5));
        service.SetEnabled(false);
        service.SetEnabled(true);
        var cleared = service.Current is null;
        var again = service.SampleOnce(Now.AddHours(3));
        checks.Check("religar o monitor 3 h depois: nenhum alerta na primeira leitura",
            again.Alerts.Count == 0, string.Join(" | ", again.Alerts.Select(a => a.Text)));
        checks.Check("religar o monitor: sonda nova, primeira leitura de novo e nada da leitura antiga",
            made == 2 && cleared && firsts.SequenceEqual([true, false, true]), $"{made} sonda(s); {string.Join(",", firsts)}");
        var held = service.SampleOnce(Now.AddHours(3).AddSeconds(125));
        checks.Check("religado, o alerta volta a exigir os 2 min", held.Alerts.Any(a => a.Key == "ram"));
    }

    private static void RenderReadIsSerialized(ModuleChecks checks)
    {
        using var first = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        using var freshRead = new ManualResetEventSlim();
        using var published = new ManualResetEventSlim();
        var probes = 0;
        var tasks = 0;
        using var service = new PcProbeService(() => new AppSettings(), readOnly: true,
            newReader: () =>
            {
                var probe = Interlocked.Increment(ref probes);
                return (_, _) =>
                {
                    if (probe == 2) freshRead.Set();
                    return Raw();
                };
            },
            readTask: _ =>
            {
                if (Interlocked.Increment(ref tasks) == 1)
                {
                    first.Set();
                    release.Wait(8000);
                }
                return null;
            });
        service.Updated += _ => published.Set();
        service.Start(visible: true, enabled: true);
        var began = first.Wait(5000);
        service.SetEnabled(false);
        service.SetEnabled(true);
        var read = freshRead.Wait(5000);
        var raced = published.Wait(350);
        var during = Volatile.Read(ref tasks);
        release.Set();
        var recovered = published.Wait(5000);
        checks.Check("tarefas de render são lidas em série entre sessões",
            began && read && !raced && during == 1 && recovered && tasks >= 2, $"durante={during}; depois={tasks}");
    }

    private static void StalledSessionsAreBounded(ModuleChecks checks)
    {
        using var twoIn = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        using var published = new ManualResetEventSlim();
        var entered = 0;
        using var service = new PcProbeService(() => new AppSettings(), readOnly: true, customReader: (_, _) =>
        {
            var n = Interlocked.Increment(ref entered);
            if (n == 2) twoIn.Set();
            release.Wait(8000);
            return Raw(n);
        });
        service.Updated += _ => published.Set();
        service.Start(visible: true, enabled: true);
        var began = SpinWait.SpinUntil(() => Volatile.Read(ref entered) == 1, 5000);
        service.SetEnabled(false);
        service.SetEnabled(true);
        var two = twoIn.Wait(5000);
        for (var i = 0; i < 3; i++)
        {
            service.SetEnabled(false);
            service.SetEnabled(true);
            Thread.Sleep(350);
        }
        var before = Volatile.Read(ref entered);
        release.Set();
        checks.Check("religadas repetidas mantêm no máximo duas leituras presas e voltam a publicar quando uma sai",
            began && two && before == 2 && published.Wait(6000) && service.Current?.RamUsedGb == 3,
            $"presas={before}; publicadas={service.ReadingCount}");
    }

    private static void ReaderStartsOnBackgroundThread(ModuleChecks checks)
    {
        var caller = Environment.CurrentManagedThreadId;
        var factoryThread = 0;
        var calls = 0;
        using var published = new ManualResetEventSlim();
        using var service = new PcProbeService(() => new AppSettings(), readOnly: true, newReader: () =>
        {
            Volatile.Write(ref factoryThread, Environment.CurrentManagedThreadId);
            Interlocked.Increment(ref calls);
            return (_, _) => Raw();
        });
        var deferred = calls == 0;
        service.Updated += _ => published.Set();
        service.Start(visible: true, enabled: false);
        service.SetEnabled(true);
        checks.Check("sonda é criada na leitura em segundo plano ao ligar",
            deferred && published.Wait(5000) && calls == 1 && factoryThread != caller, $"chamadas={calls}; thread={factoryThread}, tela={caller}");

        // The native call cannot be exercised on a different OS. Check the lifetime of its lazy owner.
        var field = typeof(MacProbe).GetField("HostPort",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
        checks.Check("Mach: sondas novas compartilham a inicialização do direito de envio",
            field?.GetValue(null) is Lazy<uint> port && !port.IsValueCreated);
    }

    // ------------------------------------------------------------------ render-status

    private static void RenderFiles(ModuleChecks checks)
    {
        var logged = 0;
        using (var service = new PcProbeService(() => new AppSettings(), readOnly: true, customReader: (_, _) => Raw(),
            readTask: _ => throw new OverflowException(), log: (_, _) => logged++))
        {
            var ok = true;
            try { for (var i = 0; i < 3; i++) ok &= service.SampleOnce(Now.AddSeconds(i)) is { CpuPercent: 20, Task: null }; }
            catch (OverflowException) { ok = false; }
            checks.Check("render-status que falha não derruba a leitura e vai ao registro uma vez só", ok && logged == 1, $"{logged} registro(s)");
        }

        HeavyTask? Task(string name, string json, out string failure)
        {
            var folder = Folder(checks, "render-" + name);
            File.WriteAllText(Path.Combine(folder, "x.json"), json);
            failure = "";
            try { return PcProbeService.ScriptTask(Now, folder); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { failure = ex.GetType().Name; return null; }
        }
        static string Json(string updated, string started, string rest) =>
            $$"""{ "state": "running", "title": "video", "updatedAt": "{{updated}}", "startedAt": "{{started}}", {{rest}} }""";
        const string fresh = "2026-12-01T09:59:50-03:00", start = "2026-12-01T09:50:00-03:00";

        var huge = Task("eta", Json(fresh, start, "\"progress\": 0, \"etaSeconds\": 1e300"), out var e1);
        checks.Check("render-status com etaSeconds 1e300: a tarefa fica, sem prazo inventado", huge is { Title: "video", Eta: null } && e1 == "", e1);
        var old = Task("ano1", Json(fresh, "0001-01-01T00:00:00+00:00", "\"progress\": 0.05"), out var e2);
        checks.Check("render-status com início no ano 1: a tarefa fica, com duração possível",
            old is { Title: "video" } && e2 == "" && Now - old.Since < TimeSpan.FromDays(31), e2);
        checks.Check("render-status com 4000% fica em 100%",
            Task("4000", Json(fresh, start, "\"progress\": 40, \"etaSeconds\": -5"), out var e3) is { Progress: 1, Eta: null } && e3 == "", e3);
        checks.Check("render-status datado no futuro é descartado",
            Task("futuro", Json("2027-06-01T00:00:00-03:00", start, "\"progress\": 0.5, \"etaSeconds\": 60"), out var e4) is null && e4 == "", e4);
        checks.Check("render-status normal segue igual: progresso, título e prazo dito pelo script",
            Task("bom", Json(fresh, start, "\"progress\": 0.5, \"etaSeconds\": 130"), out _) is
            { Kind: TaskKind.Render, Title: "video", Progress: 0.5, EtaEstimated: false, Eta: { TotalSeconds: 120 } });
        foreach (var (name, json) in new[] { ("vazio", ""), ("nulo", "null"), ("lista", "[1]"), ("texto", "\"x\""), ("quebrado", "{ \"state\": ") })
            checks.Check($"render-status {name} não derruba nada", Task(name, json, out var e) is null && e == "", e);
    }

    // ------------------------------------------------------------------ GPU

    private const string Hot = "NVIDIA GeForce RTX 4060, 99, 90, 7900, 8188, 120.5\n";

    private static void Nvidia(ModuleChecks checks)
    {
        var answer = (string?)Hot;
        var calls = 0;
        var probe = new LinuxProbe(Folder(checks, "nvidia"), () => { calls++; return answer; });
        var first = probe.ReadGpu(Now);
        answer = null;
        var failed = probe.ReadGpu(Now.AddSeconds(11));
        var row = failed is { Name: not null, UtilizationPercent: null, TempC: null, VramUsedMb: null, VramTotalMb: null, Watts: null };
        checks.Check("nvidia-smi que para de responder: a linha fica, sem nenhum número velho", first is { TempC: 90 } && row, $"{failed}");
        probe.ReadGpu(Now.AddSeconds(30));
        var waited = calls == 2;
        probe.ReadGpu(Now.AddSeconds(42));
        var retried = calls == 3;
        probe.ReadGpu(Now.AddSeconds(300));
        var backed = calls == 3;
        answer = Hot;
        var back = probe.ReadGpu(Now.AddSeconds(343));
        checks.Check("nvidia-smi: tenta de novo em 30 s e só então recua para 5 min; volta a ler quando responde",
            waited && retried && backed && calls == 4 && back is { TempC: 90 }, $"{calls} chamadas");
        answer = null;
        probe.ReadGpu(Now.AddSeconds(354));
        answer = Hot;
        checks.Check("nvidia-smi: depois de ler bem, uma falha isolada volta a esperar só 30 s",
            probe.ReadGpu(Now.AddSeconds(385)) is { TempC: 90 });
        answer = null;
        checks.Check("relógio do sistema atrasado não conserva a leitura velha", probe.ReadGpu(Now.AddHours(-5)) is { TempC: null });

        // The whole way to the alert: 90 °C once and a driver that fell never becomes "GPU quente".
        var says = (string?)Hot;
        var linux = new LinuxProbe(Folder(checks, "nvidia-alerta"), () => says, _ => null);
        using (var service = new PcProbeService(() => new AppSettings(), readOnly: true, customReader: linux.Sample))
        {
            service.SampleOnce(Now);
            says = null;
            var later = Enumerable.Range(1, 60).Select(i => service.SampleOnce(Now.AddSeconds(15 * i))).ToList();
            checks.Check("driver que cai a 90 °C não vira 'GPU quente' nem 'No limite'",
                later.All(s => s.HasGpu && s.GpuTempC is null && s.Verdict == PcVerdict.Free && s.Alerts.Count == 0));
        }

        foreach (var suspended in new[] { false, true })
        {
            var root = Folder(checks, suspended ? "alerta-nvidia-suspensa" : "alerta-nvidia-falha");
            const string power = "sys/bus/pci/devices/gpu/power/runtime_status";
            const string cpu = "sys/class/thermal/thermal_zone0/temp";
            Put(root, power, "active");
            Put(root, "sys/bus/pci/devices/gpu/vendor", "0x10de");
            Put(root, "sys/bus/pci/devices/gpu/class", "0x030200");
            Put(root, "sys/class/thermal/thermal_zone0/type", "x86_pkg_temp");
            Put(root, cpu, "105000");
            var csv = "RTX, 40, 90, 7990, 8192, 60";
            var nvidia = new LinuxProbe(root, () => csv, _ => null);
            using var service = new PcProbeService(() => new AppSettings(), readOnly: true, customReader: nvidia.Sample);
            service.SampleOnce(Now);
            var active = service.SampleOnce(Now.AddSeconds(185));
            if (suspended) Put(root, power, "suspended");
            else csv = "";
            Put(root, cpu, "indisponível");
            var lost = service.SampleOnce(Now.AddSeconds(200));
            checks.Check($"alertas ativos de CPU, GPU e VRAM somem na perda de leitura ({(suspended ? "NVIDIA suspensa" : "falha nvidia-smi")})",
                active.Alerts.Select(a => a.Key).ToHashSet().SetEquals(["cpu-temp", "gpu-temp", "vram"]) &&
                lost is { CpuTempC: null, GpuTempC: null, VramUsedMb: null, Alerts.Count: 0 },
                $"ativos={string.Join(", ", active.Alerts.Select(a => a.Key))}; depois={string.Join(", ", lost.Alerts.Select(a => a.Text))}");
        }

        string?[] hostile =
        [
            "", "\n\n", "\0\0\0", "NVIDIA-SMI has failed because it couldn't communicate with the NVIDIA driver, a, b, c, d, e\n",
            "No devices were found\n", "Unable to determine the device handle for GPU0000:01:00.0: GPU is lost.  Reboot the system to recover this GPU\n",
            "RTX, [N/A], [N/A], [N/A], [N/A], [N/A]\n", "RTX, ERR!, ERR!, ERR!, ERR!, ERR!\n", "RTX, NaN, Infinity, -1, 0, -Infinity\n",
            "RTX, 1e300, 1e300, 1e300, 1e300, 1e300\n", "RTX, 4e1 x, 0x40, --, , \n", "RTX, 42, 61, 2048, 8192, 54, 35\n", "RTX, 42, 61, 2048, 8192\n",
            ",,,,,\n", new string('A', 200_000), string.Concat(Enumerable.Repeat("a,", 100_000))
        ];
        var wrong = new List<string>();
        for (var i = 0; i < hostile.Length; i++)
        {
            try
            {
                var said = hostile[i];
                if (new LinuxProbe(Folder(checks, "nvidia-hostil"), () => said).ReadGpu(Now) is { } g) wrong.Add($"{i}: {g}");
            }
            catch (Exception ex) when (ex is not OutOfMemoryException) { wrong.Add($"{i}: {ex.GetType().Name}"); }
        }
        checks.Check($"nvidia-smi: {hostile.Length} saídas hostis não viram número nem exceção", wrong.Count == 0, string.Join(" | ", wrong));
        checks.Check("nvidia-smi: só o campo impossível é descartado",
            LinuxProbe.ParseNvidiaSmiCsv("RTX, 180, 61, 9000, 8192, 54\n") is { UtilizationPercent: null, TempC: 61, VramUsedMb: null, VramTotalMb: 8192, Watts: 54 });
    }

    private static void Gpus(ModuleChecks checks)
    {
        var root = Folder(checks, "hibrido");
        Put(root, "sys/class/drm/card0/device/gpu_busy_percent", "3\n");
        Put(root, "sys/class/drm/card0/device/hwmon/hwmon3/temp1_input", "45000\n");
        Put(root, "sys/bus/pci/devices/gpu/vendor", "0x10de\n");
        Put(root, "sys/bus/pci/devices/gpu/class", "0x030200\n");
        Put(root, "sys/bus/pci/devices/gpu/power/runtime_status", "active\n");
        Put(root, "sys/bus/pci/devices/audio/vendor", "0x10de\n");
        Put(root, "sys/bus/pci/devices/audio/class", "0x040300\n");
        Put(root, "sys/bus/pci/devices/audio/power/runtime_status", "suspended\n");
        Put(root, "sys/bus/pci/devices/amd/vendor", "0x1002\n");
        Put(root, "sys/bus/pci/devices/amd/class", "0x030000\n");
        Put(root, "sys/bus/pci/devices/amd/power/runtime_status", "suspended\n");
        Directory.CreateDirectory(Path.Combine(root, "sys", "bus", "pci", "devices", "vazio"));

        var answer = (string?)Hot;
        var calls = 0;
        var probe = new LinuxProbe(root, () => { calls++; return answer; });
        checks.Check("máquina híbrida: a NVIDIA que responde vem antes da integrada", probe.ReadGpu(Now) is { UtilizationPercent: 99, TempC: 90 });
        Put(root, "sys/bus/pci/devices/gpu/power/runtime_status", "suspended\n");
        var asleep = probe.ReadGpu(Now.AddSeconds(11));
        var soon = probe.ReadGpu(Now.AddSeconds(60));
        checks.Check("placa NVIDIA suspensa não é acordada: nvidia-smi não roda e a leitura é da integrada",
            calls == 1 && asleep is { UtilizationPercent: 3, TempC: 45 } && soon is { UtilizationPercent: 3 }, $"{calls} chamada(s)");
        Put(root, "sys/bus/pci/devices/gpu/power/runtime_status", "active\n");
        checks.Check("placa NVIDIA que acorda volta a ser lida", probe.ReadGpu(Now.AddSeconds(62)) is { UtilizationPercent: 99 } && calls == 2);
        answer = null;
        checks.Check("nvidia-smi que falha: a leitura passa a ser a da integrada", probe.ReadGpu(Now.AddSeconds(80)) is { UtilizationPercent: 3 });
        Put(root, "sys/bus/pci/devices/gpu/power/runtime_status", "unsupported\n");
        answer = Hot;
        checks.Check("placa sem gestão de energia ('unsupported') é lida", new LinuxProbe(root, () => Hot).ReadGpu(Now) is { UtilizationPercent: 99 });
        checks.Check("só a integrada, sem nvidia-smi: leitura do DRM", new LinuxProbe(root).ReadGpu(Now) is { UtilizationPercent: 3, TempC: 45 });
        Put(root, "sys/class/drm/card0/device/gpu_busy_percent", "lixo\n");
        Put(root, "sys/class/drm/card0/device/hwmon/hwmon3/temp1_input", "999999999\n");
        checks.Check("DRM com lixo não vira GPU", new LinuxProbe(root).ReadGpu(Now) is null);
    }

    // ------------------------------------------------------------------ disks

    private static void Mounts(ModuleChecks checks)
    {
        static string Chosen(string more) => string.Join(" ", LinuxProbe.SelectPrimaryMounts(
            LinuxProbe.ParseProcMounts("/dev/nvme0n1p2 / ext4 rw 0 0\n" + more)).Select(m => m.Label + "=" + m.MountPoint));
        void Is(string name, string more, string expected) => checks.Check("discos: " + name, Chosen(more) == expected, Chosen(more));

        Is("partição de inicialização em /efi não toma o lugar do HD",
            "/dev/nvme0n1p1 /efi vfat rw 0 0\n/dev/sda1 /mnt/jogos ext4 rw 0 0\n", "/=/ jogos=/mnt/jogos");
        Is("camada overlay de contêiner não é disco",
            "overlay /opt/pods/a/merged overlay rw 0 0\n/dev/sda1 /mnt/jogos ext4 rw 0 0\n", "/=/ jogos=/mnt/jogos");
        Is("pasta do podman não é disco",
            "/dev/sdc1 /var/lib/containers/storage/overlay xfs rw 0 0\n/dev/sda1 /mnt/jogos ext4 rw 0 0\n", "/=/ jogos=/mnt/jogos");
        Is("HD externo em /run/media aparece", "/dev/sdb1 /run/media/pessoa/HD exfat rw 0 0\n", "/=/ HD=/run/media/pessoa/HD");
        Is("/run/media vale como /media: um disco fixo vem antes",
            "/dev/sdb1 /run/media/a exfat rw 0 0\n/dev/sdc1 /srv/dados-da-casa ext4 rw 0 0\n", "/=/ dados=/srv/dados-da-casa");
        Is("o resto de /run segue fora", "/dev/sdb1 /run/mediateca ext4 rw 0 0\n/dev/sdc1 /run/user/1000/x fuseblk rw 0 0\n", "/=/");
        Is("pasta inteira: /dev não exclui /devel", "/dev/sdb1 /devel ext4 rw 0 0\n", "/=/ devel=/devel");
        Is("linhas hostis são ignoradas", "\n \nsó-um\n/dev/sdb1 /mnt/x\n/dev/sdb1 /boot/efi vfat rw\n\0\0 \0 \0\n", "/=/");
        checks.Check("discos: a raiz overlay do contêiner aparece",
            LinuxProbe.SelectPrimaryMounts(LinuxProbe.ParseProcMounts("overlay / overlay rw 0 0\n")) is [{ MountPoint: "/" }]);

        checks.Check("discos: um erro inesperado do sistema é só um disco a menos",
            new LinuxProbe(Folder(checks, "disco-erro"), () => null, _ => throw new InvalidOperationException()).ReadDisks(Now).Count == 0);

        // A disk that stopped answering: statvfs never comes back.
        var root = Folder(checks, "disco-preso");
        Put(root, "proc/mounts", "/dev/sda2 / ext4 rw 0 0\n/dev/sdb1 /mnt/preso fuseblk rw 0 0\n");
        Put(root, "proc/stat", "cpu 1 1 1 1\n");
        Put(root, "proc/meminfo", "MemTotal: 16777216 kB\nMemAvailable: 8388608 kB\n");
        using var release = new ManualResetEventSlim();
        var asked = 0;
        var probe = new LinuxProbe(root, () => null, mount =>
        {
            if (mount == "/") return (100, 40);
            Interlocked.Increment(ref asked);
            release.Wait(6000);
            return (50, 5);
        }, spaceTimeoutMs: 300);
        var clock = Stopwatch.StartNew();
        var first = probe.Sample(Now);
        var second = probe.Sample(Now.AddSeconds(20));
        var ms = clock.ElapsedMilliseconds;
        checks.Check("disco que parou de responder não prende a leitura nem junta pedidos",
            ms < 2500 && asked == 1 && first.Disks is [{ Letter: "/", FreeGb: 40 }] && second is { RamTotalGb: 16, Disks: [{ Letter: "/" }] },
            $"{ms} ms, {asked} pedido(s)");
        release.Set();
        for (var i = 0; i < 100 && probe.Sample(Now.AddSeconds(40 + 20 * i)).Disks.Count < 2; i++) Thread.Sleep(20);
        checks.Check("disco que volta a responder volta ao cartão", probe.Sample(Now.AddHours(2)).Disks is [_, { Letter: "preso", FreeGb: 5 }]);
    }

    private static void RootDiskUnavailable(ModuleChecks checks)
    {
        var root = Folder(checks, "raiz-presa");
        Put(root, "proc/mounts", "/dev/sda2 / ext4 rw 0 0\n/dev/sdb1 /mnt/hd ext4 rw 0 0\n");
        var slow = false;
        var free = 5;
        using var release = new ManualResetEventSlim();
        using var returned = new ManualResetEventSlim();
        var probe = new LinuxProbe(root, () => null, mount =>
        {
            if (mount != "/") return (200, 1);
            if (slow)
            {
                release.Wait(6000);
                returned.Set();
            }
            return (100, free);
        }, spaceTimeoutMs: 200);
        using var service = new PcProbeService(() => new AppSettings { PcDiskFreeGb = 10 }, readOnly: true, customReader: probe.Sample);
        var first = service.SampleOnce(Now, false);
        slow = true;
        var lost = service.SampleOnce(Now.AddSeconds(18), false);
        slow = false;
        free = 50;
        release.Set();
        returned.Wait(3000);
        var back = service.SampleOnce(Now.AddSeconds(19), false);
        // The statvfs worker may finish just after it signals that the simulated call returned.
        for (var i = 0; back.Disks.Count == 0 && i < 50; i++)
        {
            Thread.Sleep(10);
            back = service.SampleOnce(Now.AddSeconds(19), false);
        }
        checks.Check("raiz com alerta que deixa de responder não promove o HD e reaparece antes do cache de 15 s",
            first.Disks is [{ Letter: "/" }, { Letter: "hd" }] && first.Alerts.Any(a => a.Key == "disk") &&
            lost.Disks.Count == 0 && lost.Alerts.All(a => a.Key != "disk") &&
            back.Disks is [{ Letter: "/", FreeGb: 50 }, { Letter: "hd" }],
            $"sem raiz={string.Join(", ", lost.Disks.Select(d => d.Letter))}; voltou={back.Disks.Count}");

        checks.Check("raiz continua sendo o primeiro disco quando não consta na lista de montagens",
            LinuxProbe.SelectPrimaryMounts(LinuxProbe.ParseProcMounts("/dev/sdb1 /mnt/hd ext4 rw 0 0\n"))
                is [{ MountPoint: "/" }, { MountPoint: "/mnt/hd" }]);

        var extraRoot = Folder(checks, "hd-intermitente");
        Put(extraRoot, "proc/mounts", "/dev/sda2 / ext4 rw 0 0\n/dev/sdb1 /mnt/hd ext4 rw 0 0\n");
        var hasExtra = false;
        var extra = new LinuxProbe(extraRoot, () => null, mount => mount == "/" ? (100, 50) : hasExtra ? (200, 1) : null);
        var partial = extra.ReadDisks(Now);
        hasExtra = true;
        checks.Check("raiz sem HD secundário não guarda resultado parcial por 15 s",
            partial is [{ Letter: "/" }] && extra.ReadDisks(Now.AddSeconds(1)) is [{ Letter: "/" }, { Letter: "hd" }]);
    }

    private static void StalledMountsAreBounded(ModuleChecks checks)
    {
        using var release = new ManualResetEventSlim();
        var asked = 0;
        (double, double)? Space(string mount)
        {
            if (mount == "/") return (100, 50);
            Interlocked.Increment(ref asked);
            release.Wait(10000);
            return (200, 100);
        }

        try
        {
            var root = Folder(checks, "limite-discos");
            var shared = false;
            for (var i = 0; i < 5; i++)
            {
                Put(root, "proc/mounts", $"/dev/sda2 / ext4 rw 0 0\n/dev/sdb1 /mnt/hd{i} ext4 rw 0 0\n");
                var probe = new LinuxProbe(root, () => null, Space, spaceTimeoutMs: 250);
                probe.ReadDisks(Now);
                if (i != 0) continue;
                new LinuxProbe(root, () => null, Space, spaceTimeoutMs: 250).ReadDisks(Now);
                shared = Volatile.Read(ref asked) == 1;
            }
            var other = new LinuxProbe(Folder(checks, "raiz-com-discos-presos"), () => null, Space);
            var count = Volatile.Read(ref asked);
            checks.Check("sondas novas compartilham statvfs em curso, com teto e uma vaga para a raiz",
                shared && count == 3 && other.ReadDisks(Now) is [{ Letter: "/" }], $"{count} pedidos secundários");
        }
        finally { release.Set(); }
    }

    // ------------------------------------------------------------------ sensors and title

    private static void Sensors(ModuleChecks checks)
    {
        var root = Folder(checks, "sensores");
        const string thermal = "sys/class/thermal/";
        Put(root, thermal + "thermal_zone0/type", "acpitz\n");
        Put(root, thermal + "thermal_zone0/temp", "41000\n");
        Put(root, thermal + "thermal_zone1/type", "x86_pkg_temp\n");
        Put(root, thermal + "thermal_zone1/temp", "63000\n");
        Put(root, thermal + "thermal_zone2/type", "TCPU\n");
        Put(root, thermal + "thermal_zone2/temp", "64000\n");
        // Any zone that fails in the reading, wherever it comes in the list (IOException, as ENODATA gives).
        foreach (var broken in new[] { "thermal_zone0", "thermal_zone2" })
        {
            using var held = new FileStream(Path.Combine(root, thermal + broken + "/temp"), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            var temp = new LinuxProbe(root).ReadCpuTemp(Now);
            checks.Check($"sensores: {broken} que falha não leva as outras zonas", temp is 63, $"{temp}");
        }

        var hwmon = Folder(checks, "sensores-hwmon");
        Put(hwmon, "sys/class/hwmon/hwmon0/name", "coretemp\n");
        Put(hwmon, "sys/class/hwmon/hwmon0/temp1_input", "70000\n");
        Put(hwmon, "sys/class/hwmon/hwmon1/name", "k10temp\n");
        Put(hwmon, "sys/class/hwmon/hwmon1/temp1_input", "55000\n");
        Put(hwmon, "sys/class/hwmon/hwmon2/name", "nvme\n");
        Put(hwmon, "sys/class/hwmon/hwmon2/temp1_input", "33000\n");
        var late = new LinuxProbe(hwmon);
        using (new FileStream(Path.Combine(hwmon, "sys/class/hwmon/hwmon0/temp1_input"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var temp = new LinuxProbe(hwmon).ReadCpuTemp(Now);
            checks.Check("sensores: um hwmon que falha não leva os outros", temp is 55, $"{temp}");
        }
        checks.Check("sensores: o hwmon preferido vem antes", late.ReadCpuTemp(Now) is 70);

        checks.Check("zona gpu-core-thermal é da GPU", LinuxProbe.ThermalPriority("gpu-core-thermal") < 0);
        checks.Check("zona soc-thermal e zonas de CPU numeradas são aceitas",
            new[] { "soc-thermal", "soc_thermal", "CPU-1-0-thermal", "bigcore0-thermal" }.All(type => LinuxProbe.ThermalPriority(type) >= 0));

        var other = Folder(checks, "sensores-outros");
        Put(other, thermal + "thermal_zone0/type", "iwlwifi_1\n");
        Put(other, thermal + "thermal_zone0/temp", "44000\n");
        Put(other, thermal + "thermal_zone1/type", "BAT0\n");
        Put(other, thermal + "thermal_zone1/temp", "30000\n");
        Put(other, thermal + "thermal_zone2/type", "gpu-thermal\n");
        Put(other, thermal + "thermal_zone2/temp", "52000\n");
        var probe = new LinuxProbe(other);
        checks.Check("sensores: Wi-Fi, bateria e GPU não valem como temperatura da CPU", probe.ReadCpuTemp(Now) is null);
        Put(other, thermal + "thermal_zone3/type", "cpu0-thermal\n");
        Put(other, thermal + "thermal_zone3/temp", "48000\n");
        checks.Check("sensores: zona de CPU que aparece depois é achada em 5 min (e 'cpu0-thermal' é de CPU)",
            probe.ReadCpuTemp(Now.AddMinutes(1)) is null && probe.ReadCpuTemp(Now.AddMinutes(6)) is 48);
        foreach (var junk in new[] { "", "\0\0", "NaN", "-274000", "1e300", "999999" })
        {
            Put(other, thermal + "thermal_zone3/temp", junk);
            checks.Check($"sensores: temperatura '{junk.Replace('\0', '0')}' não vira número", probe.ReadCpuTemp(Now.AddMinutes(7)) is null);
        }
    }

    private static void Titles(ModuleChecks checks)
    {
        string? Model(string vendor, string family, string product)
        {
            var root = Folder(checks, "dmi-" + (vendor + family + product).GetHashCode().ToString("x", CultureInfo.InvariantCulture));
            Put(root, "sys/devices/virtual/dmi/id/sys_vendor", vendor + "\n");
            Put(root, "sys/devices/virtual/dmi/id/product_family", family + "\n");
            Put(root, "sys/devices/virtual/dmi/id/product_name", product + "\n");
            return LinuxProbe.ReadHardwareModel(root);
        }
        void Is(string vendor, string family, string product, string? expected)
        {
            var got = Model(vendor, family, product);
            checks.Check($"título: {vendor} / {family} / {product} = {expected ?? "Computador"}", got == expected, got);
        }
        Is("LENOVO", "ThinkPad T14 Gen 3", "21AH00BPUS", "ThinkPad T14");
        Is("LENOVO", "IdeaPad 5 15ALC05", "82LN", "IdeaPad 5");
        Is("LENOVO", "", "21AH00BPUS", null);
        Is("LENOVO", "None", "82LN", null);
        foreach (var blank in new[] { "None", "Not Specified", "Not Applicable", "Unknown", "Undefined", "Type1Family", "type1productconfigid" })
            Is("Outra", blank, blank, null);
        Is("Acer", "Nitro V 15", "ANV15-51", "Nitro V15");
        Is("Framework", "Um nome comprido demais", "Laptop 13", "Laptop 13");
    }

    // ------------------------------------------------------------------ card

    private static void Unread(ModuleChecks checks)
    {
        using var service = new PcProbeService(() => new AppSettings(), readOnly: true, customReader: (_, _) => new RawReading(null, null, null, null, null, null, []));
        var none = service.SampleOnce(Now);
        var card = new ComputadorCard();
        card.SetSnapshot(none);
        var tip = card.Details(Now) ?? "";
        checks.Check("sem CPU e sem RAM o cartão não afirma 'Livre' em lugar nenhum",
            tip.StartsWith("Computador · Sem leitura", StringComparison.Ordinal) && !tip.Contains("Livre") && !tip.Contains("Recursos de sobra") &&
            ComputadorCard.StatusText(none) == "Sem leitura" && ComputadorCard.StatusColor(none) == Look.TextFaint &&
            ComputadorCard.ResourceSummary(none) == "leitura indisponível" && card.Halo is null, tip);
        var free = PcSamples.Free(Now);
        card.SetSnapshot(free);
        tip = card.Details(Now) ?? "";
        checks.Check("com leitura, estado, cor e conselho seguem os do Windows",
            tip.StartsWith("Computador · Livre" + Environment.NewLine + free.Advice, StringComparison.Ordinal) &&
            ComputadorCard.StatusText(free) == "Livre" && ComputadorCard.StatusColor(free) == Look.Green);
        PcAlert[] hot = [new("gpu-temp", "GPU quente", "GPU em 90°C")];
        checks.Check("sem CPU e sem RAM, um alerta lido de verdade segue no estado",
            ComputadorCard.StatusText(none with { Alerts = hot, Verdict = PcVerdict.Limit }) == "No limite");

        // The drawing itself: with no reading there is nothing green in the picture that the "Lendo" one does not have.
        if (checks.Sample is not { } sample) return;
        var painted = new ComputadorCard();
        painted.Configure(PcMachineName.DefaultTitle, true, new PcLimits(85, 97, 90, 50));
        byte[] Pixels(PcSnapshot? pc)
        {
            painted.SetSnapshot(pc);
            using var picture = checks.Panel(sample, [painted]);
            return SelfTest.Pixels(picture);
        }
        // The label too: whatever the rule made of zeros, the picture is the same.
        checks.Check("desenho: sem leitura, nenhuma palavra nem cor vem do veredito",
            Pixels(none).AsSpan().SequenceEqual(Pixels(none with { Verdict = PcVerdict.Busy })));
        int Green(PcSnapshot? pc)
        {
            var pixels = Pixels(pc);
            // Compare in BGRA order on every backend. The normal indicator has blue=170,
            // so a blue<160 test would only find partly covered antialiased edge pixels.
            var green = Look.Green;
            var count = 0;
            for (var i = 0; i < pixels.Length; i += 4)
                if (Math.Abs(pixels[i] - green.B) <= 12 && Math.Abs(pixels[i + 1] - green.G) <= 12
                    && Math.Abs(pixels[i + 2] - green.R) <= 12) count++;
            return count;
        }
        var (loading, unread, calm) = (Green(null), Green(none), Green(free));
        checks.Check("desenho: sem leitura, ponto e círculo não são verdes", unread == loading && calm > loading + 20, $"lendo={loading} sem leitura={unread} livre={calm}");
    }

    // ------------------------------------------------------------------ the command itself

    private static void HostileTool(ModuleChecks checks)
    {
        if (!OperatingSystem.IsLinux()) return;
        GpuReading? Read(string name, string script, out long ms, out long grown)
        {
            var root = Folder(checks, "ferramenta-" + name);
            Put(root, "usr/bin/nvidia-smi", "#!/bin/sh\n" + script + "\n");
            File.SetUnixFileMode(Path.Combine(root, "usr/bin/nvidia-smi"), (UnixFileMode)Convert.ToInt32("755", 8));
            var before = GC.GetTotalAllocatedBytes();
            var clock = Stopwatch.StartNew();
            var gpu = new LinuxProbe(root).ReadGpu(Now);
            ms = clock.ElapsedMilliseconds;
            grown = GC.GetTotalAllocatedBytes() - before;
            return gpu;
        }
        checks.Check("nvidia-smi de faz de conta que responde é lido",
            Read("boa", "echo 'RTX, 42, 61, 2048, 8192, 54.35'", out _, out _) is { UtilizationPercent: 42, TempC: 61 });
        checks.Check("nvidia-smi que sai com 9 não é leitura", Read("nove", "echo 'RTX, 42, 61, 2048, 8192, 54.35'; exit 9", out _, out _) is null);
        checks.Check("nvidia-smi preso volta no limite", Read("presa", "sleep 20", out var slow, out _) is null && slow < 3500, $"{slow} ms");
        checks.Check("nvidia-smi que não para de escrever é cortado sem encher a memória",
            Read("enxurrada", "exec yes 'RTX, 42, 61, 2048, 8192, 54.35'", out var flood, out var memory) is null && memory < 16 << 20,
            $"{flood} ms, {memory / 1024} KB");
        checks.Check("nvidia-smi que não é executável não derruba", Read("binaria", "\0\u0001", out _, out _) is null);
    }
}
