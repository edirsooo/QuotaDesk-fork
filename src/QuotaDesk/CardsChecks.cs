using System.Reflection;
using System.Text;

namespace AIUsageMonitor;

/// <summary>
/// The cards' order, hiding and dragging, and (with the Central) their place at the bottom or on the right and the
/// whole name on the chat's corner button. Synthetic readings, windows below the screen, nothing saved to
/// the user's files. Part of --selftest-central.
/// </summary>
internal static class CardsChecks
{
    private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;

    public static void Run(StringBuilder log)
    {
        void Check(string name, bool ok) => log.AppendLine((ok ? "ok   " : "FAIL ") + "cartões: " + name);
        var (order, hidden, persist, todoOn, pcOn) = (CardCatalog.OrderSetting, CardCatalog.HiddenSetting, CardCatalog.Persist, CardCatalog.TodoOn, CardCatalog.PcOn);
        var (titles, macOn) = (CardCatalog.TitleSetting, CardCatalog.MacOn);
        var (modern, credits) = (Theme.Modern, CreditChoice.Selected);
        var warn = CardCatalog.Warn;
        try
        {
            CardCatalog.Persist = null;
            CardCatalog.Warn = null;
            CardCatalog.SetMac(false);
            CardCatalog.Load(null, null);
            CardCatalog.SetAvailable(true, true);
            Theme.Modern = false;
            CheckAppearance(Check);
            Catalog(Check);
            Saved(Check);
            Recovery(Check);
            SaveFailures(Check);
            Panel(Check, log);
            AdaptiveColumns(Check);
#if WITH_CENTRAL
            Central(Check, log);
#endif
        }
        catch (Exception ex) { log.AppendLine("FAIL cartões: " + ex); }
        finally
        {
            Theme.Modern = modern;
            CreditChoice.Selected = credits;
            CardCatalog.SetAvailable(todoOn, pcOn);
            CardCatalog.SetMac(macOn);
            CardCatalog.Load(order, hidden, titles);
            CardCatalog.Persist = persist;
            CardCatalog.Warn = warn;
        }
    }

    /// <summary>Only the routine chosen and then switched off: the lists mark what is on screen, and hiding one works.</summary>
    private static void Recovery(Action<string, bool> check)
    {
        string[] others = ["codex", "claude", "antigravity", "creative", "pc"];
        CardCatalog.SetAvailable(true, true);
        CardCatalog.Load(null, others);
        check("só a Rotina visível", CardCatalog.Visible().SequenceEqual(["todo"]));
        CardCatalog.SetAvailable(false, true);
        check("Rotina desligada: os cinco disponíveis contam como visíveis", CardCatalog.Visible().SequenceEqual(others) && others.All(CardCatalog.CanHide));
        check("sem mexer, a escolha salva continua a mesma", CardCatalog.HiddenSetting?.SequenceEqual(others) == true);
        CardCatalog.SetAvailable(true, true);
        check("religada, a Rotina volta sozinha", CardCatalog.Visible().SequenceEqual(["todo"]));
        CardCatalog.SetAvailable(false, true);
        check("esconder um cartão nesse estado tem efeito", CardCatalog.SetHidden("antigravity", true)
            && CardCatalog.Visible().SequenceEqual(["codex", "claude", "creative", "pc"]) && CardCatalog.HiddenSetting?.SequenceEqual(["antigravity"]) == true);
        foreach (var id in new[] { "codex", "claude", "creative" }) CardCatalog.SetHidden(id, true);
        check("e o último visível continua travado", CardCatalog.Visible().SequenceEqual(["pc"]) && !CardCatalog.CanHide("pc") && !CardCatalog.SetHidden("pc", true));
        CardCatalog.SetAvailable(true, true);
        CardCatalog.Load(null, null);
    }

    private static void CheckAppearance(Action<string, bool> check)
    {
        var defaults = ModernPalette.Create(null, null);
        check("tema ausente ou inválido volta ao grafite", ModernPalette.Create("#GGGGGG", "xyz") == defaults);
        foreach (var preset in ModernPalette.Presets)
        {
            var p = ModernPalette.Create(preset.Background, preset.Accent);
            check("tema " + preset.Name + " preserva suas cores", ModernPalette.Hex(p.Background) == preset.Background &&
                ModernPalette.Hex(p.Accent) == preset.Accent);
        }
        var extreme = ModernPalette.Create("#FFFFFF", "#000000");
        check("cores extremas mantêm contraste", (ModernPalette.Luminance(extreme.Accent) + .05) /
            (ModernPalette.Luminance(extreme.Raised) + .05) >= 4.5);
#if WITH_CENTRAL
        var legacy = CentralSettings.FromJson("{}");
        check("perfil antigo mantém o chat sem consentimento global", legacy.AiBrowser && !legacy.AiEverywhere && legacy.ShowRobot(false));
        var requests = CentralSettings.FromJson("""{"FloatButtonMode":"requests"}""");
        check("robô aparece só quando a IA pede atenção", !requests.ShowRobot(false) && requests.ShowRobot(true));
        var hidden = CentralSettings.FromJson("""{"FloatButtonMode":"hidden"}""");
        check("robô oculto inclusive durante pedidos", !hidden.ShowRobot(false) && !hidden.ShowRobot(true));
#endif
    }

