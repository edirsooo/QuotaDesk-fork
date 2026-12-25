using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;

namespace AIUsageMonitor;

/// <summary>--selftest-extras: credit alerts, read health, history, costs, phone server, update feed, table routing.</summary>
internal static class ExtrasChecks
{
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hwnd, int index);

    public static string Run(string folder)
    {
        var log = new List<string>();
        void Check(string label, bool condition) => log.Add($"{(condition ? "PASS" : "FAIL")} {label}");
        var root = Path.Combine(folder, "selftest-extras-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(root);
        var now = DateTimeOffset.Now;

        foreach (var (name, ok) in NoticePopupChecks.Run()) Check(name, ok);
#if WITH_CENTRAL
        foreach (var (name, ok) in ApprovalBarChecks.Run()) Check(name, ok);
        foreach (var (name, ok) in T3ApprovalsChecks.Run()) Check(name, ok);
        foreach (var (name, ok) in MacApprovalsChecks.Run()) Check(name, ok);
        foreach (var (name, ok) in MacMirrorChecks.Run()) Check(name, ok);
#endif

        // Expiring credits.
        ProviderSnapshot Q(double available, double? allowance, DateTimeOffset? renews, DateTimeOffset? at = null) =>
            new("Magnific", [], at ?? now.AddMinutes(-10)) { Credits = new CreditFigures(available, allowance, null, true), RenewsAt = renews };
        var soon = CreditAlerts.ExpiryOf("magnific", Q(380, 1000, now.AddDays(2)), now, 3);
        Check("créditos sobrando 2 dias antes da renovação geram aviso", soon is { Left: 380 });
        Check("linha do cartão diz quantos dias e quanto sobra", soon is not null && CreditAlerts.CardLine(soon) == $"VENCE EM {(soon.RenewsAt.LocalDateTime.Date - DateTime.Now.Date).Days} DIAS · SOBRAM 380");
        Check("renovação longe não avisa", CreditAlerts.ExpiryOf("magnific", Q(380, 1000, now.AddDays(10)), now, 3) is null);
        Check("sobra pequena (menos de 5%) não avisa", CreditAlerts.ExpiryOf("magnific", Q(20, 1000, now.AddDays(1)), now, 3) is null);
        Check("leitura antiga não avisa", CreditAlerts.ExpiryOf("magnific", Q(380, 1000, now.AddDays(1), now.AddDays(-3)), now, 3) is null);
        Check("créditos extras acima da franquia não contam como perdidos", CreditAlerts.ExpiryOf("magnific", Q(1500, 1000, now.AddDays(1)), now, 3)?.Left == 1000);
        var creative = new AgentStatus("creative", "Criativos", ActivityState.Idle, false, "", "", Q(380, 1000, now.AddDays(2)))
            { Services = [("magnific", Q(380, 1000, now.AddDays(2)), true)] };
        var alerts = new CreditAlerts(Path.Combine(root, "alerts.json"));
        Check("primeiro aviso do ciclo sai", alerts.Check(creative, now, 3, _ => false).Count == 1);
        Check("mesmo ciclo não repete o aviso", alerts.Check(creative, now, 3, _ => false).Count == 0);
        Check("aviso continua não repetido depois de reiniciar o app", new CreditAlerts(Path.Combine(root, "alerts.json")).Check(creative, now, 3, _ => false).Count == 0);
        var annotated = CreditAlerts.Annotate(creative, now, 3, id => id == "x");
        Check("cartão recebe a linha de aviso", annotated.Services![0].Snapshot.Alert?.StartsWith("VENCE") == true);
        var broken = CreditAlerts.Annotate(creative, now, 3, _ => true);
        Check("leitura quebrada tem prioridade e é grave", broken.Services![0].Snapshot is { AlertSevere: true, Alert: "LEITURA FALHOU · SITE MUDOU?" });

        // The status row's own animation frames leave no rectangle around it, in both looks, at rest and hovered.
        var look = Theme.Modern;
        try
        {
            foreach (var modern in new[] { true, false })
                foreach (var state in new[] { ActivityState.Working, ActivityState.Waiting, ActivityState.Idle })
                {
                    Theme.Modern = modern;
                    using var panel = new MonitorForm();
                    panel.ShowData(new[] { ("codex", "Codex"), ("claude", "Claude Code"), ("antigravity", "Antigravity"), ("creative", "Criativos") }
                        .Select(x => new AgentStatus(x.Item1, x.Item2, state, false, "", "", Q(380, 1000, now.AddDays(2)))).ToList());
                    foreach (var hover in new[] { null, "card", "info" })
                    {
                        var painted = panel.FullPaints;
                        Check($"status sem retângulo: {(modern ? "Moderno" : "Escritório")}, {state}, mouse {hover ?? "fora"}",
                            panel.StatusEdgeLeaks(hover, Path.Combine(root, $"status-{(modern ? "moderno" : "escritorio")}-{state}-{hover ?? "fora"}")) == 0);
                        Check($"pulso repinta só a linha do status: {(modern ? "Moderno" : "Escritório")}, {state}, mouse {hover ?? "fora"}", panel.FullPaints == painted);
                    }
                }
        }
        finally { Theme.Modern = look; }

        // the office redraws only the windows of its base and composes a frame once (see VoxelOffice.Checks).
        foreach (var (name, ok) in VoxelOffice.Checks()) Check(name, ok);

        // a piece of the panel painted on its own (the refresh button's spin, the card the pointer came to)
        // leaves out what stands outside it. Each piece must come out as the same piece of the panel painted whole.
        var clock = AnimClock.Fixed;
        try
        {
            AnimClock.Fixed = 1000;   // cats and blinks stand still between the two paintings
            foreach (var modern in new[] { true, false })
            {
                Theme.Modern = modern;
                var name = modern ? "Moderno" : "Escritório";
                using var panel = new MonitorForm();
                panel.ShowData(new[] { ("codex", "Codex"), ("claude", "Claude Code"), ("antigravity", "Antigravity"), ("creative", "Criativos") }
                    .Select(x => new AgentStatus(x.Item1, x.Item2, ActivityState.Working, false, "", "", Q(380, 1000, now.AddDays(2)))).ToList());
                panel.ShowTodo(true, TodoView.Empty);
                panel.ShowPc(true, new PcSnapshot(now, 28, null, 75, true, "GPU", 40, 59, null, null, null, 0, 22.1, 32,
                    [new("E", 1024, 409, null, null, 0), new("C", 512, 184, null, null, 0)], false, null, [], [], [], null, [], PcVerdict.Free), [], new PcLimits(85, 97, 90, 50));
                _ = panel.Handle;
                string[] items = ["refresh", "close", "gear", "sound", "central", "card0", "card1", "info2", "card3", "org", "pc"];
                void Pieces(string label, int tile, System.Drawing.Size? fit)
                {
                    var pieces = panel.ClipDiffs(tile, items, fit);
                    if (pieces.Diffs > 0) { panel.ClipDiffsSeen.Clear(); pieces = panel.ClipDiffs(tile, items, fit); }   // the minute may turn between two paintings
                    var same = pieces.Pieces > 30 && pieces.Diffs == 0 && pieces.LeftOut > 0;
                    Check(label + (same ? "" : $" [{pieces.Pieces} pedaços, {pieces.Diffs} pixels diferentes, {pieces.LeftOut} partes deixadas de fora; {string.Join(" | ", panel.ClipDiffsSeen)}]"), same);
                    panel.ClipDiffsSeen.Clear();
                }
                Pieces($"pedaço pintado sozinho é igual ao mesmo pedaço do painel inteiro: {name}", 80, null);
                // The other arrangements: a room above each card (tall window), rooms beside the cards, the narrow column.
                foreach (var (shape, fit) in new[] { ("em pé", new System.Drawing.Size(1052, 1423)), ("deitada", new System.Drawing.Size(1920, 1080)), ("estreita", new System.Drawing.Size(700, 1400)), ("baixa", new System.Drawing.Size(1500, 560)) })
                    Pieces($"pedaço pintado sozinho, janela {shape}: {name}", 128, fit);
                Check($"giro do botão de atualizar não pinta salas nem cartões: {name}", panel.HoverPixels("refresh") is { IsEmpty: false } spin && panel.PaintsFor(spin) == (0, 0));
                Check($"mouse num cartão repinta o cartão, não as salas: {name}",
                    panel.HoverPixels("card1") is { IsEmpty: false } card && panel.PaintsFor(card) is (0, >= 1 and <= 3));
                Check($"sala sem realce não pede repintura: {name}", panel.HoverPixels("scene") is { IsEmpty: true });
            }
        }
        finally { Theme.Modern = look; AnimClock.Fixed = clock; }

        // Read health.
        ReadHealth.Missed("suno", now, root);
        ReadHealth.Missed("suno", now.AddMinutes(10), root);
        Check("falhas na mesma visita não bastam", !ReadHealth.Broken("suno", root));
        ReadHealth.Missed("suno", now.AddMinutes(50), root);
        Check("duas visitas sem saldo = leitura quebrada", ReadHealth.Broken("suno", root));
        ReadHealth.Read("suno", now.AddMinutes(51), root);
        Check("uma leitura boa encerra a falha", !ReadHealth.Broken("suno", root));

        // the 5 s clock opens a health file again only when it changed (MonitorContext.HealthOf).
        File.SetLastWriteTimeUtc(Path.Combine(root, "suno-health.json"), DateTime.UtcNow.AddMinutes(-2));
        var healthReads = MonitorContext.HealthReads;
        var healthFirst = MonitorContext.HealthOf("suno", root);
        var healthSecond = MonitorContext.HealthOf("suno", root);
        Check("saúde da leitura: arquivo parado é aberto uma vez só", MonitorContext.HealthReads == healthReads + 1 && ReferenceEquals(healthFirst, healthSecond) && healthFirst == ReadHealth.Load("suno", root));
        ReadHealth.Missed("suno", now.AddHours(3), root);
        Check("saúde da leitura: arquivo regravado é lido de novo, na hora", MonitorContext.HealthOf("suno", root) is { LastFail: not null } && MonitorContext.HealthOf("suno", root) == ReadHealth.Load("suno", root));
        File.SetLastWriteTimeUtc(Path.Combine(root, "suno-health.json"), DateTime.UtcNow.AddMinutes(-2));
        MonitorContext.HealthOf("suno", root);
        ReadHealth.Read("suno", now.AddHours(4), root);
        Check("saúde da leitura: a leitura boa depois de guardada a falha aparece na hora", MonitorContext.HealthOf("suno", root) is { FirstFail: null, LastRead: not null });
        Check("saúde da leitura: serviço sem arquivo continua sem falha", MonitorContext.HealthOf("nenhum", root) is { FirstFail: null, Visits: 0, LastRead: null });

        // History.
        var history = new UsageHistory(Path.Combine(root, "history"));
        var t0 = now.AddHours(-30);
        UsageHistory.Point P(double minutes, string key, double? used = null, double? credits = null, double? allowance = null, DateTimeOffset? reset = null) =>
            new(t0.AddMinutes(minutes), key, used, credits, allowance, reset);
        Check("primeiro ponto é gravado", history.Record([P(0, "claude:weekly", 10)]) == 1);
        Check("mesmo valor em 3 min não grava", history.Record([P(3, "claude:weekly", 10)]) == 0);
        Check("mudança de 1 ponto depois de 5 min grava", history.Record([P(6, "claude:weekly", 12)]) == 1);
        Check("sem mudança grava de novo depois de 20 min", history.Record([P(30, "claude:weekly", 12)]) == 1);
        Check("histórico relido do disco", history.Load(t0.AddMinutes(-1), now).Count == 3);
        var reset = t0.AddMinutes(300);
        var series = new[] { P(0, "codex:weekly", 10, reset: reset), P(100, "codex:weekly", 60, reset: reset), P(200, "codex:weekly", 97, reset: reset), P(320, "codex:weekly", 2, reset: reset.AddDays(7)) };
        var cycles = UsageHistory.Cycles(series, "codex:weekly");
        Check("renovação da semana registra o pico usado (97%)", cycles.Count == 1 && cycles[0].Peak == 97);
        var renew = t0.AddMinutes(200);
        var credit = new[] { P(0, "credit:magnific", credits: 1000, allowance: 1000, reset: renew), P(60, "credit:magnific", credits: 900, allowance: 1000, reset: renew),
            P(120, "credit:magnific", credits: 850, allowance: 1000, reset: renew), P(240, "credit:magnific", credits: 1000, allowance: 1000, reset: renew.AddMonths(1)) };
        Check("créditos gastos somam só as quedas (150)", UsageHistory.SpentPerDay(credit, "credit:magnific").Values.Sum() == 150);
        Check("sobra na renovação = saldo antes da recarga (850)", UsageHistory.LeftAtRenewals(credit, "credit:magnific") is [{ Left: 850 }]);

        // Costs.
        var lines = Costs.Lines([creative], credit, new Dictionary<string, double> { ["magnific"] = 100, ["claude"] = 550 }, now);
        var mag = lines.First(l => l.Id == "magnific");
        Check("custo por crédito = preço ÷ franquia (R$ 0,10)", mag.PerCredit is { } pc && Math.Abs(pc - 0.1) < 1e-9);
        Check("total mensal soma as assinaturas", Costs.Totals(lines).Monthly == 650);
        // Flow is paid inside Google AI Pro (no price of its own, even if one was typed before).
        var flowNow = DateTimeOffset.Now;
        var flowSnap = new ProviderSnapshot("Flow", [], flowNow) { Credits = new CreditFigures(500, 1000, 500, true), RenewsAt = flowNow.AddDays(10) };
        var flowAgent = new AgentStatus("creative", "", ActivityState.Idle, false, "", "", flowSnap) { Services = [("flow", flowSnap, true)] };
        var flowLine = Costs.Lines([flowAgent], [], new Dictionary<string, double> { ["flow"] = 100 }, flowNow).First(l => l.Id == "flow");
        Check("Flow entra no plano Google AI Pro, sem preço próprio", flowLine.Price is null && flowLine.IncludedIn == "Google AI Pro" && flowLine.Waste is null);
        Check("IA sem histórico de renovação não inventa desperdício", lines.First(l => l.Id == "claude").Waste is null);

        // Phone server.
        var (path, query) = PhoneServer.Split("/api/status?k=a%2Bb&x=1");
        Check("endereço com chave é separado corretamente", path == "/api/status" && query["k"] == "a+b");
        QuotaBoard.Publish([creative]);
        Check("estado em JSON tem o cartão de créditos", PhoneServer.StatusJson(now).Contains("\"credit:magnific\""));
        Check("resumo de texto cita o serviço", QuotaBoard.Summary(now).Contains("Magnific"));
        var port = 18790 + Random.Shared.Next(0, 400);
        using (var server = new PhoneServer(port, "chave-teste", () => Task.FromResult<byte[]?>(null)))
        {
            server.Start();
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            int Status(string url) { try { return (int)http.GetAsync($"http://127.0.0.1:{port}{url}").Result.StatusCode; } catch (AggregateException) { return -1; } }
            Check("servidor recusa sem a chave", Status("/api/status") == 403);
            Check("servidor recusa chave errada", Status("/api/status?k=outra") == 403);
            Check("servidor entrega o estado com a chave", Status("/api/status?k=chave-teste") == 200);
            int RawStatus(string target)
            {
                using var tcp = new System.Net.Sockets.TcpClient("127.0.0.1", port);
                var s = tcp.GetStream();
                s.Write(System.Text.Encoding.ASCII.GetBytes($"GET {target} HTTP/1.1\r\nHost: 127.0.0.1:{port}\r\nConnection: close\r\n\r\n"));
                var buf = new byte[64];
                var n = s.Read(buf, 0, buf.Length);
                var line = System.Text.Encoding.ASCII.GetString(buf, 0, n).Split("\r\n")[0];
                return line.Split(' ') is [_, var code, ..] && int.TryParse(code, out var c) ? c : -1;
            }
            Check("página do celular abre", http.GetStringAsync($"http://127.0.0.1:{port}/?k=chave-teste").Result.Contains("QUOTADESK"));
            Check("URL malformada retorna 400 sem derrubar o servidor", RawStatus("/%ZZ") == 400);
            Check("arquivo fora do manifesto não é servido", Status("/update/f/..%2F..%2Fsettings.json") == 404);
        }

        // Update feed.
        Check("pacote leva só binários, fontes e páginas", UpdateFeed.Shipped("QuotaDesk.dll") && UpdateFeed.Shipped("fonts/JetBrainsMono-Regular.ttf") && UpdateFeed.Shipped("central/chat.html") && UpdateFeed.Shipped("central/markdown.js") && UpdateFeed.Shipped("central/diff-view.css")
            && !UpdateFeed.Shipped("settings.json") && !UpdateFeed.Shipped("../x.dll") && !UpdateFeed.Shipped("assets/x.png"));
        var fakeApp = Path.Combine(root, "app");
        Directory.CreateDirectory(fakeApp);
        File.WriteAllText(Path.Combine(fakeApp, "QuotaDesk.exe"), "x");
        for (var i = 0; i < 12; i++) File.WriteAllText(Path.Combine(fakeApp, $"lib{i}.dll"), "dll " + i);
        using (var key = ECDsa.Create(ECCurve.NamedCurves.nistP256))
        {
            var keyFile = Path.Combine(root, "outra-chave.txt");
            File.WriteAllText(keyFile, Convert.ToBase64String(key.ExportPkcs8PrivateKey()));
            Check("publicação grava manifesto e assinatura", UpdateFeed.Publish(fakeApp, keyFile, TextWriter.Null) == 0 && File.Exists(Path.Combine(root, "update-feed", "manifest.sig")));
            var bytes = File.ReadAllBytes(Path.Combine(root, "update-feed", "manifest.json"));
            Check("assinatura de outra chave é recusada", UpdateFeed.Verify(bytes, File.ReadAllText(Path.Combine(root, "update-feed", "manifest.sig"))) is null);
        }
        Check("manifesto sem assinatura é recusado", UpdateFeed.Verify("{}"u8.ToArray(), "AAAA") is null);
        Check("endereço do outro PC vira a URL do feed", string.Equals(AutoUpdater.Normalize("pc-exemplo"), "http://pc-exemplo:8790/update/", StringComparison.OrdinalIgnoreCase) && AutoUpdater.Normalize("http://192.168.0.5:9000") == "http://192.168.0.5:9000/update/");
        Check("instalação nova recusa um feed antigo", AutoUpdater.OwnBuild is { Length: 14 } own && AutoUpdater.IsOlder("20261125000000", AutoUpdater.Newest(null, own)) && AutoUpdater.Newest("20991231000000", own) == "20991231000000" && AutoUpdater.Newest(null, null) is null);
        {
            using var typed = new Form { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(-9000, -9000), Opacity = 0 };
            Check("atualização: janela que não aparece não segura", AutoUpdater.InputWindow([typed]) is null);
            typed.Show();
            Check("atualização: qualquer janela aberta segura, mesmo desconhecida", AutoUpdater.InputWindow([typed]) == typed);
            typed.Close();
            Check("atualização: fechada, solta", AutoUpdater.InputWindow([typed]) is null);
        }
        Check("troca da versão espera o app fechar sem prazo (a limpeza pode estar devolvendo arquivos)", AutoUpdater.SwapScript.Contains("Wait-Process -Id $Wait") && !AutoUpdater.SwapScript.Contains("-Timeout"));
        var swap = AutoUpdater.SwapStartInfo(@"C:\Teste & validação\QuotaDesk", @"C:\Teste & validação\Nova");
        Check("atualização executa código embutido, com caminhos separados", swap.ArgumentList.Contains("-EncodedCommand")
            && !swap.ArgumentList.Contains("-File") && swap.Environment["QD_SWAP_DEST"] == @"C:\Teste & validação\QuotaDesk");
        var updateLocal = new System.Net.IPEndPoint(System.Net.IPAddress.Parse("192.168.1.7"), 8790);
        bool FeedHost(params string[] hosts) => PhoneServer.UpdateHostAllowed(["GET /update/manifest.json HTTP/1.1", .. hosts], updateLocal, "EXEMPLO", "casa");
        Check("feed aceita o IP, nome e porta locais", FeedHost("Host: 192.168.1.7:8790") && FeedHost("Host: exemplo.casa:8790"));
        Check("feed exige um único Host local na porta certa", !FeedHost() && !FeedHost("Host: fora.casa:8790")
            && !FeedHost("Host: EXEMPLO:8791") && !FeedHost("Host: EXEMPLO:8790", "Host: EXEMPLO:8790"));
        bool FeedPeer(string local, string peer, string mask, bool tailnet = false) => PhoneServer.UpdatePeerAllowed(
            System.Net.IPAddress.Parse(local), System.Net.IPAddress.Parse(peer), System.Net.IPAddress.Parse(mask), tailnet);
        Check("feed aceita loopback, a própria sub-rede e a interface Tailscale", FeedPeer("127.0.0.1", "127.0.0.1", "255.0.0.0")
            && FeedPeer("192.168.1.7", "192.168.1.8", "255.255.255.0") && FeedPeer("100.64.1.9", "100.111.1.7", "255.255.255.255", true));
        Check("feed recusa outras sub-redes, link-local e CGNAT comum", !FeedPeer("192.168.1.7", "192.168.2.7", "255.255.255.0")
            && !FeedPeer("169.254.1.5", "169.254.1.8", "255.255.0.0") && !FeedPeer("100.64.1.9", "100.111.1.7", "255.255.255.255"));
        Check("versão mais antiga que a instalada é recusada", AutoUpdater.IsOlder("20261120120000", "20261121090000") && !AutoUpdater.IsOlder("20261121100000", "20261121090000") && !AutoUpdater.IsOlder("20261121100000", null));
        Check("servidor só atende a rede de casa", PhoneServer.IsHomeNetwork(System.Net.IPAddress.Parse("192.168.0.12")) && PhoneServer.IsHomeNetwork(System.Net.IPAddress.Parse("10.1.2.3")) &&
            PhoneServer.IsHomeNetwork(System.Net.IPAddress.Parse("172.20.0.1")) && PhoneServer.IsHomeNetwork(System.Net.IPAddress.Parse("::ffff:192.168.1.5")) &&
            !PhoneServer.IsHomeNetwork(System.Net.IPAddress.Parse("8.8.8.8")) && !PhoneServer.IsHomeNetwork(System.Net.IPAddress.Parse("172.32.0.1")) &&
            !PhoneServer.IsHomeNetwork(System.Net.IPAddress.Parse("2001:4860::1")));
        using (var renewal = ToolToast.KindBitmap(NoticeKind.Renewal, 64))
            Check("ícone do aviso é desenhado", renewal.Width == 64 && renewal.GetPixel(32, 32).A > 0);
        Check("cada tipo de aviso tem ícone próprio", Enum.GetValues<NoticeKind>().Select(k =>
        {
            using var b = ToolToast.KindBitmap(k, 64);
            var sb = new System.Text.StringBuilder();
            for (var y = 0; y < 64; y += 4) for (var x = 0; x < 64; x += 4) sb.Append(b.GetPixel(x, y).ToArgb().ToString("X8"));
            return sb.ToString();
        }).Distinct().Count() == Enum.GetValues<NoticeKind>().Length);

        // History retry under file lock, renewal peak preservation, month rollover, and zero duplicates.
        var retryDir = Path.Combine(root, "history-retry");
        var retryHistory = new UsageHistory(retryDir);
        var m1End = new DateTimeOffset(new DateTime(2026, 10, 31, 23, 40, 0, DateTimeKind.Local));
        var m2Start = new DateTimeOffset(new DateTime(2026, 11, 1, 0, 2, 0, DateTimeKind.Local));
        var m2File = Path.Combine(retryDir, "usage-2026-11.jsonl");
        Directory.CreateDirectory(retryDir);
        File.WriteAllText(m2File, "");
        var savedBeforeLock = retryHistory.Record([new(m1End, "claude:weekly", 96, ResetsAt: m1End.AddMinutes(25))]);
        int savedWhileLocked;
        using (new FileStream(m2File, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
        {
            savedWhileLocked = retryHistory.Record([
                new(m1End.AddMinutes(15), "claude:weekly", 98, ResetsAt: m1End.AddMinutes(25)),
                new(m2Start, "claude:weekly", 2, ResetsAt: m2Start.AddDays(7))
            ]);
        }
        var savedAfterUnlock = retryHistory.Record([new(m1End.AddMinutes(15), "claude:weekly", 98, ResetsAt: m1End.AddMinutes(25))]);
        var retriedPoints = retryHistory.Load(m1End.AddMinutes(-1), m2Start.AddMinutes(5));
        var retriedCycles = UsageHistory.Cycles(retriedPoints, "claude:weekly");
        Check("Bloqueio no mês novo preserva fila, desbloqueio grava pico e renovação sem duplicar",
            savedBeforeLock == 1 && savedWhileLocked == 1 && retryHistory.PendingCount == 0 && savedAfterUnlock == 1 &&
            retriedPoints.Count == 3 && retriedCycles is [{ Peak: 98 }]);

        var pressureDir = Path.Combine(root, "history-pressure");
        Directory.CreateDirectory(pressureDir);
        var pressureFile = Path.Combine(pressureDir, "usage-2026-11.jsonl");
        File.WriteAllText(pressureFile, "");
        var pressureHistory = new UsageHistory(pressureDir);
        using (new FileStream(pressureFile, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
        {
            var baseT = new DateTimeOffset(2026, 11, 2, 10, 0, 0, TimeSpan.FromHours(-3));
            var flood = Enumerable.Range(0, 4100).Select(i =>
                new UsageHistory.Point(baseT.AddMinutes(i * 6), "codex:weekly", i == 1500 ? 95 : i % 10, ResetsAt: baseT.AddHours(i >= 1501 ? 200 : 100))).ToList();
            pressureHistory.Record(flood);
        }
        pressureHistory.Record([]);
        var afterPressure = pressureHistory.Load(new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 12, 31, 0, 0, 0, TimeSpan.Zero));
        Check("Pressão acima de 4000 sinaliza descarte e preserva pico de renovação",
            pressureHistory.DroppedCount > 0 && pressureHistory.QueuePressured && pressureHistory.QueueWarning is not null &&
            UsageHistory.Cycles(afterPressure, "codex:weekly").Any(c => Math.Abs(c.Peak - 95) < 0.01));

        // DockForm shares one visual state and coalesces UI-cycle redraws.
        DockForm.ClockOverrideForTests = () => now;
        try
        {
            using var dock = new DockForm { FixedLocationForTests = new System.Drawing.Point(-8000, -8000) };
            AgentStatus MkDockAg(string id, string name, double pct) =>
                new(id, name, ActivityState.Idle, false, "", "", new ProviderSnapshot(name, [new LimitWindow("Semanal", pct, now.AddDays(3), WindowKind.Weekly)], now));
            var listA = new[] { MkDockAg("claude", "Claude", 50.1), MkDockAg("codex", "Codex", 50.3) };
            var limitsA = new PcLimits(85, 97, 90, 50);
            var pcA = new PcSnapshot(now, 40, null, null, true, "GPU", 20, null, null, null, null, 0, 8, 16, [], null, null, [], [], [], null, [], PcVerdict.Free);
            dock.Show();
            dock.StopPointerPollForTests();
            dock.ShowData(listA);
            dock.ShowPc(true, pcA, [], limitsA);
            dock.ShowTodo(true, TodoView.Empty with { Done = 1, Total = 3, NextTime = "15:00" });
            System.Windows.Forms.Application.DoEvents();
            var c0 = dock.RedrawBitmapCountForTests;
            dock.ShowData(listA);
            dock.ShowPc(true, pcA, [], limitsA);
            dock.ShowTodo(true, TodoView.Empty with { Done = 1, Total = 3, NextTime = "15:00" });
            System.Windows.Forms.Application.DoEvents();
            var sameCount = dock.RedrawBitmapCountForTests - c0;

            var listCoalesce = new[] { MkDockAg("claude", "Claude", 51.0), MkDockAg("codex", "Codex", 50.3) };
            dock.ShowData(listCoalesce);
            dock.ShowPc(true, pcA, [], new PcLimits(80, 97, 90, 50));
            dock.ShowTodo(true, TodoView.Empty with { Done = 2, Total = 3, NextTime = "15:00" });
            System.Windows.Forms.Application.DoEvents();
            var coalesceCount = dock.RedrawBitmapCountForTests - c0;

            dock.SetWideForTests(true);
            var wBase = dock.RedrawBitmapCountForTests;
            dock.SetHoverForTests(1);
            var hoverDiff = dock.RedrawBitmapCountForTests - wBase;
            dock.SetHoverForTests(-1);
            var wTarget = dock.RedrawBitmapCountForTests;
            // Change MostUsed target from codex (50.3) to claude (50.4) while both keep UsedRounded == 50.
            dock.ShowData([MkDockAg("claude", "Claude", 50.1), MkDockAg("codex", "Codex", 50.3)]);
            System.Windows.Forms.Application.DoEvents();
            var bPre = dock.RedrawBitmapCountForTests;
            dock.ShowData([MkDockAg("claude", "Claude", 50.4), MkDockAg("codex", "Codex", 50.3)]);
            System.Windows.Forms.Application.DoEvents();
            var targetDiff = dock.RedrawBitmapCountForTests - bPre;

            var bLim = dock.RedrawBitmapCountForTests;
            dock.ShowPc(true, pcA, [], new PcLimits(75, 97, 90, 50));
            System.Windows.Forms.Application.DoEvents();
            var limDiff = dock.RedrawBitmapCountForTests - bLim;

            Check("Dock não redesenha com estado idêntico e consolida atualizações do mesmo ciclo",
                sameCount == 0 && coalesceCount == 1 && hoverDiff == 1 && targetDiff == 1 && limDiff == 1);
        }
        finally { DockForm.ClockOverrideForTests = null; }
        DockChecks.Run(root, Check);

        // MonitorForm keyboard navigation uses stable IDs; Rotina opens TodoOpenRequested instead of toggling tasks;
        // tasks toggle only on their own action; focus survives resize and dialog return.
        {
            var t1 = new TodoView.Line("t1", "Revisar roteiro", false, "09:00", false);
            var t2 = new TodoView.Line("t2", "Publicar vídeo", false, "14:00", false);
            var todoView = TodoView.Empty with { Today = [t1, t2], Done = 0, Total = 2, NextTime = "09:00", NextText = "Revisar roteiro" };
            using var panel = new MonitorForm { StartPosition = FormStartPosition.Manual, Location = new System.Drawing.Point(-8000, -8000), ShowInTaskbar = false, TopMost = true };
            var openedTodo = 0;
            var toggledTasks = new List<string>();
            panel.TodoOpenRequested += () => openedTodo++;
            panel.TodoToggleRequested += id => toggledTasks.Add(id);
            panel.ShowData([new("claude", "Claude", ActivityState.Idle, false, "", "", new ProviderSnapshot("Claude", [new LimitWindow("Semanal", 30, now.AddDays(3), WindowKind.Weekly)], now))]);
            panel.ShowTodo(true, todoView);
            panel.Show();
            System.Windows.Forms.Application.DoEvents();

            for (var s = 0; s < 30 && panel.KeyNavIdForTests != "org"; s++) panel.PressDialogKeyForTests(System.Windows.Forms.Keys.Tab);
            var atOrg = panel.KeyNavIdForTests == "org";
            panel.PressDialogKeyForTests(System.Windows.Forms.Keys.Enter);
            panel.PressDialogKeyForTests(System.Windows.Forms.Keys.Space);
            var orgSafe = openedTodo == 2 && toggledTasks.Count == 0;

            panel.PressDialogKeyForTests(System.Windows.Forms.Keys.Right);
            var atTask1 = panel.KeyNavIdForTests == "orgtask:t1";
            panel.PressDialogKeyForTests(System.Windows.Forms.Keys.Space);
            var taskToggled = toggledTasks.SequenceEqual(["t1"]) && openedTodo == 2;

            panel.PressDialogKeyForTests(System.Windows.Forms.Keys.Tab | System.Windows.Forms.Keys.Shift);
            var shiftTabBack = panel.KeyNavIdForTests == "org";
            panel.PressDialogKeyForTests(System.Windows.Forms.Keys.Right);
            panel.Size = new System.Drawing.Size(panel.Width + 40, panel.Height + 30);
            System.Windows.Forms.Application.DoEvents();
            var keptAfterResize = panel.KeyNavIdForTests == "orgtask:t1";

            // Modal dialog close keeps focus/ID on MonitorForm.
            using (var modal = new System.Windows.Forms.Form { StartPosition = System.Windows.Forms.FormStartPosition.Manual, Location = new System.Drawing.Point(-8000, -8000), ShowInTaskbar = false, TopMost = true })
            {
                modal.Shown += (_, _) => modal.Close();
                modal.ShowDialog(panel);
            }
            System.Windows.Forms.Application.DoEvents();
            var keptAfterDialog = panel.KeyNavIdForTests == "orgtask:t1";

            // Screen reader DefaultAction on "Rotina" calls TodoOpenRequested without toggling t1.
            var acc = panel.AccessibilityObject;
            var orgIdx = Enumerable.Range(0, acc.GetChildCount()).FirstOrDefault(i => acc.GetChild(i)?.Name == "Rotina");
            acc.GetChild(orgIdx)?.DoDefaultAction();
            var item30Ok = atOrg && orgSafe && atTask1 && taskToggled && shiftTabBack && keptAfterResize && keptAfterDialog &&
                openedTodo == 3 && toggledTasks.SequenceEqual(["t1"]);
            Check($"Teclado e acessibilidade no Rotina chamam TodoOpenRequested, tarefa alterna só por sua ação e foco sobrevive" +
                (item30Ok ? "" : $" [atOrg={atOrg},orgSafe={orgSafe},atTask1={atTask1},taskToggled={taskToggled},shift={shiftTabBack},resize={keptAfterResize},dlg={keptAfterDialog},key={panel.KeyNavIdForTests},opened={openedTodo},toggled={string.Join(',', toggledTasks)}]"),
                item30Ok);

            // 21/12/2026: what the Narrator gets when the Tab moves: the part under the ring, by name, and no UI Automation provider
            // of the Form's own (it knows nothing of the drawn parts). And the "?" sheet opens without taking the keyboard.
            var heard = acc.GetFocused();
            Check("painel: o Narrador encontra pelo nome a parte em foco", heard?.Name == "Marcar tarefa: Revisar roteiro" &&
                heard.State.HasFlag(System.Windows.Forms.AccessibleStates.Focused) && SendMessage(panel.Handle, 0x3D, IntPtr.Zero, new IntPtr(-25)) == IntPtr.Zero);
            using var sheet = new InfoPopup();
            Check("ficha do \"?\": por cima pelo estilo da janela, não pela propriedade TopMost, que tira o teclado do painel",
                !sheet.TopMost && (GetWindowLong(sheet.Handle, -20) & 0x08000008) == 0x08000008);
        }

        // HistoryForm keeps bounds on DpiChanged and unhooks SystemEvents on Dispose without FormClosed.
        {
            var h = new UsageHistory(Path.Combine(root, "hist-item15"));
            var hf = new HistoryForm(h, () => [], AppSettings.Load(Path.Combine(root, "hist-settings.json")));
            var unhookedField = typeof(HistoryForm).GetField("_eventsUnsubscribed", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            hf.Dispose();
            Check("Dispose do Histórico remove SystemEvents mesmo sem FormClosed", unhookedField?.GetValue(hf) is true);
        }

        // a refusal of Telegram is not a message sent; a monitor unplugged does not keep the panel off screen.
        {
            var (why, wait) = TelegramBot.SendProblem(429, "{\"ok\":false,\"parameters\":{\"retry_after\":7}}");
            var (blocked, none) = TelegramBot.SendProblem(403, "{\"ok\":false}");
            Check("Telegram: 429 espera o tempo pedido; 403 diz que o bot foi bloqueado", wait == TimeSpan.FromSeconds(7) && why.Contains("demais") && none is null && blocked.Contains("bloqueado"));
            Check("Telegram: resposta estranha no 429 não derruba o envio", TelegramBot.SendProblem(429, "<html>").Wait is { TotalSeconds: > 0 });
            var main = System.Windows.Forms.Screen.PrimaryScreen!.WorkingArea;
            Check("painel fora de todos os monitores é percebido", MonitorForm.OffScreen(new System.Drawing.Rectangle(-90_000, -90_000, 600, 400)) && !MonitorForm.OffScreen(new System.Drawing.Rectangle(main.X + 20, main.Y + 20, 600, 400)));
        }

#if WITH_CENTRAL
        var claude = new AgentStatus("claude", "Claude Code", ActivityState.Idle, false, "", "", new ProviderSnapshot("Claude", [new LimitWindow("5 horas", 94, now.AddHours(1), WindowKind.FiveHour)], now));
        var codex = new AgentStatus("codex", "Codex", ActivityState.Idle, false, "", "", new ProviderSnapshot("Codex", [new LimitWindow("Semanal", 41, now.AddDays(2), WindowKind.Weekly)], now));
        var json = JsonSerializer.Serialize(CentralForm.QuotasMessage([claude, codex, creative]));
        Check("Mesa recebe a cota apertada de cada agente", json.Contains("\"claude\":{\"used\":94") && json.Contains("\"codex\":{\"used\":41") && !json.Contains("creative"));
#endif
        return string.Join(Environment.NewLine, log);
    }
}
