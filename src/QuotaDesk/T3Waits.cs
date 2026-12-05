using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace AIUsageMonitor;

/// <summary>
/// Who waits for the user's approval in T3 Code: read from T3's own database, read-only,
/// and left in a small file Habblaud already sees (its usage folder, mounted read-only). Only which session waits, for
/// what kind of thing and since when: no text of the conversation, the command or the file. Approving stays in T3.
/// </summary>
internal static class T3Waits
{
    internal sealed record Wait(string Provider, string Session, string Kind, long Since);

    private static string Home => HostSystem.Home;
    internal static string DatabasePath => Path.Combine(HostSystem.T3Home, "userdata", "statev2.sqlite");
    private static string UsageFolder => Path.Combine(Home, ".habblaud", "usage");
    internal static string FilePath => Path.Combine(UsageFolder, "quotadesk", "t3-waits.json");

    /// <summary>An automatic approval answers in about a second: younger than this is not a wait yet.</summary>
    private static readonly TimeSpan MinAge = TimeSpan.FromSeconds(3);
    /// <summary>A request left pending by a crash does not hold the character forever.</summary>
    private static readonly TimeSpan MaxAge = TimeSpan.FromHours(48);

    internal const string Query = """
        select p.driver, json_extract(p.payload_json, '$.nativeThreadRef.nativeId'), r.kind, r.created_at
        from orchestration_v2_projection_runtime_requests r
        join orchestration_v2_projection_nodes n on n.node_id = r.node_id
        join orchestration_v2_projection_provider_threads p on p.provider_thread_id = n.provider_thread_id
        where r.status = 'pending' and r.resolved_at is null and p.driver in ('claudeAgent', 'codex', 'antigravity')
        order by r.created_at desc
        limit 1000
        """;

    /// <summary>Null = could not read (busy, other format, not there): not the same as nobody waiting.</summary>
    internal static IReadOnlyList<Wait>? Read(string path, DateTimeOffset now)
    {
        try
        {
            if (!File.Exists(path)) return null;
            return Rows(path) is { } rows ? Filter(rows, now) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DllNotFoundException or EntryPointNotFoundException) { return null; }
    }

    /// <summary>The pending requests that count as a wait at this moment: the ages depend on the clock, the rows do not.</summary>
    internal static List<Wait> Filter(List<(string, string, string, string)> rows, DateTimeOffset now)
    {
        var list = new List<Wait>();
        foreach (var (driver, session, kind, created) in rows)
        {
            var provider = driver switch { "claudeAgent" => "claude", "codex" => "codex", "antigravity" => "antigravity", _ => "" };
            if (provider.Length == 0 || session.Length is 0 or > 100 || !session.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')) continue;
            if (!DateTimeOffset.TryParse(created, null, System.Globalization.DateTimeStyles.AssumeUniversal, out var at)) continue;
            var age = now - at;
            if (age < MinAge || age > MaxAge) continue;
            var what = kind switch { "command" => "command", "file-change" => "file-change", "user_input" => "question", _ => "other" };
            if (list.Count == 50) break;
            list.Add(new(provider, session, what, at.ToUnixTimeMilliseconds()));
        }
        return list;
    }

    /// <summary>
    /// Reuses readings from the same database. Opening SQLite and running the three-table query every
    /// 2 seconds, all day, was the cost; the rows only change when T3 writes, and a write always moves the size or the
    /// time of the database or of its "-wal" (measured with T3 running: within a second). So the query runs when one of
    /// those moved, and anyway every 15 seconds in case some system reports the time late. The ages are judged again on
    /// every look, from the rows kept.
    /// </summary>
    internal sealed class Watch(string path)
    {
        private const long Recheck = 15_000, Heartbeat = 10_000;
        private (long, long, long, long) _stamp;
        private long _queriedAt;
        private List<(string, string, string, string)>? _rows;
        private IReadOnlyList<Wait>? _written;
        private long _writtenAt;

        /// <summary>How many times the database was really opened (tests).</summary>
        internal int Queries { get; private set; }

        /// <param name="ticks">Environment.TickCount64 of this look.</param>
        internal IReadOnlyList<Wait>? Read(DateTimeOffset now, long ticks)
        {
            try
            {
                var (db, wal) = (new FileInfo(path), new FileInfo(path + "-wal"));
                if (!db.Exists) { _rows = null; return null; }
                // Taken before the query: what is written meanwhile shows as another stamp on the next look.
                var stamp = (db.Length, db.LastWriteTimeUtc.Ticks, wal.Exists ? wal.Length : -1, wal.Exists ? wal.LastWriteTimeUtc.Ticks : 0);
                if (_rows is null || stamp != _stamp || ticks - _queriedAt >= Recheck)
                {
                    Queries++;
                    _rows = Rows(path);   // null (busy, other format) is asked again on the next look, as before
                    (_stamp, _queriedAt) = (stamp, ticks);
                }
                return _rows is { } rows ? Filter(rows, now) : null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DllNotFoundException or EntryPointNotFoundException) { _rows = null; return null; }
        }

        /// <summary>
        /// The file goes out at once when who waits changed; with the same people waiting, every 10 seconds, only to
        /// renew its "at" (Habblaud takes the file as abandoned after 30 seconds without it).
        /// </summary>
        internal bool Due(IReadOnlyList<Wait> waits, long ticks) =>
            _written is null || ticks - _writtenAt >= Heartbeat || !_written.SequenceEqual(waits);

        internal void Written(IReadOnlyList<Wait> waits, long ticks) => (_written, _writtenAt) = (waits, ticks);
    }

    /// <summary>Whole at once, so Habblaud never reads half of it. "at" tells it that QuotaDesk is still looking.</summary>
    internal static void Write(string path, IReadOnlyList<Wait> waits, DateTimeOffset now)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var json = JsonSerializer.Serialize(new { at = now.ToUnixTimeMilliseconds(), waits = waits.Select(w => new { provider = w.Provider, session = w.Session, kind = w.Kind, since = w.Since }) });
        var temp = path + "." + Environment.ProcessId + ".novo";   // two instances never share it
        File.WriteAllText(temp, json, new UTF8Encoding(false));
        File.Move(temp, path, true);
    }

