using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;

namespace AIUsageMonitor;

/// <summary>
/// Interactive process list and safe one-click optimization for both the Windows PC (Meu PC) and the
/// Mac. Never deletes files permanently unasked and never closes active AI or render apps when relieving memory/CPU.
/// </summary>
internal static class PcProcessOps
{
    private static readonly HashSet<string> ProtectedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Idle", "System", "Registry", "Memory Compression", "smss", "csrss", "wininit", "services", "lsass", "svchost",
        "winlogon", "fontdrvhost", "dwm", "explorer", "QuotaDesk", "Taskmgr"
    };

    private static readonly HashSet<string> KeepPriorityNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Idle", "System", "Registry", "Memory Compression", "smss", "csrss", "wininit", "services", "lsass", "svchost",
        "winlogon", "fontdrvhost", "dwm", "explorer", "QuotaDesk", "T3 Code (Beta)", "claude", "codex", "node",
        "ffmpeg", "blender", "obs64", "Resolve", "audiodg", "tailscaled", "tailscale-ipn", "rustdesk"
    };

    public static bool IsProtected(int pid, string name) =>
        pid <= 4 || pid == Environment.ProcessId || ProtectedNames.Contains(name);

    public static bool ShouldKeepPriority(int pid, string name) =>
        IsProtected(pid, name) || KeepPriorityNames.Contains(name) || name.StartsWith("ffmpeg", StringComparison.OrdinalIgnoreCase);

    public static string PriorityLabel(ProcessPriorityClass? p) => p switch
    {
        ProcessPriorityClass.Idle => "Baixa",
        ProcessPriorityClass.BelowNormal => "Abaixo do normal",
        ProcessPriorityClass.Normal => "Normal",
        ProcessPriorityClass.AboveNormal => "Acima do normal",
        ProcessPriorityClass.High => "Alta",
        ProcessPriorityClass.RealTime => "Tempo real",
        _ => "—"
    };

    public static ProcessPriorityClass? ReadPriority(int pid)
    {
        try
        {
            using var proc = Process.GetProcessById(pid);
            return proc.PriorityClass;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
        {
            return null;
        }
    }

    public static bool TrySetPriority(int pid, ProcessPriorityClass priority, out string? error)
    {
        error = null;
        try
        {
            using var proc = Process.GetProcessById(pid);
            proc.PriorityClass = priority;
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
        {
            error = ex.Message;
            return false;
        }
    }

    public static int TrimWorkingSets(int foregroundPid)
    {
        var count = 0;
        var self = Environment.ProcessId;
        foreach (var proc in Process.GetProcesses())
        {
            try
            {
                if (proc.Id <= 4 || proc.Id == self || proc.Id == foregroundPid) continue;
                if (ProtectedNames.Contains(proc.ProcessName)) continue;
                if (proc.WorkingSet64 < 60L * 1024 * 1024) continue;
                var handle = OpenProcess(PROCESS_SET_QUOTA | PROCESS_QUERY_LIMITED_INFORMATION, false, proc.Id);
                if (handle == IntPtr.Zero) continue;
                try { if (SetProcessWorkingSetSize(handle, new IntPtr(-1), new IntPtr(-1))) count++; }
                finally { CloseHandle(handle); }
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { }
            finally { proc.Dispose(); }
        }
        return count;
    }

    public static int ForegroundPid()
    {
        var hwnd = GetForegroundWindow();
        if (hwnd == IntPtr.Zero) return 0;
        _ = GetWindowThreadProcessId(hwnd, out var pid);
        return (int)pid;
    }

    private const uint PROCESS_SET_QUOTA = 0x0100;
    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, int pid);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetProcessWorkingSetSize(IntPtr process, IntPtr minSize, IntPtr maxSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
}

/// <summary>Interactive process list for the Windows PC (mirrors MacProcessesForm).</summary>
internal sealed class PcProcessesForm : Form
{
    private static PcProcessesForm? _open;

    public static void Open(PcMonitor? monitor, IWin32Window? owner)
    {
        if (_open is { IsDisposed: false }) { MonitorContext.BringWindowToFront(_open); _open.LoadProcesses(); return; }
        _open = new PcProcessesForm(monitor);
        _open.Show(owner);
    }

    private sealed record Row(int Pid, string Name, double Cpu, double Gpu, double MemoryMb, ProcessPriorityClass? Priority);

    private readonly PcMonitor? _monitor;
    private readonly ListView _list = new()
    {
        View = View.Details, FullRowSelect = true, MultiSelect = false, Dock = DockStyle.Fill, BorderStyle = BorderStyle.None,
        BackColor = MacUi.Panel, ForeColor = MacUi.Ink, HideSelection = false
    };
    private readonly Button _refresh = MacUi.Button("Atualizar");
    private readonly Button _lower = MacUi.Button("Reduzir prioridade", 150);
    private readonly Button _normal = MacUi.Button("Restaurar normal", 140);
    private readonly Button _end = MacUi.Button("Encerrar…", 120);
    private readonly Button _taskmgr = MacUi.Button("Gerenciador…", 130);
    private readonly Label _status = new() { AutoSize = true, ForeColor = MacUi.Dim, Margin = new Padding(12, 9, 0, 0) };

    private PcProcessesForm(PcMonitor? monitor)
    {
        _monitor = monitor;
        MacUi.Style(this, "Processos", new Size(840, 540));
        Text = $"{PcText.MachineName()} · Processos";
        _list.Columns.Add("Processo", 240);
        _list.Columns.Add("CPU", 80, HorizontalAlignment.Right);
        _list.Columns.Add("GPU", 80, HorizontalAlignment.Right);
        _list.Columns.Add("Memória", 100, HorizontalAlignment.Right);
        _list.Columns.Add("Prioridade", 140);
        _list.Columns.Add("PID", 75, HorizontalAlignment.Right);
        MacUi.StyleColumns(_list);
        var bar = MacUi.Actions();
        bar.Controls.AddRange([_refresh, _lower, _normal, _end, _taskmgr, _status]);
        Controls.Add(_list);
        Controls.Add(bar);
        _lower.Enabled = _normal.Enabled = _end.Enabled = false;
        _list.SelectedIndexChanged += (_, _) => UpdateButtons();
        _refresh.Click += (_, _) => LoadProcesses();
        _lower.Click += (_, _) => ChangePriority(ProcessPriorityClass.BelowNormal);
        _normal.Click += (_, _) => ChangePriority(ProcessPriorityClass.Normal);
        _end.Click += (_, _) => EndSelected();
        _taskmgr.Click += (_, _) =>
        {
            try { Process.Start(Path.Combine(Environment.SystemDirectory, "Taskmgr.exe"))?.Dispose(); }
            catch (System.ComponentModel.Win32Exception ex) { MessageBox.Show(this, ex.Message, Text); }
        };
        Shown += (_, _) => LoadProcesses();
        FormClosed += (_, _) => { if (_open == this) _open = null; };
    }

    private Row? Selected => _list.SelectedItems.Count == 1 ? _list.SelectedItems[0].Tag as Row : null;

    private void UpdateButtons()
    {
        var r = Selected;
        var canTouch = r is not null && !PcProcessOps.IsProtected(r.Pid, r.Name);
        _lower.Enabled = canTouch && r!.Priority != ProcessPriorityClass.BelowNormal;
        _normal.Enabled = canTouch && r!.Priority is not null and not ProcessPriorityClass.Normal;
        _end.Enabled = canTouch;
    }

    private void LoadProcesses()
    {
        var selectedPid = Selected?.Pid;
        var rows = new List<Row>();
        var snap = _monitor?.LastProcesses() ?? [];
        if (snap.Count > 0)
        {
            foreach (var p in snap.Take(80))
                rows.Add(new Row(p.Pid, p.Name, p.CpuPercent, p.GpuPercent, p.MemoryMb, PcProcessOps.ReadPriority(p.Pid)));
        }
        else
        {
            foreach (var p in Process.GetProcesses())
            {
                try
                {
                    if (p.Id <= 4) continue;
                    ProcessPriorityClass? pri = null;
                    try { pri = p.PriorityClass; } catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { }
                    rows.Add(new Row(p.Id, p.ProcessName, 0, 0, p.PrivateMemorySize64 / 1048576d, pri));
                }
                catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
                finally { p.Dispose(); }
            }
            rows = rows.OrderByDescending(r => r.MemoryMb).Take(80).ToList();
        }
        _list.BeginUpdate();
        _list.Items.Clear();
        foreach (var r in rows)
        {
            var item = new ListViewItem([
                r.Name,
                $"{r.Cpu:0.0}%",
                r.Gpu > 0.1 ? $"{r.Gpu:0.0}%" : "—",
                PcText.Mb(r.MemoryMb),
                PcProcessOps.PriorityLabel(r.Priority),
                r.Pid.ToString()
            ]) { Tag = r };
            _list.Items.Add(item);
            if (r.Pid == selectedPid) item.Selected = true;
        }
        _list.EndUpdate();
        UpdateButtons();
        _status.Text = $"{rows.Count} processos · {DateTime.Now:HH:mm:ss}";
    }

    private void ChangePriority(ProcessPriorityClass target)
    {
        if (Selected is not { } r) return;
        if (!PcProcessOps.TrySetPriority(r.Pid, target, out var err))
            MessageBox.Show(this, $"Não foi possível alterar a prioridade de \"{r.Name}\": {err}", Text);
        LoadProcesses();
    }

    private void EndSelected()
    {
        if (Selected is not { } r || PcProcessOps.IsProtected(r.Pid, r.Name)) return;
        if (MessageBox.Show(this, $"Encerrar \"{r.Name}\" (PID {r.Pid})?\n\nO que ele estiver fazendo e não tiver salvo se perde.",
                Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        try
        {
            using var p = Process.GetProcessById(r.Pid);
            p.Kill(entireProcessTree: true);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
        {
            MessageBox.Show(this, $"Não foi possível encerrar \"{r.Name}\": {ex.Message}", Text);
        }
        LoadProcesses();
    }
}

/// <summary>
/// One-click safe optimization for the Windows PC (Meu PC): hibernates background AI/site tabs in Central,
/// trims idle RAM working sets, lowers priority of heavy background apps, moves old Windows %TEMP% files to the
/// Recycle Bin, and optionally empties the approved review folder.
/// </summary>
internal sealed class PcOptimizeForm : Form
{
    private static PcOptimizeForm? _open;

    public static void Open(PcMonitor? monitor, Func<int>? suspendTabs, Func<int>? countTabs, Action? openCleanup, Action? openProcesses, Func<string>? trashFolder, IWin32Window? owner)
    {
        if (_open is { IsDisposed: false }) { MonitorContext.BringWindowToFront(_open); _ = _open.ScanAsync(); return; }
        _open = new PcOptimizeForm(monitor, suspendTabs, countTabs, openCleanup, openProcesses, trashFolder);
        _open.Show(owner);
    }

    /// <summary>
    /// One line of the list. <paramref name="Measured"/> is what the review folder held when it was
    /// analysed: only that is erased, never what arrived after the analysis.
    /// </summary>
    private sealed record ActionItem(string Kind, string Title, string Detail, long Bytes, bool DefaultChecked, List<CleanFile>? TempFiles = null, List<int>? Pids = null, string? TrashPath = null, DiskCleanup.Inventory? Measured = null);

    private readonly PcMonitor? _monitor;
    private readonly Func<int>? _suspendTabs;
    private readonly Func<int>? _countTabs;
    private readonly Action? _openCleanup;
    private readonly Action? _openProcesses;
    private readonly Func<string>? _trashFolder;
    private readonly ListView _list = new()
    {
        View = View.Details, CheckBoxes = true, FullRowSelect = true, Dock = DockStyle.Fill, BorderStyle = BorderStyle.None,
        BackColor = MacUi.Panel, ForeColor = MacUi.Ink
    };
    private readonly Label _intro = new() { Dock = DockStyle.Top, Height = 56, Padding = new Padding(12, 10, 12, 0), ForeColor = MacUi.Dim };
    private readonly Button _run = MacUi.Button("Otimizar agora", 150);
    private readonly Button _scan = MacUi.Button("Analisar de novo", 145);
    private readonly Button _cleanup = MacUi.Button("Limpeza…", 150);
    private readonly Button _procs = MacUi.Button("Processos…", 115);
    private readonly Label _status = new() { AutoSize = true, ForeColor = MacUi.Dim, Margin = new Padding(10, 9, 0, 0) };
    private readonly CancellationTokenSource _closing = new();
    private bool _busy, _running;

    private PcOptimizeForm(PcMonitor? monitor, Func<int>? suspendTabs, Func<int>? countTabs, Action? openCleanup, Action? openProcesses, Func<string>? trashFolder)
    {
        _monitor = monitor;
        _suspendTabs = suspendTabs;
        _countTabs = countTabs;
        _openCleanup = openCleanup;
        _openProcesses = openProcesses;
        _trashFolder = trashFolder;
        MacUi.Style(this, "Otimizar", new Size(860, 480));
        MacUi.FitIntro(_intro);
        Text = $"{PcText.MachineName()} · Otimizar computador";
        _list.Columns.Add("Otimização", 340);
        _list.Columns.Add("Impacto", 120, HorizontalAlignment.Right);
        _list.Columns.Add("Detalhes", 360);
        MacUi.StyleColumns(_list);
        var bar = MacUi.Actions();
        bar.Controls.AddRange([_run, _scan, _cleanup, _procs, _status]);
        Controls.Add(_list);
        Controls.Add(_intro);
        Controls.Add(bar);
        _run.Enabled = false;
        _list.ItemChecked += (_, _) => UpdateButtonState();
        _scan.Click += async (_, _) => await ScanAsync();
        _run.Click += async (_, _) => await RunSelectedAsync();
        _cleanup.Click += (_, _) => _openCleanup?.Invoke();
        _procs.Click += (_, _) => _openProcesses?.Invoke();
        Shown += async (_, _) => await ScanAsync();
        FormClosed += (_, _) => { _closing.Cancel(); if (_open == this) _open = null; };
    }

    private void UpdateButtonState()
    {
        if (_busy) return;
        _run.Enabled = _list.CheckedItems.Count > 0;
    }

    private async Task ScanAsync()
    {
        if (_busy) return;
        _busy = true;
        _run.Enabled = _scan.Enabled = false;
        _status.Text = "Analisando computador…";
        var mem = PcMonitor.ReadMemoryGb();
        var pc = _monitor?.Current;
        _intro.Text = $"RAM livre: {PcText.Gb(mem.FreeGb)} de {PcText.Gb(mem.TotalGb)} GB ({100 - (mem.TotalGb > 0 ? mem.UsedGb / mem.TotalGb * 100 : 0):0}% livre)" +
            (pc is not null ? $" · CPU {pc.CpuPercent:0}% · GPU {(pc.GpuPercent is { } gp ? $"{gp:0}%" : "--")}" : "") +
            "\nNenhuma IA ativa nem aplicativo principal será fechado; arquivos temporários vão para a Lixeira do Windows.";
        try
        {
            var tabCount = _countTabs?.Invoke() ?? 0;
            var snapshotProcs = _monitor?.LastProcesses() ?? [];
            var trashPath = _trashFolder?.Invoke() ?? DiskCleanup.DefaultFolder;
            var items = await Task.Run(() => BuildActions(tabCount, snapshotProcs, trashPath, _closing.Token), _closing.Token);
            if (IsDisposed) return;
            _list.BeginUpdate();
            _list.Items.Clear();
            foreach (var a in items)
            {
                var impact = a.Bytes > 0 ? DiskCleanup.Size(a.Bytes) : a.Pids is { Count: > 0 } p ? Plural(p.Count, "processo", "processos") : a.Kind == "tabs" ? Plural(tabCount, "aba", "abas") : "RAM";
                _list.Items.Add(new ListViewItem([a.Title, impact, a.Detail]) { Tag = a, Checked = a.DefaultChecked });
            }
            _list.EndUpdate();
            _status.Text = items.Count == 1 ? "1 ação pronta" : $"{items.Count} ações prontas";
        }
        catch (OperationCanceledException) { }
        finally
        {
            _busy = false;
            if (!IsDisposed) { _scan.Enabled = true; UpdateButtonState(); }
        }
    }

    private static List<ActionItem> BuildActions(int tabCount, IReadOnlyList<PcMonitor.PcProcSnapshot> procs, string trashPath, CancellationToken token)
    {
        var list = new List<ActionItem>();
        list.Add(new ActionItem("tabs",
            "Hibernar abas em segundo plano na Central",
            tabCount > 0 ? $"{Plural(tabCount, "aba ociosa", "abas ociosas")} (inclui Claude/ChatGPT/T3 sem turno) voltam sem recarregar" : "Nenhuma aba extra aberta fora de foco",
            0, tabCount > 0));

        list.Add(new ActionItem("ram",
            "Liberar RAM retida por aplicativos ociosos",
            "Devolve páginas ociosas (Working Set) sem fechar nem reiniciar nenhum programa",
            0, true));

        var fg = PcProcessOps.ForegroundPid();
        var heavyPids = new List<int>();
        var heavyNames = new List<string>();
        foreach (var p in procs)
        {
            if (p.Pid == fg || PcProcessOps.ShouldKeepPriority(p.Pid, p.Name)) continue;
            if (p.CpuPercent < 8 && p.MemoryMb < 350 && p.GpuPercent < 10) continue;
            if (PcProcessOps.ReadPriority(p.Pid) is ProcessPriorityClass.Normal or ProcessPriorityClass.AboveNormal)
            {
                heavyPids.Add(p.Pid);
                if (!heavyNames.Contains(p.Name, StringComparer.OrdinalIgnoreCase)) heavyNames.Add(p.Name);
            }
        }
        if (heavyPids.Count > 0)
            list.Add(new ActionItem("priority",
                "Reduzir prioridade de processos pesados em 2º plano",
                "Abaixo do normal para: " + string.Join(", ", heavyNames.Take(5)) + (heavyNames.Count > 5 ? $" (+{heavyNames.Count - 5})" : ""),
                0, true, Pids: heavyPids));

        var tempFiles = ScanOldTemp(Path.GetTempPath(), TimeSpan.FromHours(12), token);
        if (tempFiles.Count > 0)
            list.Add(new ActionItem("temp",
                "Enviar temporários antigos do C: (%TEMP%) para a Lixeira",
                $"{Plural(tempFiles.Count, "arquivo", "arquivos")} com mais de 12 h fora de uso",
                tempFiles.Sum(f => f.Bytes), true, TempFiles: tempFiles));

        if (ReviewAction(trashPath, token) is { } review) list.Add(review);
        return list;
    }

    /// <summary>The review folder, measured now; the erase later removes exactly this measure (see <see cref="EmptyReview"/>).</summary>
    private static ActionItem? ReviewAction(string trashPath, CancellationToken token)
    {
        if (!Directory.Exists(trashPath) || DiskCleanup.FolderProblem(trashPath) is not null) return null;
        var measured = DiskCleanup.Take(trashPath, token);
        var bytes = measured.Entries.Sum(e => e.Bytes);
        var files = measured.Entries.Sum(e => e.Files);
        if (files == 0) return null;
        return new ActionItem("review",
            "Esvaziar a pasta de revisão (o que foi medido agora)",
            $"{files:N0} {(files == 1 ? "arquivo" : "arquivos")} em {trashPath} · apaga de vez após confirmação; o que chegar depois fica",
            bytes, false, TrashPath: trashPath, Measured: measured);
    }

    /// <summary>Erases only what the analysis measured; with no measure, nothing (never a fresh, unseen listing).</summary>
    private static DiskCleanup.EmptyResult EmptyReview(ActionItem review) =>
        review is { TrashPath: { } folder, Measured: { } measured } ? DiskCleanup.Empty(folder, measured) : new DiskCleanup.EmptyResult(0, 0, [], 0);

    /// <summary>
    /// For --selftest-pc: measure a review folder, drop a new file in it, run the erase as the window does.
    /// The new file must stay and the count must match what was shown.
    /// </summary>
    internal static (bool NewFileKept, long Shown, long Freed, int Deleted) ReviewSelfTest(string folder, string arrivesLater)
    {
        var review = ReviewAction(folder, CancellationToken.None) ?? throw new InvalidOperationException("pasta de revisão não aceita: " + (DiskCleanup.FolderProblem(folder) ?? "vazia"));
        File.WriteAllBytes(arrivesLater, new byte[777]);
        var result = EmptyReview(review);
        return (File.Exists(arrivesLater), review.Bytes, result.Freed, result.Deleted);
    }

    private static List<CleanFile> ScanOldTemp(string tempRoot, TimeSpan minAge, CancellationToken token)
    {
        var files = new List<CleanFile>();
        if (!Directory.Exists(tempRoot) || DiskCleanup.LinkOnTheWay(tempRoot)) return files;
        var cutoff = DateTime.UtcNow - minAge;
        var stack = new Stack<DirectoryInfo>();
        stack.Push(new DirectoryInfo(tempRoot));
        var opts = new EnumerationOptions { RecurseSubdirectories = false, IgnoreInaccessible = true, AttributesToSkip = 0 };
        while (stack.Count > 0 && files.Count < 4000)
        {
            token.ThrowIfCancellationRequested();
            var dir = stack.Pop();
            IEnumerable<FileSystemInfo> items;
            try { items = dir.EnumerateFileSystemInfos("*", opts).ToList(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { continue; }
            foreach (var entry in items)
            {
                token.ThrowIfCancellationRequested();
                if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
                if (entry is DirectoryInfo sub)
                {
                    if (!sub.Name.StartsWith(CleanupSender.StagingPrefix, StringComparison.OrdinalIgnoreCase)) stack.Push(sub);
                    continue;
                }
                if (entry is FileInfo fi)
                {
                    try
                    {
                        if (fi.LastWriteTimeUtc > cutoff || fi.Length <= 0) continue;
                        if (CleanupScan.InUse(fi.FullName, out var id) is not null || id is null) continue;
                        files.Add(new CleanFile(fi.FullName, fi.Length, fi.LastWriteTimeUtc, id));
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                }
            }
        }
        return files;
    }

    private async Task RunSelectedAsync()
    {
        if (_busy) return;
        var picked = _list.CheckedItems.Cast<ListViewItem>().Select(i => (ActionItem)i.Tag!).ToList();
        if (picked.Count == 0) return;

        var review = picked.FirstOrDefault(p => p.Kind == "review");
        if (review is not null)
        {
            var ok = MessageBox.Show(this,
                $"Você marcou esvaziar a pasta de revisão:\n{review.TrashPath}\n\nIsso apaga de vez {DiskCleanup.Size(review.Bytes)}: só o que estava lá na análise. O que chegou depois fica.\nConfirmar?",
                Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes;
            if (!ok) return;
        }

        _busy = true;
        _running = true;
        _run.Enabled = _scan.Enabled = false;
        _status.Text = "Aplicando otimizações…";
        var owner = Handle;   // read here, on the window's thread, never inside the background task
        var beforeMem = PcMonitor.ReadMemoryGb();
        var summary = new List<string>();
        try
        {
            foreach (var act in picked)
            {
                if (act.Kind == "tabs")
                {
                    var n = _suspendTabs?.Invoke() ?? 0;
                    summary.Add(n > 0 ? $"{Plural(n, "aba da Central hibernada", "abas da Central hibernadas")}" : "Abas da Central já descansando");
                }
                else if (act.Kind == "ram")
                {
                    var trimmed = await Task.Run(() => PcProcessOps.TrimWorkingSets(PcProcessOps.ForegroundPid()), _closing.Token);
                    summary.Add($"RAM ajustada em {Plural(trimmed, "processo", "processos")}");
                }
                else if (act.Kind == "priority" && act.Pids is { Count: > 0 })
                {
                    var lowered = await Task.Run(() => act.Pids.Count(pid => PcProcessOps.TrySetPriority(pid, ProcessPriorityClass.BelowNormal, out _)), _closing.Token);
                    summary.Add($"{Plural(lowered, "processo", "processos")} em prioridade baixa");
                }
                else if (act.Kind == "temp" && act.TempFiles is { Count: > 0 })
                {
                    var report = await Task.Run(() => RecycleTempFiles(act.TempFiles, owner, _closing.Token), _closing.Token);
                    summary.Add($"{Plural(report.Recycled, "temporário", "temporários")} ({DiskCleanup.Size(report.RecycledBytes)}) na Lixeira");
                }
                else if (act.Kind == "review" && review is not null)
                {
                    var empty = await Task.Run(() => EmptyReview(review), _closing.Token);
                    summary.Add($"Revisão esvaziada: {DiskCleanup.Size(empty.Freed)} ({Plural(empty.Deleted, "arquivo", "arquivos")})" +
                        (empty.Changed > 0 ? $" · {Plural(empty.Changed, "item mudou", "itens mudaram")} depois da análise e ficou" : ""));
                }
            }
            if (IsDisposed) return;
            var afterMem = PcMonitor.ReadMemoryGb();
            var deltaGb = afterMem.FreeGb - beforeMem.FreeGb;
            var ramLine = $"RAM livre: {PcText.Gb(beforeMem.FreeGb)} GB → {PcText.Gb(afterMem.FreeGb)} GB" + (deltaGb >= 0.05 ? $" (+{PcText.Gb(deltaGb)} GB)" : "");
            MessageBox.Show(this, ramLine + "\n\n• " + string.Join("\n• ", summary), Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (OperationCanceledException) { return; }
        finally
        {
            _busy = false;
            _running = false;
            if (!IsDisposed) _scan.Enabled = true;
        }
        await ScanAsync();
    }

    /// <summary>While the optimization runs the window stays open (like the cleanup): closing would leave it half done, unreported.</summary>
    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (_running && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            _status.Text = "Aguarde terminar: a otimização está em andamento.";
            return;
        }
        base.OnFormClosing(e);
    }

    internal static string Plural(int n, string one, string many) => $"{n:N0} {(n == 1 ? one : many)}";

    private static SendReport RecycleTempFiles(List<CleanFile> files, IntPtr owner, CancellationToken cancel)
    {
        var tempRoot = Path.GetFullPath(Path.GetTempPath()).TrimEnd('\\');
        var guid = Volumes.GuidOf(tempRoot);
        if (guid is null) return new SendReport();
        var root = Path.GetPathRoot(tempRoot) ?? @"C:\";
        var rel = tempRoot.Length > root.Length ? tempRoot[root.Length..].TrimStart('\\') : "";
        var place = new CleanupPlace { Volume = guid, Relative = rel, Letter = root.TrimEnd('\\'), Label = Volumes.Label(root), Pc = Environment.MachineName };
        var status = new PlaceStatus(place, PlaceState.Ready, tempRoot, $"{place.Letter} · Temp");
        var item = new CleanupItem
        {
            Kind = CleanupKinds.WebTemp,
            Path = tempRoot,
            IsFolder = false,
            Shown = "Temp",
            Files = files,
            Bytes = files.Sum(f => f.Bytes),
            Checked = true,
            PlaceKey = place.Key,
            Volume = guid,
        };
        var plan = CleanupSender.Plan([item], DateTime.Now);
        if (plan.Count == 0 || !plan[0].Recycle) return new SendReport();
        return CleanupSender.Send([item], [status], plan, null, cancel, owner);
    }
}

/// <summary>
/// Safe one-click optimization for the Mac over SSH: moves regenerable caches and render leftovers to the Mac
/// Trash (never rm) and lowers priority (renice +10) of idle heavy background processes without interrupting active
/// renders or AI tools.
/// </summary>
internal sealed class MacOptimizeForm : Form
{
    private static MacOptimizeForm? _open;

    public static void Open(Action? refreshMac, IWin32Window? owner = null)
    {
        if (_open is { IsDisposed: false }) { MonitorContext.BringWindowToFront(_open); _ = _open.LoadAsync(); return; }
        _open = new MacOptimizeForm(refreshMac);
        _open.Show(owner);
    }

    private static readonly string[] KeepMacNames = ["ffmpeg", "blender", "remotion", "claude", "codex", "t3", "sshd", "WindowServer", "Finder", "Dock", "launchd", "Terminal", "RustDesk", "tailscaled", "node"];

    /// <summary>
    /// MacOS's own services: Spotlight (mds, mds_stores, mdworker…), Siri and the kernel come and go by
    /// themselves, mostly run as root (renice from the user fails) and lowering them frees no memory. Never offered.
    /// </summary>
    private static readonly string[] MacSystemNames = ["mds", "mdworker", "mdsync", "siriactionsd", "siriknowledged", "kernel_task", "BackgroundShortcutRunner", "photoanalysisd", "mediaanalysisd", "corespotlightd", "spotlightknowledged", "backupd", "softwareupdated", "XprotectService", "syspolicyd", "trustd", "cloudd", "bird", "fileproviderd", "coreaudiod", "hidd", "opendirectoryd", "logd", "powerd", "configd"];

    internal static bool MacSystemProcess(string name, string args) =>
        MacSystemNames.Any(s => name.StartsWith(s, StringComparison.OrdinalIgnoreCase))
        || args.StartsWith("/System/", StringComparison.Ordinal) || args.StartsWith("/usr/libexec/", StringComparison.Ordinal)
        || args.StartsWith("/usr/sbin/", StringComparison.Ordinal) || args.StartsWith("/sbin/", StringComparison.Ordinal);

    private sealed record MacOptItem(string Kind, string Title, string Impact, string Detail, bool DefaultChecked, string? Path = null, int[]? Pids = null);

    private readonly Action? _refreshMac;
    private readonly ListView _list = new()
    {
        View = View.Details, CheckBoxes = true, FullRowSelect = true, Dock = DockStyle.Fill, BorderStyle = BorderStyle.None,
        BackColor = MacUi.Panel, ForeColor = MacUi.Ink
    };
    private readonly Button _go = MacUi.Button("Otimizar selecionados", 180);
    private readonly Button _reload = MacUi.Button("Analisar de novo", 135);
    private readonly Button _clean = MacUi.Button("Limpar arquivos…", 145);
    private readonly Button _procs = MacUi.Button("Processos…", 115);
    private readonly Button _trash = MacUi.Button("Lixeira do Mac", 130);
    private readonly Label _status = new() { AutoSize = true, ForeColor = MacUi.Dim, Margin = new Padding(10, 9, 0, 0) };
    private readonly CancellationTokenSource _closing = new();
    private bool _busy, _running;

    private MacOptimizeForm(Action? refreshMac)
    {
        _refreshMac = refreshMac;
        MacUi.Style(this, "Otimizar", new Size(880, 490));
        var intro = new Label
        {
            Dock = DockStyle.Top, Height = 54, Padding = new Padding(12, 10, 12, 0), ForeColor = MacUi.Dim,
            Text = "Move caches que se refazem sozinhos para a Lixeira do Mac (nada é apagado de vez) e pode reduzir a prioridade (renice +10) de apps pesados. " +
                   "Temporários de render só aparecem com mais de 2 h parados e sem ffmpeg, Blender ou Remotion rodando; IAs (T3/Claude/Codex) e projetos não são tocados."
        };
        MacUi.FitIntro(intro);
        _list.Columns.Add("Otimização no Mac", 330);
        _list.Columns.Add("Impacto", 100, HorizontalAlignment.Right);
        _list.Columns.Add("Detalhes", 410);
        MacUi.StyleColumns(_list);
        var bar = MacUi.Actions();
        bar.Controls.AddRange([_go, _reload, _clean, _procs, _trash, _status]);
        Controls.Add(_list);
        Controls.Add(intro);
        Controls.Add(bar);
        _go.Enabled = false;
        _list.ItemChecked += (_, _) => { if (!_busy) _go.Enabled = _list.CheckedItems.Count > 0; };
        _reload.Click += async (_, _) => await LoadAsync();
        _go.Click += async (_, _) => await RunAsync();
        _clean.Click += (_, _) => MacCleanupForm.Open();
        _procs.Click += (_, _) => MacProcessesForm.Open();
        _trash.Click += async (_, _) => await OpenMacTrashAsync();
        Shown += async (_, _) => await LoadAsync();
        FormClosed += (_, _) => { _closing.Cancel(); if (_open == this) _open = null; };
    }

    private static string CombinedScript => MacCleanupForm.ListScript + "\necho @@PROCS; ps -Ao pid=,pcpu=,rss=,etime=,args= -r | head -20 | cut -c1-260\necho @@END";

    private async Task LoadAsync()
    {
        if (_busy) return;
        _busy = true;
        _go.Enabled = _reload.Enabled = false;
        _status.Text = "Analisando o Mac…";
        try
        {
            var (ok, output, error) = await MacMonitor.RunSshAsync(CombinedScript, TimeSpan.FromSeconds(60), _closing.Token);
            if (IsDisposed) return;
            if (!ok) { _status.Text = "Não foi possível ler: " + (error.Length > 0 ? error : "resposta incompleta"); return; }
            var items = new List<MacOptItem>();
            foreach (var c in MacCleanupForm.Parse(output).Where(c => c.Checked && !c.Path.Contains("/Projects/", StringComparison.Ordinal)))
                items.Add(new MacOptItem("trash", c.What, MacCleanupForm.Size(c.Kb), c.Path, true, Path: c.Path));

            var s = MacMonitor.Sections(output);
            // One line per app: four "mdworker_shared" were four lines; system services are left alone and
            // the line starts unticked (renice frees no memory, it only gives way to the app in front).
            var heavy = (s.TryGetValue("PROCS", out var lines) ? lines : []).Select(MacMonitor.ParseProc).OfType<MacMonitor.MacProc>()
                .Where(p => p.Pid > 1 && !KeepMacNames.Any(k => p.Name.Contains(k, StringComparison.OrdinalIgnoreCase)) && !MacSystemProcess(p.Name, p.Args))
                .Where(p => p.Cpu >= 15 || p.RssKb >= 450 * 1024)
                .GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase);
            foreach (var g in heavy)
            {
                var pids = g.Select(p => p.Pid).ToArray();
                var cpu = g.Sum(p => p.Cpu);
                // Revisão the impact says why it is listed (an app in by its memory read "CPU 0%").
                var impact = cpu >= 15 ? $"CPU {cpu:0}%" : MacCleanupForm.Size(g.Sum(p => (double)p.RssKb));
                items.Add(new MacOptItem("renice", $"Reduzir prioridade: {g.Key}" + (pids.Length > 1 ? $" ×{pids.Length}" : ""), impact,
                    (pids.Length == 1 ? $"PID {pids[0]}" : $"PIDs {string.Join(", ", pids.Take(4))}{(pids.Length > 4 ? "…" : "")}") + " · renice +10 (continua aberto; não libera memória)",
                    false, Pids: pids));
            }
            _list.BeginUpdate();
            _list.Items.Clear();
            foreach (var it in items)
                _list.Items.Add(new ListViewItem([it.Title, it.Impact, it.Detail]) { Tag = it, Checked = it.DefaultChecked });
            _list.EndUpdate();
            _status.Text = items.Count == 0 ? "Mac já está leve e limpo." : items.Count == 1 ? "1 otimização encontrada" : $"{items.Count} otimizações encontradas";
        }
        catch (OperationCanceledException) { }
        finally { _busy = false; if (!IsDisposed) { _reload.Enabled = true; _go.Enabled = _list.CheckedItems.Count > 0; } }
    }

    private async Task RunAsync()
    {
        if (_busy) return;
        var picked = _list.CheckedItems.Cast<ListViewItem>().Select(i => (MacOptItem)i.Tag!).ToList();
        if (picked.Count == 0) return;
        var trashPaths = picked.Where(x => x.Kind == "trash" && x.Path is not null).Select(x => x.Path!).ToList();
        // Moving is confirmed, as in "Limpar arquivos": one click used to move everything ticked.
        if (trashPaths.Count > 0 && MessageBox.Show(this,
                $"Mover {PcOptimizeForm.Plural(trashPaths.Count, "item", "itens")} para a Lixeira do Mac?\n\n" +
                string.Join("\n", trashPaths.Take(6).Select(p => "• " + System.IO.Path.GetFileName(p.TrimEnd('/')))) + (trashPaths.Count > 6 ? $"\n• … e mais {trashPaths.Count - 6}" : "") +
                "\n\nNada é apagado de vez: dá para tirar da Lixeira.", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            return;
        _busy = true;
        _running = true;
        _go.Enabled = _reload.Enabled = false;
        _status.Text = "Otimizando o Mac…";
        var summary = new List<string>();
        try
        {
            if (trashPaths.Count > 0)
            {
                var (_, output, error) = await MacMonitor.RunSshAsync(MacCleanupForm.MoveScript(trashPaths, DateTime.Now), TimeSpan.FromSeconds(120), _closing.Token);
                if (IsDisposed) return;
                var moved = output.Replace("\r", "").Split('\n').Count(l => l.StartsWith("OK ", StringComparison.Ordinal));
                summary.Add($"{moved} de {PcOptimizeForm.Plural(trashPaths.Count, "item movido", "itens movidos")} para a Lixeira do Mac" + (moved == 0 && error.Length > 0 ? $" ({error})" : ""));
            }
            var pids = picked.Where(x => x.Kind == "renice" && x.Pids is not null).SelectMany(x => x.Pids!).Where(pid => pid > 1).Distinct().ToList();
            if (pids.Count > 0)
            {
                var cmd = string.Join("; ", pids.Select(pid => $"renice +10 -p {pid} >/dev/null 2>&1 && echo RENICE_OK")) + "\necho @@END";
                var (_, output, _) = await MacMonitor.RunSshAsync(cmd, TimeSpan.FromSeconds(20), _closing.Token);
                if (IsDisposed) return;
                var ok = output.Replace("\r", "").Split('\n').Count(l => l.Trim() == "RENICE_OK");
                summary.Add($"{PcOptimizeForm.Plural(ok, "processo", "processos")} com prioridade reduzida" + (ok < pids.Count ? $" (o Mac recusou {pids.Count - ok})" : ""));
            }
            _refreshMac?.Invoke();
            MessageBox.Show(this, string.Join("\n", summary) + "\n\nPara liberar o espaço dos arquivos movidos, esvazie a Lixeira no Mac quando quiser.", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (OperationCanceledException) { return; }
        finally { _busy = false; _running = false; if (!IsDisposed) _reload.Enabled = true; }
        await LoadAsync();
    }

    /// <summary>While the Mac is being changed the window stays open: closing would cut the ssh in the middle of the move.</summary>
    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (_running && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            _status.Text = "Aguarde terminar: o Mac está sendo otimizado.";
            return;
        }
        base.OnFormClosing(e);
    }

    private async Task OpenMacTrashAsync()
    {
        try
        {
            var (ok, _, error) = await MacMonitor.RunSshAsync("open \"$HOME/.Trash\" 2>/dev/null; echo @@END", TimeSpan.FromSeconds(15), _closing.Token);
            if (!IsDisposed)
                _status.Text = ok ? "Lixeira aberta no Mac (visível na Tela/RustDesk)." : "Não abriu a Lixeira: " + error;
        }
        catch (OperationCanceledException) { }
    }
}
