using System.Drawing;
using System.Drawing.Drawing2D;
using System.Text;

namespace AIUsageMonitor;

/// <summary>
/// Handles the Mac card's buttons. Processos and Limpar are windows of QuotaDesk itself;
/// Tela (RustDesk), Terminal, Arquivos and T3 open the usual programs (see <see cref="MacActions"/>).
/// </summary>
internal static class MacUi
{
    public static void Handle(string id, IWin32Window owner, Action refresh)
    {
        switch (id)
        {
            case "processos": MacProcessesForm.Open(owner); break;
            case "limpar": MacCleanupForm.Open(); break;
            case "otimizar": MacOptimizeForm.Open(refresh, owner); break;
            case "atualizar": refresh(); break;
            case "login":
                try { MacActions.SetLogin(!MacActions.LoginOn); }
                catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
                {
                    MessageBox.Show(owner, "Não foi possível mudar a abertura com o Windows: " + ex.Message, "QuotaDesk · " + MacConfig.Name);
                }
                break;
            default: MacActions.RunWithNotice(id, owner); break;
        }
    }

    internal static readonly Color Back = Color.FromArgb(12, 15, 24);
    internal static readonly Color Panel = Color.FromArgb(20, 25, 38);
    internal static readonly Color Ink = Color.FromArgb(226, 232, 244);
    internal static readonly Color Dim = Color.FromArgb(150, 160, 182);

    private sealed class ActionButton : Button
    {
        protected override void OnPaint(PaintEventArgs e)
        {
            if (Enabled || SystemInformation.HighContrast) { base.OnPaint(e); return; }
            e.Graphics.Clear(BackColor);
            ControlPaint.DrawBorder(e.Graphics, ClientRectangle, Color.FromArgb(57, 65, 82), ButtonBorderStyle.Solid);
            TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle, Dim,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
        }
    }

    /// <summary>
    /// The button sizes itself to its text (AutoSize), never narrower than <paramref name="width"/> logical
    /// px times the screen scale. With fixed pixels the text was cut at 150% ("Otimizar", "Analisar de").
    /// </summary>
    internal static Button Button(string text, int width = 120) => new ActionButton()
    {
        Text = text, Width = width, Height = 32, MinimumSize = new Size(width, 32),
        AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(6, 0, 6, 0),
        FlatStyle = FlatStyle.Flat, BackColor = Panel, ForeColor = Ink,
        FlatAppearance = { BorderColor = Color.FromArgb(90, 104, 132) }, Cursor = Cursors.Hand
    };

    [System.Runtime.InteropServices.DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int GetWindowLong(IntPtr hwnd, int index);

    internal static void Style(Form form, string title, Size size)
    {
        form.Text = $"{MacConfig.Name} · {title}";
        form.BackColor = Back;
        form.ForeColor = Ink;
        form.Font = new Font("Segoe UI", 10f);
        form.AutoScaleMode = AutoScaleMode.None;
        var area = Screen.FromPoint(Cursor.Position).WorkingArea;
        form.StartPosition = FormStartPosition.Manual;
        form.ClientSize = size;
        form.Size = new Size(Math.Min(form.Width, area.Width), Math.Min(form.Height, area.Height));
        form.Location = new Point(area.Left + (area.Width - form.Width) / 2, area.Top + (area.Height - form.Height) / 2);
        form.ShowInTaskbar = true;
        try { form.Icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath!); } catch (Exception ex) when (ex is ArgumentException or IOException) { }
        // the sizes above are logical (96 dpi). Windows scales the font to the monitor but not the pixels,
        // so at 150% the buttons, columns and window stayed at 100% around a 150% text. Scale them once the window
        // knows its monitor, and again when it moves to another one. The title bar follows the dark theme too.
        var dpi = 96;
        form.HandleCreated += (_, _) =>
        {
            var dark = 1;
            _ = DwmSetWindowAttribute(form.Handle, 20, ref dark, sizeof(int));
            var now = form.DeviceDpi;
            if (now == dpi) return;
            var s = now / 96f;
            var scaled = new Size((int)(size.Width * s), (int)(size.Height * s));
            var screen = Screen.FromHandle(form.Handle).WorkingArea;
            var inside = screen.IntersectsWith(form.Bounds);   // previews draw it off screen: leave it there
            form.ClientSize = scaled;
            if (inside)
            {
                form.Size = new Size(Math.Min(form.Width, screen.Width), Math.Min(form.Height, screen.Height));
                form.Location = new Point(screen.Left + (screen.Width - form.Width) / 2, screen.Top + (screen.Height - form.Height) / 2);
            }
            Rescale(form, now / (float)dpi);
            dpi = now;
        };
        form.DpiChanged += (_, e) => { Rescale(form, e.DeviceDpiNew / (float)Math.Max(1, dpi)); dpi = e.DeviceDpiNew; };
    }

