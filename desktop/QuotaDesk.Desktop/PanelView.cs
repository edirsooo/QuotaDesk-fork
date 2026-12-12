using System.Diagnostics;
using System.Globalization;
using AIUsageMonitor;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;

namespace QuotaDesk.Desktop;

/// <summary>
/// The panel as one control that paints itself (<see cref="PanelPainter"/>) and answers the pointer: the header's
/// buttons, the cards (a click switches the period shown, or the quota group on Antigravity's, or calls a module card)
/// and the menu. At rest it repaints only when the picture or what is under the pointer changes; when a module provides
/// an <see cref="IPanelAnimator"/>, a timer ticks only while the animator asks for frames.
/// </summary>
internal sealed class PanelView : Control
{
    private PanelModel _model = new([], DateTimeOffset.Now);
    private PanelModel _painted = new([], DateTimeOffset.Now);
    private readonly DispatcherTimer _anim = new() { Interval = TimeSpan.FromMilliseconds(33) };
    private readonly Stopwatch _animClock = new();
    private TimeSpan _lastFrame;

    public PanelState State { get; } = new();

    /// <summary>"refresh", "menu", "close", "connect" or "collect" (the picture has to be gathered again).</summary>
    public event Action<string>? Command;

    public PanelModel Model
    {
        get => _model;
        set
        {
            var resized = value.Cards.Count != _model.Cards.Count;
            _model = value;
            if (!_anim.IsEnabled || _painted.Cards.Count != value.Cards.Count) _painted = value;
            if (resized) InvalidateMeasure();
            var running = _anim.IsEnabled;
            SyncAnimation();
            // Already animating (the pulse): the transition starts now, not at the last tick, or the bars would jump.
            if (running && _anim.IsEnabled && Modules.Animator is { } anim) FirstFrame(anim);
            UpdateHalos();
            InvalidateVisual();
        }
    }

    // The first picture is the animator's too (where the bars come from); the final numbers would show for one tick.
    private void FirstFrame(IPanelAnimator anim)
    {
        _lastFrame = _animClock.Elapsed;
        var first = Modules.EvalGuarded("Animação: primeiro quadro", () => anim.Frame(_model, State, TimeSpan.Zero), _model);
        _painted = first is not null && first.Cards.Count == _model.Cards.Count ? first : _model;
    }

    // The hint is opened here, half a second after the pointer rests on a piece: the whole panel is one control, so
    // the toolkit's own service would show the first hint and never notice the pointer moving to another card.
    private readonly DispatcherTimer _hint = new() { Interval = TimeSpan.FromMilliseconds(550) };

    public PanelView()
    {
        ClipToBounds = true;
        Focusable = true;
        ToolTip.SetServiceEnabled(this, false);
        ToolTip.SetPlacement(this, PlacementMode.Pointer);
        ToolTip.SetVerticalOffset(this, 18);
        _hint.Tick += (_, _) =>
        {
            _hint.Stop();
            if (HintFor(State.Hover) is not { Length: > 0 } text || !IsEffectivelyVisible) return;
            ToolTip.SetTip(this, text);
            ToolTip.SetIsOpen(this, true);
        };
        _anim.Tick += (_, _) => OnAnimTick();
        AttachedToVisualTree += (_, _) => SyncAnimation();
        DetachedFromVisualTree += (_, _) => { _hint.Stop(); StopAnimation(); };
    }

    /// <summary>Starts or stops the animation clock according to <see cref="Modules.Animator"/> and visibility.</summary>
    public void SyncAnimation()
    {
        var anim = Modules.Animator;
        if (anim is null || !IsEffectivelyVisible) { StopAnimation(); return; }
        var active = Modules.EvalGuarded("Animação: estado", () => anim.Active(_model, State), false);
        if (!active) { StopAnimation(); return; }
        var interval = Modules.EvalGuarded("Animação: intervalo", () => anim.Interval, TimeSpan.FromMilliseconds(33));
        if (interval < TimeSpan.FromMilliseconds(16)) interval = TimeSpan.FromMilliseconds(16);
        _anim.Interval = interval;
        if (!_anim.IsEnabled)
        {
            _animClock.Restart();
            FirstFrame(anim);
            UpdateHalos();
            InvalidateVisual();
            _anim.Start();
        }
    }

