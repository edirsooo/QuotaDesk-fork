using System.Drawing;
using System.Drawing.Imaging;
using System.Windows.Forms;

namespace AIUsageMonitor;

internal static class Program
{
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int processId);

    [STAThread]
    private static int Main(string[] args)
    {
        // Previews with a given cast, whatever the settings say: --elenco1 (personal), --elenco2 (female), --elenco3 (male).
        if (args.Contains("--elenco3")) Cast.Set(Cast.Male);
        else if (args.Contains("--elenco2")) Cast.Set(Cast.Female);
        else if (args.Contains("--elenco1")) Cast.Set(Cast.Personal);
        // Previews of the modern panel: --moderno, whatever the settings say.
        if (args.Contains("--moderno")) Theme.Modern = true;
        args = args.Where(a => a is not ("--elenco1" or "--elenco2" or "--elenco3" or "--moderno")).ToArray();
        // Developer utilities (no tray, no single-instance lock):
        //   --export-icon <file.ico>   writes the application icon
        //   --preview <folder>         renders every visual state with SIMULATED data (watermarked) to PNG
        //   --snapshot <file.png>      renders the panel with the REAL local data to PNG
        // Render scripts report progress here; the running QuotaDesk picks the file up on its next reading:
        //   --render-status <id> <0..1 | 42% | done | failed> [title] [etaSeconds]
        if (args.Length >= 3 && args[0] == "--render-status") return RenderStatus.Write(args);
        // Self-tests see the same tabs on every computer: Orca's tab only where a check asks for it.
        if (args.Length > 0 && (args[0].StartsWith("--selftest", StringComparison.Ordinal) || args[0].StartsWith("--preview", StringComparison.Ordinal))) HostSystem.SelfTest = true;
        if (args.Length > 0 && args[0].StartsWith("--selftest", StringComparison.Ordinal)) { CentralSettings.OrcaInstalled = () => false; CentralSettings.HabblaudInstalled = () => false; }
        if (args.Length == 2 && args[0] is "--preview-personalizacao" or "--selftest-personalizacao")
        {
            ApplicationConfiguration.Initialize();
            if (args[0] == "--selftest-personalizacao") return PersonalizationChecks.Run(args[1]);
            PersonalizationChecks.Preview(args[1]);
            return 0;
        }
        // The UI watchdog's helper: --write-dump <pid> <file.dmp> writes a dump of a frozen QuotaDesk.
        if (args.Length == 3 && args[0] == "--write-dump") return UiWatchdog.WriteDump(args[1], args[2]);
        // Routine from the command line (scripts, other programs): see TodoCommand.
        if (args.Length >= 3 && args[0] == "--todo") return TodoCommand.Run(args);
        // The other process of --selftest-todo, always on the scratch file it is given (see TodoChecks.Other).
        if (args.Length >= 3 && args[0] == "--selftest-todo-outro") return TodoChecks.Other(args);
        if (args.Length == 2 && args[0] == "--selftest-todo")
        {
            var report = TodoChecks.Run(Path.GetDirectoryName(Path.GetFullPath(args[1]))!);
            File.WriteAllText(args[1], report);
            return report.Contains("FAIL") ? 1 : 0;
        }
#if WITH_CENTRAL
        if (args.Length == 2 && args[0] == "--selftest-orca-sync-live")
            return CentralOrcaChecks.RunLiveSyncCheck(Path.GetFullPath(args[1]));
        if (args.Length is 2 or 3 && args[0] == "--central-shot")
            return CentralChecks.Shoot(args[1], only: args.Length == 3 ? args[2] : null);
        if (args.Length is 2 or 3 && args[0] == "--central-diagnostic") return CentralChecks.Shoot(args[1], live: true, only: args.Length == 3 ? args[2] : null);
        // The sidebar lists as the Central would show them now, one conversation per line (to compare with the apps).
        if (args.Length == 2 && args[0] == "--central-list")
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var text = new System.Text.StringBuilder();
            foreach (var (name, list) in new[] { ("CLAUDE", ChatSessions.Claude(140)), ("CODEX", ChatSessions.Codex(140)) })
            {
                text.AppendLine($"== {name}: {list.Count} ({clock.ElapsedMilliseconds} ms)");
                foreach (var s in list) text.AppendLine($"{s.When:dd/MM HH:mm} | {s.Title} | {s.Cwd} | {s.Id}");
            }
            clock.Restart();
            ChatSessions.Claude(140); ChatSessions.Codex(140);
            text.AppendLine($"== de novo (com cache): {clock.ElapsedMilliseconds} ms; carimbos: {ChatSessions.ClaudeStamp()} / {ChatSessions.CodexStamp()}");
            File.WriteAllText(args[1], text.ToString());
            return 0;
        }
        if (args.Length == 2 && args[0] == "--selftest-central")
        {
            ApplicationConfiguration.Initialize();
            var report = CentralChecks.Run(Path.GetDirectoryName(Path.GetFullPath(args[1]))!);
            File.WriteAllText(args[1], report);
            return report.Contains("FAIL") ? 1 : 0;
        }
        // the AI's browser in the Central, driven through its local MCP endpoint ("live": by the real agents).
        if (args.Length == 2 && args[0] == "--selftest-chat-sites")
        {
            ApplicationConfiguration.Initialize();
            return CentralSiteChecks.Run(args[1]);
        }
        if (args.Length is 2 or 3 && args[0] == "--selftest-navegador")
        {
            ApplicationConfiguration.Initialize();
            return CentralBrowserChecks.Run(args[1], args.Length == 3 && args[2] == "live");
        }
        // T3 Code in the Central, phase 0: the proof window and a read-only diagnosis.
        if (args.Length == 1 && args[0] == "--t3-probe")
        {
            ApplicationConfiguration.Initialize();
            Application.Run(new CentralT3Probe());
            return 0;
        }
        if (args.Length == 2 && args[0] == "--music-check")
        {
            ApplicationConfiguration.Initialize();
            return PanelSound.LiveCheck(args[1]);
        }
        if (args.Length == 2 && args[0] == "--t3-check")
        {
            ApplicationConfiguration.Initialize();
            return CentralT3LiveChecks.Run(args[1]);
        }
        if (args.Length == 2 && args[0] == "--float-button-preview")
        {
            // The round chat button, at 100% and 150%, over a dark and a light page, for the delivery panel.
            Directory.CreateDirectory(args[1]);
            using var sheet = new Bitmap(560, 300);
            using (var g = Graphics.FromImage(sheet))
            {
                g.Clear(Color.FromArgb(18, 20, 24));
                g.FillRectangle(Brushes.WhiteSmoke, 0, 150, 560, 150);
                var x = 20;
                foreach (var (accent, badge) in new (Color, Color?)[] { (Theme.Orange, null), (Theme.Blue, null), (Theme.Orange, Theme.Amber), (Theme.Blue, Theme.Green) })
                {
                    foreach (var (size, y) in new[] { (46, 40), (69, 30), (46, 190), (69, 180) })
                    {
                        using var b = CentralForm.FloatButtonImage(size, accent, badge, false, false);
                        g.DrawImage(b, size == 46 ? x : x + 52, y);
                    }
                    x += 135;
                }
            }
            sheet.Save(Path.Combine(args[1], "botao-epo.png"));
            using (var big = CentralForm.FloatButtonImage(230, Theme.Orange, null, false, false)) big.Save(Path.Combine(args[1], "botao-epo-grande-claude.png"));
            using (var big = CentralForm.FloatButtonImage(230, Theme.Blue, null, false, false)) big.Save(Path.Combine(args[1], "botao-epo-grande-gpt.png"));
            return 0;
        }
        if (args.Length == 2 && args[0] == "--t3-discover")
        {
            var found = CentralT3Discovery.FindAsync().GetAwaiter().GetResult();
            // Only the result, the validated version and protocol and whether the environment matched (no ids, no addresses).
            File.WriteAllText(args[1], $"estado={found.State}\nversao={found.ServerVersion}\nprotocolo={found.Protocol}\nmesmo_ambiente={(found.State == CentralT3Discovery.T3State.Ready ? "sim" : "nao")}\n");
            return found.State == CentralT3Discovery.T3State.Ready ? 0 : 1;
        }
        if (args.Length is 2 or 3 && args[0] == "--selftest-voz")
        {
            ApplicationConfiguration.Initialize();
            return CentralVoiceChecks.Run(args[1], args.Length == 3 && args[2] == "live");
        }
