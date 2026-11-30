using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Reflection;

namespace AIUsageMonitor;

/// <summary>
/// The creative station uses personal voxel art on one fixed canvas. Desk, tablet and chair keep the same
/// registration in every pose. The drawing and breaks are decorative; credit integrations do not report tasks.
/// </summary>
internal static class CreativeVoxelOffice
{
    public const int SourceWidth = 498, SourceHeight = 381;
    public const float LogicalWidth = 285f, LogicalHeight = 218f;

    // Her canvas was drawn ~10% larger than the office characters and with the floor 6 px lower, so she looked
    // bigger and closer. The sprite (character, chair, desk and tablet together) is shrunk around the chair base
    // and set on the office floor line (source px; the other stations' anchors sit at 366-368).
    // 0.95 puts her at the same size as the others (head, shoulders and chair measured side by side).
    private const float CharacterScale = 0.95f, AnchorX = 268f, AnchorY = 373f, FloorY = 367f;

    internal static readonly string[] Poses =
    ["draw-a", "draw-b", "blink", "look", "rest", "sip", "stretch", "nosig-a", "nosig-b", "sleep", "empty", "coffee"];

    /// <summary>Window is the transparent glass of the background (source pixels), where the live sky is drawn.</summary>
    /// Sprites are cropped to Figure, the box that holds the character in every pose (most of the canvas is empty).
    /// Glass = each pane on its own (the picture has more than one window); MainWindow = the large window, where the sun and the moon go.
    private sealed record Art(Bitmap Background, IReadOnlyDictionary<string, Bitmap> Sprites, RectangleF Window, Bitmap? Day = null, Rectangle Figure = default,
        IReadOnlyList<RectangleF>? Glass = null, RectangleF MainWindow = default);
    private sealed record ScaledArt(int Width, int Height, Bitmap Background, Dictionary<string, Bitmap> Sprites, Bitmap? Day, Rectangle Figure) : IDisposable
    {
        public readonly RoomLight.Cache Light = new();

        public void Dispose()
        {
            Light.Dispose();
            Day?.Dispose();
            Background.Dispose();
            foreach (var sprite in Sprites.Values) sprite.Dispose();
        }
    }

    // Reloadable: Release() drops both the source art and the scaled copy while the panel is hidden.
    private static Lazy<Art?> Assets = new(LoadArt);
    private static readonly long AnimationStarted = Environment.TickCount64;
    private static ScaledArt? _scaled;

    /// <summary>Frees the decoded studio art (source + scaled). The next Render loads it again from the resources.</summary>
    public static void Release()
    {
        _scaled?.Dispose(); _scaled = null;
        if (Assets.IsValueCreated && Assets.Value is { } art)
        {
            art.Background.Dispose();
            art.Day?.Dispose();
            foreach (var sprite in art.Sprites.Values) sprite.Dispose();
        }
        Assets = new Lazy<Art?>(LoadArt);
    }

    /// <summary>Offscreen previews only: pins an art pose without modifying quota or activity data.</summary>
    internal static string? ForcedPose { get; set; }
    private static readonly PoseFade Fade = new();

