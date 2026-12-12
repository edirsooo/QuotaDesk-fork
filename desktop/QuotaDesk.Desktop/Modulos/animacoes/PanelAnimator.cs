using AIUsageMonitor;

namespace QuotaDesk.Desktop.Modulos.Animacoes;

/// <summary>
/// Animates the modern panel without burning CPU at rest:
/// 1) Pulses the "Trabalhando" halo at the Windows speed (3.6 rad/s, a full breath in 1.75 s) with 5 frames a second,
///    only while a visible card is Working. On such a frame the target itself is returned, so only the halos are drawn.
/// 2) Smoothly eases bar percentage changes over 300 ms at ~30 fps, then steps back down to 5 Hz (if Working) or
///    stops completely (if Idle).
/// 3) Stops completely when the panel is hidden/minimized or the system requests reduced motion.
/// </summary>
internal sealed class PanelAnimator : IPanelAnimator
{
    /// <summary>Matches MonitorForm.cs:2727 (0.45 rad per 125 ms frame = 3.6 rad/s).</summary>
    public const double PulseRadiansPerSecond = 0.45 / 0.125;
    private const double TwoPi = Math.PI * 2.0;

    /// <summary>Windows draws every 125 ms (MonitorForm.cs:350). Here each frame costs a window present, so 5 a second: same speed, fewer steps.</summary>
    public static readonly TimeSpan PulseInterval = TimeSpan.FromMilliseconds(200);

    /// <summary>Higher frame rate only for the brief ~300 ms bar transition.</summary>
    public static readonly TimeSpan TransitionInterval = TimeSpan.FromMilliseconds(33);

    /// <summary>Duration of bar percentage transitions (250–350 ms budget).</summary>
    public static readonly TimeSpan TransitionDuration = TimeSpan.FromMilliseconds(300);

    private const double ChangeThreshold = 0.05;

    private readonly Func<bool> _isHidden;
    private readonly Func<bool> _reducedMotion;
    private readonly Action? _onIntervalChanged;

    private readonly Dictionary<WindowKey, Track> _tracks = [];
    private readonly HashSet<WindowKey> _seen = [];
    private PanelModel? _lastSyncedModel;
    private bool _lastSyncedAllowTransitions;
    private bool _hasTransitions;
    private double _phase;

    public PanelAnimator(Func<bool>? isHidden = null, Func<bool>? reducedMotion = null, Action? onIntervalChanged = null)
    {
        _isHidden = isHidden ?? (() => false);
        _reducedMotion = reducedMotion ?? (() => false);
        _onIntervalChanged = onIntervalChanged;
    }

    public TimeSpan Interval => _hasTransitions ? TransitionInterval : PulseInterval;

    public bool Active(PanelModel target, PanelState state)
    {
        if (_isHidden() || _reducedMotion())
        {
            SyncTargets(target, allowTransitions: false);
            _phase = 0;
            return false;
        }

        SyncTargets(target, allowTransitions: true);
        var working = HasWorkingCard(target);
        if (!working) _phase = 0;
        return working || _hasTransitions;
    }

    public PanelModel Frame(PanelModel target, PanelState state, TimeSpan elapsed)
    {
        if (_isHidden() || _reducedMotion())
        {
            SyncTargets(target, allowTransitions: false);
            state.Pulse = null;
            _phase = 0;
            return target;
        }

        SyncTargets(target, allowTransitions: true);
        var dt = elapsed < TimeSpan.Zero ? TimeSpan.Zero : elapsed;

        var working = HasWorkingCard(target);
        if (working)
        {
            _phase = (_phase + dt.TotalSeconds * PulseRadiansPerSecond) % TwoPi;
            state.Pulse = 0.5 + 0.5 * Math.Sin(_phase);
        }
        else
        {
            _phase = 0;
            state.Pulse = null;
        }

        var hadTransitions = _hasTransitions;
        if (hadTransitions)
        {
            var stillActive = false;
            foreach (var track in _tracks.Values)
            {
                if (!track.Active) continue;
                track.Advance(dt);
                if (track.Active) stillActive = true;
            }
            _hasTransitions = stillActive;
        }

        if (hadTransitions && !_hasTransitions && working)
            _onIntervalChanged?.Invoke();

        // When no transition is active, return target untouched (zero allocations, exact final text).
        return _hasTransitions ? BuildInterpolated(target) : target;
    }

    /// <summary>Snaps all tracked percentages to <paramref name="model"/> without starting transitions (e.g. after unhiding).</summary>
    public void Snap(PanelModel model)
    {
        _lastSyncedModel = null;
        SyncTargets(model, allowTransitions: false);
    }

    private static bool HasWorkingCard(PanelModel model)
    {
        var cards = model.Cards;
        for (var i = 0; i < cards.Count; i++)
            if (cards[i].Agent?.State == ActivityState.Working || cards[i].Extra is { } extra && Modules.HaloOf(extra) is not null)
                return true;
        return false;
    }

    private void SyncTargets(PanelModel target, bool allowTransitions)
    {
        if (ReferenceEquals(target, _lastSyncedModel) && allowTransitions == _lastSyncedAllowTransitions)
            return;

        _lastSyncedModel = target;
        _lastSyncedAllowTransitions = allowTransitions;
        _seen.Clear();

        var cards = target.Cards;
        for (var i = 0; i < cards.Count; i++)
        {
            if (cards[i].Agent is not { } agent) continue;
            SyncWindows(agent.Id, agent.Quota.Windows, allowTransitions);
            if (agent.AllWindows is { } all) SyncWindows(agent.Id, all, allowTransitions);
        }

        // Drop tracks for windows no longer visible so they cannot keep the timer alive.
        if (_tracks.Count > _seen.Count)
        {
            List<WindowKey>? stale = null;
            foreach (var key in _tracks.Keys)
                if (!_seen.Contains(key))
                    (stale ??= []).Add(key);
            if (stale is not null)
                foreach (var key in stale)
                    _tracks.Remove(key);
        }

        var any = false;
        foreach (var track in _tracks.Values)
        {
            if (track.Active) { any = true; break; }
        }
        _hasTransitions = any;
    }

