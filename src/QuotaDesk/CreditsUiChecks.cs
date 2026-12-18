using System.Drawing;
using System.Reflection;
using System.Windows.Forms;

namespace AIUsageMonitor;

/// <summary>Exercises the real painted-card input routing and layout with synthetic quota readings.</summary>
internal static class CreditsUiChecks
{
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);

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
        Guarded(log, "input mask", () => MaskChecks(log));
        Guarded(log, "cycle fields", () => CycleFieldChecks(log));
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

    // Windows clamps Form bounds to the physical desktop, even off screen. Exercise the
    // actual controls and their original docking order at a known client size inside it.
    private static Control TestDesktop(CreditsDialog dialog, float scale)
    {
        var expected = new Size((int)Math.Round(820 * scale), (int)Math.Round(682 * scale));
        if (dialog.ClientSize == expected) return dialog;
        var controls = dialog.Controls.Cast<Control>().ToArray();
        var surface = new Panel { Padding = dialog.Padding, ClientSize = expected, TabStop = false };
        dialog.SuspendLayout();
        surface.SuspendLayout();
        dialog.Controls.Add(surface);
        surface.Controls.AddRange(controls);
        for (int i = 0; i < controls.Length; i++) surface.Controls.SetChildIndex(controls[i], i);
        surface.ResumeLayout(true);
        dialog.ResumeLayout(true);
        dialog.RefreshChrome();
        surface.PerformLayout();
        Application.DoEvents();
        return surface;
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

            var compactScale = CreditsDialog.FitScale(1.5f, new Size(1024, 728));
            Check("Créditos: escala integral em tela grande e colunas dentro de 1024x728",
                CreditsDialog.FitScale(1.5f, new Size(1920, 1080)) == 1.5f &&
                compactScale >= 1 && compactScale * 820 <= 1024 && compactScale * 682 <= 728);
            foreach (var scale in new[] { 1f, compactScale, 1.5f })
            {
                using var d = Open(scale);
                var surface = TestDesktop(d, scale);
                Check($"Créditos: área de teste em {scale:P0}, obtida {surface.ClientSize}",
                    surface.ClientSize == new Size((int)Math.Round(820 * scale), (int)Math.Round(682 * scale)));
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

            // Hiding the currently selected service reverts cleanly on Save failure, then saves once across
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
                var originalStyle = (Theme.Modern, settings.PanelStyle);
                try
                {
                    foreach (var modern in new[] { true, false, true })
                    {
                        Theme.Modern = modern;
                        settings.PanelStyle = modern ? "modern" : null;
                        settingsForm.RefreshChrome();
                        settingsForm.ShowTab("Aparência");
                        Application.DoEvents();
                        var swatches = settingsForm.Controls.OfType<Panel>().SelectMany(p => p.Controls.OfType<Panel>())
                            .SelectMany(p => p.Controls.OfType<DarkButton>()).Count(b => b.Swatch is not null);
                        Check("tema ao vivo: escolhas de cor só no Moderno", swatches == (modern ? 2 : 0));
                        Check("tema ao vivo: fonte e superfície", settingsForm.BackColor == DarkForm.Surface &&
                            (!modern || settingsForm.Font.FontFamily.Name == "Segoe UI"));
                    }
                }
                finally
                {
                    (Theme.Modern, settings.PanelStyle) = originalStyle;
                    settingsForm.RefreshChrome();
                }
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
                        Check("Falha ao salvar reverte checkbox, seleção, combo e cartão",
                            d.ShownChecked && CreditChoice.Selected == "heygen" && CreditChoice.IsShown("heygen") &&
                            settings.CreativeProvider == "heygen" && comboFail?.SelectedItem?.ToString() == "HeyGen" && cardUpdates == 0);

                        allowSave = true;
                        saveCount = 0;
                        cardUpdates = 0;
                        d.SetShownForTests(false);
                        Application.DoEvents();
                        var comboOk = settingsForm.FindCreditComboForTests();
                        Check("Esconder selecionado grava uma só vez e atualiza checkbox, cartão e combo",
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
                        Check("Reabrir mantém o serviço oculto e a nova seleção persistida",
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
    /// The input mask (InputMask), key by key on real TextBoxes: typing, pasting, Backspace and Delete over the
    /// separators, the caret in the middle, Ctrl+A and Ctrl+Z, empty fields, two-digit years and impossible dates; and the
    /// values already saved, which must come out of the mask unchanged.
    /// </summary>
    private static void MaskChecks(List<string> log)
    {
        void Check(string label, bool condition) => log.Add($"{(condition ? "PASS" : "FAIL")} máscara: {label}");
        string F(MaskKind k, string raw, MaskOptions o = MaskOptions.None) => InputMask.Format(k, raw, raw.Length, o).Text;
        using var host = new Form { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(-8000, -8000) };
        _ = host.Handle;
        InputMask.TestFocus = true;
        try
        {
            TextBox Box(MaskKind kind, MaskOptions options = MaskOptions.None, double? max = null, string text = "")
            {
                var b = new TextBox { Text = text };
                host.Controls.Add(b);
                _ = b.Handle;
                InputMask.Attach(b, kind, options, max);
                return b;
            }
            List<string> Type(TextBox b, string keys)
            {
                var seen = new List<string>();
                foreach (var c in keys) { InputMask.TypeForTests(b, c.ToString()); seen.Add(b.Text); }
                return seen;
            }
            void Caret(TextBox b, int at) => b.Select(at, 0);

            var date = Box(MaskKind.Date);
            Check("data tecla a tecla: 291226 → 29/12/26", Type(date, "291226").SequenceEqual(["2", "29", "29/1", "29/12", "29/12/2", "29/12/26"]));
            InputMask.Complete(date);
            Check("data: ao sair, ano de 2 dígitos vira 20aa (29/12/2026)", date.Text == "29/12/2026" && date.SelectionStart == date.TextLength);
            var digitsFull = Box(MaskKind.Date);
            Type(digitsFull, "291220261");
            Check("data: o 9º dígito não entra", digitsFull.Text == "29/12/2026");
            var padded = Type(Box(MaskKind.Date), "42");
            Check($"data: dia e mês ganham o zero (4 → 04, 42 → 04/02, 35 → 03/05, 3113 → 31/01/3): {string.Join(" ", padded)} · {F(MaskKind.Date, "35")} · {F(MaskKind.Date, "3113")}",
                padded.SequenceEqual(["04", "04/02"]) && F(MaskKind.Date, "35") == "03/05" && F(MaskKind.Date, "3113") == "31/01/3");

            var both = Box(MaskKind.DateTime);
            Check("data e hora tecla a tecla: 291220260513 → 29/12/2026 05:13", Type(both, "291220260513")[^1] == "29/12/2026 05:13" &&
                Type(Box(MaskKind.DateTime), "291220260")[^1] == "29/12/2026 0");
            Check("data e hora: 291226, espaço, 0513 → 29/12/2026 05:13", Type(Box(MaskKind.DateTime), "291226 0513") is var spaced &&
                spaced[6] == "29/12/2026 " && spaced[^1] == "29/12/2026 05:13");
            var onlyHour = Box(MaskKind.DateTime);
            Type(onlyHour, "29122026 5");
            InputMask.Complete(onlyHour);
            Check("data e hora: só a hora vira hh:00 ao sair", onlyHour.Text == "29/12/2026 05:00");

            Check("hora: 8 continua 8; 830 → 08:30; 1430 → 14:30", Type(Box(MaskKind.Time), "8")[^1] == "8" && Type(Box(MaskKind.Time), "830")[^1] == "08:30" &&
                Type(Box(MaskKind.Time), "1430").SequenceEqual(["1", "14", "14:3", "14:30"]));

            var money = Box(MaskKind.Money);
            Check("dinheiro da direita: 1 → 0,01; 12 → 0,12", Type(money, "12").SequenceEqual(["0,01", "0,12"]));
            Check("dinheiro: 100000 → 1.000,00", Type(Box(MaskKind.Money), "100000").SequenceEqual(["0,01", "0,10", "1,00", "10,00", "100,00", "1.000,00"]));
            var cap = Box(MaskKind.Money, max: 99_999.99);
            Type(cap, "99999999");
            Check("dinheiro: teto de 99.999,99 (custos)", cap.Text == "99.999,99");
            Check("dinheiro: zero sozinho deixa vazio", Type(Box(MaskKind.Money), "0")[^1] == "");

            Check("milhar: 3000 → 3.000", Type(Box(MaskKind.Integer), "3000")[^1] == "3.000");
            Check("milhar: 1234567 → 1.234.567", Type(Box(MaskKind.Integer), "1234567")[^1] == "1.234.567");
            Check("franquia com decimais: 12,50 e 1250 → 1.250", Type(Box(MaskKind.Integer, MaskOptions.Decimals), "12,50")[^1] == "12,50" &&
                Type(Box(MaskKind.Integer, MaskOptions.Decimals), "1250")[^1] == "1.250");

            // Backspace and Delete over separators.
            var time = Box(MaskKind.Time, text: "08:30");
            Caret(time, 3);
            InputMask.PressForTests(time, Keys.Back);
            Check("Backspace logo após ':' apaga o dígito antes dele", time.Text == "03:0" && time.SelectionStart == 1);
            var cash = Box(MaskKind.Money, text: "1.000,00");
            Caret(cash, 6);
            InputMask.PressForTests(cash, Keys.Back);
            Check("Backspace logo após ',' no dinheiro", cash.Text == "100,00" && cash.SelectionStart == 3);
            var slash = Box(MaskKind.Date, text: "29/12/2026");
            Caret(slash, 5);
            InputMask.PressForTests(slash, Keys.Delete);
            Check("Delete antes de '/' apaga o dígito depois dele", slash.Text == "29/12/026" && slash.SelectionStart == 5);
            var plain = Box(MaskKind.Date, text: "29/12/2026");
            InputMask.PressForTests(plain, Keys.Back);
            Check("Backspace no fim apaga o último dígito", plain.Text == "29/12/202");
            var trailing = Box(MaskKind.DateTime);
            Type(trailing, "29122026 ");
            InputMask.PressForTests(trailing, Keys.Back);
            Check("Backspace no espaço final de data e hora apaga só o espaço", trailing.Text == "29/12/2026");
            var gone = Box(MaskKind.Money);
            Type(gone, "1");
            InputMask.PressForTests(gone, Keys.Back);
            Check("campo vazio continua vazio (placeholder volta)", gone.Text == "" && F(MaskKind.Date, "") == "" && F(MaskKind.DateTime, "  ") == "");

            // The caret stays put when editing in the middle.
            var middle = Box(MaskKind.Integer, text: "1.000");
            Caret(middle, 1);
            Type(middle, "2");
            Check("cursor estável ao editar no meio (1|.000 + 2 → 12|.000)", middle.Text == "12.000" && middle.SelectionStart == 2);
            var midDate = Box(MaskKind.Date, text: "29/12/2026");
            Caret(midDate, 6);
            InputMask.PressForTests(midDate, Keys.Delete);
            Type(midDate, "3");
            Check("cursor estável na data (troca do ano no meio)", midDate.Text == "29/12/3026" && midDate.SelectionStart == 7);

            // Paste, formatted or raw.
            void Paste(TextBox b, string clip) { b.SelectAll(); InputMask.PasteForTests(b, clip); }
            var pd = Box(MaskKind.Date); Paste(pd, "29/12/2026");
            var pdt = Box(MaskKind.DateTime); Paste(pdt, "291226 0513");
            var pdt2 = Box(MaskKind.DateTime); Paste(pdt2, "29122026 0513");
            var pdt3 = Box(MaskKind.DateTime); Paste(pdt3, "291226");
            var pdt4 = Box(MaskKind.DateTime); Paste(pdt4, "29/12/2026 05:13");
            Check("colar data formatada e crua", pd.Text == "29/12/2026" && pdt.Text == "29/12/2026 05:13" && pdt2.Text == "29/12/2026 05:13" &&
                pdt3.Text == "29/12/2026" && pdt4.Text == "29/12/2026 05:13");
            var pm = Box(MaskKind.Money, text: "5,00"); Paste(pm, "R$ 1.234,56");
            var pm2 = Box(MaskKind.Money); Paste(pm2, "1234");
            var pm3 = Box(MaskKind.Money); Paste(pm3, "12.5");
            Check("colar dinheiro: 'R$ 1.234,56', '1234' (reais) e '12.5'", pm.Text == "1.234,56" && pm2.Text == "1.234,00" && pm3.Text == "12,50");
            var pi = Box(MaskKind.Integer); Paste(pi, "4000");
            Check("colar número cru", pi.Text == "4.000");

            // Ctrl+A, Ctrl+Z, arrows.
            var undo = Box(MaskKind.Integer);
            Type(undo, "3000");
            InputMask.PressForTests(undo, Keys.Control | Keys.A);
            Check("Ctrl+A seleciona tudo", undo.SelectionStart == 0 && undo.SelectionLength == undo.TextLength);
            Caret(undo, undo.TextLength);
            InputMask.PressForTests(undo, Keys.Control | Keys.Z);
            var first = undo.Text;
            InputMask.PressForTests(undo, Keys.Control | Keys.Z);
            Check("Ctrl+Z desfaz um passo por vez (3.000 → 300 → 30)", first == "300" && undo.Text == "30");
            Caret(undo, 1);
            InputMask.PressForTests(undo, Keys.Left);
            Check("setas não mexem no texto", undo.Text == "30");

            // Dates the parser must refuse, and two-digit years.
            Check("ano de 2 dígitos: 291226 é 29/12/2026", InputMask.TryParseDateTime("291226", out var y2, out var t2) && y2 == new DateTime(2026, 12, 29) && !t2);
            Check("datas impossíveis recusadas (31/02, 29/02/2027, 32/01, 12/13)", !InputMask.TryParseDateTime("31022026", out _, out _) && !InputMask.TryParseDateTime("31/02/2026", out _, out _) &&
                !InputMask.TryParseDateTime("29/02/2027", out _, out _) && InputMask.TryParseDateTime("29/02/2028", out _, out _) &&
                !InputMask.TryParseDateTime("32/01/2026", out _, out _) && !InputMask.TryParseDateTime("12/13/2026", out _, out _));
            Check("data e hora completas", InputMask.TryParseDateTime("29122026 0513", out var full, out var withTime) && withTime && full == new DateTime(2026, 12, 29, 5, 13, 0));

            // Saved values and the routine's words come out unchanged.
            Check("valores salvos não mudam (12,50 · 4.000 · 550,00 · 25/11 · 8 · 29/12/2026 05:13)",
                F(MaskKind.Integer, "12,50", MaskOptions.Decimals) == "12,50" && F(MaskKind.Integer, "4.000", MaskOptions.Decimals) == "4.000" &&
                F(MaskKind.Integer, "1.250,5", MaskOptions.Decimals | MaskOptions.Soft) == "1.250,5" && F(MaskKind.Money, "550,00") == "550,00" &&
                F(MaskKind.Date, "25/11", MaskOptions.Soft | MaskOptions.YearOptional) == "25/11" && F(MaskKind.Time, "8", MaskOptions.Soft) == "8" &&
                F(MaskKind.DateTime, "29/12/2026 05:13") == "29/12/2026 05:13" && F(MaskKind.Time, "08:30") == "08:30");
            Check("rotina: palavras e sufixos passam sem máscara", new[] { ("amanhã", MaskKind.Date), ("sexta", MaskKind.Date), ("2026-11-25", MaskKind.Date), ("9h15", MaskKind.Time),
                ("10k", MaskKind.Integer), ("1,5k", MaskKind.Integer), ("-200", MaskKind.Integer), ("R$ 10.000,50", MaskKind.Integer) }
                .All(p => F(p.Item2, p.Item1, MaskOptions.Soft | MaskOptions.YearOptional | MaskOptions.Decimals) == p.Item1));
            var routine = Box(MaskKind.Date, MaskOptions.Soft | MaskOptions.YearOptional);
            Type(routine, "2511");
            InputMask.Complete(routine);
            Check("rotina: 2511 → 25/11 e continua sem ano", routine.Text == "25/11");
            var today = new DateOnly(2026, 12, 11);
            Check("os leitores da rotina aceitam o que a máscara escreve", TodoText.ParseAmount("10.000") == 10000 && TodoText.ParseAmount("1.250,5") == 1250.5 &&
                TodoText.ParseTime("08:30") == new TimeOnly(8, 30) && TodoText.ParseTime("8") == new TimeOnly(8, 0) &&
                TodoText.ParseDay("25/11", today) == new DateOnly(2027, 11, 25) && TodoText.ParseDay(InputMask.Finish(MaskKind.Date, "29/12/26"), today) == new DateOnly(2026, 12, 29));
            Check("porcentagem: até 3 dígitos e uma casa", F(MaskKind.Percent, "1005") == "100" && F(MaskKind.Percent, "12,55") == "12,5");
            RevisionMaskChecks(Check, Box, Type, Caret);
        }
        finally { InputMask.TestFocus = false; }
    }

    /// <summary>Revisão the mask cases the reviewers reproduced, each one now refused or read as meant.</summary>
    private static void RevisionMaskChecks(Action<string, bool> Check, Func<MaskKind, MaskOptions, double?, string, TextBox> Box,
        Func<TextBox, string, List<string>> Type, Action<TextBox, int> Caret)
    {
        TextBox Select(TextBox b, int at, int length) { b.Select(at, length); return b; }
        void Paste(TextBox b, string clip) { b.SelectAll(); InputMask.PasteForTests(b, clip); }

        // 1. Retyping the day or the month of a whole date.
        var month = Select(Box(MaskKind.Date, MaskOptions.None, null, "29/12/2026"), 3, 2);
        var monthSteps = Type(month, "11");
        Check($"revisão: trocar o mês 12 → 11 dá 29/11/2026 ({string.Join(" ", monthSteps)})", month.Text == "29/11/2026" && monthSteps[0] == "29/1/2026");
        var day = Select(Box(MaskKind.Date, MaskOptions.None, null, "29/12/2026"), 0, 2);
        Type(day, "15");
        Check("revisão: trocar o dia 29 → 15 dá 15/12/2026", day.Text == "15/12/2026");
        var back = Box(MaskKind.Date, MaskOptions.None, null, "29/12/2026");
        Caret(back, 5);
        InputMask.PressForTests(back, Keys.Back);
        var held = back.Text;
        Type(back, "1");
        Check($"revisão: Backspace depois de 29/12 e '1' dá 29/11/2026 ({held})", held == "29/1/2026" && back.Text == "29/11/2026");
        var left = Box(MaskKind.Date, MaskOptions.None, null, "29/12/2026");
        Caret(left, 5);
        InputMask.PressForTests(left, Keys.Back);
        InputMask.Complete(left);
        Check("revisão: mês de um dígito deixado assim ganha o zero ao sair (29/01/2026)", left.Text == "29/01/2026");
        var dtMonth = Select(Box(MaskKind.DateTime, MaskOptions.None, null, "29/12/2026 05:13"), 3, 2);
        Type(dtMonth, "11");
        Check("revisão: data e hora, trocar o mês mantém a hora (29/11/2026 05:13)", dtMonth.Text == "29/11/2026 05:13");

        // 2. Retyping the year with the time already there; Backspace right after the space.
        var year = Select(Box(MaskKind.DateTime, MaskOptions.None, null, "29/12/2026 05:13"), 6, 4);
        var yearSteps = Type(year, "2027");
        Check($"revisão: trocar o ano 2026 → 2027 com a hora preenchida ({string.Join(" | ", yearSteps)})", year.Text == "29/12/2027 05:13" &&
            yearSteps.SequenceEqual(["29/12/2 05:13", "29/12/20 05:13", "29/12/202 05:13", "29/12/2027 05:13"]));
        var afterSpace = Box(MaskKind.DateTime, MaskOptions.None, null, "29/12/2026 05:13");
        Caret(afterSpace, 11);
        InputMask.PressForTests(afterSpace, Keys.Back);
        Check($"revisão: Backspace logo depois do espaço não leva a hora para o ano ({afterSpace.Text})", afterSpace.Text == "29/12/202 05:13" &&
            !CreditsDialog.TryDate(afterSpace.Text, out _));

        // 3. Date and time typed without a space and a two-digit year; ISO dates.
        var noSpace = Box(MaskKind.DateTime, MaskOptions.None, null, "");
        Type(noSpace, "2912260513");
        var pastedNoSpace = Box(MaskKind.DateTime, MaskOptions.None, null, "");
        Paste(pastedNoSpace, "2912260513");
        Check($"revisão: 2912260513 é 29/12/2026 05:13, não o ano 2605 ({noSpace.Text})", noSpace.Text == "29/12/2026 05:13" && pastedNoSpace.Text == "29/12/2026 05:13");
        Check("revisão: TryDate recusa ano fora de 2000–2100 (29/12/2605, 20/02/6122)", !CreditsDialog.TryDate("29/12/2605 13:00", out _) && !CreditsDialog.TryDate("20/02/6122 09:00", out _));
        var iso = Box(MaskKind.DateTime, MaskOptions.None, null, "");
        Paste(iso, "2026-12-29");
        var isoTime = Box(MaskKind.DateTime, MaskOptions.None, null, "");
        Paste(isoTime, "2026-12-29 05:13");
        Check($"revisão: data ISO colada vira dd/mm/aaaa ({iso.Text} · {isoTime.Text})", iso.Text == "29/12/2026" && isoTime.Text == "29/12/2026 05:13" &&
            CreditsDialog.TryDate("2026-12-29", out var isoDate) && isoDate?.LocalDateTime == new DateTime(2026, 12, 29));

        // 4. Hours 24+ and minutes 60+; three-digit times.
        Check("revisão: hora 24 a 29 não vira 02:4x (o dígito é recusado)", Type(Box(MaskKind.Time, MaskOptions.None, null, ""), "2400")[1] == "2" &&
            Type(Box(MaskKind.Time, MaskOptions.None, null, ""), "137")[^1] == "13");
        var pastedHour = Box(MaskKind.Time, MaskOptions.Soft, null, "");
        Paste(pastedHour, "24:00");
        var pastedBoth = Box(MaskKind.DateTime, MaskOptions.None, null, "");
        Paste(pastedBoth, "29/12/2026 24:00");
        Check($"revisão: 24:00 colado é recusado pelos leitores ({pastedHour.Text} · {pastedBoth.Text})", TodoText.ParseTime(pastedHour.Text) is null && !CreditsDialog.TryDate(pastedBoth.Text, out _));
        string Finished(string keys, MaskKind kind = MaskKind.Time)
        {
            var b = Box(kind, MaskOptions.Soft, null, "");
            Type(b, keys);
            InputMask.Complete(b);
            return b.Text;
        }
        Check($"revisão: 3 dígitos de hora ao sair (130 → {Finished("130")}, 143 → {Finished("143")}, 123 → {Finished("123")})",
            Finished("130") == "01:30" && Finished("143") == "01:43" && TodoText.ParseTime(Finished("123")) == new TimeOnly(1, 23));
        Check($"revisão: 3 dígitos que não são hora ficam para o leitor recusar (160 → {Finished("160")})", TodoText.ParseTime(Finished("160")) is null);
        var dtThree = Box(MaskKind.DateTime, MaskOptions.None, null, "");
        Type(dtThree, "29122026 130");
        InputMask.Complete(dtThree);
        Check($"revisão: data e hora com 3 dígitos de hora ({dtThree.Text})", dtThree.Text == "29/12/2026 01:30");

        // 5. Money pasted with one or three decimals, above the ceiling or negative.
        string Money(string clip, string before = "5,00")
        {
            var b = Box(MaskKind.Money, MaskOptions.None, 99_999.99, before);
            Paste(b, clip);
            return b.Text;
        }
        Check($"revisão: dinheiro colado mantém 2 casas (1,5 → {Money("1,5")}; R$ 1.234,5 → {Money("R$ 1.234,5")}; 12,345 → {Money("12,345")})",
            Money("1,5") == "1,50" && Money("R$ 1.234,5") == "1.234,50" && Money("12,345") == "12,35");
        Check($"revisão: dinheiro acima do teto ou negativo não vira outro valor (100000 → {Money("100000")}; 1.234.567,89 → {Money("1.234.567,89")}; -50 → {Money("-50")})",
            Money("100000") == "5,00" && Money("1.234.567,89") == "5,00" && Money("-50") == "5,00" && Money("99.999,99") == "99.999,99");

        // 6. Allowance pasted the American way.
        string Allowance(string clip)
        {
            var b = Box(MaskKind.Integer, MaskOptions.Decimals, null, "");
            Paste(b, clip);
            return b.Text;
        }
        Check($"revisão: franquia colada em formato americano (3,000 → {Allowance("3,000")}; 3000.50 → {Allowance("3000.50")}; 3,000.50 → {Allowance("3,000.50")})",
            Allowance("3,000") == "3.000" && Allowance("3000.50") == "3.000,50" && Allowance("3,000.50") == "3.000,50" &&
            Allowance("1.234") == "1.234" && Allowance("12,50") == "12,50" && Allowance("4000") == "4.000");
    }

    /// <summary>
    /// The cycle fields with the Higgsfield reading (start from the service, renewal estimated): the service's
    /// dates as the example in empty fields, digits accepted, only the renewal typed accepted, and the look at 100% and
    /// 150% (pictures in the folder of QUOTADESK_SHOTS when it is set).
    /// </summary>
    private static void CycleFieldChecks(List<string> log)
    {
        void Check(string label, bool condition) => log.Add($"{(condition ? "PASS" : "FAIL")} {label}");
        Check("TryDate('291226') é 29/12/2026 00:00", CreditsDialog.TryDate("291226", out var a) && a?.LocalDateTime == new DateTime(2026, 12, 29));
        Check("TryDate('29122026 0513') é aceito", CreditsDialog.TryDate("29122026 0513", out var b) && b?.LocalDateTime == new DateTime(2026, 12, 29, 5, 13, 0));
        Check("TryDate de data sem hora usa a hora do ciclo do serviço", CreditsDialog.TryDate("29/12/2026", out var c, new TimeSpan(2, 13, 0)) && c?.LocalDateTime == new DateTime(2026, 12, 29, 2, 13, 0));
        Check("TryDate recusa 31/02 e aceita os formatos antigos", !CreditsDialog.TryDate("31/02/2026", out _) && !CreditsDialog.TryDate("310226", out _) &&
            CreditsDialog.TryDate("5/1/2027 7:05", out var old) && old?.LocalDateTime == new DateTime(2027, 1, 5, 7, 5, 0) && CreditsDialog.TryDate("", out var none) && none is null);

        // Dates relative to today so the check does not expire: the service renews in 20 days, the typed renewal is 10 days ahead.
        var reset = new DateTimeOffset(DateTime.UtcNow.Date.AddDays(20).AddHours(12), TimeSpan.Zero);
        var refill = reset.AddMonths(-1);
        var typedDate = reset.LocalDateTime.Date.AddDays(-10);
        var typedDigits = typedDate.ToString("ddMMyy");
        var root = TestRoot("renovacao-" + Guid.NewGuid().ToString("N")[..6]);
        var facts = new CreditBalanceFacts(2427.50, 3000, 612.50, "ultra", true, refill, reset) { ResetEstimated = true, CycleSource = "histórico de transações" };
        File.WriteAllText(Path.Combine(root, "higgsfield-reading.json"), System.Text.Json.JsonSerializer.Serialize(new CreditReading(facts, DateTimeOffset.UtcNow.AddMinutes(-1))));
        File.WriteAllText(Path.Combine(root, "higgsfield-cycle.json"), System.Text.Json.JsonSerializer.Serialize(new CreditCycleSettings { Allowance = 1200 }));
        using var agent = new CreativeCreditsAgent(root, poll: false) { ConnectedOverride = _ => true };
        var shots = Environment.GetEnvironmentVariable("QUOTADESK_SHOTS");
        if (!string.IsNullOrWhiteSpace(shots)) Directory.CreateDirectory(shots);
        void Shoot(Form form, string name)
        {
            if (string.IsNullOrWhiteSpace(shots)) return;
            // Revisão the first picture at 150% came out with the title bar, the list and the footer still black
            // (taken before the window painted its own parts): it is taken again until they are there.
            for (var attempt = 0; attempt < 6; attempt++)
            {
                form.Refresh();
                for (var i = 0; i < 6; i++) { Application.DoEvents(); Thread.Sleep(80); }
                using var bmp = new Bitmap(form.Width, form.Height);
                // What the window really painted (the boxes' grey examples included), even off-screen; DrawToBitmap as a fallback.
                using (var g = Graphics.FromImage(bmp))
                {
                    var dc = g.GetHdc();
                    bool ok;
                    try { ok = PrintWindow(form.Handle, dc, 2); }
                    finally { g.ReleaseHdc(dc); }
                    if (!ok) form.DrawToBitmap(bmp, new Rectangle(0, 0, form.Width, form.Height));
                }
                if (attempt < 5 && TodoChecks.Unpainted(bmp)) continue;
                bmp.Save(Path.Combine(shots, name + ".png"), System.Drawing.Imaging.ImageFormat.Png);
                return;
            }
        }
        var serviceText = reset.LocalDateTime.ToString("dd/MM/yyyy HH:mm");
        try
        {
            foreach (var scale in new[] { 1f, 1.5f })
            {
                CreditsDialog.ForcedScale = scale;
                var pct = (int)(scale * 100);
                using var d = new CreditsDialog(agent, _ => { }) { StartPosition = FormStartPosition.Manual, Location = new Point(-8000, -8000), ShowInTaskbar = false };
                d.Show();
                Application.DoEvents();
                TestDesktop(d, scale);
                d.SelectService("higgsfield");
                d.OpenPanels(false, true);
                Application.DoEvents();
                var boxes = d.CycleBoxes;
                Check($"ciclo {pct}%: campo vazio mostra a data do serviço ('{serviceText}') e a franquia lida",
                    boxes[2].Text == "" && boxes[2].PlaceholderText == serviceText && boxes[1].PlaceholderText == refill.LocalDateTime.ToString("dd/MM/yyyy HH:mm") &&
                    boxes[0].PlaceholderText == "3.000");
                Check($"ciclo {pct}%: a franquia 1.200 salva aparece como substituída pelo serviço", d.CycleHint.Contains("1.200") && d.CycleHint.Contains("substituída pelo serviço (3.000)"));
                int Need(TextBox box, string text) => TextRenderer.MeasureText(text, box.Font, Size.Empty, TextFormatFlags.NoPadding | TextFormatFlags.SingleLine).Width;
                var fit = new[] { (boxes[1], boxes[1].PlaceholderText), (boxes[2], serviceText), (boxes[2], "29/12/2026 05:13"), (boxes[1], "dd/mm/aaaa hh:mm"), (boxes[0], "999.999,99") }
                    .Where(p => Need(p.Item1, p.Item2) > p.Item1.ClientSize.Width).Select(p => $"«{p.Item2}» {Need(p.Item1, p.Item2)} > {p.Item1.ClientSize.Width}").ToList();
                Check($"ciclo {pct}%: exemplo do serviço e 'dd/mm/aaaa hh:mm' cabem nos campos de data" + (fit.Count == 0 ? "" : ": " + string.Join("; ", fit)), fit.Count == 0);
                var problems = d.LayoutProblems();
                Check($"layout higgsfield ciclo {pct}%" + (problems.Count == 0 ? "" : ": " + string.Join("; ", problems)), problems.Count == 0);
                Shoot(d, $"creditos-higgsfield-ciclo-{pct}-vazio");

                Check($"ciclo {pct}%: a franquia salva (1.200) volta escrita como antes", boxes[0].Text == "1.200");
                boxes[0].Text = "";
                InputMask.TypeForTests(boxes[0], "3000");
                InputMask.TypeForTests(boxes[2], typedDigits);
                Check($"ciclo {pct}%: digitando, 3000 → 3.000 e {typedDigits} → {typedDate:dd/MM/yy}: {boxes[0].Text} · {boxes[2].Text}", boxes[0].Text == "3.000" && boxes[2].Text == typedDate.ToString("dd/MM/yy"));
                var heightBefore = boxes[2].Height;
                Shoot(d, $"creditos-higgsfield-ciclo-{pct}-digitando");
                InputMask.TypeForTests(boxes[2], " 0513");
                Check($"ciclo {pct}%: mesmo campo, mesma altura, com data e hora completas", boxes[2].Text == typedDate.ToString("dd/MM/yyyy") + " 05:13" && boxes[2].Height == heightBefore);
                Shoot(d, $"creditos-higgsfield-ciclo-{pct}-data-e-hora");
                d.Close();
            }

            CreditsDialog.ForcedScale = 1f;
            using (var d = new CreditsDialog(agent, _ => { }) { StartPosition = FormStartPosition.Manual, Location = new Point(-8000, -8000), ShowInTaskbar = false })
            {
                d.Show();
                Application.DoEvents();
                d.SelectService("higgsfield");
                d.OpenPanels(false, true);
                var boxes = d.CycleBoxes;
                boxes[0].Text = "";
                boxes[1].Text = "";
                boxes[2].Text = "";
                InputMask.TypeForTests(boxes[2], typedDigits);
                d.SaveCycleForTests();
                var saved = agent.GetCycle("higgsfield");
                var serviceTime = reset.LocalDateTime;
                Check("só a renovação digitada, com o início vindo do serviço, é aceita",
                    saved.StartsAt == refill && saved.ResetsAt?.LocalDateTime == typedDate.AddHours(serviceTime.Hour).AddMinutes(serviceTime.Minute) &&
                    d.NoteText?.StartsWith("Ciclo salvo") == true);
                Check("depois de salvar, o campo mostra a data completa", boxes[2].Text == typedDate.AddHours(serviceTime.Hour).AddMinutes(serviceTime.Minute).ToString("dd/MM/yyyy HH:mm"));
                var card = agent.Snapshot("higgsfield", DateTimeOffset.Now);
                Check("o cartão usa a renovação digitada (ainda à frente) no lugar da estimativa",
                    card.RenewsAt?.LocalDateTime.Date == typedDate);
                d.SelectService("magnific");
                d.OpenPanels(false, true);
                boxes[0].Text = "";
                boxes[1].Text = "";
                boxes[2].Text = "";
                InputMask.TypeForTests(boxes[2], typedDigits);
                d.SaveCycleForTests();
                Check("sem início do serviço, só a renovação ainda pede o início", d.NoteText?.StartsWith("Preencha também o Início") == true && agent.GetCycle("magnific").ResetsAt is null);
                d.Close();
            }
        }
        finally { CreditsDialog.ForcedScale = null; }
    }

    /// <summary>
    /// A new key is checked before it replaces the saved one, a query asks only the chosen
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
