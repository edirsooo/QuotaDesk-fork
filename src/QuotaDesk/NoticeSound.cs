namespace AIUsageMonitor;

/// <summary>
/// A sound of its own for each kind of notice. Synthesized here (no audio files): short, soft, each with a shape easy to tell apart.
/// The routine's reminder keeps its "plim-plom" (Chime).
/// </summary>
internal static class NoticeSound
{
    internal enum Kind { Renewal, PlanChange, CreditsExpiring, ReadingBroken, RenderDone, RenderFailed, PcAlert, Updated }

    public static bool Enabled { get; set; } = true;
    /// <summary>5–100, the panel's volume setting.</summary>
    public static int Volume { get; set; } = 50;
    private static readonly Dictionary<Kind, byte[]> Cache = [];

    public static string Describe(Kind k) => k switch
    {
        Kind.Renewal => "cota renovada: arpejo subindo, alegre",
        Kind.PlanChange => "plano mudou: três toques iguais",
        Kind.CreditsExpiring => "créditos vencendo: duas notas descendo, tipo relógio",
        Kind.ReadingBroken => "leitura falhou: dois toques graves",
        Kind.RenderDone => "render pronto: fanfarra curta",
        Kind.RenderFailed => "render falhou: nota caindo",
        Kind.PcAlert => "PC no limite: alerta alternado",
        _ => "atualização: varredura subindo"
    };

    public static void Play(Kind kind)
    {
        if (!Enabled) return;
        try
        {
            byte[] wave;
            lock (Cache) { if (!Cache.TryGetValue(kind, out wave!)) Cache[kind] = wave = Build(kind); }
            using var player = new System.Media.SoundPlayer(new MemoryStream(wave));
            player.Play();   // returns at once; plays on a system thread
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or TimeoutException) { }
    }

    /// <summary>Notes as (MIDI note, start s, length s); bells with two soft overtones and a quick decay.</summary>
    private static (int Note, double At, double Len)[] Score(Kind k) => k switch
    {
        Kind.Renewal => [(72, 0, .16), (76, .09, .16), (79, .18, .16), (84, .27, .45)],
        Kind.PlanChange => [(81, 0, .14), (81, .16, .14), (81, .32, .22)],
        Kind.CreditsExpiring => [(83, 0, .32), (76, .22, .5)],
        Kind.ReadingBroken => [(52, 0, .2), (52, .24, .32)],
        Kind.RenderDone => [(67, 0, .12), (67, .11, .12), (72, .24, .55), (76, .24, .55)],
        Kind.RenderFailed => [(64, 0, .2), (58, .18, .5)],
        Kind.PcAlert => [(69, 0, .12), (64, .13, .12), (69, .26, .12), (64, .39, .2)],
        _ => [(60, 0, .12), (67, .06, .12), (72, .12, .12), (79, .18, .4)]
    };

    internal static byte[] Build(Kind kind)
    {
        const int rate = 44100;
        var score = Score(kind);
        var total = score.Max(n => n.At + n.Len) + .25;
        var samples = new double[(int)(total * rate)];
        foreach (var (note, at, len) in score)
        {
            var f = 440 * Math.Pow(2, (note - 69) / 12.0);
            var start = (int)(at * rate);
            var count = (int)((len + .2) * rate);
            for (var i = 0; i < count && start + i < samples.Length; i++)
            {
                var t = i / (double)rate;
                var attack = Math.Min(1, t / .006);
                var decay = Math.Exp(-t * (kind is Kind.ReadingBroken or Kind.PcAlert ? 9 : 6));
                var tone = Math.Sin(2 * Math.PI * f * t) + .28 * Math.Sin(4 * Math.PI * f * t) + .1 * Math.Sin(6 * Math.PI * f * t);
                samples[start + i] += tone * attack * decay;
            }
        }
        var peak = Math.Max(1e-6, samples.Max(Math.Abs));
        var gain = .55 * Math.Clamp(Volume, 5, 100) / 100.0 / peak;
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        w.Write("RIFF"u8); w.Write(36 + samples.Length * 2); w.Write("WAVE"u8);
        w.Write("fmt "u8); w.Write(16); w.Write((short)1); w.Write((short)1); w.Write(rate); w.Write(rate * 2); w.Write((short)2); w.Write((short)16);
        w.Write("data"u8); w.Write(samples.Length * 2);
        foreach (var s in samples) w.Write((short)Math.Clamp(s * gain * short.MaxValue, short.MinValue, short.MaxValue));
        w.Flush();
        return ms.ToArray();
    }

    /// <summary>The volume changed: the waves are made again at the new level.</summary>
    public static void Reset() { lock (Cache) Cache.Clear(); }
}
