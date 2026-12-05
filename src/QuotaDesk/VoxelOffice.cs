using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Reflection;

namespace AIUsageMonitor;

/// <summary>
/// Voxel office: a pre-rendered plate (assets\voxel-office.png, sky cut out of the windows) with light layers drawn
/// on top at runtime: the live sky behind the glass, each monitor's content and small per-state effects.
/// Nothing is generated while the app runs; coordinates below are in plate pixels.
/// </summary>
internal sealed class VoxelOffice : IDisposable
{
    public const int SrcW = 1494, SrcH = 381;
    public const float LogicalW = 855f, LogicalH = 218f;
    private const int RoomSrcW = SrcW / 3;   // each room is a third of the plate

    /// <summary>
    /// Screen = top-left, top-right, bottom-left of the monitor glass. Head = top of the hair.
    /// Anchor = where the chair's leftmost wheel touches the floor; AnchorX is that same point inside the sprite canvas.
    /// </summary>
    /// Scale = size of the character against his art, so all five sit at the same size.
    private sealed record Station(string Id, PointF[] Screen, Size ScreenPx, PointF Head, PointF Anchor, int AnchorX, float Scale = 1f);

    private static readonly Station[] Stations =
    [
        // The pose PNGs carry 8 px of empty floor at the bottom (room to register the poses without cutting the wheels),
        // so each anchor sits 8 source px lower. Claude sits 42 px closer to the desk: her hands reach the keyboard.
        new("codex", [new(256, 171), new(349, 171), new(256, 242)], new(40, 30), new(147, 132), new(74, 366 + 8 * 0.96f), 32, 0.96f),
        new("claude", [new(799, 172), new(910, 172), new(799, 243)], new(46, 30), new(665 + 42, 132), new(610 + 42, 366 + 8), 33),
        new("antigravity", [new(1259, 173), new(1380, 173), new(1259, 243)], new(50, 30), new(1140, 133), new(1094, 368 + 8), 37),
    ];
    private static readonly string[] Poses = ["type-a", "type-b", "blink", "look", "wait", "coffee", "sip", "sleep", "stretch", "nosig-a", "nosig-b", "chair"];
    private static readonly PointF[] Mugs = [new(345, 250), new(891, 252), new(1381, 255)];   // top centre of each desk mug
    // One window per room (plate px, a little larger than the glass): Codex, Claude, Antigravity.
    private static readonly RectangleF[] Windows = [new(388, 29, 69, 122), new(577, 65, 130, 152), new(1047, 25, 102, 115)];
    private static readonly (float X, float Y)[] Stars =
        [(0.06f, 0.08f), (0.17f, 0.30f), (0.29f, 0.12f), (0.38f, 0.42f), (0.50f, 0.20f), (0.61f, 0.06f), (0.70f, 0.33f), (0.81f, 0.13f), (0.90f, 0.45f), (0.12f, 0.52f), (0.57f, 0.50f), (0.95f, 0.22f)];

    private Bitmap? _plate;   // plate scaled to the device size of the scene (night: lamps on)
    private Bitmap? _plateDay; // same rooms by day, lamps off (optional asset)
    private Bitmap? _frame;   // composed frame, same size
    // Edges mirrored when a block copy samples past its third; made once, used on every frame.
    private static readonly ImageAttributes Wrap = MakeWrap();
    private static ImageAttributes MakeWrap() { var a = new ImageAttributes(); a.SetWrapMode(WrapMode.TileFlipXY); return a; }
    private readonly Bitmap?[] _screens = new Bitmap?[Stations.Length];
    private readonly Dictionary<string, Bitmap> _sprites = [];   // "<id>-<pose>", scaled to the device size
    private readonly (string? Pose, DateTime Until)[] _breaks = new (string?, DateTime)[Stations.Length];
    private readonly DateTime[] _stretchUntil = new DateTime[Stations.Length];
    private readonly PoseFade[] _fades = [new(), new(), new()];
    private int _castVersion = Cast.Version;
    private Bitmap? _base;    // sky + plate, rebuilt only when the sky changes
    private string _baseKey = "";
    // the light (lamps, dim) each room of the base was drawn with. While it stays, a new sky frame redraws
    // only the windows: the rest of the plate (two full-size mixes and the pools of light per room) is already there.
    private readonly (float Lamps, float Dim)[] _baseLight = new (float, float)[Stations.Length];
    /// <summary>
    /// Checks only: draw as before (every sky frame redraws the whole base, every paint composes the rooms and
    /// copies all three), the reference the shortcuts are compared with.
    /// </summary>
    internal bool WholeBaseAlways { get; set; }
    /// <summary>Checks only: how many times the whole base was drawn, and how many times only its windows.</summary>
    internal (int Whole, int Windows) BaseDraws { get; private set; }
    // what the frame in _frame was composed for. Rooms beside their cards are painted one column at a time,
    // and every one of those paints asked for the whole office again: within the same tick only the copy is repeated.
    private (int Frame, SkyState Sky, int Hidden, int Cast, bool Modern, long? Clock, object? Forced, string? Idle, bool Cats)? _composedFor;
    private AgentStatus[] _composedAgents = [];
    private long _composedAt;
    /// <summary>Checks only: how many times the three rooms were composed.</summary>
    internal int Composed { get; private set; }

    /// <summary>Previews only: pins the idle pose ("coffee", "sip", "sleep" or "stretch").</summary>
    internal static string? ForcedIdlePose { get; set; }

    /// <summary>Previews only (the site's loops): the pose of each character by station id, or null for the usual one.</summary>
    internal static Func<string, string?>? ForcedPoseFor { get; set; }

    /// <summary>
    /// Idle characters alternate between a coffee break (holding the mug, a sip now and then) and a nap,
    /// 35–85 seconds each; waking up starts with a stretch.
    /// </summary>
    private string IdlePose(int slot, int frame)
    {
        if (ForcedIdlePose is { } forced) return forced;
        var now = DateTime.Now;
        if (_breaks[slot].Pose is null || now >= _breaks[slot].Until)
        {
            var next = _breaks[slot].Pose switch { "coffee" => "sleep", "sleep" => "coffee", _ => Random.Shared.Next(2) == 0 ? "coffee" : "sleep" };
            if (_breaks[slot].Pose == "sleep") _stretchUntil[slot] = now.AddSeconds(2.2);
            _breaks[slot] = (next, now.AddSeconds(Random.Shared.Next(35, 85)));
        }
        if (now < _stretchUntil[slot]) return "stretch";
        if (_breaks[slot].Pose == "sleep") return "sleep";
        return (frame + slot * 13) % 45 < 7 ? "sip" : "coffee";
    }

