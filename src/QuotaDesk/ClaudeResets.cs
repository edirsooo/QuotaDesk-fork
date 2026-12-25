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
/// T3 Code writes the same
/// count beside the usage, every couple of minutes and with no page open, so the newest of the two is the one shown. Where neither read it
/// again, a week that empties without being time to renew says one was used (<see cref="Use"/>), and the card says it is an estimate.
/// </summary>
internal static class ClaudeResets
{
    /// <summary>A real count: how many there are and, for the ones that end, when.</summary>
    public sealed record Reading(int Available, List<DateTimeOffset> Expirations, DateTimeOffset At)
    {
        /// <summary>One date per reset. The files from before that have one per grant, however many resets it gave.</summary>
        public bool PerReset { get; init; }

        /// <summary>How many can still be used at that time: one whose date passed does not count. Null = an older file that does not say how many of them ended.</summary>
        public int? Left(DateTimeOffset when)
        {
            var over = Expirations.Count(e => e <= when);
            return over == 0 ? Available : PerReset || Expirations.Count >= Available ? Math.Max(0, Available - over) : null;
        }
    }

    private static string PathFor(string? root) => Path.Combine(root ?? ClaudeIntegration.DataDirectory, "claude-resets.json");
    private static readonly object Sync = new();
    private static string? _cachedPath;
    private static long _cachedTicks, _cachedLength;
    private static Reading? _cachedReading;
    private static bool _cachedPending;
    private static Task _saveChain = Task.CompletedTask;

    /// <summary>A count read in the last three days, as the card's reset line; otherwise nothing is shown.</summary>
    public static ResetCredits? Current(DateTimeOffset now, string? root = null) => Shown(Real(now, root), UseOf(root), now);

    /// <summary>The newest real count: the page, or T3 Code (here or on the Mac). A test's folder has only the page's file.</summary>
    private static Reading? Real(DateTimeOffset now, string? root) => root is not null ? Newest(now, Load(root))
        : Newest(now, Load(), T3Usage.ReadResets(), MacQuota.ClaudeMirror is { } mirror ? T3Usage.ReadResets(mirror) : null);

    internal static Reading? Newest(DateTimeOffset now, params Reading?[] readings) =>
        readings.Where(r => r is not null && now - r.At <= TimeSpan.FromDays(3) && r.At <= now.AddMinutes(5)).MaxBy(r => r!.At);

    internal static ResetCredits? Shown(Reading? real, Use? use, DateTimeOffset now)
    {
        if (real?.Left(now) is not { } left) return null;
        // The ones about to end are the first to go.
        var spent = use is { SpentAt: { } at } && at > real.At ? Math.Min(use.Spent, left) : 0;
        return new ResetCredits(left - spent, real.Expirations.Where(e => e > now).OrderBy(e => e).Skip(spent).ToList()) { ReadAt = real.At, UsedAt = spent > 0 ? use!.SpentAt : null };
    }

    /// <summary>
    /// What the week's usage says between two counts. Using a reset empties the week and keeps its renewal time, and nothing else does:
    /// a renewal, another plan or another account change the time. So a count read before that is shown with one less, as an
    /// estimate, until somebody reads it again.
    /// </summary>
    internal sealed record Use(double Peak, DateTimeOffset RenewsAt, DateTimeOffset At)
    {
        /// <summary>The first reading that came empty, and the last full one before it: alone, it may be a reading that failed.</summary>
        public DateTimeOffset? LowAt { get; init; }
        public DateTimeOffset? HighAt { get; init; }
        /// <summary>Used since the last count, and when the week was first seen empty.</summary>
        public int Spent { get; init; }
        public DateTimeOffset? SpentAt { get; init; }
        /// <summary>The last real count, and when one came with fewer than the one before: that use is already in it.</summary>
        public Reading? Count { get; init; }
        public DateTimeOffset? CountedAt { get; init; }
    }

    internal static Use Next(Use? before, double used, DateTimeOffset renews, DateTimeOffset at, Reading? real)
    {
        var s = before ?? new Use(used, renews, at);
        if (real is not null && (s.Count is null || real.At > s.Count.At))
            s = s with { Count = real, CountedAt = s.Count?.Left(real.At) > real.Available ? real.At : s.CountedAt, Spent = s.SpentAt > real.At ? s.Spent : 0 };
        if (at <= s.At) return s;
        // Another renewal time: the week turned, or it is another plan or account. Starts over.
        if ((renews - s.RenewsAt).Duration() > TimeSpan.FromMinutes(10)) return s with { Peak = used, RenewsAt = renews, At = at, LowAt = null, HighAt = null };
        // Emptied: at least 15 points less, and a quarter or less of what it was (a limit that doubles or triples only shrinks it).
        if (s.Peak - used < 15 || s.LowAt is null && used > s.Peak / 4) return s with { Peak = Math.Max(s.Peak, used), At = at, LowAt = null, HighAt = null };
        if (s.LowAt is not { } low) return s with { At = at, LowAt = at, HighAt = s.At };
        // The second reading confirms it. Not discounted if the count was read after that, or already came with one less.
        var known = s.Count is not { } count || count.At >= low || s.CountedAt > s.HighAt;
        return s with { Peak = used, At = at, LowAt = null, HighAt = null, Spent = known ? s.Spent : s.Spent + 1, SpentAt = known ? s.SpentAt : low };
    }

