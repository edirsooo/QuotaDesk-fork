namespace AIUsageMonitor;

internal enum LaunchTarget { Tray, Main, Central }

internal static class WindowsLaunch
{
    // Explorer and pinned shortcuts can launch without arguments. Detach adds --detached.
    internal static LaunchTarget Target(string[] args)
    {
        if (args.Contains("--central")) return LaunchTarget.Central;
        if (args.Contains("--open")) return LaunchTarget.Main;
        return args.Contains("--tray") || args.Contains("--restarted")
            ? LaunchTarget.Tray : LaunchTarget.Main;
    }

    internal static string LoginCommand(string exe) => $"\"{exe}\" --tray";

    // Only the exact command written by previous versions belongs to this installation.
    internal static bool IsLegacyLogin(string? command, string exe) =>
        string.Equals(command, $"\"{exe}\"", StringComparison.OrdinalIgnoreCase);
}