    /// <summary>One pre-rendered pose per real state, with small variations so nobody sits frozen.</summary>
    private string PoseFor(ActivityState state, int slot, int frame)
    {
        var t = frame + slot * 23;
        return state switch
        {
            ActivityState.Working when t % 170 < 10 => "look",        // a glance at you every ~20 s
            ActivityState.Working when t % 37 < 2 => "blink",
            // with the in-between frame (type-c, hands half way) the typing is a 4-step loop A → C → B → C,
            // two ticks each, instead of two drawings swapping every three ticks (it read as jerky).
            ActivityState.Working when HasOwnPose(Stations[slot].Id, "type-c") => (t / 2 % 4) switch { 0 => "type-a", 2 => "type-b", _ => "type-c" },
            ActivityState.Working => t / 3 % 2 == 0 ? "type-a" : "type-b",
            ActivityState.Waiting => "wait",
            ActivityState.Idle => IdlePose(slot, frame),
            _ => t / 14 % 2 == 0 ? "nosig-a" : "nosig-b"                 // "sem sinal": hunting for signal with the phone
        };
    }

    private static readonly Dictionary<string, bool> OwnPoses = new();

    /// <summary>True when the cast in use has this pose drawn for this station (no borrowing from another cast).</summary>
    private static bool HasOwnPose(string station, string pose)
    {
        var cast = Cast.Current; var key = cast + "|" + station + "|" + pose;
        if (OwnPoses.TryGetValue(key, out var has)) return has;
        var prefix = cast == Cast.Male ? "male-" : cast == Cast.Female ? "alt-" : "";
        var file = "." + prefix + "voxel-" + station + "-" + pose + ".png";
        return OwnPoses[key] = Assembly.GetExecutingAssembly().GetManifestResourceNames().Any(n => n.EndsWith(file, StringComparison.OrdinalIgnoreCase));
    }

    // The character sprites are personal art and may not be shipped: without the full set the pixel-art office is used.
    private static readonly Lazy<bool> HasArt = new(() =>
    {
        var names = Assembly.GetExecutingAssembly().GetManifestResourceNames();
        bool Has(string file) => names.Any(n => n.EndsWith(file, StringComparison.OrdinalIgnoreCase));
        return Has("voxel-office.png") && Stations.All(s => Poses.All(p => Has($"voxel-{s.Id}-{p}.png")));
    });

    public static bool Supports(IReadOnlyList<AgentStatus> agents) => HasArt.Value &&
        (agents.Count == Stations.Length || agents.Count == Stations.Length + 1 && agents.Any(a => a.Id == "creative")) &&
        Stations.All(s => agents.Any(a => a.Id == s.Id));

    private static Station StationFor(AgentStatus agent, int index) =>
        Stations.FirstOrDefault(s => s.Id == agent.Id) ?? Stations[index % Stations.Length];

    /// <summary>Top of the character's head, in logical units relative to the scene origin (for speech bubbles).</summary>
    public static PointF HeadAnchor(AgentStatus agent, int index)
    {
        if (agent.Id == "creative") return new PointF(LogicalW + 107, 80); // her head after the 0.9 rescale
        var head = StationFor(agent, index).Head;
        return new PointF(head.X * LogicalW / SrcW, head.Y * LogicalH / SrcH);
    }

