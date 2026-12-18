using System.Drawing;
using System.Drawing.Drawing2D;

namespace AIUsageMonitor;

/// <summary>
/// Everything drawn about the computer: the fifth card of the panel, the server room beside the office, the dock
/// cell and the shared bar/graph pieces of the hover card and the details window. No decorative numbers: every
/// light, bar and line here follows a reading.
/// </summary>
internal static class PcPaint
{
    public static readonly Color Accent = Color.FromArgb(0, 208, 226);
    private static readonly Color TrackColor = Color.FromArgb(30, 36, 54);
    private static Color Line => Theme.Modern ? Theme.ModernEdge : Color.FromArgb(38, 46, 68);

    /// <summary>Calm in the tool colour, amber when tight, red at the edge.</summary>
    public static Color LoadColor(double percent, Color? calm = null) => percent >= 90 ? Theme.Red : percent >= 75 ? Theme.Amber : calm ?? Accent;

    public static Color TempColor(double? celsius, double limit) =>
        celsius is not { } c ? Theme.TextFaint : c >= limit ? Theme.Red : c >= limit - 10 ? Theme.Amber : Theme.Label;

    public static Color VerdictColor(PcVerdict verdict) => verdict switch
    {
        PcVerdict.Limit => Theme.Red, PcVerdict.Rendering => Theme.Orange, PcVerdict.Busy => Theme.Amber, _ => Theme.Green
    };

    // ---------------------------------------------------------------- small pieces

    public static void Text(Graphics g, string text, Font font, Color color, float x, float y, float? width = null)
    {
        using var brush = new SolidBrush(color);
        if (width is { } w)
        {
            using var format = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
            g.DrawString(text, font, brush, new RectangleF(x, y, w, font.Height + 4), format);
        }
        else g.DrawString(text, font, brush, x, y);
    }

    public static void RightText(Graphics g, string text, Font font, Color color, float right, float y)
    {
        if (text.Length == 0) return;
        using var brush = new SolidBrush(color);
        g.DrawString(text, font, brush, right - g.MeasureString(text, font).Width, y);
    }

    public static void Bar(Graphics g, RectangleF bar, double percent, Color color)
    {
        var radius = bar.Height / 2;
        using (var track = Theme.Rounded(bar, radius))
        using (var back = new SolidBrush(TrackColor)) g.FillPath(back, track);
        var width = bar.Width * (float)Math.Clamp(percent, 0, 100) / 100f;
        if (width < 0.6f) return;
        var fillRect = new RectangleF(bar.X, bar.Y, Math.Max(bar.Height, width), bar.Height);
        using var fill = Theme.Rounded(fillRect, radius);
        using var brush = new LinearGradientBrush(RectangleF.Inflate(fillRect, 0, 1), Theme.Mix(color, Color.White, 0.25f), color, 90f);
        g.FillPath(brush, fill);
    }

    /// <summary>Server glyph: three stacked units with a light each.</summary>
    public static void Glyph(Graphics g, RectangleF box, Color color, float radius = 9)
    {
        using (var tile = Theme.Rounded(box, radius))
        {
            using var fill = new SolidBrush(Color.FromArgb(14, 20, 32));
            g.FillPath(fill, tile);
            using var pen = new Pen(Color.FromArgb(150, color), Math.Max(1.2f, box.Width / 22f));
            g.DrawPath(pen, tile);
        }
        var old = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.None;
        var unit = box.Height / 6.2f;
        var inset = box.Width * 0.2f;
        for (var i = 0; i < 3; i++)
        {
            var y = box.Y + box.Height * 0.2f + i * unit * 1.35f;
            using var body = new SolidBrush(Theme.Mix(color, Color.FromArgb(14, 20, 32), 0.25f));
            g.FillRectangle(body, box.X + inset, y, box.Width - inset * 2, unit);
            using var light = new SolidBrush(i == 0 ? Theme.Green : Color.FromArgb(14, 20, 32));
            g.FillRectangle(light, box.Right - inset - unit * 0.95f, y + unit * 0.25f, unit * 0.5f, unit * 0.5f);
        }
        g.SmoothingMode = old;
    }

    /// <summary>Line graph of one reading over the kept history, newest on the right, on a real time axis.</summary>
    public static void Graph(Graphics g, RectangleF r, IReadOnlyList<PcSample> history, Func<PcSample, double?> pick, double max, Color color,
        TimeSpan span, bool fill = true)
    {
        using (var back = new SolidBrush(Color.FromArgb(10, 14, 24))) g.FillRectangle(back, r);
        using (var grid = new Pen(Color.FromArgb(26, 32, 48), 1f))
            for (var i = 1; i < 4; i++) g.DrawLine(grid, r.X, r.Y + r.Height * i / 4, r.Right, r.Y + r.Height * i / 4);
        if (history.Count < 2) return;
        var end = history[^1].At;
        var points = new List<PointF>();
        foreach (var s in history)
        {
            if (pick(s) is not { } v) continue;
            var x = r.Right - (float)((end - s.At).TotalSeconds / span.TotalSeconds) * r.Width;
            if (x < r.X) continue;
            points.Add(new PointF(x, r.Bottom - 1 - (float)Math.Clamp(v / max, 0, 1) * (r.Height - 2)));
        }
        if (points.Count < 2) return;
        var state = g.Save();
        g.SetClip(r, CombineMode.Intersect);
        if (fill)
        {
            using var area = new GraphicsPath();
            area.AddLines(points.ToArray());
            area.AddLine(points[^1].X, r.Bottom, points[0].X, r.Bottom);
            area.CloseFigure();
            using var shade = new SolidBrush(Color.FromArgb(38, color));
            g.FillPath(shade, area);
        }
        using (var pen = new Pen(color, 1.8f) { LineJoin = LineJoin.Round })
            g.DrawLines(pen, points.ToArray());
        g.Restore(state);
    }

    // ---------------------------------------------------------------- panel card

    public static void Card(Graphics g, RectangleF r, PcSnapshot? pc, PcLimits limits, bool hovered, int frame, string name = "PC", bool infoHot = false, string? hotButton = null)
    {
        Theme.PaintCardFrame(g, r, Accent, hovered);
        Glyph(g, new RectangleF(r.X + 18, r.Y + 20, 44, 44), Accent);
        Theme.PaintCardTitle(g, name, r, infoHot);
        var status = pc is null ? "Lendo" : Theme.CardStatusLabel(pc.VerdictLabel);
        var dot = pc is null ? Theme.TextFaint : VerdictColor(pc.Verdict);
        var pulse = pc?.Verdict is PcVerdict.Rendering or PcVerdict.Limit ? (float)(0.5 + 0.5 * Math.Sin(frame * 0.45)) : 0;
        Theme.PaintCardStatus(g, Theme.CardStatusBounds(r), status, Accent, dot, pulse, Theme.CardSurface(hovered));
        using (var line = new Pen(Line, Theme.Modern ? 1f : 2f)) g.DrawLine(line, r.X + 18, r.Y + Theme.CardRuleY, r.Right - 18, r.Y + Theme.CardRuleY);
        var layout = PcLayout(r);
        for (var i = 0; i < layout.Cells.Length; i++)
            MacButton(g, layout.Cells[i], PcLabels[i], hotButton == "pc:" + PcLabels[i], layout.Font);
        r = Theme.Lifted(r);   // the body sits higher in the modern panel (Theme.BodyLift)

        var x = r.X + 20;
        var right = r.Right - 20;
        if (pc is null)
        {
            Text(g, "lendo o computador…", Theme.Font("mono", 12.5f), Theme.Label, x, r.Y + 112);
            return;
        }
        // The optional second shortcut row costs one reading. A PC without GPU telemetry
        // uses that space for storage instead of showing a permanent empty GPU row.
        var capacity = DiskCapacity(pc.HasGpu, layout.Cells.Length);
        var overflow = pc.Disks.Count > capacity;
        var shown = overflow ? capacity - 1 : pc.Disks.Count;
        var rows = (pc.HasGpu ? 3 : 2) + shown + (overflow ? 1 : 0);
        var y = r.Y + (layout.Cells.Length > 4 ? MacTop - 6 : MacTop);
        var bottom = layout.Cells.Length == 0 ? Theme.FooterBox(r).Top : layout.Cells[0].Top;
        var step = Math.Min(22f, (bottom - y - 5) / rows);
        // every bar ends at the same x (CPU/GPU used to be ~20 px longer than RAM and the drives): the value
        // column is as wide as the widest value of this reading.
        var ramText = $"{PcText.Gb(pc.RamUsedGb)}/{pc.RamTotalGb:0} GB";
        var diskTexts = pc.Disks.Take(shown).Select(d => $"{PcText.Gb(d.FreeGb)} GB livres").ToArray();
        var small = Theme.Font("mono", 12.5f);
        var column = Math.Max(104f, new[] { ramText }.Concat(diskTexts).Max(t => Theme.TextWidth(g, t, small)) + 4);
        Row(g, x, right, y, column, "CPU", pc.CpuPercent, $"{pc.CpuPercent:0}%", PcText.Temp(pc.CpuTempC), LoadColor(pc.CpuPercent), TempColor(pc.CpuTempC, limits.CpuTemp));
        y += step;
        if (pc.HasGpu)
        {
            Row(g, x, right, y, column, "GPU", pc.GpuPercent ?? 0, pc.GpuPercent is { } gp ? $"{gp:0}%" : "--", PcText.Temp(pc.GpuTempC),
                LoadColor(pc.GpuPercent ?? 0), TempColor(pc.GpuTempC, limits.GpuTemp));
            y += step;
        }
        Row(g, x, right, y, column, "RAM", pc.RamPercent, ramText, "", LoadColor(pc.RamPercent), Theme.Label);
        y += step;
        for (var i = 0; i < shown; i++)
        {
            var disk = pc.Disks[i];
            var low = i == 0 && disk.FreeGb < limits.DiskFreeGb;
            var busy = disk.ActivePercent is >= 20;
            Row(g, x, right, y, column, disk.Letter + ":", disk.UsedPercent, diskTexts[i], "",
                low ? Theme.Red : i == 0 ? Accent : Theme.Mix(Accent, Theme.TextFaint, 0.55f), low ? Theme.Red : Theme.Label, busy);
            y += step;
        }
        if (overflow)
            Theme.OnBaseline(g, $"+ {pc.Disks.Count - shown} unidades nos detalhes", Theme.Font("mono", 11f), Theme.Label, x, y + 14, right - x);
        TaskBox(g, Theme.FooterBox(r), pc, frame);
    }

