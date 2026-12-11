using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace AIUsageMonitor;

/// <summary>
/// The AIs working on the Mac in Habblaud too: one SSH connection (alias "mac") runs a short Python
/// loop there that follows the Claude Code and Codex conversations touched in the last 30 minutes and sends only the
/// new whole lines. Here they are appended to ~/.claude-mac/projects and ~/.codex-mac/sessions, which Habblaud already
/// takes as one more account (named "Mac", badge MAC). Nothing is written on the Mac; the copy is read-only for Habblaud
/// (mounted read-only) and stays on this PC. A conversation first seen starts from its last megabyte.
/// </summary>
internal static class MacMirror
{
    internal static string ClaudeRoot => Path.Combine(HostSystem.Home, ".claude-mac", "projects");
    internal static string CodexRoot => Path.Combine(HostSystem.Home, ".codex-mac", "sessions");
    /// <summary>the Mac's open Claude Code sessions (~/.claude/sessions/&lt;pid&gt;.json, live there), so Habblaud
    /// shows them as people at work. Only these files; the .key files beside them never leave the Mac.</summary>
    internal static string RegistryRoot => Path.Combine(HostSystem.Home, ".claude-mac", "sessions");

    private static readonly object Sync = new();
    private static Task? _loop;
    private static Process? _watch;
    private static readonly CancellationTokenSource Stop = new();
    private static readonly Dictionary<string, long> Expected = new(StringComparer.OrdinalIgnoreCase);

