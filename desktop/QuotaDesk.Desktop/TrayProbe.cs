using AIUsageMonitor;
using Tmds.DBus.Protocol;

namespace QuotaDesk.Desktop;

/// <summary>
/// Whether this desktop shows tray icons. macOS always has its menu bar. On Linux the icon is a "status notifier
/// item", and somebody has to be listening for those on the session bus: KDE, Xfce, Cinnamon, MATE and Budgie do, plain
/// GNOME does not (only with the AppIndicator extension). Without a listener the icon would go nowhere and the app
/// would be running with nothing to click, so the answer decides how it opens: with a tray, or as an ordinary window.
/// </summary>
internal static class TrayProbe
{
    private const string Watcher = "org.kde.StatusNotifierWatcher";

    /// <param name="quiet">The looks repeated after a start at login: a missing session bus is not written to the log again.</param>
    public static bool Available(bool quiet = false)
    {
        if (OperatingSystem.IsMacOS() || OperatingSystem.IsWindows()) return true;
        if (!OperatingSystem.IsLinux()) return false;
        try
        {
            // Off the caller's thread and with a limit: a session bus that does not answer must not hold the start.
            var asked = Task.Run(AskAsync);
            return asked.Wait(TimeSpan.FromSeconds(2)) && asked.Result;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // No session bus (a bare X server, a container): no tray either.
            if (!quiet) ErrorLog.Note("Bandeja", "sem barramento de sessão (" + (ex.InnerException ?? ex).Message + ")");
            return false;
        }
    }

    private static async Task<bool> AskAsync()
    {
        if (DBusAddress.Session is not { Length: > 0 } address) return false;
        using var connection = new DBusConnection(address);
        await connection.ConnectAsync();
        var names = await connection.ListServicesAsync();
        return names.Contains(Watcher, StringComparer.Ordinal);
    }
}