#endif
        if (args.Length == 2 && args[0] == "--selftest-pc")
        {
            ApplicationConfiguration.Initialize();
            var report = PcChecks.Run(Path.GetDirectoryName(Path.GetFullPath(args[1]))!);
            File.WriteAllText(args[1], report);
            return report.Contains("FAIL") ? 1 : 0;
        }
        // --selftest-mac <arquivo.txt> [live]: the Mac's card.
        if (args.Length is 2 or 3 && args[0] == "--selftest-mac")
        {
            ApplicationConfiguration.Initialize();
            return MacChecks.Run(args[1], args.Length == 3 && args[2] == "live");
        }
        // --mac-action <tela|terminal|arquivos|t3>: runs one of the card's buttons for real, as a click does.
        if (args.Length == 2 && args[0] == "--mac-action")
        {
            ApplicationConfiguration.Initialize();
            // The card's own windows run here on their own until closed.
            if (args[1] is "processos" or "limpar")
            {
                Form window = args[1] == "processos" ? MacProcessesForm.Create() : MacCleanupForm.Create();
                Application.Run(window);
                return 0;
            }
            var problem = MacActions.Run(args[1]);
            if (problem is not null) MessageBox.Show(problem, "QuotaDesk · " + MacConfig.Name, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return problem is null ? 0 : 2;
        }
        // --preview-windows <folder>: the dialogs exactly as the running app builds them (on the UI thread, at this
        // screen's scale), photographed off-screen. Used to check margins and alignment; deletes and changes nothing.
        if (args.Length == 2 && args[0] == "--preview-windows")
        {
            ApplicationConfiguration.Initialize();
            Directory.CreateDirectory(args[1]);
            // Far below a monitor the window is invisible but still belongs to that monitor, so it takes its scale:
            // one set of pictures per connected screen (each at its own scale).
            static void Shoot(Form form, Screen screen, string folder, string name, int waits)
            {
                form.StartPosition = FormStartPosition.Manual;
                form.Location = new Point(screen.Bounds.X + 60, screen.Bounds.Bottom + 4000);
                form.Show();
                for (var i = 0; i < waits; i++) { Application.DoEvents(); Thread.Sleep(100); }
                using var shot = new Bitmap(form.Width, form.Height);
                form.DrawToBitmap(shot, new Rectangle(0, 0, form.Width, form.Height));
                shot.Save(Path.Combine(folder, $"{name}-{screen.DeviceName.Trim('\\', '.')}-{form.DeviceDpi * 100 / 96}.png"), ImageFormat.Png);
            }
            var saved = AppSettings.Load();
            var host = new SettingsHost
            {
                Settings = saved, GetTopMost = () => true, SetTopMost = _ => { }, SetCloseOnClickOutside = _ => { }, SetWeather = _ => { },
                ChooseCity = () => Task.CompletedTask, Refresh = () => { }, OpenCredits = () => { }, TestNotification = () => { },
                AppearanceChanged = () => { }, HidePanel = () => { }, Exit = () => { }
            };
            foreach (var screen in Screen.AllScreens)
            {
                using (var store = new TodoStore(watch: false))
                using (var todo = new TodoForm(store))
                    Shoot(todo, screen, args[1], "rotina", 4);
                // Goals and the focus tab, with sample data in a file of its own (the real routine is not touched).
                var samplePath = Path.Combine(args[1], "rotina-exemplo.json");
                File.Delete(samplePath);
                using (var sample = new TodoStore(samplePath, watch: false))
                {
                    var today = TodoDay.Today;
                    var goal = sample.Add("Faturar no mês", null, target: 10000);
                    sample.AddProgress(goal.Id, 2500, today);
                    var pages = sample.Add("Ler 12 livros no ano", null, target: 12);
                    sample.AddProgress(pages.Id, 12, today);
                    sample.Add("Organizar arquivos", null);
                    sample.Add("Gravar o vídeo de quinta", today.AddDays(2), new TimeOnly(14, 30));
                    sample.Add("Enviar proposta", today.AddDays(1));
                    var water = sample.Add("Beber água", today, new TimeOnly(9, 0), "daily");
                    sample.Toggle(water.Id, today);
                    sample.Add("Responder os clientes", today, new TimeOnly(10, 30));
                    sample.Add("Revisar o roteiro", today);
                    sample.Add("Academia", today, new TimeOnly(18, 0), "weekdays");
                    // Yesterday: one done on time, one finished only today, one still late.
                    var yesterday = today.AddDays(-1);
                    sample.Toggle(sample.Add("Programar posts da semana", yesterday, new TimeOnly(14, 0)).Id, yesterday);
                    sample.Toggle(sample.Add("Subir campanhas de lead", yesterday, new TimeOnly(23, 59)).Id, today);
                    sample.Add("Ligar para o contador", yesterday);
                    sample.Toggle(water.Id, yesterday);
                    foreach (var tab in new[] { 0, 1, 3, 4 })
                    {
                        using var todo = new TodoForm(sample);
                        todo.ShowTab(tab, tab == 0 ? 1 : tab == 1 ? 3 : tab == 3 ? 0 : -1);   // one row as if the pointer were on it: its buttons show
                        Shoot(todo, screen, args[1], "rotina-aba" + tab, 4);
                    }
                    using (var todo = new TodoForm(sample))
                    {
                        todo.ShowTab(0, -1, yesterday);
                        Shoot(todo, screen, args[1], "rotina-ontem", 4);
                    }
                    using (var todo = new TodoForm(sample))
                    {
                        todo.ShowTab(0, -1, today.AddDays(2));
                        Shoot(todo, screen, args[1], "rotina-depois", 4);
                    }
                }
                using (var cleanup = new CleanupDialog(string.IsNullOrWhiteSpace(saved.CleanupFolder) ? DiskCleanup.DefaultFolder : saved.CleanupFolder!))
                    Shoot(cleanup, screen, args[1], "esvaziar", 45);
                for (var step = 0; step < WelcomeForm.Steps; step++)
                {
                    using var welcome = new WelcomeForm(new WelcomeHost { Modern = Theme.Modern });
                    welcome.ShowStep(step);
                    Shoot(welcome, screen, args[1], "boas-vindas-" + (step + 1), 4);
                }
                foreach (var tab in SettingsForm.Tabs)
                {
                    using var settings = new SettingsForm(host);
                    settings.ShowTab(tab);
                    Shoot(settings, screen, args[1], "config-" + tab, 4);
                }
                // The end of the PC tab too (the Mac rows, where there is one).
                using (var settings = new SettingsForm(host))
                {
                    settings.ShowTab("PC");
                    settings.Shown += (_, _) => settings.BeginInvoke(settings.ScrollToEnd);
                    Shoot(settings, screen, args[1], "config-PC-fim", 4);
                }
                // Aparência has different rows in each style: the other one too (nothing is saved).
                var style = saved.PanelStyle;
                saved.PanelStyle = style == "modern" ? "classic" : "modern";
                using (var settings = new SettingsForm(host))
                {
                    settings.ShowTab("Aparência");
                    Shoot(settings, screen, args[1], "config-Aparência-" + (saved.PanelStyle == "modern" ? "moderno" : "escritorio"), 4);
                }
                saved.PanelStyle = style;
                using (var volume = new VolumePopup(() => null))
                {
                    volume.StartPosition = FormStartPosition.Manual;
                    volume.Location = new Point(screen.Bounds.X + 60, screen.Bounds.Bottom + 4000);
                    _ = volume.Handle;
                    volume.Arrange(volume.DeviceDpi / 96f);
                    Shoot(volume, screen, args[1], "volume", 3);
                }
                HabblaudSound.Report("\"1|60\"");
                using (var mixer = new VolumePopup(() => null, hold: true))
                {
                    mixer.StartPosition = FormStartPosition.Manual;
                    mixer.Location = new Point(screen.Bounds.X + 60, screen.Bounds.Bottom + 4000);
                    _ = mixer.Handle;
                    mixer.Arrange(mixer.DeviceDpi / 96f);
                    Shoot(mixer, screen, args[1], "volume-central", 3);
                    HabblaudSound.Forget();
                }
            }
            return 0;
        }
        if (args.Length == 2 && args[0] == "--export-icon")
        {
            TrayIconRenderer.WriteIco(args[1], TrayIconRenderer.Logo);
            using var tray = TrayIconRenderer.Render(16, TrayIconRenderer.Logo);
            tray.Save(Path.ChangeExtension(args[1], ".16.png"), ImageFormat.Png);
            using var big = TrayIconRenderer.Render(256, TrayIconRenderer.Logo);
            big.Save(Path.ChangeExtension(args[1], ".256.png"), ImageFormat.Png);
            return 0;
        }
        if (args.Length == 2 && args[0] == "--preview")
        {
            ApplicationConfiguration.Initialize();
            Preview.RenderAll(args[1]);
            return 0;
        }
        // Every shape of the cards' text (countdowns, dates, words, both periods) in the grid and the row, 100% and 150%.
        if (args.Length == 2 && args[0] == "--preview-cartoes")
        {
            ApplicationConfiguration.Initialize();
            Preview.RenderCardFormats(args[1]);
            return 0;
        }
        // The credits dialog in its main states at 100% and 150%, with simulated data (and a layout report).
        if (args.Length == 2 && args[0] == "--preview-credits-dialog")
        {
            ApplicationConfiguration.Initialize();
            CreditsDialog.RenderPreviews(args[1]);
            return 0;
        }
        // history/costs window, the phone page with simulated data, the signed update feed, their self-test.
        if (args.Length == 2 && args[0] == "--preview-history")
        {
            ApplicationConfiguration.Initialize();
            ExtrasPreview.History(args[1]);
            return 0;
        }
        if (args.Length == 2 && args[0] == "--preview-info")
        {
            // The "?" sheets with sample data, at 100% and 150%.
            ApplicationConfiguration.Initialize();
            Directory.CreateDirectory(args[1]);
            var now = DateTimeOffset.Now;
            var codex = new AgentStatus("codex", "Codex e Work", ActivityState.Idle, true, "sessão parada · há 26 min", "log local",
                new ProviderSnapshot("Codex", [new LimitWindow("Semanal", 23, now.AddDays(2.7), WindowKind.Weekly)], now, Source: "codex app-server",
                    Note: "O Codex não informa janela de 5 horas para esta conta."));
            AntigravityAgent.GroupModels["Gemini"] = ["Gemini 4 Neon", "Gemini 4 Carbon", "Gemini 4 Argon", "Gemini 4 Hydrogen", "Orchestrator (Neon)", "Orchestrator (Carbon)", "Orchestrator (Argon)", "Gemini 3.8 Flash"];
            var antigravity = new AgentStatus("antigravity", "Antigravity", ActivityState.Working, false, "Execução ativa informada pelo Antigravity.", "Servidor local",
                new ProviderSnapshot("Antigravity", [new LimitWindow("5 horas", 82, now.AddHours(1.5), WindowKind.FiveHour) { Group = "Gemini" },
                    new LimitWindow("Semanal", 41, now.AddDays(4), WindowKind.Weekly) { Group = "Gemini" }], now.AddMinutes(-1), Source: "Antigravity · servidor local"));
            TodoView.Line L(string id, string text, bool done, string? time = null, bool late = false) => new(id, text, done, time, late);
            var routine = new TodoView([L("a", "Ligar para o contador", false, null, true), L("b", "Programar posts da semana", false, "14:00"), L("c", "Responder os clientes", true, "10:30")],
                1, 3, "14:00", "Programar posts da semana", 2, 0);
            var sheets = new (string Name, InfoSheet Sheet)[] { ("codex", InfoSheets.Agent(codex, TimeSpan.FromMinutes(20))), ("antigravity", InfoSheets.Agent(antigravity, TimeSpan.FromMinutes(20))),
                ("rotina", InfoSheets.Routine(routine)) };
            foreach (var scale in new[] { 1f, 1.5f })
                foreach (var (name, sheet) in sheets)
                {
                    using var popup = new InfoPopup();
                    popup.ShowAt(sheet, name, new Rectangle(-30000, -30000, 16, 16), scale);
                    for (var i = 0; i < 3; i++) { Application.DoEvents(); Thread.Sleep(50); }
                    using var bmp = new Bitmap(popup.Width, popup.Height);
                    popup.DrawToBitmap(bmp, new Rectangle(0, 0, popup.Width, popup.Height));
                    bmp.Save(Path.Combine(args[1], $"info-{name}-{scale * 100:0}.png"), ImageFormat.Png);
                }
            return 0;
        }
        // the routine card alone, in its states, at two widths and two scales.
        if (args.Length == 2 && args[0] == "--preview-rotina")
        {
            ApplicationConfiguration.Initialize();
            Directory.CreateDirectory(args[1]);
            TodoView.Line L(string id, string text, bool done, string? time = null, bool late = false) => new(id, text, done, time, late);
            var cases = new (string Name, TodoView View)[]
            {
                ("0de4", new([L("a", "Programar posts da semana no Instagram", false, "14:00"), L("b", "Finalizar configurações do QuotaDesk", false, "16:00"),
                    L("c", "Responder os clientes", false), L("d", "Revisar a proposta", false, "18:30")], 0, 4, "14:00", "Programar posts da semana", 1, 0)),
                ("2de6-atraso", new([L("a", "Gravar o vídeo do dia", false, "09:00", true), L("b", "Fechar o relatório mensal", false, "15:00"),
                    L("c", "Ligar para o contador", false), L("d", "Enviar orçamento", false), L("e", "Responder e-mails", true), L("f", "Backup", true)], 2, 6, "15:00", "Fechar o relatório mensal", 0, 0)),
                ("2de3", new([L("a", "Responder os clientes", true), L("b", "Gravar o vídeo do dia", true, "16:00"), L("c", "Revisar a proposta", false, "18:30")], 2, 3, "18:30", "Revisar a proposta", 0, 0)),
                ("tudo-feito", new([L("a", "Responder os clientes", true), L("b", "Gravar o vídeo do dia", true, "16:00")], 2, 2, null, null, 0, 0)),
                ("vazio", TodoView.Empty),
            };
            foreach (var scale in new[] { 1f, 1.5f })
                foreach (var width in new[] { 236, 275 })
                    foreach (var (name, view) in cases)
                    {
                        using var bmp = new Bitmap((int)((width + 20) * scale), (int)((296 + 20) * scale));
                        using var g = Graphics.FromImage(bmp);
                        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                        g.Clear(Color.FromArgb(5, 10, 16));
                        g.ScaleTransform(scale, scale);
                        OrgPaint.Card(g, new RectangleF(10, 10, width, 296), view, false, null, 0);
                        bmp.Save(Path.Combine(args[1], $"rotina-{name}-{width}-{scale * 100:0}.png"), ImageFormat.Png);
                    }
            return 0;
        }
        if (args.Length == 4 && args[0] == "--preview-phone")
        {
            ApplicationConfiguration.Initialize();
            ExtrasPreview.Phone(args[1], int.Parse(args[2]), int.Parse(args[3]));
            return 0;
        }
        if (args.Length == 3 && args[0] == "--publish-update")
        {
            using var log = new StringWriter();
            var code = UpdateFeed.Publish(args[1], args[2], log);
            Console.Out.Write(log.ToString());
            try { File.WriteAllText(Path.Combine(Path.GetFullPath(Path.Combine(args[1], "..")), "update-feed-ultimo.txt"), log.ToString()); } catch (IOException) { }
            return code;
        }
        // Checks a publishing PC from this folder: downloads what differs into a folder of its own in TEMP, never swaps nor saves state.
        if (args.Length == 3 && args[0] == "--check-update")
        {
            using var updater = new AutoUpdater(new AppSettings { UpdateSource = args[1], CustomPath = Path.Combine(Path.GetTempPath(), "qd-check-update.json") }, () => false, (_, _) => { }, _ => false);
            File.WriteAllText(args[2], updater.CheckAsync(CancellationToken.None, applyNow: false, dryRun: true).GetAwaiter().GetResult());
            return 0;
        }
        if (args.Length == 2 && args[0] == "--export-notice-sounds")
        {
            Directory.CreateDirectory(args[1]);
            foreach (var k in Enum.GetValues<NoticeSound.Kind>())
                File.WriteAllBytes(Path.Combine(args[1], $"{(int)k + 1} - {NoticeSound.Describe(k).Split(':')[0]}.wav"), NoticeSound.Build(k));
            return 0;
        }
        // The icon of each kind of notice, as PNG (64 px, what the balloon gets, and 256 px to look at).
        if (args.Length == 2 && args[0] == "--export-notice-icons")
        {
            Directory.CreateDirectory(args[1]);
            foreach (var k in Enum.GetValues<NoticeKind>())
                foreach (var size in new[] { 64, 256 })
                    using (var icon = ToolToast.KindBitmap(k, size)) icon.Save(Path.Combine(args[1], $"{(int)k + 1:00}-{k}-{size}.png"), ImageFormat.Png);
            return 0;
        }
        // the cleanup window (simulated data) and its self-test (only files the test itself creates).
        if (args.Length is 2 or 3 && args[0] == "--selftest-cleanup")
        {
            ApplicationConfiguration.Initialize();
            var report = CleanupChecks.Run(big: args.Length == 3 && args[2] == "big");
            File.WriteAllText(args[1], report);
            return report.Contains("FAIL") ? 1 : 0;
        }
        if (args.Length == 2 && args[0] == "--preview-cleanup")
        {
            ApplicationConfiguration.Initialize();
            CleanupForm.Preview(args[1]);
            return 0;
        }
        // --preview-mac-cleanup <pasta> [leitura.txt]: the Mac's cleanup at 100% and 150%, from a recorded
        // reading or, without one, a live read-only reading of the Mac. No button is clicked: nothing moves or is erased.
        if (args.Length is 2 or 3 && args[0] == "--preview-mac-cleanup")
        {
            ApplicationConfiguration.Initialize();
            return MacCleanupForm.Preview(args[1], args.Length == 3 ? File.ReadAllText(args[2]) : null);
        }
        if (args.Length == 2 && args[0] == "--selftest-extras")
        {
            ApplicationConfiguration.Initialize();
            var report = ExtrasChecks.Run(Path.GetDirectoryName(Path.GetFullPath(args[1]))!);
            File.WriteAllText(args[1], report);
            return report.Split('\n').Any(line => line.TrimStart().StartsWith("FAIL", StringComparison.Ordinal)) ? 1 : 0;
        }
        if (args.Length == 2 && args[0] == "--dock-preview")
        {
            ApplicationConfiguration.Initialize();
            DockPreview.Render(args[1]);
            return 0;
        }
        if (args.Length == 2 && args[0] == "--preview-credits")
        {
            ApplicationConfiguration.Initialize();
            Preview.RenderCredits(args[1]);
            return 0;
        }
        if (args.Length == 2 && args[0] == "--preview-creative-voxel")
        {
            ApplicationConfiguration.Initialize();
            Preview.RenderCreativeArt(args[1]);
            return 0;
        }
        if (args.Length == 2 && args[0] == "--selftest-renewal")
        {
            File.WriteAllText(args[1], Preview.RenewalSelfTest());
            return 0;
        }
        if (args.Length == 2 && args[0] == "--selftest-credits")
        {
#if WITH_CENTRAL
            ApplicationConfiguration.Initialize();
#endif
            var report = CreditParsingChecks.Run() + Environment.NewLine + CreditProjectionChecks.Run(Path.GetDirectoryName(Path.GetFullPath(args[1])));
#if WITH_CENTRAL
            report += Environment.NewLine + PageCreditsChecks.Run(Path.GetDirectoryName(Path.GetFullPath(args[1]))!);
#endif
            File.WriteAllText(args[1], report);
            return report.Contains("FAIL") ? 1 : 0;
        }
        if (args.Length == 2 && args[0] == "--selftest-credits-ui")
        {
            ApplicationConfiguration.Initialize();
            var report = CreditsUiChecks.Run();
            File.WriteAllText(args[1], report);
            return report.Contains("FAIL") ? 1 : 0;
        }
        if (args.Length == 2 && args[0] == "--selftest-creative-voxel")
        {
            var report = CreativeVoxelChecks.Run(requireArt: true) + Environment.NewLine + RoomCats.SelfTest();
            File.WriteAllText(args[1], report);
            return report.Contains("FAIL") ? 1 : 0;
        }
        // Every pose of the routine's character in his room, by day and by night (art check and demo frames).
        if (args.Length == 2 && args[0] == "--org-art")
        {
            ApplicationConfiguration.Initialize();
            Preview.RenderOrgArt(args[1]);
            return 0;
        }
        // "--selftest-sound <file> play" also opens and plays every sound through Windows, at 1/1000 of the volume.
        if (args.Length is 2 or 3 && args[0] == "--selftest-sound")
        {
            var report = PanelSound.SelfTest(play: args.Length == 3 && args[2] == "play");
            File.WriteAllText(args[1], report);
            return report.Contains("FAIL") ? 1 : 0;
        }
        // Writes what the sweep button would run (the Claude command found and the launcher script) without running it.
        if (args.Length == 2 && args[0] == "--sweep-check")
        {
            var settings = AppSettings.Load();
            var folder = string.IsNullOrWhiteSpace(settings.CleanupFolder) ? DiskCleanup.DefaultFolder : settings.CleanupFolder;
            var claude = DiskCleanup.FindClaude();
            var launcher = claude is null ? null : DiskCleanup.WriteLauncher(claude, folder);
            File.WriteAllText(args[1], $"claude: {claude ?? "(nao encontrado)"}\npasta: {folder}\nlauncher: {launcher}\n\n{(launcher is null ? "" : File.ReadAllText(launcher))}");
            return claude is null ? 1 : 0;
        }
        if (args.Length == 2 && args[0] == "--selftest-mcp")
        {
            var report = CreditMcpChecks.RunAsync(Path.GetDirectoryName(Path.GetFullPath(args[1]))).GetAwaiter().GetResult();
            File.WriteAllText(args[1], report);
            return report.Contains("FAIL") ? 1 : 0;
        }
        if (args.Length == 2 && args[0] == "--selftest-claude")
        {
            File.WriteAllText(args[1], ClaudeQuotaChecks.Run());
            return 0;
        }
        if (args.Length == 2 && args[0] == "--selftest-plans")
        {
            File.WriteAllText(args[1], PlanWatcherChecks.Run());
            return 0;
        }
        if (args.Length == 2 && args[0] == "--selftest-antigravity")
        {
            File.WriteAllText(args[1], AntigravityChecks.Run());
            return 0;
        }
#if WITH_CENTRAL
        if (args.Length == 2 && args[0] == "--preview-approval")
        {
            ApplicationConfiguration.Initialize();
            return ApprovalBarChecks.Shoot(args[1]);
        }
        // A wait read through T3's page: proves the sign-in and the protocol without answering anybody.
        if (args.Length == 2 && args[0] == "--t3-answer-check")
        {
            ApplicationConfiguration.Initialize();
            return T3ApprovalsChecks.Live(args[1]);
        }
#endif
        if (args.Length == 2 && args[0] == "--preview-notice")
        {
            ApplicationConfiguration.Initialize();
            return NoticePopupChecks.Shoot(args[1]);
        }
        if (args.Length is 1 or 2 && args[0] == "--notify-test")
        {
            AppIdentity.Register();
            ApplicationConfiguration.Initialize();
            if (args.Length == 2 && Enum.TryParse<NoticeKind>(args[1], true, out var kind)) Preview.NotificationTest(kind);
            else Preview.NotificationTest();
            return 0;
        }
        // Frame sequences of the real panel for presentation videos: a whole day, the weathers, the characters at work.
        if (args.Length == 2 && args[0] == "--timelapse")
        {
            ApplicationConfiguration.Initialize();
            return Preview.RenderTimelapse(args[1]).GetAwaiter().GetResult();
        }
        // The panel alive for 36 s, frame by frame on a pinned clock: characters, cats and the routine's events.
        if (args.Length == 2 && args[0] == "--life")
        {
            ApplicationConfiguration.Initialize();
            return Preview.RenderLife(args[1]).GetAwaiter().GetResult();
        }
        // Site loops: the panel alive with simulated readings only (no account, no PC data), frame by frame.
        if (args.Length == 2 && args[0] == "--site-loops")
        {
            ApplicationConfiguration.Initialize();
            return Preview.RenderSiteLoops(args[1]);
        }
        // frames for a narrated video following a script (see VideoScript).
        if (args.Length == 3 && args[0] == "--video-roteiro")
        {
            ApplicationConfiguration.Initialize();
            return VideoScript.Render(args[1], args[2]);
        }
        if (args.Length == 2 && args[0] == "--site-grid")
        {
            ApplicationConfiguration.Initialize();
            return Preview.RenderSiteLoops(args[1], gridOnly: true);
        }
        // The server-room technician through the machine states, frame by frame (see Preview.RenderTechVideo).
        if (args.Length == 2 && args[0] == "--tech-video")
        {
            ApplicationConfiguration.Initialize();
            return Preview.RenderTechVideo(args[1]);
        }
        // The rooms at fixed hours with simulated readings (light and art check; see Preview.RenderRoomsLight).
        if (args.Length == 2 && args[0] == "--rooms-light")
        {
            ApplicationConfiguration.Initialize();
            Preview.RenderRoomsLight(args[1]);
            return 0;
        }
        // Optional third argument picks the Criativos service shown (magnific | higgsfield).
        if (args.Length is 2 or 3 && args[0] == "--snapshot")
        {
            if (args.Length == 3 && CreditChoice.All.Contains(args[2])) CreditChoice.Selected = args[2];
            ApplicationConfiguration.Initialize();
            return Preview.RenderReal(args[1]).GetAwaiter().GetResult();
        }

        // an unknown self-test or wrong number of arguments must not fall through and start the app.
        if (args.Length > 0 && args[0].StartsWith("--selftest", StringComparison.Ordinal)) return 2;

        // Started from inside another app's process group (e.g. a terminal in Claude, Codex or an IDE)? Then that app
        // closing or updating would take QuotaDesk down with it. Relaunch outside the group when Windows allows it.
        if (!args.Contains("--detached") && Detach.TryRelaunchOutsideJob(args)) return 0;

        // --test-instance: a review build can run next to the installed one (own lock and show signal; the hook
        // port stays with the installed instance, so the test one reports Claude's state as unavailable).
        var test = args.Contains("--test-instance");
        using var mutex = new Mutex(true, "Local\\AIUsageMonitor.SingleInstance" + (test ? ".Test" : ""), out var created);
        using var showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, MonitorContext.ShowSignalName + (test ? ".Test" : ""));
        // "--central" opens the Central instead of the panel (a shortcut can point at it).
        using var centralSignal = new EventWaitHandle(false, EventResetMode.AutoReset, MonitorContext.CentralSignalName + (test ? ".Test" : ""));
        var target = WindowsLaunch.Target(args);
        if (!created)
        {
            // A login or Windows recovery must not steal focus from an existing session.
            if (target == LaunchTarget.Tray) return 0;
            AllowSetForegroundWindow(-1);
            if (target == LaunchTarget.Central) centralSignal.Set(); else showSignal.Set();
            return 0;
        }

        // Unexpected errors are written to a local log instead of silently killing the tray app.
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => ErrorLog.Write("UI", e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => ErrorLog.Write("fatal", e.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, e) => { ErrorLog.Write("task", e.Exception); e.SetObserved(); };
        // If Windows closes the app for an update or restart, ask it to start QuotaDesk again afterwards.
        if (!test)
        {
            _ = RegisterApplicationRestart("--restarted", 0);
            Startup.MigrateLoginCommand();
        }
        // Name and logo in the Windows notifications (instead of the blue "?").
        AppIdentity.Register();

        ApplicationConfiguration.Initialize();
        // a frozen window leaves a trace (error.log line + one dump) instead of nothing.
        using var watchdogProbe = new Control();
        UiWatchdog.Start(watchdogProbe);
        Application.Run(new MonitorContext(showSignal, target == LaunchTarget.Main, centralSignal, target == LaunchTarget.Central));
        return 0;
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern int RegisterApplicationRestart(string commandLine, int flags);
}