    private void StopAnimation()
    {
        var wasRunning = _anim.IsEnabled;
        if (wasRunning) _anim.Stop();
        _animClock.Reset();
        var changed = State.Pulse is not null || !ReferenceEquals(_painted, _model);
        State.Pulse = null;
        _painted = _model;
        UpdateHalos();
        if (wasRunning || changed) InvalidateVisual();
    }

    private void OnAnimTick()
    {
        var anim = Modules.Animator;
        if (anim is null || !IsEffectivelyVisible) { StopAnimation(); return; }
        var now = _animClock.Elapsed;
        var dt = now - _lastFrame;
        _lastFrame = now;
        try
        {
            var next = anim.Frame(_model, State, dt);
            var picture = next is not null && next.Cards.Count == _model.Cards.Count ? next : _model;
            var apart = State.HalosApart;
            var same = ReferenceEquals(picture, _painted);
            _painted = picture;
            UpdateHalos();
            // Same numbers and only the pulse moved: just the halos (14 x 14 each) are drawn again, not the panel.
            if (!same || apart != State.HalosApart) InvalidateVisual();
            if (!anim.Active(_model, State)) StopAnimation();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ErrorLog.Write("Animação: quadro", ex);
            StopAnimation();
        }
    }

    // ---------------------------------------------------------------- the halos of the working cards

    /// <summary>The halo of one working card (a tool or a module's), over the panel: the only thing drawn again on a frame where just the pulse moved.</summary>
    internal sealed class Halo : Control
    {
        private Color _color;
        private double _pulse = -1;

        public Rect Place { get; private set; }

        public Halo() => IsHitTestVisible = false;

        public void Set(Rect place, Color color, double pulse)
        {
            if (_pulse != pulse || _color != color) InvalidateVisual();
            (Place, _color, _pulse) = (place, color, pulse);
        }

        public override void Render(DrawingContext g)
        {
            var alpha = (int)(85 * Math.Clamp(_pulse, 0, 1));
            if (alpha > 0) g.DrawEllipse(Look.Brush(Look.Alpha(alpha, _color)), null, new Rect(Place.Size));
            // The dot again: in the panel's own drawing it is over the halo.
            g.DrawEllipse(Look.Brush(_color), null, new Rect(3, 3, 8, 8));
        }
    }

    private readonly List<Halo> _halos = [];

    internal IReadOnlyList<Halo> Halos => _halos;
    /// <summary>How many times the whole panel was drawn (looked at by the self-test).</summary>
    internal int Paints { get; private set; }
    internal PanelModel Painted => _painted;
    internal void TickForTests() => OnAnimTick();

    private void UpdateHalos()
    {
        var count = 0;
        if (State.Pulse is { } pulse)
        {
            for (var i = 0; i < _painted.Cards.Count; i++)
            {
                var card = _painted.Cards[i];
                var dot = card.Agent is { } agent
                    ? agent.State == ActivityState.Working ? PanelPainter.StatusDot(agent, Look.Accent(agent.Id)) : (Color?)null
                    : card.Extra is { } extra ? Modules.HaloOf(extra) : null;
                if (dot is not { } color) continue;
                var place = CardKit.HaloRect(CardKit.StatusRect(PanelPainter.CardRect(i, _painted.Cards.Count)));
                if (count == _halos.Count)
                {
                    var made = new Halo();
                    _halos.Add(made);
                    VisualChildren.Add(made);
                }
                var halo = _halos[count++];
                if (halo.Place != place) InvalidateArrange();
                halo.Set(place, color, pulse);
            }
        }
        while (_halos.Count > count)
        {
            VisualChildren.Remove(_halos[^1]);
            _halos.RemoveAt(_halos.Count - 1);
        }
        State.HalosApart = count > 0;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        foreach (var halo in _halos) halo.Arrange(halo.Place);
        return finalSize;
    }

