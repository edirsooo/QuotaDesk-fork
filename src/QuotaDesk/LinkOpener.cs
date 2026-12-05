using System.Diagnostics;

namespace AIUsageMonitor;

/// <summary>Opens external web links in the user's default browser.</summary>
internal static class LinkOpener
{
    public static void OpenUrl(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return;
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose(); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { }
    }
}
