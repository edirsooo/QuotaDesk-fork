using System.Globalization;
using System.Runtime.InteropServices;
using AIUsageMonitor;
using Avalonia;
using Avalonia.Controls;

namespace QuotaDesk.Desktop;

/// <summary>
/// QuotaDesk for macOS and Linux, stage 1 (01/12/2026): the modern panel of the Windows app, drawn by the app itself
/// on Avalonia, over the same core (QuotaDesk.Core) that reads Codex, Claude Code and Antigravity.
/// </summary>
internal static class Program
{
    private const string Usage = """
        QuotaDesk (macOS e Linux, edição de teste)

          QuotaDesk                       abre o app (ícone na bandeja / barra de menus e o painel)
          QuotaDesk --central             abre a Central junto com o painel na inicialização
          QuotaDesk --oculto              abre sem mostrar o painel (é o que o início automático usa)
          QuotaDesk --janela              abre como janela comum, sem procurar bandeja
          QuotaDesk --bandeja             usa a bandeja sem conferir se o ambiente tem uma
          QuotaDesk --flutuante           painel sem barra de título no alto da tela, como no macOS (para experimentar)
          QuotaDesk --home <pasta>        abre mostrando os dados de exemplo dessa pasta (nada do usuário é lido)

        Sem janela:
          QuotaDesk --preview <arquivo.png> [--home <pasta>] [--scale 1|1.5|2] [--agora <data ISO>] [--com-modulos]
          QuotaDesk --preview-modulo <id> <arquivo.png> [--home <pasta>] [--scale 1|1.5|2] [--variante <nome>] [--altura-util <px>] [--agora <data ISO>]
          QuotaDesk --modulos
          QuotaDesk --selftest <relatório.txt> [--home <pasta de exemplo>]
          QuotaDesk --icns <origem.png> <saída.icns>
          QuotaDesk --ajuda
        """;

    [STAThread]
    public static int Main(string[] args)
    {
        try { return Run(args); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ErrorLog.Write("Início", ex);
            Console.Error.WriteLine("QuotaDesk: " + ex.Message);
            if (OperatingSystem.IsLinux() && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY")))
                Console.Error.WriteLine("Não há tela (DISPLAY vazio). Os modos --preview e --selftest funcionam sem tela.");
            return 1;
        }
    }

    private static int Run(string[] args)
    {
        string? Value(string name)
        {
            var i = Array.IndexOf(args, name);
            return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        }
        bool Has(string name) => Array.IndexOf(args, name) >= 0;

        if (Has("--ajuda") || Has("--help") || Has("-h")) { Console.WriteLine(Usage); return 0; }

        var home = Value("--home");
        if (home is not null && !Directory.Exists(home)) { Console.Error.WriteLine($"A pasta de --home não existe: {home}"); return 2; }
        DateTimeOffset? clock = null;
        if (Value("--agora") is { } text)
        {
            if (!DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var at)) { Console.Error.WriteLine($"--agora não é uma data: {text}"); return 2; }
            clock = at;
        }

        if (Has("--modulos")) return ModulePreviewMode.List();
        if (Has("--selftest"))
        {
            if (Value("--selftest") is not { } report) { Console.Error.WriteLine(Usage); return 2; }
            return SelfTest.Run(report, home);
        }
        if (Has("--icns"))
        {
            var i = Array.IndexOf(args, "--icns");
            if (i + 2 >= args.Length) { Console.Error.WriteLine(Usage); return 2; }
            return Icns.Run(args[i + 1], args[i + 2]);
        }
        if (Has("--preview-modulo"))
        {
            var i = Array.IndexOf(args, "--preview-modulo");
            if (i + 2 >= args.Length) { Console.Error.WriteLine(Usage); return 2; }
            var scale = 1.0;
            if (Value("--scale") is { } s && (!double.TryParse(s.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out scale) || scale is < 0.5 or > 4))
            { Console.Error.WriteLine($"--scale deve ficar entre 0.5 e 4: {s}"); return 2; }
            if (Value("--altura-util") is { } tall)
            {
                if (!double.TryParse(tall, NumberStyles.Float, CultureInfo.InvariantCulture, out var usable) || usable is < 300 or > 8000)
                { Console.Error.WriteLine($"--altura-util deve ficar entre 300 e 8000: {tall}"); return 2; }
                KitWindow.UsableHeightOverride = usable;
            }
            return ModulePreviewMode.Run(args[i + 1], args[i + 2], home, scale, clock, Value("--variante"));
        }
        if (Has("--preview"))
        {
            if (Value("--preview") is not { } png) { Console.Error.WriteLine(Usage); return 2; }
            var scale = 1.0;
            if (Value("--scale") is { } s && (!double.TryParse(s.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out scale) || scale is < 0.5 or > 4))
            { Console.Error.WriteLine($"--scale deve ficar entre 0.5 e 4: {s}"); return 2; }
            return Preview.Run(png, home, scale, clock, Has("--com-modulos"));
        }

        // ---- the app itself
        // A macOS menu-bar application has no terminal session to hang up.
        // Keep normal Quit, SIGTERM and logout handling intact.
        using var hangup = OperatingSystem.IsMacOS()
            ? PosixSignalRegistration.Create(PosixSignal.SIGHUP, signal => signal.Cancel = true)
            : null;
        SingleInstance? instance = null;
        if (home is null)
        {
            instance = SingleInstance.TryAcquire(HostSystem.DataDirectory, App.RequestShow, out var answered);
            if (instance is null)
            {
                // 01/12/2026: "foi chamado" is said only when the running one took the request.
                if (answered)
                {
                    Console.WriteLine("O QuotaDesk já está aberto: o painel dele foi chamado.");
                    return 0;
                }
                Console.Error.WriteLine("O QuotaDesk já está aberto, mas não respondeu ao pedido de mostrar o painel. " +
                                        "Procure o ícone dele na bandeja (ou na barra de menus); se não houver, encerre o QuotaDesk e abra de novo.");
                return 3;
            }
        }

        using (instance)
        {
            App.Start = new StartOptions
            {
                Hidden = Has("--oculto"), Central = Has("--central"), Tray = Has("--janela") ? false : Has("--bandeja") || Has("--flutuante") ? true : null,
                Popup = Has("--flutuante"), SampleHome = home, SampleClock = clock
            };
            if (OperatingSystem.IsMacOS()) MacDisplay.Prepare(App.Start.Hidden);
            return AppBuilder.Configure<App>()
                .UsePlatformDetect()
                .WithInterFont()
                // macOS: a menu-bar app, with no icon in the Dock (the bundle's Info.plist says the same: LSUIElement).
                .With(new MacOSPlatformOptions { ShowInDock = false })
                .StartWithClassicDesktopLifetime(args, ShutdownMode.OnExplicitShutdown);
        }
    }
}
