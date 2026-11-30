using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Reflection;

namespace AIUsageMonitor;

/// <summary>
/// The organizer's corner of the office, between the creative studio and the server room: a room plate and one
/// character at his desk, on the same 498×381 canvas as the studio. His pose follows the routine itself: he rings an
/// alarm clock when a reminder fires, celebrates a check mark, takes notes while you type a task, and otherwise
/// works through the list (pen, a thought, keyboard) or takes his breaks (coffee, a nap, a stretch).
/// </summary>
internal static class OrgVoxelOffice
{
    public const int SourceWidth = 498, SourceHeight = 381;
    internal static readonly string[] Poses =
        ["write", "write-b", "type", "type-b", "blink", "look", "think", "rest", "sip", "sleep", "stretch", "cheer", "cheer-b", "alarm"];

    public const int AlarmMs = 12_000, CheerMs = 3_200, TypingMs = 2_500;

    /// <summary>
    /// Window is the transparent glass of the room (source pixels), where the live sky is drawn. The sprites are
    /// cropped to Figure, the box that holds the character in every pose: two thirds of the canvas are empty.
    /// </summary>
    private sealed record Art(Bitmap Room, IReadOnlyDictionary<string, Bitmap> Sprites, Rectangle Figure, RectangleF Window = default, Bitmap? Day = null);

    /// <summary>The art at the size it is painted. Poses are scaled the first time each one is shown.</summary>
    private sealed class ScaledArt(Size size, Bitmap room, Bitmap? day, Rectangle figure) : IDisposable
    {
        public readonly Size Size = size;
        public readonly Bitmap Room = room;
        public readonly Bitmap? Day = day;
        public readonly Rectangle Figure = figure;   // where the cropped sprites go, in device px from the room's corner
        public readonly Dictionary<string, Bitmap> Sprites = new(StringComparer.Ordinal);

        public void Dispose()
        {
            Room.Dispose();
            Day?.Dispose();
            foreach (var sprite in Sprites.Values) sprite.Dispose();
        }
    }

    private static readonly RoomLight.Cache Light = new();
    private static Lazy<Art?> Assets = new(Load);
    private static ScaledArt? _scaled;
    private static readonly PoseFade _fade = new();
    private static readonly long Started = Environment.TickCount64;
    private static long _typingTick, _reminderTick;

    /// <summary>Previews only: pins a pose.</summary>
    internal static string? ForcedPose { get; set; }

    public static bool HasArt => Assets.Value is not null;

    /// <summary>A key went into the routine window: he takes the note with you.</summary>
    public static void NoteTyping() => _typingTick = AnimClock.Now;

    /// <summary>A reminder just rang: he holds up the alarm clock.</summary>
    public static void NoteReminder() => _reminderTick = AnimClock.Now;

    /// <summary>True while an event pose is on: the scene is worth a faster frame rate.</summary>
    public static bool Lively => Since(_reminderTick) is >= 0 and < AlarmMs || Since(_typingTick) is >= 0 and < TypingMs;

    private static long Since(long tick) => tick == 0 ? -1 : AnimClock.Now - tick;

    /// <summary>Frees the decoded art while the panel is hidden; the next Render loads it again.</summary>
    public static void Release()
    {
        Light.Dispose();
        _scaled?.Dispose(); _scaled = null;
        if (Assets.IsValueCreated && Assets.Value is { } art)
        {
            art.Room.Dispose();
            art.Day?.Dispose();
            foreach (var sprite in art.Sprites.Values) sprite.Dispose();
        }
        Assets = new Lazy<Art?>(Load);
    }

