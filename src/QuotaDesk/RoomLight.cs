using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace AIUsageMonitor;

/// <summary>
/// Each character's room exists in two lights painted from the same picture: by day (lamps off, only the window's
/// light) and at night (ceiling and desk lamps on). The real sky decides the mix: the lamps come on as the sun
/// starts to set, the room settles into lamplight after dusk and dims a little deeper into the night; at dawn the
/// same path runs backwards. A dark storm also switches the lamps on.
/// </summary>
/// <summary>The clock the decorative animations run on. Frame-by-frame recordings pin it; the app never does.</summary>
internal static class AnimClock
{
    /// <summary>Recordings only: the time, in ms, every animation sees.</summary>
    public static long? Fixed { get; set; }
    public static long Now => Fixed ?? Environment.TickCount64;
    /// <summary>Milliseconds an animation that began at <paramref name="started"/> has been running.</summary>
    public static long Since(long started) => Fixed ?? Environment.TickCount64 - started;
}

/// <summary>
/// Each character works in a home of his own, somewhere else in the world: a room may be some hours ahead of or behind
/// the panel's city, so at the same moment one window shows the moon, another the sun and another only the stars. The
/// room's lamps follow its own sky. The routine and the computer are the user's own, so they keep the local time.
/// Set every Hours to 0 to put all the rooms back under the same sky.
/// </summary>
internal static class RoomPeriod
{
    /// <summary>Hours = how far the room's clock is from the local one. Celestial = sun and moon show in its window.</summary>
    private static readonly Dictionary<string, (double Hours, bool Celestial)> Rooms = new(StringComparer.Ordinal)
    {
        ["codex"] = (0, false),         // narrow window: sky and stars only
        ["claude"] = (0, true),         // the local sky, sun and moon as before
        ["antigravity"] = (0, true),    // sun and moon in its window too
        ["creative"] = (0, true),       // sun and moon in the big window
    };

    public static bool Celestial(string id) => Rooms.TryGetValue(id, out var room) && room.Celestial;

    /// <summary>The sky over this room, given the local one.</summary>
    public static SkyState Sky(string id, SkyState local) =>
        Rooms.TryGetValue(id, out var room) && room.Hours != 0 ? local.Shifted(room.Hours) : local;
}

/// <summary>
/// Lamplight painted by code over a room's night plate, for the rooms whose art came out too dark (Claude's orange
/// office and the purple studio): the whole plate a little brighter, and soft pools of light under the ceiling
/// lamps, around the desk lamps and on the floor. It fades in with the lamps and is absent by day; the original
/// pictures are untouched. Coordinates are in the room's 498×381 picture.
/// </summary>
internal sealed record RoomGlow(float Gain, float DimShare, RoomGlow.Pool[] Pools)
{
    /// <summary>An ellipse of light, strongest (Alpha, 0-255) at the centre and gone at the edge.</summary>
    internal readonly record struct Pool(float X, float Y, float RadiusX, float RadiusY, int Alpha, Color Color);

    private const float W = 498f, H = 381f;
    private static readonly Color Warm = Color.FromArgb(255, 198, 132);
    private static readonly Color Lilac = Color.FromArgb(232, 204, 255);

    private static readonly Dictionary<string, RoomGlow> Rooms = new(StringComparer.Ordinal)
    {
        ["claude"] = new(1.18f, 0.35f,
        [
            new(259, 40, 250, 210, 46, Warm),                           // ceiling lamp over the window wall
            new(442, 50, 120, 150, 30, Warm),                           // small ceiling lamp, right
            new(257, 248, 80, 60, 60, Warm),                            // desk lamp, left
            new(452, 215, 85, 70, 60, Warm),                            // desk lamp, right
            new(249, 372, 260, 40, 40, Warm),                           // reflection on the floor
        ]),
        ["creative"] = new(1.24f, 0.35f,
        [
            new(205, 40, 240, 210, 54, Lilac),                          // ceiling lamp, left
            new(460, 45, 140, 180, 46, Lilac),                          // ceiling lamp, right
            new(300, 235, 110, 80, 40, Color.FromArgb(255, 222, 240)),  // the tablet's light on the desk
            new(249, 372, 260, 40, 36, Color.FromArgb(255, 190, 235)),  // reflection on the floor
        ]),
    };

    public static RoomGlow? For(string id) => Rooms.GetValueOrDefault(id);

