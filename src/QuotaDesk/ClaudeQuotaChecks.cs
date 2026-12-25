using System.Text.Json;

namespace AIUsageMonitor;

internal static class ClaudeQuotaChecks
{
    public static string Run()
    {
        var checks = new List<string>();
        void Check(bool passed, string label)
        {
            if (!passed) throw new InvalidOperationException(label);
            checks.Add("OK: " + label);
        }

        var now = DateTimeOffset.Parse("2025-10-14T19:00:00-03:00");
        // Use outside this PC (browser extension, claude.ai, the app's chat): a rise with no Claude Code writing here.
        var rise = now.AddMinutes(-5);
        Check(ClaudeIntegration.UsedOutside(ActivityState.Idle, rise, null, now), "uso fora: cota subiu e nada local");
        Check(ClaudeIntegration.UsedOutside(ActivityState.Idle, rise, now.AddHours(-2), now), "uso fora: Claude Code parado há horas");
        Check(!ClaudeIntegration.UsedOutside(ActivityState.Idle, rise, now.AddMinutes(-12), now), "uso fora: não quando o Claude Code escreveu no intervalo");
        Check(!ClaudeIntegration.UsedOutside(ActivityState.Working, rise, null, now), "uso fora: não enquanto trabalha aqui");
        Check(!ClaudeIntegration.UsedOutside(ActivityState.Idle, now.AddMinutes(-40), null, now), "uso fora: some depois de 20 min");
        // limit resets read by the Claude.ai tab — paused, spent or ended grants do not count.
        using (var grants = JsonDocument.Parse("""
            {"grants":[{"left":1,"ends":"2025-12-23T07:00:00Z","paused":false},{"left":2,"ends":"2025-09-30T04:00:00Z","paused":false},
                       {"left":1,"ends":null,"paused":true},{"left":0,"ends":"2025-11-30T04:00:00Z","paused":false},{"left":1,"ends":null,"paused":false}]}
            """))
        {
            var r = ClaudeResets.Parse(grants.RootElement, now);
            Check(r is { Available: 2 } && r.Expirations.Count == 1 && r.Expirations[0] == DateTimeOffset.Parse("2025-12-23T07:00:00Z"), "resets do Claude: soma só os válidos");
            var folder = Path.Combine(Path.GetTempPath(), "quotadesk-claude-resets-" + Guid.NewGuid().ToString("N")[..6]);
            ClaudeResets.Save(r!, folder);
            var fresh = ClaudeResets.Current(now, folder);
            var cached = ClaudeResets.Current(now, folder);
            var aged = ClaudeResets.Current(now.AddDays(4), folder);
            try { Directory.Delete(folder, true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            Check(fresh is { Available: 2 } && cached is { Available: 2 } && aged is null, "resets do Claude: leitura vale 3 dias (e cache mantém valor)");
            Check(ClaudeResets.Parse(JsonDocument.Parse("{\"none\":true}").RootElement, now) is null, "resets do Claude: resposta sem lista não vira zero");
        }
        ClaudeResetsChecks.Run(Check);
        var confirmed = DateTimeOffset.Parse("2025-10-15T09:00:00-03:00");
        var inaccurate = DateTimeOffset.Parse("2025-10-15T18:29:00-03:00");
        ProviderSnapshot Snapshot(double used, DateTimeOffset? reset, DateTimeOffset captured, bool estimated) =>
            new("Claude Code", [new LimitWindow("Semanal", used, reset, WindowKind.Weekly, estimated)],
                captured, Source: estimated ? "histórico local" : "statusLine do Claude Code (exato)");

        var desktop = Snapshot(78, inaccurate, now.AddMinutes(-1), true);
        var statusLine = Snapshot(72, confirmed, now.AddHours(-2), false);
        var official = ClaudeQuota.MergeSources(statusLine, desktop, now, null);
        var officialWindow = official.Find(WindowKind.Weekly);
        Check(officialWindow is { UsedPercent: 78, ResetEstimated: false } &&
              officialWindow.ResetsAt == confirmed && official.UpdatedAt == desktop.UpdatedAt,
            "horário oficial distante da estimativa prevalece, preservando o percentual mais recente");

        var manual = ClaudeQuota.MergeSources(null, desktop, now, confirmed);
        Check(manual.Find(WindowKind.Weekly)?.ResetsAt == confirmed &&
              manual.Note?.Contains("informado", StringComparison.OrdinalIgnoreCase) == true,
            "renovação às 09:00 informada pelo usuário tem origem explícita");

        var newerOfficialReset = confirmed.AddHours(1);
        var preferred = ClaudeQuota.MergeSources(
            Snapshot(72, newerOfficialReset, now.AddHours(-2), false), desktop, now, confirmed);
        Check(preferred.Find(WindowKind.Weekly) is { ResetEstimated: false } preferredWindow &&
              preferredWindow.ResetsAt == newerOfficialReset,
            "horário oficial tem prioridade sobre a confirmação manual");

        var afterReset = confirmed.AddMinutes(1);
        var oldDesktop = Snapshot(78, inaccurate, confirmed.AddMinutes(-1), true);
        var waiting = ClaudeQuota.MergeSources(null, oldDesktop, afterReset, confirmed).WithRenewals(afterReset);
        Check(waiting.Stale && waiting.Find(WindowKind.Weekly)?.UsedPercent == 78 &&
              waiting.Find(WindowKind.Weekly)?.ResetsAt is null,
            "renovação manual vencida aguarda nova leitura sem inventar uso zero");

        var freshDesktop = Snapshot(4, null, confirmed.AddMinutes(5), true);
        var newCycle = ClaudeQuota.MergeSources(null, freshDesktop, confirmed.AddMinutes(6), confirmed);
        Check(newCycle.Find(WindowKind.Weekly) is { UsedPercent: 4, ResetsAt: null } && !newCycle.Stale,
            "nova amostra após a renovação não reaproveita confirmação do ciclo anterior");

        var later = DateTimeOffset.Parse("2025-10-15T17:20:00-03:00");
        var nextWeek = DateTimeOffset.Parse("2025-10-22T09:00:00-03:00");
        var current = Snapshot(2, null, later.AddMinutes(-1), true);
        var recurring = ClaudeQuota.MergeSources(null, current, later, confirmed, true);
        Check(recurring.Find(WindowKind.Weekly) is { UsedPercent: 2 } recurringWindow &&
              recurringWindow.ResetsAt == nextWeek && recurringWindow.PacePercent(later) is > 0 &&
              recurringWindow.PaceDelta(later) is not null,
            "novo ciclo mantém uso real de 2%, renova na próxima quarta às 09:00 e calcula a folga");
        var delayed = ClaudeQuota.MergeSources(null, oldDesktop, afterReset, confirmed, true).WithRenewals(afterReset);
        Check(delayed.Stale && delayed.Find(WindowKind.Weekly) is { UsedPercent: 78, ResetsAt: null },
            "recorrência não transporta percentual antigo para um ciclo novo sem leitura");
        var exactRecurring = ClaudeQuota.MergeSources(statusLine, desktop, now, confirmed, true);
        Check(exactRecurring.Find(WindowKind.Weekly)?.ResetsAt == confirmed,
            "horário oficial continua prioritário com recorrência habilitada");
        Check(ClaudeQuota.NextConfirmedWeeklyReset(confirmed, confirmed) == nextWeek &&
              ClaudeQuota.NextConfirmedWeeklyReset(confirmed, nextWeek.AddDays(21).AddMinutes(1)) == nextWeek.AddDays(28),
            "limite exato e várias semanas sem abrir o app avançam para a quarta correta");
        ProviderSnapshot? History(params (string At, int Used)[] samples)
        {
            var path = Path.Combine(Path.GetTempPath(), "quotadesk-claude-history-check-" + Guid.NewGuid().ToString("N") + ".json");
            try
            {
                File.WriteAllText(path, JsonSerializer.Serialize(new
                {
                    version = 2,
                    samples = samples.Select(sample => new
                    {
                        t = DateTimeOffset.Parse(sample.At).ToUnixTimeMilliseconds(),
                        u = new { fh = 0, sd = sample.Used }
                    }).ToArray()
                }));
                return ClaudeQuota.ReadDesktopHistory(now, path);
            }
            finally
            {
                if (File.Exists(path)) File.Delete(path);
            }
        }

        var wideBoundary = History(
            ("2025-10-08T00:00:00-03:00", 90),
            ("2025-10-08T13:00:00-03:00", 10),
            ("2025-10-14T17:00:00-03:00", 78));
        Check(wideBoundary?.Find(WindowKind.Weekly) is { UsedPercent: 78, ResetsAt: null },
            "histórico com queda em intervalo de 13 horas não inventa horário de renovação");

        var narrowBoundary = History(
            ("2025-10-08T08:55:00-03:00", 90),
            ("2025-10-08T09:05:00-03:00", 10),
            ("2025-10-14T17:00:00-03:00", 78));
        Check(narrowBoundary?.Find(WindowKind.Weekly) is { UsedPercent: 78, ResetsAt: null },
            "mesmo um histórico semanal com amostras próximas exige horário oficial ou informado");

        // Samples with nothing in them after the last reading: each window keeps the date of its own sample.
        var emptyPath = Path.Combine(Path.GetTempPath(), "quotadesk-claude-empty-check-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            long T(string at) => DateTimeOffset.Parse(at).ToUnixTimeMilliseconds();
            File.WriteAllText(emptyPath, JsonSerializer.Serialize(new
            {
                version = 2,
                samples = new object[] { new { t = T("2025-10-14T17:00:00-03:00"), u = new { fh = 26, sd = 50 } }, new { t = T("2025-10-14T18:55:00-03:00"), u = new { } } }
            }));
            var dated = ClaudeQuota.ReadDesktopHistory(now, emptyPath);
            Check(dated is { Windows.Count: 2 } && dated.UpdatedAt == DateTimeOffset.Parse("2025-10-14T18:55:00-03:00") && dated.Windows.All(w => w.SampledAt == DateTimeOffset.Parse("2025-10-14T17:00:00-03:00")),
                "amostra vazia depois da leitura não muda a data do percentual de cada janela");
        }
        finally
        {
            if (File.Exists(emptyPath)) File.Delete(emptyPath);
        }

        // Plan change to one without the 5-hour limit: samples keep only "sd".
        var planPath = Path.Combine(Path.GetTempPath(), "quotadesk-claude-plan-check-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            long T(string at) => DateTimeOffset.Parse(at).ToUnixTimeMilliseconds();
            File.WriteAllText(planPath, JsonSerializer.Serialize(new
            {
                version = 2,
                samples = new object[]
                {
                    new { t = T("2025-10-14T17:00:00-03:00"), u = new { fh = 26, sd = 97 } },
                    new { t = T("2025-10-14T17:15:00-03:00"), u = new { fh = 48, sd = 100 } },
                    new { t = T("2025-10-14T18:30:00-03:00"), u = (object)new { sd = 1 } },
                    new { t = T("2025-10-14T18:55:00-03:00"), u = (object)new { sd = 9 } }
                }
            }));
            var noFive = ClaudeQuota.ReadDesktopHistory(now, planPath);
            Check(noFive is not null && noFive.Find(WindowKind.FiveHour) is null &&
                  noFive.Find(WindowKind.Weekly) is { UsedPercent: 9 } && !noFive.Stale,
                "plano sem limite de 5 horas: a janela some, o semanal segue atual e nada fica desatualizado");
        }
        finally
        {
            if (File.Exists(planPath)) File.Delete(planPath);
        }

        // usage recorded by T3 Code (exact, no click needed).
        var t3Path = Path.Combine(Path.GetTempPath(), "quotadesk-t3-usage-check-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            File.WriteAllText(t3Path, """
                {"auth":{"x":1},"usageLimits":{"checkedAt":"2025-10-14T21:55:00Z","windows":[
                  {"id":"five_hour","usedPercent":12,"resetsAt":"2025-10-14T20:00:00Z"},
                  {"id":"seven_day","usedPercent":77,"resetsAt":"2025-10-15T12:00:00Z"},
                  {"id":"seven_day_fable","usedPercent":37,"resetsAt":"2025-10-15T12:00:00Z"}]}}
                """);
            var t3 = T3Usage.ReadClaude(now, t3Path);
            Check(t3 is { Stale: false, Windows.Count: 3 } && t3.Find(WindowKind.Weekly) is { UsedPercent: 77, ResetEstimated: false, Model: null } w &&
                  w.ResetsAt == confirmed.AddHours(0) && t3.Windows.Single(x => x.Model is not null) is { Label: "Semanal · Fable", Model: "Fable", UsedPercent: 37, Kind: WindowKind.Other },
                "T3 Code: semanal exato; a janela por modelo vira \"Semanal · Fable\" e não toma o lugar do semanal");
            // plan without 5 hours, the model's weekly limit spent, the array in another order.
            File.WriteAllText(t3Path, """
                {"usageLimits":{"checkedAt":"2025-10-14T21:55:00Z","windows":[
                  {"id":"seven_day_fable","usedPercent":100,"resetsAt":"2025-10-15T11:59:59.537Z"},
                  {"id":"seven_day","usedPercent":86,"resetsAt":"2025-10-15T12:00:00.000Z"},
                  {"id":"seven_day_x$","usedPercent":5,"resetsAt":"2025-10-15T12:00:00Z"}]}}
                """);
            T3Usage.Invalidate();
            var ultra = ClaudeQuota.MergeSources(T3Usage.ReadClaude(now, t3Path), null, now, null);
            var fable = ultra.Windows.FirstOrDefault(x => x.Model == "Fable");
            var ultraAgent = new AgentStatus("claude", "x", ActivityState.Idle, false, "", "", ultra);
            Check(ultra.Windows.Count == 2 && ultra.Find(WindowKind.FiveHour) is null && ultra.Find(WindowKind.Weekly) is { UsedPercent: 86 } &&
                  fable is { UsedPercent: 100 } && fable.ResetsAt == DateTimeOffset.Parse("2025-10-15T11:59:59.537Z"),
                "T3 Code sem 5 h: semanal geral e do Fable com o horário de cada um; nome estranho fica de fora");
            Check(Exhaustion.Of(ultraAgent, now) is null && DockForm.Tightest(ultraAgent, now) is { Model: null, UsedPercent: 86 } &&
                  MonitorContext.Tightest(new AgentStatus("claude", "x", ActivityState.Idle, false, "", "", new ProviderSnapshot("x",   // reads the real clock
                      [new LimitWindow("Semanal · Fable", 100, DateTimeOffset.Now.AddDays(2)) { Model = "Fable" }, new LimitWindow("Semanal", 86, DateTimeOffset.Now.AddDays(2), WindowKind.Weekly)], DateTimeOffset.Now))) == 14 &&
                  QuotaBoard.Tightest(ultraAgent) is { Used: 86 },
                "Fable a 100% não deixa o Claude inteiro esgotado: dock, bandeja e celular seguem o semanal geral");
            // back on Ultra, the PC's T3 still had the old 5-hour window (98%) while the Mac's, 25 s older, did not.
            {
                var weekly = new LimitWindow("Semanal", 1, now.AddDays(6), WindowKind.Weekly);
                var withFive = new ProviderSnapshot("Claude Code", [new LimitWindow("5 horas", 98, now.AddHours(2), WindowKind.FiveHour), weekly], now);
                var without = new ProviderSnapshot("Claude Code", [weekly], now.AddSeconds(-25));
                var upgraded = ClaudeQuota.WithoutDroppedFiveHour(T3Usage.Newest(withFive, without, now), [withFive, without])!;
                Check(upgraded.Find(WindowKind.FiveHour) is null && upgraded.Find(WindowKind.Weekly) is { UsedPercent: 1 },
                    "Plano: subiu para Ultra e uma cópia do T3 ainda tem a janela de 5 h; a leitura recente sem ela vence");
                var oldMac = without with { UpdatedAt = now.AddHours(-2), Stale = true };
                Check(ClaudeQuota.WithoutDroppedFiveHour(withFive, [withFive, oldMac])!.Find(WindowKind.FiveHour) is { UsedPercent: 98 },
                    "Plano: desceu para Max; leitura velha sem 5 h não esconde a janela que voltou");
                Check(ClaudeQuota.WithoutDroppedFiveHour(withFive, [withFive, null])!.Find(WindowKind.FiveHour) is not null,
                    "Plano: com uma fonte só, a janela de 5 h informada aparece");
            }
            var desktopNewer = new ProviderSnapshot("Claude Code", [new LimitWindow("Semanal", 88, null, WindowKind.Weekly, true)], now.AddMinutes(10));
            var mixed = ClaudeQuota.MergeSources(T3Usage.ReadClaude(now, t3Path), desktopNewer, now.AddMinutes(40), null);
            Check(mixed.Find(WindowKind.Weekly) is { UsedPercent: 88 } && mixed.Windows.SingleOrDefault(x => x.Model == "Fable") is { UsedPercent: 100 } f2 &&
                  f2.SampledAt == DateTimeOffset.Parse("2025-10-14T21:55:00Z"),
                "histórico do app mais novo atualiza o semanal e mantém o Fable com a hora da leitura dele");
            Check(ClaudeQuota.MergeSources(T3Usage.ReadClaude(now, t3Path), desktopNewer, DateTimeOffset.Parse("2025-10-15T12:30:00Z"), null).Windows.All(x => x.Model is null),
                "depois da renovação do Fable os 100% antigos não voltam pelo histórico");
            Check(T3Usage.ModelOf("seven_day_fable") == ("Semanal", "Fable") && T3Usage.ModelOf("seven_day_opus_4") == ("Semanal", "Opus 4") &&
                  T3Usage.ModelOf("seven_day_") is null && T3Usage.ModelOf("seven_day") is null && T3Usage.ModelOf("monthly_fable") is null,
                "nome do modelo sai do id do T3, e só de ids conhecidos");
            File.WriteAllText(t3Path, """
                {"auth":{"x":1},"usageLimits":{"checkedAt":"2025-10-14T21:55:00Z","windows":[
                  {"id":"five_hour","usedPercent":12,"resetsAt":"2025-10-14T20:00:00Z"},
                  {"id":"seven_day","usedPercent":77,"resetsAt":"2025-10-15T12:00:00Z"},
                  {"id":"seven_day_fable","usedPercent":37,"resetsAt":"2025-10-15T12:00:00Z"}]}}
                """);
            T3Usage.Invalidate();
            t3 = T3Usage.ReadClaude(now, t3Path);
            var waitingFive = ClaudeQuota.MergeSources(t3, null, now, null).WithRenewals(now);
            Check(!waitingFive.Stale && waitingFive.Find(WindowKind.Weekly) is { Waiting: false } && waitingFive.Find(WindowKind.FiveHour) is { UsedPercent: 12, ResetsAt: null, Waiting: true } && waitingFive.Find(WindowKind.Weekly)?.ResetsAt == confirmed,
                "janela de 5 h vencida aguarda nova leitura em vez de sumir do cartão");
            // a 5-hour window at 100% that already renewed is not "used up" anywhere; the weekly one is what shows.
            var real = DateTimeOffset.Now;
            AgentStatus Renewed(double week, string? group = null) => new(group is null ? "claude" : "antigravity", "x", ActivityState.Idle, false, "", "",
                new ProviderSnapshot("x", [new LimitWindow("5 horas", 100, real.AddMinutes(-5), WindowKind.FiveHour) { Group = group }, new LimitWindow("Semanal", week, real.AddDays(3), WindowKind.Weekly) { Group = group }], real.AddMinutes(-10)).WithRenewals(real));
            Check(Exhaustion.Of(Renewed(30), real) is null && MonitorContext.Tightest(Renewed(30)) == 70 && DockForm.Tightest(Renewed(30), real) is { Kind: WindowKind.Weekly } &&
                  ModelChoice.Current(Renewed(30, "Gemini")) is { Kind: WindowKind.Weekly } && Exhaustion.Of(Renewed(100), real) is { Kind: WindowKind.Weekly },
                "5 h em 100% já renovada não vale como esgotada no personagem, na bandeja nem no Dock");
            ProviderSnapshot Samples(DateTimeOffset at) => new("Claude Code", [new LimitWindow("5 horas", 3, at.AddHours(4), WindowKind.FiveHour, true), new LimitWindow("Semanal", 70, null, WindowKind.Weekly, true)], at);
            Check(ClaudeQuota.MergeSources(t3, Samples(now.AddMinutes(-20)), now, null) is var replaced && replaced.Find(WindowKind.FiveHour)?.UsedPercent == 3 &&
                  replaced.Find(WindowKind.Weekly)?.UsedPercent == 77 && !replaced.WithRenewals(now).Stale &&
                  ClaudeQuota.MergeSources(t3, Samples(now.AddHours(-3)), now, null).Find(WindowKind.FiveHour)?.UsedPercent == 12,
                "janela vencida é trocada pela do histórico só com amostra posterior à renovação");
            // the newest sample has no 5-hour value; the one that has it is from before the renewal.
            var trailing = Samples(now.AddMinutes(-5)) with { Windows = [new LimitWindow("5 horas", 90, null, WindowKind.FiveHour, true) { SampledAt = now.AddHours(-3) },
                new LimitWindow("Semanal", 79, null, WindowKind.Weekly, true) { SampledAt = now.AddMinutes(-20) }] };
            var byWindow = ClaudeQuota.MergeSources(t3, trailing, now, null).WithRenewals(now);
            Check(byWindow.Find(WindowKind.FiveHour) is { UsedPercent: 12, Waiting: true } && !byWindow.Stale, "renovação comparada com a amostra daquela janela, não com a do conjunto");
            var earlier = t3! with { UpdatedAt = now.AddHours(-3), Windows = [new LimitWindow("5 horas", 12, now.AddHours(3), WindowKind.FiveHour), new LimitWindow("Semanal", 77, confirmed, WindowKind.Weekly)] };
            var ofCycle = ClaudeQuota.MergeSources(earlier, trailing, now, null);
            Check(ofCycle.Find(WindowKind.FiveHour) is { UsedPercent: 12 } kept && kept.ResetsAt == now.AddHours(3) && ofCycle.Find(WindowKind.Weekly) is { UsedPercent: 79 } week79 && week79.ResetsAt == confirmed,
                "amostra do ciclo anterior não recebe o horário do ciclo atual; a da semana continua atualizando");
            var recurringWeek = ClaudeQuota.MergeSources(Snapshot(80, now.AddMinutes(-5), now.AddMinutes(-10), false), null, now, confirmed, true).WithRenewals(now);
            Check(recurringWeek.Stale && recurringWeek.Find(WindowKind.Weekly)?.ResetsAt is null, "horário exato vencido não ganha outra renovação pela recorrência informada");
            Check(T3Usage.ReadClaude(confirmed.AddMinutes(1), t3Path) is null, "T3 Code: com todas as janelas vencidas a fonte sai, como antes");
            var chosen = T3Usage.Newest(Snapshot(60, confirmed, now.AddDays(-14), false), t3, now);
            var merged = ClaudeQuota.MergeSources(chosen, Snapshot(70, null, now.AddHours(-3), true), now, null);
            Check(merged.Find(WindowKind.Weekly) is { UsedPercent: 77 } && merged.Source?.StartsWith("T3 Code") == true,
                "T3 Code recente vence statusLine antigo e histórico parado");
            var partial = new ProviderSnapshot("Claude Code", [new LimitWindow("5 horas", 9, now.AddHours(2), WindowKind.FiveHour)], now.AddMinutes(-10));
            Check(T3Usage.Newest(partial, t3, now)!.Find(WindowKind.FiveHour)?.UsedPercent == 9 && T3Usage.Newest(partial, t3, now)!.Windows.Count(x => x.Model is null) == 2 &&
                  T3Usage.Newest(partial with { UpdatedAt = now.AddHours(-3) }, t3, now)!.Find(WindowKind.FiveHour)?.UsedPercent == 12,
                "T3 Code: janela que só a outra fonte tem válida fica, se for da mesma hora");
            Check(T3Usage.ReadClaude(now.AddHours(-1), t3Path) is null, "T3 Code: leitura com data no futuro é ignorada");
            var closed = ClaudeQuota.MergeSources(T3Usage.ReadClaude(now.AddHours(2), t3Path),
                Snapshot(80, null, now.AddHours(2), true), now.AddHours(2), null);
            Check(closed.Find(WindowKind.Weekly) is { UsedPercent: 80, ResetsAt: not null, ResetEstimated: false },
                "T3 Code fechado: percentual novo do app Claude, mantendo o horário exato do T3");
            File.WriteAllText(t3Path, "{\"usageLimits\":{\"windows\":\"x\"}}");
            Check(T3Usage.ReadClaude(now, t3Path) is null, "T3 Code: formato desconhecido é ignorado");
        }
        finally
        {
            if (File.Exists(t3Path)) File.Delete(t3Path);
            T3Usage.Invalidate();
        }

        // T3's database is opened again only when it was written to, or every 15 seconds.
        var waitsFolder = Directory.CreateTempSubdirectory("qd-t3watch-").FullName;
        try
        {
            var db = Path.Combine(waitsFolder, "state.sqlite");
            var noon = DateTimeOffset.Parse("2025-11-28T16:00:00Z");
            const string tables = "create table orchestration_v2_projection_runtime_requests(id,node_id,kind,status,created_at,resolved_at);create table orchestration_v2_projection_nodes(node_id,provider_thread_id);create table orchestration_v2_projection_provider_threads(provider_thread_id,driver,payload_json);"
                + "insert into orchestration_v2_projection_nodes values('n1','p1');insert into orchestration_v2_projection_provider_threads values('p1','codex','{\"nativeThreadRef\":{\"nativeId\":\"s-1\"}}');";
            string Pending(string id, string created) => $"insert into orchestration_v2_projection_runtime_requests values('{id}','n1','command','pending','{created}',null);";
            var watch = new T3Waits.Watch(db);
            Check(watch.Read(noon, 0) is null && watch.Queries == 0, "esperas do T3: sem banco, nada é aberto");
            var made = T3Waits.Create(db, tables + Pending("r1", "2025-11-28T15:59:58.500Z"));
            var young = watch.Read(noon, 1_000);                    // 1.5 s old: not a wait yet
            var waited = watch.Read(noon.AddSeconds(2), 3_000);     // the same rows, judged two seconds later
            Check(made && young is { Count: 0 } && waited is [{ Provider: "codex", Session: "s-1", Kind: "command" }] && watch.Queries == 1,
                "esperas do T3: banco parado é aberto uma vez; a idade de cada pedido é julgada a cada olhada");
            var first = watch.Due(waited!, 3_000);
            watch.Written(waited!, 3_000);
            Check(first && !watch.Due(watch.Read(noon.AddSeconds(4), 5_000)!, 5_000) && watch.Due(waited!, 13_000),
                "esperas do T3: com as mesmas esperas o arquivo só é renovado de 10 em 10 segundos");
            var grew = T3Waits.Create(db, Pending("r2", "2025-11-28T15:59:00.000Z"));
            var both = watch.Read(noon.AddSeconds(4), 6_000);
            Check(grew && both is { Count: 2 } && watch.Queries == 2 && watch.Due(both, 6_000), "esperas do T3: banco gravado é aberto de novo e o arquivo sai na hora");
            Check(watch.Read(noon.AddSeconds(5), 21_000) is { Count: 2 } && watch.Queries == 3, "esperas do T3: a cada 15 segundos consulta de qualquer jeito");
        }
        finally
        {
            try { Directory.Delete(waitsFolder, true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }

        return string.Join(Environment.NewLine, checks);
    }
}
