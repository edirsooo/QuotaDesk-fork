using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Text;

namespace AIUsageMonitor;

/// <summary>
/// Clears regenerable caches and render leftovers on the Mac. It lists first, the user picks and confirms, and the items
/// go to the Mac's own Trash (nothing is erased: the space comes back when the Trash is emptied). The exchange folder and
/// anything outside the user's home and temporary folder are never touched.
/// same look and use as the PC's cleanup (<see cref="CleanupForm"/>): the app's dark window, the review list
/// drawn by hand with groups, a tick per line and per group, "Selecionar tudo" / "Limpar seleção", the total on the main
/// button, and a button to empty the Mac's Trash (measured first, "Não" as the default answer, only ~/.Trash).
/// </summary>
internal sealed class MacCleanupForm : DarkForm
{
    private static MacCleanupForm? _open;

    public static void Open()
    {
        if (_open is { IsDisposed: false }) { if (_open.WindowState == FormWindowState.Minimized) _open.WindowState = FormWindowState.Normal; _open.Activate(); return; }
        _open = new MacCleanupForm();
        _open.Show();
    }

    /// <summary>For --mac-action: the window on its own.</summary>
    public static MacCleanupForm Create() => _open = new MacCleanupForm();

    // ------------------------------------------------------------------ the Mac side (pure, checked by MacChecks)

    internal static string ListScript => ProtectExchange(ListScriptBase);

    internal const string ListScriptBase = """
        T="$(getconf DARWIN_USER_TEMP_DIR 2>/dev/null)"; T="${T%/}"
        item() { [ -e "$1" ] || return; [ -L "$1" ] && return; case "$1" in *Mac-Exchange*|/Volumes/*) return;; esac; R="$(cd -P -- "$(dirname -- "$1")" 2>/dev/null && pwd -P)" || return; case "$R/${1##*/}/" in *Mac-Exchange*|/Volumes/*) return;; esac; [ -d "$1" ] && { m="$(find "$1" __INSIDE__ -print 2>/dev/null)" && [ -z "$m" ] || return; }; printf '%s\t%s\n' "$(du -sk "$1" 2>/dev/null | cut -f1)" "$1"; }
        echo @@HOME; echo "$HOME"
        echo @@TMP; echo "$T"
        echo @@TRASH; du -sk "$HOME/.Trash" 2>/dev/null | cut -f1
        echo @@LIST
        item "$HOME/Library/Caches/Homebrew"
        item "$HOME/.npm/_cacache"
        item "$HOME/.cache/cycles"
        item "$HOME/Library/Caches/pip/http-v2"
        item "$HOME/Library/Caches/pip/http"
        find "$HOME/Projects" -maxdepth 4 \( -name '*.tmp' -o -name '*.blend1' -o -name '*.blend@' -o -name '*.part' -o -name '*.crdownload' -o -name '.remotion' \) 2>/dev/null | while IFS= read -r f; do item "$f"; done
        find "$HOME/Projects" -maxdepth 8 -type d \( -name '_render_*' -o -name 'quadros' -o -name 'frames' \) -prune 2>/dev/null | while IFS= read -r f; do item "$f"; done
        R=""; pgrep -if 'ffmpeg|blender|remotion|headless_shell|chrome-headless|puppeteer' >/dev/null 2>&1 && R=1
        [ -n "$T" ] && [ -z "$R" ] && find "$T" -maxdepth 1 \( -name 'remotion-*' -o -name 'react-motion-*' -o -name 'blender_*' -o -name 'puppeteer_dev_*' -o -name 'ffmpeg*' \) -mmin +120 2>/dev/null | while IFS= read -r f; do [ -z "$(find "$f" -mmin -120 -print -quit 2>/dev/null)" ] && item "$f"; done
        echo @@END
        """;

    /// <summary>
    /// The render temporaries above are listed only when no ffmpeg/Blender/Remotion/headless browser runs
    /// and nothing inside them changed in the last 2 hours; a render in progress never loses its working folder. Checked by MacChecks.
    /// </summary>
    internal const string RenderGuard = "-mmin +120";

    internal sealed record Item(string Path, double Kb, string What, bool Checked);

    /// <summary>The Trash's size in KB; -1 when the Mac gave no number.</summary>
    internal static double ParseTrashKb(string output)
    {
        var s = MacMonitor.Sections(output);
        return s.TryGetValue("TRASH", out var t) && t.Count > 0 && double.TryParse(t[0].Trim(), out var kb) ? kb : -1;
    }

    /// <summary>The listing, each path with what it is; Blender/pip caches and project leftovers come unticked for safe review.</summary>
    internal static List<Item> Parse(string output)
    {
        var (home, temp) = Places(output);
        if (home.Length < 2) return [];
        var s = MacMonitor.Sections(output);
        var items = new List<Item>();
        foreach (var line in s.TryGetValue("LIST", out var l) ? l : [])
        {
            var tab = line.IndexOf('\t');
            if (tab <= 0 || !double.TryParse(line[..tab], out var kb)) continue;
            var path = line[(tab + 1)..].Trim();
            if (!Safe(path, home, temp)) continue;
            var name = Path.GetFileName(path);
            var (what, on) = path switch
            {
                _ when path.EndsWith("/Library/Caches/Homebrew", StringComparison.Ordinal) => ("Downloads guardados do Homebrew", true),
                _ when path.EndsWith("/.npm/_cacache", StringComparison.Ordinal) => ("Cache do npm", true),
                _ when path.EndsWith("/.cache/cycles", StringComparison.Ordinal) => ("Cache do Blender (Cycles): a próxima render refaz, mais devagar", false),
                _ when path.Contains("/Library/Caches/pip/http", StringComparison.Ordinal) => ("Cache HTTP do pip (desmarcado; seguro se não estiver instalando pacotes)", false),
                _ when path.Contains("/Projects/", StringComparison.Ordinal) && (name.StartsWith("_render_", StringComparison.Ordinal) || name is "quadros" or "frames")
                    => ("Quadros/segmentos de render em ~/Projects (revise antes de marcar)", false),
                _ when path.Contains("/Projects/", StringComparison.Ordinal) => ("Sobra ou backup em ~/Projects (revise antes de marcar)", false),
                _ => ("Temporário de render do sistema", true)
            };
            items.Add(new Item(path, kb, what, on));
        }
        return items;
    }

    /// <summary>The user's folder and the temporary folder, as the Mac answered them.</summary>
    internal static (string Home, string Temp) Places(string output)
    {
        var s = MacMonitor.Sections(output);
        var home = s.TryGetValue("HOME", out var h) && h.Count > 0 ? h[0].Trim().TrimEnd('/') : "";
        var temp = s.TryGetValue("TMP", out var t) && t.Count > 0 ? t[0].Trim() : "";
        return (home, temp);
    }

