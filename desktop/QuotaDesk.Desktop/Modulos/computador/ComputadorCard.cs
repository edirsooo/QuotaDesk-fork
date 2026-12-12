using System.Globalization;
using AIUsageMonitor;
using Avalonia;
using Avalonia.Media;

namespace QuotaDesk.Desktop.Modulos.Computador;

/// <summary>
/// The "pc" card in the modern panel, drawn with CardKit and Look in the exact visual rhythm of the Windows
/// PcPaint.Card (server glyph, CPU/GPU/RAM/disks aligned on the same bar end, and the bottom heavy-task/alert box).
/// Never performs I/O in Paint: draws only the latest in-memory snapshot.
/// </summary>
internal sealed class ComputadorCard : ModuleCard
{
    public static readonly Color CyanAccent = Look.Rgb(0, 208, 226);
    private static readonly Color TrackColor = Look.Rgb(30, 36, 54);
    private static readonly Color GlyphBg = Look.Rgb(14, 20, 32);

    private readonly object _gate = new();
    private PcSnapshot? _snapshot;
    private bool _cpuTemperatureSeen;
    private bool _gpuTemperatureSeen;
    private PcLimits _limits = new(85, 97, 90, 50);
    private string _title = PcMachineName.DefaultTitle;
    private bool _available = true;

    public override string Id => "pc";
    public override string Name => _title;
    public override Color Accent => CyanAccent;
    public override bool Available => _available;

    /// <summary>Pulses while rendering or at the limit, as PcPaint.Card does on Windows.</summary>
    public override Color? Halo => Snapshot is { Verdict: PcVerdict.Rendering or PcVerdict.Limit } pc ? VerdictColor(pc.Verdict) : null;

    public void Configure(string title, bool available, PcLimits limits)
    {
        lock (_gate)
        {
            _title = string.IsNullOrWhiteSpace(title) ? PcMachineName.DefaultTitle : title;
            _available = available;
            _limits = limits;
        }
    }

    public void SetSnapshot(PcSnapshot? snapshot)
    {
        lock (_gate)
        {
            _snapshot = snapshot;
            _cpuTemperatureSeen |= snapshot?.CpuTempC is not null;
            _gpuTemperatureSeen |= snapshot?.GpuTempC is not null;
        }
    }

    public PcSnapshot? Snapshot
    {
        get { lock (_gate) return _snapshot; }
    }

    public static Color LoadColor(double percent, Color? calm = null) =>
        percent >= 90 ? Look.Red : percent >= 75 ? Look.Amber : calm ?? CyanAccent;

    public static Color TempColor(double? celsius, double limit) =>
        celsius is not { } c ? Look.TextFaint : c >= limit ? Look.Red : c >= limit - 10 ? Look.Amber : CardKit.LabelInk;

    public static Color VerdictColor(PcVerdict verdict) => verdict switch
    {
        PcVerdict.Limit => Look.Red,
        PcVerdict.Rendering => Look.Orange,
        PcVerdict.Busy => Look.Amber,
        _ => Look.Green
    };

    public static string FormatDiskLabel(string letter)
    {
        var mount = letter.Trim();
        return mount is "" or "/" ? "Disco" : mount;
    }

    /// <summary>Where the letters of a row start and end, from the row's y.</summary>
    internal const double RowInkTop = 4, RowInkBottom = 14;

    internal static (double Offset, double Step) RowLayout(int count)
    {
        // The height five rows take on Windows (4 x 23.5), in the middle of the space between the hairline and the box
        // at the foot: the same air above the first row's letters and under the last row's.
        var step = Math.Min(36, 4 * 23.5 / Math.Max(1, count - 1));
        const double top = CardKit.RuleY + CardKit.BodyLift, bottom = CardKit.FooterTop;
        return ((top + bottom - RowInkTop - RowInkBottom - (count - 1) * step) / 2, step);
    }

