using System.Text;
using System.Text.Json.Nodes;
using AIUsageMonitor;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;

namespace QuotaDesk.Desktop.Modulos.Configuracoes;

/// <summary>
/// Stage 2 module "configuracoes": applies saved refresh intervals on start and exposes "Configurações…"
/// in the tray and panel menus.
/// </summary>
internal sealed class ConfiguracoesModule : Module
{
    private ModuleHost? _host;
    private (int Visible, int Hidden) _intervals;

    public override string Id => "configuracoes";
    public override string Name => "Configurações";
    public override int Order => 80;

    public override void Start(ModuleHost host)
    {
        _host = host;
        var (visible, hidden) = _intervals = SettingsRules.ReadIntervals(host.ExtraSetting);
        host.SetRefreshInterval(TimeSpan.FromSeconds(visible), TimeSpan.FromSeconds(hidden));
    }

    public override IEnumerable<ModuleMenuItem> MenuItems() =>
    [
        new ModuleMenuItem("Configurações…", OpenWindow)
    ];

    private void OpenWindow()
    {
        if (_host is not { } host) return;
        host.ShowWindow("configuracoes", () => new ConfiguracoesWindow(new LiveSettingsBackend(host, _intervals)));
    }

    /// <summary>
    /// Preview variants: default (3 base cards), "com-pc" (with Computador module card),
    /// "aviso" (customized cards + inline warning banner). Never touches user files or Autostart.
    /// </summary>
    public override Window? PreviewWindow(ModulePreview context)
    {
        return context.Variant switch
        {
            "com-pc" => new ConfiguracoesWindow(new PreviewSettingsBackend(context.Model, withPcCard: true)),
            "aviso" => new ConfiguracoesWindow(
                new PreviewSettingsBackend(
                    context.Model,
                    withPcCard: false,
                    settings: new AppSettings
                    {
                        CardOrder = ["claude", "codex", "antigravity", "creative", "todo", "pc"],
                        HiddenCards = ["antigravity"],
                        NotifyRenderDone = false
                    },
                    visibleSeconds: 15,
                    hiddenSeconds: 300),
                initialWarning: CardCatalog.SaveFailedText),
            _ => new ConfiguracoesWindow(new PreviewSettingsBackend(context.Model, withPcCard: false))
        };
    }

    public override void SelfTest(ModuleChecks checks)
    {
        var previousSettings = Modules.Settings;
        var previousExtra = Modules.ExtraSettings;
        try
        {
            CheckCardRules(checks);
            CheckIntervalRules(checks);
            CheckSettingsPersistence(checks);
            CheckWindowAndRevert(checks);
        }
        finally
        {
            Modules.UseSettings(previousSettings);
            Modules.UseExtraSettings(previousExtra);
        }
    }

