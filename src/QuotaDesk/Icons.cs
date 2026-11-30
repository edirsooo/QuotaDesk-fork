using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;

namespace AIUsageMonitor;

/// <summary>
/// the interface pictograms
/// come from one family, Flaticon UIcons Regular Rounded, shipped as a small subset font
/// (<c>fonts\QuotaDeskIcons-uicons-rr.ttf</c>, made by <c>notas do projeto</c>). Drawn as vector
/// paths, so they stay sharp at 100% and 150% and take any tint. Without the font (Community build) <see cref="Draw"/>
/// returns false and the caller keeps its old drawing.
/// </summary>
internal static class Icons
{
    private static readonly Dictionary<string, int> Code = new(StringComparer.Ordinal)
    {
        ["broom"] = 0xf2f3, ["trash"] = 0xfe17, ["comment"] = 0xf4b8, ["comments"] = 0xf4bc, ["users"] = 0xfea6, ["stats"] = 0xfcee, ["volume"] = 0xfed0, ["volume-down"] = 0xfecc, ["volume-mute"] = 0xfecd, ["expand"] = 0xf5f0, ["compress"] = 0xf4c8, ["cross"] = 0xf4f7, ["cross-small"] = 0xf4f6, ["settings"] = 0xfbd2, ["refresh"] = 0xfb34, ["minus"] = 0xf94e, ["square"] = 0xfcd4, ["window-restore"] = 0xff11, ["window-maximize"] = 0xff0f, ["window-minimize"] = 0xff10, ["interrogation"] = 0xf81e, ["info"] = 0xf80b, ["question"] = 0xfaf3, ["check"] = 0xf3c8, ["clock"] = 0xf45a, ["bell"] = 0xf239, ["list-check"] = 0xf8c0, ["checkbox"] = 0xf3c9, ["database"] = 0xf525, ["film"] = 0xf67a, ["triangle-warning"] = 0xfe33, ["exclamation"] = 0xf5eb, ["angle-left"] = 0xf151, ["angle-right"] = 0xf152, ["angle-down"] = 0xf150, ["angle-up"] = 0xf15b, ["angle-small-down"] = 0xf153, ["angle-small-right"] = 0xf155, ["angle-double-right"] = 0xf14b, ["angle-double-small-up"] = 0xf14f, ["plus"] = 0xfaac, ["globe"] = 0xf705, ["bolt"] = 0xf26c, ["play"] = 0xfa9e, ["play-alt"] = 0xfa9a, ["terminal"] = 0xfd78, ["coins"] = 0xf494, ["exchange"] = 0xf5ea, ["hourglass"] = 0xf7cc, ["hourglass-end"] = 0xf7ca, ["microchip"] = 0xf941, ["download"] = 0xf591, ["upload"] = 0xfe75, ["edit"] = 0xf5c1, ["pencil"] = 0xfa29, ["search"] = 0xfbba, ["archive"] = 0xf16d, ["folder"] = 0xf6ba, ["folder-open"] = 0xf6b5, ["microphone"] = 0xf944, ["microphone-slash"] = 0xf943, ["waveform"] = 0xfef1, ["paper-plane"] = 0xf9f7, ["bullseye"] = 0xf309, ["box"] = 0xf2b6, ["stop"] = 0xfcfa, ["sparkles"] = 0xfc84, ["copy"] = 0xf4dd, ["copy-alt"] = 0xf4db, ["picture"] = 0xfa78, ["music"] = 0xf999, ["table"] = 0xfd41, ["code-simple"] = 0xf48a, ["file"] = 0xf675, ["file-code"] = 0xf65b, ["clip"] = 0xf437, ["arrow-up-right-from-square"] = 0xf1b3, ["arrow-left"] = 0xf197, ["arrow-right"] = 0xf19b, ["eye"] = 0xf5f8, ["eye-crossed"] = 0xf5f5, ["menu-dots"] = 0xf927, ["menu-dots-vertical"] = 0xf926, ["layout-fluid"] = 0xf87d, ["sidebar"] = 0xfc08, ["sidebar-flip"] = 0xfc07, ["clipboard-list"] = 0xf43b, ["document"] = 0xf57a, ["user"] = 0xfea0, ["shield-check"] = 0xfbdb, ["wifi-slash"] = 0xff07, ["rocket-lunch"] = 0xfb63, ["magic-wand"] = 0xf8e1, ["calendar"] = 0xf339, ["inbox-in"] = 0xf7ff, ["inbox"] = 0xf801, ["square-minus"] = 0xfcbc, ["cube"] = 0xf500, ["moon"] = 0xf972, ["sun"] = 0xfd17, ["clipboard-list-check"] = 0xf43a,
    };

    private static readonly PrivateFontCollection Collection = Load();
    private static readonly FontFamily? Family = Collection.Families.FirstOrDefault();
    private static readonly Dictionary<(string, float), GraphicsPath> Paths = [];
    private static readonly object Sync = new();

    private static PrivateFontCollection Load()
    {
        var c = new PrivateFontCollection();
        var path = Path.Combine(AppContext.BaseDirectory, "fonts", "QuotaDeskIcons-uicons-rr.ttf");
        try { if (File.Exists(path)) c.AddFontFile(path); }
        catch (Exception ex) when (ex is FileNotFoundException or ExternalException or ArgumentException) { }
        return c;
    }

    public static bool Available => Family is not null;
    public static bool Has(string name) => Family is not null && Code.ContainsKey(name);

    /// <summary>The icon's outline with its em box (size × size) centred on (0, 0). Callers hold <see cref="Sync"/>.</summary>
    private static GraphicsPath? Shape(string name, float size)
    {
        if (Family is null || !Code.TryGetValue(name, out var cp)) return null;
        var key = (name, MathF.Round(size, 2));
        if (Paths.TryGetValue(key, out var cached)) return cached;
        var p = new GraphicsPath();
        // The font's em box runs from the baseline up to the ascent (= em); GDI+ puts the cell ascent below the origin.
        var baseline = size * Family.GetCellAscent(FontStyle.Regular) / Family.GetEmHeight(FontStyle.Regular);
        p.AddString(char.ConvertFromUtf32(cp), Family, (int)FontStyle.Regular, size, new PointF(-size / 2f, size / 2f - baseline), StringFormat.GenericTypographic);
        if (Paths.Count > 400) { foreach (var old in Paths.Values) old.Dispose(); Paths.Clear(); }
        Paths[key] = p;
        return p;
    }

    /// <summary>Fills icon <paramref name="name"/> centred on (cx, cy) in a size × size box. False when it cannot draw.</summary>
    public static bool Draw(Graphics g, string name, float cx, float cy, float size, Color color)
    {
        lock (Sync)
        {
            var shape = Shape(name, size);
            if (shape is null) return false;
            var state = g.Save();
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TranslateTransform(cx, cy);
            using (var brush = new SolidBrush(color)) g.FillPath(brush, shape);
            g.Restore(state);
            return true;
        }
    }
}
