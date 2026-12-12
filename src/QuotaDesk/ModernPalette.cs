using System.Drawing;
using System.Globalization;

namespace AIUsageMonitor;

/// <summary>Only the modern UI uses these colours. Keep text legible even with arbitrary saved RGB values.</summary>
internal sealed record ModernPalette(Color Background, Color Card, Color Raised, Color Edge, Color Accent)
{
    internal static readonly (string Name, string Background, string Accent)[] Presets =
    [
        ("Grafite", "#151618", "#75B5FF"),
        ("Meia-noite", "#101827", "#88BFFF"),
        ("Floresta", "#101E1A", "#66DFB4"),
        ("Ameixa", "#201725", "#D6A6FF"),
        ("Café", "#211A16", "#FFB782")
    ];

    internal static string Hex(Color color) => $"#{color.R:X2}{color.G:X2}{color.B:X2}";

    private static Color Read(string? value, string fallback)
    {
        if (value is not { Length: 7 } || value[0] != '#' ||
            !int.TryParse(value.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var rgb))
            rgb = Convert.ToInt32(fallback[1..], 16);
        return Color.FromArgb(255, Color.FromArgb(rgb));
    }

    private static Color Blend(Color c, Color target, double weight)
    {
        int Channel(byte a, byte b) => (int)Math.Round(a + (b - a) * weight);
        return Color.FromArgb(Channel(c.R, target.R), Channel(c.G, target.G), Channel(c.B, target.B));
    }

    internal static double Luminance(Color c)
    {
        static double Linear(double v) => v <= .04045 ? v / 12.92 : Math.Pow((v + .055) / 1.055, 2.4);
        return .2126 * Linear(c.R / 255d) + .7152 * Linear(c.G / 255d) + .0722 * Linear(c.B / 255d);
    }

    internal static ModernPalette Create(string? background, string? accent)
    {
        var bg = Read(background, Presets[0].Background);
        var ink = Read(accent, Presets[0].Accent);
        // Keep a dark colour scale. The same corrected colours reach WinForms and the embedded pages.
        while (Luminance(bg) > .021) bg = Blend(bg, Color.Black, .06);
        var card = Blend(bg, Color.FromArgb(221, 232, 248), .04);
        var raised = Blend(bg, Color.FromArgb(221, 232, 248), .095);
        var edge = Blend(bg, Color.FromArgb(221, 232, 248), .18);
        var minimum = (Luminance(raised) + .05) * 5 - .05;
        while (Luminance(ink) < minimum) ink = Blend(ink, Color.White, .08);
        return new(bg, card, raised, edge, ink);
    }
}
