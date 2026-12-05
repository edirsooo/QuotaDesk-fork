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
    private readonly Button _end = MacUi.Button("Encerrar…", 130);
    private readonly Label _status = new() { AutoSize = true, ForeColor = MacUi.Dim, Margin = new Padding(12, 9, 0, 0) };
    private readonly CancellationTokenSource _closing = new();
    private bool _loading;

    private MacProcessesForm()
    {
        MacUi.Style(this, "Processos", new Size(780, 520));
        _list.Columns.Add("Processo", 260);
        _list.Columns.Add("CPU do Mac", 100, HorizontalAlignment.Right);
        _list.Columns.Add("Memória", 100, HorizontalAlignment.Right);
        _list.Columns.Add("Há", 90, HorizontalAlignment.Right);
        _list.Columns.Add("PID", 70, HorizontalAlignment.Right);
        _list.Columns.Add("Comando", 600);
        var bar = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 48, Padding = new Padding(10, 8, 10, 8), BackColor = MacUi.Back };
        bar.Controls.AddRange([_refresh, _end, _status]);
        Controls.Add(_list);
        Controls.Add(bar);
        _end.Enabled = false;
        _list.SelectedIndexChanged += (_, _) => _end.Enabled = _list.SelectedItems.Count == 1;
        _refresh.Click += async (_, _) => await LoadAsync();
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

/// <summary>
/// Clears regenerable caches and render leftovers on the Mac. It lists first, the user picks and confirms, and the items
/// go to the Mac's own Trash (nothing is erased: the space comes back when the Trash is emptied). The exchange folder and
/// anything outside the user's home and temporary folder are never touched.
/// </summary>
internal sealed class MacCleanupForm : Form
{
    private static MacCleanupForm? _open;

    public static void Open()
    {
        if (_open is { IsDisposed: false }) { _open.Activate(); return; }
        _open = new MacCleanupForm();
        _open.Show();
    }

    /// <summary>For --mac-action: the window on its own.</summary>
    public static MacCleanupForm Create() => _open = new MacCleanupForm();

    internal const string ListScript = """
        T="$(getconf DARWIN_USER_TEMP_DIR 2>/dev/null)"; T="${T%/}"
        item() { [ -e "$1" ] || return; case "$1" in *Shared*|/Volumes/*) return;; esac; printf '%s\t%s\n' "$(du -sk "$1" 2>/dev/null | cut -f1)" "$1"; }
        echo @@HOME; echo "$HOME"
        echo @@TMP; echo "$T"
        echo @@LIST
        item "$HOME/Library/Caches/Homebrew"
        item "$HOME/.npm/_cacache"
        item "$HOME/.cache/cycles"
        find "$HOME/Projects" -maxdepth 4 \( -name '*.tmp' -o -name '*.blend1' -o -name '*.blend@' -o -name '*.part' -o -name '*.crdownload' -o -name '.remotion' \) 2>/dev/null | while IFS= read -r f; do item "$f"; done
        [ -n "$T" ] && find "$T" -maxdepth 1 \( -name 'remotion-*' -o -name 'react-motion-*' -o -name 'blender_*' -o -name 'puppeteer_dev_*' -o -name 'ffmpeg*' \) 2>/dev/null | while IFS= read -r f; do item "$f"; done
        echo @@END
        """;

    internal sealed record Item(string Path, double Kb, string What, bool Checked);