    private static void CheckCardRules(ModuleChecks checks)
    {
        IReadOnlyList<string> baseCards = ["codex", "claude", "antigravity"];
        var s = new AppSettings();

        // 1. Only existing cards appear (pc does not exist here; creative/todo never appear).
        var initial = SettingsRules.OrderedAvailableCards(baseCards, s.CardOrder);
        checks.Check("lista de cartões mostra apenas os existentes (sem pc, criativos nem rotina)",
            initial.SequenceEqual(["codex", "claude", "antigravity"]), string.Join(",", initial));

        // 2. Reordering up/down works and ignores out-of-bounds shifts.
        checks.Check("subir o primeiro cartão é recusado", !SettingsRules.TryApplyShift(s, baseCards, "codex", -1));
        checks.Check("descer o último cartão é recusado", !SettingsRules.TryApplyShift(s, baseCards, "antigravity", +1));
        var shiftedUp = SettingsRules.TryApplyShift(s, baseCards, "claude", -1);
        var afterUp = SettingsRules.OrderedAvailableCards(baseCards, s.CardOrder);
        checks.Check("subir Claude coloca Claude antes de Codex",
            shiftedUp && afterUp.SequenceEqual(["claude", "codex", "antigravity"]), string.Join(",", afterUp));

        // 3. Reordering with "pc" present moves pc cleanly while keeping Windows-only ids intact in CardOrder.
        IReadOnlyList<string> withPc = ["codex", "claude", "antigravity", "pc"];
        var shiftedPc = SettingsRules.TryApplyShift(s, withPc, "pc", -1);
        var orderWithPc = SettingsRules.OrderedAvailableCards(withPc, s.CardOrder);
        checks.Check("subir cartão pc quando existe o posiciona acima de Antigravity",
            shiftedPc && orderWithPc.SequenceEqual(["claude", "codex", "pc", "antigravity"]), string.Join(",", orderWithPc));

        // 4. Hiding cards and refusing to hide the last visible card.
        var hide1 = SettingsRules.TryApplyHidden(s, baseCards, "antigravity", true, out var ref1);
        var hide2 = SettingsRules.TryApplyHidden(s, baseCards, "codex", true, out var ref2);
        var hideLast = SettingsRules.TryApplyHidden(s, baseCards, "claude", true, out var refLast);
        var visibleNow = SettingsRules.VisibleCards(baseCards, s.CardOrder, s.HiddenCards);
        checks.Check("ocultar cartões funciona e recusa ocultar o último visível",
            hide1 && ref1 is null && hide2 && ref2 is null &&
            !hideLast && refLast == CardCatalog.LastOneHint &&
            visibleNow.SequenceEqual(["claude"]),
            $"visíveis={string.Join(",", visibleNow)} recusa={refLast}");

        // 5. Preserves hidden flags of unavailable cards (e.g., Windows-only "todo") on hide/reset.
        s.HiddenCards = ["antigravity", "todo"];
        var resetDone = SettingsRules.ApplyResetCards(s, baseCards);
        var afterReset = SettingsRules.OrderedAvailableCards(baseCards, s.CardOrder);
        var visibleAfterReset = SettingsRules.VisibleCards(baseCards, s.CardOrder, s.HiddenCards);
        checks.Check("restaurar padrão devolve ordem e visibilidade sem perder cartões alheios",
            resetDone &&
            s.CardOrder is null &&
            afterReset.SequenceEqual(["codex", "claude", "antigravity"]) &&
            visibleAfterReset.SequenceEqual(["codex", "claude", "antigravity"]) &&
            s.HiddenCards is ["todo"] &&
            !SettingsRules.IsCustomCards(s, baseCards),
            $"ordem={string.Join(",", afterReset)} ocultos={string.Join(",", s.HiddenCards ?? [])}");
    }

    private static void CheckIntervalRules(ModuleChecks checks)
    {
        checks.Check("clamp de intervalo visível (abaixo, dentro, acima, NaN)",
            SettingsRules.ClampVisibleSeconds(0) == 2 &&
            SettingsRules.ClampVisibleSeconds(1) == 2 &&
            SettingsRules.ClampVisibleSeconds(15) == 15 &&
            SettingsRules.ClampVisibleSeconds(999) == 300 &&
            SettingsRules.ClampVisibleSeconds(double.NaN) == 5);

        checks.Check("clamp de intervalo oculto (abaixo, dentro, acima, infinito)",
            SettingsRules.ClampHiddenSeconds(-10) == 10 &&
            SettingsRules.ClampHiddenSeconds(5) == 10 &&
            SettingsRules.ClampHiddenSeconds(180) == 180 &&
            SettingsRules.ClampHiddenSeconds(99999) == 3600 &&
            SettingsRules.ClampHiddenSeconds(double.PositiveInfinity) == 60);

        // Missing or non-numeric JSON falls back to defaults; out-of-range numeric JSON clamps cleanly.
        var (defV, defH) = SettingsRules.ReadIntervals(_ => null);
        checks.Check("intervalos ausentes voltam ao padrão (5 s / 60 s)", defV == 5 && defH == 60);

        var (badV, badH) = SettingsRules.ReadIntervals(k => k == SettingsRules.VisibleIntervalKey ? JsonValue.Create("texto") : JsonValue.Create(true));
        checks.Check("intervalos inválidos no JSON voltam ao padrão", badV == 5 && badH == 60);

        var (clampedV, clampedH) = SettingsRules.ReadIntervals(k => k == SettingsRules.VisibleIntervalKey ? JsonValue.Create(1) : JsonValue.Create(7200));
        checks.Check("intervalos fora da faixa no JSON são limitados", clampedV == 2 && clampedH == 3600);

        var customList = SettingsRules.OptionsWithCurrent(SettingsRules.VisiblePresets, 45);
        checks.Check("valor customizado do JSON entra na lista ordenada",
            customList.Contains(45) && customList.SequenceEqual(customList.OrderBy(x => x)));
    }

