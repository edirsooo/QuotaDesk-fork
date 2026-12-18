namespace AIUsageMonitor;

/// <summary>
/// What the "TAREFA PESADA" footer of the computer cards says. The progress is never invented: it exists only when a
/// render script reports it.
/// </summary>
internal static class TaskFooter
{
    /// <summary>The line: the label (the program while a job runs), its progress and percentage, and the rest.</summary>
    internal sealed record Line(string Label, bool Accent, bool Alert, double? Progress, string Percent, string Rest);

    public const double MinProgress = 0.03;
    public static readonly TimeSpan MinElapsed = TimeSpan.FromSeconds(30);

    /// <summary>"BLENDER", "FFMPEG", "CHROME HEADLESS"; a job only the render gate reported is "RENDER".</summary>
    public static string ProgramName(HeavyTask task)
    {
        var name = task.Process.Trim();
        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) name = name[..^4];
        if (task.FromScript && name is "fila" or "portão" or "portao" or "script" or "") name = "render";
        return name.ToUpperInvariant();
    }

    /// <summary>
    /// What is left of a job from its own progress: elapsed × (100 − p) ÷ p. Nothing below 3% or before 30 s of job
    /// (the ratio swings too much there), nor at 100%.
    /// </summary>
    public static TimeSpan? Estimate(TimeSpan elapsed, double? progress)
    {
        if (progress is not { } p || double.IsNaN(p) || p < MinProgress || p >= 1 || elapsed < MinElapsed) return null;
        return TimeSpan.FromSeconds(elapsed.TotalSeconds * (1 - p) / p);
    }

    /// <summary>"~12min", "~1h 20min" (to 5 minutes from one hour on), "~1min" at the end.</summary>
    public static string Round(TimeSpan left)
    {
        var minutes = Math.Max(1, (int)Math.Ceiling(left.TotalMinutes));
        if (minutes < 60) return $"~{minutes}min";
        var five = (int)Math.Round(left.TotalMinutes / 5) * 5;
        return five % 60 == 0 ? $"~{five / 60}h" : $"~{five / 60}h {five % 60:00}min";
    }

    /// <summary>"8min", "1h 05min", "2d 3h", "40s".</summary>
    public static string Span(TimeSpan t)
    {
        if (t < TimeSpan.Zero) t = TimeSpan.Zero;
        if (t.TotalDays >= 1) return $"{(int)t.TotalDays}d {t.Hours}h";
        if (t.TotalHours >= 1) return $"{(int)t.TotalHours}h {t.Minutes:00}min";
        return t.TotalMinutes >= 1 ? $"{(int)t.TotalMinutes}min" : $"{Math.Max(1, (int)t.TotalSeconds)}s";
    }

    /// <summary>The footer's line for this reading. <paramref name="eta"/>: the time left, when known.</summary>
    public static Line Compose(HeavyTask? task, PcAlert? alert, DateTimeOffset now, TimeSpan? eta)
    {
        if (alert is not null) return new Line(alert.Title.ToUpperInvariant(), false, true, null, "", alert.Text);
        if (task is null) return new Line("TAREFA PESADA", false, false, null, "", "nenhuma agora");
        var name = ProgramName(task);
        var running = "rodando há " + Span(now - task.Since);
        if (task.Progress is { } p && !double.IsNaN(p))
        {
            var done = Math.Clamp(p, 0, 1);
            return new Line(name, true, false, done, $"{Math.Floor(done * 100):0}%", eta is { } e ? Round(e) : running);
        }
        return new Line(name, true, false, null, "", running);
    }

    /// <summary>"Luna" / "Luna +1": the first name and how many more.</summary>
    private static string Names(IReadOnlyList<string> people) => people[0] + (people.Count > 1 ? $" +{people.Count - 1}" : "");

    /// <summary>
    /// The Mac's shared render gate on the line: who has the turn in the label ("LUNA | Render · 2min", "LUNA 70% | Fila:
    /// Alex"); a render that did not go through the gate says so ("BRUNO | Render fora da fila · 8min") and whoever else
    /// renders outside comes before the queue ("Também: Bruno"), because that one is using the machine now. With somebody
    /// waiting at the gate, a render outside it still says so ("BRUNO | Render fora da fila · Fila: Luna"), so it never
    /// reads like the gate's own turn ("LUNA | Fila: Alex"). Null: the gate has nothing to say (or an alert took the line).
    /// </summary>
    public static Line? Gate(Line line, PcSnapshot pc, DateTimeOffset now)
    {
        if (line.Alert || (pc.GateOwner is null && pc.GateQueue.Count == 0 && pc.GateAlso.Count == 0)) return null;
        var task = pc.Task;
        var who = pc.GateOwner?.ToUpperInvariant() ?? (task?.Kind == TaskKind.Render ? "RENDER" : "ESPERA");
        var next = pc.GateAlso.Count > 0 ? "Também: " + Names(pc.GateAlso) : pc.GateQueue.Count > 0 ? "Fila: " + Names(pc.GateQueue) : null;
        // Keep the next person's name visible even when progress is known.
        if (next is not null)
        {
            if (pc.GateOwner is not null && line.Progress is not null) who += " " + line.Percent;
            if (pc.GateOutside && pc.GateAlso.Count == 0) next = OutsideGate + next;
            return line with { Label = who, Rest = next, Progress = null, Percent = "" };
        }
        if (line.Progress is not null || task is null) return line with { Label = who };
        return line with { Label = who, Rest = (pc.GateOutside ? OutsideGate : "Render · ") + Span(now - task.Since) };
    }

    /// <summary>How the footer's text starts when the render did not go through the gate.</summary>
    public const string OutsideGate = "Render fora da fila · ";

    /// <summary>
    /// The wordings of the gate's text, longest first, so a narrow card says a shorter one whole before anything ends
    /// in "…": "Render fora da fila · 8min" → "Fora da fila · 8min" → "Fora da fila". With somebody waiting the queue's
    /// name stays while it fits ("Fora · Fila: Luna"); every wording still says the render is outside the gate.
    /// </summary>
    public static IReadOnlyList<string> RestWordings(string rest)
    {
        var list = new List<string> { rest };
        void Add(string t) { if (t.Length > 0 && !list.Contains(t)) list.Add(t); }
        if (rest.StartsWith(OutsideGate, StringComparison.Ordinal))
        {
            var tail = rest[OutsideGate.Length..];
            Add("Fora da fila · " + tail);
            if (tail.StartsWith("Fila: ", StringComparison.Ordinal)) Add("Fora · " + tail);
            Add("Fora da fila");
        }
        return list;
    }

    /// <summary>The longest wording of <paramref name="rest"/> that fits in <paramref name="room"/>; else the shortest.</summary>
    public static string Fit(string rest, float room, Func<string, float> measure)
    {
        var all = RestWordings(rest);
        return all.FirstOrDefault(t => measure(t) <= room) ?? all[^1];
    }

    /// <summary>The raw time left of a task: what the script said, else the estimate from its own progress.</summary>
    public static TimeSpan? Raw(HeavyTask task, DateTimeOffset now) =>
        task.Eta is { } given && !task.EtaEstimated ? given : Estimate(now - task.Since, task.Progress);
}
