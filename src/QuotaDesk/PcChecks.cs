using System.Drawing.Imaging;

namespace AIUsageMonitor;

/// <summary>
/// --selftest-pc: the rules that decide what the user is told (alerts, render detection, remaining time) run against
/// scripted readings, then one live reading of this computer is listed so its numbers can be compared with Task
/// Manager. The live part only fails when a reading every Windows PC must have is missing.
/// </summary>
internal static class PcChecks
{
    internal static void CheckPreferences(Action<string, bool> check)
    {
        var fresh = new AppSettings();
        check("PC novo segue o equipamento e os atalhos disponíveis", fresh.PcDisks is null && fresh.PcHiddenDisks is null && fresh.PcShortcuts is null);
        check("um SSD sem C ou E", PcHardware.Order(["F"], null, "F").SequenceEqual(["F"]));
        check("Windows em D vem antes do segundo disco C", PcHardware.Order(["C", "D"], null, "D").SequenceEqual(["D", "C"]));
        check("o padrão C antigo descobre os demais discos", PcHardware.Order(["Z", "C", "D"], "C", "C").SequenceEqual(["C", "D", "Z"]));
        check("a ordem salva vem primeiro, sem duplicatas nem discos ausentes",
            PcHardware.Order(["E", "D", "C", "G"], "e:,E, X, D:\\, lixo", "C").SequenceEqual(["E", "D", "C", "G"]));
        check("sem unidade pronta não se inventa uma letra", PcHardware.Order([], "E,C", "C").Length == 0);
        check("unidade oculta não recebe o alerta principal", PcHardware.Visible(["D", "C", "F"], ["D"]).SequenceEqual(["C", "F"]));
        check("se a única unidade marcada sair, o cartão continua útil", PcHardware.Visible(["C"], ["C"]).SequenceEqual(["C"]));
        check("quando a unidade volta, a escolha volta junto", PcHardware.Visible(["C", "F"], ["C"]).SequenceEqual(["F"]));
        check("sem RustDesk o cartão oferece quatro ações locais", PcActions.Visible(null, false).SequenceEqual(["Limpar", "Sistema", "Processos", "Otimizar"]));
        check("RustDesk acrescenta Remoto sem tomar o lugar de Processos",
            PcActions.Visible(null, true).SequenceEqual(["Limpar", "Sistema", "Processos", "Otimizar", RemotePc.Label]));
        var custom = new[] { "Telas", RemotePc.Label, "Desktop", "Telas", "inválido", "Processos" };
        check("atalhos escolhidos em ordem e sem repetição", PcActions.Visible(custom, true).SequenceEqual(["Telas", RemotePc.Label, "Desktop", "Processos"]));
        check("Remoto só aparece se puder abrir", PcActions.Visible(custom, false).SequenceEqual(["Telas", "Desktop", "Processos"]));
        check("é possível deixar o cartão sem atalhos", PcActions.Visible([], true).Length == 0);

        var settings = new AppSettings { PcName = "Meu PC", PcDisks = "F,D", PcHiddenDisks = ["D"], PcShortcuts = ["Desktop", "Sistema"] };
        var copy = System.Text.Json.JsonSerializer.Deserialize<AppSettings>(System.Text.Json.JsonSerializer.Serialize(settings))!;
        check("nome, discos e atalhos sobrevivem ao carregamento", copy.PcName == "Meu PC" && copy.PcDisks == "F,D"
            && copy.PcHiddenDisks?.SequenceEqual(["D"]) == true && copy.PcShortcuts?.SequenceEqual(["Desktop", "Sistema"]) == true);

        var limits = new PcLimits(85, 97, 90, 50);
        var watch = new PcAlerts();
        var at = DateTimeOffset.UnixEpoch;
        DiskReading Low(string id) => new(id, 500, 10, null, null, null);
        watch.Update(limits, null, null, 20, null, [Low("D")], at, out _);
        check("desconectar a unidade com aviso não deixa alerta órfão", watch.Update(limits, null, null, 20, null, [], at.AddSeconds(1), out _).Count == 0);
        watch.Update(limits, null, null, 20, null, [Low("F")], at.AddSeconds(2), out var notices);
        check("um alerta em D não bloqueia o da nova unidade principal F", notices.Count == 1 && notices[0].Text.StartsWith("F:"));
        watch.Update(limits, null, null, 20, null, [Low("D")], at.AddSeconds(3), out notices);
        check("reconectar não repete o aviso da mesma unidade", notices.Count == 0);
    }

