using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;

namespace AIUsageMonitor;

internal static class PcActions
{
    private static readonly string[] Standard = ["Limpar", "Sistema", "Processos", "Otimizar"];
    internal static readonly string[] Choices = [.. Standard, RemotePc.Label, "Desktop", "Telas"];

    // Null follows the installation. An empty selection deliberately keeps just the readings on screen.
    public static string[] Visible(IEnumerable<string>? saved, bool remote)
    {
        IEnumerable<string> defaults = remote ? [.. Standard, RemotePc.Label] : Standard;
        return (saved ?? defaults).Where(id => Choices.Contains(id) && (id != RemotePc.Label || remote)).Distinct().ToArray();
    }

    public static void ShowDisplays() =>
        Process.Start(new ProcessStartInfo("ms-settings:display") { UseShellExecute = true })?.Dispose();

    public static void ShowDesktop(IWin32Window owner)
    {
        try
        {
            if (Type.GetTypeFromProgID("Shell.Application") is { } type && Activator.CreateInstance(type) is { } shell)
            {
                shell.GetType().InvokeMember("ToggleDesktop", BindingFlags.InvokeMethod, null, shell, null);
                return;
            }
        }
        catch (Exception ex) when (ex is COMException or TargetInvocationException or MemberAccessException or UnauthorizedAccessException) { }
        MessageBox.Show(owner, "O Windows não conseguiu mostrar a área de trabalho. Tente Win + D.",
            "QuotaDesk", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }
}