    /// <param name="blocks">Optional: one destination per room (same units as <paramref name="dest"/>); each third of
    /// the plate is then drawn into its own block instead of the three side by side.</param>
    public void Render(Graphics g, RectangleF dest, IReadOnlyList<AgentStatus> agents, int frame, SkyState sky, RectangleF[]? blocks = null)
    {
        float scale, offsetX, offsetY;
        using (var m = g.Transform) { scale = m.Elements[0]; offsetX = m.OffsetX; offsetY = m.OffsetY; }
        var width = Math.Max(1, (int)Math.Round(dest.Width * scale));
        var height = Math.Max(1, (int)Math.Round(dest.Height * scale));
        EnsureBuffers(width, height);
        var kx = width / (float)SrcW;
        var ky = height / (float)SrcH;

        // Sky + plate change slowly (clouds drift once a second); rain, snow and lightning need every frame.
        var lively = sky.Weather is Weather.Rain or Weather.Drizzle or Weather.Storm or Weather.Snow;
        var skyFrame = lively ? frame : frame / 8 * 8;
        var baseKey = sky.Key + "|" + skyFrame;
        if (baseKey != _baseKey)
        {
            using var gb = Graphics.FromImage(_base!);
            // the sky only shows through the windows. With every room's light as it was, the same drawing
            // is repeated clipped to each window (a little larger than the glass, in whole pixels): pixel for pixel
            // what the whole redraw gives there, and the rest of the base is already right.
            var whole = WholeBaseAlways || _baseKey.Length == 0;
            for (var w = 0; w < Stations.Length && !whole; w++)
            {
                var light = RoomPeriod.Sky(Stations[w].Id, sky);
                whole = (RoomLight.Lamps(light), RoomLight.Dim(light)) != _baseLight[w];
            }
            if (whole) gb.Clear(Color.FromArgb(8, 10, 18));
            BaseDraws = whole ? (BaseDraws.Whole + 1, BaseDraws.Windows) : (BaseDraws.Whole, BaseDraws.Windows + 1);
            _composedFor = null;
            gb.SmoothingMode = SmoothingMode.None;
            // Each desk is its own room, in its own part of the world (RoomPeriod): its third of the plate gets its
            // own sky, and its lamps follow that sky (RoomLight). The darker rooms get their lamplight on top (RoomGlow).
            for (var w = 0; w < Stations.Length; w++)
            {
                var id = Stations[w].Id;
                var roomSky = RoomPeriod.Sky(id, sky);
                var left = (int)Math.Round(w * width / 3f);
                var third = new Rectangle(left, 0, (int)Math.Round((w + 1) * width / 3f) - left, height);
                if (!whole)
                {
                    var glass = Windows[w];
                    third.Intersect(Rectangle.FromLTRB((int)Math.Floor(glass.Left * kx) - 2, (int)Math.Floor(glass.Top * ky) - 2,
                        (int)Math.Ceiling(glass.Right * kx) + 2, (int)Math.Ceiling(glass.Bottom * ky) + 2));
                }
                gb.SetClip(third);
                if (!whole) gb.Clear(Color.FromArgb(8, 10, 18));   // Clear keeps to the clip
                _baseLight[w] = (RoomLight.Lamps(roomSky), RoomLight.Dim(roomSky));
                gb.ScaleTransform(kx, ky);
                DrawSky(gb, Windows[w], roomSky, skyFrame, RoomPeriod.Celestial(id), seed: w);
                gb.ResetTransform();
                var glow = RoomGlow.For(id);
                RoomLight.Draw(gb, _plateDay, _plate!, new Rectangle(0, 0, _plate!.Width, _plate.Height), roomSky, glow);
                var window = Windows[w];
                window.Offset(-w * RoomSrcW, 0);
                glow?.Paint(gb, new RectangleF(w * RoomSrcW * kx, 0, RoomSrcW * kx, height), [window], RoomLight.Lamps(roomSky));
                gb.ResetClip();
            }
            _baseKey = baseKey;
        }

        // the same frame of the same data, asked again within a moment (the next column of rooms of the
        // same tick): what is in _frame is still it. Anything else composes as before.
        var hidden = 0;
        if (blocks is { Length: 3 })
            for (var i = 0; i < 3; i++) if (blocks[i].IsEmpty) hidden |= 1 << i;
        var composing = (frame, sky, hidden, Cast.Version, Theme.Modern, AnimClock.Fixed, (object?)ForcedPoseFor, ForcedIdlePose, RoomCats.ForceMoving);
        var ticks = Environment.TickCount64;
        var same = !WholeBaseAlways && _composedFor is { } last && last.Equals(composing) && ticks - _composedAt is >= 0 and < 100 && _composedAgents.Length == agents.Count;
        for (var i = 0; same && i < agents.Count; i++) same = ReferenceEquals(_composedAgents[i], agents[i]);   // the records themselves: a list filled again counts as new
        if (!same)
        using (var gf = Graphics.FromImage(_frame!))
        {
            Composed++;
            gf.CompositingMode = CompositingMode.SourceCopy;
            gf.DrawImage(_base!, new Rectangle(0, 0, _base!.Width, _base.Height));
            gf.CompositingMode = CompositingMode.SourceOver;
            gf.SmoothingMode = SmoothingMode.None;

            // Each room's cat moves now and then (a small patch over the cat, in the room's own light).
            for (var room = 0; room < Stations.Length; room++)
            {
                var window = Windows[room];
                window.Offset(-room * RoomSrcW, 0);
                RoomCats.Draw(gf, Stations[room].Id, RoomPeriod.Sky(Stations[room].Id, sky), room * RoomSrcW * kx, 0, kx, ky, RoomGlow.For(Stations[room].Id), [window]);
            }
            gf.ScaleTransform(kx, ky);
            if (RoomCats.Asleep("claude")) DrawSleep(gf, 548, 282, frame + 9, 3f);   // Claude's ginger cat, asleep on its cushion
            for (var i = 0; i < Mugs.Length; i++) DrawSteam(gf, Mugs[i], frame + i * 5);
            for (var i = 0; i < agents.Count; i++)
            {
                var agent = agents[i];
                if (agent.Id == "creative") continue; // The new studio is drawn procedurally beside the preserved plate.
                var station = StationFor(agent, i);
                var slot = Array.IndexOf(Stations, station);
                if (blocks is { Length: 3 } && blocks[slot].IsEmpty) continue;   // hidden card: nobody drawn, no sounds
                var look = Theme.Look(agent.Id);
                DrawScreen(gf, station, slot, agent.State, frame + i * 5, look);

                // Out of quota: nothing to work with, so the character waits slumped under an "ESGOTADO" sign
                // with the time left until the window renews (a tool still busy on another model keeps typing).
                var spent = Exhaustion.Of(agent, DateTimeOffset.Now);
                var pose = spent is not null && agent.State != ActivityState.Working ? "sleep" : ForcedPoseFor?.Invoke(station.Id) ?? PoseFor(agent.State, slot, frame);
                PanelSound.Pose(station.Id, pose);
                var sprite = Sprite(station, pose, width, height);
                gf.ResetTransform();
                var at = new Rectangle((int)Math.Round((station.Anchor.X - (station.AnchorX + Cast.PadX) * station.Scale) * kx), (int)Math.Round(station.Anchor.Y * ky) - sprite.Height, sprite.Width, sprite.Height);
                gf.DrawImage(sprite, at);
                var fading = _fades[slot].Step(pose, out var previous);
                if (previous is not null) PoseFade.Draw(gf, Sprite(station, previous, width, height), at, fading);
                gf.ScaleTransform(kx, ky);

                if (spent is not null) DrawSpent(gf, station.Head.X - 10, station.Head.Y - 100, spent, frame + i * 4);
                else if (pose == "sleep") DrawSleep(gf, station.Head.X + 48, station.Head.Y + 6, frame + i * 7);
                if (pose == "wait" && spent is null) DrawThinking(gf, station.Head.X + 46, station.Head.Y - 22, frame + i * 2, look.Accent);
                if (pose.StartsWith("nosig", StringComparison.Ordinal)) DrawNoSignal(gf, station.Head.X - 78, station.Head.Y - 14, frame + i * 3);
            }
        }
        if (!same) (_composedFor, _composedAt, _composedAgents) = (composing, ticks, [.. agents]);

        var state = g.Save();
        g.ResetTransform();
        if (blocks is { Length: 3 })
        {
            // One room per block: each third of the composed frame goes to its own rectangle, a few percent narrower.
            // Bilinear: this copy runs on every frame and only shrinks by a few percent, where bicubic
            // costs several times more for a difference that cannot be seen.
            g.InterpolationMode = InterpolationMode.Bilinear;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            var wrap = Wrap;
            var third = _frame!.Width / 3f;
            for (var i = 0; i < 3; i++)
            {
                var b = blocks[i];
                if (b.IsEmpty) continue;
                var left = (int)Math.Round(b.X * scale + offsetX);
                var right = (int)Math.Round(b.Right * scale + offsetX);
                var top = (int)Math.Round(b.Y * scale + offsetY);
                var bottom = (int)Math.Round(b.Bottom * scale + offsetY);
                var room = new Rectangle(left, top, right - left, bottom - top);
                if (!WholeBaseAlways && !g.IsVisible(room)) continue;   // outside what is being painted (another column of rooms)
                g.DrawImage(_frame, room, i * third, 0, third, _frame.Height, GraphicsUnit.Pixel, wrap);
            }
        }
        else
        {
            g.InterpolationMode = InterpolationMode.NearestNeighbor;
            // Explicit pixel size: DrawImageUnscaled rescales by the bitmap's DPI tag, which differs between PCs.
            g.DrawImage(_frame!, new Rectangle((int)Math.Round(dest.X * scale + offsetX), (int)Math.Round(dest.Y * scale + offsetY), _frame!.Width, _frame.Height));
        }
        g.Restore(state);
    }