    private static void SaveFailures(Action<string, bool> check)
    {
        var settings = AppSettings.Load(Path.Combine(Path.GetTempPath(), "quotadesk-cartoes-falha-" + Environment.ProcessId + ".json"));
        settings.CardOrder = null;
        settings.HiddenCards = null;
        var warnings = new List<string>();
        var before = AppSettings.SaveOverrideForTests;
        CardCatalog.Load(null, null);
        CardCatalog.Persist = () => MonitorContext.PersistCards(settings);
        CardCatalog.Warn = warnings.Add;
        var seen = new List<string>();
        void Watch() => seen.Add(string.Join(",", CardCatalog.Visible()));
        try
        {
            AppSettings.SaveOverrideForTests = _ => false;
            using var panel = NewPanel();
            CardCatalog.Changed += Watch;
            var moved = CardCatalog.Move("pc", "codex");
            var hid = CardCatalog.SetHidden("claude", true);
            check("falha ao gravar: ordem e escondidos voltam, no arquivo e na memória",
                !moved && !hid && !CardCatalog.IsCustom && settings.CardOrder is null && settings.HiddenCards is null);
            check("falha ao gravar: o painel e as telas só veem o que está salvo",
                panel.ShownCards.SequenceEqual(CardCatalog.All) && seen.Count == 2 && seen.All(s => s == string.Join(",", CardCatalog.All)));
            check("falha ao gravar: avisa em português", warnings.Count == 2 && warnings.All(w => w == CardCatalog.SaveFailedText));
            AppSettings.SaveOverrideForTests = null;
            CardCatalog.Move("claude", "codex");
            AppSettings.SaveOverrideForTests = _ => false;
            CardCatalog.Reset();
            check("falha ao restaurar o padrão: fica a última ordem confirmada",
                CardCatalog.Order[0] == "claude" && settings.CardOrder?[0] == "claude");
        }
        finally
        {
            CardCatalog.Changed -= Watch;
            AppSettings.SaveOverrideForTests = before;
            CardCatalog.Persist = null;
            CardCatalog.Warn = null;
            CardCatalog.Load(null, null);
        }
#if WITH_CENTRAL
        var central = new CentralSettings { Volatile = true };
        var hook = CentralSettings.SaveOverrideForTests;
        try
        {
            CentralSettings.SaveOverrideForTests = _ => false;
            check("robô: falha ao gravar mantém a escolha", !central.TrySetRobot("hidden") && central.FloatButtonMode == "always");
            check("posição: falha ao gravar mantém a anterior", !central.Save() && !central.TrySetCardsPosition("right") && central.CardsPosition == "auto");
            CentralSettings.SaveOverrideForTests = null;
            check("posição: gravação que funciona aplica a nova", central.TrySetCardsPosition("right") && central.CardsPosition == "right");
        }
        finally { CentralSettings.SaveOverrideForTests = hook; }
#endif
    }

    private static void Catalog(Action<string, bool> check)
    {
        check("ordem salva limpa: válidos sem repetir e os que faltam no fim",
            CardCatalog.Normalize(["pc", "xx", "claude", "pc"]).SequenceEqual(["pc", "claude", "codex", "antigravity", "creative", "todo"]));
        check("sem escolha nada é gravado e os seis aparecem", CardCatalog.OrderSetting is null && CardCatalog.HiddenSetting is null && CardCatalog.Visible().SequenceEqual(CardCatalog.All));
        CardCatalog.Load(CardCatalog.All, []);
        check("a ordem padrão escrita por extenso continua sendo o padrão", !CardCatalog.IsCustom);
        var saves = 0;
        CardCatalog.Persist = () => { saves++; return true; };
        check("arrastar leva o cartão ao lugar do outro", CardCatalog.Move("claude", "codex") && CardCatalog.Order.Take(2).SequenceEqual(["claude", "codex"]) && saves == 1);
        check("soltar no próprio lugar não grava", !CardCatalog.Move("claude", "claude") && saves == 1);
        check("subir e descer na lista", CardCatalog.Shift("pc", -1) && CardCatalog.Order[4] == "pc" && !CardCatalog.Shift("claude", -1));
        foreach (var id in CardCatalog.All.Skip(1)) CardCatalog.SetHidden(id, true);
        check("o último cartão não pode ser escondido", CardCatalog.Visible().SequenceEqual(["codex"]) && !CardCatalog.CanHide("codex") && !CardCatalog.SetHidden("codex", true));
        CardCatalog.Load(null, CardCatalog.All);
        check("arquivo com todos escondidos: mostra todos", CardCatalog.Visible().Count == 6);
        CardCatalog.Load(null, ["codex", "claude", "antigravity", "creative", "pc"]);
        CardCatalog.SetAvailable(false, true);
        check("só a Rotina escolhida e ela desligada: a tela não fica vazia", CardCatalog.Visible().Count > 0 && !CardCatalog.Visible().Contains("todo"));
        CardCatalog.SetAvailable(true, false);
        CardCatalog.Load(null, null);
        check("PC desligado nas configurações não tem cartão", !CardCatalog.Visible().Contains("pc") && !CardCatalog.IsAvailable("pc"));
        CardCatalog.SetAvailable(true, true);
        CardCatalog.Load(["pc"], ["todo"]);
        CardCatalog.Reset();
        check("restaurar padrão volta os seis na ordem de fábrica", !CardCatalog.IsCustom && CardCatalog.Visible().SequenceEqual(CardCatalog.All));
        CardCatalog.Persist = null;
    }

    private static void Saved(Action<string, bool> check)
    {
        var path = Path.Combine(Path.GetTempPath(), "quotadesk-cartoes-" + Environment.ProcessId + ".json");
        var settings = AppSettings.Load(path);
        settings.CardOrder = ["claude", "codex"];
        settings.HiddenCards = ["creative"];
        var saved = settings.Save();
        var back = AppSettings.Load(path);
        check("a ordem e os escondidos ficam salvos", saved && back.CardOrder?.SequenceEqual(["claude", "codex"]) == true && back.HiddenCards?.SequenceEqual(["creative"]) == true);
#if WITH_CENTRAL
        check("posição: automático é o padrão", new CentralSettings().CardsPosition == "auto" && CentralSettings.FromJson("{}").CardsPosition == "auto");
        check("posição: escolha antiga vira automático uma vez", CentralSettings.FromJson("{\"CardsPosition\":\"bottom\"}") is { CardsPosition: "auto", CardsAutoAdopted: true });
        check("posição: à direita escolhida depois fica salva", CentralSettings.FromJson("{\"CardsPosition\":\"right\",\"CardsAutoAdopted\":true}").CardsPosition == "right"
            && CentralSettings.FromJson("{\"CardsPosition\":\"bottom\",\"CardsAutoAdopted\":true}").CardsPosition == "bottom");
        check("posição: valor desconhecido volta para automático", CentralSettings.FromJson("{\"CardsPosition\":\"left\",\"CardsAutoAdopted\":true}").CardsPosition == "auto"
            && CentralSettings.FromJson("{\"CardsPosition\":null,\"CardsAutoAdopted\":true}").CardsPosition == "auto");
        check("posição automática: tela deitada à direita, em pé embaixo, quadrada à direita",
            CentralSettings.CardsFor(new Rectangle(0, 0, 2560, 1440)) == "right" && CentralSettings.CardsFor(new Rectangle(2560, 0, 1440, 2560)) == "bottom"
            && CentralSettings.CardsFor(new Rectangle(0, 0, 1200, 1200)) == "right");
#endif
    }

