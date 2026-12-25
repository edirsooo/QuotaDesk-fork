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
        var wallet = read with { Available = 450.75, TotalPlan = 3000, Spent = 3200 };
        var manual = cycle with { Allowance = 3000, BalanceIsCycleOnly = false };
        var reconciled = Read(wallet, manual);
        Check("Higgsfield: cached transaction total cannot exhaust an active plan with balance",
            reconciled.Credits is { Used: 2549.25, UsedEstimated: true, UsedMinimum: false } &&
            Math.Abs(reconciled.Windows.Single().UsedPercent - 84.975) < 0.00001 &&
            reconciled.Credits.UsedLine!.Contains("2.549,25") && reconciled.Note!.Contains("3.200"));
        var mixed = Read(wallet with { HasExtraCredits = true }, manual);
        Check("Higgsfield: combined balance yields only a lower bound",
            mixed.Credits is { Used: 2549.25, UsedMinimum: true } && mixed.Windows.Single().StartsAt is null &&
            Read(wallet with { HasExtraCredits = true, Available = 3400 }, manual).Windows.Count == 0);
        Check("Higgsfield: empty and full monthly balance", Read(wallet with { Available = 0 }).Credits!.Used == 3000 &&
            Read(wallet with { Available = 3000 }).Credits!.Used == 0);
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
        RenewalChecks(Check);
        HistoryWindowChecks(Check, temporaryRoot);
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

    /// <summary>
    /// The card's renewal after the Higgsfield plan change. It never vanishes: estimated one month after the
    /// refill, moved on a month when it passes without a new refill, and a renewal typed by hand beats the estimate.
    /// </summary>
    private static void RenewalChecks(Action<string, bool> Check)
    {
        var refill = DateTimeOffset.Parse("2026-11-18T12:00:00Z");
        var now = refill.AddDays(12);
        var reset = DateTimeOffset.Parse("2026-12-18T12:00:00Z");
        ProviderSnapshot Snap(CreditBalanceFacts f, CreditCycleSettings? c = null, DateTimeOffset? at = null) =>
            CreditProjection.Snapshot("higgsfield", new CreditReading(f, at ?? now), c ?? new CreditCycleSettings(), at ?? now);
        var history = new List<CreditHistoryItem>
        {
            new("Video A Cashback", 5, "grant", refill.AddDays(8).AddMinutes(1)),
            new("Video A", -200, "spend", refill.AddDays(8)),
            new("Video B Cashback", 10, "grant", refill.AddDays(7)),
            new("Video B", -400.50, "spend", refill.AddDays(4)),
            new("Image C", -12, "spend", refill.AddDays(3)),
            new("Connection Bonus", 25, "grant", refill.AddHours(1)),
            new("Subscription Credits", 3000, "grant", refill),
            new("Subscription Cancelled", -10, "deduct", refill.AddHours(-1)),
            new("Subscription Credits", 1000, "grant", refill.AddDays(-5)),
        };
        var facts = CreditHistory.Apply(new CreditBalanceFacts(2427.50, Plan: "ultra"), history, now)!;
        // Synthetic legacy settings with an allowance and no dates.
        var saved = new CreditCycleSettings { Allowance = 1200 };
        var card = Snap(facts, saved);
        Check("renewal: RenewsAt is never null after a plan change (18/12 12:00 UTC, 3.000 from the service)",
            card.RenewsAt == reset && card.Credits is { Allowance: 3000 } && card.Windows is [{ ResetsAt: { } r }] && r == reset &&
            card.RenewsAt!.Value.LocalDateTime.ToString("dd/MM") == reset.LocalDateTime.ToString("dd/MM") && !card.Note!.Contains("Sem início e renovação"));
        Check("renewal: the details say it is an estimate after the refill", card.Note!.Contains("estimativa: um mês depois da última recarga do plano"));
        // The reading saved  before the fix: the cycle start from the history, the renewal empty.
        var savedBefore = new CreditBalanceFacts(2427.50, 3000, 612.50, "ultra", true, refill, null) { CycleSource = "histórico de transações" };
        Check("renewal: a reading saved without the renewal gets one month after its start", Snap(savedBefore, saved).RenewsAt == reset);
        var late = DateTimeOffset.Parse("2026-12-30T12:00:00Z");
        var rolled = Snap(facts, saved, late);
        Check("renewal: an ended cycle with no new refill moves on a month, not 'Sem início e renovação'",
            rolled.RenewsAt == DateTimeOffset.Parse("2027-01-18T12:00:00Z") && rolled.Windows is [{ Waiting: true }] && rolled.Credits is { UsedUnconfirmed: true } &&
            rolled.Note!.Contains("aguardando a nova recarga") && !rolled.Note.Contains("Sem início e renovação") && !rolled.Note.Contains("Ciclo encerrado"));
        // The usage is to be confirmed; the renewal ahead is not hidden, in the details and for the reader.
        var rolledTiming = QuotaTiming.Of(rolled.Windows[0], late, rolled.Stale);
        Check("renewal: usage to confirm keeps the forecast in the details",
            rolledTiming is { Clock: not null, Muted: true } && rolledTiming.Status == "renova em ~" + rolled.Windows[0].Countdown(late) &&
            rolled.Windows[0].UsageText.EndsWith("% usado · a confirmar", StringComparison.Ordinal));
        // An untouched month without a cycle has no renewal to show, and it does not start by using it.
        var untouched = Snap(new CreditBalanceFacts(1000, 1000, 0));
        var untouchedPage = PageCredits.Snapshot("suno", new PageCredits.Reading(500, 500, null, now), new CreditCycleSettings(), now);
        Check("renewal: 0% used without a cycle is not 'cheia, começa ao usar'",
            new[] { untouched, untouchedPage }.All(x => x.Windows is [{ UsedRounded: 0, ResetsAt: null, StartsOnUse: false }]));
        var serviceStart = new CreditBalanceFacts(700, 1000, 300) { StartsAt = refill };
        var typed = DateTimeOffset.Parse("2026-12-30T03:00:00Z");
        var onlyRenewal = Snap(serviceStart, new CreditCycleSettings { ResetsAt = typed });
        Check("renewal: the service's start and only the renewal typed by hand make a valid cycle",
            onlyRenewal.RenewsAt == typed && onlyRenewal.Windows is [{ StartsAt: { } s }] && s == refill && onlyRenewal.Note!.Contains("configuração sua"));
        var mine = Snap(facts, new CreditCycleSettings { StartsAt = refill, ResetsAt = typed });
        Check("renewal: a renewal typed by hand (still ahead) beats the estimate", mine.RenewsAt == typed);
        Check("renewal: a past renewal typed by hand does not hide the estimate", Snap(facts, new CreditCycleSettings { StartsAt = refill.AddMonths(-2), ResetsAt = refill.AddMonths(-1) }).RenewsAt == reset);
        var planFar = facts with { PlanRenewsAt = DateTimeOffset.Parse("2027-11-18T12:00:00Z") };
        var withPlan = Snap(planFar, saved);
        Check("renewal: the annual plan's date is a line apart, never the card's renewal", withPlan.RenewsAt == reset && withPlan.Note!.Contains("Plano renova em 18/11/2027"));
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
            SavedReadingChecks(Check, agent, folder, now);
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

    /// <summary>
    /// The card asks for every saved reading each 5 s. A file that did not change is not opened again, and a
    /// change shows at once whoever made it: the app (a new reading, a reading forgotten) or somebody else (another date).
    /// </summary>
    private static void SavedReadingChecks(Action<string, bool> Check, CreativeCreditsAgent agent, string folder, DateTimeOffset now)
    {
        var selected = CreditChoice.Selected;
        try
        {
            var file = PageCredits.PathFor("suno", folder);
            File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddMinutes(-2));
            var opened = PageCredits.FileReads;
            var first = PageCredits.Load("suno", folder);
            var second = PageCredits.Load("suno", folder);
            Check("saved reading: a file that did not change is opened once", PageCredits.FileReads == opened + 1 && first is { Available: 470, Total: 2500 } && ReferenceEquals(first, second));
            var flowFile = Path.Combine(folder, "flow-reading.json");
            FlowCredits.Report(85, null, now, flowFile);
            File.SetLastWriteTimeUtc(flowFile, DateTime.UtcNow.AddMinutes(-2));
            Check("saved reading: Flow's too", FlowCredits.Load(flowFile) is { Available: 85 } flow && ReferenceEquals(flow, FlowCredits.Load(flowFile)));

            CreditChoice.Selected = "suno";
            opened = PageCredits.FileReads + FlowCredits.FileReads;
            var status = agent.GetStatus(now.AddHours(1));
            for (var tick = 0; tick < 3; tick++) status = agent.GetStatus(now.AddHours(1));
            var all = status.AllServices!;
            var card = status.Services!;
            Check("card: its ticks open no file while nothing changed", PageCredits.FileReads + FlowCredits.FileReads == opened);
            Check("card: every service once, in order, and the card's list is taken from the full one",
                all.Select(s => s.Id).SequenceEqual(CreditChoice.All) && card.Select(s => s.Id).SequenceEqual(CreditChoice.Options) &&
                card.All(c => all.Any(a => a.Id == c.Id && ReferenceEquals(a.Snapshot, c.Snapshot) && a.Connected == c.Connected)));
            Check("card: figures and connection as read from the files", all.First(s => s.Id == "suno") is { Connected: true, Snapshot.Credits: { Available: 470, Allowance: 2500 } } &&
                all.First(s => s.Id == "flow") is { Connected: true, Snapshot.Credits.Available: 85 } && all.First(s => s.Id == "heygen") is { Connected: false, Snapshot.Credits: null } &&
                ReferenceEquals(status.Quota, all.First(s => s.Id == "suno").Snapshot));

            PageCredits.Report("suno", 460, null, null, now.AddMinutes(9), folder);
            FlowCredits.Report(70, null, now.AddMinutes(9), flowFile);
            Check("saved reading: the app's own new reading shows at once", PageCredits.Load("suno", folder) is { Available: 460, Total: 2500 } &&
                agent.Snapshot("suno", now.AddHours(1)).Credits is { Available: 460 } && agent.Snapshot("flow", now.AddHours(1)).Credits is { Available: 70 });

            // Somebody else wrote the file (another copy of the app, a backup put back): the date or the size says so.
            string Json(double available) => System.Text.Json.JsonSerializer.Serialize(new PageCredits.Reading(available, 2500, null, now));
            File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddMinutes(-3));
            PageCredits.Load("suno", folder);
            File.WriteAllText(file, Json(455));
            Check("saved reading: a file written by somebody else is read again", PageCredits.Load("suno", folder) is { Available: 455 });
            File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddMinutes(-3));
            PageCredits.Load("suno", folder);
            File.WriteAllText(file, Json(450));   // the same size
            File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddMinutes(-4));
            Check("saved reading: same size and another date is read again", PageCredits.Load("suno", folder) is { Available: 450 });
            File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddMinutes(-5));
            PageCredits.Load("suno", folder);
            File.WriteAllText(file, "{ cortado");
            Check("saved reading: a file that no longer reads gives no reading", PageCredits.Load("suno", folder) is null && !agent.IsConnected("suno"));
            File.WriteAllText(file, Json(440));
            File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddMinutes(-6));
            Check("saved reading: and comes back when it reads again", PageCredits.Load("suno", folder) is { Available: 440 } && agent.IsConnected("suno"));
            // a file held open by somebody else for a moment (an antivirus, a backup) gives no reading, and that
            // is not kept: let go, with the same date and size, the reading is there again.
            void Held(string label, string at, Func<bool> read)
            {
                File.SetLastWriteTimeUtc(at, DateTime.UtcNow.AddMinutes(-7));
                var (before, size) = (File.GetLastWriteTimeUtc(at), new FileInfo(at).Length);
                bool none;
                using (new FileStream(at, FileMode.Open, FileAccess.Read, FileShare.None)) none = !read() && !read();
                Check(label, none && File.GetLastWriteTimeUtc(at) == before && new FileInfo(at).Length == size && read());
            }
            Held("saved reading: a file in use for a moment is not kept as no reading", file, () => PageCredits.Load("suno", folder) is { Available: 440 });
            Held("saved reading: Flow's too, in use for a moment", flowFile, () => FlowCredits.Load(flowFile) is { Available: 70 });
            PageCredits.Forget("suno", folder);
            File.Delete(flowFile);
            Check("saved reading: forgotten or removed, it is gone at once", PageCredits.Load("suno", folder) is null && !agent.IsConnected("suno") &&
                FlowCredits.Load(flowFile) is null && !agent.IsConnected("flow") && agent.Snapshot("suno", now.AddHours(1)).Credits is null);
        }
        finally { CreditChoice.Selected = selected; }
    }

    /// <summary>
    /// The Histórico window reads the months on a worker thread and works its figures out once per load,
    /// not on every paint. No window on screen: the pictures are painted in memory.
    /// </summary>
    private static void HistoryWindowChecks(Action<string, bool> Check, string? temporaryRoot)
    {
        var folder = Path.Combine(temporaryRoot ?? Path.GetTempPath(), "history-window-check-" + Guid.NewGuid().ToString("N"));
        var (scale, wait) = (HistoryForm.ForcedScale, HistoryForm.LoadWait);
        try
        {
            var history = new UsageHistory(Path.Combine(folder, "history"));
            var now = DateTimeOffset.Now;
            // "Mês passado" below needs points last month on any day (the 72 hours below only reach it in the first days).
            var lastMonth = new DateTimeOffset(new DateTime(now.Year, now.Month, 1).AddMonths(-1).AddDays(14).AddHours(12));
            history.Record([new(lastMonth, "claude:weekly", 15, ResetsAt: lastMonth.AddDays(3)), new(lastMonth, "credit:suno", null, 2200, 2500, lastMonth.AddDays(9))]);
            // The 7-day view also reads 35 days before its start: that point counts there only when it falls inside.
            var expected = 74 + (lastMonth.LocalDateTime >= DateTime.Today.AddDays(-6 - 35) ? 2 : 0);
            for (var hours = 72; hours >= 0; hours -= 2)
                history.Record([new(now.AddHours(-hours), "claude:weekly", 20 + (72 - hours) / 2.0, ResetsAt: now.AddDays(3)),
                    new(now.AddHours(-hours), "credit:suno", null, 2000 - (72 - hours) * 5, 2500, now.AddDays(9))]);
            var settings = AppSettings.Load(Path.Combine(folder, "settings.json"));
            IReadOnlyList<AgentStatus> agents = [];
            bool Arrived(HistoryForm form)
            {
                for (var clock = System.Diagnostics.Stopwatch.StartNew(); form.Loading && clock.ElapsedMilliseconds < 15_000;) { Application.DoEvents(); Thread.Sleep(10); }
                return !form.Loading;
            }

            // The window never waits here: the load can only come from the worker (at a fixed scale, to compare pictures).
            HistoryForm.ForcedScale = 1f;
            HistoryForm.LoadWait = 0;
            string late;
            using (var form = new HistoryForm(history, () => agents, settings))
            {
                var waiting = form.Loading && form.PointCount == 0;
                form.PaintForChecks();   // before the load: says it is loading, works nothing out
                var early = form.ModelBuilds;
                _ = form.Handle;
                Check("history window: the months come from the worker thread", waiting && early == 0 && Arrived(form) && form.PointCount == expected);
                for (var paint = 0; paint < 4; paint++) form.PaintForChecks();
                Check("history window: four paints work the figures out once", form.ModelBuilds == 1);
                form.SetPeriod("30");
                var kept = form.PointCount;
                Check("history window: another period keeps the charts until its points arrive", kept == expected && Arrived(form));
                form.PaintForChecks();
                form.PaintForChecks();
                form.Reread();
                Check("history window: once more per load, never per paint", Arrived(form) && form.ModelBuilds == 2);
                form.PaintForChecks();
                Check("history window: called again, it shows what was recorded since", form.ModelBuilds == 3);
                form.SetPeriod("anterior");   // last month: a period that does not move with the clock
                var arrived = Arrived(form);
                late = form.PaintForChecks();
                Check("history window: painted again with nothing new, the same picture", arrived && late == form.PaintForChecks() && form.ModelBuilds == 4);
            }

            // Previews (a forced scale) draw right after asking: they still read on the spot, and draw the same.
            HistoryForm.LoadWait = wait;
            using (var direct = new HistoryForm(history, () => agents, settings))
            {
                _ = direct.Handle;
                direct.SetPeriod("anterior");
                var same = direct.PaintForChecks();
                Check("history window: read on the worker or on the spot, the same picture pixel by pixel" + (same == late ? "" : $" [{same} / {late}]"), !direct.Loading && direct.PointCount > 0 && same == late);
            }
            using (var costs = new HistoryForm(history, () => agents, settings, "Custos"))
            {
                Check("history window: a preview has its points at once", !costs.Loading && costs.PointCount == expected);
                var built = costs.CostBuilds;
                for (var paint = 0; paint < 6; paint++) costs.PaintForChecks();
                // Six paints of the strip and of the list were twelve sets of rows; one more is allowed for the 2 s the rows live.
                Check("costs: paints in a row do not work the rows out again", costs.CostBuilds - built <= 1);
                built = costs.CostBuilds;
                settings.Prices["claude"] = 100;
                costs.PaintForChecks();
                Check("costs: a new price is in the next paint", costs.CostBuilds > built);
            }
        }
        finally
        {
            (HistoryForm.ForcedScale, HistoryForm.LoadWait) = (scale, wait);
            try { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }
}
