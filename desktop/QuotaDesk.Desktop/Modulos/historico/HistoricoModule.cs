using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using AIUsageMonitor;
using Avalonia.Controls;
using Avalonia.Threading;

namespace QuotaDesk.Desktop.Modulos.Historico;

/// <summary>
/// Stage 2 module "historico": records quota samples via <see cref="UsageHistory"/> during real runs (never in
/// sample/read-only mode), adds "Histórico…" to the menus and shows the Avalonia history &amp; costs window.
/// </summary>
internal sealed class HistoricoModule : Module
{
    private ModuleHost? _host;
    private UsageHistory? _history;
    private HistoryWindow? _openWindow;

    public override string Id => "historico";
    public override string Name => "Histórico";
    public override int Order => 30;

    public override void Start(ModuleHost host)
    {
        _host = host;
        // Never instantiate or touch disk in sample/read-only mode; even in live mode UsageHistory loads lazily off the UI thread.
        _history = host.Sample || HostSystem.ReadOnly ? null : new UsageHistory();
    }

    public override void OnModel(PanelModel model)
    {
        RecordIfLive(_host, _history, model);
    }

    /// <summary>Core recording guard, factored so SelfTest can verify sample/read-only isolation directly.</summary>
    internal static int RecordIfLive(ModuleHost? host, UsageHistory? history, PanelModel model)
    {
        if (host is null || host.Sample || HostSystem.ReadOnly || history is null) return 0;
        var points = UsageHistory.PointsOf(model.Agents, model.Now);
        return history.Record(points);
    }

    public override IEnumerable<ModuleMenuItem> MenuItems() =>
        [new ModuleMenuItem("Histórico…", OpenWindow)];

    public override void Stop()
    {
        _openWindow = null;
        _history = null;
        _host = null;
    }

    private void OpenWindow()
    {
        if (_host is not { } host) return;
        if (_openWindow is { } open)
        {
            open.Reload();
            host.ShowWindow(Id, () => open);
            return;
        }
        host.ShowWindow(Id, () => CreateLiveWindow(host));
    }

    private HistoryWindow CreateLiveWindow(ModuleHost host)
    {
        HistoryWindow window;
        if (host.Sample || HostSystem.ReadOnly)
        {
            // Sample mode (--home): show fictitious preview history without touching the user's real history folder.
            var now = host.Current.Now;
            var (from, to) = HistoryPeriod.Range("7", now);
            var points = HistorySampleData.Generate(now, days: 35);
            var prices = host.Settings.Prices.Count > 0 ? host.Settings.Prices : HistorySampleData.SamplePrices();
            var snap = HistoryData.Build("7", from, to, points, host.Current.Agents, prices, now);
            window = new HistoryWindow(snap, host.Current.Agents, prices, (id, val) => SavePrice(host, id, val), now);
        }
        else
        {
            var history = _history ??= new UsageHistory();
            window = new HistoryWindow(
                (from, to) => history.Load(from, to),
                () => host.Current.Agents,
                host.Settings.Prices,
                (id, val) => SavePrice(host, id, val),
                () => DateTimeOffset.Now);
        }
        _openWindow = window;
        window.Closed += (_, _) => { if (ReferenceEquals(_openWindow, window)) _openWindow = null; };
        return window;
    }

    private static bool SavePrice(ModuleHost host, string aiId, double? value) =>
        host.ChangeSettings(settings =>
        {
            settings.Prices ??= [];
            if (value is { } v) settings.Prices[aiId] = v;
            else settings.Prices.Remove(aiId);
        });

    /// <summary>
    /// Preview window for "--preview-modulo historico": always uses fictitious synthetic data, never touches the user's
    /// real history or settings. Supports default (7 days + renewals + costs), "vazio" (no history) and "90d" (90 days).
    /// </summary>
    public override Window PreviewWindow(ModulePreview context)
    {
        var now = context.Model.Now;
        var agents = HistorySampleData.SampleAgents(now);

        if (string.Equals(context.Variant, "vazio", StringComparison.OrdinalIgnoreCase))
        {
            var (from, to) = HistoryPeriod.Range("7", now);
            var emptySnap = HistoryData.Build("7", from, to, [], agents, new Dictionary<string, double>(), now);
            return new HistoryWindow(emptySnap, agents, new Dictionary<string, double>(), fixedNow: now);
        }

        if (string.Equals(context.Variant, "90d", StringComparison.OrdinalIgnoreCase))
        {
            var (from, to) = HistoryPeriod.Range("90", now);
            var points = HistorySampleData.Generate(now, days: 95, stepMinutes: 30);
            var prices = HistorySampleData.SamplePrices();
            var snap90 = HistoryData.Build("90", from, to, points, agents, prices, now);
            return new HistoryWindow(snap90, agents, prices, fixedNow: now);
        }

        var (defFrom, defTo) = HistoryPeriod.Range("7", now);
        var samplePoints = HistorySampleData.Generate(now, days: 35, stepMinutes: 20);
        var samplePrices = HistorySampleData.SamplePrices();
        var snapshot = HistoryData.Build("7", defFrom, defTo, samplePoints, agents, samplePrices, now);
        return new HistoryWindow(snapshot, agents, samplePrices, fixedNow: now);
    }

