using System.Drawing;
using System.Reflection;
using System.Windows.Forms;

namespace AIUsageMonitor;

/// <summary>Exercises the real painted-card input routing and layout with synthetic quota readings.</summary>
internal static class CreditsUiChecks
{
    public static string Run()
    {
        var log = new List<string>();
        void Check(string label, bool condition)
        {
            log.Add($"{(condition ? "PASS" : "FAIL")} {label}");
        }
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var formType = typeof(MonitorForm);
        var savedCredits = CreditChoice.Selected;
        var savedModels = ModelChoice.Selected;
        try
        {
            using var form = new MonitorForm();
            var now = DateTimeOffset.Now;
            AgentStatus Original(string id, string name) => new(id, name, ActivityState.Idle, false,
                "Simulação", "Teste", new ProviderSnapshot(name,
                    [new LimitWindow("Semanal", 20, now.AddDays(3), WindowKind.Weekly)], now));
            AgentStatus Creative(bool connected) => new("creative", "Criativos", connected ? ActivityState.Idle : ActivityState.Unknown,
                false, "Monitoramento de créditos", "Teste", connected
                    ? new ProviderSnapshot("Magnific", [new LimitWindow("Mensal", 30, now.AddDays(15), WindowKind.Monthly)
                        { StartsAt = now.AddDays(-15) }], now, Note: "700 créditos disponíveis · 1.000 por ciclo · 300 usados")
                    : ProviderSnapshot.Unavailable("Magnific", "Conecte a conta"));
            void Show(bool connected) => form.ShowData([Original("codex", "Codex e Work"), Original("claude", "Claude Code"),
                Original("antigravity", "Antigravity"), Creative(connected)]);
            RectangleF Card(int index) => (RectangleF)formType.GetMethod("CardRect", hidden)!.Invoke(form, [index])!;
            float Scale() => (float)formType.GetField("_scale", hidden)!.GetValue(form)!;
            Point ClientPoint(RectangleF card, float horizontal = .5f) => new(
                (int)Math.Round((card.X + card.Width * horizontal) * Scale()),
                (int)Math.Round((card.Y + card.Height * .5f) * Scale()));
            void Mouse(string method, MouseButtons button, Point point, int delta = 0) =>
                formType.GetMethod(method, hidden)!.Invoke(form, [new MouseEventArgs(button, 1, point.X, point.Y, delta)]);
            var requests = 0;
            form.CreditsSettingsRequested += () => requests++;
            CreditChoice.Selected = "magnific";
            ModelChoice.Selected = "keep-antigravity-selection";
            Show(false);
            var creativePoint = ClientPoint(Card(3));
            Mouse("OnMouseWheel", MouseButtons.None, creativePoint, -120);
            Check("wheel on unconnected creative card selects Higgsfield", CreditChoice.Selected == "higgsfield");
            Check("creative wheel leaves Antigravity selection unchanged", ModelChoice.Selected == "keep-antigravity-selection");
            Mouse("OnMouseWheel", MouseButtons.None, creativePoint, 120);
            Check("reverse wheel on unconnected card selects Magnific", CreditChoice.Selected == "magnific");
            Mouse("OnMouseWheel", MouseButtons.None, ClientPoint(Card(0)), -120);
            Check("wheel over original Codex card leaves creative selection unchanged", CreditChoice.Selected == "magnific");
            Mouse("OnMouseUp", MouseButtons.Left, creativePoint);
            Check("left click without monthly data opens connection settings", requests == 1);
            Check("connection click does not switch provider", CreditChoice.Selected == "magnific");

            Show(true);
            creativePoint = ClientPoint(Card(3));
            Mouse("OnMouseUp", MouseButtons.Right, creativePoint);
            Check("right click with connected monthly data opens settings", requests == 2);
            Check("right click preserves selected provider", CreditChoice.Selected == "magnific");
            Mouse("OnMouseUp", MouseButtons.Left, ClientPoint(Card(3), .75f));
            Check("connected card right-half click selects next provider", CreditChoice.Selected == "higgsfield" && requests == 2);
            Mouse("OnMouseUp", MouseButtons.Left, ClientPoint(Card(3), .25f));
            Check("connected card left-half click selects previous provider", CreditChoice.Selected == "magnific");
            Mouse("OnMouseUp", MouseButtons.Right, ClientPoint(Card(1)));
            Check("right click on Claude card does not open credit settings", requests == 2);

            var cards = Enumerable.Range(0, 4).Select(Card).ToArray();
            var totalHeight = (int)formType.GetProperty("TotalHeight", hidden)!.GetValue(form)!;
            var logicalWidth = (int)formType.GetProperty("LogicalWidth", hidden)!.GetValue(form)!;
            Check("all four cards lie inside logical panel bounds", cards.All(r => r.X >= 0 && r.Y >= 0 && r.Right < logicalWidth && r.Bottom < totalHeight));
            Check("four card rectangles never overlap", Enumerable.Range(0, 4).All(i => Enumerable.Range(i + 1, 3 - i).All(j => !cards[i].IntersectsWith(cards[j]))));
            Check("one card row keeps readable widths and heights", cards.All(r => r.Width >= 270 && r.Height >= 240 && r.Top == cards[0].Top) &&
                Enumerable.Range(1, 3).All(i => cards[i].Left > cards[i - 1].Right));
            Check("browser office actions are absent from the monitor", formType.GetEvent("Qg3dRequested") is null && formType.GetEvent("Office2dRequested") is null);
            Check("browser office buttons are absent from the header", formType.GetProperty("Qg3dRect", hidden) is null && formType.GetProperty("Office2dRect", hidden) is null);
            Check("DPI-adjusted form fits the primary working area", form.ClientSize.Width <= Screen.PrimaryScreen!.WorkingArea.Width - 23 && form.ClientSize.Height <= Screen.PrimaryScreen.WorkingArea.Height - 23);
            Check("monthly card still uses original voxel scenery when artwork exists", VoxelOffice.Supports([
                Original("codex", "Codex"), Original("claude", "Claude"), Original("antigravity", "Antigravity"), Creative(true)]) ==
                VoxelOffice.Supports([Original("codex", "Codex"), Original("claude", "Claude"), Original("antigravity", "Antigravity")]));
            using var snapshot = form.Snapshot(40);
            Check("snapshot includes both complete card rows", snapshot.Width == (int)Math.Ceiling(logicalWidth * .8f) && snapshot.Height == (int)Math.Ceiling(totalHeight * .8f));
            var details = (string)formType.GetMethod("Details", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, [Creative(true)])!;
            Check("monthly tooltip contains spending, credit balance, pace and forecast", details.Contains("Mensal: 30%") && details.Contains("700 créditos") && details.Contains("ritmo:") && details.Contains("nesse ritmo sobram"));
        }
        catch (Exception exception)
        {
            var cause = exception is TargetInvocationException { InnerException: { } inner } ? inner : exception;
            log.Add($"FAIL UI check raised {cause.GetType().Name}: {cause.Message}");
        }
        finally
        {
            CreditChoice.Selected = savedCredits;
            ModelChoice.Selected = savedModels;
        }
        Guarded(log, "credits dialog", () => DialogChecks(log));
        // The agent awaits without a captured context: run it off the UI thread so blocking here cannot deadlock.
        Guarded(log, "credits agent", () => Task.Run(() => AgentChecks(log)).GetAwaiter().GetResult());
        CreditChoice.Selected = savedCredits;
        return string.Join(Environment.NewLine, log);
    }

