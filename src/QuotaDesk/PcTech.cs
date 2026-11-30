using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Reflection;

namespace AIUsageMonitor;

/// <summary>
/// The technician of the server room: standing by the window, he
/// follows the machine. Free = coffee, tablet, a look at you; busy = screwdriver on the racks; rendering = arms
/// crossed, watching it run; at the limit = wiping his forehead between two turns of the screwdriver; no reading yet =
/// reading the tablet. The poses are drawn over the room plate (assets\voxel-pc-tech-*.png, room-sized canvases);
/// without them the room simply has no technician.
/// </summary>
internal static class PcTech
{
    private static readonly string[] Poses =
        ["idle", "look", "blink", "tablet", "work-a", "work-b", "watch", "alert", "coffee", "sip", "stretch", "thumbs"];
    private const int RoomW = 498, RoomH = 381;
    // the poses came out smaller than the other rooms' people; 1.42x made him bigger than them (he stands,
    // they sit), so 1.2x: about the height of a seated neighbour with the chair. Feet on the floor line, the
    // screwdriver still at the CPU rack.
    private const float Grow = 1.2f, PivotX = 241, PivotY = 360;
    private static readonly long Started = Environment.TickCount64;
    private static readonly PoseFade Fade = new();

    private sealed record Art(Rectangle Box, Dictionary<string, Bitmap> Sprites);
    private static Lazy<Art?> _art = new(Load);
    private static Size _scaledFor;
    private static readonly Dictionary<string, Bitmap> Scaled = new(StringComparer.Ordinal);

    /// <summary>Previews only: pins a pose.</summary>
    internal static string? ForcedPose { get; set; }

    public static bool Available => _art.Value is not null;

    private static Art? Load()
    {
        var assembly = Assembly.GetExecutingAssembly();
        var names = assembly.GetManifestResourceNames();
        var full = new Dictionary<string, Bitmap>(StringComparer.Ordinal);
        foreach (var pose in Poses)
        {
            var resource = Cast.Find(names, "voxel-pc-tech-" + pose + ".png");
            if (resource is null) continue;
            using var stream = Cast.Open(assembly, resource);
            using var source = new Bitmap(stream);
            var image = new Bitmap(source.Width, source.Height, PixelFormat.Format32bppPArgb);
            using (var g = Graphics.FromImage(image))
            {
                g.CompositingMode = CompositingMode.SourceCopy;
                // Explicit size: the PNGs carry a 96 DPI tag that would rescale an unscaled copy on a scaled display.
                g.DrawImage(source, new Rectangle(0, 0, source.Width, source.Height));
            }
            full[pose] = image;
        }
        if (!full.ContainsKey("idle") || full.Values.Any(b => b.Width != RoomW || b.Height != RoomH))
        {
            foreach (var b in full.Values) b.Dispose();
            return null;
        }
        var box = full.Values.Select(SpriteCrop.Bounds).Aggregate(Rectangle.Union);
        var cut = full.ToDictionary(kv => kv.Key, kv => SpriteCrop.Cut(kv.Value, box), StringComparer.Ordinal);
        foreach (var b in full.Values) b.Dispose();
        return new Art(box, cut);
    }

    /// <summary>The pose for this moment. <paramref name="ms"/> = time the room has been animating.</summary>
    internal static string Pose(PcSnapshot? pc, long ms)
    {
        var t = Math.Max(0, ms);
        if (pc is null) return t % 9_000 is >= 6_000 and < 6_220 ? "blink" : "tablet";       // still reading the machine
        switch (pc.Verdict)
        {
            case PcVerdict.Limit:
            {
                var c = t % 7_000;                                                          // two turns, then the forehead
                return c < 4_200 ? (t / 450 % 2 == 0 ? "work-a" : "work-b") : "alert";
            }
            case PcVerdict.Rendering:
            {
                var c = t % 30_000;                                                         // watching it run
                if (c is >= 16_000 and < 18_500) return "look";
                if (c >= 24_000) return c % 6_000 is >= 2_000 and < 2_900 ? "sip" : "coffee";
                return "watch";
            }
            case PcVerdict.Busy:
            {
                var c = t % 20_000;
                if (c is >= 17_800) return "look";                                          // a glance at you now and then
                return t / 450 % 2 == 0 ? "work-a" : "work-b";
            }
            default:
            {
                // Free: an easy minute, like the other rooms' breaks.
                var c = t % 64_000;
                if (c < 14_000) return c % 4_700 is >= 4_450 ? "blink" : "idle";
                if (c < 16_500) return "look";
                if (c < 30_000) return (c - 16_500) % 6_800 is >= 3_000 and < 3_900 ? "sip" : "coffee";
                if (c < 33_000) return "stretch";
                if (c < 46_000) return c % 5_200 is >= 5_000 ? "blink" : "tablet";
                if (c < 48_000) return "thumbs";
                return c % 4_900 is >= 4_680 ? "blink" : "idle";
            }
        }
    }

    /// <summary>
    /// Draws the technician over the room. <paramref name="target"/> = where the room plate is on the device
    /// (pixels, untransformed graphics).
    /// </summary>
    public static void Draw(Graphics g, Rectangle target, PcSnapshot? pc)
    {
        if (_art.Value is not { } art) return;
        var pose = ForcedPose ?? Pose(pc, AnimClock.Since(Started));
        if (!art.Sprites.ContainsKey(pose)) pose = "idle";
        PanelSound.Pose("pc", pose);
        if (_scaledFor != target.Size)
        {
            foreach (var b in Scaled.Values) b.Dispose();
            Scaled.Clear();
            _scaledFor = target.Size;
        }
        float kx = target.Width / (float)RoomW, ky = target.Height / (float)RoomH;
        // Grown around the screwdriver side of his feet, so he keeps reaching the CPU rack.
        static float Gx(float x) => PivotX + (x - PivotX) * Grow;
        static float Gy(float y) => PivotY + (y - PivotY) * Grow;
        var at = Rectangle.FromLTRB(target.X + (int)Math.Round(Gx(art.Box.Left) * kx), target.Y + (int)Math.Round(Gy(art.Box.Top) * ky),
            target.X + (int)Math.Round(Gx(art.Box.Right) * kx), target.Y + (int)Math.Round(Gy(art.Box.Bottom) * ky));
        if (at.Width < 1 || at.Height < 1) return;
        g.DrawImage(Sprite(art, pose, at.Size), at);
        var fading = Fade.Step(pose, out var previous);
        if (previous is not null) PoseFade.Draw(g, Sprite(art, previous, at.Size), at, fading);
    }

    private static Bitmap Sprite(Art art, string pose, Size size)
    {
        if (Scaled.TryGetValue(pose, out var ready)) return ready;
        var source = art.Sprites[pose];
        var image = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppPArgb);
        using var g = Graphics.FromImage(image);
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        using var wrap = new ImageAttributes();
        wrap.SetWrapMode(WrapMode.TileFlipXY);
        g.DrawImage(source, new Rectangle(0, 0, size.Width, size.Height), 0, 0, source.Width, source.Height, GraphicsUnit.Pixel, wrap);
        return Scaled[pose] = image;
    }

    /// <summary>Panel hidden for a while: give the scaled poses back (the source poses stay, they are small).</summary>
    public static void Release()
    {
        foreach (var b in Scaled.Values) b.Dispose();
        Scaled.Clear();
        _scaledFor = Size.Empty;
        // The source poses go too: the next Draw reads them again, from the cast that is showing then.
        if (_art.IsValueCreated && _art.Value is { } art) foreach (var b in art.Sprites.Values) b.Dispose();
        _art = new(Load);
    }
}
