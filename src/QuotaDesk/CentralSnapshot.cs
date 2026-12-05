using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace AIUsageMonitor;

/// <summary>
/// The working folder before and after an answer. Agents often write through the terminal (Codex on Windows
/// does it with PowerShell), which leaves no file event behind; comparing the folder catches those files too.
/// Big folders are not walked: past the limits the answer simply shows what the agent reported.
/// </summary>
internal static class FolderSnapshot
{
    private const int MaxFiles = 30000;
    private const int MaxChanges = 40;
    private const int ContentLimit = 48000;
    private static readonly TimeSpan MaxTime = TimeSpan.FromSeconds(2.5);
    private static readonly HashSet<string> SkipFolders = new(StringComparer.OrdinalIgnoreCase)
        { ".git", ".svn", ".hg", "node_modules", "bin", "obj", "__pycache__", ".venv", "venv", ".next", ".cache", ".vs", ".idea" };
    private static readonly HashSet<string> TextTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".md", ".markdown", ".json", ".csv", ".tsv", ".xml", ".yml", ".yaml", ".toml", ".ini", ".cfg", ".html", ".htm",
        ".css", ".js", ".mjs", ".ts", ".tsx", ".jsx", ".py", ".cs", ".ps1", ".bat", ".cmd", ".sh", ".srt", ".vtt", ".sql", ".log"
    };

    internal sealed record Change(string Path, string Kind, string? Content);

    /// <summary>Size and write time of every file under the folder, or null when the folder is missing or too big.</summary>
    public static Dictionary<string, (long Size, long Ticks)>? Take(string? folder)
    {
        if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) return null;
        var clock = Stopwatch.StartNew();
        var files = new Dictionary<string, (long, long)>(StringComparer.OrdinalIgnoreCase);
        var pending = new Stack<DirectoryInfo>();
        pending.Push(new DirectoryInfo(folder));
        while (pending.Count > 0)
        {
            if (clock.Elapsed > MaxTime) return null;
            IEnumerable<FileSystemInfo> entries;
            try { entries = pending.Pop().EnumerateFileSystemInfos(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { continue; }
            try
            {
                foreach (var entry in entries)
                {
                    if ((entry.Attributes & (FileAttributes.ReparsePoint | FileAttributes.System)) != 0) continue;
                    if (entry is DirectoryInfo dir)
                    {
                        if (!SkipFolders.Contains(dir.Name) && (dir.Attributes & FileAttributes.Hidden) == 0) pending.Push(dir);
                    }
                    else if (entry is FileInfo file)
                    {
                        if (files.Count >= MaxFiles) return null;
                        files[file.FullName] = (file.Length, file.LastWriteTimeUtc.Ticks);
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return files;
    }

    /// <summary>What was created, changed or removed since the first picture (text files created get their content).</summary>
    public static (List<Change> Changes, bool Clipped)? Compare(Dictionary<string, (long Size, long Ticks)>? before, string? folder)
    {
        if (before is null) return null;
        var after = Take(folder);
        if (after is null) return null;
        var changes = new List<Change>();
        var total = 0;
        foreach (var (path, now) in after)
        {
            string? kind = !before.TryGetValue(path, out var then) ? "add" : then != now ? "update" : null;
            if (kind is null) continue;
            if (++total > MaxChanges) continue;
            changes.Add(new(path, kind, kind == "add" ? ReadText(path, now.Size) : null));
        }
        foreach (var path in before.Keys)
            if (!after.ContainsKey(path) && ++total <= MaxChanges) changes.Add(new(path, "delete", null));
        return (changes, total > MaxChanges);
    }

    private static string? ReadText(string path, long size)
    {
        if (size > ContentLimit || !TextTypes.Contains(Path.GetExtension(path))) return null;
        try
        {
            var text = File.ReadAllText(path, Encoding.UTF8);
            return text.Contains('\0') ? null : text;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }
}

internal sealed partial class CentralForm
{
    // Each mark belongs to one send: Turn + ConvGen is that send's id, so a late fsDiff cannot take a newer turn's mark.
    private readonly Dictionary<object, (string Cwd, Task<Dictionary<string, (long Size, long Ticks)>?> Before, int Turn, int ConvGen, string MesaId)> _folderShots = new();

    // Turn ids per agent, raised at each folder mark. UI thread only.
    private readonly Dictionary<object, int> _turnIds = new();
    private int TurnOf(ChatBackend chat) => _turnIds.GetValueOrDefault(chat);
    private int NextTurn(ChatBackend chat) => _turnIds[chat] = TurnOf(chat) + 1;

    internal enum FolderCompareStatus { Pending, Ready, Unavailable }

    internal sealed record FolderCompareState(
        FolderCompareStatus Status,
        string MesaId,
        string Agent,
        int Turn,
        int ConvGen,
        bool Clipped,
        bool Unavailable,
        object[] Files);

    internal sealed record MesaTimelineEntry(
        long Seq,
        int ConvGen,
        ChatBackend Chat,
        string Agent,
        int Turn,
        string Kind,
        string Json);

    private readonly Dictionary<(CentralTab Tab, string Agent, int Turn, int ConvGen), FolderCompareState> _folderStates = new();

    private void NoteFolderPending(CentralTab tab, ChatBackend chat, int turn)
    {
        var agent = AgentName(tab, chat);
        var gen = tab.OpenGen;
        _folderStates[(tab, agent, turn, gen)] = new(FolderCompareStatus.Pending, tab.Mesa?.Id ?? "", agent, turn, gen, false, false, []);
        foreach (var stale in _folderStates.Keys.Where(k => ReferenceEquals(k.Tab, tab) && (k.ConvGen != gen || (k.Agent == agent && k.Turn < turn - 24))).ToArray())
            _folderStates.Remove(stale);
    }

    /// <summary>
    /// The folder compared for one turn, posted under that turn's agent and id. Always answered, even with
    /// nothing found or a folder too big to walk: the table's page waits for it to write the turn's record.
    /// </summary>
    private async Task FolderChangesAsync(CentralTab tab, string cwd, Task<Dictionary<string, (long Size, long Ticks)>?> before, string? agent, int turn, int convGen = 0, string mesaId = "")
    {
        var resolvedAgent = agent ?? "";
        var effectiveGen = convGen > 0 ? convGen : tab.OpenGen;
        try
        {
            var shot = await before;
            var found = await Task.Run(() => FolderSnapshot.Compare(shot, cwd));
            // Null: the first picture or the second passed the time or size limit, or the folder is gone. Not "no
            // changes": the page says the comparison was not available for this turn.
            if (found is not { } result) { PostNoChanges(tab, agent, turn, effectiveGen, mesaId, unavailable: true); return; }
            if (result.Changes.Count == 0) { PostNoChanges(tab, agent, turn, effectiveGen, mesaId); return; }
            var files = result.Changes.Select(c => (object)new { path = c.Path, kind = c.Kind, content = c.Content }).ToArray();
            if (IsDisposed) return;
            _folderStates[(tab, resolvedAgent, turn, effectiveGen)] = new(FolderCompareStatus.Ready, mesaId, resolvedAgent, turn, effectiveGen, result.Clipped, false, files);
            if (tab.Gone || effectiveGen != tab.OpenGen || (mesaId.Length > 0 && tab.Mesa?.Id != mesaId)) return;
            var msg = JsonSerializer.Serialize(new { t = "fsChanges", agent, turn, convGen = effectiveGen, mesaId, clipped = result.Clipped, unavailable = false, none = false, files });
            if (!HoldLine(tab, msg)) Post(tab, msg);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException) { PostNoChanges(tab, agent, turn, effectiveGen, mesaId, unavailable: true); }
    }

    /// <summary>
    /// Nothing observed in the folder for this turn, or (<paramref name="unavailable"/>) it could not be compared: said,
    /// so nothing waits.
    /// </summary>
    private void PostNoChanges(CentralTab tab, string? agent, int turn, int convGen = 0, string mesaId = "", bool unavailable = false)
    {
        if (IsDisposed) return;
        var effectiveGen = convGen > 0 ? convGen : tab.OpenGen;
        var resolvedAgent = agent ?? "";
        _folderStates[(tab, resolvedAgent, turn, effectiveGen)] = new(
            unavailable ? FolderCompareStatus.Unavailable : FolderCompareStatus.Ready,
            mesaId, resolvedAgent, turn, effectiveGen, false, unavailable, []);
        if (tab.Gone || effectiveGen != tab.OpenGen || (mesaId.Length > 0 && tab.Mesa?.Id != mesaId)) return;
        var msg = JsonSerializer.Serialize(new { t = "fsChanges", agent, turn, convGen = effectiveGen, mesaId, none = true, unavailable, clipped = false, files = Array.Empty<object>() });
        if (!HoldLine(tab, msg)) Post(tab, msg);
    }

    // ---------------------------------------------------------------- page reload
    // A chat page that reloads mid-turn came back empty. The host keeps, per agent, the approval requests still
    // unanswered (their original lines), and on "ready" shows the conversation again, then the running turn and those requests.

    private readonly Dictionary<ChatBackend, List<(string Key, string Line)>> _asks = new();

    /// <summary>Keeps an approval request line until it is answered or the turn ends. UI thread only.</summary>
    private void NoteAsk(ChatBackend chat, string line)
    {
        if (!line.Contains("can_use_tool", StringComparison.Ordinal) && !line.Contains("requestApproval", StringComparison.Ordinal)
            && !(line.Contains("control_", StringComparison.Ordinal) && line.Contains("cancel", StringComparison.Ordinal))) return;
        try
        {
            using var doc = JsonDocument.Parse(line);
            var r = doc.RootElement;
            if (r.ValueKind != JsonValueKind.Object) return;
            // Claude withdrew a request that no longer applies: it must not come back after a reload.
            if (CancelledAsk(r) is { } cancelled) { AnsweredAsk(chat, cancelled); return; }
            string? key = null;
            // Claude: a control_request asking to use a tool, answered by its request_id.
            if (r.TryGetProperty("type", out var type) && type.ValueKind == JsonValueKind.String && type.GetString() == "control_request"
                && r.TryGetProperty("request", out var req) && req.ValueKind == JsonValueKind.Object
                && req.TryGetProperty("subtype", out var sub) && sub.ValueKind == JsonValueKind.String && sub.GetString() == "can_use_tool"
                && r.TryGetProperty("request_id", out var rid) && rid.ValueKind == JsonValueKind.String)
                key = rid.GetString();
            // Codex: a JSON-RPC request, answered by its raw id (the page sends JSON.stringify(id)).
            else if (r.TryGetProperty("method", out var method) && method.ValueKind == JsonValueKind.String
                && method.GetString() is "item/commandExecution/requestApproval" or "item/fileChange/requestApproval"
                && r.TryGetProperty("id", out var id))
                key = id.GetRawText();
            if (key is null) return;
            if (!_asks.TryGetValue(chat, out var list)) _asks[chat] = list = [];
            list.RemoveAll(a => a.Key == key);
            list.Add((key, line));
        }
        catch (JsonException) { }
    }

    /// <summary>
    /// The request_id of a cancelled approval request, or null. Claude Code sends
    /// {"type":"control_cancel_request","request_id":"..."}; a control_request with subtype "cancel"/"cancel_request"
    /// (id at the top or inside "request") is accepted too, defensively.
    /// </summary>
    private static string? CancelledAsk(JsonElement r)
    {
        if (!r.TryGetProperty("type", out var type) || type.ValueKind != JsonValueKind.String) return null;
        static string? Id(JsonElement e) =>
            e.ValueKind == JsonValueKind.Object && e.TryGetProperty("request_id", out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        switch (type.GetString())
        {
            case "control_cancel_request":
                return Id(r) ?? (r.TryGetProperty("request", out var inner) ? Id(inner) : null);
            case "control_request" when r.TryGetProperty("request", out var req) && req.ValueKind == JsonValueKind.Object
                && req.TryGetProperty("subtype", out var sub) && sub.ValueKind == JsonValueKind.String
                && sub.GetString() is "cancel" or "cancel_request" or "control_cancel_request":
                // The id of the request being cancelled sits inside "request"; the outer one names the cancel itself.
                return Id(req) ?? Id(r);
            default:
                return null;
        }
    }

    private void AnsweredAsk(ChatBackend chat, string key) { if (_asks.TryGetValue(chat, out var list)) list.RemoveAll(a => a.Key == key); }
    private void ForgetAsks(ChatBackend chat) => _asks.Remove(chat);

    // Live lines that arrive while a reloaded page is being refilled. The history message clears the page,
    // so lines posted in between were lost; they are held here and posted, in order, once the restore is done.
    // Keyed by tab (CentralTab lives in CentralForm.cs); the token tells overlapping restores apart. UI thread only.
    private readonly Dictionary<CentralTab, (int Token, List<(string Json, long Seq)> Lines)> _held = new();
    private int _holdToken;

    /// <summary>True when the line was held for a restore in progress, so the caller must not post it.</summary>
    private bool HoldLine(CentralTab tab, string json, long seq = -1)
    {
        if (!_held.TryGetValue(tab, out var hold)) return false;
        if (hold.Lines.Count < 20000) hold.Lines.Add((json, seq));   // a page that never comes back does not grow this forever
        return true;
    }

    // Unified per-Mesa chronological event log across all agents.
    // Turns are retained past Running(false) until ConfirmSaidPersisted arrives so reload mid/end-turn never drops data.
    private readonly Dictionary<CentralTab, List<MesaTimelineEntry>> _mesaTimeline = new();
    private readonly Dictionary<CentralTab, HashSet<(string Agent, int Turn, int ConvGen)>> _persistedSaids = new();
    private readonly Dictionary<CentralTab, HashSet<(string Agent, int Turn, int ConvGen)>> _recordedSaids = new();
    private const int TurnLineLimit = 20000;

    private void RecordMesaEvent(CentralTab tab, ChatBackend chat, string agent, int turn, string kind, string json, long seq)
    {
        if (tab.Mesa is null || turn <= 0) return;
        if (!_mesaTimeline.TryGetValue(tab, out var list)) _mesaTimeline[tab] = list = [];
        if (list.Count >= TurnLineLimit)
        {
            var dropIdx = list.FindIndex(e => e.ConvGen != tab.OpenGen || IsSaidPersisted(tab, e.Agent, e.Turn, e.ConvGen));
            if (dropIdx >= 0) list.RemoveAt(dropIdx);
            else { list.RemoveAt(0); tab.TimelineTruncated = true; }
        }
        list.Add(new(seq, tab.OpenGen, chat, agent, turn, kind, json));
    }

    private bool IsSaidRecorded(CentralTab tab, string agent, int turn, int convGen) =>
        (_recordedSaids.TryGetValue(tab, out var r) && r.Contains((agent, turn, convGen))) || IsSaidPersisted(tab, agent, turn, convGen);

    private void MarkSaidRecorded(CentralTab tab, string agent, int turn, int convGen)
    {
        if (turn <= 0) return;
        if (!_recordedSaids.TryGetValue(tab, out var set)) _recordedSaids[tab] = set = [];
        set.Add((agent, turn, convGen));
    }

    private bool IsSaidPersisted(CentralTab tab, string agent, int turn, int convGen) =>
        _persistedSaids.TryGetValue(tab, out var set) && set.Contains((agent, turn, convGen));

    private void ConfirmSaidPersisted(CentralTab tab, string agent, int turn, int convGen)
    {
        if (turn <= 0) return;
        if (!_persistedSaids.TryGetValue(tab, out var set)) _persistedSaids[tab] = set = [];
        set.Add((agent, turn, convGen));
        if (_mesaTimeline.TryGetValue(tab, out var list))
            list.RemoveAll(e => e.Agent == agent && e.ConvGen == convGen && (e.Turn == turn || e.Turn <= 0));
    }

    private void ClearTabTimeline(CentralTab tab)
    {
        _mesaTimeline.Remove(tab);
        _persistedSaids.Remove(tab);
        _recordedSaids.Remove(tab);
        tab.TimelineTruncated = false;
        foreach (var k in _folderStates.Keys.Where(k => ReferenceEquals(k.Tab, tab)).ToArray())
            _folderStates.Remove(k);
    }

    /// <summary>
    /// The page starts loading again, or its process died: a new load generation, nothing more is posted
    /// to it until its "ready", and live events wait from this very moment (a hold already open keeps what it has).
    /// </summary>
    private void StartReload(CentralTab tab)
    {
        tab.PageReady = false;
        tab.LoadGen++;
        if (!_held.TryGetValue(tab, out var hold)) _held[tab] = hold = (++_holdToken, []);
        if (tab.PostQueue.Count > 0)
        {
            // a direct message that waited behind lines (CentralForm.PostInOrder) was for the page that is
            // going away, as when it was posted at once: only the agents' lines wait for the new page.
            foreach (var item in tab.PostQueue)
                if (item.Seq != DirectSeq && hold.Lines.Count < 20000) hold.Lines.Add(item);
            tab.PostQueue.Clear();
        }
    }

    /// <summary>What waited for a page that came back with nothing to refill goes out in chunked order.</summary>
    private void ReleaseHeld(CentralTab tab)
    {
        if (!_held.Remove(tab, out var hold) || IsDisposed) return;
        foreach (var (json, seq) in hold.Lines) EnqueuePost(tab, json, seq);
        FlushTabQueue(tab, PostChunkLimit);
    }

    /// <summary>After a reload: the conversation again, then unpersisted turns in unified chronological order.</summary>
    private async Task RestorePageAsync(CentralTab tab)
    {
        if (!_held.TryGetValue(tab, out var open)) _held[tab] = open = (++_holdToken, []);
        var token = open.Token;
        var load = tab.LoadGen;
        var shown = new HashSet<string>(StringComparer.Ordinal);
        long[] maxSeq = [0];
        try { await RefillPageAsync(tab, shown, load, maxSeq); }
        finally
        {
            if (_held.TryGetValue(tab, out var hold) && hold.Token == token && tab.LoadGen == load && tab.PageReady)
            {
                _held.Remove(tab);
                if (!IsDisposed)
                {
                    foreach (var (json, seq) in hold.Lines)
                    {
                        if (seq > 0 && seq <= maxSeq[0]) continue;
                        if (!shown.Contains(json)) EnqueuePost(tab, json, seq);
                    }
                    FlushTabQueue(tab, PostChunkLimit);
                }
            }
        }
    }

    private static long JsonSeq(string line)
    {
        try
        {
            using var doc = JsonDocument.Parse(line);
            return doc.RootElement.TryGetProperty("seq", out var s) && s.TryGetInt64(out var n) ? n : 0;
        }
        catch (JsonException) { return 0; }
    }

    private async Task RefillPageAsync(CentralTab tab, HashSet<string> shown, int load, long[] maxSeq)
    {
        var gen = tab.OpenGen;
        // The page this refill was for: the same open, and the same load of the page.
        bool Current() => !IsDisposed && gen == tab.OpenGen && load == tab.LoadGen && tab.PageReady;
        try
        {
            if (tab.Mesa is { } mesa)
            {
                var file = mesa.LogFile;
                var id = mesa.Id;
                var read = tab.OpeningGen != 0 ? null : await Task.Run(() =>
                {
                    if (!File.Exists(file)) return ((List<string> Lines, bool Truncated, string Title)?)null;
                    var (lines, _, truncated) = Mesa.Read(file);
                    return (lines, truncated, Mesa.List(Path.GetDirectoryName(file)!).FirstOrDefault(t => t.Id == id)?.Title ?? "Mesa");
                });
                if (!Current()) return;
                var pending = _mesaTimeline.TryGetValue(tab, out var tl)
                    ? tl.Where(e => e.ConvGen == gen && !IsSaidPersisted(tab, e.Agent, e.Turn, e.ConvGen)).OrderBy(e => e.Seq).ToList()
                    : [];
                var minPendingSeq = pending.Count > 0 ? pending[0].Seq : long.MaxValue;
                var beforeDisk = new List<string>();
                var laterItems = new List<(long Seq, string Json)>();
                var truncatedAny = tab.TimelineTruncated;
                string title = "Mesa";
                if (read is { } got)
                {
                    truncatedAny |= got.Truncated;
                    title = got.Title;
                    foreach (var dl in got.Lines)
                    {
                        var ds = JsonSeq(dl);
                        if (ds == 0 || ds < minPendingSeq) beforeDisk.Add(dl);
                        else
                        {
                            if (ds > maxSeq[0]) maxSeq[0] = ds;
                            laterItems.Add((ds, "{\"t\":\"mesaLine\",\"convGen\":" + gen + ",\"data\":" + dl + "}"));
                        }
                    }
                }
                if (beforeDisk.Count > 0 || pending.Count > 0 || truncatedAny)
                    Post(tab, "{\"t\":\"history\",\"mesa\":true,\"id\":" + JsonSerializer.Serialize(id) + ",\"convGen\":" + gen +
                        ",\"cwd\":" + JsonSerializer.Serialize(mesa.Claude.Cwd) + ",\"title\":" + JsonSerializer.Serialize(title) +
                        ",\"truncated\":" + (truncatedAny ? "true" : "false") + ",\"lines\":[" + string.Join(',', beforeDisk) + "]}");

                foreach (var e in pending)
                {
                    if (e.Seq > maxSeq[0]) maxSeq[0] = e.Seq;
                    var wire = e.Kind == "running_on"
                        ? JsonSerializer.Serialize(new { t = "running", agent = e.Agent, on = true, turn = e.Turn, replay = true })
                        : e.Json;
                    laterItems.Add((e.Seq, wire));
                }
                foreach (var (_, json) in laterItems.OrderBy(x => x.Seq))
                {
                    shown.Add(json);
                    Post(tab, json);
                }
                // Replay cached completed/unavailable folder comparison states for unpersisted turns.
                foreach (var st in _folderStates.Values.Where(s => s.ConvGen == gen && (s.MesaId.Length == 0 || s.MesaId == id)
                    && s.Status != FolderCompareStatus.Pending && !IsSaidPersisted(tab, s.Agent, s.Turn, s.ConvGen)))
                {
                    Post(tab, new
                    {
                        t = "fsChanges",
                        agent = st.Agent,
                        turn = st.Turn,
                        convGen = st.ConvGen,
                        mesaId = st.MesaId,
                        clipped = st.Clipped,
                        unavailable = st.Unavailable,
                        none = st.Files.Length == 0,
                        files = st.Files
                    });
                }
                PostMesaState(tab, mesa);
            }
            // An open still being read posts its own history when it lands.
            else if (tab.OpeningGen == 0 && tab.Chat is { } chat && (tab.OpenId ?? chat.SessionId) is { } id)
            {
                var claude = tab.Id == "claude";
                var known = tab.OpenFile;
                var (now, file, exists) = await Task.Run(() =>
                {
                    var (at, path) = known is { Length: > 0 } ? (id, known) : claude ? ChatSessions.ClaudeCurrent(id) ?? (id, "") : (id, ChatSessions.CodexFile(id) ?? "");
                    return (at, path, path.Length > 0 && File.Exists(path));
                });
                // A conversation that moved on to another file is left to the follow-up, once the agent is idle.
                if (now == id && exists && Current())
                {
                    var (json, length) = await ReadHistoryAsync(tab, id, chat.Cwd, file, live: false);
                    if (json is not null && Current() && tab.OpeningGen == 0) { (tab.OpenId, tab.OpenFile, tab.OpenLength) = (id, file, length); Post(tab, json); }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException) { }
        if (!Current()) return;
        if (tab.OpeningGen != 0) Post(tab, new { t = "opening", on = true });   // still opening: the page holds its sends too
        foreach (var (agent, chat) in tab.Agents)
        {
            if (tab.Mesa is null && chat.Busy) Post(tab, new { t = "running", agent, on = true, turn = TurnOf(chat), replay = true });
            else if (tab.Mesa is not null && chat.Busy)
            {
                // Ensure UI stays in busy state even if running_on was absent from timeline.
                var hasActive = _mesaTimeline.TryGetValue(tab, out var tl) && tl.Any(e => e.ConvGen == gen && ReferenceEquals(e.Chat, chat) && e.Turn == TurnOf(chat));
                if (!hasActive) Post(tab, new { t = "running", agent, on = true, turn = TurnOf(chat), replay = true });
            }
            if (_asks.TryGetValue(chat, out var asks))
                foreach (var (_, line) in asks.ToArray())
                {
                    var json = "{\"t\":\"line\",\"agent\":\"" + agent + "\",\"data\":" + line + "}";
                    if (shown.Add(json)) EnqueuePost(tab, json);
                }
        }
        FlushTabQueue(tab, PostChunkLimit);
    }
}
