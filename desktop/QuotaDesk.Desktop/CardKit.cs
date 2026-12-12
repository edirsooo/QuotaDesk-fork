using Avalonia;
using Avalonia.Media;

namespace QuotaDesk.Desktop;

/// <summary>What a card that is not a quota card is told when it paints itself.</summary>
/// <param name="Now">The clock of the picture: every text and bar of the panel is computed with it.</param>
/// <param name="Hovered">The pointer is on this card.</param>
/// <param name="Pulse">
/// 0 to 1 while something animates the "working" halo; null when the panel is still. Zero while the panel's view draws
/// this card's halo apart (<see cref="ModuleCard.Halo"/>).
/// </param>
internal readonly record struct CardContext(DateTimeOffset Now, bool Hovered, double? Pulse);

/// <summary>
/// The pieces every card of the modern panel shares, with the Windows panel's numbers (MonitorForm / Theme with
/// Theme.Modern): frame, header (icon tile, title, "?", status line), rule, the raised box at the foot, the small
/// badge and a plain meter. The quota cards are drawn with these (<see cref="PanelPainter"/>), and so is any card a
/// module adds, so they cannot drift apart. Everything is in panel units (1 unit = 1 pixel at 100%).
/// </summary>
internal static class CardKit
{
    /// <summary>The card of the modern grid.</summary>
    public const double Width = 276, Height = 284;
    /// <summary>Everything under the header is drawn this much higher (Theme.BodyLift); see <see cref="Body"/>.</summary>
    public const double BodyLift = 12;
    /// <summary>The hairline under the header, from the card's top.</summary>
    public const double RuleY = 71;
    /// <summary>The body's rhythm by baseline, from the card's top and before the lift: title of the body, first and second info line.</summary>
    public const double TitleBaseline = 105, InfoBaseline = 191, InfoStep = 22;
    /// <summary>Left and right edge of the body's text, from the card's sides.</summary>
    public const double Inset = 20;

    public static readonly Color Line = Look.Edge;
    public static readonly Color LabelInk = Look.Rgb(209, 221, 240);
    public static readonly Color SoftInk = Look.Rgb(204, 216, 237);
    public static readonly Color FooterLabelInk = Look.Rgb(190, 200, 222);
    public static readonly Color TitleInk = Look.Rgb(244, 246, 250);

    /// <summary>Half a pixel of the screen, in panel units: where GDI+ centres a pen, so 1-pixel lines stay sharp.</summary>
    [ThreadStatic] private static double _h;

    /// <summary>Called once before painting at a scale (the panel does it; a picture painted apart must do it too).</summary>
    public static void Begin(double scale) => _h = 0.5 / Math.Max(0.25, scale);

    public static double Half => _h;

    // ---------------------------------------------------------------- pieces that follow GDI+'s pen placement

    public static void Stroke(DrawingContext g, Rect r, double radius, IPen pen) =>
        g.DrawRectangle(null, pen, Look.Rounded(r.Translate(new Vector(_h, _h)), radius));

    public static void Fill(DrawingContext g, Rect r, double radius, Color color) =>
        g.DrawRectangle(Look.Brush(color), null, Look.Rounded(r, radius));

    public static void Segment(DrawingContext g, IPen pen, double x1, double y1, double x2, double y2) =>
        g.DrawLine(pen, new Point(x1 + _h, y1 + _h), new Point(x2 + _h, y2 + _h));

    // ---------------------------------------------------------------- frame and header

    /// <summary>The frame every card shares: a quiet surface with a hairline, and the card's colour as a short bar on top.</summary>
    public static void Frame(DrawingContext g, Rect r, Color accent, bool hovered)
    {
        Fill(g, r, 14, hovered ? Look.Raised : Look.Card);
        Stroke(g, r, 14, Look.Pen(hovered ? Look.Alpha(150, accent) : Look.Edge, 1));
        Segment(g, Look.Pen(accent, 3, PenLineCap.Round), r.X + 20, r.Y + 1.5, r.X + 56, r.Y + 1.5);
    }

    /// <summary>Where the 44-unit icon tile of a card goes.</summary>
    public static Rect IconRect(Rect card) => new(card.X + 18, card.Y + 20, 44, 44);

    /// <summary>The light rounded tile the tools' logos sit on. Returns the room inside it for a picture.</summary>
    public static Rect IconTile(DrawingContext g, Rect box)
    {
        g.DrawRectangle(Look.Brush(Look.Rgb(248, 248, 248)), null, Look.Rounded(box, 9));
        return box.Deflate(3);
    }

    /// <summary>Title, with the "?" right after it (the title gives way when the card is narrow).</summary>
    public static void Title(DrawingContext g, Rect r, string name)
    {
        const double infoSize = 17, infoGap = 8;
        var room = r.Width - 92 - infoSize - infoGap;
        Look.OnBaseline(g, name, 23, true, TitleInk, r.X + 74, Look.CentredBaseline(r.Y + 12, 36, 23), room);
        var info = new Rect(r.X + 74 + Math.Min(Look.Width(name, 23, true), room) + infoGap, r.Y + 17 + (26 - infoSize) / 2 + 1, infoSize, infoSize);
        var infoInk = Look.Rgb(120, 132, 160);
        g.DrawEllipse(null, Look.Pen(infoInk, 1.5), new Rect(info.X + 0.75 + _h, info.Y + 0.75 + _h, info.Width - 1.5, info.Height - 1.5));
        Look.OnBaselineCentre(g, "?", 12, true, infoInk, info.X + info.Width / 2, Look.CentredBaseline(info.Y + 0.5, info.Height, 12));
    }

