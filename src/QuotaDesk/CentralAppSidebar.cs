using System.Text.Json;

namespace AIUsageMonitor;

/// <summary>One group of the app's own sidebar: a project of the Claude app (its custom groups) or of the Codex app.</summary>
internal sealed record AppGroup(string Id, string Name, string Sort, bool Collapsed, string[] Roots);

/// <summary>
/// How the Claude or Codex app arranged its own sidebar: its groups in order, which conversation is in which group and
/// which are pinned. Keys are the app's conversation ids (Claude: "local_…"; Codex: the thread id).
/// </summary>
internal sealed record AppArrangement(string Source, IReadOnlyList<AppGroup> Groups, IReadOnlyDictionary<string, string> GroupOf, IReadOnlySet<string> Pinned)
{
    public static readonly AppArrangement None = new("", [], new Dictionary<string, string>(), new HashSet<string>());

    /// <summary>The group of a conversation: the app's own assignment, else (Codex) the project whose folder holds it.</summary>
    public string? GroupFor(string? key, string cwd)
    {
        if (key is not null && GroupOf.TryGetValue(key, out var g) && Groups.Any(x => x.Id == g)) return g;
        var path = AppSidebar.Plain(cwd);
        foreach (var group in Groups)
            foreach (var root in group.Roots)
                if (AppSidebar.Plain(root) is { Length: > 2 } r && (path.Equals(r, StringComparison.OrdinalIgnoreCase) || path.StartsWith(r.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)))
                    return group.Id;
        return null;
    }
}

/// <summary>
/// The Central's sidebar follows the arrangement of the Claude and Codex apps.
/// Read only: both apps keep it in internal files that they hold in memory and write back whole (the Claude app in
/// claude_desktop_config.json › preferences › epitaxyPrefs; the Codex app in .codex-global-state.json and a SQLite
/// database). Neither format is documented, and a write from outside would be lost on the app's next save or would
/// race it, so the Central never writes there. A watcher on each file makes a change in the app show here at once.
/// </summary>
internal static class AppSidebar
{
    private const string ClaudeFile = "claude_desktop_config.json";
    private const string CodexFile = ".codex-global-state.json";
    private static readonly object Sync = new();
    private static readonly Dictionary<string, (long Stamp, AppArrangement Value)> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly List<FileSystemWatcher> Watchers = [];
    private static readonly HashSet<string> Watched = new(StringComparer.OrdinalIgnoreCase);
    private static long _version;
    internal static long Version => Interlocked.Read(ref _version);

