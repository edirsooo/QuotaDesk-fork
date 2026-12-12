using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace AIUsageMonitor;

/// <summary>
/// The two cleanup buttons of the title bar.
/// Sweep (broom): opens the cleanup window (<see cref="CleanupForm"/>): the app looks only inside authorized folders,
/// explains each find and sends what the owner ticks to the Windows Recycle Bin. Asking Claude Code stays there as a
/// secondary action.
/// Empty (bin): permanently deletes what was measured in the review folder, after showing what and how much, and only
/// on an explicit confirmation. It no longer touches the Windows Recycle Bin: that one is only opened.
/// </summary>
internal static class DiskCleanup
{
    public static string DefaultFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AIUsageMonitor", CleanupPlaces.ReviewName);
    public static string InstructionsPath => Path.Combine(ClaudeIntegration.DataDirectory, "limpeza-instrucoes.md");

    private static int _busy;
    /// <summary>
    /// True while a cleanup scan, a send to the Recycle Bin or the emptying of the review folder is running. The
    /// automatic update must not restart the app in the middle of one.
    /// </summary>
    public static bool Busy => Volatile.Read(ref _busy) > 0;
    internal static void EnterBusy() => Interlocked.Increment(ref _busy);
    internal static void ExitBusy() => Interlocked.Decrement(ref _busy);

    /// <summary>
    /// Only a dedicated trash folder may be emptied: it must exist, not be a drive root or a system/profile folder, and
    /// carry "lixeira" in its name. A wrong path in the settings must never be able to wipe real work.
    /// </summary>
    public static string? FolderProblem(string? folder)
    {
        if (string.IsNullOrWhiteSpace(folder)) return "Nenhuma pasta de lixeira configurada.";
        string full;
        try { full = Path.GetFullPath(folder).TrimEnd('\\'); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return "Caminho inválido."; }
        if (!Directory.Exists(full)) return $"A pasta não existe: {full}";
        if (Path.GetPathRoot(full)?.TrimEnd('\\') == full) return "A pasta de lixeira não pode ser a raiz de um disco.";
        if (!Path.GetFileName(full).Contains("lixeira", StringComparison.OrdinalIgnoreCase) && !Path.GetFileName(full).Equals(CleanupPlaces.ReviewName, StringComparison.OrdinalIgnoreCase))
            return "Por segurança, só é esvaziada uma pasta chamada QuotaDesk-Revisao ou com \"lixeira\" no nome.";
        foreach (var special in new[] { Environment.SpecialFolder.UserProfile, Environment.SpecialFolder.Windows, Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.MyDocuments, Environment.SpecialFolder.Desktop })
        {
            var path = Environment.GetFolderPath(special).TrimEnd('\\');
            if (path.Length > 0 && (full.Equals(path, StringComparison.OrdinalIgnoreCase) || path.StartsWith(full + "\\", StringComparison.OrdinalIgnoreCase)))
                return "Essa pasta contém pastas do sistema ou do usuário.";
        }
        // The folder itself, or one above it, being a link would make "inside the trash" mean some other place.
        for (var d = new DirectoryInfo(full); d is not null; d = d.Parent)
        {
            try { if (d.Attributes.HasFlag(FileAttributes.ReparsePoint)) return "A pasta (ou uma acima dela) é um atalho de pasta (link): não é esvaziada."; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return "Não consegui ler a pasta."; }
        }
        return null;
    }

    public sealed record Entry(string Name, bool IsFolder, long Bytes, int Files);
    /// <summary>Which file it is on disk: volume serial number and file id, read through a handle.</summary>
    public readonly record struct FileIdentity(ulong Volume, ulong IdLow, ulong IdHigh);
    /// <summary>A measured file. Id is optional: null when the file system did not answer, then only size and date are compared.</summary>
    public sealed record MeasuredFile(string Path, long Bytes, DateTime WriteUtc, FileIdentity? Id = null);
    /// <summary>A measured folder or link: its path and its identity, read without following a link.</summary>
    public sealed record MeasuredDir(string Path, FileIdentity? Id);

    /// <summary>
    /// What the folder holds, as measured: the top-level summary the window lists, and the exact files (with size and
    /// date) and folders that the deletion may remove. Anything that arrives later is not in it and stays.
    /// Folders, links and the root itself carry their identity too: every folder above an item is checked
    /// against it, through a handle, before the item is removed.
    /// </summary>
    public sealed record Inventory(List<Entry> Entries, List<MeasuredFile> Files, List<MeasuredDir> Folders, List<MeasuredDir> Links, FileIdentity? RootId = null);

    /// <summary>Top-level items of the folder with their sizes. Links (junctions) are counted as the link, never followed.</summary>
    public static List<Entry> Measure(string folder, CancellationToken cancel = default) => Take(folder, cancel).Entries;