    /// <summary>Where the status line of a card goes.</summary>
    public static Rect StatusRect(Rect card) => new(card.X + 74, card.Y + 43, card.Width - 92, 22);

    /// <summary>The halo around the dot of a status line.</summary>
    public static Rect HaloRect(Rect status) => new(status.X, status.Y + 4, 14, 14);

    /// <summary>
    /// The status line: a dot in <paramref name="dot"/> and the text. While <paramref name="working"/>, a halo around
    /// the dot: still when <paramref name="pulse"/> is null (as the panel has always drawn it here), otherwise as strong
    /// as the pulse says (Theme.PaintCardStatus: alpha 85 × pulse).
    /// </summary>
    public static void Status(DrawingContext g, Rect area, string text, Color accent, Color dot, bool working, double? pulse)
    {
        if (working)
        {
            var alpha = pulse is { } p ? (int)(85 * Math.Clamp(p, 0, 1)) : 60;
            if (alpha > 0) g.DrawEllipse(Look.Brush(Look.Alpha(alpha, dot)), null, HaloRect(area));
        }
        g.DrawEllipse(Look.Brush(dot), null, new Rect(area.X + 3, area.Y + 7, 8, 8));
        Look.OnBaseline(g, text, 14.5, true, Look.Mix(accent, Look.Text, 0.52f), area.X + 18, Look.CentredBaseline(area.Y, area.Height, 14.5), area.Width - 18);
    }

    /// <summary>The hairline that closes the header.</summary>
    public static void Rule(DrawingContext g, Rect r) =>
        Segment(g, Look.Pen(Line, 1), r.X + 18, r.Y + RuleY, r.Right - 18, r.Y + RuleY);

    /// <summary>
    /// The whole header of a card that is not a quota card: tile (with what <paramref name="icon"/> draws in it), title,
    /// status line and rule. The frame is already there when a card paints itself.
    /// </summary>
    public static void Header(DrawingContext g, Rect r, string name, Color accent, string status, Color dot, bool working, double? pulse,
        Action<DrawingContext, Rect>? icon = null)
    {
        var inside = IconTile(g, IconRect(r));
        icon?.Invoke(g, inside);
        Title(g, r, name);
        Status(g, StatusRect(r), status, accent, dot, working, pulse);
        Rule(g, r);
    }

    /// <summary>Everything under the header is drawn inside this: <c>using (CardKit.Body(g)) { … }</c>, 12 units higher.</summary>
    public static IDisposable Body(DrawingContext g) => g.PushTransform(Matrix.CreateTranslation(0, -BodyLift));

    // ---------------------------------------------------------------- body pieces

    /// <summary>The box at the foot of every card (RENOVA EM), from the card's rectangle; inside <see cref="Body"/>.</summary>
    public static Rect FooterRect(Rect card) => new(card.X + 16, card.Y + FooterTop, card.Width - 32, 58);

    /// <summary>Top of the box at the foot, from the card's top; inside <see cref="Body"/>.</summary>
    public const double FooterTop = 226;

    /// <summary>The raised surface of the box at the foot.</summary>
    public static void FooterBox(DrawingContext g, Rect box)
    {
        Fill(g, box, 10, Look.Raised);
        Stroke(g, box, 10, Look.Pen(Look.Edge, 1));
    }

    /// <summary>The small rounded label ("FOLGA 6", "LIVRE"), its right edge at <paramref name="right"/>. Returns its width.</summary>
    public static double Badge(DrawingContext g, string text, double size, Color accent, double right, double y)
    {
        var w = Math.Min(220, Math.Ceiling(Look.Width(text, size, true)) + 16);
        const double h = 19;
        var rect = new Rect(right - w, y, w, h);
        Fill(g, rect, 5.5, Look.Alpha(30, accent));
        Stroke(g, rect, 5.5, Look.Pen(Look.Alpha(115, accent), 1.2));
        Look.OnBaseline(g, text, size, true, Look.Mix(accent, Look.White, 0.25f), rect.X + 7, Look.CentredBaseline(y + 0.5, h - 1, size), Math.Max(10, w - 12));
        return w;
    }

    /// <summary>A plain meter: a rounded track and how much of it is taken, in one colour (0 to 100).</summary>
    public static void Meter(DrawingContext g, Rect bar, double percent, Color fill)
    {
        var track = Look.Rounded(bar, bar.Height / 2);
        g.DrawRectangle(Look.Brush(Look.Rgb(35, 45, 65)), null, track);
        var part = Math.Clamp(percent, 0, 100);
        if (part <= 0) return;
        using (g.PushClip(track))
            g.FillRectangle(Look.Brush(fill), new Rect(bar.X, bar.Y, bar.Width * part / 100.0, bar.Height));
    }
}