    /// <summary>
    /// Draws the matching studio and character, returning false if the essential art is absent. Callers may
    /// then use the existing procedural alcove. A missing optional pose falls back to the base drawing pose.
    /// </summary>
    public static bool Render(Graphics g, RectangleF dest, AgentStatus agent, int frame, SkyState? sky = null)
    {
        if (dest.Width <= 0 || dest.Height <= 0 || Assets.Value is not { } art) return false;

        float scaleX, scaleY;
        PointF origin;
        using (var matrix = g.Transform)
        {
            // The monitor paints its scene with translation and uniform scaling, like VoxelOffice.Render.
            scaleX = Math.Abs(matrix.Elements[0]);
            scaleY = Math.Abs(matrix.Elements[3]);
            var points = new[] { new PointF(dest.X, dest.Y) };
            matrix.TransformPoints(points);
            origin = points[0];
        }
        if (scaleX <= 0 || scaleY <= 0) return false;
        // Her studio is in its own part of the world: its sky and its lamps run on its own hour (RoomPeriod).
        if (sky is not null) sky = RoomPeriod.Sky("creative", sky);
        var glow = RoomGlow.For("creative");
        var width = Math.Max(1, (int)Math.Round(dest.Width * scaleX));
        var height = Math.Max(1, (int)Math.Round(dest.Height * scaleY));
        var images = EnsureScaled(art, width, height);
        var pose = ForcedPose ?? SelectPose(agent.State, AnimClock.Since(AnimationStarted),
            agent.Quota.UpdatedAt.HasValue);
        if (!art.Sprites.ContainsKey(pose)) pose = "draw-a";
        PanelSound.Pose("creative", pose);
        // Each pose is scaled the first time it is shown: the ones that never come up cost nothing.
        if (!images.Sprites.TryGetValue(pose, out var sprite))
            images.Sprites[pose] = sprite = Scale(art.Sprites[pose], images.Figure.Width, images.Figure.Height);

        var saved = g.Save();
        try
        {
            g.SetClip(dest, CombineMode.Intersect);
            // The sky of her room's hour, behind her window's glass.
            if (sky is { } s && !art.Window.IsEmpty)
            {
                var skySaved = g.Save();
                g.TranslateTransform(dest.X, dest.Y);
                g.ScaleTransform(dest.Width / SourceWidth, dest.Height / SourceHeight);
                VoxelOffice.DrawSky(g, art.Window, s, frame / 8 * 8, RoomPeriod.Celestial("creative") && !art.MainWindow.IsEmpty, seed: 2, art.MainWindow);
                g.Restore(skySaved);
            }
            g.ResetTransform();
            var x = (int)Math.Round(origin.X);
            var y = (int)Math.Round(origin.Y);
            // Explicit pixel sizes: DrawImageUnscaled would rescale by the image's DPI tag (see LoadArt).
            var room = images.Light.Get(images.Day, images.Background, sky, glow, art.Glass);   // lamps follow her sky, with the studio's lamplight
            g.DrawImage(room, new Rectangle(x, y, room.Width, room.Height));
            RoomCats.Draw(g, "creative", sky, x, y, width / (float)SourceWidth, height / (float)SourceHeight, glow, art.Glass);
            var at = new Rectangle(x + images.Figure.X, y + images.Figure.Y, images.Figure.Width, images.Figure.Height);
            g.DrawImage(sprite, at);
            var fading = Fade.Step(pose, out var previous);
            if (previous is not null && images.Sprites.TryGetValue(previous, out var before)) PoseFade.Draw(g, before, at, fading);
        }
        finally { g.Restore(saved); }

        // The lamp refers only to reading freshness, never to a generation running on either service.
        var lamp = !agent.Quota.UpdatedAt.HasValue ? Theme.TextFaint
            : agent.Quota.Stale || agent.Quota.Error is not null ? Theme.Amber
            : agent.State == ActivityState.Unknown ? Theme.TextFaint : Theme.Green;
        using var outline = new SolidBrush(Color.FromArgb(15, 17, 25));
        using var status = new SolidBrush(lamp);
        var lampSize = Math.Max(3f, dest.Width / LogicalWidth * 4f);
        var lampX = dest.Right - dest.Width / LogicalWidth * 14f;
        var lampY = dest.Top + dest.Height / LogicalHeight * 14f;
        g.FillRectangle(outline, lampX - 1, lampY - 1, lampSize + 2, lampSize + 2);
        g.FillRectangle(status, lampX, lampY, lampSize, lampSize);
        return true;
    }

    /// <summary>
    /// Uses elapsed time so another character changing the window's animation timer cannot speed up a break.
    /// Idle monitoring decoratively alternates drawing with a coffee break and a nap, like the other stations.
    /// </summary>
    internal static string SelectPose(ActivityState state, long elapsedMilliseconds, bool hasReading)
    {
        var time = Math.Max(0L, elapsedMilliseconds);
        if (!hasReading || state == ActivityState.Unknown)
        {
            // No reading (a service without balance, e.g. Magnific): she looks for signal now and then and spends the
            // rest of the time at ease — never drawing, since nothing says a generation is running. Before, the two
            // no-signal poses alternated forever and the station looked stuck.
            var cycle = time % 34_000;
            if (cycle < 8_800) return cycle / 2_200 % 2 == 0 ? "nosig-a" : "nosig-b";
            if (cycle < 15_000) return (cycle - 8_800) % 6_200 is >= 2_600 and < 3_500 ? "sip" : "coffee";
            if (cycle < 17_000) return "look";
            if (cycle < 26_000) return cycle is >= 21_000 and < 21_250 ? "blink" : "rest";
            if (cycle < 27_800) return "stretch";
            return cycle is >= 30_500 and < 31_300 ? "sip" : "coffee";
        }
        if (state == ActivityState.Waiting) return "rest";
        if (state == ActivityState.Working) return DrawingPose(time);

        // Drawing sessions and breaks each last 35-85 s; waking is followed by a brief stretch.
        var phase = time % 209_200;
        if (phase < 52_000) return DrawingPose(time);
        if (phase < 89_000) return (phase - 52_000) % 9_000 < 900 ? "sip" : "coffee";
        if (phase < 162_000) return DrawingPose(time);
        if (phase < 207_000) return "sleep";
        return "stretch";
    }