/// <summary>Relaunches the app with CREATE_BREAKAWAY_FROM_JOB so it does not live inside its launcher's job object.</summary>
internal static partial class Detach
{
    private const uint CreateBreakawayFromJob = 0x01000000;
    private const uint CreateUnicodeEnvironment = 0x00000400;

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private struct StartupInfo
    {
        public int cb; public string? lpReserved; public string? lpDesktop; public string? lpTitle;
        public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
        public short wShowWindow, cbReserved2; public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct ProcessInformation { public IntPtr hProcess, hThread; public int dwProcessId, dwThreadId; }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern bool CreateProcessW(string? app, System.Text.StringBuilder cmd, IntPtr pa, IntPtr ta, bool inherit,
        uint flags, IntPtr env, string? dir, ref StartupInfo si, out ProcessInformation pi);

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern bool IsProcessInJob(IntPtr process, IntPtr job, out bool result);

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr h);

    public static bool TryRelaunchOutsideJob(string[] args)
    {
        try
        {
            if (!IsProcessInJob(System.Diagnostics.Process.GetCurrentProcess().Handle, IntPtr.Zero, out var inJob) || !inJob) return false;
            var exe = Environment.ProcessPath;
            if (exe is null) return false;
            var cmd = new System.Text.StringBuilder($"\"{exe}\" {string.Join(' ', args.Select(a => a.Contains(' ') ? $"\"{a}\"" : a))} --detached");
            var si = new StartupInfo { cb = System.Runtime.InteropServices.Marshal.SizeOf<StartupInfo>() };
            if (!CreateProcessW(null, cmd, IntPtr.Zero, IntPtr.Zero, false, CreateBreakawayFromJob | CreateUnicodeEnvironment,
                    IntPtr.Zero, Path.GetDirectoryName(exe), ref si, out var pi))
                return false; // the job does not allow breakaway: just run where we are
            CloseHandle(pi.hThread);
            CloseHandle(pi.hProcess);
            return true;
        }
        catch (Exception) { return false; }
    }
}

/// <summary>Appends exception type, message and stack to %LOCALAPPDATA%\AIUsageMonitor\error.log (no data, no secrets).</summary>
internal static class ErrorLog
{
    internal static readonly string BuildTag = ReadBuildTag();

    private static string ReadBuildTag()
    {
        var attr = typeof(ErrorLog).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
            .OfType<System.Reflection.AssemblyInformationalVersionAttribute>().FirstOrDefault()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(attr)) return attr;
        return typeof(ErrorLog).Assembly.GetName().Version?.ToString(3) ?? "0.11.0";
    }

    public static void Write(string kind, Exception? ex) => Append($"[{DateTime.Now:yyyy-MM-dd HH:mm:ss} · {BuildTag}] {kind}: {ex}{Environment.NewLine}{Environment.NewLine}");

    /// <summary>A plain line (no exception), same file and same size cap.</summary>
    public static void Note(string kind, string text) => Append($"[{DateTime.Now:yyyy-MM-dd HH:mm:ss} · {BuildTag}] {kind}: {text}{Environment.NewLine}");

    // One writer at a time: the watchdog's thread now writes here too, and the size cap must not race.
    private static readonly object Sync = new();

    private static void Append(string text)
    {
        try
        {
            lock (Sync)
            {
                var path = Path.Combine(ClaudeIntegration.DataDirectory, "error.log");
                Directory.CreateDirectory(ClaudeIntegration.DataDirectory);
                if (File.Exists(path) && new FileInfo(path).Length > 512 * 1024)
                    File.Move(path, path + ".1", overwrite: true);
                File.AppendAllText(path, text);
            }
        }
        catch (Exception) { }
    }
}

/// <summary>Offscreen rendering used to verify the layout. Simulated data is always watermarked.</summary>
internal static class Preview
{
    public static void RenderOrgArt(string folder)
    {
        Directory.CreateDirectory(folder);
        var settings = new AppSettings();
        var saved = OrgVoxelOffice.ForcedPose;
        try
        {
            foreach (var (label, hour) in new[] { ("noite", 21), ("dia", 11) })
            {
                var sky = SkyService.Compute(DateTime.Today.AddHours(hour), settings, null, Weather.Clear);
                RoomCats.ForceMoving = label == "dia";   // the cat's second frame shows in the day set
                foreach (var pose in OrgVoxelOffice.Poses)
                    for (var beat = 0; beat < (pose is "sleep" or "alarm" or "think" ? 4 : 1); beat++)
                    {
                        OrgVoxelOffice.ForcedPose = pose;
                        using var station = new Bitmap(996, 762);
                        using (var g = Graphics.FromImage(station))
                        {
                            g.ScaleTransform(2, 2);
                            OrgVoxelOffice.Render(g, new RectangleF(0, 0, 498, 381), 1, 3, -1, sky, beat * 8);
                        }
                        station.Save(Path.Combine(folder, $"{label}-{pose}-{beat}.png"), ImageFormat.Png);
                        if (beat < 3 && pose is "sleep" or "alarm" or "think") Thread.Sleep(380);   // the effects run on the clock
                    }
            }
        }
        finally { OrgVoxelOffice.ForcedPose = saved; RoomCats.ForceMoving = false; OrgVoxelOffice.Release(); }
    }