    public override void SelfTest(ModuleChecks checks)
    {
        var realHistoryDir = Path.Combine(HostSystem.DataDirectory, "history");
        var realExistedBefore = Directory.Exists(realHistoryDir);
        var realFilesBefore = realExistedBefore ? Directory.GetFiles(realHistoryDir).OrderBy(f => f, StringComparer.Ordinal).ToArray() : [];
        var now = new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.FromHours(-3));
        var agents = HistorySampleData.SampleAgents(now);

        // 1. Brazilian formatting & parsing must stay pt-BR (comma decimal + R$) even under en-US system culture.
        CheckBrazilianLocale(checks);

        // 2. HostSystem.ReadOnly == true and host.Sample == true must both block writing without creating files.
        var roDir = Path.Combine(checks.Work, "somente-leitura");
        var roHistory = new UsageHistory(roDir);
        var roSaved = roHistory.Record([new UsageHistory.Point(now, "claude:weekly", 42)]);
        checks.Check("ReadOnly bloqueia gravação de pontos sem criar pasta",
            roSaved == 0 && !Directory.Exists(roDir),
            $"saved={roSaved}, exists={Directory.Exists(roDir)}");

        var sampleDir = Path.Combine(checks.Work, "modo-exemplo");
        var sampleSaved = 0;
        var prevRoSample = HostSystem.ReadOnly;
        try
        {
            HostSystem.ReadOnly = false;
            var sampleHost = new ModuleHost(null!, sample: true, () => new PanelModel(agents, now), _ => { }, () => { });
            sampleSaved = RecordIfLive(sampleHost, new UsageHistory(sampleDir), new PanelModel(agents, now));
        }
        finally
        {
            HostSystem.ReadOnly = prevRoSample;
        }
        checks.Check("host.Sample bloqueia gravação em OnModel sem criar pasta",
            sampleSaved == 0 && !Directory.Exists(sampleDir),
            $"saved={sampleSaved}, exists={Directory.Exists(sampleDir)}");

        // 3. Round-trip write & read via UsageHistory in checks.Work + Cycles + Costs.Lines / Costs.Totals.
        var histDir = Path.Combine(checks.Work, "history-roundtrip");
        var synthetic35 = HistorySampleData.Generate(now, days: 35, stepMinutes: 60);
        IReadOnlyList<UsageHistory.Point> reloaded;
        var prevReadOnly = HostSystem.ReadOnly;
        try
        {
            HostSystem.ReadOnly = false;
            var store = new UsageHistory(histDir);
            var written = store.Record(synthetic35);
            checks.Check("UsageHistory grava pontos sintéticos em checks.Work",
                written > 500 && Directory.GetFiles(histDir, "usage-*.jsonl").Length >= 2,
                $"gravados={written}");
            reloaded = new UsageHistory(histDir).Load(now.AddDays(-40), now.AddMinutes(1));
            checks.Check("UsageHistory relê todos os pontos gravados em ordem",
                reloaded.Count == written && reloaded[0].At <= reloaded[^1].At,
                $"lidos={reloaded.Count} de {written}");
        }
        finally
        {
            HostSystem.ReadOnly = prevReadOnly;
        }

        // Verify Cycles & Costs on the reloaded points.
        var claudeCycles = UsageHistory.Cycles(reloaded, "claude:weekly");
        var codexCycles = UsageHistory.Cycles(reloaded, "codex:weekly");
        var agSeries = UsageHistory.AntigravitySeries(agents, reloaded);
        var agCycles = UsageHistory.Cycles(UsageHistory.FilterAntigravitySeries(reloaded, agSeries), "antigravity:model");
        checks.Check("UsageHistory.Cycles detecta renovações de Claude, Codex e Antigravity",
            claudeCycles.Count >= 4 && codexCycles.Count >= 4 && agCycles.Count >= 4 &&
            claudeCycles.All(c => c.Peak >= 80) && codexCycles.All(c => c.Peak is >= 65 and <= 90) && agCycles.All(c => c.Peak is >= 50 and <= 75),
            $"claude={claudeCycles.Count}, codex={codexCycles.Count}, ag={agCycles.Count}");