    private static void CheckSettingsPersistence(ModuleChecks checks)
    {
        var path = Path.Combine(checks.Work, "settings.json");
        File.WriteAllText(path, """
            {
              "ChaveWindowsFutura": 123,
              "ObjetoDesconhecido": { "ativo": true, "nome": "ação" },
              "NotifyRenewals": true,
              "CloseOnClickOutside": true
            }
            """, new UTF8Encoding(false));

        var loaded = Modules.LoadSettings(path);
        loaded.NotifyRenewals = false;
        loaded.NotifyPlanChanges = false;
        loaded.NotifyPcAlerts = false;
        loaded.NotifyRenderDone = false;
        loaded.CloseOnClickOutside = false;
        SettingsRules.TryApplyShift(loaded, ["codex", "claude", "antigravity"], "claude", -1);

        var saved = Modules.SaveSettings(loaded, extra => SettingsRules.WriteIntervals(extra, 15, 180), path);
        var raw = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        var reloaded = Modules.LoadSettings(path);
        var (vis, hid) = SettingsRules.ReadIntervals(k => raw.TryGetPropertyValue(k, out var n) ? n : null);

        checks.Check("settings.json grava todas as opções e preserva chaves desconhecidas intactas",
            saved &&
            raw["ChaveWindowsFutura"]?.GetValue<int>() == 123 &&
            raw["ObjetoDesconhecido"]?["ativo"]?.GetValue<bool>() == true &&
            raw["ObjetoDesconhecido"]?["nome"]?.GetValue<string>() == "ação" &&
            !reloaded.NotifyRenewals && !reloaded.NotifyPlanChanges && !reloaded.NotifyPcAlerts && !reloaded.NotifyRenderDone &&
            !reloaded.CloseOnClickOutside &&
            reloaded.CardOrder is ["claude", "codex", "antigravity", "creative", "todo", "pc"] &&
            vis == 15 && hid == 180,
            $"saved={saved} vis={vis} hid={hid}");
    }

