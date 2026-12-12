using System.Globalization;
using AIUsageMonitor;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Immutable;

namespace QuotaDesk.Desktop;

/// <summary>
/// The colours, sizes and type of the Windows app's modern panel (Theme.cs with Theme.Modern on), kept value by value.
/// What changes is the face: there is no Segoe UI outside Windows, so the bundled Inter (OFL) is used, a little smaller
/// (<see cref="FontScale"/>) because its letters are wider and taller for the same size.
/// </summary>
internal static class Look
{
    public static Color Rgb(int r, int g, int b) => Color.FromRgb((byte)r, (byte)g, (byte)b);
    public static Color Alpha(int a, Color c) => Color.FromArgb((byte)a, c.R, c.G, c.B);

    public static readonly Color Bg = Rgb(21, 22, 24);
    public static readonly Color Card = Rgb(29, 31, 34);
    public static readonly Color Raised = Rgb(38, 41, 45);
    public static readonly Color Edge = Rgb(54, 58, 64);
    public static readonly Color Ink = Rgb(241, 240, 238);
    public static readonly Color Dim = Rgb(169, 173, 180);

    public static readonly Color Amber = Rgb(255, 190, 70);
    public static readonly Color Red = Rgb(255, 72, 110);
    public static readonly Color Green = Rgb(60, 255, 170);
    public static readonly Color Blue = Rgb(30, 146, 255);
    public static readonly Color Orange = Rgb(255, 108, 28);
    public static readonly Color Purple = Rgb(157, 92, 255);
    public static readonly Color White = Rgb(255, 255, 255);

    // The office's navy-tinted greys as the modern panel shows them (Theme.Skin).
    public static readonly Color Text = Skin(Rgb(234, 238, 255));
    public static readonly Color TextDim = Skin(Rgb(152, 160, 196));
    public static readonly Color TextFaint = Skin(Rgb(104, 110, 150));

    public static Color Skin(Color c)
    {
        int r = c.R, g = c.G, b = c.B;
        var max = Math.Max(r, Math.Max(g, b));
        var min = Math.Min(r, Math.Min(g, b));
        if (max - min >= 70 || b < r) return c;
        var l = 0.2126f * r + 0.7152f * g + 0.0722f * b;
        if (l < 60) l = l * 0.75f + 12;
        var v = (int)Math.Round(Math.Clamp(l, 0, 255));
        return Color.FromArgb(c.A, (byte)Math.Min(255, v + 1), (byte)v, (byte)Math.Max(0, v - 1));
    }

    public static Color Mix(Color a, Color b, float t) => Color.FromArgb(
        (byte)(int)(a.A + (b.A - a.A) * t), (byte)(int)(a.R + (b.R - a.R) * t), (byte)(int)(a.G + (b.G - a.G) * t), (byte)(int)(a.B + (b.B - a.B) * t));

    public static Color Accent(string id) => id switch
    {
        "claude" => Orange,
        "codex" => Blue,
        "antigravity" => Rgb(52, 168, 83),
        _ => Purple
    };

    /// <summary>Pace colour: green with slack, amber slightly ahead of the even pace, red well ahead (Theme.PaceColor).</summary>
    public static Color PaceColor(double delta) => delta > 10 ? Red : delta > 3 ? Amber : Green;

    /// <summary>The same rule and words as Theme.PaceLabel in the Windows app.</summary>
    public static string PaceLabel(double delta) =>
        delta > 3 ? $"ACIMA +{delta:0}" : delta < -3 ? $"FOLGA {-delta:0}" : "NO RITMO";

    public static bool Spent(LimitWindow? w, double delta) => w is { UsedUp: true, Waiting: false, Unavailable: false } && delta <= 3;
    public static string PaceText(LimitWindow? w, double delta) => Spent(w, delta) ? "ESGOTADO" : PaceLabel(delta);
    public static Color PaceTint(LimitWindow? w, double delta) => Spent(w, delta) ? Red : PaceColor(delta);

    // ---------------------------------------------------------------- brushes and pens