        var prices = HistorySampleData.SamplePrices();
        var (costLines, monthly, waste) = HistoryData.BuildCosts(agents, reloaded, prices, now);
        var expectedMonthly = prices.Values.Sum();
        checks.Check("Costs.Lines e Costs.Totals retornam só as 3 IAs com soma e desperdício consistentes",
            costLines.Count == 3 &&
            costLines.Select(l => l.Id).SequenceEqual(["claude", "codex", "antigravity"]) &&
            costLines.All(l => !l.Credit && l.Unused is not null && l.Waste is not null) &&
            Math.Abs(monthly - expectedMonthly) < 0.01 &&
            waste > 10 && waste < monthly,
            $"linhas={costLines.Count}, mensal={HistoryFormat.Money(monthly)}, desperdício={HistoryFormat.Money(waste)}");

        // 4. Editing AppSettings.Prices via Modules.SaveSettings preserves other Prices (including Windows creative keys) and unknown JSON keys.
        CheckPricePersistence(checks);

        // 5. 90-day synthetic dataset: measure real disk load + aggregation time and prove UI thread is never blocked.
        CheckNinetyDayOffUiThread(checks, now, agents, prices);

        // 6. Interactive price edit inside HistoryWindow updates KPIs immediately and triggers save callback.
        CheckWindowPriceInteraction(checks, now, agents, reloaded, prices);

        // 7. Offscreen rendering of full, empty and 90-day windows (plus scrollable live height).
        var previewModel = checks.Sample ?? new PanelModel(agents, now);
        using (var fullPic = checks.Picture(PreviewWindow(new ModulePreview(previewModel, 1, null, null))))
            checks.Check("janela cheia desenhada em memória (> 100 cores)", checks.Colours(fullPic) > 100, $"{checks.Colours(fullPic)} cores · {fullPic.PixelSize.Width}x{fullPic.PixelSize.Height}");
        using (var emptyPic = checks.Picture(PreviewWindow(new ModulePreview(previewModel, 1, "vazio", null))))
            checks.Check("janela vazia desenhada em memória (> 100 cores)", checks.Colours(emptyPic) > 100, $"{checks.Colours(emptyPic)} cores · {emptyPic.PixelSize.Width}x{emptyPic.PixelSize.Height}");
        using (var d90Pic = checks.Picture(PreviewWindow(new ModulePreview(previewModel, 1, "90d", null))))
            checks.Check("janela 90 dias desenhada em memória (> 100 cores)", checks.Colours(d90Pic) > 100, $"{checks.Colours(d90Pic)} cores · {d90Pic.PixelSize.Width}x{d90Pic.PixelSize.Height}");

        var (sFrom, sTo) = HistoryPeriod.Range("7", now);
        var scrollSnap = HistoryData.Build("7", sFrom, sTo, reloaded, agents, prices, now);
        checks.FitsShortScreen("histórico", () => new HistoryWindow(scrollSnap, agents, prices, fixedNow: now), 700);

        // The window the menu opens asks for no height of its own: on a tall screen it shows everything, without scrolling.
        var usableBefore = KitWindow.UsableHeightOverride;
        var liveHost = new ModuleHost(null!, sample: true, () => previewModel, _ => { }, () => { });
        try
        {
            KitWindow.UsableHeightOverride = 1400;
            var tall = CreateLiveWindow(liveHost);
            tall.Show();
            Dispatcher.UIThread.RunJobs();
            checks.Check("janela do menu não impõe altura própria: em tela alta cabe inteira, sem rolar",
                tall.BodyScroll.Viewport.Height > 0 && tall.BodyScroll.Extent.Height <= tall.BodyScroll.Viewport.Height + 0.5,
                $"altura={tall.ClientSize.Height}, corpo={tall.BodyScroll.Extent.Height}/{tall.BodyScroll.Viewport.Height}");
            tall.Close();
            Dispatcher.UIThread.RunJobs();
        }
        finally { KitWindow.UsableHeightOverride = usableBefore; }
        checks.FitsShortScreen("janela aberta pelo menu", () => CreateLiveWindow(liveHost), 700);

        CheckCostTexts(checks, now, agents, prices, scrollSnap);
        CheckRenewalRule(checks);
        CheckChartShape(checks);
        CheckChartFrame(checks, now, agents, prices);