    private static void CheckWindowAndRevert(ModuleChecks checks)
    {
        Offscreen.Start();

        // 1. Live UI interaction + save failure revert + warning test (never touches real Autostart or user disk).
        var backend = new TestSettingsBackend(withPcModule: false);
        var window = new ConfiguracoesWindow(backend);
        try
        {
            checks.Check("janela sem módulo pc não mostra cartão pc, Monitorar o computador nem Problemas do computador",
                !window.CardRowsForTests.ContainsKey("pc") &&
                window.PcMonitorCheckForTests is null &&
                window.NotifyPcAlertsCheckForTests is null &&
                window.CardRowsForTests.Keys.SequenceEqual(["codex", "claude", "antigravity"]));

            checks.Check("texto real de Iniciar com o sistema difere da prévia",
                LiveSettingsBackend.ResolveAutostartHint(readOnly: false, supported: true) ==
                "Abre o QuotaDesk ao entrar na sessão, sem mostrar o painel." &&
                !LiveSettingsBackend.ResolveAutostartHint(readOnly: false, supported: true).Contains("prévia", StringComparison.OrdinalIgnoreCase));

            checks.Check("iniciar com o sistema nunca fica ligado em teste",
                window.AutostartCheckForTests.IsChecked == false && !window.AutostartCheckForTests.IsEnabled);

            // Simulate clicking NotifyRenewals when save FAILS -> must revert checkbox and show warning.
            backend.FailNextSave = true;
            SimulateCheckClick(window.NotifyRenewalsCheckForTests);
            checks.Check("falha ao salvar opção reverte marcação e avisa",
                window.NotifyRenewalsCheckForTests.IsChecked == true &&
                backend.Settings.NotifyRenewals &&
                window.WarningMessage.Length > 0 &&
                backend.Warnings.Count == 1,
                $"checked={window.NotifyRenewalsCheckForTests.IsChecked} aviso={window.WarningMessage}");

            // Simulate hiding a card when save FAILS -> must revert checkbox and show warning.
            backend.FailNextSave = true;
            SimulateCheckClick(window.CardRowsForTests["antigravity"].Toggle);
            checks.Check("falha ao ocultar cartão reverte marcação e avisa",
                window.CardRowsForTests["antigravity"].Toggle.IsChecked == true &&
                backend.Settings.HiddenCards is null &&
                window.WarningMessage == CardCatalog.SaveFailedText &&
                backend.Warnings.Count == 2);

            // Simulate clicking Up button when save FAILS -> must keep order and warn.
            backend.FailNextSave = true;
            SimulateButtonClick(window.CardRowsForTests["claude"].Up);
            checks.Check("falha ao reordenar cartão mantém ordem e avisa",
                window.CardRowsForTests.Keys.SequenceEqual(["codex", "claude", "antigravity"]) &&
                backend.Settings.CardOrder is null &&
                window.WarningMessage == CardCatalog.SaveFailedText &&
                backend.Warnings.Count == 3);

            // Successful Up click reorders cards in UI and settings.
            SimulateButtonClick(window.CardRowsForTests["claude"].Up);
            checks.Check("botão Subir reordena cartões na janela e ativa Restaurar padrão",
                window.CardRowsForTests.Keys.SequenceEqual(["claude", "codex", "antigravity"]) &&
                window.ResetCardsButtonForTests.IsEnabled &&
                window.WarningMessage.Length == 0);

            // Simulate changing refresh interval when save FAILS -> must revert combo and NOT apply interval.
            backend.FailNextSave = true;
            var oldIndex = window.VisibleIntervalComboForTests.SelectedIndex;
            var newIndex = oldIndex == 0 ? 1 : 0;
            window.VisibleIntervalComboForTests.SelectedIndex = newIndex;
            checks.Check("falha ao salvar intervalo reverte seleção, avisa e não aplica no Board",
                window.VisibleIntervalComboForTests.SelectedIndex == oldIndex &&
                backend.AppliedIntervals.Count == 0 &&
                window.WarningMessage == SettingsRules.IntervalSaveFailedText &&
                backend.Warnings.Count == 4);

            // Successful interval change saves and applies immediately.
            window.VisibleIntervalComboForTests.SelectedIndex = newIndex;
            checks.Check("intervalo salvo aplica imediatamente e limpa aviso",
                window.VisibleIntervalComboForTests.SelectedIndex == newIndex &&
                backend.AppliedIntervals.Count == 1 &&
                window.WarningMessage.Length == 0);

            // Hide two cards then attempt to hide the last visible card via real CheckBox click -> refused with hint.
            SimulateCheckClick(window.CardRowsForTests["antigravity"].Toggle);
            SimulateCheckClick(window.CardRowsForTests["codex"].Toggle);
            SimulateCheckClick(window.CardRowsForTests["claude"].Toggle);
            checks.Check("janela recusa ocultar o último cartão visível e mantém marcado",
                window.CardRowsForTests["claude"].Toggle.IsChecked == true &&
                window.WarningMessage == CardCatalog.LastOneHint);

            // Reset button restores all cards.
            SimulateButtonClick(window.ResetCardsButtonForTests);
            checks.Check("botão Restaurar padrão reexibe todos os cartões na ordem padrão",
                window.CardRowsForTests.Keys.SequenceEqual(["codex", "claude", "antigravity"]) &&
                window.CardRowsForTests["antigravity"].Toggle.IsChecked == true &&
                window.CardRowsForTests["codex"].Toggle.IsChecked == true &&
                window.CardRowsForTests["claude"].Toggle.IsChecked == true &&
                !window.ResetCardsButtonForTests.IsEnabled);
        }
        finally
        {
            window.Close();
        }

        // 2. When Autostart is supported in backend and SetAutostart fails -> checkbox reverts and warns.
        var autoBackend = new TestSettingsBackend(withPcModule: true, autostartSupported: true) { FailAutostart = true };
        var autoWindow = new ConfiguracoesWindow(autoBackend);
        try
        {
            checks.Check("janela com módulo pc mostra cartão Computador, Monitorar o computador e Problemas do computador",
                autoWindow.CardRowsForTests.ContainsKey("pc") &&
                autoWindow.PcMonitorCheckForTests is not null &&
                autoWindow.NotifyPcAlertsCheckForTests is not null);

            SimulateCheckClick(autoWindow.AutostartCheckForTests);
            checks.Check("falha em Iniciar com o sistema reverte marcação e exibe motivo",
                autoWindow.AutostartCheckForTests.IsChecked == false &&
                autoWindow.WarningMessage.Contains("permissão negada", StringComparison.Ordinal) &&
                autoBackend.Warnings.Count == 1);
        }
        finally
        {
            autoWindow.Close();
        }

        CheckSlowDisk(checks);

        // 3. Rendered in memory: whole when there is room; on a short screen the body scrolls and the footer stays.
        using (var picture = checks.Picture(new ConfiguracoesWindow(new PreviewSettingsBackend(checks.Sample, withPcCard: false)), 1))
            checks.Check("janela padrão desenhada em memória",
                picture.PixelSize.Width == 780 && checks.Colours(picture) > 100, $"{picture.PixelSize.Width}x{picture.PixelSize.Height}");
        using (var picturePc = checks.Picture(new ConfiguracoesWindow(new PreviewSettingsBackend(checks.Sample, withPcCard: true)), 1.5))
            checks.Check("janela com cartão pc desenhada em memória (1,5x)",
                picturePc.PixelSize.Width == 1170 && checks.Colours(picturePc) > 100, $"{picturePc.PixelSize.Width}x{picturePc.PixelSize.Height}");
        checks.FitsShortScreen("configurações", () => new ConfiguracoesWindow(new PreviewSettingsBackend(checks.Sample, withPcCard: true)), 700);

        // 4. Nothing on macOS/Linux detects the end of a render by itself: "Renderização concluída" is not offered, with or without the pc card.
        foreach (var pc in new[] { false, true })
        {
            var any = new ConfiguracoesWindow(new PreviewSettingsBackend(checks.Sample, withPcCard: pc));
            var texts = AllTexts(any.Body).ToList();
            checks.Check($"opções mortas escondidas ({(pc ? "com" : "sem")} o módulo computador)",
                texts.Contains("Cota renovada") && !texts.Any(t => t.Contains("enderiza", StringComparison.Ordinal)) &&
                texts.Contains("Problemas do computador") == pc, string.Join(" | ", texts));
            checks.Check($"texto real do início automático na janela ({(pc ? "com" : "sem")} pc)",
                texts.Contains(LiveSettingsBackend.ResolveAutostartHint(false, true)) && !texts.Any(t => t.Contains("prévia", StringComparison.OrdinalIgnoreCase)));
            any.Close();
        }
    }

