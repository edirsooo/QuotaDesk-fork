using System.Diagnostics;
using System.Globalization;
#if QUOTADESK_CORE
using System.Runtime.InteropServices;
#endif

namespace AIUsageMonitor;

/// <summary>
/// Groups OS-specific quota operations so the same sources
/// compile for Windows, macOS and Linux. On Windows each answer is
/// the one the code gave before. The macOS and Linux answers follow each tool's documentation and were not checked
/// on a real machine yet.
/// </summary>
internal static class HostSystem
{
    private const string AppFolder = "AIUsageMonitor";

    /// <summary>Another folder in place of the user's own (the Probe's --home, tests); null = the real one.</summary>
    internal static string? HomeOverride { get; set; }

    /// <summary>Nothing is saved: the Probe only looks.</summary>
    internal static bool ReadOnly { get; set; }
    /// <summary>A self-test or a preview is running: the readings kept for the real panel are not written.</summary>
    internal static bool SelfTest { get; set; }

    /// <summary>No other program is started or asked: only files are read (the Probe on sample data).</summary>
    internal static bool FilesOnly { get; set; }

    public static string Home => HomeOverride ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    /// <summary>Per-user data of programs: %LOCALAPPDATA%, ~/Library/Application Support, $XDG_DATA_HOME or ~/.local/share.</summary>
    public static string LocalData
    {
        get
        {
            if (HomeOverride is { } home)
                return OperatingSystem.IsWindows() ? Path.Combine(home, "AppData", "Local")
                    : OperatingSystem.IsMacOS() ? Path.Combine(home, "Library", "Application Support")
                    : Path.Combine(home, ".local", "share");
            if (OperatingSystem.IsWindows()) return Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (OperatingSystem.IsMacOS()) return Path.Combine(Home, "Library", "Application Support");
            // Not Environment.GetFolderPath here: outside Windows it answers "" while the folder does not exist yet.
            return Rooted("XDG_DATA_HOME") ?? Path.Combine(Home, ".local", "share");
        }
    }

    /// <summary>Settings of programs: %APPDATA%, ~/Library/Application Support, $XDG_CONFIG_HOME or ~/.config.</summary>
    public static string RoamingData
    {
        get
        {
            if (HomeOverride is { } home)
                return OperatingSystem.IsWindows() ? Path.Combine(home, "AppData", "Roaming")
                    : OperatingSystem.IsMacOS() ? Path.Combine(home, "Library", "Application Support")
                    : Path.Combine(home, ".config");
            if (OperatingSystem.IsWindows()) return Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            if (OperatingSystem.IsMacOS()) return Path.Combine(Home, "Library", "Application Support");
            return Rooted("XDG_CONFIG_HOME") ?? Path.Combine(Home, ".config");
        }
    }

    /// <summary>QuotaDesk's own data. The name of the folder is the same on every system.</summary>
    public static string DataDirectory => Path.Combine(LocalData, AppFolder);

    /// <summary>~/.codex, ~/.claude and ~/.t3. Outside Windows the variable each tool documents moves it; on Windows as always.</summary>
    public static string CodexHome => ToolHome("CODEX_HOME", ".codex");
    public static string ClaudeHome => ToolHome("CLAUDE_CONFIG_DIR", ".claude");
    public static string T3Home => ToolHome("T3CODE_HOME", ".t3");

    private static string ToolHome(string variable, string folder) =>
        !OperatingSystem.IsWindows() && HomeOverride is null && Rooted(variable) is { } moved ? moved : Path.Combine(Home, folder);

    private static string? Rooted(string variable) =>
        Environment.GetEnvironmentVariable(variable) is { } value && !string.IsNullOrWhiteSpace(value) && Path.IsPathRooted(value) ? value : null;

