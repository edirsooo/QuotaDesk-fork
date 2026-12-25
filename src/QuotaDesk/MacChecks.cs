using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Text;

namespace AIUsageMonitor;

/// <summary>
/// --selftest-mac: the Mac's card. A synthetic reading is parsed (numbers, render detection), a host
/// that does not answer must turn into "offline" quickly and off the calling thread, the four buttons are checked
/// without opening anything, and, with "live", one real reading of the Mac is listed to compare with the Mac itself.
/// The card is drawn in each state next to the report.
/// </summary>
internal static class MacChecks
{
    // Synthetic Mac readings and example process list.
    internal const string Sample = """
        @@MEM
        17179869184
        8
        @@CPU
        CPU usage: 15% user, 5% sys, 80% idle
        @@VM
        Mach Virtual Memory Statistics: (page size of 16384 bytes)
        Pages free:                               12345.
        Anonymous pages:                         262144.
        Pages purgeable:                          65536.
        Pages wired down:                         65536.
        Pages occupied by compressor:             65536.
        @@DF
        /dev/disk3s5   500000000 250000000 250000000    50%  1000000 2000000    0%   /System/Volumes/Data
        @@VOLS
        /dev/disk5s1                          488281250    390625 487890625     1%       226 4878906250    0%   /Volumes/DISCO EXEMPLO
        @@GPU
        "Device Utilization %"=14
        @@TEMP
        PMU tdie1	64.2
        PMU tdie2	65.8
        PMU tcal	51.8
        NAND CH0 temp	42.0
        @@TOP
         4321 812.5 1048576   03:12 /opt/homebrew/bin/ffmpeg -y -i entrada.mov -c:v h264_videotoolbox "/Users/demo/Mac-Exchange/Saida/Exemplo A_final.mp4"
          512  12.0  204800 1-02:03:04 /Applications/Example App.app/Contents/MacOS/Example
          600   3.0  102400   10:00 /usr/sbin/mDNSResponder
        @@HEAVY
         4321 812.5 1048576   03:12 /opt/homebrew/bin/ffmpeg -y -i entrada.mov -c:v h264_videotoolbox "/Users/demo/Mac-Exchange/Saida/Exemplo A_final.mp4"
        @@END
        """;

