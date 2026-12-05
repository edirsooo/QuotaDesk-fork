using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace AIUsageMonitor;

/// <summary>
/// Quotas read on the Mac: the apps run there and this PC only shows them. Through the SSH
/// alias "mac" (key login, Tailscale) a short Python script is sent on stdin and run on the Mac; it prints only:
/// T3 Code's "usageLimits" block (Claude) and Antigravity's quota summary and activity, read from its own local server.
/// The Antigravity session token never leaves the Mac; nothing is installed or written there. Off when ~/.ssh/config has
/// no "Host mac" (other machines), in the self-tests and in the Probe.
/// </summary>
internal static class MacQuota
{
    /// <summary>Copy of the Mac's T3 usage block, in T3's own format, so <see cref="T3Usage"/> reads it like the local one.</summary>
    internal static string ClaudeMirror => Path.Combine(ClaudeIntegration.DataDirectory, "mac-claudeAgent.json");

    private static readonly object Sync = new();
    private static JsonDocument? _summary, _activity;
    private static DateTimeOffset _at;
    private static Task? _loop;
    private static readonly CancellationTokenSource Stop = new();
    private static int _failures;

    /// <summary>Antigravity read on the Mac, while recent (2 minutes).</summary>
    internal static (JsonElement? Summary, JsonElement? Activity, DateTimeOffset At)? Antigravity
    {
        get
        {
            lock (Sync)
            {
                if (_summary is null || DateTimeOffset.UtcNow - _at > TimeSpan.FromMinutes(2)) return null;
                return (_summary.RootElement.Clone(), _activity?.RootElement.Clone(), _at);
            }
        }
    }

    internal static bool Enabled
    {
        get
        {
            if (HostSystem.FilesOnly || HostSystem.ReadOnly) return false;
            try
            {
                var config = Path.Combine(HostSystem.Home, ".ssh", "config");
                return File.Exists(config) && File.ReadLines(config).Any(l => System.Text.RegularExpressions.Regex.IsMatch(l, @"^\s*Host\s+(.*\s)?mac(\s|$)", System.Text.RegularExpressions.RegexOptions.IgnoreCase));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
        }
    }

    internal static void Start()
    {
        lock (Sync)
        {
            if (_loop is not null || !Enabled) return;
            _loop = Task.Run(LoopAsync);
        }
    }

    private static async Task LoopAsync()
    {
        try
        {
            while (!Stop.IsCancellationRequested)
            {
                try { await ReadOnceAsync(); _failures = 0; }
                catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
                {
                    // The Mac off or out of the network is normal: only the first failure of a run is logged.
                    if (_failures++ == 0) ErrorLog.Write("Mac: leitura das cotas", ex);
                }
                // 45 s while it answers; up to 5 min between tries while it does not.
                await Task.Delay(TimeSpan.FromSeconds(_failures == 0 ? 45 : Math.Min(300, 45 * _failures)), Stop.Token);
            }
        }
        catch (OperationCanceledException) { }
    }

    private static async Task ReadOnceAsync()
    {
        var ssh = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32", "OpenSSH", "ssh.exe");
        var start = new ProcessStartInfo(File.Exists(ssh) ? ssh : "ssh")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            WorkingDirectory = Path.GetTempPath(),   // never the app folder: an ssh left behind would hold it during an update
            StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8,
        };
        foreach (var arg in new[] { "-o", "BatchMode=yes", "-o", "ConnectTimeout=6", "-o", "ServerAliveInterval=5", "mac", "/usr/bin/python3", "-" })
            start.ArgumentList.Add(arg);
        using var process = Process.Start(start) ?? throw new IOException("ssh não abriu.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Stop.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(25));
        try
        {
            await process.StandardInput.WriteAsync(Script);
            process.StandardInput.Close();
            var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var error = process.StandardError.ReadToEndAsync(timeout.Token);
            await process.WaitForExitAsync(timeout.Token);
            var text = await output; await error;
            if (process.ExitCode != 0 || string.IsNullOrWhiteSpace(text)) throw new IOException($"Mac não respondeu (ssh {process.ExitCode}).");
            Apply(text);
        }
        catch (OperationCanceledException) when (!Stop.IsCancellationRequested)
        {
            try { process.Kill(true); } catch (InvalidOperationException) { }
            throw new IOException("Mac demorou para responder.");
        }
    }

    /// <summary>Keeps what the Mac printed: the Claude block goes to the mirror file, Antigravity stays in memory.</summary>
    internal static void Apply(string text)
    {
        using var doc = JsonDocument.Parse(text);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object) throw new JsonException("Resposta do Mac fora do formato.");
        if (root.TryGetProperty("claude", out var claude) && claude.ValueKind == JsonValueKind.Object &&
            claude.TryGetProperty("usageLimits", out var limits) && limits.ValueKind == JsonValueKind.Object)
        {
            var json = JsonSerializer.Serialize(new { usageLimits = limits });
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(ClaudeMirror)!);
                if (!File.Exists(ClaudeMirror) || File.ReadAllText(ClaudeMirror) != json)
                {
                    File.WriteAllText(ClaudeMirror + ".tmp", json);
                    File.Move(ClaudeMirror + ".tmp", ClaudeMirror, true);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        lock (Sync)
        {
            if (root.TryGetProperty("antigravitySummary", out var summary) && summary.ValueKind == JsonValueKind.Object)
            {
                _summary?.Dispose(); _activity?.Dispose();
                _summary = JsonDocument.Parse(summary.GetRawText());
                _activity = root.TryGetProperty("antigravityActivity", out var activity) && activity.ValueKind == JsonValueKind.Object
                    ? JsonDocument.Parse(activity.GetRawText()) : null;
                _at = DateTimeOffset.UtcNow;
            }
        }
    }

    private const string Script = """
import glob, json, os, urllib.request
out = {}
try:
    with open(os.path.expanduser("~/.t3/caches/claudeAgent.json")) as f:
        d = json.load(f)
    if isinstance(d.get("usageLimits"), dict):
        out["claude"] = {"usageLimits": d["usageLimits"]}
except Exception:
    pass
hub = None
for name in sorted(glob.glob(os.path.expanduser("~/.gemini/antigravity/daemon/hub_*.json")), key=os.path.getmtime, reverse=True)[:8]:
    try:
        with open(name) as f:
            h = json.load(f)
        os.kill(int(h["pid"]), 0)
        hub = h
        break
    except Exception:
        continue
if hub:
    def call(method, body=b"{}", kind="application/json", extra=None):
        headers = {"X-Codeium-Csrf-Token": hub["csrfToken"], "Content-Type": kind}
        headers.update(extra or {})
        url = "http://127.0.0.1:%d/exa.language_server_pb.LanguageServerService/%s" % (int(hub["httpPort"]), method)
        return urllib.request.urlopen(urllib.request.Request(url, data=body, headers=headers), timeout=8)
    try:
        with call("RetrieveUserQuotaSummary") as r:
            out["antigravitySummary"] = json.load(r)
    except Exception:
        pass
    try:
        with call("JetboxSubscribeToSummaries", bytes([0, 0, 0, 0, 2, 123, 125]), "application/connect+json", {"Connect-Protocol-Version": "1"}) as r:
            head = r.read(5)
            size = int.from_bytes(head[1:5], "big")
            if head[0] == 0 and size <= 1048576:
                out["antigravityActivity"] = json.loads(r.read(size))
    except Exception:
        pass
print(json.dumps(out))

""";
}