    internal static AgentStatus[] Sample()
    {
        var now = DateTimeOffset.Now;
        AgentStatus Agent(string id, string name, ActivityState state, double used, WindowKind kind) =>
            new(id, name, state, false, "Estado de teste", "Simulação", new ProviderSnapshot(name, [new LimitWindow(kind == WindowKind.Monthly ? "Mensal" : "Semanal", used, now.AddDays(4), kind)], now));
        return [Agent("codex", "Codex e Work", ActivityState.Idle, 34, WindowKind.Weekly), Agent("claude", "Claude Code", ActivityState.Idle, 48, WindowKind.Weekly),
            Agent("antigravity", "Antigravity", ActivityState.Idle, 22, WindowKind.Weekly), Agent("creative", "Criativos", ActivityState.Idle, 61, WindowKind.Monthly)];
    }

    private static MonitorForm NewPanel()
    {
        var panel = new MonitorForm();
        panel.ShowData(Sample());
        panel.ShowTodo(true, TodoView.Empty);
        panel.ShowPc(true, null, [], new PcLimits(85, 97, 90, 50));
        return panel;
    }

    private static T Read<T>(MonitorForm panel, string property) => (T)typeof(MonitorForm).GetProperty(property, Hidden)!.GetValue(panel)!;

    private static bool Apart(IReadOnlyList<RectangleF> rects) =>
        Enumerable.Range(0, rects.Count).All(i => Enumerable.Range(i + 1, rects.Count - i - 1).All(j => !RectangleF.Inflate(rects[i], -0.5f, -0.5f).IntersectsWith(rects[j])));

    private static bool Fits(MonitorForm panel) =>
        panel.ShownCards.Select(panel.RectOfCard).ToList() is var cards && Apart(cards) &&
        cards.All(r => r.Width > 100 && r.Height > 100 && r.X >= 0 && r.Y >= 0 && r.Right <= Read<int>(panel, "LogicalWidth") + 0.5f && r.Bottom <= Read<int>(panel, "TotalHeight") + 0.5f);