    internal static string Temperature(double? value, bool sensorSeen) =>
        sensorSeen ? PcText.Temp(value) : "";

    internal static string ResourceSummary(PcSnapshot? pc) =>
        pc is null ? "aguardando leitura" : NoReading(pc) ? "leitura indisponível" : pc.VerdictLabel;

    /// <summary>
    /// Neither CPU nor RAM could be read: "Livre" would be made up. An alert or a render still names the state, because
    /// those come from something that was read.
    /// </summary>
    internal static bool NoReading(PcSnapshot pc) => !double.IsFinite(pc.CpuPercent) && pc.RamTotalGb <= 0
        && pc.Verdict is not (PcVerdict.Limit or PcVerdict.Rendering);

    internal static string StatusText(PcSnapshot? pc) =>
        pc is null ? "Lendo" : NoReading(pc) ? "Sem leitura" : PanelPainter.CardStatusLabel(pc.VerdictLabel);

    internal static Color StatusColor(PcSnapshot? pc) =>
        pc is null || NoReading(pc) ? Look.TextFaint : VerdictColor(pc.Verdict);

    public override void Paint(DrawingContext g, Rect card, CardContext context)
    {
        PcSnapshot? pc;
        PcLimits limits;
        string title;
        bool cpuTemperature, gpuTemperature;
        lock (_gate)
        {
            pc = _snapshot;
            limits = _limits;
            title = _title;
            cpuTemperature = _cpuTemperatureSeen;
            gpuTemperature = _gpuTemperatureSeen;
        }

        // Header: dark server glyph (exact Windows PcPaint.Glyph), title + "?", status line, hairline rule.
        DrawServerGlyph(g, CardKit.IconRect(card), Accent);
        CardKit.Title(g, card, title);
        var status = StatusText(pc);
        var dot = StatusColor(pc);
        var working = pc?.Verdict is PcVerdict.Rendering or PcVerdict.Limit;   // the same rule as Halo
        CardKit.Status(g, CardKit.StatusRect(card), status, Accent, dot, working, context.Pulse);
        CardKit.Rule(g, card);

        using (CardKit.Body(g))
        {
            var x = card.X + CardKit.Inset;
            var right = card.Right - CardKit.Inset;
            if (pc is null)
            {
                Look.OnBaseline(g, "lendo o computador…", 13, false, CardKit.SoftInk, x, card.Y + 124, right - x);
                DrawTaskBox(g, CardKit.FooterRect(card), null, context.Now);
                return;
            }

            var (offset, step) = RowLayout(2 + (pc.HasGpu ? 1 : 0) + Math.Min(2, pc.Disks.Count));
            var y = card.Y + offset;

            var hasRam = pc.RamTotalGb > 0;
            var ramText = hasRam ? $"{PcText.Gb(pc.RamUsedGb)}/{pc.RamTotalGb:0} GB" : "--";
            var diskTexts = pc.Disks.Take(2).Select(d => $"{PcText.Gb(d.FreeGb)} GB livres").ToArray();

            // Every bar ends at the same x: size the value column to fit the widest right-hand text of this reading.
            var maxValWidth = Look.Width(ramText, 12.5, false);
            foreach (var dt in diskTexts) maxValWidth = Math.Max(maxValWidth, Look.Width(dt, 12.5, false));
            var column = Math.Max(98.0, Math.Ceiling(maxValWidth) + 6.0);

            var hasCpu = double.IsFinite(pc.CpuPercent);
            var cpuBar = hasCpu ? pc.CpuPercent : 0.0;
            var cpuText = hasCpu ? $"{pc.CpuPercent:0}%" : "--";
            DrawRow(g, x, right, y, column, "CPU", cpuBar, cpuText, Temperature(pc.CpuTempC, cpuTemperature),
                hasCpu ? LoadColor(pc.CpuPercent) : Look.TextFaint, TempColor(pc.CpuTempC, limits.CpuTemp));
            y += step;

            if (pc.HasGpu)
            {
                var hasGpuPct = pc.GpuPercent is { } gp && double.IsFinite(gp);
                var gpuBar = hasGpuPct ? pc.GpuPercent!.Value : 0.0;
                var gpuText = hasGpuPct ? $"{pc.GpuPercent!.Value:0}%" : "--";
                DrawRow(g, x, right, y, column, "GPU", gpuBar, gpuText, Temperature(pc.GpuTempC, gpuTemperature),
                    hasGpuPct ? LoadColor(gpuBar) : Look.TextFaint, TempColor(pc.GpuTempC, limits.GpuTemp));
                y += step;
            }

            DrawRow(g, x, right, y, column, "RAM", hasRam ? pc.RamPercent : 0, ramText, "",
                hasRam ? LoadColor(pc.RamPercent) : Look.TextFaint, hasRam ? CardKit.LabelInk : Look.TextFaint);
            y += step;

            for (var i = 0; i < Math.Min(2, pc.Disks.Count); i++)
            {
                var disk = pc.Disks[i];
                var low = i == 0 && disk.FreeGb < limits.DiskFreeGb;
                var busy = disk.ActivePercent is >= 20;
                var barColor = low ? Look.Red : i == 0 ? Accent : Look.Mix(Accent, Look.TextFaint, 0.55f);
                var textColor = low ? Look.Red : CardKit.LabelInk;
                DrawRow(g, x, right, y, column, FormatDiskLabel(disk.Letter), disk.UsedPercent, diskTexts[i], "",
                    barColor, textColor, busy);
                y += step;
            }

            DrawTaskBox(g, CardKit.FooterRect(card), pc, context.Now);
        }
    }