    public static string Run(string folder)
    {
        var log = new List<string>();
        var passed = 0;
        var total = 0;
        void Check(string name, bool ok, string detail = "")
        {
            total++;
            if (ok) passed++;
            log.Add($"{(ok ? "ok  " : "FAIL")} {name}{(detail.Length > 0 ? " — " + detail : "")}");
        }

        CheckPreferences((name, ok) => Check(name, ok));

        var t0 = new DateTimeOffset(2026, 11, 13, 10, 0, 0, TimeSpan.FromHours(-3));
        var limits = new PcLimits(85, 97, 90, 50);
        List<DiskReading> Disks(double freeE) => [new("E", 931, freeE, 0, 0, 0), new("C", 476, 120, 0, 0, 0)];

        // ---- alerts: sustained, once per episode, cooldown
        var alerts = new PcAlerts();
        var active = alerts.Update(limits, 80, 88, 50, 20, Disks(600), t0, out var notify);
        Check("pico de temperatura não alerta na hora", active.Count == 0 && notify.Count == 0);
        active = alerts.Update(limits, 80, 88, 50, 20, Disks(600), t0.AddSeconds(90), out notify);
        Check("GPU quente por 90 s ainda não alerta", active.Count == 0);
        active = alerts.Update(limits, 80, 88, 50, 20, Disks(600), t0.AddSeconds(125), out notify);
        Check("GPU quente por 2 min alerta uma vez", active.Any(a => a.Key == "gpu-temp") && notify.Count == 1);
        active = alerts.Update(limits, 80, 89, 50, 20, Disks(600), t0.AddSeconds(300), out notify);
        Check("mesmo episódio não avisa de novo", active.Count == 1 && notify.Count == 0);
        active = alerts.Update(limits, 80, 70, 50, 20, Disks(600), t0.AddSeconds(310), out notify);
        Check("queda breve mantém o alerta visível (sem piscar)", active.Count == 1 && notify.Count == 0);
        active = alerts.Update(limits, 80, 70, 50, 20, Disks(600), t0.AddSeconds(380), out notify);
        Check("alerta some depois de 1 min normal", active.Count == 0);
        alerts.Update(limits, 80, 90, 50, 20, Disks(600), t0.AddSeconds(400), out _);
        active = alerts.Update(limits, 80, 90, 50, 20, Disks(600), t0.AddSeconds(530), out notify);
        Check("novo episódio dentro de 30 min aparece mas não notifica", active.Count == 1 && notify.Count == 0);
        active = alerts.Update(limits, 80, 60, 50, 20, Disks(40), t0.AddSeconds(540), out notify);
        Check("pouco espaço no disco principal alerta na hora", notify.Any(a => a.Key == "disk"), notify.FirstOrDefault(a => a.Key == "disk")?.Text ?? "");
        var second = new PcAlerts();
        second.Update(limits, 80, 60, 95, 20, Disks(600), t0, out _);
        active = second.Update(limits, 80, 60, 95, 20, Disks(600), t0.AddSeconds(121), out notify);
        Check("RAM a 95% por 2 min alerta", notify.Any(a => a.Key == "ram"));
        Check("temperatura sem leitura nunca alerta", new PcAlerts().Update(limits, null, null, 10, null, Disks(600), t0.AddHours(1), out _).Count == 0);

        // ---- render detection
        static ProcInfo P(int pid, int parent, string name, double cpu, long create = 0, string? cmd = null) => new(pid, parent, name, cpu, 100, create == 0 ? pid : create, cmd);
        var none = new Dictionary<int, double>();
        var idle = new List<ProcInfo> { P(4, 0, "System", 0.1), P(100, 4, "explorer", 0.5), P(200, 100, "chrome", 3) };
        var watch = new RenderWatch();
        Check("máquina parada: nenhuma tarefa", watch.Update(idle, 0, 5, none, t0, out _) is null);
        var withFfmpeg = new List<ProcInfo>(idle) { P(300, 100, "claude", 1), P(310, 300, "node", 2), P(320, 310, "cmd", 0), P(330, 320, "ffmpeg", 38) };
        Check("ffmpeg em uma única leitura não conta (sondagem rápida)", watch.Update(withFfmpeg, 0, 5, none, t0.AddSeconds(5), out _) is null);
        var task = watch.Update(withFfmpeg, 0, 5, none, t0.AddSeconds(10), out _);
        Check("ffmpeg em duas leituras = renderizando", task is { Kind: TaskKind.Render, Process: "ffmpeg" }, task?.Line ?? "nada");
        Check("origem pela árvore de processos", task?.Origin == "Claude Code", task?.Origin ?? "sem origem");
        var headless = new List<ProcInfo>(idle) { P(300, 100, "claude", 1), P(340, 300, "chrome-headless-shell", 30), P(341, 340, "chrome-headless-shell", 20) };
        task = watch.Update(headless, 0, 5, none, t0.AddSeconds(20), out var finished);
        Check("troca de ffmpeg para Chrome headless é o mesmo trabalho", task is { Process: "Chrome headless" } && task.Since == t0.AddSeconds(10) && finished is null, task?.Line ?? "nada");
        task = watch.Update(idle, 0, 5, none, t0.AddSeconds(40), out finished);
        Check("pausa curta entre etapas não encerra", task is not null && finished is null);
        task = watch.Update(idle, 0, 5, none, t0.AddSeconds(70), out finished);
        Check("sem a ferramenta por 25 s: não encerra antes de durar 45 s com aviso", task is null && finished is null);

        var longRun = new RenderWatch();
        longRun.Update(withFfmpeg, 0, 5, none, t0, out _);
        longRun.Update(withFfmpeg, 0, 5, none, t0.AddSeconds(5), out _);
        longRun.Update(withFfmpeg, 0, 5, none, t0.AddMinutes(3), out _);
        task = longRun.Update(idle, 0, 5, none, t0.AddMinutes(3).AddSeconds(30), out finished);
        Check("render de 3 min que termina gera aviso de conclusão", task is null && finished is { Process: "ffmpeg" });

        var studio = new RenderWatch();
        var imageio = new List<ProcInfo>(idle) { P(350, 100, "python", 45), P(351, 350, "ffmpeg-win-x86_64-v7.1", 6) };
        studio.Update(imageio, 1, 20, none, t0, out _);
        task = studio.Update(imageio, 1, 20, none, t0.AddSeconds(5), out _);
        Check("ffmpeg do imageio é reconhecido", task is { Kind: TaskKind.Render, Process: "ffmpeg" }, task?.Line ?? "nada");

        var editor = new RenderWatch();
        var resolve = new List<ProcInfo>(idle) { P(400, 100, "Resolve", 12) };
        Check("editor aberto sem codificador não é exportação", editor.Update(resolve, 0, 30, none, t0, out _) is null);
        editor.Update(resolve, 1, 60, none, t0.AddSeconds(5), out _);
        task = editor.Update(resolve, 1, 60, none, t0.AddSeconds(10), out _);
        Check("editor + sessão NVENC = exportando", task is { Kind: TaskKind.Export, Process: "DaVinci Resolve" }, task?.Line ?? "nada");

        var heavy = new RenderWatch();
        var python = new List<ProcInfo>(idle) { P(500, 100, "python", 55) };
        Check("processo pesado por menos de 1 min não aparece", heavy.Update(python, 0, 5, none, t0, out _) is null && heavy.Update(python, 0, 5, none, t0.AddSeconds(40), out _) is null);
        task = heavy.Update(python, 0, 5, none, t0.AddSeconds(65), out _);
        Check("processo pesado por 1 min = carga pesada (sem chamar de render)", task is { Kind: TaskKind.Heavy, Label: "Carga pesada" }, task?.Line ?? "nada");

        var automation = new RenderWatch();
        var browser = new List<ProcInfo>(idle) { P(600, 100, "chrome", 1, cmd: "chrome.exe --headless --remote-debugging-port=9222") };
        automation.Update(browser, 0, 5, none, t0, out _);
        Check("Chrome headless parado (automação) não é render", automation.Update(browser, 0, 5, none, t0.AddSeconds(5), out _) is null);
        var blender = new RenderWatch();
        var background = new List<ProcInfo>(idle) { P(700, 100, "blender", 60, cmd: "blender.exe -b cena.blend -a") };
        blender.Update(background, 0, 5, none, t0, out _);
        Check("Blender em segundo plano (-b) = renderizando", blender.Update(background, 0, 5, none, t0.AddSeconds(5), out _) is { Kind: TaskKind.Render, Process: "Blender" });

        // ---- progress reported by scripts
        var status = Path.Combine(folder, "selftest-render-status");
        try
        {
            if (Directory.Exists(status)) Directory.Delete(status, true);
            Check("--render-status grava o arquivo", RenderStatus.Write(["--render-status", "teste 1", "25%", "Exemplo A · Exemplo"], status) == 0 &&
                File.Exists(Path.Combine(status, "teste-1.json")));
            var (running, ended) = RenderStatus.Scan(DateTimeOffset.Now, status);
            Check("leitura do progresso", running is { Progress: 0.25, Title: "Exemplo A · Exemplo" } && ended.Count == 0, $"{running?.Progress}");
            Check("valor inválido é recusado", RenderStatus.Write(["--render-status", "teste 1", "abc"], status) == 2);
            RenderStatus.Write(["--render-status", "teste 1", "done"], status);
            (running, ended) = RenderStatus.Scan(DateTimeOffset.Now, status);
            Check("done encerra e avisa uma vez", running is null && ended.Count == 1 && RenderStatus.Scan(DateTimeOffset.Now, status).Ended.Count == 0);

            // a file that did not change is not opened again; one written again is read on the next look.
            RenderStatus.Write(["--render-status", "teste 2", "40%", "Outro"], status);
            foreach (var file in Directory.GetFiles(status, "*.json")) File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddSeconds(-30));
            var reads = RenderStatus.Reads;
            var look1 = RenderStatus.Scan(DateTimeOffset.Now, status);
            var look2 = RenderStatus.Scan(DateTimeOffset.Now, status);
            Check("progresso parado: cada arquivo é aberto uma vez só", RenderStatus.Reads == reads + 2 && look1.Active is { Progress: 0.4, Title: "Outro" } && ReferenceEquals(look1.Active, look2.Active)
                && look1.Ended.Count == 0 && look2.Ended.Count == 0, $"{RenderStatus.Reads - reads}");
            RenderStatus.Write(["--render-status", "teste 2", "75%"], status);
            Check("progresso regravado aparece na leitura seguinte", RenderStatus.Scan(DateTimeOffset.Now, status).Active is { Progress: 0.75, Title: "Outro" });
            RenderStatus.Write(["--render-status", "teste 2", "done"], status);
            var look3 = RenderStatus.Scan(DateTimeOffset.Now, status);
            Check("fim regravado encerra e avisa uma vez", look3.Active is null && look3.Ended.Count == 1 && RenderStatus.Scan(DateTimeOffset.Now, status).Ended.Count == 0);
        }
        finally { try { if (Directory.Exists(status)) Directory.Delete(status, true); } catch (IOException) { } }