    /// <summary>A small creative studio next to the original three desks. No generated assets or live activity claims.</summary>
    public static void RenderCreativeAlcove(Graphics g, RectangleF dest, AgentStatus agent, int frame, SkyState sky)
    {
        if (CreativeVoxelOffice.Render(g, dest, agent, frame, sky)) return;
        var saved = g.Save();
        g.SetClip(dest, CombineMode.Intersect);
        g.TranslateTransform(dest.X, dest.Y);
        g.ScaleTransform(dest.Width / 168f, dest.Height / LogicalH);
        g.SmoothingMode = SmoothingMode.None;
        var look = Theme.Look("creative");
        var outline = Color.FromArgb(10, 12, 23);
        var wall = Color.FromArgb(24, 23, 41);
        Fill(g, wall, 0, 0, 168, LogicalH);
        Fill(g, Color.FromArgb(43, 37, 65), 0, 0, 5, 172);
        Fill(g, Color.FromArgb(17, 18, 30), 0, 170, 168, 48);
        for (var y = 170; y < 218; y += 12)
            for (var x = 0; x < 168; x += 24)
                Fill(g, Color.FromArgb(25 + ((x / 24 + y / 12) % 2) * 5, 24, 40), x, y, 23, 11);
        Fill(g, Color.FromArgb(47, 39, 65), 4, 167, 164, 4);

        // Framed color study and a shelf of brushes identify the studio at a glance.
        Block(g, 19, 24, 50, 40, Color.FromArgb(67, 55, 84));
        Fill(g, Color.FromArgb(220, 214, 231), 23, 28, 42, 32);
        Fill(g, Theme.Purple, 27, 32, 15, 15);
        Fill(g, Theme.Magenta, 43, 32, 17, 8);
        Fill(g, Theme.Cyan, 43, 42, 17, 14);
        Fill(g, Theme.Amber, 27, 49, 15, 7);
        Block(g, 92, 49, 58, 5, Color.FromArgb(88, 65, 103));
        Block(g, 97, 32, 12, 16, look.Accent);
        foreach (var (x, color) in new[] { (99, Theme.Amber), (103, Theme.Magenta), (107, Theme.Cyan) })
        {
            Fill(g, Color.FromArgb(180, 142, 95), x, 22, 2, 13);
            Fill(g, color, x - 1, 19, 4, 5);
        }
        Block(g, 119, 32, 6, 17, Theme.Cyan);
        Block(g, 128, 29, 5, 20, Theme.Magenta);
        Block(g, 136, 35, 6, 14, Theme.Amber);

        // Chair, teal apron, purple beret, and a stylus resting on a drawing tablet.
        Fill(g, Color.FromArgb(7, 9, 16), 21, 201, 131, 7);
        Block(g, 32, 127, 37, 52, Color.FromArgb(91, 44, 133));
        Block(g, 37, 171, 38, 9, Color.FromArgb(99, 53, 148));
        Fill(g, Color.FromArgb(75, 75, 91), 48, 180, 7, 20);
        Fill(g, Color.FromArgb(49, 49, 65), 32, 199, 46, 4);
        Fill(g, outline, 29, 202, 12, 5);
        Fill(g, outline, 70, 202, 12, 5);
        Block(g, 55, 166, 37, 12, Color.FromArgb(43, 47, 66));
        Block(g, 78, 172, 13, 28, Color.FromArgb(38, 42, 60));
        Block(g, 76, 196, 25, 8, Color.FromArgb(19, 24, 35));
        Block(g, 49, 123, 31, 43, look.Jacket);
        Fill(g, look.JacketDark, 49, 130, 6, 36);
        Fill(g, Color.FromArgb(195, 175, 130), 63, 131, 3, 30);
        Fill(g, Theme.Magenta, 67, 150, 4, 5);
        Fill(g, Theme.Amber, 58, 143, 3, 4);
        Block(g, 55, 113, 15, 13, look.SkinShade);
        Block(g, 49, 87, 31, 30, look.Skin);
        Fill(g, look.Hair, 48, 87, 8, 31);
        Fill(g, look.SkinShade, 71, 97, 9, 20);
        Fill(g, outline, 73, frame % 39 < 2 ? 101 : 99, 4, frame % 39 < 2 ? 2 : 4);
        Fill(g, Color.FromArgb(128, 73, 71), 73, 111, 7, 2);
        Block(g, 44, 81, 39, 11, look.Accent);
        Block(g, 51, 75, 25, 8, Color.FromArgb(177, 112, 235));
        Fill(g, Color.FromArgb(211, 158, 255), 56, 78, 9, 3);
        Fill(g, look.Hair, 61, 72, 4, 5);

        // The mini display is a creative canvas; the status lamp reflects connection freshness only.
        Block(g, 104, 104, 47, 35, Color.FromArgb(55, 56, 77));
        Fill(g, Color.FromArgb(17, 23, 37), 108, 108, 39, 26);
        Fill(g, Color.FromArgb(188, 170, 216), 114, 112, 26, 18);
        Fill(g, Theme.Mix(look.Accent, Color.White, .35f), 117, 115, 7, 11);
        Fill(g, Theme.Cyan, 125, 119, 11, 7);
        Fill(g, Theme.Magenta, 129, 115, 6, 6);
        Fill(g, Color.FromArgb(69, 66, 87), 121, 139, 9, 10);
        Fill(g, Color.FromArgb(74, 68, 94), 112, 147, 31, 4);
        var lamp = agent.Quota.UpdatedAt is null ? Theme.TextFaint : agent.Quota.Stale ? Theme.Amber : Theme.Green;
        Fill(g, Color.FromArgb(30 + frame % 9 * 3, lamp), 144, 134, 5, 4);
        Fill(g, lamp, 145, 135, 2, 2);
        Block(g, 86, 151, 66, 8, Color.FromArgb(98, 68, 108));
        Block(g, 92, 159, 7, 44, Color.FromArgb(48, 40, 61));
        Block(g, 142, 159, 7, 44, Color.FromArgb(48, 40, 61));
        Block(g, 91, 145, 34, 6, Color.FromArgb(29, 32, 49));
        Fill(g, Color.FromArgb(96, 83, 124), 95, 146, 24, 2);
        Block(g, 74, 137, 24, 10, look.Skin);
        Fill(g, Color.FromArgb(230, 223, 245), 93, 139, 19, 2);
        Fill(g, Theme.Purple, 109, 139, 4, 2);
        PixelFont.Draw(g, "STUDIO", 93, 185, 1, Color.FromArgb(165, 137, 194), 1);
        g.Restore(saved);
    }

    private static void Block(Graphics g, float x, float y, float width, float height, Color front)
    {
        Fill(g, Theme.Mix(front, Color.White, .20f), x + 3, y - 3, width, 3);
        Fill(g, Theme.Mix(front, Color.Black, .35f), x + width, y, 3, height);
        Fill(g, front, x, y, width, height);
    }