    // ---------------------------------------------------------------- Mac card

    /// <summary>Silver, apart from the computer's cyan: the two machines side by side are told apart at a glance.</summary>
    public static readonly Color MacAccent = Color.FromArgb(190, 202, 228);
    // readings a little closer together so the buttons get air between them and around them.
    private const float MacTop = 99, MacStep = 17, MacControlsTop = 172;
    /// <summary>Space between the card's buttons, side by side and between the two rows.</summary>
    public const float MacButtonGap = 8, MacRowGap = 8;

    /// <summary>Mac glyph: a wide low silver box seen from the front, its light on while it answers.</summary>
    public static void MacGlyph(Graphics g, RectangleF box, Color color, bool on)
    {
        using (var tile = Theme.Rounded(box, 9))
        {
            using var fill = new SolidBrush(Color.FromArgb(14, 20, 32));
            g.FillPath(fill, tile);
            using var pen = new Pen(Color.FromArgb(150, color), Math.Max(1.2f, box.Width / 22f));
            g.DrawPath(pen, tile);
        }
        var body = new RectangleF(box.X + box.Width * 0.18f, box.Y + box.Height * 0.38f, box.Width * 0.64f, box.Height * 0.3f);
        using (var top = new SolidBrush(Theme.Mix(color, Color.White, 0.35f)))
        using (var path = Theme.Rounded(new RectangleF(body.X, body.Y - 3, body.Width, 6), 3)) g.FillPath(top, path);
        using (var front = new SolidBrush(Theme.Mix(color, Color.FromArgb(14, 20, 32), 0.15f)))
        using (var path = Theme.Rounded(body, 3)) g.FillPath(front, path);
        using var light = new SolidBrush(on ? Theme.Green : Color.FromArgb(60, 66, 84));
        g.FillEllipse(light, body.Right - body.Height * 0.55f, body.Y + body.Height * 0.32f, body.Height * 0.34f, body.Height * 0.34f);
    }

    public static string[] PcLabels { get; private set; } = PcActions.Visible(null, false);
    private static (RectangleF Card, bool Modern, bool Bundled, RectangleF[] Cells, Font Font)? _pcLayout;

    public static void ConfigureShortcuts(IEnumerable<string>? saved, bool remote)
    {
        PcLabels = PcActions.Visible(saved, remote);
        _pcLayout = null;
    }

    internal static int DiskCapacity(bool gpu, int shortcuts) =>
        (shortcuts switch { 0 => 7, > 4 => 5, _ => 6 }) - (gpu ? 3 : 2);

    // Painting, hover, mouse and keyboard all use these same labels and coordinates.
    public static (RectangleF[] Cells, Font Font) PcLayout(RectangleF card)
    {
        if (_pcLayout is { } cached && cached.Card == card && cached.Modern == Theme.Modern && cached.Bundled == Theme.UseBundledFont)
            return (cached.Cells, cached.Font);
        var r = Theme.Lifted(card);
        var labels = PcLabels;
        var font = Theme.Font("mono", 11f, FontStyle.Bold);
        if (labels.Length == 0) return ([], font);
        int first = labels.Length > 4 ? (labels.Length + 1) / 2 : labels.Length;
        float Available(int count) => r.Width - 32 - (count - 1) * MacButtonGap;
        var needed = new float[labels.Length];
        for (var size = 11f; size >= 6; size -= .5f)
        {
            font = Theme.Font("mono", size, FontStyle.Bold);
            for (var i = 0; i < labels.Length; i++)
                needed[i] = Theme.TextWidth(MacMeasure, labels[i], font) + MacButtonPadding;
            if (needed.Take(first).Sum() <= Available(first) && needed.Skip(first).Sum() <= Available(labels.Length - first)) break;
        }
        var cells = new RectangleF[labels.Length];
        void LayoutRow(int start, int count, float top)
        {
            var width = Available(count);
            var equal = width / count;
            var needs = needed.AsSpan(start, count);
            var sum = 0f;
            var uniform = true;
            foreach (var need in needs) { sum += need; if (need > equal) uniform = false; }
            var spare = (width - sum) / count;
            var left = r.Left + 16;
            for (var i = start; i < start + count; i++)
            {
                var w = uniform ? equal : needed[i] + spare;
                cells[i] = new RectangleF(left, r.Y + top, w, 19);
                left += w + MacButtonGap;
            }
        }
        var lower = MacControlsTop + 19 + MacRowGap;
        LayoutRow(0, first, first == labels.Length ? lower : MacControlsTop);
        if (first < labels.Length) LayoutRow(first, labels.Length - first, lower);
        _pcLayout = (card, Theme.Modern, Theme.UseBundledFont, cells, font);
        return (cells, font);
    }

    /// <summary>Mac controls in <see cref="MacActions.Ids"/> order.</summary>
    public static RectangleF[] MacButtons(RectangleF card) => MacButtonLayout(card).Cells;

    /// <summary>The one letter size of the card's buttons and box (all the same, whatever the card's width).</summary>
    public static Font MacButtonFont(RectangleF card) => Theme.Font("mono", MacButtonLayout(card).Size, FontStyle.Bold);

    /// <summary>Free space left inside each button, both sides together, at the least.</summary>
    public const float MacButtonPadding = 8;
    private const float MacCheckSpace = 31;   // the box, the space after it and the margin at the end of "Abrir no login"
    private static readonly Graphics MacMeasure = Graphics.FromImage(new Bitmap(1, 1));
    private static (float Width, bool Modern, (RectangleF[] Cells, float Size) Layout)? _macLayout;

    /// <summary>
    /// "mais espaço entre os botões": 8 px between them and between the rows. Equal cells while every name
    /// fits at a good size (wide card); on a narrow card each row is shared by the width of its names instead, so no
    /// name ever spills over its button. One letter size for the whole card.
    /// </summary>
    private static (RectangleF[] Cells, float Size) MacButtonLayout(RectangleF card)
    {
        var r = Theme.Lifted(card);
        var (x, right) = (r.X + 16, r.Right - 16);
        var top = r.Y + MacControlsTop;
        const float height = 19;
        if (_macLayout is { } cached && cached.Width == card.Width && cached.Modern == Theme.Modern)
            return (cached.Layout.Cells.Select(c => new RectangleF(c.X - cached.Layout.Cells[0].X + x, c.Y - cached.Layout.Cells[0].Y + top, c.Width, c.Height)).ToArray(), cached.Layout.Size);

        var rows = new[] { MacActions.Ids[..4], MacActions.Ids[4..] };
        float Need(string id, float size) =>
            Theme.TextWidth(MacMeasure, MacActions.Label(id), Theme.Font("mono", size, FontStyle.Bold)) + (id == "login" ? MacCheckSpace : MacButtonPadding);
        var width = (right - x - MacButtonGap * 3) / 4;
        float[] Equal(int row) => [width, width, width, width];
        float[]? Shared(int row, float size)
        {
            var need = rows[row].Select(id => Need(id, size)).ToArray();
            var spare = right - x - MacButtonGap * (need.Length - 1) - need.Sum();
            return spare < 0 ? null : need.Select(n => n + spare / need.Length).ToArray();
        }
        (float[][] Widths, float Size)? pick = null;
        for (var size = 10f; size >= 9f && pick is null; size -= 0.5f)
            if (rows.Select((ids, row) => ids.Select((id, i) => Need(id, size) <= Equal(row)[i]).All(ok => ok)).All(ok => ok))
                pick = ([Equal(0), Equal(1)], size);
        for (var size = 10f; size >= 6f && pick is null; size -= 0.5f)
            if (Shared(0, size) is { } a && Shared(1, size) is { } b) pick = ([a, b], size);
        pick ??= ([Equal(0), Equal(1)], 6f);

        var cells = new List<RectangleF>();
        for (var row = 0; row < 2; row++)
        {
            var left = x;
            foreach (var w in pick.Value.Widths[row])
            {
                cells.Add(new RectangleF(left, top + row * (height + MacRowGap), w, height));
                left += w + MacButtonGap;
            }
        }
        var layout = (cells.ToArray(), pick.Value.Size);
        _macLayout = (card.Width, Theme.Modern, layout);
        return layout;
    }

