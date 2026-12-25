using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace AIUsageMonitor;

/// <summary>
/// What a card's "?" shows: a title with
/// the state, then short rows — a label on the left, the reading on the right, at most one small line under it — and a
/// couple of faint notes at the end. Builders below turn each card's data into one.
/// </summary>
internal sealed record InfoSheet(string Title, string? State, Color StateColor, string? StateDetail, IReadOnlyList<InfoRow> Rows, IReadOnlyList<string> Notes);

/// <summary>A row: LABEL · value (in <see cref="Tone"/>) · optional sub line. An empty label continues the row above.</summary>
internal sealed record InfoRow(string Label, string Value, string? Sub = null, Color? Tone = null);

internal static class InfoSheets
{
    private static readonly CultureInfo Pt = CultureInfo.GetCultureInfo("pt-BR");

    private static Color UsageTone(double used) => used >= 90 ? Theme.Red : used >= 75 ? Theme.Amber : Theme.Text;

    /// <summary>"38 pts de folga · sobram ~63% na renovação" — the pace of a window in one line, or null.</summary>
    private static InfoRow? Pace(LimitWindow w, DateTimeOffset now, bool stale)
    {
        if (stale || w.PaceDelta(now) is not { } delta) return null;
        var head = delta > 3 ? $"{delta:0} pts acima do ritmo" : delta < -3 ? $"{-delta:0} pts de folga" : "no ritmo";
        var forecast = w.PaceForecast(now) switch
        {
            null => null,
            var f when f.StartsWith("nesse ritmo sobram", StringComparison.Ordinal) => f.Replace("nesse ritmo sobram", "sobram"),
            var f => f.Replace("nesse ritmo a cota acaba", "acaba").Replace(", antes de renovar", " (antes de renovar)"),
        };
        var tone = delta > 3 ? (w.PaceForecast(now)?.Contains("acaba") == true ? Theme.Red : Theme.Amber) : delta < -3 ? Theme.Green : Theme.TextDim;
        return new InfoRow("Ritmo", head, forecast, tone);
    }