    private void EnsureBuffers(int width, int height)
    {
        if (_plate is not null && _plate.Width == width && _plate.Height == height) return;
        _plate?.Dispose();
        _frame?.Dispose();
        _base?.Dispose();
        _base = new Bitmap(width, height, PixelFormat.Format32bppPArgb);
        _baseKey = "";
        _composedFor = null;
        var assembly = Assembly.GetExecutingAssembly();
        var name = assembly.GetManifestResourceNames().First(n => n.EndsWith("voxel-office.png", StringComparison.OrdinalIgnoreCase));
        using (var stream = Cast.Open(assembly, name))
        using (var full = new Bitmap(stream))
            _plate = Scaled(full, width, height);
        _plateDay?.Dispose(); _plateDay = null;
        if (assembly.GetManifestResourceNames().FirstOrDefault(n => n.EndsWith("voxel-office-day.png", StringComparison.OrdinalIgnoreCase)) is { } dayName)
        {
            using var stream = Cast.Open(assembly, dayName);
            using var full = new Bitmap(stream);
            _plateDay = Scaled(full, width, height);
        }
        _frame =new Bitmap(width, height, PixelFormat.Format32bppPArgb);

        foreach (var sprite in _sprites.Values) sprite.Dispose();
        _sprites.Clear();
    }

    /// <summary>A pose at the device size, decoded and scaled the first time it is shown (36 poses, a handful in use).</summary>
    private Bitmap Sprite(Station station, string pose, int width, int height)
    {
        if (_castVersion != Cast.Version)
        {
            // The other cast was chosen: the scaled poses belong to the previous one.
            foreach (var old in _sprites.Values) old.Dispose();
            _sprites.Clear();
            _castVersion = Cast.Version;
        }
        var key = station.Id + "-" + pose;
        if (_sprites.TryGetValue(key, out var ready)) return ready;
        var assembly = Assembly.GetExecutingAssembly();
        var resource = Cast.Find(assembly.GetManifestResourceNames(), "voxel-" + key + ".png")!;
        using var stream = Cast.Open(assembly, resource);
        using var full = new Bitmap(stream);
        return _sprites[key] = Scaled(full, Math.Max(1, (int)Math.Round(full.Width * station.Scale * width / SrcW)), Math.Max(1, (int)Math.Round(full.Height * station.Scale * height / SrcH)));
    }

    private static Bitmap Scaled(Bitmap source, int width, int height)
    {
        var scaled = new Bitmap(width, height, PixelFormat.Format32bppPArgb);
        using var g = Graphics.FromImage(scaled);
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        using var wrap = new ImageAttributes();
        wrap.SetWrapMode(WrapMode.TileFlipXY); // no dark fringe on the borders
        g.DrawImage(source, new Rectangle(0, 0, width, height), 0, 0, source.Width, source.Height, GraphicsUnit.Pixel, wrap);
        return scaled;
    }

    // ---------------------------------------------------------------- sky behind the glass

    /// <param name="celestialIn">Where the sun and the moon are laid out, when the glass is only a part of
    /// <paramref name="r"/> (a picture with more than one window); the whole of it otherwise.</param>
    internal static void DrawSky(Graphics g, RectangleF r, SkyState sky, int frame, bool celestial, int seed, RectangleF? celestialIn = null)
    {
        var c = celestialIn ?? r;
        var state = g.Save();
        g.SetClip(r);
        using (var gradient = new LinearGradientBrush(new RectangleF(r.X, r.Y - 1, r.Width, r.Height + 2), sky.Top, sky.Bottom, LinearGradientMode.Vertical))
            g.FillRectangle(gradient, r);

        var clear = 1 - Math.Clamp(sky.CloudCover / 100f, 0, 1);
        if (sky.Night > 0.35f)
            for (var i = 0; i < Stars.Length; i++)
            {
                var alpha = (int)(255 * Math.Clamp((sky.Night - 0.35f) / 0.5f, 0, 1) * (0.25f + 0.75f * clear) * ((i + frame / 12 + seed) % 4 == 0 ? 0.4f : 1f));
                Fill(g, Color.FromArgb(alpha, 235, 240, 255), r.X + Stars[(i + seed * 5) % Stars.Length].X * r.Width, r.Y + Stars[i].Y * r.Height, 3, 3);
            }

        if (celestial && sky.SunT is > -0.03f and < 1.03f)
        {
            var t = Math.Clamp(sky.SunT, 0, 1);
            var cx = c.X + 20 + t * (c.Width - 40);
            var cy = c.Bottom - 50 - (float)Math.Sin(Math.PI * t) * (c.Height - 80);
            var alpha = sky.CloudCover > 85 ? 0.35f : 1f;
            var color = sky.SunT is < 0.08f or > 0.92f ? Color.FromArgb(255, 170, 90) : Color.FromArgb(255, 236, 150);
            Fill(g, Color.FromArgb((int)(40 * alpha), color), cx - 30, cy - 30, 60, 60);
            Fill(g, Color.FromArgb((int)(70 * alpha), color), cx - 22, cy - 22, 44, 44);
            Fill(g, Color.FromArgb((int)(255 * alpha), color), cx - 15, cy - 15, 30, 30);
        }
        if (celestial && sky.Night > 0.3f)
        {
            // Square voxel moon, where the concept art has it; the dark side follows the real phase
            var alpha = (int)(255 * Math.Clamp((sky.Night - 0.3f) / 0.4f, 0, 1) * (0.35f + 0.65f * clear));
            const float size = 32;
            var mx = c.X + 44;
            var my = c.Y + 35;
            Fill(g, Color.FromArgb(alpha / 8, 255, 244, 200), mx - 10, my - 10, size + 20, size + 20);
            Fill(g, Color.FromArgb(alpha, 254, 252, 214), mx, my, size, size);
            var lit = (1 - Math.Cos(2 * Math.PI * sky.MoonPhase)) / 2;
            var dark = (float)Math.Round(size * (1 - lit) / 4) * 4;
            var darkOnLeft = (sky.MoonPhase < 0.5) != sky.SouthernHemisphere;
            if (dark > 0)
                Fill(g, Color.FromArgb(alpha, Theme.Mix(sky.Top, Color.FromArgb(254, 252, 214), 0.14f)), darkOnLeft ? mx : mx + size - dark, my, dark, size);
        }

        var wet = sky.Weather is Weather.Rain or Weather.Storm or Weather.Drizzle;
        var clouds = sky.CloudCover switch { < 15 => 1, < 40 => 2, < 70 => 3, _ => 5 };
        if (sky.Weather == Weather.Clear) clouds = sky.CloudCover < 8 ? 0 : 1;
        var baseCloud = wet || sky.Weather == Weather.Cloudy
            ? Theme.Mix(Color.FromArgb(150, 156, 170), Color.FromArgb(40, 44, 58), sky.Night)
            : Theme.Mix(Color.FromArgb(242, 245, 252), Color.FromArgb(62, 68, 92), sky.Night);
        var cloudColor = Theme.Mix(baseCloud, sky.Bottom, 0.18f);
        if (sky.CloudCover >= 80)
            for (var band = 0; band < 4; band++)
                Fill(g, Color.FromArgb(210 - band * 45, cloudColor), r.X, r.Y + band * 8, r.Width, 8);
        string[] shape = ["...####....", ".########..", "###########", ".#########."];
        const float cell = 8;
        for (var i = 0; i < clouds; i++)
        {
            var span = r.Width + 180;
            var cx = r.X - 90 + (Hash(i * 29 + seed * 11) % (int)span + frame * (0.6f + i * 0.15f)) % span;
            var cy = r.Y + 8 + Hash(i * 7 + 3 + seed) % 60;
            for (var row = 0; row < shape.Length; row++)
            for (var col = 0; col < shape[row].Length; col++)
                if (shape[row][col] == '#')
                    Fill(g, Color.FromArgb(row == shape.Length - 1 ? 190 : 232, row == 0 ? Theme.Mix(cloudColor, Color.White, 0.2f) : cloudColor),
                        (float)Math.Floor(cx / cell) * cell + col * cell, cy + row * cell, cell, cell);
        }

        var drops = sky.Weather switch { Weather.Drizzle => 14, Weather.Rain => 30, Weather.Storm => 46, _ => 0 };
        var rain = Color.FromArgb(sky.Weather == Weather.Drizzle ? 120 : 175, 170, 200, 240);
        for (var i = 0; i < drops; i++)
        {
            var y = (Hash(i * 7 + 1 + seed) % (int)r.Height + frame * 11) % (int)r.Height;
            var x = (Hash(i * 13 + 5 + seed) % (int)r.Width - y / 3 + (int)r.Width) % (int)r.Width;
            Fill(g, rain, r.X + x, r.Y + y, 2.5f, 9);
        }
        if (sky.Weather == Weather.Snow)
            for (var i = 0; i < 22; i++)
            {
                var y = (Hash(i * 5 + seed) % (int)r.Height + frame * 2) % (int)r.Height;
                var x = (Hash(i * 11 + seed) % (int)r.Width + (int)(Math.Sin((frame + i * 9) / 6.0) * 6) + (int)r.Width) % (int)r.Width;
                Fill(g, Color.FromArgb(230, 245, 248, 255), r.X + x, r.Y + y, 4, 4);
            }
        if (sky.Weather == Weather.Fog)
            Fill(g, Color.FromArgb(96, Theme.Mix(Color.FromArgb(190, 196, 206), Color.FromArgb(60, 64, 80), sky.Night)), r.X, r.Y, r.Width, r.Height);
        if (sky.Weather == Weather.Storm && Hash(frame / 2 * 31 + 7) % 36 == 0)
        {
            Fill(g, Color.FromArgb(120, 235, 240, 255), r.X, r.Y, r.Width, r.Height);
            var bx = r.X + 30 + Hash(frame) % Math.Max(1, (int)(r.Width - 60));
            for (var step = 0; step < 12; step++)
            {
                bx += (Hash(frame + step) % 3 - 1) * 5;
                Fill(g, Color.White, bx, r.Y + step * 8, 4, 8);
            }
        }
        g.Restore(state);
    }

