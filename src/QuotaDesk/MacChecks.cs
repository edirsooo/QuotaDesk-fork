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
    private const string Sample = """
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
        @@GPU
        "Device Utilization %"=14
        @@TOP
         4321 812.5 1048576   03:12 /opt/homebrew/bin/ffmpeg -y -i entrada.mov -c:v h264_videotoolbox "/Users/demo/Shared/Saida/Exemplo A_final.mp4"
          512  12.0  204800 1-02:03:04 /Applications/Example App.app/Contents/MacOS/Example
          600   3.0  102400   10:00 /usr/sbin/mDNSResponder
        @@HEAVY
         4321 812.5 1048576   03:12 /opt/homebrew/bin/ffmpeg -y -i entrada.mov -c:v h264_videotoolbox "/Users/demo/Shared/Saida/Exemplo A_final.mp4"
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
            Check(pc.GpuPercent == 14, $"GPU {pc.GpuPercent}%");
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

        // 4. The card's controls: seven, inside the card, none on top of another, above the footer box.
        var card = new RectangleF(12, 16, 276, 296);
        var cells = PcPaint.MacButtons(card);
        var footer = Theme.FooterBox(Theme.Lifted(card));
        Check(cells.Length == MacActions.Ids.Length, $"{cells.Length} controles para {MacActions.Ids.Length} ações");
        Check(cells.All(c => c.Left >= card.Left && c.Right <= card.Right && c.Bottom <= footer.Top), "controles dentro do cartão e acima da caixa da tarefa");
        Check(!cells.SelectMany((a, i) => cells.Skip(i + 1).Select(b => a.IntersectsWith(b))).Any(x => x), "nenhum controle sobre outro");
        Check(MacActions.Ids.Select(MacActions.Label).All(l => l.Length > 0) && MacActions.Ids.All(id => MacActions.Tip(id).Length > 0), "cada controle tem nome e dica");
        // air between the buttons (side by side and between rows) and under them, and no name overflowing,
        // on the wide card (three columns) and on the narrow one (six side by side).
        foreach (var w in new[] { 276f, 222f })
        {
            var c = PcPaint.MacButtons(new RectangleF(12, 16, w, 296));
            var foot = Theme.FooterBox(Theme.Lifted(new RectangleF(12, 16, w, 296)));
            var sideGaps = new[] { c[1].Left - c[0].Right, c[2].Left - c[1].Right, c[3].Left - c[2].Right, c[5].Left - c[4].Right, c[6].Left - c[5].Right };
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
            + "12\t/Users/demo/Projects/proj/cena.blend1\n500\t/var/folders/ab/xyz/T/remotion-webpack-bundle-1\n9\t/Volumes/Shared/Saida/x.tmp\n"
            + "9\t/Users/demo/Shared/y.tmp\n9\t/etc/hosts\n9\t/Users/demo/Projects\n@@END\n";
        var found = MacCleanupForm.Parse(listing);
        Check(found.Count == 4, $"Limpar: só caches e sobras de render entram na lista ({found.Count} de 8)");
        Check(found.All(f => !f.Path.Contains("Shared") && f.Path != "/etc/hosts" && f.Path != "/Users/demo/Projects"), "Limpar: Shared, outro disco, sistema e a pasta de projetos ficam de fora");
        Check(found.Single(f => f.Path.EndsWith("cycles")).Checked == false && found.Single(f => f.Path.EndsWith("Homebrew")).Checked, "Limpar: cache do Blender vem desmarcado, Homebrew marcado");
        var move = MacCleanupForm.MoveScript(["/Users/demo/Projects/it's.tmp"], new DateTime(2026, 12, 3, 18, 0, 0));
        Check(move.Contains("one '/Users/demo/Projects/it'\\''s.tmp' 1") && move.Contains(".Trash/QuotaDesk-limpeza-2026-12-03_180000")
            && !move.Contains("rm ") && move.Contains("*Shared*"), "Limpar: move para a Lixeira do Mac, sem rm, com aspas seguras e a Shared barrada");

        Check(MacCleanupForm.Parse(listing.Replace("@@HOME\n/Users/demo/\n", "")).Count == 0, "Limpar: sem a pasta do usuário lida no Mac, nada entra na lista");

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