    public static InfoSheet Agent(AgentStatus agent, TimeSpan claudeSampleAge, DateTimeOffset? asOf = null)
    {
        var now = asOf ?? DateTimeOffset.Now;
        var rows = new List<InfoRow>();
        var notes = new List<string>();
        var quota = agent.Quota;
        var old = ReadingLine.Of(agent.Id, quota, now).Old;
        var creative = agent.Id == "creative";

        if (agent.Id == "antigravity" && (quota.Windows.FirstOrDefault()?.Group ?? (ModelChoice.Off(agent) ? ModelChoice.Current() : null)) is { } group)
        {
            var count = ModelChoice.Options.Count;
            rows.Add(new InfoRow("Grupo", group, count > 1 ? $"{ModelChoice.Index + 1} de {count} · a roda do mouse troca o grupo" : null));
            if (AntigravityAgent.GroupModels.TryGetValue(group, out var models) && models.Length > 0)
            {
                // "Orchestrator (Neon), Orchestrator (Carbon)" → "Orchestrator (Neon, Carbon)".
                var plain = models.Where(m => !m.StartsWith("Orchestrator", StringComparison.Ordinal)).Select(m => m.Replace("Gemini 4 ", ""));
                var bases = models.Where(m => m.StartsWith("Orchestrator", StringComparison.Ordinal)).Select(m => m.Replace("Orchestrator", "").Trim(' ', '(', ')')).ToList();
                rows.Add(new InfoRow("Modelos", string.Join(", ", bases.Count > 0 ? plain.Append($"Orchestrator ({string.Join(", ", bases)})") : plain)));
            }
        }

        if (quota.Windows.Count == 0) rows.Add(ModelChoice.Off(agent) ? new InfoRow("Cota", "indisponível", "desativada pelo serviço", Theme.Amber)
            : new InfoRow("Cota", quota.Error ?? "sem dados", null, Theme.TextDim));
        var grouped = quota.Windows.Any(w => w.Kind != WindowKind.Other);
        var kinds = creative ? new[] { (WindowKind.Monthly, "Mês") }
            : agent.Id == "antigravity" && !grouped ? Array.Empty<(WindowKind, string)>()
            : new[] { (WindowKind.FiveHour, "5 horas"), (WindowKind.Weekly, "Semanal") };
        foreach (var (kind, label) in kinds)
        {
            if (quota.Windows.Count == 0) break;
            // The Claude plan may have no 5-hour limit at all: no row instead of "não informado".
            if (quota.Find(kind) is null && kind == WindowKind.FiveHour && agent.Id == "claude") continue;
            if (quota.Find(kind) is not { } w) { rows.Add(new InfoRow(label, "não informado", null, Theme.TextDim)); continue; }   // TextDim: >= 4.5:1
            rows.Add(new InfoRow(label, w.UsageText, QuotaTiming.Of(w, now, old).Detail, UsageTone(w.UsedPercent)));
            if (Pace(w, now, old || w.Waiting || w.Unavailable) is { } pace) rows.Add(pace);
            if (kind == WindowKind.Weekly && quota.Resets is { } resets && (resets.Left(now) > 0 || resets.UsedAt is not null))
            {
                rows.Add(new InfoRow("Resets", resets.Left(now) switch { 0 => "nenhum", 1 => "1 disponível", var n => $"{n} disponíveis" }, resets.Details(now, quota.UpdatedAt)));
                if (resets.UsedAt is not null || resets.OldReading(now, quota.UpdatedAt) is not null)
                    notes.Add("O número de resets vem do T3 Code ou da aba do Claude na Central. Com um dos dois aberto, ele se acerta sozinho.");
            }
        }
        foreach (var w in quota.Windows.Where(w => w.Kind == WindowKind.Other))
            rows.Add(w.Model is { } model
                ? new InfoRow(model.Length > 14 ? model[..14] : model, w.UsageText, "só este modelo · " + QuotaTiming.Of(w, now, old).Detail, UsageTone(w.UsedPercent))
                : new InfoRow(w.Label.Length > 14 ? w.Label[..14] : w.Label, w.UsageText, QuotaTiming.Of(w, now, old).Detail, UsageTone(w.UsedPercent)));

        if (quota.UpdatedAt is { } at)
            notes.Add(ReadingLine.Full(at, now) + (creative && ReadingLine.FromPage(quota) ? $" · só muda quando você abre {CreditChoice.Label} na Central" : "") + (quota.Source is { } source ? " · " + source : ""));
        if (creative && quota.Alert is { Length: > 1 } alert) notes.Add(alert[..1] + alert[1..].ToLower());
        if (agent.Id == "claude" && quota.UpdatedAt is { } sampled && now - sampled > claudeSampleAge)
            notes.Add("O app do Claude grava o uso a cada ~15 min; botão direito no ícone dele na bandeja atualiza na hora.");
        if (old && quota.Windows.Count > 0) notes.Add(quota.UpdatedAt is null ? "Sem data de leitura." : "Leitura desatualizada.");
        // The provider's own note, unless the rows already say it.
        if (quota.Note is { Length: > 0 } note && !note.Contains("não informa janela de 5 horas", StringComparison.OrdinalIgnoreCase) &&
            !note.StartsWith("Cota por grupo de modelos", StringComparison.Ordinal) && !note.StartsWith("Cota por modelo", StringComparison.Ordinal))
            notes.Add(note);
        var both = quota.Find(WindowKind.FiveHour) is not null && quota.Find(WindowKind.Weekly) is not null;
        if (creative) notes.Add($"Roda do mouse: {string.Join(", ", CreditChoice.Options.Select(CreditChoice.Name))} · botão direito: conexões e assinatura.");
        else if (both) notes.Add("Clique no cartão para alternar entre 5 horas e semanal.");

        var state = creative ? CreditChoice.Label : StateText.Label(agent.State) + (agent.StateEstimated ? " (estimado)" : "");
        return new InfoSheet(agent.Name, state, creative ? Theme.Look(agent.Id).Accent : Theme.StateColor(agent.State),
            creative ? null : agent.StateDetail, rows, notes);
    }

