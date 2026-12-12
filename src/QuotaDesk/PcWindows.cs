using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Windows.Forms;

namespace AIUsageMonitor;

/// <summary>
/// The computer's compact card beside the side dock: one bar per resource, the last ten minutes, the heavy task and
/// the heaviest programs. Hovering the dock's PC ring shows it; a click opens the details window. Never takes focus.
/// </summary>
internal sealed class PcFlyout : Form
{
    private const int W = 330, Pad = 18, Header = 58;
    private float _scale = 1;
    private PcSnapshot? _pc;
    private IReadOnlyList<PcSample> _history = [];
    private PcLimits _limits = new(85, 97, 90, 50);
    private DockFlyoutAnchor _anchor;

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public string PcName { get; set; } = "Computador";

    public event Action? OpenDetailsRequested;

    public PcFlyout()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        TopMost = true;
        BackColor = Theme.Skin(Color.FromArgb(5, 10, 16));
        AutoScaleMode = AutoScaleMode.None;
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint, true);
        Cursor = Cursors.Hand;
        MouseClick += (_, e) =>
        {
            if (e.Button != MouseButtons.Left) return;
            Hide();
            if (CloseRect.Contains(e.X / _scale, e.Y / _scale)) return;
            OpenDetailsRequested?.Invoke();
        };
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= 0x08000000 | 0x00000080; // WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW
            cp.ClassStyle |= 0x20000;              // CS_DROPSHADOW
            return cp;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        var round = 2; // DWMWCP_ROUND (Windows 11)
        _ = DwmSetWindowAttribute(Handle, 33, ref round, sizeof(int));
    }

    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    private RectangleF CloseRect => new(W - 40, 14, 26, 26);

    protected override void OnDpiChanged(DpiChangedEventArgs e) { e.Cancel = true; base.OnDpiChanged(e); }

    public void ShowFor(PcSnapshot? pc, IReadOnlyList<PcSample> history, PcLimits limits, DockFlyoutAnchor anchor)
    {
        (_pc, _history, _limits, _anchor) = (pc, history, limits, anchor);
        Place();
        if (!Visible) Show();
        Invalidate();
    }

    public void ShowData(PcSnapshot? pc, IReadOnlyList<PcSample> history, PcLimits limits)
    {
        if (!Visible) return;
        (_pc, _history, _limits) = (pc, history, limits);
        Place();
        Invalidate();
    }

    internal Bitmap Snapshot(PcSnapshot? pc, IReadOnlyList<PcSample> history, PcLimits limits, DockFlyoutAnchor? anchor = null)
    {
        (_pc, _history, _limits) = (pc, history, limits);
        var (bounds, scale) = anchor?.Place(ContentSize) ?? (new Rectangle(Point.Empty, ContentSize), 1f);
        _scale = scale;
        var bmp = new Bitmap(bounds.Width, bounds.Height);
        using var g = Graphics.FromImage(bmp);
        g.Clear(BackColor);
        OnPaint(new PaintEventArgs(g, new Rectangle(Point.Empty, bmp.Size)));
        return bmp;
    }

    public void HideNow() => Hide();
    internal Size ContentSize => new(W, LogicalHeight);

    private int LogicalHeight
    {
        get
        {
            if (_pc is not { } pc) return 120;
            var rows = 2 + (pc.HasGpu ? 1 : 0) + (pc.VramTotalMb is not null ? 1 : 0);
            return Header + rows * 40 + pc.Disks.Count * 54 + 74 + (pc.Task is { Progress: not null } ? 62 : 50)
                   + (pc.TopCpu.Count > 0 ? 22 + Math.Min(3, pc.TopCpu.Count) * 17 + 8 : 0) + pc.Alerts.Count * 19 + 48;
        }
    }

    private void Place()
    {
        var (bounds, scale) = _anchor.Place(ContentSize);
        _scale = scale;
        if (Bounds != bounds) Bounds = bounds;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.ScaleTransform(_scale, _scale);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        var h = LogicalHeight;
        using (var bg = new SolidBrush(Theme.Skin(Color.FromArgb(10, 13, 22)))) g.FillRectangle(bg, 0, 0, W, h);
        using (var edge = new Pen(Theme.Skin(Color.FromArgb(48, 58, 84)), 2f)) g.DrawRectangle(edge, 1, 1, W - 2, h - 2);

        PcPaint.Glyph(g, new RectangleF(Pad, 14, 32, 32), PcPaint.Accent, 7);
        PcPaint.Text(g, PcName, Theme.Font("mono", 17f, FontStyle.Bold), Theme.Text, Pad + 44, 15);
        using (var pen = new Pen(Theme.TextFaint, 2f))
        {
            var c = CloseRect;
            g.DrawLine(pen, c.X + 8, c.Y + 8, c.Right - 8, c.Bottom - 8);
            g.DrawLine(pen, c.Right - 8, c.Y + 8, c.X + 8, c.Bottom - 8);
        }
        if (_pc is not { } pc)
        {
            PcPaint.Text(g, "lendo o computador…", Theme.Font("mono", 12f), Theme.Label, Pad + 44, 36);
            return;
        }
        using (var dot = new SolidBrush(PcPaint.VerdictColor(pc.Verdict))) g.FillEllipse(dot, Pad + 46, 41, 8, 8);
        PcPaint.Text(g, pc.VerdictLabel.ToLowerInvariant() + (pc.OnBattery == true ? $" · bateria {pc.BatteryPercent}%" : ""),
            Theme.Font("mono", 11.5f), Theme.Label, Pad + 58, 36);

        var y = (float)Header;
        void Row(string label, double percent, string value, Color color)
        {
            PcPaint.Text(g, label, Theme.Font("mono", 14.5f), Theme.Text, Pad, y);
            PcPaint.RightText(g, value, Theme.Font("mono", 12.5f, FontStyle.Bold), Theme.Label, W - Pad, y + 2);
            PcPaint.Bar(g, new RectangleF(Pad, y + 24, W - 2 * Pad, 8), percent, color);
            y += 40;
        }
        Row("CPU", pc.CpuPercent, $"{pc.CpuPercent:0}%" + (pc.CpuMhz is { } mhz ? $" · {mhz / 1000:0.0} GHz" : "") + (pc.CpuTempC is { } ct ? $" · {ct:0}°C" : ""),
            PcPaint.LoadColor(pc.CpuPercent));
        if (pc.HasGpu)
            Row("GPU", pc.GpuPercent ?? 0, $"{pc.GpuPercent:0}%" + (pc.GpuTempC is { } gt ? $" · {gt:0}°C" : "") + (pc.GpuWatts is { } watts ? $" · {watts:0} W" : ""),
                PcPaint.LoadColor(pc.GpuPercent ?? 0));
        if (pc.VramTotalMb is { } vramTotal)
            Row("VRAM", pc.VramPercent ?? 0, $"{PcText.Mb(pc.VramUsedMb ?? 0)} de {PcText.Mb(vramTotal)}", PcPaint.LoadColor(pc.VramPercent ?? 0));
        Row("Memória", pc.RamPercent, $"{PcText.Gb(pc.RamUsedGb)} de {PcText.Gb(pc.RamTotalGb)} GB", PcPaint.LoadColor(pc.RamPercent));
        for (var i = 0; i < pc.Disks.Count; i++)
        {
            var d = pc.Disks[i];
            var low = i == 0 && d.FreeGb < _limits.DiskFreeGb;
            PcPaint.Text(g, $"Disco {d.Letter}:", Theme.Font("mono", 14.5f), Theme.Text, Pad, y);
            PcPaint.RightText(g, $"{PcText.Gb(d.FreeGb)} GB livres", Theme.Font("mono", 12.5f, FontStyle.Bold), low ? Theme.Red : Theme.Label, W - Pad, y + 2);
            PcPaint.Bar(g, new RectangleF(Pad, y + 24, W - 2 * Pad, 8), d.UsedPercent, low ? Theme.Red : i == 0 ? PcPaint.Accent : Theme.Mix(PcPaint.Accent, Theme.TextFaint, 0.55f));
            var io = d.ReadBps is null ? "atividade indisponível" : $"leitura {PcText.Rate(d.ReadBps ?? 0)} · gravação {PcText.Rate(d.WriteBps ?? 0)}";
            PcPaint.Text(g, io, Theme.Font("mono", 10.5f), d.ActivePercent is >= 20 ? Theme.Green : Theme.TextFaint, Pad, y + 35);
            y += 54;
        }

        // Last ten minutes.
        PcPaint.Text(g, "últimos 10 min", Theme.Font("mono", 10.5f), Theme.TextFaint, Pad, y);
        var legend = Theme.Font("mono", 10.5f, FontStyle.Bold);
        PcPaint.RightText(g, "GPU", legend, Theme.Orange, W - Pad, y);
        PcPaint.RightText(g, "CPU", legend, PcPaint.Accent, W - Pad - 34, y);
        var graph = new RectangleF(Pad, y + 17, W - 2 * Pad, 44);
        PcPaint.Graph(g, graph, _history, s => s.Gpu, 100, Theme.Orange, PcMonitor.HistorySpan, fill: false);
        var clip = g.Save();
        g.SetClip(graph);
        if (_history.Count > 1)
        {
            // CPU on top of the GPU line, without clearing it.
            var end = _history[^1].At;
            var points = _history.Select(s => new PointF(graph.Right - (float)((end - s.At).TotalSeconds / PcMonitor.HistorySpan.TotalSeconds) * graph.Width,
                graph.Bottom - 1 - (float)Math.Clamp(s.Cpu / 100, 0, 1) * (graph.Height - 2))).Where(p => p.X >= graph.X).ToArray();
            if (points.Length > 1)
                using (var pen = new Pen(PcPaint.Accent, 1.8f) { LineJoin = LineJoin.Round }) g.DrawLines(pen, points);
        }
        g.Restore(clip);
        y += 74;

        // Heavy task.
        var now = DateTimeOffset.Now;
        if (pc.Task is { } task)
        {
            using (var dot = new SolidBrush(task.Kind == TaskKind.Heavy ? Theme.Amber : Theme.Orange)) g.FillEllipse(dot, Pad + 1, y + 5, 8, 8);
            PcPaint.Text(g, task.Line, Theme.Font("mono", 12.5f, FontStyle.Bold), Theme.Text, Pad + 16, y, W - 2 * Pad - 16);
            var sub = (task.Origin is { } origin ? $"via {origin} · " : "") + $"há {task.Elapsed(now)}" +
                      (task.Eta is { } eta ? $" · faltam {(task.EtaEstimated ? "~" : "")}{PcText.Span(eta)}" : "");
            PcPaint.Text(g, sub, Theme.Font("mono", 11.5f), Theme.Label, Pad + 16, y + 19, W - 2 * Pad - 16);
            if (task.Progress is { } progress)
            {
                PcPaint.Bar(g, new RectangleF(Pad + 16, y + 42, W - 2 * Pad - 16, 6), progress * 100, Theme.Orange);
                y += 12;
            }
        }
        else
        {
            using (var dot = new SolidBrush(Theme.TextFaint)) g.FillEllipse(dot, Pad + 1, y + 5, 8, 8);
            PcPaint.Text(g, "Nenhuma tarefa pesada", Theme.Font("mono", 12.5f, FontStyle.Bold), Theme.TextDim, Pad + 16, y);
            PcPaint.Text(g, "nenhum render ou exportação detectado", Theme.Font("mono", 11.5f), Theme.TextFaint, Pad + 16, y + 19, W - 2 * Pad - 16);
        }
        y += 50;

        if (pc.TopCpu.Count > 0)
        {
            PcPaint.Text(g, "mais ativos", Theme.Font("mono", 10.5f), Theme.TextFaint, Pad, y);
            y += 22;
            foreach (var p in pc.TopCpu.Take(3))
            {
                PcPaint.Text(g, p.Name + (p.Count > 1 ? $" ({p.Count})" : ""), Theme.Font("mono", 11.5f), Theme.Text, Pad, y, 170);
                PcPaint.RightText(g, $"{p.CpuPercent:0}% · {PcText.Mb(p.MemoryMb)}", Theme.Font("mono", 11.5f), Theme.Label, W - Pad, y);
                y += 17;
            }
            y += 8;
        }
        foreach (var alert in pc.Alerts)
        {
            PcPaint.Text(g, "⚠ " + alert.Text, Theme.Font("mono", 11.5f, FontStyle.Bold), Theme.Red, Pad, y, W - 2 * Pad);
            y += 19;
        }
        PcPaint.Text(g, pc.Advice, Theme.Font("mono", 11f, FontStyle.Bold), PcPaint.VerdictColor(pc.Verdict), Pad, y + 4, W - 2 * Pad);
        PcPaint.Text(g, "clique abre gráficos e processos", Theme.Font("mono", 10.5f), Theme.TextFaint, Pad, y + 23, W - 2 * Pad);
    }
}