    private static void DrawServerGlyph(DrawingContext g, Rect box, Color color)
    {
        CardKit.Fill(g, box, 9, GlyphBg);
        CardKit.Stroke(g, box, 9, Look.Pen(Look.Alpha(150, color), Math.Max(1.2, box.Width / 22.0)));
        var unit = box.Height / 6.2;
        var inset = box.Width * 0.2;
        var bodyBrush = Look.Brush(Look.Mix(color, GlyphBg, 0.25f));
        for (var i = 0; i < 3; i++)
        {
            var uy = box.Y + box.Height * 0.2 + i * unit * 1.35;
            g.FillRectangle(bodyBrush, new Rect(box.X + inset, uy, box.Width - inset * 2, unit));
            var ledBrush = Look.Brush(i == 0 ? Look.Green : GlyphBg);
            g.FillRectangle(ledBrush, new Rect(box.Right - inset - unit * 0.95, uy + unit * 0.25, unit * 0.5, unit * 0.5));
        }
    }

    private static void DrawRow(DrawingContext g, double x, double right, double y, double column,
        string label, double percent, string value, string extra, Color color, Color extraColor, bool activity = false)
    {
        var baseline = y + 14.0;
        var labelSize = Look.Width(label, 13.5, true) <= 38 ? 13.5 : 11.5;
        Look.OnBaseline(g, label, labelSize, true, Look.Text, x, baseline, 38);

        var barWidth = Math.Max(20.0, right - x - 44.0 - column - 8.0);
        var bar = new Rect(x + 44.0, y + 5.0, barWidth, 8.0);
        DrawBar(g, bar, percent, color);
        if (activity)
            g.DrawEllipse(Look.Brush(Look.Green), null, new Rect(bar.Right - 7.0, bar.Y + 1.5, 5.0, 5.0));

        if (extra.Length > 0)
        {
            Look.OnBaselineRight(g, value, 13.0, true, Look.Text, right - 46.0, baseline);
            Look.OnBaselineRight(g, extra, 12.5, false, extraColor, right, baseline);
        }
        else
        {
            var ink = label is "CPU" or "GPU" && value != "--" ? CardKit.LabelInk : extraColor;
            Look.OnBaselineRight(g, value, 12.5, false, ink, right, baseline);
        }
    }

