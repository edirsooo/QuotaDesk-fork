using AIUsageMonitor;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace QuotaDesk.Desktop.Modulos.Animacoes;

/// <summary>
/// Stage 2 module "animacoes": pulsing "Trabalhando" halo, lightweight bar transitions and pop-up anchoring near the
/// tray/menu-bar icon, with zero timer ticks while hidden, at rest or under reduced motion.
/// </summary>
internal sealed class AnimacoesModule : Module
{
    private ModuleHost? _host;
    private PanelAnimator? _animator;
    private PanelPlacer? _placer;
    private bool _panelHidden;
    private bool _reducedMotion;

    public override string Id => "animacoes";
    public override string Name => "Animações";
    public override int Order => 60;

    public override void Start(ModuleHost host)
    {
        _host = host;
        _panelHidden = IsPanelHidden(host.Panel);
        _reducedMotion = ReducedMotion.Query(host.Panel, host.Sample);

        _animator = new PanelAnimator(
            isHidden: () => _panelHidden,
            reducedMotion: () => _reducedMotion,
            onIntervalChanged: () => _host?.Post(() => _host?.Panel.View.SyncAnimation()));
        _placer = new PanelPlacer();

        host.Panel.PropertyChanged += OnPanelPropertyChanged;

        Modules.Animator = _animator;
        Modules.Placer = _placer;
        host.Panel.View.SyncAnimation();
    }

    public override void Stop()
    {
        if (_host is { } host)
            host.Panel.PropertyChanged -= OnPanelPropertyChanged;

        if (ReferenceEquals(Modules.Animator, _animator)) Modules.Animator = null;
        if (ReferenceEquals(Modules.Placer, _placer)) Modules.Placer = null;
        _host?.Panel.View.SyncAnimation();

        _animator = null;
        _placer = null;
        _host = null;
    }

    private void OnPanelPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (_host is not { } host || _animator is null) return;
        if (e.Property != Visual.IsVisibleProperty && e.Property != Window.WindowStateProperty) return;

        var nowHidden = IsPanelHidden(host.Panel);
        if (nowHidden == _panelHidden) return;
        _panelHidden = nowHidden;