    private string? HintFor(string? hover) => hover switch
    {
        "refresh" => "Atualizar agora",
        "menu" => "Menu",
        "close" => "Fechar o painel",
        { } card when CardIndex(card) is { } index && index < _model.Cards.Count => CardHint(_model.Cards[index]),
        _ => null
    };

    private string? CardHint(PanelCard card) =>
        card.Agent is { } agent ? PanelPainter.Details(agent, _model.Now)
        : card.Extra is { } extra ? Modules.EvalGuarded($"Cartão {extra.Id}: detalhes", () => extra.Details(_model.Now), null)
        : null;

    protected override Size MeasureOverride(Size availableSize) => PanelPainter.SizeFor(_model.Cards.Count);

    public override void Render(DrawingContext context)
    {
        Paints++;
        PanelPainter.Paint(context, _painted, State, TopLevel.GetTopLevel(this)?.RenderScaling ?? 1);
    }

    private void SetHover(string? hover)
    {
        if (State.Hover == hover) return;
        State.Hover = hover;
        Cursor = hover is "refresh" or "menu" or "close" ? new Cursor(StandardCursorType.Hand) : Cursor.Default;
        ToolTip.SetIsOpen(this, false);
        _hint.Stop();
        if (hover is not null) _hint.Start();
        SyncAnimation();
        InvalidateVisual();
    }

    private static int? CardIndex(string? hit) =>
        hit is not null && hit.StartsWith("card", StringComparison.Ordinal) && int.TryParse(hit.AsSpan(4), NumberStyles.None, CultureInfo.InvariantCulture, out var index) ? index : null;

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        SetHover(PanelPainter.HitTest(e.GetPosition(this), _model, State));
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        SetHover(null);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var point = e.GetCurrentPoint(this);
        var hit = PanelPainter.HitTest(point.Position, _model, State);
        _hint.Stop();
        ToolTip.SetIsOpen(this, false);
        if (point.Properties.IsRightButtonPressed) { Command?.Invoke("menu"); e.Handled = true; return; }
        if (!point.Properties.IsLeftButtonPressed) return;
        switch (hit)
        {
            case "refresh" or "menu" or "close":
                Command?.Invoke(hit);
                e.Handled = true;
                break;
            case { } card when CardIndex(card) is { } index && index < _model.Cards.Count:
                var item = _model.Cards[index];
                if (item.Agent is { } agent) CardClicked(agent);
                else if (item.Extra is { } extra) Modules.RunGuarded($"Cartão {extra.Id}: clique", extra.Clicked);
                e.Handled = true;
                break;
        }
    }

    private void CardClicked(AgentStatus agent)
    {
        if (agent.Id == "claude" && agent.Quota.Windows.Count == 0 && _model.OfferClaudeConnect) { Command?.Invoke("connect"); return; }
        if (agent.Id == "antigravity")
        {
            // The next quota group ("Gemini", "Claude e GPT"…), as the mouse wheel does on the Windows card.
            ModelChoice.Step(1);
            Command?.Invoke("collect");
            return;
        }
        var (_, kind, both) = PanelPainter.Pick(agent, _model.Now, State.View);
        if (!both) return;
        State.View[agent.Id] = kind == WindowKind.Weekly ? WindowKind.FiveHour : WindowKind.Weekly;
        InvalidateVisual();
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (e.Delta.Y == 0) return;
        if (CardIndex(PanelPainter.HitTest(e.GetPosition(this), _model, State)) is not { } index || index >= _model.Cards.Count) return;
        var card = _model.Cards[index];
        var step = e.Delta.Y > 0 ? -1 : 1;
        if (card.Agent is { Id: "antigravity" })
        {
            ModelChoice.Step(step);
            Command?.Invoke("collect");
            e.Handled = true;
        }
        else if (card.Extra is { } extra)
        {
            Modules.RunGuarded($"Cartão {extra.Id}: rolagem", () => extra.Wheel(step));
            e.Handled = true;
        }
    }
}