    /// <summary>01/12/2026: a disk that does not answer holds the saving, never the window; every click is saved, in order.</summary>
    private static void CheckSlowDisk(ModuleChecks checks)
    {
        using var disk = new ManualResetEventSlim();
        var backend = new TestSettingsBackend(withPcModule: false, autostartSupported: true) { Disk = disk };
        var window = new ConfiguracoesWindow(backend);
        // With the saving back on this thread the disk opens by itself after 3 s, so the check fails and does not hang.
        using var safety = new System.Threading.Timer(_ => disk.Set(), null, 3000, Timeout.Infinite);
        try
        {
            var ui = Environment.CurrentManagedThreadId;
            SimulateCheckClick(window.NotifyRenewalsCheckForTests);
            SimulateCheckClick(window.AutostartCheckForTests);
            SimulateButtonClick(window.CardRowsForTests["claude"].Up);
            window.VisibleIntervalComboForTests.SelectedIndex = window.VisibleIntervalComboForTests.SelectedIndex == 0 ? 1 : 0;
            window.HiddenIntervalComboForTests.SelectedIndex = window.HiddenIntervalComboForTests.SelectedIndex == 0 ? 1 : 0;
            checks.Check("disco lento: a janela devolve os cliques antes de o disco responder", !disk.IsSet);
            checks.Check("disco lento: o que foi clicado fica na tela enquanto grava", window.NotifyRenewalsCheckForTests.IsChecked == false && window.AutostartCheckForTests.IsChecked == true);
            disk.Set();
            SlowWork.Shared.Finish(TimeSpan.FromSeconds(10));
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            checks.Check("disco lento: a gravação e a leitura rodam fora da thread da tela", backend.Threads.Count == 5 && !backend.Threads.Contains(ui), string.Join(",", backend.Threads));
            checks.Check("disco lento: todos os cliques foram gravados, e os dois intervalos seguidos não se apagam",
                !backend.Settings.NotifyRenewals && backend.AutostartEnabled && window.CardRowsForTests.Keys.First() == "claude" &&
                backend.Intervals() is (not SettingsRules.DefaultVisibleSeconds, not SettingsRules.DefaultHiddenSeconds) &&
                backend.AppliedIntervals.LastOrDefault() == backend.Intervals(), backend.Intervals().ToString());

            backend.FailNextSave = true;
            SimulateCheckClick(window.CloseOutsideCheckForTests);
            SlowWork.Shared.Finish(TimeSpan.FromSeconds(10));
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            checks.Check("disco lento: gravação que falha devolve a marcação e avisa", window.CloseOutsideCheckForTests.IsChecked == true && window.WarningMessage.Length > 0);

            // The window closed with a saving on its way: the failure still has to be told.
            var told = backend.Warnings.Count;
            disk.Reset();
            backend.FailNextSave = true;
            SimulateCheckClick(window.NotifyRenewalsCheckForTests);
            window.Close();
            disk.Set();
            SlowWork.Shared.Finish(TimeSpan.FromSeconds(10));
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            checks.Check("disco lento: janela fechada antes da resposta ainda avisa a falha", backend.Warnings.Count == told + 1);
        }
        finally
        {
            disk.Set();
            SlowWork.Shared.Finish(TimeSpan.FromSeconds(10));
            window.Close();
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        }

        // The real backend: somebody else is in the middle of a slow saving (the lock of the settings is taken).
        var host = new ModuleHost(null!, true, () => new PanelModel([], DateTimeOffset.Now), _ => { }, () => { });
        var live = new LiveSettingsBackend(host, (15, 300));
        using var taken = new ManualResetEventSlim();
        using var free = new ManualResetEventSlim();
        var other = Task.Run(() => { lock (Modules.SettingsGate) { taken.Set(); free.Wait(TimeSpan.FromSeconds(3)); } });
        taken.Wait();
        var read = live.Intervals();
        checks.Check("disco lento: abrir a janela não espera a trava dos ajustes", !other.IsCompleted && read == (15, 300), read.ToString());
        free.Set();
        other.Wait();
        live.Detach();

        var screen = Environment.CurrentManagedThreadId;
        var ran = -1;
        var live2 = new LiveSettingsBackend(host, null);
        live2.RunLiveForTests(() => { ran = Environment.CurrentManagedThreadId; return true; });
        live2.Detach();
        SlowWork.Shared.Finish(TimeSpan.FromSeconds(10));
        checks.Check("disco lento: a gravação da janela real sai da thread da tela", ran != -1 && ran != screen);
    }