        if (!nowHidden)
        {
            // Panel just appeared: refresh reduced-motion preference and snap stale values from while it was hidden.
            _reducedMotion = ReducedMotion.Query(host.Panel, host.Sample);
            _animator.Snap(host.Panel.View.Model);
        }
        host.Panel.View.SyncAnimation();
    }

    private static bool IsPanelHidden(Window panel) =>
        !panel.IsVisible || panel.WindowState == WindowState.Minimized;

    // ---------------------------------------------------------------- preview (--preview-modulo animacoes)

    public override Window? PreviewWindow(ModulePreview context) => context.Variant switch
    {
        "pulso-min" => BuildPanelPreview(context.Model, pulse: 0.0, context.Scale),
        "comparacao" => BuildComparisonWindow(context.Model, context.Scale),
        _ => BuildPanelPreview(context.Model, pulse: 1.0, context.Scale)
    };

    private static Window BuildPanelPreview(PanelModel source, double pulse, double scale)
    {
        var dressed = Modules.Dress(WithWorkingSample(source));
        var state = new PanelState { Pulse = pulse };
        var size = PanelPainter.SizeFor(dressed.Cards.Count);
        return new Window
        {
            Content = new StaticPanelControl(dressed, state, scale),
            Width = size.Width,
            Height = size.Height,
            CanResize = false,
            WindowDecorations = WindowDecorations.None,
            Background = Look.Brush(Look.Bg)
        };
    }

    private static PanelModel WithWorkingSample(PanelModel source)
    {
        var agents = new AgentStatus[source.Agents.Count];
        for (var i = 0; i < source.Agents.Count; i++)
        {
            var a = source.Agents[i];
            agents[i] = a.Id is "codex" or "claude"
                ? a with { State = ActivityState.Working, StateEstimated = false, Quota = a.Quota with { Stale = false } }
                : a;
        }
        return new PanelModel(agents, source.Now)
        {
            Refreshing = source.Refreshing,
            OfferClaudeConnect = source.OfferClaudeConnect
        };
    }

    private static Window BuildComparisonWindow(PanelModel source, double scale)
    {
        var window = new KitWindow(
            "Animações do painel",
            "Brilho pulsante de Trabalhando, transição suave das barras e âncora multi-monitor",
            660);

        window.Body.Children.Add(Kit.Section("Brilho de Trabalhando (mesma velocidade do Windows)"));
        window.Body.Children.Add(Kit.Box(new HaloStripControl(scale)));
        window.Body.Children.Add(Kit.Hint("Oscila entre alfa 0 e 85 a 5 quadros/s somente quando há cartão visível em Trabalhando. Em repouso ou oculto: zero tiques."));

        window.Body.Children.Add(Kit.Section("Transição das barras (300 ms, ease-out)"));
        window.Body.Children.Add(Kit.Box(new TransitionStripControl(source.Now, scale)));
        window.Body.Children.Add(Kit.Hint("Interpola mudanças de percentual sem alterar o valor final nem a ordem dos cartões."));

        window.Body.Children.Add(Kit.Section("Desempenho e acessibilidade"));
        var notes = new StackPanel { Spacing = 4 };
        notes.Children.Add(Kit.Line("• Repouso e painel oculto/minimizado: relógio parado (0 tiques)."));
        notes.Children.Add(Kit.Line("• Reduzir movimento do sistema: desliga pulso e transições automaticamente."));
        notes.Children.Add(Kit.Line("• Âncora flutuante: segue o ponteiro entre monitores dentro da área útil; no Linux normal/Wayland deixa o gerenciador posicionar."));
        window.Body.Children.Add(Kit.Box(notes));

        window.Footer.Children.Add(Kit.Button("Fechar", window.Close, primary: true));
        return window;
    }

    // ---------------------------------------------------------------- self-test (--selftest)

    public override void SelfTest(ModuleChecks checks)
    {
        var now = new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.FromHours(-3));

        // 1. At rest (Idle / Waiting / Unknown, no transition): Active must be false (zero ticks).
        var idleModel = MakeModel(now,
            MakeAgent("codex", "Codex", ActivityState.Idle, 40, 20),
            MakeAgent("claude", "Claude Code", ActivityState.Waiting, 60, 15),
            MakeAgent("antigravity", "Antigravity", ActivityState.Unknown, 30, 10));
        var idleAnim = new PanelAnimator();
        var state = new PanelState();
        checks.Check("em repouso (Idle/Waiting/Unknown), Active é false", !idleAnim.Active(idleModel, state));
        var restFrame = idleAnim.Frame(idleModel, state, TimeSpan.FromMilliseconds(125));
        checks.Check("em repouso, Frame devolve o alvo intacto e Pulse é null", ReferenceEquals(restFrame, idleModel) && state.Pulse is null);

        // 2. Hidden / minimized panel with a Working agent: Active must be false (zero ticks).
        var hidden = true;
        var workingModel = MakeModel(now,
            MakeAgent("codex", "Codex", ActivityState.Working, 40, 20),
            MakeAgent("claude", "Claude Code", ActivityState.Idle, 60, 15));
        var hiddenAnim = new PanelAnimator(isHidden: () => hidden);
        checks.Check("com painel oculto/minimizado e agente Trabalhando, Active é false", !hiddenAnim.Active(workingModel, new PanelState()));
        hidden = false;
        checks.Check("ao ficar visível com agente Trabalhando, Active volta a ser true", hiddenAnim.Active(workingModel, new PanelState()));

        // 3. Working agent hidden from Cards list (only Idle cards visible): Active must be false.
        var hiddenCardModel = new PanelModel(workingModel.Agents, now)
        {
            Cards = [new PanelCard("claude", workingModel.Agents[1], null)]
        };
        checks.Check("cartão Trabalhando oculto da grade não ativa o timer", !new PanelAnimator().Active(hiddenCardModel, new PanelState()));

        // 4. Working agent active: Pulse oscillates in [0, 1] matching Windows rhythm (0.5 + 0.5 * sin(frame * 0.45)).
        var pulseAnim = new PanelAnimator();
        var pulseState = new PanelState();
        checks.Check("com agente Trabalhando, Active é true e ritmo de pulso é 200 ms",
            pulseAnim.Active(workingModel, pulseState) && pulseAnim.Interval == PanelAnimator.PulseInterval,
            $"intervalo={pulseAnim.Interval.TotalMilliseconds}ms");

        var pulses = new List<double>();
        var rhythmOk = true;
        for (var frame = 1; frame <= 20; frame++)
        {
            var painted = pulseAnim.Frame(workingModel, pulseState, TimeSpan.FromMilliseconds(125));
            if (!ReferenceEquals(painted, workingModel)) rhythmOk = false;
            if (pulseState.Pulse is not { } p || p < 0 || p > 1) { rhythmOk = false; break; }
            var expected = 0.5 + 0.5 * Math.Sin(frame * 0.45);
            if (Math.Abs(p - expected) > 1e-6) rhythmOk = false;
            pulses.Add(p);
        }
        checks.Check("Pulse varia dentro de [0, 1] no ritmo exato do Windows (sem alocar cópia sem transição)",
            rhythmOk && pulses.Min() < 0.05 && pulses.Max() > 0.95 && pulses.Distinct().Count() >= 15,
            $"min={pulses.Min():0.000} max={pulses.Max():0.000} distintos={pulses.Distinct().Count()}");

        // 4b. A card of a module that is working (the computer rendering or at its limit) pulses too, with every tool at rest.
        var idleTool = MakeAgent("codex", "Codex", ActivityState.Idle, 40, 20);
        var cardState = new PanelState();
        var cardAnim = new PanelAnimator();
        var busyModel = MakeModelWithExtra(now, new DummyCard { Working = true }, idleTool);
        checks.Check("cartão de módulo trabalhando ativa o pulso mesmo com as ferramentas paradas",
            cardAnim.Active(busyModel, cardState) && ReferenceEquals(cardAnim.Frame(busyModel, cardState, PanelAnimator.PulseInterval), busyModel) && cardState.Pulse is > 0.5);
        checks.Check("cartão de módulo parado não ativa nada",
            !cardAnim.Active(MakeModelWithExtra(now, new DummyCard(), idleTool), cardState));

        // 5. Working -> Idle stops immediately.
        var backToIdle = MakeModel(now,
            MakeAgent("codex", "Codex", ActivityState.Idle, 40, 20),
            MakeAgent("claude", "Claude Code", ActivityState.Idle, 60, 15));
        checks.Check("quando agente volta para Idle, Active passa a false", !pulseAnim.Active(backToIdle, pulseState));

        // 6. Bar transition upward (20% -> 80%): monotonic, converges to exact target, preserves cards, then Active == false.
        var transAnim = new PanelAnimator();
        var transState = new PanelState();
        var dummyExtra = new DummyCard();
        var startModel = MakeModelWithExtra(now, dummyExtra, MakeAgent("codex", "Codex", ActivityState.Idle, 20, 10));
        var endModel = MakeModelWithExtra(now, dummyExtra, MakeAgent("codex", "Codex", ActivityState.Idle, 80, 10));

        checks.Check("primeira leitura não dispara transição falsa", !transAnim.Active(startModel, transState));
        checks.Check("mudança de UsedPercent ativa transição a 33 ms",
            transAnim.Active(endModel, transState) && transAnim.Interval == PanelAnimator.TransitionInterval);

        var samples = new List<double>();
        var cardsPreserved = true;
        for (var step = 0; step < 5; step++)
        {
            var f = transAnim.Frame(endModel, transState, TimeSpan.FromMilliseconds(50));
            if (f.Cards.Count != endModel.Cards.Count || f.Cards[0].Id != "codex" || !ReferenceEquals(f.Cards[1].Extra, dummyExtra))
                cardsPreserved = false;
            samples.Add(f.Cards[0].Agent!.Quota.Find(WindowKind.Weekly)!.UsedPercent);
        }
        var monotonicUp = samples.Count == 5 && samples[0] > 20 && samples[^1] < 80;
        for (var i = 1; i < samples.Count; i++)
            if (samples[i] < samples[i - 1]) monotonicUp = false;

        var finalFrame = transAnim.Frame(endModel, transState, TimeSpan.FromMilliseconds(100));
        var finalValue = finalFrame.Cards[0].Agent!.Quota.Find(WindowKind.Weekly)!.UsedPercent;
        checks.Check("transição crescente (20% -> 80%) interpola monotonicamente e preserva cartões e ordem",
            monotonicUp && cardsPreserved,
            string.Join(" -> ", samples.Select(v => v.ToString("0.0"))));
        checks.Check("ao encerrar a transição, converge para o alvo exato e volta a Active == false",
            ReferenceEquals(finalFrame, endModel) && Math.Abs(finalValue - 80.0) < 1e-9 && !transAnim.Active(endModel, transState));

        // 7. Bar transition downward (80% -> 10%, renewal) + mid-transition retarget.
        var renewedModel = MakeModelWithExtra(now, dummyExtra, MakeAgent("codex", "Codex", ActivityState.Idle, 10, 10));
        checks.Check("transição decrescente (renovação 80% -> 10%) ativa", transAnim.Active(renewedModel, transState));
        var downSamples = new List<double>();
        for (var step = 0; step < 4; step++)
            downSamples.Add(transAnim.Frame(renewedModel, transState, TimeSpan.FromMilliseconds(60)).Cards[0].Agent!.Quota.Find(WindowKind.Weekly)!.UsedPercent);
        var monotonicDown = downSamples[0] < 80 && downSamples[^1] > 10 && downSamples[1] <= downSamples[0] && downSamples[2] <= downSamples[1] && downSamples[3] <= downSamples[2];
        var settledDown = transAnim.Frame(renewedModel, transState, TimeSpan.FromMilliseconds(150));
        checks.Check("transição decrescente converge monotonicamente e para ao final",
            monotonicDown && ReferenceEquals(settledDown, renewedModel) && !transAnim.Active(renewedModel, transState),
            string.Join(" -> ", downSamples.Select(v => v.ToString("0.0"))));

        // 7b. Mid-transition retarget: 10% -> 70%, step 100 ms, then retarget to 90% continues from current value without jumping back.
        var retarget1 = MakeModel(now, MakeAgent("codex", "Codex", ActivityState.Idle, 10, 10));
        var retarget2 = MakeModel(now, MakeAgent("codex", "Codex", ActivityState.Idle, 70, 10));
        var retarget3 = MakeModel(now, MakeAgent("codex", "Codex", ActivityState.Idle, 90, 10));
        var rtAnim = new PanelAnimator();
        var rtState = new PanelState();
        _ = rtAnim.Active(retarget1, rtState);
        _ = rtAnim.Active(retarget2, rtState);
        var rtMid1 = rtAnim.Frame(retarget2, rtState, TimeSpan.FromMilliseconds(100)).Cards[0].Agent!.Quota.Find(WindowKind.Weekly)!.UsedPercent;
        _ = rtAnim.Active(retarget3, rtState);
        var rtMid2 = rtAnim.Frame(retarget3, rtState, TimeSpan.FromMilliseconds(100)).Cards[0].Agent!.Quota.Find(WindowKind.Weekly)!.UsedPercent;
        var rtEnd = rtAnim.Frame(retarget3, rtState, TimeSpan.FromMilliseconds(250));
        checks.Check("mudança de alvo no meio da transição continua do valor atual até o novo alvo",
            rtMid1 > 10 && rtMid1 < 70 && rtMid2 > rtMid1 && rtMid2 < 90 && ReferenceEquals(rtEnd, retarget3) && !rtAnim.Active(retarget3, rtState),
            $"10 -> {rtMid1:0.0} -> {rtMid2:0.0} -> 90");

        // 8. Mid-transition step-down notification when Working + transition finishes.
        var steppedDown = false;
        var stepAnim = new PanelAnimator(onIntervalChanged: () => steppedDown = true);
        var work1 = MakeModel(now, MakeAgent("codex", "Codex", ActivityState.Working, 30, 10));
        var work2 = MakeModel(now, MakeAgent("codex", "Codex", ActivityState.Working, 70, 10));
        _ = stepAnim.Active(work1, new PanelState());
        _ = stepAnim.Active(work2, new PanelState());
        var mid = stepAnim.Frame(work2, new PanelState(), TimeSpan.FromMilliseconds(150));
        var midVal = mid.Cards[0].Agent!.Quota.Find(WindowKind.Weekly)!.UsedPercent;
        _ = stepAnim.Frame(work2, new PanelState(), TimeSpan.FromMilliseconds(200));
        checks.Check("com agente Trabalhando, fim da transição reduz ritmo para 200 ms",
            midVal > 30 && midVal < 70 && steppedDown && stepAnim.Interval == PanelAnimator.PulseInterval && stepAnim.Active(work2, new PanelState()));

        // 9. Antigravity AllWindows interpolation.
        var anti1 = MakeAntigravityModel(now, 20, 60);
        var anti2 = MakeAntigravityModel(now, 50, 60);
        var antiAnim = new PanelAnimator();
        _ = antiAnim.Active(anti1, new PanelState());
        var antiActive = antiAnim.Active(anti2, new PanelState());
        var antiMid = antiAnim.Frame(anti2, new PanelState(), TimeSpan.FromMilliseconds(120));
        var antiMidVal = antiMid.Cards[0].Agent!.AllWindows![0].UsedPercent;
        var antiEnd = antiAnim.Frame(anti2, new PanelState(), TimeSpan.FromMilliseconds(250));
        checks.Check("Antigravity AllWindows interpola e converge ao alvo",
            antiActive && antiMidVal > 20 && antiMidVal < 50 && ReferenceEquals(antiEnd, anti2) && !antiAnim.Active(anti2, new PanelState()),
            $"meio={antiMidVal:0.0}");

        // 10. Reduced motion disables pulse and bar transitions completely.
        var rmAnim = new PanelAnimator(reducedMotion: () => true);
        var rmState = new PanelState();
        _ = rmAnim.Active(work1, rmState);
        var rmActive = rmAnim.Active(work2, rmState);
        var rmFrame = rmAnim.Frame(work2, rmState, TimeSpan.FromMilliseconds(125));
        checks.Check("reduzir movimento desativa pulso e transições (Active false, alvo intacto)",
            !rmActive && ReferenceEquals(rmFrame, work2) && rmState.Pulse is null);

        // 11. Reduced motion config parsers + reflection probe.
        checks.Check("parser GTK/KDE reconhece animações desligadas e ligadas",
            ReducedMotion.ParseGtkSettings("[Settings]\ngtk-enable-animations = false\n") == true &&
            ReducedMotion.ParseGtkSettings("gtk-enable-animations=1\n") == false &&
            ReducedMotion.ParseKdeGlobals("[General]\nfoo=bar\n[KDE]\nAnimationDurationFactor=0\n") == true &&
            ReducedMotion.ParseKdeGlobals("[KDE]\nAnimationDurationFactor=1\n") == false);
        checks.Check("sonda Avalonia PlatformSettings lê propriedade PrefersReducedMotion quando presente",
            ReducedMotion.InspectPlatformSettings(new FakePlatformSettings(true)) == true &&
            ReducedMotion.InspectPlatformSettings(new FakePlatformSettings(false)) == false);

        // 12. PanelPlacer pure rules.
        var primary = new DisplayArea(new PixelRect(0, 0, 1440, 900), new PixelRect(0, 25, 1440, 875), 1.0, true);
        var rightSecondary = new DisplayArea(new PixelRect(1440, 0, 1920, 1080), new PixelRect(1440, 25, 1920, 1055), 1.5, false);
        var leftSecondary = new DisplayArea(new PixelRect(-1920, 0, 1920, 1080), new PixelRect(-1920, 0, 1920, 1040), 1.0, false);
        var panelSize = PanelPainter.SizeFor(3); // 888 x 390

        checks.Check("âncora: popup == false retorna null (Linux normal deixa o gerenciador posicionar)",
            PanelPlacer.ComputePosition([primary], panelSize, popup: false, isWayland: false, null) is null);
        checks.Check("âncora: Wayland retorna null",
            PanelPlacer.ComputePosition([primary], panelSize, popup: true, isWayland: true, null) is null);

        var pRight = PanelPlacer.ComputePosition([primary], panelSize, popup: true, isWayland: false, new PointerHint(new PixelPoint(1400, 12), null, null));
        checks.Check("âncora: ponteiro na borda direita é limitado à WorkingArea com margem",
            pRight is { X: 544, Y: 31 }, $"{pRight}");

        var pLeft = PanelPlacer.ComputePosition([primary], panelSize, popup: true, isWayland: false, new PointerHint(new PixelPoint(40, 12), null, null));
        checks.Check("âncora: ponteiro na borda esquerda é limitado à margem esquerda",
            pLeft is { X: 8, Y: 31 }, $"{pLeft}");

        var pCenter = PanelPlacer.ComputePosition([primary], panelSize, popup: true, isWayland: false, new PointerHint(new PixelPoint(720, 12), null, null));
        checks.Check("âncora: ponteiro no centro centraliza o painel sob a barra de menus",
            pCenter is { X: 276, Y: 31 }, $"{pCenter}");

        var pSecondary = PanelPlacer.ComputePosition([primary, rightSecondary], panelSize, popup: true, isWayland: false,
            new PointerHint(new PixelPoint(2400, 12), null, null));
        // Secondary scale 1.5 -> width = 1332, gapX = 12, gapY = 9; 2400 - 666 = 1734, within [1452, 2016], Y = 25 + 9 = 34.
        checks.Check("âncora: monitor secundário à direita (escala 1,5x) posiciona dentro da WorkingArea dele",
            pSecondary is { X: 1734, Y: 34 }, $"{pSecondary}");

        var pLeftMon = PanelPlacer.ComputePosition([primary, leftSecondary], panelSize, popup: true, isWayland: false,
            new PointerHint(new PixelPoint(-1000, 12), null, null));
        checks.Check("âncora: monitor secundário à esquerda (coordenadas negativas) respeita WorkingArea",
            pLeftMon is { X: -1444, Y: 6 }, $"{pLeftMon}");

        var pBottom = PanelPlacer.ComputePosition([primary], panelSize, popup: true, isWayland: false,
            new PointerHint(new PixelPoint(1200, 880), null, null));
        // Bottom taskbar: area.Bottom = 900, height = 390, gapY = 6 -> Y = 900 - 390 - 6 = 504.
        checks.Check("âncora: ponteiro perto da barra inferior abre o painel acima dela",
            pBottom is { X: 544, Y: 504 }, $"{pBottom}");

        var macMain = new PanelPlacer.CGRect { X = 0, Y = 0, Width = 1440, Height = 900 };
        var macRight = new PanelPlacer.CGRect { X = 1440, Y = 0, Width = 1920, Height = 1080 };
        var macLeft = new PanelPlacer.CGRect { X = -1920, Y = 0, Width = 1920, Height = 1080 };
        var allDisplays = new[] { primary, rightSecondary, leftSecondary };
        checks.Check("âncora: correspondência de monitor secundário macOS (principal, direita e esquerda)",
            PanelPlacer.MatchMacDisplay(allDisplays, true, macMain, macMain) == 0 &&
            PanelPlacer.MatchMacDisplay(allDisplays, false, macRight, macMain) == 1 &&
            PanelPlacer.MatchMacDisplay(allDisplays, false, macLeft, macMain) == 2);

        // 13. Visual proof: Pulse = 1.0 vs Pulse = 0.0 renders measurably different pixels on Working card, plus comparison window.
        if (checks.Sample is { } sample)
        {
            var workingSample = Modules.Dress(WithWorkingSample(sample));
            using var picPeak = Offscreen.Paint(workingSample, new PanelState { Pulse = 1.0 }, 1.0);
            using var picMin = Offscreen.Paint(workingSample, new PanelState { Pulse = 0.0 }, 1.0);
            var diffPixels = CountDifferentPixels(picPeak, picMin);
            checks.Check("desenho: halo pulsante altera pixels reais entre Pulse=0 e Pulse=1",
                checks.Colours(picPeak) > 200 && diffPixels > 50,
                $"{diffPixels} px diferentes · {checks.Colours(picPeak)} cores");

            using var comp = checks.Picture(BuildComparisonWindow(sample, 1.0));
            checks.Check("desenho: janela de comparação renderiza sem erro",
                checks.Colours(comp) > 100, $"{checks.Colours(comp)} cores");
        }
        // 14. The view with the real animator: a pulse frame must not draw the panel again (that is where the CPU went).
        var previous = Modules.Animator;
        var view = new PanelView();
        var host = new Window { Content = view, Width = panelSize.Width, Height = panelSize.Height };
        try
        {
            var working = new PanelAnimator();
            Modules.Animator = working;
            view.Model = workingModel;
            host.Show();
            void Draw()
            {
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                using var shot = Avalonia.Headless.HeadlessWindowExtensions.CaptureRenderedFrame(host);
            }
            view.SyncAnimation();
            Draw();
            var (paints, halos, distinct) = (view.Paints, view.Halos.Count, new HashSet<double?>());
            for (var i = 0; i < 10; i++)
            {
                System.Threading.Thread.Sleep(15);
                view.TickForTests();
                distinct.Add(view.State.Pulse);
                Draw();
            }
            checks.Check("10 quadros só de pulso com o animador real: o selo muda e o painel não é redesenhado",
                halos == 1 && view.Paints == paints && distinct.Count >= 8, $"desenhos do painel {paints} -> {view.Paints} · pulsos distintos {distinct.Count}");

            // The numbers change long after the last tick: PanelView has to start the transition at the change, or the
            // bars jump (no tick here on purpose). Paints are counted from before the change: under load the 33 ms
            // timer may paint during Draw().
            var before = view.Paints;
            var transitionPaints = 0;
            var intermediates = new HashSet<int>();
            var targets = new[] { 70.0 }; // one attempt only
            for (var attempt = 0; attempt < targets.Length && (transitionPaints < 3 || intermediates.Count == 0); attempt++)
            {
                if (attempt > 0)
                {
                    working.Snap(view.Model);
                    Draw();
                }
                System.Threading.Thread.Sleep(400); // longer than the whole transition (300 ms)
                var fromPct = view.Model.Cards[0].Agent!.Quota.Find(WindowKind.Weekly)!.UsedPercent;
                var toPct = targets[attempt];
                var lo = Math.Min(fromPct, toPct) + 0.5;
                var hi = Math.Max(fromPct, toPct) - 0.5;
                before = view.Paints;
                intermediates.Clear();
                view.Model = MakeModel(now,
                    MakeAgent("codex", "Codex", ActivityState.Working, toPct, 20),
                    MakeAgent("claude", "Claude Code", ActivityState.Idle, 60, 15));
                for (var i = 0; i < 4; i++)
                {
                    System.Threading.Thread.Sleep(15);
                    view.TickForTests();
                    var shown = view.Painted.Cards[0].Agent!.Quota.Find(WindowKind.Weekly)!.UsedPercent;
                    if (shown > lo && shown < hi) intermediates.Add((int)Math.Round(shown * 10));
                    Draw();
                }
                transitionPaints = view.Paints - before;
            }
            checks.Check("durante a transição das barras o painel inteiro é redesenhado a cada quadro",
                transitionPaints >= 3 && intermediates.Count >= 1,
                $"{before} -> {view.Paints} (+{transitionPaints}) · intermediários {intermediates.Count}");
        }
        finally
        {
            Modules.Animator = previous;
            view.SyncAnimation();
            host.Close();
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        }
        checks.Check("pulso: no máximo 5 quadros por segundo (custo medido em 60 s)", PanelAnimator.PulseInterval >= TimeSpan.FromMilliseconds(200));

        // 15. Native calls: what is opened is given back, and the signatures are the ones of Apple's and Xlib's documentation.
        var released = new List<int>();
        var used = NativeHandle.Use(new IntPtr(7), h => (int)h + 1, h => released.Add((int)h), -1);
        var threw = false;
        try { _ = NativeHandle.Use<int>(new IntPtr(8), _ => throw new InvalidOperationException(), h => released.Add((int)h), -1); }
        catch (InvalidOperationException) { threw = true; }
        var none = NativeHandle.Use(IntPtr.Zero, _ => 1, h => released.Add((int)h), -1);
        checks.Check("nativo: objeto criado é liberado uma vez, também em falha, e nulo não é liberado",
            used == 8 && threw && none == -1 && released.SequenceEqual([7, 8]), string.Join(",", released));
        checks.Check("nativo: CGPoint tem 2 double (16 bytes) e CGRect tem 4 (32 bytes)",
            System.Runtime.InteropServices.Marshal.SizeOf<PanelPlacer.CGPoint>() == 16 &&
            System.Runtime.InteropServices.Marshal.SizeOf<PanelPlacer.CGRect>() == 32 &&
            System.Runtime.InteropServices.Marshal.OffsetOf<PanelPlacer.CGPoint>("Y") == 8 &&
            System.Runtime.InteropServices.Marshal.OffsetOf<PanelPlacer.CGRect>("Width") == 16 &&
            System.Runtime.InteropServices.Marshal.OffsetOf<PanelPlacer.CGRect>("Height") == 24);
        var signatures = string.Join("\n", new[] { typeof(PanelPlacer), typeof(ReducedMotion) }.SelectMany(t => t
            .GetMethods(System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)
            .Where(m => m.Attributes.HasFlag(System.Reflection.MethodAttributes.PinvokeImpl))
            .Select(m => $"{m.ReturnType.Name} {m.Name}({string.Join(",", m.GetParameters().Select(p => p.ParameterType.Name))})"))
            .Distinct().Order(StringComparer.Ordinal));
        checks.Check("nativo: as 12 assinaturas são as conferidas na documentação", signatures == string.Join("\n", new[]
        {
            "Byte CFPreferencesGetAppBooleanValue(IntPtr,IntPtr,Byte&)",
            "CGPoint CGEventGetLocation(IntPtr)",
            "CGRect CGDisplayBounds(UInt32)",
            "Int32 CGGetDisplaysWithPoint(CGPoint,UInt32,UInt32[],UInt32&)",
            "Int32 XCloseDisplay(IntPtr)",
            "Int32 XQueryPointer(IntPtr,IntPtr,IntPtr&,IntPtr&,Int32&,Int32&,Int32&,Int32&,UInt32&)",
            "IntPtr CFStringCreateWithCString(IntPtr,String,UInt32)",
            "IntPtr CGEventCreate(IntPtr)",
            "IntPtr XDefaultRootWindow(IntPtr)",
            "IntPtr XOpenDisplay(IntPtr)",
            "UInt32 CGMainDisplayID()",
            "Void CFRelease(IntPtr)"
        }), signatures);

        // With a real X server (the container): its limit is 256 connections, so 600 readings only pass if each one is closed.
        if (OperatingSystem.IsLinux() && !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DISPLAY")))
        {
            var read = 0;
            for (var i = 0; i < 600; i++) if (PanelPlacer.QueryX11Pointer() is not null) read++;
            checks.Check("nativo: ponteiro X11 lido 600 vezes seguidas sem esgotar conexões", read == 600, $"{read}/600");
        }
    }

    private static int CountDifferentPixels(Bitmap a, Bitmap b)
    {
        if (a.PixelSize != b.PixelSize) return -1;
        var (w, h) = (a.PixelSize.Width, a.PixelSize.Height);
        var bufA = new byte[w * h * 4];
        var bufB = new byte[w * h * 4];
        var hA = System.Runtime.InteropServices.GCHandle.Alloc(bufA, System.Runtime.InteropServices.GCHandleType.Pinned);
        var hB = System.Runtime.InteropServices.GCHandle.Alloc(bufB, System.Runtime.InteropServices.GCHandleType.Pinned);
        try
        {
            a.CopyPixels(new PixelRect(0, 0, w, h), hA.AddrOfPinnedObject(), bufA.Length, w * 4);
            b.CopyPixels(new PixelRect(0, 0, w, h), hB.AddrOfPinnedObject(), bufB.Length, w * 4);
        }
        finally
        {
            hA.Free();
            hB.Free();
        }
        var diff = 0;
        for (var i = 0; i < bufA.Length; i += 4)
            if (bufA[i] != bufB[i] || bufA[i + 1] != bufB[i + 1] || bufA[i + 2] != bufB[i + 2] || bufA[i + 3] != bufB[i + 3])
                diff++;
        return diff;
    }

    private static AgentStatus MakeAgent(string id, string name, ActivityState state, double weeklyUsed, double fiveUsed)
    {
        var now = new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.FromHours(-3));
        var windows = new LimitWindow[]
        {
            new("Semanal", weeklyUsed, now.AddDays(3), WindowKind.Weekly),
            new("5 horas", fiveUsed, now.AddHours(2), WindowKind.FiveHour)
        };
        return new AgentStatus(id, name, state, false, "", "", new ProviderSnapshot(name, windows, now));
    }

    private static PanelModel MakeModel(DateTimeOffset now, params AgentStatus[] agents) => new(agents, now);

    private static PanelModel MakeModelWithExtra(DateTimeOffset now, ModuleCard extra, params AgentStatus[] agents)
    {
        var cards = new List<PanelCard>(agents.Length + 1);
        foreach (var a in agents) cards.Add(new PanelCard(a.Id, a, null));
        cards.Add(new PanelCard(extra.Id, null, extra));
        return new PanelModel(agents, now) { Cards = cards };
    }

    private static PanelModel MakeAntigravityModel(DateTimeOffset now, double geminiUsed, double claudeUsed)
    {
        var all = new LimitWindow[]
        {
            new("Semanal", geminiUsed, now.AddDays(3), WindowKind.Weekly) { Group = "Gemini" },
            new("Semanal", claudeUsed, now.AddDays(3), WindowKind.Weekly) { Group = "Claude e GPT" }
        };
        var agent = new AgentStatus("antigravity", "Antigravity", ActivityState.Idle, false, "", "",
            new ProviderSnapshot("Antigravity", [all[0]], now)) { AllWindows = all };
        return new PanelModel([agent], now);
    }

    private sealed class FakePlatformSettings(bool prefersReducedMotion)
    {
        public bool PrefersReducedMotion => prefersReducedMotion;
    }

    private sealed class DummyCard : ModuleCard
    {
        public override string Id => "extra-teste";
        public override string Name => "Extra";
        public bool Working { get; init; }
        public override Color? Halo => Working ? Look.Amber : null;
        public override void Paint(DrawingContext g, Rect card, CardContext context) { }
    }

    // ---------------------------------------------------------------- preview-only controls

    private sealed class StaticPanelControl(PanelModel model, PanelState state, double fallbackScale) : Control
    {
        protected override Size MeasureOverride(Size availableSize) => PanelPainter.SizeFor(model.Cards.Count);

        public override void Render(DrawingContext context) =>
            PanelPainter.Paint(context, model, state, TopLevel.GetTopLevel(this)?.RenderScaling ?? fallbackScale);
    }

    private sealed class HaloStripControl(double fallbackScale) : Control
    {
        protected override Size MeasureOverride(Size availableSize) => new(580, 54);

        public override void Render(DrawingContext g)
        {
            CardKit.Begin(TopLevel.GetTopLevel(this)?.RenderScaling ?? fallbackScale);
            var colW = Bounds.Width / 3.0;
            var phases = new (string Label, double Pulse, Color Accent, Color Dot)[]
            {
                ("Pulso 0% (alfa 0)", 0.0, Look.Blue, Look.Blue),
                ("Pulso 50% (alfa 42)", 0.5, Look.Orange, Look.Mix(Look.Orange, Look.Rgb(255, 60, 40), 0.5f)),
                ("Pulso 100% (alfa 85)", 1.0, Look.Blue, Look.Blue)
            };
            for (var i = 0; i < phases.Length; i++)
            {
                var x = i * colW;
                Look.OnBaseline(g, phases[i].Label, 12.5, false, Look.Dim, x, 16);
                CardKit.Status(g, new Rect(x, 28, colW - 8, 22), "Trabalhando", phases[i].Accent, phases[i].Dot, true, phases[i].Pulse);
            }
        }
    }

    private sealed class TransitionStripControl(DateTimeOffset now, double fallbackScale) : Control
    {
        protected override Size MeasureOverride(Size availableSize) => new(580, 74);

        public override void Render(DrawingContext g)
        {
            CardKit.Begin(TopLevel.GetTopLevel(this)?.RenderScaling ?? fallbackScale);
            var animator = new PanelAnimator();
            var state = new PanelState();
            var from = MakeModel(now, MakeAgent("codex", "Codex", ActivityState.Idle, 35, 10));
            var to = MakeModel(now, MakeAgent("codex", "Codex", ActivityState.Idle, 72, 10));
            _ = animator.Active(from, state);
            _ = animator.Active(to, state);
            var mid = animator.Frame(to, state, TimeSpan.FromMilliseconds(120));
            var end = animator.Frame(to, state, TimeSpan.FromMilliseconds(220));
            var midPct = mid.Cards[0].Agent!.Quota.Find(WindowKind.Weekly)!.UsedPercent;
            var endPct = end.Cards[0].Agent!.Quota.Find(WindowKind.Weekly)!.UsedPercent;

            var stages = new (string Label, double Pct)[]
            {
                ("Antes (0 ms) · 35%", 35.0),
                ($"Meio (120 ms) · {Math.Round(midPct):0}%", midPct),
                ($"Alvo (300 ms) · {Math.Round(endPct):0}%", endPct)
            };
            var colW = Bounds.Width / 3.0;
            for (var i = 0; i < stages.Length; i++)
            {
                var x = i * colW;
                var w = colW - 16;
                Look.OnBaseline(g, stages[i].Label, 12.5, true, Look.Ink, x, 20);
                CardKit.Meter(g, new Rect(x, 36, w, 8), stages[i].Pct, Look.Rgb(234, 113, 136));
                Look.OnBaseline(g, $"Restante: {100 - (int)Math.Round(stages[i].Pct)}%", 12, false, Look.Dim, x, 64);
            }
        }
    }
}