    private static readonly Dictionary<uint, IImmutableSolidColorBrush> Brushes = [];
    private static readonly Dictionary<(uint, double, PenLineCap), IPen> Pens = [];

    public static IBrush Brush(Color c)
    {
        var key = c.ToUInt32();
        lock (Brushes)
        {
            if (!Brushes.TryGetValue(key, out var brush)) Brushes[key] = brush = new ImmutableSolidColorBrush(c);
            return brush;
        }
    }

    public static IPen Pen(Color c, double width, PenLineCap cap = PenLineCap.Flat)
    {
        var key = (c.ToUInt32(), width, cap);
        lock (Pens)
        {
            if (!Pens.TryGetValue(key, out var pen)) Pens[key] = pen = new ImmutablePen(new ImmutableSolidColorBrush(c), width, null, cap, PenLineJoin.Round);
            return pen;
        }
    }

    // ---------------------------------------------------------------- type

    /// <summary>The bundled Inter (package Avalonia.Fonts.Inter, SIL Open Font License), the same on every system.</summary>
    public const string FamilyName = "fonts:Inter#Inter";

    /// <summary>
    /// Inter beside Segoe UI at the same size is about 6% wider and its small letters taller. With this factor the widths
    /// of the panel's lines land within a pixel or two of the Windows ones, so nothing in the layout had to move.
    /// </summary>
    public const double FontScale = 0.94;

    private static readonly FontFamily Family = new(FamilyName);
    public static readonly Typeface Regular = new(Family, FontStyle.Normal, FontWeight.Normal);
    // The Windows panel's strong face is Segoe UI Semibold, which is lighter than Inter SemiBold: Inter Medium is the
    // one that looks like it.
    public static readonly Typeface Strong = new(Family, FontStyle.Normal, FontWeight.Medium);
    private static readonly CultureInfo Pt = CultureInfo.GetCultureInfo("pt-BR");

    // Segoe UI's own proportions: where the Windows panel centres a line in a box, the baseline lands here.
    private const double SegoeAscent = 2210.0 / 2048, SegoeLine = 2724.0 / 2048;

    /// <summary>The baseline of a line of <paramref name="size"/> centred in a box, as the Windows panel draws it.</summary>
    public static double CentredBaseline(double top, double height, double size) => top + (height - SegoeLine * size) / 2 + SegoeAscent * size;

    public static FormattedText Line(string text, double size, bool bold, Color color) =>
        new(text, Pt, FlowDirection.LeftToRight, bold ? Strong : Regular, size * FontScale, Brush(color));

    public static double Width(string text, double size, bool bold) =>
        text.Length == 0 ? 0 : Line(text, size, bold, White).WidthIncludingTrailingWhitespace;

    /// <summary>Text whose baseline sits at <paramref name="baseline"/>, trimmed with "…" to <paramref name="width"/> when given.</summary>
    public static void OnBaseline(DrawingContext g, string text, double size, bool bold, Color color, double x, double baseline, double? width = null)
    {
        if (text.Length == 0) return;
        var line = Line(text, size, bold, color);
        if (width is { } w && line.WidthIncludingTrailingWhitespace > w)
        {
            line.MaxTextWidth = Math.Max(1, w);
            line.MaxLineCount = 1;
            line.Trimming = TextTrimming.CharacterEllipsis;
        }
        g.DrawText(line, new Point(x, baseline - line.Baseline));
    }

    public static void OnBaselineRight(DrawingContext g, string text, double size, bool bold, Color color, double right, double baseline) =>
        OnBaseline(g, text, size, bold, color, right - Width(text, size, bold), baseline);

    public static void OnBaselineCentre(DrawingContext g, string text, double size, bool bold, Color color, double centre, double baseline) =>
        OnBaseline(g, text, size, bold, color, centre - Width(text, size, bold) / 2, baseline);

    /// <summary>The rounded box of the Windows panel: the radius never passes half of the smaller side.</summary>
    public static RoundedRect Rounded(Rect r, double radius) => new(r, Math.Max(0, Math.Min(radius, Math.Min(r.Width, r.Height) / 2)));
}
