using System.Drawing;
using System.Drawing.Drawing2D;

namespace AIUsageMonitor;

/// <summary>What the panel, the dock and the scene show about the routine at one instant.</summary>
internal sealed record TodoView(IReadOnlyList<TodoView.Line> Today, int Done, int Total, string? NextTime, string? NextText, int Upcoming, long LastCheckTick)
{
    public sealed record Line(string Id, string Text, bool Done, string? Time, bool Late);

    public static readonly TodoView Empty = new([], 0, 0, null, null, 0, 0);
    public int Left => Total - Done;
    public double Percent => Total == 0 ? 0 : Done * 100.0 / Total;
    /// <summary>Milliseconds since the last check mark (−1 = none yet): the character celebrates for a moment.</summary>
    public long SinceCheck => LastCheckTick == 0 ? -1 : AnimClock.Now - LastCheckTick;

    public static TodoView From(TodoStore store, DateTime now, long lastCheckTick)
    {
        var today = TodoDay.Of(now);
        var list = store.Today(today);
        var next = store.NextReminder(now);
        return new TodoView(list.Select(i => new Line(i.Id, i.Text, i.IsDone(today), i.Time, i.Late(today))).ToList(),
            list.Count(i => i.IsDone(today)), list.Count, next?.At.ToString("HH:mm"), next?.Item.Text, store.Upcoming(today).Count, lastCheckTick);
    }

    public string StateLabel => Total == 0 ? "SEM TAREFAS" : Left == 0 ? "TUDO FEITO" : $"{Left} A FAZER";
}

/// <summary>The routine's card in the panel and its gauge in the side dock.</summary>
internal static class OrgPaint
{
    public static readonly Color Accent = Color.FromArgb(255, 196, 64);
    private static Color Line => Theme.Modern ? Theme.ModernEdge : Color.FromArgb(38, 46, 68);
    // four bigger rows instead of a giant counter and two tiny rows (the counter now sits beside the title).
    private const int MaxLines = 4;
    private const float RowTop = 140, RowStep = 20.5f;

    public static Color StateColor(TodoView view) => view.Total == 0 ? Theme.TextFaint : view.Left == 0 ? Theme.Green : Accent;

