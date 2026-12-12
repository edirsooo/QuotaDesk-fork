namespace AIUsageMonitor;

/// <summary>The letters here are mounted Windows volumes. A drive letter does not tell us whether it is an SSD or an HD.</summary>
internal static class PcHardware
{
    public static string? SystemDrive => Letter(Path.GetPathRoot(Environment.SystemDirectory));

    private static string? Letter(string? value)
    {
        var text = value?.Trim().TrimEnd('\\', ':');
        return text is { Length: 1 } && char.IsAsciiLetter(text[0]) ? text.ToUpperInvariant() : null;
    }

    public static string[] Letters(IEnumerable<string>? entries) =>
        (entries ?? []).Select(Letter).OfType<string>().Distinct().ToArray();

    public static string[] Preferred(string? saved) => Letters(saved?.Split(','));

    // Legacy PcDisks was a preferred order. In particular, the old default "C" did not mean "hide every other disk".
    public static string[] Order(IEnumerable<string> ready, string? saved, string? system)
    {
        var local = Letters(ready);
        var primary = Letter(system);
        var preferred = Preferred(saved).Where(local.Contains);
        return preferred.Concat(local.OrderByDescending(l => l == primary).ThenBy(l => l)).Distinct().ToArray();
    }

    public static string[] Visible(string[] ordered, IEnumerable<string>? hidden)
    {
        var shown = ordered.Except(Letters(hidden)).ToArray();
        // A removable SSD may have been the only selected volume. Keep a reading until it reconnects.
        return shown.Length == 0 ? ordered : shown;
    }

    public static List<(string Letter, double Total, double Free)> LocalVolumes()
    {
        var result = new List<(string, double, double)>();
        DriveInfo[] drives;
        try { drives = DriveInfo.GetDrives(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return result; }
        foreach (var drive in drives)
        {
            try
            {
                if (drive.DriveType != DriveType.Fixed || !drive.IsReady || Letter(drive.Name) is not { } name) continue;
                var total = drive.TotalSize;
                if (total > 0) result.Add((name, total / 1073741824d, drive.AvailableFreeSpace / 1073741824d));
            }
            // An offline, locked or unplugged volume cannot hide the healthy drives after it.
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
        }
        return result;
    }
}
