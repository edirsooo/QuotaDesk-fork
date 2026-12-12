using System.Security;
using System.Text;
using AIUsageMonitor;
using Avalonia.Threading;

namespace QuotaDesk.Desktop;

/// <summary>
/// "Iniciar com o sistema". macOS: a LaunchAgent in ~/Library/LaunchAgents. Linux: an entry in ~/.config/autostart
/// (the desktop's own autostart folder, read by GNOME, KDE, Xfce and the others). On is the file being there; off is
/// the file gone. Nothing else of the system is touched and no command is run.
/// </summary>
internal static class Autostart
{
    public const string MacLabel = "com.quotadesk.desktop";
    /// <summary>Given at login, so the panel does not open by itself over whatever the user is doing.</summary>
    public const string HiddenArgument = "--oculto";

    /// <summary>Tests only: the file in place of the user's, and whether the app is over sample data.</summary>
    internal static string? FileForTests { get; set; }
    internal static string? ProgramForTests { get; set; }
    internal static bool? ReadOnlyForTests { get; set; }

    public static bool Supported => FileForTests is not null || OperatingSystem.IsMacOS() || OperatingSystem.IsLinux();

    /// <summary>Over sample data ("--home") and in the modes without a window the real file is neither read nor changed.</summary>
    private static bool Locked => ReadOnlyForTests ?? HostSystem.ReadOnly;

    /// <summary>Whether the app may offer it now: the menus' entry is off without this.</summary>
    public static bool Available => Supported && !Locked;

    public static string FilePath() => FileForTests ?? FilePath(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), OperatingSystem.IsMacOS(),
        Environment.GetEnvironmentVariable("XDG_CONFIG_HOME"));

    internal static string FilePath(string home, bool mac, string? xdgConfigHome)
    {
        if (mac) return Path.Combine(home, "Library", "LaunchAgents", MacLabel + ".plist");
        var config = !string.IsNullOrWhiteSpace(xdgConfigHome) && Path.IsPathRooted(xdgConfigHome) ? xdgConfigHome : Path.Combine(home, ".config");
        return Path.Combine(config, "autostart", "quotadesk.desktop");
    }

    /// <summary>Looks at the file. Not for the screen's thread: the menus use <see cref="Known"/> and <see cref="Look"/>.</summary>
    public static bool Enabled
    {
        get
        {
            lock (Gate)
            {
                try { return _known = Available && File.Exists(FilePath()); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return _known = false; }
            }
        }
    }

    private static readonly object Gate = new();
    private static volatile bool _known;

    /// <summary>What the last look found, without touching the disk.</summary>
    public static bool Known => Available && _known;

    /// <summary>Looks again off the screen's thread and says, on it, what was found.</summary>
    public static void Look(Action<bool> found)
    {
        if (!Available) { found(false); return; }
        _ = Task.Run(() =>
        {
            _ = Enabled;
            Dispatcher.UIThread.Post(() => found(Known));
        });
    }

    /// <summary>The menus' click: on becomes off and the other way round, by what the file says now.</summary>
    public static bool Toggle(out string? problem)
    {
        lock (Gate) return Set(!Enabled, out problem);
    }

    /// <summary>Turns it on or off. False (with the reason) when the file could not be written or the app is in a temporary place.</summary>
    public static bool Set(bool on, out string? problem)
    {
        problem = null;
        // The last door, whoever asks (a menu, a module, a shortcut): sample data never changes the real login.
        if (Locked) { problem = "No modo de exemplo (--home) o início automático não é alterado."; return false; }
        if (!Supported) { problem = "Neste sistema o início automático não é feito por aqui."; return false; }
        lock (Gate)
        try
        {
            var file = FilePath();
            if (!on)
            {
                if (File.Exists(file)) File.Delete(file);
                _known = false;
                return true;
            }
            if ((ProgramForTests ?? Environment.ProcessPath) is not { Length: > 0 } program) { problem = "Não foi possível saber onde o QuotaDesk está instalado."; return false; }
            // macOS runs an app that was just downloaded from a random read-only place: that path is gone at the next login.
            if (program.Contains("/AppTranslocation/", StringComparison.Ordinal))
            {
                problem = "Mova o QuotaDesk para a pasta Aplicativos e abra-o de lá antes de ligar o início automático.";
                return false;
            }
            // GIO validates the executable before expanding %% in Exec.
            if (OperatingSystem.IsLinux() && program.Contains('%'))
            {
                problem = "O menu do Linux pode recusar atalhos quando o caminho do QuotaDesk contém %. Mova o app para uma pasta sem % no caminho e abra-o de lá antes de ligar o início automático.";
                return false;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, OperatingSystem.IsMacOS() ? MacPlist(program) : LinuxEntry(program, IconBeside(program)), new UTF8Encoding(false));
            _known = true;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            ErrorLog.Write("Início automático", ex);
            problem = ex.Message;
            return false;
        }
    }

    private static string? IconBeside(string program)
    {
        var icon = Path.Combine(Path.GetDirectoryName(program) ?? "", "quotadesk.png");
        return File.Exists(icon) ? icon : null;
    }

    /// <summary>The LaunchAgent: the app's own program (inside QuotaDesk.app), started once at login, in the user's session.</summary>
    internal static string MacPlist(string program) => $"""
        <?xml version="1.0" encoding="UTF-8"?>
        <!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
        <plist version="1.0">
        <dict>
            <key>Label</key>
            <string>{MacLabel}</string>
            <key>ProgramArguments</key>
            <array>
                <string>{SecurityElement.Escape(program)}</string>
                <string>{HiddenArgument}</string>
            </array>
            <key>RunAtLoad</key>
            <true/>
            <key>ProcessType</key>
            <string>Interactive</string>
            <key>LimitLoadToSessionType</key>
            <string>Aqua</string>
        </dict>
        </plist>

        """.Replace("\r\n", "\n");

    /// <summary>The autostart entry of the freedesktop.org specification; the program's path quoted as that text asks.</summary>
    internal static string LinuxEntry(string program, string? icon) => string.Join("\n",
        "[Desktop Entry]",
        "Type=Application",
        "Name=QuotaDesk",
        "Comment=Monitor de cotas de IA",
        $"Exec={Value(QuoteExec(program) + " " + HiddenArgument)}",
        $"Icon={Value(icon ?? "quotadesk")}",
        "Terminal=false",
        "Categories=Utility;",
        "X-GNOME-Autostart-enabled=true",
        "");

    /// <summary>
    /// The second layer (01/12/2026): the rule of every text in a .desktop file, applied over the first. The launcher
    /// undoes this one before it looks at the quotes, so without it "\\" reaches the quotes as "\" and the path is another.
    /// The same two layers are in empacotar/linux/comum.sh (exec_citado, valor_texto).
    /// </summary>
    internal static string Value(string text) => text.Replace("\\", "\\\\").Replace("\n", "\\n").Replace("\t", "\\t").Replace("\r", "\\r");

    /// <summary>The first layer, of Exec alone: an argument with spaces goes in double quotes, with ", `, $ and \ escaped; "%" is doubled.</summary>
    internal static string QuoteExec(string argument)
    {
        var text = new StringBuilder("\"");
        foreach (var c in argument)
        {
            if (c is '"' or '`' or '$' or '\\') text.Append('\\');
            text.Append(c == '%' ? "%%" : c.ToString());
        }
        return text.Append('"').ToString();
    }
}
