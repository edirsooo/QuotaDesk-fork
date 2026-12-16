using System.Text.Json;

namespace AIUsageMonitor;

// The local collector owns this file. Unrecognized fields never go to the webview.
// Read off the UI thread (redirected profiles may be on a network volume).
internal static class OpenBotActivity
{
    private static long _next;
    private static int _loading;
    private static volatile string _feed = "null";

    internal static string Read()
    {
        var tick = Environment.TickCount64;
        if (tick >= Volatile.Read(ref _next) && Interlocked.Exchange(ref _loading, 1) == 0)
        {
            Volatile.Write(ref _next, tick + 3000);
            _ = Task.Run(() =>
            {
                try
                {
                    var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                    var path = Path.Combine(home, ".quotadesk", "openbot.json");
                    if (string.IsNullOrEmpty(home)) { _feed = "null"; return; }
                    using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                    if (input.Length is < 1 or > 32768) { _feed = "null"; return; }
                    byte[] bytes = new byte[(int)input.Length];
                    input.ReadExactly(bytes);
                    _feed = Parse(bytes, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
                }
                catch (Exception) { _feed = "null"; }
                finally { Volatile.Write(ref _loading, 0); }
            });
        }
        return _feed;
    }

    internal static string Parse(byte[] bytes, long now)
    {
        if (bytes.Length > 32768) return "null";
        using var doc = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 5 });
        var root = doc.RootElement;
        var at = root.GetProperty("at").GetInt64();
        var rows = root.GetProperty("agents");
        if (root.GetProperty("version").GetInt32() != 1 || at < now - 45000 || at > now + 5000 ||
            rows.GetArrayLength() > 64) return "null";
        var agents = new List<object>();
        foreach (var row in rows.EnumerateArray())
        {
            var id = row.GetProperty("id").GetString();
            var state = row.GetProperty("state").GetString();
            var provider = row.GetProperty("provider").GetString();
            var started = row.GetProperty("started").GetInt64();
            if (id is not { Length: 16 } || !id.All(char.IsAsciiHexDigitLower) ||
                state is not ("working" or "waiting" or "idle") ||
                provider is not ("claude" or "codex" or "antigravity" or "other") ||
                started <= 0 || started > at) return "null";
            agents.Add(new { id, state, provider, started });
        }
        return JsonSerializer.Serialize(new { version = 1, at, agents });
    }
}