    /// <summary>Buttons' minimum widths and the lists' fixed columns follow the scale (the first column fills the rest).</summary>
    private static void Rescale(Control root, float factor)
    {
        if (Math.Abs(factor - 1) < 0.01f) return;
        foreach (Control c in root.Controls)
        {
            if (c is ActionButton b) b.MinimumSize = new Size((int)Math.Round(b.MinimumSize.Width * factor), (int)Math.Round(b.MinimumSize.Height * factor));
            else if (c is ListView list)
                foreach (ColumnHeader column in list.Columns)
                    if (column.Index != FlexColumn(list)) column.Width = (int)Math.Round(column.Width * factor);
            Rescale(c, factor);
        }
    }

    private static int FlexColumn(ListView list) => list.Tag is int flex ? flex : 0;

    /// <summary>
    /// An explanation on top of a window: its height follows the text, so the second line ("Nenhuma IA
    /// ativa…") is never cut at 150% or in a narrow window.
    /// </summary>
    internal static void FitIntro(Label intro)
    {
        void Fit()
        {
            var width = Math.Max(40, intro.Width - intro.Padding.Horizontal);
            var text = TextRenderer.MeasureText(intro.Text, intro.Font, new Size(width, int.MaxValue), TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl);
            var height = text.Height + intro.Padding.Vertical + intro.Font.Height / 3;
            if (intro.Height != height) intro.Height = height;
        }
        intro.AutoSize = false;
        intro.Resize += (_, _) => Fit();
        intro.TextChanged += (_, _) => Fit();
        intro.FontChanged += (_, _) => Fit();
        intro.HandleCreated += (_, _) => Fit();
    }

    internal static string Quote(string text) => "'" + text.Replace("'", "'\\''") + "'";

    internal static FlowLayoutPanel Actions()
    {
        var bar = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = new Padding(10, 5, 10, 5), BackColor = Back, WrapContents = true
        };
        void FitLabels()
        {
            foreach (var label in bar.Controls.OfType<Label>())
                label.MaximumSize = new Size(Math.Max(1, bar.ClientSize.Width - bar.Padding.Horizontal - label.Margin.Horizontal), 0);
        }
        bar.SizeChanged += (_, _) => FitLabels();
        bar.ControlAdded += (_, _) => FitLabels();
        return bar;
    }

    internal static void StyleColumns(ListView list, int flex = 0, int minFlex = 0)
    {
        // The descriptive column takes the room left; only a really narrow window scrolls sideways.
        list.Tag = flex;
        var first = list.Columns[flex];
        var baseDpi = 96;
        var minWidth = minFlex > 0 ? minFlex : first.Width * 3 / 5;
        void Fit()
        {
            if (!list.IsHandleCreated) return;
            var otherWidth = list.Columns.Cast<ColumnHeader>().Where(column => column.Index != flex).Sum(column => column.Width);
            // Room for the vertical scroll bar is kept even before it shows (the rows arrive after the first fit).
            var hasV = (GetWindowLong(list.Handle, -16) & 0x00200000) != 0;   // GWL_STYLE, WS_VSCROLL
            var reserve = hasV ? 0 : SystemInformation.GetVerticalScrollBarWidthForDpi(list.DeviceDpi);
            var width = Math.Max(minWidth * list.DeviceDpi / baseDpi, list.ClientSize.Width - otherWidth - reserve);
            if (first.Width != width) first.Width = width;
        }
        list.ClientSizeChanged += (_, _) => Fit();
        list.SizeChanged += (_, _) => Fit();
        list.HandleCreated += (_, _) => Fit();
        list.OwnerDraw = true;
        list.DrawItem += (_, e) => e.DrawDefault = true;
        list.DrawSubItem += (_, e) => e.DrawDefault = true;
        list.DrawColumnHeader += (_, e) =>
        {
            using var brush = new SolidBrush(Color.FromArgb(41, 48, 64));
            e.Graphics.FillRectangle(brush, e.Bounds);
            var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis;
            if (e.Header?.TextAlign == HorizontalAlignment.Right) flags |= TextFormatFlags.Right;
            TextRenderer.DrawText(e.Graphics, e.Header?.Text, list.Font, Rectangle.Inflate(e.Bounds, -4, 0), Ink, flags);
        };
    }
}