    public static InfoSheet Routine(TodoView view)
    {
        var rows = new List<InfoRow>();
        if (view.Total == 0) rows.Add(new InfoRow("Hoje", "nenhuma tarefa", null, Theme.TextDim));
        foreach (var task in view.Today.Take(8))
            rows.Add(new InfoRow(task.Time ?? "—", (task.Done ? "✓ " : "") + task.Text, task.Late && !task.Done ? "atrasada" : null,
                task.Done ? Theme.TextFaint : task.Late ? Theme.Amber : Theme.Text));
        if (view.Today.Count > 8) rows.Add(new InfoRow("", $"… e mais {view.Today.Count - 8}", null, Theme.TextDim));
        rows.Add(new InfoRow("Próximo", view.NextTime is { } time ? $"{time} · {view.NextText}" : "nenhum lembrete hoje", null, view.NextTime is null ? Theme.TextDim : OrgPaint.Accent));
        if (view.Upcoming > 0) rows.Add(new InfoRow("Depois", view.Upcoming == 1 ? "1 tarefa nos próximos dias" : $"{view.Upcoming} tarefas nos próximos dias"));
        return new InfoSheet("Rotina", Theme.CardStatusLabel(view.StateLabel), OrgPaint.StateColor(view), null, rows,
            ["Clique numa tarefa para marcar · no resto do cartão abre a rotina."]);
    }

    public static InfoSheet Computer(PcSnapshot? pc, string name)
    {
        if (pc is null) return new InfoSheet(name, "Lendo sensores…", Theme.TextFaint, null, [], []);
        var now = DateTimeOffset.Now;
        var rows = new List<InfoRow>
        {
            new("CPU", $"{pc.CpuPercent:0}%", string.Join(" · ", new[] { pc.CpuMhz is { } mhz ? $"{mhz / 1000:0.0} GHz" : null, pc.CpuTempC is { } ct ? $"{ct:0} °C" : null }.OfType<string>()) is { Length: > 0 } cpu ? cpu : null,
                pc.CpuPercent >= 90 ? Theme.Amber : Theme.Text),
        };
        if (pc.HasGpu)
            rows.Add(new InfoRow("GPU", $"{pc.GpuPercent:0}%" + (pc.GpuTempC is { } gt ? $" · {gt:0} °C" : ""),
                string.Join(" · ", new[] { pc.GpuName, pc.VramUsedMb is { } vu ? $"VRAM {PcText.Mb(vu)}" + (pc.VramTotalMb is { } vt ? $" de {PcText.Mb(vt)}" : "") : null, pc.GpuWatts is { } w ? $"{w:0} W" : null }.OfType<string>())));
        rows.Add(new InfoRow("Memória", $"{PcText.Gb(pc.RamUsedGb)} de {PcText.Gb(pc.RamTotalGb)} GB", $"{pc.RamPercent:0}% · {PcText.Gb(pc.RamTotalGb - pc.RamUsedGb)} GB livres",
            pc.RamPercent >= 90 ? Theme.Amber : Theme.Text));
        foreach (var d in pc.Disks)
            rows.Add(new InfoRow($"Disco {d.Letter}:", $"{PcText.Gb(d.FreeGb)} GB livres", $"de {PcText.Gb(d.TotalGb)} GB · {d.UsedPercent:0}% usado" +
                (d.ReadBps is not null ? $" · lê {PcText.Rate(d.ReadBps ?? 0)} · grava {PcText.Rate(d.WriteBps ?? 0)}" : ""), d.UsedPercent >= 90 ? Theme.Amber : Theme.Text));
        if (pc.OnBattery == true) rows.Add(new InfoRow("Bateria", $"{pc.BatteryPercent}%", "fora da tomada o desempenho cai", Theme.Amber));
        if (pc.Task is { } task)
            rows.Add(new InfoRow("Tarefa", task.Line, $"há {task.Elapsed(now)}" + (task.Eta is { } eta ? $" · faltam {(task.EtaEstimated ? "~" : "")}{PcText.Span(eta)}" : "") +
                (task.Origin is { } o ? " · via " + o : ""), OrgPaint.Accent));
        // Whoever renders on the Mac without a ticket of the gate, by name only.
        if (pc.GateOutsiders.Count > 0) rows.Add(new InfoRow("Fora da fila", string.Join(", ", pc.GateOutsiders), "render sem passar pela fila", Theme.Amber));
        if (pc.GateQueue.Count > 0) rows.Add(new InfoRow("Fila de render", string.Join(" → ", pc.GateQueue)));
        if (pc.TopCpu.Count > 0) rows.Add(new InfoRow("Mais CPU", string.Join(", ", pc.TopCpu.Take(3).Select(p => $"{p.Name} {p.CpuPercent:0}%"))));
        if (pc.TopMemory.Count > 0) rows.Add(new InfoRow("Mais RAM", string.Join(", ", pc.TopMemory.Take(3).Select(p => $"{p.Name} {PcText.Mb(p.MemoryMb)}"))));
        if (pc.TopGpu.Count > 0) rows.Add(new InfoRow("Mais GPU", string.Join(", ", pc.TopGpu.Take(3).Select(p => $"{p.Name} {p.GpuPercent:0}%"))));
        foreach (var alert in pc.Alerts) rows.Add(new InfoRow("Alerta", alert.Text, null, Theme.Red));
        return new InfoSheet(name, Theme.CardStatusLabel(pc.VerdictLabel), PcPaint.VerdictColor(pc.Verdict), pc.Advice, rows,
            ["Clique no cartão para abrir os gráficos e a lista de processos."]);
    }
}

