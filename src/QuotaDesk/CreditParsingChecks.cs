using System.Text.Json;

namespace AIUsageMonitor;

internal static class CreditParsingChecks
{
    public static string Run()
    {
        var lines = new List<string>();
        void Check(string label, Action test)
        {
            try { test(); lines.Add("PASS: " + label); }
            catch (Exception error) { lines.Add("FAIL: " + label + " (" + error.GetType().Name + ")"); }
        }
        void Require(bool condition) { if (!condition) throw new InvalidOperationException(); }
        CreditBalanceFacts Parse(string provider, string json)
        {
            using var document = JsonDocument.Parse(json);
            return CreditBalanceParsing.Parse(provider, document.RootElement);
        }
        void Reject(string provider, string json)
        {
            try { Parse(provider, json); }
            catch (InvalidDataException) { return; }
            throw new InvalidOperationException("O saldo inválido foi aceito.");
        }
        string Text(string text) => JsonSerializer.Serialize(new { content = new[] { new { type = "text", text } } });

        Check("Magnific preserva saldo, franquia, consumo e extras separados", () =>
        {
            var facts = Parse("magnific", """
                {"plan":{"tier":"premium","productName":"Premium+"},
                 "credits":{"available":12500,"totalPlan":10000,"spent":2500,"hasExtraCredits":true}}
                """);
            Require(facts == new CreditBalanceFacts(12500, 10000, 2500, "Premium+", true));
        });
        Check("saldo zero é válido sem um erro de consulta", () =>
        {
            Require(Parse("higgsfield", """{"credits":0,"subscription_plan_type":"ultimate"}""") ==
                new CreditBalanceFacts(0, Plan: "ultimate"));
            Require(Parse("magnific", """{"plan":{"tier":"free"},"credits":{"available":0}}""").Plan == "free");
        });
        Check("Higgsfield usa somente créditos pagos e ignora trial, unlim e gerações grátis", () =>
        {
            var facts = Parse("higgsfield", """
                {"credits":120,"subscription_plan_type":"pro",
                 "free_trial":{"trial_credits":500,"unlim_remaining":999,"unlim_available":true,
                 "ends_at":"2025-11-02T00:00:00Z","unlim_expires_at":"2025-11-02T00:00:00Z"},
                 "free_gens":[{"remaining":1000}]}
                """);
            Require(facts == new CreditBalanceFacts(120, Plan: "pro"));
            Reject("higgsfield", """{"free_trial":{"credits":800,"trial_credits":800},"free_gens":[{"remaining":1000}]}""");
        });
        Check("structuredContent é lido sem procurar números recursivamente", () =>
        {
            var facts = Parse("magnific", """
                {"isError":false,"structuredContent":{"plan":{"productName":"Pro"},
                "credits":{"available":77.5,"totalPlan":200,"spent":122.5,"hasExtraCredits":false}}}
                """);
            Require(facts.Available == 77.5 && facts.TotalPlan == 200 && facts.Spent == 122.5);
        });
        Check("bloco MCP JSON e bloco cercado preservam o saldo", () =>
        {
            Require(Parse("higgsfield", Text("{\"credits\":42,\"subscription_plan_type\":\"pro\"}")).Available == 42);
            Require(Parse("higgsfield", Text("```json\n{\"credits\":43}\n```")).Available == 43);
        });
        Check("TOON aninhado do Magnific preserva todos os campos documentados", () =>
        {
            var facts = Parse("magnific", Text("""
                plan:
                  tier: premium
                  productName: "Premium Plus"
                  isUnlimitedMode: false
                credits:
                  available: 7000
                  totalPlan: 10000
                  spent: 3000
                  hasExtraCredits: true
                """));
            Require(facts == new CreditBalanceFacts(7000, 10000, 3000, "Premium Plus", true));
        });
        Check("TOON do Higgsfield não usa os contadores do trial", () =>
        {
            var facts = Parse("higgsfield", Text("""
                credits: 32
                subscription_plan_type: pro
                free_trial:
                  trial_credits: 100
                  unlim_remaining: null
                  unlim_available: true
                  ends_at: 2025-11-02T00:00:00Z
                free_gens[1]{remaining}:
                  900
                """));
            Require(facts == new CreditBalanceFacts(32, Plan: "pro"));
        });
        Check("ausência, null, texto, infinito e negativos não simulam saldo zero", () =>
        {
            foreach (var json in new[] { "{}", "{\"credits\":null}", "{\"credits\":\"0\"}",
                         "{\"credits\":-1}", "{\"credits\":1e999}", "{\"credits\":{\"available\":10}}" })
                Reject("higgsfield", json);
            foreach (var json in new[] { "{\"credits\":{\"available\":null}}", "{\"credits\":{\"available\":-1}}",
                         "{\"credits\":{\"available\":1,\"totalPlan\":null}}", "{\"credits\":{\"available\":1,\"spent\":-1}}" })
                Reject("magnific", json);
            Reject("higgsfield", Text("credits: NaN"));
            Reject("higgsfield", Text("credits: Infinity"));
        });
        Check("erros do MCP e do provedor nunca viram saldo zero", () =>
        {
            Reject("higgsfield", """{"isError":true,"structuredContent":{"credits":0}}""");
            Reject("higgsfield", """{"credits":0,"error":"billing unavailable"}""");
            Reject("higgsfield", Text("{\"credits\":0,\"error\":\"billing unavailable\"}"));
            Reject("magnific", """{"credits":{"available":0},"errors":["billing unavailable"]}""");
            Reject("higgsfield", """{"structuredContent":{"credits":null},"content":[{"type":"text","text":"{\"credits\":900}"}]}""");
        });
        Check("somente o período explícito da assinatura define as datas", () =>
        {
            var facts = Parse("higgsfield", """
                {"credits":10,"subscription":{"current_period_start":"2025-10-02T12:00:00Z",
                "current_period_end":"2025-11-02T12:00:00Z"},
                "free_trial":{"ends_at":"2025-10-05T12:00:00Z"}}
                """);
            Require(facts.StartsAt == DateTimeOffset.Parse("2025-10-02T12:00:00Z") &&
                    facts.ResetsAt == DateTimeOffset.Parse("2025-11-02T12:00:00Z"));
            Require(Parse("higgsfield", """{"credits":10,"expires_at":"2025-11-02T00:00:00Z"}""").ResetsAt is null);
            Reject("higgsfield", """{"credits":10,"current_period_start":"2025-11-02T00:00:00Z","current_period_end":"2025-10-02T00:00:00Z"}""");
        });
        Check("saldos conflitantes e estruturas inesperadas são rejeitados", () =>
        {
            Reject("higgsfield", """{"content":[{"type":"text","text":"{\"credits\":1}"},{"type":"text","text":"{\"credits\":2}"}]}""");
            Reject("higgsfield", """{"structuredContent":null}""");
            Reject("magnific", Text("credits:\n  available: 1\n  available: 2"));
        });
        Check("Higgsfield: histórico define franquia, início, uso e renovação estimada", () =>
        {
            // Sample transactions, made up.
            using var page = JsonDocument.Parse("""
                {"structuredContent":{"items":[
                  {"display_name":"Video Model A","credits":-20,"action":"spend","created_at":"2025-01-20T00:00:00Z"},
                  {"display_name":"Video Model B","credits":50,"action":"refund","created_at":"2025-01-11T02:00:00Z"},
                  {"display_name":"Video Model B","credits":-50,"action":"spend","created_at":"2025-01-11T01:00:00Z"},
                  {"display_name":"Video Model C","credits":-10,"action":"spend","created_at":"2025-01-11T03:00:00Z"},
                  {"display_name":"Subscription Credits","credits":1200,"action":"grant","created_at":"2025-01-01T00:00:00Z"},
                  {"display_name":"Subscription Credits Reset","credits":-300,"action":"deduct","created_at":"2025-01-01T00:00:00Z"},
                  {"display_name":"Image Model A","credits":-5,"action":"spend","created_at":"2024-12-31T20:00:00Z"},
                  {"display_name":"Subscription Credits","credits":1200,"action":"grant","created_at":"2024-12-02T00:00:00Z"}],"next_cursor":null}}
                """);
            var (items, next) = CreditHistory.ParsePage(page.RootElement);
            Require(items.Count == 8 && next is null);
            var facts = CreditHistory.Apply(new CreditBalanceFacts(350.5, Plan: "ultimate"), items)!;
            Require(facts.TotalPlan == 1200 && facts.Spent == 30 && facts.StartsAt == DateTimeOffset.Parse("2025-01-01T00:00:00Z"));
            // one calendar month after the last refill (the gap between refills is only a cross-check).
            Require(facts.ResetEstimated && facts.ResetsAt == facts.StartsAt!.Value.AddMonths(1));
            Require(!facts.HasExtraCredits && facts.CycleSource == "histórico de transações");
        });
        Check("Higgsfield: recarga avulsa vira crédito extra; sem compra de plano no histórico, nada é inventado", () =>
        {
            var at = DateTimeOffset.Parse("2025-10-02T00:00:00Z");
            var withTopUp = CreditHistory.Apply(new CreditBalanceFacts(900), [new("Subscription Credits", 1200, "grant", at), new("Credit Top-up", 500, "grant", at.AddDays(2))])!;
            Require(withTopUp.HasExtraCredits && withTopUp.ResetsAt == at.AddMonths(1) && withTopUp.ResetEstimated);
            Require(CreditHistory.Apply(new CreditBalanceFacts(900), [new("Kling", -10, "spend", at)]) is null);
        });
        HiggsfieldCycleChecks(Check, Require, Parse);
        Check("Higgsfield: histórico que falhou mantém o ciclo, só no mesmo plano; depois da renovação ele rola um mês", () =>
        {
            var start = DateTimeOffset.Parse("2025-11-21T00:00:00Z");
            var last = new CreditBalanceFacts(900, 1200, 300, "ultra", true, start, start.AddDays(30)) { ResetEstimated = true, CycleSource = "histórico de transações" };
            var kept = CreditHistory.Keep(new CreditBalanceFacts(850, Plan: "ultra"), last, start.AddDays(10));
            Require(kept == last with { Available = 850, Unconfirmed = true });
            Require(CreditHistory.Keep(new CreditBalanceFacts(840, Plan: "ultra"), kept, start.AddDays(10)).Unconfirmed);
            Require(CreditHistory.Apply(new CreditBalanceFacts(850, Plan: "ultra"), [new("Ultra Subscription Credits", 1200, "grant", start)]) is { Unconfirmed: false });
            var alone = new CreditBalanceFacts(850, Plan: "ultra");
            // past the renewal the dates are no longer dropped: the cycle moves on a month, not confirmed.
            Require(CreditHistory.Keep(alone, last, start.AddDays(30)) is { Unconfirmed: true, AwaitingRefill: true, TotalPlan: 1200 } rolled &&
                    rolled.StartsAt == start.AddMonths(1) && rolled.ResetsAt == start.AddMonths(2));
            Require(CreditHistory.Keep(alone, last with { Plan = "pro" }, start.AddDays(10)) == alone &&
                    CreditHistory.Keep(alone, null, start) == alone && CreditHistory.Keep(alone, new CreditBalanceFacts(1), start) == alone);
        });
        Check("cartão Criativos: linhas curtas com números", () =>
        {
            var full = new CreditFigures(900, 1000, 100, false);
            Require(full.AvailableLine == "DISPONÍVEIS 900" && full.UsedLine == "USADOS 100 / 1.000");
            Require(new CreditFigures(350.5, 1200, 849.5, true).UsedLine == "USADOS ~849,50 / 1.200");
            Require(new CreditFigures(5000, null, null, true).UsedLine is null);
            Require(new CreditFigures(850, 1200, 300, false) { UsedUnconfirmed = true }.UsedLine == "USADOS ~300 / 1.200 · A CONFIRMAR");
        });
        Check("linha de leitura: igual em todos os cartões, com a idade", () =>
        {
            var now = new DateTimeOffset(2026, 11, 29, 14, 0, 0, DateTimeOffset.Now.Offset);
            ProviderSnapshot Q(DateTimeOffset? at, bool stale = false, string source = "x") => new("x", [], at, Source: source, Stale: stale);
            Require(ReadingLine.Of("codex", Q(null), now) == ("AGUARDANDO LEITURA", true));
            // an error with no reading is not "loading".
            Require(ReadingLine.Of("codex", Q(null) with { Error = "Codex CLI não encontrado" }, now) == ("LEITURA FALHOU · VEJA O ?", true));
            Require(ReadingLine.Of("codex", Q(now.AddMinutes(-2)) with { Error = "x" }, now).Text == "LEITURA 13:58");
            Require(ReadingLine.Of("codex", Q(now.AddMinutes(-2)), now) == ("LEITURA 13:58", false));
            Require(ReadingLine.Of("antigravity", Q(now.AddHours(-3), true), now) == ("LEITURA HÁ 3H 00MIN", true));
            Require(ReadingLine.Of("claude", Q(now.AddMinutes(-19)), now).Old == false && ReadingLine.Of("claude", Q(now.AddMinutes(-21)), now) == ("LEITURA HÁ 21 MIN", true));
            Require(ReadingLine.Of("creative", Q(now.AddHours(-5), source: PageCredits.Source), now) == ("LEITURA 09:00", false));
            Require(ReadingLine.Of("creative", Q(now.AddHours(-28), source: FlowCredits.Source), now) == ("LEITURA ONTEM 10:00", true));
            Require(ReadingLine.Of("creative", Q(now.AddDays(-7), true, PageCredits.Source), now) == ("LEITURA 22/11 · HÁ 7D", true));
            Require(ReadingLine.Of("codex", Q(now.AddMinutes(3)), now).Text == "LEITURA 14:03");
            Require(ReadingLine.Full(now.AddDays(-7), now).StartsWith("Leitura de 22/11 14:00") && ReadingLine.Full(now.AddMinutes(-5), now).StartsWith("Leitura de 13:55"));
            Require(new CreditFigures(1930, 2500, 570, true).CardLine == "DISPONÍVEIS 1.930 DE 2.500" && new CreditFigures(30000, 20000, 0, true).CardLine == "DISPONÍVEIS 30.000" && new CreditFigures(5, null, null, true).CardLine == "DISPONÍVEIS 5");
        });
        Check("criativos: topo da Central e cartão são escolhas separadas", () =>
        {
            var (persist, shown, central) = (CreditChoice.Persist, CreditChoice.ShownSetting, CreditChoice.CentralSetting);
            try
            {
                CreditChoice.Persist = null; CreditChoice.LoadShown(null); CreditChoice.LoadCentral(null);
                Require(CreditChoice.InCentral("suno") && !CreditChoice.InCentral("kling") && !CreditChoice.InCentral("runway") && !CreditChoice.InCentral("leonardo") && CreditChoice.CentralSetting is null);
                Require(CreditChoice.SetInCentral("kling", true) && CreditChoice.InCentral("kling") && !CreditChoice.IsShown("kling") && CreditChoice.InCentral("suno"));
                Require(CreditChoice.SetShown("kling", true) && CreditChoice.SetInCentral("kling", false) && CreditChoice.IsShown("kling") && !CreditChoice.InCentral("kling"));
                foreach (var id in CreditChoice.All) CreditChoice.SetInCentral(id, false);
                Require(CreditChoice.CentralSetting is { Count: 0 });
                CreditChoice.LoadCentral(CreditChoice.CentralSetting); Require(!CreditChoice.InCentral("suno"));
                CreditChoice.Persist = () => false;
                Require(!CreditChoice.SetInCentral("suno", true) && !CreditChoice.InCentral("suno"));
                CreditChoice.Persist = null; CreditChoice.LoadCentral(["suno", "inventado"]); Require(CreditChoice.CentralSetting is ["suno"]);
            }
            finally { CreditChoice.Persist = persist; CreditChoice.LoadShown(shown); CreditChoice.LoadCentral(central); }
        });
        return string.Join(Environment.NewLine, lines);
    }