    /// <summary>Checklist glyph: three rows, the first two ticked.</summary>
    public static void Glyph(Graphics g, RectangleF box, Color color, float radius = 9)
    {
        using (var tile = Theme.Rounded(box, radius))
        {
            using var fill = new SolidBrush(Color.FromArgb(24, 20, 10));
            g.FillPath(fill, tile);
            using var pen = new Pen(Color.FromArgb(150, color), Math.Max(1.2f, box.Width / 22f));
            g.DrawPath(pen, tile);
        }
        var u = box.Width / 44f;
        using var stroke = new Pen(color, Math.Max(1.3f, 2.6f * u)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        using var dim = new Pen(Theme.Mix(color, Color.FromArgb(24, 20, 10), 0.55f), Math.Max(1.3f, 2.6f * u)) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        for (var i = 0; i < 3; i++)
        {
            var y = box.Y + (13 + i * 9.5f) * u;
            if (i < 2) g.DrawLines(stroke, new[] { new PointF(box.X + 10 * u, y), new PointF(box.X + 13 * u, y + 3 * u), new PointF(box.X + 18 * u, y - 3 * u) });
            else g.DrawEllipse(dim, box.X + 10.5f * u, y - 3 * u, 6 * u, 6 * u);
            g.DrawLine(i < 2 ? dim : stroke, box.X + 23 * u, y, box.X + 34 * u, y);
        }
    }

    /// <summary>The tasks listed on the card, in drawing order: open ones first, then done ones fill the rest.</summary>
    private static List<TodoView.Line> Shown(TodoView view) =>
        view.Today.Where(l => !l.Done).Concat(view.Today.Where(l => l.Done)).Take(MaxLines).ToList();

    internal static IReadOnlyList<TodoView.Line> VisibleTasks(TodoView view) => Shown(view);

    internal static RectangleF TaskRect(RectangleF card, int index) => LineRect(Theme.Lifted(card), index);

    private static RectangleF LineRect(RectangleF card, int index) => new(card.X + 20, card.Y + RowTop + index * RowStep, card.Width - 40, RowStep - 1);

    /// <summary>Id of the task whose row is under <paramref name="p"/> (a click there checks it), or null.</summary>
    public static string? TaskAt(RectangleF card, TodoView view, PointF p)
    {
        var shown = Shown(view);
        for (var i = 0; i < shown.Count; i++)
            if (RectangleF.Inflate(LineRect(Theme.Lifted(card), i), 2, 0.5f).Contains(p)) return shown[i].Id;
        return null;
    }

    public static void Card(Graphics g, RectangleF r, TodoView view, bool hovered, string? hoverTask, int frame, bool infoHot = false)
    {
        Theme.PaintCardFrame(g, r, Accent, hovered);
        Glyph(g, new RectangleF(r.X + 18, r.Y + 20, 44, 44), Accent);
        Theme.PaintCardTitle(g, CardCatalog.Name("todo"), r, infoHot);
        Theme.PaintCardStatus(g, Theme.CardStatusBounds(r), Theme.CardStatusLabel(view.StateLabel), Accent, StateColor(view), 0, Theme.CardSurface(hovered));
        using (var line = new Pen(Line, Theme.Modern ? 1f : 2f)) g.DrawLine(line, r.X + 18, r.Y + Theme.CardRuleY, r.Right - 18, r.Y + Theme.CardRuleY);
        r = Theme.Lifted(r);   // the body sits higher in the modern panel (Theme.BodyLift)

        var x = r.X + 20;
        var right = r.Right - 20;
        // Plain bold text (narrower than the pixel font) so the "0/4" fits beside it even on the narrowest card.
        PcPaint.Text(g, "TAREFAS DE HOJE", Theme.Font("mono", 12.5f, FontStyle.Bold), Theme.Label, x, r.Y + 107);

        if (view.Total == 0)
        {
            PcPaint.Text(g, "Nenhuma tarefa", Theme.Font("mono", 19f, FontStyle.Bold), Theme.Text, x, r.Y + 138, right - x);
            PcPaint.Text(g, "+ Criar tarefa", Theme.Font("mono", 15f, FontStyle.Bold), Accent, x, r.Y + 176, right - x);
            ReminderBox(g, Theme.FooterBox(r), view);
            return;
        }

        // "0/4" on the title's line, right-aligned, with a thin progress bar right under both.
        var count = $"{view.Done}/{view.Total}";
        var countWidth = Digits(g, count, 3, 26f, null);
        Digits(g, count, 3, 26f, (right - countWidth, r.Y + 104 + PixelFont.Height(3), view.Left == 0 ? Theme.Green : Color.FromArgb(246, 248, 252)));
        PcPaint.Bar(g, new RectangleF(x, r.Y + 129, right - x, 5), view.Percent, view.Left == 0 ? Theme.Green : Accent);

        // Up to four tasks, open ones first; a click on a row checks (or unchecks) it.
        var shown = Shown(view);
        var font = Theme.Font("mono", 13.5f);
        var timeFont = Theme.Font("mono", 13.5f, FontStyle.Bold);
        var hidden = view.Today.Count - shown.Count;
        for (var i = 0; i < shown.Count; i++)
        {
            var row = LineRect(r, i);
            var task = shown[i];
            var hot = hoverTask == task.Id;
            var box = new RectangleF(row.X, row.Y + 4, 12, 12);
            var boxColor = task.Done ? Theme.Green : hot ? Theme.Green : task.Late ? Theme.Red : Accent;
            using (var boxPen = new Pen(task.Done && !hot ? Color.FromArgb(150, boxColor) : boxColor, 1.8f)) g.DrawRectangle(boxPen, box.X, box.Y, box.Width, box.Height);
            // Ticked when done, or as a preview while the mouse is over an open task.
            if (task.Done != hot)
                using (var tick = new Pen(Theme.Green, 2.2f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                    g.DrawLines(tick, new[] { new PointF(box.X + 2.6f, box.Y + 6.4f), new PointF(box.X + 5.2f, box.Y + 9f), new PointF(box.X + 9.6f, box.Y + 3f) });
            // The last row leaves room for "+N" when more tasks exist than fit.
            var more = i == shown.Count - 1 && hidden > 0 ? 30 : 0;
            var tx = row.X + 20;
            var width = row.Width - 20 - more;
            var textColor = task.Done ? Theme.TextFaint : hot ? Theme.Text : task.Late ? Theme.Amber : Color.FromArgb(232, 236, 244);
            if (task.Time is { } t)
            {
                // The time stands out in the accent; the text keeps the rest of the row.
                PcPaint.Text(g, t, timeFont, task.Done ? Theme.TextFaint : task.Late ? Theme.Red : Accent, tx, row.Y, width);
                var tw = g.MeasureString(t, timeFont).Width + 2;
                tx += tw;
                width -= tw;
            }
            PcPaint.Text(g, task.Text, font, textColor, tx, row.Y, width);
        }
        if (view.Left == 0 && shown.Count < MaxLines)
            PcPaint.Text(g, "tudo feito por hoje", Theme.Font("mono", 13f, FontStyle.Bold), Theme.Green, x, r.Y + RowTop + shown.Count * RowStep, right - x);
        if (hidden > 0)
            PcPaint.RightText(g, $"+{hidden}", Theme.Font("mono", 13f, FontStyle.Bold), Accent, right, r.Y + RowTop + (shown.Count - 1) * RowStep + 1);

        ReminderBox(g, Theme.FooterBox(r), view);
    }

    /// <summary>
    /// Counter, reminder time and focus clock. Pixel glyphs only in the Escritório; the Moderno draws them in
    /// its display font on the same baseline (it mixed pixel digits with Segoe UI). With no place given, only measures.
    /// </summary>
    private static float Digits(Graphics g, string text, int pixel, float size, (float X, float Baseline, Color Ink)? at)
    {
        if (Theme.Modern)
        {
            var font = Theme.Font("display", size, FontStyle.Bold);
            if (at is { } p) Theme.OnBaseline(g, text, font, p.Ink, p.X, p.Baseline);
            return Theme.TextWidth(g, text, font);
        }
        if (at is { } q) PixelFont.Draw(g, text, q.X, q.Baseline - PixelFont.Height(pixel), pixel, q.Ink, pixel, bold: true);
        return PixelFont.Measure(text, pixel, pixel, bold: true);
    }

    private static void ReminderBox(Graphics g, RectangleF box, TodoView view)
    {
        if (!Theme.PaintModernFooterBox(g, box))
        using (var path = Theme.Rounded(box, 10))
        {
            using var fill = new SolidBrush(Color.FromArgb(13, 16, 28));
            g.FillPath(fill, path);
            using var pen = new Pen(Color.FromArgb(44, 52, 76), 2f);
            g.DrawPath(pen, path);
        }
        // Bell.
        var tone = view.NextTime is null ? Theme.TextFaint : Accent;
        var (cx, cy) = (box.X + 27, box.Y + box.Height / 2);
        if (!Icons.Draw(g, "bell", cx, cy, 22, tone))
        using (var bell = new Pen(tone, 2.6f) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round })
        {
            g.DrawArc(bell, cx - 8, cy - 11, 16, 16, 180, 180);
            g.DrawLine(bell, cx - 8, cy - 3, cx - 8, cy + 4);
            g.DrawLine(bell, cx + 8, cy - 3, cx + 8, cy + 4);
            g.DrawLine(bell, cx - 11, cy + 5, cx + 11, cy + 5);
            g.DrawLine(bell, cx - 2, cy + 10, cx + 2, cy + 10);
        }
        // same box, label line and text line as the RENOVA EM box of the agent cards (Theme.FooterBox).
        var x = box.X + Theme.FooterTextX;
        var right = box.Right - 12;
        var top = Theme.FooterLabelBaseline(box);
        var bottom = Theme.FooterMainBaseline(box);
        if (FocusTimer.Active)
        {
            // A focus session (or its break) is running: the time left takes the place of the next reminder.
            var rest = FocusTimer.Current == FocusTimer.Phase.Break;
            var clock = FocusTimer.Clock;
            Theme.OnBaseline(g, rest ? "DESCANSO" : FocusTimer.Paused ? "FOCO EM PAUSA" : "FOCO", Theme.FooterLabelFont, rest ? Theme.Green : Accent, x, top);
            var clockWidth = Digits(g, clock, 2, 20f, (x, bottom, Color.FromArgb(246, 248, 252)));
            PcPaint.Bar(g, new RectangleF(x + clockWidth + 10, bottom - 10, right - x - clockWidth - 10, 6), FocusTimer.Fraction * 100, rest ? Theme.Green : Accent);
            return;
        }
        Theme.OnBaseline(g, "PRÓXIMO LEMBRETE", Theme.FooterLabelFont, Theme.FooterLabelInk, x, top, right - x);
        if (view.NextTime is { } time)
        {
            var timeWidth = Digits(g, time, 2, 20f, (x, bottom, Color.FromArgb(246, 248, 252)));
            Theme.OnBaseline(g, view.NextText ?? "", Theme.Font("mono", 12f), Theme.Label, x + timeWidth + 8, bottom, right - x - timeWidth - 8);
        }
        else Theme.OnBaseline(g, "nenhum para hoje", Theme.Font("mono", 12.5f), Theme.TextDim, x, bottom, right - x);
    }

    /// <summary>Dock gauge: the day's progress as a ring around the checklist glyph.</summary>
    public static void Gauge(Graphics g, PointF p, TodoView view)
    {
        var ring = new RectangleF(p.X - 23, p.Y - 23, 46, 46);
        using (var back = new Pen(Color.FromArgb(30, 36, 54), 6f)) g.DrawEllipse(back, ring);
        if (view.Total > 0 && view.Done > 0)
            using (var arc = new Pen(view.Left == 0 ? Theme.Green : Accent, 6f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                g.DrawArc(arc, ring, -90, 360f * view.Done / view.Total);
        Glyph(g, RectangleF.Inflate(ring, -11, -11), Accent, 12);
    }

    public static string Details(TodoView view)
    {
        var lines = new List<string> { $"Rotina · {view.StateLabel.ToLowerInvariant()}", "" };
        if (view.Total == 0) lines.Add("Nenhuma tarefa para hoje.");
        foreach (var task in view.Today.Take(10))
            lines.Add($"{(task.Done ? "✓" : "○")} {(task.Time is { } t ? t + " " : "")}{task.Text}{(task.Late ? "  (atrasada)" : "")}");
        if (view.Today.Count > 10) lines.Add($"… e mais {view.Today.Count - 10}");
        lines.Add("");
        lines.Add(view.NextTime is { } time ? $"Próximo lembrete: {time} · {view.NextText}" : "Nenhum lembrete pendente hoje.");
        if (view.Upcoming > 0) lines.Add($"{view.Upcoming} tarefa(s) marcadas para os próximos dias.");
        lines.Add("");
        lines.Add("Clique em uma tarefa para marcar como feita. Clique no cartão para abrir a rotina.");
        return string.Join("\n", lines);
    }
}