    public static void MacCard(Graphics g, RectangleF r, MacState mac, bool hovered, int frame, string? hotButton = null, bool infoHot = false, bool? loginOn = null, PcLimits? limits = null)
    {
        var lim = limits ?? new PcLimits(85, 97, 90, 50);
        Theme.PaintCardFrame(g, r, MacAccent, hovered);
        MacGlyph(g, new RectangleF(r.X + 18, r.Y + 20, 44, 44), MacAccent, mac.Online == true);
        Theme.PaintCardTitle(g, MacConfig.Name, r, infoHot);
        var pc = mac.Pc;
        var (status, dot) = mac.Online switch
        {
            null => ("Lendo", Theme.TextFaint),
            false => ("Offline", Theme.Red),
            _ when pc is null => ("Online · sem leitura", Theme.Amber),
            _ => (Theme.CardStatusLabel(pc.VerdictLabel), VerdictColor(pc.Verdict))
        };
        var pulse = pc?.Verdict is PcVerdict.Rendering or PcVerdict.Limit ? (float)(0.5 + 0.5 * Math.Sin(frame * 0.45)) : 0;
        Theme.PaintCardStatus(g, Theme.CardStatusBounds(r), status, MacAccent, dot, pulse, Theme.CardSurface(hovered));
        using (var line = new Pen(Line, Theme.Modern ? 1f : 2f)) g.DrawLine(line, r.X + 18, r.Y + Theme.CardRuleY, r.Right - 18, r.Y + Theme.CardRuleY);
        var buttons = MacButtons(r);
        var buttonFont = MacButtonFont(r);
        r = Theme.Lifted(r);

        var x = r.X + 20;
        var right = r.Right - 20;
        var y = r.Y + MacTop;
        var small = Theme.Font("mono", 12.5f);
        var faint = Theme.TextFaint;
        if (pc is not null)
        {
            var step = pc.Disks.Count > 1 ? 14.5f : MacStep;   // five rows instead of four: a little closer, the buttons stay put
            if (pc.Disks.Count > 1) y -= 3;
            var ramText = $"{PcText.Gb(pc.RamUsedGb)}/{pc.RamTotalGb:0} GB";
            var disk = pc.MainDisk;
            var diskText = disk is null ? "--" : $"{PcText.Gb(disk.FreeGb)} GB livres";
            var column = Math.Max(104f, new[] { ramText, diskText }.Max(t => Theme.TextWidth(g, t, small)) + 4);
            Row(g, x, right, y, column, "CPU", pc.CpuPercent, $"{pc.CpuPercent:0}%", PcText.Temp(pc.CpuTempC), LoadColor(pc.CpuPercent, MacAccent), TempColor(pc.CpuTempC, lim.CpuTemp));
            y += step;
            if (pc.GpuPercent is { } gpu) Row(g, x, right, y, column, "GPU", gpu, $"{gpu:0}%", PcText.Temp(pc.GpuTempC), LoadColor(gpu, MacAccent), TempColor(pc.GpuTempC, lim.GpuTemp));
            else Row(g, x, right, y, column, "GPU", 0, "sem leitura", "", faint, faint);
            y += step;
            Row(g, x, right, y, column, "RAM", pc.RamPercent, ramText, "", LoadColor(pc.RamPercent, MacAccent), Theme.Label);
            y += step;
            var low = disk is { FreeGb: < 30 };
            Row(g, x, right, y, column, "SSD", disk?.UsedPercent ?? 0, diskText, "", low ? Theme.Red : MacAccent, low ? Theme.Red : Theme.Label);
            // The external drive, when one is plugged in: one more row, the rows a little closer so the buttons keep their place.
            if (pc.Disks.Count > 1)
            {
                var hd = pc.Disks[1];
                y += step;
                Row(g, x, right, y, column, hd.Letter, hd.UsedPercent, $"{PcText.Gb(hd.FreeGb)} GB livres", "", Theme.Mix(MacAccent, Theme.TextFaint, 0.55f), Theme.Label);
            }
        }
        else
        {
            // No reading: the same rows, empty, so the card keeps its shape whatever happens to the Mac.
            var column = 104f;
            foreach (var label in new[] { "CPU", "GPU", "RAM", "SSD" })
            {
                Row(g, x, right, y, column, label, 0, "--", "", faint, faint);
                y += MacStep;
            }
        }
        for (var i = 0; i < buttons.Length && i < MacActions.Ids.Length; i++)
        {
            var id = MacActions.Ids[i];
            if (id == "login") MacCheck(g, buttons[i], MacActions.Label(id), loginOn ?? MacActions.LoginOn, hotButton == id, buttonFont);
            else MacButton(g, buttons[i], MacActions.Label(id), hotButton == id, buttonFont);
        }
        var box = Theme.FooterBox(r);
        if (pc is not null) TaskBox(g, box, pc, frame, mac: true);
        else MacOfflineBox(g, box, mac);
    }

    private static void MacButton(Graphics g, RectangleF b, string text, bool hot, Font font)
    {
        using (var path = Theme.Rounded(b, 6))
        {
            using var fill = new SolidBrush(hot ? Theme.Mix(MacAccent, Color.FromArgb(16, 22, 36), 0.78f) : Theme.Modern ? Theme.ModernRaised : Color.FromArgb(18, 24, 38));
            g.FillPath(fill, path);
            using var pen = new Pen(Color.FromArgb(hot ? 230 : 110, MacAccent), 1.2f);
            g.DrawPath(pen, path);
        }
        // The name always fits inside its button with a margin (MacButtonLayout picked the cells and the letter for that).
        var width = Theme.TextWidth(g, text, font);
        Theme.OnBaseline(g, text, font, hot ? Color.White : Theme.Text, b.X + Math.Max(3, (b.Width - width) / 2), b.Y + b.Height / 2 + 4.5f, b.Width - 6);
    }

    /// <summary>"Abrir no login": a check box, not a button (it shows a state).</summary>
    private static void MacCheck(Graphics g, RectangleF b, string text, bool on, bool hot, Font font)
    {
        var box = new RectangleF(b.X + 6, b.Y + (b.Height - 13) / 2, 13, 13);
        using (var path = Theme.Rounded(box, 3))
        {
            using var fill = new SolidBrush(on ? Theme.Mix(MacAccent, Color.FromArgb(16, 22, 36), 0.25f) : Color.FromArgb(14, 18, 30));
            g.FillPath(fill, path);
            using var pen = new Pen(Color.FromArgb(hot ? 240 : 150, MacAccent), 1.3f);
            g.DrawPath(pen, path);
        }
        if (on)
            using (var tick = new Pen(Color.FromArgb(14, 18, 30), 2f) { StartCap = System.Drawing.Drawing2D.LineCap.Round, EndCap = System.Drawing.Drawing2D.LineCap.Round })
                g.DrawLines(tick, [new PointF(box.X + 3, box.Y + 6.8f), new PointF(box.X + 5.6f, box.Y + 9.4f), new PointF(box.Right - 3, box.Y + 3.6f)]);
        Theme.OnBaseline(g, text, font, hot ? Color.White : on ? Theme.Text : Theme.TextDim, box.Right + 6, b.Y + b.Height / 2 + 4.5f, b.Right - box.Right - 6);
    }