    /// <summary>
    /// The PATH, then (outside Windows) the folders the usual installers use: an app opened from the Dock or the menu on
    /// macOS does not get the terminal's PATH, so Homebrew, npm and the Node version managers are looked at by name.
    /// </summary>
    internal static IReadOnlyList<string> SearchFolders()
    {
        var list = new List<string>();
        void Add(string? dir) { if (!string.IsNullOrWhiteSpace(dir) && !list.Contains(dir)) list.Add(dir); }
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)) Add(dir.Trim('"'));
        if (OperatingSystem.IsWindows()) return list;
        var home = Home;
        foreach (var dir in new[] { ".local/bin", "bin", ".npm-global/bin", ".volta/bin", ".bun/bin", ".cargo/bin", ".yarn/bin", ".local/share/pnpm", "Library/pnpm" })
            Add(Path.Combine(home, dir));
        // Node from a version manager: each installed version has its own folder of commands, the newest first.
        foreach (var (root, inside) in new[] { (".nvm/versions/node", "bin"), (".local/share/fnm/node-versions", "installation/bin"),
                     ("Library/Application Support/fnm/node-versions", "installation/bin"), (".asdf/installs/nodejs", "bin") })
        {
            try
            {
                var versions = new DirectoryInfo(Path.Combine(home, root));
                if (!versions.Exists) continue;
                foreach (var version in versions.EnumerateDirectories().OrderByDescending(d => d.LastWriteTimeUtc).Take(6)) Add(Path.Combine(version.FullName, inside));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        foreach (var dir in new[] { "/opt/homebrew/bin", "/usr/local/bin", "/home/linuxbrew/.linuxbrew/bin", "/opt/local/bin", "/snap/bin", "/usr/bin", "/bin" }) Add(dir);
        return list;
    }

    /// <summary>The same folders as one PATH value, for a child process that has to find its own interpreter (node).</summary>
    internal static string SearchPath => string.Join(Path.PathSeparator, SearchFolders());

    /// <summary>A command-line tool by its name alone: "name.exe" on Windows, a file that may be run elsewhere. No shell is involved.</summary>
    internal static string? FindProgram(string name)
    {
        var file = OperatingSystem.IsWindows() ? name + ".exe" : name;
        foreach (var dir in SearchFolders())
        {
            try
            {
                var candidate = Path.Combine(dir, file);
                if (File.Exists(candidate) && MayRun(candidate)) return candidate;
            }
            catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException) { }
        }
        return null;
    }

    private static bool MayRun(string path)
    {
        if (OperatingSystem.IsWindows()) return true;
        return (File.GetUnixFileMode(path) & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) != 0;
    }

    /// <summary>
    /// Running processes of a program. Outside Windows the name is a beginning: there the binaries carry the system in
    /// their name ("language_server_macos_arm"), and Linux cuts names at 15 letters.
    /// </summary>
    internal static Process[] ProcessesNamed(string name)
    {
        if (OperatingSystem.IsWindows()) return Process.GetProcessesByName(name);
        var found = new List<Process>();
        foreach (var process in Process.GetProcesses())
        {
            var keep = false;
            try { keep = SameProgram(process.ProcessName, name); }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { }
            if (keep) found.Add(process); else process.Dispose();
        }
        return [.. found];
    }

    internal static bool SameProgram(string processName, string expected) => OperatingSystem.IsWindows()
        ? string.Equals(processName, expected, StringComparison.OrdinalIgnoreCase)
        : processName.StartsWith(expected, StringComparison.OrdinalIgnoreCase);

    /// <summary>The command line of another process, or null when the system does not let it be read.</summary>
    internal static string? CommandLine(int pid)
    {
#if !QUOTADESK_CORE
        return PcMonitor.CommandLine(pid);
#else
        try
        {
            if (OperatingSystem.IsLinux())
            {
                var raw = File.ReadAllText($"/proc/{pid.ToString(CultureInfo.InvariantCulture)}/cmdline");
                return raw.Length == 0 ? null : raw.TrimEnd('\0').Replace('\0', ' ');
            }
            if (OperatingSystem.IsMacOS()) return Output("/bin/ps", "-ww", "-o", "command=", "-p", pid.ToString(CultureInfo.InvariantCulture));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException) { }
        // Windows inside the Core: the caller then asks WMI, as it already did when access was denied.
        return null;
#endif
    }

#if QUOTADESK_CORE
    private static string? Output(string program, params string[] arguments)
    {
        var start = new ProcessStartInfo(program) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start);
        if (process is null) return null;
        process.ErrorDataReceived += (_, _) => { };
        process.BeginErrorReadLine();
        var reading = process.StandardOutput.ReadToEndAsync();
        if (!process.WaitForExit(3000)) { try { process.Kill(); } catch (InvalidOperationException) { } return null; }
        var text = reading.Wait(1000) ? reading.Result.Trim() : "";
        return text.Length == 0 ? null : text;
    }

    /// <summary>The name the SQLite calls are declared with in the Core; which library answers is decided per system.</summary>
    internal const string Sqlite = "quotadesk-sqlite";
    private static int _sqliteChosen;

    /// <summary>winsqlite3 only exists on Windows; elsewhere the system's own SQLite answers the same calls.</summary>
    internal static void UseSystemSqlite()
    {
        if (Interlocked.Exchange(ref _sqliteChosen, 1) == 1) return;
        try
        {
            NativeLibrary.SetDllImportResolver(typeof(HostSystem).Assembly, (name, assembly, _) =>
            {
                if (name != Sqlite) return IntPtr.Zero;
                string[] names = OperatingSystem.IsWindows() ? ["winsqlite3.dll"]
                    : OperatingSystem.IsMacOS() ? ["libsqlite3.dylib", "/usr/lib/libsqlite3.dylib"]
                    : ["libsqlite3.so.0", "libsqlite3.so"];
                foreach (var candidate in names)
                    if (NativeLibrary.TryLoad(candidate, assembly, OperatingSystem.IsWindows() ? DllImportSearchPath.System32 : null, out var handle)) return handle;
                return IntPtr.Zero;
            });
        }
        catch (InvalidOperationException) { }   // somebody else already decides for this assembly
    }
#endif
}