    /// <summary>A path without the "\\?\" prefix some tools write, and without a trailing separator.</summary>
    internal static string Plain(string? path)
    {
        var p = (path ?? "").Trim();
        if (p.StartsWith(@"\\?\UNC\", StringComparison.Ordinal)) p = @"\\" + p[8..];
        else if (p.StartsWith(@"\\?\", StringComparison.Ordinal)) p = p[4..];
        return p.Replace('/', '\\').TrimEnd('\\');
    }

    /// <summary>Every copy of the Claude app's settings this computer has (the Store package keeps its own).</summary>
    private static IEnumerable<string> ClaudeFiles()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var dirs = new List<string> { Path.Combine(roaming, "Claude") };
        foreach (var (parent, pattern, rest) in new[] { (Path.Combine(local, "Claude-Data"), "claude_*", ""), (Path.Combine(local, "Packages"), "Claude_*", Path.Combine("LocalCache", "Roaming", "Claude")) })
            try { if (Directory.Exists(parent)) dirs.AddRange(Directory.EnumerateDirectories(parent, pattern).Select(d => rest.Length > 0 ? Path.Combine(d, rest) : d)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return dirs.Select(d => Path.Combine(d, ClaudeFile)).Where(File.Exists);
    }

    private static string CodexPath => Path.Combine(CodexChat.Home, CodexFile);

    /// <summary>Changes whenever either app saves its arrangement (what tells the sidebar to reload).</summary>
    public static string Stamp(string kind)
    {
        var files = kind == "claude" ? ClaudeFiles().ToList() : File.Exists(CodexPath) ? [CodexPath] : new List<string>();
        foreach (var f in files) Watch(f);
        long newest = 0;
        foreach (var f in files) try { newest = Math.Max(newest, File.GetLastWriteTimeUtc(f).Ticks); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return Interlocked.Read(ref _version) + "." + newest;
    }

    /// <summary>A watcher on the folder of an app's settings file: a save there bumps the stamp at once.</summary>
    internal static void Watch(string file)
    {
        lock (Sync)
        {
            if (!Watched.Add(file)) return;
            try
            {
                var w = new FileSystemWatcher(Path.GetDirectoryName(file)!, Path.GetFileName(file)) { NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size, IncludeSubdirectories = false };
                void Bump(object? _, FileSystemEventArgs __) => Interlocked.Increment(ref _version);
                w.Changed += Bump; w.Created += Bump; w.Renamed += (s, e) => Bump(s, e);
                w.EnableRaisingEvents = true;
                Watchers.Add(w);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or PlatformNotSupportedException) { }
        }
    }

    /// <summary>The Claude app's arrangement, every copy of its settings merged (groups of other accounts stay empty).</summary>
    public static AppArrangement Claude()
    {
        var parts = ClaudeFiles().Select(f => Read(f, ParseClaude)).Where(a => a.Groups.Count > 0 || a.Pinned.Count > 0).ToList();
        if (parts.Count == 0) return AppArrangement.None;
        if (parts.Count == 1) return parts[0];
        var groups = new List<AppGroup>(); var of = new Dictionary<string, string>(); var pinned = new HashSet<string>();
        foreach (var a in parts)
        {
            groups.AddRange(a.Groups.Where(g => groups.All(x => x.Id != g.Id)));
            foreach (var (k, v) in a.GroupOf) of.TryAdd(k, v);
            pinned.UnionWith(a.Pinned);
        }
        return new("claude", groups, of, pinned);
    }

    public static AppArrangement Codex() => File.Exists(CodexPath) ? Read(CodexPath, ParseCodex) : AppArrangement.None;

    private static AppArrangement Read(string file, Func<string, AppArrangement> parse)
    {
        long stamp;
        try { var info = new FileInfo(file); stamp = info.LastWriteTimeUtc.Ticks ^ info.Length; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return AppArrangement.None; }
        lock (Sync) if (Cache.TryGetValue(file, out var hit) && hit.Stamp == stamp) return hit.Value;
        AppArrangement value;
        try
        {
            string text;
            using (var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var reader = new StreamReader(stream)) text = reader.ReadToEnd();
            value = parse(text);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return AppArrangement.None; }   // being written: next tick
        lock (Sync) Cache[file] = (stamp, value);
        return value;
    }

    private static string? Str(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    private static JsonElement Obj(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Object ? v : default;
    private static IEnumerable<JsonElement> Arr(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array ? v.EnumerateArray() : [];

    /// <summary>
    /// The Claude app (Code tab): groups in preferences.epitaxyPrefs["dframe-group-scopes"][scope].groups, the group of each
    /// conversation in .assignments ("code:local_…" → group id), their order and visibility in
    /// ["dframe-code-sections"][scope].sections (kind "manual"; shown false = switched off) and the pinned conversations
    /// in ["starred-local-code-sessions"]. Anything missing or malformed is simply left out.
    /// </summary>
    internal static AppArrangement ParseClaude(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var prefs = Obj(Obj(doc.RootElement, "preferences"), "epitaxyPrefs");
            if (prefs.ValueKind != JsonValueKind.Object) return AppArrangement.None;
            var names = new Dictionary<string, string>(); var of = new Dictionary<string, string>();
            var scopes = Obj(prefs, "dframe-group-scopes");
            if (scopes.ValueKind == JsonValueKind.Object)
                foreach (var scope in scopes.EnumerateObject())
                {
                    foreach (var g in Arr(scope.Value, "groups"))
                        if (Str(g, "id") is { Length: > 0 } id && Str(g, "name") is { } name && (Str(g, "mode") ?? "code") == "code") names.TryAdd(id, name);
                    var assigned = Obj(scope.Value, "assignments");
                    if (assigned.ValueKind == JsonValueKind.Object)
                        foreach (var a in assigned.EnumerateObject())
                            if (a.Name.StartsWith("code:", StringComparison.Ordinal) && a.Value.ValueKind == JsonValueKind.String) of[a.Name[5..]] = a.Value.GetString()!;
                }
            var groups = new List<AppGroup>(); var off = new HashSet<string>();
            var sections = Obj(prefs, "dframe-code-sections");
            if (sections.ValueKind == JsonValueKind.Object)
                foreach (var scope in sections.EnumerateObject())
                    foreach (var s in Arr(scope.Value, "sections").Where(s => Str(s, "kind") == "manual").OrderBy(s => s.TryGetProperty("order", out var o) && o.TryGetInt32(out var n) ? n : 999))
                    {
                        if (Str(s, "id") is not { Length: > 0 } id || groups.Any(g => g.Id == id) || off.Contains(id)) continue;
                        if (s.TryGetProperty("shown", out var shown) && shown.ValueKind == JsonValueKind.False) { off.Add(id); continue; }
                        var name = names.GetValueOrDefault(id) ?? Str(s, "name");
                        if (string.IsNullOrWhiteSpace(name)) continue;
                        groups.Add(new(id, name, Str(s, "sortBy") == "alpha" ? "alpha" : "recency", s.TryGetProperty("collapsed", out var c) && c.ValueKind == JsonValueKind.True, []));
                    }
            foreach (var (id, name) in names) if (!off.Contains(id) && groups.All(g => g.Id != id)) groups.Add(new(id, name, "recency", false, []));
            var pinned = Arr(prefs, "starred-local-code-sessions").Where(p => p.ValueKind == JsonValueKind.String).Select(p => p.GetString()!).ToHashSet();
            return new("claude", groups, of, pinned);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { return AppArrangement.None; }
    }

    /// <summary>
    /// The Codex app: its projects in "local-projects" (name and folders), their order in "project-order", the project of a
    /// conversation in "thread-project-assignments" (else the project whose folder holds it) and the pinned ones in
    /// "pinned-thread-ids".
    /// </summary>
    internal static AppArrangement ParseCodex(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var projects = Obj(root, "local-projects");
            if (projects.ValueKind != JsonValueKind.Object) return AppArrangement.None;
            var all = new List<AppGroup>();
            foreach (var p in projects.EnumerateObject())
                if ((Str(p.Value, "id") ?? p.Name) is { Length: > 0 } id && Str(p.Value, "name") is { Length: > 0 } name)
                    all.Add(new(id, name, "recency", false, [.. Arr(p.Value, "rootPaths").Where(r => r.ValueKind == JsonValueKind.String).Select(r => r.GetString()!)]));
            var order = Arr(root, "project-order").Where(o => o.ValueKind == JsonValueKind.String).Select(o => o.GetString()!).ToList();
            var groups = all.OrderBy(g => order.IndexOf(g.Id) is var i && i >= 0 ? i : 1000 + all.IndexOf(g)).ToList();
            var of = new Dictionary<string, string>();
            var assigned = Obj(root, "thread-project-assignments");
            if (assigned.ValueKind == JsonValueKind.Object)
                foreach (var a in assigned.EnumerateObject())
                    if (Str(a.Value, "projectId") is { Length: > 0 } pid) of[a.Name] = pid;
            var pinned = Arr(root, "pinned-thread-ids").Where(p => p.ValueKind == JsonValueKind.String).Select(p => p.GetString()!).ToHashSet();
            return new("codex", groups, of, pinned);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { return AppArrangement.None; }
    }
}
