using System.Drawing.Imaging;

namespace AIUsageMonitor;

/// <summary>Previews of the screens with simulated data (never the user's own readings).</summary>
internal static class ExtrasPreview
{
    /// <summary>Six agents with plausible readings and a week of history.</summary>
    public static (IReadOnlyList<AgentStatus> Agents, UsageHistory History) Sample(string folder)
    {
        var now = DateTimeOffset.Now;
        LimitWindow W(WindowKind k, double used, double hours) => new(k == WindowKind.FiveHour ? "5 horas" : "Semanal", used, now.AddHours(hours), k);
        ProviderSnapshot Credit(string id, double available, double allowance, double days) =>
            new(CreditChoice.Name(id), [new LimitWindow("Mensal", (allowance - available) / allowance * 100, now.AddDays(days), WindowKind.Monthly) { StartsAt = now.AddDays(days).AddMonths(-1) }], now.AddMinutes(-8))
            { Credits = new CreditFigures(available, allowance, allowance - available, true), RenewsAt = now.AddDays(days) };
        var services = new List<(string, ProviderSnapshot, bool)>
        {
            ("magnific", Credit("magnific", 1240, 4000, 2), true),
            ("higgsfield", Credit("higgsfield", 300, 1200, 18), true),
            ("elevenlabs", Credit("elevenlabs", 41_000, 100_000, 9), true),
            ("suno", Credit("suno", 470, 2500, 1.4), true) ,
            ("flow", Credit("flow", 900, 1000, 20), true),
            ("firefly", Credit("firefly", 3000, 4000, 15), true),
            ("heygen", new ProviderSnapshot("HeyGen", [], now.AddDays(-2)) { Alert = "LEITURA FALHOU · SITE MUDOU?", AlertSevere = true }, true),
        };
        services = services.Select(s => (s.Item1, CreditAlerts.Annotate(new AgentStatus("creative", "", ActivityState.Idle, false, "", "", s.Item2) { Services = [s] }, now, 3, _ => false).Services![0].Snapshot, s.Item3)).ToList();
        var agents = new List<AgentStatus>
        {
            new("claude", "Claude Code", ActivityState.Working, false, "usando Bash", "", new ProviderSnapshot("Claude", [W(WindowKind.FiveHour, 92, 1.2), W(WindowKind.Weekly, 71, 60)], now.AddMinutes(-3))),
            new("codex", "Codex e Work", ActivityState.Idle, false, "", "", new ProviderSnapshot("Codex", [W(WindowKind.FiveHour, 18, 3), W(WindowKind.Weekly, 44, 90)], now.AddMinutes(-1))),
            new("antigravity", "Antigravity", ActivityState.Idle, false, "", "", new ProviderSnapshot("Antigravity", [W(WindowKind.Weekly, 35, 100) with { Group = "Gemini" }], now.AddMinutes(-2))),
            new("creative", "Criativos", ActivityState.Idle, false, "", "", services[0].Item2) { Services = services },
        };
        var history = new UsageHistory(Path.Combine(folder, "historico-simulado"));
        var random = new Random(7);
        double claude = 5, codex = 3, ag = 10, mag = 4000, ele = 100_000;
        for (var h = 24 * 7; h >= 0; h -= 1)
        {
            var at = now.AddHours(-h);
            var weekStart = (24 * 7 - h) % (24 * 5) == 0;
            if (weekStart && h != 24 * 7) { claude = 2; codex = 1; }
            claude = Math.Min(100, claude + random.NextDouble() * 1.4);
            codex = Math.Min(100, codex + random.NextDouble() * 0.7);
            ag = Math.Min(100, ag + random.NextDouble() * 0.3);
            if (at.Hour is > 9 and < 23) { mag = Math.Max(0, mag - random.Next(0, 40)); ele = Math.Max(0, ele - random.Next(0, 900)); }
            history.Record([
                new(at, "claude:weekly", claude, ResetsAt: at.AddHours(10)), new(at, "codex:weekly", codex), new(at, "antigravity:model", ag),
                new(at, "credit:magnific", null, mag, 4000, now.AddDays(2)), new(at, "credit:elevenlabs", null, ele, 100_000, now.AddDays(9))]);
        }
        return (agents, history);
    }

    public static void History(string folder)
    {
        Directory.CreateDirectory(folder);
        var (agents, history) = Sample(folder);
        var settings = AppSettings.Load(Path.Combine(folder, "config-simulada.json"));
        settings.Prices = new() { ["claude"] = 550, ["codex"] = 110, ["antigravity"] = 97, ["magnific"] = 120, ["elevenlabs"] = 110, ["suno"] = 55, ["higgsfield"] = 160, ["flow"] = 999, ["firefly"] = 290 };
        foreach (var (tab, period) in new[] { ("Histórico", "7"), ("Histórico", "30"), ("Custos", "7") })
            foreach (var scale in new[] { 1f, 1.5f })
            {
                HistoryForm.ForcedScale = scale;
                using var form = new HistoryForm(history, () => agents, settings, tab)
                {
                    StartPosition = FormStartPosition.Manual, Location = new Point(-8000, -8000), ShowInTaskbar = false
                };
                form.SetPeriod(period);
                form.Show();
                Application.DoEvents();
                using var bmp = new Bitmap(form.Width, form.Height);
                form.DrawToBitmap(bmp, new Rectangle(Point.Empty, form.Size));
                bmp.Save(Path.Combine(folder, $"{(tab == "Custos" ? "custos" : "historico-" + period)}-{(int)(scale * 100)}.png"), ImageFormat.Png);
                form.Close();
            }
        HistoryForm.ForcedScale = null;
    }

    /// <summary>Runs the phone page with simulated data on 127.0.0.1:port for some seconds (key "previa").</summary>
    public static void Phone(string folder, int port, int seconds)
    {
        Directory.CreateDirectory(folder);
        var (agents, _) = Sample(folder);
        QuotaBoard.Publish(agents);
        QuotaBoard.PublishTodo(["10:00 · Tarefa de exemplo A", "15:30 · Tarefa de exemplo B", "Tarefa de exemplo C"]);
        using var form = new MonitorForm();
        form.ShowData(agents);
        form.FooterCard = 330;
        byte[]? png;
        using (var bmp = form.SceneStrip(1.4f, true))
        {
            png = MonitorContext.Jpeg(bmp!);
            File.WriteAllBytes(Path.Combine(folder, "cena-celular.jpg"), png);
        }
        using var server = new PhoneServer(port, "previa", () => Task.FromResult<byte[]?>(png));
        server.Start();
        // No window here: keep the message loop turning so nothing waits on this thread.
        var until = DateTime.UtcNow.AddSeconds(seconds);
        File.WriteAllText(Path.Combine(folder, "endereco.txt"), $"http://127.0.0.1:{port}/?k=previa");
        while (DateTime.UtcNow < until) { Application.DoEvents(); Thread.Sleep(50); }
    }
}