    private static string DrawingPose(long time)
    {
        if (time % 20_000 is >= 18_800 and < 20_000) return "look";
        if (time % 7_400 is >= 7_200 and < 7_400) return "blink";
        return time / 420 % 2 == 0 ? "draw-a" : "draw-b";
    }

    private static Art? LoadArt()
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
            // The pose PNGs are tagged 96 DPI; an unscaled copy would be enlarged on displays scaled above 100%.
            graphics.DrawImage(source, new Rectangle(0, 0, source.Width, source.Height));
            return image;
        }

        var background = Read("voxel-creative-studio.png");
        var sprites = new Dictionary<string, Bitmap>(StringComparer.Ordinal);
        foreach (var pose in Poses)
            if (Read($"voxel-creative-{pose}.png") is { } sprite) sprites.Add(pose, sprite);
        if (background is null || !sprites.TryGetValue("draw-a", out var first) ||
            sprites.Values.Any(b => b.Size != first.Size))
        {
            background?.Dispose();
            foreach (var sprite in sprites.Values) sprite.Dispose();
            return null;
        }
        var day = Read("voxel-creative-studio-day.png");
        if (day is not null && day.Size != background.Size) { day.Dispose(); day = null; }
        var figure = sprites.Values.Select(SpriteCrop.Bounds).Aggregate(Rectangle.Union);
        var cut = sprites.ToDictionary(kv => kv.Key, kv => SpriteCrop.Cut(kv.Value, figure), StringComparer.Ordinal);
        foreach (var sprite in sprites.Values) sprite.Dispose();
        var glass = GlassPanes(background);
        return new Art(background, cut, GlassBounds(background), day, figure, glass, MainWindow(glass));
    }

    /// <summary>The transparent pixels of the background, one box per run of columns that has any: each window pane.</summary>
    private static List<RectangleF> GlassPanes(Bitmap background)
    {
        var (w, h) = (background.Width, background.Height);
        var top = Enumerable.Repeat(int.MaxValue, w).ToArray();
        var bottom = Enumerable.Repeat(-1, w).ToArray();
        var data = background.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
        try
        {
            var row = new byte[w * 4];
            for (var y = 0; y < h; y++)
            {
                System.Runtime.InteropServices.Marshal.Copy(data.Scan0 + y * data.Stride, row, 0, row.Length);
                for (var x = 0; x < w; x++)
                    if (row[x * 4 + 3] < 128) { top[x] = Math.Min(top[x], y); bottom[x] = y; }
            }
        }
        finally { background.UnlockBits(data); }
        var panes = new List<RectangleF>();
        for (var x = 0; x < w; x++)
        {
            if (bottom[x] < 0) continue;
            var start = x;
            var (y0, y1) = (top[x], bottom[x]);
            while (x + 1 < w && bottom[x + 1] >= 0) { x++; y0 = Math.Min(y0, top[x]); y1 = Math.Max(y1, bottom[x]); }
            panes.Add(RectangleF.FromLTRB(start, y0, x + 1, y1 + 1));
        }
        return panes;
    }

    /// <summary>Panes a window frame apart (under 24 px) are one window; the largest window is the main one.</summary>
    private static RectangleF MainWindow(IReadOnlyList<RectangleF> panes)
    {
        var best = RectangleF.Empty;
        var current = RectangleF.Empty;
        foreach (var pane in panes)
        {
            current = current.IsEmpty || pane.Left - current.Right >= 24 ? pane : RectangleF.Union(current, pane);
            if (current.Width * current.Height > best.Width * best.Height) best = current;
        }
        return best.Width * best.Height < 400 ? RectangleF.Empty : best;
    }

    /// <summary>Bounding box of the transparent pixels of the background; empty when it has no window.</summary>
    private static RectangleF GlassBounds(Bitmap background)
    {
        var box = SpriteCrop.Bounds(background, transparent: true);
        return box.Width * box.Height < 400 ? RectangleF.Empty : box;
    }

    private static ScaledArt EnsureScaled(Art art, int width, int height)
    {
        if (_scaled is { } cached && cached.Width == width && cached.Height == height) return cached;
        _scaled?.Dispose();
        // The character's box on the device: the canvas shrunk around the chair base, then the crop inside it.
        float sx = width / (float)SourceWidth, sy = height / (float)SourceHeight;
        float X(float source) => (AnchorX - CharacterScale * AnchorX + source * CharacterScale) * sx;
        float Y(float source) => (FloorY - CharacterScale * AnchorY + source * CharacterScale) * sy;
        var figure = Rectangle.FromLTRB((int)Math.Round(X(art.Figure.Left)), (int)Math.Round(Y(art.Figure.Top)),
            Math.Max((int)Math.Round(X(art.Figure.Right)), (int)Math.Round(X(art.Figure.Left)) + 1),
            Math.Max((int)Math.Round(Y(art.Figure.Bottom)), (int)Math.Round(Y(art.Figure.Top)) + 1));
        _scaled = new ScaledArt(width, height, Scale(art.Background, width, height), new Dictionary<string, Bitmap>(StringComparer.Ordinal),
            art.Day is null ? null : Scale(art.Day, width, height), figure);
        return _scaled;
    }

    private static Bitmap Scale(Bitmap source, int width, int height)
    {
        var target = new Bitmap(width, height, PixelFormat.Format32bppPArgb);
        using var graphics = Graphics.FromImage(target);
        graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
        graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
        using var wrap = new ImageAttributes();
        wrap.SetWrapMode(WrapMode.TileFlipXY);
        graphics.DrawImage(source, new Rectangle(0, 0, width, height), 0, 0, source.Width, source.Height, GraphicsUnit.Pixel, wrap);
        return target;
    }

    /// <summary>Optional shutdown hook; the unscaled embedded source images live for the app's lifetime.</summary>
    public static void ClearCache()
    {
        _scaled?.Dispose();
        _scaled = null;
    }

    internal static IReadOnlyList<string> ArtProblems()
    {
        var problems = new List<string>();
        var names = Assembly.GetExecutingAssembly().GetManifestResourceNames();
        foreach (var file in Poses.Select(p => $"voxel-creative-{p}.png").Prepend("voxel-creative-studio.png"))
            if (Cast.Find(names, file) is null) problems.Add("missing " + file);
        if (Assets.Value is { } art)
        {
            var expected = new Size(SourceWidth, SourceHeight);
            if (art.Background.Size != expected) problems.Add($"studio canvas {art.Background.Size}, expected {expected}");
            if (art.Figure.IsEmpty || !new Rectangle(Point.Empty, expected).Contains(art.Figure)) problems.Add($"character box {art.Figure}");
        }
        else if (problems.Count == 0) problems.Add("art canvases are inconsistent");
        return problems;
    }
}