    public static void RenderCreativeArt(string folder)
    {
        Directory.CreateDirectory(folder);
        var now = DateTimeOffset.Now;
        var agent = new AgentStatus("creative", "Criativos", ActivityState.Idle, false, "Animação decorativa", "Prévia",
            new ProviderSnapshot("Magnific", [], now));
        using var contact = new Bitmap(498 * 4, 405 * 3);
        using var cg = Graphics.FromImage(contact);
        cg.Clear(Color.FromArgb(5, 10, 16));
        using var font = new Font("Segoe UI", 14, FontStyle.Bold, GraphicsUnit.Pixel);
        var saved = CreativeVoxelOffice.ForcedPose;
        try
        {
            for (var i = 0; i < CreativeVoxelOffice.Poses.Length; i++)
            {
                var pose = CreativeVoxelOffice.Poses[i];
                CreativeVoxelOffice.ForcedPose = pose;
                using var station = new Bitmap(498, 381);
                using (var g = Graphics.FromImage(station)) CreativeVoxelOffice.Render(g, new RectangleF(0, 0, 498, 381), agent, 0);
                station.Save(Path.Combine(folder, pose + ".png"), ImageFormat.Png);
                cg.DrawImageUnscaled(station, i % 4 * 498, i / 4 * 405);
                cg.DrawString(pose, font, Brushes.White, i % 4 * 498 + 12, i / 4 * 405 + 383);
            }
            contact.Save(Path.Combine(folder, "poses.png"), ImageFormat.Png);
        }
        finally { CreativeVoxelOffice.ForcedPose = saved; }
    }

    public static void RenderCredits(string folder)
    {
        Directory.CreateDirectory(folder);
        var now = DateTimeOffset.Now;
        var cycle = new CreditCycleSettings { Allowance = 1000, StartsAt = now.AddDays(-15), ResetsAt = now.AddDays(15), BalanceIsCycleOnly = true };
        AgentStatus Other(string id, string name, double used) => new(id, name, ActivityState.Idle, false, "Simulação", "Simulação",
            new ProviderSnapshot(name, [new LimitWindow("Semanal", used, now.AddDays(3), WindowKind.Weekly)], now));
        var others = new[] { Other("codex", "Codex e Work", 35), Other("claude", "Claude Code", 50), Other("antigravity", "Antigravity", 20) };
        using var form = new MonitorForm();
        var saved = CreditChoice.Selected;
        foreach (var (tag, id, available, stale) in new[] { ("folga", "magnific", 700d, false), ("acima", "higgsfield", 100d, false), ("antigo", "magnific", 400d, true), ("conectar", "higgsfield", -1d, false),
                     ("elevenlabs", "elevenlabs", 640d, false), ("suno", "suno", 480d, false), ("heygen", "heygen", 120d, false), ("firefly-sem-leitura", "firefly", -1d, false),
                     ("vencendo", "magnific", 380d, false), ("leitura-quebrada", "suno", 480d, false) })
        {
            CreditChoice.Selected = id;
            var page = CreditChoice.Kind(id) == CreditKind.Page;
            var q = available < 0 ? ProviderSnapshot.Unavailable(CreditChoice.Label, page ? $"Abra a aba {CreditChoice.Label} na Central para ler o saldo." : "Conecte sua conta e configure o ciclo.") :
                page ? PageCredits.Snapshot(id, new PageCredits.Reading(available, 1000, now.AddDays(15), now.AddMinutes(-20)), new CreditCycleSettings(), now) :
                CreditProjection.Snapshot(id, new CreditReading(new CreditBalanceFacts(available, 1000, 1000 - available), now), cycle, now) with { Stale = stale };
            if (tag == "vencendo") q = CreditProjection.Snapshot(id, new CreditReading(new CreditBalanceFacts(available, 1000, 1000 - available), now),
                cycle with { StartsAt = now.AddDays(-28), ResetsAt = now.AddDays(2) }, now);
            var creative = new AgentStatus("creative", "Criativos", available < 0 ? ActivityState.Unknown : ActivityState.Idle, false, "Monitoramento de créditos", "Simulação", q)
                { Services = [(id, q, true)] };
            creative = CreditAlerts.Annotate(creative, now, 3, s => tag == "leitura-quebrada");
            form.ShowData([..others, creative]);
            using var bmp = form.Snapshot(25);
            Watermark(bmp, "PRÉ-VISUALIZAÇÃO · DADOS SIMULADOS");
            bmp.Save(Path.Combine(folder, tag + ".png"), ImageFormat.Png);
        }
        CreditChoice.Selected = saved;
    }

    /// <summary>
    /// Renders the cards with every countdown
    /// shape (hours+minutes, whole hour, minutes, days, estimated), every date shape (Hoje, Amanhã, weekday) and the word
    /// states (renovada, sem dados, cheia), in the 3-column grid and in the row, at 100% and 150%.
    /// </summary>
    public static void RenderCardFormats(string folder)
    {
        Directory.CreateDirectory(folder);
        var now = DateTimeOffset.Now;
        TimeSpan T(int d, int h, int m) => new TimeSpan(d, h, m, 30);
        LimitWindow W(WindowKind k, double used, TimeSpan? left, bool est = false) =>
            new(k == WindowKind.FiveHour ? "5 horas" : k == WindowKind.Monthly ? "Mensal" : "Semanal", used,
                left is { } l ? now + l : null, k, est, est ? "estimativa" : null);
        AgentStatus A(string id, string name, ActivityState s, params LimitWindow[] w) =>
            new(id, name, s, false, "Simulação", "Simulação", w.Length == 0
                ? ProviderSnapshot.Unavailable(name, "Sem dados.")
                : new ProviderSnapshot(name, w, now.AddMinutes(-1)));
        AgentStatus Ag(LimitWindow gemini, LimitWindow claude)
        {
            var all = new[] { gemini with { Group = "Gemini" }, claude with { Group = "Claude e GPT" } };
            return new AgentStatus("antigravity", "Antigravity", ActivityState.Idle, false, "Simulação", "Simulação",
                new ProviderSnapshot("Antigravity", [all[0]], now.AddMinutes(-1))) { AllWindows = all };
        }
        var scenarios = new (string Tag, AgentStatus[] Agents)[]
        {
            ("a-print", [
                A("codex", "Codex e Work", ActivityState.Waiting, W(WindowKind.Weekly, 76, T(0, 15, 26))),
                A("claude", "Claude Code", ActivityState.Working, W(WindowKind.Weekly, 90, T(1, 4, 0))),
                Ag(W(WindowKind.Weekly, 32, T(5, 18, 0)), W(WindowKind.Weekly, 0, T(5, 18, 0))),
                A("creative", "Criativos", ActivityState.Idle, W(WindowKind.Monthly, 29, T(22, 23, 0), true))]),
            ("b-horas", [
                A("codex", "Codex e Work", ActivityState.Idle, W(WindowKind.Weekly, 8, T(0, 0, 44))),
                A("claude", "Claude Code", ActivityState.Idle, W(WindowKind.Weekly, 100, T(0, 2, 0))),
                Ag(W(WindowKind.Weekly, 99, T(0, 23, 59)), W(WindowKind.Weekly, 50, T(0, 23, 59))),
                A("creative", "Criativos", ActivityState.Idle, W(WindowKind.Monthly, 3, T(9, 0, 0)))]),
            ("c-estimado", [
                A("codex", "Codex e Work", ActivityState.Idle, W(WindowKind.Weekly, 55, T(0, 11, 5), true)),
                A("claude", "Claude Code", ActivityState.Idle, W(WindowKind.Weekly, 47, T(6, 23, 0), true)),
                Ag(W(WindowKind.Weekly, 12, T(13, 10, 0), true), W(WindowKind.Weekly, 0, null)),
                A("creative", "Criativos", ActivityState.Idle, W(WindowKind.Monthly, 64, T(30, 0, 0), true))]),
            ("d-palavras", [
                A("codex", "Codex e Work", ActivityState.Idle, W(WindowKind.Weekly, 10, T(6, 0, 0)) with { Renewed = true, RenewedAt = now.AddMinutes(-15) }),
                A("claude", "Claude Code", ActivityState.Unknown),
                Ag(W(WindowKind.Weekly, 0, null), W(WindowKind.Weekly, 0, null)),
                A("creative", "Criativos", ActivityState.Idle, W(WindowKind.Monthly, 40, null))]),
            ("e-dois-periodos", [
                A("codex", "Codex e Work", ActivityState.Working, W(WindowKind.FiveHour, 34, T(0, 3, 12)), W(WindowKind.Weekly, 77, T(3, 18, 0))),
                A("claude", "Claude Code", ActivityState.Working, W(WindowKind.FiveHour, 93, T(0, 0, 36)), W(WindowKind.Weekly, 81, T(0, 20, 0))),
                Ag(W(WindowKind.FiveHour, 15, T(0, 4, 24)), W(WindowKind.FiveHour, 87, T(0, 1, 36))),
                A("creative", "Criativos", ActivityState.Idle, W(WindowKind.Monthly, 100, T(1, 0, 0)))]),
            ("f-leitura-hoje", Read("Suno", 1930, 2500, 23, now.AddMinutes(-3), true)),
            ("g-leitura-ontem", Read("Suno", 1930, 2500, 23, now.AddHours(-30), true)),
            ("h-leitura-velha", Read("Firefly", 4000, 4000, 0, now.AddDays(-7), true, stale: true)),
            ("i-falhou", Read("HeyGen", 200, 600, 66, now.AddDays(-3), true, stale: true, alert: "LEITURA FALHOU · SITE MUDOU?", severe: true)),
            ("i2-falhou-recente", Read("Suno", 200, 600, 66, now.AddHours(-20), true, alert: "LEITURA FALHOU · SITE MUDOU?", severe: true)),
            ("j-extras", Read("Magnific", 30000, 20000, 12, now.AddMinutes(-2), false, alert: "VENCE EM 3 DIAS · SOBRAM 20.000")),
            ("k-tres-grupos", [.. Read("Flow", 1050, null, 0, now.AddDays(-9), true, stale: true, window: false).Where(a => a.Id != "antigravity"), Three()]),
            // the 5 hours waiting beside a valid week, a group switched off and a usage not confirmed.
            ("l-por-janela", [
                A("codex", "Codex e Work", ActivityState.Idle, W(WindowKind.Weekly, 23, T(4, 13, 0))),
                A("claude", "Claude Code", ActivityState.Working, W(WindowKind.FiveHour, 93, null) with { Waiting = true, ResetHint = "aguardando nova leitura" }, W(WindowKind.Weekly, 61, T(5, 2, 0))),
                Ag(W(WindowKind.Weekly, 100, null) with { Unavailable = true }, W(WindowKind.Weekly, 41, T(4, 2, 0))) is var off ? off with { Quota = off.Quota with { Windows = [] } } : off,
                Read("Higgsfield", 850, 1200, 25, now.AddMinutes(-2), false)[3] is var kept
                    ? kept with { Quota = kept.Quota with { Windows = [kept.Quota.Windows[0] with { StartsAt = null, Waiting = true }], Credits = kept.Quota.Credits! with { UsedUnconfirmed = true } } } : kept]),
        };
        AgentStatus Three()
        {
            var all = new[] { W(WindowKind.Weekly, 34, T(6, 10, 0)) with { Group = "Gemini" }, W(WindowKind.Weekly, 41, T(4, 2, 0)) with { Group = "Gemini 4 Argon" }, W(WindowKind.Weekly, 100, T(3, 2, 0)) with { Group = "Claude e GPT" } };
            return new AgentStatus("antigravity", "Antigravity", ActivityState.Idle, false, "Simulação", "Simulação", new ProviderSnapshot("Antigravity", [all[0]], now.AddHours(-5), Stale: true)) { AllWindows = all };
        }
        AgentStatus[] Read(string name, double left, double? whole, double used, DateTimeOffset at, bool page, bool stale = false, string? alert = null, bool severe = false, bool window = true) =>
        [
            A("codex", "Codex e Work", ActivityState.Working, W(WindowKind.Weekly, 23, T(4, 13, 0))),
            A("claude", "Claude Code", ActivityState.Working, W(WindowKind.Weekly, 61, T(5, 2, 0))) is var c ? c with { Quota = c.Quota with { UpdatedAt = now.AddMinutes(-35) } } : c,
            Ag(W(WindowKind.Weekly, 27, T(4, 9, 0)), W(WindowKind.Weekly, 0, T(4, 9, 0))),
            new("creative", "Criativos", ActivityState.Idle, false, "Simulação", "Simulação",
                new ProviderSnapshot(name, window ? [W(WindowKind.Monthly, used, T(15, 13, 0)) with { StartsAt = now.AddDays(-15) }] : [], at, Source: page ? PageCredits.Source : "MCP oficial", Stale: stale)
                { Credits = new CreditFigures(left, whole, whole is null ? null : used / 100 * whole, true), Alert = alert, AlertSevere = severe })
        ];
        var defaults = new AppSettings();
        using var form = new MonitorForm();
        form.PcName = "Meu PC";
        var pc = new PcSnapshot(now, 28, null, 75, true, "GPU", 40, 59, null, null, null, 0, 22.1, 32,
            [new("E", 1024, 409, null, null, 0), new("C", 512, 184, null, null, 0)], false, null, [], [], [], null, [], PcVerdict.Free);
        form.ShowPc(true, pc, [], new PcLimits(defaults.PcGpuTempLimit, defaults.PcCpuTempLimit, defaults.PcRamLimit, defaults.PcDiskFreeGb));
        form.ShowTodo(true, TodoView.Empty);
        foreach (var (tag, agents) in scenarios)
        {
            form.ShowData(agents);
            foreach (var (shape, fit) in new[] { ("grade", new Size(1052, 1423)), ("linha", new Size(1920, 1080)) })
            {
                form.CardsOnly = shape == "linha";
                using var bmp = form.Snapshot(12, fit);
                bmp.Save(Path.Combine(folder, $"{tag}-{shape}.png"), ImageFormat.Png);
            }
        }
        form.CardsOnly = false;
        form.ShowData(scenarios[0].Agents);
        using (var narrow = form.Snapshot(12, new Size(380, 720)))
            narrow.Save(Path.Combine(folder, "a-print-estreita.png"), ImageFormat.Png);
        foreach (var (dpi, sc) in new[] { ("100", 1f), ("150", 1.5f) })
        {
            using var bmp = form.Snapshot(12, sc);
            bmp.Save(Path.Combine(folder, $"a-print-painel-{dpi}.png"), ImageFormat.Png);
        }
    }