        // 8. Final safety assertion: HostSystem.DataDirectory\history was never created or modified.
        var realExistedAfter = Directory.Exists(realHistoryDir);
        var realFilesAfter = realExistedAfter ? Directory.GetFiles(realHistoryDir).OrderBy(f => f, StringComparer.Ordinal).ToArray() : [];
        checks.Check("pasta real HostSystem.DataDirectory\\history intacta",
            realExistedBefore == realExistedAfter && realFilesBefore.SequenceEqual(realFilesAfter));
    }

    /// <summary>Every note Costs.cs can write, on this screen: one line, never cut, and no Flow.</summary>
    private static void CheckCostTexts(ModuleChecks checks, DateTimeOffset now, IReadOnlyList<AgentStatus> agents,
        IReadOnlyDictionary<string, double> prices, HistorySnapshot snap)
    {
        // Antigravity in each period, with and without a group: the longest texts come from here.
        var lines = new List<Costs.Line>(HistoryData.BuildCosts(agents, [], prices, now).Lines);
        foreach (var (group, length) in new[] { ("Claude e GPT|FiveHour", 5 / 24.0), ("Claude e GPT|Weekly", 7.0), ("Claude e GPT|Monthly", 30.0), (UsageHistory.LegacyGroup, 7.0) })
            foreach (var cycles in new[] { 1, 4 })
            {
                var legacy = group == UsageHistory.LegacyGroup;
                var kind = group.EndsWith("FiveHour", StringComparison.Ordinal) ? WindowKind.FiveHour
                    : group.EndsWith("Monthly", StringComparison.Ordinal) ? WindowKind.Monthly : WindowKind.Weekly;
                var window = new LimitWindow("Janela", 0, now.AddDays(1), kind) { Group = "Claude e GPT" };
                IReadOnlyList<AgentStatus> who = legacy ? [] :
                    [new AgentStatus("antigravity", "Antigravity", ActivityState.Idle, false, "", "", new ProviderSnapshot("Antigravity", [window], now)) { AllWindows = [window] }];
                // "cycles" whole cycles, each ending at 100%, and the start of the current one.
                var points = new List<UsageHistory.Point>();
                for (var n = cycles; n >= 0; n--)
                {
                    var start = now.AddDays(-(n + 0.5) * length);
                    foreach (var (part, used) in new[] { (0.1, 3.0), (0.4, 50.0), (0.9, 100.0) })
                    {
                        if (n == 0 && part > 0.4) continue;
                        foreach (var key in new[] { "claude:weekly", "antigravity:model" })
                            points.Add(new UsageHistory.Point(start.AddDays(part * length), key, used, ResetsAt: start.AddDays(length),
                                Group: legacy || key != "antigravity:model" ? null : group));
                    }
                }
                lines.AddRange(HistoryData.BuildCosts(who, points, prices, now).Lines);
            }

        var raw = lines.Select(l => l.Note).Distinct().ToList();
        Offscreen.Start();
        // On a short screen: the scroll bar takes part of the width, the narrowest the table gets.
        var usableBefore = KitWindow.UsableHeightOverride;
        List<(string Name, string Note, double Room, double NoteHeight)> rows;
        try
        {
            KitWindow.UsableHeightOverride = 700;
            var win = new HistoryWindow(snap, agents, prices, fixedNow: now);
            win.Show();
            Dispatcher.UIThread.RunJobs();
            rows = Costs.Ais.Select(win.CostRowText).ToList();
            win.Close();
            Dispatcher.UIThread.RunJobs();
        }
        finally { KitWindow.UsableHeightOverride = usableBefore; }

        var room = rows.Min(r => r.Room);
        var widest = lines.Select(HistoryText.ServiceNote).OrderByDescending(n => Look.Width(n, 12, false)).First();
        var widestName = lines.Select(HistoryText.ServiceName).Max(n => Look.Width(n, 13.5, true));
        string[] needed = ["4 janelas de 5 h", "4 ciclos mensais", "4 semanas", "última janela", "(sem grupo)", "aproveitou bem"];
        var missing = needed.Where(n => !raw.Any(r => r.Contains(n, StringComparison.Ordinal))).ToList();
        checks.Check("custos: toda descrição possível cabe em uma linha, sem corte",
            missing.Count == 0 && room > 0 && Look.Width(widest, 12, false) <= room - 2 && widestName <= room - 2 && rows.All(r => r.NoteHeight < 20),
            string.Create(CultureInfo.InvariantCulture, $"{raw.Count} textos (faltou cobrir: {string.Join(", ", missing)}); maior '{widest}' = {Look.Width(widest, 12, false):0} de {room:0} px; maior nome {widestName:0} px; alturas {string.Join("/", rows.Select(r => r.NoteHeight))}"));
        checks.Check("custos: Flow não aparece na tela (o texto vem do Costs.cs) e Antigravity continua identificado",
            raw.Any(n => n.Contains("Flow", StringComparison.Ordinal)) &&
            lines.All(l => !(HistoryText.ServiceName(l) + HistoryText.ServiceNote(l)).Contains("Flow", StringComparison.Ordinal)) &&
            rows.All(r => !(r.Name + r.Note).Contains("Flow", StringComparison.Ordinal)) &&
            rows[2].Name == "Google AI Pro · Antigravity" && rows[2].Note.StartsWith("média de ", StringComparison.Ordinal),
            string.Join(" | ", rows.Select(r => r.Name + ": " + r.Note)));
    }

    private static void CheckRenewalRule(ModuleChecks checks)
    {
        var cases = new (double Peak, string Text, Avalonia.Media.Color Color)[]
        {
            (59, "usou 59% · sobraram 41%", Look.Dim), (69.6, "usou 70% · sobraram 30%", Look.Dim),
            (70, "usou 70% · sobraram 30%", Look.Amber), (75, "usou 75% · sobraram 25%", Look.Amber),
            (94.6, "usou 95% · sobraram 5%", Look.Amber), (95, "usou 95% · aproveitou bem", Look.Green),
            (100, "usou 100% · aproveitou bem", Look.Green),
        };
        var wrong = cases.Where(c => HistoryText.Renewal(c.Peak) != (c.Text, c.Color)).Select(c => $"{c.Peak}: {HistoryText.Renewal(c.Peak).Text}").ToList();
        checks.Check("renovações: cor e texto seguem a regra do HistoryForm (pico sem arredondar: 95 verde, 70 laranja, menos cinza)",
            wrong.Count == 0, string.Join("; ", wrong));
    }

    /// <summary>
    /// Time of one frame of the chart (drawing calls + Skia rasterising on the CPU) over ~19 thousand points: the regular
    /// weekly series, and a saw of 5-hour cycles, which breaks the line hundreds of times.
    /// </summary>
    private static void CheckChartFrame(ModuleChecks checks, DateTimeOffset now, IReadOnlyList<AgentStatus> agents, IReadOnlyDictionary<string, double> prices)
    {
        Offscreen.Start();
        var (from, to) = HistoryPeriod.Range("90", now);
        var weekly = HistorySampleData.Generate(now, days: 90, stepMinutes: 20);
        var saw = weekly.Select((p, i) => p with { Used = i / 3 % 15 * 6.5 }).ToList();
        var size = new Avalonia.Size(802, 204);
        foreach (var (name, points) in new[] { ("semanal", weekly), ("serra de 5 h", saw) })
        {
            var snap = HistoryData.Build("90", from, to, points, agents, prices, now);
            var count = snap.Series.Sum(s => s.Points.Count);
            var chart = new UsageChartControl();
            chart.Update(snap, loading: false);
            var host = new Window { Content = chart, Width = size.Width, Height = size.Height };
            try
            {
                host.Show();
                var expectedCacheBuilds = 0;
                foreach (var scale in new[] { 1.0, 1.5, 2.0 })
                {
                    Avalonia.Headless.HeadlessWindowExtensions.SetRenderScaling(host, scale);
                    chart.Measure(size);
                    chart.Arrange(new Avalonia.Rect(size));
                    using var bitmap = new Avalonia.Media.Imaging.RenderTargetBitmap(
                        new Avalonia.PixelSize((int)(size.Width * scale), (int)(size.Height * scale)), new Avalonia.Vector(96 * scale, 96 * scale));
                    var first = 0.0;
                    List<double>? times = null;
                    // Up to 3 series of 40 frames, the best median counts: the machine may be busy with something else.
                    for (var round = 0; round < 3 && (times is null || times[20] >= 16); round++)
                    {
                        var series = new List<double>();
                        for (var i = 0; i < 41; i++)
                        {
                            var sw = Stopwatch.StartNew();
                            bitmap.Render(chart);
                            var ms = sw.Elapsed.TotalMilliseconds;
                            if (i > 0) series.Add(ms); else if (round == 0) first = ms;
                        }
                        series.Sort();
                        if (times is null || series[20] < times[20]) times = series;
                    }
                    expectedCacheBuilds++;
                    var colours = checks.Colours(bitmap);
                    checks.Check(string.Create(CultureInfo.InvariantCulture,
                            $"gráfico de 90 dias {name} a {scale}x: {count} pontos, {chart.LastPaintedPoints} desenhados; quadro {times![20]:0.00} ms mediana, {times[38]:0.00} p95, {first:0.0} o primeiro (limite 16)"),
                        count >= 18_000 && chart.LastPaintedPoints > 100 && chart.LastPaintedPoints < count / 8 &&
                        chart.ShapeBuilds == 1 && chart.CacheBuilds == expectedCacheBuilds && colours > 30 && times[20] < 16,
                        string.Create(CultureInfo.InvariantCulture, $"máximo {times[^1]:0.00}, formas {chart.ShapeBuilds}, cache {chart.CacheBuilds}/{expectedCacheBuilds}, {colours} cores"));

                    // The frame above is a copy of the kept picture. The drawing itself happens once after new data, a resize or a
                    // change of scale: 16 ms at 1x, 33 ms above (the gradient by software; Debian container, 01/12/2026: up to 21 ms at 2x).
                    var (drawn, drawnLimit) = (double.MaxValue, scale > 1 ? 33.0 : 16.0);
                    for (var round = 0; round < 8 && drawn >= drawnLimit; round++)
                    {
                        var series = new List<double>();
                        for (var i = 0; i < 21; i++)
                        {
                            chart.ClearCacheForTests();
                            var sw = Stopwatch.StartNew();
                            bitmap.Render(chart);
                            series.Add(sw.Elapsed.TotalMilliseconds);
                        }
                        series.Sort();
                        drawn = Math.Min(drawn, series[10]);
                    }
                    expectedCacheBuilds = chart.CacheBuilds;
                    checks.Check(string.Create(CultureInfo.InvariantCulture, $"gráfico de 90 dias {name} a {scale}x: desenhar de novo, sem a cópia, {drawn:0.00} ms mediana (limite {drawnLimit:0})"), drawn < drawnLimit);
                }
            }
            finally
            {
                host.Close();
                Dispatcher.UIThread.RunJobs();
            }
        }
    }

    /// <summary>The drawn shape may drop points, never change the curve: every dropped point stays within 0.2 px of what is left.</summary>
    private static void CheckChartShape(ModuleChecks checks)
    {
        var full = Enumerable.Range(0, 185).Select(i => new Avalonia.Point(46 + i * 4, 100 - Math.Round(60 * Math.Sin(i / 20.0)) + (i % 37 == 0 ? 9 : 0))).ToList();
        var kept = UsageChartControl.Simplify(full, 0.2);
        var worst = 0.0;
        foreach (var p in full)
        {
            var k = Math.Clamp(kept.FindLastIndex(q => q.X <= p.X), 0, kept.Count - 2);
            var (a, b) = (kept[k], kept[k + 1]);
            worst = Math.Max(worst, Math.Abs((b.Y - a.Y) * (p.X - a.X) - (b.X - a.X) * (p.Y - a.Y)) / Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Y - a.Y) * (b.Y - a.Y)));
        }
        var straight = UsageChartControl.Simplify(Enumerable.Range(0, 185).Select(i => new Avalonia.Point(i * 4, i)).ToList(), 0.2);
        checks.Check("gráfico: a simplificação não desvia a curva mais que 0,2 px e preserva picos e pontas",
            worst <= 0.2 + 1e-9 && kept.Count < full.Count && kept[0] == full[0] && kept[^1] == full[^1] &&
            kept.Contains(full[37]) && straight.Count == 2,
            string.Create(CultureInfo.InvariantCulture, $"{full.Count} -> {kept.Count} pontos, desvio {worst:0.000} px, reta -> {straight.Count}"));
    }

    private static void CheckBrazilianLocale(ModuleChecks checks)
    {
        var previous = CultureInfo.CurrentCulture;
        var previousUi = CultureInfo.CurrentUICulture;
        try
        {
            var enUs = CultureInfo.GetCultureInfo("en-US");
            CultureInfo.CurrentCulture = enUs;
            CultureInfo.CurrentUICulture = enUs;

            var money = HistoryFormat.Money(1234.5);
            var input = HistoryFormat.PriceInput(110.5);
            var okComma = HistoryFormat.TryParsePrice("110,50", out var v1) && v1 == 110.50;
            var okThousands = HistoryFormat.TryParsePrice("R$ 1.250,75", out var v2) && v2 == 1250.75;
            var okEmpty = HistoryFormat.TryParsePrice("   ", out var v3) && v3 is null;
            var rejectDotDecimal = !HistoryFormat.TryParsePrice("110.50", out _);
            var rejectNegative = !HistoryFormat.TryParsePrice("-10,00", out _);
            var rejectGarbage = !HistoryFormat.TryParsePrice("abc", out _);

            checks.Check("formatação R$ e vírgula decimal independem do idioma do sistema (en-US)",
                money.StartsWith("R$", StringComparison.Ordinal) && money.Contains("1.234,50", StringComparison.Ordinal) && input == "110,50",
                $"money='{money}', input='{input}'");
            checks.Check("leitura de preços aceita vírgula/milhar BR e rejeita ponto decimal ambíguo ou texto inválido",
                okComma && okThousands && okEmpty && rejectDotDecimal && rejectNegative && rejectGarbage,
                $"comma={okComma}, thousands={okThousands}, empty={okEmpty}, rejectDot={rejectDotDecimal}");
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
            CultureInfo.CurrentUICulture = previousUi;
        }
    }

    private static void CheckPricePersistence(ModuleChecks checks)
    {
        var settingsPath = Path.Combine(checks.Work, "settings-prices.json");
        File.WriteAllText(settingsPath,
            """{"ChaveWindowsFutura":99,"Prices":{"codex":120.0,"magnific":199.9}}""",
            new UTF8Encoding(false));

        var loaded = Modules.LoadSettings(settingsPath);
        loaded.Prices["claude"] = 110.50;
        var saved = Modules.SaveSettings(loaded, null, settingsPath);

        var raw = JsonNode.Parse(File.ReadAllText(settingsPath))!.AsObject();
        var reread = Modules.LoadSettings(settingsPath);
        checks.Check("editar Prices preserva outros preços (inclusive Criativos) e chaves desconhecidas",
            saved &&
            raw["ChaveWindowsFutura"]?.GetValue<int>() == 99 &&
            Math.Abs(reread.Prices.GetValueOrDefault("claude") - 110.50) < 0.001 &&
            Math.Abs(reread.Prices.GetValueOrDefault("codex") - 120.0) < 0.001 &&
            Math.Abs(reread.Prices.GetValueOrDefault("magnific") - 199.9) < 0.001,
            $"saved={saved}, keys={string.Join(",", reread.Prices.Keys)}");
    }

    private static void CheckNinetyDayOffUiThread(
        ModuleChecks checks,
        DateTimeOffset now,
        IReadOnlyList<AgentStatus> agents,
        IReadOnlyDictionary<string, double> prices)
    {
        var dir90 = Path.Combine(checks.Work, "history-90d");
        // 90 days at 20-min intervals across 3 series = ~19,440 points across 3–4 monthly JSONL files.
        // Recorded in chunks under PendingMax (4000), as happens incrementally in live runs.
        var dataset90 = HistorySampleData.Generate(now, days: 90, stepMinutes: 20);
        var prevReadOnly = HostSystem.ReadOnly;
        var saved90 = 0;
        try
        {
            HostSystem.ReadOnly = false;
            var writer = new UsageHistory(dir90);
            foreach (var chunk in dataset90.Chunk(1500))
                saved90 += writer.Record(chunk);
            checks.Check("massa sintética de 90 dias gravada em arquivos mensais (>= 18.000 pontos)",
                saved90 >= 18_000 && Directory.GetFiles(dir90, "usage-*.jsonl").Length >= 3,
                $"pontos={saved90}, arquivos={Directory.GetFiles(dir90, "usage-*.jsonl").Length}");
        }
        finally
        {
            HostSystem.ReadOnly = prevReadOnly;
        }

        // Measure pure background disk load + aggregation time for 90 days.
        var reader = new UsageHistory(dir90);
        var (from90, to90) = HistoryPeriod.Range("90", now);
        var swLoad = Stopwatch.StartNew();
        var loaded90 = reader.Load(from90.AddDays(-35), to90.AddMinutes(1));
        var loadMs = swLoad.Elapsed.TotalMilliseconds;
        var swBuild = Stopwatch.StartNew();
        var built90 = HistoryData.Build("90", from90, to90, loaded90, agents, prices, now);
        var buildMs = swBuild.Elapsed.TotalMilliseconds;
        checks.Check(string.Create(CultureInfo.InvariantCulture,
                $"90 dias ({loaded90.Count} pts): leitura {loadMs:0.0} ms + agregação {buildMs:0.0} ms (< 5000 ms)"),
            loaded90.Count >= 18_000 && built90.Renewals.Count >= 20 && (loadMs + buildMs) < 5000,
            $"pts={loaded90.Count}, renovações={built90.Renewals.Count}, load={loadMs:0.0}ms, build={buildMs:0.0}ms");

        // Prove HistoryWindow runs Load off the UI thread and does not stall the UI thread on 90 days.
        Offscreen.Start();
        var uiThreadId = Environment.CurrentManagedThreadId;
        var loadThreadIds = new List<int>();
        var gate = new ManualResetEventSlim(false);
        var win = new HistoryWindow(
            (a, b) =>
            {
                lock (loadThreadIds) loadThreadIds.Add(Environment.CurrentManagedThreadId);
                gate.Wait(TimeSpan.FromSeconds(5));
                return reader.Load(a, b);
            },
            () => agents,
            prices,
            (_, _) => true,
            () => now,
            initialPeriod: "7");
        var snapshotBeforeRelease = win.CurrentSnapshot;
        gate.Set();
        win.CurrentLoadTask.Wait(TimeSpan.FromSeconds(10));
        Dispatcher.UIThread.RunJobs();

        // Now measure UI-thread call time for switching to 90 days while the worker is blocked on the gate.
        gate.Reset();
        var swUi = Stopwatch.StartNew();
        win.RequestPeriod("90");
        var uiReturnMs = swUi.Elapsed.TotalMilliseconds;
        gate.Set();
        var completed = win.CurrentLoadTask.Wait(TimeSpan.FromSeconds(10));
        Dispatcher.UIThread.RunJobs();
        var finalSnap = win.CurrentSnapshot;

        // Also test generation guard: slow 90d load followed immediately by fast 7d load must settle on 7d.
        win.RequestPeriod("90");
        win.RequestPeriod("7");
        var completedSwitch = win.CurrentLoadTask.Wait(TimeSpan.FromSeconds(10));
        Dispatcher.UIThread.RunJobs();
        var afterSwitch = win.CurrentSnapshot;
        win.Close();
        Dispatcher.UIThread.RunJobs();

        bool allLoadsOffUi;
        int workerCount;
        lock (loadThreadIds)
        {
            workerCount = loadThreadIds.Count;
            allLoadsOffUi = workerCount >= 2 && loadThreadIds.All(id => id != uiThreadId);
        }

        checks.Check(string.Create(CultureInfo.InvariantCulture,
                $"leitura de 90 dias roda fora da thread da tela (UI retornou em {uiReturnMs:0.0} ms)"),
            snapshotBeforeRelease is null &&
            allLoadsOffUi &&
            completed &&
            finalSnap is { PeriodId: "90", RawPoints.Count: >= 18_000 } &&
            uiReturnMs < 50,
            $"uiThread={uiThreadId}, workers={workerCount}, uiMs={uiReturnMs:0.0}, pts={finalSnap?.RawPoints.Count ?? 0}");

        checks.Check("troca rápida de período (90d -> 7d) descarta carga obsoleta e aplica 7d",
            completedSwitch && afterSwitch is { PeriodId: "7" },
            $"period={afterSwitch?.PeriodId ?? "null"}");
    }

    private static void CheckWindowPriceInteraction(
        ModuleChecks checks,
        DateTimeOffset now,
        IReadOnlyList<AgentStatus> agents,
        IReadOnlyList<UsageHistory.Point> points,
        IReadOnlyDictionary<string, double> prices)
    {
        Offscreen.Start();
        var savedEvents = new List<(string Id, double? Value)>();
        var (from, to) = HistoryPeriod.Range("7", now);
        var snap = HistoryData.Build("7", from, to, points, agents, prices, now);
        var win = new HistoryWindow(snap, agents, prices, (id, val) => { savedEvents.Add((id, val)); return true; }, now);
        try
        {
            var box = win.PriceBox("claude");
            var beforeTotal = win.MonthlyTotalText;
            if (box is not null) box.Text = "250,00";
            Dispatcher.UIThread.RunJobs();
            var afterValid = win.MonthlyTotalText;
            var countAfterValid = savedEvents.Count;

            // Typing invalid text must NOT call savePrice or overwrite the saved total.
            if (box is not null) box.Text = "250.50";
            Dispatcher.UIThread.RunJobs();
            var countAfterInvalid = savedEvents.Count;

            checks.Check("editar preço na janela recalcula totais em R$ e ignora entrada inválida",
                box is not null &&
                beforeTotal != afterValid &&
                afterValid.Contains("466,90", StringComparison.Ordinal) &&
                savedEvents.Any(e => e.Id == "claude" && e.Value == 250.0) &&
                countAfterInvalid == countAfterValid,
                $"antes='{beforeTotal}', depois='{afterValid}', saves={countAfterValid}->{countAfterInvalid}");
        }
        finally
        {
            win.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }
}
