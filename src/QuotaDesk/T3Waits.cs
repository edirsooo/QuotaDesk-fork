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

    private static string Home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    internal static string DatabasePath => Path.Combine(Home, ".t3", "userdata", "statev2.sqlite");
    private static string UsageFolder => Path.Combine(Home, ".habblaud", "usage");
    internal static string FilePath => Path.Combine(UsageFolder, "quotadesk", "t3-waits.json");

    /// <summary>An automatic approval answers in about a second: younger than this is not a wait yet.</summary>
    private static readonly TimeSpan MinAge = TimeSpan.FromSeconds(3);
    /// <summary>A request left pending by a crash does not hold the character forever.</summary>
    private static readonly TimeSpan MaxAge = TimeSpan.FromHours(48);

    private const string Query = """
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
            if (Rows(path) is not { } rows) return null;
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
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DllNotFoundException or EntryPointNotFoundException) { return null; }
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

    /// <summary>One look. The file is only touched while somebody waits, and once more when nobody does.</summary>
    internal static void Tick()
    {
        if (Interlocked.Exchange(ref _busy, 1) == 1) return;
        try
        {
            if (!Directory.Exists(UsageFolder)) return;
            var now = DateTimeOffset.Now;
            if (Read(DatabasePath, now) is not { } waits) return;
            if (waits.Count == 0 && _empty) return;
            Write(FilePath, waits, now);
            _empty = waits.Count == 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        finally { Volatile.Write(ref _busy, 0); }
    }

    // SQLite of Windows itself: nothing to install, and only reading is asked for.
    private static List<(string, string, string, string)>? Rows(string path)
    {
        var db = IntPtr.Zero;
        var statement = IntPtr.Zero;
        try
        {
            if (sqlite3_open_v2(Utf8(path), out db, 1 /* READONLY */, IntPtr.Zero) != 0) return null;
            sqlite3_busy_timeout(db, 200);
            if (sqlite3_prepare_v2(db, Utf8(Query), -1, out statement, IntPtr.Zero) != 0) return null;
            var rows = new List<(string, string, string, string)>();
            int step;
            while ((step = sqlite3_step(statement)) == 100) rows.Add((Text(statement, 0), Text(statement, 1), Text(statement, 2), Text(statement, 3)));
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

    private const string Dll = "winsqlite3.dll";
    [DllImport(Dll), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static extern int sqlite3_open_v2(byte[] name, out IntPtr db, int flags, IntPtr vfs);
    [DllImport(Dll), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static extern int sqlite3_busy_timeout(IntPtr db, int ms);
    [DllImport(Dll), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static extern int sqlite3_prepare_v2(IntPtr db, byte[] sql, int bytes, out IntPtr statement, IntPtr tail);
    [DllImport(Dll), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static extern int sqlite3_step(IntPtr statement);
    [DllImport(Dll), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static extern IntPtr sqlite3_column_text(IntPtr statement, int column);
    [DllImport(Dll), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static extern int sqlite3_finalize(IntPtr statement);
    [DllImport(Dll), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static extern int sqlite3_close_v2(IntPtr db);
    [DllImport(Dll), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static extern int sqlite3_exec(IntPtr db, byte[] sql, IntPtr callback, IntPtr arg, IntPtr error);
}