    public static void RenderAll(string folder)
    {
        Directory.CreateDirectory(folder);
        var now = DateTimeOffset.Now;
        LimitWindow W(WindowKind k, double used, double hours, bool est = false) =>
            new(k == WindowKind.FiveHour ? "5 horas" : "Semanal", used, now.AddHours(hours), k, est, est ? "estimativa ±8 min" : null);
        ProviderSnapshot Codex(bool five) => new("Codex",
            five ? [W(WindowKind.FiveHour, 34, 2.3), W(WindowKind.Weekly, 77, 90)] : [W(WindowKind.Weekly, 77, 90)],
            now.AddMinutes(-1), null, "codex app-server · account/rateLimits/read",
            Note: five ? null : "O Codex não informa janela de 5 horas para esta conta.");
        var claudeOk = new ProviderSnapshot("Claude Code", [W(WindowKind.FiveHour, 21, 3.8, true), W(WindowKind.Weekly, 5, 150, true)],
            now.AddMinutes(-6), null, "App Claude · histórico local de uso do plano");
        var claudeHot = claudeOk with { Windows = [W(WindowKind.FiveHour, 93, 0.6, true), W(WindowKind.Weekly, 81, 20, true)] };
        var claudeStale = claudeOk with { UpdatedAt = now.AddHours(-3), Stale = true, Note = "Dados desatualizados: última amostra há 3h 00min (o app Claude registra enquanto está aberto)." };
        var claudeMissing = ProviderSnapshot.Unavailable("Claude Code", "Sem dados de cota. Abra o app Claude (desktop) ou use o Claude Code no terminal.");
        var codexMissing = ProviderSnapshot.Unavailable("Codex", "Codex CLI não encontrado.", "codex app-server · account/rateLimits/read");

        AgentStatus Cx(ActivityState s, ProviderSnapshot q) => new("codex", "Codex e Work", s, true,
            s == ActivityState.Working ? "executando tarefa" : s == ActivityState.Waiting ? "tarefa concluída · aguardando você" : "nenhuma tarefa recente",
            "inferido do log local · há 12 s", q);
        AgentStatus Cl(ActivityState s, ProviderSnapshot q) => new("claude", "Claude Code", s, false,
            s == ActivityState.Working ? "usando Bash" : s == ActivityState.Waiting ? "resposta concluída · aguardando você" : "nenhuma sessão ativa",
            "hooks do Claude Code · último evento há 4 s", q);

        var cases = new (string Name, AgentStatus[] Agents)[]
        {
            ("1-working-both", [Cx(ActivityState.Working, Codex(false)), Cl(ActivityState.Working, claudeOk)]),
            ("2-waiting-idle", [Cx(ActivityState.Waiting, Codex(true)), Cl(ActivityState.Idle, claudeHot)]),
            ("3-idle-stale", [Cx(ActivityState.Idle, Codex(false)), Cl(ActivityState.Waiting, claudeStale)]),
            ("4-missing", [Cx(ActivityState.Unknown, codexMissing), Cl(ActivityState.Idle, claudeMissing)]),
        };
        var groups = new[]
        {
            W(WindowKind.Weekly, 34, 159) with { Group = "Gemini" },
            W(WindowKind.FiveHour, 15, 4.4) with { Group = "Gemini" },
            W(WindowKind.Weekly, 41, 110) with { Group = "Gemini 4 Argon" },
            W(WindowKind.FiveHour, 29, 3.9) with { Group = "Gemini 4 Argon" },
            W(WindowKind.Weekly, 19, 94) with { Group = "Claude e GPT" },
            W(WindowKind.FiveHour, 87, 1.6) with { Group = "Claude e GPT" }
        };
        AgentStatus Ag(ActivityState state, string group = "Gemini") => new("antigravity", "Antigravity", state, false, "Estado de teste", "Simulação visual",
            new ProviderSnapshot("Antigravity", groups.Where(w => w.Group == group).ToArray(), now)) { AllWindows = groups };
        for (var i = 0; i < cases.Length; i++) cases[i].Agents = [..cases[i].Agents, Ag(i == 3 ? ActivityState.Unknown : cases[i].Agents[1].State)];
        var settings = new AppSettings { City = "Cidade Exemplo", Latitude = 0, Longitude = 0 };
        (int Hour, int Minute, Weather Weather)[] skies = [(14, 30, Weather.Clear), (18, 5, Weather.PartlyCloudy), (22, 0, Weather.Clear), (12, 0, Weather.Rain)];
        using var form = new MonitorForm();
        for (var c = 0; c < cases.Length; c++)
        {
            var (name, agents) = cases[c];
            var sky = skies[c % skies.Length];
            form.SkyProvider = _ => SkyService.Compute(DateTime.Today.AddHours(sky.Hour).AddMinutes(sky.Minute), settings, null, sky.Weather);
            form.ShowData(agents);
            for (var frame = 0; frame < 2; frame++)
            {
                using var bmp = form.Snapshot(frame == 0 ? 3 : 51);
                Watermark(bmp, "PRÉ-VISUALIZAÇÃO · DADOS SIMULADOS");
                bmp.Save(Path.Combine(folder, $"{name}-f{frame}.png"), ImageFormat.Png);
            }
        }
        // Both periods of the Antigravity list and the two quota layouts in the side-by-side dashboard.
        var defaults = new AppSettings();
        form.PcName = "Meu PC";
        var pc = new PcSnapshot(now, 44, null, 67, true, "GPU", 8, 54, null, null, null, 0, 19.5, 32,
            [new("E", 1024, 483, null, null, 0), new("C", 512, 176, null, null, 0)], false, null, [], [], [], null, [], PcVerdict.Free);
        form.ShowPc(true, pc, [], new PcLimits(defaults.PcGpuTempLimit, defaults.PcCpuTempLimit, defaults.PcRamLimit, defaults.PcDiskFreeGb));
        form.ShowTodo(true, TodoView.Empty);
        var creative = new AgentStatus("creative", "Criativos", ActivityState.Idle, false, "Estado de teste", "Simulação visual",
            new ProviderSnapshot("Criativos", [new LimitWindow("Mensal", 27, null, WindowKind.Monthly)], now));
        foreach (var (tag, group) in new[] { ("semanal", "Gemini"), ("5-horas", "Claude e GPT") })
        {
            var codex = Cx(ActivityState.Working, Codex(false) with { Windows = [W(WindowKind.Weekly, 11, 158)] });
            var claude = Cl(ActivityState.Idle, claudeOk with
            {
                Windows = [W(WindowKind.Weekly, 100, 5, true), W(WindowKind.FiveHour, 39, 3.8, true)]
            });
            form.ShowData([codex, claude, Ag(ActivityState.Working, group), creative]);
            using var bmp = form.Snapshot(12, new Size(1152, 832));
            Watermark(bmp, "PRÉ-VISUALIZAÇÃO · DADOS SIMULADOS");
            bmp.Save(Path.Combine(folder, $"antigravity-{tag}.png"), ImageFormat.Png);
        }

        // Fixed-clock 100% and 150% (96 & 144 DPI) snapshots covering RENOVA EM edge dates.
        {
            var fixedClock = new DateTimeOffset(2026, 11, 25, 16, 1, 0, TimeSpan.FromHours(-3));
            var dSat = fixedClock.AddDays(24); // ~Sáb, 19/12
            var dTom = fixedClock.AddDays(1).AddHours(1); // ~Amanhã
            var wSat = new LimitWindow("Semanal", 42, dSat, WindowKind.Weekly, true, "estimativa");
            var wTom = new LimitWindow("Semanal", 68, dTom, WindowKind.Weekly, true, "estimativa");
            var wRen = new LimitWindow("Semanal", 10, fixedClock.AddDays(6), WindowKind.Weekly) { Renewed = true, RenewedAt = fixedClock.AddMinutes(-15) };
            var fixedAgents = new[]
            {
                Cx(ActivityState.Working, new ProviderSnapshot("Codex", [wSat], fixedClock)),
                Cl(ActivityState.Idle, new ProviderSnapshot("Claude Code", [wTom], fixedClock)),
                new AgentStatus("antigravity", "Antigravity", ActivityState.Idle, false, "Renovado", "Simulação",
                    new ProviderSnapshot("Antigravity", [wRen], fixedClock)) { AllWindows = [wRen] },
                Cx(ActivityState.Unknown, codexMissing) with { Id = "creative", Name = "Criativos" }
            };
            using var dpiForm = new MonitorForm();
            dpiForm.ShowData(fixedAgents);
            foreach (var (tag, sc) in new[] { ("100", 1f), ("150", 1.5f) })
            {
                using var bmp = dpiForm.Snapshot(12, sc);
                Watermark(bmp, $"DPI {Math.Round(sc * 96)} ({tag}%) · DADOS SIMULADOS");
                bmp.Save(Path.Combine(folder, $"renova-em-{tag}.png"), ImageFormat.Png);
            }
        }
        // Only the cards: the panel in a landscape and a portrait window, and the Central's footer in its
        // three shapes (row, column on the right two wide, along the bottom three wide).
        form.CardsOnly = true;
        foreach (var (tag, fit) in new[] { ("deitada", new Size(1920, 1080)), ("em-pe", new Size(1080, 1920)), ("estreita", new Size(700, 1400)) })
        {
            using var bmp = form.Snapshot(12, fit);
            Watermark(bmp, "PRÉ-VISUALIZAÇÃO · DADOS SIMULADOS");
            bmp.Save(Path.Combine(folder, $"so-cartoes-{tag}.png"), ImageFormat.Png);
        }
        var keepFooter = form.FooterCard;
        foreach (var (tag, card) in new[] { ("rodape-linha", 0f), ("rodape-coluna-direita", -2f), ("rodape-embaixo", -1f) })
        {
            form.FooterCard = card;
            using var strip = form.SceneStrip(1f, false);
            strip?.Save(Path.Combine(folder, $"so-cartoes-{tag}.png"), ImageFormat.Png);
        }
        form.FooterCard = keepFooter;
        form.CardsOnly = false;
        // The window at different times of day and weather (same agents)
        (int Hour, int Minute, Weather Weather, string Tag)[] timeline =
        [
            (5, 50, Weather.Clear, "05h50-amanhecer"), (9, 0, Weather.PartlyCloudy, "09h00-parcial"), (13, 0, Weather.Clear, "13h00-sol"),
            (17, 55, Weather.Clear, "17h55-por-do-sol"), (18, 35, Weather.Clear, "18h35-crepusculo"), (23, 0, Weather.Clear, "23h00-noite"),
            (15, 0, Weather.Rain, "15h00-chuva"), (21, 0, Weather.Storm, "21h00-tempestade"), (7, 30, Weather.Fog, "07h30-neblina"),
            (11, 0, Weather.Cloudy, "11h00-nublado")
        ];
        foreach (var (hour, minute, weather, tag) in timeline)
        {
            form.SkyProvider = _ => SkyService.Compute(DateTime.Today.AddHours(hour).AddMinutes(minute), settings, null, weather);
            form.ShowData(cases[0].Agents);
            using var bmp = form.Snapshot(40);
            Watermark(bmp, "PRÉ-VISUALIZAÇÃO · DADOS SIMULADOS");
            bmp.Save(Path.Combine(folder, $"sky-{tag}.png"), ImageFormat.Png);
        }
        // Idle activities (sleep / read / game) for both desks
        form.SkyProvider = _ => SkyService.Compute(DateTime.Today.AddHours(21), settings, null, Weather.Clear);
        for (var cycle = 0; cycle < 5; cycle++)
        {
            PixelOffice.ForcedIdleActivity = cycle;
            VoxelOffice.ForcedIdlePose = new[] { "coffee", "sip", "sleep", "stretch", "coffee" }[cycle];
            form.ShowData([Cx(ActivityState.Idle, Codex(false)), Cl(ActivityState.Idle, claudeOk), Ag(ActivityState.Idle)]);
            using var bmp = form.Snapshot(5);
            Watermark(bmp, "PRÉ-VISUALIZAÇÃO · DADOS SIMULADOS");
            bmp.Save(Path.Combine(folder, $"idle-{cycle}.png"), ImageFormat.Png);
        }
        PixelOffice.ForcedIdleActivity = null;
        VoxelOffice.ForcedIdlePose = null;
        foreach (var catFrame in new[] { 500, 560, 610 })
        {
            using var catPreview = form.Snapshot(catFrame);
            Watermark(catPreview, "PRÉ-VISUALIZAÇÃO · DADOS SIMULADOS");
            catPreview.Save(Path.Combine(folder, $"cat-sleep-{catFrame}.png"), ImageFormat.Png);
        }
        for (var size = 16; size <= 32; size += 8)
        {
            using var icon = TrayIconRenderer.Render(size, [new(Theme.Blue, 23, false), new(Theme.Orange, 79, true)]);
            using var zoom = new Bitmap(size * 8, size * 8);
            using (var g = Graphics.FromImage(zoom))
            {
                g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.NearestNeighbor;
                g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.Half;
                g.DrawImage(icon, 0, 0, size * 8, size * 8);
            }
            zoom.Save(Path.Combine(folder, $"tray-{size}px-x8.png"), ImageFormat.Png);
        }
    }

