using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text;
using AIUsageMonitor;

namespace QuotaDesk.Desktop;

/// <summary>
/// The only way this app changes a settings file that others also write: ~/.claude/settings.json (statusLine and hooks)
/// and QuotaDesk's own settings.json. One change at a time per physical destination, made over the exact bytes that were read:
/// the file is read again right before the swap, and a file that changed meanwhile is left alone. The new text is
/// written to a file of its own that only the user can read and then renamed over the real one (the target, when the
/// path is a link), with the mode it had. Undoing only happens while the file still is what was published here.
/// Nobody else takes part in this lock, so between the last reading and the rename there is still an instant in which
/// another program's write would be lost; no file system call closes it without that program's help.
/// </summary>
internal static class SettingsFile
{
    public enum State
    {
        /// <summary>Published (and confirmed).</summary>
        Done,
        /// <summary>The edit itself said no; nothing was written.</summary>
        Refused,
        /// <summary>Somebody else changed the file before the swap; it stays as they left it.</summary>
        Changed,
        /// <summary>Published, and somebody else wrote right after: their text stays.</summary>
        ChangedAfter,
        /// <summary>Published, not confirmed, and put back as it was.</summary>
        Undone,
        /// <summary>The system refused something; <see cref="Result.Problem"/> says what.</summary>
        Failed
    }

    public sealed record Result(State State, string? Problem = null, string? Backup = null, bool Published = false);

    /// <summary>What an edit answers: the new text, or why there is none.</summary>
    public readonly record struct Edit(string? Text, string? Refusal)
    {
        public static Edit To(string text) => new(text, null);
        public static Edit No(string why) => new(null, why);
    }

    private const UnixFileMode Private = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    private static readonly StringComparer Paths = OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    private static readonly ConcurrentDictionary<string, object> Gates = new(Paths);

    private static object GateFor(string target) => Gates.GetOrAdd(target, static _ => new object());