    /// <summary>The listing, each path with what it is; the Blender cache comes unticked (the next render rebuilds it, slower).</summary>
    internal static List<Item> Parse(string output)
    {
        var s = MacMonitor.Sections(output);
        var home = s.TryGetValue("HOME", out var h) && h.Count > 0 ? h[0].Trim().TrimEnd('/') : "";
        if (home.Length < 2) return [];
        var temp = s.TryGetValue("TMP", out var t) && t.Count > 0 ? t[0].Trim() : "";
        var items = new List<Item>();
        foreach (var line in s.TryGetValue("LIST", out var l) ? l : [])
        {
            var tab = line.IndexOf('\t');
            if (tab <= 0 || !double.TryParse(line[..tab], out var kb)) continue;
            var path = line[(tab + 1)..].Trim();
            if (!Safe(path, home, temp)) continue;
            var (what, on) = path switch
            {
                _ when path.EndsWith("/Library/Caches/Homebrew", StringComparison.Ordinal) => ("Downloads guardados do Homebrew", true),
                _ when path.EndsWith("/.npm/_cacache", StringComparison.Ordinal) => ("Cache do npm", true),
                _ when path.EndsWith("/.cache/cycles", StringComparison.Ordinal) => ("Cache do Blender (Cycles): a próxima render refaz, mais devagar", false),
                _ when path.Contains("/Projects/", StringComparison.Ordinal) => ("Sobra de render em ~/Projects", true),
                _ => ("Temporário de render do sistema", true)
            };
            items.Add(new Item(path, kb, what, on));
        }
        return items;
    }

    /// <summary>Only inside the user's home or the temporary folder, never the exchange folder or another disk.</summary>
    internal static bool Safe(string path, string home, string temp) =>
        path.Length > 1 && !path.Contains("Shared", StringComparison.OrdinalIgnoreCase) && !path.StartsWith("/Volumes/", StringComparison.Ordinal)
        && !path.Contains("/../", StringComparison.Ordinal) && !path.Contains('\n')
        && (path.StartsWith(home + "/", StringComparison.Ordinal) || temp.Length > 1 && path.StartsWith(temp + "/", StringComparison.Ordinal))
        && path != home + "/Projects";

    /// <summary>The move: every path checked again on the Mac, then moved to ~/.Trash/QuotaDesk-limpeza-&lt;data&gt;.</summary>
    internal static string MoveScript(IEnumerable<string> paths, DateTime now)
    {
        var b = new StringBuilder();
        b.AppendLine("T=\"$(getconf DARWIN_USER_TEMP_DIR 2>/dev/null)\"; T=\"${T%/}\"");
        b.AppendLine($"D=\"$HOME/.Trash/QuotaDesk-limpeza-{now:yyyy-MM-dd_HHmmss}\"; mkdir -p \"$D\" || exit 1");
        b.AppendLine("""
            one() {
              case "$1" in *Shared*|/Volumes/*|*/../*) echo "PULADO $1"; return;; esac
              case "$1" in "$HOME"/*) ;; "$T"/*) [ -n "$T" ] || { echo "PULADO $1"; return; } ;; *) echo "PULADO $1"; return;; esac
              [ -e "$1" ] || { echo "SUMIU $1"; return; }
              mv "$1" "$D/$2-$(basename "$1")" && echo "OK $1" || echo "ERRO $1"
            }
            """);
        var i = 0;
        foreach (var p in paths) b.AppendLine($"one {MacUi.Quote(p)} {++i}");
        b.AppendLine("echo @@END");
        return b.ToString();
    }

    private readonly ListView _list = new()
    {
        View = View.Details, CheckBoxes = true, FullRowSelect = true, Dock = DockStyle.Fill, BorderStyle = BorderStyle.None,
        BackColor = MacUi.Panel, ForeColor = MacUi.Ink
    };
    private readonly Button _go = MacUi.Button("Mover para a Lixeira do Mac…", 230);
    private readonly Button _reload = MacUi.Button("Procurar de novo", 150);
    private readonly Label _status = new() { AutoSize = true, ForeColor = MacUi.Dim, Margin = new Padding(12, 9, 0, 0) };
    private readonly CancellationTokenSource _closing = new();