    private static void Panel(Action<string, bool> check, StringBuilder log)
    {
        using var panel = NewPanel();
        var plain = CardCatalog.All.Select(panel.RectOfCard).ToArray();
        var size = (Read<int>(panel, "LogicalWidth"), Read<int>(panel, "TotalHeight"));
        check("fileira clássica: os seis cartões lado a lado", panel.ShownCards.SequenceEqual(CardCatalog.All) && plain.All(r => r.Top == plain[0].Top) && Fits(panel));

        CardCatalog.Move("claude", "codex");
        foreach (var id in new[] { "antigravity", "creative", "todo" }) CardCatalog.SetHidden(id, true);
        var chosen = new[] { "claude", "codex", "pc" };
        var rects = chosen.Select(panel.RectOfCard).ToList();
        check("só Claude, Codex e PC, nesta ordem", panel.ShownCards.SequenceEqual(chosen) && rects[0].Right < rects[1].Left && rects[1].Right < rects[2].Left && Fits(panel));
        check("os escondidos não têm lugar", new[] { "antigravity", "creative", "todo" }.All(id => panel.RectOfCard(id).IsEmpty));
        check("leitor de tela segue a ordem da tela", panel.KeyPartsForTests().Where(p => p.Id.StartsWith("card", StringComparison.Ordinal) || p.Id is "pc" or "org").Select(p => p.Id).SequenceEqual(["card1", "card0", "pc"]));
        var spoken = panel.KeyPartsForTests().Single(p => p.Id == "card0").Name;
        check("Codex: leitor de tela anuncia a janela semanal, o uso e o horário local", spoken.Contains("Semanal") && spoken.Contains("34%") && spoken.Contains("(local)"));
        using (var shot = panel.Snapshot(3, 1f)) check("desenha as salas só dos cartões na tela", shot.Width > 200 && shot.Height > 200);
        foreach (var (w, h) in new[] { (600, 1100), (1700, 800), (1000, 1000) })
            using (var shot = panel.Snapshot(3, new Size(w, h))) check($"janela {w}x{h} com 3 cartões desenha", shot.Width == w);
        foreach (var code in new[] { 0f, -1f, -2f, -3f, -4f, 330f, 2276f, 1300f })
        {
            panel.FooterCard = code;
            var strip = panel.SceneStripSize;
            var inStrip = chosen.Select(panel.FooterCardBounds).ToList();
            var foot = Theme.FooterBox(Theme.Lifted(inStrip[1]));
            var detail = panel.FooterInfo(new PointF(foot.X + foot.Width / 2, foot.Y + foot.Height / 2));
            check($"Central (arranjo {code}): RENOVA abre os detalhes semanais do Codex",
                detail?.Sheet.Rows.Any(row => row.Label == "Semanal" && row.Sub?.Contains("(local)") == true) == true);
            var inside = inStrip.All(r => !r.IsEmpty && r.X >= -0.5f && r.Y >= -0.5f && r.Right <= strip.Width + 0.5f && r.Bottom <= strip.Height + 0.5f);
            var found = chosen.Select((id, i) => panel.FooterCardAt(new PointF(inStrip[i].X + inStrip[i].Width / 2, inStrip[i].Y + inStrip[i].Height / 2), false) == id).All(x => x);
            using var picture = panel.SceneStrip(0.5f, false);
            check($"Central (arranjo {code}): 3 cartões dentro, sem se cobrir e clicáveis", inside && Apart(inStrip) && found && picture is not null);
        }
        panel.FooterCard = 0;
        panel.CardsOnly = true;
        check("só os cartões: 3 cartões na ordem escolhida", panel.ShownCards.SequenceEqual(chosen) && Fits(panel));
        panel.CardsOnly = false;
        Theme.Modern = true;
        CardCatalog.Shift("pc", -1);
        CardCatalog.Shift("pc", 1);
        check("Moderno: 3 cartões na ordem escolhida", panel.ShownCards.SequenceEqual(chosen) && Fits(panel));
        Theme.Modern = false;

        CardCatalog.Reset();
        check("restaurar padrão volta o desenho de antes", (Read<int>(panel, "LogicalWidth"), Read<int>(panel, "TotalHeight")) == size && CardCatalog.All.Select(panel.RectOfCard).SequenceEqual(plain));

        // Mouse: a press that stays put is a click; one that travels moves the card.
        CreditChoice.Selected = "magnific";
        var scale = (float)typeof(MonitorForm).GetField("_scale", Hidden)!.GetValue(panel)!;
        Point At(string id, float x = .5f) { var r = panel.RectOfCard(id); return new((int)((r.X + r.Width * x) * scale), (int)((r.Y + r.Height * .6f) * scale)); }
        void Mouse(string method, Point p, MouseButtons button = MouseButtons.Left) =>
            typeof(MonitorForm).GetMethod(method, Hidden)!.Invoke(panel, [new MouseEventArgs(button, 1, p.X, p.Y, 0)]);
        var press = At("creative", .75f);
        Mouse("OnMouseDown", press);
        Mouse("OnMouseMove", press + new Size(3, 2));
        Mouse("OnMouseUp", press + new Size(3, 2));
        check("clique curto continua sendo clique (troca o serviço do Criativos)", CreditChoice.Selected != "magnific" && !CardCatalog.IsCustom);
        CreditChoice.Selected = "magnific";
        Mouse("OnMouseDown", At("pc"));
        Mouse("OnMouseMove", At("codex"));
        var carrying = panel.Dragging && panel.DropTargetForTests == "codex";
        using (var picture = panel.Snapshot(3, 1f)) { }
        Mouse("OnMouseUp", At("codex"));
        check("arrastar o PC até o Codex muda a ordem", carrying && !panel.Dragging && panel.ShownCards[0] == "pc" && panel.ShownCards[1] == "codex");
        CardCatalog.Reset();
        Mouse("OnMouseDown", At("creative"));
        Mouse("OnMouseMove", At("claude"));
        Mouse("OnMouseUp", At("claude"));
        check("arraste não dispara o clique do cartão", CreditChoice.Selected == "magnific" && panel.ShownCards[1] == "creative");
        CardCatalog.Reset();
        Mouse("OnMouseDown", At("claude"));
        Mouse("OnMouseMove", At("pc"));
        typeof(MonitorForm).GetMethod("AbortDrag", Hidden)!.Invoke(panel, null);
        Mouse("OnMouseUp", At("pc"));
        check("Esc cancela o arraste", !panel.Dragging && !CardCatalog.IsCustom);

        // Given up under the pointer: letting go neither moves nor clicks. The button is "held" for the capture check.
        panel.HeldButtons = () => MouseButtons.Left;
        void Lose() => typeof(MonitorForm).GetMethod("OnMouseCaptureChanged", Hidden)!.Invoke(panel, [EventArgs.Empty]);
        CreditChoice.Selected = "magnific";
        Mouse("OnMouseDown", At("creative", .75f));
        Mouse("OnMouseMove", At("claude"));
        Lose();
        Mouse("OnMouseUp", At("creative", .75f));
        check("captura perdida no meio do arraste: soltar não move nem clica", !panel.Dragging && !CardCatalog.IsCustom && CreditChoice.Selected == "magnific");
        Mouse("OnMouseDown", At("creative", .75f));
        CardCatalog.Shift("pc", -1);
        Mouse("OnMouseUp", At("creative", .75f));
        check("cartões mudaram com o botão apertado: soltar não clica", CreditChoice.Selected == "magnific");
        CardCatalog.Reset();
        Mouse("OnMouseDown", At("creative", .75f));
        Mouse("OnMouseUp", At("creative", .75f));
        check("o clique seguinte volta a valer", CreditChoice.Selected != "magnific");
        panel.HeldButtons = () => MouseButtons.None;

        // The destination is where the button went up, not the last move.
        Mouse("OnMouseDown", At("pc"));
        Mouse("OnMouseMove", At("codex"));
        Mouse("OnMouseUp", At("claude"));
        check("o destino vale pela posição em que o botão foi solto", panel.ShownCards[1] == "pc" && panel.ShownCards[0] == "codex");
        CardCatalog.Reset();
        CreditChoice.Selected = "magnific";
        Mouse("OnMouseDown", At("creative", .75f));
        Mouse("OnMouseMove", At("codex"));
        Mouse("OnMouseUp", At("creative", .75f));
        check("soltar de volta no próprio cartão não move nem clica", !CardCatalog.IsCustom && CreditChoice.Selected == "magnific");
    }