    /// <summary>Every reading of the usage passes here, but only the sources that say the exact renewal time count (T3 Code, the terminal's line).</summary>
    internal static void Follow(ProviderSnapshot? exact, DateTimeOffset now, string? root = null)
    {
        if (exact is null or { Stale: true } or { Error: not null } || exact.Windows.FirstOrDefault(w => w.Kind == WindowKind.Weekly && w.Model is null)
                is not { ResetsAt: { } renews, ResetEstimated: false, Waiting: false, Unavailable: false } week
            || renews <= now || (week.SampledAt ?? exact.UpdatedAt) is not { } at) return;
        var real = Real(now, root);
        lock (Sync)
        {
            var before = UseOf(root);
            var next = Next(before, week.UsedPercent, renews, at, real);
            _use = (UsePath(root), next);
            if (before is null || Kept(before) != Kept(next)) SaveUse(next, root);
        }
    }

    /// <summary>What goes to the file when it changes; the rest moves with every reading and only matters in hours.</summary>
    private static (int, DateTimeOffset, DateTimeOffset?, int, DateTimeOffset?, DateTimeOffset?, int?) Kept(Use u) =>
        ((int)(u.Peak / 5), u.RenewsAt, u.LowAt, u.Spent, u.SpentAt, u.CountedAt, u.Count?.Available);

    private static (string Path, Use? Use)? _use;
    private static string UsePath(string? root) => Path.Combine(root ?? ClaudeIntegration.DataDirectory, "claude-resets-uso.json");

    internal static Use? UseOf(string? root)
    {
        var path = UsePath(root);
        lock (Sync)
        {
            if (_use is { } kept && kept.Path == path) return kept.Use;
            Use? read = null;
            try { if (File.Exists(path)) read = JsonSerializer.Deserialize<Use>(File.ReadAllText(path)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
            _use = (path, read);
            return read;
        }
    }

    /// <summary>Tests: what the next start of the app would read.</summary>
    internal static void Forget()
    {
        Task writing;
        lock (Sync) writing = _saveChain;
        writing.Wait(TimeSpan.FromSeconds(5));   // outside the lock: what waits to be written takes it
        lock (Sync) { _use = null; _cachedPath = null; }
    }

    private static void SaveUse(Use use, string? root)
    {
        if (root is null && Untouched) return;
        var (path, json) = (UsePath(root), JsonSerializer.Serialize(use));
        _saveChain = _saveChain.ContinueWith(_ =>
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path + ".tmp", json);
                File.Move(path + ".tmp", path, true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }, CancellationToken.None, TaskContinuationOptions.DenyChildAttach, TaskScheduler.Default);
    }

    /// <summary>A self-test, a preview or the Probe never writes over the owner's readings.</summary>
    private static bool Untouched => HostSystem.ReadOnly || HostSystem.SelfTest;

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
            var left = g.TryGetProperty("left", out var l) && l.ValueKind == JsonValueKind.Number && l.TryGetInt32(out var n) ? Math.Clamp(n, 0, 100) : 0;
            var paused = g.TryGetProperty("paused", out var p) && p.ValueKind == JsonValueKind.True;
            DateTimeOffset? end = g.TryGetProperty("ends", out var e) && e.ValueKind == JsonValueKind.String && DateTimeOffset.TryParse(e.GetString(), out var d) ? d : null;
            if (left == 0 || paused || end is { } over && over <= now) continue;
            available += left;
            if (end is { } until) ends.AddRange(Enumerable.Repeat(until, left));
        }
        return new Reading(available, ends.OrderBy(x => x).ToList(), now) { PerReset = true };
    }

    public static void Save(Reading reading, string? root = null)
    {
        if (root is null && Untouched) return;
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
    internal const string PageScript = """
        (() => {
          if (location.hostname !== 'claude.ai' || window.top !== window || !window.chrome || !window.chrome.webview) return;
          let busy = false, lastAt = 0;
          const read = async least => {
            if (busy || document.hidden || Date.now() - lastAt < least) return;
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
          const later = () => setTimeout(() => read(0), 4000);
          if (document.readyState === 'complete') later(); else addEventListener('load', later);
          // back in sight, it is read again (at most once a minute); and the clock ticks every minute, because one of
          // 10 minutes always found the last reading a few seconds short of 10 and only read every 20.
          document.addEventListener('visibilitychange', () => { if (!document.hidden) read(60000); });
          setInterval(() => read(600000), 60000);
        })();
        """;

#if WITH_CENTRAL
    public static void Watch(CoreWebView2 core)
    {
        _ = core.AddScriptToExecuteOnDocumentCreatedAsync(PageScript);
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