/// <summary>Offline checks for status honesty, stable timing, and optional embedded-art completeness.</summary>
internal static class CreativeVoxelChecks
{
    public static string Run(bool requireArt = false)
    {
        var report = new List<string>();
        void Check(string label, bool condition) => report.Add($"{(condition ? "PASS" : "FAIL")} {label}");
        string Pose(long ms, ActivityState state = ActivityState.Idle, bool reading = true) =>
            CreativeVoxelOffice.SelectPose(state, ms, reading);

        Check("unknown connection uses no-signal pose", Pose(0, ActivityState.Unknown) == "nosig-a");
        Check("no reading cannot imply drawing", Pose(500, ActivityState.Working, false) == "nosig-a");
        Check("no-signal poses alternate", Pose(2_200, ActivityState.Unknown) == "nosig-b");
        Check("waiting rests stylus", Pose(800, ActivityState.Waiting) == "rest");
        Check("idle begins decorative drawing", Pose(0) == "draw-a");
        Check("drawing hand changes", Pose(420) == "draw-b");
        Check("drawing blinks naturally", Pose(7_250) == "blink");
        Check("drawing glances every twenty seconds", Pose(19_000) == "look");
        Check("coffee break starts after drawing", Pose(52_000) == "sip");
        Check("coffee break holds mug", Pose(54_000) == "coffee");
        Check("drawing resumes after coffee", Pose(90_000) is "draw-a" or "draw-b");
        Check("later break is a nap", Pose(170_000) == "sleep");
        Check("waking stretches", Pose(208_000) == "stretch");
        Check("decorative cycle repeats", Pose(209_200) == Pose(0));
        Check("negative preview time stays defined", Pose(-1) == "draw-a");
        if (requireArt)
        {
            var initialCast = Cast.Current;
            try
            {
                foreach (var castId in Cast.Available)
                {
                    Cast.Set(castId);
                    var problems = CreativeVoxelOffice.ArtProblems();
                    Check($"complete shared-canvas creative voxel art ({castId})", problems.Count == 0);
                    report.AddRange(problems.Select(p => $"FAIL ({castId}) " + p));
                }
            }
            finally { Cast.Set(initialCast); }
        }
        return string.Join(Environment.NewLine, report);
    }
}
