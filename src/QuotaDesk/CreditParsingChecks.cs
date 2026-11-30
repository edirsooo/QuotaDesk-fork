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
            Require(facts.ResetEstimated && facts.ResetsAt == facts.StartsAt!.Value + (DateTimeOffset.Parse("2025-01-01T00:00:00Z") - DateTimeOffset.Parse("2024-12-02T00:00:00Z")));
            Require(!facts.HasExtraCredits && facts.CycleSource == "histórico de transações");
        });
        Check("Higgsfield: recarga avulsa vira crédito extra; sem renovação no histórico, nada é inventado", () =>
        {
            var at = DateTimeOffset.Parse("2025-10-02T00:00:00Z");
            var withTopUp = CreditHistory.Apply(new CreditBalanceFacts(900), [new("Subscription Credits", 1200, "grant", at), new("Credit Top-up", 500, "grant", at.AddDays(2))])!;
            Require(withTopUp.HasExtraCredits && withTopUp.ResetsAt is null && !withTopUp.ResetEstimated);
            Require(CreditHistory.Apply(new CreditBalanceFacts(900), [new("Kling", -10, "spend", at)]) is null);
        });
        Check("Higgsfield: histórico que falhou mantém o ciclo em andamento, só no mesmo plano e até a renovação", () =>
        {
            var start = DateTimeOffset.Parse("2025-11-21T00:00:00Z");
            var last = new CreditBalanceFacts(900, 1200, 300, "ultra", true, start, start.AddDays(30)) { ResetEstimated = true, CycleSource = "histórico de transações" };
            var kept = CreditHistory.Keep(new CreditBalanceFacts(850, Plan: "ultra"), last, start.AddDays(10));
            Require(kept == last with { Available = 850, Unconfirmed = true });
            Require(CreditHistory.Keep(new CreditBalanceFacts(840, Plan: "ultra"), kept, start.AddDays(10)).Unconfirmed);
            Require(CreditHistory.Apply(new CreditBalanceFacts(850, Plan: "ultra"), [new("Ultra Subscription Credits", 1200, "grant", start)]) is { Unconfirmed: false });
            var alone = new CreditBalanceFacts(850, Plan: "ultra");
            Require(CreditHistory.Keep(alone, last, start.AddDays(30)) == alone && CreditHistory.Keep(alone, last with { Plan = "pro" }, start.AddDays(10)) == alone &&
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
}
