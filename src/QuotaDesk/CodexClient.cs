using System.Diagnostics;
using System.Text.Json;

namespace AIUsageMonitor;

/// <summary>Reads Codex rate limits through the local `codex app-server` (account/rateLimits/read). No prompts are sent.</summary>
internal static class CodexClient
{
    private sealed record Resolved(string Path, string? Configured, long At);
    private static Resolved? _resolved;

    /// <summary>
    /// The answer is kept for 10 minutes while the file is still there. Every reading of the quota (and every
    /// conversation of the Central) used to look into each folder of the PATH and then walk the Codex app's folder.
    /// </summary>
    public static string? ResolveExecutable()
    {
        var configured = Environment.GetEnvironmentVariable("AI_MONITOR_CODEX_EXE");
        if (_resolved is { } known && known.Configured == configured && Environment.TickCount64 - known.At < 600_000 && File.Exists(known.Path)) return known.Path;
        var found = Find(configured);
        _resolved = found is null ? null : new(found, configured, Environment.TickCount64);
        return found;
    }

    private static string? Find(string? configured)
    {
        if (!string.IsNullOrWhiteSpace(configured) && File.Exists(configured)) return configured;
        // macOS and Linux: "codex" with no ".exe", from the PATH or from where npm, Homebrew and the Node
        // version managers put it, then inside the desktop app (place not checked on a real machine).
        if (!OperatingSystem.IsWindows())
            return HostSystem.FindProgram("codex") ?? new[] { "/Applications/Codex.app/Contents/Resources/codex", Path.Combine(HostSystem.Home, "Applications", "Codex.app", "Contents", "Resources", "codex") }.FirstOrDefault(File.Exists);
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var candidate = Path.Combine(dir.Trim('"'), "codex.exe");
                if (File.Exists(candidate)) return candidate;
            }
            catch (ArgumentException) { }
        }
        // The Codex desktop app keeps its CLI in a versioned folder that changes on every update.
        var bin = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenAI", "Codex", "bin");
        try
        {
            return Directory.Exists(bin)
                ? Directory.EnumerateFiles(bin, "codex.exe", SearchOption.AllDirectories)
                    .OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault()
                : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    public static async Task<ProviderSnapshot> ReadAsync(CancellationToken cancellationToken)
    {
        const string source = "codex app-server · account/rateLimits/read";
        if (HostSystem.FilesOnly) return ProviderSnapshot.Unavailable("Codex", "Codex CLI não consultado: leitura só dos arquivos.", source);
        var exe = ResolveExecutable();
        if (exe is null) return ProviderSnapshot.Unavailable("Codex", "Codex CLI não encontrado.", source);
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            // 25 s ran out while a render held the CPU at 100% (card stuck on "DESATUALIZADO").
            timeout.CancelAfter(TimeSpan.FromSeconds(60));
            var info = new ProcessStartInfo
            {
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                StandardOutputEncoding = System.Text.Encoding.UTF8,
                StandardInputEncoding = new System.Text.UTF8Encoding(false)
            };
            // The real program (an npm wrapper's Node and script, or the .exe) with ArgumentList; a configured .cmd/.bat
            // whose path cmd would alter (a literal %, for one) is refused with the reason.
            if (OperatingSystem.IsWindows() && (exe.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase) || exe.EndsWith(".bat", StringComparison.OrdinalIgnoreCase)))
            {
                info.FileName = "cmd.exe";
                info.ArgumentList.Add("/c");
                info.ArgumentList.Add(exe);
            }
            else info.FileName = exe;
            info.ArgumentList.Add("app-server");
            info.ArgumentList.Add("--stdio");
            // An app opened from the Dock or the menu does not get the terminal's PATH, and the npm "codex" needs node.
            if (!OperatingSystem.IsWindows()) info.Environment["PATH"] = HostSystem.SearchPath;
            using var process = new Process { StartInfo = info };
            process.Start();
            // Normal priority: it lives ~2 s, and below normal it starved behind renders.
            process.ErrorDataReceived += (_, _) => { }; // Drain stderr; never persist possible secrets.
            process.BeginErrorReadLine();
            try
            {
                await SendAsync(process, new
                {
                    method = "initialize", id = 1,
                    @params = new { clientInfo = new { name = "ai_usage_monitor", title = "QuotaDesk", version = "0.2.0" } }
                }, timeout.Token);
                (await ReadResultAsync(process, 1, timeout.Token)).Dispose();
                await SendAsync(process, new { method = "initialized" }, timeout.Token);
                await SendAsync(process, new { method = "account/rateLimits/read", id = 2 }, timeout.Token);
                using var response = await ReadResultAsync(process, 2, timeout.Token);
                return Parse(response.RootElement, source);
            }
            finally
            {
                // A child that cannot be ended (access denied) must not turn a quota reading into a crash.
                try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
                catch (Exception ex) when (ex is AggregateException or System.ComponentModel.Win32Exception or InvalidOperationException) { }
                using var waitCap = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                try { await process.WaitForExitAsync(waitCap.Token); } catch (OperationCanceledException) { }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or
            JsonException or InvalidOperationException or OperationCanceledException)
        {
            return ProviderSnapshot.Unavailable("Codex", ex switch
            {
                System.ComponentModel.Win32Exception => "Não foi possível iniciar o Codex CLI.",
                OperationCanceledException => "Tempo de consulta esgotado.",
                _ => "Não foi possível ler os limites do Codex."
            }, source);
        }
    }

    private static async Task SendAsync(Process process, object request, CancellationToken token)
    {
        await process.StandardInput.WriteLineAsync(JsonSerializer.Serialize(request).AsMemory(), token);
        await process.StandardInput.FlushAsync(token);
    }

    private static async Task<JsonDocument> ReadResultAsync(Process process, int id, CancellationToken token)
    {
        while (true)
        {
            var line = await process.StandardOutput.ReadLineAsync(token) ?? throw new IOException("App server closed.");
            if (line.Length == 0 || line[0] != '{') continue;
            var message = JsonDocument.Parse(line);
            var root = message.RootElement;
            if (!root.TryGetProperty("id", out var responseId) || responseId.ValueKind != JsonValueKind.Number ||
                !responseId.TryGetInt32(out var value) || value != id) { message.Dispose(); continue; }
            if (root.TryGetProperty("error", out _)) { message.Dispose(); throw new InvalidOperationException("App server returned an error."); }
            return message;
        }
    }

    internal static ProviderSnapshot Parse(JsonElement response, string source)
    {
        if (!response.TryGetProperty("result", out var result))
            return ProviderSnapshot.Unavailable("Codex", "Resposta sem limites.", source);
        var windows = new List<LimitWindow>();
        if (result.TryGetProperty("rateLimitsByLimitId", out var buckets) && buckets.ValueKind == JsonValueKind.Object)
        {
            // The general "codex" bucket first; model-specific buckets follow.
            foreach (var bucket in buckets.EnumerateObject().OrderBy(b => b.Name == "codex" ? 0 : 1))
                AddBucket(bucket.Value, bucket.Name, windows);
        }
        else if (result.TryGetProperty("rateLimits", out var single) && single.ValueKind == JsonValueKind.Object)
        {
            AddBucket(single, "codex", windows);
        }
        return windows.Count == 0
            ? ProviderSnapshot.Unavailable("Codex", "Nenhuma janela de cota disponível.", source)
            : new ProviderSnapshot("Codex", windows, DateTimeOffset.Now, null, source,
                Note: windows.Any(w => w.Kind == WindowKind.FiveHour) ? null : "O Codex não informa janela de 5 horas para esta conta.")
            { Resets = ParseResets(result), Plan = ParsePlan(result) };
    }

    /// <summary>"planType" (plus, pro, ...) when the app server includes it, at the top or inside a limits bucket.</summary>
    internal static string? ParsePlan(JsonElement result)
    {
        static string? Of(JsonElement e) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty("planType", out var p) &&
            p.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(p.GetString()) ? p.GetString() : null;
        if (Of(result) is { } top) return top;
        if (result.TryGetProperty("rateLimits", out var single) && Of(single) is { } s) return s;
        if (result.TryGetProperty("rateLimitsByLimitId", out var buckets) && buckets.ValueKind == JsonValueKind.Object &&
            buckets.TryGetProperty("codex", out var codex) && Of(codex) is { } c) return c;
        return null;
    }

    /// <summary>
    /// "rateLimitResetCredits": how many limit resets the account holds and, when listed, when each one expires.
    /// The expiry field name is not documented, so any date-like property whose name mentions expiry/validity is used.
    /// </summary>
    internal static ResetCredits? ParseResets(JsonElement result, DateTimeOffset? at = null)
    {
        if (!result.TryGetProperty("rateLimitResetCredits", out var resets) || resets.ValueKind != JsonValueKind.Object) return null;
        var expirations = new List<DateTimeOffset>();
        var listed = 0;
        if (resets.TryGetProperty("credits", out var credits) && credits.ValueKind == JsonValueKind.Array)
            foreach (var credit in credits.EnumerateArray())
            {
                listed++;
                if (credit.ValueKind != JsonValueKind.Object) continue;
                foreach (var property in credit.EnumerateObject())
                {
                    var name = property.Name.ToLowerInvariant();
                    if (!name.Contains("expir") && !name.Contains("valid")) continue;
                    if (LimitParsing.Epoch(property.Value) is { } when && when.Year > 2020) { expirations.Add(when); break; }
                }
            }
        var available = resets.TryGetProperty("availableCount", out var count) && count.TryGetInt32(out var n) ? n : listed;
        // only the dates of the ones that can still be used, so that one that ends later is discounted (ResetCredits.Left) and one already used is not.
        available = Math.Max(0, available);
        return new ResetCredits(available, expirations.Where(x => x > (at ?? DateTimeOffset.Now)).OrderBy(x => x).TakeLast(available).ToList());
    }

    /// <summary>
    /// The "rate_limits" object Codex writes into its own session log on every token count (snake_case:
    /// used_percent, window_minutes, resets_at). Only the general "codex" bucket counts.
    /// </summary>
    internal static List<LimitWindow> ParseLogLimits(JsonElement limits, DateTimeOffset? now = null)
    {
        var windows = new List<LimitWindow>();
        if (limits.ValueKind != JsonValueKind.Object) return windows;
        if (limits.TryGetProperty("limit_id", out var id) && id.ValueKind == JsonValueKind.String && id.GetString() is { } name && name != "codex") return windows;
        foreach (var key in new[] { "primary", "secondary" })
        {
            if (!limits.TryGetProperty(key, out var value) || value.ValueKind != JsonValueKind.Object) continue;
            var minutes = value.TryGetProperty("window_minutes", out var duration) && duration.TryGetInt32(out var n) ? n : 0;
            var window = LimitParsing.ParseWindow(value, LimitParsing.LabelForMinutes(minutes), "used_percent", LimitParsing.KindForMinutes(minutes));
            if (window is not null && (window.ResetsAt is null || window.ResetsAt > (now ?? DateTimeOffset.Now))) windows.Add(window);
        }
        return windows;
    }

    /// <summary>"plan_type" of the same object (the app server calls it "planType").</summary>
    internal static string? ParseLogPlan(JsonElement limits) =>
        limits.ValueKind == JsonValueKind.Object && limits.TryGetProperty("plan_type", out var plan) && plan.ValueKind == JsonValueKind.String &&
        !string.IsNullOrWhiteSpace(plan.GetString()) ? plan.GetString() : null;

    private static void AddBucket(JsonElement bucket, string id, List<LimitWindow> windows)
    {
        var general = id == "codex";
        var display = general ? "" : id;
        if (bucket.TryGetProperty("limitName", out var name) && name.ValueKind == JsonValueKind.String &&
            !string.IsNullOrWhiteSpace(name.GetString())) display = name.GetString()!;
        foreach (var key in new[] { "primary", "secondary" })
        {
            if (!bucket.TryGetProperty(key, out var value) || value.ValueKind != JsonValueKind.Object) continue;
            var minutes = value.TryGetProperty("windowDurationMins", out var duration) && duration.TryGetInt32(out var n) ? n : 0;
            var kind = general ? LimitParsing.KindForMinutes(minutes) : WindowKind.Other;
            var label = LimitParsing.LabelForMinutes(minutes);
            if (display.Length > 0) label = $"{display} · {label}";
            var window = LimitParsing.ParseWindow(value, label, "usedPercent", kind);
            if (window is not null && (window.ResetsAt is null || window.ResetsAt > DateTimeOffset.Now)) windows.Add(window);
        }
    }
}