    /// <summary>
    /// The real panel (current quotas, routine and computer readings) drawn as frame sequences into
    /// <paramref name="folder"/>: "dia-NNNN.jpg" runs the clock from before dawn to late night, "clima-NNNN.jpg" goes
    /// through the weathers in the afternoon, "trabalho-NNNN.jpg" shows everyone working (activity simulated: it is
    /// the only made-up part, so the typing and drawing animations can be seen).
    /// </summary>
    public static async Task<int> RenderTimelapse(string folder)
    {
        Directory.CreateDirectory(folder);
        var sources = new List<IAgentSource> { new CodexAgent(), new ClaudeIntegration(), new AntigravityAgent(), new CreativeCreditsAgent() };
        var settings = AppSettings.Load();
        using var pcMonitor = settings.PcMonitor ? new PcMonitor(settings) { Foreground = true } : null;
        var pcLimits = new PcLimits(settings.PcGpuTempLimit, settings.PcCpuTempLimit, settings.PcRamLimit, settings.PcDiskFreeGb);
        try
        {
            await Task.WhenAll(sources.Select(s => s.RefreshQuotaAsync(true)));
            await Task.Delay(12000);
            var agents = MonitorContext.Collect(sources);
            using var form = new MonitorForm();
            form.PcName = PcText.MachineName(settings.PcName);
            using var todoStore = settings.TodoEnabled ? new TodoStore(watch: false) : null;
            form.ShowTodo(todoStore is not null, todoStore is null ? TodoView.Empty : TodoView.From(todoStore, DateTime.Now, 0));
            var size = new Size(3840, 1404);
            var frame = 0;
            var jpeg = ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid);
            using var quality = new EncoderParameters(1);
            quality.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 93L);
            void Shot(string name, DateTime at, Weather weather, IReadOnlyList<AgentStatus> who)
            {
                form.SkyProvider = _ => SkyService.Compute(at, settings, null, weather);
                form.ResetSky();
                form.ShowData(who);
                form.ShowPc(pcMonitor is not null, pcMonitor?.Current, pcMonitor?.History() ?? [], pcLimits);
                using var bmp = form.Snapshot(frame++, size);
                bmp.Save(Path.Combine(folder, name), jpeg, quality);
            }

