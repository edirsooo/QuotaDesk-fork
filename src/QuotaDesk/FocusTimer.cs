namespace AIUsageMonitor;

/// <summary>
/// The focus timer of the routine (a pomodoro): a stretch of focus, then a break, by the clock. It belongs to the app,
/// not to the routine window, so it keeps counting with every window closed; whoever shows it listens to
/// <see cref="Changed"/>. Everything runs on the UI thread.
/// </summary>
internal static class FocusTimer
{
    public enum Phase { Idle, Focus, Break }

    private static System.Windows.Forms.Timer? _timer;
    private static long _endsAt;          // Environment.TickCount64 when the running phase ends
    private static long _leftWhenPaused;  // milliseconds left, while paused

    public static Phase Current { get; private set; } = Phase.Idle;
    public static bool Paused { get; private set; }
    public static int FocusMinutes { get; private set; } = 25;
    public static int BreakMinutes { get; private set; } = 5;
    /// <summary>Focus sessions finished since the app started.</summary>
    public static int Sessions { get; private set; }

    /// <summary>Every second while it runs, and on every start, pause and stop.</summary>
    public static event Action? Changed;
    /// <summary>A phase ran to its end: the phase that ended and its length in minutes.</summary>
    public static event Action<Phase, int>? Finished;

    public static bool Active => Current != Phase.Idle;

    public static TimeSpan Left => Current == Phase.Idle ? TimeSpan.FromMinutes(FocusMinutes)
        : TimeSpan.FromMilliseconds(Math.Max(0, Paused ? _leftWhenPaused : _endsAt - Environment.TickCount64));

    /// <summary>0–1 of the running phase.</summary>
    public static double Fraction
    {
        get
        {
            if (Current == Phase.Idle) return 0;
            var total = (Current == Phase.Focus ? FocusMinutes : BreakMinutes) * 60_000.0;
            return Math.Clamp(1 - Left.TotalMilliseconds / total, 0, 1);
        }
    }

    /// <summary>"24:59", rounded up so a fresh timer reads its full length.</summary>
    public static string Clock
    {
        get
        {
            var seconds = (int)Math.Ceiling(Left.TotalSeconds);
            return $"{seconds / 60:00}:{seconds % 60:00}";
        }
    }

    /// <summary>The lengths can be chosen only while nothing is running.</summary>
    public static void Set(int focusMinutes, int breakMinutes)
    {
        if (Active) return;
        (FocusMinutes, BreakMinutes) = (Math.Clamp(focusMinutes, 1, 180), Math.Clamp(breakMinutes, 0, 60));
        Changed?.Invoke();
    }

    public static void Start() => Begin(Phase.Focus);

    private static void Begin(Phase phase)
    {
        Current = phase;
        Paused = false;
        _endsAt = Environment.TickCount64 + (phase == Phase.Focus ? FocusMinutes : BreakMinutes) * 60_000L;
        if (_timer is null)
        {
            _timer = new System.Windows.Forms.Timer { Interval = 500 };
            _timer.Tick += (_, _) => Tick();
        }
        _timer.Start();
        Changed?.Invoke();
    }

    public static void TogglePause()
    {
        if (!Active) return;
        if (Paused) { _endsAt = Environment.TickCount64 + _leftWhenPaused; Paused = false; _timer?.Start(); }
        else { _leftWhenPaused = Math.Max(0, _endsAt - Environment.TickCount64); Paused = true; _timer?.Stop(); }
        Changed?.Invoke();
    }

    public static void Stop()
    {
        _timer?.Stop();
        Current = Phase.Idle;
        Paused = false;
        Changed?.Invoke();
    }

    private static void Tick()
    {
        if (!Active || Paused) return;
        if (Environment.TickCount64 < _endsAt) { Changed?.Invoke(); return; }
        var ended = Current;
        if (ended == Phase.Focus)
        {
            Sessions++;
            if (BreakMinutes > 0) Begin(Phase.Break); else Stop();
            Finished?.Invoke(Phase.Focus, FocusMinutes);
        }
        else
        {
            Stop();
            Finished?.Invoke(Phase.Break, BreakMinutes);
        }
    }
}
