using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace AIUsageMonitor;

/// <summary>
/// The creative services' official icons: one 128x128 tile per <see cref="CreditChoice"/> id, embedded
/// as "creative-logo.&lt;id&gt;.png" and decoded once. Every surface (card, Central title bar, tabs, credits window,
/// flyout, dock, notices) draws the same image, so they all look alike. Shared images: never dispose what this returns.
/// </summary>
internal static class CreativeLogos
{
    private static readonly Dictionary<string, Image?> Cache = new(StringComparer.Ordinal);

    internal static Image? Get(string id)
    {
        lock (Cache)
        {
            if (Cache.TryGetValue(id, out var hit)) return hit;
            Image? image = null;
            try
            {
                using var stream = typeof(CreativeLogos).Assembly.GetManifestResourceStream($"creative-logo.{id}.png");
                if (stream is not null)
                {
                    using var source = Image.FromStream(stream);
                    image = new Bitmap(source);
                }
            }
            catch (Exception ex) when (ex is ArgumentException or OutOfMemoryException or System.Runtime.InteropServices.ExternalException) { image = null; }
            Cache[id] = image;
            return image;
        }
    }

    // ---------------------------------------------------------------- smooth rounded tiles
    // A clip region in GDI+ is never antialiased: icons cut with SetClip(path) had jagged, grainy corners. Here the icon is scaled once to the exact pixel size on screen and painted through a texture brush into
    // an antialiased rounded path, kept per size; drawing it is then a 1:1 copy with soft corners.

    private static readonly Dictionary<(Image, int, int, int, int), Bitmap> Tiles = [];

    /// <summary>
    /// Draws <paramref name="logo"/> filling <paramref name="box"/> with smooth rounded corners. The graphics' scale
    /// (ScaleTransform) is taken into account so the tile is made at real pixels. <paramref name="gray"/>: black and
    /// white dimmed to that level (the off state of the Central's logo row).
    /// </summary>
    internal static void DrawRounded(Graphics g, Image logo, RectangleF box, float radius, float? gray = null)
    {
        var scale = Math.Abs(g.Transform.Elements[0]) is > 0.01f and var s ? s : 1f;
        var w = Math.Max(1, (int)Math.Round(box.Width * scale));
        var h = Math.Max(1, (int)Math.Round(box.Height * scale));
        var key = (logo, w, h, (int)Math.Round(radius * scale * 10), gray is { } level ? (int)Math.Round(level * 100) : -1);
        Bitmap tile;
        lock (Tiles)
        {
            if (!Tiles.TryGetValue(key, out tile!))
            {
                if (Tiles.Count > 400) { foreach (var old in Tiles.Values) old.Dispose(); Tiles.Clear(); }
                tile = Make(logo, w, h, radius * scale, gray);
                Tiles[key] = tile;
            }
        }
        var saved = g.Save();
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        g.DrawImage(tile, box);
        g.Restore(saved);
    }

    private static Bitmap Make(Image logo, int w, int h, float radius, float? gray)
    {
        // 1. The icon at the final size, high quality, edges clamped (no halo from outside the picture).
        using var scaled = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
        using (var sg = Graphics.FromImage(scaled))
        using (var attributes = new ImageAttributes())
        {
            sg.InterpolationMode = InterpolationMode.HighQualityBicubic;
            sg.PixelOffsetMode = PixelOffsetMode.HighQuality;
            sg.CompositingQuality = CompositingQuality.HighQuality;
            attributes.SetWrapMode(WrapMode.TileFlipXY);
            if (gray is { } level) attributes.SetColorMatrix(Gray(level));
            sg.DrawImage(logo, new Rectangle(0, 0, w, h), 0, 0, logo.Width, logo.Height, GraphicsUnit.Pixel, attributes);
        }
        // 2. Painted through the rounded shape with antialiasing: smooth corners, nothing outside them.
        var tile = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
        using var tg = Graphics.FromImage(tile);
        tg.SmoothingMode = SmoothingMode.AntiAlias;
        tg.PixelOffsetMode = PixelOffsetMode.HighQuality;
        tg.CompositingQuality = CompositingQuality.HighQuality;
        using var brush = new TextureBrush(scaled, WrapMode.Clamp);
        using var path = Theme.Rounded(new RectangleF(0, 0, w, h), Math.Min(radius, Math.Min(w, h) / 2f));
        tg.FillPath(brush, path);
        return tile;
    }

    /// <summary>Black and white (luminance weights), dimmed to <paramref name="level"/> and kept opaque.</summary>
    internal static ColorMatrix Gray(float level)
    {
        float r = 0.299f * level, g = 0.587f * level, b = 0.114f * level;
        return new ColorMatrix([
            [r, r, r, 0, 0],
            [g, g, g, 0, 0],
            [b, b, b, 0, 0],
            [0, 0, 0, 1, 0],
            [0.04f, 0.04f, 0.04f, 0, 1]
        ]);
    }
}
