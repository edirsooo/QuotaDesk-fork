using System.Text;
using System.Text.Json;

namespace AIUsageMonitor;

/// <summary>
/// What the Central adds to the conversations of each tool: a name of its own,
/// archived or not. Kept in central-conversas.json in the app's data folder, never in the tools' own files: the
/// Claude and Codex apps rewrite theirs, and a rename here must not be lost or break them.
/// "Excluir" moves a conversation's files to the review trash (dated application review folder, with a line in
/// "LEIA-ME.txt") or, on a computer without it, to the Windows recycle bin. Nothing is ever erased here.
/// </summary>
internal static class CentralLibrary
{
    internal sealed class Mark
    {
        public string? Title { get; set; }
        public bool Archived { get; set; }
        public bool Trashed { get; set; }
    }

    private static readonly object Sync = new();
    private static Dictionary<string, Mark>? _marks;

    /// <summary>Set by the self-tests: their marks go to a folder of their own.</summary>
    internal static string? Folder { get; set; }

    private static string FilePath => Path.Combine(Folder ?? ClaudeIntegration.DataDirectory, "central-conversas.json");

    private static string Key(string kind, string id) => kind + ":" + id;

    private static Dictionary<string, Mark> Marks()
    {
        if (_marks is not null) return _marks;
        try
        {
            if (BrokenFile.Read(FilePath) is { } text) _marks = JsonSerializer.Deserialize<Dictionary<string, Mark>>(text);
        }
        catch (JsonException) { _keepFirst = !BrokenFile.TryKeep(FilePath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _keepFirst = true; }
        return _marks ??= new(StringComparer.Ordinal);
    }

    /// <summary>The names on disk could not be read: the first save keeps a copy of them, and without the copy nothing is written.</summary>
    private static bool _keepFirst;

    internal static void Reset() { lock (Sync) (_marks, _keepFirst) = (null, false); }

    private static void Save()
    {
        var path = FilePath;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            if (_keepFirst) { BrokenFile.Keep(path); _keepFirst = false; }
            // Whole file to a side copy first: a crash halfway leaves the old list, never half of one.
            var temp = path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(_marks, new JsonSerializerOptions { WriteIndented = true }), Encoding.UTF8);
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>The list as the user wants it: own names applied, archived ones out (or only them), trashed ones never.</summary>
    public static List<ChatSessionInfo> Apply(string kind, IEnumerable<ChatSessionInfo> list, bool archived)
    {
        lock (Sync)
        {
            var marks = Marks();
            var result = new List<ChatSessionInfo>();
            foreach (var s in list)
            {
                marks.TryGetValue(Key(kind, s.Id), out var mark);
                if (mark?.Trashed == true || (mark?.Archived == true) != archived) continue;
                result.Add(mark?.Title is { Length: > 0 } title ? s with { Title = title } : s);
            }
            return result;
        }
    }

    public static string? TitleOf(string kind, string id)
    {
        lock (Sync) return Marks().TryGetValue(Key(kind, id), out var mark) ? mark.Title : null;
    }

    private static void Change(string kind, string id, Action<Mark> change)
    {
        lock (Sync)
        {
            var marks = Marks();
            if (!marks.TryGetValue(Key(kind, id), out var mark)) marks[Key(kind, id)] = mark = new Mark();
            change(mark);
            if (mark.Title is null && !mark.Archived && !mark.Trashed) marks.Remove(Key(kind, id));
            Save();
        }
    }

    public static void Rename(string kind, string id, string? title)
    {
        title = title is null ? null : string.Join(' ', title.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (title is { Length: > 120 }) title = title[..120];
        Change(kind, id, m => m.Title = string.IsNullOrEmpty(title) ? null : title);
    }

    public static void Archive(string kind, string id, bool archived) => Change(kind, id, m => m.Archived = archived);

    /// <summary>Where a removed conversation goes. Null: the Windows recycle bin.</summary>
    internal static string? TrashRoot
    {
        get
        {
            if (ForceRecycleBinForTests) return null;
            if (Folder is not null) return Path.Combine(Folder, "lixeira");
            var review = DiskCleanup.DefaultFolder;
            return Directory.Exists(review) ? review : null;
        }
    }

    /// <summary>Tests: force Windows Recycle Bin path even on dev machines with the review folder.</summary>
    internal static bool ForceRecycleBinForTests { get; set; }

    /// <summary>Tests: simulate journal/note write failure before or after the move.</summary>
    internal static bool FailNoteForTests { get; set; }
    internal static int FailNoteAfterCallsForTests { get; set; }

    /// <summary>
    /// How many of a conversation's files went to the trash, of how many there were. Reads as true only
    /// when every file went (what hides the conversation), so the older true/false callers keep working.
    /// </summary>
    public readonly record struct TrashResult(int Moved, int Total)
    {
        public bool Done => Moved > 0 && Moved == Total;
        public bool Partial => Moved > 0 && Moved < Total;
        /// <summary>Files moved whose line in the note still reads "pendente": the move after it could not be confirmed there.</summary>
        public int Unconfirmed { get; init; }
        /// <summary>Files that were missing from disk when moving began.</summary>
        public int Missing { get; init; }
        /// <summary>Files blocked/locked or whose identity/bond failed.</summary>
        public int Failed { get; init; }
        /// <summary>Files remaining when the operation finished partially.</summary>
        public List<string>? RemainingFiles { get; init; }
        public string? OperationId { get; init; }
        public List<string>? Errors { get; init; }
        public static implicit operator bool(TrashResult result) => result.Done;
    }

    /// <summary>The app's own copy of the trash note: where a line goes when the note in the trash cannot be written (or for Recycle Bin moves).</summary>
    internal static string JournalPath => Path.Combine(Folder ?? ClaudeIntegration.DataDirectory, "central-lixeira.log");

    /// <summary>A line to the trash note, or else to the app's own journal. False: written nowhere.</summary>
    private static bool Note(string? note, string line)
    {
        if (FailNoteForTests) return false;
        if (FailNoteAfterCallsForTests > 0 && --FailNoteAfterCallsForTests == 0) { FailNoteForTests = true; return false; }
        var candidates = string.IsNullOrEmpty(note) ? new[] { JournalPath } : new[] { note, JournalPath };
        foreach (var path in candidates)
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                if (path == JournalPath) BoundedLog.Append(path, line);
                else File.AppendAllText(path, line + Environment.NewLine, Encoding.UTF8);
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return false;
    }

    /// <summary>A name in the day's folder no other file has: the original's, or the original's with a count (never overwrites).</summary>
    private static string FreeTarget(string folder, string file)
    {
        var target = Path.Combine(folder, Path.GetFileName(file));
        var stem = Path.GetFileNameWithoutExtension(file) + "-" + DateTime.Now.ToString("HHmmss");
        for (var n = 1; File.Exists(target) && n < 1000; n++)
            target = Path.Combine(folder, stem + (n > 1 ? "-" + n : "") + Path.GetExtension(file));
        return target;
    }

    /// <summary>
    /// Moves the files of a conversation out of the tool's folder:
    /// preserves all approved files in Total (never silently dropping missing ones), validates handle + identity
    /// when provided, moves related files before the primary file so partial failures remain retryable, and logs
    /// opId, origin, effective destination, state and error on BOTH review-trash and Recycle Bin routes.
    /// </summary>
    public static TrashResult Trash(string kind, string id, IEnumerable<string> files, string title,
        string[]? roots = null, IReadOnlyDictionary<string, DiskCleanup.FileIdentity?>? expectedIds = null)
    {
        var (moved, unconfirmed, missing, failed) = (0, 0, 0, 0);
        var errors = new List<string>();
        var remaining = new List<string>();
        var root = TrashRoot;
        var day = DateTime.Now.ToString("yyyy-MM-dd");
        var opId = Guid.NewGuid().ToString("N")[..10];
        var approved = files.Where(f => !string.IsNullOrWhiteSpace(f)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var allowedRoots = roots ?? [];
        foreach (var file in approved)
        {
            var expectedId = expectedIds is not null && expectedIds.TryGetValue(file, out var fid) ? fid : null;
            if (root is null)
            {
                if (!Note(null, $"[{opId}] Windows-Lixeira — conversa \"{title}\" ({kind}:{id}) (original: {file}) [pendente]"))
                {
                    failed++; remaining.Add(file); errors.Add($"{Path.GetFileName(file)}: registro falhou antes de mover");
                    continue;
                }
                if (CleanupSender.RecycleSingleForLibrary(file, allowedRoots, expectedId, out var stagedTarget, out var recErr))
                {
                    moved++;
                    var destDesc = stagedTarget ?? "Lixeira do Windows";
                    if (!Note(null, $"[{opId}]   confirmado: {destDesc} (original: {file}) · Restaurar devolve à pasta intermediária"))
                        unconfirmed++;
                }
                else
                {
                    remaining.Add(file);
                    if (!File.Exists(file)) { missing++; errors.Add($"{Path.GetFileName(file)}: ausente"); }
                    else { failed++; errors.Add($"{Path.GetFileName(file)}: {recErr ?? "não enviado"}"); }
                    Note(null, $"[{opId}]   {(File.Exists(file) ? "falhou" : "ausente")}: {file} · {recErr ?? "erro"}");
                }
                continue;
            }

            var folder = Path.Combine(root, day, "QuotaDesk-conversas", kind);
            var note = Path.Combine(root, day, "LEIA-ME.txt");
            try
            {
                if (DiskCleanup.LinkOnTheWay(folder))
                {
                    failed++; remaining.Add(file); errors.Add($"{Path.GetFileName(file)}: pasta da lixeira passa por atalho");
                    Note(note, $"[{opId}]   falhou (link no destino): {file}");
                    continue;
                }
                Directory.CreateDirectory(folder);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                failed++; remaining.Add(file); errors.Add($"{Path.GetFileName(file)}: {ex.Message}");
                Note(note, $"[{opId}]   falhou ao preparar destino: {file} · {ex.Message}");
                continue;
            }

            var movedOne = false;
            for (var attempt = 0; attempt < 8 && !movedOne; attempt++)
            {
                var target = FreeTarget(folder, file);
                if (File.Exists(target))
                {
                    failed++; remaining.Add(file); errors.Add($"{Path.GetFileName(file)}: nome livre indisponível no destino");
                    Note(note, $"[{opId}]   falhou (sem nome livre): {file}");
                    break;
                }
                var entry = $"QuotaDesk-conversas\\{kind}\\{Path.GetFileName(target)}";
                if (!Note(note, $"[{opId}] {entry} — conversa \"{title}\" ({kind}:{id}) excluída na Central em {DateTime.Now:dd/MM HH:mm} (original: {file}) [pendente]"))
                {
                    failed++; remaining.Add(file); errors.Add($"{Path.GetFileName(file)}: registro falhou antes de mover");
                    break;
                }
                var (mv, mvErr) = DiskCleanup.MoveConversationByHandle(file, allowedRoots, expectedId, target, allowCrossVolume: true);
                if (mv == DiskCleanup.ConversationMove.Exists)
                {
                    Note(note, $"[{opId}]   colisão no destino ({entry}); gerando outro nome");
                    continue;
                }
                if (mv == DiskCleanup.ConversationMove.Moved)
                {
                    moved++;
                    movedOne = true;
                    if (!Note(note, $"[{opId}]   confirmado: {entry} (original: {file})")) unconfirmed++;
                    break;
                }
                remaining.Add(file);
                if (mv == DiskCleanup.ConversationMove.Missing)
                {
                    missing++; errors.Add($"{Path.GetFileName(file)}: ausente");
                    Note(note, $"[{opId}]   ausente: {file}");
                }
                else
                {
                    var why = mv switch
                    {
                        DiskCleanup.ConversationMove.Locked => "em uso por outro programa",
                        DiskCleanup.ConversationMove.Changed => "arquivo alterado antes da movimentação",
                        DiskCleanup.ConversationMove.Link => "caminho passa por atalho/fora da raiz",
                        _ => mvErr != 0 ? new System.ComponentModel.Win32Exception(mvErr).Message : "não foi possível mover",
                    };
                    failed++; errors.Add($"{Path.GetFileName(file)}: {why}");
                    Note(note, $"[{opId}]   não movido ({why}): {entry} (original: {file})");
                }
                break;
            }
        }
        // Hidden from the list only when every file went: a partial trash leaves remaining files retryable.
        if (moved > 0 && moved == approved.Count) Change(kind, id, m => { m.Trashed = true; m.Archived = false; });
        return new(moved, approved.Count)
        {
            Unconfirmed = unconfirmed, Missing = missing, Failed = failed,
            RemainingFiles = remaining, OperationId = opId, Errors = errors
        };
    }
}