    private static void Guarded(List<string> log, string label, Action run)
    {
        try { run(); }
        catch (Exception exception)
        {
            var cause = exception is TargetInvocationException { InnerException: { } inner } ? inner : exception;
            var where = cause.StackTrace?.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Contains("AIUsageMonitor")) ?? "";
            lock (log) log.Add($"FAIL {label} raised {cause.GetType().Name}: {cause.Message} {where}");
        }
    }

    private static string TestRoot(string name)
    {
        var path = Path.Combine(Path.GetTempPath(), "QuotaDesk-teste-creditos", name);
        Directory.CreateDirectory(path);
        return path;
    }

    /// <summary>The window: one action per state, only the fields each service uses, keyboard, margins at 100% and 150%.</summary>
    private static void DialogChecks(List<string> log)
    {
        void Check(string label, bool condition) => log.Add($"{(condition ? "PASS" : "FAIL")} {label}");
        // An empty folder of its own: no key, no connection, no page reading (never the user's data).
        using var agent = new CreativeCreditsAgent(TestRoot("vazio"), poll: false);
        CreditsDialog Open(float scale)
        {
            CreditsDialog.ForcedScale = scale;
            var dialog = new CreditsDialog(agent, _ => { }) { StartPosition = FormStartPosition.Manual, Location = new Point(-8000, -8000), ShowInTaskbar = false };
            dialog.Show();
            Application.DoEvents();
            return dialog;
        }
        try
        {
            using (var d = Open(1f))
            {
                Check("credits dialog is the app's dark window", d is DarkForm && d.FormBorderStyle == FormBorderStyle.None);
                Check("credits dialog lists every service", d.ListedIds.Count == CreditChoice.All.Count && CreditChoice.All.All(d.ListedIds.Contains));
                d.SelectService("magnific");
                var m = d.Describe();
                Check("Magnific without connection offers only Conectar conta", m.Primary == "Conectar conta" && m.Others.Length == 0);
                Check("Magnific without connection is listed as Desconectado", d.ListState("magnific").Text == "Desconectado");
                d.SelectService("elevenlabs");
                var e = d.Describe();
                Check("ElevenLabs without key: Colar chave…, no key box yet", e.Primary == "Colar chave…" && !e.KeyField && d.ListState("elevenlabs").Text == "Sem chave");
                d.ClickPrimary();
                e = d.Describe();
                Check("Colar chave… opens the key box and the check becomes the action", e.KeyField && e.Primary == "Conferir e salvar" && e.CycleFields.Length == 0);
                d.SelectService("flow");
                var f = d.Describe();
                Check("Flow without reading: Abrir na Central and Sem leitura", f.Primary == "Abrir na Central" && d.ListState("flow").Text == "Sem leitura" && !f.KeyField);
                d.OpenPanels(false, true);
                Check("Flow cycle shows only the allowance", d.Describe().CycleFields.SequenceEqual(new[] { "franquia" }));
                d.SelectService("suno");
                d.OpenPanels(false, true);
                Check("page cycle: allowance, dates and repeat, no wallet switch", d.Describe().CycleFields.SequenceEqual(new[] { "franquia", "início", "renovação", "repetir" }));
                d.SelectService("magnific");
                d.OpenPanels(false, true);
                Check("connection cycle includes the wallet switch", d.Describe().CycleFields.Contains("sem extras"));
                d.OpenPanels(false, false);
                Check("closed cycle shows no fields", d.Describe().CycleFields.Length == 0);

                d.SelectService("magnific");
                var ids = d.ListedIds;
                d.ListKey(Keys.Down);
                Check("down arrow moves to the next service", d.SelectedId == ids[ids.ToList().IndexOf("magnific") + 1]);
                d.ListKey(Keys.Up);
                Check("up arrow moves back", d.SelectedId == "magnific");
                d.ListKey(Keys.End);
                Check("End goes to the last service", d.SelectedId == ids[^1]);
                d.ListKey(Keys.Home);
                Check("Home goes to the first service", d.SelectedId == ids[0]);

                // no longer above everything, can be put away, and reopening it brings it back.
                Check("credits dialog does not force itself on top", !d.TopMost);
                var bar = (TitleBar)typeof(DarkForm).GetProperty("Bar", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(d)!;
                Check("title bar has the minimize button", bar.MinimizeClick is not null);
                bar.MinimizeClick?.Invoke();
                Application.DoEvents();
                Check("minimize button minimizes the window", d.WindowState == FormWindowState.Minimized);
                MonitorContext.BringWindowToFront(d);
                Application.DoEvents();
                Check("bringing it to front restores the minimized window", d.WindowState == FormWindowState.Normal && d.Visible);
                d.Hide();
                MonitorContext.BringWindowToFront(d);
                Application.DoEvents();
                Check("bringing it to front shows a hidden window", d.Visible);

                d.PressKey(Keys.Escape);
                Check("Esc closes the window", !d.Visible);
            }

            agent.ConnectedOverride = _ => true;
            using (var d = Open(1f))
            {
                d.SelectService("magnific");
                var m = d.Describe();
                Check("authorized Magnific: Consultar saldo, with Desconectar… aside", m.Primary == "Consultar saldo" && m.Others.SequenceEqual(new[] { "Desconectar…" }));
                Check("authorized Magnific is listed as Conectado", d.ListState("magnific").Text == "Conectado");
                d.Close();
            }
            agent.ConnectedOverride = null;

            foreach (var scale in new[] { 1f, 1.5f })
            {
                using var d = Open(scale);
                foreach (var (id, key, cycle) in new[] { ("magnific", false, false), ("magnific", false, true), ("elevenlabs", false, false), ("elevenlabs", true, false),
                             ("flow", false, false), ("flow", false, true), ("suno", false, true), ("heygen", false, false) })
                {
                    d.SelectService(id);
                    d.OpenPanels(key, cycle);
                    Application.DoEvents();
                    var problems = d.LayoutProblems();
                    Check($"layout {id}{(key ? " chave" : "")}{(cycle ? " ciclo" : "")} {(int)(scale * 100)}%" + (problems.Count == 0 ? "" : ": " + string.Join("; ", problems)), problems.Count == 0);
                }
                d.Close();
            }

            // Item 27: hiding the currently selected service reverts cleanly on Save failure, then saves once across
            // checkbox, card, Settings combo, and survives reopening from disk.
            var savedShownSetting = CreditChoice.ShownSetting;
            var savedPersist = CreditChoice.Persist;
            var savedSelected = CreditChoice.Selected;
            var item27Dir = TestRoot("item27-" + Guid.NewGuid().ToString("N")[..6]);
            var settingsPath = Path.Combine(item27Dir, "settings.json");
            try
            {
                CreditChoice.LoadShown(["magnific", "higgsfield", "heygen"]);
                CreditChoice.Selected = "heygen";
                var settings = AppSettings.Load(settingsPath);
                settings.CreativeServices = CreditChoice.ShownSetting;
                settings.CreativeProvider = CreditChoice.Selected;
                settings.Save();

                using var panel = new MonitorForm { StartPosition = FormStartPosition.Manual, Location = new Point(-8000, -8000), ShowInTaskbar = false };
                var tNow = DateTimeOffset.Now;
                void PushPanel()
                {
                    var shown = CreditChoice.Options.Select(id => (id, new ProviderSnapshot(CreditChoice.Name(id),
                        [new LimitWindow("Mensal", 10, tNow.AddDays(10), WindowKind.Monthly)], tNow), true)).ToList();
                    var cur = shown.First(s => s.id == CreditChoice.Selected).Item2;
                    var creativeAgent = new AgentStatus("creative", "Criativos", ActivityState.Idle, false, "", "", cur) { Services = shown };
                    panel.ShowData([creativeAgent]);
                }
                var cardUpdates = 0;
                void RefreshCard() { cardUpdates++; PushPanel(); }
                void OnChanged() => MonitorContext.ApplyCreditSelectionChanged(settings, RefreshCard);
                void OnShownChanged() => RefreshCard();

                using var settingsForm = new SettingsForm(new SettingsHost
                {
                    Settings = settings,
                    GetTopMost = () => false,
                    SetTopMost = _ => { },
                    SetSideDock = _ => { },
                    SetCloseOnClickOutside = _ => { },
                    SetWeather = _ => { },
                    ChooseCity = () => Task.CompletedTask,
                    Refresh = () => { },
                    OpenCredits = () => { },
                    TestNotification = () => { },
                    AppearanceChanged = RefreshCard,
                    HidePanel = () => { },
                    Exit = () => { }
                })
                {
                    StartPosition = FormStartPosition.Manual, Location = new Point(-8000, -8000), ShowInTaskbar = false
                };
                settingsForm.Show();
                settingsForm.ShowTab("Provedores");
                Application.DoEvents();
                PushPanel();
                var settingsBar = (TitleBar)typeof(DarkForm).GetProperty("Bar", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(settingsForm)!;
                Check("settings window does not force itself on top and can be minimized", !settingsForm.TopMost && settingsBar.MinimizeClick is not null);

                var allowSave = false;
                var saveCount = 0;
                AppSettings.SaveOverrideForTests = s => { saveCount++; return allowSave; };
                CreditChoice.Persist = () => MonitorContext.PersistCreditChoice(settings);
                CreditChoice.Changed += OnChanged;
                CreditChoice.ShownChanged += OnShownChanged;
                try
                {
                    using (var d = Open(1f))
                    {
                        d.SelectService("heygen");
                        d.SetShownForTests(false);
                        Application.DoEvents();
                        var comboFail = settingsForm.FindCreditComboForTests();
                        Check("item 27: falha ao salvar reverte checkbox, seleção, combo e cartão",
                            d.ShownChecked && CreditChoice.Selected == "heygen" && CreditChoice.IsShown("heygen") &&
                            settings.CreativeProvider == "heygen" && comboFail?.SelectedItem?.ToString() == "HeyGen" && cardUpdates == 0);

                        allowSave = true;
                        saveCount = 0;
                        cardUpdates = 0;
                        d.SetShownForTests(false);
                        Application.DoEvents();
                        var comboOk = settingsForm.FindCreditComboForTests();
                        Check("item 27: esconder selecionado grava uma só vez e atualiza checkbox, cartão e combo",
                            saveCount == 1 && !d.ShownChecked && CreditChoice.Selected == "magnific" && !CreditChoice.IsShown("heygen") &&
                            cardUpdates == 1 && comboOk?.SelectedItem?.ToString() == "Magnific" &&
                            comboOk.Items.Cast<object>().All(it => it?.ToString() != "HeyGen"));
                        d.Close();
                    }

                    AppSettings.SaveOverrideForTests = null;
                    var reloaded = AppSettings.Load(settingsPath);
                    CreditChoice.LoadShown(reloaded.CreativeServices);
                    CreditChoice.Selected = CreditChoice.Options.Contains(reloaded.CreativeProvider) ? reloaded.CreativeProvider! : CreditChoice.Options[0];
                    using (var reopened = Open(1f))
                    {
                        reopened.SelectService("heygen");
                        Check("item 27: reabrir mantém o serviço oculto e a nova seleção persistida",
                            !reopened.ShownChecked && CreditChoice.Selected == "magnific" && !CreditChoice.IsShown("heygen"));
                        reopened.Close();
                    }
                }
                finally
                {
                    AppSettings.SaveOverrideForTests = null;
                    CreditChoice.Changed -= OnChanged;
                    CreditChoice.ShownChanged -= OnShownChanged;
                }
            }
            finally
            {
                CreditChoice.Persist = savedPersist;
                CreditChoice.LoadShown(savedShownSetting);
                CreditChoice.Selected = savedSelected;
            }
        }
        finally { CreditsDialog.ForcedScale = null; }
    }

    /// <summary>
    /// Item 2 of the review: a new key is checked before it replaces the saved one, a query asks only the chosen
    /// service and says when one is already running, and a failure keeps the last reading. No network: the reader is simulated.
    /// </summary>
    private static async Task AgentChecks(List<string> log)
    {
        void Check(string label, bool condition) { lock (log) log.Add($"{(condition ? "PASS" : "FAIL")} {label}"); }
        var root = TestRoot("chave");
        using var agent = new CreativeCreditsAgent(root, poll: false);
        const string id = "elevenlabs";
        const string oldKey = "sk_teste_antiga_0123456789";
        const string newKey = "sk_teste_nova_9876543210";
        ApiKeyStore.Save(root, id, oldKey);
        var calls = 0;
        CreditBalanceFacts Facts(double available) => new(available, 1000, 1000 - available, "creator", false, DateTimeOffset.Now.AddDays(-10), DateTimeOffset.Now.AddDays(20));

        agent.ReadKeyOverride = (_, _) => { calls++; throw new CreditConnectionException("O ElevenLabs recusou a chave."); };
        var refused = false;
        try { await agent.SaveApiKeyAsync(id, newKey, CancellationToken.None); } catch (CreditConnectionException) { refused = true; }
        Check("refused key is reported", refused);
        Check("refused key keeps the saved one", ApiKeyStore.Load(root, id) == oldKey);

        agent.ReadKeyOverride = (_, _) => { calls++; throw new HttpRequestException("sem rede"); };
        var offline = false;
        try { await agent.SaveApiKeyAsync(id, newKey, CancellationToken.None); } catch (CreditConnectionException) { offline = true; }
        Check("key that cannot be checked is reported, never 'saved'", offline);
        Check("key that cannot be checked keeps the saved one", ApiKeyStore.Load(root, id) == oldKey);

        agent.ReadKeyOverride = (key, _) => { calls++; return Task.FromResult(Facts(key == newKey ? 500 : 1)); };
        await agent.SaveApiKeyAsync(id, newKey, CancellationToken.None);
        Check("accepted key replaces the saved one", ApiKeyStore.Load(root, id) == newKey);
        Check("accepted key brings the new account's balance", agent.Snapshot(id, DateTimeOffset.Now).Credits?.Available == 500 && agent.Check(id).OkAt is not null);

        var gate = new TaskCompletionSource<CreditBalanceFacts>(TaskCreationOptions.RunContinuationsAsynchronously);
        calls = 0;
        agent.ReadKeyOverride = (_, _) => { calls++; return gate.Task; };
        var first = agent.RefreshOneAsync(id, CancellationToken.None);
        Check("a query shows as running", agent.Check(id).Running);
        var second = await agent.RefreshOneAsync(id, CancellationToken.None);
        Check("a second query of the same service says it is already running", second == CreditRefreshResult.AlreadyRunning);
        gate.SetResult(Facts(400));
        Check("the running query finishes as updated", await first == CreditRefreshResult.Updated && !agent.Check(id).Running);
        Check("only the chosen service was read, once", calls == 1);
        Check("the query updates the balance", agent.Snapshot(id, DateTimeOffset.Now).Credits?.Available == 400);

        agent.ReadKeyOverride = (_, _) => throw new HttpRequestException("sem rede");
        var failed = await agent.RefreshOneAsync(id, CancellationToken.None);
        var check = agent.Check(id);
        Check("a failed query is reported with time and reason", failed == CreditRefreshResult.Failed && check.LastFailed && check.FailedAt is not null && !string.IsNullOrWhiteSpace(check.Reason));
        Check("a failed query keeps the last reading", agent.Snapshot(id, DateTimeOffset.Now).Credits?.Available == 400);

        agent.ReadKeyOverride = async (_, token) => { await Task.Delay(Timeout.Infinite, token); return Facts(0); };
        using (var timeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(200)))
        {
            var slow = await agent.RefreshOneAsync(id, timeout.Token);
            Check("a query that times out is a failure, not a silent ok", slow == CreditRefreshResult.Failed && agent.Check(id).LastFailed && !agent.Check(id).Running);
        }
        Check("a service without connection is not queried", await agent.RefreshOneAsync("magnific", CancellationToken.None) == CreditRefreshResult.NotAvailable);
        agent.ReadKeyOverride = null;
    }
}