    /// <summary>The footer box while there is no reading: why, and since when.</summary>
    private static void MacOfflineBox(Graphics g, RectangleF box, MacState mac)
    {
        var offline = mac.Online == false;
        if (!Theme.PaintModernFooterBox(g, box, offline ? Theme.Red : null))
            using (var path = Theme.Rounded(box, 10))
            {
                using var fill = new SolidBrush(Color.FromArgb(13, 16, 28));
                g.FillPath(fill, path);
                using var pen = new Pen(offline ? Color.FromArgb(150, Theme.Red) : Color.FromArgb(44, 52, 76), 2f);
                g.DrawPath(pen, path);
            }
        // A plug: the icon's place in every footer box.
        var cx = box.X + Theme.FooterIconX;
        var cy = box.Y + box.Height / 2;
        using (var pen = new Pen(offline ? Theme.Red : Theme.TextFaint, 2.2f))
        {
            g.DrawRectangle(pen, cx - 7, cy - 6, 14, 10);
            g.DrawLine(pen, cx - 3, cy - 10, cx - 3, cy - 6);
            g.DrawLine(pen, cx + 3, cy - 10, cx + 3, cy - 6);
            g.DrawLine(pen, cx, cy + 4, cx, cy + 10);
        }
        var x = box.X + Theme.FooterTextX;
        var right = box.Right - 12;
        var label = mac.Online switch { null => "CONECTANDO", false => "MAC OFFLINE", _ => "SEM LEITURA" };
        Theme.OnBaseline(g, label, Theme.FooterLabelFont, offline ? Theme.Red : Theme.FooterLabelInk, x, Theme.FooterLabelBaseline(box), right - x);
        var text = mac.Online is null ? "lendo pelo SSH…"
            : mac.LastSeen is { } seen ? $"última leitura há {PcText.Span(DateTimeOffset.Now - seen)}"
            : mac.Problem ?? "sem resposta";
        if (mac.Online == true && mac.Problem is { } problem) text = problem;
        Theme.OnBaseline(g, text, Theme.Font("mono", 11.5f), Theme.TextDim, x, Theme.FooterMainBaseline(box), right - x);
    }

    /// <summary>The "?" sheet of the Mac's card.</summary>
    public static InfoSheet MacSheet(MacState mac)
    {
        var footer = new[] { "Leitura por SSH (chave, sem senha) a cada 15 s com o painel aberto.", "Tela abre o RustDesk (senha pedida por ele, nada salvo); Terminal: ssh mac; Arquivos: pasta compartilhada configurada.",
            "Clique na sala do Mac, acima do cartão, para abrir o T3 dele." };
        if (mac.Online is null) return new InfoSheet(MacConfig.Name, "Lendo…", Theme.TextFaint, null, [], footer);
        if (mac.Pc is not { } pc)
            return new InfoSheet(MacConfig.Name, mac.Online == false ? "Offline" : "Online · sem leitura", mac.Online == false ? Theme.Red : Theme.Amber,
                mac.Online == false ? "O Mac não respondeu na porta 22: desligado, dormindo ou fora do Tailscale." : mac.Problem,
                mac.LastSeen is { } seen ? [new InfoRow("Última leitura", $"há {PcText.Span(DateTimeOffset.Now - seen)}", seen.ToLocalTime().ToString("dd/MM HH:mm:ss"))] : [], footer);
        var sheet = InfoSheets.Computer(pc, MacConfig.Name);
        var rows = sheet.Rows.Where(row => row.Label != "Mais RAM").ToList();
        rows.Insert(0, new InfoRow("Endereço", MacConfig.Host, MacConfig.User is { } user ? "Tailscale · usuário " + user : "Tailscale"));
        return sheet with { Rows = rows, Notes = footer };
    }

    private static void Row(Graphics g, float x, float right, float y, float column, string label, double percent, string value, string extra,
        Color color, Color extraColor, bool activity = false)
    {
        // Label, values and the bar's middle on one line (baseline y + 14; bar 8 px centred on the letters).
        var baseline = y + 14;
        Theme.OnBaseline(g, label, Theme.Font("mono", 13.5f, FontStyle.Bold), Theme.Text, x, baseline);
        var font = Theme.Font("mono", 13f, FontStyle.Bold);
        var small = Theme.Font("mono", 12.5f);
        // CPU/GPU: percentage beside the bar, temperature at the edge. RAM/drives: one value at the edge.
        var bar = new RectangleF(x + 40, y + 5, right - x - 40 - column - 8, 8);
        Bar(g, bar, percent, color);
        if (activity)
            using (var dot = new SolidBrush(Theme.Green)) g.FillEllipse(dot, bar.Right - 7, bar.Y + 2, 5, 5);
        if (extra.Length > 0)
        {
            Theme.OnBaselineRight(g, value, font, Theme.Text, right - 50, baseline);
            Theme.OnBaselineRight(g, extra, small, extraColor, right, baseline);
        }
        else Theme.OnBaselineRight(g, value, small, extraColor, right, baseline);
    }

    private static Font GateFont => Theme.Font("mono", 11f, FontStyle.Bold);

    /// <summary>The gate's text as the Mac's footer shows it in <paramref name="room"/> (TaskFooter.RestWordings).</summary>
    internal static string GateRest(Graphics g, string rest, float room) => TaskFooter.Fit(rest, room, t => Theme.TextWidth(g, t, GateFont));

    /// <summary>Room for the gate's text on a Mac card of this width (the same box TaskBox draws in).</summary>
    internal static float MacGateRoom(float cardWidth) => Theme.FooterBox(new RectangleF(0, 0, cardWidth, 296)).Width - Theme.FooterTextX - 12;

    private static void TaskBox(Graphics g, RectangleF box, PcSnapshot pc, int frame, bool mac = false)
    {
        var now = DateTimeOffset.Now;
        var task = pc.Task;
        var alert = pc.Alerts.FirstOrDefault();
        if (!Theme.PaintModernFooterBox(g, box, alert is not null ? Theme.Red : null))
        using (var path = Theme.Rounded(box, 10))
        {
            using var fill = new SolidBrush(Color.FromArgb(13, 16, 28));
            g.FillPath(fill, path);
            using var pen = new Pen(alert is not null ? Color.FromArgb(150, Theme.Red) : Color.FromArgb(44, 52, 76), 2f);
            g.DrawPath(pen, path);
        }
        // Film strip: lit while a job runs.
        var tone = task is null ? Theme.TextFaint : task.Kind == TaskKind.Heavy ? Theme.Amber : Theme.Orange;
        var strip = new RectangleF(box.X + Theme.FooterIconX - 13, box.Y + (box.Height - 20) / 2, 26, 20);
        var old = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.None;
        using (var pen = new Pen(tone, 2.4f)) g.DrawRectangle(pen, strip.X, strip.Y, strip.Width, strip.Height);
        using (var hole = new SolidBrush(tone))
            for (var i = 0; i < 3; i++)
            {
                var shift = task is null ? 0 : frame % 4 * 2;
                var hx = strip.X + 3 + (i * 8 + shift) % 22;
                g.FillRectangle(hole, hx, strip.Y + 3, 3, 3);
                g.FillRectangle(hole, hx, strip.Bottom - 6, 3, 3);
            }
        g.SmoothingMode = old;

        // same box, label line and text line as the RENOVA EM box of the agent cards (Theme.FooterBox).
        var x = box.X + Theme.FooterTextX;
        var right = box.Right - 12;
        var top = Theme.FooterLabelBaseline(box);
        var bottom = Theme.FooterMainBaseline(box);
        // The shared render gate (and a render outside it) on the Mac's footer: the wording is TaskFooter.Gate.
        var gate = mac && alert is null
            ? TaskFooter.Gate(TaskFooter.Compose(task, null, now, task is null ? null : TaskFooter.Raw(task, now)), pc, now)
                ?? (task is null && pc.GpuPercent >= 90 ? new TaskFooter.Line("GPU OCUPADA", false, false, null, "", "Sem render detectado") : null)
            : null;
        if (gate is not null)
        {
            var font = GateFont;
            var available = right - x;
            if (gate.Percent.Length > 0)
            {
                available -= Theme.TextWidth(g, gate.Percent, font) + 6;
                Theme.OnBaselineRight(g, gate.Percent, font, Theme.Label, right, top);
            }
            Theme.OnBaseline(g, gate.Label, Theme.FooterLabelFont, Theme.FooterLabelInk, x, top, Math.Max(0, available));
            // A narrow card says a shorter wording whole ("Fora · Fila: Luna") before anything ends in "…".
            Theme.OnBaseline(g, GateRest(g, gate.Rest, right - x), font, Theme.Text, x, bottom, right - x);
            return;
        }
        var label = alert is not null ? alert.Title.ToUpperInvariant() : task is not null ? task.Label.ToUpperInvariant() : "TAREFA PESADA";
        var when = task is null ? "" : task.Eta is { } eta ? $"faltam {(task.EtaEstimated ? "~" : "")}{PcText.Span(eta)}" : $"há {task.Elapsed(now)}";
        var whenFont = Theme.Font("mono", 11f);
        var whenWidth = when.Length == 0 ? 0 : Theme.TextWidth(g, when, whenFont) + 8;
        Theme.OnBaseline(g, label, Theme.FooterLabelFont, alert is not null ? Theme.Red : Theme.FooterLabelInk, x, top, right - x - whenWidth);
        if (task is not null)
        {
            Theme.OnBaselineRight(g, when, whenFont, Theme.Label, right, top);
            Theme.OnBaseline(g, (task.Title ?? task.Process) + (task.Progress is { } done ? $" · {done * 100:0}%" : ""),
                Theme.Font("mono", 12.5f, FontStyle.Bold), Color.FromArgb(246, 248, 252), x, bottom, right - x);
            if (task.Progress is { } p)
            {
                var bar = new RectangleF(x, box.Bottom - 7, right - x, 3);
                using var back = new SolidBrush(TrackColor);
                g.FillRectangle(back, bar);
                using var filled = new SolidBrush(Theme.Orange);
                g.FillRectangle(filled, bar.X, bar.Y, bar.Width * (float)Math.Clamp(p, 0, 1), bar.Height);
            }
        }
        else if (alert is not null) Theme.OnBaseline(g, alert.Text, Theme.Font("mono", 11.5f), Theme.Text, x, bottom, right - x);
        else Theme.OnBaseline(g, "nenhuma no momento", Theme.Font("mono", 12.5f), Theme.TextDim, x, bottom, right - x);
    }

