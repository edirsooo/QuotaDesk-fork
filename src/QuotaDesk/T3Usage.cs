using System.Text.Json;

namespace AIUsageMonitor;

/// <summary>
/// Claude subscription usage as T3 Code records it in %USERPROFILE%\.t3\caches\claudeAgent.json while it is open:
/// exact percentages and reset times, with no click needed. Only the "usageLimits" block is used; the
/// rest of the file (account data included) is never kept, shown or sent. The format may change: then this source
/// simply disappears and the Claude app's history is used as before.
/// </summary>
internal static class T3Usage
{
    public static string ClaudePath => Path.Combine(HostSystem.T3Home, "caches", "claudeAgent.json");
    private static readonly TimeSpan FreshFor = TimeSpan.FromMinutes(30);
    private static string? _stamp;
    private static (DateTimeOffset At, List<LimitWindow> Windows)? _cached;

    public static void Invalidate() => _stamp = null;

    /// <summary>Null when T3 is not installed, has no usage block or the file cannot be read right now.</summary>
    public static ProviderSnapshot? ReadClaude(DateTimeOffset now, string? path = null)
    {
        try
        {
            var info = new FileInfo(path ?? ClaudePath);
            if (!info.Exists) return null;
            var stamp = info.FullName + "|" + info.LastWriteTimeUtc.Ticks + "|" + info.Length;
            if (stamp != _stamp)
            {
                using var stream = new FileStream(info.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var doc = JsonDocument.Parse(stream);
                _cached = Parse(doc.RootElement);
                _stamp = stamp;
            }
            // A reading dated in the future (wrong clock) would look fresh forever.
            if (_cached is not { } c || c.At - now > TimeSpan.FromMinutes(5)) return null;
            // Windows whose resets all passed no longer describe current usage. While one is still valid, the others stay:
            // WithRenewals shows them waiting for a new reading, and the plan did not lose them.
            var windows = c.Windows.Any(w => w.ResetsAt is null || w.ResetsAt > now) ? c.Windows.ToArray() : [];
            if (windows.Length == 0) return null;
            var stale = now - c.At > FreshFor;
            return new ProviderSnapshot("Claude Code", windows, c.At, null, "T3 Code · uso da assinatura (exato)", stale,
                stale ? $"Último dado do T3 Code {LimitParsing.Ago(now - c.At)}. Abra o T3 Code para atualizar sozinho." : null);
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { return null; }
    }

    private static (DateTimeOffset, List<LimitWindow>)? Parse(JsonElement root)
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
        return (at, windows);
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
