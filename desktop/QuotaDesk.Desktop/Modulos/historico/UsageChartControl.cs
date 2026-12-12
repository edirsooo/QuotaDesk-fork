using AIUsageMonitor;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.Immutable;

namespace QuotaDesk.Desktop.Modulos.Historico;

/// <summary>
/// Skia-drawn time-series chart for AI quota usage (0–100%), with Y/X axes, a dashed 95% target line, smooth curves
/// broken at renewals (drops >= 15 pp or Antigravity group changes), soft vertical gradient fill and end-value dots.
/// </summary>
internal sealed class UsageChartControl : Control
{
    private const double LeftMargin = 46;
    private const double RightMargin = 16;
    private const double TopMargin = 12;
    private const double BottomMargin = 26;

    private static readonly int[] GridLevels = [0, 25, 50, 75, 100];
    private static readonly IPen TargetPen = new ImmutablePen(new ImmutableSolidColorBrush(Look.Alpha(165, Look.Green)), 1.3, new ImmutableDashStyle([5, 4], 0));

    private HistorySnapshot? _snapshot;
    private bool _loading;

    // Shapes of the series, kept until the readings or the size change: the toolkit keeps the widened stroke inside the
    // geometry, so a rebuild on DPI change reuses them without walking the points again.
    private readonly List<SeriesShape> _shapes = [];
    // The labels of the axes, kept too: laying out their text again was a third of the frame.
    private readonly Dictionary<string, FormattedText> _labels = new(StringComparer.Ordinal);
    private HistorySnapshot? _shapesOf;
    private Rect _shapesPlot;

    // Static chart rasterized once at exact device pixels (Bounds * RenderScaling): scrolling, hovering or editing
    // prices repaints in < 1 ms instead of rasterizing three full-plot gradients and 40+ Bezier curves every frame.
    private RenderTargetBitmap? _cache;
    private HistorySnapshot? _cacheSnapshot;
    private bool _cacheLoading;
    private Size _cacheSize;
    private double _cacheScale;

    private sealed record SeriesShape(Color Accent, IBrush Fill, IReadOnlyList<StreamGeometry> Lines, StreamGeometry Area, StreamGeometry? Loose, Point? End, int Points);

    /// <summary>Self-test observability: points left in the shapes of the last frame.</summary>
    internal int LastPaintedPoints => _shapes.Sum(s => s.Points);

    /// <summary>Self-test observability: how many times the shapes were built.</summary>
    internal int ShapeBuilds { get; private set; }

    /// <summary>Self-test observability: how many times the cached raster frame was built.</summary>
    internal int CacheBuilds { get; private set; }

    public UsageChartControl()
    {
        Height = 204;
        ClipToBounds = true;
        DetachedFromVisualTree += (_, _) => ClearCache();
    }

    public void Update(HistorySnapshot? snapshot, bool loading)
    {
        _snapshot = snapshot;
        _loading = loading;
        _labels.Clear();
        ClearCache();
        InvalidateVisual();
    }

    /// <summary>Self-test: the next frame draws the chart again instead of copying the kept picture.</summary>
    internal void ClearCacheForTests() => ClearCache();

    private void ClearCache()
    {
        _cache?.Dispose();
        _cache = null;
        _cacheSnapshot = null;
        _cacheSize = default;
        _cacheScale = 0;
    }

