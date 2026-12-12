using System.Reflection;
using AIUsageMonitor;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace QuotaDesk.Desktop;

/// <summary>
/// The QuotaDesk mark (TrayIconRenderer in the Windows app): a dark tile with a light frame and one vertical gauge per
/// tool, its height the quota left in the tightest window. The same drawing is the logo in the header (three full gauges)
/// and the icon in the tray / menu bar (live).
/// </summary>
internal static class Mark
{
    public readonly record struct Gauge(Color Accent, double? Remaining);

    public static readonly Gauge[] Logo = [new(Look.Blue, 100), new(Look.Orange, 100), new(Look.Accent("antigravity"), 100)];

    public static void Draw(DrawingContext g, Rect at, IReadOnlyList<Gauge> gauges)
    {
        var size = (int)Math.Round(at.Width);
        var border = Math.Max(1, size / 16);
        double radius = size <= 32 ? Math.Max(2, size / 6) : size / 5.0;
        using var _ = g.PushTransform(Matrix.CreateTranslation(at.X, at.Y));

        g.DrawRectangle(Look.Brush(Look.Rgb(236, 239, 246)), null, Look.Rounded(new Rect(0, 0, size, size), radius));
        g.DrawRectangle(Look.Brush(Look.Rgb(10, 12, 20)), null,
            Look.Rounded(new Rect(border, border, size - 2 * border, size - 2 * border), Math.Max(1, radius - border)));

        var count = Math.Max(1, gauges.Count);
        var pad = border + Math.Max(1, size / 8);
        var inner = size - 2 * pad;
        // Keep the fixed mark centred at 16 px (3 / 2 / 3 px). Live gauges keep their own layout.
        var logo = ReferenceEquals(gauges, Logo);
        var gap = logo ? border : Math.Max(1, size / 10);
        var barW = Math.Max(2, (inner - gap * (count - 1)) / count);
        if (count == 2 && (inner - barW * count - gap) % 2 != 0) gap++;   // the odd pixel goes between the two bars
        var totalW = barW * count + gap * (count - 1);
        var x0 = (size - totalW) / 2;
        var (top, height) = (pad, size - 2 * pad);
        for (var i = 0; i < count; i++)
        {
            var gauge = i < gauges.Count ? gauges[i] : new Gauge(Look.TextFaint, null);
            var x = x0 + i * (barW + gap);
            if (logo)
            {
                var side = (inner - 2 * gap + 1) / 3;
                barW = i == 1 ? inner - 2 * (gap + side) : side;
                x = i switch { 0 => pad, 1 => pad + side + gap, _ => size - pad - side };
            }
            g.FillRectangle(Look.Brush(Look.Alpha(size <= 32 ? 70 : 60, gauge.Accent)), new Rect(x, top, barW, height));
            if (gauge.Remaining is not { } remaining) continue;
            var h = (int)Math.Round(height * Math.Clamp(remaining, 0, 100) / 100.0);
            if (remaining > 0) h = Math.Max(1, h);
            if (h == 0) continue;
            var color = remaining <= 10 ? Look.Red : gauge.Accent;
            var fill = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(x, top - 1, RelativeUnit.Absolute),
                EndPoint = new RelativePoint(x, top + height + 1, RelativeUnit.Absolute),
                GradientStops = { new GradientStop(Look.Mix(color, Look.White, 0.3f), 0), new GradientStop(Look.Mix(color, Look.Rgb(0, 0, 0), 0.1f), 1) }
            };
            g.FillRectangle(fill, new Rect(x, top + height - h, barW, h));
            if (size > 32 && h > 2) g.FillRectangle(Look.Brush(Look.Alpha(120, Look.White)), new Rect(x, top + height - h, barW, Math.Max(1, size / 48)));
        }
    }

    /// <summary>The mark as a picture of <paramref name="size"/> pixels, for the tray and the window icon.</summary>
    public static RenderTargetBitmap Render(int size, IReadOnlyList<Gauge> gauges)
    {
        var bitmap = new RenderTargetBitmap(new PixelSize(size, size), new Vector(96, 96));
        using (var g = bitmap.CreateDrawingContext()) Draw(g, new Rect(0, 0, size, size), gauges);
        return bitmap;
    }

    /// <summary>The window that limits a tool first, as the tray of the Windows app reads it (MonitorContext.Tightest).</summary>
    public static double? Tightest(AgentStatus agent, DateTimeOffset now) => agent.Id == "antigravity" ? ModelChoice.Current(agent)?.RemainingPercent :
        agent.Quota.Windows.Where(w => w.Kind != WindowKind.Other && (w.ResetsAt is null || w.ResetsAt > now || w.ResetEstimated))
            .OrderBy(w => w.Waiting).ThenBy(w => w.RemainingPercent).Select(w => (double?)w.RemainingPercent).FirstOrDefault();

    public static IReadOnlyList<Gauge> Gauges(PanelModel model) =>
        model.Agents.Select(a => new Gauge(Look.Accent(a.Id), Tightest(a, model.Now))).ToList();
}

/// <summary>The tools' logos: the same files the Windows app embeds, linked by the project.</summary>
internal static class Images
{
    private static readonly Dictionary<string, Bitmap?> Logos = [];

    public static Bitmap? Logo(string id)
    {
        lock (Logos)
        {
            if (Logos.TryGetValue(id, out var cached)) return cached;
            Bitmap? logo = null;
            try
            {
                using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream($"logo.{id}.png");
                if (stream is not null)
                {
                    // The files are several hundred pixels wide and the tile is 38: kept at 4x, enough for a 200% screen.
                    using var full = new Bitmap(stream);
                    logo = full.PixelSize.Width > 160 ? full.CreateScaledBitmap(new PixelSize(152, 152), BitmapInterpolationMode.HighQuality) : new Bitmap(Resource($"logo.{id}.png")!);
                }
            }
            catch (Exception ex) when (ex is IOException or ArgumentException or InvalidOperationException or NotSupportedException) { logo = null; }
            return Logos[id] = logo;
        }
    }

    public static Stream? Resource(string name) => Assembly.GetExecutingAssembly().GetManifestResourceStream(name);

    public static string? Text(string name)
    {
        using var stream = Resource(name);
        if (stream is null) return null;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