        // the server room's window glass, read straight from the pixels, is the rectangle GetPixel found.
        Check("vidro da sala do computador: leitura direta dá o mesmo retângulo", PcPaint.GlassCheck() is not { } glass || glass.Fast == glass.Slow && !glass.Fast.IsEmpty,
            PcPaint.GlassCheck() is { } seen ? $"{seen.Fast} / {seen.Slow}" : "sem arte");

        var entry = new RenderStatus.Entry { Progress = 0.25, StartedAt = t0, UpdatedAt = t0.AddMinutes(5) };
        var (eta, estimated) = RenderStatus.Eta(entry, t0.AddMinutes(5));
        Check("25% em 5 min → faltam ~15 min (estimado pelo progresso)", estimated && eta is { } e1 && Math.Abs(e1.TotalMinutes - 15) < 0.01, eta?.ToString() ?? "null");
        Check("abaixo de 5% não estima", RenderStatus.Eta(new RenderStatus.Entry { Progress = 0.02, StartedAt = t0, UpdatedAt = t0.AddMinutes(1) }, t0.AddMinutes(1)).Eta is null);
        (eta, estimated) = RenderStatus.Eta(new RenderStatus.Entry { Progress = 0.5, EtaSeconds = 120, StartedAt = t0, UpdatedAt = t0.AddMinutes(5) }, t0.AddMinutes(5).AddSeconds(20));
        Check("tempo informado pelo script tem prioridade", !estimated && eta is { } e2 && Math.Abs(e2.TotalSeconds - 100) < 0.01);

