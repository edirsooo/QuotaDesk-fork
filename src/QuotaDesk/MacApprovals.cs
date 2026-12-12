using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;

namespace AIUsageMonitor;

/// <summary>
/// What an AI in the T3 of the Mac asks permission for.
/// One SSH connection (alias "mac") runs a short Python loop there that reads T3's database read-only every 2 s and
/// prints the same rows as <see cref="T3Approvals.Query"/>; nothing is written on the Mac. The answer, as on this PC,
/// leaves only through a click on QuotaDesk's own buttons and the Central's "T3 Mac" tab (its sign-in, T3's own message),
/// after one more fresh read proves the request still waits exactly as shown. Accept once or decline; never "always".
/// </summary>
internal static class MacApprovals
{
    private static readonly object Sync = new();
    private static List<string[]>? _rows, _waits;
    private static DateTimeOffset _at;
    private static Task? _loop;
    private static Process? _watch;
    private static readonly CancellationTokenSource Stop = new();

    internal static bool Enabled => MacQuota.Enabled && MacConfig.T3Url is not null;

    /// <summary>What waits on the Mac now; empty while the Mac is not answering (rows older than a minute are dropped).</summary>
    internal static IReadOnlyList<T3Approvals.Approval> Current
    {
        get
        {
            List<string[]>? rows;
            lock (Sync) rows = DateTimeOffset.UtcNow - _at < TimeSpan.FromSeconds(60) ? _rows : null;
            return rows is null ? [] : T3Approvals.Filter(rows, DateTimeOffset.Now, true);
        }
    }

    /// <summary>Who waits on the Mac, for Habblaud's file (T3Waits); empty while the Mac is not answering.</summary>
    internal static IReadOnlyList<T3Waits.Wait> Waits
    {
        get
        {
            List<string[]>? rows;
            lock (Sync) rows = DateTimeOffset.UtcNow - _at < TimeSpan.FromSeconds(60) ? _waits : null;
            return rows is null ? [] : T3Waits.Filter([.. rows.Where(r => r.Length == 4).Select(r => (r[0], r[1], r[2], r[3]))], DateTimeOffset.Now);
        }
    }

    internal static void Start()
    {
        lock (Sync)
        {
            if (_loop is not null || !Enabled) return;
            AppDomain.CurrentDomain.ProcessExit += (_, _) => Shutdown();
            Application.ApplicationExit += (_, _) => Shutdown();
            _loop = Task.Run(LoopAsync);
        }
    }

    internal static void Shutdown()
    {
        try { Stop.Cancel(); } catch (ObjectDisposedException) { }
        Process? p;
        lock (Sync) p = _watch;
        try { if (p is { HasExited: false }) p.Kill(true); } catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
    }

    private static async Task LoopAsync()
    {
        var failures = 0;
        try
        {
            while (!Stop.IsCancellationRequested)
            {
                try { if (await WatchAsync()) failures = 0; else failures++; }
                catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
                {
                    // The Mac off or out of the network is normal: only the first failure of a run is logged.
                    if (failures++ == 0) ErrorLog.Write("Mac: pedidos do T3", ex);
                }
                lock (Sync) _rows = null;
                await Task.Delay(TimeSpan.FromSeconds(Math.Min(120, 5 + 15 * failures)), Stop.Token);
            }
        }
        catch (OperationCanceledException) { }
    }