    private void SyncWindows(string agentId, IReadOnlyList<LimitWindow> windows, bool allowTransitions)
    {
        for (var i = 0; i < windows.Count; i++)
        {
            var w = windows[i];
            if (!double.IsFinite(w.UsedPercent)) continue;
            var key = KeyOf(agentId, w);
            if (!_seen.Add(key)) continue;

            var clamped = Math.Clamp(w.UsedPercent, 0, 100);
            if (!_tracks.TryGetValue(key, out var track))
            {
                // First time seen: start at the target value (no animation on initial load).
                _tracks[key] = new Track(clamped);
                continue;
            }

            if (w.Unavailable || !allowTransitions)
            {
                track.Snap(clamped);
                continue;
            }

            if (Math.Abs(clamped - track.Target) >= ChangeThreshold)
                track.StartTransition(clamped);
            else if (!track.Active)
                track.Snap(clamped);
        }
    }

    private PanelModel BuildInterpolated(PanelModel target)
    {
        var cards = target.Cards;
        var updatedCards = new PanelCard[cards.Count];
        Dictionary<string, AgentStatus>? updatedAgents = null;
        var anyCardChanged = false;

        for (var i = 0; i < cards.Count; i++)
        {
            var card = cards[i];
            if (card.Agent is not { } agent)
            {
                updatedCards[i] = card;
                continue;
            }

            var nextAgent = InterpolateAgent(agent);
            if (ReferenceEquals(nextAgent, agent))
            {
                updatedCards[i] = card;
            }
            else
            {
                anyCardChanged = true;
                updatedCards[i] = card with { Agent = nextAgent };
                (updatedAgents ??= new(StringComparer.Ordinal))[agent.Id] = nextAgent;
            }
        }

        if (!anyCardChanged) return target;

        IReadOnlyList<AgentStatus> nextAgents = target.Agents;
        if (updatedAgents is not null)
        {
            var list = new AgentStatus[target.Agents.Count];
            for (var i = 0; i < target.Agents.Count; i++)
                list[i] = updatedAgents.TryGetValue(target.Agents[i].Id, out var a) ? a : target.Agents[i];
            nextAgents = list;
        }

        return target with { Agents = nextAgents, Cards = updatedCards };
    }

    private AgentStatus InterpolateAgent(AgentStatus agent)
    {
        var nextQuotaWindows = InterpolateWindows(agent.Id, agent.Quota.Windows);
        var nextAllWindows = agent.AllWindows is { } all ? InterpolateWindows(agent.Id, all) : null;
        if (ReferenceEquals(nextQuotaWindows, agent.Quota.Windows) && ReferenceEquals(nextAllWindows, agent.AllWindows))
            return agent;

        return agent with
        {
            Quota = ReferenceEquals(nextQuotaWindows, agent.Quota.Windows) ? agent.Quota : agent.Quota with { Windows = nextQuotaWindows },
            AllWindows = nextAllWindows
        };
    }

    private IReadOnlyList<LimitWindow> InterpolateWindows(string agentId, IReadOnlyList<LimitWindow> windows)
    {
        LimitWindow[]? copy = null;
        for (var i = 0; i < windows.Count; i++)
        {
            var w = windows[i];
            if (!_tracks.TryGetValue(KeyOf(agentId, w), out var track) || !track.Active) continue;
            if (copy is null)
            {
                copy = new LimitWindow[windows.Count];
                for (var j = 0; j < i; j++) copy[j] = windows[j];
            }
            copy[i] = w with { UsedPercent = track.Current };
        }
        if (copy is not null)
        {
            for (var i = 0; i < windows.Count; i++)
                copy[i] ??= windows[i];
            return copy;
        }
        return windows;
    }

    private static WindowKey KeyOf(string agentId, LimitWindow w) =>
        new(agentId, w.Group ?? "", w.Kind, w.Label);

    private readonly record struct WindowKey(string AgentId, string Group, WindowKind Kind, string Label);

    private sealed class Track
    {
        public double From { get; private set; }
        public double Target { get; private set; }
        public double Current { get; private set; }
        public TimeSpan Elapsed { get; private set; }
        public bool Active { get; private set; }

        public Track(double value)
        {
            From = Target = Current = value;
        }

        public void Snap(double value)
        {
            From = Target = Current = value;
            Elapsed = TimeSpan.Zero;
            Active = false;
        }

        public void StartTransition(double newTarget)
        {
            From = Current;
            Target = newTarget;
            Elapsed = TimeSpan.Zero;
            Active = Math.Abs(Target - From) >= ChangeThreshold;
            if (!Active) Current = Target;
        }

        public void Advance(TimeSpan dt)
        {
            if (!Active) return;
            Elapsed += dt;
            if (Elapsed >= TransitionDuration)
            {
                Snap(Target);
                return;
            }
            // Monotonic cubic ease-out: smooth deceleration from From to Target.
            var t = Math.Clamp(Elapsed.TotalMilliseconds / TransitionDuration.TotalMilliseconds, 0.0, 1.0);
            var inv = 1.0 - t;
            var eased = 1.0 - inv * inv * inv;
            Current = From + (Target - From) * eased;
        }
    }
}