    /// <summary>The exchange folder set in QUOTADESK_MAC_EXCHANGE, by its last part, when that is a plain name of 3+ characters; null otherwise.</summary>
    internal static string? ConfiguredExchange
    {
        get
        {
            var parts = MacConfig.ExchangeFolder.Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries);  // not Path.GetFileName: \\pc\share is all root
            var name = parts.Length > 0 ? parts[^1] : "";
            var plain = name.Length > 2 && name.Any(char.IsAsciiLetterOrDigit) && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.');
            return plain && name.IndexOf("Mac-Exchange", StringComparison.OrdinalIgnoreCase) < 0 ? name : null;  // not .Contains: the pair below would turn it into IsExchange (loop)
        }
    }

    /// <summary>What the cleanup never touches: anything with "Mac-Exchange" in it, and a folder named as the configured one (a whole part of the path).</summary>
    internal static bool IsExchange(string pathOrName) =>
        pathOrName.Contains("Mac-Exchange", StringComparison.OrdinalIgnoreCase)
        || ConfiguredExchange is { } own && pathOrName.Split('/').Any(p => p.Equals(own, StringComparison.OrdinalIgnoreCase));

    /// <summary>A shell pattern for a name in any letter case (the PC side compares ignoring case too).</summary>
    internal static string AnyCase(string name) =>
        string.Concat(name.Select(c => char.IsAsciiLetter(c) ? $"[{char.ToLowerInvariant(c)}{char.ToUpperInvariant(c)}]" : c.ToString()));

    /// <summary>
    /// Puts the protected names in the fixed part of a script, never in the paths given to it: in the path itself, and
    /// anywhere inside a folder about to be listed, moved or emptied (a folder the Mac cannot read through is left too).
    /// </summary>
    internal static string ProtectExchange(string script)
    {
        var own = ConfiguredExchange;
        var legacy = "*" + AnyCase("Mac-Exchange") + "*";
        var inPath = own is null ? legacy : $"{legacy}|*/{AnyCase(own)}/*|*/{AnyCase(own)}|{AnyCase(own)}";
        var inside = own is null ? "-iname '*Mac-Exchange*'" : $"-iname '*Mac-Exchange*' -o -iname '{own}' -o -iname '[0-9]*-{own}'";  // also as an earlier move named it (<n>-<name>)
        return script.Replace("*Mac-Exchange*", inPath, StringComparison.Ordinal).Replace("__INSIDE__", "\\( " + inside + " \\)", StringComparison.Ordinal);
    }

    /// <summary>Only inside the user's home or the temporary folder, never the exchange folder or another disk.</summary>
    internal static bool Safe(string path, string home, string temp) =>
        path.Length > 1 && !IsExchange(path) && !path.StartsWith("/Volumes/", StringComparison.Ordinal)
        && !path.Contains("/../", StringComparison.Ordinal) && !path.Contains('\n')
        && (path.StartsWith(home + "/", StringComparison.Ordinal) || temp.Length > 1 && path.StartsWith(temp + "/", StringComparison.Ordinal))
        && path != home + "/Projects";

    /// <summary>The move: every path checked again on the Mac, then moved to ~/.Trash/QuotaDesk-limpeza-&lt;data&gt;.</summary>
    internal static string MoveScript(IEnumerable<string> paths, DateTime now)
    {
        var b = new StringBuilder();
        b.AppendLine("T=\"$(getconf DARWIN_USER_TEMP_DIR 2>/dev/null)\"; T=\"${T%/}\"");
        b.AppendLine($"D=\"$HOME/.Trash/QuotaDesk-limpeza-{now:yyyy-MM-dd_HHmmss}\"; ");
        b.AppendLine(ProtectExchange("""
            one() {
              case "$1" in *Mac-Exchange*|/Volumes/*|*/../*) echo "PULADO $1"; return;; esac
              R="$(cd -P -- "$(dirname -- "$1")" 2>/dev/null && pwd -P)" || { echo "PULADO $1"; return; }
              case "$R/${1##*/}/" in *Mac-Exchange*|/Volumes/*) echo "PULADO $1"; return;; esac
              [ -d "$1" ] && [ ! -L "$1" ] && { m="$(find "$1" __INSIDE__ -print 2>/dev/null)" && [ -z "$m" ] || { echo "PULADO $1"; return; }; }
              case "$1" in "$HOME"/*) ;; "$T"/*) [ -n "$T" ] || { echo "PULADO $1"; return; } ;; *) echo "PULADO $1"; return;; esac
              [ -e "$1" ] || { echo "SUMIU $1"; return; }
              mv "$1" "$D/$2-$(basename "$1")" && echo "OK $1" || echo "ERRO $1"
            }
            R="$({ cd -P -- "$(dirname -- "$D")" || cd -P -- "$HOME"; } 2>/dev/null && pwd -P)" || { echo "ERRO lixeira"; echo @@END; exit 0; }
            case "$D/|$R/" in *Mac-Exchange*) echo "ERRO lixeira"; echo @@END; exit 0;; esac
            mkdir -p "$D" || exit 1
            """));
        var i = 0;
        foreach (var p in paths) b.AppendLine($"one {MacUi.Quote(p)} {++i}");
        b.AppendLine("echo @@END");
        return b.ToString();
    }

    /// <summary>
    /// What is in the user's Trash right now: one line per entry, its size and its name (never a path); the Trash's total
    /// and how many entries it has (so a list the Mac would not give is not taken for an empty Trash); and what is inside
    /// each folder the app's moves made (so the question says what goes with them). Only reads.
    /// </summary>
    internal static string TrashScript => ProtectExchange(TrashScriptBase);

    internal const string TrashScriptBase = """
        TR="$HOME/.Trash"; OKTR=0
        if [ -n "$HOME" ] && [ "$HOME" != "/" ] && [ -d "$TR" ] && [ ! -L "$TR" ]; then OKTR=1; fi
        PROT=0; if [ "$OKTR" = 1 ]; then R="$(cd -P -- "$TR" 2>/dev/null && pwd -P)" || { OKTR=0; PROT=1; }; case "$TR/|$R/" in *Mac-Exchange*) OKTR=0; PROT=1;; esac; fi
        echo @@TRASHLIST
        [ "$OKTR" = 1 ] && find "$TR" -mindepth 1 -maxdepth 1 2>/dev/null | while IFS= read -r f; do case "$f" in *Mac-Exchange*) continue;; esac; [ -d "$f" ] && [ ! -L "$f" ] && { m="$(find "$f" __INSIDE__ -print 2>/dev/null)" && [ -z "$m" ] || continue; }; printf '%s\t%s\n' "$(du -sk "$f" 2>/dev/null | cut -f1)" "${f##*/}"; done
        echo @@TRASHTOTAL
        if [ "$OKTR" = 1 ]; then du -sk "$TR" 2>/dev/null | cut -f1; find "$TR" -mindepth 1 -maxdepth 1 2>/dev/null | wc -l | tr -d ' '; fi
        echo @@TRASHINSIDE
        if [ "$OKTR" = 1 ]; then
          for d in "$TR"/QuotaDesk-limpeza-*; do
            [ -d "$d" ] && [ ! -L "$d" ] || continue
            case "$d" in *Mac-Exchange*) continue;; esac; m="$(find "$d" __INSIDE__ -print 2>/dev/null)" && [ -z "$m" ] || continue
            find "$d" -mindepth 1 -maxdepth 1 2>/dev/null | while IFS= read -r f; do printf '%s\t%s\t%s\n' "${d##*/}" "$(du -sk "$f" 2>/dev/null | cut -f1)" "${f##*/}"; done
          done
        fi
        if [ "$PROT" = 1 ]; then echo @@TRASHPROTECTED; echo 1; fi
        echo @@END
        """;

    internal sealed record TrashEntry(string Name, double Kb);

    /// <summary>
    /// One reading of the Trash. <see cref="TotalKb"/> and <see cref="RawCount"/> are -1 when the Mac did not say.
    /// <see cref="Unlisted"/>: entries the Mac counted but the list could not give (permission, a size it could not
    /// measure, a name not accepted here): those are never erased, and the Trash is not called empty because of them.
    /// </summary>
    internal sealed record TrashReading(List<TrashEntry> Entries, double TotalKb, int RawCount, Dictionary<string, List<TrashEntry>> Inside)
    {
        public int Unlisted
        {
            get
            {
                var n = RawCount >= 0 ? Math.Max(0, RawCount - Entries.Count) : 0;
                // An empty folder measures 0 KB: a size with nothing listed means something the list could not give.
                return n == 0 && Entries.Count == 0 && TotalKb > 0 ? 1 : n;
            }
        }
    }

    internal static TrashReading ReadTrash(string output)
    {
        var s = MacMonitor.Sections(output);
        var entries = ParseTrash(output);
        double total = -1;
        var raw = -1;
        if (s.TryGetValue("TRASHTOTAL", out var t))
        {
            var numbers = t.Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
            if (numbers.Count > 0 && double.TryParse(numbers[0], out var kb)) total = kb;
            if (numbers.Count > 1 && int.TryParse(numbers[1], out var n)) raw = n;
        }
        var inside = new Dictionary<string, List<TrashEntry>>(StringComparer.Ordinal);
        foreach (var line in s.TryGetValue("TRASHINSIDE", out var l) ? l : [])
        {
            var parts = line.Split('\t', 3);
            if (parts.Length < 3 || !parts[0].StartsWith("QuotaDesk-limpeza-", StringComparison.Ordinal) || parts[2].Length == 0) continue;
            double.TryParse(parts[1].Trim(), out var kb);
            if (!inside.TryGetValue(parts[0], out var list)) inside[parts[0]] = list = [];
            list.Add(new TrashEntry(parts[2], kb));
        }
        foreach (var list in inside.Values) list.Sort((a, b) => b.Kb.CompareTo(a.Kb));
        return new TrashReading(entries, total, raw, inside);
    }

    /// <summary>"07/12 às 18:55" from "QuotaDesk-limpeza-2026-12-07_185557"; "hoje às 16:03" for today's.</summary>
    internal static string? CleanupWhen(string name, DateTime today)
    {
        const string prefix = "QuotaDesk-limpeza-";
        if (!name.StartsWith(prefix, StringComparison.Ordinal)
            || !DateTime.TryParseExact(name[prefix.Length..], "yyyy-MM-dd_HHmmss", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var at)) return null;
        return (at.Date == today.Date ? "hoje" : at.ToString("dd/MM", System.Globalization.CultureInfo.InvariantCulture)) + " às " + at.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>The name a moved item had: the move puts "N-" in front ("3-quadros").</summary>
    internal static string MovedName(string name)
    {
        var dash = name.IndexOf('-');
        return dash > 0 && name[..dash].All(char.IsAsciiDigit) && dash + 1 < name.Length ? name[(dash + 1)..] : name;
    }

    /// <summary>A name the emptying may take: a plain entry of ~/.Trash, nothing that could point elsewhere.</summary>
    internal static bool SafeTrashName(string name) =>
        name.Length > 0 && name is not "." and not ".." && !name.Contains('/') && !name.Contains('\n') && !name.Contains('\r') && !name.Contains('\0')
        && !IsExchange(name);

    internal static List<TrashEntry> ParseTrash(string output)
    {
        var s = MacMonitor.Sections(output);
        var list = new List<TrashEntry>();
        foreach (var line in s.TryGetValue("TRASHLIST", out var l) ? l : [])
        {
            var tab = line.IndexOf('\t');
            if (tab <= 0 || !double.TryParse(line[..tab].Trim(), out var kb)) continue;
            var name = line[(tab + 1)..];   // not trimmed: a name may start or end with a space
            if (SafeTrashName(name)) list.Add(new TrashEntry(name, kb));
        }
        return list.OrderByDescending(e => e.Kb).ToList();
    }

    /// <summary>
    /// Empties the user's Trash, only the entries just measured (as the PC's review folder: what arrived later or grew
    /// since stays). Each name is checked again on the Mac: only a plain name inside "$HOME/.Trash", never a link
    /// followed (rm takes the link itself), never /Volumes or the exchange folder.
    /// </summary>
    internal static string EmptyTrashScript(IEnumerable<TrashEntry> entries)
    {
        var b = new StringBuilder();
        b.AppendLine(ProtectExchange("""
            TR="$HOME/.Trash"
            if [ -z "$HOME" ] || [ "$HOME" = "/" ] || [ ! -d "$TR" ] || [ -L "$TR" ]; then echo "ERRO lixeira"; echo @@END; exit 0; fi
            R="$(cd -P -- "$TR" 2>/dev/null && pwd -P)" || { echo "ERRO lixeira"; echo @@END; exit 0; }
            case "$TR/|$R/" in *Mac-Exchange*) echo "ERRO lixeira"; echo @@END; exit 0;; esac
            gone() {
              case "$1" in ""|.|..|*/*|*Mac-Exchange*) echo "PULADO $1"; return;; esac
              P="$TR/$1"
              case "$P" in *Mac-Exchange*) echo "PULADO $1"; return;; esac
              [ -d "$P" ] && [ ! -L "$P" ] && { m="$(find "$P" __INSIDE__ -print 2>/dev/null)" && [ -z "$m" ] || { echo "PULADO $1"; return; }; }
              case "$P" in "$HOME"/.Trash/*) ;; *) echo "PULADO $1"; return;; esac
              [ -e "$P" ] || [ -L "$P" ] || { echo "SUMIU $1"; return; }
              n=$((n+1)); Q="$TR/.quotadesk-apagando-$$-$n"
              [ ! -e "$Q" ] && [ ! -L "$Q" ] && mv -- "$P" "$Q" || { echo "ERRO $1"; return; }
              back() { [ -e "$P" ] || [ -L "$P" ] || mv -- "$Q" "$P"; }
              [ -d "$Q" ] && [ ! -L "$Q" ] && { m="$(find "$Q" __INSIDE__ -print 2>/dev/null)" && [ -z "$m" ] || { back; echo "PULADO $1"; return; }; }
              K="$(du -sk "$Q" 2>/dev/null | cut -f1)"; [ -n "$K" ] || K=0
              [ "$K" -le "$2" ] || { back; echo "MUDOU $1"; return; }
              rm -rf -- "$Q" && echo "OK $1" || echo "ERRO $1"
            }
            """));
        foreach (var e in entries)
        {
            if (!SafeTrashName(e.Name)) continue;
            // A little room over the measure: du of a folder can move by a few KB between two readings.
            b.AppendLine($"gone {MacUi.Quote(e.Name)} {(long)Math.Ceiling(e.Kb) + 64}");
        }
        b.AppendLine("echo @@END");
        return b.ToString();
    }

    internal static new string Size(double kb) => kb >= 1024 * 1024 ? $"{kb / 1024 / 1024:0.0} GB" : kb >= 1024 ? $"{kb / 1024:0} MB" : $"{kb:0} KB";

    // ------------------------------------------------------------------ groups for the review list (pure)

    private static readonly CleanupKind KindCache = new("mac-cache", 0, "Caches que se refazem", "cache", true, "");
    private static readonly CleanupKind KindTemp = new("mac-temp", 1, "Temporários de render do sistema", "temporário", true, "");
    internal static bool FromWork(CleanupItem i) => i.Kind == KindRender || i.Kind == KindCopies;
    private static readonly CleanupKind KindRender = new("mac-render", 2, "Sobras de render em ~/Projects", "render", false, "");
    private static readonly CleanupKind KindCopies = new("mac-copies", 3, "Cópias e restos em ~/Projects", "cópia", false, "");

    /// <summary>On the Mac only caches that come back by themselves may leave; render folders, copies and temporaries are shown with their size.</summary>
    internal static bool Leaves(CleanupKind kind) => CleanupGate.OpenForTests || kind == KindCache;
    internal static bool Leaves(Item item) => Leaves(Describe(item).Kind);

    /// <summary>
    /// The path as it reads best: "~" for the user's folder, and inside ~/Projects the project (the folder before
    /// "Renders", or the parent) and the thing itself: "~/Projects/…/Projeto A/_render_v5". Only for display:
    /// macOS names may come decomposed (NFD) and are composed here; the path sent back to the Mac is never this one.
    /// </summary>
    private const int ProjectMax = 20;

    internal static string ShortPath(string path, string home, string temp)
    {
        string rel;
        if (home.Length > 1 && path.StartsWith(home + "/", StringComparison.Ordinal)) rel = "~" + path[home.Length..];
        else if (temp.Length > 1 && path.StartsWith(temp + "/", StringComparison.Ordinal)) rel = "temporários/" + path[(temp.Length + 1)..];
        else rel = path;
        rel = rel.Normalize(NormalizationForm.FormC);
        var parts = rel.Split('/');
        if (parts.Length <= 4 || parts[0] != "~" || parts[1] != "Projects") return rel;
        var made = Array.IndexOf(parts, "Renders", 2);
        var project = made > 2 ? made - 1 : parts.Length - 2;
        var tail = parts[(made > 2 ? made + 1 : project + 1)..];
        if (tail.Length == 0) return rel;
        // A long project name is cut at its end, so the line still fits and starts with ~/Projects.
        var name = parts[project].Length > ProjectMax ? parts[project][..(ProjectMax - 2)].TrimEnd() + "…" : parts[project];
        return (project > 2 ? "~/Projects/…/" : "~/Projects/") + name + "/" + string.Join('/', tail);
    }

    /// <summary>Which group, chip and short reason a found item gets.</summary>
    internal static (CleanupKind Kind, string Chip, string Why, Color Accent) Describe(Item item)
    {
        var p = item.Path;
        var name = p[(p.LastIndexOf('/') + 1)..];
        if (p.EndsWith("/Library/Caches/Homebrew", StringComparison.Ordinal)) return (KindCache, "Homebrew", "Downloads guardados do Homebrew; baixa de novo se precisar.", Theme.Cyan);
        if (p.EndsWith("/.npm/_cacache", StringComparison.Ordinal)) return (KindCache, "npm", "Cache do npm; baixa de novo quando precisar.", Theme.Cyan);
        if (p.EndsWith("/.cache/cycles", StringComparison.Ordinal)) return (KindCache, "Blender", "Cache do Blender (Cycles): a próxima render refaz, mais devagar.", Theme.Cyan);
        if (p.Contains("/Library/Caches/pip/http", StringComparison.Ordinal)) return (KindCache, "pip", "Downloads guardados do pip; seguro se nada estiver instalando agora.", Theme.Cyan);
        if (p.Contains("/Projects/", StringComparison.Ordinal))
        {
            if (name.StartsWith("_render_", StringComparison.Ordinal)) return (KindRender, "render", "Pedaços de render. Confira se o vídeo final já está pronto.", Theme.Blue);
            if (name is "quadros" or "frames") return (KindRender, "quadros", "Quadros de render. Confira se o vídeo final já está pronto.", Theme.Blue);
            if (name.EndsWith(".blend1", StringComparison.Ordinal) || name.EndsWith(".blend@", StringComparison.Ordinal))
                return (KindCopies, "Blender", "Cópia automática do Blender; o arquivo .blend original continua.", Theme.Orange);
            if (name == ".remotion") return (KindCopies, "Remotion", "Cache do Remotion dentro do projeto; refaz sozinho.", Theme.Orange);
            return (KindCopies, "temporário", "Arquivo temporário ou download incompleto.", Theme.Orange);
        }
        // Purple, far from the caches' cyan, the renders' blue and the copies' orange.
        return (KindTemp, "temporário", "Temporário de render (Remotion, Blender, ffmpeg) que ficou para trás.", Theme.Purple);
    }

    /// <summary>The review list: caches, system temporaries, render leftovers, copies; biggest first inside a group.</summary>
    internal static List<CleanupList.Group> Groups(IReadOnlyList<Item> found, string home, string temp, List<CleanupItem> items)
    {
        items.Clear();
        var described = found.Select(f => (Found: f, D: Describe(f))).ToList();
        var groups = new List<CleanupList.Group>();
        foreach (var kind in described.GroupBy(d => d.D.Kind).OrderBy(g => g.Key.Order))
        {
            var group = new CleanupList.Group
            {
                Key = kind.Key.Key, Title = kind.Key.Group, Selectable = Leaves(kind.Key), Accent = kind.First().D.Accent,
                // True ticked or not.
                Hint = !Leaves(kind.Key) ? CleanupGate.Hint : kind.Key == KindRender || kind.Key == KindCopies ? "confira antes de limpar" : null,
            };
            // Caches and system temporaries come back by themselves: ticked here, pip and Blender included.
            // Only ~/Projects starts unticked. Parse() keeps its own choice, which the Optimize window uses.
            var leaves = Leaves(kind.Key);
            var ticked = kind.Key == KindCache || kind.Key == KindTemp;
            foreach (var (f, d) in kind.OrderByDescending(k => k.Found.Kb))
            {
                var item = new CleanupItem
                {
                    Kind = kind.Key, Path = f.Path, Shown = ShortPath(f.Path, home, temp), Bytes = (long)(f.Kb * 1024), Why = d.Why,
                    Checked = leaves && (ticked || f.Checked), Selectable = leaves, Volume = "mac", IsFolder = true,
                };
                items.Add(item);
                group.Rows.Add(new CleanupList.Row
                {
                    Item = item, Text = item.Shown, Chip = d.Chip, Why = d.Why, Bytes = item.Bytes, Selectable = leaves,
                    FullPath = f.Path.Normalize(NormalizationForm.FormC),
                });
            }
            groups.Add(group);
        }
        return groups;
    }

    // ------------------------------------------------------------------ the window

    internal static float? ForcedScale;
    private float F => ForcedScale ?? DeviceDpi / 96f;
    private int Px(float v) => (int)Math.Round(v * F);
    // Same frame as the PC's cleanup (960×676, the title bar's 42 included): top row, status, list, detail, footer, links.
    private const int W = 960, H = 676, TitleH = TitleBar.LogicalHeight, ListTop = 112, ListBottom = 458, ChipW = 236;

    private readonly Canvas _canvas;
    private readonly CleanupList _list;
    private readonly Button _scan, _send, _reveal, _trashOpen, _trashEmpty, _all, _none;
    private readonly ToolTip _tips = new() { InitialDelay = 400, ReshowDelay = 100, AutoPopDelay = 9000 };
    private readonly CancellationTokenSource _closing = new();
    private readonly List<CleanupItem> _items = [];
    private readonly List<Font> _fonts = [];
    private float _fontScale;
    private float _linksLeft = W - 24;
    private bool _loading, _busy, _loaded, _readFailed;
    private double _trashKb = -1;
    private string _home = "", _temp = "";
    private string _statusText = "Procurando no Mac…";
    private Color _statusColor = Theme.TextDim;
    private (string Text, Color Color)? _result;

    private static readonly Color DangerInk = Color.FromArgb(255, 130, 150), DangerEdge = Color.FromArgb(210, 60, 84);
    private static Color NeutralEdge => Theme.Skin(Color.FromArgb(70, 80, 108));

    private MacCleanupForm() : base($"{MacConfig.Name} · Limpar")
    {
        AutoScaleMode = AutoScaleMode.None;
        StartPosition = FormStartPosition.CenterScreen;
        AllowMinimize();
        KeyPreview = true;

        _canvas = new Canvas { Dock = DockStyle.Fill, BackColor = Surface };
        _canvas.Paint += (_, e) => PaintCanvas(e.Graphics);
        _list = new CleanupList { Separator = '/', EmptyText = ["Lendo o Mac…", "Procurando caches e sobras de render."] };
        _list.SelectionChanged += UpdateState;
        _list.FocusChanged += UpdateState;
        // Ctrl+A asks the same question as the two links: nothing changes while reading, moving or emptying.
        _list.CanSetAll = () => !_busy && !_loading;
        // "Procurar de novo" as on the PC: the teal button at the top right.
        _scan = MakeButton("Procurar de novo", "primary");
        _scan.Paint += (_, e) => DarkPaint.Disabled(_scan, e.Graphics, CleanupForm.DisabledFill, Theme.Skin(Color.FromArgb(50, 58, 84)), Theme.TextDim);
        _send = MakeButton("Mover para a Lixeira…", "primary");
        _send.Paint += (_, e) => DarkPaint.Disabled(_send, e.Graphics, CleanupForm.DisabledFill, Theme.Skin(Color.FromArgb(50, 58, 84)), Theme.TextDim);
        _reveal = MakeButton("Mostrar no Mac", "normal");
        _reveal.Paint += (_, e) => DarkPaint.Disabled(_reveal, e.Graphics, CleanupForm.DisabledFill, Theme.Skin(Color.FromArgb(50, 58, 84)), Theme.TextDim);
        // Emptying cannot be undone, so its button is quiet: neutral like the others, red only under the mouse.
        _trashEmpty = MakeButton("Esvaziar Lixeira…", "normal");
        _trashEmpty.FlatAppearance.MouseOverBackColor = Color.FromArgb(58, 20, 34);
        _trashEmpty.MouseEnter += (_, _) => { if (_trashEmpty.Enabled) { _trashEmpty.ForeColor = DangerInk; _trashEmpty.FlatAppearance.BorderColor = DangerEdge; } };
        _trashEmpty.MouseLeave += (_, _) => { _trashEmpty.ForeColor = Theme.Text; _trashEmpty.FlatAppearance.BorderColor = NeutralEdge; };
        _trashEmpty.Paint += (_, e) => DarkPaint.Disabled(_trashEmpty, e.Graphics, CleanupForm.DisabledFill, Theme.Skin(Color.FromArgb(50, 58, 84)), Theme.TextDim);
        _trashOpen = MakeButton("Abrir Lixeira do Mac", "link");
        _all = MakeButton("Selecionar tudo", "link");
        _none = MakeButton("Limpar seleção", "link");
        _tips.SetToolTip(_scan, "Lê o Mac de novo. Só olha; não mexe em nada.");
        _tips.SetToolTip(_reveal, "Mostra a linha escolhida no Finder do Mac (veja pela Tela/RustDesk). Não mexe em nada.");
        _tips.SetToolTip(_trashOpen, "Abre a Lixeira na tela do Mac (veja pela Tela/RustDesk).");
        _tips.SetToolTip(_trashEmpty, "Apaga de vez o que está na Lixeira do Mac. Mostra o que vai sair e pergunta antes; \"Não\" é a resposta padrão.");
        _tips.SetToolTip(_all, "Marca todos os itens da lista, inclusive os de ~/Projects. Atalho: Ctrl+A na lista.");
        _tips.SetToolTip(_none, "Desmarca tudo.");
        _scan.Click += async (_, _) => { _result = null; await LoadAsync(); };
        _send.Click += async (_, _) => await MoveAsync();
        _reveal.Click += async (_, _) => await RevealAsync();
        _trashOpen.Click += async (_, _) => await OpenTrashAsync();
        _trashEmpty.Click += async (_, _) => await EmptyTrashAsync();
        _all.Click += (_, _) => _list.SetAll(true);
        _none.Click += (_, _) => _list.SetAll(false);
        _canvas.Controls.AddRange([_list, _scan, _send, _reveal, _trashOpen, _trashEmpty, _all, _none]);
        Controls.Add(_canvas);
        _canvas.BringToFront();
        Bar.SendToBack();
        Arrange();
        UpdateState();
        Shown += async (_, _) =>
        {
            // the links born hidden get their window now, on the window's monitor, so Windows does not scale
            // their (already scaled) font again when they appear ("Selecionar · Limpar" cut at 150%).
            _ = _all.Handle; _ = _none.Handle;
            Arrange();
            if (ForcedScale is null && !_loaded) await LoadAsync();
        };
        DpiChanged += (_, _) => Arrange();
        FormClosed += (_, _) => { _closing.Cancel(); if (_open == this) _open = null; foreach (var f in _fonts) f.Dispose(); };
    }

    internal override void RefreshChrome()
    {
        base.RefreshChrome();
        _canvas.BackColor = Surface;
        _list.BackColor = Theme.Skin(Color.FromArgb(14, 17, 30));
        foreach (var button in _canvas.Controls.OfType<Button>())
            if (button.Tag is string style) CleanupForm.StyleButton(button, style);
        _fontScale = 0;
        Arrange();
    }

    private Font UiFont(float px, bool bold = false)
    {
        var family = Theme.UseBundledFont && Theme.Mono is { } mono ? mono : new FontFamily("Segoe UI");
        var font = new Font(family, px * F * (Theme.UseBundledFont && Theme.Mono is not null ? 0.92f : 1f), bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel);
        _fonts.Add(font);
        return font;
    }

    private static Button MakeButton(string text, string style)
    {
        var b = new Button { Text = text, FlatStyle = FlatStyle.Flat, UseVisualStyleBackColor = false, TabStop = true, Cursor = Cursors.Hand };
        b.Tag = style;
        CleanupForm.StyleButton(b, style);
        return b;
    }

    /// <summary>Everything in logical pixels of a 960×676 window (the title bar's 42 included); the monitor's scale multiplies.</summary>
    private void Arrange()
    {
        if (_fontScale != F)
        {
            _fontScale = F;
            var body = UiFont(13, bold: true);
            var link = UiFont(12.5f);
            _scan.Font = _send.Font = _reveal.Font = _trashEmpty.Font = body;
            _all.Font = _none.Font = _trashOpen.Font = link;
        }
        Bar.Height = Px(TitleH);
        ClientSize = new Size(Px(W), Px(H));
        // Top row as on the PC: the Trash on the left (its size and the button that empties it), "Procurar de novo" on the right.
        _scan.SetBounds(Px(W - 24 - 168), Px(34), Px(168), Px(32));
        var wEmpty = TextRenderer.MeasureText(_trashEmpty.Text, _trashEmpty.Font).Width / F + 28;
        _trashEmpty.SetBounds(Px(24 + ChipW + 10), Px(34), Px(wEmpty), Px(32));
        _list.SetBounds(Px(24), Px(ListTop), Px(W - 48), Px(ListBottom - ListTop));
        _list.Zoom = F;
        _linksLeft = CleanupForm.PlaceSelectionLinks(_all, _none, W - 24, ListTop - 29, F);
        CleanupForm.PlaceFooterButtons(_send, _reveal, W - 24, 548, F, 220);
        // The links row of the PC (its inner padding, 8 px never scaled, ends at the column's margin).
        var wOpen = TextRenderer.MeasureText(_trashOpen.Text, _trashOpen.Font).Width / F + 18;
        _trashOpen.SetBounds(Px(27) - 8, Px(600), Px(wOpen), Px(28));
        _canvas.Invalidate();
        _list.Invalidate();
    }

    private IEnumerable<CleanupItem> Chosen => _items.Where(i => i.Checked && i.Selectable && Leaves(i.Kind));

    /// <summary>The main button's words: the total when something is ticked.</summary>
    internal static string MoveLabel(long bytes) => bytes > 0 ? $"Mover {DiskCleanup.Size(bytes)} para a Lixeira…" : "Mover para a Lixeira…";

    /// <summary>Buttons, texts and the total follow the ticks and what is running.</summary>
    private void UpdateState()
    {
        var chosen = Chosen.ToList();
        var bytes = chosen.Sum(i => i.Bytes);
        var idle = !_busy && !_loading;
        _send.Text = MoveLabel(chosen.Count > 0 ? Math.Max(1, bytes) : 0);
        _send.Enabled = idle && chosen.Count > 0;
        var why = _busy ? "Aguarde terminar." : _loading ? "Aguarde a leitura do Mac." : chosen.Count == 0 ? "Marque ao menos um item para mover." : "";
        _send.AccessibleDescription = why;
        _tips.SetToolTip(_send, why.Length > 0 ? why : "Leva os itens marcados para a Lixeira do Mac. Dá para recuperar de lá até ela ser esvaziada.");
        _send.ForeColor = _send.Enabled ? Theme.Cyan : Theme.TextFaint;
        _send.FlatAppearance.BorderColor = _send.Enabled ? (Theme.Modern ? Theme.ModernAccent : Color.FromArgb(0, 150, 175)) : Theme.Skin(Color.FromArgb(50, 58, 84));
        _scan.Enabled = idle;
        _scan.Text = _loading ? "Procurando…" : "Procurar de novo";
        _reveal.Enabled = !_busy && _list.Current?.Item is not null;
        _trashOpen.Enabled = !_busy;
        _trashOpen.ForeColor = _busy ? Theme.TextFaint : CleanupForm.LinkInk;
        _trashEmpty.Enabled = idle && _trashKb > 0;
        _all.Visible = _none.Visible = _items.Count > 0;
        if (IsHandleCreated && _all.Visible && !ReferenceEquals(_all.Font, _trashOpen.Font)) _all.Font = _none.Font = _trashOpen.Font;
        _all.ForeColor = _none.ForeColor = idle ? CleanupForm.LinkInk : Theme.TextFaint;
        _all.Cursor = _none.Cursor = idle ? Cursors.Hand : Cursors.Default;
        _list.ReadOnly = _busy;
        if (IsHandleCreated) CleanupForm.PlaceFooterButtons(_send, _reveal, W - 24, 548, F, 220);
        _canvas.Invalidate();
    }

    // ------------------------------------------------------------------ reading, moving, emptying

    private async Task LoadAsync()
    {
        if (_loading || _busy) return;
        _loading = true;
        _statusText = "Procurando no Mac…";
        _statusColor = Theme.TextDim;
        UpdateState();
        try
        {
            var (ok, output, error) = await MacMonitor.RunSshAsync(ListScript, TimeSpan.FromSeconds(60), _closing.Token);
            if (IsDisposed) return;
            if (!ok)
            {
                _readFailed = true;
                _statusText = "Não foi possível ler o Mac: " + (error.Length > 0 ? error : "resposta incompleta") + ".";
                _statusColor = Theme.Amber;
                if (_items.Count == 0) _list.EmptyText = ["Não consegui ler o Mac.", "Confira se ele está ligado e na rede, e clique em Procurar de novo."];
                return;
            }
            LoadOutput(output);
        }
        catch (OperationCanceledException) { }
        finally
        {
            _loading = false;
            if (!IsDisposed) UpdateState();
        }
    }

    /// <summary>A reading of the Mac on the list (also the preview's way in, with a recorded or live reading).</summary>
    internal void LoadOutput(string output)
    {
        _loaded = true;
        _readFailed = false;
        (_home, _temp) = Places(output);
        var found = Parse(output);
        _trashKb = ParseTrashKb(output);
        _list.SetGroups(Groups(found, _home, _temp, _items));
        _list.EmptyText = _home.Length < 2 ? ["O Mac não informou a pasta do usuário.", "Nada foi listado por segurança."]
            : ["Nada para limpar no Mac.", "Nenhum cache ou sobra de render foi achado."];
        var total = _items.Sum(i => i.Bytes);
        var work = _items.Count(FromWork);
        if (_result is { } r) { _statusText = r.Text; _statusColor = r.Color; }
        else if (_home.Length < 2)
        {
            // a reading without the user's folder is a failed reading, not "Pronto" (the list said the opposite).
            _statusText = "Leitura incompleta do Mac: nada foi listado por segurança. Clique em Procurar de novo.";
            _statusColor = Theme.Amber;
        }
        else
        {
            _statusText = _items.Count == 0 ? "Pronto · nada para limpar."
                : $"Pronto · {_items.Count} {(_items.Count == 1 ? "item" : "itens")} · {DiskCleanup.Size(total)} no total"
                  + (work > 0 ? " · revise os de ~/Projects antes de limpar" : "");
            _statusColor = Theme.TextDim;
        }
        UpdateState();
    }

    private async Task MoveAsync()
    {
        var picked = Chosen.ToList();
        if (picked.Count == 0 || _busy || _loading) return;
        var itens = picked.Count == 1 ? "1 item" : $"{picked.Count} itens";
        using (var confirm = MoveConfirm(picked, F))
            if (confirm.ShowDialog(this) != DialogResult.OK) return;
        _busy = true;
        _statusText = $"Movendo {itens} para a Lixeira do Mac…";
        _statusColor = Theme.Amber;
        UpdateState();
        var movedAny = false;
        try
        {
            var (_, output, error) = await MacMonitor.RunSshAsync(MoveScript(picked.Select(p => p.Path), DateTime.Now), TimeSpan.FromSeconds(120), _closing.Token);
            if (IsDisposed) return;
            var answer = output.Replace("\r", "").Split('\n');
            var moved = answer.Where(l => l.StartsWith("OK ", StringComparison.Ordinal)).Select(l => l[3..]).ToHashSet(StringComparer.Ordinal);
            var movedBytes = picked.Where(p => moved.Contains(p.Path)).Sum(p => p.Bytes);
            movedAny = moved.Count > 0;
            var left = answer.Where(l => l.StartsWith("ERRO ", StringComparison.Ordinal) || l.StartsWith("PULADO ", StringComparison.Ordinal) || l.StartsWith("SUMIU ", StringComparison.Ordinal)).ToList();
            _result = moved.Count == picked.Count
                ? ($"{(moved.Count == 1 ? "1 item foi" : $"{moved.Count} itens foram")} para a Lixeira do Mac ({DiskCleanup.Size(movedBytes)}). O espaço volta ao esvaziar a Lixeira.", Theme.Green)
                : ($"{moved.Count} de {picked.Count} itens foram para a Lixeira do Mac." + (moved.Count == 0 && error.Length > 0 ? " " + error + "." : " Os outros ficaram onde estavam."), Theme.Amber);
            if (left.Count > 0)
            {
                var notes = left.Take(10).Select(l => (Describe(l), Theme.Text)).ToList();
                if (left.Count > 10) notes.Add(($"… e mais {left.Count - 10}.", Theme.TextDim));
                using var notice = new CleanupConfirm($"{left.Count} {(left.Count == 1 ? "item ficou" : "itens ficaram")} onde {(left.Count == 1 ? "estava" : "estavam")}", notes, null, F, back: "Fechar", caption: "Resultado");
                notice.ShowDialog(this);
            }
        }
        catch (OperationCanceledException) { return; }
        finally { _busy = false; if (!IsDisposed) UpdateState(); }
        await LoadAsync();
        // Moving does not free the disk; emptying does. Asked right away, "Não" still the default answer.
        if (movedAny && !IsDisposed) await EmptyTrashAsync(afterMove: true);

        static string Describe(string line)
        {
            var space = line.IndexOf(' ');
            var (word, rest) = (line[..space], line[(space + 1)..].Normalize(NormalizationForm.FormC));
            return word switch { "SUMIU" => $"Não existe mais: {rest}", "PULADO" => $"Barrado pela conferência no Mac: {rest}", _ => $"O Mac não conseguiu mover: {rest}" };
        }
    }

    private async Task OpenTrashAsync()
    {
        if (_busy) return;
        try
        {
            var (ok, _, error) = await MacMonitor.RunSshAsync("open \"$HOME/.Trash\" 2>/dev/null; echo @@END", TimeSpan.FromSeconds(15), _closing.Token);
            if (IsDisposed) return;
            _statusText = ok ? "Lixeira aberta na tela do Mac (veja pela Tela/RustDesk)." : "Não abriu a Lixeira: " + error;
            _statusColor = ok ? Theme.TextDim : Theme.Amber;
            _canvas.Invalidate();
        }
        catch (OperationCanceledException) { }
    }

    /// <summary>The Finder command that shows one listed item on the Mac's screen (only shows; checked by Safe() first).</summary>
    internal static string? RevealScript(string path, string home, string temp) =>
        Safe(path, home, temp) ? $"open -R {MacUi.Quote(path)} 2>/dev/null; echo @@END" : null;

    /// <summary>"Mostrar no Mac", the PC's "Abrir local": the line in the Finder, to check it before moving.</summary>
    private async Task RevealAsync()
    {
        if (_busy || _list.Current?.Item is not { } item) return;
        var script = RevealScript(item.Path, _home, _temp);
        if (script is null) return;
        try
        {
            var (ok, _, error) = await MacMonitor.RunSshAsync(script, TimeSpan.FromSeconds(15), _closing.Token);
            if (IsDisposed) return;
            _statusText = ok ? $"Mostrando no Finder do Mac: {item.Shown} (veja pela Tela/RustDesk)." : "Não consegui mostrar no Mac: " + error;
            _statusColor = ok ? Theme.TextDim : Theme.Amber;
            _canvas.Invalidate();
        }
        catch (OperationCanceledException) { }
    }

    /// <summary>
    /// Empties the Mac's Trash.
    /// Same rule as the PC's review folder: measured first, the question shows what goes (inside the app's own folders
    /// too), "Não" is the default answer, and only what was measured is erased. A Trash the Mac would not list is never
    /// called empty.
    /// </summary>
    private async Task EmptyTrashAsync(bool afterMove = false)
    {
        if (_busy || _loading) return;
        _busy = true;
        _statusText = "Conferindo o que está na Lixeira do Mac…";
        _statusColor = Theme.TextDim;
        UpdateState();
        try
        {
            var (ok, output, error) = await MacMonitor.RunSshAsync(TrashScript, TimeSpan.FromSeconds(90), _closing.Token);
            if (IsDisposed) return;
            if (!ok) { _statusText = "Não foi possível conferir a Lixeira: " + (error.Length > 0 ? error : "resposta incompleta") + "."; _statusColor = Theme.Amber; return; }
            var reading = ReadTrash(output);
            if (reading.TotalKb >= 0) _trashKb = reading.TotalKb;
            if (MacMonitor.Sections(output).TryGetValue("TRASHPROTECTED", out var refused) && refused.Count > 0)
            {
                _statusText = "A Lixeira do Mac é (ou está dentro de) a pasta de troca configurada, ou não pôde ser conferida: nada foi listado nem apagado.";
                _statusColor = Theme.Amber;
                return;
            }
            if (reading.Entries.Count == 0)
            {
                if (reading.Unlisted > 0)
                {
                    _statusText = "Não consegui listar o que está na Lixeira do Mac (permissão ou nomes não aceitos). Nada foi apagado.";
                    _statusColor = Theme.Amber;
                }
                else { _trashKb = 0; _statusText = "A Lixeira do Mac já está vazia."; _statusColor = Theme.TextDim; }
                return;
            }
            var total = reading.Entries.Sum(e => e.Kb);
            using (var confirm = TrashConfirm(reading, F, afterMove, DateTime.Now))
                if (confirm.ShowDialog(this) != DialogResult.OK)
                {
                    _statusText = afterMove ? "A Lixeira não foi esvaziada: os itens continuam lá, e o espaço volta quando ela for esvaziada." : "Nada foi apagado.";
                    _statusColor = Theme.TextDim;
                    return;
                }
            _statusText = $"Esvaziando a Lixeira do Mac ({Size(total)})… pode levar alguns minutos.";
            _statusColor = Theme.Amber;
            _canvas.Invalidate();
            var (_, answer, err) = await MacMonitor.RunSshAsync(EmptyTrashScript(reading.Entries), TimeSpan.FromMinutes(10), _closing.Token);
            if (IsDisposed) return;
            var lines = answer.Replace("\r", "").Split('\n');
            var gone = lines.Where(l => l.StartsWith("OK ", StringComparison.Ordinal)).Select(l => l[3..]).ToHashSet(StringComparer.Ordinal);
            var freed = reading.Entries.Where(e => gone.Contains(e.Name)).Sum(e => e.Kb);
            var kept = reading.Entries.Count(e => !gone.Contains(e.Name)) + reading.Unlisted;
            _result = kept == 0
                ? ($"Lixeira do Mac esvaziada: {Size(freed)} liberados.", Theme.Green)
                : ($"{Size(freed)} liberados; {kept} {(kept == 1 ? "item ficou" : "itens ficaram")} na Lixeira (mudou, sumiu, não pôde ser listado ou o Mac não deixou apagar)." + (gone.Count == 0 && err.Length > 0 ? " " + err + "." : ""), Theme.Amber);
            _statusText = _result.Value.Text;
            _statusColor = _result.Value.Color;
        }
        catch (OperationCanceledException) { return; }
        finally { _busy = false; if (!IsDisposed) UpdateState(); }
        await LoadAsync();
    }

    /// <summary>
    /// The question before moving: the biggest items, the total, where they go. Items of ~/Projects (unticked by default)
    /// are counted first, in amber. "Não" answers Enter, as before.
    /// </summary>
    internal static CleanupConfirm MoveConfirm(IReadOnlyList<CleanupItem> picked, float scale)
    {
        var bytes = picked.Sum(i => i.Bytes);
        var itens = picked.Count == 1 ? "1 item" : $"{picked.Count} itens";
        var lines = new List<(string, Color)>();
        var work = picked.Where(FromWork).ToList();
        if (work.Count > 0)
            lines.Add(($"{(work.Count == 1 ? "1 item" : $"{work.Count} itens")} de ~/Projects ({DiskCleanup.Size(work.Sum(i => i.Bytes))}), que vinham desmarcados: confira se o vídeo final de cada projeto já está pronto.", Theme.Amber));
        foreach (var i in picked.OrderByDescending(i => i.Bytes).Take(8)) lines.Add(($"•  {i.Shown}  ·  {DiskCleanup.Size(i.Bytes)}", Theme.Text));
        if (picked.Count > 8) lines.Add(($"… e mais {picked.Count - 8} ({DiskCleanup.Size(picked.OrderByDescending(i => i.Bytes).Skip(8).Sum(i => i.Bytes))}).", Theme.TextDim));
        lines.Add(("Vão para a Lixeira do Mac, numa pasta QuotaDesk-limpeza com a data. Dá para recuperar de lá. O espaço só volta quando a Lixeira for esvaziada: depois de mover, eu pergunto se você quer esvaziar.", Theme.TextDim));
        lines.Add(("Antes de mover, o Mac confere de novo cada caminho: a pasta de troca (Mac-Exchange ou a configurada), outros discos e o que estiver fora da sua pasta ficam.", Theme.TextDim));
        return new CleanupConfirm($"Mover {itens} ({DiskCleanup.Size(bytes)}) para a Lixeira do Mac?", lines, "Mover para a Lixeira", scale, safeDefault: true, back: "Não");
    }

    internal static CleanupConfirm TrashConfirm(IReadOnlyList<TrashEntry> entries, float scale) =>
        TrashConfirm(new TrashReading(entries.ToList(), -1, -1, new Dictionary<string, List<TrashEntry>>(StringComparer.Ordinal)), scale);

    /// <summary>
    /// The question before emptying: first that it cannot be undone, then what goes and how much, with what is inside
    /// each folder the app's moves made. Finder's .DS_Store goes too but is not listed. "Não" answers Enter.
    /// </summary>
    internal static CleanupConfirm TrashConfirm(TrashReading reading, float scale, bool afterMove = false, DateTime? now = null)
    {
        var today = now ?? DateTime.Now;
        var entries = reading.Entries;
        var total = entries.Sum(e => e.Kb);
        var shown = entries.Where(e => e.Name != ".DS_Store").ToList();
        var lines = new List<(string, Color)> { ("Exclusão definitiva: não dá para desfazer.", Theme.Amber) };
        if (afterMove) lines.Add(("Os itens já estão na Lixeira do Mac, mas o espaço no disco só volta quando ela é esvaziada.", Theme.Text));
        lines.Add(($"Apaga de vez {(shown.Count == 1 ? "o item" : $"os {shown.Count} itens")} que estão agora na Lixeira do Mac:", Theme.Text));
        foreach (var e in shown.Take(8))
        {
            if (CleanupWhen(e.Name, today) is { } when)
            {
                lines.Add(($"•  Limpeza do QuotaDesk de {when}  ·  {Size(e.Kb)}", Theme.Text));
                if (reading.Inside.TryGetValue(e.Name, out var inside) && inside.Count > 0)
                {
                    var names = inside.Take(4).Select(i => MovedName(i.Name).Normalize(NormalizationForm.FormC)).ToList();
                    var more = inside.Count > 4 ? $" e mais {inside.Count - 4}" : "";
                    lines.Add(($"    dentro: {string.Join(", ", names)}{more}", Theme.TextDim));
                }
            }
            else lines.Add(($"•  {e.Name.Normalize(NormalizationForm.FormC)}  ·  {Size(e.Kb)}", Theme.Text));
        }
        if (shown.Count > 8) lines.Add(($"… e mais {shown.Count - 8} ({Size(shown.Skip(8).Sum(e => e.Kb))}).", Theme.TextDim));
        var others = shown.Where(e => CleanupWhen(e.Name, today) is null).ToList();
        lines.Add(others.Count > 0
            ? ($"Vai junto o que não veio do QuotaDesk ({string.Join(", ", others.Take(2).Select(e => e.Name.Normalize(NormalizationForm.FormC)))}{(others.Count > 2 ? "…" : "")}): tudo o que está na Lixeira do Mac.", Theme.TextDim)
            : ("Tudo aqui veio das limpezas do QuotaDesk; o que está dentro dessas pastas vai junto.", Theme.TextDim));
        if (reading.Unlisted > 0)
            lines.Add(($"{(reading.Unlisted == 1 ? "1 item não pôde ser listado e fica" : $"{reading.Unlisted} itens não puderam ser listados e ficam")} na Lixeira.", Theme.Amber));
        lines.Add(("Só a Lixeira do seu usuário no Mac. A pasta de troca (Mac-Exchange ou a configurada) e outros discos não são tocados; o que entrar na Lixeira depois desta conferência fica.", Theme.TextDim));
        var title = afterMove ? $"Esvaziar a Lixeira do Mac agora e liberar {Size(total)}?" : $"Esvaziar a Lixeira do Mac ({Size(total)})?";
        return new CleanupConfirm(title, lines, "Esvaziar de vez", scale, danger: true, safeDefault: true, back: "Não");
    }

    /// <summary>While something moves or is erased on the Mac the window stays (closing would cut the answer), and says so.</summary>
    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (_busy && e.CloseReason is not (CloseReason.WindowsShutDown or CloseReason.ApplicationExitCall or CloseReason.TaskManagerClosing))
        {
            e.Cancel = true;
            SayWait();
        }
        base.OnFormClosing(e);
    }

    private void SayWait()
    {
        _statusText = "Aguarde: o Mac ainda está trabalhando. A janela pode ser fechada quando terminar.";
        _statusColor = Theme.Amber;
        _canvas.Invalidate();
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.Escape) { if (_busy) SayWait(); else Close(); return true; }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    // ------------------------------------------------------------------ painting (logical pixels)

    private void PaintCanvas(Graphics g)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        g.ScaleTransform(F, F);
        var label = Theme.Font("mono", 11.5f, FontStyle.Bold);
        var text = Theme.Font("mono", 12.5f);
        using var dim = new SolidBrush(Theme.TextDim);
        using var ink = new SolidBrush(Theme.Text);
        g.DrawString("Lixeira do Mac".ToUpperInvariant(), label, dim, 24, 14);

        // The Trash: how much is in it now.
        var chip = new RectangleF(24, 34, ChipW, 32);
        var full = _trashKb >= 1024 * 1024;
        var accent = _trashKb < 0 ? Theme.TextFaint : full ? Theme.Amber : Theme.TextDim;
        using (var path = Theme.Rounded(chip, 7))
        {
            using (var fill = new SolidBrush(Theme.Skin(Color.FromArgb(18, 22, 38)))) g.FillPath(fill, path);
            using var pen = new Pen(Color.FromArgb(150, accent), 1f);
            g.DrawPath(pen, path);
        }
        var big = Theme.Font("mono", 14f, FontStyle.Bold);
        var small = Theme.Font("mono", 11.5f);
        var amount = _trashKb < 0 ? (_loaded || _readFailed ? "não lida" : "medindo…") : _trashKb == 0 ? "vazia" : Size(_trashKb);
        // The amount and its words share one baseline, the pair centred in the chip.
        var baseline = chip.Y + chip.Height / 2 + Theme.Ascent(big) * 0.36f;
        using (var a = new SolidBrush(_trashKb > 0 ? (full ? Theme.Amber : Theme.Text) : Theme.TextDim))
            g.DrawString(amount, big, a, chip.X + 12, baseline - Theme.Ascent(big));
        if (_trashKb > 0)
            g.DrawString("ocupados na Lixeira", small, dim, chip.X + 12 + Theme.TextWidth(g, amount, big) + 8, baseline - Theme.Ascent(small));

        // Status line, the selection links on its right.
        var statusRight = _all.Visible ? _linksLeft - 16 : W - 24;
        using (var status = new SolidBrush(_statusColor)) CleanupForm.DrawFit(g, _statusText, text, status, new RectangleF(24, ListTop - 26, statusRight - 24, 20));
        CleanupForm.PaintSelectionDot(g, _all, _none, F);

        // The focused line, in full: where it is and why it is suggested.
        var row = _list.Current;
        if (row is not null)
        {
            CleanupForm.DrawFit(g, row.FullPath, Theme.Font("mono", 11.5f), dim, new RectangleF(24, 466, W - 48, 18), fromStart: true, separator: '/');
            using var wrap = new StringFormat { Trimming = StringTrimming.EllipsisWord };
            g.DrawString(row.Why, text, ink, new RectangleF(24, 486, W - 48, 36), wrap);
        }
        else if (_items.Count > 0)
            g.DrawString("Clique numa linha para ver o caminho completo. A caixa do grupo marca o grupo todo;\n\"Selecionar tudo\" (acima, à direita) marca a lista inteira de uma vez.", Theme.Font("mono", 11.5f), dim, 24, 466);

        using (var line = new Pen(Theme.Skin(Color.FromArgb(40, 46, 72)))) g.DrawLine(line, 24, 532, W - 24, 532);
        PaintFooter(g);
    }

    private void PaintFooter(Graphics g)
    {
        var big = Theme.Font("mono", 16f, FontStyle.Bold);
        var text = Theme.Font("mono", 12f);
        using var dim = new SolidBrush(Theme.TextDim);
        using var ink = new SolidBrush(Theme.Text);
        var area = new RectangleF(24, 576, _reveal.Left / F - 24 - 16, 18);
        var chosen = Chosen.ToList();
        var bytes = chosen.Sum(i => i.Bytes);
        g.DrawString(chosen.Count == 0 ? "Nada marcado" : $"{chosen.Count} marcado{(chosen.Count == 1 ? "" : "s")} · {DiskCleanup.Size(bytes)}", big, chosen.Count == 0 ? dim : ink, 24, 548);
        var where = _items.Count == 0 ? "Nada aqui é apagado de vez: o que você marcar vai para a Lixeira do Mac."
            : chosen.Count == 0 ? "Marque o que quer limpar, ou clique em \"Selecionar tudo\"."
            : "Vão para a Lixeira do Mac; o espaço volta ao esvaziar a Lixeira.";
        CleanupForm.DrawFit(g, where, text, dim, area);
    }

    private sealed class Canvas : Panel
    {
        public Canvas() { DoubleBuffered = true; ResizeRedraw = true; }
    }

    // ------------------------------------------------------------------ previews

    /// <summary>
    /// The window at 100% and 150%, from a reading of the Mac (a recorded one, or a live read-only one when
    /// <paramref name="recorded"/> is null). Nothing is moved or erased: no button is clicked.
    /// </summary>
    public static int Preview(string folder, string? recorded)
    {
        Directory.CreateDirectory(folder);
        var output = recorded;
        if (output is null)
        {
            var (ok, live, error) = MacMonitor.RunSshAsync(ListScript, TimeSpan.FromSeconds(60), CancellationToken.None).GetAwaiter().GetResult();
            if (!ok) { File.WriteAllText(Path.Combine(folder, "mac-erro.txt"), error); return 2; }
            output = live;
        }
        try
        {
            foreach (var scale in new[] { 1f, 1.5f })
            {
                ForcedScale = scale;
                var tag = (int)(scale * 100);
                using var form = new MacCleanupForm { StartPosition = FormStartPosition.Manual, Location = new Point(-8000, -8000), ShowInTaskbar = false };
                form.Show();
                form.LoadOutput(output);
                form._list.FocusFirstItem();
                Shoot(form, Path.Combine(folder, $"mac-{tag}.png"));
                form._list.SetAll(true);
                Shoot(form, Path.Combine(folder, $"mac-selecionado-{tag}.png"));
                using (var confirm = MoveConfirm(form.Chosen.ToList(), scale))
                {
                    confirm.StartPosition = FormStartPosition.Manual; confirm.Location = new Point(-8000, -8000); confirm.ShowInTaskbar = false;
                    confirm.Show();
                    Shoot(confirm, Path.Combine(folder, $"mac-confirmar-mover-{tag}.png"));
                }
                var sample = new TrashReading(
                [
                    new("QuotaDesk-limpeza-2026-12-07_185557", 5_557_000), new("Claude.dmg", 400_400), new("QuotaDesk-limpeza-2026-12-08_160311", 251_900),
                    new("app-antigo", 74_700), new("render-testes", 72_700), new(".DS_Store", 8),
                ], 6_356_708, 6, new Dictionary<string, List<TrashEntry>>(StringComparer.Ordinal)
                {
                    ["QuotaDesk-limpeza-2026-12-07_185557"] = [new("1-quadros", 3_700_000), new("2-_render_V", 1_200_000), new("3-_render_v5", 600_000), new("4-http-v2", 57_000)],
                    ["QuotaDesk-limpeza-2026-12-08_160311"] = [new("1-Homebrew", 250_000), new("2-_cacache", 1_900)],
                });
                using (var confirm = TrashConfirm(sample, scale, afterMove: false, new DateTime(2026, 12, 8, 17, 0, 0)))
                {
                    confirm.StartPosition = FormStartPosition.Manual; confirm.Location = new Point(-8000, -8000); confirm.ShowInTaskbar = false;
                    confirm.Show();
                    Shoot(confirm, Path.Combine(folder, $"mac-esvaziar-{tag}.png"));
                }
                form._list.SetAll(false);
                Shoot(form, Path.Combine(folder, $"mac-nada-marcado-{tag}.png"));
                form.Close();
            }
        }
        finally { ForcedScale = null; }
        return 0;

        static void Shoot(Form form, string file)
        {
            for (var i = 0; i < 4; i++) { Application.DoEvents(); Thread.Sleep(30); }
            using var bmp = new Bitmap(form.Width, form.Height);
            form.DrawToBitmap(bmp, new Rectangle(Point.Empty, form.Size));
            bmp.Save(file, ImageFormat.Png);
        }
    }
}