    // ---------------------------------------------------------------- stations

    private void DrawScreen(Graphics g, Station s, int slot, ActivityState state, int frame, Theme.AgentLook look)
    {
        var (w, h) = (s.ScreenPx.Width, s.ScreenPx.Height);
        var bmp = _screens[slot] ??= new Bitmap(w, h, PixelFormat.Format32bppPArgb);
        using (var sg = Graphics.FromImage(bmp))
        {
            sg.SmoothingMode = SmoothingMode.None;
            switch (state)
            {
                case ActivityState.Working:
                    sg.Clear(Color.FromArgb(10, 12, 20));
                    var rows = (h - 3) / 4;
                    for (var row = 0; row < rows; row++)
                    {
                        var hash = Hash((row + frame / 4) * 31 + slot * 7);
                        var indent = hash % 3 * 2;
                        var length = 4 + hash / 3 % (w / 2);
                        if (row == rows - 1) length = Math.Max(2, length * (frame % 4 + 1) / 4); // the newest line is still being typed
                        var color = (hash / 7 % 3) switch { 0 => look.Accent, 1 => look.ScreenText, _ => Color.FromArgb(206, 214, 236) };
                        Fill(sg, color, 2 + indent, 2 + row * 4, Math.Min(length, w - 4 - indent), 2);
                        var extra = hash / 11 % (w / 4);
                        if (row != rows - 1 && extra > 2 && 4 + indent + length + extra < w - 2)
                            Fill(sg, Color.FromArgb(92, 112, 152), 4 + indent + length, 2 + row * 4, extra, 2);
                    }
                    break;
                case ActivityState.Waiting:
                    sg.Clear(Color.FromArgb(10, 12, 20));
                    Fill(sg, Color.FromArgb(70, 84, 116), 3, 3, w / 2, 2);
                    Fill(sg, Color.FromArgb(54, 64, 92), 3, 7, w / 3, 2);
                    var py = h - 10;
                    for (var step = 0; step < 3; step++) // ">" prompt
                    {
                        Fill(sg, look.ScreenText, 3 + step, py + step, 2, 1);
                        Fill(sg, look.ScreenText, 3 + step, py + 4 - step, 2, 1);
                    }
                    if (frame / 4 % 2 == 0) Fill(sg, look.Accent, 10, py, 4, 5);
                    break;
                case ActivityState.Idle:
                    sg.Clear(Color.FromArgb(6, 8, 14));
                    var bx = Bounce(frame, w - 8);
                    var by = Bounce(frame * 7 / 10, h - 6);
                    Fill(sg, Color.FromArgb(70, look.Accent), Bounce(frame - 2, w - 8) + 1, Bounce((frame - 2) * 7 / 10, h - 6) + 1, 6, 4);
                    Fill(sg, look.Accent, bx + 1, by + 1, 6, 4);
                    break;
                default:
                    // No signal: TV static with the message on top
                    sg.Clear(Color.FromArgb(16, 18, 26));
                    for (var speck = 0; speck < 40; speck++)
                    {
                        var hash = Hash(speck * 17 + frame / 2 * 131 + slot);
                        Fill(sg, Color.FromArgb(40 + hash % 90, 200, 206, 220), hash / 7 % w, hash / 131 % h, 2, 1);
                    }
                    var ink = frame / 5 % 2 == 0 ? Color.FromArgb(240, 242, 248) : Color.FromArgb(170, 176, 196);
                    Fill(sg, Color.FromArgb(200, 16, 18, 26), 2, h / 2 - 11, w - 4, 21);
                    PixelFont.Draw(sg, "SEM", (w - PixelFont.Measure("SEM", 1, 1)) / 2f, h / 2 - 9, 1, ink, 1);
                    PixelFont.Draw(sg, "SINAL", (w - PixelFont.Measure("SINAL", 1, 1)) / 2f, h / 2, 1, ink, 1);
                    break;
            }
        }
        var oldInterpolation = g.InterpolationMode;
        var oldOffset = g.PixelOffsetMode;
        g.InterpolationMode = InterpolationMode.NearestNeighbor;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        g.DrawImage(bmp, s.Screen);
        g.InterpolationMode = oldInterpolation;
        g.PixelOffsetMode = oldOffset;
    }