    private MacCleanupForm()
    {
        MacUi.Style(this, "Limpar", new Size(820, 460));
        var intro = new Label
        {
            Dock = DockStyle.Top, Height = 54, Padding = new Padding(12, 10, 12, 0), ForeColor = MacUi.Dim,
            Text = "Caches que se refazem sozinhos e sobras de render. Nada é apagado: o que você marcar vai para a Lixeira do Mac " +
                   "(o espaço volta quando ela for esvaziada). A pasta Shared fica fora da lista. Em ~/Projects, a busca lista apenas os temporários reconhecidos."
        };
        _list.Columns.Add("O que é", 330);
        _list.Columns.Add("Tamanho", 100, HorizontalAlignment.Right);
        _list.Columns.Add("Onde", 520);
        var bar = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 48, Padding = new Padding(10, 8, 10, 8), BackColor = MacUi.Back };
        bar.Controls.AddRange([_go, _reload, _status]);
        Controls.Add(_list);
        Controls.Add(intro);
        Controls.Add(bar);
        _go.Enabled = false;
        _list.ItemChecked += (_, _) => Totals();
        _reload.Click += async (_, _) => await LoadAsync();
        _go.Click += async (_, _) => await MoveAsync();
        Shown += async (_, _) => await LoadAsync();
        FormClosed += (_, _) => { _closing.Cancel(); if (_open == this) _open = null; };
    }

    private static string Size(double kb) => kb >= 1024 * 1024 ? $"{kb / 1024 / 1024:0.0} GB" : kb >= 1024 ? $"{kb / 1024:0} MB" : $"{kb:0} KB";

    private void Totals()
    {
        var picked = _list.CheckedItems.Cast<ListViewItem>().Sum(i => ((Item)i.Tag!).Kb);
        _go.Enabled = _list.CheckedItems.Count > 0;
        _status.Text = _list.Items.Count == 0 ? "Nada para limpar." : $"Marcado: {Size(picked)} em {_list.CheckedItems.Count} item(ns)";
    }

    private async Task LoadAsync()
    {
        _go.Enabled = _reload.Enabled = false;
        _status.Text = "Procurando no Mac…";
        try
        {
            var (ok, output, error) = await MacMonitor.RunSshAsync(ListScript, TimeSpan.FromSeconds(60), _closing.Token);
            if (IsDisposed) return;
            if (!ok) { _status.Text = "Não foi possível ler: " + (error.Length > 0 ? error : "resposta incompleta"); return; }
            _list.BeginUpdate();
            _list.Items.Clear();
            foreach (var item in Parse(output))
                _list.Items.Add(new ListViewItem([item.What, Size(item.Kb), item.Path]) { Tag = item, Checked = item.Checked });
            _list.EndUpdate();
            Totals();
        }
        catch (OperationCanceledException) { }
        finally { if (!IsDisposed) _reload.Enabled = true; }
    }

    private async Task MoveAsync()
    {
        var picked = _list.CheckedItems.Cast<ListViewItem>().Select(i => (Item)i.Tag!).ToList();
        if (picked.Count == 0) return;
        var list = string.Join("\n", picked.Take(12).Select(p => $"• {p.What} ({Size(p.Kb)})")) + (picked.Count > 12 ? $"\n… e mais {picked.Count - 12}" : "");
        if (MessageBox.Show(this, $"Mover para a Lixeira do Mac?\n\n{list}\n\nTotal: {Size(picked.Sum(p => p.Kb))}. Dá para recuperar pela Lixeira do Mac até ela ser esvaziada.",
                Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        _go.Enabled = _reload.Enabled = false;
        _status.Text = "Movendo…";
        try
        {
            var (_, output, error) = await MacMonitor.RunSshAsync(MoveScript(picked.Select(p => p.Path), DateTime.Now), TimeSpan.FromSeconds(120), _closing.Token);
            if (IsDisposed) return;
            var lines = output.Replace("\r", "").Split('\n');
            var moved = lines.Count(l => l.StartsWith("OK ", StringComparison.Ordinal));
            var failed = lines.Where(l => l.StartsWith("ERRO ", StringComparison.Ordinal) || l.StartsWith("PULADO ", StringComparison.Ordinal)).ToList();
            MessageBox.Show(this, $"{moved} de {picked.Count} item(ns) foram para a Lixeira do Mac." +
                (failed.Count > 0 ? "\n\nNão movidos:\n" + string.Join("\n", failed.Take(8)) : "") +
                (moved == 0 && error.Length > 0 ? "\n\n" + error : "") +
                "\n\nPara liberar o espaço de vez, esvazie a Lixeira do Mac quando quiser.", Text);
        }
        catch (OperationCanceledException) { return; }
        await LoadAsync();
    }
}