    private static Process Open(string mode)
    {
        var start = new ProcessStartInfo(File.Exists(MacConfig.SshExe) ? MacConfig.SshExe : "ssh")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            WorkingDirectory = Path.GetTempPath(),   // never the app folder: an ssh left behind would hold it during an update
            StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var arg in new[] { "-o", "BatchMode=yes", "-o", "ConnectTimeout=6", "-o", "ServerAliveInterval=10", "-o", "ServerAliveCountMax=3", MacConfig.SshAlias, "/usr/bin/python3", "-u", "-", mode })
            start.ArgumentList.Add(arg);
        return Process.Start(start) ?? throw new IOException("ssh não abriu.");
    }

    /// <summary>True when the Mac answered at least once before the connection ended.</summary>
    private static async Task<bool> WatchAsync()
    {
        using var process = Open("watch");
        lock (Sync) _watch = process;
        var answered = false;
        try
        {
            _ = process.StandardError.ReadToEndAsync(Stop.Token);
            await process.StandardInput.WriteAsync(Script);
            process.StandardInput.Close();
            while (!Stop.IsCancellationRequested)
            {
                // The loop prints at least every 25 s: a minute of silence is a dead connection.
                using var quiet = CancellationTokenSource.CreateLinkedTokenSource(Stop.Token);
                quiet.CancelAfter(TimeSpan.FromSeconds(60));
                string? line;
                try { line = await process.StandardOutput.ReadLineAsync(quiet.Token); }
                catch (OperationCanceledException) when (!Stop.IsCancellationRequested) { break; }
                if (line is null) break;
                if (Parse(line) is { } rows)
                {
                    var waits = Parse(line, "waits", 4);
                    lock (Sync) { _rows = rows; _waits = waits; _at = DateTimeOffset.UtcNow; }
                    answered = true;
                }
                if (Parse(line, "activity", 5) is { } activity)
                {
                    MacMirror.UpdateActivity(activity, Waits);
                    answered = true;
                }
            }
        }
        finally
        {
            MacMirror.UpdateActivity([], []);
            lock (Sync) _watch = null;
            try { if (!process.HasExited) process.Kill(true); } catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        }
        return answered;
    }

    /// <summary>One fresh read, right before an answer leaves. Null = the Mac could not be read.</summary>
    internal static async Task<IReadOnlyList<T3Approvals.Approval>?> ReadNowAsync()
    {
        try
        {
            using var process = Open("once");
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(Stop.Token);
            limit.CancelAfter(TimeSpan.FromSeconds(15));
            try
            {
                await process.StandardInput.WriteAsync(Script);
                process.StandardInput.Close();
                var output = process.StandardOutput.ReadToEndAsync(limit.Token);
                var error = process.StandardError.ReadToEndAsync(limit.Token);
                await process.WaitForExitAsync(limit.Token);
                var text = await output; await error;
                return process.ExitCode == 0 && Parse(text.Trim()) is { } rows ? T3Approvals.Filter(rows, DateTimeOffset.Now, true) : null;
            }
            finally { try { if (!process.HasExited) process.Kill(true); } catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { } }
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or InvalidOperationException or System.ComponentModel.Win32Exception) { return null; }
    }

    /// <summary>{"rows":[[9 strings], ...]}; null when the Mac could not read its database or the line is not that.</summary>
    internal static List<string[]>? Parse(string line) => Parse(line, "rows", 9);

    internal static List<string[]>? Parse(string line, string key, int columns)
    {
        try
        {
            using var doc = JsonDocument.Parse(line);
            if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty(key, out var rows) || rows.ValueKind != JsonValueKind.Array) return null;
            var list = new List<string[]>();
            foreach (var r in rows.EnumerateArray().Take(key == "activity" ? 100 : 50))
                if (r.ValueKind == JsonValueKind.Array && r.GetArrayLength() == columns && r.EnumerateArray().All(v => v.ValueKind == JsonValueKind.String))
                    list.Add([.. r.EnumerateArray().Select(v => v.GetString()!)]);
            return list;
        }
        catch (JsonException) { return null; }
    }

    private static readonly string Script = """
import json, os, re, sqlite3, sys, time
DB = os.path.expanduser("~/.t3/userdata/statev2.sqlite")
Q = @QUERY@
W = @WAITS@
A = @ACTIVITY@
def active(con):
    # Bound and allow-list native references before they cross SSH, not just at the receiver.
    def identifier(value):
        return value if isinstance(value, str) and re.fullmatch(r"[a-zA-Z0-9_-]{1,100}", value) else ""
    return [[driver, sid, identifier(parent), state, started]
            for driver, sid, parent, state, started in con.execute(A)
            if identifier(sid) and isinstance(started, str) and re.fullmatch(r"[0-9T:.+Z-]{10,40}", started)]
def read():
    con = sqlite3.connect("file:" + DB + "?mode=ro", uri=True, timeout=2)
    try:
        def query(q):
            return [["" if v is None else str(v) for v in row] for row in con.execute(q)]
        try:
            rows, waits = query(Q), query(W)
        except sqlite3.Error:
            rows, waits = None, None
        # Keep the approval recheck independent of the optional activity projection.
        try:
            activity = None if once else active(con)
        except sqlite3.Error:
            activity = None
        return rows, waits, activity
    finally:
        con.close()
def mark():
    return tuple(os.stat(p).st_mtime_ns if os.path.exists(p) else 0 for p in (DB, DB + "-wal"))
once = len(sys.argv) > 1 and sys.argv[1] == "once"
last, stamp, said, checked = None, None, 0.0, 0.0
while True:
    try:
        now = mark()
        if once or last is None or now != stamp or last[0] or last[1] or time.monotonic() - checked >= 10:
            rows = read()
            stamp, checked = now, time.monotonic()
        else:
            rows = last
    except Exception:
        rows = None
    out = {"rows": rows[0], "waits": rows[1]} if rows else {"rows": None}
    if once:
        print(json.dumps(out))
        break
    out["activity"] = rows[2] if rows else None
    if rows != last or (rows and (rows[0] or rows[1])) or time.monotonic() - said >= (10 if out["activity"] else 25):
        print(json.dumps(out), flush=True)
        said = time.monotonic()
    last = rows
    time.sleep(2)
""".Replace("@QUERY@", JsonSerializer.Serialize(T3Approvals.Query)).Replace("@WAITS@", JsonSerializer.Serialize(T3Waits.Query))
    .Replace("@ACTIVITY@", JsonSerializer.Serialize(MacMirror.ActivityQuery));
}

/// <summary>The "T3 Mac" tab's side: the only door through which an answer to the Mac leaves.</summary>
internal sealed partial class CentralForm
{
    private CoreWebView2? T3MacCore => (FindPage(T3MacId) ?? _hiddenPages.GetValueOrDefault(T3MacId))?.View?.CoreWebView2;

