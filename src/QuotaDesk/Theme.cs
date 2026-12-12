using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;

namespace AIUsageMonitor;

internal static class Theme
{
    public static Color Bg => Modern ? ModernBg : Color.FromArgb(9, 10, 20);
    public static Color BgTop => Modern ? ModernCard : Color.FromArgb(16, 14, 34);
    public static Color Panel => Modern ? ModernCard : Color.FromArgb(17, 19, 36);
    public static Color PanelEdge => Modern ? ModernEdge : Color.FromArgb(40, 44, 78);
    public static Color Track => Modern ? ModernRaised : Color.FromArgb(30, 33, 60);
    public static Color Text => Modern ? ModernText : Color.FromArgb(234, 238, 255);
    public static Color TextDim => Modern ? ModernDim : Color.FromArgb(152, 160, 196);
    public static Color TextFaint => Modern ? ModernDim : Color.FromArgb(144, 153, 182);
    public static Color Cyan => Modern ? ModernAccent : Color.FromArgb(0, 229, 255);
    public static readonly Color Purple = Color.FromArgb(157, 92, 255);
    public static readonly Color Magenta = Color.FromArgb(255, 46, 196);
    public static readonly Color Amber = Color.FromArgb(255, 190, 70);
    public static readonly Color Red = Color.FromArgb(255, 72, 110);
    public static readonly Color Green = Color.FromArgb(60, 255, 170);
    public static readonly Color Blue = Color.FromArgb(30, 146, 255);
    public static readonly Color Orange = Color.FromArgb(255, 108, 28);
    public static readonly Color VoxelCard = Color.FromArgb(5, 10, 16);
    public static Color Card => Modern ? ModernCard : VoxelCard;

    /// <summary>
    /// In the modern panel the
    /// office's navy-tinted greys (low chroma, blue cast) turn into neutral greys of the same lightness, the darkest a
    /// little lifted toward the modern surfaces. Saturated colours (each tool's accent, alerts) pass unchanged.
    /// </summary>
    public static Color Skin(Color c)
    {
        if (!Modern) return c;
        int r = c.R, g = c.G, b = c.B;
        var max = Math.Max(r, Math.Max(g, b));
        var min = Math.Min(r, Math.Min(g, b));
        if (max - min >= 70 || b < r) return c;
        var l = 0.2126f * r + 0.7152f * g + 0.0722f * b;
        if (l < 60) l = l * 0.75f + 12;
        // Legacy secondary surfaces use navy shades. Map them to the chosen background,
        // keeping opacity, semantic colours, light text and intermediate separators distinct.
        if (l < 60)
            return Color.FromArgb(c.A, l < 23 ? ModernBg : l < 32 ? ModernCard : l < 42 ? ModernRaised : ModernEdge);
        var v = (int)Math.Round(Math.Clamp(l, 0, 255));
        return Color.FromArgb(c.A, v, v, v);
    }

    public static bool Modern { get; set; }
    public static ModernPalette Palette { get; private set; } = ModernPalette.Create(null, null);
    public static void Configure(AppSettings settings) =>
        Palette = ModernPalette.Create(settings.ModernBackground, settings.ModernAccent);
    public static Color ModernBg => Palette.Background;
    public static Color ModernCard => Palette.Card;
    public static Color ModernRaised => Palette.Raised;
    public static Color ModernEdge => Palette.Edge;
    public static Color ModernAccent => Palette.Accent;
    public static Color ModernSelected => Mix(ModernCard, ModernAccent, .13f);
    public static readonly Color ModernText = Color.FromArgb(241, 240, 238);
    public static readonly Color ModernDim = Color.FromArgb(186, 190, 197);

    /// <summary>
    /// Modern panel: the header keeps its place, its rule moves up to
    /// <see cref="CardRuleY"/> and everything under it is drawn this much higher, so each card is 12 units shorter.
    /// </summary>
    public static float BodyLift => Modern ? 12 : 0;
    public static float CardRuleY => Modern ? 71 : 79;
    /// <summary>The card's box as its body is drawn: <see cref="BodyLift"/> higher.</summary>
    public static RectangleF Lifted(RectangleF card) => new(card.X, card.Y - BodyLift, card.Width, card.Height);