    /// <summary>Synthetic plan switch, bonuses, cashback and monthly renewal.</summary>
    private static void HiggsfieldCycleChecks(Action<string, Action> Check, Action<bool> Require, Func<string, string, CreditBalanceFacts> Parse)
    {
        var refill = DateTimeOffset.Parse("2025-11-18T12:00:00Z");
        var now = DateTimeOffset.Parse("2025-12-10T16:00:00Z");
        List<CreditHistoryItem> History() =>
        [
            new("Video A Cashback", 5, "grant", refill.AddDays(8).AddMinutes(1)),
            new("Video A", -200, "spend", refill.AddDays(8)),
            new("Video B Cashback", 10, "grant", refill.AddDays(7)),
            new("Video B", -400.50, "spend", refill.AddDays(4)),
            new("Image C", -12, "spend", refill.AddDays(3)),
            new("Connection Bonus", 25, "grant", refill.AddHours(1)),
            new("Subscription Credits", 3000, "grant", refill),
            new("Subscription Cancelled", -10, "deduct", refill.AddHours(-1)),
            new("Subscription Credits", 1000, "grant", refill.AddDays(-5)),
        ];
        var brasilia = TimeSpan.FromHours(-3);
        Check("higgsfield plan change keeps monthly reset", () =>
        {
            var facts = CreditHistory.Apply(new CreditBalanceFacts(2427.50, Plan: "ultra"), History(), now)!;
            Require(facts.ResetsAt == DateTimeOffset.Parse("2025-12-18T12:00:00Z") && facts.StartsAt == refill && facts.TotalPlan == 3000);
            Require(facts.ResetEstimated && !facts.AwaitingRefill && facts.Spent == 612.50);
            Require(facts.ResetsAt!.Value.ToOffset(brasilia).ToString("dd/MM/yyyy HH:mm") == "18/12/2025 09:00");
            // Without a clock (older callers) the same date.
            Require(CreditHistory.Apply(new CreditBalanceFacts(2427.50, Plan: "ultra"), History())!.ResetsAt == facts.ResetsAt);
        });
        Check("intervalo entre recargas fora de 20 a 40 dias nunca deixa a renovação nula", () =>
        {
            foreach (var gap in new[] { 1, 5, 19, 41, 60, 365 })
            {
                var at = DateTimeOffset.Parse("2025-10-11T10:00:00Z");
                var f = CreditHistory.Apply(new CreditBalanceFacts(10), [new("Subscription Credits", 900, "grant", at), new("Subscription Credits", 900, "grant", at.AddDays(-gap))])!;
                Require(f.ResetsAt == at.AddMonths(1));
            }
        });
        Check("single refill without known interval", () =>
        {
            var at = DateTimeOffset.Parse("2025-11-16T09:30:00Z");
            Require(CreditHistory.Apply(new CreditBalanceFacts(10), [new("Ultra Subscription Credits", 3000, "grant", at)]) is { ResetEstimated: true } f && f.ResetsAt == at.AddMonths(1));
        });
        Check("recarga em 31/01 renova em 28/02 e o dia 31 volta em março", () =>
        {
            var at = DateTimeOffset.Parse("2026-01-31T10:00:00Z");
            Require(CreditHistory.Apply(new CreditBalanceFacts(10), [new("Subscription Credits", 3000, "grant", at)])!.ResetsAt == DateTimeOffset.Parse("2026-02-28T10:00:00Z"));
            var (start, end) = CreditHistory.Roll(at, DateTimeOffset.Parse("2026-03-16T00:00:00Z"));
            Require(start == DateTimeOffset.Parse("2026-02-28T10:00:00Z") && end == DateTimeOffset.Parse("2026-03-31T10:00:00Z"));
            Require(CreditHistory.Roll(at, at) == (at, at.AddMonths(1)) && CreditHistory.Roll(at, at.AddDays(-3)) == (at, at.AddMonths(1)));
        });
        Check("cashback e bônus não contam como recarga e ligam HasExtraCredits", () =>
        {
            Require(!CreditHistory.IsPlanRefill(new("Video A Cashback", 7.5, "grant", now)) && !CreditHistory.IsPlanRefill(new("Connection Bonus", 50, "grant", now)) &&
                    !CreditHistory.IsPlanRefill(new("Subscription Cancelled", -6, "deduct", now)));
            Require(CreditHistory.Apply(new CreditBalanceFacts(2427.50), History(), now) is { HasExtraCredits: true, TotalPlan: 3000 });
        });
        Check("histórico que não aparece depois da renovação rola o ciclo (Apply e Keep)", () =>
        {
            var after = DateTimeOffset.Parse("2025-12-31T12:00:00Z");
            var late = CreditHistory.Apply(new CreditBalanceFacts(100, Plan: "ultra"), History(), after)!;
            Require(late.AwaitingRefill && late.StartsAt == DateTimeOffset.Parse("2025-12-18T12:00:00Z") && late.ResetsAt == DateTimeOffset.Parse("2026-01-18T12:00:00Z"));
            var known = CreditHistory.Apply(new CreditBalanceFacts(2427.50, Plan: "ultra"), History(), now)!;
            var kept = CreditHistory.Keep(new CreditBalanceFacts(90, Plan: "ultra"), known, after);
            Require(kept is { Unconfirmed: true, AwaitingRefill: true, TotalPlan: 3000, Available: 90 } && kept.ResetsAt == DateTimeOffset.Parse("2026-01-18T12:00:00Z"));
            // Still inside the cycle: kept as it was, only marked as not confirmed.
            Require(CreditHistory.Keep(new CreditBalanceFacts(90, Plan: "ultra"), known, now) is { Unconfirmed: true, AwaitingRefill: false } inside && inside.ResetsAt == known.ResetsAt);
        });
        Check("subscription.current_period_end mais de 40 dias à frente não vira ResetsAt", () =>
        {
            var annual = Parse("higgsfield", """
                {"credits":2427.31,"subscription_plan_type":"ultra","subscription":{"current_period_start":"2025-11-18T12:00:00Z",
                 "current_period_end":"2026-11-18T12:00:00Z"}}
                """);
            Require(annual.ResetsAt is null && annual.StartsAt is null && annual.PlanRenewsAt == DateTimeOffset.Parse("2026-11-18T12:00:00Z"));
            var endOnly = Parse("higgsfield", """{"credits":1,"current_period_end":"2029-01-02T00:00:00Z"}""");
            Require(endOnly.ResetsAt is null && endOnly.PlanRenewsAt is not null);
            // Applied over the history, the credits' cycle comes from the refill and the plan's date stays apart.
            Require(CreditHistory.Apply(annual, History(), now) is { PlanRenewsAt: not null } f && f.ResetsAt == DateTimeOffset.Parse("2025-12-18T12:00:00Z"));
            // A monthly period is still the cycle.
            Require(Parse("higgsfield", """{"credits":1,"subscription":{"current_period_start":"2025-11-18T12:00:00Z","current_period_end":"2025-12-18T12:00:00Z"}}""").ResetsAt is not null);
        });
        Check("exemplo de página: créditos renovam em 18/12/2025 12:00 UTC, não na renovação anual do plano", () =>
        {
            var at = new DateTimeOffset(2025, 12, 10, 13, 0, 0, brasilia);
            const string plan = "Your plan renews November 18, 2026";
            const string reset = "Credits reset on December 18, 2025 at 12:00 PM UTC. Unused credits do not roll over.";
            const string left = "Monthly credits left 2 427 / 3 000";
            var page = PageCredits.Parse("higgsfield", string.Join("\n", plan, reset, left), at);
            Require(page is { Available: 2427, Total: 3000 } && page.ResetsAt == DateTimeOffset.Parse("2025-12-18T12:00:00Z"));
            Require(page!.ResetsAt!.Value.ToOffset(brasilia).ToString("dd/MM HH:mm") == "18/12 09:00");
            // The plan's own renewal alone is never the credits' one; the order of the lines does not matter.
            Require(PageCredits.Parse("higgsfield", plan + "\n" + left, at) is { Available: 2427, ResetsAt: null });
            Require(PageCredits.Parse("higgsfield", string.Join("\n", left, reset, plan), at)?.ResetsAt == DateTimeOffset.Parse("2025-12-18T12:00:00Z"));
            Require(FlowCredits.ParseReset("December 18, 2025 at 12:00 PM UTC", at) == DateTimeOffset.Parse("2025-12-18T12:00:00Z"));
        });
        // Revisão (os achados reproduzidos pelos revisores).
        Check("revisão: leitura salva no formato antigo (sem ResetsAt) mantém franquia, uso e ciclo quando o histórico falha", () =>
        {
            var saved = new CreditBalanceFacts(2427.50, 3000, 612.50, "ultra", true, refill, null) { CycleSource = "histórico de transações" };
            var kept = CreditHistory.Keep(new CreditBalanceFacts(2100, Plan: "ultra"), saved, now);
            Require(kept is { Unconfirmed: true, TotalPlan: 3000, Spent: 612.50, ResetEstimated: true } && kept.StartsAt == refill && kept.ResetsAt == refill.AddMonths(1));
            // Without a history source (a cycle never estimated) nothing is invented.
            Require(CreditHistory.Keep(new CreditBalanceFacts(2100, Plan: "ultra"), saved with { CycleSource = null }, now) is { StartsAt: null, TotalPlan: null });
        });
        Check("revisão: ciclo rolado de novo conta da recarga original (31/03, não 28/03)", () =>
        {
            var at = DateTimeOffset.Parse("2026-01-31T12:00:00Z");
            var march = CreditHistory.Apply(new CreditBalanceFacts(10, Plan: "ultra"), [new("Subscription Credits", 3000, "grant", at)], DateTimeOffset.Parse("2026-03-02T12:00:00Z"))!;
            Require(march.StartsAt == DateTimeOffset.Parse("2026-02-28T12:00:00Z") && march.ResetsAt == DateTimeOffset.Parse("2026-03-31T12:00:00Z") && march.CycleAnchor == at);
            var later = DateTimeOffset.Parse("2026-03-31T12:00:00Z");
            var (start, end, rolled) = CreditProjection.ServiceDates(march, later);
            Require(rolled && start == DateTimeOffset.Parse("2026-03-31T12:00:00Z") && end == DateTimeOffset.Parse("2026-04-30T12:00:00Z"));
            var kept = CreditHistory.Keep(new CreditBalanceFacts(5, Plan: "ultra"), march, later);
            Require(kept.StartsAt == start && kept.ResetsAt == end && kept.CycleAnchor == at);
            var json = System.Text.Json.JsonSerializer.Serialize(march);
            Require(System.Text.Json.JsonSerializer.Deserialize<CreditBalanceFacts>(json)!.CycleAnchor == at);
        });
        Check("revisão: início e renovação digitados juntos valem sobre a estimativa do serviço", () =>
        {
            var facts = CreditHistory.Apply(new CreditBalanceFacts(2427.50, Plan: "ultra"), History(), now)!;
            var typedStart = new DateTimeOffset(new DateTime(2025, 12, 5, 0, 0, 0, DateTimeKind.Local));
            var typedEnd = new DateTimeOffset(new DateTime(2026, 1, 5, 0, 0, 0, DateTimeKind.Local));
            var snap = CreditProjection.Snapshot("higgsfield", new CreditReading(facts, now), new CreditCycleSettings { StartsAt = typedStart, ResetsAt = typedEnd }, now);
            Require(snap.Note!.Contains("Início do ciclo: 05/12/2025 00:00 (configuração sua)") && snap.Note.Contains("Renovação: 05/01/2026 00:00 (configuração sua)"));
            Require(snap.Windows is [{ Label: "Mensal" }]);
            // Only the renewal typed: the service's start fills the empty start, as before.
            var onlyEnd = CreditProjection.Snapshot("higgsfield", new CreditReading(facts, now), new CreditCycleSettings { ResetsAt = typedEnd }, now);
            Require(onlyEnd.Note!.Contains("Início do ciclo: " + refill.LocalDateTime.ToString("dd/MM/yyyy HH:mm", System.Globalization.CultureInfo.InvariantCulture)));
        });
        Check("revisão: UTC sem ano, GMT com deslocamento e UTC em português", () =>
        {
            var at = new DateTimeOffset(2025, 12, 10, 13, 0, 0, brasilia);
            Require(FlowCredits.ParseReset("December 18 at 12:00 PM UTC", at) == DateTimeOffset.Parse("2025-12-18T12:00:00Z"));
            Require(FlowCredits.ParseReset("Dec 24, 2025 at 4:32 PM GMT-3", at) == DateTimeOffset.Parse("2025-12-24T19:32:00Z"));
            Require(FlowCredits.ParseReset("Dec 24, 2025 at 4:32 PM UTC+01:00", at) == DateTimeOffset.Parse("2025-12-24T15:32:00Z"));
            Require(FlowCredits.ParseReset("18 de dez. às 12:00 UTC", at) == DateTimeOffset.Parse("2025-12-18T12:00:00Z"));
            Require(FlowCredits.ParseReset("Jan 3 at 12:00 PM UTC", at) == DateTimeOffset.Parse("2026-01-03T12:00:00Z"));
            Require(PageCredits.Parse("kling", "Credits left 120 / 500\nCredits reset on Dec 18 at 12:00 PM UTC", at)?.ResetsAt == DateTimeOffset.Parse("2025-12-18T12:00:00Z"));
        });
    }
}