    public static int Run(string reportFile, bool live)
    {
        var folder = Path.GetDirectoryName(Path.GetFullPath(reportFile))!;
        var report = new StringBuilder();
        var fails = 0;
        void Check(bool ok, string what) { report.AppendLine((ok ? "ok   " : "FAIL ") + what); if (!ok) fails++; }

        // 1. Parsing.
        var now = DateTimeOffset.Now;
        var pc = MacMonitor.Parse(Sample, now, [], out var seen);
        Check(pc is not null, "leitura fictícia vira um retrato do Mac");
        if (pc is not null)
        {
            Check(Math.Abs(pc.CpuPercent - 20) < 0.01, $"CPU = 100 − ocioso ({pc.CpuPercent:0.00}%)");
            Check(Math.Abs(pc.RamTotalGb - 16) < 0.01, $"memória total 16 GB ({pc.RamTotalGb:0.00})");
            Check(Math.Abs(pc.RamUsedGb - 5) < 0.02, $"memória usada como no Monitor de Atividade ({pc.RamUsedGb:0.00} GB)");
            Check(pc.MainDisk is { } d && Math.Abs(d.FreeGb - 256) < 0.1 && Math.Abs(d.TotalGb - 512) < 0.1, $"SSD livre/total em GB do Finder ({pc.MainDisk?.FreeGb:0.0}/{pc.MainDisk?.TotalGb:0.0})");
            Check(pc.Disks.Count == 2 && pc.Disks[1] is { Letter: "HD" } hd && Math.Abs(hd.TotalGb - 500) < 0.1 && Math.Abs(hd.FreeGb - 499.6) < 0.1,
                $"HD externo de 500 GB lido do /Volumes ({(pc.Disks.Count > 1 ? $"{pc.Disks[1].FreeGb:0.0}/{pc.Disks[1].TotalGb:0.0}" : "sem HD")})");
            Check(RemotePc.Clean("123 456 789") == "123456789" && RemotePc.Clean("abc def") is null && RemotePc.Clean("") is null && RemotePc.Clean("12") is null,
                "ID do RustDesk remoto aceita números com espaços e recusa IDs vazios ou inválidos");
            Check(pc.GpuPercent == 14, $"GPU {pc.GpuPercent}%");
            Check(pc.CpuTempC is { } ct && Math.Abs(ct - 65.0) < 0.01, $"temperatura do Mac pelos sensores tdie ({pc.CpuTempC:0.0}°C, sem tcal/NAND)");
            Check(pc.Task is { Kind: TaskKind.Render, Process: "ffmpeg", Title: "Exemplo A_final" }, $"render do ffmpeg reconhecido ({pc.Task?.Line})");
            Check(pc.Task is { } t && Math.Abs((now - t.Since).TotalSeconds - 192) < 1, "início da tarefa pelo tempo do processo");
            Check(pc.TopCpu.Any(p => p.Name == "Example App"), "nome de app com espaço lido do pacote .app");
            Check(seen.Count > 0, "processo visto guardado para a leitura seguinte");
        }
        Check(MacMonitor.Parse("@@MEM\n1\n", now, [], out _) is null, "resposta cortada não vira números");
        Check(MacMonitor.Etime("1-02:03:04") == new TimeSpan(1, 2, 3, 4) && MacMonitor.Etime("03:12") == TimeSpan.FromSeconds(192), "tempo do ps lido");
        // Chrome's helpers (--type=renderer) are not a render; a quiet ffmpeg only counts the second time.
        var chromeHelper = MacMonitor.ParseProc(" 9 50.0 1000 00:10 /Applications/Google Chrome.app/Contents/x --headless --type=renderer")!;
        Check(MacMonitor.Detect([chromeHelper], [], 12, now, [], []) is null, "processo auxiliar do Chrome não conta como render");
        var quiet = MacMonitor.ParseProc(" 7 1.0 1000 00:10 ffmpeg -i a.mov b.mp4")!;
        var seenQuiet = new HashSet<string>();
        Check(MacMonitor.Detect([quiet], [], 12, now, [], seenQuiet) is null, "ffmpeg parado não aparece na primeira leitura");
        Check(MacMonitor.Detect([quiet], [], 12, now, seenQuiet, []) is not null, "ffmpeg parado aparece na segunda leitura");

        var active = MacMonitor.Parse(Sample.Replace("@@END", $"@@GPUTEMP\n56.4\n@@GATE\nactive Equipe1 {now.ToUnixTimeSeconds()-128}\nprogress 0.7 30\nwait Equipe2\n@@END"), now, [], out _);
        Check(active is { GateOwner: "Equipe1", GpuTempC: 56.4, Task.Progress: 0.7 }
            && active.GateQueue.SequenceEqual(["Equipe2"]), "sensor, progresso real e próximo usuário");
        if (active is not null) Draw(folder, "mac-fila", new MacState(true, active, now, null), 222);
        var idle = Sample[..Sample.IndexOf("@@TOP", StringComparison.Ordinal)];
        var queue = MacMonitor.Parse(idle + "@@GPUTEMP\nNaN\n@@GATE\nwait Equipe2\nwait Equipe3\nprogress 0.9 30\n@@END", now, [], out _);
        Check(queue is { GateOwner: null, GpuTempC: null, Task: null }
            && queue.GateQueue.SequenceEqual(["Equipe2", "Equipe3"]), "aguardar não inicia render nem informa progresso");
        Check(pc is { GateOwner: null, GateQueue.Count: 0, GpuTempC: null }, "sensor e integração opcionais");
        var unknown = MacMonitor.Parse(idle + $"@@GATE\nactive Equipe1 {now.ToUnixTimeSeconds()-5}\nprogress 1.1 30\n@@END", now, [], out _);
        Check(unknown is { GateOwner: "Equipe1", Task.Kind: TaskKind.Render, Task.Progress: null }, "render sem porcentagem informada");

        // 2. Offline: an address nobody answers (TEST-NET-1), read in the background; the caller never waits.
        var watch = Stopwatch.StartNew();
        using (var offline = new MacMonitor("192.0.2.1", "mac-inexistente"))
        {
            Check(watch.ElapsedMilliseconds < 200, $"criar o leitor não espera a rede ({watch.ElapsedMilliseconds} ms)");
            var deadline = DateTime.Now.AddSeconds(15);
            while (offline.Current.Online is null && DateTime.Now < deadline) Thread.Sleep(100);
            Check(offline.Current.Online == false, $"Mac que não responde aparece offline ({offline.Current.Problem}) em {watch.Elapsed.TotalSeconds:0.0} s");
            Check(watch.Elapsed.TotalSeconds < 6, "offline em poucos segundos");
            Draw(folder, "mac-cartao-offline", offline.Current);
        }
        // A render that did not go through the gate, as each account reads it (the rows and what the cards say are in
        // MacGateLogicChecks; here the same readings are drawn, in both looks).
        foreach (var (name, ok) in MacGateLogicChecks.Run()) Check(ok, "portão: " + name);
        var unix = now.ToUnixTimeSeconds();
        var calm = Sample.Split("@@TOP")[0] + "@@TOP\n@@HEAVY\n";
        var outside = MacMonitor.Parse(calm + $"@@GATE\nme Ana\nworker Bruno {unix - 480} ffmpeg\n@@END", now, [], out _);
        Check(outside is { GateOwner: "Bruno", GateOutside: true, Verdict: PcVerdict.Rendering, Task: { Label: "Render · Bruno", Process: "ffmpeg", Progress: null, Title: null } },
            "render de outra conta fora da fila: Renderizando, pelo nome, sem percentual");
        var mine = MacMonitor.Parse(Sample.Replace("@@END", $"@@GATE\nme Ana\nworker Ana {unix - 192} ffmpeg\n@@END"), now, [], out _);
        Check(mine is { GateOwner: "Ana", GateOutside: true, Task: { Process: "ffmpeg", Title: "Exemplo A_final" } }, "render próprio fora da fila: o nome do dono e a leitura dos próprios processos");
        var along = MacMonitor.Parse(calm + $"@@GATE\nme Alex\nactive Luna {unix - 128}\nworker Luna {unix - 120} ffmpeg\nworker Alex {unix - 300} blender\nwait Bia\n@@END", now, [], out _);
        Check(along is { GateOwner: "Luna", GateOutside: false } && along.GateAlso.SequenceEqual(["Alex"]) && along.GateQueue.SequenceEqual(["Bia"]), "a vez do portão com outro render por fora: \"Também: Alex\"");
        var pair = MacMonitor.Parse(calm + $"@@GATE\nme Ana\nworker Ana {unix - 192} ffmpeg\nworker Bruno {unix - 3900} blender\n@@END", now, [], out _);
        Check(pair is { GateOwner: "Bruno", GateOutside: true } && pair.GateAlso.SequenceEqual(["Ana"]), "dois renders fora da fila: o mais antigo primeiro, \"Também: Ana\"");
        var waited = MacMonitor.Parse(calm + $"@@GATE\nme Ana\nworker Bruno {unix - 480} ffmpeg\nwait Luna\n@@END", now, [], out _);
        Check(waited is { GateOwner: "Bruno", GateOutside: true, Verdict: PcVerdict.Rendering } && waited.GateQueue.SequenceEqual(["Luna"]) && waited.GateOutsiders.SequenceEqual(["Bruno"]),
            "render fora da fila com alguém esperando no portão: as duas coisas na leitura");
        var unlisted = MacMonitor.Parse(Sample.Replace("@@END", "@@GATE\nme Ana\n@@END"), now, [], out _);
        Check(unlisted is { GateOwner: "Ana", GateOutside: true, Task: { Process: "ffmpeg", Title: "Exemplo A_final" } } && unlisted.GateOutsiders.SequenceEqual(["Ana"]),
            "render próprio sem linha do portão: o nome do dono, como no cartão da outra conta");
        var look = Theme.Modern;
        try
        {
            foreach (var modern in new[] { false, true })
            {
                Theme.Modern = modern;
                var suffix = modern ? "-moderno" : "";
                if (outside is not null) Draw(folder, "mac-fora-da-fila" + suffix, new MacState(true, outside, now, null), 276);
                if (outside is not null) Draw(folder, "mac-fora-da-fila-estreita" + suffix, new MacState(true, outside, now, null), 222);
                // Narrow cards with somebody waiting: a shorter wording, whole, that still says "fora da fila" and, while it fits, the queue's name.
                if (waited is not null && TaskFooter.Gate(TaskFooter.Compose(waited.Task, null, now, null), waited, now) is { } foot)
                    foreach (var width in new[] { 222f, 235f })
                    {
                        Draw(folder, $"mac-fora-da-fila-estreita-fila-{width:0}" + suffix, new MacState(true, waited, now, null), width);
                        using var probe = new Bitmap(1, 1);
                        using var pg = Graphics.FromImage(probe);
                        var room = PcPaint.MacGateRoom(width);
                        var shown = PcPaint.GateRest(pg, foot.Rest, room);
                        var whole = Theme.TextWidth(pg, shown, Theme.Font("mono", 11f, FontStyle.Bold)) <= room;
                        Check(whole && shown.Contains("Fora", StringComparison.Ordinal) && shown.Contains("Fila: Luna", StringComparison.Ordinal),
                            $"cartão de {width:0} ({(modern ? "Moderno" : "Escritório")}): \"{shown}\" inteiro, fora da fila e com o nome da fila");
                    }
                if (mine is not null) Draw(folder, "mac-fora-da-fila-proprio" + suffix, new MacState(true, mine, now, null), 276);
                if (along is not null) Draw(folder, "mac-fila-tambem" + suffix, new MacState(true, along, now, null), 276);
                if (pair is not null) Draw(folder, "mac-fora-da-fila-dois" + suffix, new MacState(true, pair, now, null), 235);
                if (waited is null) continue;
                var waitedRows = PcPaint.MacSheet(new MacState(true, waited, now, null)).Rows.ToList();
                var (byName, queueRow) = (waitedRows.FindIndex(r => r is { Label: "Fora da fila", Value: "Bruno", Sub: "render sem passar pela fila" }), waitedRows.FindIndex(r => r is { Label: "Fila de render", Value: "Luna" }));
                Check(byName >= 0 && queueRow > byName && waitedRows.Any(r => r.Label == "Tarefa" && r.Value == "Render · Bruno · ffmpeg"),
                    $"\"?\" do Mac ({(modern ? "Moderno" : "Escritório")}): com alguém na fila, \"Fora da fila\" vem antes de \"Fila de render\"");
            }
        }
        finally { Theme.Modern = look; }
        if (outside is not null)
        {
            var sheet = PcPaint.MacSheet(new MacState(true, outside, now, null));
            Check(sheet.Rows.Any(r => r is { Label: "Fora da fila", Value: "Bruno" }) && sheet.Rows.Any(r => r.Label == "Tarefa" && r.Value == "Render · Bruno · ffmpeg")
                && !sheet.Rows.Any(r => r.Label == "Fila de render"), "\"?\" do Mac: a tarefa pelo nome e a linha \"Fora da fila\"");
            Check(MacMonitor.Describe(new MacState(true, outside, now, null)).Contains("Fora da fila · Bruno", StringComparison.Ordinal), "texto da leitura diz quem renderiza fora da fila");
        }
        if (waited is not null)
            Check(MacMonitor.Describe(new MacState(true, waited, now, null)) is var said && said.Contains("Fora da fila · Bruno", StringComparison.Ordinal) && said.Contains("Fila de renderização · Luna", StringComparison.Ordinal),
                "texto da leitura com fila: quem renderiza fora da fila e quem espera");
        Draw(folder, "mac-cartao-lendo", MacState.Unknown);
        Draw(folder, "mac-cartao-sem-leitura", new MacState(true, null, now.AddMinutes(-3), "SSH recusou a chave"));
        if (pc is not null) Draw(folder, "mac-cartao-renderizando", new MacState(true, pc, now, null));
        if (pc is not null) Draw(folder, "mac-cartao-estreito", new MacState(true, pc, now, null), 222);

        // 3. Buttons, without opening anything.
        var started = new List<ProcessStartInfo>();
        MacActions.StartOverride = info => { started.Add(info); return true; };
        try
        {
            var rustdesk = MacActions.FindRustDesk();
            var tela = MacActions.Run("tela");
            Check(rustdesk is null ? tela == MacActions.NoViewerText && started.Count == 0
                    : tela is null && started.Count == 1 && started[0].FileName == rustdesk && started[0].Arguments == "--connect " + MacConfig.Host
                      && started[0].UseShellExecute && started[0].WindowStyle == ProcessWindowStyle.Normal,
                rustdesk is null ? "Tela sem RustDesk: avisa e não instala nada"
                    : $"Tela abre o RustDesk direto no Mac, janela normal ({Path.GetFileName(started.FirstOrDefault()?.FileName)} {started.FirstOrDefault()?.Arguments})");
            Check(started.All(s => !s.Arguments.Contains("password", StringComparison.OrdinalIgnoreCase)), "Tela não passa senha nenhuma (o RustDesk pede)");
            report.AppendLine("     RustDesk: " + (rustdesk ?? "não instalado"));
            started.Clear();
            Check(MacActions.Run("terminal") is null && started.Count == 1 && (started[0].ArgumentList.Contains(MacConfig.SshAlias) || started[0].ArgumentList.Any(a => a.Contains(MacConfig.SshAlias))),
                $"Terminal abre o ssh mac ({(started.Count > 0 ? Path.GetFileName(started[0].FileName) + " " + string.Join(' ', started[0].ArgumentList) : "nada")})");
            started.Clear();
            var savedExchange = Environment.GetEnvironmentVariable("QUOTADESK_MAC_EXCHANGE");
            try {
            Environment.SetEnvironmentVariable("QUOTADESK_MAC_EXCHANGE", null);
            Check(MacActions.Run("arquivos")?.Contains("QUOTADESK_MAC_EXCHANGE") == true && started.Count == 0, "Arquivos pede a pasta quando não configurada");
            Environment.SetEnvironmentVariable("QUOTADESK_MAC_EXCHANGE", Path.GetDirectoryName(Path.GetFullPath(reportFile)));
            var files = MacActions.Run("arquivos");
            Check(Directory.Exists(MacConfig.ExchangeFolder) ? files is null && started.Count == 1 && started[0].Arguments.Contains(MacConfig.ExchangeFolder) : files is not null,
                $"Arquivos abre {MacConfig.ExchangeFolder}");
            } finally { Environment.SetEnvironmentVariable("QUOTADESK_MAC_EXCHANGE", savedExchange); }
            started.Clear();
            var t3 = MacConfig.T3Url;
            var t3Problem = MacActions.Run("t3");
            Check(t3 is { } url ? t3Problem is null && started.Count == 1 && started[0].FileName == url : t3Problem is not null && started.Count == 0,
                t3 is null ? "T3 sem endereço configurado: avisa e não abre nada" : "T3 abre o endereço do Mac (da configuração)");
            started.Clear();
            // Atualizar, Processos, Limpar and the login box are QuotaDesk's own: none of them starts a program.
            var refreshed = 0;
            MacUi.Handle("atualizar", null!, () => refreshed++);
            Check(refreshed == 1 && started.Count == 0, "Atualizar pede uma leitura nova");
        }
        finally { MacActions.StartOverride = null; }

        // 4. The card's controls: eight, inside the card, none on top of another, above the footer box.
        var card = new RectangleF(12, 16, 276, 296);
        var cells = PcPaint.MacButtons(card);
        var footer = Theme.FooterBox(Theme.Lifted(card));
        Check(cells.Length == MacActions.Ids.Length, $"{cells.Length} controles para {MacActions.Ids.Length} ações");
        Check(cells.All(c => c.Left >= card.Left && c.Right <= card.Right && c.Bottom <= footer.Top), "controles dentro do cartão e acima da caixa da tarefa");
        Check(!cells.SelectMany((a, i) => cells.Skip(i + 1).Select(b => a.IntersectsWith(b))).Any(x => x), "nenhum controle sobre outro");
        Check(MacActions.Ids.Select(MacActions.Label).All(l => l.Length > 0) && MacActions.Ids.All(id => MacActions.Tip(id).Length > 0), "cada controle tem nome e dica");
        // two rows of four, air between the buttons (side by side and between rows) and under them, and no name overflowing,
        // on the wide card (three columns) and on the narrow one (six side by side).
        foreach (var w in new[] { 276f, 222f })
        {
            var c = PcPaint.MacButtons(new RectangleF(12, 16, w, 296));
            var foot = Theme.FooterBox(Theme.Lifted(new RectangleF(12, 16, w, 296)));
            var sideGaps = new[] { c[1].Left - c[0].Right, c[2].Left - c[1].Right, c[3].Left - c[2].Right, c[5].Left - c[4].Right, c[6].Left - c[5].Right, c[7].Left - c[6].Right };
            var rowGap = c[4].Top - c[0].Bottom;
            Check(sideGaps.All(gap => gap >= 7.9f) && rowGap >= 7.9f && foot.Top - c[^1].Bottom >= 6,
                $"cartão {w:0} px: {sideGaps.Min():0} px entre botões, {rowGap:0} px entre as linhas, {foot.Top - c[^1].Bottom:0} px até a caixa da tarefa");
            using var bmp = new Bitmap(10, 10);
            using var g = Graphics.FromImage(bmp);
            var font = PcPaint.MacButtonFont(new RectangleF(12, 16, w, 296));
            // Buttons: the name plus 3 px on each side at least. The box: 25 px of box before the name, 6 px after it.
            var tight = MacActions.Ids.Select((id, i) => (id, free: c[i].Width - Theme.TextWidth(g, MacActions.Label(id), font) - (id == "login" ? 31 : PcPaint.MacButtonPadding)))
                .OrderBy(t => t.free).First();
            Check(tight.free >= 0, $"cartão {w:0} px: todo nome cabe no botão, letra {font.Size:0.0} (mais justo: {MacActions.Label(tight.id)}, {tight.free:0.0} px além da margem)");
        }

        // 5. Processos and Limpar, from recorded answers.
        var procs = MacProcessesForm.Parse("@@CORES\n12\n@@PS\n 4321 600.0 2048 01:00 /opt/homebrew/bin/ffmpeg -i a.mov b.mp4\n  10 1.0 1024 00:10 /usr/sbin/cfprefsd agent\n@@END\n");
        Check(procs.Count == 2 && Math.Abs(procs[0].Share - 50) < 0.01 && procs[0].Proc.Name == "ffmpeg", "Processos: CPU como parte do Mac (600% de 12 núcleos = 50%)");
        const string listing = "@@HOME\n/Users/demo/\n@@TMP\n/var/folders/ab/xyz/T\n@@LIST\n4300000\t/Users/demo/Library/Caches/Homebrew\n80000\t/Users/demo/.cache/cycles\n"
            + "12\t/Users/demo/Projects/proj/cena.blend1\n500\t/var/folders/ab/xyz/T/remotion-webpack-bundle-1\n9\t/Volumes/Mac-Exchange/Saida/x.tmp\n"
            + "9\t/Users/demo/Mac-Exchange/y.tmp\n9\t/etc/hosts\n9\t/Users/demo/Projects\n@@END\n";
        var found = MacCleanupForm.Parse(listing);
        Check(found.Count == 4, $"Limpar: só caches e sobras de render entram na lista ({found.Count} de 8)");
        Check(found.All(f => !f.Path.Contains("Mac-Exchange") && f.Path != "/etc/hosts" && f.Path != "/Users/demo/Projects"), "Limpar: Mac-Exchange, outro disco, sistema e a pasta de projetos ficam de fora");
        Check(found.Single(f => f.Path.EndsWith("cycles")).Checked == false && found.Single(f => f.Path.EndsWith("Homebrew")).Checked, "Limpar: cache do Blender vem desmarcado, Homebrew marcado");
        var move = MacCleanupForm.MoveScript(["/Users/demo/Projects/it's.tmp"], new DateTime(2026, 12, 3, 18, 0, 0));
        Check(move.Contains("one '/Users/demo/Projects/it'\\''s.tmp' 1") && move.Contains(".Trash/QuotaDesk-limpeza-2026-12-03_180000")
            && !move.Contains("rm ") && move.Contains("*[mM][aA][cC]-[eE][xX][cC][hH][aA][nN][gG][eE]*"), "Limpar: move para a Lixeira do Mac, sem rm, com aspas seguras e a pasta Mac-Exchange barrada");

        var exchangeBefore = Environment.GetEnvironmentVariable("QUOTADESK_MAC_EXCHANGE");
        try
        {
            Environment.SetEnvironmentVariable("QUOTADESK_MAC_EXCHANGE", @"\\mac\Pasta-Troca\");
            var guarded = MacCleanupForm.MoveScript(["/Users/demo/Projects/Pasta-Troca-velha/*Mac-Exchange* __INSIDE__.tmp"], new DateTime(2026, 12, 3, 18, 0, 0));
            var emptying = MacCleanupForm.EmptyTrashScript([new MacCleanupForm.TrashEntry("velho", 9)]);
            const string pattern = "*[mM][aA][cC]-[eE][xX][cC][hH][aA][nN][gG][eE]*|*/[pP][aA][sS][tT][aA]-[tT][rR][oO][cC][aA]/*|*/[pP][aA][sS][tT][aA]-[tT][rR][oO][cC][aA]|[pP][aA][sS][tT][aA]-[tT][rR][oO][cC][aA]";
            Check(MacCleanupForm.ConfiguredExchange == "Pasta-Troca"
                && new[] { guarded, emptying, MacCleanupForm.ListScript }.All(s => s.Contains(pattern, StringComparison.Ordinal)
                    && s.Contains("-iname '*Mac-Exchange*' -o -iname 'Pasta-Troca'", StringComparison.Ordinal) && s.Contains("[ -z \"$m\" ] ||", StringComparison.Ordinal))
                && guarded.Contains("one '/Users/demo/Projects/Pasta-Troca-velha/*Mac-Exchange* __INSIDE__.tmp' 1", StringComparison.Ordinal)
                && !MacCleanupForm.Safe("/Users/demo/Projects/pasta-troca/x.tmp", "/Users/demo", "/tmp/t") && !MacCleanupForm.Safe("/Users/demo/Projects/Mac-Exchange/x.tmp", "/Users/demo", "/tmp/t")
                && MacCleanupForm.Safe("/Users/demo/Projects/Pasta-Troca-velha/x.tmp", "/Users/demo", "/tmp/t") && MacCleanupForm.Safe("/Users/demo/Projects/Shared/x.tmp", "/Users/demo", "/tmp/t")
                && !MacCleanupForm.SafeTrashName("pasta-troca") && !MacCleanupForm.SafeTrashName("Mac-Exchange") && MacCleanupForm.SafeTrashName("Pasta-Troca 2"),
                "Limpar: a Mac-Exchange e a pasta configurada em QUOTADESK_MAC_EXCHANGE (pelo nome inteiro, em qualquer caixa e dentro de pastas) ficam de fora; os caminhos dados ao script não mudam");
            Check(MacCleanupForm.TrashScript.Contains("do case \"$f\" in *[mM][aA][cC]-[eE][xX][cC][hH][aA][nN][gG][eE]*|*/[pP][aA][sS][tT][aA]-[tT][rR][oO][cC][aA]/*", StringComparison.Ordinal) && !MacCleanupForm.TrashScript.Contains("__INSIDE__", StringComparison.Ordinal)
                && emptying.Contains("case \"$P\" in *[mM][aA][cC]-[eE][xX][cC][hH][aA][nN][gG][eE]*|", StringComparison.Ordinal),
                "Lixeira: a lista e o esvaziamento conferem o caminho inteiro e o que há dentro de cada pasta");
            Environment.SetEnvironmentVariable("QUOTADESK_MAC_EXCHANGE", @"C:\.Trash");
            Check(MacCleanupForm.ConfiguredExchange == ".Trash" && MacCleanupForm.EmptyTrashScript([new MacCleanupForm.TrashEntry("velho", 9)]).Contains("case \"$P\" in *[mM][aA][cC]-[eE][xX][cC][hH][aA][nN][gG][eE]*|*/.[tT][rR][aA][sS][hH]/*", StringComparison.Ordinal),
                "Lixeira: com a pasta configurada chamada .Trash, nada da Lixeira é apagado");
            var moveTrash = MacCleanupForm.MoveScript(["/Users/a/x"], DateTime.Now);
            Check(moveTrash.Contains("case \"$D/|$R/\" in *[mM][aA][cC]-[eE][xX][cC][hH][aA][nN][gG][eE]*|*/.[tT][rR][aA][sS][hH]/*", StringComparison.Ordinal)
                && moveTrash.IndexOf("mkdir -p \"$D\"", StringComparison.Ordinal) > moveTrash.IndexOf("case \"$D/|$R/\"", StringComparison.Ordinal)
                && moveTrash.Contains("case \"$R/${1##*/}/\" in", StringComparison.Ordinal)
                && MacCleanupForm.TrashScript.Contains("case \"$TR/|$R/\" in", StringComparison.Ordinal),
                "Lixeira: com a pasta configurada chamada .Trash, nada é movido para ela; o lugar real (cd -P) é conferido antes de mover, listar e esvaziar");
            Check(MacCleanupForm.TrashScript.Contains("-o -iname '[0-9]*-.Trash'", StringComparison.Ordinal)
                && MacCleanupForm.TrashScript.Contains("case \"$d\" in", StringComparison.Ordinal)
                && moveTrash.Contains("|| cd -P -- \"$HOME\"; }", StringComparison.Ordinal),
                "Lixeira: a pasta configurada movida antes como <n>-<nome> segue protegida; sem ~/.Trash o primeiro envio funciona; lotes protegidos não são lidos por dentro");
            var emptying2 = MacCleanupForm.EmptyTrashScript([new MacCleanupForm.TrashEntry("velho", 9)]);
            Check(emptying2.Contains("mv -- \"$P\" \"$Q\"", StringComparison.Ordinal) && emptying2.Contains("rm -rf -- \"$Q\"", StringComparison.Ordinal)
                && !emptying2.Contains("rm -rf -- \"$P\"", StringComparison.Ordinal)
                && emptying2.IndexOf("find \"$Q\"", StringComparison.Ordinal) > emptying2.IndexOf("mv -- \"$P\" \"$Q\"", StringComparison.Ordinal)
                && MacCleanupForm.TrashScript.Contains("echo @@TRASHPROTECTED", StringComparison.Ordinal),
                "Lixeira: cada entrada vai antes para um nome oculto, é conferida de novo lá e só isso é apagado; Lixeira protegida não aparece como vazia");
            foreach (var odd in new[] { @"C:\pasta com espaço", @"C:\x", @"C:\ab", @"C:\..", @"C:\Pastâ", @"\\mac\Mac-Exchange", "" })
            {
                Environment.SetEnvironmentVariable("QUOTADESK_MAC_EXCHANGE", odd);
                Check(MacCleanupForm.ConfiguredExchange is null && MacCleanupForm.ListScript.Contains("*[mM][aA][cC]-[eE][xX][cC][hH][aA][nN][gG][eE]*|/Volumes/*) return", StringComparison.Ordinal),
                    $"Limpar: nome configurado fora do padrão ({odd}) protege só a Mac-Exchange");
            }
        }
        finally { Environment.SetEnvironmentVariable("QUOTADESK_MAC_EXCHANGE", exchangeBefore); }

        Check(MacCleanupForm.Parse(listing.Replace("@@HOME\n/Users/demo/\n", "")).Count == 0, "Limpar: sem a pasta do usuário lida no Mac, nada entra na lista");
        try { CleanupWindowChecks(Check); } finally { CleanupGate.OpenForTests = false; }

        // 5b. Nothing personal in the code: address, user and T3 page come from the configuration.
        const string config = "Host pc\n  HostName 10.0.0.1\nHost mac macmini\n  HostName 100.64.0.9\n  User fulano\n  IdentityFile ~/.ssh/id_ed25519\nHost *\n  User outro\n";
        Check(MacConfig.SshValue("HostName", config) == "100.64.0.9" && MacConfig.SshValue("User", config) == "fulano" && MacConfig.SshValue("Port", config) is null,
            "Endereço e usuário do Mac vêm do bloco \"Host mac\" do ssh config");
        Check(MacConfig.SshValue("HostName", "Host pc\n  HostName 10.0.0.1\n") is null, "Sem \"Host mac\" no ssh config: nenhum endereço");
        Check(MacConfig.Normalize("mac.exemplo.ts.net") == "https://mac.exemplo.ts.net/" && MacConfig.Normalize(" https://mac.exemplo.ts.net/abc ") == "https://mac.exemplo.ts.net/"
            && MacConfig.Normalize("") is null && MacConfig.Normalize("ftp://x") is null, "Endereço do T3 do Mac: normalizado, vazio = detectar");
        const string status = "{\"Peer\":{\"k1\":{\"DNSName\":\"outro.exemplo.ts.net.\",\"TailscaleIPs\":[\"100.64.0.2\"]},\"k2\":{\"DNSName\":\"mac-mini.exemplo.ts.net.\",\"TailscaleIPs\":[\"100.64.0.9\",\"fd7a::9\"]}}}";
        Check(MacConfig.FindDnsName(status, "100.64.0.9") == "mac-mini.exemplo.ts.net" && MacConfig.FindDnsName(status, "mac-mini") == "mac-mini.exemplo.ts.net"
            && MacConfig.FindDnsName(status, "100.64.0.7") is null && MacConfig.FindDnsName("x", "100.64.0.9") is null, "T3 do Mac achado pelo nome no Tailscale (MagicDNS)");

        // 6. The real Mac, once.
        if (live)
        {
            using var mac = new MacMonitor();
            var deadline = DateTime.Now.AddSeconds(30);
            while (mac.Current.Online is null && DateTime.Now < deadline) Thread.Sleep(200);
            report.AppendLine();
            report.AppendLine("Leitura real:");
            report.AppendLine(MacMonitor.Describe(mac.Current));
            Check(mac.Current.Pc is not null, "o Mac real respondeu com números");
            Draw(folder, "mac-cartao-real", mac.Current);
        }

        report.Insert(0, $"--selftest-mac {DateTime.Now:dd/MM/yyyy HH:mm:ss}: {(fails == 0 ? "tudo certo" : fails + " falha(s)")}{Environment.NewLine}");
        File.WriteAllText(reportFile, report.ToString());
        return fails == 0 ? 0 : 1;
    }

    /// <summary>
    /// The new Limpar window. Groups and short paths from a recorded reading, "Selecionar tudo" / "Limpar
    /// seleção" and the totals on the shared list, and the script that empties the Trash kept inside ~/.Trash.
    /// </summary>
    private static void CleanupWindowChecks(Action<bool, string> Check)
    {
        const string home = "/Users/demo", temp = "/var/folders/ab/xyz/T";
        var deep = home + "/Projects/Clientes/Cliente Exemplo/Projeto A/Renders/_render_v5";
        var nfd = home + "/Projects/Videoaula Exemplo/Renders/quadros".Replace("Videoaula", "Vídeoaula");
        const string listing = "@@HOME\n/Users/demo\n@@TMP\n/var/folders/ab/xyz/T\n@@TRASH\n6417704\n@@LIST\n1500\t/Users/demo/.npm/_cacache\n80000\t/Users/demo/.cache/cycles\n"
            + "679000\t/Users/demo/Library/Caches/pip/http-v2\n12\t/Users/demo/Projects/proj/cena.blend1\n500\t/var/folders/ab/xyz/T/remotion-webpack-bundle-1\n"
            + "9\t/Volumes/Mac-Exchange/Saida/x.tmp\n";
        var output = listing + "70000\t" + deep + "\n7000\t" + nfd + "\n@@END\n";
        var found = MacCleanupForm.Parse(output);
        var items = new List<CleanupItem>();
        foreach (var g in MacCleanupForm.Groups(found, home, temp, items))
            Check(g.Selectable == (g.Key == "mac-cache") && g.Rows.All(r => r.Selectable == g.Selectable && r.Item!.Selectable == g.Selectable && (g.Selectable || !r.Item.Checked)),
                "Limpar do Mac: só caches têm caixa (" + g.Key + ")");
        CleanupGate.OpenForTests = true;   // from here on, the checks of what is behind the door
        var groups = MacCleanupForm.Groups(found, home, temp, items);
        Check(items.Count == 7 && groups.Select(g => g.Key).SequenceEqual(["mac-cache", "mac-temp", "mac-render", "mac-copies"]),
            $"Limpar (nova): 4 grupos na ordem caches, temporários, render, cópias ({string.Join(", ", groups.Select(g => g.Key))}; {items.Count} itens)");
        Check(MacCleanupForm.ParseTrashKb(output) == 6417704, "Limpar (nova): tamanho da Lixeira lido (6.417.704 KB)");
        Check(MacCleanupForm.ShortPath(deep, home, temp) == "~/Projects/…/Projeto A/_render_v5", "Limpar (nova): caminho longo vira ~/Projects/…/Projeto A/_render_v5 (" + MacCleanupForm.ShortPath(deep, home, temp) + ")");
        Check(MacCleanupForm.ShortPath(home + "/Projects/proj/cena.blend1", home, temp) == "~/Projects/proj/cena.blend1"
            && MacCleanupForm.ShortPath(home + "/.npm/_cacache", home, temp) == "~/.npm/_cacache"
            && MacCleanupForm.ShortPath(temp + "/remotion-x", home, temp) == "temporários/remotion-x", "Limpar (nova): caminhos curtos ficam como estão, com ~ e temporários/");
        var shownNfd = items.Single(i => i.Path == nfd);
        Check(shownNfd.Shown.Contains("Vídeoaula", StringComparison.Ordinal) && shownNfd.Path == nfd && shownNfd.Path.Contains("í", StringComparison.Ordinal),
            "Limpar (nova): acento do macOS (NFD) composto só na tela; o caminho enviado ao Mac fica igual ao lido");
        Check(items.Where(i => i.Path.Contains("/Projects/")).All(i => !i.Checked) && items.Single(i => i.Path.EndsWith("_cacache")).Checked,
            "Limpar (nova): itens de ~/Projects vêm desmarcados, npm marcado");
        Check(items.Single(i => i.Path.EndsWith("/.cache/cycles")).Checked && items.Single(i => i.Path.EndsWith("pip/http-v2")).Checked
            && items.Single(i => i.Path.Contains("remotion-webpack")).Checked && found.Single(f => f.Path.EndsWith("/.cache/cycles")).Checked == false,
            "Limpar (nova): caches que se refazem (pip, Blender) e temporários vêm marcados na janela; Parse (Otimizar) continua como era");
        var renderTemps = MacCleanupForm.ListScript.Split('\n').Single(l => l.Contains("remotion-*", StringComparison.Ordinal));
        Check(renderTemps.Contains(MacCleanupForm.RenderGuard, StringComparison.Ordinal) && renderTemps.Contains("[ -z \"$R\" ]", StringComparison.Ordinal)
            && MacCleanupForm.ListScript.Contains("pgrep -if 'ffmpeg|blender|remotion", StringComparison.Ordinal),
            "Otimizar/Limpar: temporários de render só entram parados há 2 h e sem ffmpeg/Blender/Remotion rodando (render em andamento fica)");
        Check(MacOptimizeForm.MacSystemProcess("mds_stores", "/System/Library/Frameworks/CoreServices.framework/mds_stores") && MacOptimizeForm.MacSystemProcess("mdworker_shared", "mdworker_shared -s mdworker")
            && MacOptimizeForm.MacSystemProcess("siriactionsd", "/usr/libexec/siriactionsd") && !MacOptimizeForm.MacSystemProcess("Google Chrome", "/Applications/Google Chrome.app/Contents/MacOS/Google Chrome"),
            "Otimizar (Mac): serviços do macOS (Spotlight, Siri) ficam fora da redução de prioridade; apps do usuário continuam");
        Check(groups.All(g => g.Hint is null || !g.Hint.Contains("desmarcad", StringComparison.Ordinal)),
            "Limpar (nova): o aviso do grupo vale marcado ou não (nada de \"vêm desmarcados\" depois de Selecionar tudo)");
        var longProject = home + "/Projects/Clientes/Apresentacao exemplo v12/Renders/_checagem/quadros";
        var shortLong = MacCleanupForm.ShortPath(longProject, home, temp);
        Check(shortLong == "~/Projects/…/Apresentacao exemp…/_checagem/quadros", $"Limpar (nova): projeto de nome longo encurtado no fim, mantendo ~/Projects na frente ({shortLong})");
        var accents = groups.Select(g => g.Accent).ToList();
        Check(accents.Distinct().Count() == accents.Count && !accents.Contains(Theme.Amber), "Limpar (nova): cada grupo tem uma cor própria (temporários em roxo, longe do laranja das cópias)");
        Check(items.All(i => MacCleanupForm.Safe(i.Path, home, temp)) && items.All(i => !i.Path.Contains("Mac-Exchange")), "Limpar (nova): só caminhos aprovados por Safe() entram; Mac-Exchange nunca");
        var renderGroup = groups.Single(g => g.Key == "mac-render");
        Check(renderGroup.Rows.Sum(r => r.Bytes) == (70000L + 7000) * 1024 && renderGroup.Rows[0].Bytes >= renderGroup.Rows[1].Bytes,
            "Limpar (nova): grupo soma o tamanho das linhas, maior primeiro");

        using var list = new CleanupList { Width = 900, Height = 320, Separator = '/' };
        list.SetGroups(groups);
        var before = list.Totals();
        var changes = 0;
        list.SelectionChanged += () => changes++;
        var all = list.SetAll(true);
        var after = list.Totals();
        Check(before.Count == 4 && all && after.Count == 7 && after.Tickable == 7 && after.Bytes == items.Sum(i => i.Bytes) && items.All(i => i.Checked) && changes == 1,
            $"Selecionar tudo: marca os 7 (antes {before.Count}), total {DiskCleanup.Size(after.Bytes)} = soma dos itens, avisa a janela uma vez");
        Check(!list.SetAll(true) && changes == 1, "Selecionar tudo de novo: nada muda, nenhum aviso");
        list.SetAll(false);
        Check(list.Totals().Count == 0 && list.Totals().Bytes == 0 && items.All(i => !i.Checked), "Limpar seleção: nada marcado, total zero");
        list.ReadOnly = true;
        Check(!list.SetAll(true) && items.All(i => !i.Checked), "Selecionar tudo não mexe enquanto a lista está travada (movendo)");
        list.ReadOnly = false;
        // Ctrl+A follows the window's own lock (reading the Mac again, preparing, returning), not only ReadOnly.
        var locked = true;
        list.CanSetAll = () => !locked;
        list.Focus();
        var ctrlA = typeof(CleanupList).GetMethod("OnKeyDown", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        ctrlA.Invoke(list, [new KeyEventArgs(Keys.Control | Keys.A)]);
        Check(items.All(i => !i.Checked) && !list.SetAll(true), "Ctrl+A e Selecionar tudo não mexem com a trava da janela ligada (lendo o Mac de novo)");
        locked = false;
        ctrlA.Invoke(list, [new KeyEventArgs(Keys.Control | Keys.A)]);
        Check(items.All(i => i.Checked), "Ctrl+A marca tudo com a trava desligada");
        list.SetAll(false);
        list.CanSetAll = null;
        var (pathEndDates, _, sizeDates) = CleanupList.ColumnsForTests(912, true);
        var (pathEndMac, whyEndMac, sizeMac) = CleanupList.ColumnsForTests(912, false);
        Check(sizeMac > sizeDates + 60 && pathEndMac > pathEndDates && whyEndMac > sizeDates - 100,
            $"Sem coluna de data (Mac), TAMANHO encosta na barra e a largura vai para caminho e motivo ({sizeDates:0} → {sizeMac:0})");
        Check(MacCleanupForm.MoveLabel(0) == "Mover para a Lixeira…" && MacCleanupForm.MoveLabel(2L * 1024 * 1024 * 1024) == $"Mover {DiskCleanup.Size(2L * 1024 * 1024 * 1024)} para a Lixeira…",
            "Botão principal: com algo marcado mostra o total (\"Mover 2,0 GB para a Lixeira…\")");
        var reveal = MacCleanupForm.RevealScript(home + "/Projects/it's/quadros", home, temp);
        Check(reveal is not null && reveal.StartsWith("open -R '", StringComparison.Ordinal) && reveal.Contains("'\\''", StringComparison.Ordinal)
            && MacCleanupForm.RevealScript("/Volumes/Mac-Exchange/x", home, temp) is null && MacCleanupForm.RevealScript("/etc/hosts", home, temp) is null,
            "Mostrar no Mac: só open -R, aspas seguras, nada fora da pasta do usuário nem na pasta Mac-Exchange");

        using (var bmp = new Bitmap(10, 10))
        using (var g = Graphics.FromImage(bmp))
        {
            var font = Theme.Font("mono", 12f);
            var width = g.MeasureString("…/_render_v5", font).Width + 4;
            var cut = CleanupList.FitStart(g, "~/Projects/…/Projeto A/_render_v5", font, width, '/');
            Check(cut == "…/_render_v5", $"Caminho do Mac cortado pelo começo nas barras '/' ({cut})");
            var keep = CleanupList.FitStart(g, "~/Projects/…/Apresentacao exemp…/_checagem/quadros", font, g.MeasureString("~/Projects/…/_checagem/quadros", font).Width + 4, '/');
            Check(keep == "~/Projects/…/_checagem/quadros", $"Caminho do Mac sem espaço: ~/Projects fica na frente, as pastas do meio saem primeiro ({keep})");
        }
        Check(MacCleanupForm.ParseTrashKb("@@HOME\n/Users/demo\n@@TRASH\n\n@@LIST\n@@END\n") == -1 && MacCleanupForm.ParseTrashKb("@@TRASH\n0\n@@END\n") == 0,
            "Lixeira sem número lido fica \"não lida\" (-1), não \"vazia\"");

        // Moving: items of ~/Projects counted in amber, first.
        var workPick = items.Where(i => i.Path.Contains("/Projects/")).ToList();
        using (var confirm = MacCleanupForm.MoveConfirm(items, 1f))
        {
            var labels = confirm.Controls.OfType<Label>().ToList();
            var warn = labels.FirstOrDefault(l => l.Text.Contains("de ~/Projects", StringComparison.Ordinal) && l.ForeColor == Theme.Amber);
            Check(warn is not null && warn.Text.StartsWith($"{workPick.Count} itens de ~/Projects ({DiskCleanup.Size(workPick.Sum(i => i.Bytes))})", StringComparison.Ordinal)
                && labels.Any(l => l.Text.Contains("O espaço só volta quando a Lixeira for esvaziada", StringComparison.Ordinal)),
                $"Mover: a confirmação conta em âmbar os itens de ~/Projects e avisa que o espaço só volta ao esvaziar ({warn?.Text})");
            var no = confirm.Controls.OfType<Button>().Single(b => b.DialogResult == DialogResult.Cancel);
            Check(confirm.AcceptButton == no && no.FlatAppearance.BorderSize == 2, "Mover: \"Não\" é o padrão e tem o anel de destaque");
        }
        using (var confirm = MacCleanupForm.MoveConfirm(items.Where(i => !i.Path.Contains("/Projects/")).ToList(), 1f))
            Check(!confirm.Controls.OfType<Label>().Any(l => l.Text.Contains("de ~/Projects", StringComparison.Ordinal)), "Mover: sem itens de ~/Projects, sem o aviso âmbar");

        // Emptying the Trash.
        var trash = MacCleanupForm.ParseTrash("@@TRASHLIST\n5557000\tQuotaDesk-limpeza-2026-12-07_185557\n400400\tClaude.dmg\n8\t.DS_Store\n9\t..\n9\t.\n9\ta/b\n9\tMac-Exchange\n7\t nome com espaço \nx\tlixo\n@@END\n");
        Check(trash.Count == 4 && trash[0].Name == "QuotaDesk-limpeza-2026-12-07_185557" && trash.Any(t => t.Name == " nome com espaço "),
            $"Lixeira: lista lida, maior primeiro; '.', '..', nomes com '/' e Mac-Exchange ficam fora ({trash.Count} de 9)");
        var script = MacCleanupForm.EmptyTrashScript(trash.Append(new MacCleanupForm.TrashEntry("../../etc", 1)).Append(new MacCleanupForm.TrashEntry("it's", 3)));
        var rmLines = script.Split('\n').Where(l => l.Contains("rm ", StringComparison.Ordinal)).ToList();
        Check(rmLines.Count == 1 && rmLines[0].Contains("rm -rf -- \"$Q\"", StringComparison.Ordinal) && script.Contains("Q=\"$TR/.quotadesk-apagando-", StringComparison.Ordinal) && script.Contains("P=\"$TR/$1\"", StringComparison.Ordinal)
            && script.Contains("TR=\"$HOME/.Trash\"", StringComparison.Ordinal) && script.Contains("case \"$P\" in \"$HOME\"/.Trash/*)", StringComparison.Ordinal),
            "Esvaziar: um só rm, só em \"$HOME/.Trash/<nome>\", conferido de novo no Mac");
        Check(!script.Contains("/Volumes", StringComparison.Ordinal) && !script.Contains("../../etc", StringComparison.Ordinal) && script.Contains("*/*|*[mM][aA][cC]-[eE][xX][cC][hH][aA][nN][gG][eE]*", StringComparison.Ordinal)
            && script.Contains("gone 'it'\\''s' 67", StringComparison.Ordinal) && script.Contains("[ -L \"$TR\" ]", StringComparison.Ordinal),
            "Esvaziar: nada fora da Lixeira, nomes com '/' barrados aqui e no Mac, aspas seguras, Lixeira que é atalho recusada");
        Check(script.Contains("[ \"$K\" -le \"$2\" ] || { back; echo \"MUDOU", StringComparison.Ordinal) && script.Contains("gone 'QuotaDesk-limpeza-2026-12-07_185557' 5557064", StringComparison.Ordinal),
            "Esvaziar: só o que foi medido; o que cresceu depois fica (MUDOU)");
        Check(MacCleanupForm.TrashScript.Contains("-mindepth 1 -maxdepth 1", StringComparison.Ordinal) && !MacCleanupForm.TrashScript.Contains("rm ", StringComparison.Ordinal),
            "Esvaziar: a conferência só lista o primeiro nível de ~/.Trash, sem apagar");
        using (var confirm = MacCleanupForm.TrashConfirm(trash, 1f))
        {
            var buttons = confirm.Controls.OfType<Button>().ToList();
            var no = buttons.Single(b => b.DialogResult == DialogResult.Cancel);
            var yes = buttons.Single(b => b.DialogResult == DialogResult.OK);
            Check(confirm.AcceptButton == no && confirm.CancelButton == no && no.Text == "Não" && yes.Text == "Esvaziar de vez",
                "Esvaziar: a confirmação tem \"Não\" como padrão (Enter e Esc não apagam)");
            Check(confirm.Controls.OfType<Label>().Any(l => l.Text.Contains("não dá para desfazer", StringComparison.Ordinal) && l.ForeColor == Theme.Amber),
                "Esvaziar: aviso de exclusão definitiva em âmbar");
        }

        // The Trash read in full: total, raw count and what is inside the app's folders.
        const string trashOut = "@@TRASHLIST\n5557000\tQuotaDesk-limpeza-2026-12-08_160311\n400400\tClaude.dmg\n8\t.DS_Store\n\tsem-tamanho\n@@TRASHTOTAL\n5957500\n4\n"
            + "@@TRASHINSIDE\nQuotaDesk-limpeza-2026-12-08_160311\t3700000\t1-quadros\nQuotaDesk-limpeza-2026-12-08_160311\t1200000\t2-_render_V\nOutra\t9\tx\n@@END\n";
        var reading = MacCleanupForm.ReadTrash(trashOut);
        Check(reading.Entries.Count == 3 && reading.TotalKb == 5957500 && reading.RawCount == 4 && reading.Unlisted == 1
            && reading.Inside.Count == 1 && reading.Inside["QuotaDesk-limpeza-2026-12-08_160311"].Count == 2,
            $"Lixeira: total, contagem e o que há dentro das pastas do QuotaDesk lidos; 1 entrada sem tamanho conta como não listada ({reading.Unlisted})");
        var denied = MacCleanupForm.ReadTrash("@@TRASHLIST\n@@TRASHTOTAL\n6417704\n0\n@@TRASHINSIDE\n@@END\n");
        Check(denied.Entries.Count == 0 && denied.Unlisted > 0, "Lixeira com tamanho mas sem lista (permissão negada): não é tratada como vazia");
        var empty = MacCleanupForm.ReadTrash("@@TRASHLIST\n@@TRASHTOTAL\n0\n0\n@@TRASHINSIDE\n@@END\n");
        Check(empty.Entries.Count == 0 && empty.Unlisted == 0, "Lixeira vazia de verdade: zero e nada a listar");
        Check(MacCleanupForm.MovedName("3-_render_v5") == "_render_v5" && MacCleanupForm.MovedName("abc-1") == "abc-1"
            && MacCleanupForm.CleanupWhen("QuotaDesk-limpeza-2026-12-08_160311", new DateTime(2026, 12, 8)) == "hoje às 16:03"
            && MacCleanupForm.CleanupWhen("QuotaDesk-limpeza-2026-12-07_185557", new DateTime(2026, 12, 8)) == "07/12 às 18:55"
            && MacCleanupForm.CleanupWhen("Claude.dmg", DateTime.Today) is null,
            "Lixeira: nome original sem o número da mudança; data da limpeza legível (hoje às 16:03)");
        Check(MacCleanupForm.TrashScript.Contains("@@TRASHTOTAL", StringComparison.Ordinal) && MacCleanupForm.TrashScript.Contains("\"$TR\"/QuotaDesk-limpeza-*", StringComparison.Ordinal)
            && MacCleanupForm.TrashScript.Contains("[ ! -L \"$d\" ]", StringComparison.Ordinal) && !MacCleanupForm.TrashScript.Contains("rm ", StringComparison.Ordinal)
            && !MacCleanupForm.TrashScript.Contains("mv ", StringComparison.Ordinal),
            "Esvaziar: a conferência também mede o total e olha dentro das pastas do QuotaDesk (sem seguir atalhos), só lendo");
        using (var confirm = MacCleanupForm.TrashConfirm(reading, 1f, afterMove: true, new DateTime(2026, 12, 8, 17, 0, 0)))
        {
            var labels = confirm.Controls.OfType<Label>().ToList();
            var body = labels.Skip(1).ToList();
            Check(body.Count > 0 && body[0].Text.Contains("não dá para desfazer", StringComparison.Ordinal) && body[0].ForeColor == Theme.Amber,
                "Esvaziar: o aviso âmbar vem logo abaixo do título");
            Check(labels.Any(l => l.Text.Contains("Limpeza do QuotaDesk de hoje às 16:03", StringComparison.Ordinal))
                && labels.Any(l => l.Text.Contains("dentro: quadros, _render_V", StringComparison.Ordinal)),
                "Esvaziar: as pastas do QuotaDesk mostram o que tem dentro (quadros, _render_V) e que são de hoje");
            Check(!labels.Any(l => l.Text.Contains(".DS_Store", StringComparison.Ordinal)) && !labels.Any(l => l.Text.Contains("~/.Trash", StringComparison.Ordinal))
                && labels.Any(l => l.Text.Contains("Claude.dmg", StringComparison.Ordinal) && l.Text.Contains("não veio do QuotaDesk", StringComparison.Ordinal)),
                "Esvaziar: sem .DS_Store e sem termo técnico; avisa o que não veio do QuotaDesk");
            Check(labels.Any(l => l.Text.Contains("1 item não pôde ser listado", StringComparison.Ordinal) && l.ForeColor == Theme.Amber)
                && labels.Any(l => l.Text.Contains("o espaço no disco só volta", StringComparison.Ordinal)) && labels[0].Text.Contains("agora e liberar", StringComparison.Ordinal),
                "Esvaziar logo depois de mover: pergunta se libera o espaço agora e conta o que não foi listado");
        }
        using (var confirm = MacCleanupForm.TrashConfirm(MacCleanupForm.ReadTrash("@@TRASHLIST\n100\tQuotaDesk-limpeza-2026-12-08_160311\n@@TRASHTOTAL\n100\n1\n@@END\n"), 1f))
            Check(confirm.Controls.OfType<Label>().Any(l => l.Text.Contains("Tudo aqui veio das limpezas do QuotaDesk", StringComparison.Ordinal)),
                "Esvaziar: com só pastas do QuotaDesk, avisa que o conteúdo delas vai junto (não fica calado)");
    }

    private static void Draw(string folder, string name, MacState state, float cardWidth = 276)
    {
        var w = (int)cardWidth + 24;
        const int h = 330;
        using var bmp = new Bitmap(w * 2, h * 2, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            g.Clear(Color.FromArgb(14, 16, 26));
            g.ScaleTransform(2, 2);
            PcPaint.MacCard(g, new RectangleF(12, 16, cardWidth, 296), state, false, 0, null, false);
        }
        bmp.Save(Path.Combine(folder, name + ".png"), ImageFormat.Png);
    }
}