    /// <summary>
    /// What he is doing. Events first: the alarm clock for a reminder, arms up right after a check, pen on paper
    /// while a task is being typed. Then the day's list: open tasks are worked on (pen, a thought, keyboard with a
    /// blink and a glance); with nothing open he takes his breaks, and a finished list is cheered now and then.
    /// </summary>
    internal static string SelectPose(int done, int total, long elapsedMs, long sinceCheckMs, long sinceReminderMs = -1, long sinceTypingMs = -1)
    {
        var time = Math.Max(0L, elapsedMs);
        if (sinceReminderMs is >= 0 and < AlarmMs) return "alarm";
        if (sinceCheckMs is >= 0 and < CheerMs) return sinceCheckMs / 400 % 2 == 0 ? "cheer" : "cheer-b";
        if (sinceTypingMs is >= 0 and < TypingMs) return time / 300 % 2 == 0 ? "write" : "write-b";
        if (total > 0 && done < total)
        {
            var phase = time % 30_000;
            if (phase < 11_000) return phase / 600 % 3 == 2 ? "write-b" : "write";                 // two strokes, then the pen comes up
            if (phase < 13_600) return "think";
            if (phase is >= 21_000 and < 22_200) return "look";                                     // a glance at you
            if (time % 6_400 is >= 6_200) return "blink";
            return time / 400 % 2 == 0 ? "type" : "type-b";
        }
        // Nothing open: coffee, a look at the list, a nap and the stretch that follows it.
        var cycle = time % 168_000;
        if (total > 0 && cycle % 24_000 is >= 20_800) return cycle / 400 % 2 == 0 ? "cheer" : "cheer-b";   // everything done
        if (cycle < 60_000) return cycle % 8_000 is >= 5_600 and < 6_800 ? "sip" : "rest";
        if (cycle < 66_000) return "think";
        if (cycle < 96_000) return cycle % 8_000 is >= 5_600 and < 6_800 ? "sip" : "rest";
        if (cycle < 144_000) return "sleep";
        if (cycle < 146_400) return "stretch";
        return cycle % 8_000 is >= 5_600 and < 6_800 ? "sip" : "rest";
    }

    public static bool Render(Graphics g, RectangleF dest, int done, int total, long sinceCheckMs, SkyState? sky = null, int frame = 0)
    {
        if (dest.Width <= 0 || dest.Height <= 0 || Assets.Value is not { } art) return false;
        float scaleX, scaleY;
        PointF origin;
        using (var matrix = g.Transform)
        {
            scaleX = Math.Abs(matrix.Elements[0]);
            scaleY = Math.Abs(matrix.Elements[3]);
            var points = new[] { new PointF(dest.X, dest.Y) };
            matrix.TransformPoints(points);
            origin = points[0];
        }
        if (scaleX <= 0 || scaleY <= 0) return false;
        var size = new Size(Math.Max(1, (int)Math.Round(dest.Width * scaleX)), Math.Max(1, (int)Math.Round(dest.Height * scaleY)));
        if (_scaled is null || _scaled.Size != size)
        {
            Light.Dispose();
            _scaled?.Dispose();
            float kx = size.Width / (float)SourceWidth, ky = size.Height / (float)SourceHeight;
            var figure = Rectangle.FromLTRB((int)Math.Round(art.Figure.Left * kx), (int)Math.Round(art.Figure.Top * ky),
                (int)Math.Round(art.Figure.Right * kx), (int)Math.Round(art.Figure.Bottom * ky));
            _scaled = new ScaledArt(size, Scale(art.Room, size), art.Day is null ? null : Scale(art.Day, size), figure);
        }
        var elapsed = AnimClock.Since(Started);
        var pose = ForcedPose ?? SelectPose(done, total, elapsed, sinceCheckMs, Since(_reminderTick), Since(_typingTick));
        if (!art.Sprites.ContainsKey(pose)) pose = "write";
        PanelSound.Pose("org", pose);
        if (!_scaled.Sprites.TryGetValue(pose, out var sprite))
            _scaled.Sprites[pose] = sprite = Scale(art.Sprites[pose], _scaled.Figure.Size);
        var saved = g.Save();
        try
        {
            g.SetClip(dest, CombineMode.Intersect);
            // The room is the studio's own picture continued, window included: the same sky as every other window.
            if (sky is { } s && !art.Window.IsEmpty)
            {
                var skySaved = g.Save();
                g.TranslateTransform(dest.X, dest.Y);
                g.ScaleTransform(dest.Width / SourceWidth, dest.Height / SourceHeight);
                VoxelOffice.DrawSky(g, art.Window, s, frame / 8 * 8, celestial: false, seed: 3);
                g.Restore(skySaved);
            }
            g.ResetTransform();
            var (x, y) = ((int)Math.Round(origin.X), (int)Math.Round(origin.Y));
            // Explicit pixel sizes: DrawImageUnscaled would rescale by the image's DPI tag.
            g.DrawImage(Light.Get(_scaled.Day, _scaled.Room, sky), new Rectangle(x, y, size.Width, size.Height));   // lamps follow the sky
            RoomCats.Draw(g, "org", sky, x, y, size.Width / (float)SourceWidth, size.Height / (float)SourceHeight);
            var at = new Rectangle(x + _scaled.Figure.X, y + _scaled.Figure.Y, _scaled.Figure.Width, _scaled.Figure.Height);
            g.DrawImage(sprite, at);
            var fading = _fade.Step(pose, out var previous);
            if (previous is not null && _scaled.Sprites.TryGetValue(previous, out var before)) PoseFade.Draw(g, before, at, fading);

            // Small live effects, in source pixels.
            g.TranslateTransform(x, y);
            g.ScaleTransform(size.Width / (float)SourceWidth, size.Height / (float)SourceHeight);
            g.SmoothingMode = SmoothingMode.None;
            var tick = (int)(elapsed / 125);
            if (pose == "sleep") VoxelOffice.DrawSleep(g, 232, 150, tick);
            else if (pose == "alarm") DrawRinging(g, 253, 186, tick);
            else if (pose == "think") DrawIdea(g, 246, 132, tick);
        }
        finally { g.Restore(saved); }
        return true;
    }