    internal static void Start()
    {
        lock (Sync)
        {
            if (_loop is not null || !MacApprovals.Enabled) return;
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
                try { if (await FollowAsync()) failures = 0; else failures++; }
                catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
                {
                    if (failures++ == 0) ErrorLog.Write("Mac: conversas para o Habblaud", ex);
                }
                await Task.Delay(TimeSpan.FromSeconds(Math.Min(120, 5 + 15 * failures)), Stop.Token);
            }
        }
        catch (OperationCanceledException) { }
    }

    private static async Task<bool> FollowAsync()
    {
        var start = new ProcessStartInfo(File.Exists(MacConfig.SshExe) ? MacConfig.SshExe : "ssh")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            WorkingDirectory = Path.GetTempPath(),   // never the app folder: an ssh left behind would hold it during an update
            StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var arg in new[] { "-o", "BatchMode=yes", "-o", "ConnectTimeout=6", "-o", "ServerAliveInterval=10", "-o", "ServerAliveCountMax=3", MacConfig.SshAlias, "/usr/bin/python3", "-u", "-" })
            start.ArgumentList.Add(arg);
        using var process = Process.Start(start) ?? throw new IOException("ssh não abriu.");
        lock (Sync) { _watch = process; Expected.Clear(); }
        var answered = false;
        try
        {
            _ = process.StandardError.ReadToEndAsync(Stop.Token);
            await process.StandardInput.WriteAsync(Script);
            process.StandardInput.Close();
            while (!Stop.IsCancellationRequested)
            {
                using var quiet = CancellationTokenSource.CreateLinkedTokenSource(Stop.Token);
                quiet.CancelAfter(TimeSpan.FromSeconds(90));   // the loop says something at least every 20 s
                string? line;
                try { line = await process.StandardOutput.ReadLineAsync(quiet.Token); }
                catch (OperationCanceledException) when (!Stop.IsCancellationRequested) { break; }
                if (line is null) break;
                answered = true;
                try { Take(line); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
        finally
        {
            // Without the Mac answering nobody there is known to be working: no session stays open forever.
            try { Registry(new Dictionary<string, string>()); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            lock (Sync) _watch = null;
            try { if (!process.HasExited) process.Kill(true); } catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        }
        return answered;
    }

    /// <summary>Where a file of the Mac goes here; null when the name is not a plain conversation file under its root.</summary>
    internal static string? Target(string root, string rel)
    {
        var baseDir = root switch { "claude" => ClaudeRoot, "codex" => CodexRoot, _ => null };
        if (baseDir is null || rel.Length is 0 or > 400 || !rel.EndsWith(".jsonl", StringComparison.Ordinal)) return null;
        var parts = rel.Split('/');
        if (parts.Any(p => p.Length is 0 or > 200 || p is "." or ".." || !p.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.'))) return null;
        var full = Path.GetFullPath(Path.Combine(baseDir, Path.Combine(parts)));
        return full.StartsWith(Path.GetFullPath(baseDir) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ? full : null;
    }

    /// <summary>{"r","f","start"} opens the copy anew; {"r","f","o","d"} appends whole lines; {"hb"} only says it is alive.</summary>
    internal static void Take(string line)
    {
        using var doc = JsonDocument.Parse(line);
        var m = doc.RootElement;
        if (m.ValueKind == JsonValueKind.Object && m.TryGetProperty("reg", out var reg) && reg.ValueKind == JsonValueKind.Array)
        {
            var live = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var e in reg.EnumerateArray())
                if (e.ValueKind == JsonValueKind.Object && e.TryGetProperty("n", out var n) && n.ValueKind == JsonValueKind.String
                    && e.TryGetProperty("j", out var j) && j.ValueKind == JsonValueKind.String)
                    live[n.GetString()!] = j.GetString()!;
            Registry(live);
            return;
        }
        if (m.ValueKind != JsonValueKind.Object || !m.TryGetProperty("r", out var r) || !m.TryGetProperty("f", out var f)
            || r.ValueKind != JsonValueKind.String || f.ValueKind != JsonValueKind.String) return;
        if (Target(r.GetString()!, f.GetString()!) is not { } path) return;
        if (m.TryGetProperty("start", out var s) && s.TryGetInt64(out var startAt))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using (new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete)) { }
            lock (Sync) Expected[path] = startAt;
            return;
        }
        if (!m.TryGetProperty("o", out var o) || !o.TryGetInt64(out var at) || !m.TryGetProperty("d", out var d) || d.ValueKind != JsonValueKind.String) return;
        lock (Sync) { if (!Expected.TryGetValue(path, out var expected) || at < expected) return; }   // never seen opened, or already written
        var bytes = Convert.FromBase64String(d.GetString()!);
        using (var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete)) stream.Write(bytes);
        lock (Sync) Expected[path] = at + bytes.Length;
    }

    /// <summary>A registry file name of Claude Code: digits and ".json", nothing else.</summary>
    internal static bool RegistryName(string name) =>
        name.Length is > 5 and < 24 && name.EndsWith(".json", StringComparison.Ordinal) && name[..^5].All(char.IsAsciiDigit);

    /// <summary>The copy matches the Mac's open sessions: new or changed files written, the ones gone removed.</summary>
    internal static void Registry(IReadOnlyDictionary<string, string> live)
    {
        lock (Sync)
        {
            var dir = RegistryRoot;
            if (live.Count == 0 && !Directory.Exists(dir)) return;
            Directory.CreateDirectory(dir);
            foreach (var (name, json) in live)
            {
                if (!RegistryName(name) || json.Length > 64 * 1024) continue;
                try { using var check = JsonDocument.Parse(json); if (check.RootElement.ValueKind != JsonValueKind.Object) continue; }
                catch (JsonException) { continue; }
                var path = Path.Combine(dir, name);
                if (File.Exists(path) && File.ReadAllText(path) == json) continue;
                var temp = path + ".tmp";
                File.WriteAllText(temp, json, new UTF8Encoding(false));
                File.Move(temp, path, true);
            }
            foreach (var file in Directory.EnumerateFiles(dir, "*.json"))
                if (RegistryName(Path.GetFileName(file)) && !live.ContainsKey(Path.GetFileName(file))) File.Delete(file);
        }
    }

    private const string Script = """
import base64, json, os, sys, time
HOME = os.path.expanduser("~")
ROOTS = {"claude": os.path.join(HOME, ".claude", "projects"), "codex": os.path.join(HOME, ".codex", "sessions")}
ACTIVE, FIRST, CHUNK, BIGGEST = 30 * 60, 1 << 20, 256 * 1024, 16 << 20
REG = os.path.join(HOME, ".claude", "sessions")
sent, files, scanned, said = {}, set(), 0.0, 0.0
last_reg, reg_said = None, 0.0
def emit(o):
    sys.stdout.write(json.dumps(o) + "\n")
def registry():
    out = []
    try:
        names = os.listdir(REG)
    except OSError:
        return out
    for f in sorted(names):
        if not (f.endswith(".json") and f[:-5].isdigit()):
            continue
        try:
            os.kill(int(f[:-5]), 0)
        except ProcessLookupError:
            continue
        except (PermissionError, ValueError, OverflowError):
            pass
        try:
            with open(os.path.join(REG, f), encoding="utf-8") as fh:
                text = fh.read(65536)
            json.loads(text)
        except (OSError, ValueError):
            continue
        out.append({"n": f, "j": text})
    return out
def scan():
    found, now = set(), time.time()
    for name, root in ROOTS.items():
        for d, _, fs in os.walk(root):
            for f in fs:
                if f.endswith(".jsonl"):
                    p = os.path.join(d, f)
                    try:
                        if now - os.stat(p).st_mtime < ACTIVE:
                            found.add((name, p))
                    except OSError:
                        pass
    return found
while True:
    now = time.time()
    if now - scanned > 10:
        files = scan() | {k for k in sent if now - sent[k][1] < ACTIVE}
        scanned = now
    wrote = False
    reg = registry()
    if reg != last_reg or now - reg_said > 20:
        emit({"reg": reg})
        last_reg, reg_said, wrote = reg, now, True
    for name, p in sorted(files):
        try:
            size = os.path.getsize(p)
        except OSError:
            continue
        rel = os.path.relpath(p, ROOTS[name]).replace(os.sep, "/")
        off = sent.get((name, p), (None, 0))[0]
        if off is None or size < off:
            off = max(0, size - FIRST)
            if off:
                with open(p, "rb") as fh:
                    fh.seek(off)
                    i = fh.read(1 << 20).find(b"\n")
                off = off + i + 1 if i >= 0 else size
            emit({"r": name, "f": rel, "start": off})
            sent[(name, p)] = (off, now)
            wrote = True
        budget = 4 * CHUNK
        while off < size and budget > 0:
            with open(p, "rb") as fh:
                fh.seek(off)
                data = fh.read(min(CHUNK, size - off))
                j = data.rfind(b"\n")
                if j < 0:
                    more = data
                    while len(more) < BIGGEST:
                        piece = fh.read(CHUNK)
                        if not piece:
                            break
                        more += piece
                        if b"\n" in piece:
                            break
                    k = more.find(b"\n")
                    if k < 0:
                        if len(more) >= BIGGEST:
                            off += len(more)
                        break
                    data, j = more[:k + 1], k
                else:
                    data = data[:j + 1]
            emit({"r": name, "f": rel, "o": off, "d": base64.b64encode(data).decode()})
            off += len(data)
            budget -= len(data)
            wrote = True
            sent[(name, p)] = (off, now)
        if off != sent[(name, p)][0]:
            sent[(name, p)] = (off, sent[(name, p)][1])
    if wrote or now - said > 20:
        if not wrote:
            emit({"hb": 1})
        said = now
    sys.stdout.flush()
    time.sleep(1.5)
""";
}

internal static class MacMirrorChecks
{
    internal static IEnumerable<(string Name, bool Ok)> Run()
    {
        yield return ("Conversas do Mac: só arquivo de conversa dentro da pasta certa", MacMirror.Target("claude", "-Users-demo-Example/abc-1.jsonl") is { } ok && ok.StartsWith(MacMirror.ClaudeRoot, StringComparison.OrdinalIgnoreCase)
            && MacMirror.Target("claude", "../../.ssh/x.jsonl") is null && MacMirror.Target("claude", "a/../b.jsonl") is null && MacMirror.Target("x", "a.jsonl") is null
            && MacMirror.Target("codex", "2026/12/04/rollout.jsonl") is not null && MacMirror.Target("claude", "a.json") is null && MacMirror.Target("claude", "C:/a.jsonl") is null
            && MacMirror.Target("claude", "/abs.jsonl") is null);
        yield return ("Sessões abertas do Mac: só <pid>.json", MacMirror.RegistryName("60546.json") && !MacMirror.RegistryName("60546.abc.key")
            && !MacMirror.RegistryName("../1.json") && !MacMirror.RegistryName(".json") && !MacMirror.RegistryName("a1.json"));
    }
}
