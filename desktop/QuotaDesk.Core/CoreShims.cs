namespace AIUsageMonitor;

// Desktop-only adapters for shared source files that also reference Windows-only features.

/// <summary>
/// Stand-in for the app's ErrorLog (Program.cs, together with the start of the Windows app): the same file
/// (error.log in the data folder) and the same size cap, without the build tag.
/// </summary>
internal static class ErrorLog
{
    private static readonly object Sync = new();

    public static void Write(string kind, Exception? ex) => Append($"[{DateTime.Now:yyyy-MM-dd HH:mm:ss} · core] {kind}: {ex}{Environment.NewLine}{Environment.NewLine}");

    public static void Note(string kind, string text) => Append($"[{DateTime.Now:yyyy-MM-dd HH:mm:ss} · core] {kind}: {text}{Environment.NewLine}");

    private static void Append(string text)
    {
        if (HostSystem.ReadOnly) return;
        try
        {
            lock (Sync)
            {
                var path = Path.Combine(HostSystem.DataDirectory, "error.log");
                Directory.CreateDirectory(HostSystem.DataDirectory);
                if (File.Exists(path) && new FileInfo(path).Length > 512 * 1024) File.Move(path, path + ".1", overwrite: true);
                File.AppendAllText(path, text);
            }
        }
        catch (Exception) { }
    }
}

/// <summary>
/// Stand-in for the list of credit services (CreativeCreditsAgent.cs: its record carries a System.Drawing colour and
/// the file holds the whole Criativos agent). The core has no credit service yet, so nothing here is ever shown: the
/// plan watcher, the history and the costs only need the names to compile.
/// </summary>
internal static class CreditChoice
{
    public static string Selected { get; set; } = "magnific";
    public static string Name(string id) => id;
    public static bool IsShown(string id) => true;
}

/// <summary>The Windows side dock is absent here. Preserve its settings if a user migrates a profile.</summary>
internal sealed class DockPreferences
{
    [System.Text.Json.Serialization.JsonExtensionData]
    public Dictionary<string, System.Text.Json.JsonElement>? Options { get; set; }
}

// The shared sources know about a second computer connected from Windows using SSH.
// Desktop reads the local computer directly. There is no remote mirror or SSH worker.
internal static class MacConfig
{
    internal const string Name = "Mac";
}

internal static class MacApprovals
{
    internal static IReadOnlyList<T3Waits.Wait> Waits => [];
}

internal static class MacQuota
{
    internal static void Start() { }
    internal static string? ClaudeMirror => null;
    internal static (System.Text.Json.JsonElement? Summary, System.Text.Json.JsonElement? Activity, DateTimeOffset At)? Antigravity => null;
}