    /// <summary>The alarm clock rings: short strokes flick beside it and a "!" hops above.</summary>
    private static void DrawRinging(Graphics g, float cx, float cy, int tick)
    {
        var beat = tick % 2 == 0;
        using var ring = new SolidBrush(Color.FromArgb(255, 226, 96));
        using var edge = new SolidBrush(Color.FromArgb(34, 22, 10));
        void Stroke(float x, float y, float w, float h)
        {
            g.FillRectangle(edge, x - 1, y - 1, w + 2, h + 2);
            g.FillRectangle(ring, x, y, w, h);
        }
        var reach = beat ? 27 : 31;
        Stroke(cx - 20 - (beat ? 0 : 3), cy - 34, 6, 4);   // over the left bell; his face is on that side
        Stroke(cx + reach, cy - 16, 7, 4);
        Stroke(cx + reach + 3, cy - 3, 8, 4);
        Stroke(cx + reach, cy + 10, 7, 4);
        var hop = tick % 4 < 2 ? 0 : 4;
        Stroke(cx - 3, cy - 58 - hop, 6, 14);
        Stroke(cx - 3, cy - 40 - hop, 6, 6);
    }

    /// <summary>Thinking: three dots that fill one after the other beside his head.</summary>
    private static void DrawIdea(Graphics g, float x, float y, int tick)
    {
        using var edge = new SolidBrush(Color.FromArgb(34, 22, 10));
        using var on = new SolidBrush(Color.FromArgb(255, 226, 96));
        using var off = new SolidBrush(Color.FromArgb(150, 120, 60));
        var lit = tick / 3 % 4;
        for (var i = 0; i < 3; i++)
        {
            g.FillRectangle(edge, x + i * 12 - 1, y - i * 5 - 1, 8, 8);
            g.FillRectangle(i < lit ? on : off, x + i * 12, y - i * 5, 6, 6);
        }
    }

