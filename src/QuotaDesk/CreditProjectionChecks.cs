namespace AIUsageMonitor;

internal static class CreditProjectionChecks
{
    public static string Run(string? temporaryRoot = null)
    {
        var log = new List<string>();
        void Check(string label, bool condition) => log.Add($"{(condition ? "PASS" : "FAIL")} {label}");
        var start = new DateTimeOffset(2026, 2, 1, 0, 0, 0, TimeSpan.Zero);
        var end = start.AddMonths(1);
        var half = start.AddDays(14);
        var cycle = new CreditCycleSettings { Allowance = 1000, StartsAt = start, ResetsAt = end, BalanceIsCycleOnly = true };
        ProviderSnapshot Read(CreditBalanceFacts facts, CreditCycleSettings? c = null, DateTimeOffset? now = null, DateTimeOffset? sample = null) =>
            CreditProjection.Snapshot("higgsfield", new CreditReading(facts, sample ?? half), c ?? cycle, now ?? half);
        var normal = Read(new CreditBalanceFacts(700));
        var w = normal.Find(WindowKind.Monthly)!;
        Check("28-day month uses actual calendar duration", w.Duration == TimeSpan.FromDays(28));
        Check("half cycle pace is 50 percent", w.PacePercent(half) == 50);
        Check("30 percent used leaves 20 percentage points of headroom", Math.Abs(w.PaceDelta(half)!.Value + 20) < 0.0001);
        Check("usage above pace is positive", Read(new CreditBalanceFacts(200)).Windows[0].PaceDelta(half) == 30);
        Check("forecast warns before renewal at high spend", Read(new CreditBalanceFacts(200)).Windows[0].PaceForecast(half)?.Contains("antes de renovar") == true);
        Check("no unconfirmed inference from combined wallet", Read(new CreditBalanceFacts(700), cycle with { BalanceIsCycleOnly = false }).Windows.Count == 0);
        Check("top-ups cannot reduce inferred usage to zero", Read(new CreditBalanceFacts(1500, HasExtraCredits: true)).Windows.Count == 0);
        // usage inherited from an earlier reading is never shown as the current one.
        var read = new CreditBalanceFacts(700, 1000, 300, "ultra", false, start, end) { CycleSource = "histórico de transações" };
        var inherited = Read(CreditHistory.Keep(new CreditBalanceFacts(650, Plan: "ultra"), read, half));
        Check("inherited usage is marked as not confirmed, with no pace", inherited is { Stale: false, Credits: { Available: 650, Used: 300, UsedUnconfirmed: true } } &&
            inherited.Windows is [{ UsedPercent: 30, Waiting: true }] && inherited.Windows[0].PaceDelta(half) is null && inherited.Note!.Contains("~300 (última leitura conhecida; não confirmado agora)") && !inherited.Note.Contains("histórico de transações"));
        var current = Read(read);
        Check("usage read now carries no such mark", current is { Credits.UsedUnconfirmed: false, Windows: [{ Waiting: false }] } && current.Windows[0].PaceDelta(half) is not null && !current.Note!.Contains("não confirmado"));
        Check("provider spent counter takes precedence over wallet", Read(new CreditBalanceFacts(1500, 1000, 300, HasExtraCredits: true)).Windows[0].UsedPercent == 30);
        Check("unknown cycle gives usage but no pace", Read(new CreditBalanceFacts(700, 1000, 300), new()).Windows[0].PacePercent(half) is null);
        Check("missing allowance gives balance only", Read(new CreditBalanceFacts(700), new()).Windows.Count == 0);
        Check("zero paid balance means exhausted only with confirmed pool", Read(new CreditBalanceFacts(0)).Windows[0].UsedPercent == 100);
        Check("expired cycle preserves percent and marks stale", Read(new CreditBalanceFacts(700), now: end.AddMinutes(1), sample: end).Stale && Read(new CreditBalanceFacts(700), now: end.AddMinutes(1), sample: end).Windows[0].UsedPercent == 30);
        Check("old sample is stale", Read(new CreditBalanceFacts(700), sample: half.AddMinutes(-13)).Stale);
        Check("sample before new cycle cannot be presented as current", Read(new CreditBalanceFacts(700), cycle with { StartsAt = half.AddSeconds(-30), ResetsAt = half.AddMonths(1) }, sample: half.AddMinutes(-1)).Stale);
        var monthly = new CreditCycleSettings { StartsAt = new DateTimeOffset(2025, 12, 31, 0, 0, 0, TimeSpan.Zero), ResetsAt = new DateTimeOffset(2026, 1, 31, 0, 0, 0, TimeSpan.Zero), RepeatMonthly = true };
        Check("monthly schedule clamps February without losing the renewal day", monthly.Period(new DateTimeOffset(2026, 2, 15, 0, 0, 0, TimeSpan.Zero)).End?.Day == 28 && monthly.Period(new DateTimeOffset(2026, 3, 15, 0, 0, 0, TimeSpan.Zero)).End?.Day == 31);
        Check("automatic monthly schedule keeps previous-cycle samples stale", Read(new CreditBalanceFacts(700), cycle with { RepeatMonthly = true }, end.AddMinutes(2), end.AddMinutes(-1)).Stale);
        var saved = CreditChoice.Selected;
        var savedShown = CreditChoice.ShownSetting;
        try
        {
            CreditChoice.LoadShown(null);
            Check("default card shows the services in use (ElevenLabs, HeyGen, Suno, Firefly) and keeps Kling off",
                new[] { "magnific", "higgsfield", "flow", "elevenlabs", "heygen", "suno", "firefly" }.All(CreditChoice.IsShown) && !CreditChoice.IsShown("kling"));
            CreditChoice.Selected = "heygen";
            CreditChoice.SetShown("heygen", false);
            Check("hiding the selected service moves the card to the first one", !CreditChoice.IsShown("heygen") && CreditChoice.Selected == "magnific");
            CreditChoice.LoadShown(["magnific"]);
            CreditChoice.SetShown("magnific", false);
            Check("the card keeps at least one service", CreditChoice.Options.SequenceEqual(["magnific"]));
            CreditChoice.LoadShown(["magnific", "higgsfield", "flow"]);
        }
        finally { }
        try { CreditChoice.Selected = "magnific"; CreditChoice.Step(1); Check("wheel selects Higgsfield", CreditChoice.Selected == "higgsfield"); CreditChoice.Step(1); Check("wheel goes on to Flow", CreditChoice.Selected == "flow"); CreditChoice.Step(1); Check("wheel wraps to Magnific", CreditChoice.Selected == "magnific"); CreditChoice.Step(-1); Check("negative wheel wraps", CreditChoice.Selected == "flow"); }
        finally { CreditChoice.LoadShown(savedShown); CreditChoice.Selected = saved; }
        PageReaderChecks(Check);
        var scratch = Path.Combine(temporaryRoot ?? Path.GetTempPath(), "credit-cache-check-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(scratch);
        try
        {
            File.WriteAllText(Path.Combine(scratch, "magnific-reading.json"), "{\"Facts\":null,\"At\":\"2026-10-23T00:00:00Z\"}");
            File.WriteAllText(Path.Combine(scratch, "magnific-cycle.json"), "{\"Allowance\":-1000,\"RepeatMonthly\":true}");
            using (var agent = new CreativeCreditsAgent(scratch, poll: false))
            {
                Check("null balance cache cannot crash startup", agent.GetCycle("magnific").Allowance is null);
                Check("invalid cache does not create usage windows", agent.GetStatus(DateTimeOffset.Now).Quota.Windows.Count == 0);
            }
        }
        finally
        {
            foreach (var file in Directory.EnumerateFiles(scratch)) File.Delete(file);
            Directory.Delete(scratch);
        }
        return string.Join(Environment.NewLine, log);
    }

    /// <summary>Lines like the ones the service pages send (samples written from their usual wording, not captured).</summary>
    private static void PageReaderChecks(Action<string, bool> Check)
    {
        var now = new DateTimeOffset(2026, 11, 21, 12, 0, 0, TimeSpan.FromHours(-3));
        PageCredits.Reading? P(string id, string text) => PageCredits.Parse(id, text, now);
        Check("page: number formats", PageCredits.ParseNumber("1.250") == 1250 && PageCredits.ParseNumber("1,250") == 1250 &&
            PageCredits.ParseNumber("12,5") == 12.5 && PageCredits.ParseNumber("1.234,56") == 1234.56 && PageCredits.ParseNumber("85") == 85 && PageCredits.ParseNumber("10 000") == 10000);
        Check("page: 'X / Y credits' gives balance and allowance", P("heygen", "Plano Creator\n120 / 600 credits") is { Available: 120, Total: 600 });
        Check("page: 'used X of Y' turns into what is left", P("firefly", "Usados 300 de 1.000 créditos generativos") is { Available: 700, Total: 1000 });
        Check("page: 'Credits remaining' with the number on the next line", P("elevenlabs", "Credits remaining\n12,345") is { Available: 12345 });
        Check("page: Suno sidebar '50 Credits'", P("suno", "Create\nLibrary\n50 Credits\nUpgrade") is { Available: 50, Total: null });
        Check("page: price lines are not the balance", P("suno", "Pro Plan $10/month\n2,500 credits/month") is null);
        Check("page: buy lines are not the balance", P("kling", "Buy 660 credits for $9.99") is null);
        Check("page: balance line is found among sales lines", P("kling", "Buy 660 credits\n166 Credits") is { Available: 166 });
        Check("page: renewal day without time", P("heygen", "45 credits left\nRenews on Dec 21, 2026") is { Available: 45 } r1 && r1.ResetsAt?.LocalDateTime.Date == new DateTime(2026, 12, 21));
        Check("page: renewal in Portuguese", P("firefly", "Créditos restantes: 250\nRenova em 3 de dez.") is { Available: 250 } r2 && r2.ResetsAt?.LocalDateTime.Date == new DateTime(2026, 12, 3));
        // Usual wording of the pages (invented numbers and dates).
        Check("page: HeyGen 'Usage and history' (used and left on their own lines, 'Reinicia em')",
            P("heygen", "Créditos mensais\nReinicia em Dec 5\n200\nCréditos de rollover\n—\n0\nCréditos\nVer detalhes\n100 usados\n200 restantes\nMensal") is { Available: 200, Total: 300 } hg &&
            hg.ResetsAt?.LocalDateTime.Date == new DateTime(2026, 12, 5));
        Check("page: Firefly account menu ('3000/3000 créditos restantes', 'Próxima redefinição')",
            P("firefly", "Recursos premium\n3000/3000 créditos restantes\nPróxima redefinição: 10 de dezembro de 2026\nComprar") is { Available: 3000, Total: 3000 } ff &&
            ff.ResetsAt?.LocalDateTime.Date == new DateTime(2026, 12, 10));
        Check("page: Suno account ('Song credits remaining' / '2,000')",
            P("suno", "Song credits\nSong credits remaining\n2,000\nAuto-reload\nVisual credits remaining\n100") is { Available: 2000 });
        Check("page: text without credits gives nothing", P("runway", "Home\nProjects\nAssets") is null);
        Check("page: site map", PageCredits.ServiceFor(new Uri("https://suno.com/create")) == "suno" && PageCredits.ServiceFor(new Uri("https://app.heygen.com/home")) == "heygen" &&
            PageCredits.ServiceFor(new Uri("https://suno.com/pricing")) is null && PageCredits.ServiceFor(new Uri("https://example.com/")) is null && PageCredits.ServiceFor(new Uri("http://suno.com/")) is null);
        var billing = PageCredits.ParseSunoBilling("""{"total_credits_left":480,"monthly_limit":2500,"renews_on":"2026-12-05T00:00:00Z"}""", now);
        Check("page: Suno billing answer", billing is { Available: 480, Total: 2500 } && billing.ResetsAt?.UtcDateTime == new DateTime(2026, 12, 5, 0, 0, 0, DateTimeKind.Utc));
        var eleven = ElevenLabsApi.Parse("""{"tier":"creator","character_count":12000,"character_limit":100000,"next_character_count_reset_unix":1767225600}""");
        Check("ElevenLabs: used, limit, left and reset", eleven.Available == 88000 && eleven.TotalPlan == 100000 && eleven.Spent == 12000 &&
            eleven.ResetsAt == DateTimeOffset.FromUnixTimeSeconds(1767225600) && eleven.StartsAt == eleven.ResetsAt!.Value.AddMonths(-1) && eleven.Plan == "creator");
        var invalid = false;
        try { ElevenLabsApi.Parse("""{"detail":{"status":"invalid_api_key"}}"""); } catch (InvalidDataException) { invalid = true; }
        Check("ElevenLabs: an error answer is not a zero balance", invalid);
        var folder = Path.Combine(Path.GetTempPath(), "page-credits-check-" + Guid.NewGuid().ToString("N"));
        try
        {
            PageCredits.Report("suno", 480, 2500, now.AddDays(10), now, folder);
            PageCredits.Report("suno", 470, null, null, now.AddMinutes(5), folder);
            Check("page: later reading keeps the allowance and renewal already known", PageCredits.Load("suno", folder) is { Available: 470, Total: 2500 } s && s.ResetsAt == now.AddDays(10));
            var snap = PageCredits.Snapshot("suno", PageCredits.Load("suno", folder)!, new CreditCycleSettings(), now.AddHours(1));
            Check("page: card shows 470 of 2500 with a monthly bar", snap.Credits is { Available: 470, Allowance: 2500 } && snap.Windows.Count == 1 && Math.Abs(snap.Windows[0].UsedPercent - 81.2) < 0.01 && !snap.Stale);
            Check("page: reading older than 36 h is stale", PageCredits.Snapshot("suno", PageCredits.Load("suno", folder)!, new CreditCycleSettings(), now.AddHours(40)).Stale);
            using var agent = new CreativeCreditsAgent(folder, poll: false);
            Check("agent: page service counts as connected once read", agent.IsConnected("suno") && !agent.IsConnected("heygen"));
            Check("agent: ElevenLabs without key or page is not connected", !agent.IsConnected("elevenlabs") && !agent.HasApiKey("elevenlabs"));
            ApiKeyStore.Save(folder, "elevenlabs", "sk_test_0123456789abcdef");
            Check("API key is stored protected and read back", ApiKeyStore.Load(folder, "elevenlabs") == "sk_test_0123456789abcdef" &&
                !File.ReadAllText(Path.Combine(folder, "elevenlabs-apikey.bin")).Contains("sk_test", StringComparison.Ordinal));
            ApiKeyStore.Remove(folder, "elevenlabs");
            Check("API key removal", ApiKeyStore.Load(folder, "elevenlabs") is null);
        }
        finally
        {
            if (Directory.Exists(folder)) { foreach (var file in Directory.EnumerateFiles(folder)) File.Delete(file); Directory.Delete(folder); }
        }
    }
}
