using AIUsageMonitor;
using System.Diagnostics;
using System.Text.Json;
using Avalonia.Threading;
using QuotaDesk.Desktop.Modulos.Computador;

namespace QuotaDesk.Desktop;

// The panel owns all collectors. The isolated browser receives only display values on an anonymous pipe.
internal sealed class CentralHost
{
    private Process? _child;
    public bool Active => _child is { HasExited: false };
    private static object Line(string label, double value) =>
        new { label, value = $"{value:0}%", percent = Math.Clamp(value, 0, 100) };
    internal static string Cards(PanelModel model)
    {
        List<object> cards = [];
        foreach (var card in model.Cards)
        {
            if (card.Agent is { } a)
            {
                var status = a.State.ToString() switch
                {
                    "Working" => "Em atividade", "Idle" => "Ocioso", "Waiting" => "Aguardando", _ => "Sem leitura"
                };
                cards.Add(new { id = a.Id, name = a.Name, status,
                    lines = a.Quota.Windows.Where(w => double.IsFinite(w.UsedPercent))
                        .Select(w => Line(string.IsNullOrWhiteSpace(w.Group) ? w.Label : $"{w.Group} · {w.Label}", w.UsedPercent)) });
            }
            else if (card.Extra is ComputadorCard computer)
            {
                var pc = computer.Snapshot;
                List<object> lines = [];
                if (pc is not null)
                {
                    if (double.IsFinite(pc.CpuPercent)) lines.Add(Line("CPU", pc.CpuPercent));
                    if (pc.GpuPercent is double gpu && double.IsFinite(gpu)) lines.Add(Line("GPU", gpu));
                    if (pc.RamTotalGb > 0 && double.IsFinite(pc.RamPercent)) lines.Add(Line("RAM", pc.RamPercent));
                }
                cards.Add(new { id = "pc", name = computer.Name, status = ComputadorCard.StatusText(pc), lines });
            }
        }
        return JsonSerializer.Serialize(cards);
    }

    private static void Failed()
    {
        var text = OperatingSystem.IsLinux() ? "Confira as dependências gráficas e o suporte a sandbox do sistema." :
            "Confira se o aplicativo foi extraído por completo.";
        new Avalonia.Controls.Window
        {
            Title = "QuotaDesk", Width = 420, Height = 164,
            Content = new Avalonia.Controls.TextBlock { Margin = new Avalonia.Thickness(22),
                TextWrapping = Avalonia.Media.TextWrapping.Wrap, Text = "Não foi possível iniciar a Central. " + text }
        }.Show();
    }

    public void Open(Action<string> command, Action visibility)
    {
        if (Active) { Send("show"); return; }
        var root = Path.GetDirectoryName(Environment.ProcessPath!)!;
        var mac = OperatingSystem.IsMacOS();
        var folder = Path.Combine(root, mac ? "../Resources/central" : "central");
        var exe = Path.Combine(root, mac ? "../Helpers/Electron.app/Contents/MacOS/Electron" : "runtime/electron");
        var info = new ProcessStartInfo(Path.GetFullPath(exe))
        {
            UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true,
            WorkingDirectory = Path.GetFullPath(folder)
        };
        info.ArgumentList.Add(info.WorkingDirectory);
        foreach (var key in new[] { "NODE_OPTIONS", "NODE_PATH", "ELECTRON_RUN_AS_NODE", "ELECTRON_NO_SANDBOX" })
            info.Environment.Remove(key);
        try
        {
            var child = new Process { StartInfo = info, EnableRaisingEvents = true };
            child.OutputDataReceived += (_, e) =>
            {
                if (e.Data is "qd:refresh" or "qd:panel")
                    Dispatcher.UIThread.Post(() => { if (child == _child) command(e.Data == "qd:panel" ? "open" : "refresh"); });
            };
            child.Exited += (_, _) => Dispatcher.UIThread.Post(() =>
            {
                if (child == _child) { _child = null; visibility(); if (child.ExitCode != 0) Failed(); }
                child.Dispose();
            });
            child.Start();
            _child = child;
            child.BeginOutputReadLine();
            visibility();
        }
        catch (Exception ex) { ErrorLog.Write("Abrir Central", ex); Failed(); }
    }
    private readonly SemaphoreSlim _gate = new(1);
    public async void Send(string line)
    {
        var p = _child;
        if (p is null) return;
        await _gate.WaitAsync();
        try { await p.StandardInput.WriteLineAsync(line); }
        catch (Exception ex) when (ex is IOException or InvalidOperationException) { }
        finally { _gate.Release(); }
    }
    public void Stop()
    {
        var p = _child;
        _child = null;
        try { p?.StandardInput.Close(); } catch (Exception ex) when (ex is IOException or InvalidOperationException) { }
    }
}
