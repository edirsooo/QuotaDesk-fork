namespace AIUsageMonitor;

/// <summary>
/// Who does what in the site's loops (--site-loops), as a fraction of the loop so it repeats with no jump: everyone works
/// most of the time, and every few seconds someone looks at you, stretches or has a coffee. The rooms start at different
/// points of the script, so the changes never happen all at once. Previews only: the real panel picks poses from the state.
/// </summary>
internal static class SiteChoreography
{
    private static double At(long t, long loop, double offset) => ((t + offset * loop) % loop + loop) % loop / loop;

    private static string Pick(double u, (double Until, string Pose)[] script) =>
        script.FirstOrDefault(s => u < s.Until).Pose ?? script[^1].Pose;

    private static string Alt(long t, int ms, string a, string b) => t / ms % 2 == 0 ? a : b;

    /// <summary>Codex, Claude and Antigravity at their desks.</summary>
    public static string Desk(string id, long t, long loop)
    {
        var offset = id switch { "claude" => 0.33, "antigravity" => 0.66, _ => 0.0 };
        var pose = Pick(At(t, loop, offset),
        [
            (0.16, "type"), (0.24, "look"), (0.37, "type"), (0.385, "blink"), (0.48, "type"), (0.58, "stretch"),
            (0.66, "coffee"), (0.72, "sip"), (0.77, "coffee"), (0.785, "blink"), (1.0, "type"),
        ]);
        return pose == "type" ? Alt(t, 375, "type-a", "type-b") : pose;
    }

    public static string Creative(long t, long loop)
    {
        var pose = Pick(At(t, loop, 0.5),
        [
            (0.2, "draw"), (0.28, "look"), (0.45, "draw"), (0.465, "blink"), (0.55, "draw"), (0.64, "stretch"),
            (0.7, "coffee"), (0.76, "sip"), (0.8, "coffee"), (1.0, "draw"),
        ]);
        return pose == "draw" ? Alt(t, 420, "draw-a", "draw-b") : pose;
    }

    /// <summary>The routine's room: notes, a look at the list, a sip and a small celebration.</summary>
    public static string Org(long t, long loop)
    {
        var pose = Pick(At(t, loop, 0.15),
        [
            (0.18, "write"), (0.26, "think"), (0.4, "type"), (0.47, "look"), (0.55, "sip"), (0.68, "write"),
            (0.78, "cheer"), (0.86, "stretch"), (1.0, "write"),
        ]);
        return pose switch
        {
            "write" => Alt(t, 300, "write", "write-b"),
            "type" => Alt(t, 400, "type", "type-b"),
            "cheer" => Alt(t, 400, "cheer", "cheer-b"),
            _ => pose,
        };
    }

    /// <summary>The technician beside the machines.</summary>
    public static string Tech(long t, long loop)
    {
        var pose = Pick(At(t, loop, 0.8),
        [
            (0.18, "work"), (0.26, "tablet"), (0.33, "look"), (0.45, "work"), (0.52, "thumbs"), (0.6, "coffee"),
            (0.66, "sip"), (0.72, "coffee"), (0.8, "stretch"), (0.815, "blink"), (1.0, "work"),
        ]);
        return pose == "work" ? Alt(t, 450, "work-a", "work-b") : pose;
    }

    /// <summary>The cats lift their heads twice per loop.</summary>
    public static bool CatsUp(long t, long loop)
    {
        var u = At(t, loop, 0);
        return u is >= 0.25 and < 0.36 or >= 0.7 and < 0.8;
    }
}