    private static Art? Load()
    {
        var assembly = Assembly.GetExecutingAssembly();
        var names = assembly.GetManifestResourceNames();
        Bitmap? Read(string file)
        {
            var resource = Cast.Find(names, file);
            if (resource is null) return null;
            using var stream = Cast.Open(assembly, resource);
            using var source = new Bitmap(stream);
            var image = new Bitmap(source.Width, source.Height, PixelFormat.Format32bppPArgb);
            using var graphics = Graphics.FromImage(image);
            graphics.CompositingMode = CompositingMode.SourceCopy;
            graphics.DrawImage(source, new Rectangle(0, 0, source.Width, source.Height));
            return image;
        }
        var room = Read("voxel-org-room.png");
        var full = new Dictionary<string, Bitmap>(StringComparer.Ordinal);
        foreach (var pose in Poses)
            if (Read($"voxel-org-{pose}.png") is { } sprite) full.Add(pose, sprite);
        var day = Read("voxel-org-room-day.png");
        if (day is not null && room is not null && day.Size != room.Size) { day.Dispose(); day = null; }
        var canvas = new Size(SourceWidth, SourceHeight);
        if (room is null || !full.ContainsKey("write") || full.Values.Any(b => b.Size != canvas))
        {
            room?.Dispose();
            day?.Dispose();
            foreach (var sprite in full.Values) sprite.Dispose();
            return null;
        }
        var figure = full.Values.Select(SpriteCrop.Bounds).Aggregate(Rectangle.Union);
        var sprites = full.ToDictionary(kv => kv.Key, kv => SpriteCrop.Cut(kv.Value, figure), StringComparer.Ordinal);
        foreach (var sprite in full.Values) sprite.Dispose();
        return new Art(room, sprites, figure, GlassBounds(room), day);
    }

    /// <summary>Bounding box of the transparent pixels of the room; empty when it has no window.</summary>
    private static RectangleF GlassBounds(Bitmap room)
    {
        var box = SpriteCrop.Bounds(room, transparent: true);
        return box.Width * box.Height < 400 ? RectangleF.Empty : box;
    }

    private static Bitmap Scale(Bitmap source, Size size)
    {
        var target = new Bitmap(Math.Max(1, size.Width), Math.Max(1, size.Height), PixelFormat.Format32bppPArgb);
        using var graphics = Graphics.FromImage(target);
        graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
        graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
        using var wrap = new ImageAttributes();
        wrap.SetWrapMode(WrapMode.TileFlipXY);
        graphics.DrawImage(source, new Rectangle(0, 0, target.Width, target.Height), 0, 0, source.Width, source.Height, GraphicsUnit.Pixel, wrap);
        return target;
    }
}

/// <summary>Finds and cuts the part of a sprite canvas that is actually drawn (one pass over the pixel buffer).</summary>
internal static class SpriteCrop
{
    /// <summary>Box of the opaque pixels (or, with <paramref name="transparent"/>, of the see-through ones).</summary>
    public static Rectangle Bounds(Bitmap bitmap) => Bounds(bitmap, false);

    public static Rectangle Bounds(Bitmap bitmap, bool transparent)
    {
        int minX = int.MaxValue, minY = int.MaxValue, maxX = -1, maxY = -1;
        var data = bitmap.LockBits(new Rectangle(0, 0, bitmap.Width, bitmap.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
        try
        {
            var row = new byte[data.Width * 4];
            for (var y = 0; y < data.Height; y++)
            {
                System.Runtime.InteropServices.Marshal.Copy(data.Scan0 + y * data.Stride, row, 0, row.Length);
                for (var x = 0; x < data.Width; x++)
                {
                    var alpha = row[x * 4 + 3];
                    if (transparent ? alpha >= 128 : alpha < 16) continue;
                    if (x < minX) minX = x;
                    if (x > maxX) maxX = x;
                    if (y < minY) minY = y;
                    maxY = y;
                }
            }
        }
        finally { bitmap.UnlockBits(data); }
        return maxX < 0 ? Rectangle.Empty : Rectangle.FromLTRB(minX, minY, maxX + 1, maxY + 1);
    }

    public static Bitmap Cut(Bitmap source, Rectangle box)
    {
        var target = new Bitmap(box.Width, box.Height, PixelFormat.Format32bppPArgb);
        using var graphics = Graphics.FromImage(target);
        graphics.CompositingMode = CompositingMode.SourceCopy;
        graphics.DrawImage(source, new Rectangle(0, 0, box.Width, box.Height), box, GraphicsUnit.Pixel);
        return target;
    }
}