    // ---------------------------------------------------------------- server room (scene)

    private static readonly Dictionary<int, SolidBrush> Brushes = [];

    private static void Fill(Graphics g, Color color, float x, float y, float width, float height)
    {
        if (width <= 0 || height <= 0) return;
        if (!Brushes.TryGetValue(color.ToArgb(), out var brush))
        {
            if (Brushes.Count > 256) { foreach (var old in Brushes.Values) old.Dispose(); Brushes.Clear(); }
            Brushes[color.ToArgb()] = brush = new SolidBrush(color);
        }
        g.FillRectangle(brush, x, y, width, height);
    }

    private static void Block(Graphics g, float x, float y, float width, float height, Color front)
    {
        Fill(g, Theme.Mix(front, Color.White, .20f), x + 2, y - 2, width, 2);
        Fill(g, Theme.Mix(front, Color.Black, .35f), x + width, y, 2, height);
        Fill(g, front, x, y, width, height);
    }

    /// <summary>
    /// The machine as a small server room: one rack per resource. Lit units = load, light colour = how tight it is,
    /// the wall screen plots the real CPU and GPU history, the sign lights only while a render is detected.
    /// </summary>
    public static void Scene(Graphics g, RectangleF dest, PcSnapshot? pc, IReadOnlyList<PcSample> history, PcLimits limits, int frame, SkyState? sky = null) =>
        Scene(g, dest, pc, history, limits, frame, sky, PcRoom, mac: null);

    /// <summary>
    /// Draws the Mac's room: the same server room, racks lit by the Mac's readings, and the Mac itself on a
    /// shelf by the window where the technician stands in the computer's room. Offline: racks dark, its light off.
    /// </summary>
    public static void MacScene(Graphics g, RectangleF dest, MacState mac, int frame, SkyState? sky = null) =>
        Scene(g, dest, mac.Pc, [], new PcLimits(85, 97, 90, 30), frame, sky, MacRoom, mac);