    private static void DrawBar(DrawingContext g, Rect bar, double percent, Color color)
    {
        var track = Look.Rounded(bar, bar.Height / 2.0);
        g.DrawRectangle(Look.Brush(TrackColor), null, track);
        var clamped = double.IsFinite(percent) ? Math.Clamp(percent, 0, 100) : 0;
        var width = bar.Width * clamped / 100.0;
        if (width < 0.6) return;
        var fillRect = new Rect(bar.X, bar.Y, Math.Max(bar.Height, width), bar.Height);
        var fillShape = Look.Rounded(fillRect, bar.Height / 2.0);
        var gradient = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
            GradientStops =
            {
                new GradientStop(Look.Mix(color, Look.White, 0.22f), 0),
                new GradientStop(color, 1)
            }
        };
        using (g.PushClip(track))
            g.DrawRectangle(gradient, null, fillShape);
    }

    private static void DrawTaskBox(DrawingContext g, Rect box, PcSnapshot? pc, DateTimeOffset now)
    {
        var task = pc?.Task;
        var alert = pc?.Alerts.FirstOrDefault();

        if (alert is not null)
        {
            CardKit.Fill(g, box, 10, Look.Raised);
            CardKit.Stroke(g, box, 10, Look.Pen(Look.Alpha(150, Look.Red), 1.4));
        }
        else
        {
            CardKit.FooterBox(g, box);
        }

        if (task is null)
        {
            var tone = alert is not null ? Look.Red : StatusColor(pc);
            // As big as the clock of the other cards' box.
            var centre = new Point(box.X + 27.5, box.Center.Y);
            g.DrawEllipse(null, Look.Pen(tone, 2.5), centre, 12.2, 12.2);
            g.DrawEllipse(Look.Brush(tone), null, centre, 4.5, 4.5);
        }
        else
        {
            DrawFilmIcon(g, box, task.Kind == TaskKind.Heavy ? Look.Amber : Look.Orange);
        }

        var tx = box.X + 52.0;
        var tright = box.Right - 12.0;
        var top = box.Y + 19.0;
        var bottom = box.Bottom - 11.0;

        var label = alert is not null
            ? alert.Title.ToUpperInvariant()
            : task is not null
                ? task.Label.ToUpperInvariant()
                : "USO DE RECURSOS";
        var when = task is null
            ? ""
            : task.Eta is { } eta
                ? $"faltam {(task.EtaEstimated ? "~" : "")}{PcText.Span(eta)}"
                : $"há {task.Elapsed(now)}";
        var whenWidth = when.Length == 0 ? 0.0 : Look.Width(when, 11.0, false) + 8.0;

        Look.OnBaseline(g, label, 11.5, true, alert is not null ? Look.Red : CardKit.FooterLabelInk,
            tx, top, Math.Max(20.0, tright - tx - whenWidth));

        if (task is not null)
        {
            if (when.Length > 0) Look.OnBaselineRight(g, when, 11.0, false, CardKit.LabelInk, tright, top);
            var main = (task.Title ?? task.Process) + (task.Progress is { } done ? $" · {done * 100:0}%" : "");
            Look.OnBaseline(g, main, 12.5, true, Look.Rgb(246, 248, 252), tx, task.Progress is not null ? bottom - 3.0 : bottom, tright - tx);
            if (task.Progress is { } p)
            {
                var pBar = new Rect(tx, box.Bottom - 7.0, tright - tx, 3.0);
                g.FillRectangle(Look.Brush(TrackColor), pBar);
                g.FillRectangle(Look.Brush(Look.Orange), new Rect(pBar.X, pBar.Y, pBar.Width * Math.Clamp(p, 0, 1), pBar.Height));
            }
        }
        else if (alert is not null)
        {
            Look.OnBaseline(g, AlertText(alert.Text, tright - tx), 11.5, false, Look.Text, tx, bottom, tright - tx);
        }
        else
        {
            // The weight of the words in the other cards' box ("renovada"): 20, smaller only when it does not fit.
            var text = ResourceSummary(pc);
            var size = SummarySize(text, tright - tx);
            Look.OnBaseline(g, text, size, true, pc is null ? Look.TextDim : Look.Rgb(250, 252, 255), tx, bottom, tright - tx);
        }
    }

    /// <summary>The alert in the box: without the limit in brackets when it does not fit (the hint has it whole).</summary>
    internal static string AlertText(string text, double room) =>
        Look.Width(text, 11.5, false) > room && text.IndexOf(" (", StringComparison.Ordinal) is > 0 and var at ? text[..at] : text;

    internal static double SummarySize(string text, double room)
    {
        var size = 20.0;
        while (size > 13 && Look.Width(text, size, true) > room) size -= 1;
        return size;
    }

    private static void DrawFilmIcon(DrawingContext g, Rect box, Color tone)
    {
        var strip = new Rect(box.X + 27.0 - 13.0, box.Y + (box.Height - 20.0) / 2.0, 26.0, 20.0);
        g.DrawRectangle(null, Look.Pen(tone, 2.0), strip.Translate(new Vector(CardKit.Half, CardKit.Half)));
        var holeBrush = Look.Brush(tone);
        for (var i = 0; i < 3; i++)
        {
            var hx = strip.X + 3.5 + i * 8.0;
            g.FillRectangle(holeBrush, new Rect(hx, strip.Y + 3.0, 3.0, 3.0));
            g.FillRectangle(holeBrush, new Rect(hx, strip.Bottom - 6.0, 3.0, 3.0));
        }
    }

    public override string? Details(DateTimeOffset now)
    {
        PcSnapshot? pc;
        lock (_gate) pc = _snapshot;
        if (pc is null) return "Computador · Lendo recursos do sistema…";

        var lines = new List<string> { $"Computador · {StatusText(pc)}" };
        if (!NoReading(pc)) lines.Add(pc.Advice);

        var cpuPart = double.IsFinite(pc.CpuPercent) ? $"{pc.CpuPercent:0}%" : "--";
        lines.Add($"CPU: {cpuPart}" + (pc.CpuTempC is { } ct ? $" · {ct:0}°C" : ""));

        if (pc.HasGpu)
        {
            var gpuPart = pc.GpuPercent is { } gp && double.IsFinite(gp) ? $"{gp:0}%" : "--";
            var vram = pc.VramUsedMb is { } vu && pc.VramTotalMb is { } vt && vt > 0
                ? $" · VRAM {PcText.Mb(vu)}/{PcText.Mb(vt)}"
                : "";
            var temp = pc.GpuTempC is { } gt ? $" · {gt:0}°C" : "";
            lines.Add($"GPU: {gpuPart}{temp}{vram}");
        }

        if (pc.RamTotalGb > 0)
            lines.Add($"RAM: {PcText.Gb(pc.RamUsedGb)} / {pc.RamTotalGb:0} GB ({pc.RamPercent:0}%)");
        else
            lines.Add("RAM: --");

        foreach (var d in pc.Disks.Take(2))
            lines.Add($"{FormatDiskLabel(d.Letter)}: {PcText.Gb(d.FreeGb)} GB livres de {PcText.Gb(d.TotalGb)} GB ({d.UsedPercent:0}% usado)");

        if (pc.Task is { } task)
            lines.Add($"Tarefa: {task.Line} · há {task.Elapsed(now)}");

        foreach (var alert in pc.Alerts)
            lines.Add($"Alerta: {alert.Title} — {alert.Text}");

        lines.Add($"Leitura: {pc.At.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture)}");
        return string.Join(Environment.NewLine, lines);
    }
}