/// <summary>The Mac's processes, heaviest first; one can be ended, always after a confirmation.</summary>
internal sealed class MacProcessesForm : Form
{
    private static MacProcessesForm? _open;

    public static void Open(IWin32Window? owner = null)
    {
        if (_open is { IsDisposed: false }) { MonitorContext.BringWindowToFront(_open); _ = _open.LoadAsync(); return; }
        _open = new MacProcessesForm();
        _open.Show(owner);
    }

    /// <summary>For --mac-action: the window on its own.</summary>
    public static MacProcessesForm Create() => _open = new MacProcessesForm();

    internal const string Script = """
        echo @@CORES; sysctl -n hw.ncpu
        echo @@PS; ps -Ao pid=,pcpu=,rss=,etime=,args= -r | head -40 | cut -c1-400
        echo @@END
        """;

    private readonly ListView _list = new()
    {
        View = View.Details, FullRowSelect = true, MultiSelect = false, Dock = DockStyle.Fill, BorderStyle = BorderStyle.None,
        BackColor = MacUi.Panel, ForeColor = MacUi.Ink, HideSelection = false
    };
    private readonly Button _refresh = MacUi.Button("Atualizar");
    private readonly Button _lower = MacUi.Button("Reduzir prioridade", 150);
    private readonly Button _end = MacUi.Button("Encerrar…", 130);
    private readonly Label _status = new() { AutoSize = true, ForeColor = MacUi.Dim, Margin = new Padding(12, 9, 0, 0) };
    /// <summary>When the Mac cannot be read, the reason shows inside the empty list, not only in the grey footer.</summary>
    private readonly Label _empty = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, BackColor = MacUi.Panel, ForeColor = Theme.Amber, Visible = false, Padding = new Padding(24) };
    private readonly CancellationTokenSource _closing = new();
    private bool _loading, _acting;

    private MacProcessesForm()
    {
        MacUi.Style(this, "Processos", new Size(800, 520));
        _list.Columns.Add("Processo", 220);
        _list.Columns.Add("CPU do Mac", 100, HorizontalAlignment.Right);
        _list.Columns.Add("Memória", 100, HorizontalAlignment.Right);
        _list.Columns.Add("Há", 80, HorizontalAlignment.Right);
        _list.Columns.Add("PID", 70, HorizontalAlignment.Right);
        _list.Columns.Add("Comando", 600);
        MacUi.StyleColumns(_list, flex: 5, minFlex: 170);
        _list.Controls.Add(_empty);
        var bar = MacUi.Actions();
        bar.Controls.AddRange([_refresh, _lower, _end, _status]);
        Controls.Add(_list);
        Controls.Add(bar);
        _lower.Enabled = _end.Enabled = false;
        _list.SelectedIndexChanged += (_, _) => _lower.Enabled = _end.Enabled = _list.SelectedItems.Count == 1;
        _refresh.Click += async (_, _) => await LoadAsync();
        _lower.Click += async (_, _) => await LowerPriorityAsync();
        _end.Click += async (_, _) => await EndAsync();
        Shown += async (_, _) => await LoadAsync();
        FormClosed += (_, _) => { _closing.Cancel(); if (_open == this) _open = null; };
    }

    internal static List<(MacMonitor.MacProc Proc, double Share)> Parse(string output)
    {
        var s = MacMonitor.Sections(output);
        var cores = s.TryGetValue("CORES", out var c) && c.Count > 0 && int.TryParse(c[0].Trim(), out var n) && n > 0 ? n : 1;
        return [.. (s.TryGetValue("PS", out var ps) ? ps : []).Select(MacMonitor.ParseProc).OfType<MacMonitor.MacProc>()
            .Where(p => p.Args.Length > 0).Select(p => (p, p.Cpu / cores))];
    }

    private async Task LoadAsync()
    {
        if (_loading) return;
        _loading = true;
        _refresh.Enabled = false;
        _status.Text = "Lendo os processos do Mac…";
        try
        {
            var (ok, output, error) = await MacMonitor.RunSshAsync(Script, TimeSpan.FromSeconds(20), _closing.Token);
            if (IsDisposed) return;
            if (!ok)
            {
                _status.Text = "Não foi possível ler: " + (error.Length > 0 ? error : "resposta incompleta");
                ShowEmpty(_list.Items.Count == 0 ? $"Não consegui ler o Mac ({(error.Length > 0 ? error : "resposta incompleta")}).\nConfira se ele está ligado e na rede e clique em Atualizar." : null);
                return;
            }
            ShowEmpty(null);
            var rows = Parse(output);
            var selected = _list.SelectedItems.Count == 1 ? (int?)((MacMonitor.MacProc)_list.SelectedItems[0].Tag!).Pid : null;
            _list.BeginUpdate();
            _list.Items.Clear();
            foreach (var (p, share) in rows)
            {
                var item = new ListViewItem([p.Name, $"{share:0.0}%", $"{p.RssKb / 1024:0} MB", PcText.Span(p.Elapsed), p.Pid.ToString(), p.Args]) { Tag = p };
                _list.Items.Add(item);
                if (p.Pid == selected) item.Selected = true;
            }
            _list.EndUpdate();
            _status.Text = $"{rows.Count} processos · {DateTime.Now:HH:mm:ss}";
        }
        catch (OperationCanceledException) { }
        finally
        {
            _loading = false;
            if (!IsDisposed) _refresh.Enabled = true;
        }
    }

    private async Task LowerPriorityAsync()
    {
        if (_list.SelectedItems.Count != 1 || _list.SelectedItems[0].Tag is not MacMonitor.MacProc p) return;
        _lower.Enabled = false;
        _acting = true;
        try
        {
            var (ok, output, error) = await MacMonitor.RunSshAsync($"renice +10 -p {p.Pid} 2>&1; echo @@END", TimeSpan.FromSeconds(20), _closing.Token);
            if (IsDisposed) return;
            if (!ok || output.Contains("Operation not permitted", StringComparison.Ordinal) || output.Contains("Permission denied", StringComparison.Ordinal))
                MessageBox.Show(this, $"O Mac não permitiu reduzir a prioridade de \"{p.Name}\": {(error.Length > 0 ? error : output.Trim())}", Text);
            else
                _status.Text = $"Prioridade de \"{p.Name}\" reduzida (renice +10)";
        }
        catch (OperationCanceledException) { return; }
        finally { _acting = false; if (!IsDisposed) _lower.Enabled = _list.SelectedItems.Count == 1; }
    }

    private async Task EndAsync()
    {
        if (_list.SelectedItems.Count != 1 || _list.SelectedItems[0].Tag is not MacMonitor.MacProc p) return;
        if (MessageBox.Show(this, $"Encerrar \"{p.Name}\" (PID {p.Pid}) no Mac?\n\nO que ele estiver fazendo e não tiver salvo se perde.",
                Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        _end.Enabled = false;
        _acting = true;
        try
        {
            var (_, output, _) = await MacMonitor.RunSshAsync($"kill {p.Pid} 2>&1; sleep 2; kill -0 {p.Pid} 2>/dev/null && echo VIVO; echo @@END", TimeSpan.FromSeconds(20), _closing.Token);
            if (IsDisposed) return;
            if (output.Contains("VIVO", StringComparison.Ordinal) &&
                MessageBox.Show(this, $"\"{p.Name}\" não fechou. Forçar o encerramento (kill -9)?", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes)
                await MacMonitor.RunSshAsync($"kill -9 {p.Pid}; echo @@END", TimeSpan.FromSeconds(20), _closing.Token);
            else if (output.Contains("Operation not permitted", StringComparison.Ordinal))
                MessageBox.Show(this, $"O Mac não deixou encerrar \"{p.Name}\": é um processo do sistema.", Text);
        }
        catch (OperationCanceledException) { return; }
        finally { _acting = false; }
        await LoadAsync();
    }

    private void ShowEmpty(string? message)
    {
        _empty.Text = message ?? "";
        _empty.Visible = message is not null;
    }

    /// <summary>While a priority change or an end runs on the Mac the window stays open (closing cut the ssh in the middle).</summary>
    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (_acting && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            _status.Text = "Aguarde terminar: o comando ainda está rodando no Mac.";
            return;
        }
        base.OnFormClosing(e);
    }
}
