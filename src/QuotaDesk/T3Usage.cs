using System.Text.Json;

namespace AIUsageMonitor;

/// <summary>
/// Claude subscription usage as T3 Code records it in %USERPROFILE%\.t3\caches\claudeAgent.json while it is open:
/// exact percentages and reset times, with no click needed, and how many limit resets the account still has
///. Only the "usageLimits" block is used; the
/// rest of the file (account data included) is never kept, shown or sent. The format may change: then this source
/// simply disappears and the Claude app's history is used as before.
/// </summary>
internal static class T3Usage
{
    public static string ClaudePath => Path.Combine(HostSystem.T3Home, "caches", "claudeAgent.json");
    private static readonly TimeSpan FreshFor = TimeSpan.FromMinutes(30);
    /// <summary>What was in each file the last time it changed (one per file; with a single one, this PC's and the Mac's were read whole every time).</summary>
    private static readonly Dictionary<string, (string Stamp, Parsed? Data)> Cache = new(StringComparer.OrdinalIgnoreCase);
    private sealed record Parsed(DateTimeOffset At, List<LimitWindow> Windows, ClaudeResets.Reading? Resets);

    public static void Invalidate() { lock (Cache) Cache.Clear(); }

    private static Parsed? Load(string path)
    {
        var info = new FileInfo(path);
        if (!info.Exists) return null;
        var stamp = info.LastWriteTimeUtc.Ticks + "|" + info.Length;
        lock (Cache) if (Cache.TryGetValue(info.FullName, out var kept) && kept.Stamp == stamp) return kept.Data;
        using var stream = new FileStream(info.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var doc = JsonDocument.Parse(stream);
        var data = Parse(doc.RootElement);
        lock (Cache) Cache[info.FullName] = (stamp, data);
        return data;
    }

    /// <summary>The limit resets T3 Code read together with the usage; null when it does not say (another version, another kind of account).</summary>
    public static ClaudeResets.Reading? ReadResets(string? path = null)
    {
        try { return Load(path ?? ClaudePath)?.Resets; }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Null when T3 is not installed, has no usage block or the file cannot be read right now.</summary>
    public static ProviderSnapshot? ReadClaude(DateTimeOffset now, string? path = null)
    {
        try
        {
            // A reading dated in the future (wrong clock) would look fresh forever.
            if (Load(path ?? ClaudePath) is not { } c || c.At - now > TimeSpan.FromMinutes(5)) return null;
            // Windows whose resets all passed no longer describe current usage. While one is still valid, the others stay
            //: WithRenewals shows them waiting for a new reading, and the plan did not lose them.
            var windows = c.Windows.Any(w => w.ResetsAt is null || w.ResetsAt > now) ? c.Windows.ToArray() : [];
            if (windows.Length == 0) return null;
            var stale = now - c.At > FreshFor;
            return new ProviderSnapshot("Claude Code", windows, c.At, null, "T3 Code · uso da assinatura (exato)", stale,
                stale ? $"Último dado do T3 Code {LimitParsing.Ago(now - c.At)}. Abra o T3 Code para atualizar sozinho." : null);
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>
    /// "resetCredits": how many there are ("availableCount"), when the next one ends and, when they are of more than one kind, each kind with its
    /// own count and date. Anything out of that format says nothing: not told is not zero.
    /// </summary>
    private static ClaudeResets.Reading? ResetsOf(JsonElement usage, DateTimeOffset at)
    {
        static int? Count(JsonElement e) => e.TryGetProperty("availableCount", out var n) && n.ValueKind == JsonValueKind.Number && n.TryGetInt32(out var c) && c is >= 0 and <= 1000 ? c : null;
        static DateTimeOffset? Date(JsonElement e, string name) => e.TryGetProperty(name, out var d) && d.ValueKind == JsonValueKind.String && DateTimeOffset.TryParse(d.GetString(), out var when) ? when : null;
        if (!usage.TryGetProperty("resetCredits", out var credits) || credits.ValueKind != JsonValueKind.Object || Count(credits) is not { } available) return null;
        var ends = new List<DateTimeOffset>();
        if (credits.TryGetProperty("options", out var options) && options.ValueKind == JsonValueKind.Array)
            foreach (var kind in options.EnumerateArray().Where(k => k.ValueKind == JsonValueKind.Object))
                if (Count(kind) is { } some && Date(kind, "expiresAt") is { } end) ends.AddRange(Enumerable.Repeat(end, some));
        if (ends.Count == 0 && Date(credits, "nextExpiresAt") is { } next) ends.Add(next);
        // Only what had not ended when it was read, and never more dates than resets.
        return new(available, ends.Where(e => e > at).Order().Take(available).ToList(), at) { PerReset = true };
    }

    private static Parsed? Parse(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("usageLimits", out var usage) ||
            usage.ValueKind != JsonValueKind.Object || !usage.TryGetProperty("checkedAt", out var checkedAt) ||
            LimitParsing.Epoch(checkedAt) is not { } at ||
            !usage.TryGetProperty("windows", out var list) || list.ValueKind != JsonValueKind.Array) return null;
        var windows = new List<LimitWindow>();
        foreach (var item in list.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("id", out var id) || id.ValueKind != JsonValueKind.String) continue;
            var (label, kind) = id.GetString() switch
            {
                "five_hour" => ("5 horas", WindowKind.FiveHour),
                "seven_day" => ("Semanal", WindowKind.Weekly),
                _ => ("", WindowKind.Other)
            };
            // Per-model windows: shown as "Semanal · Fable", never as the plan's limit.
            var model = label.Length == 0 ? ModelOf(id.GetString()!) : null;
            if (model is { } m) label = m.Window + " · " + m.Name;
            if (label.Length == 0) continue;
            if (LimitParsing.ParseWindow(item, label, "usedPercent", kind) is { } window) windows.Add(window with { Model = model?.Name });
        }
        return new(at, windows, ResetsOf(usage, at));
    }

    /// <summary>"seven_day_fable" → ("Semanal", "Fable"); null for anything else (other formats are left out).</summary>
    internal static (string Window, string Name)? ModelOf(string id)
    {
        foreach (var (prefix, window) in new[] { ("seven_day_", "Semanal"), ("five_hour_", "5 horas") })
        {
            if (!id.StartsWith(prefix, StringComparison.Ordinal)) continue;
            var name = id[prefix.Length..];
            if (name.Length is 0 or > 24 || !name.All(c => char.IsAsciiLetterOrDigit(c) || c == '_')) return null;
            var words = name.Split('_', StringSplitOptions.RemoveEmptyEntries);
            return words.Length == 0 ? null : (window, string.Join(' ', words.Select(w => char.ToUpperInvariant(w[0]) + w[1..])));
        }
        return null;
    }

    /// <summary>The exact source to use: the newest of the Claude Code statusLine and T3 Code that has data.</summary>
    internal static ProviderSnapshot? Newest(ProviderSnapshot? statusLine, ProviderSnapshot? t3, DateTimeOffset now) =>
        t3 is null ? statusLine
        : statusLine is null || statusLine.Windows.Count == 0 ? t3
        : t3.UpdatedAt >= statusLine.UpdatedAt ? Complete(t3, statusLine, now) : Complete(statusLine, t3, now);

    /// <summary>A window only the other source has (or has still valid) is kept when both readings are from about the same time.</summary>
    private static ProviderSnapshot Complete(ProviderSnapshot newest, ProviderSnapshot other, DateTimeOffset now)
    {
        if (newest.UpdatedAt - other.UpdatedAt > FreshFor) return newest;
        bool Expired(LimitWindow w) => w.ResetsAt <= now;
        // Matched by window and model: "Semanal" and "Semanal · Fable" are different limits.
        static bool Same(LimitWindow a, LimitWindow b) => a.Kind == b.Kind && a.Model == b.Model;
        var extra = other.Windows.Where(w => w.ResetsAt > now && (newest.Windows.FirstOrDefault(n => Same(n, w)) is not { } own || Expired(own)))
            .Select(w => w with { SampledAt = w.SampledAt ?? other.UpdatedAt }).ToArray();
        return newest with { Windows = newest.Windows.Where(w => extra.All(x => !Same(x, w))).Concat(extra).ToArray() };
    }
}
