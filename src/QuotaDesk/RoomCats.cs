using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Reflection;

namespace AIUsageMonitor;

/// <summary>
/// The cats are painted into the room plates. Each one has a second frame of the head only (a blink with the tongue out, lifting the head, a
/// yawn, a meow; never a limb, which the image editor tends to duplicate) kept as a small patch over the cat only, in both lights of the room; now and then the patch is shown for
/// a moment. A patch is a few thousand pixels, so the cats cost nothing while they sit still.
/// </summary>
internal static class RoomCats
{
    /// <summary>Box = where the patch goes in the room's 498×381 picture. Every Period ms the cat moves for Hold ms;
    /// Beat &gt; 0 makes it go back and forth (a lick, a wave) instead of holding the pose.</summary>
    private sealed record Cat(string Id, Rectangle Box, int Period, int Offset, int Hold, int Beat);

    private static readonly Cat[] Cats =
    [
        new("codex", new Rectangle(397, 227, 33, 35), 17_000, 3_000, 3_200, 400),        // slow blinks, tongue out
        new("claude", new Rectangle(67, 284, 57, 52), 31_000, 12_000, 5_500, 0),         // wakes up and looks at you
        new("antigravity", new Rectangle(430, 177, 31, 22), 13_000, 7_000, 1_600, 0),    // squints and tilts the head
        new("creative", new Rectangle(83, 264, 43, 36), 23_000, 16_000, 2_200, 0),       // yawns
        new("org", new Rectangle(68, 274, 40, 30), 19_000, 9_000, 2_800, 500),           // a happy meow
    ];

    private static readonly Dictionary<string, (Bitmap Night, Bitmap? Day)?> Patches = [];
    private static readonly long Started = Environment.TickCount64;

    /// <summary>Previews only: every cat shows its second frame.</summary>
    internal static bool ForceMoving { get; set; }

    internal static bool Moving(string id, long elapsedMs)
    {
        if (Array.Find(Cats, c => c.Id == id) is not { } cat) return false;
        var t = (Math.Max(0, elapsedMs) + cat.Offset) % cat.Period;
        return t < cat.Hold && (cat.Beat == 0 || t / cat.Beat % 2 == 0);
    }

    /// <summary>Claude's cat sleeps (the "z" over it) except while its head is up.</summary>
    public static bool Asleep(string id) => !ForceMoving && !Moving(id, AnimClock.Since(Started));

    /// <summary>
    /// Draws the cat's second frame when it is time. <paramref name="g"/> is in device pixels; the room's picture has
    /// its corner at (x, y) and is scaled by (kx, ky) from its 498×381 source.
    /// </summary>
    /// <param name="glow">The room's code-painted lamplight, if it has one: the patch gets the same light as the plate
    /// around it (<paramref name="glass"/> = the room's window panes, which the glow leaves alone).</param>
    public static void Draw(Graphics g, string id, SkyState? sky, float x, float y, float kx, float ky, RoomGlow? glow = null, IReadOnlyList<RectangleF>? glass = null)
    {
        var moving = ForceMoving || Moving(id, AnimClock.Since(Started));
        PanelSound.Cat(id, moving);
        if (!moving) return;
        if (Array.Find(Cats, c => c.Id == id) is not { } cat || Load(id) is not { } patch) return;
        var dest = Rectangle.FromLTRB((int)Math.Round(x + cat.Box.Left * kx), (int)Math.Round(y + cat.Box.Top * ky),
            (int)Math.Round(x + cat.Box.Right * kx), (int)Math.Round(y + cat.Box.Bottom * ky));
        var saved = g.Save();
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        RoomLight.Draw(g, patch.Day, patch.Night, dest, sky, glow);
        if (glow is not null && sky is not null && patch.Day is not null)
            glow.Paint(g, new RectangleF(x, y, 498 * kx, 381 * ky), glass, RoomLight.Lamps(sky), dest);
        g.Restore(saved);
    }

    private static (Bitmap Night, Bitmap? Day)? Load(string id)
    {
        if (Patches.TryGetValue(id, out var ready)) return ready;
        var assembly = Assembly.GetExecutingAssembly();
        var names = assembly.GetManifestResourceNames();
        Bitmap? Read(string file)
        {
            var resource = names.FirstOrDefault(n => n.EndsWith("." + file, StringComparison.OrdinalIgnoreCase));
            if (resource is null) return null;
            using var stream = Cast.Open(assembly, resource);
            using var source = new Bitmap(stream);
            var image = new Bitmap(source.Width, source.Height, PixelFormat.Format32bppPArgb);
            using var graphics = Graphics.FromImage(image);
            graphics.CompositingMode = CompositingMode.SourceCopy;
            graphics.DrawImage(source, new Rectangle(0, 0, source.Width, source.Height));
            return image;
        }
        var night = Read($"voxel-cat-{id}.png");
        var day = night is null ? null : Read($"voxel-cat-{id}-day.png");
        if (day is not null && day.Size != night!.Size) { day.Dispose(); day = null; }
        return Patches[id] = night is null ? null : (night, day);
    }

    public static void Release()
    {
        foreach (var patch in Patches.Values)
        {
            patch?.Night.Dispose();
            patch?.Day?.Dispose();
        }
        Patches.Clear();
    }

    internal static string SelfTest()
    {
        var report = new List<string>();
        void Check(string label, bool ok) => report.Add($"{(ok ? "PASS" : "FAIL")} {label}");
        foreach (var cat in Cats)
        {
            var moving = Enumerable.Range(0, cat.Period / 50).Count(i => Moving(cat.Id, i * 50L)) * 50;
            Check($"gato {cat.Id}: mexe-se um pouco em cada ciclo ({moving} ms de {cat.Period})", moving >= 700 && moving <= cat.Period / 3);
            Check($"gato {cat.Id}: quadro embutido nas duas luzes", Load(cat.Id) is { Day: not null } p && p.Night.Size == cat.Box.Size);
        }
        Release();
        return string.Join(Environment.NewLine, report);
    }
}