    /// <summary>Idle: a few "z" drifting up beside the head.</summary>
    internal static void DrawSleep(Graphics g, float x, float y, int frame, float size = 4f)
    {
        var count = frame / 6 % 4;
        string[] glyph = ["####", "..#.", ".#..", "####"];
        for (var i = 0; i < count; i++)
        {
            var cell = size + i * 1.5f;
            var ox = x + i * 20;
            var oy = y - i * 22;
            for (var row = 0; row < 4; row++)
            for (var col = 0; col < 4; col++)
                if (glyph[row][col] == '#')
                {
                    Fill(g, Color.FromArgb(150, 10, 12, 24), ox + col * cell + 1.5f, oy + row * cell + 1.5f, cell, cell);
                    Fill(g, Color.FromArgb(226, 236, 255), ox + col * cell, oy + row * cell, cell, cell);
                }
        }
    }

    /// <summary>Out of quota: a red "ESGOTADO" plate with a blinking hourglass and the time until the window renews.</summary>
    private static void DrawSpent(Graphics g, float x, float y, LimitWindow spent, int frame)
    {
        const string title = "ESGOTADO";
        var countdown = spent.Countdown(DateTimeOffset.Now) is { } c ? (spent.ResetEstimated ? "~" : "") + c : "sem horário";
        var width = Math.Max(PixelFont.Measure(title, 5, 5, bold: true), PixelFont.Measure(countdown, 4, 4) + 34) + 28;
        var ink = Color.FromArgb(12, 13, 22);
        Fill(g, ink, x + 4, y, width - 8, 92);
        Fill(g, ink, x, y + 4, width, 84);
        Fill(g, Color.FromArgb(196, 36, 58), x + 4, y + 4, width - 8, 84);
        Fill(g, Color.FromArgb(232, 62, 84), x + 4, y + 4, width - 8, 6);
        Fill(g, ink, x + 24, y + 92, 14, 12);                     // tail toward the head
        Fill(g, Color.FromArgb(196, 36, 58), x + 28, y + 88, 6, 12);
        PixelFont.Draw(g, title, x + 14, y + 16, 5, Color.FromArgb(255, 244, 246), 5, bold: true);
        // Hourglass: the sand moves on every blink.
        var hx = x + 14; var hy = y + 58;
        var glass = Color.FromArgb(255, 220, 160);
        Fill(g, glass, hx, hy, 20, 3); Fill(g, glass, hx, hy + 21, 20, 3);
        Fill(g, glass, hx + 3, hy + 3, 14, 5); Fill(g, glass, hx + 7, hy + 8, 6, 8); Fill(g, glass, hx + 3, hy + 16, 14, 5);
        if (frame / 6 % 2 == 0) Fill(g, Color.FromArgb(196, 36, 58), hx + 5, hy + 4, 10, 3);
        else Fill(g, Color.FromArgb(196, 36, 58), hx + 5, hy + 17, 10, 3);
        PixelFont.Draw(g, countdown, hx + 30, hy - 2, 4, Color.FromArgb(255, 232, 236), 4);
    }

    /// <summary>Waiting: a small thought bubble with three dots taking turns.</summary>
    private static void DrawThinking(Graphics g, float x, float y, int frame, Color accent)
    {
        var ink = Color.FromArgb(12, 13, 22);
        Fill(g, ink, x + 3, y, 50, 28);
        Fill(g, ink, x, y + 3, 56, 22);
        Fill(g, Color.FromArgb(242, 244, 250), x + 3, y + 3, 50, 22);
        Fill(g, ink, x + 2, y + 30, 9, 8);
        Fill(g, Color.FromArgb(242, 244, 250), x + 4, y + 32, 5, 4);
        for (var dot = 0; dot < 3; dot++)
            Fill(g, dot == frame / 3 % 3 ? accent : Color.FromArgb(120, 126, 146), x + 10 + dot * 13, y + 11, 7, 7);
    }

    /// <summary>"Sem sinal": a bubble with a crossed-out signal icon, blinking.</summary>
    private static void DrawNoSignal(Graphics g, float x, float y, int frame)
    {
        var ink = Color.FromArgb(12, 13, 22);
        Fill(g, ink, x + 3, y, 58, 44);
        Fill(g, ink, x, y + 3, 64, 38);
        Fill(g, Color.FromArgb(242, 244, 250), x + 3, y + 3, 58, 38);
        Fill(g, ink, x + 52, y + 46, 9, 8);
        Fill(g, Color.FromArgb(242, 244, 250), x + 54, y + 44, 5, 8);
        string[] icon = [".#######.", "#.......#", "..#####..", ".#.....#.", "...###...", "....#...."];
        var bars = frame / 5 % 2 == 0 ? Color.FromArgb(150, 156, 176) : Color.FromArgb(196, 200, 214);
        for (var row = 0; row < icon.Length; row++)
        for (var col = 0; col < icon[row].Length; col++)
            if (icon[row][col] == '#') Fill(g, bars, x + 14 + col * 4, y + 10 + row * 4, 4, 4);
        if (frame / 5 % 2 == 0)
            for (var step = 0; step < 7; step++) // red slash
                Fill(g, Color.FromArgb(232, 60, 70), x + 16 + step * 5, y + 32 - step * 4, 6, 5);
    }

    /// <summary>A wisp of steam over a desk mug.</summary>
    private static void DrawSteam(Graphics g, PointF mug, int frame)
    {
        for (var puff = 0; puff < 3; puff++)
        {
            var phase = (frame + puff * 5) % 15;
            var alpha = (int)(120 * (1 - phase / 15f));
            Fill(g, Color.FromArgb(alpha, 236, 240, 250), mug.X - 2 + (float)Math.Sin((phase + puff * 3) / 2.5) * 3, mug.Y - 6 - phase * 1.6f, 4, 4);
        }
    }

    private static void Fill(Graphics g, Color color, float x, float y, float width, float height)
    {
        if (width <= 0 || height <= 0) return;
        using var brush = new SolidBrush(color);
        g.FillRectangle(brush, x, y, width, height);
    }

    private static int Bounce(int t, int max) => max <= 0 ? 0 : Math.Abs((t % (2 * max) + 2 * max) % (2 * max) - max);

    private static int Hash(int v)
    {
        unchecked
        {
            var x = (uint)v * 2654435761u;
            x ^= x >> 15;
            x *= 2246822519u;
            x ^= x >> 13;
            return (int)(x & 0x7FFFFFFF);
        }
    }

