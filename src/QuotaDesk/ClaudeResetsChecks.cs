using System.Text.Json;

namespace AIUsageMonitor;

/// <summary>
/// How many limit resets the Claude card says there are, on made-up readings (one used at 17:50, renewing the next day at 05:00).
/// Part of --selftest-claude; nothing of the user's is read or written.
/// </summary>
internal static class ClaudeResetsChecks
{
    public static void Run(Action<bool, string> check)
    {
        // The times are of this computer's clock, whatever its zone: the card writes local time, and so do the expected words.
        static DateTimeOffset Local(DateTime wall) => new(wall, TimeZoneInfo.Local.GetUtcOffset(wall));
        static DateTimeOffset T(string when) => Local(DateTime.Parse("2026-08-" + when + ":00", System.Globalization.CultureInfo.InvariantCulture));
        // The services answer in UTC. The samples were written for UTC-3: the same clock time, here.
        static string Z(string json) => System.Text.RegularExpressions.Regex.Replace(json, @"2026-08-\d\dT[\d:.]+Z", m =>
            Local(DateTimeOffset.Parse(m.Value, System.Globalization.CultureInfo.InvariantCulture).ToOffset(TimeSpan.FromHours(-3)).DateTime).UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", System.Globalization.CultureInfo.InvariantCulture));
        var renews = T("25T05:00");
        var folder = Path.Combine(Path.GetTempPath(), "quotadesk-claude-resets-" + Guid.NewGuid().ToString("N")[..8]);
        ClaudeResets.Reading Count(string at, int n, params string[] ends) => new(n, ends.Select(T).ToList(), T(at)) { PerReset = true };
        // One reading of the week after the other, as T3 Code gives them; the count is the last one before each.
        ClaudeResets.Use? Week(ClaudeResets.Use? use, ClaudeResets.Reading? count, params (string At, double Used)[] readings)
        {
            foreach (var (at, used) in readings) use = ClaudeResets.Next(use, used, renews, T(at), count);
            return use;
        }
        int? Shown(ClaudeResets.Reading? count, ClaudeResets.Use? use, string now) => ClaudeResets.Shown(count, use, T(now))?.Available;
        string Card(ClaudeResets.Reading? count, ClaudeResets.Use? use, string now, string usageAt) => ClaudeResets.Shown(count, use, T(now))?.CardWords(T(now), T(usageAt))[0] ?? "";

        try
        {
            // ---- the count T3 Code writes beside the usage: exact, with no page open
            Directory.CreateDirectory(folder);
            var t3 = Path.Combine(folder, "claudeAgent.json");
            var turn = 0;
            ClaudeResets.Reading? T3(string credits, string at = "2026-08-24T21:28:00.000Z")
            {
                File.WriteAllText(t3, Z("{\"usageLimits\":{\"checkedAt\":\"" + at + "\",\"windows\":[{\"id\":\"seven_day\",\"usedPercent\":5,\"resetsAt\":\"2026-08-25T08:00:00.000Z\"}]" + credits + "}}"));
                File.SetLastWriteTimeUtc(t3, DateTime.UtcNow.AddSeconds(++turn));
                return T3Usage.ReadResets(t3);
            }
            var page = Count("24T17:50", 1, "25T04:59");
            var none = T3(",\"resetCredits\":{\"availableCount\":0}");
            var real = ClaudeResets.Newest(T("24T18:30"), page, none);
            check(none is { Available: 0 } && Shown(real, null, "24T18:30") == 0 && Card(real, null, "24T18:30", "24T18:28") == "RESETS 0",
                "resets do Claude: usou às 17h50 com a aba fechada, o T3 Code leu 0 às 18h28 e o cartão diz RESETS 0");
            check(Shown(ClaudeResets.Newest(T("24T18:30"), page, T3("")), null, "24T18:30") == 1, "resets do Claude: T3 Code que não informa os resets não vira zero (vale a página)");
            check(Shown(ClaudeResets.Newest(T("24T18:30"), Count("24T18:29", 2), none), null, "24T18:30") == 2, "resets do Claude: entre a página e o T3 Code vale a leitura mais nova");
            foreach (var bad in new[] { "null", "[]", "{}", "{\"availableCount\":\"1\"}", "{\"availableCount\":-1}", "{\"availableCount\":1.5}", "{\"availableCount\":null}" })
                check(T3(",\"resetCredits\":" + bad) is null, $"resets do Claude: resposta estranha do T3 Code ({bad}) não vira número");
            var next = T3(",\"resetCredits\":{\"availableCount\":2,\"nextExpiresAt\":\"2026-08-25T07:59:00.000Z\"}");
            check(next is { Available: 2, Expirations.Count: 1 } && next.Left(T("25T04:58")) == 2 && next.Left(T("25T05:00")) == 1, "resets do Claude: dois no T3 Code, um vence e o outro continua");
            var kinds = T3(",\"resetCredits\":{\"availableCount\":3,\"nextExpiresAt\":\"2026-08-25T07:59:00.000Z\",\"options\":[{\"creditId\":\"x\",\"label\":\"a\",\"availableCount\":2,\"expiresAt\":\"2026-08-25T07:59:00.000Z\"},{\"creditId\":\"y\",\"label\":\"b\",\"availableCount\":1,\"expiresAt\":\"2026-08-28T03:00:00.000Z\"}]}");
            check(kinds is { Available: 3, Expirations.Count: 3 } && kinds.Left(T("25T06:00")) == 1 && kinds.Left(T("29T06:00")) == 0, "resets do Claude: tipos diferentes no T3 Code, cada um com a sua data");
            check(T3(",\"resetCredits\":{\"availableCount\":1,\"nextExpiresAt\":\"2026-08-20T07:59:00.000Z\"}") is { Available: 1, Expirations.Count: 0 }, "resets do Claude: data que já tinha passado na leitura não desconta");
            check(T3Usage.ReadClaude(T("24T18:30"), t3)?.Find(WindowKind.Weekly)?.UsedPercent == 5, "resets do Claude: a leitura do uso no T3 Code continua igual");
            var other = Path.Combine(folder, "outro.json");
            File.WriteAllText(other, File.ReadAllText(t3).Replace("\"usedPercent\":5", "\"usedPercent\":40"));
            check(Enumerable.Range(0, 3).All(_ => T3Usage.ReadClaude(T("24T18:30"), t3)?.Find(WindowKind.Weekly)?.UsedPercent == 5 && T3Usage.ReadClaude(T("24T18:30"), other)?.Find(WindowKind.Weekly)?.UsedPercent == 40),
                "T3 Code: a leitura deste PC e a do Mac não se misturam");

            // ---- one that ended does not count
            check(Shown(page, null, "25T04:58") == 1 && Shown(page, null, "25T05:00") == 0 && Card(page, null, "25T05:00", "25T04:55") == "RESETS 0 · LIDO 24/08", "resets do Claude: depois do vencimento não sobra RESETS 1 sem data");
            using (var grants = JsonDocument.Parse(Z("{\"grants\":[{\"left\":2,\"ends\":\"2026-08-25T07:59:00Z\",\"paused\":false},{\"left\":1,\"ends\":null,\"paused\":false}]}")))
            {
                var parsed = ClaudeResets.Parse(grants.RootElement, T("24T17:50"))!;
                check(parsed is { Available: 3, Expirations.Count: 2 } && parsed.Left(T("25T05:00")) == 1, "resets do Claude: concessão de dois que vence leva os dois, e o que não tem data fica");
            }
            ClaudeResets.Reading Old(int n, params string[] ends) => new(n, ends.Select(T).ToList(), T("24T17:50"));
            check(Old(1, "25T04:59").Left(T("25T05:00")) == 0 && Old(3, "25T04:59").Left(T("24T18:00")) == 3 && Old(3, "25T04:59").Left(T("25T05:00")) is null,
                "resets do Claude: arquivo da versão anterior dá o mesmo número; vencido o que não dá para contar, a linha some");
            var file = JsonDocument.Parse(JsonSerializer.Serialize(Count("24T17:50", 2, "25T04:59", "25T04:59"))).RootElement;
            check(file.GetProperty("Available").GetInt32() == 2 && file.GetProperty("Expirations").GetArrayLength() == 2 && file.GetProperty("At").GetDateTimeOffset() == T("24T17:50"),
                "resets do Claude: a versão anterior lê o arquivo novo com o mesmo total");

            // ---- nobody read the count again: the week says one was used
            var full = Week(null, page, ("24T17:40", 94), ("24T17:49", 96));
            var once = Week(full, page, ("24T17:58", 0));
            var twice = Week(once, page, ("24T18:03", 1));
            check(Shown(page, once, "24T17:59") == 1, "resets do Claude: uma leitura zerada sozinha ainda não desconta (pode ter falhado)");
            check(Shown(page, twice, "24T18:04") == 0 && Card(page, twice, "24T18:04", "24T18:03") == "RESETS 0 · ESTIMADO" && twice!.SpentAt == T("24T17:58"),
                "resets do Claude: usou com a aba fechada, a semana zerou com a mesma renovação: desconta um e diz que é estimado");
            check(Shown(Count("24T18:20", 1, "28T00:00"), twice, "24T18:21") == 1 && Card(Count("24T18:20", 1, "28T00:00"), twice, "24T18:21", "24T18:20") == "RESETS 1 · VENCE 28/08",
                "resets do Claude: a leitura de verdade que vem depois vence a estimada");
            check(Shown(page, Week(once, page, ("24T18:03", 96)), "24T18:04") == 1, "resets do Claude: leitura zerada por engano, que volta ao que era, não desconta");
            check(Week(once, page, ("24T17:58", 0), ("24T17:49", 96), ("24T17:58", 0)) == once, "resets do Claude: a mesma leitura vista de novo não confirma nada");
            check(Shown(page, Week(twice, page, ("24T19:00", 30), ("24T20:00", 60)), "24T20:01") == 0, "resets do Claude: gastar de novo depois não devolve o reset");
            ClaudeResets.Use Turned(double used, DateTimeOffset to) => ClaudeResets.Next(ClaudeResets.Next(full, used, to, T("25T05:03"), page), used + 1, to, T("25T05:08"), page);
            check(Turned(0, renews.AddDays(7)) is { Spent: 0, LowAt: null } && Turned(0, renews.AddDays(7)).RenewsAt == renews.AddDays(7), "resets do Claude: a semana que vira na hora de renovar não desconta");
            check(Turned(2, renews.AddDays(2).AddHours(6)).Spent == 0, "resets do Claude: outra conta ou outro plano, com outra renovação, não desconta");
            check(ClaudeResets.Next(once, 1, renews.AddDays(7), T("25T05:03"), page).Spent == 0, "resets do Claude: zerou e virou a semana antes de confirmar: não desconta");
            check(ClaudeResets.Next(ClaudeResets.Next(full, 0, renews.AddSeconds(40), T("24T17:58"), page), 1, renews.AddSeconds(-20), T("24T18:03"), page).Spent == 1, "resets do Claude: a mesma renovação com segundos de diferença continua a mesma");
            foreach (var (to, what) in new[] { (48d, "limite que dobra"), (32d, "limite que triplica"), (85d, "acerto de poucos pontos") })
                check(Week(full, page, ("24T17:58", to), ("24T18:03", to))!.Spent == 0, $"resets do Claude: {what} (96% para {to:0}%) não desconta");
            check(Week(Week(null, page, ("24T17:40", 14)), page, ("24T17:58", 0), ("24T18:03", 0))!.Spent == 0, "resets do Claude: semana com pouco uso que zera não desconta");
            check(Shown(null, twice, "24T18:04") is null, "resets do Claude: sem nenhuma leitura de verdade, nada é inventado");
            check(Shown(Count("24T17:50", 0), twice, "24T18:04") == 0 && Card(Count("24T17:50", 0), twice, "24T18:04", "24T18:03") == "RESETS 0", "resets do Claude: zero continua zero, sem número negativo e sem dizer estimado");

            // The page read it between the last full week and the first empty one: only discounted when that count did not already fall.
            var two = Count("24T17:30", 2, "25T04:59", "27T00:00");
            var after = Count("24T17:55", 1, "27T00:00");
            var seen = Week(Week(null, two, ("24T17:40", 94), ("24T17:49", 96)), after, ("24T17:58", 0), ("24T18:03", 1));
            check(Shown(after, seen, "24T18:04") == 1 && seen!.Spent == 0, "resets do Claude: a página já tinha contado o uso, não desconta duas vezes");
            var late = Count("24T17:51", 1, "25T04:59");
            check(Shown(late, Week(full, late, ("24T17:58", 0), ("24T18:03", 1)), "24T18:04") == 0, "resets do Claude: página lida logo antes do uso, com o mesmo número, desconta");
            var twoUses = Week(Week(null, two, ("24T10:00", 90), ("24T10:10", 0), ("24T10:20", 2), ("24T17:00", 80)), two, ("24T17:58", 0), ("24T18:03", 1));
            check(twoUses!.Spent == 1 && Shown(two, twoUses, "24T18:04") == 1 && ClaudeResets.Shown(two, twoUses, T("24T18:04"))!.NextExpiry(T("24T18:04")) == T("27T00:00"),
                "resets do Claude: o uso de antes da leitura não conta; o de depois sai do que vence primeiro");
            var both = Week(Week(null, Count("24T09:00", 2), ("24T10:00", 90), ("24T10:10", 0), ("24T10:20", 2), ("24T17:00", 80)), Count("24T09:00", 2), ("24T17:58", 0), ("24T18:03", 1));
            check(both!.Spent == 2 && Shown(Count("24T09:00", 2), both, "24T18:04") == 0, "resets do Claude: dois usados na mesma semana descontam dois");

            // ---- through the files, as the app does, and closing in the middle
            ProviderSnapshot Usage(string at, double used, bool stale = false, string? error = null, LimitWindow? only = null) => new("Claude Code",
                [only ?? new LimitWindow("Semanal", used, renews, WindowKind.Weekly)], T(at), error, "T3 Code", stale);
            var app = Path.Combine(folder, "app");
            ClaudeResets.Save(page, app);
            void Follow(string at, double used) { ClaudeResets.Follow(Usage(at, used), T(at), app); ClaudeResets.Forget(); }   // the app closes and opens at every reading
            foreach (var (at, used) in new[] { ("24T17:49", 96d), ("24T17:58", 0d) }) Follow(at, used);
            var half = ClaudeResets.Current(T("24T17:59"), app);
            Follow("24T18:03", 1);
            var whole = ClaudeResets.Current(T("24T18:04"), app);
            check(half is { Available: 1, UsedAt: null } && whole is { Available: 0 } && whole.UsedAt == T("24T17:58"), "resets do Claude: fechar e abrir o app no meio não perde a conta");
            ClaudeResets.Save(Count("24T18:10", 1, "28T00:00"), app);
            check(ClaudeResets.Current(T("24T18:11"), app) is { Available: 1, UsedAt: null }, "resets do Claude: pelo arquivo, a leitura de verdade também vence a estimada");
            var quiet = Path.Combine(folder, "quieto");
            ClaudeResets.Save(page, quiet);
            ClaudeResets.Follow(Usage("24T17:49", 96), T("24T17:49"), quiet);
            var start = ClaudeResets.UseOf(quiet);
            foreach (var (bad, why) in new (ProviderSnapshot?, string)[] { (null, "sem leitura"), (Usage("24T17:58", 0, stale: true), "leitura velha"), (Usage("24T17:58", 0, error: "falhou"), "leitura que falhou"),
                (Usage("24T17:58", 0, only: new LimitWindow("Semanal", 0, renews, WindowKind.Weekly, true)), "renovação estimada"), (Usage("24T17:58", 0, only: new LimitWindow("Semanal", 0, null, WindowKind.Weekly)), "sem hora de renovar"),
                (Usage("24T17:58", 0, only: new LimitWindow("Semanal", 0, renews, WindowKind.Weekly) { Waiting = true }), "esperando leitura"), (Usage("24T17:58", 0, only: new LimitWindow("Semanal · Fable", 0, renews, WindowKind.Weekly) { Model = "Fable" }), "limite de um modelo só"),
                (Usage("24T17:58", 0, only: new LimitWindow("5 horas", 0, renews, WindowKind.FiveHour)), "janela de 5 horas"), (ProviderSnapshot.Unavailable("Claude Code", "sem dados"), "indisponível") })
            {
                ClaudeResets.Follow(bad, T("24T17:58"), quiet);
                check(ClaudeResets.UseOf(quiet) == start, $"resets do Claude: {why} não entra na conta");
            }
            var broken = Path.Combine(folder, "estragado");
            Directory.CreateDirectory(broken);
            File.WriteAllText(Path.Combine(broken, "claude-resets-uso.json"), "{\"Peak\":");
            ClaudeResets.Save(page, broken);
            check(ClaudeResets.UseOf(broken) is null && ClaudeResets.Current(T("24T18:00"), broken) is { Available: 1 }, "resets do Claude: arquivo da estimativa estragado não atrapalha a leitura de verdade");

            // ---- an old count does not look like one of now
            check(Card(page, null, "24T18:30", "24T18:28") == "RESETS 1 · VENCE 25/08" && Card(page, null, "24T19:30", "24T19:28") == "RESETS 1 · VENCE 25/08 · LIDO 17:50"
                  && Card(Count("23T17:50", 1), null, "24T19:30", "24T19:28") == "RESETS 1 · LIDO 23/08" && Card(page, null, "24T21:00", "24T17:52") == "RESETS 1 · VENCE 25/08",
                "resets do Claude: contagem bem mais velha que o uso ao lado diz de quando é");
            check(Shown(ClaudeResets.Newest(T("27T17:49"), page), null, "27T17:49") == 0 && ClaudeResets.Newest(T("27T17:51"), page) is null && ClaudeResets.Newest(T("24T17:40"), page) is null,
                "resets do Claude: três dias sem ler, ou data no futuro, não mostra nada");
            var details = ClaudeResets.Shown(page, twice, T("24T18:04"))!.Details(T("24T18:04"), T("24T18:03"));
            check(details.StartsWith("estimado: a semana zerou às 17:58", StringComparison.Ordinal), "resets do Claude: os detalhes dizem por que é estimado");
            check(ClaudeResets.Shown(Count("24T17:50", 2, "25T04:59", "25T04:59"), null, T("24T18:00"))!.Details(T("24T18:00"), T("24T17:58")) == "validade: 25/08 04:59", "resets do Claude: dois com a mesma validade mostram a data uma vez");

            // ---- the same rule for Codex
            using (var codex = JsonDocument.Parse(Z("{\"rateLimitResetCredits\":{\"availableCount\":2,\"credits\":[{\"expiresAt\":\"2026-08-25T07:59:00Z\"},{\"expiresAt\":\"2026-08-28T03:00:00Z\"},{\"expiresAt\":\"2026-08-01T03:00:00Z\"}]}}")))
            {
                var c = CodexClient.ParseResets(codex.RootElement, T("24T18:00"))!;
                check(c.Left(T("24T18:00")) == 2 && c.Left(T("25T05:00")) == 1 && c.CardWords(T("25T05:00"), T("24T18:00"))[0] == "RESETS 1 · VENCE 28/08" && c.Left(T("29T05:00")) == 0,
                    "resets do Codex: o que venceu depois da leitura também não conta");
            }
            check(ClaudeResets.PageScript.Contains("read(60000)", StringComparison.Ordinal) && ClaudeResets.PageScript.Contains("setInterval(() => read(600000), 60000)", StringComparison.Ordinal)
                  && !ClaudeResets.PageScript.Contains("method:", StringComparison.Ordinal) && !ClaudeResets.PageScript.Contains("cookie", StringComparison.OrdinalIgnoreCase),
                "resets do Claude: a página só lê, volta a ler ao aparecer e não mexe em cookie");
        }
        finally
        {
            ClaudeResets.Forget();
            try { Directory.Delete(folder, true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }
}