            // 1. A whole day: 04:30 to 23:30, one frame every 6 minutes.
            const int dayFrames = 190;
            for (var i = 0; i < dayFrames; i++)
                Shot($"dia-{i:0000}.jpg", DateTime.Today.AddHours(4.5).AddMinutes(i * 6), Weather.Clear, agents);
            // 2. The weathers, mid afternoon: 30 frames each.
            var weathers = new[] { Weather.Clear, Weather.PartlyCloudy, Weather.Cloudy, Weather.Rain, Weather.Storm, Weather.Fog };
            for (var w = 0; w < weathers.Length; w++)
                for (var i = 0; i < 30; i++)
                    Shot($"clima-{w * 30 + i:0000}.jpg", DateTime.Today.AddHours(w == 4 ? 20.5 : 15), weathers[w], agents);
            // 3. Everyone at work (simulated activity), early evening.
            var busy = agents.Select(a => a with { State = ActivityState.Working }).ToArray();
            for (var i = 0; i < 120; i++)
                Shot($"trabalho-{i:0000}.jpg", DateTime.Today.AddHours(18.6), Weather.PartlyCloudy, busy);
            return 0;
        }
        finally
        {
            foreach (var source in sources) source.Dispose();
        }
    }

    /// <summary>
    /// 288 frames, 125 ms apart, of the real panel in the early evening. Simulated for the recording: who is working,
    /// a three-task routine, a task being typed (6–9 s), a reminder (11 s) and a check mark (24 s).
    /// </summary>
    public static async Task<int> RenderLife(string folder)
    {
        Directory.CreateDirectory(folder);
        var sources = new List<IAgentSource> { new CodexAgent(), new ClaudeIntegration(), new AntigravityAgent(), new CreativeCreditsAgent() };
        var settings = AppSettings.Load();
        using var pcMonitor = settings.PcMonitor ? new PcMonitor(settings) { Foreground = true } : null;
        var pcLimits = new PcLimits(settings.PcGpuTempLimit, settings.PcCpuTempLimit, settings.PcRamLimit, settings.PcDiskFreeGb);
        try
        {
            await Task.WhenAll(sources.Select(s => s.RefreshQuotaAsync(true)));
            await Task.Delay(12000);
            var agents = MonitorContext.Collect(sources).Select(a => a.Id is "codex" or "claude" ? a with { State = ActivityState.Working } : a.Id == "antigravity" ? a with { State = ActivityState.Idle } : a).ToArray();
            using var form = new MonitorForm();
            form.PcName = PcText.MachineName(settings.PcName);
            form.SkyProvider = _ => SkyService.Compute(DateTime.Today.AddHours(19.2), settings, null, Weather.PartlyCloudy);
            form.ShowData(agents);
            form.ShowPc(pcMonitor is not null, pcMonitor?.Current, pcMonitor?.History() ?? [], pcLimits);
            TodoView Routine(int done, long check) => new(
                [new("a", "Responder os clientes", true, null, false), new("b", "Gravar o vídeo do dia", done > 1, "19:10", false), new("c", "Fechar o relatório", false, "20:00", false)],
                done, 3, done > 1 ? "20:00" : "19:10", done > 1 ? "Fechar o relatório" : "Gravar o vídeo do dia", 2, check);
            var jpeg = ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid);
            using var quality = new EncoderParameters(1);
            quality.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 92L);
            long check = 0;
            for (var i = 0; i < 288; i++)
            {
                var now = 1_000 + i * 125L;
                AnimClock.Fixed = now;
                var t = i * 125;
                if (t is >= 6_000 and < 9_000) OrgVoxelOffice.NoteTyping();
                if (t == 11_000) OrgVoxelOffice.NoteReminder();
                if (t == 24_000) check = now;
                form.ShowTodo(true, Routine(check == 0 ? 1 : 2, check));
                using var bmp = form.Snapshot(i, new Size(2560, 936));
                bmp.Save(Path.Combine(folder, $"vida-{i:0000}.jpg"), jpeg, quality);
            }
            return 0;
        }
        finally
        {
            AnimClock.Fixed = null;
            foreach (var source in sources) source.Dispose();
        }
    }

    /// <summary>
    /// Frames for the public site, nothing read from the accounts or the computer: "trabalho-NNNN.jpg" (14 s at the
    /// panel's 125 ms pace, everyone working at midday) and "dia-NNNN.jpg" (a day from 06:00 to 23:30 with the usage
    /// rising, 20 s). The cast comes from --elenco2 / --elenco3.
    /// </summary>
    public static int RenderSiteLoops(string folder, bool gridOnly = false)
    {
        Directory.CreateDirectory(folder);
        var now = DateTimeOffset.Now;
        var settings = new AppSettings { City = "Cidade Exemplo", Latitude = 0, Longitude = 0 };
        var defaults = new AppSettings();
        var limits = new PcLimits(defaults.PcGpuTempLimit, defaults.PcCpuTempLimit, defaults.PcRamLimit, defaults.PcDiskFreeGb);
        AgentStatus[] Agents(double k, ActivityState idle)
        {
            ProviderSnapshot Q(string name, params LimitWindow[] w) => new(name, w, now);
            return
            [
                new("codex", "Codex e Work", ActivityState.Working, false, "Simulação", "Simulação",
                    Q("Codex", new LimitWindow("Semanal", 18 + 34 * k, now.AddDays(3.2), WindowKind.Weekly))),
                new("claude", "Claude Code", ActivityState.Working, false, "Simulação", "Simulação",
                    Q("Claude", new LimitWindow("Semanal", 24 + 30 * k, now.AddDays(4.6), WindowKind.Weekly),
                        new LimitWindow("5 horas", 8 + 55 * k, now.AddHours(3.4), WindowKind.FiveHour))),
                new("antigravity", "Antigravity", idle, false, "Simulação", "Simulação",
                    Q("Antigravity", new LimitWindow("Semanal", 12 + 22 * k, now.AddDays(5.1), WindowKind.Weekly))),
                new("creative", "Criativos", idle, false, "Simulação", "Simulação",
                    Q("Magnific", new LimitWindow("Mensal", 20 + 25 * k, now.AddDays(12), WindowKind.Monthly))
                        with { Credits = new CreditFigures(2400 - 1000 * k, 3000, 600 + 1000 * k, false) }),
            ];
        }
        PcSnapshot Pc(double cpu, double gpu) => new(DateTimeOffset.Now, cpu, 3200, 58, true, "GPU Exemplo", gpu, 51, 2100, 6144, 38, 0,
            14.5, 32, [], false, null, [], [], [], null, [], PcVerdict.Free);
        var history = new List<PcSample>();
        var start = DateTimeOffset.Now.AddMinutes(-5);
        for (var s = 0; s < 100; s++)
        {
            var load = 12 + 30 * Math.Max(0, Math.Sin(s / 11.0));
            history.Add(new PcSample(start.AddSeconds(s * 3), load, load * 0.7, 45, 55, 50, 0));
        }
        TodoView Routine(int done) => new(
            [new("a", "Responder os clientes", true, null, false), new("b", "Gravar o vídeo do dia", done > 1, "16:00", false), new("c", "Revisar a proposta", false, "18:30", false)],
            done, 3, done > 1 ? "18:30" : "16:00", done > 1 ? "Revisar a proposta" : "Gravar o vídeo do dia", 2, 0);
        var jpeg = ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid);
        using var quality = new EncoderParameters(1);
        quality.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 92L);
        // 25 frames a second (was the panel's 8) at 1.5× the size, and a choreography so every character
        // keeps changing what it does (typing, a look at you, a stretch, coffee...) instead of the two typing frames.
        var size = new Size(3600, 1569);
        const int step = 40;
        using var form = new MonitorForm();
        form.PcName = "PC";
        void Pose(long t, long loop)
        {
            VoxelOffice.ForcedPoseFor = id => SiteChoreography.Desk(id, t, loop);
            CreativeVoxelOffice.ForcedPose = SiteChoreography.Creative(t, loop);
            OrgVoxelOffice.ForcedPose = SiteChoreography.Org(t, loop);
            PcTech.ForcedPose = SiteChoreography.Tech(t, loop);
            RoomCats.ForceMoving = SiteChoreography.CatsUp(t, loop);
        }
        try
        {
            var busy = Agents(0.35, ActivityState.Working);
            form.SkyProvider = _ => SkyService.Compute(DateTime.Today.AddHours(13), settings, null, Weather.PartlyCloudy);
            form.ResetSky();
            form.ShowData(busy);
            form.ShowTodo(true, Routine(1));
            form.ShowPc(true, Pc(18, 12), history, limits);
            const long workLoop = 16_000;
            if (gridOnly)
            {
                // The whole panel in its 3×2 layout (the tutorial's 1152×832 frame, at 1.5×), everyone working.
                for (var i = 0; i < workLoop / step; i++)
                {
                    long t = i * step;
                    AnimClock.Fixed = 1_000 + t;
                    Pose(t, workLoop);
                    using var bmp = form.Snapshot((int)(t / 125), new Size(1728, 1248));
                    bmp.Save(Path.Combine(folder, $"grade-{i:0000}.jpg"), jpeg, quality);
                }
                // The tutorial's "rooms follow the clock": 4 s of everyone moving at each of its five hours.
                foreach (var hour in new[] { 3.75, 13.0, 17 + 50 / 60.0, 19 + 20 / 60.0, 23.0 })
                {
                    form.SkyProvider = _ => SkyService.Compute(DateTime.Today.AddHours(hour), settings, null, Weather.Clear);
                    form.ResetSky();
                    for (var i = 0; i < 100; i++)
                    {
                        long t = i * step;
                        AnimClock.Fixed = 1_000 + t;
                        Pose(t, workLoop);
                        using var bmp = form.Snapshot((int)(t / 125), size);
                        bmp.Save(Path.Combine(folder, $"hora-{(int)hour:00}{(int)Math.Round(hour % 1 * 60):00}-{i:0000}.jpg"), jpeg, quality);
                    }
                }
                return 0;
            }
            for (var i = 0; i < workLoop / step; i++)
            {
                long t = i * step;
                AnimClock.Fixed = 1_000 + t;
                Pose(t, workLoop);
                using var bmp = form.Snapshot((int)(t / 125), size);
                bmp.Save(Path.Combine(folder, $"trabalho-{i:0000}.jpg"), jpeg, quality);
            }
            const long dayLoop = 20_000;
            const int dayFrames = (int)(dayLoop / step);
            for (var i = 0; i < dayFrames; i++)
            {
                long t = i * step;
                var k = i / (double)(dayFrames - 1);
                AnimClock.Fixed = 40_000 + t;
                Pose(t, dayLoop);
                form.SkyProvider = _ => SkyService.Compute(DateTime.Today.AddHours(6 + 17.5 * k), settings, null, Weather.Clear);
                form.ResetSky();
                form.ShowData(Agents(k, k > 0.85 ? ActivityState.Idle : ActivityState.Working));
                form.ShowTodo(true, Routine(k > 0.55 ? 2 : 1));
                form.ShowPc(true, Pc(10 + 40 * k, 6 + 30 * k), history, limits);
                using var bmp = form.Snapshot(1000 + (int)(t / 125), size);
                bmp.Save(Path.Combine(folder, $"dia-{i:0000}.jpg"), jpeg, quality);
            }
            return 0;
        }
        finally
        {
            AnimClock.Fixed = null;
            VoxelOffice.ForcedPoseFor = null;
            CreativeVoxelOffice.ForcedPose = null;
            OrgVoxelOffice.ForcedPose = null;
            PcTech.ForcedPose = null;
            RoomCats.ForceMoving = false;
        }
    }

    /// <summary>
    /// The server room alone, frame by frame (125 ms, the panel's own pace), through the four machine states with
    /// simulated readings: a short film of the technician. Frames: tecnico-0000.png...
    /// </summary>
    public static int RenderTechVideo(string folder)
    {
        Directory.CreateDirectory(folder);
        var settings = new AppSettings { City = "Cidade Exemplo", Latitude = 0, Longitude = 0 };
        var defaults = new AppSettings();
        var limits = new PcLimits(defaults.PcGpuTempLimit, defaults.PcCpuTempLimit, defaults.PcRamLimit, defaults.PcDiskFreeGb);
        var sky = SkyService.Compute(DateTime.Today.AddHours(19.6), settings, null, Weather.PartlyCloudy);
        PcSnapshot Pc(PcVerdict verdict, double cpu, double gpu, double ram, double cpuTemp, double gpuTemp, HeavyTask? task, IReadOnlyList<PcAlert> alerts) =>
            new(DateTimeOffset.Now, cpu, 3200, cpuTemp, true, "GPU Exemplo", gpu, gpuTemp, 2100, 6144, 60, task is null ? 0 : 1,
                ram / 100 * 32, 32, [], false, null, [], [], [], task, alerts, verdict);
        var render = new HeavyTask(TaskKind.Render, "Renderizando", "ffmpeg", null, DateTimeOffset.Now.AddMinutes(-3));
        // (label, snapshot, technician clock from, to)
        var scenes = new (string Label, PcSnapshot? Pc, long From, long To)[]
        {
            ("Lendo o computador", null, 3_000, 6_500),
            ("PC livre", Pc(PcVerdict.Free, 12, 8, 41, 52, 44, null, []), 11_000, 21_500),
            ("PC livre", Pc(PcVerdict.Free, 9, 5, 40, 50, 43, null, []), 29_000, 35_000),
            ("PC livre", Pc(PcVerdict.Free, 11, 6, 40, 50, 43, null, []), 44_000, 49_000),
            ("PC ocupado", Pc(PcVerdict.Busy, 64, 38, 63, 71, 55, null, []), 14_000, 21_000),
            ("Renderizando", Pc(PcVerdict.Rendering, 78, 86, 70, 79, 72, render, []), 12_000, 19_000),
            ("No limite", Pc(PcVerdict.Limit, 97, 95, 94, 92, 86, render, [new PcAlert("ram", "Memória", "No limite")]), 0, 8_500),
        };
        var history = new List<PcSample>();
        var start = DateTimeOffset.Now.AddMinutes(-5);
        for (var s = 0; s < 100; s++)
        {
            var load = 15 + 60 * Math.Max(0, Math.Sin(s / 14.0));
            history.Add(new PcSample(start.AddSeconds(s * 3), load, load * 0.9, 50, 60, 55, 0));
        }
        using var bmp = new Bitmap(996, 846, PixelFormat.Format32bppArgb);
        using var label = new Font("Segoe UI Semibold", 20f, GraphicsUnit.Pixel);
        var frame = 0;
        try
        {
            foreach (var (text, pc, from, to) in scenes)
            {
                for (var t = from; t < to; t += 125)
                {
                    AnimClock.Fixed = t;
                    using (var g = Graphics.FromImage(bmp))
                    {
                        g.Clear(Color.FromArgb(10, 12, 20));
                        PcPaint.Scene(g, new RectangleF(0, 0, 996, 762), pc, history, limits, frame, sky);
                        g.ResetTransform();
                        g.ResetClip();
                        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                        var verdict = pc is null ? Theme.TextFaint : PcPaint.VerdictColor(pc.Verdict);
                        using var dot = new SolidBrush(verdict);
                        g.FillEllipse(dot, 24, 790, 16, 16);
                        TextRenderer.DrawText(g, text, label, new Point(50, 782), Color.FromArgb(220, 226, 240));
                    }
                    bmp.Save(Path.Combine(folder, $"tecnico-{frame++:0000}.png"), ImageFormat.Png);
                }
            }
        }
        finally { AnimClock.Fixed = null; }
        return 0;
    }

    public static async Task<int> RenderReal(string file)
    {
        var sources = new List<IAgentSource> { new CodexAgent(), new ClaudeIntegration(), new AntigravityAgent(), new CreativeCreditsAgent() };
        var pcSettings = AppSettings.Load();
        using var pcMonitor = pcSettings.PcMonitor ? new PcMonitor(pcSettings) { Foreground = true } : null;
        var pcLimits = new PcLimits(pcSettings.PcGpuTempLimit, pcSettings.PcCpuTempLimit, pcSettings.PcRamLimit, pcSettings.PcDiskFreeGb);
        using var macMonitor = MacConfig.Present(pcSettings) ? new MacMonitor { Foreground = true } : null;
        try
        {
            await Task.WhenAll(sources.Select(s => s.RefreshQuotaAsync(true)));
            using var sky = new SkyService(AppSettings.Load());
            await Task.Delay(12000); // let the session-log scan and the first weather reading finish
            var agents = MonitorContext.Collect(sources);
            using var form = new MonitorForm { SkyProvider = sky.Current };
            form.ShowData(agents);
            var pc = pcMonitor?.Current;
            IReadOnlyList<PcSample> pcHistory = pcMonitor?.History() ?? [];
            form.PcName = PcText.MachineName(pcSettings.PcName);
            using var todoStore = pcSettings.TodoEnabled ? new TodoStore(watch: false) : null;
            var todoView = todoStore is null ? null : TodoView.From(todoStore, DateTime.Now, 0);
            form.ShowTodo(todoStore is not null, todoView ?? TodoView.Empty);
            form.ShowPc(pcMonitor is not null, pc, pcHistory, pcLimits);
            if (macMonitor is not null)
            {
                for (var wait = 0; wait < 40 && macMonitor.Current.Online is null; wait++) await Task.Delay(500);
                form.ShowMac(true, macMonitor.Current);
                foreach (var scale in new[] { 1f, 1.5f })
                {
                    using var pair = new Bitmap((int)(584 * scale), (int)(312 * scale));
                    using var graphics = Graphics.FromImage(pair);
                    graphics.Clear(Theme.Modern ? Theme.ModernBg : Color.FromArgb(5, 10, 16));
                    graphics.ScaleTransform(scale, scale);
                    graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                    PcPaint.Card(graphics, new RectangleF(8, 8, 276, 296), pc, pcLimits, false, 0, form.PcName);
                    PcPaint.MacCard(graphics, new RectangleF(300, 8, 276, 296), macMonitor.Current, false, 0);
                    pair.Save(Path.ChangeExtension(file, null) + $"-localPc-mac-{scale * 100:0}.png", ImageFormat.Png);
                }
                File.WriteAllText(Path.ChangeExtension(file, null) + "-mac.txt", MacMonitor.Describe(macMonitor.Current));
            }
            using var bmp = form.Snapshot(0);
            bmp.Save(file, ImageFormat.Png);
            // A large render of the same panel (single row, about 2.2x), for presentations and close-ups.
            using (var large = form.Snapshot(0, new Size(3840, 1404))) large.Save(Path.ChangeExtension(file, null) + "-hd.png", ImageFormat.Png);
            // Side-dock cards, the settings tabs and an out-of-quota scene, next to the panel snapshot.
            var stem = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(file))!, Path.GetFileNameWithoutExtension(file));
            // The same panel in windows of other shapes: portrait monitor, its two halves, half of a landscape one.
            foreach (var (tag, size) in new[] { ("tela-cheia", new Size(1920, 1080)), ("retrato", new Size(1080, 1920)), ("retrato-metade", new Size(1080, 960)), ("paisagem-metade", new Size(960, 1032)), ("pequeno", new Size(760, 520)) })
                using (var fitted = form.Snapshot(0, size)) fitted.Save($"{stem}-janela-{tag}.png", ImageFormat.Png);
            // The side dock open (half disc): resting, and with one gauge under the pointer.
            using (var dock = new DockForm { PcName = PcText.MachineName(pcSettings.PcName) })
            {
                using (var open = dock.Snapshot(agents, pcMonitor is not null, pc, -1, todoView)) open.Save($"{stem}-barra-circular.png", ImageFormat.Png);
                using (var slim = dock.SnapshotSlim(agents, pcMonitor is not null, pc, todoView)) slim.Save($"{stem}-barra-repouso.png", ImageFormat.Png);
                using (var hover = dock.Snapshot(agents, pcMonitor is not null, pc, 1, todoView)) hover.Save($"{stem}-barra-circular-claude.png", ImageFormat.Png);
                using (var hoverOrg = dock.Snapshot(agents, pcMonitor is not null, pc, agents.Count, todoView)) hoverOrg.Save($"{stem}-barra-circular-rotina.png", ImageFormat.Png);
            }
            if (pcMonitor is not null)
            {
                using (var pcFlyout = new PcFlyout { PcName = PcText.MachineName(pcSettings.PcName) })
                using (var card = pcFlyout.Snapshot(pc, pcHistory, pcLimits)) card.Save($"{stem}-cartao-pc.png", ImageFormat.Png);
                using (var details = new PcDetailsForm { PcName = PcText.MachineName(pcSettings.PcName) })
                using (var shot = details.Snapshot(pc, pcHistory, pcLimits)) shot.Save($"{stem}-pc-detalhes.png", ImageFormat.Png);
                File.WriteAllText($"{stem}-pc.txt", PcPaint.Details(pc));
            }
            using (var flyout = new QuotaFlyout())
                foreach (var a in agents)
                    using (var card = flyout.Snapshot(a)) card.Save($"{stem}-cartao-{a.Id}.png", ImageFormat.Png);
            var settingsHost = new SettingsHost
            {
                Settings = AppSettings.Load(), GetTopMost = () => true, SetTopMost = _ => { }, SetCloseOnClickOutside = _ => { }, SetWeather = _ => { },
                ChooseCity = () => Task.CompletedTask, Refresh = () => { }, OpenCredits = () => { }, TestNotification = () => { },
                AppearanceChanged = () => { }, HidePanel = () => { }, Exit = () => { }
            };
            using (var settings = new SettingsForm(settingsHost))
            {
                settings.StartPosition = FormStartPosition.Manual;
                settings.Location = new Point(-4000, -4000);
                settings.Show();
                Application.DoEvents();
                foreach (var tab in new[] { "Geral", "Aparência", "Avisos", "Dados", "Provedores", "PC", "Central" })
                {
                    settings.ShowTab(tab);
                    settings.PerformLayout();
                    Application.DoEvents();
                    using var shot = new Bitmap(settings.Width, settings.Height);
                    settings.DrawToBitmap(shot, new Rectangle(0, 0, settings.Width, settings.Height));
                    shot.Save($"{stem}-config-{tab}.png", ImageFormat.Png);
                }
            }
            // The "empty" dialog as it opens (it only measures; nothing is deleted without the button).
            {
                using (var cleanup = new CleanupDialog(string.IsNullOrWhiteSpace(pcSettings.CleanupFolder) ? DiskCleanup.DefaultFolder : pcSettings.CleanupFolder!))
                {
                    cleanup.StartPosition = FormStartPosition.Manual;
                    cleanup.Location = new Point(-4000, -4000);
                    cleanup.Show();
                    // Sleep, not await: this thread owns the dialog and must be the one that keeps pumping its messages.
                    for (var i = 0; i < 50; i++) { Application.DoEvents(); Thread.Sleep(100); }
                    using var shot = new Bitmap(cleanup.Width, cleanup.Height);
                    cleanup.DrawToBitmap(shot, new Rectangle(0, 0, cleanup.Width, cleanup.Height));
                    shot.Save($"{stem}-esvaziar.png", ImageFormat.Png);
                }
            }
            var spent = agents.Select(a => a.Id == "antigravity"
                ? a with { Quota = a.Quota with { Windows = a.Quota.Windows.Select(w => w with { UsedPercent = 100, ResetsAt = DateTimeOffset.Now.AddHours(2).AddMinutes(14) }).ToList() } }
                : a).ToList();
            form.ShowData(spent);
            using (var spentShot = form.Snapshot(0)) spentShot.Save($"{stem}-esgotado.png", ImageFormat.Png);
            using (var flyout = new QuotaFlyout())
            using (var card = flyout.Snapshot(spent.First(a => a.Id == "antigravity"))) card.Save($"{stem}-cartao-esgotado.png", ImageFormat.Png);
            var report = string.Join(Environment.NewLine, agents.Select(a =>
                $"{a.Name}: state={a.State} est={a.StateEstimated} detail='{a.StateDetail}' source='{a.StateSource}' | quota source='{a.Quota.Source}' " +
                $"updated={a.Quota.UpdatedAt:O} stale={a.Quota.Stale} error='{a.Quota.Error}' note='{a.Quota.Note}' | " +
                string.Join("; ", a.Quota.Windows.Select(w => $"{w.Label}[{w.Kind}] used={w.UsedPercent} resets={w.ResetsAt:O} est={w.ResetEstimated} hint='{w.ResetHint}'"))));
            File.WriteAllText(Path.ChangeExtension(file, ".txt"), report + Environment.NewLine + "Céu: " + sky.Current(DateTime.Now).Describe().Replace('\n', '|') + (sky.LastError is { } err ? " | erro: " + err : ""));
            return 0;
        }
        finally
        {
            foreach (var s in sources) s.Dispose();
        }
    }

    /// <summary>
    /// Light check of the rooms: the row of rooms with simulated readings at fixed hours, large ("salas-…") and at the
    /// size of the Central's footer ("rodape-…"). Nothing is read from the accounts or from the computer.
    /// </summary>
    public static void RenderRoomsLight(string folder)
    {
        Directory.CreateDirectory(folder);
        var now = DateTimeOffset.Now;
        AgentStatus A(string id, string name, ActivityState state) => new(id, name, state, false, "Simulação", "Simulação",
            new ProviderSnapshot(name, [new LimitWindow("Semanal", 30, now.AddDays(3), WindowKind.Weekly)], now));
        var agents = new[]
        {
            A("codex", "Codex e Work", ActivityState.Working), A("claude", "Claude Code", ActivityState.Working),
            A("antigravity", "Antigravity", ActivityState.Idle), A("creative", "Criativos", ActivityState.Idle)
        };
        var settings = new AppSettings { City = "Cidade Exemplo", Latitude = 0, Longitude = 0 };
        var defaults = new AppSettings();
        using var form = new MonitorForm();
        form.ShowData(agents);
        form.ShowTodo(true, TodoView.Empty);
        form.ShowPc(true, null, [], new PcLimits(defaults.PcGpuTempLimit, defaults.PcCpuTempLimit, defaults.PcRamLimit, defaults.PcDiskFreeGb));
        try
        {
            VoxelOffice.ForcedIdlePose = "coffee";
            AnimClock.Fixed = 1_000;
            foreach (var (tag, hour) in new[] { ("23h00-noite", 23.0), ("03h45-madrugada", 3.75), ("19h20-anoitecer", 19.33), ("13h00-dia", 13.0), ("17h50-por-do-sol", 17.83) })
            {
                form.SkyProvider = _ => SkyService.Compute(DateTime.Today.AddHours(hour), settings, null, Weather.Clear);
                form.ResetSky();
                form.ShowData(agents);
                using (var large = form.SceneStrip(2f, false)) large?.Save(Path.Combine(folder, $"salas-{tag}.png"), ImageFormat.Png);
                using (var small = form.SceneStrip(0.5f, false)) small?.Save(Path.Combine(folder, $"rodape-{tag}.png"), ImageFormat.Png);
            }
            // The cats' second frame is a patch over the plate: it must sit in the same light, with no visible box.
            RoomCats.ForceMoving = true;
            form.SkyProvider = _ => SkyService.Compute(DateTime.Today.AddHours(23), settings, null, Weather.Clear);
            form.ResetSky();
            form.ShowData(agents);
            using (var cats = form.SceneStrip(2f, false)) cats?.Save(Path.Combine(folder, "salas-23h00-gatos.png"), ImageFormat.Png);
            // The server-room technician, every pose, by night and by day.
            RoomCats.ForceMoving = false;
            foreach (var (tag, hour) in new[] { ("noite", 23.0), ("dia", 13.0) })
            {
                form.SkyProvider = _ => SkyService.Compute(DateTime.Today.AddHours(hour), settings, null, Weather.Clear);
                form.ResetSky();
                foreach (var pose in new[] { "idle", "look", "blink", "tablet", "work-a", "work-b", "watch", "alert", "coffee", "sip", "stretch", "thumbs" })
                {
                    PcTech.ForcedPose = pose;
                    form.ShowData(agents);
                    using (form.SceneStrip(0.5f, false)) { }   // first frame of a new pose carries the dissolve
                    AnimClock.Fixed += 10_000;
                    form.ShowData(agents);
                    using var strip = form.SceneStrip(2f, false);
                    if (strip is null) continue;
                    // Only the server room: the last sixth of the strip.
                    using var room = strip.Clone(new Rectangle(strip.Width * 5 / 6, 0, strip.Width / 6, strip.Height), strip.PixelFormat);
                    room.Save(Path.Combine(folder, $"tecnico-{tag}-{pose}.png"), ImageFormat.Png);
                }
            }
        }
        finally { VoxelOffice.ForcedIdlePose = null; AnimClock.Fixed = null; RoomCats.ForceMoving = false; PcTech.ForcedPose = null; }
    }

    /// <summary>Feeds scripted readings into RenewalWatcher and reports what it would notify.</summary>
    public static string RenewalSelfTest()
    {
        var t0 = DateTimeOffset.Now;
        var watcher = new RenewalWatcher();
        var log = new List<string>();
        AgentStatus Agent(string id, string name, params LimitWindow[] windows) =>
            new(id, name, ActivityState.Idle, false, "", "", new ProviderSnapshot(name, windows, t0));
        LimitWindow Win(WindowKind k, double used, DateTimeOffset? reset, bool est) => new(k.ToString(), used, reset, k, est);
        void Step(string label, DateTimeOffset now, params AgentStatus[] agents)
        {
            var found = watcher.Check(agents, now);
            log.Add($"{label}: {(found.Count == 0 ? "nenhum aviso" : string.Join(" | ", found.Select(f => $"AVISO {f.AgentName} {f.Kind} exato={f.AtExactTime}")))}");
        }
        var codexReset = t0.AddMinutes(1);
        Step("1 primeira leitura (Codex semanal 77%, Claude 5h 28% est.)", t0,
            Agent("codex", "Codex", Win(WindowKind.Weekly, 77, codexReset, false)),
            Agent("claude", "Claude Code", Win(WindowKind.FiveHour, 28, t0.AddHours(3), true), Win(WindowKind.Weekly, 6, t0.AddDays(6), true)));
        Step("2 uso sobe (Claude 5h 35%, semanal 7%)", t0.AddSeconds(30),
            Agent("codex", "Codex", Win(WindowKind.Weekly, 77, codexReset, false)),
            Agent("claude", "Claude Code", Win(WindowKind.FiveHour, 35, t0.AddHours(3), true), Win(WindowKind.Weekly, 7, t0.AddDays(6), true)));
        Step("3 horário exato do Codex passou", t0.AddMinutes(2),
            Agent("codex", "Codex", Win(WindowKind.Weekly, 77, codexReset, false)),
            Agent("claude", "Claude Code", Win(WindowKind.FiveHour, 35, t0.AddHours(3), true), Win(WindowKind.Weekly, 7, t0.AddDays(6), true)));
        Step("4 nova leitura do Codex (0%, nova janela) — sem duplicar", t0.AddMinutes(3),
            Agent("codex", "Codex", Win(WindowKind.Weekly, 0, t0.AddDays(7), false)),
            Agent("claude", "Claude Code", Win(WindowKind.FiveHour, 35, t0.AddHours(3), true), Win(WindowKind.Weekly, 7, t0.AddDays(6), true)));
        Step("5 Claude 5h cai de 35% para 0% (renovou)", t0.AddHours(3),
            Agent("codex", "Codex", Win(WindowKind.Weekly, 1, t0.AddDays(7), false)),
            Agent("claude", "Claude Code", Win(WindowKind.FiveHour, 0, null, true), Win(WindowKind.Weekly, 7, t0.AddDays(6), true)));
        Step("6 Claude 5h volta a subir (4%) — sem aviso", t0.AddHours(3.5),
            Agent("codex", "Codex", Win(WindowKind.Weekly, 1, t0.AddDays(7), false)),
            Agent("claude", "Claude Code", Win(WindowKind.FiveHour, 4, t0.AddHours(8), true), Win(WindowKind.Weekly, 8, t0.AddDays(6), true)));
        Step("7 sem dados do Claude (leitura ausente) — sem aviso", t0.AddHours(4),
            Agent("codex", "Codex", Win(WindowKind.Weekly, 1, t0.AddDays(7), false)),
            Agent("claude", "Claude Code"));
        // the real reading arrives hours after the exact renewal (T3 closed); the panel clears the old reset time.
        watcher = new RenewalWatcher();
        AgentStatus Read(double used, DateTimeOffset? reset, DateTimeOffset at) => new("claude", "Claude Code", ActivityState.Idle, false, "", "",
            new ProviderSnapshot("Claude Code", [Win(WindowKind.Weekly, used, reset, false)], at));
        var weekly = t0.AddHours(1);
        Step("8 Claude semanal 84% antes da renovação", t0, Read(84, weekly, t0));
        Step("9 horário exato passou, leitura antiga aguardando", weekly.AddSeconds(5), Read(84, null, t0));
        Step("10 mesma leitura antiga, 2 h depois — sem aviso", weekly.AddHours(2), Read(84, null, t0));
        Step("11 leitura nova (0%) 4 h depois — sem duplicar", weekly.AddHours(4), Read(0, weekly.AddDays(7), weekly.AddHours(4)));
        Step("12 uso da janela nova em 50% — sem aviso", weekly.AddDays(6), Read(50, weekly.AddDays(7), weekly.AddDays(6)));
        Step("13 renovação seguinte na hora exata", weekly.AddDays(7).AddSeconds(5), Read(50, null, weekly.AddDays(6)));
        log.Add((log[^6..].Select(l => l.Contains("AVISO")).SequenceEqual([false, true, false, false, false, true]) ? "ok   " : "FAIL ") + "renovação exata avisada uma vez, mesmo com a leitura nova horas depois");
        // the 5-hour window waits for a reading; the weekly renewal of the same set is still announced.
        watcher = new RenewalWatcher();
        var both = new AgentStatus("claude", "Claude Code", ActivityState.Idle, false, "", "", new ProviderSnapshot("Claude Code",
            [Win(WindowKind.FiveHour, 90, t0.AddHours(1), false), Win(WindowKind.Weekly, 70, t0.AddHours(3), false)], t0));
        AgentStatus At(DateTimeOffset now) => both with { Quota = both.Quota.WithRenewals(now) };
        watcher.Check([At(t0)], t0);
        var fiveOver = watcher.Check([At(t0.AddHours(2))], t0.AddHours(2));
        var weekOver = watcher.Check([At(t0.AddHours(4))], t0.AddHours(4));
        log.Add((fiveOver is [{ Kind: WindowKind.FiveHour }] && weekOver is [{ Kind: WindowKind.Weekly, AtExactTime: true }] && !At(t0.AddHours(2)).Quota.Stale && At(t0.AddHours(4)).Quota.Stale
            ? "ok   " : "FAIL ") + "5 h vencida espera sozinha; a renovação da semanal continua avisada");
        var (title, text) = RenewalWatcher.Describe([new RenewalWatcher.Renewal("codex", "Codex", WindowKind.Weekly, true, codexReset)]);
        log.Add($"Texto do aviso: {title} — {text}");
        return string.Join(Environment.NewLine, log);
    }

    /// <summary>Shows one real Windows notification from a temporary tray icon, then exits.</summary>
    /// <summary>One notice of the given kind with its own icon (checks the icon and the app's name in Windows).</summary>
    public static void NotificationTest(NoticeKind kind)
    {
        using var icon = new NotifyIcon { Icon = TrayIconRenderer.CreateIcon(16, TrayIconRenderer.Logo), Text = "QuotaDesk (teste)", Visible = true };
        // Inside the message loop, as in the app: our own notice needs it.
        using var start = new System.Windows.Forms.Timer { Interval = 50 };
        start.Tick += (_, _) =>
        {
            start.Stop();
            var ok = ToolToast.Notice(icon, kind, $"QuotaDesk · teste do aviso {kind}", "Assim aparece este tipo de aviso, com o ícone dele.", ToolTipIcon.Info, 10_000);
            try { File.WriteAllText(Path.Combine(Path.GetTempPath(), "quotadesk-notify-test.txt"), ok ? "icone" : "padrao"); }
            catch (IOException) { }
        };
        start.Start();
        using var timer = new System.Windows.Forms.Timer { Interval = 12_000 };
        timer.Tick += (_, _) => Application.ExitThread();
        timer.Start();
        Application.Run();
        icon.Visible = false;
    }

    public static void NotificationTest()
    {
        using var icon = new NotifyIcon { Icon = TrayIconRenderer.CreateIcon(16, TrayIconRenderer.Logo), Text = "QuotaDesk (teste)", Visible = true };
        var (title, text) = RenewalWatcher.Describe([new RenewalWatcher.Renewal("codex", "Codex", WindowKind.Weekly, true, DateTimeOffset.Now)]);
        var withLogo = ToolToast.Show(icon, "codex", title + " (teste)", text, ToolTipIcon.Info);
        try { File.WriteAllText(Path.Combine(Path.GetTempPath(), "quotadesk-notify-test.txt"), withLogo ? "logo" : "padrao"); }
        catch (IOException) { }
        using var timer = new System.Windows.Forms.Timer { Interval = 12_000 };
        timer.Tick += (_, _) => Application.ExitThread();
        timer.Start();
        Application.Run();
        icon.Visible = false;
    }

    private static void Watermark(Bitmap bmp, string text)
    {
        using var g = Graphics.FromImage(bmp);
        using var font = new Font("Segoe UI", 10, FontStyle.Bold, GraphicsUnit.Pixel);
        using var brush = new SolidBrush(Color.FromArgb(230, 255, 190, 70));
        var size = g.MeasureString(text, font);
        using var bg = new SolidBrush(Color.FromArgb(200, 0, 0, 0));
        g.FillRectangle(bg, bmp.Width - size.Width - 18, 4, size.Width + 8, size.Height);
        g.DrawString(text, font, brush, bmp.Width - size.Width - 14, 4);
    }
}