    private static void Scene(Graphics g, RectangleF dest, PcSnapshot? pc, IReadOnlyList<PcSample> history, PcLimits limits, int frame, SkyState? sky,
        RoomCache cache, MacState? mac)
    {
        if (Room.Value is { } room)
        {
            SceneArt(g, dest, room, pc, history, limits, frame, sky, cache, mac);
            return;
        }
        // The room is over a thousand small rectangles; the panel repaints its scene several times a second. So it is
        // drawn once per reading (and per blink step) into a bitmap at screen size, and the frames in between copy it.
        var scale = g.Transform.Elements[0];
        var (pw, ph) = (Math.Max(1, (int)Math.Ceiling(dest.Width * scale)), Math.Max(1, (int)Math.Ceiling(dest.Height * scale)));
        var phase = frame / 3;
        if (cache.Scene is null || cache.Scene.Width != pw || cache.Scene.Height != ph || !ReferenceEquals(cache.Pc, pc) || cache.Phase != phase || cache.Limits != limits || !Equals(cache.Mac, mac))
        {
            if (cache.Scene is null || cache.Scene.Width != pw || cache.Scene.Height != ph)
            {
                cache.Scene?.Dispose();
                cache.Scene = new Bitmap(pw, ph, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
            }
            using var sg = Graphics.FromImage(cache.Scene);
            DrawScene(sg, new RectangleF(0, 0, pw, ph), pc, history, limits, phase);
            (cache.Pc, cache.Phase, cache.Limits, cache.Mac) = (pc, phase, limits, mac);
        }
        var state = g.Save();
        g.InterpolationMode = InterpolationMode.NearestNeighbor;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        g.DrawImage(cache.Scene, dest);
        g.Restore(state);
    }

    /// <summary>What one room keeps between frames (the computer's and the Mac's each have their own).</summary>
    private sealed class RoomCache
    {
        public Bitmap? Scene, Night, Day;
        public PcSnapshot? Pc;
        public MacState? Mac;
        public int Phase = -1;
        public PcLimits Limits;
        public string Key = "";
        public readonly RoomLight.Cache Mix = new();

        public void Release()
        {
            Night?.Dispose(); Night = null;
            Day?.Dispose(); Day = null;
            Mix.Dispose();
            Scene?.Dispose(); Scene = null;
            (Pc, Mac, Key, Phase) = (null, null, "", -1);
        }
    }

    private static readonly RoomCache PcRoom = new(), MacRoom = new();

    // ------------------------------------------------ voxel server room (assets\voxel-pc-room.png, optional)

    /// <summary>Night plate (lamps on), optional day plate, and the window glass in source pixels.</summary>
    private sealed record RoomArt(Bitmap Night, Bitmap? Day, RectangleF Window);

    private const int RoomW = 498, RoomH = 381;
    // Measured on the plate (source px): the three plain rack doors, the wall screen and its bezel lamp.
    // the racks are 18% narrower and pushed right, to give the technician room by the window.
    private static readonly RectangleF[] RackDoors = [new(243, 126, 57, 212), new(332, 126, 57, 212), new(421, 126, 57, 212)];

    private static Lazy<RoomArt?> Room = new(LoadRoom);

    private static RoomArt? LoadRoom()
    {
        var assembly = System.Reflection.Assembly.GetExecutingAssembly();
        var names = assembly.GetManifestResourceNames();
        Bitmap? Read(string file)
        {
            var resource = names.FirstOrDefault(n => n.EndsWith("." + file, StringComparison.OrdinalIgnoreCase));
            if (resource is null) return null;
            using var stream = Cast.Open(assembly, resource);
            using var source = new Bitmap(stream);
            var image = new Bitmap(source.Width, source.Height, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
            using var graphics = Graphics.FromImage(image);
            graphics.CompositingMode = CompositingMode.SourceCopy;
            graphics.DrawImage(source, new Rectangle(0, 0, source.Width, source.Height));
            return image;
        }
        var night = Read("voxel-pc-room.png");
        if (night is null || night.Width != RoomW || night.Height != RoomH) { night?.Dispose(); return null; }
        var day = Read("voxel-pc-room-day.png");
        if (day is not null && day.Size != night.Size) { day.Dispose(); day = null; }
        return new RoomArt(night, day, GlassOf(night, slow: false));
    }

    /// <summary>
    /// The window glass: the box around the plate's see-through pixels, two more on every side.
    /// read from the bitmap's memory in one go; GetPixel was called 190 thousand times at every load of the
    /// room (each time the panel opens again after the idle release). <paramref name="slow"/> is the old way, for the check.
    /// </summary>
    private static RectangleF GlassOf(Bitmap night, bool slow)
    {
        int minX = int.MaxValue, minY = int.MaxValue, maxX = -1, maxY = -1;
        void Clear(int x, int y) { minX = Math.Min(minX, x); minY = Math.Min(minY, y); maxX = Math.Max(maxX, x); maxY = Math.Max(maxY, y); }
        if (slow)
        {
            for (var y = 0; y < night.Height; y++)
                for (var x = 0; x < night.Width; x++)
                    if (night.GetPixel(x, y).A < 128) Clear(x, y);
        }
        else
        {
            // The plate is 32-bit with alpha (see Read above): the fourth byte of each pixel is the alpha GetPixel gives.
            var bits = night.LockBits(new Rectangle(0, 0, night.Width, night.Height), System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
            try
            {
                var row = new byte[night.Width * 4];
                for (var y = 0; y < night.Height; y++)
                {
                    System.Runtime.InteropServices.Marshal.Copy(bits.Scan0 + y * bits.Stride, row, 0, row.Length);
                    for (var x = 0; x < night.Width; x++)
                        if (row[x * 4 + 3] < 128) Clear(x, y);
                }
            }
            finally { night.UnlockBits(bits); }
        }
        return maxX < 0 ? RectangleF.Empty : new RectangleF(minX - 2, minY - 2, maxX - minX + 5, maxY - minY + 5);
    }

    /// <summary>Check: the window glass read the new way and the old one (null without the room's art).</summary>
    internal static (RectangleF Fast, RectangleF Slow)? GlassCheck() =>
        Room.Value is { } room ? (room.Window, GlassOf(room.Night, slow: true)) : null;

    private static Bitmap ScaleRoom(Bitmap source, int width, int height)
    {
        var target = new Bitmap(width, height, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
        using var graphics = Graphics.FromImage(target);
        graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
        graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
        using var wrap = new System.Drawing.Imaging.ImageAttributes();
        wrap.SetWrapMode(WrapMode.TileFlipXY);
        graphics.DrawImage(source, new Rectangle(0, 0, width, height), 0, 0, source.Width, source.Height, GraphicsUnit.Pixel, wrap);
        return target;
    }

    /// <summary>
    /// The server room as a voxel plate like the other rooms (own window, lamps that follow the sky, a cat), with the
    /// live parts drawn on top: rack units lit by load, temperatures on the doors, CPU/GPU history on the wall screen.
    /// </summary>
    private static void SceneArt(Graphics g, RectangleF dest, RoomArt room, PcSnapshot? pc, IReadOnlyList<PcSample> history, PcLimits limits, int frame, SkyState? sky,
        RoomCache cache, MacState? mac)
    {
        float scale, offsetX, offsetY;
        using (var m = g.Transform) { scale = m.Elements[0]; offsetX = m.OffsetX; offsetY = m.OffsetY; }
        var (pw, ph) = (Math.Max(1, (int)Math.Round(dest.Width * scale)), Math.Max(1, (int)Math.Round(dest.Height * scale)));
        var phase = frame / 3;
        var lively = sky is { Weather: Weather.Rain or Weather.Drizzle or Weather.Storm or Weather.Snow };
        var key = $"{pw}x{ph}|{phase}|{sky?.Key}|{(lively ? frame : frame / 8)}|{RoomLight.Key(sky)}";
        if (cache.Scene is null || cache.Scene.Width != pw || cache.Scene.Height != ph || cache.Night is null)
        {
            cache.Scene?.Dispose(); cache.Night?.Dispose(); cache.Day?.Dispose();
            cache.Scene = new Bitmap(pw, ph, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
            cache.Night = ScaleRoom(room.Night, pw, ph);
            cache.Day = room.Day is null ? null : ScaleRoom(room.Day, pw, ph);
            cache.Pc = null;
            cache.Key = "";
        }
        if (!ReferenceEquals(cache.Pc, pc) || key != cache.Key || cache.Limits != limits || !Equals(cache.Mac, mac))
        {
            using var sg = Graphics.FromImage(cache.Scene);
            sg.Clear(Color.FromArgb(8, 10, 18));
            sg.SmoothingMode = SmoothingMode.None;
            sg.ScaleTransform(pw / (float)RoomW, ph / (float)RoomH);
            if (sky is not null && !room.Window.IsEmpty)
                VoxelOffice.DrawSky(sg, room.Window, sky, lively ? frame : frame / 8 * 8, celestial: false, seed: 4);
            sg.ResetTransform();
            sg.DrawImage(cache.Mix.Get(cache.Day, cache.Night!, sky), new Rectangle(0, 0, pw, ph));
            sg.ScaleTransform(pw / (float)RoomW, ph / (float)RoomH);
            sg.PixelOffsetMode = PixelOffsetMode.Half;
            DrawRoomLive(sg, pc, history, limits, phase, percents: mac is not null);
            if (mac is not null) DrawMacMini(sg, mac, phase);
            (cache.Pc, cache.Key, cache.Limits, cache.Mac) = (pc, key, limits, mac);
        }
        var state = g.Save();
        g.ResetTransform();
        g.InterpolationMode = InterpolationMode.NearestNeighbor;
        var target = new Rectangle((int)Math.Round(dest.X * scale + offsetX), (int)Math.Round(dest.Y * scale + offsetY), pw, ph);
        g.DrawImage(cache.Scene, target);
        // The technician moves every frame, so he is drawn over the cached room instead of into it (the computer's room only).
        g.SetClip(target);
        if (mac is null) PcTech.Draw(g, target, pc);
        g.Restore(state);
    }

    /// <summary>
    /// The Mac on a low shelf below the window (room plate pixels): a small silver box seen from the front, its
    /// light on while it answers, a cable to the racks, and the name on the wall.
    /// </summary>
    private static void DrawMacMini(Graphics g, MacState mac, int phase)
    {
        var online = mac.Online == true;
        // Shelf: top at y 300, two legs down to the floor line (352).
        Block(g, 34, 300, 170, 10, Color.FromArgb(58, 66, 92));
        Fill(g, Color.FromArgb(40, 46, 66), 44, 310, 8, 42);
        Fill(g, Color.FromArgb(40, 46, 66), 186, 310, 8, 42);
        Fill(g, Color.FromArgb(6, 8, 14), 30, 350, 180, 4);
        // The Mac: 5 x 5 inches and 2 high, so a wide low box; the top face lighter, a dark band at the foot.
        const float mx = 62, my = 268, mw = 112, mh = 32;
        Fill(g, Color.FromArgb(10, 12, 20), mx + 4, my + mh, mw, 3);                                   // shadow on the shelf
        Fill(g, Color.FromArgb(214, 220, 232), mx + 4, my - 6, mw, 6);                                 // top face
        Fill(g, Color.FromArgb(150, 158, 176), mx + mw, my - 4, 4, mh);                                // side
        Fill(g, Color.FromArgb(186, 194, 210), mx, my, mw, mh);                                        // front
        Fill(g, Color.FromArgb(160, 168, 186), mx, my + mh - 6, mw, 6);                                // foot band
        // Front: two USB-C ports and the headphone jack on the left, the light on the right.
        Fill(g, Color.FromArgb(70, 76, 94), mx + 12, my + 12, 7, 4);
        Fill(g, Color.FromArgb(70, 76, 94), mx + 24, my + 12, 7, 4);
        Fill(g, Color.FromArgb(70, 76, 94), mx + 38, my + 12, 4, 4);
        var busy = mac.Pc?.Task is not null;
        var lamp = !online ? Color.FromArgb(70, 76, 94) : busy && phase % 2 == 0 ? Theme.Orange : Color.FromArgb(236, 244, 255);
        if (online) Fill(g, Color.FromArgb(60, lamp), mx + mw - 20, my + 8, 12, 12);
        Fill(g, lamp, mx + mw - 16, my + 12, 4, 4);
        // Network cable to the first rack.
        var cable = online ? Color.FromArgb(70, 120, 200) : Color.FromArgb(48, 54, 76);
        Fill(g, cable, mx + mw + 4, my + 16, 30, 3);
        Fill(g, cable, mx + mw + 31, my + 16, 3, 48);
        Fill(g, cable, mx + mw + 31, my + 61, 18, 3);
        // The name under the window.
        const string name = "MAC";
        PixelFont.Draw(g, name, 38 + (102 - PixelFont.Measure(name, 2, 2)) / 2, 176, 2, online ? Color.FromArgb(226, 232, 244) : Color.FromArgb(90, 100, 126), 2);
        if (!online)
        {
            const string off = "OFFLINE";
            PixelFont.Draw(g, off, 38 + (102 - PixelFont.Measure(off, 2, 2)) / 2, 196, 2, mac.Online is null ? Color.FromArgb(90, 100, 126) : Theme.Red, 2);
        }
    }

    private static void DrawRoomLive(Graphics g, PcSnapshot? pc, IReadOnlyList<PcSample> history, PcLimits limits, int frame, bool percents = false)
    {
        // the wall screen is gone - the technician stands there now, full size.

        // Racks: CPU, GPU, memory. Lit units = load; the reading itself sits at the foot of each door.
        // The Mac has no temperature without administrator rights: its doors show the load instead.
        var footInk = Color.FromArgb(150, 166, 200);
        var racks = new (string Name, double? Load, Color Calm, string Foot, Color FootColor)[]
        {
            ("CPU", pc?.CpuPercent, Accent, percents ? pc is null ? "--" : $"{pc.CpuPercent:0}%" : pc?.CpuTempC is { } ct ? $"{ct:0}C" : "--", percents ? footInk : TempColor(pc?.CpuTempC, limits.CpuTemp)),
            ("GPU", pc is { HasGpu: true } ? pc.GpuPercent ?? 0 : null, Theme.Green, percents ? pc?.GpuPercent is { } gp ? $"{gp:0}%" : "--" : pc?.GpuTempC is { } gt ? $"{gt:0}C" : "--", percents ? footInk : TempColor(pc?.GpuTempC, limits.GpuTemp)),
            ("MEM", pc?.RamPercent, Theme.Purple, pc?.RamPercent is { } ram ? $"{ram:0}%" : "--", footInk),
        };
        const int units = 6;
        for (var i = 0; i < racks.Length; i++)
        {
            var (name, load, calm, foot, footColor) = racks[i];
            var door = RackDoors[i];
            Fill(g, Color.FromArgb(10, 14, 22), door.X, door.Y, door.Width, door.Height);
            var lit = load is { } l ? (int)Math.Ceiling(Math.Clamp(l, 0, 100) / 100 * units) : 0;
            var color = load is { } lv ? LoadColor(lv, calm) : Theme.TextFaint;
            PixelFont.Draw(g, name, door.X + (door.Width - PixelFont.Measure(name, 3, 3)) / 2, door.Y + 6, 3, load is null ? Theme.TextFaint : Theme.Mix(color, Color.White, 0.25f), 3);
            for (var u = 0; u < units; u++)
            {
                var uy = door.Y + 30 + (units - 1 - u) * 25;
                var on = u < lit;
                Fill(g, Color.FromArgb(34, 42, 62), door.X + 5, uy, door.Width - 10, 20);
                Fill(g, Color.FromArgb(22, 28, 44), door.X + 5, uy + 17, door.Width - 10, 3);
                var blink = on && (frame + u * 3 + i * 5) % (load >= 75 ? 2 : 4) != 0;
                Fill(g, on ? blink ? Theme.Mix(color, Color.White, 0.25f) : Theme.Mix(color, Color.Black, 0.45f) : Color.FromArgb(52, 58, 80), door.X + 9, uy + 6, 7, 7);
                // As many vents as the door holds (four on the old wide doors, three on the narrow ones).
                for (var v = 0; door.X + 21 + v * 10 + 7 <= door.Right - 6; v++)
                    Fill(g, on ? Theme.Mix(color, Color.FromArgb(40, 47, 70), 0.3f) : Color.FromArgb(26, 32, 50), door.X + 21 + v * 10, uy + 6, 7, 7);
            }
            PixelFont.Draw(g, foot, door.X + (door.Width - PixelFont.Measure(foot, 3, 3)) / 2, door.Bottom - 22, 3, footColor, 3);
        }
        // Drive light on the memory rack: blinks with real disk activity.
        if (pc?.Disks.Any(d => d.ActivePercent is >= 15 || d.IoBps > 5 * 1024 * 1024) == true && frame % 2 == 0)
            Fill(g, Theme.Amber, RackDoors[2].Right - 12, RackDoors[2].Y + 8, 7, 7);
    }

    /// <summary>Panel hidden for a while: give the cached room back.</summary>
    public static void ReleaseScene()
    {
        PcRoom.Release();
        MacRoom.Release();
        PcTech.Release();
        if (Room.IsValueCreated && Room.Value is { } art) { art.Night.Dispose(); art.Day?.Dispose(); }
        Room = new Lazy<RoomArt?>(LoadRoom);
        foreach (var brush in Brushes.Values) brush.Dispose();
        Brushes.Clear();
    }

    private static void DrawScene(Graphics g, RectangleF dest, PcSnapshot? pc, IReadOnlyList<PcSample> history, PcLimits limits, int frame)
    {
        const float W = 145f, H = 109f; // drawn on a 2-px grid, like the pixel studio beside it
        var saved = g.Save();
        g.SetClip(dest, CombineMode.Intersect);
        g.TranslateTransform(dest.X, dest.Y);
        g.ScaleTransform(dest.Width / W, dest.Height / H);
        g.SmoothingMode = SmoothingMode.None;
        g.PixelOffsetMode = PixelOffsetMode.Half;

        Fill(g, Color.FromArgb(16, 21, 36), 0, 0, W, H);
        Fill(g, Color.FromArgb(30, 38, 60), 0, 0, 3, 86);            // corner post shared with the studio
        for (var x = 9; x < W; x += 12) Fill(g, Color.FromArgb(19, 25, 42), x, 0, 1, 85); // wall panels
        Fill(g, Color.FromArgb(11, 14, 24), 0, 85, W, 24);
        for (var y = 85; y < H; y += 6)
            for (var x = 0; x < W; x += 12)
                Fill(g, Color.FromArgb(17 + ((x / 12 + y / 6) % 2) * 4, 22, 36), x, y, 11, 5);
        Fill(g, Color.FromArgb(34, 44, 68), 2, 83, W - 2, 2);
        // Cable tray under the ceiling.
        Fill(g, Color.FromArgb(28, 34, 52), 3, 7, W - 3, 3);
        for (var x = 6; x < W; x += 9) Fill(g, Color.FromArgb(40, 48, 70), x, 10, 1, 2);

        // Wall screen: CPU (cyan) and GPU (orange) over the last minutes.
        Block(g, 11, 20, 32, 24, Color.FromArgb(46, 54, 78));
        var screen = new RectangleF(13, 22, 28, 20);
        Fill(g, Color.FromArgb(8, 12, 22), screen.X, screen.Y, screen.Width, screen.Height);
        if (history.Count > 1)
        {
            var span = TimeSpan.FromMinutes(5);
            var end = history[^1].At;
            foreach (var (pick, color) in new (Func<PcSample, double?>, Color)[] { (s => s.Gpu, Theme.Orange), (s => s.Cpu, Accent) })
            {
                var lastX = -1;
                foreach (var s in history)
                {
                    if (pick(s) is not { } v) continue;
                    var px = (int)(screen.Right - 1 - (end - s.At).TotalSeconds / span.TotalSeconds * (screen.Width - 1));
                    if (px < screen.X || px == lastX) continue;
                    lastX = px;
                    Fill(g, color, px, screen.Bottom - 1 - (float)Math.Round(Math.Clamp(v, 0, 100) / 100 * (screen.Height - 2)), 1, 1);
                }
            }
        }
        Fill(g, Color.FromArgb(46, 54, 78), 25, 46, 4, 3);
        // Temperatures under the screen, as read.
        if (pc is not null)
        {
            PixelFont.Draw(g, "CPU", 10, 52, 1, Color.FromArgb(104, 118, 152), 1);
            PixelFont.Draw(g, pc.CpuTempC is { } ct ? $"{ct:0}C" : "--", 31, 52, 1, TempColor(pc.CpuTempC, limits.CpuTemp), 1);
            PixelFont.Draw(g, "GPU", 10, 62, 1, Color.FromArgb(104, 118, 152), 1);
            PixelFont.Draw(g, pc.GpuTempC is { } gt ? $"{gt:0}C" : "--", 31, 62, 1, TempColor(pc.GpuTempC, limits.GpuTemp), 1);
        }

        // Racks: CPU, GPU, memory/drives.
        var racks = new (string Name, double? Load, Color Calm)[]
        {
            ("CPU", pc?.CpuPercent, Accent), ("GPU", pc is { HasGpu: true } ? pc.GpuPercent ?? 0 : null, Theme.Green), ("MEM", pc?.RamPercent, Theme.Purple)
        };
        for (var i = 0; i < racks.Length; i++)
        {
            var (name, load, calm) = racks[i];
            // Three racks between x = 54 and 133: a clear margin on both sides of the room.
            var rx = 54 + i * 28;
            const int top = 22, units = 7;
            Fill(g, Color.FromArgb(6, 8, 14), rx - 1, 86, 27, 3);                     // shadow
            Block(g, rx, top, 23, 64, Color.FromArgb(34, 40, 60));
            Fill(g, Color.FromArgb(22, 27, 42), rx + 2, top + 2, 19, 60);
            var lit = load is { } l ? (int)Math.Ceiling(Math.Clamp(l, 0, 100) / 100 * units) : 0;
            var color = load is { } lv ? LoadColor(lv, calm) : Theme.TextFaint;
            for (var u = 0; u < units; u++)
            {
                var uy = top + 4 + (units - 1 - u) * 8;
                var on = u < lit;
                Fill(g, Color.FromArgb(40, 47, 70), rx + 3, uy, 17, 6);
                Fill(g, Color.FromArgb(28, 33, 50), rx + 3, uy + 5, 17, 1);
                // Activity light flickers only on lit units; the vents show how many units are in use.
                var blink = on && (frame + u * 3 + i * 5) % (load >= 75 ? 2 : 4) != 0;
                Fill(g, on ? blink ? Theme.Mix(color, Color.White, 0.25f) : Theme.Mix(color, Color.Black, 0.45f) : Color.FromArgb(52, 58, 80), rx + 5, uy + 2, 2, 2);
                for (var v = 0; v < 4; v++)
                    Fill(g, on ? Theme.Mix(color, Color.FromArgb(40, 47, 70), 0.3f) : Color.FromArgb(30, 36, 54), rx + 9 + v * 3, uy + 2, 2, 2);
            }
            PixelFont.Draw(g, name, rx + 12 - PixelFont.Measure(name, 1, 1) / 2, 12, 1, load is null ? Theme.TextFaint : Theme.Mix(color, Color.White, 0.25f), 1);
        }
        // Drive light on the memory rack: blinks with real disk activity.
        if (pc?.Disks.Any(d => d.ActivePercent is >= 15 || d.IoBps > 5 * 1024 * 1024) == true && frame % 2 == 0)
            Fill(g, Theme.Amber, 54 + 2 * 28 + 3, 82, 3, 2);

        // "RENDER" sign: lit only while a render/export is detected.
        var rendering = pc?.Task is { Kind: TaskKind.Render or TaskKind.Export };
        Block(g, 9, 73, 40, 9, rendering ? Color.FromArgb(74, 32, 12) : Color.FromArgb(26, 31, 46));
        PixelFont.Draw(g, "RENDER", 12, 74, 1, rendering ? frame % 3 < 2 ? Theme.Orange : Theme.Mix(Theme.Orange, Color.Black, 0.5f) : Color.FromArgb(52, 60, 82), 1);
        // Room lamp = the verdict.
        var lamp = pc is null ? Theme.TextFaint : VerdictColor(pc.Verdict);
        Fill(g, Color.FromArgb(40 + frame % 4 * 8, lamp), 11, 12, 6, 6);
        Fill(g, lamp, 13, 14, 2, 2);
        // Right-aligned with the last rack, so the word keeps the same margin as the racks.
        PixelFont.Draw(g, "DATACENTER", 133 - PixelFont.Measure("DATACENTER", 1, 1), 96, 1, Color.FromArgb(72, 88, 120), 1);
        g.Restore(saved);
    }

    // ---------------------------------------------------------------- side dock cell

    /// <summary>Slim: one track for the tightest resource. Wide: CPU outside, GPU inside, the tightest one in text.</summary>
    public static void DockCell(Graphics g, PcSnapshot? pc, float top, float cell, float wideWidth, bool wide, int frame)
    {
        var (name, percent) = pc?.Tightest ?? ("", 0);
        var alert = pc is { Alerts.Count: > 0 };
        var color = pc is null ? Theme.TextFaint : alert ? Theme.Red : LoadColor(percent);
        if (!wide)
        {
            var track = new RectangleF(3, top + 4, 3.6f, cell - 8);
            DockForm.Capsule(g, track, (float)percent / 100f, Color.FromArgb(150, 44, 52, 74), color);
            if (pc?.Task is { Kind: TaskKind.Render or TaskKind.Export })
                using (var dot = new SolidBrush(Theme.Orange)) g.FillEllipse(dot, 2.8f, top - 1, 4, 4);
            return;
        }
        var outer = new RectangleF((wideWidth - 48) / 2f + 1, top + 2, 48, 48);
        var inner = RectangleF.Inflate(outer, -7, -7);
        foreach (var (value, rect, stroke, calm) in new[] { (pc?.CpuPercent, outer, 5f, Accent), (pc?.GpuPercent, inner, 4f, Theme.Mix(Accent, Color.White, 0.35f)) })
        {
            using (var back = new Pen(TrackColor, stroke)) g.DrawEllipse(back, rect);
            if (value is not { } v || v < 1) continue;
            using var arc = new Pen(LoadColor(v, calm), stroke) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            g.DrawArc(arc, rect, -90, 360f * (float)Math.Clamp(v, 0, 100) / 100f);
        }
        Glyph(g, RectangleF.Inflate(inner, -6, -6), pc?.Task is { Kind: TaskKind.Render or TaskKind.Export } && frame % 2 == 0 ? Theme.Orange : Accent, 5);
        var text = pc is null ? "--" : $"{percent:0}%";
        PixelFont.Draw(g, text, (wideWidth - PixelFont.Measure(text, 2, 2)) / 2f + 1, top + 58, 2, pc is null ? Theme.TextFaint : alert ? Theme.Red : percent >= 75 ? color : Theme.Text, 2);
        if (name.Length > 0)
        {
            var font = Theme.Font("mono", 10f);
            using var brush = new SolidBrush(Theme.Label);
            g.DrawString(name, font, brush, (wideWidth - g.MeasureString(name, font).Width) / 2f, top + 77);
        }
    }

    // ---------------------------------------------------------------- text details (tooltip of the panel card)

    public static string Details(PcSnapshot? pc)
    {
        if (pc is null) return "Computador · lendo sensores…";
        var now = DateTimeOffset.Now;
        var lines = new List<string>
        {
            $"Computador · {pc.VerdictLabel.ToLowerInvariant()}",
            pc.Advice,
            "",
            $"CPU: {pc.CpuPercent:0}%" + (pc.CpuMhz is { } mhz ? $" · {mhz / 1000:0.0} GHz" : "") + (pc.CpuTempC is { } ct ? $" · {ct:0}°C" : " · temperatura indisponível"),
        };
        if (pc.HasGpu)
            lines.Add($"GPU{(pc.GpuName is { } n ? " " + n : "")}: {pc.GpuPercent:0}%" + (pc.GpuTempC is { } gt ? $" · {gt:0}°C" : "") +
                      (pc.VramUsedMb is { } vu ? $" · VRAM {PcText.Mb(vu)}" + (pc.VramTotalMb is { } vt ? $" de {PcText.Mb(vt)}" : "") : "") +
                      (pc.GpuWatts is { } w ? $" · {w:0} W" : ""));
        else lines.Add("GPU: sem leitura neste computador");
        lines.Add($"Memória: {PcText.Gb(pc.RamUsedGb)} de {PcText.Gb(pc.RamTotalGb)} GB ({pc.RamPercent:0}%) · {PcText.Gb(pc.RamTotalGb - pc.RamUsedGb)} GB disponíveis");
        foreach (var d in pc.Disks)
            lines.Add($"Disco {d.Letter}: {PcText.Gb(d.FreeGb)} GB livres de {PcText.Gb(d.TotalGb)} ({d.UsedPercent:0}% usado)" +
                      (d.ReadBps is not null ? $" · leitura {PcText.Rate(d.ReadBps ?? 0)} · gravação {PcText.Rate(d.WriteBps ?? 0)}" : ""));
        if (pc.OnBattery == true) lines.Add($"Na bateria ({pc.BatteryPercent}%): o desempenho fica limitado fora da tomada.");
        lines.Add("");
        if (pc.Task is { } task)
        {
            lines.Add($"{task.Line}{(task.Origin is { } o ? " · via " + o : "")} · há {task.Elapsed(now)}" +
                      (task.Eta is { } eta ? $" · faltam {(task.EtaEstimated ? "~" : "")}{PcText.Span(eta)}" : ""));
            lines.Add(task.FromScript ? "Progresso informado pelo script de render." : task.Kind == TaskKind.Heavy
                ? "Detectado pelo uso sustentado do processo, sem saber o que ele faz."
                : "Detectado pelo processo em execução. Tempo restante só aparece quando o script informa o progresso.");
        }
        else lines.Add("Nenhuma renderização ou tarefa pesada detectada.");
        if (pc.TopCpu.Count > 0) lines.Add("Mais CPU: " + string.Join(", ", pc.TopCpu.Take(3).Select(p => $"{p.Name} {p.CpuPercent:0}%")));
        if (pc.TopMemory.Count > 0) lines.Add("Mais memória: " + string.Join(", ", pc.TopMemory.Take(3).Select(p => $"{p.Name} {PcText.Mb(p.MemoryMb)}")));
        if (pc.TopGpu.Count > 0) lines.Add("Mais GPU: " + string.Join(", ", pc.TopGpu.Take(3).Select(p => $"{p.Name} {p.GpuPercent:0}%")));
        foreach (var alert in pc.Alerts) lines.Add("⚠ " + alert.Text);
        lines.Add("");
        lines.Add("Clique para abrir os gráficos e a lista de processos.");
        lines.Add("Leituras do Windows e do driver NVIDIA; temperatura da CPU pela zona térmica do Windows.");
        return string.Join("\n", lines);
    }
}
