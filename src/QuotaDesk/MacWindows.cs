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
            case "processos": MacProcessesForm.Open(); break;
            case "limpar": MacCleanupForm.Open(); break;
            case "otimizar": MacOptimizeForm.Open(refresh); break;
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

    internal static Button Button(string text, int width = 120) => new()
    {
        Text = text, Width = width, Height = 32, FlatStyle = FlatStyle.Flat, BackColor = Panel, ForeColor = Ink,
        FlatAppearance = { BorderColor = Color.FromArgb(90, 104, 132) }, Cursor = Cursors.Hand
    };

    internal static void Style(Form form, string title, Size size)
    {
        form.Text = $"{MacConfig.Name} · {title}";
        form.BackColor = Back;
        form.ForeColor = Ink;
        form.Font = new Font("Segoe UI", 10f);
        form.StartPosition = FormStartPosition.CenterScreen;
        form.ClientSize = size;
        form.ShowInTaskbar = true;
        try { form.Icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath!); } catch (Exception ex) when (ex is ArgumentException or IOException) { }
    }

    internal static string Quote(string text) => "'" + text.Replace("'", "'\\''") + "'";
}

/// <summary>The Mac's processes, heaviest first; one can be ended, always after a confirmation.</summary>
internal sealed class MacProcessesForm : Form
{
    private static MacProcessesForm? _open;

    public static void Open()
    {
        if (_open is { IsDisposed: false }) { _open.Activate(); _ = _open.LoadAsync(); return; }
        _open = new MacProcessesForm();
        _open.Show();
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
    private readonly CancellationTokenSource _closing = new();
    private bool _loading;

    private MacProcessesForm()
    {
        MacUi.Style(this, "Processos", new Size(800, 520));
        _list.Columns.Add("Processo", 260);
        _list.Columns.Add("CPU do Mac", 100, HorizontalAlignment.Right);
        _list.Columns.Add("Memória", 100, HorizontalAlignment.Right);
        _list.Columns.Add("Há", 90, HorizontalAlignment.Right);
        _list.Columns.Add("PID", 70, HorizontalAlignment.Right);
        _list.Columns.Add("Comando", 600);
        var bar = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 48, Padding = new Padding(10, 8, 10, 8), BackColor = MacUi.Back };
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
            if (!ok) { _status.Text = "Não foi possível ler: " + (error.Length > 0 ? error : "resposta incompleta"); return; }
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
        finally { if (!IsDisposed) _lower.Enabled = _list.SelectedItems.Count == 1; }
    }

    private async Task EndAsync()
    {
        if (_list.SelectedItems.Count != 1 || _list.SelectedItems[0].Tag is not MacMonitor.MacProc p) return;
        if (MessageBox.Show(this, $"Encerrar \"{p.Name}\" (PID {p.Pid}) no Mac?\n\nO que ele estiver fazendo e não tiver salvo se perde.",
                Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        _end.Enabled = false;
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
        await LoadAsync();
    }
}
