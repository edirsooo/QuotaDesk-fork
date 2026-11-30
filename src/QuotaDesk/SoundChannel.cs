namespace AIUsageMonitor;

/// <summary>
/// One line of the sound mixer: the music, the characters' effects and, with its page open in the Central,
/// Habblaud's own sounds. Each has its switch and its level, so one can be balanced against the other.
/// </summary>
/// <param name="Sample">Played when the level is let go, to hear it; null where the sound itself is already on.</param>
internal sealed record SoundChannel(string Id, string Name, string Hint, Func<bool> On, Action<bool> Switch, Func<int> Level, Action<int> SetLevel, Action? Sample)
{
    /// <param name="hold">The Central: switching off only waits while it is open, without changing the saved setting.</param>
    public static List<SoundChannel> All(bool hold)
    {
        var list = new List<SoundChannel> { Music(hold) };
        if (PanelSound.Rooms) list.Add(Effects(hold));
        if (HabblaudSound.Known) list.Add(Habblaud());
        return list;
    }

    public static SoundChannel Music(bool hold) => new("music", "Música", "Lo-fi e as trilhas de jogo",
        () => PanelSound.Playing, on => PanelSound.SwitchMusic(on, hold), () => PanelSound.Volume, v => PanelSound.Volume = v, null);

    public static SoundChannel Effects(bool hold) => new("effects", "Efeitos", "Teclado, bocejo, despertador, caneta, miado e a comemoração",
        () => PanelSound.EffectsLive, on => PanelSound.SwitchEffects(on, hold), () => PanelSound.EffectsVolume, v => PanelSound.EffectsVolume = v, PanelSound.SampleEffect);

    public static SoundChannel Habblaud() => new("habblaud", "Habblaud", "Avisos, teclado, elevador e rodas do escritório do Habblaud",
        () => HabblaudSound.On, on => HabblaudSound.Set(on, HabblaudSound.Level, sample: on), () => HabblaudSound.Level,
        v => HabblaudSound.Set(HabblaudSound.On, v, sample: false), () => HabblaudSound.Set(true, HabblaudSound.Level, sample: true));
}

/// <summary>
/// Habblaud's sound as its page last said it. Unknown while
/// the page is closed or asleep, and then the mixer has no line for it.
/// </summary>
internal static class HabblaudSound
{
    internal const string Read = "(()=>{try{return window.quotadeskSound?quotadeskSound.get():null}catch{return null}})()";

    public static bool Known { get; private set; }
    public static bool On { get; private set; }
    public static int Level { get; private set; } = 60;

    /// <summary>Runs a script in the page; set by whoever has it open.</summary>
    public static Action<string>? Send { get; set; }
    private static long _asked;

    /// <summary>What the page answers: "1|60". Anything else is an older Habblaud, or not it.</summary>
    internal static (bool On, int Level)? Parse(string? json)
    {
        var text = json?.Trim('"');
        if (text is not { Length: >= 3 and <= 5 } || text[1] != '|' || text[0] is not ('0' or '1')) return null;
        return int.TryParse(text.AsSpan(2), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var level) && level is >= 0 and <= 100
            ? (text[0] == '1', level) : null;
    }

    public static void Report(string? json)
    {
        if (Parse(json) is not { } now) { Forget(); return; }
        // A reading that left before the last change would put the knob back where it was.
        if (Environment.TickCount64 - _asked < 1200 && Known) return;
        if (Known && On == now.On && Level == now.Level) return;
        (Known, On, Level) = (true, now.On, now.Level);
        PanelSound.Repaint();
    }

    public static void Forget()
    {
        if (!Known) return;
        Known = false;
        PanelSound.Repaint();
    }

    internal static string Script(bool on, int level, bool sample) =>
        $"(()=>{{try{{quotadeskSound.set({(on ? "true" : "false")},{Math.Clamp(level, 0, 100)},{(sample ? "true" : "false")})}}catch{{}}}})()";

    public static void Set(bool on, int level, bool sample)
    {
        if (!Known) return;
        (On, Level) = (on, Math.Clamp(level, 0, 100));
        _asked = Environment.TickCount64;
        Send?.Invoke(Script(On, Level, sample));
        PanelSound.Repaint();
    }
}