    public override void Render(DrawingContext g)
    {
        var bounds = new Rect(0, 0, Bounds.Width, Bounds.Height);
        if (bounds.Width < LeftMargin + RightMargin + 40 || bounds.Height < TopMargin + BottomMargin + 40) return;

        var scale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 0;
        if (scale > 0)
        {
            EnsureCache(bounds, scale);
            if (_cache is { } cached)
            {
                using (g.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = BitmapInterpolationMode.None }))
                    g.DrawImage(cached, new Rect(0, 0, cached.Size.Width, cached.Size.Height), bounds);
                return;
            }
        }

        PaintContent(g, bounds);
    }

    private void EnsureCache(Rect bounds, double scale)
    {
        if (_cache is not null &&
            ReferenceEquals(_cacheSnapshot, _snapshot) &&
            _cacheLoading == _loading &&
            _cacheSize == bounds.Size &&
            Math.Abs(_cacheScale - scale) < 1e-3)
            return;

        ClearCache();
        var pxWidth = Math.Max(1, (int)Math.Round(bounds.Width * scale));
        var pxHeight = Math.Max(1, (int)Math.Round(bounds.Height * scale));
        var bitmap = new RenderTargetBitmap(new PixelSize(pxWidth, pxHeight), new Vector(96, 96));
        using (var cg = bitmap.CreateDrawingContext())
        using (cg.PushTransform(Matrix.CreateScale(scale, scale)))
            PaintContent(cg, bounds);

        _cache = bitmap;
        _cacheSnapshot = _snapshot;
        _cacheLoading = _loading;
        _cacheSize = bounds.Size;
        _cacheScale = scale;
        CacheBuilds++;
    }

    private void PaintContent(DrawingContext g, Rect bounds)
    {
        var plot = new Rect(
            LeftMargin,
            TopMargin,
            bounds.Width - LeftMargin - RightMargin,
            bounds.Height - TopMargin - BottomMargin);

        if (_snapshot is null)
        {
            PaintGridOnly(g, plot);
            PaintCentredMessage(g, plot, _loading ? "Carregando o histórico…" : "Sem leituras para exibir.", null);
            return;
        }

        PaintAxes(g, plot, _snapshot);
        PaintTargetLine(g, plot);

        if (!_snapshot.HasAnyPoints)
        {
            PaintCentredMessage(
                g,
                plot,
                "Nenhuma leitura registrada neste período.",
                "O histórico é gravado automaticamente enquanto o QuotaDesk acompanha as cotas.");
            return;
        }

        if (!ReferenceEquals(_shapesOf, _snapshot) || _shapesPlot != plot) BuildShapes(_snapshot, plot);
        foreach (var shape in _shapes) PaintShape(g, shape);
    }

    private void BuildShapes(HistorySnapshot snapshot, Rect plot)
    {
        _shapes.Clear();
        _shapesOf = snapshot;
        _shapesPlot = plot;
        ShapeBuilds++;
        var spanSeconds = Math.Max(1.0, (snapshot.To - snapshot.From).TotalSeconds);
        foreach (var series in snapshot.Series)
            if (series.Points.Count > 0)
                _shapes.Add(BuildShape(plot, series.Points, snapshot.From, spanSeconds, SeriesColor(series.Key)));
    }

    internal static Color SeriesColor(string key)
    {
        var colon = key.IndexOf(':');
        var who = colon > 0 ? key[..colon] : key;
        return Look.Accent(who);
    }

    private void PaintGridOnly(DrawingContext g, Rect plot)
    {
        var gridPen = Look.Pen(Look.Alpha(95, Look.Edge), 1);
        var axisPen = Look.Pen(Look.Edge, 1);
        foreach (var v in GridLevels)
        {
            var y = YOf(plot, v);
            g.DrawLine(v == 0 ? axisPen : gridPen, new Point(plot.Left, y), new Point(plot.Right, y));
            var label = Label($"{v}%");
            g.DrawText(label, new Point(plot.Left - 8 - label.WidthIncludingTrailingWhitespace, y + 4 - label.Baseline));
        }
    }

    private void PaintAxes(DrawingContext g, Rect plot, HistorySnapshot snapshot)
    {
        PaintGridOnly(g, plot);

        var days = snapshot.Days;
        if (days.Count == 0) return;
        var step = HistoryPeriod.TickStep(days.Count);
        var gridPen = Look.Pen(Look.Alpha(70, Look.Edge), 1);
        var spanSeconds = Math.Max(1.0, (snapshot.To - snapshot.From).TotalSeconds);
        var lastLabelRight = double.NegativeInfinity;

        for (var i = 0; i < days.Count; i += step)
        {
            var day = days[i];
            var at = new DateTimeOffset(day.Year, day.Month, day.Day, 0, 0, 0, snapshot.From.Offset);
            var x = XOf(plot, at, snapshot.From, spanSeconds);
            g.DrawLine(gridPen, new Point(x, plot.Top), new Point(x, plot.Bottom));

            var label = Label(HistoryFormat.TickDate(day, days.Count));
            var width = label.WidthIncludingTrailingWhitespace;
            var drawX = Math.Clamp(x, plot.Left, Math.Max(plot.Left, plot.Right - width));
            if (drawX < lastLabelRight + 8) continue;
            g.DrawText(label, new Point(drawX, plot.Bottom + 18 - label.Baseline));
            lastLabelRight = drawX + width;
        }
    }

    private FormattedText Label(string text)
    {
        if (!_labels.TryGetValue(text, out var label)) _labels[text] = label = Look.Line(text, 11.5, false, Look.Dim);
        return label;
    }

    private static void PaintTargetLine(DrawingContext g, Rect plot)
    {
        var y = YOf(plot, 95);
        g.DrawLine(TargetPen, new Point(plot.Left, y), new Point(plot.Right, y));
    }

    private static void PaintCentredMessage(DrawingContext g, Rect plot, string title, string? subtitle)
    {
        var centreX = plot.X + plot.Width / 2;
        var centreY = plot.Y + plot.Height / 2;
        Look.OnBaselineCentre(g, title, 13.5, true, Look.Dim, centreX, subtitle is null ? centreY + 4 : centreY - 4);
        if (subtitle is not null)
            Look.OnBaselineCentre(g, subtitle, 12, false, Look.Alpha(190, Look.Dim), centreX, centreY + 18);
    }

    /// <summary>One gradient for the whole plot, as in HistoryForm (Windows), so every cycle of a series shares one area shape.</summary>
    private static IBrush AreaFill(Rect plot, Color accent) => new LinearGradientBrush
    {
        StartPoint = new RelativePoint(0, plot.Top, RelativeUnit.Absolute),
        EndPoint = new RelativePoint(0, plot.Bottom, RelativeUnit.Absolute),
        GradientStops = [new GradientStop(Look.Alpha(62, accent), 0), new GradientStop(Look.Alpha(0, accent), 1)]
    }.ToImmutable();

    private static void PaintShape(DrawingContext g, SeriesShape shape)
    {
        // Hard edges under the line, which covers them: smoothing the edge of this big gradient was most of the frame.
        using (g.PushRenderOptions(new RenderOptions { EdgeMode = EdgeMode.Aliased }))
            g.DrawGeometry(shape.Fill, null, shape.Area);
        var stroke = Look.Pen(shape.Accent, 2.3, PenLineCap.Round);
        foreach (var line in shape.Lines) g.DrawGeometry(null, stroke, line);
        // Single-point cycle (e.g. a 5-hour window viewed over 90 days): a subtle marker so the peak stays visible.
        if (shape.Loose is { } dots)
            g.DrawGeometry(Look.Brush(Look.Alpha(180, shape.Accent)), null, dots);
        if (shape.End is { } end)
            g.DrawEllipse(Look.Brush(shape.Accent), Look.Pen(Look.Card, 2.0), end, 4.5, 4.5);
    }

    private static SeriesShape BuildShape(Rect plot, IReadOnlyList<UsageHistory.Point> points, DateTimeOffset from, double spanSeconds, Color accent)
    {
        var lines = new List<StreamGeometry>();
        var area = new StreamGeometry();
        var loose = new List<Point>();
        var run = new List<Point>(128);
        Point? lastDrawn = null;
        var painted = 0;

        using (var ac = area.Open())
        {
            void Flush()
            {
                if (run.Count == 0) return;
                lastDrawn = run[^1];
                if (run.Count == 1) loose.Add(run[0]);
                else
                {
                    var kept = Simplify(run, 0.2);
                    painted += kept.Count;
                    AddSmooth(lines, ac, kept, plot);
                }
                run.Clear();
            }

            double prevUsed = 0;
            string? prevGroup = null;
            for (var i = 0; i < points.Count; i++)
            {
                var p = points[i];
                var used = p.Used!.Value;
                var x = XOf(plot, p.At, from, spanSeconds);
                var y = YOf(plot, used);

                // A renewal drop (>= 15 pp) or a switch of Antigravity group starts a separate run.
                if (i > 0 && (prevUsed - used >= 15 || !string.Equals(prevGroup, p.Group, StringComparison.Ordinal)))
                    Flush();

                // Merge points closer than 4 logical px to avoid staircase jitter on long periods.
                if (run.Count > 0 && x - run[^1].X < 4.0)
                    run[^1] = new Point(run[^1].X, y);
                else
                    run.Add(new Point(x, y));

                prevUsed = used;
                prevGroup = p.Group;
            }
            Flush();
        }
        return new SeriesShape(accent, AreaFill(plot, accent), lines, area, Dots(loose, 2.0), lastDrawn, painted + loose.Count);
    }

    /// <summary>All the markers in one shape: hundreds of separate circles cost more than the lines.</summary>
    private static StreamGeometry? Dots(List<Point> centres, double radius)
    {
        if (centres.Count == 0) return null;
        var dots = new StreamGeometry();
        using var c = dots.Open();
        c.SetFillRule(FillRule.NonZero);
        var size = new Size(radius, radius);
        foreach (var p in centres)
        {
            c.BeginFigure(p.WithX(p.X - radius), isFilled: true);
            c.ArcTo(p.WithX(p.X + radius), size, 0, false, SweepDirection.Clockwise);
            c.ArcTo(p.WithX(p.X - radius), size, 0, false, SweepDirection.Clockwise);
            c.EndFigure(isClosed: true);
        }
        return dots;
    }

    /// <summary>Drops the points that deviate less than <paramref name="tolerance"/> px from the line (Ramer-Douglas-Peucker): invisible, and far less to paint.</summary>
    internal static List<Point> Simplify(List<Point> points, double tolerance)
    {
        var keep = new bool[points.Count];
        keep[0] = keep[^1] = true;
        var pending = new Stack<(int First, int Last)>();
        pending.Push((0, points.Count - 1));
        while (pending.TryPop(out var part))
        {
            var (a, b) = (points[part.First], points[part.Last]);
            double dx = b.X - a.X, dy = b.Y - a.Y, length = Math.Max(1e-9, Math.Sqrt(dx * dx + dy * dy)), far = tolerance;
            var at = -1;
            for (var i = part.First + 1; i < part.Last; i++)
            {
                var off = Math.Abs(dy * (points[i].X - a.X) - dx * (points[i].Y - a.Y)) / length;
                if (off > far) (far, at) = (off, i);
            }
            if (at < 0) continue;
            keep[at] = true;
            pending.Push((part.First, at));
            pending.Push((at, part.Last));
        }
        return points.Where((_, i) => keep[i]).ToList();
    }

    private static void AddSmooth(List<StreamGeometry> lines, StreamGeometryContext ac, List<Point> pts, Rect plot)
    {
        // Cut in short pieces, joined by their round caps: Skia paints one long complex stroke much slower than many short ones.
        const int piece = 12;
        StreamGeometryContext? lc = null;
        ac.BeginFigure(pts[0], isFilled: true);

        const double tension = 0.22;
        for (var i = 0; i < pts.Count - 1; i++)
        {
            var p0 = i > 0 ? pts[i - 1] : pts[i];
            var p1 = pts[i];
            var p2 = pts[i + 1];
            var p3 = i + 2 < pts.Count ? pts[i + 2] : pts[i + 1];

            // The handles follow the slope at each end, sized by this segment: the points are unevenly spaced after Simplify.
            var reach = (p2.X - p1.X) * tension;
            var cp1 = new Point(p1.X + reach, Math.Clamp(p1.Y + Slope(p0, p2) * reach, plot.Top, plot.Bottom));
            var cp2 = new Point(p2.X - reach, Math.Clamp(p2.Y - Slope(p1, p3) * reach, plot.Top, plot.Bottom));
            if (i % piece == 0)
            {
                lc?.Dispose();
                var line = new StreamGeometry();
                lines.Add(line);
                lc = line.Open();
                lc.BeginFigure(p1, isFilled: false);
            }
            lc!.CubicBezierTo(cp1, cp2, p2);
            ac.CubicBezierTo(cp1, cp2, p2);
        }

        lc?.Dispose();
        ac.LineTo(new Point(pts[^1].X, plot.Bottom));
        ac.LineTo(new Point(pts[0].X, plot.Bottom));
        ac.EndFigure(isClosed: true);

        static double Slope(Point a, Point b) => b.X - a.X < 1e-6 ? 0 : (b.Y - a.Y) / (b.X - a.X);
    }

    private static double XOf(Rect plot, DateTimeOffset at, DateTimeOffset from, double spanSeconds)
    {
        var ratio = Math.Clamp((at - from).TotalSeconds / spanSeconds, 0, 1);
        return plot.Left + ratio * plot.Width;
    }

    private static double YOf(Rect plot, double value)
    {
        var ratio = Math.Clamp(value / 100.0, 0, 1);
        return plot.Bottom - ratio * plot.Height;
    }
}