    /// <summary>
    /// Paints the pools of light. <paramref name="room"/> is where the room's picture lies, in the units of
    /// <paramref name="g"/>; <paramref name="glass"/> are its window panes (498×381 units), left alone; <paramref name="only"/>
    /// restricts the painting to one part of the room (a patch redrawn over the plate).
    /// </summary>
    public void Paint(Graphics g, RectangleF room, IReadOnlyList<RectangleF>? glass, float lamps, RectangleF? only = null)
    {
        if (lamps <= 0.004f || room.Width <= 0 || room.Height <= 0) return;
        var saved = g.Save();
        try
        {
            g.SetClip(room, CombineMode.Intersect);
            if (only is { } part) g.SetClip(part, CombineMode.Intersect);
            g.TranslateTransform(room.X, room.Y);
            g.ScaleTransform(room.Width / W, room.Height / H);
            foreach (var pane in glass ?? []) g.SetClip(pane, CombineMode.Exclude);
            g.SmoothingMode = SmoothingMode.None;
            g.CompositingMode = CompositingMode.SourceOver;
            foreach (var pool in Pools)
            {
                var alpha = (int)Math.Round(pool.Alpha * Math.Clamp(lamps, 0f, 1f));
                if (alpha <= 0) continue;
                using var path = new GraphicsPath();
                path.AddEllipse(pool.X - pool.RadiusX, pool.Y - pool.RadiusY, pool.RadiusX * 2, pool.RadiusY * 2);
                using var brush = new PathGradientBrush(path)
                {
                    CenterPoint = new PointF(pool.X, pool.Y),
                    CenterColor = Color.FromArgb(alpha, pool.Color),
                    SurroundColors = [Color.FromArgb(0, pool.Color)],
                };
                brush.SetSigmaBellShape(1f);
                g.FillPath(brush, path);
            }
        }
        finally { g.Restore(saved); }
    }
}

internal static class RoomLight
{
    /// <summary>0 = lamps off (daylight plate), 1 = lamps on (night plate).</summary>
    public static float Lamps(SkyState sky)
    {
        var on = Smooth(0.12f, 0.40f, sky.Night);   // golden hour ≈ 0.15, a little after sunset ≈ 0.4
        return sky.Weather == Weather.Storm ? Math.Max(on, 0.85f) : on;
    }

    /// <summary>How much the lit room dims late at night (0..0.32): the walls darken, the lamps keep it readable.</summary>
    public static float Dim(SkyState sky) => 0.32f * Smooth(0.6f, 1f, sky.Night);

    private static float Smooth(float from, float to, float value)
    {
        var t = Math.Clamp((value - from) / (to - from), 0f, 1f);
        return t * t * (3 - 2 * t);
    }

    /// <summary>
    /// Draws the room for this sky: the day plate, then the night plate faded in by <see cref="Lamps"/> and darkened by
    /// <see cref="Dim"/>. Transparent glass stays transparent in both, so the sky drawn behind keeps showing.
    /// </summary>
    /// <param name="glow">The room's own lamplight (see <see cref="RoomGlow"/>): its night plate is drawn brighter and
    /// dims less late at night. The pools of light themselves are painted by <see cref="RoomGlow.Paint"/>.</param>
    public static void Draw(Graphics g, Bitmap? day, Bitmap night, Rectangle dest, SkyState? sky, RoomGlow? glow = null)
    {
        if (day is null || sky is null)
        {
            g.DrawImage(night, dest);
            return;
        }
        var lamps = Lamps(sky);
        var dim = Dim(sky);
        if (lamps <= 0.004f) { g.DrawImage(day, dest); return; }
        if (lamps < 0.996f) g.DrawImage(day, dest);
        var k = (1 - dim * (glow?.DimShare ?? 1f)) * (glow?.Gain ?? 1f);
        using var attributes = new ImageAttributes();
        attributes.SetColorMatrix(new ColorMatrix(
        [
            [k, 0, 0, 0, 0],
            [0, k, 0, 0, 0],
            [0, 0, k, 0, 0],
            [0, 0, 0, lamps, 0],
            [0, 0, 0, 0, 1],
        ]));
        g.DrawImage(night, dest, 0, 0, night.Width, night.Height, GraphicsUnit.Pixel, attributes);
    }

    /// <summary>Key that changes only when the drawn mix would visibly change (about 1/60 steps).</summary>
    public static string Key(SkyState? sky) => sky is null ? "-" : $"{(int)(Lamps(sky) * 60)}|{(int)(Dim(sky) * 60)}";

    /// <summary>
    /// A room plate already mixed for the current light, rebuilt only when <see cref="Key"/> changes, so a room
    /// drawn every frame costs one plain DrawImage.
    /// </summary>
    internal sealed class Cache : IDisposable
    {
        private Bitmap? _mixed;
        private string _key = "";

        /// <param name="glow">Optional lamplight of this room, baked into the mixed plate.</param>
        /// <param name="glass">The window panes, in the room's 498×381 picture: the glow stays off them (the sky shows through).</param>
        public Bitmap Get(Bitmap? day, Bitmap night, SkyState? sky, RoomGlow? glow = null, IReadOnlyList<RectangleF>? glass = null)
        {
            if (day is null || sky is null) return night;
            var key = Key(sky) + "|" + night.Width + "x" + night.Height;
            if (_mixed is not null && key == _key) return _mixed;
            if (_mixed is null || _mixed.Size != night.Size)
            {
                _mixed?.Dispose();
                _mixed = new Bitmap(night.Width, night.Height, PixelFormat.Format32bppPArgb);
            }
            using (var g = Graphics.FromImage(_mixed))
            {
                g.Clear(Color.Transparent);
                g.CompositingMode = CompositingMode.SourceOver;
                Draw(g, day, night, new Rectangle(0, 0, night.Width, night.Height), sky, glow);
                glow?.Paint(g, new RectangleF(0, 0, night.Width, night.Height), glass, Lamps(sky));
            }
            _key = key;
            return _mixed;
        }

        public void Dispose()
        {
            _mixed?.Dispose();
            _mixed = null;
            _key = "";
        }
    }
}