    private static void AdaptiveColumns(Action<string, bool> check)
    {
        check("automático prefere três colunas e equilibra quatro cartões",
            Enumerable.Range(1, 7).Select(n => PanelGrid.ColumnsFor(0, n, 1400, 640)).SequenceEqual([1, 2, 3, 2, 3, 3, 3]));
        check("a largura disponível limita a escolha, inclusive com escala alta",
            PanelGrid.ColumnsFor(3, 6, 880, 640) == 2 && PanelGrid.ColumnsFor(3, 6, 635, 640) == 1 &&
            PanelGrid.ColumnsFor(2, 6, 1400, 640) == 2 && PanelGrid.ColumnsFor(1, 6, 1400, 640) == 1);

        using var panel = NewPanel();
        var dpi = panel.DeviceDpi / 96f;
        void SizeTo(int w, int h) => panel.RestoreFreeBounds(new Rectangle(0, 0, (int)(w * dpi), (int)(h * dpi)));
        int FirstRow() => panel.ShownCards.Select(panel.RectOfCard).Count(r => r.Top == panel.RectOfCard(panel.ShownCards[0]).Top);
        T Field<T>(string name) => (T)typeof(MonitorForm).GetField(name, Hidden)!.GetValue(panel)!;
        Point Centre(RectangleF r)
        {
            var offset = Field<PointF>("_offset");
            var scale = Field<float>("_scale");
            return new((int)(offset.X + (r.X + r.Width / 2) * scale), (int)(offset.Y + (r.Y + r.Height / 2) * scale));
        }
        void Mouse(string method, Point p) =>
            typeof(MonitorForm).GetMethod(method, Hidden)!.Invoke(panel, [new MouseEventArgs(MouseButtons.Left, 1, p.X, p.Y, 0)]);
        bool TopFits()
        {
            var buttons = panel.KeyPartsForTests().TakeWhile(p => p.Id != "card0").Select(p => p.Rect).ToArray();
            return Apart(buttons) && buttons.All(r => r.Left >= 0 && r.Right <= Read<int>(panel, "LogicalWidth") && r.Bottom < 90);
        }
        try
        {
            foreach (var modern in new[] { false, true })
            {
                panel.Modern = modern;
                var style = modern ? "Moderno" : "Escritório";
                panel.PanelColumns = 0;
                SizeTo(1200, 900);
                check($"{style}: 3 × 2 com Rotina e PC na segunda linha", Fits(panel) && FirstRow() == 3 &&
                    panel.RectOfCard("todo").Top == panel.RectOfCard("pc").Top && panel.RectOfCard("todo").Top > panel.RectOfCard("codex").Bottom);
                CardCatalog.SetHidden("antigravity", true);
                CardCatalog.SetHidden("claude", true);
                check($"{style}: quatro em pares e sem espaços para os ocultos", Fits(panel) && FirstRow() == 2 &&
                    panel.RectOfCard("claude").IsEmpty && panel.RectOfCard("antigravity").IsEmpty);
                CardCatalog.SetHidden("creative", true);
                check($"{style}: Codex, Rotina e PC em uma linha", panel.ShownCards.SequenceEqual(["codex", "todo", "pc"]) &&
                    FirstRow() == 3 && Fits(panel));
                panel.PanelColumns = 2;
                var last = panel.RectOfCard("pc");
                check($"{style}: dois por linha e último centralizado", FirstRow() == 2 && Fits(panel) &&
                    Math.Abs(last.Left + last.Right - Read<int>(panel, "LogicalWidth")) <= 1);
                for (var s = 0; s < 20 && panel.KeyNavIdForTests != "card0"; s++) panel.PressDialogKeyForTests(Keys.Tab);
                panel.PressDialogKeyForTests(Keys.Control | Keys.Right);
                check($"{style}: Ctrl + direita atravessa ocultos e conserva o foco", panel.KeyNavIdForTests == "card0" &&
                    panel.ShownCards.SequenceEqual(["todo", "codex", "pc"]) && Fits(panel));
                CardCatalog.Reset();
                panel.PanelColumns = 3;
                SizeTo(402, 376);
                check($"{style}: janela estreita, uma coluna, cabeçalho inteiro", FirstRow() == 1 && TopFits() && Fits(panel) &&
                    Field<float>("_scrollMax") > 0 && Read<int>(panel, "LogicalWidth") * Field<float>("_scale") <= panel.ClientSize.Width + 1);
                for (var s = 0; s < 25 && panel.KeyNavIdForTests != "pc"; s++) panel.PressDialogKeyForTests(Keys.Tab);
                var pc = panel.RectOfCard("pc");
                var offset = Field<PointF>("_offset").Y;
                var scale = Field<float>("_scale");
                check($"{style}: a rolagem acompanha o foco do teclado", panel.KeyNavIdForTests == "pc" && offset < 0 &&
                    pc.Top * scale + offset >= 0 && pc.Bottom * scale + offset <= panel.ClientSize.Height + 1);
                panel.PressDialogKeyForTests(Keys.Home);
                check($"{style}: Home devolve a barra de ferramentas", Field<float>("_scroll") == 0);
                using (var shot = panel.Snapshot(4, new Size(1000, 790)))
                    check($"{style}: a prévia não altera a grade e a rolagem da janela",
                        panel.RectOfCard("pc") == pc && Field<float>("_scroll") == 0 && Field<float>("_scrollMax") > 0);
                for (var s = 0; s < 20 && panel.KeyNavIdForTests != "card0"; s++) panel.PressDialogKeyForTests(Keys.Tab);
                var start = Centre(panel.RectOfCard("codex"));
                var edge = new Point(start.X, panel.ClientSize.Height - 1);
                var outside = !panel.ClientRectangle.Contains(Centre(pc));
                Mouse("OnMouseDown", start);
                Mouse("OnMouseMove", edge);
                var drag = typeof(MonitorForm).GetMethod("ScrollDrag", Hidden)!;
                for (var t = 0; t < 240 && Field<float>("_scroll") < Field<float>("_scrollMax"); t++) drag.Invoke(panel, [edge]);
                var end = Centre(pc);
                Mouse("OnMouseUp", end);
                check($"{style}: arraste pela borda até a última linha", outside && panel.ClientRectangle.Contains(end) &&
                    !panel.Dragging && panel.ShownCards[^1] == "codex");
                CardCatalog.Reset();
                SizeTo(1200, 900);
                check($"{style}: largura restaurada recupera a preferência", panel.PanelColumns == 3 && FirstRow() == 3 && Fits(panel));
            }
        }
        finally
        {
            panel.Modern = false;
            CardCatalog.Load(null, null);
        }
    }

#if WITH_CENTRAL
    private static void Central(Action<string, bool> check, StringBuilder log)
    {
        foreach (var size in new[] { 46, 58, 69, 92 })   // 100%, 125%, 150%, 200%
        {
            using var b = CentralForm.FloatButtonImage(size, Theme.Orange, null, false, false);
            var partial = 0;
            for (var y = 0; y < b.Height; y++) for (var x = 0; x < b.Width; x++) if (b.GetPixel(x, y).A is > 0 and < 255) partial++;
            check($"botão redondo, {size} px: cantos vazios, curva com meios-tons, cheio por dentro", b.Width == size && b.Height == size && b.GetPixel(0, 0).A == 0 && b.GetPixel(size - 1, size - 1).A == 0 &&
                partial >= size && b.GetPixel(size / 2, size / 2).A == 255 && b.GetPixel(size / 2, 2).A > 200 && b.GetPixel(2, size / 2).A > 200);
            // Epo's face in the middle: the dark screen between the eyes, an eye beside it, the circle's colour around.
            var mid = b.GetPixel(size / 2, size / 2 + (int)(2.6f * size / 46f));
            var eye = b.GetPixel(size / 2 - (int)((2.7f + 1.6f) * size / 46f), size / 2 + (int)(2.6f * size / 46f));
            check($"botão redondo, {size} px: rosto do Epo (tela escura, olho ciano, círculo laranja)", mid.R < 60 && mid.G < 70 && mid.B < 80
                && eye.B > 180 && eye.G > 170 && eye.R < 190 && b.GetPixel(size / 2, size - 4).R > 180 && b.GetPixel(size / 2, size - 4).B < 90);
        }
        using (var blue = CentralForm.FloatButtonImage(46, Theme.Blue, Theme.Amber, false, false))
            check("botão do ChatGPT é azul e o aviso é um ponto âmbar no alto à direita", blue.GetPixel(23, 42).B > 180 && blue.GetPixel(23, 42).R < 90
                && blue.GetPixel(46 - 6, 6) is { R: > 200, G: > 140, B: < 120 });
        check("99,6% usado ainda não é esgotado; 100% é", !new LimitWindow("x", 99.6, null).UsedUp && new LimitWindow("x", 100, null).UsedUp && new LimitWindow("x", 99.95, null).UsedUp && !new LimitWindow("x", 99.94, null).UsedUp);
        var agent = CentralSettings.FromJson("{\"FloatAgent\":\"codex\"}");
        check("o chat sobre os sites lembra a última IA (e vem no Claude)", agent.FloatAgent == "codex" && new CentralSettings().FloatAgent == "claude");

        using var panel = NewPanel();
        var position = "bottom";
        var scene = new CentralScene(new PanelScene(panel.SceneStripSizeOf, card => panel.FooterCard = card, (zoom, tick) => panel.SceneStrip(zoom, tick), () => 200, panel.FooterClick, panel.FooterWheel, panel.FooterHot)
        {
            Items = () => panel.CardCount, Rooms = () => panel.FooterHasRooms, CardAt = panel.FooterCardAt, CardBounds = panel.FooterCardBounds,
            Revision = () => panel.SceneRevision,
        });
        scene.Position = () => position;
        scene.CardsOnly = () => panel.CardsOnly || panel.Modern;
        var missing = 0;
        scene.MissingHeight = () => missing;
        string? menuFor = null;
        scene.CardMenu = (id, _) => menuFor = id;
        using var window = new Form { FormBorderStyle = FormBorderStyle.None, StartPosition = FormStartPosition.Manual, Location = new Point(-9000, -9000), ShowInTaskbar = false, ClientSize = new Size(1600, 880) };
        // A top-level window is clamped by the display. Use a real child surface to
        // exercise the requested sizes (and the 38px address bar) on small CI desktops.
        var host = new Panel { ClientSize = new Size(1600, 880) };
        window.Controls.Add(host);
        var page = new Panel { Dock = DockStyle.Fill };
        host.Controls.Add(scene);
        host.Controls.Add(page);
        page.BringToFront();
        window.Show();
        void Settle()
        {
            for (var i = 0; i < 4; i++) { scene.Relayout(); Application.DoEvents(); host.PerformLayout(); Application.DoEvents(); }
        }
        bool AllInside(IReadOnlyList<string> cards) => cards.All(id => scene.CardRectForTests(id) is { IsEmpty: false } r &&
            r.Left >= -0.5f && r.Top >= -0.5f && r.Right <= scene.Width + 0.5f && r.Bottom <= scene.Height + 0.5f);

        foreach (var (shape, w, h) in new[] { ("horizontal", 1600, 880), ("vertical", 900, 1500) })
            foreach (var style in new[] { "Escritório", "Só os cartões", "Moderno" })
            {
                host.ClientSize = new Size(w, h);
                Theme.Modern = style == "Moderno";
                panel.CardsOnly = style == "Só os cartões";
                foreach (var where in new[] { "bottom", "right" })
                {
                    position = where;
                    Settle();
                    var right = where == "right";
                    var fits = right ? scene.Dock == DockStyle.Right && scene.Width <= host.ClientSize.Width * 0.46f && scene.Height == host.ClientSize.Height
                        : scene.Dock == DockStyle.Bottom && scene.Width == host.ClientSize.Width && scene.Height <= host.ClientSize.Height * 0.62f;
                    check($"{style}, janela {shape}, {(right ? "à direita" : "embaixo")}: lugar certo e os 6 cartões inteiros ({scene.Dock} {scene.Width}x{scene.Height})", fits && AllInside(panel.ShownCards));
                }
                // The T3 tab has no address row, a site has one 38 px tall: the column keeps its width and its cards their place.
                position = "right";
                missing = 38;
                Settle();
                var tall = (scene.Width, Middle: scene.CardCenterForTests("codex"));
                host.ClientSize = new Size(w, h - 38);
                missing = 0;
                Settle();
                var below = scene.CardCenterForTests("codex");
                check($"{style}, janela {shape}: a coluna não muda de largura entre o T3 e um site ({tall.Width} e {scene.Width})",
                    scene.Width == tall.Width && tall.Middle is { } a && below is { } b && Math.Abs(a.Y - 38 - b.Y) <= 2 && a.X == b.X);
            }

        // Three cards, reordered, in the Central; then a drag there.
        Theme.Modern = false;
        panel.CardsOnly = false;
        CardCatalog.Load(["claude", "codex", "pc"], ["antigravity", "creative", "todo"]);
        foreach (var (w, h) in new[] { (1600, 880), (900, 1500) })
            foreach (var where in new[] { "bottom", "right" })
            {
                host.ClientSize = new Size(w, h);
                position = where;
                Settle();
                check($"3 cartões na Central {w}x{h} {where}: inteiros e dentro", panel.ShownCards.SequenceEqual(["claude", "codex", "pc"]) && AllInside(panel.ShownCards));
            }
        CardCatalog.Load(null, null);
        host.ClientSize = new Size(1600, 880);
        position = "bottom";
        Settle();
        void Mouse(string method, Point p, MouseButtons button = MouseButtons.Left) =>
            typeof(CentralScene).GetMethod(method, Hidden)!.Invoke(scene, [new MouseEventArgs(button, 1, p.X, p.Y, 0)]);
        Point Card(string id) => scene.CardCenterForTests(id)!.Value;
        CreditChoice.Selected = "magnific";
        Mouse("OnMouseDown", Card("creative"));
        Mouse("OnMouseUp", Card("creative"));
        check("Central: clique curto continua sendo clique", CreditChoice.Selected != "magnific" && !CardCatalog.IsCustom);
        Settle();
        Mouse("OnMouseDown", Card("pc"));
        Mouse("OnMouseMove", Card("codex"));
        var carrying = scene.Dragging;
        using (var picture = new Bitmap(scene.Width, scene.Height)) scene.DrawToBitmap(picture, new Rectangle(0, 0, scene.Width, scene.Height));
        Mouse("OnMouseUp", Card("codex"));
        check("Central: arrastar muda a ordem no painel e na Central", carrying && !scene.Dragging && panel.ShownCards[0] == "pc");
        CardCatalog.Reset();
        Settle();
        Mouse("OnMouseDown", Card("claude"));
        Mouse("OnMouseMove", Card("todo"));
        scene.PressEscapeForTests();
        Mouse("OnMouseUp", Card("todo"));
        check("Central: Esc cancela o arraste", !scene.Dragging && !CardCatalog.IsCustom);

        scene.HeldButtons = () => MouseButtons.Left;
        foreach (var (why, give) in new (string, Action)[]
        {
            ("captura perdida", () => typeof(CentralScene).GetMethod("OnMouseCaptureChanged", Hidden)!.Invoke(scene, [EventArgs.Empty])),
            ("layout refeito", scene.Relayout),
            ("janela redimensionada", () => { host.ClientSize = new Size(1500, 860); Application.DoEvents(); }),
        })
            foreach (var carried in new[] { true, false })
            {
                Settle();
                CreditChoice.Selected = "magnific";
                var at = Card("creative");
                Mouse("OnMouseDown", at);
                if (carried) Mouse("OnMouseMove", Card("codex"));
                give();
                Mouse("OnMouseUp", Card("creative"));
                check($"Central: {why} {(carried ? "no arraste" : "com o botão apertado")}: soltar não move nem clica", !scene.Dragging && !CardCatalog.IsCustom && CreditChoice.Selected == "magnific");
                host.ClientSize = new Size(1600, 880);
            }
        scene.HeldButtons = () => MouseButtons.None;
        Settle();
        Mouse("OnMouseDown", Card("pc"));
        Mouse("OnMouseMove", Card("codex"));
        Mouse("OnMouseUp", Card("claude"));
        check("Central: o destino vale pela posição em que o botão foi solto", panel.ShownCards[0] == "codex" && panel.ShownCards[1] == "pc");
        CardCatalog.Reset();
        Settle();
        Mouse("OnMouseUp", Card("claude"), MouseButtons.Right);
        check("Central: clique direito num cartão sem ação própria abre o menu", menuFor == "claude");
        menuFor = null;
        var asked = 0;
        void Asked() => asked++;
        panel.CreditsSettingsRequested += Asked;
        Mouse("OnMouseUp", Card("creative"), MouseButtons.Right);
        panel.CreditsSettingsRequested -= Asked;
        check("Central: clique direito no Criativos continua abrindo Créditos", menuFor is null && asked == 1);

        // Only the cards on the right of a huge window stop at the
        // largest zoom, and what is left over is all under them (it was split above and below).
        Theme.Modern = true;
        position = "right";
        host.ClientSize = new Size(3840, 2160);
        Settle();
        var (first, last) = (scene.CardRectForTests(panel.ShownCards[0]), scene.CardRectForTests(panel.ShownCards[^1]));
        check($"Moderno, janela 3840x2160 à direita: zoom no máximo, cartões no alto e a sobra só embaixo (de {first.Top:0} a {last.Bottom:0} px de {scene.Height}; coluna de {scene.Width} px)",
            scene.Dock == DockStyle.Right && first.Top is >= 0 and < 40 && last.Bottom < scene.Height - 500 && scene.Width < 3840 * 0.3f && AllInside(panel.ShownCards));
        host.ClientSize = new Size(1920, 1040);
        Settle();
        (first, last) = (scene.CardRectForTests(panel.ShownCards[0]), scene.CardRectForTests(panel.ShownCards[^1]));
        check($"Moderno, janela 1920x1040 à direita: os cartões vão de cima a baixo da coluna (de {first.Top:0} a {last.Bottom:0} px de {scene.Height})",
            first.Top is >= 0 and < 30 && last.Bottom > scene.Height - 30 && scene.Width <= 1920 * 0.37f + 1 && AllInside(panel.ShownCards));

        // The divider (same day, "arrastando essa barrinha de divisão"), with the rooms and their cards: the column ends no
        // wider than the size chosen, that size is what is saved, every card stays whole in it, and a card's own right
        // click and drag are as before.
        Theme.Modern = false;
        var chosen = 0.0;
        scene.UserShare = side => side == "right" ? chosen : 0;
        scene.SaveShare = (side, share) => { if (side == "right") chosen = share; return true; };
        Settle();
        var wide = scene.Width;
        Point OnGrip() => new(scene.GripRectForTests.Width / 2, scene.Height / 2);
        // (In points of the screen: the column's own edge moves under the pointer as it is sized.)
        var edge = scene.PointToScreen(OnGrip());
        void Pull(string method, int dx) { Mouse(method, scene.PointToClient(new Point(edge.X + dx, edge.Y))); Application.DoEvents(); }
        Pull("OnMouseDown", 0);
        Pull("OnMouseMove", 60);
        var (pulled, carriedGrip) = (scene.Width, scene.GripDraggingForTests);
        Pull("OnMouseUp", 60);
        Settle();
        check($"Escritório, divisor à direita: 60 px para dentro, a coluna vai de {wide} para {pulled} px, fica nela ({scene.Width}) e é gravada ({chosen:0.####})",
            carriedGrip && pulled <= wide - 59 && Math.Abs(scene.Width - pulled) <= 1 && chosen > 0 && Math.Abs(chosen * 1920 - pulled) <= 1.5 && AllInside(panel.ShownCards) && !CardCatalog.IsCustom);

        // At every fit the Central asks the panel for the size of the arrangements it is not using. Each
        // of those sizes counted as two changes of the scene (there and back), so the picture kept was never of the
        // revision in use and a drag of the divider, or of the window's edge, drew every room and card at every move.
        var (revision, inUse) = (panel.SceneRevision, panel.FooterCard);
        var measured = new[] { 0f, -1f, -2f, -3f, -4f, 2 * MonitorForm.FooterGridCode + MonitorForm.GridCellMin }.Select(panel.SceneStripSizeOf).ToList();
        check("painel: medir um arranjo do rodapé que não está em uso não conta como desenho novo (mesma revisão, mesmo arranjo)",
            panel.SceneRevision == revision && panel.FooterCard == inUse && measured.All(size => size.Width > 0 && size.Height > 0) && measured.Distinct().Count() > 1);
        panel.FooterCard = inUse == -3f ? -2f : -3f;
        var counted = panel.SceneRevision > revision;
        panel.FooterCard = inUse;
        check("painel: trocar de fato o arranjo do rodapé continua sendo um desenho novo", counted && panel.FooterCard == inUse);
        Settle();
        edge = scene.PointToScreen(OnGrip());
        var before = scene.Width;
        // Outwards, back towards the automatic width: every size on the way is one the column can have.
        Pull("OnMouseDown", 0);
        Pull("OnMouseMove", -8);
        var drawn = scene.RenderCountForTests;
        // (Not pumped: the eight moves come within CentralScene.SizingGapMs of each other, as under a real pointer.)
        for (var step = 2; step <= 9; step++) Mouse("OnMouseMove", scene.PointToClient(new Point(edge.X - step * 4, edge.Y)));
        var (during, sized) = (scene.RenderCountForTests - drawn, scene.Width);
        Pull("OnMouseUp", -36);
        Settle();
        check($"Escritório, divisor à direita, painel de verdade: oito passos do arraste não redesenham tudo a cada um ({during} de 8) e a coluna acompanha ({before} → {sized} px)",
            during < 8 && sized >= before + 30 && sized <= wide && Math.Abs(scene.Width - sized) <= 1 && AllInside(panel.ShownCards) && !CardCatalog.IsCustom);
        menuFor = null;
        Mouse("OnMouseUp", Card("claude"), MouseButtons.Right);
        var menuOpened = menuFor == "claude";
        Mouse("OnMouseDown", Card("pc"));
        Mouse("OnMouseMove", Card("codex"));
        Mouse("OnMouseUp", Card("codex"));
        check("Escritório, divisor à direita: com o tamanho escolhido, o clique direito e o arraste de um cartão continuam os mesmos", menuOpened && panel.ShownCards[0] == "pc");
        CardCatalog.Reset();
        Settle();
        Mouse("OnMouseDown", OnGrip());
        Mouse("OnMouseUp", OnGrip());
        typeof(CentralScene).GetMethod("OnMouseDown", Hidden)!.Invoke(scene, [new MouseEventArgs(MouseButtons.Left, 2, OnGrip().X, OnGrip().Y, 0)]);
        Mouse("OnMouseUp", OnGrip());
        Settle();
        check($"Escritório, divisor à direita: dois cliques voltam ao tamanho automático ({scene.Width} px)", chosen == 0 && scene.Width == wide && !CardCatalog.IsCustom);

        // A narrow window, only the cards along the bottom, the divider pulled all the way down. The
        // footer stops at the height its two rows need; it stopped at one row's, with the cards cut off at the top and bottom.
        Theme.Modern = true;
        position = "bottom";
        host.ClientSize = new Size(860, 900);
        var kept = 0.0;
        scene.UserShare = side => side == "bottom" ? kept : 0;
        scene.SaveShare = (side, share) => { if (side == "bottom") kept = share; return true; };
        Settle();
        var tallest = scene.Height;
        var bar = scene.PointToScreen(new Point(scene.Width / 2, scene.GripRectForTests.Height / 2));
        void Drop(string method, int dy) { Mouse(method, scene.PointToClient(new Point(bar.X, bar.Y + dy))); Application.DoEvents(); }
        Drop("OnMouseDown", 0);
        Drop("OnMouseMove", 2000);
        var lowest = scene.Height;
        Drop("OnMouseUp", 2000);
        Settle();
        check($"Moderno, janela 860x900, divisor embaixo puxado até o fim: o rodapé para em {lowest} px (o automático tem {tallest}), fica nele ({scene.Height}) e os 6 cartões continuam inteiros",
            scene.Dock == DockStyle.Bottom && lowest <= tallest && lowest >= 250 && Math.Abs(scene.Height - lowest) <= 1 && kept > 0 && AllInside(panel.ShownCards));
        Theme.Modern = false;
        (scene.UserShare, scene.SaveShare) = (_ => 0, null);
        window.Close();
    }
#endif
}
