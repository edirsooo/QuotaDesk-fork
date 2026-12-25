using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AIUsageMonitor;

/// <summary>
/// The sidebar's look in the T3 page of the Central: the emojis before Trabalhando, Adiadas and Concluídas
/// and the blinking dot of a conversation at work. The sheet is the person's own file when there is one (the same the T3
/// desktop app is dressed with), else the one that comes with QuotaDesk. T3's files are not touched, so an update of T3
/// does not undo it; a selector that T3 renames just stops matching. Styles only, through a constructed sheet: no
/// script, no request, nothing loaded from outside.
/// </summary>
internal static class CentralT3Look
{
    internal static string WorkspaceScript(Uri origin)
    {
        using var stream = typeof(CentralT3Look).Assembly.GetManifestResourceStream("t3.workspace.js")!;
        using var reader = new StreamReader(stream);
        return "if (top===self && location.origin===" + JsonSerializer.Serialize(origin.GetLeftPart(UriPartial.Authority))
            + ") {" + reader.ReadToEnd() + "}";
    }

    internal const int MaxLength = 100_000;
    internal const int PatchVersion = 4;
    internal static readonly string UserFile = Path.Combine(CentralT3Discovery.Home, "personalizacao", "barra-lateral.css");
    internal static string PersonalizationDir => Path.GetDirectoryName(UserFile)!;
    internal static string ApplyScript => Path.Combine(PersonalizationDir, "apply-theme.bat");
    internal static string StateFile => Path.Combine(PersonalizationDir, "estado-instalado.json");

    /// <summary>True when T3's app.asar or server.asar changed (e.g., after an update) or the v4 patch was not recorded yet.</summary>
    internal static bool NeedsReapply(string? installFolder = null, string? personalizationDir = null)
    {
        var appDir = installFolder ?? CentralT3Discovery.InstallFolder;
        var dir = personalizationDir ?? PersonalizationDir;
        var py = Path.Combine(dir, "apply_theme.py");
        var bat = Path.Combine(dir, "apply-theme.bat");
        var appAsar = Path.Combine(appDir, "resources", "app.asar");
        var serverAsar = Path.Combine(appDir, "resources", "server.asar");
        if (!File.Exists(py) || !File.Exists(bat) || !File.Exists(appAsar) || !File.Exists(serverAsar)) return false;
        try
        {
            var appInfo = new FileInfo(appAsar);
            var srvInfo = new FileInfo(serverAsar);
            var statePath = Path.Combine(dir, "estado-instalado.json");
            var raw = File.Exists(statePath) ? File.ReadAllText(statePath) : null;
            return !MatchesState(raw, appInfo.Length, MtimeMs(appInfo), srvInfo.Length, MtimeMs(srvInfo));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return true; }
    }

    private static long MtimeMs(FileInfo info) => new DateTimeOffset(info.LastWriteTimeUtc).ToUnixTimeMilliseconds();

    internal static bool MatchesState(string? stateJson, long appSize, long appMtimeMs, long serverSize, long serverMtimeMs)
    {
        if (string.IsNullOrWhiteSpace(stateJson)) return false;
        try
        {
            using var doc = JsonDocument.Parse(stateJson);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return false;
            if (!root.TryGetProperty("version", out var ver) || !ver.TryGetInt32(out var v) || v < PatchVersion) return false;
            return SameFile(root, "appAsar", appSize, appMtimeMs) && SameFile(root, "serverAsar", serverSize, serverMtimeMs);
        }
        catch (JsonException) { return false; }
    }

    private static bool SameFile(JsonElement root, string prop, long size, long mtimeMs)
    {
        if (!root.TryGetProperty(prop, out var entry) || entry.ValueKind != JsonValueKind.Object) return false;
        if (!entry.TryGetProperty("size", out var sEl) || !sEl.TryGetInt64(out var s) || s != size) return false;
        if (!entry.TryGetProperty("mtimeMs", out var tEl) || !tEl.TryGetInt64(out var t)) return false;
        return Math.Abs(t - mtimeMs) <= 2000;
    }

    /// <summary>The same limits T3 puts on a theme's styles: nothing that loads a file.</summary>
    internal static bool Accepts(string css) =>
        css.Length <= MaxLength && !css.Contains('\\') && !Regex.IsMatch(Regex.Replace(css, @"/\*.*?\*/", "", RegexOptions.Singleline), @"@import|@namespace|@font-face|url\s*\(|image-set\s*\(|image\s*\(|src\s*\(", RegexOptions.IgnoreCase);

    /// <summary>The person's sheet, or the built-in one when there is none or it has something refused. Null: being written right now.</summary>
    internal static string? Load(string file)
    {
        try
        {
            if (new FileInfo(file) is { Exists: true, Length: <= MaxLength * 4 })
            {
                var css = File.ReadAllText(file);
                if (Accepts(css)) return css;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
        return BuiltIn;
    }

    internal static string BuiltIn => _builtIn ??= ReadBuiltIn();
    private static string? _builtIn;

    private static string ReadBuiltIn()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("t3.barra-lateral.css");
        if (stream is null) return "";
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    /// <summary>When the person's file last changed; default with no file.</summary>
    internal static DateTime Stamp(string file)
    {
        try { return File.Exists(file) ? File.GetLastWriteTimeUtc(file) : default; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return default; }
    }

    /// <summary>
    /// 21/12/2026: the blinking dot and the update button change in three steps each way. With the smooth curve of the
    /// sheet the page drew a new frame at every refresh of the screen (145 a second on this PC) for as long as one
    /// conversation was at work. Measured alone, of one core: the dot 32%, with the button 72%; in steps, 6% and 11%.
    /// It comes after the sheet, so it also holds for the person's own file, which stays as it is.
    /// </summary>
    internal const string Economy = """

        [data-sidebar-row] span.inline-flex.font-medium.text-info-foreground::before,
        [class*="sidebar-update"] button,
        button[aria-label^="Update"],
        button[aria-label^="Restart to update"],
        button[aria-label^="Install update"] { animation-timing-function: steps(3, end) !important; }
        """;

    /// <summary>Puts the sheet in the page's main document, or replaces the one already there.</summary>
    internal static string Script(Uri origin, string css) =>
        "(()=>{try{if(window.top!==window||location.origin!==" + JsonSerializer.Serialize(origin.GetLeftPart(UriPartial.Authority)) + ")return;" +
        "const k=Symbol.for('quotadesk.barra');let s=document[k];if(!s){s=new CSSStyleSheet();Object.defineProperty(document,k,{value:s});}" +
        "s.replaceSync(" + JsonSerializer.Serialize(css + Economy) + ");if(!document.adoptedStyleSheets.includes(s))document.adoptedStyleSheets=[...document.adoptedStyleSheets,s];}catch{}})()";
}