        // ---- verdict
        Check("veredito livre", PcSnapshot.Judge(12, 5, 40, null, []) == PcVerdict.Free);
        Check("veredito ocupado", PcSnapshot.Judge(62, 5, 40, null, []) == PcVerdict.Busy);
        Check("veredito renderizando", PcSnapshot.Judge(62, 5, 40, new HeavyTask(TaskKind.Render, "Renderizando", "ffmpeg", null, t0), []) == PcVerdict.Rendering);
        Check("veredito no limite", PcSnapshot.Judge(62, 5, 93, null, []) == PcVerdict.Limit);
        Check("CPU a 100% durante render continua 'renderizando'", PcSnapshot.Judge(100, 5, 40, new HeavyTask(TaskKind.Render, "Renderizando", "ffmpeg", null, t0), []) == PcVerdict.Rendering);
        Check("CPU a 100% sem render = no limite", PcSnapshot.Judge(100, 5, 40, null, []) == PcVerdict.Limit);
        var hot = new PcAlerts();
        hot.Update(limits, 99, 60, 50, 20, Disks(600), t0, out _, rendering: true);
        Check("CPU a 99°C durante render não alerta", hot.Update(limits, 99, 60, 50, 20, Disks(600), t0.AddMinutes(10), out _, rendering: true).Count == 0);
        hot.Update(limits, 99, 60, 50, 20, Disks(600), t0.AddMinutes(11), out _);
        Check("CPU a 99°C por 3 min sem render alerta", hot.Update(limits, 99, 60, 50, 20, Disks(600), t0.AddMinutes(14).AddSeconds(5), out var hotNotice).Count == 1 && hotNotice.Count == 1);
        Check("pouco disco não vira 'no limite'", PcSnapshot.Judge(12, 5, 40, null, [new PcAlert("disk", "", "")]) == PcVerdict.Free);