    public static Inventory Take(string folder, CancellationToken cancel = default)
    {
        var entries = new List<Entry>();
        var files = new List<MeasuredFile>();
        var folders = new List<MeasuredDir>();
        var links = new List<MeasuredDir>();
        var options = new EnumerationOptions { RecurseSubdirectories = false, IgnoreInaccessible = true, AttributesToSkip = 0 };
        var rootId = ReadId(Path.GetFullPath(folder));
        foreach (var top in new DirectoryInfo(folder).EnumerateFileSystemInfos("*", options))
        {
            cancel.ThrowIfCancellationRequested();
            if (top is FileInfo f)
            {
                files.Add(new MeasuredFile(f.FullName, f.Length, f.LastWriteTimeUtc, ReadId(f.FullName)));
                entries.Add(new Entry(f.Name, false, f.Length, 1));
                continue;
            }
            if (top.Attributes.HasFlag(FileAttributes.ReparsePoint)) { links.Add(new MeasuredDir(top.FullName, ReadId(top.FullName))); entries.Add(new Entry(top.Name, true, 0, 0)); continue; }
            long bytes = 0; var count = 0;
            var stack = new Stack<DirectoryInfo>();
            stack.Push((DirectoryInfo)top);
            while (stack.Count > 0)
            {
                var dir = stack.Pop();
                var dirPath = Plain(dir.FullName);
                folders.Add(new MeasuredDir(dirPath, ReadId(dirPath)));
                IEnumerable<FileSystemInfo> inside;
                // Listed through the extended path, so a folder whose name ends in a dot or a space is read too;
                // the paths kept are the plain ones (the \\?\ prefix is put back only when a file is opened).
                try { inside = new DirectoryInfo(Ext(dirPath)).EnumerateFileSystemInfos("*", options).ToList(); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
                foreach (var e in inside)
                {
                    cancel.ThrowIfCancellationRequested();
                    var full = Plain(e.FullName);
                    if (e is FileInfo file) { files.Add(new MeasuredFile(full, file.Length, file.LastWriteTimeUtc, ReadId(full))); bytes += file.Length; count++; }
                    else if (e.Attributes.HasFlag(FileAttributes.ReparsePoint)) links.Add(new MeasuredDir(full, ReadId(full)));
                    else stack.Push((DirectoryInfo)e);
                }
            }
            entries.Add(new Entry(top.Name, true, bytes, count));
        }
        return new Inventory(entries, files, folders, links, rootId);
    }

    /// <summary>
    /// Kept: what stayed because it changed after the measure or its identity could not be confirmed;
    /// the window lists these paths.
    /// </summary>
    public sealed record EmptyResult(long Freed, int Deleted, List<string> Failed, int Changed, List<string>? Kept = null);

    /// <summary>Deletes everything inside the folder (the folder itself stays). Returns freed bytes and what could not go.</summary>
    public static (long Freed, int Deleted, List<string> Failed) Empty(string folder)
    {
        var result = Empty(folder, Take(folder));
        return (result.Freed, result.Deleted, result.Failed);
    }

    /// <summary>
    /// Deletes exactly what was measured: each listed file that still has the same size and date, then the measured
    /// folders that ended up empty (deepest first). A file that arrived or changed after the list was drawn stays, and
    /// so does the folder holding it. Links are removed as links, never what they point to.
    /// </summary>
    public static EmptyResult Empty(string folder, Inventory measured)
    {
        if (FolderProblem(folder) is { } problem) throw new InvalidOperationException(problem);
        return EmptyCore(folder, measured);
    }

    /// <summary>
    /// The deletion itself, with no check of the folder's name: the caller has already proved that
    /// <paramref name="folder"/> is allowed (a date folder inside the review folder, see <see cref="Lixeira"/>).
    /// <paramref name="onFile"/> hears each file right before it is removed (progress).
    /// </summary>
    internal static EmptyResult EmptyCore(string folder, Inventory measured, Action<string>? onFile = null)
    {
        EnterBusy();
        try
        {
            long freed = 0; var deleted = 0; var changed = 0; var failed = new List<string>(); var kept = new List<string>();
            var rootDir = Path.GetFullPath(folder).TrimEnd('\\');
            var root = rootDir + "\\";
            // Every folder above an item must still be the measured one: the root and each measured
            // folder, by volume and id read through a handle. A folder without an identity matches nothing.
            var ids = new Dictionary<string, FileIdentity>(StringComparer.OrdinalIgnoreCase);
            if (measured.RootId is { } rid) ids[rootDir] = rid;
            foreach (var d in measured.Folders) if (d.Id is { } did) ids[d.Path.TrimEnd('\\')] = did;
            bool Same(string dir, FileIdentity? id) => id is { } got && ids.TryGetValue(dir.TrimEnd('\\'), out var want) && want == got;
            bool AboveOk(string path) => FoldersAbove(rootDir, path, Same) == Above.Clear;
            void Keep(string path) { changed++; kept.Add(path); }
            foreach (var m in measured.Files)
            {
                if (!m.Path.StartsWith(root, StringComparison.OrdinalIgnoreCase)) continue;
                try
                {
                    onFile?.Invoke(m.Path);
                    // Ext: a name ending in a dot or a space ("x.exe.") is cut by .NET without the \\?\ prefix, and the file was "not there".
                    var file = new FileInfo(Ext(m.Path));
                    if (!file.Exists) continue;
                    // No readable identity at the measure: kept, never erased on size and date alone.
                    if (m.Id is not { } id) { Keep(m.Path); continue; }
                    if (file.Length != m.Bytes || file.LastWriteTimeUtc != m.WriteUtc || file.Attributes.HasFlag(FileAttributes.ReparsePoint)) { Keep(m.Path); continue; }
                    // Checked again through an open handle and deleted through that same handle: while it
                    // is open no folder above it can be renamed or swapped for a link, and the path is never resolved again.
                    // The volume and file id read through that handle must be the measured ones, and so must the folders
                    // above it, each opened through its own handle. A read-only flag is cleared through the
                    // handle too, never by path.
                    var outcome = DeleteByHandle(m.Path, directory: false, h =>
                        RandomAccess.GetLength(h) == m.Bytes && File.GetLastWriteTimeUtc(h) == m.WriteUtc
                        && ReadId(h) == id
                        && !File.GetAttributes(h).HasFlag(FileAttributes.ReparsePoint) && AboveOk(m.Path),
                        clearReadOnly: file.Attributes.HasFlag(FileAttributes.ReadOnly));
                    if (outcome == HandleDelete.Gone) continue;
                    if (outcome == HandleDelete.Changed) { Keep(m.Path); continue; }
                    if (outcome == HandleDelete.Failed) { failed.Add(m.Path); continue; }
                    freed += m.Bytes; deleted++;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { failed.Add(m.Path); }
            }
            foreach (var link in measured.Links)
            {
                try
                {
                    var dir = new DirectoryInfo(Ext(link.Path));
                    if (!link.Path.StartsWith(root, StringComparison.OrdinalIgnoreCase) || !dir.Exists || !dir.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
                    if (link.Id is not { } lid) { Keep(link.Path); continue; }
                    // The link itself is opened (never followed) and removed through that handle, only while it is the
                    // measured link and every folder above it is the measured one.
                    var outcome = DeleteByHandle(link.Path, directory: true, h => File.GetAttributes(h).HasFlag(FileAttributes.ReparsePoint) && ReadId(h) == lid && AboveOk(link.Path));
                    if (outcome == HandleDelete.Failed) failed.Add(link.Path);
                    else if (outcome == HandleDelete.Changed) Keep(link.Path);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { failed.Add(link.Path); }
            }
            foreach (var measuredDir in measured.Folders.Where(f => f.Path.StartsWith(root, StringComparison.OrdinalIgnoreCase)).OrderByDescending(f => f.Path.Count(c => c == '\\')))
            {
                var path = measuredDir.Path;
                try
                {
                    var dir = new DirectoryInfo(Ext(path));
                    if (!dir.Exists || dir.Attributes.HasFlag(FileAttributes.ReparsePoint) || dir.EnumerateFileSystemInfos().Any()) continue;   // something new is in it: it stays
                    if (measuredDir.Id is not { } fid) { Keep(path); continue; }
                    // Same handle for the check and the removal, the measured folder and the measured folders above it.
                    // Windows refuses to remove a folder that is not empty, so a file
                    // that arrives meanwhile keeps it.
                    var outcome = DeleteByHandle(path, directory: true, h => !File.GetAttributes(h).HasFlag(FileAttributes.ReparsePoint) && ReadId(h) == fid && AboveOk(path),
                        clearReadOnly: dir.Attributes.HasFlag(FileAttributes.ReadOnly));
                    if (outcome == HandleDelete.Failed) failed.Add(path);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { failed.Add(path); }
            }
            return new EmptyResult(freed, deleted, failed, changed, kept);
        }
        finally { ExitBusy(); }
    }

    // ---- folders above an item, checked through handles

    internal enum Above { Clear, Link, Changed, Missing }

    /// <summary>
    /// Each folder from the item's parent up to <paramref name="stop"/> (included) is opened through its own handle,
    /// never following a link: it must still be a real folder (not a junction or symlink) and, when
    /// <paramref name="sameAs"/> is given, the very folder that was recorded.
    /// </summary>
    internal static Above FoldersAbove(string stop, string path, Func<string, FileIdentity?, bool>? sameAs = null)
    {
        stop = stop.TrimEnd('\\');
        for (var dir = Path.GetDirectoryName(path); dir is not null && dir.Length >= stop.Length; dir = Path.GetDirectoryName(dir))
        {
            using (var handle = OpenForAttributes(dir))
            {
                if (handle.IsInvalid) return Above.Missing;
                try
                {
                    var attributes = File.GetAttributes(handle);
                    if (attributes.HasFlag(FileAttributes.ReparsePoint) || !attributes.HasFlag(FileAttributes.Directory)) return Above.Link;
                    if (sameAs is not null && !sameAs(dir, ReadId(handle))) return Above.Changed;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException) { return Above.Missing; }
            }
            if (dir.TrimEnd('\\').Equals(stop, StringComparison.OrdinalIgnoreCase)) break;
        }
        return Above.Clear;
    }

    /// <summary>Whether any existing folder on the way to <paramref name="path"/> (up to the disk root) is a link; missing ones are skipped.</summary>
    internal static bool LinkOnTheWay(string path)
    {
        for (var dir = path.TrimEnd('\\'); dir.Length > 0; dir = Path.GetDirectoryName(dir) ?? "")
        {
            using var handle = OpenForAttributes(dir.Length == 2 && dir[1] == ':' ? dir + "\\" : dir);
            if (!handle.IsInvalid)
            {
                try { if (File.GetAttributes(handle).HasFlag(FileAttributes.ReparsePoint)) return true; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException) { return true; }
            }
            if (Path.GetPathRoot(dir)?.TrimEnd('\\') == dir.TrimEnd('\\')) break;
        }
        return false;
    }

    /// <summary>Tests: called inside RemoveEmptyFolder right after checks and before stopped().</summary>
    internal static Action<string>? BeforeRemoveEmptyFolderForTests;

    /// <summary>
    /// Removes one empty folder through a handle, only while it is a real folder and no folder up to
    /// <paramref name="stop"/> is a link. Windows refuses a folder that is not empty: then it stays. <paramref name="stopped"/>
    /// ("Parar") is asked after those checks, right before the removal.
    /// </summary>
    internal static bool RemoveEmptyFolder(string path, string stop, Func<bool>? stopped = null) =>
        DeleteByHandle(path, directory: true, h => !File.GetAttributes(h).HasFlag(FileAttributes.ReparsePoint)
            && FoldersAbove(stop, path) == Above.Clear && CanonicalUnderRoot(h, stop),
            stopped: () => { BeforeRemoveEmptyFolderForTests?.Invoke(path); return stopped?.Invoke() == true; }) == HandleDelete.Deleted;

    internal enum HandleMove { Moved, Gone, Changed, Link, TargetLink, Exists, Stopped, Failed }

    /// <summary>
    /// Moves a file to <paramref name="target"/> through the handle that checked it: the source is opened
    /// once without sharing write or delete (nobody changes, renames or swaps it meanwhile, nor a folder above it),
    /// must have the size, date and identity of the scan, no link above it up to <paramref name="stop"/>, and a
    /// canonical path under <paramref name="stop"/>. The target folder is held open without delete sharing (it cannot
    /// be renamed or swapped for a link), must match <paramref name="expectedTargetDirId"/> when given, must be on the
    /// same volume and have no link on its way. "Parar" is looked at right before the rename.
    /// </summary>
    internal static (HandleMove Result, int Error) MoveByHandle(string source, string stop, FileIdentity expected, long bytes, DateTime writeUtc,
        string target, Func<bool> stopped, FileIdentity? expectedTargetDirId = null)
    {
        using var handle = CreateFileW(Win32Name(source), DELETE | FILE_READ_ATTRIBUTES, FILE_SHARE_READ, IntPtr.Zero, OPEN_EXISTING, FILE_FLAG_OPEN_REPARSE_POINT, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            var error = Marshal.GetLastWin32Error();
            return (error is ERROR_FILE_NOT_FOUND or ERROR_PATH_NOT_FOUND ? HandleMove.Gone : HandleMove.Failed, error);
        }
        try
        {
            var attributes = File.GetAttributes(handle);
            if (attributes.HasFlag(FileAttributes.Directory) || attributes.HasFlag(FileAttributes.ReparsePoint)) return (HandleMove.Link, 0);
            if (RandomAccess.GetLength(handle) != bytes || File.GetLastWriteTimeUtc(handle) != writeUtc || ReadId(handle) != expected) return (HandleMove.Changed, 0);
            var above = FoldersAbove(stop, source);
            if (above == Above.Link) return (HandleMove.Link, 0);
            if (above != Above.Clear) return (HandleMove.Gone, 0);
            if (!CanonicalUnderRoot(handle, stop)) return (HandleMove.Link, 0);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException) { return (HandleMove.Failed, 0); }
        var full = Path.GetFullPath(target);
        var folder = Path.GetDirectoryName(full)!;
        using var held = CreateFileW(Win32Name(folder), FILE_READ_ATTRIBUTES, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, FILE_FLAG_OPEN_REPARSE_POINT | FILE_FLAG_BACKUP_SEMANTICS, IntPtr.Zero);
        if (held.IsInvalid) return (HandleMove.Failed, Marshal.GetLastWin32Error());
        string canonicalTarget;
        try
        {
            var attributes = File.GetAttributes(held);
            if (!attributes.HasFlag(FileAttributes.Directory) || attributes.HasFlag(FileAttributes.ReparsePoint) || LinkOnTheWay(folder)) return (HandleMove.TargetLink, 0);
            if (ReadId(held) is not { } targetDirId || targetDirId.Volume != expected.Volume) return (HandleMove.TargetLink, 0);
            if (expectedTargetDirId is { } wantDir && targetDirId != wantDir) return (HandleMove.TargetLink, 0);
            if (FinalPathOf(held) is not { } targetDirCanon) return (HandleMove.Failed, 0);
            canonicalTarget = Path.Combine(targetDirCanon, Path.GetFileName(full));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException) { return (HandleMove.Failed, 0); }
        if (stopped()) return (HandleMove.Stopped, 0);
        var e = RenameByHandle(handle, canonicalTarget);
        if (e == 0) return (HandleMove.Moved, 0);
        return e is ERROR_FILE_EXISTS or ERROR_ALREADY_EXISTS ? (HandleMove.Exists, e) : (HandleMove.Failed, e);
    }

    internal enum ConversationMove { Moved, Missing, Changed, Locked, Link, Exists, Failed }

    /// <summary>
    /// Moves a conversation file using a single validated source handle: validates identity, no reparse
    /// point and canonical root on the open handle. Same-volume moves use RenameByHandle; cross-volume moves stream
    /// from the same open handle into a FileMode.CreateNew destination and mark the source for deletion through the
    /// same handle.
    /// </summary>
    internal static (ConversationMove Result, int Error) MoveConversationByHandle(string source, string[] roots, FileIdentity? expectedId, string target, bool allowCrossVolume)
    {
        var fullSource = Path.GetFullPath(source);
        using var handle = CreateFileW(Win32Name(fullSource), DELETE | GENERIC_READ | FILE_READ_ATTRIBUTES, FILE_SHARE_READ, IntPtr.Zero, OPEN_EXISTING, FILE_FLAG_OPEN_REPARSE_POINT, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            var err = Marshal.GetLastWin32Error();
            if (err is ERROR_FILE_NOT_FOUND or ERROR_PATH_NOT_FOUND) return (ConversationMove.Missing, err);
            if (err is ERROR_SHARING_VIOLATION or ERROR_LOCK_VIOLATION) return (ConversationMove.Locked, err);
            return (ConversationMove.Failed, err);
        }
        FileIdentity? sourceId;
        long sourceLength;
        try
        {
            var attr = File.GetAttributes(handle);
            if (attr.HasFlag(FileAttributes.Directory) || attr.HasFlag(FileAttributes.ReparsePoint)) return (ConversationMove.Link, 0);
            sourceId = ReadId(handle);
            if (expectedId is { } want && sourceId != want) return (ConversationMove.Changed, 0);
            if (roots.Length > 0 && !roots.Any(r => FoldersAbove(r, fullSource) == Above.Clear && CanonicalUnderRoot(handle, r)))
                return (ConversationMove.Link, 0);
            sourceLength = RandomAccess.GetLength(handle);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException) { return (ConversationMove.Failed, 0); }

        var fullTarget = Path.GetFullPath(target);
        var targetFolder = Path.GetDirectoryName(fullTarget)!;
        using var held = CreateFileW(Win32Name(targetFolder), FILE_READ_ATTRIBUTES, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, FILE_FLAG_OPEN_REPARSE_POINT | FILE_FLAG_BACKUP_SEMANTICS, IntPtr.Zero);
        if (held.IsInvalid) return (ConversationMove.Failed, Marshal.GetLastWin32Error());
        string canonicalTarget;
        FileIdentity? targetDirId;
        try
        {
            var attr = File.GetAttributes(held);
            if (!attr.HasFlag(FileAttributes.Directory) || attr.HasFlag(FileAttributes.ReparsePoint) || LinkOnTheWay(targetFolder))
                return (ConversationMove.Link, 0);
            targetDirId = ReadId(held);
            if (FinalPathOf(held) is not { } targetDirCanon) return (ConversationMove.Failed, 0);
            canonicalTarget = Path.Combine(targetDirCanon, Path.GetFileName(fullTarget));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException) { return (ConversationMove.Failed, 0); }

        if (sourceId is { } sid && targetDirId is { } tid && sid.Volume == tid.Volume)
        {
            var e = RenameByHandle(handle, canonicalTarget);
            if (e == 0) return (ConversationMove.Moved, 0);
            if (e is ERROR_FILE_EXISTS or ERROR_ALREADY_EXISTS) return (ConversationMove.Exists, e);
            if (e is ERROR_SHARING_VIOLATION or ERROR_LOCK_VIOLATION) return (ConversationMove.Locked, e);
            return (ConversationMove.Failed, e);
        }
        if (!allowCrossVolume) return (ConversationMove.Failed, ERROR_NOT_SAME_DEVICE);

        // Cross-volume move: copy directly from the open source handle into a CreateNew target,
        // flush to disk, then mark the open source handle for deletion.
        try
        {
            using (var dst = new FileStream(canonicalTarget, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                var buffer = new byte[65536];
                long offset = 0;
                while (offset < sourceLength)
                {
                    var n = RandomAccess.Read(handle, buffer, offset);
                    if (n <= 0) break;
                    dst.Write(buffer, 0, n);
                    offset += n;
                }
                dst.Flush(flushToDisk: true);
                if (offset != sourceLength) return (ConversationMove.Failed, 0);
            }
        }
        catch (IOException ex) when ((ex.HResult & 0xFFFF) is ERROR_FILE_EXISTS or ERROR_ALREADY_EXISTS)
        {
            return (ConversationMove.Exists, ex.HResult & 0xFFFF);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (ConversationMove.Failed, ex.HResult & 0xFFFF);
        }

        var info = new DispositionInfo { DeleteFile = 1 };
        if (SetFileInformationByHandle(handle, FileDispositionInfoClass, ref info, (uint)Marshal.SizeOf<DispositionInfo>()))
            return (ConversationMove.Moved, 0);
        return (ConversationMove.Failed, Marshal.GetLastWin32Error());
    }

    /// <summary>
    /// Reads UTF-8 text from a file through a single validated handle: checks no reparse point, optional
    /// expected FileIdentity, and canonical root containment before reading from that exact handle.
    /// </summary>
    internal static (bool Ok, string? Text, FileIdentity? Id, string? CanonicalPath) ReadFileByValidatedHandle(
        string source, string[] roots, FileIdentity? expectedId = null)
    {
        string full;
        try { full = Path.GetFullPath(source); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return (false, null, null, null); }
        using var handle = CreateFileW(Win32Name(full), GENERIC_READ | FILE_READ_ATTRIBUTES, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE, IntPtr.Zero, OPEN_EXISTING, FILE_FLAG_OPEN_REPARSE_POINT, IntPtr.Zero);
        if (handle.IsInvalid) return (false, null, null, null);
        try
        {
            var attr = File.GetAttributes(handle);
            if (attr.HasFlag(FileAttributes.Directory) || attr.HasFlag(FileAttributes.ReparsePoint)) return (false, null, null, null);
            var id = ReadId(handle);
            if (expectedId is { } want && id != want) return (false, null, id, null);
            if (roots.Length > 0 && !roots.Any(r => FoldersAbove(r, full) == Above.Clear && CanonicalUnderRoot(handle, r)))
                return (false, null, id, null);
            var canon = FinalPathOf(handle);
            var length = RandomAccess.GetLength(handle);
            if (length > int.MaxValue / 2) return (false, null, id, canon);
            var bytes = new byte[length];
            long offset = 0;
            while (offset < length)
            {
                var n = RandomAccess.Read(handle, bytes.AsSpan((int)offset), offset);
                if (n <= 0) break;
                offset += n;
            }
            var text = new System.Text.UTF8Encoding(false).GetString(bytes, 0, (int)offset);
            if (text.Length > 0 && text[0] == '\uFEFF') text = text[1..];
            return (true, text, id, canon);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException) { return (false, null, null, null); }
    }

    /// <summary>
    /// Creates a new staging directory with a Protected DACL (owner + SYSTEM + Administrators, no inheritance from
    /// parent) on the same volume and verifies its canonical path and FileIdentity through an open handle.
    /// </summary>
    internal static (string Path, FileIdentity Id)? CreateProtectedDirectory(string parent, string prefix)
    {
        if (LinkOnTheWay(parent)) return null;
        var parentCanon = CanonicalPath(parent);
        var parentId = ReadId(parent);
        if (parentCanon is null || parentId is null) return null;
        var driveRoot = Path.GetPathRoot(parentCanon);
        if (string.IsNullOrEmpty(driveRoot) || !SupportsPersistentAcls(driveRoot)) return null;

        string? userSid = null;
        try { userSid = System.Security.Principal.WindowsIdentity.GetCurrent().User?.Value; }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException) { }
        var sddl = userSid is { Length: > 0 }
            ? $"D:P(A;OICI;FA;;;{userSid})(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)"
            : "D:P(A;OICI;FA;;;OW)(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)";
        if (!ConvertStringSecurityDescriptorToSecurityDescriptorW(sddl, 1, out var sd, out _)) return null;
        try
        {
            var sa = new SecurityAttributes { Length = Marshal.SizeOf<SecurityAttributes>(), Descriptor = sd, Inherit = false };
            for (var attempt = 0; attempt < 8; attempt++)
            {
                var path = Path.Combine(parentCanon, prefix + Guid.NewGuid().ToString("N")[..8]);
                if (CreateDirectoryWithSecurity(Win32Name(path), ref sa))
                {
                    using var handle = OpenForAttributes(path);
                    if (handle.IsInvalid) return null;
                    try
                    {
                        var attr = File.GetAttributes(handle);
                        if (!attr.HasFlag(FileAttributes.Directory) || attr.HasFlag(FileAttributes.ReparsePoint)) return null;
                        if (ReadId(handle) is not { } id || id.Volume != parentId.Value.Volume) return null;
                        if (!CanonicalUnderRoot(handle, parentCanon)) return null;
                        return (FinalPathOf(handle) ?? path, id);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException) { return null; }
                }
                if (Marshal.GetLastWin32Error() != ERROR_ALREADY_EXISTS) return null;
            }
            return null;
        }
        finally { LocalFree(sd); }
    }

    internal static bool SupportsPersistentAcls(string root)
    {
        var r = root.EndsWith('\\') ? root : root + "\\";
        return GetVolumeInformationW(r, IntPtr.Zero, 0, IntPtr.Zero, IntPtr.Zero, out var flags, IntPtr.Zero, 0)
            && (flags & FILE_PERSISTENT_ACLS) != 0;
    }

    /// <summary>Kernel-resolved canonical Win32 path of an open handle, with \\?\ stripped.</summary>
    internal static string? FinalPathOf(Microsoft.Win32.SafeHandles.SafeFileHandle handle)
    {
        var sb = new System.Text.StringBuilder(512);
        var len = GetFinalPathNameByHandleW(handle, sb, (uint)sb.Capacity, 0);
        if (len == 0) return null;
        if (len >= sb.Capacity)
        {
            sb.EnsureCapacity((int)len + 2);
            len = GetFinalPathNameByHandleW(handle, sb, (uint)sb.Capacity, 0);
            if (len == 0) return null;
        }
        var raw = sb.ToString(0, (int)Math.Min(len, (uint)sb.Length));
        if (raw.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) raw = @"\\" + raw[8..];
        else if (raw.StartsWith(@"\\?\", StringComparison.Ordinal)) raw = raw[4..];
        return raw.Length > 3 ? raw.TrimEnd('\\') : raw;
    }

    internal static string? CanonicalPath(string path)
    {
        using var handle = OpenForAttributes(path);
        return handle.IsInvalid ? null : FinalPathOf(handle);
    }

    internal static bool CanonicalUnderRoot(Microsoft.Win32.SafeHandles.SafeFileHandle handle, string root)
    {
        if (FinalPathOf(handle) is not { } itemCanon) return false;
        if (CanonicalPath(root) is not { } rootCanon) return false;
        var prefix = rootCanon.TrimEnd('\\') + "\\";
        return itemCanon.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandleW(Microsoft.Win32.SafeHandles.SafeFileHandle hFile, System.Text.StringBuilder lpszFilePath, uint cchFilePath, uint dwFlags);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetVolumeInformationW(string rootPathName, IntPtr volumeNameBuffer, uint volumeNameSize,
        IntPtr serial, IntPtr maxCompLen, out uint fsFlags, IntPtr fsNameBuffer, uint fsNameSize);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ConvertStringSecurityDescriptorToSecurityDescriptorW(string sddl, uint revision, out IntPtr sd, out uint sdSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr LocalFree(IntPtr hMem);

    [StructLayout(LayoutKind.Sequential)]
    private struct SecurityAttributes { public int Length; public IntPtr Descriptor; [MarshalAs(UnmanagedType.Bool)] public bool Inherit; }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "CreateDirectoryW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateDirectoryWithSecurity(string path, ref SecurityAttributes security);

    private const uint GENERIC_READ = 0x80000000, FILE_PERSISTENT_ACLS = 0x00000008;
    private const int ERROR_NOT_SAME_DEVICE = 17, ERROR_SHARING_VIOLATION = 32, ERROR_LOCK_VIOLATION = 33, ERROR_FILE_EXISTS = 80, ERROR_ALREADY_EXISTS = 183;

    private const int FileRenameInfoClass = 3;

    [DllImport("kernel32.dll", SetLastError = true, EntryPoint = "SetFileInformationByHandle")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetFileInformationByHandleRaw(Microsoft.Win32.SafeHandles.SafeFileHandle handle, int infoClass, IntPtr info, uint size);

    /// <summary>FILE_RENAME_INFO with a full NT path ("\??\C:\…"), no replace. Returns 0 or the Windows error.</summary>
    private static int RenameByHandle(Microsoft.Win32.SafeHandles.SafeFileHandle handle, string fullTarget)
    {
        var name = @"\??\" + fullTarget;
        var nameBytes = name.Length * 2;
        // Layout: BOOLEAN (padded to a pointer), HANDLE RootDirectory, DWORD FileNameLength, WCHAR FileName[].
        int lengthOffset = 2 * IntPtr.Size, nameOffset = lengthOffset + 4;
        var size = nameOffset + nameBytes + 2;
        var buffer = Marshal.AllocHGlobal(size);
        try
        {
            for (var i = 0; i < size; i++) Marshal.WriteByte(buffer, i, 0);   // ReplaceIfExists = false, RootDirectory = null
            Marshal.WriteInt32(buffer, lengthOffset, nameBytes);
            Marshal.Copy(name.ToCharArray(), 0, buffer + nameOffset, name.Length);
            return SetFileInformationByHandleRaw(handle, FileRenameInfoClass, buffer, (uint)size) ? 0 : Marshal.GetLastWin32Error();
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    // ---- deletion through one handle: the item is opened once (never through a link), checked through
    // that handle and marked for deletion through it, so the path is not resolved a second time.

    private enum HandleDelete { Deleted, Gone, Changed, Failed, Stopped }

    private const uint DELETE = 0x00010000, FILE_READ_ATTRIBUTES = 0x80, FILE_WRITE_ATTRIBUTES = 0x100, FILE_SHARE_READ = 0x1, FILE_SHARE_WRITE = 0x2, FILE_SHARE_DELETE = 0x4,
        OPEN_EXISTING = 3, FILE_FLAG_BACKUP_SEMANTICS = 0x02000000, FILE_FLAG_OPEN_REPARSE_POINT = 0x00200000;
    private const int FileDispositionInfoClass = 4, ERROR_FILE_NOT_FOUND = 2, ERROR_PATH_NOT_FOUND = 3, ERROR_DIR_NOT_EMPTY = 145;

    [StructLayout(LayoutKind.Sequential)] private struct DispositionInfo { public byte DeleteFile; }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetFileInformationByHandle(Microsoft.Win32.SafeHandles.SafeFileHandle handle, int infoClass, ref DispositionInfo info, uint size);

    private static string Win32Name(string path) => path.StartsWith(@"\\", StringComparison.Ordinal) ? path : path.Length >= 248 || NeedsExtended(path) ? @"\\?\" + path : path;

    /// <summary>
    /// A path with a part ending in a dot or a space: Windows and .NET cut those characters from a
    /// normal path, so the file cannot be opened or deleted that way (not even by the Explorer). Only the extended
    /// form (\\?\ prefix) names it exactly.
    /// </summary>
    internal static bool NeedsExtended(string path)
    {
        foreach (var part in path.Split('\\'))
            if (part.Length > 0 && part is not "." and not ".." && (part[^1] is '.' or ' ')) return true;
        return false;
    }

    /// <summary>The path with the \\?\ prefix when its name needs it (or it is long); a path that already has one stays.</summary>
    internal static string Ext(string path) => Win32Name(path);

    /// <summary>The same path without the \\?\ prefix that Ext (or a listing made through it) put there; UNC stays as it is.</summary>
    internal static string Plain(string path) =>
        path.StartsWith(@"\\?\", StringComparison.Ordinal) && !path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase) ? path[4..] : path;

    // ---- file identity: volume serial number + file id, read through a handle opened only for attributes.

    private const int FileIdInfoClass = 18;

    [StructLayout(LayoutKind.Sequential)] private struct FileIdInfo { public ulong VolumeSerialNumber; public ulong IdLow; public ulong IdHigh; }

    // BY_HANDLE_FILE_INFORMATION; FILETIME is two DWORDs, kept as uints so the layout has no padding.
    [StructLayout(LayoutKind.Sequential)]
    private struct ByHandleInfo { public uint Attributes, C1, C2, A1, A2, W1, W2, VolumeSerialNumber, SizeHigh, SizeLow, Links, IndexHigh, IndexLow; }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandleEx(Microsoft.Win32.SafeHandles.SafeFileHandle handle, int infoClass, out FileIdInfo info, uint size);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(Microsoft.Win32.SafeHandles.SafeFileHandle handle, out ByHandleInfo info);

    /// <summary>Volume and file id of an open handle: FileIdInfo first, the older index pair as fallback; null when neither answers.</summary>
    internal static FileIdentity? ReadId(Microsoft.Win32.SafeHandles.SafeFileHandle handle)
    {
        if (GetFileInformationByHandleEx(handle, FileIdInfoClass, out var ex, (uint)Marshal.SizeOf<FileIdInfo>()))
            return new FileIdentity(ex.VolumeSerialNumber, ex.IdLow, ex.IdHigh);
        if (GetFileInformationByHandle(handle, out var old))
            return new FileIdentity(old.VolumeSerialNumber, ((ulong)old.IndexHigh << 32) | old.IndexLow, 0);
        return null;
    }

    /// <summary>A handle for reading attributes and identity only, on a file or a folder, never following a link.</summary>
    private static Microsoft.Win32.SafeHandles.SafeFileHandle OpenForAttributes(string path) =>
        CreateFileW(Win32Name(path), FILE_READ_ATTRIBUTES, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE, IntPtr.Zero, OPEN_EXISTING, FILE_FLAG_OPEN_REPARSE_POINT | FILE_FLAG_BACKUP_SEMANTICS, IntPtr.Zero);

    /// <summary>
    /// Reads the identity of a file, a folder or a link itself without following it.
    /// </summary>
    internal static FileIdentity? ReadId(string path)
    {
        using var handle = OpenForAttributes(path);
        return handle.IsInvalid ? null : ReadId(handle);
    }

    private static HandleDelete DeleteByHandle(string path, bool directory, Func<Microsoft.Win32.SafeHandles.SafeFileHandle, bool> unchanged, bool clearReadOnly = false, Func<bool>? stopped = null)
    {
        var name = Win32Name(path);
        // A file is opened without sharing write or delete, so nobody changes or renames it while it is checked.
        var share = directory ? FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE : FILE_SHARE_READ;
        var flags = FILE_FLAG_OPEN_REPARSE_POINT | (directory ? FILE_FLAG_BACKUP_SEMANTICS : 0);
        var access = DELETE | FILE_READ_ATTRIBUTES | (clearReadOnly ? FILE_WRITE_ATTRIBUTES : 0);
        using var handle = CreateFileW(name, access, share, IntPtr.Zero, OPEN_EXISTING, flags, IntPtr.Zero);
        if (handle.IsInvalid)
            return Marshal.GetLastWin32Error() is ERROR_FILE_NOT_FOUND or ERROR_PATH_NOT_FOUND ? HandleDelete.Gone : HandleDelete.Failed;
        FileAttributes? restore = null;
        try
        {
            var attributes = File.GetAttributes(handle);
            if (attributes.HasFlag(FileAttributes.Directory) != directory || !unchanged(handle)) return HandleDelete.Changed;
            // The read-only flag is cleared through this same handle, never by path.
            if (clearReadOnly && attributes.HasFlag(FileAttributes.ReadOnly))
            {
                var cleared = attributes & ~(FileAttributes.ReadOnly | FileAttributes.Directory | FileAttributes.ReparsePoint);
                File.SetAttributes(handle, cleared == 0 ? FileAttributes.Normal : cleared);
                restore = attributes & ~(FileAttributes.Directory | FileAttributes.ReparsePoint);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException) { return HandleDelete.Failed; }
        // "Parar" is looked at after every check, immediately before the removal itself.
        var halted = stopped?.Invoke() == true;
        var info = new DispositionInfo { DeleteFile = 1 };
        if (!halted && SetFileInformationByHandle(handle, FileDispositionInfoClass, ref info, (uint)Marshal.SizeOf<DispositionInfo>())) return HandleDelete.Deleted;   // removed when the handle closes
        var error = halted ? 0 : Marshal.GetLastWin32Error();
        if (restore is { } back)
        {
            try { File.SetAttributes(handle, back); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException) { }
        }
        if (halted) return HandleDelete.Stopped;
        return error == ERROR_DIR_NOT_EMPTY ? HandleDelete.Changed : HandleDelete.Failed;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 8)]
    private struct RecycleInfo { public uint Size; public long Bytes; public long Items; }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern int SHQueryRecycleBinW(string? root, ref RecycleInfo info);

    /// <summary>Windows Recycle Bin on every drive: size and item count (null when Windows does not answer). Only shown.</summary>
    public static (long Bytes, long Items)? RecycleBin()
    {
        var info = new RecycleInfo { Size = (uint)Marshal.SizeOf<RecycleInfo>() };
        return SHQueryRecycleBinW(null, ref info) == 0 ? (info.Bytes, info.Items) : null;
    }

    /// <summary>Opens the Windows Recycle Bin in Explorer (QuotaDesk never empties it).</summary>
    public static void OpenRecycleBin()
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", "shell:RecycleBinFolder") { UseShellExecute = true })?.Dispose(); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { }
    }

    public static string Size(long bytes) => bytes >= 1L << 30 ? $"{bytes / 1073741824d:0.0} GB" : bytes >= 1 << 20 ? $"{bytes / 1048576d:0} MB" : $"{Math.Max(0, bytes) / 1024d:0} KB";

    // ---------------------------------------------------------------- sweep through Claude Code

    /// <summary>
    /// The instructions Claude receives. Written once for a review folder and then left alone, so the user's own edits
    /// are kept; written again when the review folder changes, or the rules would still point at the old one.
    /// </summary>
    public static string EnsureInstructions(string folder)
    {
        var path = InstructionsPath;
        var mark = $"<!-- pasta de revisão: {folder} -->";
        try { if (File.Exists(path) && File.ReadLines(path).FirstOrDefault() == mark) return path; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var drive = Path.GetPathRoot(folder) ?? throw new IOException("Pasta sem volume.");
        File.WriteAllText(path, mark + Environment.NewLine + $"""
            # Varredura de limpeza do disco {drive.TrimEnd('\\')}

            Liste arquivos temporários sem uso no disco {drive}. Indique caminho, tamanho e motivo.
            Preserve arquivos recentes, documentos, pastas de sistema e arquivos em uso. Ignore itens duvidosos.
            Aguarde aprovação da seleção e mova somente os itens aprovados para {folder} em uma subpasta datada.
            Preserve os caminhos relativos e registre origem e destino em LEIA-ME.txt. Não exclua arquivos.
            """);
        return path;
    }

    /// <summary>Is the Claude Code command line installed? Without it the sweep is handed over by the clipboard.</summary>
    public static bool HasClaudeCli => FindClaude() is not null;

    /// <summary>The request to paste into a Claude conversation opened on the drive, when there is no command line.</summary>
    public static string? SweepPrompt(string folder)
    {
        try { return $"Leia o arquivo {EnsureInstructions(folder)} e execute a varredura de limpeza descrita nele."; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>
    /// The small script the terminal runs: go to the drive, start Claude Code with the request. A script instead of a
    /// long command line because "cmd /k" drops the outer quotes of a line that has more than one quoted part, which
    /// broke the call (the terminal opened and Claude never started).
    /// </summary>
    internal static string WriteLauncher(string claude, string folder)
    {
        var instructions = EnsureInstructions(folder);
        var drive = Path.GetPathRoot(Path.GetFullPath(folder)) ?? throw new IOException("Pasta sem volume.");
        var path = Path.Combine(Path.GetDirectoryName(instructions)!, "varredura.cmd");
        // The request only points at the file: no quoting trouble, and the user can edit the rules there.
        var prompt = $"Leia o arquivo {instructions} e execute a varredura de limpeza descrita nele.";
        // The terminal checks again where Claude Code is: it sees the computer as it is, and says so when the command
        // is missing instead of leaving an error on a black window.
        File.WriteAllText(path, string.Join("\r\n",
            "@echo off",
            "chcp 65001 >nul",
            "title QuotaDesk - varredura",
            $"cd /d \"{drive}\"",
            $"set \"CLAUDE={claude}\"",
            "if not exist \"%CLAUDE%\" for /f \"delims=\" %%i in ('where claude.cmd 2^>nul') do set \"CLAUDE=%%i\"",
            "if not exist \"%CLAUDE%\" for /f \"delims=\" %%i in ('where claude.exe 2^>nul') do set \"CLAUDE=%%i\"",
            "if not exist \"%CLAUDE%\" (",
            "  echo.",
            "  echo  O Claude Code no terminal nao esta instalado neste computador.",
            "  echo  Para instalar, rode:  npm install -g @anthropic-ai/claude-code",
            "  echo  Depois clique na vassoura do QuotaDesk de novo.",
            "  echo.",
            "  pause",
            "  exit /b 1",
            ")",
            "echo.",
            "echo  QuotaDesk - varredura do disco",
            "echo  O Claude vai procurar o que nao e mais usado e mostrar uma lista.",
            "echo  Leia a lista e responda escrevendo, por exemplo: pode mover tudo",
            "echo  Nada e apagado: o que voce aprovar vai para a pasta de revisao.",
            "echo  Se ele abrir parado, cole o pedido com Ctrl+V e aperte Enter.",
            "echo.",
            $"call \"%CLAUDE%\" \"{prompt}\"",
            ""), new System.Text.UTF8Encoding(false));
        return path;
    }

    /// <summary>Opens a terminal with Claude Code on the drive. Returns an explanation when it cannot.</summary>
    public static string? StartSweep(string folder)
    {
        var claude = FindClaude();
        if (claude is null) return "O Claude Code (comando \"claude\") não foi encontrado neste computador.";
        string launcher;
        try { launcher = WriteLauncher(claude, folder); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return "Não foi possível gravar as instruções da varredura."; }
        try
        {
            var terminal = FindOnPath("wt.exe");
            var start = terminal is not null
                ? new System.Diagnostics.ProcessStartInfo(terminal, $"cmd /k \"{launcher}\"")
                : new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/k \"{launcher}\"");
            start.UseShellExecute = true;
            System.Diagnostics.Process.Start(start)?.Dispose();
            return null;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { return "Não foi possível abrir o terminal: " + ex.Message; }
    }

    /// <summary>
    /// The Claude Code command. A program started at logon or by an installer can carry an older PATH than the
    /// terminal's, so the usual install places and the PATH saved in the registry are looked at too.
    /// </summary>
    internal static string? FindClaude()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var places = new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "npm", "claude.cmd"),
            Path.Combine(home, ".local", "bin", "claude.exe"),
            Path.Combine(home, ".claude", "local", "claude.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WinGet", "Links", "claude.exe"),
        };
        var saved = string.Join(';', Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.User), Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.Machine));
        return FindOnPath("claude.cmd") ?? FindOnPath("claude.exe") ?? places.FirstOrDefault(File.Exists)
            ?? FindOnPath("claude.cmd", saved) ?? FindOnPath("claude.exe", saved);
    }

    private static string? FindOnPath(string file, string? path = null)
    {
        foreach (var dir in Environment.ExpandEnvironmentVariables(path ?? Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            try
            {
                var candidate = Path.Combine(dir, file);
                if (File.Exists(candidate)) return candidate;
            }
            catch (ArgumentException) { }
        }
        return null;
    }
}

/// <summary>
/// Shows what will be deleted from the review folder and asks. Nothing is removed before the red button, and only
/// the files measured for this list go.
/// </summary>
internal sealed class CleanupDialog : DarkForm
{
    private readonly string _folder;
    private readonly Label _summary, _binInfo;
    private readonly ListBox _list;
    private readonly CheckBox _folderBox;
    private readonly Button _delete, _bin;
    private readonly CancellationTokenSource _cancel = new();
    private DiskCleanup.Inventory? _measured;
    private long _folderBytes;
    private bool _working;

    private readonly Label _title, _warning;
    private readonly Button _close, _open;
    private readonly float? _fixedScale;

    /// <summary>
    /// One grid for the whole dialog, in logical pixels: 24 of margin on every side, 12 between related lines,
    /// 20 between blocks, buttons 38 tall on a common baseline 24 above the bottom edge.
    /// </summary>
    private void Arrange(float s)
    {
        _arranged = s;
        int Px(float v) => (int)Math.Round(v * s);
        const int margin = 24, width = 580, inner = width - 2 * margin;
        var family = Theme.InterfaceFace;
        // Text stays in points: Windows sizes a point font for the monitor the window is on. Boxes and gaps take the factor.
        Font = new Font(family, 10f);
        _title.Font = new Font(family, 14f, FontStyle.Bold);
        _summary.Font = _folderBox.Font = _warning.Font = _binInfo.Font = new Font(family, 10f);
        _delete.Font = _close.Font = _open.Font = _bin.Font = new Font(family, 10f, FontStyle.Bold);
        _list.Font = new Font(family, 9.5f);

        Bar.Height = Px(TitleBar.LogicalHeight);
        var y = TitleBar.LogicalHeight + margin;
        void Place(Control c, int height, int gapAfter, int x = margin, int w = inner)
        {
            c.SetBounds(Px(x), Px(y), Px(w), Px(height));
            y += height + gapAfter;
        }
        Place(_title, 28, 8);
        Place(_summary, 40, 20);
        Place(_folderBox, 24, 8);
        Place(_list, 176, 16);
        const int binWidth = 232;
        _bin.SetBounds(Px(margin), Px(y), Px(binWidth), Px(30));
        _binInfo.SetBounds(Px(margin + binWidth + 12), Px(y), Px(inner - binWidth - 12), Px(30));
        y += 30 + 12;
        Place(_warning, 20, 24);
        const int buttonHeight = 38, gap = 12, deleteWidth = 150, closeWidth = 112, openWidth = 144;
        _open.SetBounds(Px(margin), Px(y), Px(openWidth), Px(buttonHeight));
        _close.SetBounds(Px(width - margin - closeWidth), Px(y), Px(closeWidth), Px(buttonHeight));
        _delete.SetBounds(Px(width - margin - closeWidth - gap - deleteWidth), Px(y), Px(deleteWidth), Px(buttonHeight));
        _fixed = new Size(Px(width), Px(y + buttonHeight + margin));
        ClientSize = _fixed;
    }

    private Size _fixed;

    /// <summary>One size per screen scale; Windows' own proposal on a monitor change counts a caption that is not there.</summary>
    protected override void SetBoundsCore(int x, int y, int width, int height, BoundsSpecified specified)
    {
        if (_fixed.IsEmpty) base.SetBoundsCore(x, y, width, height, specified);
        else base.SetBoundsCore(x, y, _fixed.Width, _fixed.Height, specified | BoundsSpecified.Size);
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        e.Cancel = true; // the window sizes itself; Windows' suggested rectangle assumes a caption it does not have
        base.OnDpiChanged(e);
        if (_fixedScale is null) Arrange(e.DeviceDpiNew / 96f);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        FollowMonitor();
    }

    protected override void OnShown(EventArgs e) { base.OnShown(e); FollowMonitor(); }
    protected override void OnLocationChanged(EventArgs e) { base.OnLocationChanged(e); FollowMonitor(); }

    /// <summary>
    /// Asks Windows which scale this window really has. It may be born on, or dragged to, a monitor with another
    /// scale than the primary one, and the "DPI changed" notice does not always come for a window that scales itself.
    /// </summary>
    private void FollowMonitor()
    {
        if (_fixedScale is not null || !IsHandleCreated || _following) return;
        var dpi = GetDpiForWindow(Handle);
        if (dpi == 0 || Math.Abs(dpi / 96f - _arranged) < 0.01f) return;
        _following = true;
        try { Arrange(dpi / 96f); } finally { _following = false; }
    }

    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr window);
    private float _arranged;
    private bool _following;

    public CleanupDialog(string folder, float? scale = null) : base("Esvaziar pasta de revisão")
    {
        _folder = folder;
        _fixedScale = scale;
        StartPosition = FormStartPosition.CenterScreen;
        // Laid out by hand from the monitor's scale (see Arrange): automatic scaling resized the text and the
        // window differently, which left the buttons against the bottom edge on a 150% screen.
        AutoScaleMode = AutoScaleMode.None;

        var problem = DiskCleanup.FolderProblem(folder);
        var title = _title = new PlainLabel { Text = "Apagar definitivamente" };
        _summary = new PlainLabel { Text = "Medindo…", ForeColor = Theme.Label };
        _folderBox = new DarkCheckBox { Text = $"Pasta de revisão: {folder}", Checked = problem is null, Enabled = problem is null, FlatStyle = FlatStyle.Flat, AutoEllipsis = true };
        _list = new ListBox { BackColor = Theme.Skin(Color.FromArgb(18, 21, 34)), ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle, IntegralHeight = false, SelectionMode = SelectionMode.None };
        if (problem is not null) _list.Items.Add(problem);
        _bin = new Button { Text = "Abrir Lixeira do Windows", FlatStyle = FlatStyle.Flat, ForeColor = Theme.Text };
        _binInfo = new Label { Text = "", ForeColor = Theme.TextDim, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true };
        var warning = _warning = new PlainLabel { Text = "Exclusão definitiva: não dá para desfazer.", ForeColor = Theme.Amber };
        _delete = new Button { Text = "Apagar tudo", FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(150, 30, 50), ForeColor = Color.White, Enabled = false };
        _delete.Paint += (_, e) => DarkPaint.Disabled(_delete, e.Graphics, Theme.Skin(Color.FromArgb(16, 18, 30)), Theme.Skin(Color.FromArgb(52, 57, 86)), Color.FromArgb(122, 128, 164));
        var cancel = _close = new Button { Text = "Cancelar", FlatStyle = FlatStyle.Flat, ForeColor = Theme.Text, DialogResult = DialogResult.Cancel };
        var open = _open = new Button { Text = "Abrir a pasta", FlatStyle = FlatStyle.Flat, ForeColor = Theme.Text, Enabled = problem is null };
        _delete.FlatAppearance.BorderColor = Color.FromArgb(210, 60, 84);
        cancel.FlatAppearance.BorderColor = open.FlatAppearance.BorderColor = _bin.FlatAppearance.BorderColor = Theme.Skin(Color.FromArgb(70, 80, 108));
        Arrange(scale ?? DeviceDpi / 96f);
        open.Click += (_, _) =>
        {
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(_folder) { UseShellExecute = true })?.Dispose(); }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { }
        };
        _bin.Click += (_, _) => DiskCleanup.OpenRecycleBin();
        _delete.Click += async (_, _) => { if (!_working) await DeleteAsync(); };
        _folderBox.CheckedChanged += (_, _) => UpdateSummary();
        Controls.AddRange([title, _summary, _folderBox, _list, _bin, _binInfo, warning, _delete, cancel, open]);
        CancelButton = cancel;
        Shown += async (_, _) => await MeasureAsync(problem is null);
        FormClosed += (_, _) => _cancel.Cancel();
    }

    private async Task MeasureAsync(bool folderOk)
    {
        try
        {
            var measured = folderOk ? await Task.Run(() => DiskCleanup.Take(_folder, _cancel.Token)) : null;
            var bin = await Task.Run(DiskCleanup.RecycleBin);
            if (IsDisposed) return;
            _measured = measured;
            _folderBytes = measured?.Files.Sum(f => f.Bytes) ?? 0;
            foreach (var e in (measured?.Entries ?? []).OrderByDescending(e => e.Bytes))
                _list.Items.Add($"{DiskCleanup.Size(e.Bytes),9}  {e.Name}{(e.IsFolder ? $"  ({e.Files:N0} arquivo{(e.Files == 1 ? "" : "s")})" : "")}");
            if (folderOk && measured is { Entries.Count: 0 }) _list.Items.Add("A pasta de revisão está vazia.");
            _binInfo.Text = bin is { } b ? $"tem {DiskCleanup.Size(b.Bytes)} · não é mexida aqui" : "não é mexida aqui";
            UpdateSummary();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _summary.Text = "Não foi possível medir: " + ex.Message; }
    }

    private void UpdateSummary()
    {
        if (_measured is null || _working) return;
        var files = _measured.Files.Count;
        var any = _folderBox.Checked && (files > 0 || _measured.Folders.Count > 0 || _measured.Links.Count > 0);
        _summary.Text = !_folderBox.Checked ? "Nada marcado para apagar."
            : files > 0 ? $"Serão apagados {files:N0} arquivo{(files == 1 ? "" : "s")} ({DiskCleanup.Size(_folderBytes)}).\nSó o que foi medido agora; o que chegar depois fica."
            : any ? "Só há pastas vazias ou atalhos para tirar." : "Não há nada para apagar.";
        _delete.Enabled = any;
    }

    private async Task DeleteAsync()
    {
        if (_measured is null) return;
        _working = true;
        // Disabled controls are drawn in dark grey on this dark window and cannot be read: they stay lit and locked.
        _folderBox.AutoCheck = false;
        _delete.Text = "Apagando…";
        _close.Text = "Aguarde…";
        _summary.Text = "Apagando… pode levar alguns minutos.";
        _summary.ForeColor = Theme.Amber;
        DiskCleanup.EmptyResult? result = null;
        string? error = null;
        var measured = _measured;
        try { if (_folderBox.Checked) result = await Task.Run(() => DiskCleanup.Empty(_folder, measured)); }
        // The folder went away since it was measured (a drive unplugged), or Windows refused to list it.
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException) { error = ex.Message; }
        finally { _working = false; }
        if (IsDisposed) return;
        _list.Items.Clear();
        var failed = result?.Failed ?? [];
        foreach (var path in failed.Take(50)) _list.Items.Add("não apagado (em uso?): " + path);
        // What stayed on purpose: changed after the measure, or no way to confirm it was the same item.
        foreach (var path in (result?.Kept ?? []).Take(50)) _list.Items.Add("ficou (mudou ou não deu para confirmar): " + path);
        var freed = result?.Freed ?? 0;
        var changed = result?.Changed ?? 0;
        var expected = measured.Files.Count;
        _summary.Text = error is not null ? $"Parou antes do fim: {error}\nApagados até aqui: {DiskCleanup.Size(freed)}."
            : $"Apagados {result?.Deleted ?? 0:N0} arquivos ({DiskCleanup.Size(freed)})." +
              (failed.Count > 0 ? $"\n{failed.Count} itens não puderam ser apagados (listados abaixo)." : "") +
              (changed > 0 ? $"\n{changed} ficaram: mudaram depois da medição ou não deu para confirmar que eram os mesmos." : "");
        // Green only when everything measured really went.
        var complete = error is null && failed.Count == 0 && changed == 0 && (result?.Deleted ?? 0) >= expected;
        _summary.ForeColor = complete ? Theme.Green : Theme.Amber;
        CancelButton = null;
        _delete.Text = "Apagar tudo";
        _delete.Enabled = false;
        _close.Text = "Fechar";
    }

    /// <summary>The deletion cannot be stopped half way: while it runs the window stays, so its result is always seen.</summary>
    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (_working && e.CloseReason is not (CloseReason.WindowsShutDown or CloseReason.ApplicationExitCall or CloseReason.TaskManagerClosing)) e.Cancel = true;   // the X, Esc and the Cancel button alike
        base.OnFormClosing(e);
    }
}