    /// <summary>Modern panel: the box at the bottom of every card (RENOVA EM, lembrete, tarefa) as a raised surface.</summary>
    public static bool PaintModernFooterBox(Graphics g, RectangleF box, Color? alert = null)
    {
        if (!Modern) return false;
        using var path = Rounded(box, 10);
        using (var fill = new SolidBrush(ModernRaised)) g.FillPath(fill, path);
        using (var edge = new Pen(alert is { } a ? Color.FromArgb(170, a) : ModernEdge, 1f)) g.DrawPath(edge, path);
        return true;
    }

    /// <summary>The frame every card shares: neon edge in the office, a quiet surface with a hairline in the modern panel.</summary>
    public static void PaintCardFrame(Graphics g, RectangleF r, Color accent, bool hovered)
    {
        using var path = Rounded(r, Modern ? 14 : 12);
        if (Modern)
        {
            using (var fill = new SolidBrush(hovered ? ModernRaised : ModernCard)) g.FillPath(fill, path);
            using (var edge = new Pen(hovered ? Color.FromArgb(150, accent) : ModernEdge, 1f)) g.DrawPath(edge, path);
            // The tool's colour stays, discreet: a short bar on the top edge.
            using var mark = new Pen(accent, 3f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            g.DrawLine(mark, r.X + 20, r.Y + 1.5f, r.X + 56, r.Y + 1.5f);
            return;
        }
        using (var fill = new SolidBrush(VoxelCard)) g.FillPath(fill, path);
        using (var glow = new Pen(Color.FromArgb(hovered ? 70 : 36, accent), 8f)) g.DrawPath(glow, path);
        using (var pen = new Pen(accent, 3f)) g.DrawPath(pen, path);
    }
    public static Color Label => Modern ? ModernDim : Color.FromArgb(172, 180, 198);

    /// <summary>Identity per tool. Add an entry here when a new IAgentSource is registered.</summary>
    public sealed record AgentLook(Color Accent, Color Hair, Color HairLight, Color Jacket, Color JacketDark, Color Skin, Color SkinShade,
        bool Headphones, Color Chair, Color ScreenText);

    public static AgentLook Look(string id) => id switch
    {
        // Colors sampled from the reference art
        "claude" => new(Orange, Color.FromArgb(255, 118, 30), Color.FromArgb(255, 176, 90),
            Color.FromArgb(34, 40, 58), Color.FromArgb(22, 26, 40), Color.FromArgb(252, 212, 176), Color.FromArgb(226, 170, 132),
            false, Color.FromArgb(240, 104, 30), Color.FromArgb(255, 150, 70)),
        "codex" => new(Blue, Color.FromArgb(28, 40, 86), Color.FromArgb(52, 72, 140),
            Color.FromArgb(26, 124, 232), Color.FromArgb(16, 78, 172), Color.FromArgb(250, 200, 160), Color.FromArgb(214, 158, 118),
            true, Color.FromArgb(28, 104, 232), Color.FromArgb(40, 160, 255)),
        "antigravity" => new(Color.FromArgb(52, 168, 83), Color.FromArgb(40, 148, 64), Color.FromArgb(112, 210, 102),
            Color.FromArgb(120, 148, 136), Color.FromArgb(62, 86, 72), Color.FromArgb(245, 202, 164), Color.FromArgb(210, 158, 118),
            false, Color.FromArgb(52, 168, 83), Color.FromArgb(120, 220, 128)),
        "creative" => new(Purple, Color.FromArgb(68, 34, 96), Color.FromArgb(177, 94, 214),
            Color.FromArgb(52, 174, 165), Color.FromArgb(28, 100, 112), Color.FromArgb(231, 175, 132), Color.FromArgb(190, 124, 92),
            false, Color.FromArgb(133, 68, 196), Color.FromArgb(216, 169, 255)),
        _ => new(Purple, Color.FromArgb(200, 200, 220), Color.White, Color.FromArgb(80, 80, 120), Color.FromArgb(50, 50, 90),
            Color.FromArgb(230, 190, 160), Color.FromArgb(200, 160, 130), false, Color.FromArgb(90, 80, 160), Color.FromArgb(180, 160, 255))
    };


    public static Color StateColor(ActivityState state) => state switch
    {
        ActivityState.Working => Green,
        ActivityState.Waiting => Amber,
        ActivityState.Idle => Purple,
        _ => TextFaint
    };

    /// <summary>Pace color: green with slack, amber slightly ahead of the even pace, red well ahead.</summary>
    public static Color PaceColor(double delta) => delta > 10 ? Red : delta > 3 ? Amber : Green;

    public static string PaceLabel(double delta) =>
        delta > 3 ? $"ACIMA +{delta:0}" : delta < -3 ? $"FOLGA {-delta:0}" : "NO RITMO";

    /// <summary>Usage bar color: calm while there is room, warm when the quota is nearly gone.</summary>
    public static Color UsageColor(double used) => used switch
    {
        >= 90 => Red,
        >= 75 => Magenta,
        >= 50 => Purple,
        _ => Cyan
    };

    private static readonly Dictionary<(string, float, FontStyle), Font> Fonts = [];
    private static readonly InstalledFontCollection Installed = new();
    private static readonly HashSet<string> Families = Installed.Families.Select(f => f.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);

    // Bundled font (assets\fonts, OFL): JetBrains Mono for all regular text; the pixel lettering stays on PixelFont.
    // Loaded from files next to the exe, so GDI maps them instead of copying them into memory.
    private static readonly PrivateFontCollection Bundled = LoadBundled();
    public static FontFamily? Mono => Modern ? null : BundledMono;
    private static readonly Lazy<FontFamily> SystemFace = new(() =>
        Families.Contains("Segoe UI") ? new FontFamily("Segoe UI") : FontFamily.GenericSansSerif);
    internal static FontFamily InterfaceFace => Modern ? SystemFace.Value : Mono ?? FontFamily.GenericSansSerif;
    private static FontFamily? BundledMono { get; } = Bundled.Families.FirstOrDefault(f => f.Name == "JetBrains Mono");

    private static PrivateFontCollection LoadBundled()
    {
        var collection = new PrivateFontCollection();
        foreach (var file in new[] { "JetBrainsMono-Regular.ttf", "JetBrainsMono-Bold.ttf" })
        {
            var path = Path.Combine(AppContext.BaseDirectory, "fonts", file);
            try { if (File.Exists(path)) collection.AddFontFile(path); }
            catch (Exception ex) when (ex is FileNotFoundException or ExternalException or ArgumentException) { }
        }
        return collection;
    }

    /// <summary>Settings → Aparência. Off falls back to the Windows fonts.</summary>
    public static bool UseBundledFont { get; set; } = true;

    public static Font Font(string role, float size, FontStyle style = FontStyle.Regular)
    {
        if (Modern)
        {
            // Modern: the Windows interface face, semibold where the office used bold; sizes kept so the layout holds.
            var face = (style & FontStyle.Bold) != 0 && Families.Contains("Segoe UI Semibold") ? "Segoe UI Semibold" : "Segoe UI";
            var rest = style & ~FontStyle.Bold;
            var mkey = (face, size, rest);
            if (!Fonts.TryGetValue(mkey, out var modern)) Fonts[mkey] = modern = new Font(face, size, rest, GraphicsUnit.Pixel);
            return modern;
        }
        var mono = UseBundledFont ? Mono : null;
        var family = mono?.Name ?? role switch
        {
            "display" => Pick("Bahnschrift SemiBold", "Segoe UI Semibold"),
            "number" => Pick("Bahnschrift", "Segoe UI"),
            "mono" => Pick("Cascadia Mono", "Consolas"),
            _ => "Segoe UI"
        };
        // JetBrains Mono is a little wider than Cascadia/Segoe; a slightly smaller size keeps the card layout.
        if (mono is not null) size *= role == "mono" ? 0.94f : 0.9f;
        var key = (family, size, style);
        if (!Fonts.TryGetValue(key, out var font))
            Fonts[key] = font = mono is not null ? new Font(mono, size, style, GraphicsUnit.Pixel) : new Font(family, size, style, GraphicsUnit.Pixel);
        return font;
    }

    private static string Pick(string preferred, string fallback) => Families.Contains(preferred) ? preferred : fallback;

    internal static RectangleF CardStatusBounds(RectangleF card) =>
        new(card.X + 74, card.Y + 43, card.Width - 92, 22);

    // the box at the foot of every card
    // (RENOVA EM, PRÓXIMO LEMBRETE, TAREFA PESADA) has one size and place, its label one type and baseline, its text one
    // left edge and its main line one baseline. Before, the reset box was 58 tall at +226 and the other two 50 at +230.
    internal static RectangleF FooterBox(RectangleF card) => new(card.X + 16, card.Y + 226, card.Width - 32, 58);
    internal const float FooterTextX = 52, FooterIconX = 27;
    internal static float FooterLabelBaseline(RectangleF box) => box.Y + 19;
    internal static float FooterMainBaseline(RectangleF box) => box.Bottom - 11;
    internal static Font FooterLabelFont => Font("mono", 11.5f, FontStyle.Bold);
    internal static Color FooterLabelInk => Modern ? ModernDim : Color.FromArgb(190, 200, 222);

    /// <summary>Distance from the top of the line to the baseline (what DrawString puts at <c>y</c> is the line's top).</summary>
    internal static float Ascent(Font font) =>
        font.Size * font.FontFamily.GetCellAscent(font.Style) / font.FontFamily.GetEmHeight(font.Style);

    internal static float TextWidth(Graphics g, string text, Font font)
    {
        using var format = (StringFormat)StringFormat.GenericTypographic.Clone();
        format.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces | StringFormatFlags.NoWrap;
        return text.Length == 0 ? 0 : g.MeasureString(text, font, 4000, format).Width;
    }

    /// <summary>Text whose baseline sits at <paramref name="baseline"/> with no side padding, trimmed to <paramref name="width"/>.</summary>
    internal static void OnBaseline(Graphics g, string text, Font font, Color color, float x, float baseline, float? width = null)
    {
        if (text.Length == 0) return;
        using var brush = new SolidBrush(color);
        using var format = (StringFormat)StringFormat.GenericTypographic.Clone();
        format.FormatFlags |= StringFormatFlags.NoWrap;
        var top = baseline - Ascent(font);
        if (width is { } w)
        {
            format.Trimming = StringTrimming.EllipsisCharacter;
            g.DrawString(text, font, brush, new RectangleF(x, top, Math.Max(1, w), font.GetHeight() + 4), format);
        }
        else g.DrawString(text, font, brush, x, top, format);
    }

    internal static void OnBaselineRight(Graphics g, string text, Font font, Color color, float right, float baseline) =>
        OnBaseline(g, text, font, color, right - TextWidth(g, text, font), baseline);

    // a small "?" in a circle follows the card title; hovering it opens the card's info sheet (InfoPopup).
    // The old tooltip over the whole card was a wall of text.
    private const float InfoSize = 17, InfoGap = 8;
    private static readonly Graphics Measurer = MakeMeasurer();
    private static Graphics MakeMeasurer()
    {
        var g = Graphics.FromImage(new Bitmap(1, 1));
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;   // as the cards are painted
        return g;
    }

    /// <summary>Where the "?" of a card sits: right after the title text (the title gives way when the card is narrow).</summary>
    internal static RectangleF CardInfoRect(string title, RectangleF card)
    {
        var room = card.Width - 92 - InfoSize - InfoGap;
        float width;
        lock (Measurer)
        {
            using var format = new StringFormat(StringFormat.GenericTypographic) { FormatFlags = StringFormatFlags.NoWrap };
            width = Measurer.MeasureString(title, Font("display", 23f, FontStyle.Bold), new PointF(0, 0), format).Width;
        }
        return new RectangleF(card.X + 74 + Math.Min(width, room) + InfoGap, card.Y + 17 + (26 - InfoSize) / 2 + 1, InfoSize, InfoSize);
    }

    internal static void PaintCardTitle(Graphics g, string title, RectangleF card, bool infoHot = false)
    {
        using var ink = new SolidBrush(Color.FromArgb(244, 246, 250));
        using var format = new StringFormat(StringFormat.GenericTypographic)
        {
            FormatFlags = StringFormatFlags.NoWrap | StringFormatFlags.NoClip,   // the tails of "g" and "y" pass the box
            Trimming = StringTrimming.EllipsisCharacter,
            LineAlignment = StringAlignment.Center
        };
        g.DrawString(title, Font("display", 23f, FontStyle.Bold), ink,
            new RectangleF(card.X + 74, card.Y + 12, card.Width - 92 - InfoSize - InfoGap, 36), format);
        PaintInfoIcon(g, CardInfoRect(title, card), infoHot);
    }

    internal static void PaintInfoIcon(Graphics g, RectangleF r, bool hot)
    {
        var color = hot ? Color.FromArgb(246, 248, 252) : Color.FromArgb(120, 132, 160);
        if (hot)
            using (var fill = new SolidBrush(Modern ? ModernRaised : Color.FromArgb(46, 54, 80))) g.FillEllipse(fill, r);
        using (var pen = new Pen(color, 1.5f)) g.DrawEllipse(pen, r.X + 0.75f, r.Y + 0.75f, r.Width - 1.5f, r.Height - 1.5f);
        var font = Font("display", 12f, FontStyle.Bold);
        using var brush = new SolidBrush(color);
        using var center = new StringFormat(StringFormat.GenericTypographic) { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        g.DrawString("?", font, brush, new RectangleF(r.X, r.Y + 0.5f, r.Width, r.Height), center);
    }

    internal static string CardStatusLabel(string text) =>
        text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..].ToLowerInvariant();

    /// <summary>The card's own surface, as <see cref="PaintCardFrame"/> fills it (hovered or at rest).</summary>
    internal static Color CardSurface(bool hovered) => Modern ? (hovered ? ModernRaised : ModernCard) : VoxelCard;

    internal static void PaintCardStatus(Graphics g, RectangleF area, string text, Color accent, Color state, float pulse = 0, Color? surface = null)
    {
        if (area.IsEmpty) return;
        // The status line is cleared with the card's own surface: no darker box around it, hovered or not.
        // The clear stays only for the pulse's partial repaints, which redraw the dot and the text over the last frame.
        using (var background = new SolidBrush(surface ?? Card)) g.FillRectangle(background, area);
        if (!Modern && pulse > 0)
        {
            using var glow = new SolidBrush(Color.FromArgb((int)(85 * pulse), state));
            g.FillEllipse(glow, area.X, area.Y + 4, 14, 14);
        }

        using (var dot = new SolidBrush(state)) g.FillEllipse(dot, area.X + 3, area.Y + 7, 8, 8);
        using var ink = new SolidBrush(Mix(accent, Text, 0.52f));
        using var format = new StringFormat(StringFormat.GenericTypographic)
        {
            FormatFlags = StringFormatFlags.NoWrap,
            Trimming = StringTrimming.EllipsisCharacter,
            LineAlignment = StringAlignment.Center
        };
        g.DrawString(text, Font("mono", 14.5f, FontStyle.Bold), ink,
            new RectangleF(area.X + 18, area.Y, area.Width - 18, area.Height), format);
    }

    public static GraphicsPath Rounded(RectangleF r, float radius)
    {
        var path = new GraphicsPath();
        var d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
        if (d <= 0.5f) { path.AddRectangle(r); return path; }
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    /// <summary>A soft neon outline: a few wide translucent strokes under a crisp one.</summary>
    public static void Glow(Graphics g, GraphicsPath path, Color color, float width = 1.2f, int strength = 3)
    {
        for (var i = strength; i >= 1; i--)
        {
            using var pen = new Pen(Color.FromArgb(14 + 6 * (strength - i), color), width + i * 2.2f) { LineJoin = LineJoin.Round };
            g.DrawPath(pen, path);
        }
        using var core = new Pen(color, width) { LineJoin = LineJoin.Round };
        g.DrawPath(core, path);
    }

    public static Color Mix(Color a, Color b, float t) => Color.FromArgb(
        (int)(a.A + (b.A - a.A) * t), (int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));
}