    /// <summary>
    /// Frees the scaled plate, sprites and frame buffers (~20-40 MB) while the panel stays hidden. The next
    /// Render rebuilds them through EnsureBuffers, which costs one decode pass (~100 ms) and nothing else.
    /// </summary>
    public void ReleaseBuffers()
    {
        _plate?.Dispose(); _plate = null;
        _plateDay?.Dispose(); _plateDay = null;
        _frame?.Dispose(); _frame = null;
        _base?.Dispose(); _base = null;
        _baseKey = "";
        _composedFor = null;
        for (var i = 0; i < _screens.Length; i++) { _screens[i]?.Dispose(); _screens[i] = null; }
        foreach (var sprite in _sprites.Values) sprite.Dispose();
        _sprites.Clear();
    }

    public void Dispose() => ReleaseBuffers();

    /// <summary>
    /// Checks: the base that redraws only its windows, and the frame composed once for the columns of one
    /// tick, give the very pixels of the office that redraws everything every time. Nothing to check without the art.
    /// </summary>
    internal static List<(string Name, bool Ok)> Checks()
    {
        var results = new List<(string, bool)>();
        var at = DateTimeOffset.Now;
        AgentStatus Agent(string id, ActivityState state) => new(id, id, state, false, "", "", new ProviderSnapshot(id, [], at));
        IReadOnlyList<AgentStatus> agents = [Agent("codex", ActivityState.Working), Agent("claude", ActivityState.Idle), Agent("antigravity", ActivityState.Waiting)];
        if (!Supports(agents)) return results;
        var kept = (AnimClock.Fixed, ForcedIdlePose, ForcedPoseFor);
        (AnimClock.Fixed, ForcedIdlePose, ForcedPoseFor) = (1000, "coffee", null);
        try
        {
            var settings = new AppSettings();
            static int Differ(Bitmap a, Bitmap b)
            {
                var area = new Rectangle(0, 0, a.Width, a.Height);
                var (da, db) = (a.LockBits(area, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb), b.LockBits(area, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb));
                try
                {
                    var (rowA, rowB, count) = (new int[a.Width], new int[a.Width], 0);
                    for (var y = 0; y < a.Height; y++)
                    {
                        System.Runtime.InteropServices.Marshal.Copy(da.Scan0 + y * da.Stride, rowA, 0, a.Width);
                        System.Runtime.InteropServices.Marshal.Copy(db.Scan0 + y * db.Stride, rowB, 0, a.Width);
                        for (var x = 0; x < a.Width; x++) if (rowA[x] != rowB[x]) count++;
                    }
                    return count;
                }
                finally { a.UnlockBits(da); b.UnlockBits(db); }
            }
            static void Paint(VoxelOffice office, Bitmap into, IReadOnlyList<AgentStatus> who, int frame, SkyState sky, float zoom, bool rooms)
            {
                using var g = Graphics.FromImage(into);
                g.Clear(Color.Black);
                g.ScaleTransform(zoom, zoom);
                var third = LogicalW / 3;
                // As the panel asks for it: the three rooms side by side, or each in a block of its own, a little narrower.
                office.Render(g, new RectangleF(0, 0, LogicalW, LogicalH), who, frame, sky,
                    rooms ? [new RectangleF(1, 0, third - 6, LogicalH), new RectangleF(third + 3, 0, third - 6, LogicalH), new RectangleF(2 * third + 5, 0, third - 6, LogicalH)] : null);
            }
            using var quick = new VoxelOffice();
            using var whole = new VoxelOffice { WholeBaseAlways = true };
            var (differ, frames, reused, again) = (0, 0, false, true);
            foreach (var zoom in new[] { 1f, 1.372f, 0.75f })
            {
                using var a = new Bitmap((int)Math.Round(LogicalW * zoom), (int)Math.Round(LogicalH * zoom), PixelFormat.Format32bppPArgb);
                using var b = new Bitmap(a.Width, a.Height, PixelFormat.Format32bppPArgb);
                void Both(int frame, SkyState sky, bool rooms)
                {
                    Paint(quick, a, agents, frame, sky, zoom, rooms);
                    Paint(whole, b, agents, frame, sky, zoom, rooms);
                    differ += Differ(a, b);
                    frames++;
                }
                foreach (var (hour, weather) in new[] { (13.0, Weather.Clear), (13.0, Weather.Rain), (15.5, Weather.Storm), (10.0, Weather.Snow), (9.0, Weather.PartlyCloudy), (18.4, Weather.Clear), (23.0, Weather.Clear), (22.0, Weather.Drizzle), (7.5, Weather.Fog) })
                {
                    var sky = SkyService.Compute(DateTime.Today.AddHours(hour), settings, null, weather);
                    for (var frame = 0; frame < 18; frame++) Both(frame, sky, rooms: frame % 2 == 1);
                }
                if (zoom != 1.372f) continue;
                // The day going by: the sky always moves, the light of each room only now and then.
                for (var minute = 0; minute < 24 * 60; minute += 11)
                    Both(minute, SkyService.Compute(DateTime.Today.AddMinutes(minute), settings, null, Weather.PartlyCloudy), rooms: true);

                // The same frame asked again at once (the next column of rooms) is not composed again; anything else is.
                var noon = SkyService.Compute(DateTime.Today.AddHours(12), settings, null, Weather.Clear);
                for (var attempt = 0; attempt < 4 && !reused; attempt++)   // "at once" is 100 ms: a busy computer gets more tries
                {
                    Paint(quick, a, agents, 900 + attempt, noon, zoom, rooms: true);
                    var composed = quick.Composed;
                    Paint(quick, a, agents, 900 + attempt, noon, zoom, rooms: true);
                    reused = quick.Composed == composed;
                    Paint(whole, b, agents, 900 + attempt, noon, zoom, rooms: true);
                    differ += Differ(a, b);
                }
                var before = quick.Composed;
                Paint(quick, a, agents, 950, noon, zoom, rooms: true);
                Paint(quick, a, agents, 951, noon, zoom, rooms: true);
                IReadOnlyList<AgentStatus> others = [Agent("codex", ActivityState.Idle), agents[1], agents[2]];
                Paint(quick, a, others, 951, noon, zoom, rooms: true);
                Paint(quick, a, others, 951, SkyService.Compute(DateTime.Today.AddHours(12), settings, null, Weather.Rain), zoom, rooms: true);
                again = quick.Composed == before + 4;
            }
            results.Add(("escritório: redesenhar só as janelas dá os mesmos pixels do redesenho inteiro", differ == 0 && frames > 0));
            results.Add(("escritório: com o céu andando, a base refaz só as janelas", quick.BaseDraws.Windows > 0 && whole.BaseDraws.Windows == 0));
            results.Add(("escritório: o mesmo quadro pedido de novo em seguida não é composto outra vez", reused));
            results.Add(("escritório: outro quadro, outro estado ou outro céu compõem de novo", again));
        }
        finally { (AnimClock.Fixed, ForcedIdlePose, ForcedPoseFor) = kept; }
        return results;
    }
}