    /// <summary>The tab exists, is on the Mac's T3 address and its page has loaded.</summary>
    internal bool T3MacReady
    {
        get
        {
            try
            {
                return _t3MacUrl.Value is { } url && T3MacCore is { } core && SameOrigin(core.Source, url)
                    && (FindPage(T3MacId) ?? _hiddenPages.GetValueOrDefault(T3MacId)) is { Loading: false };
            }
            catch (Exception ex) when (ex is COMException or InvalidOperationException or ObjectDisposedException) { return false; }
        }
    }

    private static bool SameOrigin(string? a, string b) =>
        Uri.TryCreate(a, UriKind.Absolute, out var x) && Uri.TryCreate(b, UriKind.Absolute, out var y) && x.Scheme is "https" or "http"
        && string.Equals(x.GetLeftPart(UriPartial.Authority), y.GetLeftPart(UriPartial.Authority), StringComparison.OrdinalIgnoreCase);

    internal async Task<T3Approvals.Outcome> AnswerOnMacAsync(T3Approvals.Approval a, bool allow)
    {
        if (!a.OnMac) return T3Approvals.Outcome.Failed;
        // What was shown must be exactly what is still waiting on the Mac.
        if (await MacApprovals.ReadNowAsync() is not { } now) return T3Approvals.Outcome.Failed;
        if (!now.Contains(a)) return T3Approvals.Outcome.Gone;
        return T3Approvals.Judge(await AskMacPageAsync(T3Approvals.Script(a, allow)));
    }

    internal async Task<string> AskMacPageAsync(string script)
    {
        if (!T3MacReady || T3MacCore is not { } core) return "refused";
        try
        {
            var json = await core.CallDevToolsProtocolMethodAsync("Runtime.evaluate", JsonSerializer.Serialize(new { expression = script, awaitPromise = true, returnByValue = true })).WaitAsync(TimeSpan.FromSeconds(15));
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.TryGetProperty("result", out var r) && r.TryGetProperty("value", out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "error:sem resposta";
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or ObjectDisposedException or TimeoutException or JsonException) { return "error:página"; }
    }

    private bool _t3MacProbed;

    /// <summary>Once per Central, when the Mac's page loads: proves its sign-in and protocol (asks the titles of no conversation)
    /// and writes the result to t3mac-pareamento.txt; nothing is read or answered.</summary>
    private async Task ProbeT3MacAsync()
    {
        if (_t3MacProbed) return;
        _t3MacProbed = true;
        await Task.Delay(2500);
        var answer = await AskMacPageAsync(T3Approvals.ProbeScript);
        try { File.WriteAllText(Path.Combine(ClaudeIntegration.DataDirectory, "t3mac-pareamento.txt"), $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {answer}{Environment.NewLine}"); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        if (answer != "ok") _t3MacProbed = false;   // another load tries again
    }
}

internal static class MacApprovalsChecks
{
    internal static IEnumerable<(string Name, bool Ok)> Run()
    {
        var now = DateTimeOffset.Parse("2026-12-01T12:00:00Z");
        const string Both = """[{"decision":"decline","label":"Decline"},{"decision":"accept","label":"Approve"}]""";
        var line = JsonSerializer.Serialize(new { rows = new[] {
            new[] { "a", "t1", "s-1", "command", "2026-12-01T11:59:00Z", "npm test", "", Both, "Projeto B" },
            new[] { "b", "t1", "s-1", "command", "2026-12-01T11:59:59Z", "x", "", Both, "" } } });
        var rows = MacApprovals.Parse(line);
        var list = rows is null ? null : T3Approvals.Filter(rows, now, true);
        yield return ("Pedidos do T3 Mac: linha do Mac vira pedido do Mac; recém-chegado espera", list is [{ Id: "a", OnMac: true, Session: "s-1" }]);
        yield return ("Pedidos do T3 Mac: banco ilegível ou lixo não vira 'nenhum pedido'", MacApprovals.Parse("""{"rows":null}""") is null && MacApprovals.Parse("oi") is null && MacApprovals.Parse("[]") is null);
        yield return ("Pedidos do T3 Mac: linha com coluna a menos ou número é ignorada", MacApprovals.Parse("""{"rows":[["a","b"],[1,2,3,4,5,6,7,8,9]]}""") is []);
        if (list is [var one])
        {
            yield return ("Pedidos do T3 Mac: o mesmo pedido do PC não é o do Mac", !list.Contains(one with { OnMac = false }));
            yield return ("Pedidos do T3 Mac: título diz que é no Mac", T3Approvals.Title(one, null) == "Uma IA no Mac quer rodar um comando · Projeto B");
        }
        yield return ("Pedidos do T3 Mac: aviso de aba fechada fala da aba T3 Mac", T3Approvals.Say(T3Approvals.Outcome.NotPaired, true, true).Text.Contains("T3 Mac") && T3Approvals.Say(T3Approvals.Outcome.Done, true).Text == "Aprovado.");
    }
}