    private static int _busy;
    private static bool _empty;
    private static volatile bool _someone;
    /// <summary>Somebody waited at the last look: only then is it worth asking what for.</summary>
    internal static bool Someone => _someone;
    private static Watch? _watch;

    /// <summary>One look. The file is only touched while somebody waits, and once more when nobody does.</summary>
    internal static void Tick()
    {
        if (Interlocked.Exchange(ref _busy, 1) == 1) return;
        try
        {
            if (!Directory.Exists(UsageFolder)) return;
            var (now, ticks) = (DateTimeOffset.Now, Environment.TickCount64);
            var watch = _watch ??= new Watch(DatabasePath);
            // The Mac's waits (MacApprovals) join this PC's: its characters come from the copy in ~/.claude-mac (MacMirror).
            var local = watch.Read(now, ticks);
            var mac = MacApprovals.Waits;
            if (local is null && mac.Count == 0) return;
            IReadOnlyList<Wait> waits = [.. local ?? [], .. mac];
            _someone = waits.Count > 0;
            if (waits.Count == 0 && _empty) return;
            if (!watch.Due(waits, ticks)) return;
            Write(FilePath, waits, now);
            watch.Written(waits, ticks);
            _empty = waits.Count == 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        finally { Volatile.Write(ref _busy, 0); }
    }

    // SQLite of Windows itself: nothing to install, and only reading is asked for.
    private static List<(string, string, string, string)>? Rows(string path) =>
        Ask(path, Query, 4)?.Select(r => (r[0], r[1], r[2], r[3])).ToList();

    /// <summary>One read-only question to T3's database; null = could not read.</summary>
    internal static List<string[]>? Ask(string path, string query, int columns)
    {
        var db = IntPtr.Zero;
        var statement = IntPtr.Zero;
        try
        {
            if (sqlite3_open_v2(Utf8(path), out db, 1 /* READONLY */, IntPtr.Zero) != 0) return null;
            sqlite3_busy_timeout(db, 200);
            if (sqlite3_prepare_v2(db, Utf8(query), -1, out statement, IntPtr.Zero) != 0) return null;
            var rows = new List<string[]>();
            int step;
            while ((step = sqlite3_step(statement)) == 100)
            {
                var row = new string[columns];
                for (var i = 0; i < columns; i++) row[i] = Text(statement, i);
                rows.Add(row);
            }
            return step == 101 ? rows : null;
        }
        finally
        {
            if (statement != IntPtr.Zero) sqlite3_finalize(statement);
            if (db != IntPtr.Zero) sqlite3_close_v2(db);
        }
    }

    private static byte[] Utf8(string s) => Encoding.UTF8.GetBytes(s + "\0");
    private static string Text(IntPtr statement, int column) => Marshal.PtrToStringUTF8(sqlite3_column_text(statement, column)) ?? "";

    /// <summary>Tests only: a database made from the given SQL.</summary>
    internal static bool Create(string path, string sql)
    {
        var db = IntPtr.Zero;
        try { return sqlite3_open_v2(Utf8(path), out db, 6, IntPtr.Zero) == 0 && sqlite3_exec(db, Utf8(sql), IntPtr.Zero, IntPtr.Zero, IntPtr.Zero) == 0; }
        finally { if (db != IntPtr.Zero) sqlite3_close_v2(db); }
    }

#if QUOTADESK_CORE
    // Outside Windows there is no winsqlite3: the name is answered by the system's own SQLite (HostSystem).
    private const string Dll = HostSystem.Sqlite;
    static T3Waits() => HostSystem.UseSystemSqlite();
#else
    private const string Dll = "winsqlite3.dll";
#endif
    [DllImport(Dll), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static extern int sqlite3_open_v2(byte[] name, out IntPtr db, int flags, IntPtr vfs);
    [DllImport(Dll), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static extern int sqlite3_busy_timeout(IntPtr db, int ms);
    [DllImport(Dll), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static extern int sqlite3_prepare_v2(IntPtr db, byte[] sql, int bytes, out IntPtr statement, IntPtr tail);
    [DllImport(Dll), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static extern int sqlite3_step(IntPtr statement);
    [DllImport(Dll), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static extern IntPtr sqlite3_column_text(IntPtr statement, int column);
    [DllImport(Dll), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static extern int sqlite3_finalize(IntPtr statement);
    [DllImport(Dll), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static extern int sqlite3_close_v2(IntPtr db);
    [DllImport(Dll), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static extern int sqlite3_exec(IntPtr db, byte[] sql, IntPtr callback, IntPtr arg, IntPtr error);
}