        // ---- cleanup: only a dedicated trash folder can be emptied
        Check("limpeza recusa a raiz do disco", DiskCleanup.FolderProblem(@"C:\") is not null);
        Check("limpeza recusa pasta sem 'lixeira' no nome", DiskCleanup.FolderProblem(folder) is not null);
        Check("limpeza recusa pasta inexistente", DiskCleanup.FolderProblem(Path.Combine(folder, "lixeira-que-nao-existe")) is not null);
        Check("limpeza recusa a pasta do usuário", DiskCleanup.FolderProblem(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)) is not null);
        var bin = Path.Combine(folder, CleanupPlaces.ReviewName);
        var kept = Path.Combine(folder, "selftest-fora-da-lixeira.txt");
        try
        {
            if (Directory.Exists(bin)) Directory.Delete(bin, true);
            Directory.CreateDirectory(Path.Combine(bin, "2026-11-13", "sub"));
            File.WriteAllText(Path.Combine(bin, "nota.txt"), "x");
            File.WriteAllBytes(Path.Combine(bin, "2026-11-13", "render.mp4"), new byte[4096]);
            var locked = Path.Combine(bin, "2026-11-13", "sub", "somente-leitura.bin");
            File.WriteAllBytes(locked, new byte[1024]);
            File.SetAttributes(locked, FileAttributes.ReadOnly);
            File.WriteAllText(kept, "fica");
            Check("pasta de teste é aceita", DiskCleanup.FolderProblem(bin) is null, DiskCleanup.FolderProblem(bin) ?? "");
            var measured = DiskCleanup.Measure(bin);
            Check("medição soma arquivos das subpastas", measured.Sum(e => e.Bytes) == 4096 + 1024 + 1 && measured.Sum(e => e.Files) == 3, $"{measured.Sum(e => e.Bytes)} bytes");
            var (freed, deleted, failed) = DiskCleanup.Empty(bin);
            Check("esvaziar apaga tudo, inclusive somente-leitura", freed == 4096 + 1024 + 1 && deleted == 3 && failed.Count == 0, $"{freed} bytes, {failed.Count} falhas");
            Check("a pasta de lixeira continua existindo, vazia", Directory.Exists(bin) && !Directory.EnumerateFileSystemEntries(bin).Any());
            Check("nada fora da pasta é tocado", File.Exists(kept));
            // Review of "Otimizar" erases only what its analysis measured, never what arrived after it.
            Directory.CreateDirectory(Path.Combine(bin, "2026-12-01"));
            File.WriteAllBytes(Path.Combine(bin, "2026-12-01", "medido.mp4"), new byte[2048]);
            var (newKept, shown, freedNow, deletedNow) = PcOptimizeForm.ReviewSelfTest(bin, Path.Combine(bin, "chegou-depois.mp4"));
            Check("Otimizar: esvaziar a revisão apaga só o que foi medido; o que chegou depois fica", newKept && freedNow == 2048 && deletedNow == 1 && shown == freedNow,
                $"novo ficou={newKept}, mostrado {shown} bytes, apagado {freedNow} bytes em {deletedNow} arquivos");
        }
        finally
        {
            try { if (Directory.Exists(bin)) Directory.Delete(bin, true); if (File.Exists(kept)) File.Delete(kept); } catch (IOException) { }
        }
        log.Add($"info Lixeira do Windows: {(DiskCleanup.RecycleBin() is { } rb ? $"{DiskCleanup.Size(rb.Bytes)} em {rb.Items} itens" : "sem resposta")}");
        log.Add($"info nome do computador: {PcText.MachineName()}");

        // ---- one live reading of this computer
        log.Add("");
        log.Add("Leitura real deste computador:");
        var settings = new AppSettings();
        using (var monitor = new PcMonitor(settings))
        {
            var before = System.Diagnostics.Process.GetCurrentProcess().TotalProcessorTime;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var pc = monitor.ReadNow();
            for (var i = 0; i < 4; i++) { Thread.Sleep(900); pc = monitor.ReadNow(); }
            var cost = (System.Diagnostics.Process.GetCurrentProcess().TotalProcessorTime - before).TotalMilliseconds;
            log.Add(PcPaint.Details(pc));
            log.Add("");
            log.Add($"Custo: {cost:0} ms de CPU para 10 leituras completas em {clock.Elapsed.TotalSeconds:0.0} s (inclui a inicialização dos contadores).");
            Check("CPU lida", pc.CpuPercent is >= 0 and <= 100);
            Check("memória lida", pc.RamTotalGb > 1 && pc.RamUsedGb > 0.5 && pc.RamUsedGb < pc.RamTotalGb);
            Check("ao menos um disco", pc.Disks.Count > 0 && pc.Disks[0].TotalGb > 1);
            Check("lista de processos", pc.TopMemory.Count > 0);
            log.Add($"info temperatura da CPU: {(pc.CpuTempC is { } c ? $"{c:0.0}°C (zona térmica)" : "indisponível")}");
            log.Add($"info GPU: {(pc.HasGpu ? $"{pc.GpuName ?? "contadores do Windows"} {pc.GpuPercent:0}% {PcText.Temp(pc.GpuTempC)} codificador: {pc.EncoderSessions} sessão(ões)" : "sem leitura")}");
            log.Add($"info atividade de disco: {string.Join(" · ", pc.Disks.Select(d => $"{d.Letter}: {(d.ReadBps is null ? "sem contador" : PcText.Rate(d.IoBps))}"))}");
            using var measure = new Bitmap(1, 1);
            using var mg = Graphics.FromImage(measure);
            foreach (var width in new[] { 222, 276 })
            {
                var rect = new RectangleF(8, 8, width, 296);
                var (cells, font) = PcPaint.PcLayout(rect);
                Check($"quatro atalhos do Pc dentro do cartão {width}", cells.Length == 4 && PcPaint.PcLabels.Contains("Otimizar") && !PcPaint.PcLabels.Contains("Energia") && cells.All(c => rect.Contains(c) && c.Bottom < Theme.FooterBox(Theme.Lifted(rect)).Top));
                Check($"rótulos e margens do Pc {width}", cells.Select((c,i) => c.Width >= Theme.TextWidth(mg, PcPaint.PcLabels[i], font) + PcPaint.MacButtonPadding - 0.1f &&
                    (i == 0 || c.Left - cells[i-1].Right >= 7.9f)).All(ok => ok));
            }
            var modern = Theme.Modern;
            var bundled = Theme.UseBundledFont;
            var original = PcPaint.PcLabels;
            try
            {
                foreach (var style in new[] { (true, false), (false, true), (false, false) })
                foreach (var width in new[] { 222, 276 })
                {
                    (Theme.Modern, Theme.UseBundledFont) = style;
                    var rect = new RectangleF(8, 8, width, 296);
                    var fits = true;
                    for (var count = 0; count <= PcActions.Choices.Length; count++)
                    {
                        PcPaint.ConfigureShortcuts(PcActions.Choices.Reverse().Take(count), true);
                        var (cells, font) = PcPaint.PcLayout(rect);
                        fits &= cells.Length == count && cells.Select((c, i) => rect.Contains(c) &&
                            c.Width >= Theme.TextWidth(mg, PcPaint.PcLabels[i], font) + PcPaint.MacButtonPadding - .1f &&
                            c.Bottom < Theme.FooterBox(Theme.Lifted(rect)).Top &&
                            cells.Take(i).All(prev => !RectangleF.Inflate(prev, 7.9f, 7.9f).IntersectsWith(c))).All(ok => ok);
                    }
                    Check($"de zero a sete atalhos sem sobreposição em {width}, estilo {style}", fits);
                }
            }
            finally
            {
                (Theme.Modern, Theme.UseBundledFont) = (modern, bundled);
                PcPaint.ConfigureShortcuts(original, true);
            }
            using var flyout = new PcFlyout();
            using var card = flyout.Snapshot(pc, monitor.History(), limits);
            card.Save(Path.Combine(folder, "selftest-pc-cartao.png"), ImageFormat.Png);
            using var details = new PcDetailsForm { PcName = "Meu PC" };
            using var window = details.Snapshot(pc, monitor.History(), limits);
            window.Save(Path.Combine(folder, "selftest-pc-detalhes.png"), ImageFormat.Png);
            log.Add($"info veredito: {pc.VerdictLabel} · {pc.Advice}");
        }
        log.Insert(0, $"PC: {passed}/{total} verificações");
        return string.Join(Environment.NewLine, log);
    }
}
