using System.Text.Json;
#if WITH_CENTRAL
using Microsoft.Web.WebView2.Core;
#endif

namespace AIUsageMonitor;

/// <summary>
/// Reads the limit resets
/// the Claude account holds. They exist only on claude.ai (the usage page asks
/// <c>/api/organizations/{org}/usage?cedar_ember=1</c>; "cedar_ember" is the site's internal name and may change); no
/// local file has them. So the Claude.ai tab of the Central, already signed in, reads that same page every 10 minutes
/// while it is visible and sends only the counts and dates. No cookie or token leaves the page, and nothing here ever
/// uses a reset (that is another request, never made).
/// </summary>
internal static class ClaudeResets
{
    public sealed record Reading(int Available, List<DateTimeOffset> Expirations, DateTimeOffset At);

    private static string PathFor(string? root) => Path.Combine(root ?? ClaudeIntegration.DataDirectory, "claude-resets.json");
    private static readonly object Sync = new();
    private static string? _cachedPath;
    private static long _cachedTicks, _cachedLength;
    private static Reading? _cachedReading;
    private static bool _cachedPending;
    private static Task _saveChain = Task.CompletedTask;

    /// <summary>A reading taken in the last three days, as the card's reset line; otherwise nothing is shown.</summary>
    public static ResetCredits? Current(DateTimeOffset now, string? root = null)
    {
        if (Load(root) is not { } r || now - r.At > TimeSpan.FromDays(3) || r.At > now.AddMinutes(5)) return null;
        return new ResetCredits(r.Available, r.Expirations.Where(e => e > now).OrderBy(e => e).ToList());
    }

