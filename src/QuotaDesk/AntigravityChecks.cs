using System.Text.Json;

namespace AIUsageMonitor;

internal static class AntigravityChecks
{
    public static string Run()
    {
        var checks = new List<string>();
        void Check(bool passed, string label) { if (!passed) throw new InvalidOperationException(label); checks.Add("OK: " + label); }
        using var data = JsonDocument.Parse("""
            {"userStatus":{"cascadeModelConfigData":{"clientModelConfigs":[
              {"label":"Gemini teste","quotaInfo":{"remainingFraction":0.75,"resetTime":"2000-01-01T00:00:00Z"}},
              {"label":"Nulo","quotaInfo":{"remainingFraction":null}},
              {"label":"Inválido","quotaInfo":{"remainingFraction":1.1}},null]}}}
            """);
        var windows = AntigravityAgent.ParseQuota(data.RootElement);
        Check(windows.Count == 1 && windows[0].UsedPercent == 25 && windows[0].RemainingPercent == 75, "fração restante convertida em uso; amostras inválidas descartadas");
        Check(windows[0].ResetsAt == DateTimeOffset.Parse("2000-01-01T00:00:00Z"), "renovação UTC preservada");
        using var missing = JsonDocument.Parse("{\"userStatus\":null}");
        Check(AntigravityAgent.ParseQuota(missing.RootElement).Count == 0, "ausência de cota não vira zero artificial");
        ActivityState State(string json) { using var document = JsonDocument.Parse(json); return AntigravityAgent.ParseActivity(document.RootElement); }
        Check(State("{}") == ActivityState.Idle, "snapshot vazio do Hub fica ocioso");
        Check(State("{\"updates\":{\"a\":{\"status\":\"CASCADE_RUN_STATUS_RUNNING\"}}}") == ActivityState.Working, "execução explícita ativa o personagem");
        Check(State("{\"updates\":{\"a\":{\"status\":2,\"waitingSteps\":[{}]}}}") == ActivityState.Waiting, "pedido de interação permanece aguardando");
        Check(State("{\"updates\":{\"a\":{\"status\":1}}}") == ActivityState.Idle, "estado numérico ocioso do Hub");
        Check(State("{\"updates\":{\"a\":{\"status\":\"NOVO_ESTADO\"}}}") == ActivityState.Unknown, "estado desconhecido não simula trabalho");
        var old = new ProviderSnapshot("Antigravity", windows, DateTimeOffset.Parse("1999-12-31T00:00:00Z"));
        var expired = old.WithRenewals(DateTimeOffset.Parse("2000-01-02T00:00:00Z"));
        Check(expired.Stale && expired.Windows[0].UsedPercent == 25, "renovação expirada conserva a última porcentagem até confirmação");

        using var summary = JsonDocument.Parse("""
            {"response":{"groups":[
              {"displayName":"Gemini Models","buckets":[
                {"window":"weekly","remainingFraction":0.75,"resetTime":"2000-01-08T00:00:00Z"},
                {"window":"5h","remainingFraction":1,"resetTime":"2000-01-01T05:00:00Z"}]},
              {"displayName":"Claude and GPT models","buckets":[
                {"window":"weekly","remainingFraction":0.5},{"window":"5h","remainingAmount":"12"}]},
              {"displayName":"Gemini 4 Argon","buckets":[{"window":"weekly","remainingFraction":0.8}]},
              {"displayName":"Quebrado","buckets":[{"window":"5h","remainingFraction":2}]}]}}
            """);
        var grouped = AntigravityAgent.ParseQuotaSummary(summary.RootElement);
        Check(grouped.Count == 4 && grouped.Select(w => w.Group).Distinct().SequenceEqual(["Gemini", "Claude e GPT", "Gemini 4 Argon"]),
            "grupos lidos e nomeados; fração inválida e quantidade sem fração descartadas");
        var gemini = grouped.Where(w => w.Group == "Gemini").ToList();
        Check(gemini.Any(w => w.Kind == WindowKind.FiveHour && w.UsedRounded == 0) && gemini.Any(w => w.Kind == WindowKind.Weekly && w.UsedRounded == 25),
            "grupo traz janela de 5 horas e semanal separadas");
        Check(AntigravityAgent.ModelFamily("Orchestrator (Neon)") == "Gemini" && AntigravityAgent.ModelFamily("Gemini 4 Hydrogen (High)") == "Gemini" &&
            AntigravityAgent.ModelFamily("GPT-OSS 120B (Medium)") == "Claude e GPT", "modelos (Neon, Carbon, Hydrogen, Orchestrator) caem no grupo certo");

        // Antigravity 2.34: the token comes from daemon\hub_<port>.json, only for a live language_server.
        var daemon = Path.Combine(Path.GetTempPath(), "quotadesk-daemon-" + Environment.ProcessId);
        Directory.CreateDirectory(daemon);
        File.WriteAllText(Path.Combine(daemon, "hub_1.json"), $$"""{"pid":{{Environment.ProcessId}},"httpPort":58821,"csrfToken":"abc"}""");
        File.WriteAllText(Path.Combine(daemon, "hub_2.json"), "{quebrado");
        Check(AntigravityAgent.FromDaemonFiles(daemon) is null, "arquivo do hub com PID de outro programa ou quebrado é ignorado");
        Check(AntigravityAgent.FromDaemonFiles(Path.Combine(daemon, "nao-existe")) is null, "sem pasta do hub não quebra");
        try { Directory.Delete(daemon, true); } catch (IOException) { }

        // Codex: the rate limits it writes into its own session log.
        var codexLog = """
            {"timestamp":"2026-11-24T17:30:00.000Z","type":"event_msg","payload":{"type":"token_count","info":null,"rate_limits":{"limit_id":"codex","limit_name":null,"primary":{"used_percent":23.0,"window_minutes":10080,"resets_at":4102444800},"secondary":null,"credits":{"has_credits":false,"unlimited":false,"balance":"0"}}}}
            {"timestamp":"2026-11-24T17:31:00.000Z","type":"event_msg","payload":{"type":"task_complete"}}
            """;
        var fromLog = CodexAgent.LogLimits(codexLog);
        Check(fromLog is { Windows: [{ Kind: WindowKind.Weekly, UsedRounded: 23 }] } found && found.At == DateTimeOffset.Parse("2026-11-24T17:30:00Z"),
            "Codex: cota semanal lida do log da sessão, com a hora da linha");
        Check(CodexAgent.LogLimits("""{"timestamp":"2026-11-24T17:30:00Z","rate_limits":{"limit_id":"gpt-5-codex","primary":{"used_percent":5,"window_minutes":300}}}""") is { Windows.Count: 0 },
            "Codex: limite de outro modelo no log não substitui o geral");
        Check(CodexAgent.LogLimits("sem limites aqui") is null, "Codex: log sem rate_limits não muda nada");
        ModelChoice.Selected = "Claude e GPT";
        var narrowed = ModelChoice.Narrow(grouped);
        Check(narrowed.Count == 1 && narrowed[0].Kind == WindowKind.Weekly && narrowed[0].UsedRounded == 50 && ModelChoice.Options.Count == 3,
            "card mostra só o grupo escolhido");
        ModelChoice.Selected = "Grupo que sumiu";
        Check(ModelChoice.Narrow(grouped).All(w => w.Group == "Gemini"), "grupo salvo que não existe mais volta ao primeiro");
        ModelChoice.Selected = null;
        var self = System.Diagnostics.Process.GetCurrentProcess().ProcessName;
        Check(!AntigravityAgent.ProcessAlive(0, "language_server"), "PID 0 (nada descoberto) não consulta o processo Idle");
        Check(!AntigravityAgent.ProcessAlive(4, "language_server"), "processo protegido com outro nome não lança acesso negado");
        Check(AntigravityAgent.ProcessAlive(Environment.ProcessId, self) && !AntigravityAgent.ProcessAlive(Environment.ProcessId, "language_server"),
            "PID vivo só conta com o nome esperado (PID reaproveitado)");
        // Sample answer with the weekly quota at zero (5-hour bucket "disabled" and full).
        using var spent = JsonDocument.Parse("""
            {"response":{"groups":[
              {"displayName":"Gemini Models","buckets":[{"window":"weekly","remainingFraction":0},{"window":"5h","remainingFraction":1,"disabled":true}]},
              {"displayName":"Claude and GPT models","buckets":[{"window":"5h","remainingFraction":1,"disabled":true}]}]}}
            """);
        var suspended = new List<WindowKind>();
        var left = AntigravityAgent.ParseQuotaSummary(spent.RootElement, suspended);
        Check(left.Count == 2 && left[0] is { Group: "Gemini", Kind: WindowKind.Weekly, RemainingPercent: 0 } && suspended is [WindowKind.FiveHour],
            "janela desativada some quando há outra do mesmo grupo e fica lembrada como suspensa");
        Check(left[1] is { Group: "Claude e GPT", RemainingPercent: 0, Unavailable: true, ResetsAt: null }, "janela desativada sozinha não aparece como 100% restante");
        AgentStatus Off() => new("antigravity", "Antigravity", ActivityState.Idle, false, "", "", new ProviderSnapshot("Antigravity", ModelChoice.Narrow(left), DateTimeOffset.Now)) { AllWindows = left };
        ModelChoice.Selected = "Claude e GPT";
        var offAgent = Off();
        Check(ModelChoice.Options.Count == 2 && ModelChoice.Off(offAgent) && ModelChoice.Current() == "Claude e GPT" && ModelChoice.Current(offAgent) is null && offAgent.Quota.Windows.Count == 0,
            "grupo todo desativado continua na lista, indisponível, sem percentual");
        Check(Exhaustion.Of(offAgent, DateTimeOffset.Now) is null && QuotaBoard.Tightest(offAgent) is null
            && new RenewalWatcher().Check([offAgent], DateTimeOffset.Now).Count == 0, "grupo desativado não conta como esgotado nem avisa renovação");
        Check(UsageHistory.PointsOf([offAgent], DateTimeOffset.Now).All(p => p.Group?.StartsWith("Gemini", StringComparison.Ordinal) == true), "grupo desativado não grava uso no histórico");
        var offPlan = PlanWatcher.ShapeOf(offAgent.Quota with { Windows = left });
        Check(offPlan == PlanWatcher.ShapeOf(offAgent.Quota with { Windows = left.Select(w => w with { Unavailable = false }).ToArray() }) && offPlan.Contains("Claude e GPT"), "grupo desativado continua no plano");
        ModelChoice.Selected = "Gemini";
        Check(!ModelChoice.Off(Off()) && ModelChoice.Current(Off()) is { Group: "Gemini", UsedRounded: 100 }, "grupo esgotado de verdade continua esgotado");
        ModelChoice.Selected = null;
        Check(AntigravityAgent.MayForce(true, null, 5) && !AntigravityAgent.MayForce(true, 1_000, 60_999) && AntigravityAgent.MayForce(true, 1_000, 61_000) && !AntigravityAgent.MayForce(false, null, 5),
            "leitura sem o cache do servidor: só a pedido e no máximo uma por minuto");
        // Codex: plan and age of the log reading.
        var at = DateTimeOffset.Parse("2026-11-30T12:00:00Z");
        Check(CodexAgent.LogLimits("""{"timestamp":"2026-11-30T12:00:00Z","rate_limits":{"limit_id":"codex","plan_type":"prolite","primary":{"used_percent":5,"window_minutes":10080}}}""") is { Plan: "prolite" },
            "Codex: plano lido do log");
        ProviderSnapshot Log(ProviderSnapshot card, DateTimeOffset read, string? plan = null) => CodexAgent.FromLog(card, ([new LimitWindow("Semanal", 9, null, WindowKind.Weekly)], read, plan), at);
        var empty = ProviderSnapshot.Unavailable("Codex", "Consultando...");
        var card = new ProviderSnapshot("Codex", [new LimitWindow("Semanal", 40, null, WindowKind.Weekly)], at.AddHours(-1), Stale: true) { Plan = "prolite" };
        Check(ReferenceEquals(Log(card, at.AddDays(-1)), card), "Codex: log mais velho que a leitura não entra, mesmo com ela desatualizada");
        Check(Log(card, at.AddMinutes(-1)) is { Stale: false, Plan: "prolite" } && Log(empty, at.AddHours(-5), "prolite") is { Stale: true, Plan: "prolite" },
            "Codex: log novo entra como atual; log antigo na abertura entra marcado como desatualizado");
        using var none = JsonDocument.Parse("{\"response\":{}}");
        Check(AntigravityAgent.ParseQuotaSummary(none.RootElement).Count == 0, "versão sem grupos cai na leitura por modelo");

        // Manual group override survives suggestion, Costs/History follow ModelChoice immediately, legacy points stay separate.
        var now = DateTimeOffset.UtcNow;
        var w5h = new LimitWindow("5 horas", 60, now.AddHours(2), WindowKind.FiveHour) { Group = "Gemini" };
        var w7d = new LimitWindow("Semanal", 40, now.AddDays(4), WindowKind.Weekly) { Group = "Claude e GPT" };
        var ag = new AgentStatus("antigravity", "Antigravity", ActivityState.Idle, false, "", "",
            new ProviderSnapshot("Antigravity", [w5h, w7d], now)) { AllWindows = [w5h, w7d] };
        var pts = new[]
        {
            new UsageHistory.Point(now.AddHours(-12), "antigravity:model", 80, ResetsAt: now.AddHours(-8), Group: UsageHistory.SeriesOf(w5h)),
            new UsageHistory.Point(now.AddHours(-7), "antigravity:model", 10, ResetsAt: now.AddHours(-3), Group: UsageHistory.SeriesOf(w5h)),
            new UsageHistory.Point(now.AddDays(-8), "antigravity:model", 50, ResetsAt: now.AddDays(-6), Group: UsageHistory.SeriesOf(w7d)),
            new UsageHistory.Point(now.AddDays(-5), "antigravity:model", 5, ResetsAt: now.AddDays(1), Group: UsageHistory.SeriesOf(w7d)),
            new UsageHistory.Point(now.AddDays(-15), "antigravity:model", 90, ResetsAt: now.AddDays(-10), Group: null),
            new UsageHistory.Point(now.AddDays(-9), "antigravity:model", 20, ResetsAt: now.AddDays(-3), Group: null)
        };
        ModelChoice.Selected = "Gemini";
        var prices = new Dictionary<string, double> { ["antigravity"] = 100 };
        var geminiLine = Costs.Lines([ag], pts, prices, now).First(l => l.Id == "antigravity");
        ModelChoice.Selected = "Claude e GPT";
        var claudeLine = Costs.Lines([ag], pts, prices, now).First(l => l.Id == "antigravity");
        var legacySeries = UsageHistory.AntigravitySeries([], pts.TakeLast(1));
        ModelChoice.Selected = null;
        Check(geminiLine.Unused is { } gu && Math.Abs(gu - 0.2) < 0.001 && geminiLine.Note.Contains("janela de 5 h"),
            "Grupo 5h em Custos usa série selecionada e legenda da janela real");
        Check(claudeLine.Unused is { } cu && Math.Abs(cu - 0.5) < 0.001 && claudeLine.Note.Contains("semana"),
            "Trocar grupo atualiza Custos imediatamente sem nova gravação");
        Check(legacySeries == UsageHistory.LegacyGroup && UsageHistory.FilterAntigravitySeries(pts, legacySeries).Count == 2,
            "Pontos legados sem grupo ficam isolados como série própria");

        // the panel is told only when what the Antigravity card shows changed.
        var shown = new ProviderSnapshot("Antigravity", grouped, DateTimeOffset.Parse("2000-01-01T00:00:00Z"), Source: "Antigravity · servidor local");
        (ActivityState, string, ProviderSnapshot)? told = (ActivityState.Idle, "parado", shown);
        var closed = shown with { Stale = true, Error = "Antigravity fechado. Abra o aplicativo para atualizar a cota." };
        Check(AntigravityAgent.Differs(null, ActivityState.Idle, "parado", shown) && !AntigravityAgent.Differs(told, ActivityState.Idle, "parado", shown with { Stale = false }) &&
            !AntigravityAgent.Differs((ActivityState.Unknown, "fechado", closed), ActivityState.Unknown, "fechado", shown with { Stale = true, Error = closed.Error }),
            "Antigravity: olhada que achou tudo igual (ou o app ainda fechado) não avisa o painel");
        Check(AntigravityAgent.Differs(told, ActivityState.Working, "parado", shown) && AntigravityAgent.Differs(told, ActivityState.Idle, "outro", shown) &&
            AntigravityAgent.Differs(told, ActivityState.Idle, "parado", closed) &&
            AntigravityAgent.Differs(told, ActivityState.Idle, "parado", shown with { UpdatedAt = shown.UpdatedAt!.Value.AddSeconds(12) }) &&
            AntigravityAgent.Differs(told, ActivityState.Idle, "parado", shown with { Windows = grouped.ToList() }),
            "Antigravity: estado, detalhe, erro, hora ou leitura nova avisam o painel");

        // the Codex log is searched as bytes; the app server is not started when the log already says it.
        var asBytes = CodexAgent.LogLimits(System.Text.Encoding.UTF8.GetBytes("caf\u00e9 \u201cx\u201d \u00e7\n" + codexLog).AsMemory());
        Check(asBytes is { Windows: [{ Kind: WindowKind.Weekly, UsedRounded: 23 }] } inBytes && inBytes.At == fromLog!.Value.At && CodexAgent.LogLimits(ReadOnlyMemory<byte>.Empty) is null,
            "Codex: fim do log lido direto em bytes dá o mesmo resultado, com acentos antes");
        var renews = at.AddDays(3);
        var answered = new ProviderSnapshot("Codex", [new LimitWindow("Semanal", 9, renews, WindowKind.Weekly)], at.AddMinutes(-2), Source: "codex app-server · account/rateLimits/read") { Plan = "prolite" };
        ProviderSnapshot Logged(double used, DateTimeOffset read, string plan = "prolite") => CodexAgent.FromLog(answered, ([new LimitWindow("Semanal", used, renews, WindowKind.Weekly)], read, plan), at);
        var recent = at.AddSeconds(-20);
        Check(CodexAgent.LogCovers(Logged(10, recent), answered, at) && CodexAgent.LogCovers(Logged(9, recent), answered, at),
            "Codex: log de menos de um minuto, mesmo plano e uso que só subiu dispensa abrir o app-server");
        Check(!CodexAgent.LogCovers(Logged(10, at.AddSeconds(-90)), answered, at) && !CodexAgent.LogCovers(Logged(2, recent), answered, at) &&
            !CodexAgent.LogCovers(Logged(10, recent), answered with { UpdatedAt = at.AddMinutes(-6) }, at) && !CodexAgent.LogCovers(Logged(10, recent), null, at) &&
            !CodexAgent.LogCovers(answered, answered, at) && !CodexAgent.LogCovers(Logged(10, recent, "plus"), answered, at) &&
            !CodexAgent.LogCovers(Logged(10, recent), answered with { Windows = [.. answered.Windows, new LimitWindow("GPT-5.3-Codex-Spark · 5 horas", 1, null)] }, at) &&
            !CodexAgent.LogCovers(Logged(10, recent), answered, renews.AddSeconds(1)),
            "Codex: log velho, uso que caiu, plano diferente, limite por modelo ou resposta de mais de 5 min continuam consultando o app-server");

        // the history adds lines to the end of the month's file instead of writing it whole again.
        var historyDir = Path.Combine(Path.GetTempPath(), "quotadesk-history-append-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var kept = new UsageHistory(historyDir);
            var h0 = new DateTimeOffset(2026, 11, 10, 12, 0, 0, TimeSpan.FromHours(-3));
            UsageHistory.Point Hp(int minutes, double used, string key = "codex:weekly") => new(h0.AddMinutes(minutes), key, used, ResetsAt: h0.AddDays(3));
            var wrote = kept.Record([Hp(0, 10), Hp(0, 5, "claude:weekly")]) + kept.Record([Hp(10, 20)]) + kept.Record([Hp(20, 30)]);
            var monthFile = Path.Combine(historyDir, "usage-2026-11.jsonl");
            var lines = File.ReadAllText(monthFile);
            Check(wrote == 4 && kept.MonthReads == 1 && lines.EndsWith(Environment.NewLine, StringComparison.Ordinal) &&
                lines.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries) is { Length: 4 } each && each.All(l => l.StartsWith("{\"t\":", StringComparison.Ordinal)),
                "histórico: cada amostra vai para o fim do arquivo do mês, lido uma vez só");
            File.AppendAllText(monthFile, "{\"t\":\"2026-11-10T1");   // a line cut by a power loss
            var reopened = new UsageHistory(historyDir);
            var added = reopened.Record([Hp(20, 30), Hp(30, 40)]);
            Check(added == 1 && reopened.Load(h0.AddMinutes(-1), h0.AddHours(1)).Count == 5 &&
                File.ReadAllText(monthFile).Contains("{\"t\":\"2026-11-10T1" + Environment.NewLine + "{", StringComparison.Ordinal),
                "histórico: ponto já gravado não entra de novo, e linha cortada não engole a seguinte");
        }
        finally
        {
            try { Directory.Delete(historyDir, true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return string.Join(Environment.NewLine, checks);
    }
}
