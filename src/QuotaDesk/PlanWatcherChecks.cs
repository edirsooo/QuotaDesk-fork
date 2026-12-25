namespace AIUsageMonitor;

/// <summary>--selftest-plans: plan-change detection on synthetic readings (no real files are touched).</summary>
internal static class PlanWatcherChecks
{
    public static string Run()
    {
        var checks = new List<string>();
        void Check(bool passed, string label)
        {
            if (!passed) throw new InvalidOperationException(label);
            checks.Add("OK: " + label);
        }

        var t0 = DateTimeOffset.Parse("2025-11-09T22:00:00-03:00");
        LimitWindow Five(double used) => new("5 horas", used, t0.AddHours(3), WindowKind.FiveHour);
        LimitWindow Week(double used, DateTimeOffset? reset = null) => new("Semanal", used, reset ?? t0.AddDays(3), WindowKind.Weekly);
        AgentStatus Agent(string id, DateTimeOffset at, params LimitWindow[] windows) =>
            new(id, id == "claude" ? "Claude Code" : "Codex e Work", ActivityState.Idle, false, "", "", new ProviderSnapshot(id, windows, at));
        AgentStatus Creative(DateTimeOffset at, string plan, double allowance) =>
            new("creative", "Criativos", ActivityState.Idle, false, "", "", ProviderSnapshot.Unavailable("Magnific", "x"))
            {
                Services = [("magnific", new ProviderSnapshot("Magnific", [], at) { Credits = new CreditFigures(1000, allowance, 100, false), Plan = plan }, true)]
            };
        string Temp() => Path.Combine(Path.GetTempPath(), "quotadesk-plan-check-" + Guid.NewGuid().ToString("N") + ".json");
        IReadOnlyList<PlanWatcher.Change> Feed(PlanWatcher w, DateTimeOffset at, params AgentStatus[] agents) => w.Check(agents, at);
        // the file is written on another thread; each watcher is flushed before its file is read or removed.
        var made = new List<PlanWatcher>();
        PlanWatcher Watch(string file) { var watcher = new PlanWatcher(file); made.Add(watcher); return watcher; }

        var path = Temp();
        try
        {
            var w = Watch(path);
            Check(Feed(w, t0, Agent("claude", t0, Five(30), Week(80))).Count == 0, "primeira leitura só registra o formato, sem aviso");
            Check(Feed(w, t0.AddMinutes(15), Agent("claude", t0.AddMinutes(15), Week(81))).Count == 0, "uma leitura diferente sozinha não avisa");
            var gone = Feed(w, t0.AddMinutes(30), Agent("claude", t0.AddMinutes(30), Week(82)));
            Check(gone.Count == 1 && gone[0].Kind == "estrutura" && gone[0].Text.Contains("5 horas saiu"),
                "Claude Max → Ultra: o limite de 5 horas some em duas leituras seguidas e avisa uma vez");
            Check(Feed(w, t0.AddMinutes(45), Agent("claude", t0.AddMinutes(45), Week(83))).Count == 0, "formato novo estável não repete o aviso");
            Check(w.Annotate(Agent("claude", t0.AddMinutes(45), Week(83)), t0.AddHours(1)).Quota.Note?.Contains("Mudança detectada") == true,
                "o cartão mostra a mudança nos detalhes por 7 dias");

            var blip = Watch(Temp());
            Feed(blip, t0, Agent("claude", t0, Five(10), Week(50)));
            Feed(blip, t0.AddMinutes(15), Agent("claude", t0.AddMinutes(15), Week(50)));
            Check(Feed(blip, t0.AddMinutes(30), Agent("claude", t0.AddMinutes(30), Five(12), Week(51))).Count == 0,
                "leitura isolada sem 5 horas que volta ao normal não gera aviso");

            var codex = Watch(Temp());
            ProviderSnapshot Cx(DateTimeOffset at, string plan, params LimitWindow[] ws) => new("Codex", ws, at) { Plan = plan };
            AgentStatus CodexAgent(ProviderSnapshot s) => new("codex", "Codex e Work", ActivityState.Idle, false, "", "", s);
            Feed(codex, t0, CodexAgent(Cx(t0, "pro", Week(40))));
            Feed(codex, t0.AddMinutes(1), CodexAgent(Cx(t0.AddMinutes(1), "plus", Five(0), Week(40))));
            var plus = Feed(codex, t0.AddMinutes(2), CodexAgent(Cx(t0.AddMinutes(2), "plus", Five(1), Week(40))));
            Check(plus.Count == 1 && plus[0].Text.Contains("Voltou o limite de 5 horas") && plus[0].Text.Contains("pro para plus"),
                "ChatGPT Pro → Plus: volta o limite de 5 horas e o nome do plano muda");

            var credits = Watch(Temp());
            Feed(credits, t0, Creative(t0, "premium", 20000));
            Feed(credits, t0.AddMinutes(5), Creative(t0.AddMinutes(5), "premium+", 45000));
            var bigger = Feed(credits, t0.AddMinutes(10), Creative(t0.AddMinutes(10), "premium+", 45000));
            Check(bigger.Count == 1 && bigger[0].Name == "Magnific" && bigger[0].Text.Contains("20.000") && bigger[0].Text.Contains("45.000"),
                "Magnific troca de plano: nome e franquia novos aparecem no aviso");
            Feed(credits, t0.AddMinutes(15), Creative(t0.AddMinutes(15), "free", 45000));
            var free = Feed(credits, t0.AddMinutes(20), Creative(t0.AddMinutes(20), "free", 45000));
            Check(free.Count == 1 && free[0].Text.Contains("gratuito"), "plano gratuito é avisado como possível cancelamento");

            var cycle = Watch(Temp());
            Feed(cycle, t0, Agent("claude", t0, Week(100)));
            var restart = Feed(cycle, t0.AddMinutes(15), Agent("claude", t0.AddMinutes(15), Week(1, t0.AddMinutes(15).AddDays(7))));   // a new cycle has a renewal of its own
            Check(restart.Count == 1 && restart[0].Kind == "ciclo", "semanal cai de 100% para 1% três dias antes da renovação: ciclo reiniciado");
            var renew = Watch(Temp());
            var resetAt = t0.AddMinutes(10);
            Feed(renew, t0, Agent("claude", t0, Week(90, resetAt)));
            Check(Feed(renew, t0.AddMinutes(15), Agent("claude", t0.AddMinutes(15), Week(2, resetAt.AddDays(7)))).Count == 0,
                "queda no horário de renovação é renovação normal, não troca de plano");
            var resetCredit = Watch(Temp());
            Feed(resetCredit, t0, CodexAgent(new ProviderSnapshot("Codex", [Week(70)], t0) { Resets = new ResetCredits(2, []) }));
            Check(Feed(resetCredit, t0.AddMinutes(1), CodexAgent(new ProviderSnapshot("Codex", [Week(0)], t0.AddMinutes(1)) { Resets = new ResetCredits(1, []) })).Count == 0,
                "reset do Codex gasto pelo usuário não conta como troca de plano");

            // the Claude's count comes from elsewhere and later; what tells a used reset from another plan is the renewal time.
            foreach (var (to, notices, what) in new[] { (t0.AddDays(3), 0, "com a mesma renovação é reset usado, não troca de plano"), (t0.AddDays(7), 1, "com outra renovação continua sendo troca de plano") })
            {
                var used = Watch(Temp());
                Feed(used, t0, Agent("claude", t0, Week(96)));
                Check(Feed(used, t0.AddMinutes(8), Agent("claude", t0.AddMinutes(8), Week(0, to))).Count(c => c.Kind == "ciclo") == notices, "Claude: a semana que zera " + what);
            }
            var byUser = Watch(Temp());
            Feed(byUser, t0, Agent("claude", t0, Week(96) with { ResetHint = "horário informado pelo usuário" }));
            Check(Feed(byUser, t0.AddMinutes(8), Agent("claude", t0.AddMinutes(8), Week(0) with { ResetHint = "horário informado pelo usuário" })).Count == 1, "Claude: renovação digitada é a mesma antes e depois, então não prova que foi reset");

            var silent = Watch(Temp());
            Feed(silent, t0, Agent("claude", t0, Week(10)));
            var off = Agent("claude", t0, Week(10)) with { Quota = ProviderSnapshot.Unavailable("Claude Code", "sem dados") };
            Check(Feed(silent, t0.AddHours(20), off).Count == 0, "20 horas sem leitura ainda não avisa");
            var lost = Feed(silent, t0.AddHours(37), off);
            Check(lost.Count == 1 && lost[0].Kind == "sem-leitura" && Feed(silent, t0.AddHours(40), off).Count == 0,
                "36 horas sem leitura: avisa uma vez (conta desconectada ou plano cancelado?)");

            w.Flush();
            var reload = Watch(path);
            Check(Feed(reload, t0.AddHours(1), Agent("claude", t0.AddHours(1), Week(84))).Count == 0,
                "o estado fica salvo: reabrir o app não repete avisos");

            // Claude history: a sharp weekly drop far from the confirmed renewal is a plan change; at the renewal it is not.
            var anchor = DateTimeOffset.Parse("2025-10-15T09:00:00-03:00");
            ClaudeQuota.Sample S(string at, int sd) => new(DateTimeOffset.Parse(at), null, sd);
            var upgrade = ClaudeQuota.WeeklyRestart([S("2025-11-10T03:13:00-03:00", 100), S("2025-11-10T03:30:00-03:00", 1), S("2025-11-10T04:14:00-03:00", 9)], anchor, true);
            Check(upgrade == DateTimeOffset.Parse("2025-11-10T03:30:00-03:00"), "histórico do exemplo: ciclo recomeçou às 03:30, longe da quarta 09:00");
            var normal = ClaudeQuota.WeeklyRestart([S("2025-11-12T08:50:00-03:00", 93), S("2025-11-12T09:05:00-03:00", 0)], anchor, true);
            Check(normal is null, "queda na quarta às 09:00 é a renovação normal");

            // Antigravity grouped quotas: a new model family bucket added to the subscription is detected.
            var ag = Watch(Temp());
            AgentStatus Ag(DateTimeOffset at, params string[] groups)
            {
                var ws = groups.Select(g => new LimitWindow("Semanal", 10, at.AddDays(5), WindowKind.Weekly) { Group = g }).ToArray();
                return new("antigravity", "Antigravity", ActivityState.Idle, false, "", "", new ProviderSnapshot("Antigravity", ws, at)) { AllWindows = ws };
            }
            Feed(ag, t0, Ag(t0, "Gemini", "Claude e GPT"));
            Feed(ag, t0.AddMinutes(5), Ag(t0.AddMinutes(5), "Gemini", "Claude e GPT", "Gemini 4 Argon"));
            var agChange = Feed(ag, t0.AddMinutes(10), Ag(t0.AddMinutes(10), "Gemini", "Claude e GPT", "Gemini 4 Argon"));
            Check(agChange.Count == 1 && agChange[0].Text.Contains("Gemini 4 Argon"),
                "Antigravity: inclusão de novo grupo de cota na assinatura é detectada");

            // Conference of one reading checked many times does not confirm itself.
            var same = Watch(Temp());
            Feed(same, t0, Agent("claude", t0, Five(10), Week(50)));
            var odd = Agent("claude", t0.AddMinutes(1), Week(50));
            Check(Enumerable.Range(0, 5).All(i => Feed(same, t0.AddMinutes(20 + i), odd).Count == 0), "a mesma leitura verificada várias vezes não se confirma sozinha");
            var plan = Watch(Temp());
            Feed(plan, t0, CodexAgent(new ProviderSnapshot("Codex", [Week(40)], t0)));
            Check(Feed(plan, t0.AddMinutes(1), CodexAgent(Cx(t0.AddMinutes(1), "prolite", Week(40)))).Count == 0 &&
                Enumerable.Range(2, 4).All(i => Feed(plan, t0.AddMinutes(i), CodexAgent(new ProviderSnapshot("Codex", [Week(40)], t0.AddMinutes(i)))).Count == 0),
                "plano que só passou a ser informado, ou que faltou na leitura, não é troca de plano");
            Feed(plan, t0.AddMinutes(8), CodexAgent(Cx(t0.AddMinutes(8), "plus", Week(40))));
            Check(Feed(plan, t0.AddMinutes(9), CodexAgent(Cx(t0.AddMinutes(9), "plus", Week(40)))) is [{ } moved] && moved.Text.Contains("prolite para plus"),
                "troca real do plano continua avisada depois de leituras sem ele");
            AgentStatus Page(double allowance, bool manual) => new("creative", "Criativos", ActivityState.Idle, false, "", "", ProviderSnapshot.Unavailable("Magnific", "x"))
                { Services = [("suno", new ProviderSnapshot("Suno", [], t0) { Credits = new CreditFigures(100, allowance, null, true) { AllowanceManual = manual } }, true)] };
            var typed = Watch(Temp());
            Feed(typed, t0, Page(1000, true));
            Check(Feed(typed, t0.AddHours(1), Page(2500, true)).Count == 0 && Feed(typed, t0.AddHours(1).AddSeconds(14), Page(2500, true)).Count == 0 &&
                Feed(typed, t0.AddHours(1).AddSeconds(15), Page(2500, true)).Count == 1, "franquia digitada pelo usuário vale 15 s depois, na mesma leitura");
            Feed(typed, t0.AddHours(2), Page(3000, false));
            Check(Feed(typed, t0.AddHours(3), Page(3000, false)).Count == 0, "franquia informada pelo serviço espera outra leitura");
            var off5h = Watch(Temp());
            AgentStatus Grouped(DateTimeOffset at, bool suspended)
            {
                LimitWindow[] ws = suspended ? [Week(100) with { Group = "Gemini" }] : [Five(0) with { Group = "Gemini" }, Week(90) with { Group = "Gemini" }];
                return new("antigravity", "Antigravity", ActivityState.Idle, false, "", "", new ProviderSnapshot("Antigravity", ws, at) { Suspended = suspended ? [WindowKind.FiveHour] : null }) { AllWindows = ws };
            }
            Check(Enumerable.Range(0, 6).All(i => Feed(off5h, t0.AddMinutes(i), Grouped(t0.AddMinutes(i), i is 2 or 3 or 4)).Count == 0),
                "Antigravity: janela suspensa que some e volta não é troca de plano");

            // the 5-hour window waits for a reading and the valid weekly one goes on being watched.
            AgentStatus Waits(DateTimeOffset at, double week, DateTimeOffset? renews = null)
            {
                var agent = Agent("claude", at, Five(60), Week(week, renews));
                return agent with { Quota = agent.Quota.WithRenewals(t0.AddHours(4)) };
            }
            var waitingPath = Temp();
            var waiting = Watch(waitingPath);
            Feed(waiting, t0, Agent("claude", t0, Five(60), Week(80)));
            var after = t0.AddHours(4);
            var quiet = Enumerable.Range(0, 5).All(i => Feed(waiting, after.AddMinutes(i), Waits(after.AddMinutes(i), 81)).Count == 0);
            waiting.Flush();
            Check(quiet &&
                System.Text.Json.JsonSerializer.Deserialize<PlanWatcher.Store>(File.ReadAllText(waitingPath))!.Entries["claude"] is { WeeklyUsed: 81 } seen && seen.LastFresh == after.AddMinutes(4) && seen.Shape == "5h|semanal",
                "5 h vencida não esconde a semanal nem parece troca de plano");
            Check(Feed(waiting, after.AddMinutes(10), Waits(after.AddMinutes(10), 1, after.AddDays(7))) is [{ Kind: "ciclo" }], "ciclo semanal que recomeçou antes da hora é visto mesmo com a 5 h esperando");
            var parked = Watch(Temp());
            Feed(parked, t0, Agent("claude", t0, Five(60), Week(80)));
            Check(Feed(parked, t0.AddHours(37), Waits(t0, 80)) is [{ Kind: "sem-leitura" }], "leitura parada com a 5 h vencida continua avisando a falta de leitura");
            var weekOver = Watch(Temp());
            Feed(weekOver, t0, Agent("claude", t0, Five(10), Week(80, t0.AddHours(1))));
            var overAt = t0.AddHours(2);
            var held = Agent("claude", overAt, Five(10), Week(80, t0.AddHours(1)));
            held = held with { Quota = held.Quota.WithRenewals(overAt) };
            Check(!held.Quota.Stale && Feed(weekOver, overAt, held).Count == 0 && Feed(weekOver, overAt.AddMinutes(10), Agent("claude", overAt.AddMinutes(10), Five(10), Week(0, t0.AddDays(7)))).Count == 0,
                "semanal esperando leitura não é comparada, e a renovação normal não vira troca de plano");
            LimitWindow[] offWeek = [Week(100) with { Group = "Gemini", Unavailable = true, ResetsAt = null }];
            AgentStatus OffGroup(DateTimeOffset at, bool off) => new("antigravity", "Antigravity", ActivityState.Idle, false, "", "", new ProviderSnapshot("Antigravity", [], at))
                { AllWindows = off ? offWeek : [Week(2) with { Group = "Gemini" }] };
            var offGroup = Watch(Temp());
            Check(Enumerable.Range(0, 8).All(i => Feed(offGroup, t0.AddMinutes(i), OffGroup(t0.AddMinutes(i), i is 2 or 3 or 4)).Count == 0),
                "Antigravity: grupo desativado que volta com pouco uso não vira ciclo novo nem troca de plano");
            // Two groups: the weekly window followed is always the first group's.
            AgentStatus Two(DateTimeOffset at, params LimitWindow[] ws) =>
                new("antigravity", "Antigravity", ActivityState.Idle, false, "", "", new ProviderSnapshot("Antigravity", ws, at)) { AllWindows = ws };
            LimitWindow Gemini(double used, DateTimeOffset? reset = null) => Week(used, reset) with { Group = "Gemini" };
            LimitWindow Other(double used) => Week(used) with { Group = "Claude e GPT" };
            var firstWaits = Watch(Temp());
            Feed(firstWaits, t0, Two(t0, Gemini(80, t0.AddHours(1)), Other(40)));
            var over = t0.AddHours(2);
            Check(Enumerable.Range(0, 3).All(i => Feed(firstWaits, over.AddMinutes(i), Two(over.AddMinutes(i), Gemini(80) with { ResetsAt = null, Waiting = true }, Other(40))).Count == 0) &&
                Feed(firstWaits, over.AddMinutes(5), Two(over.AddMinutes(5), Gemini(0, t0.AddDays(7)), Other(40))).Count == 0,
                "dois grupos: a semanal do primeiro esperando leitura não é trocada pela do outro");
            var firstOff = Watch(Temp());
            Feed(firstOff, t0, Two(t0, Gemini(80), Other(3)));
            Check(Enumerable.Range(1, 6).All(i => Feed(firstOff, t0.AddMinutes(i), Two(t0.AddMinutes(i), Gemini(80) with { Unavailable = i < 5, ResetsAt = i < 5 ? null : t0.AddDays(3) }, Other(3))).Count == 0),
                "dois grupos: primeiro desativado, o uso do outro não parece ciclo novo");
            var firstGone = Watch(Temp());
            Feed(firstGone, t0, Two(t0, Gemini(80), Other(3)));
            Check(Feed(firstGone, t0.AddMinutes(1), Two(t0.AddMinutes(1), Other(3))).Count == 0 && Feed(firstGone, t0.AddMinutes(2), Two(t0.AddMinutes(2), Gemini(2), Other(3))).Count == 0,
                "dois grupos: leituras de grupos diferentes nunca são comparadas");
            Check(Feed(firstOff, t0.AddMinutes(10), Two(t0.AddMinutes(10), Gemini(1), Other(3))) is [{ Kind: "ciclo" }], "dois grupos: ciclo novo de verdade no primeiro continua avisado");

            // the file is written when something a notice depends on changed, not at every reading.
            var calmPath = Temp();
            var calm = Watch(calmPath);
            Feed(calm, t0, Agent("claude", t0, Five(10), Week(50)));
            calm.Flush();
            PlanWatcher.Entry Saved() => System.Text.Json.JsonSerializer.Deserialize<PlanWatcher.Store>(File.ReadAllText(calmPath))!.Entries["claude"];
            Check(calm.Writes == 1 && Saved() is { Shape: "5h|semanal", WeeklyUsed: 50 }, "plano: a primeira leitura vai para o arquivo");
            foreach (var i in Enumerable.Range(1, 30)) Feed(calm, t0.AddMinutes(i), Agent("claude", t0.AddMinutes(i), Five(10), Week(50 + i * 0.1)));
            calm.Flush();
            Check(calm.Writes == 2 && Saved().LastFresh == t0.AddMinutes(30), "plano: 30 leituras que só mexem na hora e no percentual gravam uma vez, com a última");
            foreach (var _ in Enumerable.Range(0, 20)) Feed(calm, t0.AddMinutes(31), Agent("claude", t0.AddMinutes(30), Five(10), Week(50 + 30 * 0.1)));
            calm.Flush();
            Check(calm.Writes == 2, "plano: a mesma leitura conferida de novo não grava nada");
            Feed(calm, t0.AddMinutes(40), Agent("claude", t0.AddMinutes(40), Week(54)));
            calm.Flush();
            Check(calm.Writes == 3 && Saved() is { Pending: "semanal" }, "plano: formato diferente à espera de confirmação é gravado na hora");

            // a writing that failed is not taken as done. The temporary file is held open by someone else
            // (as an antivirus or a backup would) while the first reading arrives; once it is let go, the same state,
            // with nothing new, still goes to the file.
            var heldPath = Temp();
            var heldWatch = Watch(heldPath);
            using (new FileStream(heldPath + ".tmp", FileMode.Create, FileAccess.Write, FileShare.None))
            {
                Feed(heldWatch, t0, Agent("claude", t0, Five(10), Week(50)));
                heldWatch.Flush();
                Check(heldWatch.Writes == 0 && !File.Exists(heldPath), "plano: com o arquivo preso por outro programa, nada é gravado (e nada quebra)");
            }
            heldWatch.Flush();
            Check(heldWatch.Writes == 1 && File.Exists(heldPath) &&
                System.Text.Json.JsonSerializer.Deserialize<PlanWatcher.Store>(File.ReadAllText(heldPath))!.Entries["claude"] is { Shape: "5h|semanal", WeeklyUsed: 50 },
                "plano: gravação que falhou não conta como salva; a seguinte grava o mesmo estado");
            heldWatch.Flush();
            Check(heldWatch.Writes == 1, "plano: depois de gravado de verdade, o mesmo estado não é gravado de novo");
            // And it does not wait for something new: the same reading, looked at again, asks for the writing (no Flush here).
            var againPath = Temp();
            var again = Watch(againPath);
            using (new FileStream(againPath + ".tmp", FileMode.Create, FileAccess.Write, FileShare.None))
            {
                Feed(again, t0, Agent("claude", t0, Five(10), Week(50)));
                again.Flush();
            }
            Feed(again, t0.AddSeconds(5), Agent("claude", t0, Five(10), Week(50)));
            Check(SpinWait.SpinUntil(() => again.Writes == 1, 5000) && File.Exists(againPath), "plano: a mesma leitura conferida de novo já tenta outra vez a gravação que falhou");
        }
        finally
        {
            foreach (var watcher in made) watcher.Flush();
            foreach (var f in Directory.GetFiles(Path.GetTempPath(), "quotadesk-plan-check-*")) try { File.Delete(f); } catch (IOException) { }
        }
        return string.Join(Environment.NewLine, checks);
    }
}