    private static bool PathError(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException;

    /// <summary>Tests only: called with the lock held, right before the last reading and right after the swap.</summary>
    internal static Action<string>? BeforeCommitForTests { get; set; }
    internal static Action<string>? AfterCommitForTests { get; set; }

    /// <summary>Several steps (look, key or script, change) as one operation of the app; a Commit inside is part of it.</summary>
    public static T Exclusive<T>(string path, Func<string, T> operation, Func<Result, T> failure)
    {
        string target;
        try { target = Resolve(path); }
        catch (Exception ex) when (PathError(ex)) { return failure(new(State.Failed, ex.Message)); }

        lock (GateFor(target))
        {
            try
            {
                if (!Paths.Equals(Resolve(path), target)) return failure(new(State.Changed));
            }
            catch (Exception ex) when (PathError(ex)) { return failure(new(State.Failed, ex.Message)); }
            return operation(target);
        }
    }

    /// <param name="path">The file as the user knows it (may be a link).</param>
    /// <param name="edit">Given the text (null: no file), answers the new one.</param>
    /// <param name="backup">Given the bytes and the mode of the file before, keeps a copy and answers its path.</param>
    /// <param name="verify">Looked at after the swap; false undoes this change.</param>
    public static Result Commit(string path, Func<string?, Edit> edit, Func<byte[], UnixFileMode?, string?>? backup, Func<bool>? verify = null, string? lockedTarget = null)
    {
        string target;
        try { target = lockedTarget ?? Resolve(path); }
        catch (Exception ex) when (PathError(ex)) { return new(State.Failed, ex.Message); }

        lock (GateFor(target))
        {
            string? temporary = null, copy = null;
            var published = false;
            try
            {
                if (!Paths.Equals(Resolve(path), target)) return new(State.Changed);
                var before = Read(target);
                var mode = ModeOf(target, before);
                var answer = edit(before is null ? null : Decode(before));
                if (answer.Text is not { } text) return new(State.Refused, answer.Refusal);
                var after = new UTF8Encoding(false).GetBytes(text);

                temporary = WriteBeside(target, after, mode);
                if (before is not null && backup is not null) copy = backup(before, mode);
                BeforeCommitForTests?.Invoke(path);
                if (!Swap(path, ref temporary, target, before, mode)) return new(State.Changed, "o arquivo mudou durante a operação", copy);
                published = true;
                AfterCommitForTests?.Invoke(path);

                if (!Paths.Equals(Resolve(path), target) || !Same(Read(target), after)) return new(State.ChangedAfter, "outro programa gravou o arquivo logo depois", copy, true);
                if (verify is null || verify()) return new(State.Done, null, copy, true);
                return Undo(path, target, before, after, mode)
                    ? new(State.Undone, "a gravação não pôde ser confirmada", copy)
                    : new(State.ChangedAfter, "outro programa gravou o arquivo logo depois", copy, true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException
                                           or InvalidOperationException or System.Text.Json.JsonException)
            {
                return new(State.Failed, ex.Message, copy, published);
            }
            finally { Discard(temporary); }
        }
    }

    /// <summary>A file of the app's own, written whole: private while it is being written, then with the mode asked for.</summary>
    public static void Replace(string path, byte[] bytes, UnixFileMode mode)
    {
        string? temporary = null;
        try
        {
            temporary = WriteBeside(path, bytes, mode);
            Move(temporary, path, overwrite: true);
            temporary = null;
        }
        finally { Discard(temporary); }
    }

    /// <summary>A copy that did not exist before ("-2", "-3"… when the name is taken), readable and writable only by the owner on Unix.</summary>
    public static string NewCopy(string path, byte[] bytes)
    {
        for (var n = 1; ; n++)
        {
            var copy = n == 1 ? path : $"{path}-{n}";
            try { Create(copy, bytes, Private); return copy; }
            catch (IOException) when (File.Exists(copy) && n < 1000) { }
        }
    }

    /// <summary>Where the file really is: people who keep their settings in a repository have a link in its place.</summary>
    internal static string Resolve(string path)
    {
        if (OperatingSystem.IsWindows()) return ResolveWindows(Path.GetFullPath(path), 0);

        // Let the kernel walk the links before interpreting any relative components.
        var target = RealPath(path, out var error);
        if (target is not null) return target;

        const int noEntry = 2; // ENOENT on Linux and macOS
        if (error == noEntry && Path.GetDirectoryName(path) is { } parent)
        {
            var physicalParent = RealPath(parent.Length == 0 ? "." : parent, out _);
            if (physicalParent is not null)
            {
                var leaf = Path.Combine(physicalParent, Path.GetFileName(path));
                try { _ = File.GetAttributes(leaf); }
                catch (FileNotFoundException) { return leaf; }
            }
        }
        throw new IOException("Não foi possível confirmar o destino dos ajustes.");
    }

    private static string ResolveWindows(string path, int depth)
    {
        if (depth >= 64) throw new IOException("Não foi possível confirmar o destino dos ajustes.");
        if (Path.GetDirectoryName(path) is not { } parent) return path;
        var physicalParent = ResolveWindows(parent, depth + 1);
        var leaf = Path.Combine(physicalParent, Path.GetFileName(path));
        FileAttributes attributes;
        try { attributes = File.GetAttributes(leaf); }
        catch (FileNotFoundException) { return leaf; }

        if ((attributes & FileAttributes.ReparsePoint) == 0) return leaf;
        FileSystemInfo entry = (attributes & FileAttributes.Directory) != 0 ? new DirectoryInfo(leaf) : new FileInfo(leaf);
        var destination = entry.ResolveLinkTarget(returnFinalTarget: false)
            ?? throw new IOException("Não foi possível confirmar o destino dos ajustes.");
        var target = ResolveWindows(destination.FullName, depth + 1);
        _ = File.GetAttributes(target);
        return target;
    }

    private static string? RealPath(string path, out int error)
    {
        var pointer = realpath(path, IntPtr.Zero);
        error = Marshal.GetLastPInvokeError();
        if (pointer == IntPtr.Zero) return null;
        try { return Marshal.PtrToStringUTF8(pointer); }
        finally { free(pointer); }
    }

    [DllImport("libc", SetLastError = true)]
    private static extern IntPtr realpath([MarshalAs(UnmanagedType.LPUTF8Str)] string path, IntPtr resolved);

    [DllImport("libc")]
    private static extern void free(IntPtr pointer);

    private static byte[]? Read(string path)
    {
        try { return File.ReadAllBytes(path); }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return null; }
    }

    private static string Decode(byte[] bytes)
    {
        // Strict: bytes that are not UTF-8 would be written back as something else.
        using var reader = new StreamReader(new MemoryStream(bytes), new UTF8Encoding(false, throwOnInvalidBytes: true), detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    private static UnixFileMode? ModeOf(string target, byte[]? content) =>
        OperatingSystem.IsWindows() || content is null ? null : File.GetUnixFileMode(target);

    private static bool Same(byte[]? a, byte[]? b) => a is null ? b is null : b is not null && a.AsSpan().SequenceEqual(b);

    private static void Create(string path, byte[] bytes, UnixFileMode? mode)
    {
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
        // Private from the first instant: what is inside may be a secret.
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = Private;
        using (var stream = new FileStream(path, options))
        {
            try
            {
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
                if (!OperatingSystem.IsWindows() && mode is { } keep) File.SetUnixFileMode(stream.SafeFileHandle, keep);
            }
            catch (Exception)
            {
                stream.Dispose();
                Discard(path);   // created here, incomplete
                throw;
            }
        }
    }

    private static string WriteBeside(string target, byte[] bytes, UnixFileMode? mode)
    {
        var temporary = $"{target}.quotadesk-{Guid.NewGuid():N}.tmp";
        Create(temporary, bytes, null);
        try { if (!OperatingSystem.IsWindows() && mode is { } keep) File.SetUnixFileMode(temporary, keep); }
        catch (Exception) { Discard(temporary); throw; }
        return temporary;
    }

    /// <summary>The swap, only while path, bytes and mode are the ones that were read.</summary>
    private static bool Swap(string path, ref string? temporary, string target, byte[]? expected, UnixFileMode? mode)
    {
        // Something reading the file at this instant (an editor, an indexer) can refuse the swap: a few short tries,
        // each one looking at the file again.
        for (var attempt = 1; ; attempt++)
        {
            var now = Read(target);
            if (!Paths.Equals(Resolve(path), target) || !Same(now, expected) || ModeOf(target, now) != mode) return false;
            try
            {
                File.Move(temporary!, target, overwrite: expected is not null);
                temporary = null;
                return true;
            }
            catch (Exception ex) when (attempt < 6 && ex is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(80 * attempt);
            }
        }
    }

    private static bool Undo(string path, string target, byte[]? before, byte[] ours, UnixFileMode? mode)
    {
        if (before is null)
        {
            if (!Paths.Equals(Resolve(path), target) || !Same(Read(target), ours)) return false;
            File.Delete(target);   // the file did not exist and still is, byte for byte, what was written here
            return true;
        }
        string? temporary = null;
        try
        {
            temporary = WriteBeside(target, before, mode);
            return Swap(path, ref temporary, target, ours, mode);
        }
        finally { Discard(temporary); }
    }

    private static void Move(string from, string to, bool overwrite)
    {
        for (var attempt = 1; ; attempt++)
        {
            try { File.Move(from, to, overwrite); return; }
            catch (Exception ex) when (attempt < 6 && (ex is IOException or UnauthorizedAccessException)) { Thread.Sleep(80 * attempt); }
        }
    }

    /// <summary>Only for a temporary made here, by its unique name.</summary>
    private static void Discard(string? temporary)
    {
        if (temporary is null) return;
        try { File.Delete(temporary); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { ErrorLog.Write("Ajustes: temporário", ex); }
    }
}