/// <summary>
/// The info sheet beside a card's "?": painted by hand, never takes focus, follows the screen scale of the panel.
/// </summary>
internal sealed class InfoPopup : Form
{
    private const float W = 360, Pad = 16, LabelColumn = 84, RowGap = 9;
    private float _scale = 1;
    private InfoSheet? _sheet;
    private float _height = 100;
    private string? _key;
    private Rectangle _anchor;

    protected override void OnVisibleChanged(EventArgs e) { base.OnVisibleChanged(e); if (!Visible) _key = null; }

    public InfoPopup()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        BackColor = Theme.Skin(Color.FromArgb(10, 13, 22));
        AutoScaleMode = AutoScaleMode.None;
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint, true);
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            // WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW | WS_EX_TRANSPARENT (the pointer passes through) | WS_EX_TOPMOST: by the style,
            // because the TopMost property activates the window, and the panel lost the keyboard focus at the first card.
            cp.ExStyle |= 0x08000000 | 0x00000080 | 0x00000020 | 0x00000008;
            cp.ClassStyle |= 0x20000;                           // CS_DROPSHADOW
            return cp;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        var round = 2; // DWMWCP_ROUND (Windows 11)
        _ = DwmSetWindowAttribute(Handle, 33, ref round, sizeof(int));
    }

    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    private static Font TitleFont => Theme.Font("mono", 16f, FontStyle.Bold);
    private static Font StateFont => Theme.Font("mono", 12.5f, FontStyle.Bold);
    private static Font LabelFont => Theme.Font("mono", 11f, FontStyle.Bold);
    private static Font ValueFont => Theme.Font("mono", 13f);
    private static Font SubFont => Theme.Font("mono", 11.5f);
    private static Font NoteFont => Theme.Font("mono", 11f);

    /// <summary>Shows (or refreshes) the sheet under <paramref name="anchor"/> (screen pixels), inside that screen's work area.</summary>
    public void ShowAt(InfoSheet sheet, string key, Rectangle anchor, float scale)
    {
        // Every mouse move over the same "?" asks again: same icon, same place → keep the window as it is (no re-measuring).
        var same = key == _key && anchor == _anchor && Visible && Math.Abs(scale - _scale) < 0.01f;
        (_key, _anchor) = (key, anchor);
        if (same) return;
        _sheet = sheet;
        _scale = scale;
        _height = Layout(null);
        var size = new Size((int)Math.Ceiling(W * scale), (int)Math.Ceiling(_height * scale));
        var area = Screen.FromRectangle(anchor).WorkingArea;
        var gap = (int)(8 * scale);
        var x = Math.Clamp(anchor.Left - (int)(Pad * scale), area.Left + 4, Math.Max(area.Left + 4, area.Right - size.Width - 4));
        var y = anchor.Bottom + gap;
        if (y + size.Height > area.Bottom - 4)
        {
            y = anchor.Top - size.Height - gap;
            if (y < area.Top + 4)
            {
                // Fits neither below nor above: beside the "?", never covering it.
                y = Math.Clamp(anchor.Top - size.Height / 2, area.Top + 4, Math.Max(area.Top + 4, area.Bottom - size.Height - 4));
                x = anchor.Right + gap + size.Width <= area.Right - 4 ? anchor.Right + gap : Math.Max(area.Left + 4, anchor.Left - gap - size.Width);
            }
        }
        Bounds = new Rectangle(x, y, size.Width, size.Height);
        if (!Visible) Show();
        // Shown without activation, a window keeps its old place in the stack: back above a pinned panel.
        SetWindowPos(Handle, -1, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010); // HWND_TOPMOST; SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE
        Invalidate();
    }

    /// <summary>New data for the same "?": the next ShowAt measures and paints again.</summary>
    public void Forget() => _key = null;

    // The pointer goes through the sheet to the window below (it never steals the hover from the "?").
    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x84) { m.Result = -1; return; }   // WM_NCHITTEST → HTTRANSPARENT
        base.WndProc(ref m);
    }

    // The sheet sizes itself from the panel's scale; Windows' suggested rectangle on a monitor change would undo that.
    protected override void OnDpiChanged(DpiChangedEventArgs e) { e.Cancel = true; base.OnDpiChanged(e); }

    /// <summary>Measures (g null) or paints the sheet; returns its height in logical pixels.</summary>
    private float Layout(Graphics? g)
    {
        if (_sheet is not { } sheet) return 40;
        using var bitmap = g is null ? new Bitmap(1, 1) : null;
        using var owned = g is null ? Graphics.FromImage(bitmap!) : null;
        // Measured with the same scale as it is painted (grid-fitted text changes width with the scale).
        owned?.ScaleTransform(_scale, _scale);
        var gr = g ?? owned!;
        gr.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        var paint = g is not null;
        var inner = W - 2 * Pad;
        float Height(string text, Font font, float width) => gr.MeasureString(text, font, (int)width).Height;
        void Draw(string text, Font font, Color color, float x, float y, float width)
        {
            if (!paint) return;
            using var brush = new SolidBrush(color);
            gr.DrawString(text, font, brush, new RectangleF(x, y, width, 400));
        }

        var y = Pad - 2;
        // Title, and the state with its dot on the right.
        var stateWidth = 0f;
        if (sheet.State is { } state)
        {
            stateWidth = gr.MeasureString(state, StateFont).Width + 16;
            if (paint)
            {
                using var dot = new SolidBrush(sheet.StateColor);
                gr.FillEllipse(dot, W - Pad - stateWidth + 2, y + 8, 8, 8);
            }
            Draw(state, StateFont, Theme.Mix(sheet.StateColor, Theme.Text, 0.35f), W - Pad - stateWidth + 14, y + 3, stateWidth);
        }
        Draw(sheet.Title, TitleFont, Theme.Text, Pad - 2, y, inner - stateWidth - 6);
        y += 26;
        if (sheet.StateDetail is { Length: > 0 } detail)
        {
            Draw(detail, SubFont, Theme.TextDim, Pad, y, inner);
            y += Height(detail, SubFont, inner) + 2;
        }
        y += 6;
        if (sheet.Rows.Count > 0)
        {
            if (paint) using (var line = new Pen(Theme.Skin(Color.FromArgb(36, 44, 66)))) gr.DrawLine(line, Pad, y, W - Pad, y);
            y += 10;
        }

        // Rows: LABEL | value, sub line under the value.
        var valueX = Pad + LabelColumn;
        var valueWidth = W - Pad - valueX;
        foreach (var row in sheet.Rows)
        {
            if (row.Label.Length > 0) Draw(row.Label.ToUpper(CultureInfo.GetCultureInfo("pt-BR")), LabelFont, Theme.Label, Pad, y + 2, LabelColumn - 6);
            else y -= RowGap - 3;   // a continuation hugs the row above
            Draw(row.Value, ValueFont, row.Tone ?? Theme.Text, valueX, y, valueWidth);
            y += Height(row.Value, ValueFont, valueWidth);
            if (row.Sub is { Length: > 0 } sub)
            {
                Draw(sub, SubFont, Theme.TextDim, valueX, y, valueWidth);
                y += Height(sub, SubFont, valueWidth);
            }
            y += RowGap;
        }

        if (sheet.Notes.Count > 0)
        {
            y += 2;
            if (paint) using (var line = new Pen(Theme.Skin(Color.FromArgb(36, 44, 66)))) gr.DrawLine(line, Pad, y, W - Pad, y);
            y += 9;
            foreach (var note in sheet.Notes)
            {
                // Notes use TextDim for readable contrast.
                Draw(note, NoteFont, Theme.TextDim, Pad, y, inner);
                y += Height(note, NoteFont, inner) + 3;
            }
        }
        return y + Pad - 6;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(BackColor);
        g.ScaleTransform(_scale, _scale);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var border = new Pen(Theme.Skin(Color.FromArgb(52, 62, 90)), 1.2f))
        using (var path = Theme.Rounded(new RectangleF(0.6f, 0.6f, W - 1.2f, _height - 1.2f), 8))
            g.DrawPath(border, path);
        Layout(g);
    }
}
