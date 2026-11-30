#if WITH_CENTRAL
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Web.WebView2.Core;

namespace AIUsageMonitor;

/// <summary>One prompt, skill, video style or instruction card in the Central's Arsenal.</summary>
internal sealed record ArsenalItem(
    string Slug,
    string Tipo,
    string Categoria,
    string Titulo,
    string Resumo,
    string Conteudo,
    string[] Tags,
    int Versao = 1,
    string Origem = "padrao",
    string? Caminho = null,
    string? PreviewUrl = null,
    string? PreviewKind = null,
    string? PreviewTitle = null);

/// <summary>
/// Manages the Arsenal of Prompts, Skills and Instructions inside the Central:
/// - Built-in catalog, in the builds that carry one.
/// - Local skills, prompts and instructions discovered automatically from the user's computer
///   (~/.claude/skills, ~/.gemini/config/skills, ~/.codex/skills, CLAUDE.md, AGENTS.md, and configured workspaces).
/// - Remote catalog synced from Supabase (for Pro supporters) cached in %LOCALAPPDATA%\AIUsageMonitor\arsenal-cache.json.
/// - Optional user custom items in %LOCALAPPDATA%\AIUsageMonitor\arsenal-local.json (never overwritten by sync).
/// </summary>
internal static class CentralArsenal
{
    internal static string? LocalPathOverrideForTests { get; set; }
    private static string CachePath => Path.Combine(ClaudeIntegration.DataDirectory, "arsenal-cache.json");
    private static string LocalPath => LocalPathOverrideForTests ?? Path.Combine(ClaudeIntegration.DataDirectory, "arsenal-local.json");
    private static string CustomDir => Path.Combine(ClaudeIntegration.DataDirectory, "arsenal");

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
    };

    /// <summary>Nothing comes with the app: each person's Arsenal is built from their own computer.</summary>
    internal static readonly ArsenalItem[] BuiltIn = [];

    private static string SyncedMark => Path.Combine(ClaudeIntegration.DataDirectory, "arsenal-sincronizado.txt");
    internal static bool? SyncedForTests { get; set; }
    internal static string? HomeForTests { get; set; }
    /// <summary>The computer is only searched after the person clicks Sincronizar for the first time.</summary>
    internal static bool Synced => SyncedForTests ?? File.Exists(SyncedMark);

    public static IReadOnlyList<ArsenalItem> LoadAll()
    {
        var map = new Dictionary<string, ArsenalItem>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in BuiltIn) map[item.Slug] = item;
        if (Synced) foreach (var item in DiscoverInstalledItems()) map[item.Slug] = item;
        foreach (var item in ReadList(LocalPath, "meu")) map[item.Slug] = item;
        return map.Values
            .OrderBy(i => CategoryRank(i.Categoria))
            .ThenBy(i => i.Categoria, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(i => i.Titulo, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    private static int CategoryRank(string cat) => string.IsNullOrWhiteSpace(cat) ? 1 : 0;

    /// <summary>
    /// Automatically discovers skills, prompts and instructions already installed on the user's machine:
    /// - ~/.claude/skills/*/SKILL.md
    /// - ~/.gemini/config/skills/*/SKILL.md
    /// - ~/.codex/skills/*/SKILL.md
    /// - ~/.claude/CLAUDE.md and ~/.codex/AGENTS.md
    /// - %LOCALAPPDATA%\AIUsageMonitor\arsenal\*.md
    /// - Project instruction/prompt files in configured Central workspace roots.
    /// </summary>
    internal static IReadOnlyList<ArsenalItem> DiscoverInstalledItems()
    {
        var found = new Dictionary<string, ArsenalItem>(StringComparer.OrdinalIgnoreCase);
        var home = HomeForTests ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        TryAddMarkdownInstruction(found, Path.Combine(home, ".gemini", "GEMINI.md"),
            "instrucao-global-gemini", "Instruções & Sistema", "GEMINI.md — Regras Globais do Gemini",
            "Instruções permanentes carregadas pelo Gemini e pelo Antigravity neste computador.");
        foreach (var (folder, kind, label) in new[] { ("agents", "instrucao", "Agentes"), ("commands", "prompt", "Comandos"), ("rules", "instrucao", "Regras") })
            AddFolder(found, Path.Combine(home, ".claude", folder), folder, kind, label);
        AddFolder(found, Path.Combine(home, ".codex", "prompts"), "codex-prompts", "prompt", "Comandos");
        AddFolder(found, Path.Combine(home, ".codex", "agents"), "codex-agents", "instrucao", "Agentes");

        // 1. Global agent instruction files (CLAUDE.md / AGENTS.md)
        TryAddMarkdownInstruction(found, Path.Combine(home, ".claude", "CLAUDE.md"),
            "instrucao-global-claude-md", "Instruções & Sistema", "CLAUDE.md — Regras Globais do Claude Code",
            "Instruções permanentes carregadas pelo Claude Code em todas as conversas deste computador.");
        TryAddMarkdownInstruction(found, Path.Combine(home, ".codex", "AGENTS.md"),
            "instrucao-global-codex-agents", "Instruções & Sistema", "AGENTS.md — Regras Globais do Codex",
            "Instruções permanentes carregadas pelo Codex em todas as conversas deste computador.");

        // 2. Installed skills across Claude Code, Antigravity/Gemini and Codex
        var skillRoots = new[]
        {
            Path.Combine(home, ".claude", "skills"),
            Path.Combine(home, ".gemini", "config", "skills"),
            Path.Combine(home, ".codex", "skills"),
        };
        foreach (var root in skillRoots)
        {
            if (!Directory.Exists(root)) continue;
            try
            {
                foreach (var dir in Directory.EnumerateDirectories(root))
                {
                    var slug = Path.GetFileName(dir);
                    if (string.IsNullOrWhiteSpace(slug) || slug.StartsWith('.') || string.Equals(slug, "synced", StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (found.ContainsKey(slug)) continue;
                    var skillFile = Path.Combine(dir, "SKILL.md");
                    if (!File.Exists(skillFile)) continue;
                    if (ParseSkillFile(slug, skillFile) is { } item)
                        found[slug] = item;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }

        // 3. User's drop-in markdown folder (%LOCALAPPDATA%\AIUsageMonitor\arsenal\*.md)
        if (Directory.Exists(CustomDir))
        {
            try
            {
                foreach (var md in Directory.EnumerateFiles(CustomDir, "*.md"))
                {
                    var slug = "local-" + Path.GetFileNameWithoutExtension(md).ToLowerInvariant();
                    if (!found.ContainsKey(slug) && ParseGenericMarkdown(slug, md, "Pessoal", "meu") is { } item)
                        found[slug] = item;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }

        // 4. Workspace instructions & prompts from configured project directories in CentralSettings
        try
        {
            var settings = CentralSettings.Load();
            var roots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            roots.UnionWith(KnownProjects(home));
            foreach (var cwd in new[] { settings.ClaudeCwd, settings.CodexCwd, settings.MesaCwd })
            {
                if (string.IsNullOrWhiteSpace(cwd) || !Directory.Exists(cwd)) continue;
                roots.Add(cwd);
                if (Directory.GetParent(cwd) is { Exists: true } parent) roots.Add(parent.FullName);
            }
            foreach (var r in roots)
            {
                AddProject(found, r);
                foreach (var pattern in new[] { "AGENTS*.md", "CLAUDE.md", "GEMINI.md" })
                {
                    IEnumerable<string> files;
                    try { files = Directory.EnumerateFiles(r, pattern, SearchOption.TopDirectoryOnly); }
                    catch (Exception) { continue; }
                    foreach (var file in files)
                    {
                        var baseName = Path.GetFileNameWithoutExtension(file);
                        var slug = "doc-" + Slugify(Path.GetFileName(r.TrimEnd('\\'))) + "-" + Slugify(baseName);
                        if (found.ContainsKey(slug)) continue;
                        var isPrompt = baseName.StartsWith("PROMPT", StringComparison.OrdinalIgnoreCase);
                        if (ParseGenericMarkdown(slug, file, isPrompt ? "Mesa de Equipe" : "Instruções & Sistema", "instalado", isPrompt ? "prompt" : "instrucao") is { } item)
                            found[slug] = item;
                    }
                }

            }
        }
        catch (Exception) { }

        return found.Values.ToList();
    }

    private static void TryAddMarkdownInstruction(IDictionary<string, ArsenalItem> map, string path, string slug, string category, string title, string summary)
    {
        try
        {
            if (!File.Exists(path)) return;
            var content = File.ReadAllText(path, Encoding.UTF8).Trim();
            if (content.Length == 0) return;
            map[slug] = new ArsenalItem(slug, "instrucao", category, title, summary, content, ["instrucao", "global", "regras"], 1, "instalado", path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static ArsenalItem? ParseSkillFile(string slug, string path)
    {
        try
        {
            var raw = File.ReadAllText(path, Encoding.UTF8);
            if (string.IsNullOrWhiteSpace(raw)) return null;
            var (frontName, frontDesc, body) = SplitFrontmatter(raw);
            var heading = ExtractFirstHeading(body);
            var title = !string.IsNullOrWhiteSpace(heading) && !string.Equals(heading, slug, StringComparison.OrdinalIgnoreCase)
                ? heading
                : HumanizeSlug(!string.IsNullOrWhiteSpace(frontName) ? frontName : slug);
            var summary = !string.IsNullOrWhiteSpace(frontDesc)
                ? frontDesc
                : ExtractFirstParagraph(body);
            if (summary.Length > 210) summary = summary[..207] + "…";
            var (tipo, categoria, tags) = ClassifySkill(slug, title, summary);
            return new ArsenalItem(slug, tipo, categoria, title, summary, raw.Trim(), tags, 1, "instalado", path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    private static ArsenalItem? ParseGenericMarkdown(string slug, string path, string defaultCategory, string origem, string defaultTipo = "instrucao")
    {
        try
        {
            var raw = File.ReadAllText(path, Encoding.UTF8).Trim();
            if (raw.Length < 20) return null;
            var (_, frontDesc, body) = SplitFrontmatter(raw);
            var heading = ExtractFirstHeading(body);
            var fileName = Path.GetFileNameWithoutExtension(path);
            var title = !string.IsNullOrWhiteSpace(heading) && heading.Length <= 75 ? heading : fileName;
            var summary = !string.IsNullOrWhiteSpace(frontDesc) ? frontDesc : ExtractFirstParagraph(body);
            if (summary.Length == 0) summary = $"Arquivo local: {Path.GetFileName(path)}";
            if (summary.Length > 210) summary = summary[..207] + "…";
            var tags = new[] { defaultTipo, Slugify(defaultCategory).Split('-')[0], "local" };
            return new ArsenalItem(slug, defaultTipo, defaultCategory, title, summary, raw, tags, 1, origem, path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    internal static (string Name, string Description, string Body) SplitFrontmatter(string raw)
    {
        var text = raw.TrimStart('\uFEFF', ' ', '\t', '\r', '\n');
        if (!text.StartsWith("---", StringComparison.Ordinal)) return ("", "", text);
        var end = text.IndexOf("\n---", 3, StringComparison.Ordinal);
        if (end < 0) return ("", "", text);
        var yaml = text[3..end];
        var body = text[(end + 4)..].TrimStart('\r', '\n');
        var name = "";
        var desc = "";
        var lines = yaml.Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var trimmed = lines[i].Trim();
            if (trimmed.StartsWith("name:", StringComparison.OrdinalIgnoreCase))
                name = trimmed[5..].Trim().Trim('"', '\'');
            else if (trimmed.StartsWith("description:", StringComparison.OrdinalIgnoreCase))
            {
                desc = trimmed[12..].Trim().Trim('"', '\'');
                if (desc is not ("|" or "|-" or "|+" or ">" or ">-" or ">+")) continue;
                // A YAML block: the text is in the indented lines below the mark.
                var block = new List<string>();
                for (; i + 1 < lines.Length && (lines[i + 1].Trim().Length == 0 || lines[i + 1][0] is ' ' or '\t'); i++)
                    if (lines[i + 1].Trim() is { Length: > 0 } part) block.Add(part);
                desc = string.Join(' ', block).Replace("**", "");
            }
        }
        return (name, desc, body);
    }

    private static string ExtractFirstHeading(string markdown)
    {
        foreach (var line in markdown.Split('\n'))
        {
            var t = line.Trim();
            if (t.StartsWith("# ", StringComparison.Ordinal))
                return t[2..].Trim();
        }
        return "";
    }

    private static string ExtractFirstParagraph(string markdown)
    {
        foreach (var rawLine in markdown.Split('\n'))
        {
            var t = rawLine.Trim();
            if (t.Length < 12 || t.StartsWith('#') || t.StartsWith("```") || t.StartsWith("---") || t.StartsWith('|'))
                continue;
            t = Regex.Replace(t, @"\[([^\]]+)\]\([^\)]+\)", "$1");
            t = t.Replace("**", "").Replace("`", "");
            return t;
        }
        return "";
    }

    private static string HumanizeSlug(string slug)
    {
        var text = slug.Replace('-', ' ').Replace('_', ' ').Trim();
        return text.Length == 0 ? slug : char.ToUpper(text[0], CultureInfo.CurrentCulture) + text[1..];
    }

    private static (string Tipo, string Categoria, string[] Tags) ClassifySkill(string slug, string title, string summary) => ("skill", "Skills", ["skill", slug]);

    /// <summary>The .md files of one folder of the person's own agents, commands or rules.</summary>
    private static void AddFolder(IDictionary<string, ArsenalItem> found, string folder, string prefix, string kind, string category)
    {
        if (!Directory.Exists(folder)) return;
        try
        {
            foreach (var file in Directory.EnumerateFiles(folder, "*.md"))
                if (ParseGenericMarkdown(prefix + "-" + Slugify(Path.GetFileNameWithoutExtension(file)), file, category, "instalado", kind) is { } item) found.TryAdd(item.Slug, item);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>What one of the person's projects keeps for its AIs: skills, agents, commands and rules.</summary>
    private static void AddProject(IDictionary<string, ArsenalItem> found, string root)
    {
        var name = Slugify(Path.GetFileName(root.TrimEnd('\\')));
        foreach (var tool in new[] { ".claude", ".codex", ".agents" })
        {
            var skills = Path.Combine(root, tool, "skills");
            try
            {
                if (Directory.Exists(skills))
                    foreach (var dir in Directory.EnumerateDirectories(skills))
                        if (File.Exists(Path.Combine(dir, "SKILL.md")) && !found.ContainsKey(Path.GetFileName(dir)) && ParseSkillFile(Path.GetFileName(dir), Path.Combine(dir, "SKILL.md")) is { } item)
                            found[item.Slug] = item;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            foreach (var (folder, kind, label) in new[] { ("agents", "instrucao", "Agentes"), ("commands", "prompt", "Comandos"), ("rules", "instrucao", "Regras") })
                AddFolder(found, Path.Combine(root, tool, folder), name + "-" + folder, kind, label);
        }
    }

    /// <summary>The project folders Claude and Codex already know on this computer (only their paths are read).</summary>
    private static IEnumerable<string> KnownProjects(string home)
    {
        var list = new List<string>();
        try
        {
            if (JsonNode.Parse(File.ReadAllText(Path.Combine(home, ".claude.json")))?["projects"] is JsonObject projects)
                list.AddRange(projects.Select(p => p.Key.Replace('/', '\\')));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException) { }
        try
        {
            foreach (Match m in Regex.Matches(File.ReadAllText(Path.Combine(home, ".codex", "config.toml")), @"^\[projects\.(?:'([^']+)'|""([^""]+)"")\]", RegexOptions.Multiline))
                list.Add(m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value.Replace(@"\\", @"\"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return list.Where(p => p.Length > 3 && p[1] == ':' && Path.IsPathRooted(p) && Directory.Exists(p) && !p.TrimEnd('\\').Equals(home, StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(300);
    }

    private static string Slugify(string text)
    {
        var normalized = text.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(normalized.Length);
        var dash = false;
        foreach (var ch in normalized)
        {
            var cat = CharUnicodeInfo.GetUnicodeCategory(ch);
            if (cat == UnicodeCategory.NonSpacingMark) continue;
            if (char.IsLetterOrDigit(ch))
            {
                sb.Append(char.ToLowerInvariant(ch));
                dash = false;
            }
            else if (!dash && sb.Length > 0)
            {
                sb.Append('-');
                dash = true;
            }
        }
        return sb.ToString().Trim('-');
    }

    // The local catalog is written with the lowercase keys ReadList looks for.
    private static readonly JsonSerializerOptions LocalOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };
    private static readonly object LocalLock = new();

    /// <summary>
    /// Adds an item to arsenal-local.json and returns the slug it got: a slug already in use gets "-2", "-3"…
    ///. the file is edited in place, never rebuilt from a failed read: if it exists but cannot
    /// be read or is not a valid catalog, nothing is written, the file stays as it is (a copy is kept next to it when it
    /// is invalid) and an IOException with a clear message is thrown. Entries the reader skips are kept as they are.
    /// Runs off the UI thread; calls are serialized.
    /// </summary>
    public static string SaveLocalItem(ArsenalItem item)
    {
        lock (LocalLock)
        {
            var localFile = LocalPath;
            var dir = Path.GetDirectoryName(localFile) ?? ClaudeIntegration.DataDirectory;
            Directory.CreateDirectory(dir);
            JsonNode root;
            JsonArray list;
            string? raw = null;
            var missing = false;
            try { raw = File.ReadAllText(localFile); }
            catch (FileNotFoundException) { missing = true; }
            catch (DirectoryNotFoundException) { missing = true; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new IOException($"o seu Arsenal local ({localFile}) não pôde ser lido agora ({ex.Message}). Nada foi gravado e o arquivo foi mantido; feche outro programa que esteja com ele aberto e tente de novo.", ex);
            }

            if (missing)
            {
                // (item 23): only explicit FileNotFoundException/missing path creates a new catalog.
                list = new JsonArray();
                root = new JsonObject { ["itens"] = list };
            }
            else
            {
                // (item 23): an existing empty file is NOT treated as an empty new catalog — preserve original and refuse.
                JsonNode? parsed = null;
                if (!string.IsNullOrWhiteSpace(raw))
                {
                    try { parsed = JsonNode.Parse(raw); }
                    catch (JsonException) { }
                }
                var obj = parsed as JsonObject;
                var found = parsed as JsonArray
                    ?? (obj?["itens"] as JsonArray)
                    ?? (obj?["Itens"] as JsonArray);
                if (parsed is null || found is null)
                {
                    var backup = Path.Combine(dir, "arsenal-local.ilegivel-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + ".json");
                    string kept;
                    try { File.Copy(localFile, backup, overwrite: false); kept = " Cópia de segurança: " + backup + "."; }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { kept = ""; }
                    var why = string.IsNullOrWhiteSpace(raw) ? "está vazio" : "não é um catálogo válido";
                    throw new IOException($"o seu Arsenal local ({localFile}) {why}. Nada foi gravado e o arquivo foi mantido como está.{kept} Corrija ou tire o arquivo da pasta e tente de novo.");
                }
                root = parsed;
                list = found;
            }

            static string? SlugOf(JsonNode? node) =>
                node is JsonObject o && (o["slug"] ?? o["Slug"]) is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
            var taken = LoadAll().Select(i => i.Slug).Concat(list.Select(SlugOf).OfType<string>()).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var slug = item.Slug;
            for (var n = 2; taken.Contains(slug); n++) slug = item.Slug + "-" + n;
            // Preserve existing key casing if existing objects use PascalCase (e.g. legacy catalog).
            var pascal = list.OfType<JsonObject>().Any(o => o.ContainsKey("Slug") || o.ContainsKey("Titulo"));
            var entryNode = JsonSerializer.SerializeToNode(item with { Slug = slug, Origem = "meu" }, pascal ? JsonOpts : LocalOpts);
            list.Add(entryNode);

            var temp = localFile + "." + Environment.ProcessId + ".tmp";
            File.WriteAllText(temp, root.ToJsonString(LocalOpts));
            File.Move(temp, localFile, overwrite: true);
            return slug;
        }
    }

    /// <summary>Reloads the catalog and, in the paid editions, refreshes the cloud cache. Ok is false when the cloud
    /// part failed: the previous cache stays on disk and the status says why.</summary>
    public static async Task<(IReadOnlyList<ArsenalItem> Items, string Status, bool Ok)> SyncAsync()
    {
#if PRO || SALE
        var (json, err) = await License.FetchArsenalAsync().ConfigureAwait(false);
        if (json is { Length: > 0 })
        {
            try
            {
                // Only a catalog that parses replaces the cache; a broken answer keeps the last good one.
                using (JsonDocument.Parse(json)) { }
                Directory.CreateDirectory(ClaudeIntegration.DataDirectory);
                var temp = CachePath + "." + Environment.ProcessId + ".tmp";
                File.WriteAllText(temp, json);
                File.Move(temp, CachePath, overwrite: true);
                var all = LoadAll();
                return (all, $"Sincronizado com a nuvem ({all.Count} itens ativos).", true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                return (LoadAll(), "Nuvem não atualizada (cópia anterior mantida): " + ex.Message, false);
            }
        }
        var fallback = LoadAll();
        var reason = (string.IsNullOrWhiteSpace(err) ? "a nuvem não respondeu" : err.Trim()).TrimEnd('.') + ".";
        return (fallback, $"Nuvem não atualizada: {reason} Mostrando {fallback.Count} itens locais e do catálogo padrão.", false);
#else
        await Task.CompletedTask;
        try { Directory.CreateDirectory(ClaudeIntegration.DataDirectory); if (SyncedForTests is null) File.WriteAllText(SyncedMark, "1"); else SyncedForTests = true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return (LoadAll(), "Não deu para sincronizar: " + ex.Message, false); }
        var all = LoadAll();
        return (all, $"Catálogo atualizado: {all.Count} prompts, skills e instruções prontos.", true);
#endif
    }

    internal static string ExportPath(ArsenalItem item, string folder)
    {
        var safe = new string(item.Slug.Select(ch => char.IsLetterOrDigit(ch) || ch is '-' or '_' ? ch : '-').ToArray()).Trim('-');
        if (safe.Length == 0) safe = "arsenal-item";
        return Path.Combine(folder, safe + ".md");
    }

    public static string SaveToFolder(ArsenalItem item, string folder)
    {
        var path = ExportPath(item, folder);
        var header = $"---\ntitulo: {item.Titulo}\ntipo: {item.Tipo}\ncategoria: {item.Categoria}\n---\n\n";
        File.WriteAllText(path, header + item.Conteudo);
        return path;
    }

    /// <summary>Same as the page's stripYamlFrontmatter: the text after a leading YAML block, or the raw text.</summary>
    internal static string StripFrontmatter(string raw)
    {
        var t = (raw ?? "").TrimStart();
        if (!t.StartsWith("---", StringComparison.Ordinal)) return raw ?? "";
        var end = t.IndexOf("\n---", 3, StringComparison.Ordinal);
        return end >= 0 ? t[(end + 4)..].TrimStart() : raw ?? "";
    }

    internal static bool IsSkillLike(ArsenalItem item) => item.Tipo is "skill" or "video";

    /// <summary>
    /// The text the Arsenal hands to a chat or the clipboard, built here from the catalog instead of taken from the page:
    /// "full" is the content without frontmatter, "short" the /skill command (skills and video styles only),
    /// "pilot" the request for a 10 s pilot (video styles only) and "slug" the identifier. Null means not allowed.
    /// </summary>
    internal static string? BuildPayload(ArsenalItem item, string mode) => mode switch
    {
        "full" => StripFrontmatter(item.Conteudo),
        "short" when IsSkillLike(item) =>
            $"Use a skill /{item.Slug} ({item.Titulo}){(item.Resumo.Length > 0 ? " — " + item.Resumo : "")}\n\nPedido: ",
        "pilot" when item.Tipo == "video" =>
            $"Use a skill /{item.Slug} ({item.Titulo}) para gerar uma prévia piloto curta de 10 segundos demonstrando fielmente a estética deste estilo e salve em Sistema\\{item.Slug}\\piloto-10s.mp4.",
        "slug" => IsSkillLike(item) ? "/" + item.Slug : item.Slug,
        _ => null,
    };

    private static IReadOnlyList<ArsenalItem> ReadList(string path, string origem)
    {
        try
        {
            if (!File.Exists(path)) return [];
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            var arr = doc.RootElement.ValueKind == JsonValueKind.Array
                ? doc.RootElement
                : doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("itens", out var itens) && itens.ValueKind == JsonValueKind.Array
                    ? itens
                    : default;
            if (arr.ValueKind != JsonValueKind.Array) return [];
            var result = new List<ArsenalItem>();
            // Older builds wrote "Slug", "Titulo"… (no naming policy): both spellings are read.
            static bool Get(JsonElement el, string name, out JsonElement value) =>
                el.TryGetProperty(name, out value) || el.TryGetProperty(char.ToUpperInvariant(name[0]) + name[1..], out value);
            static string Text(JsonElement el, string name, string fallback) =>
                Get(el, name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? fallback : fallback;
            foreach (var el in arr.EnumerateArray())
            {
                if (el.ValueKind != JsonValueKind.Object) continue;
                var slug = Text(el, "slug", "");
                var titulo = Text(el, "titulo", "");
                var conteudo = Text(el, "conteudo", "");
                if (slug.Length == 0 || titulo.Length == 0 || conteudo.Length == 0) continue;
                var tipo = Text(el, "tipo", "prompt");
                var cat = Text(el, "categoria", "Geral");
                var resumo = Text(el, "resumo", "");
                var tags = Get(el, "tags", out var tg) && tg.ValueKind == JsonValueKind.Array
                    ? tg.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString() ?? "").Where(x => x.Length > 0).ToArray()
                    : Array.Empty<string>();
                var ver = Get(el, "versao", out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var vi) ? vi : 1;
                result.Add(new ArsenalItem(slug, tipo, cat, titulo, resumo, conteudo, tags, ver, origem));
            }
            return result;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return []; }
    }
}

internal sealed partial class CentralForm
{
    private void ConfigureArsenal(CentralTab tab, CoreWebView2 core)
    {
        core.Settings.AreDevToolsEnabled = false;
        core.Settings.IsZoomControlEnabled = false;
        core.Settings.AreBrowserAcceleratorKeysEnabled = false;
        core.Settings.AreDefaultContextMenusEnabled = true;
        core.SetVirtualHostNameToFolderMapping("central.quotadesk", AppContext.BaseDirectory, CoreWebView2HostResourceAccessKind.Allow);
        CentralSkin.Watch(core);
        core.NewWindowRequested += (_, e) => { e.Handled = true; if (Web(e.Uri)) AddTab(e.Uri); };
        core.NavigationStarting += (_, e) => { if (!e.Uri.StartsWith("https://central.quotadesk/", StringComparison.Ordinal)) { e.Cancel = true; if (Web(e.Uri)) AddTab(e.Uri); } };
        core.WebMessageReceived += (_, e) =>
        {
            if (e.Source != "https://central.quotadesk/central/arsenal.html") return;
            OnArsenalMessage(tab, e.WebMessageAsJson);
        };
        core.Navigate("https://central.quotadesk/central/arsenal.html");
    }

    // the page only names an item (slug) and an action; the text, path and file always come from the
    // catalog this form last sent, and only for the item the page says it is showing.
    private readonly Dictionary<string, ArsenalItem> _arsenalItems = new(StringComparer.OrdinalIgnoreCase);
    // each item carries a revision (hash of everything the page shows). The page says which slug AND which
    // revision it drew, and every action repeats both; a catalog that changed in between refuses the action.
    private readonly Dictionary<string, string> _arsenalRevs = new(StringComparer.OrdinalIgnoreCase);
    private string? _arsenalShownSlug;
    private string? _arsenalShownRev;
    // Newer catalogs win and operations chain monotonically on a single worker queue.
    private int _arsenalLoadSeq;
    private Task _arsenalWork = Task.CompletedTask;

    private void EnqueueArsenalWork(Func<Task> work)
    {
        var prev = _arsenalWork;
        _arsenalWork = Task.Run(async () =>
        {
            try { await prev.ConfigureAwait(false); }
            catch (Exception) { }
            await work().ConfigureAwait(false);
        });
    }
    private static readonly string[] ArsenalTargets = ["claude", "codex", "mesa"];
    private const string ArsenalRefused = "Ação recusada: o item não é o que está aberto no Arsenal.";
    private const string ArsenalChanged = "O item mudou; abra de novo.";

    private sealed record ArsenalBatch(IReadOnlyList<ArsenalItem> Items, IReadOnlyDictionary<string, string> Revs, string WireJson);
    private sealed record ArsenalLogos(string Claude, string Codex);
    private ArsenalLogos? _arsenalLogos;

    private ArsenalLogos EnsureArsenalLogos() =>
        _arsenalLogos ??= new(LogoUrl("claude-logo.png"), LogoUrl("codex-logo.png"));

    /// <summary>Hashes every item and serializes the WebView2 payload off the UI thread.</summary>
    private static ArsenalBatch PrepareArsenal(IReadOnlyList<ArsenalItem> items, string status, ArsenalLogos logos)
    {
        var revs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in items) revs[item.Slug] = ArsenalRevision(item);
        var wireJson = JsonSerializer.Serialize(new
        {
            t = "items",
            status,
            logos = new { claude = logos.Claude, codex = logos.Codex },
            items = items.Select(i => new
            {
                slug = i.Slug,
                rev = revs.GetValueOrDefault(i.Slug, ""),
                tipo = i.Tipo,
                categoria = i.Categoria,
                titulo = i.Titulo,
                resumo = i.Resumo,
                conteudo = i.Conteudo,
                tags = i.Tags,
                versao = i.Versao,
                origem = i.Origem,
                caminho = i.Caminho,
                previewUrl = i.PreviewUrl,
                previewKind = i.PreviewKind,
                previewTitle = i.PreviewTitle,
            }).ToArray(),
        }, ResponseFile.Wire);
        return new ArsenalBatch(items, revs, wireJson);
    }

    private static string ArsenalRevision(ArsenalItem i)
    {
        var text = string.Join('\u001f', i.Slug, i.Tipo, i.Categoria, i.Titulo, i.Resumo, i.Conteudo, string.Join('\u001e', i.Tags),
            i.Versao.ToString(CultureInfo.InvariantCulture), i.Origem, i.Caminho ?? "", i.PreviewUrl ?? "", i.PreviewKind ?? "", i.PreviewTitle ?? "");
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(text)), 0, 12);
    }

    /// <summary>The item the page says it is showing, only if slug and revision match what this form last sent.</summary>
    private ArsenalItem? ShownArsenalItem(string? slug, string? rev, out string refusal)
    {
        refusal = ArsenalRefused;
        if (slug is not { Length: > 0 } || !string.Equals(slug, _arsenalShownSlug, StringComparison.OrdinalIgnoreCase) ||
            !_arsenalItems.TryGetValue(slug, out var item)) return null;
        var now = _arsenalRevs.GetValueOrDefault(slug);
        if (rev is not { Length: > 0 } || now is null || !string.Equals(rev, now, StringComparison.Ordinal) ||
            !string.Equals(rev, _arsenalShownRev, StringComparison.Ordinal))
        {
            refusal = ArsenalChanged;
            return null;
        }
        return item;
    }

    private static string TargetName(string id) => id switch { "codex" => "Codex", "mesa" => "Mesa", _ => "Claude" };

    private void OnArsenalMessage(CentralTab tab, string raw)
    {
        string? op = null, req = null;
        void Reply(bool ok, string text, string? slug = null) =>
            Post(tab, new { t = "result", op, req, ok, text, slug });
        try
        {
            using var doc = JsonDocument.Parse(raw);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return;
            string? Str(string name) => root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            op = Str("t");
            req = Str("req");
            if (req is { Length: > 40 }) req = null;
            switch (op)
            {
                case "ready":
                {
                    tab.PageReady = true;
                    // The catalog, hashing and wire JSON are prepared off the UI thread.
                    var seq = Interlocked.Increment(ref _arsenalLoadSeq);
                    var logos = EnsureArsenalLogos();
                    EnqueueArsenalWork(() =>
                    {
                        ArsenalBatch? batch = null;
                        try
                        {
                            if (seq == Volatile.Read(ref _arsenalLoadSeq))
                            {
                                var loaded = CentralArsenal.LoadAll();
                                batch = PrepareArsenal(loaded, $"{loaded.Count} itens carregados (skills instaladas, instruções e catálogo QuotaDesk).", logos);
                            }
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
                        {
                            ErrorLog.Write("Central: arsenal load", ex);
                        }
                        if (IsDisposed || !IsHandleCreated) return Task.CompletedTask;
                        try
                        {
                            BeginInvoke(() =>
                            {
                                if (IsDisposed || seq != Volatile.Read(ref _arsenalLoadSeq)) return;
                                if (batch is null) Post(tab, new { t = "status", text = "Não deu para ler o Arsenal agora. Use Sincronizar para tentar de novo." });
                                else PublishPreparedArsenal(tab, batch);
                            });
                        }
                        catch (InvalidOperationException) { }
                        return Task.CompletedTask;
                    });
                    break;
                }
                case "show":
                {
                    var slug = Str("slug");
                    var rev = Str("rev");
                    var known = slug is { Length: > 0 } && _arsenalItems.ContainsKey(slug);
                    _arsenalShownSlug = known ? slug : null;
                    _arsenalShownRev = known ? rev : null;
                    break;
                }
                case "sync":
                {
                    var seq = Interlocked.Increment(ref _arsenalLoadSeq);
                    var logos = EnsureArsenalLogos();
                    EnqueueArsenalWork(async () =>
                    {
                        ArsenalBatch? batch = null;
                        string status;
                        var ok = false;
                        try
                        {
                            (var items, status, ok) = await CentralArsenal.SyncAsync().ConfigureAwait(false);
                            if (seq == Volatile.Read(ref _arsenalLoadSeq))
                                batch = PrepareArsenal(items, status, logos);
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or HttpRequestException or TaskCanceledException)
                        {
                            ErrorLog.Write("Central: arsenal sync", ex);
                            status = "Não deu para atualizar o catálogo: " + ex.Message;
                        }
                        if (IsDisposed || !IsHandleCreated) return;
                        try
                        {
                            BeginInvoke(() =>
                            {
                                if (IsDisposed) return;
                                if (batch is not null && seq == Volatile.Read(ref _arsenalLoadSeq)) PublishPreparedArsenal(tab, batch);
                                Reply(ok, status);
                            });
                        }
                        catch (InvalidOperationException) { }
                    });
                    break;
                }
                case "add":
                {
                    var titulo = Str("titulo")?.Trim() ?? "";
                    var conteudo = Str("conteudo")?.Trim() ?? "";
                    if (titulo.Length == 0 || conteudo.Length == 0) { Reply(false, "Preencha o título e o conteúdo."); break; }
                    if (titulo.Length > 200 || conteudo.Length > 500_000) { Reply(false, "Título ou conteúdo grande demais."); break; }
                    var tipo = Str("tipo") is "skill" or "instrucao" or "video" ? Str("tipo")! : "prompt";
                    var cat = Str("categoria")?.Trim();
                    if (string.IsNullOrEmpty(cat)) cat = "Pessoal";
                    if (cat.Length > 80) cat = cat[..80];
                    var resumo = Str("resumo")?.Trim() ?? "";
                    if (resumo.Length > 400) resumo = resumo[..400];
                    var slug = "meu-" + new string(titulo.ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) ? c : '-').ToArray()).Trim('-');
                    if (slug.Length < 6) slug = "meu-" + Guid.NewGuid().ToString("N")[..8];
                    // A new item never replaces an older one with the same title: SaveLocalItem adds "-2", "-3"….
                    // (item 24): chained worker queue serializes disk write -> LoadAll -> wire prep off UI; Reply(req) preserved.
                    var draft = new ArsenalItem(slug, tipo, cat, titulo, resumo, conteudo, ["meu"], 1, "meu");
                    var seq = Interlocked.Increment(ref _arsenalLoadSeq);
                    var logos = EnsureArsenalLogos();
                    EnqueueArsenalWork(() =>
                    {
                        ArsenalBatch? batch = null;
                        string? saved = null, error = null;
                        try
                        {
                            saved = CentralArsenal.SaveLocalItem(draft);
                            if (seq == Volatile.Read(ref _arsenalLoadSeq))
                            {
                                var loaded = CentralArsenal.LoadAll();
                                batch = PrepareArsenal(loaded, $"Item \"{titulo}\" salvo no seu Arsenal local ({loaded.Count} itens).", logos);
                            }
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
                        {
                            ErrorLog.Write("Central: arsenal add", ex);
                            error = saved is null ? "Não salvou: " + ex.Message : "Salvo, mas a lista não recarregou: " + ex.Message;
                        }
                        if (IsDisposed || !IsHandleCreated) return Task.CompletedTask;
                        try
                        {
                            BeginInvoke(() =>
                            {
                                if (IsDisposed) return;
                                if (batch is not null && seq == Volatile.Read(ref _arsenalLoadSeq)) PublishPreparedArsenal(tab, batch);
                                if (error is not null) Reply(saved is not null, error, saved);
                                else Reply(true, $"Salvo no seu Arsenal: {titulo}", saved);
                            });
                        }
                        catch (InvalidOperationException) { }
                        return Task.CompletedTask;
                    });
                    break;
                }
                case "use":
                {
                    var target = Str("target") ?? "";
                    var item = ShownArsenalItem(Str("slug"), Str("rev"), out var refusal);
                    var text = item is null ? null : CentralArsenal.BuildPayload(item, Str("mode") ?? "full");
                    if (!ArsenalTargets.Contains(target) || item is null || text is not { Length: > 0 })
                    {
                        Reply(false, refusal);
                        break;
                    }
                    var error = InsertPromptIntoTab(target, text);
                    Reply(error is null, error ?? $"Inserido no rascunho do {TargetName(target)}. Revise e envie por lá.", item.Slug);
                    break;
                }
                case "copy":
                {
                    var item = ShownArsenalItem(Str("slug"), Str("rev"), out var refusal);
                    var text = item is null ? null : CentralArsenal.BuildPayload(item, Str("mode") ?? "full");
                    if (item is null || text is not { Length: > 0 }) { Reply(false, refusal); break; }
                    try
                    {
                        Clipboard.SetDataObject(text, true, 5, 100);
                        Reply(true, "Copiado para a área de transferência.", item.Slug);
                    }
                    catch (Exception ex) when (ex is System.Runtime.InteropServices.ExternalException or ThreadStateException or ArgumentException)
                    {
                        Reply(false, "Não copiou: a área de transferência está ocupada por outro programa.", item.Slug);
                    }
                    break;
                }
                case "reveal":
                {
                    var item = ShownArsenalItem(Str("slug"), Str("rev"), out var refusal);
                    var path = item?.Caminho;
                    if (item is null || path is not { Length: > 0 }) { Reply(false, refusal); break; }
                    if (!File.Exists(path)) { Reply(false, "O arquivo não está mais nesse lugar: " + path, item.Slug); break; }
                    try
                    {
                        Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { "/select," + Path.GetFullPath(path) } })?.Dispose();
                        Reply(true, "Arquivo mostrado no Explorador.", item.Slug);
                    }
                    catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
                    {
                        Reply(false, "Não abriu o Explorador: " + ex.Message, item.Slug);
                    }
                    break;
                }
                case "export":
                {
                    var item = ShownArsenalItem(Str("slug"), Str("rev"), out var refusal);
                    if (item is null) { Reply(false, refusal); break; }
                    using var picker = new FolderBrowserDialog { Description = $"Escolha a pasta para salvar {item.Slug}.md", UseDescriptionForTitle = true };
                    if (picker.ShowDialog(this) != DialogResult.OK || !Directory.Exists(picker.SelectedPath)) { Reply(false, "Exportação cancelada.", item.Slug); break; }
                    var target = CentralArsenal.ExportPath(item, picker.SelectedPath);
                    if (File.Exists(target) && MessageBox.Show(this, $"Já existe {Path.GetFileName(target)} nessa pasta.\n\nSubstituir o arquivo?",
                            "Exportar .md", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                    {
                        Reply(false, "Exportação cancelada: o arquivo existente foi mantido.", item.Slug);
                        break;
                    }
                    try
                    {
                        var savedPath = CentralArsenal.SaveToFolder(item, picker.SelectedPath);
                        Reply(true, "Salvo em " + savedPath, item.Slug);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        Reply(false, "Não salvou o .md: " + ex.Message, item.Slug);
                    }
                    break;
                }
            }
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            ErrorLog.Write("Central: arsenal", ex);
            if (op is not null) Reply(false, "Algo deu errado: " + ex.Message);
        }
    }

    private void PublishPreparedArsenal(CentralTab tab, ArsenalBatch batch)
    {
        var items = batch.Items;
        _arsenalItems.Clear();
        _arsenalRevs.Clear();
        foreach (var item in items) _arsenalItems[item.Slug] = item;
        foreach (var (slug, rev) in batch.Revs) _arsenalRevs[slug] = rev;
        if (_arsenalShownSlug is not null && !_arsenalItems.ContainsKey(_arsenalShownSlug)) { _arsenalShownSlug = null; _arsenalShownRev = null; }
        if (!tab.Gone && tab.View?.CoreWebView2 is { } core) core.PostWebMessageAsJson(batch.WireJson);
    }

    /// <summary>Puts the text in the chosen chat's draft (it is not sent). Returns null when done, or why it could not.</summary>
    private string? InsertPromptIntoTab(string targetId, string text)
    {
        Select(targetId);
        var dest = _tabs.FirstOrDefault(t => t.Id == targetId);
        if (dest is null || !dest.IsChat) return $"A aba do {TargetName(targetId)} não está disponível nesta Central.";
        if (dest.PageReady) Post(dest, new { t = "insert", text });
        else dest.PendingInsert = text;
        return null;
    }
}
#endif