    private static IEnumerable<string> AllTexts(Avalonia.LogicalTree.ILogical root)
    {
        if (root is TextBlock { Text: { } text }) yield return text;
        else if (root is ContentControl { Content: TextBlock { Text: { } inside } }) yield return inside;
        foreach (var child in Avalonia.LogicalTree.LogicalExtensions.GetLogicalChildren(root))
            foreach (var found in AllTexts(child)) yield return found;
    }

    private static void SimulateCheckClick(CheckBox box)
    {
        if (!box.IsEnabled) return;
        box.IsChecked = !(box.IsChecked == true);
        box.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    private static void SimulateButtonClick(Button button)
    {
        if (!button.IsEnabled) return;
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    private sealed class TestSettingsBackend(bool withPcModule, bool autostartSupported = false) : ISettingsBackend
    {
        private static readonly Color PcAccent = Look.Rgb(0, 208, 226);
        private int _visible = SettingsRules.DefaultVisibleSeconds;
        private int _hidden = SettingsRules.DefaultHiddenSeconds;

        public AppSettings Settings { get; } = new();
        public bool IsReadOnly => false;
        public bool IsPopupMode => true;
        public bool HasPcModule => withPcModule;
        public bool AutostartSupported => autostartSupported;
        public bool AutostartEnabled { get; private set; }
        public string? AutostartHint => autostartSupported ? "Teste controlado." : "Indisponível neste teste.";
        public bool FailNextSave { get; set; }
        public bool FailAutostart { get; set; }
        public List<(int Visible, int Hidden)> AppliedIntervals { get; } = [];
        public List<string> Warnings { get; } = [];

        public event Action? ExternalChanged { add { } remove { } }

        public IReadOnlyList<CardEntry> AvailableCards()
        {
            var list = new List<CardEntry>
            {
                new("codex", CardCatalog.Name("codex"), Look.Accent("codex")),
                new("claude", CardCatalog.Name("claude"), Look.Accent("claude")),
                new("antigravity", CardCatalog.Name("antigravity"), Look.Accent("antigravity"))
            };
            if (withPcModule && Settings.PcMonitor)
                list.Add(new("pc", CardCatalog.Name("pc"), PcAccent));
            return list;
        }

        public (int VisibleSeconds, int HiddenSeconds) Intervals() => (_visible, _hidden);

        public bool ChangeSettings(Action<AppSettings> change, Action<JsonObject>? extra = null)
        {
            if (FailNextSave)
            {
                FailNextSave = false;
                return false;
            }
            change(Settings);
            if (extra is not null)
            {
                var obj = new JsonObject { [SettingsRules.VisibleIntervalKey] = _visible, [SettingsRules.HiddenIntervalKey] = _hidden };
                extra(obj);
                (_visible, _hidden) = SettingsRules.ReadIntervals(k => obj.TryGetPropertyValue(k, out var n) ? n : null);
            }
            return true;
        }

        /// <summary>Given, this backend saves as the live one does (off the screen's thread) and the disk answers when it is set.</summary>
        public ManualResetEventSlim? Disk { get; set; }
        public List<int> Threads { get; } = [];

        public void Run<T>(Func<T> work, T failed, Action<T> done)
        {
            if (Disk is null) { done(work()); return; }
            SlowWork.Shared.Run("teste", () => { Disk.Wait(TimeSpan.FromSeconds(5)); Threads.Add(Environment.CurrentManagedThreadId); return work(); }, failed, done);
        }

        public void ApplyIntervals(int visibleSeconds, int hiddenSeconds) => AppliedIntervals.Add((visibleSeconds, hiddenSeconds));

        public bool SetAutostart(bool on, out string? problem)
        {
            if (FailAutostart)
            {
                problem = "permissão negada";
                return false;
            }
            AutostartEnabled = on;
            problem = null;
            return true;
        }

        public void Warn(string title, string message) => Warnings.Add(message);
        public void Detach() { }
    }
}
