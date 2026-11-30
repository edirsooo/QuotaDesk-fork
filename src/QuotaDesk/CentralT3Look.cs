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
    internal const int MaxLength = 100_000;
    internal static readonly string UserFile = Path.Combine(CentralT3Discovery.Home, "personalizacao", "barra-lateral.css");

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

    /// <summary>Puts the sheet in the page's main document, or replaces the one already there.</summary>
    internal static string Script(Uri origin, string css) =>
        "(()=>{try{if(window.top!==window||location.origin!==" + JsonSerializer.Serialize(origin.GetLeftPart(UriPartial.Authority)) + ")return;" +
        "const k=Symbol.for('quotadesk.barra');let s=document[k];if(!s){s=new CSSStyleSheet();Object.defineProperty(document,k,{value:s});}" +
        "s.replaceSync(" + JsonSerializer.Serialize(css) + ");if(!document.adoptedStyleSheets.includes(s))document.adoptedStyleSheets=[...document.adoptedStyleSheets,s];}catch{}})()";
}