    public static Reading? Load(string? root = null)
    {
        try
        {
            var path = PathFor(root);
            var info = new FileInfo(path);
            if (!info.Exists)
            {
                lock (Sync)
                {
                    if (_cachedPending && _cachedPath == path) return _cachedReading;
                    if (_cachedPath == path) { _cachedPath = null; _cachedReading = null; }
                    return null;
                }
            }
            var ticks = info.LastWriteTimeUtc.Ticks;
            var len = info.Length;
            lock (Sync)
            {
                if (_cachedPath == path && (_cachedPending || (_cachedTicks == ticks && _cachedLength == len)) && _cachedReading is not null)
                    return _cachedReading;
            }
            var loaded = JsonSerializer.Deserialize<Reading>(File.ReadAllText(path)) is { Available: >= 0 } r
                ? r with { Expirations = r.Expirations ?? [] } : null;
            lock (Sync)
            {
                _cachedPath = path; _cachedTicks = ticks; _cachedLength = len; _cachedReading = loaded; _cachedPending = false;
            }
            return loaded;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    /// <summary>
    /// The page's answer: each grant with the resets left, its end and whether it is paused. Paused or ended grants do
    /// not count. Returns null when the answer has no grant list (the feature is missing or was renamed).
    /// </summary>
    public static Reading? Parse(JsonElement message, DateTimeOffset now)
    {
        if (message.ValueKind != JsonValueKind.Object || !message.TryGetProperty("grants", out var grants) || grants.ValueKind != JsonValueKind.Array) return null;
        var available = 0;
        var ends = new List<DateTimeOffset>();
        foreach (var g in grants.EnumerateArray().Take(50))
        {
            if (g.ValueKind != JsonValueKind.Object) continue;
            var left = g.TryGetProperty("left", out var l) && l.ValueKind == JsonValueKind.Number && l.TryGetInt32(out var n) ? Math.Clamp(n, 0, 1000) : 0;
            var paused = g.TryGetProperty("paused", out var p) && p.ValueKind == JsonValueKind.True;
            DateTimeOffset? end = g.TryGetProperty("ends", out var e) && e.ValueKind == JsonValueKind.String && DateTimeOffset.TryParse(e.GetString(), out var d) ? d : null;
            if (left == 0 || paused || end is { } over && over <= now) continue;
            available += left;
            if (end is { } until) ends.Add(until);
        }
        return new Reading(available, ends.OrderBy(x => x).ToList(), now);
    }

    public static void Save(Reading reading, string? root = null)
    {
        var path = PathFor(root);
        lock (Sync)
        {
            _cachedPath = path;
            _cachedReading = reading;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(reading, new JsonSerializerOptions { WriteIndented = true }));
                File.Move(path + ".tmp", path, true);
                var info = new FileInfo(path);
                if (info.Exists) { _cachedTicks = info.LastWriteTimeUtc.Ticks; _cachedLength = info.Length; }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            finally { _cachedPending = false; }
        }
    }

    /// <summary>Updates the in-memory cache immediately and writes to disk on a serial background worker (never on STA).</summary>
    public static void SaveBackground(Reading reading, string? root = null)
    {
        var path = PathFor(root);
        lock (Sync)
        {
            _cachedPath = path;
            _cachedReading = reading;
            _cachedPending = true;
            _saveChain = _saveChain.ContinueWith(_ => Save(reading, root), CancellationToken.None, TaskContinuationOptions.DenyChildAttach, TaskScheduler.Default);
        }
    }

    /// <summary>Runs in every Central page and does nothing outside claude.ai (top page only).</summary>
    private const string Script = """
        (() => {
          if (location.hostname !== 'claude.ai' || window.top !== window || !window.chrome || !window.chrome.webview) return;
          let busy = false, lastAt = 0;
          const read = async () => {
            if (busy || document.hidden || Date.now() - lastAt < 600000) return;
            busy = true;
            try {
              const orgRes = await fetch('/api/organizations', { credentials: 'include' });
              if (!orgRes.ok) { lastAt = Date.now() - 540000; return; }
              const orgs = await orgRes.json();
              if (!Array.isArray(orgs) || orgs.length === 0) { lastAt = Date.now() - 540000; return; }
              let ok = false;
              for (const o of orgs.slice(0, 4)) {
                if (!o || !o.uuid) continue;
                const r = await fetch('/api/organizations/' + encodeURIComponent(o.uuid) + '/usage?cedar_ember=1&skip_spend=1', { credentials: 'include' });
                if (!r.ok) continue;
                ok = true;
                const u = await r.json(), c = u && u.cedar_ember;
                if (!c || !Array.isArray(c.grants)) continue;
                const grants = c.grants.slice(0, 50).map(g => ({ left: Number(g.resets_left) || 0, ends: typeof g.ends_at === 'string' ? g.ends_at : null, paused: g.paused === true }));
                window.chrome.webview.postMessage({ claudeResets: { grants } });
                lastAt = Date.now();
                return;
              }
              lastAt = ok ? Date.now() : Date.now() - 540000;
            } catch (_) { lastAt = Date.now() - 540000; } finally { busy = false; }
          };
          const later = () => setTimeout(read, 4000);
          if (document.readyState === 'complete') later(); else addEventListener('load', later);
          document.addEventListener('visibilitychange', () => { if (!document.hidden) read(); });
          setInterval(read, 600000);
        })();
        """;

#if WITH_CENTRAL
    public static void Watch(CoreWebView2 core)
    {
        _ = core.AddScriptToExecuteOnDocumentCreatedAsync(Script);
        core.WebMessageReceived += (_, e) =>
        {
            if (!Uri.TryCreate(e.Source, UriKind.Absolute, out var source) || source.Scheme != Uri.UriSchemeHttps ||
                !source.Host.Equals("claude.ai", StringComparison.OrdinalIgnoreCase)) return;
            try
            {
                using var doc = JsonDocument.Parse(e.WebMessageAsJson);
                if (!doc.RootElement.TryGetProperty("claudeResets", out var message)) return;
                if (Parse(message, DateTimeOffset.Now) is { } reading) SaveBackground(reading);
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException) { }
        };
    }
#endif
}