/// <summary>
/// Details window (click on the PC card): ten minutes of CPU, GPU, memory, temperatures and disk activity, and who is
/// using the machine. Updates with each reading while open.
/// </summary>
internal sealed class PcDetailsForm : DarkForm
{
    private const int LogicalW = 800;
    // The graph column has room for three volumes at its original height.
    private int LogicalH => 664 + Math.Max(0, (_pc?.Disks.Count ?? 0) - 3) * 21;
    private float _scale = 1;
    private PcSnapshot? _pc;
    private IReadOnlyList<PcSample> _history = [];
    private PcLimits _limits = new(85, 97, 90, 50);

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public string PcName { get; set; } = "Computador";

    public PcDetailsForm() : base("Computador")
    {
        StartPosition = FormStartPosition.CenterScreen;
        AllowMinimize();
        BackColor = Theme.Skin(Color.FromArgb(10, 13, 22));
        AutoScaleMode = AutoScaleMode.None;
        KeyPreview = true;
        KeyDown += (_, e) => { if (e.KeyCode == Keys.Escape) Close(); };
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint, true);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        ApplyScale(DeviceDpi);
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        ApplyScale(e.DeviceDpiNew);
    }

    private void ApplyScale(int dpi)
    {
        var area = Screen.FromControl(this).WorkingArea;
        _scale = Math.Min(dpi / 96f, Math.Min((area.Width - 40f) / LogicalW, (area.Height - 80f) / (LogicalH + TitleBar.LogicalHeight)));
        Bar.Height = (int)Math.Round(TitleBar.LogicalHeight * _scale);
        ClientSize = new Size((int)Math.Ceiling(LogicalW * _scale), (int)Math.Ceiling(LogicalH * _scale) + Bar.Height);
    }

    public void ShowData(PcSnapshot? pc, IReadOnlyList<PcSample> history, PcLimits limits)
    {
        var height = LogicalH;
        (_pc, _history, _limits) = (pc, history, limits);
        if (height != LogicalH && IsHandleCreated) ApplyScale(DeviceDpi);
        Invalidate();
    }

    internal Bitmap Snapshot(PcSnapshot? pc, IReadOnlyList<PcSample> history, PcLimits limits)
    {
        (_pc, _history, _limits, _scale) = (pc, history, limits, 1);
        Bar.Height = 0; // the off-screen picture is the content only
        var bmp = new Bitmap(LogicalW, LogicalH);
        using var g = Graphics.FromImage(bmp);
        g.Clear(BackColor);
        OnPaint(new PaintEventArgs(g, new Rectangle(0, 0, LogicalW, LogicalH)));
        return bmp;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.TranslateTransform(0, Bar.Height); // below the title bar
        g.ScaleTransform(_scale, _scale);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        using (var bg = new SolidBrush(BackColor)) g.FillRectangle(bg, 0, 0, LogicalW, LogicalH);
        const float pad = 22;
        PcPaint.Glyph(g, new RectangleF(pad, 18, 40, 40), PcPaint.Accent, 8);
        PcPaint.Text(g, PcName, Theme.Font("mono", 19f, FontStyle.Bold), Theme.Text, pad + 54, 16);
        if (_pc is not { } pc)
        {
            PcPaint.Text(g, "lendo o computador…", Theme.Font("mono", 12.5f), Theme.Label, pad + 54, 42);
            return;
        }
        var machine = (pc.GpuName ?? "") + (pc.OnBattery == true ? $" · bateria {pc.BatteryPercent}%" : pc.OnBattery == false ? " · na tomada" : "");
        PcPaint.RightText(g, machine.Trim(' ', '·'), Theme.Font("mono", 11.5f), Theme.Label, LogicalW - pad, 22);
        const string pace = "atualiza a cada 2 s · últimos 10 min";
        var paceFont = Theme.Font("mono", 10.5f);
        PcPaint.RightText(g, pace, paceFont, Theme.TextFaint, LogicalW - pad, 42);
        // The verdict and its advice share the line with the note on the right when they fit; a long advice goes
        // to a line of its own instead of running over that note.
        var verdictFont = Theme.Font("mono", 12.5f, FontStyle.Bold);
        var verdictColor = PcPaint.VerdictColor(pc.Verdict);
        var whole = pc.VerdictLabel + " · " + pc.Advice;
        var free = LogicalW - pad - g.MeasureString(pace, paceFont).Width - 12 - (pad + 70);
        var oneLine = g.MeasureString(whole, verdictFont).Width <= free;
        using (var dot = new SolidBrush(verdictColor)) g.FillEllipse(dot, pad + 56, oneLine ? 46 : 42, 9, 9);
        if (oneLine) PcPaint.Text(g, whole, verdictFont, verdictColor, pad + 70, 41, free);
        else
        {
            PcPaint.Text(g, pc.VerdictLabel, verdictFont, verdictColor, pad + 70, 37, free);
            PcPaint.Text(g, pc.Advice, Theme.Font("mono", 11f), Theme.Label, pad + 70, 56, LogicalW - pad - (pad + 70));
        }

        // Left column: graphs.
        const float graphW = 470, graphH = 62, block = 96;
        var y = 78f;
        void GraphBlock(string title, string value, Color valueColor, Action<RectangleF> draw)
        {
            PcPaint.Text(g, title, Theme.Font("mono", 12.5f, FontStyle.Bold), Theme.Text, pad, y);
            PcPaint.RightText(g, value, Theme.Font("mono", 12.5f, FontStyle.Bold), valueColor, pad + graphW, y);
            var r = new RectangleF(pad, y + 22, graphW, graphH);
            draw(r);
            using var edge = new Pen(Theme.Skin(Color.FromArgb(38, 46, 68)), 1f);
            g.DrawRectangle(edge, r.X, r.Y, r.Width, r.Height);
            y += block;
        }
        var span = PcMonitor.HistorySpan;
        GraphBlock("CPU", $"{pc.CpuPercent:0}%" + (pc.CpuMhz is { } mhz ? $" · {mhz / 1000:0.0} GHz" : ""), PcPaint.LoadColor(pc.CpuPercent, Theme.Text),
            r => PcPaint.Graph(g, r, _history, s => s.Cpu, 100, PcPaint.Accent, span));
        GraphBlock("GPU" + (pc.GpuName is { } name ? " · " + name : ""), !pc.HasGpu ? "sem leitura" : $"{pc.GpuPercent:0}%" +
            (pc.VramUsedMb is { } vu ? $" · VRAM {PcText.Mb(vu)}" + (pc.VramTotalMb is { } vt ? $" de {PcText.Mb(vt)}" : "") : "") + (pc.GpuWatts is { } w ? $" · {w:0} W" : ""),
            PcPaint.LoadColor(pc.GpuPercent ?? 0, Theme.Text), r => PcPaint.Graph(g, r, _history, s => s.Gpu, 100, Theme.Orange, span));
        GraphBlock("Memória", $"{PcText.Gb(pc.RamUsedGb)} de {PcText.Gb(pc.RamTotalGb)} GB · {pc.RamPercent:0}%", PcPaint.LoadColor(pc.RamPercent, Theme.Text),
            r => PcPaint.Graph(g, r, _history, s => s.Ram, 100, Theme.Purple, span));
        GraphBlock("Temperaturas", $"CPU {PcText.Temp(pc.CpuTempC)} · GPU {PcText.Temp(pc.GpuTempC)}",
            pc.CpuTempC >= _limits.CpuTemp || pc.GpuTempC >= _limits.GpuTemp ? Theme.Red : Theme.Text, r =>
            {
                PcPaint.Graph(g, r, _history, s => s.CpuTemp - 30, 80, PcPaint.Accent, span, fill: false);
                var points = Line(r, _history, s => s.GpuTemp - 30, 80, span);
                if (points.Length > 1)
                    using (var pen = new Pen(Theme.Orange, 1.8f) { LineJoin = LineJoin.Round }) g.DrawLines(pen, points);
                PcPaint.Text(g, "110°", Theme.Font("mono", 9.5f), Theme.TextFaint, r.X + 3, r.Y + 1);
                PcPaint.Text(g, "30°", Theme.Font("mono", 9.5f), Theme.TextFaint, r.X + 3, r.Bottom - 14);
            });
        var ioMax = Math.Max(10d * 1024 * 1024, _history.Count == 0 ? 0 : _history.Max(s => s.DiskBps) * 1.15);
        var rates = pc.Disks.Count > 2
            ? $"{pc.Disks.Count} unidades · {PcText.Rate(pc.Disks.Sum(d => d.IoBps))}"
            : string.Join(" · ", pc.Disks.Select(d => $"{d.Letter}: {PcText.Rate(d.IoBps)}"));
        GraphBlock("Discos (leitura + gravação)", rates, Theme.Text, r =>
        {
            PcPaint.Graph(g, r, _history, s => s.DiskBps, ioMax, Theme.Green, span);
            PcPaint.Text(g, PcText.Rate(ioMax), Theme.Font("mono", 9.5f), Theme.TextFaint, r.X + 3, r.Y + 1);
        });
        foreach (var d in pc.Disks)
        {
            var low = d == pc.MainDisk && d.FreeGb < _limits.DiskFreeGb;
            PcPaint.Text(g, $"{d.Letter}:", Theme.Font("mono", 12.5f, FontStyle.Bold), Theme.Text, pad, y);
            PcPaint.Bar(g, new RectangleF(pad + 30, y + 5, 250, 8), d.UsedPercent, low ? Theme.Red : PcPaint.Accent);
            PcPaint.Text(g, $"{PcText.Gb(d.FreeGb)} GB livres de {PcText.Gb(d.TotalGb)}", Theme.Font("mono", 11.5f), low ? Theme.Red : Theme.Label, pad + 290, y);
            y += 21;
        }

        // Right column: who is using the machine.
        var x = pad + graphW + 28;
        var right = LogicalW - pad;
        var ry = 78f;
        void Listing(string title, IReadOnlyList<ProcUse> items, Func<ProcUse, string> value, string empty)
        {
            PcPaint.Text(g, title, Theme.Font("mono", 12.5f, FontStyle.Bold), Theme.Text, x, ry);
            using (var line = new Pen(Theme.Skin(Color.FromArgb(38, 46, 68)), 1f)) g.DrawLine(line, x, ry + 21, right, ry + 21);
            ry += 27;
            if (items.Count == 0) { PcPaint.Text(g, empty, Theme.Font("mono", 11.5f), Theme.TextFaint, x, ry); ry += 18; }
            foreach (var p in items)
            {
                PcPaint.Text(g, p.Name + (p.Count > 1 ? $" ({p.Count})" : ""), Theme.Font("mono", 11.5f), Theme.Text, x, ry, right - x - 78);
                PcPaint.RightText(g, value(p), Theme.Font("mono", 11.5f), Theme.Label, right, ry);
                ry += 18;
            }
            ry += 14;
        }
        Listing("Mais CPU", pc.TopCpu, p => $"{p.CpuPercent:0}%", "ninguém acima de 0,5%");
        Listing("Mais memória", pc.TopMemory, p => PcText.Mb(p.MemoryMb), "sem leitura");
        if (pc.HasGpu) Listing("Mais GPU", pc.TopGpu, p => $"{p.GpuPercent:0}%", "ninguém acima de 1%");

        // Task and alerts.
        var now = DateTimeOffset.Now;
        PcPaint.Text(g, "Tarefa pesada", Theme.Font("mono", 12.5f, FontStyle.Bold), Theme.Text, x, ry);
        using (var line = new Pen(Theme.Skin(Color.FromArgb(38, 46, 68)), 1f)) g.DrawLine(line, x, ry + 21, right, ry + 21);
        ry += 27;
        if (pc.Task is { } task)
        {
            PcPaint.Text(g, task.Line, Theme.Font("mono", 11.5f, FontStyle.Bold), task.Kind == TaskKind.Heavy ? Theme.Amber : Theme.Orange, x, ry, right - x);
            PcPaint.Text(g, (task.Origin is { } origin ? $"via {origin} · " : "") + $"há {task.Elapsed(now)}" +
                (task.Eta is { } eta ? $" · faltam {(task.EtaEstimated ? "~" : "")}{PcText.Span(eta)}" : ""), Theme.Font("mono", 11f), Theme.Label, x, ry + 18, right - x);
            if (task.Progress is { } progress) PcPaint.Bar(g, new RectangleF(x, ry + 40, right - x, 6), progress * 100, Theme.Orange);
            ry += 54;
        }
        else { PcPaint.Text(g, "nenhuma detectada", Theme.Font("mono", 11.5f), Theme.TextFaint, x, ry); ry += 24; }
        foreach (var alert in pc.Alerts)
        {
            PcPaint.Text(g, "⚠ " + alert.Text, Theme.Font("mono", 11f, FontStyle.Bold), Theme.Red, x, ry, right - x);
            ry += 18;
        }
        PcPaint.Text(g, "Tempo restante só aparece quando o script de render informa o progresso. Sem isso, o painel mostra há quanto tempo a tarefa roda.",
            Theme.Font("mono", 10f), Theme.TextFaint, pad, LogicalH - 26, LogicalW - 2 * pad);
    }

    private static PointF[] Line(RectangleF r, IReadOnlyList<PcSample> history, Func<PcSample, double?> pick, double max, TimeSpan span)
    {
        if (history.Count < 2) return [];
        var end = history[^1].At;
        var points = new List<PointF>();
        foreach (var s in history)
        {
            if (pick(s) is not { } v) continue;
            var x = r.Right - (float)((end - s.At).TotalSeconds / span.TotalSeconds) * r.Width;
            if (x >= r.X) points.Add(new PointF(x, r.Bottom - 1 - (float)Math.Clamp(v / max, 0, 1) * (r.Height - 2)));
        }
        return points.ToArray();
    }
}
