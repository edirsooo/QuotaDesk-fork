using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
#if WITH_CENTRAL
using Microsoft.Web.WebView2.Core;
#endif

namespace AIUsageMonitor;

/// <summary>
/// Google Flow has no connection that reports the balance, so it is read from the Flow page itself while it is open
/// in the Central: the number of credits the page shows (and the answer of its own balance request), and the date
/// the page gives for the next refill. Only those two facts leave the page; no cookie or token is read.
/// </summary>
internal static class FlowCredits
{
    public sealed record Reading(double Available, DateTimeOffset? ResetsAt, DateTimeOffset At);

    public static event Action? Changed;
    public const string Source = "Central · página do Flow";
    private static readonly object Sync = new();
    private static string FilePath => Path.Combine(ClaudeIntegration.DataDirectory, "credits", "flow-reading.json");

    public static Reading? Load(string? path = null)
    {
        try
        {
            path ??= FilePath;
            return File.Exists(path) && JsonSerializer.Deserialize<Reading>(File.ReadAllText(path)) is { } r && double.IsFinite(r.Available) && r.Available >= 0 ? r : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    /// <summary>Text the page shows in the account menu: "100 créditos do Google Flow" and "Redefinição do limite de uso: 20 de nov., 21:30".</summary>
    private const string Script = """
        (() => {
          if (!['labs.google', 'flow.google.com'].includes(location.hostname) || !window.chrome || !window.chrome.webview) return;
          let last = '', timer = 0;
          const scan = () => {
            const t = document.body ? document.body.innerText : '';
            const c = t.match(/(\d[\d.,]*)\s+(?:cr[eé]ditos?|credits?)\s+(?:(?:do|de|da|of|for|in)\s+)?(?:Google\s+)?Flow/i);
            if (!c) return;
            const r = t.match(/(?:Redefini[cç][aã]o do limite de uso|Usage limit resets?(?: on)?|Limit resets?(?: on)?)\s*:?\s*([^\n]{4,48})/i);
            const key = c[1] + '|' + (r ? r[1] : '');
            if (key === last) return;
            last = key;
            window.chrome.webview.postMessage({ flow: { credits: c[1], reset: r ? r[1].trim() : null } });
          };
          const start = () => new MutationObserver(() => { clearTimeout(timer); timer = setTimeout(scan, 500); })
            .observe(document.documentElement, { childList: true, subtree: true, characterData: true });
          if (document.documentElement) start(); else document.addEventListener('DOMContentLoaded', start);
        })();
        """;

    // Flow lives at flow.google.com; its older address (labs.google/fx/tools/flow) still leads there.
    private static bool IsFlow(Uri page) => page.Scheme == Uri.UriSchemeHttps && page.Host is "flow.google.com" or "labs.google";

#if WITH_CENTRAL
    private static readonly object QueueGate = new();
    private static Task _workChain = Task.CompletedTask;
    private static void EnqueueWork(Action action)
    {
        lock (QueueGate)
            _workChain = _workChain.ContinueWith(_ => { try { action(); } catch (Exception) { } },
                CancellationToken.None, TaskContinuationOptions.DenyChildAttach, TaskScheduler.Default);
    }

    /// <summary>Follows one browser tab: nothing happens unless it is showing Flow.</summary>
    public static void Watch(CoreWebView2 core)
    {
        _ = core.AddScriptToExecuteOnDocumentCreatedAsync(Script);
        core.WebMessageReceived += (_, e) =>
        {
            if (!Uri.TryCreate(e.Source, UriKind.Absolute, out var source) || !IsFlow(source)) return;
            var rawJson = e.WebMessageAsJson;
            EnqueueWork(() =>
            {
                try
                {
                    using var doc = JsonDocument.Parse(rawJson);
                    if (!doc.RootElement.TryGetProperty("flow", out var flow) || flow.ValueKind != JsonValueKind.Object) return;
                    if (flow.TryGetProperty("credits", out var c) && c.ValueKind == JsonValueKind.String && ParseAmount(c.GetString()!) is { } credits)
                        Report(credits, flow.TryGetProperty("reset", out var r) && r.ValueKind == JsonValueKind.String ? r.GetString() : null, DateTimeOffset.Now);
                    else if (c.ValueKind == JsonValueKind.String && c.GetString()!.Trim().Length > 0) ReadHealth.Missed("flow", DateTimeOffset.Now);
                }
                catch (Exception ex) when (ex is JsonException or InvalidOperationException) { }
            });
        };
        core.WebResourceResponseReceived += async (_, e) =>
        {
            // The page's own balance request: {"credits": 85, ...}.
            if (e.Response.StatusCode != 200 || !Uri.TryCreate(e.Request.Uri, UriKind.Absolute, out var uri)) return;
            if (!uri.Host.EndsWith("googleapis.com", StringComparison.OrdinalIgnoreCase) || !uri.AbsolutePath.EndsWith("/credits", StringComparison.OrdinalIgnoreCase)) return;
            if (!Uri.TryCreate(core.Source, UriKind.Absolute, out var page) || !IsFlow(page)) return;
            try
            {
                using var content = await e.Response.GetContentAsync();
                if (content is null || content.Length is 0 or > 100_000) return;
                using var doc = await JsonDocument.ParseAsync(content);
                if (doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("credits", out var c) && c.TryGetDouble(out var credits) && credits >= 0)
                    EnqueueWork(() => Report(credits, null, DateTimeOffset.Now));
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException or System.Runtime.InteropServices.COMException or IOException) { }
        };
    }
#endif

    public static void Report(double credits, string? resetText, DateTimeOffset now, string? path = null)
    {
        if (path is null) ReadHealth.Read("flow", now);
        path ??= FilePath;
        lock (Sync)
        {
            var old = Load(path);
            var reset = resetText is null ? null : ParseReset(resetText, now);
            // The balance request does not carry the date: keep the one read from the page while it is still ahead.
            reset ??= old?.ResetsAt is { } known && known > now ? known : null;
            var reading = new Reading(credits, reset, now);
            if (old is not null && old.Available == credits && old.ResetsAt == reset && now - old.At < TimeSpan.FromMinutes(1)) return;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(reading, new JsonSerializerOptions { WriteIndented = true }));
                File.Move(path + ".tmp", path, true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return; }
        }
        Changed?.Invoke();
    }

    /// <summary>
    /// The card's figures. The page gives the balance and the refill date; the monthly allowance is the user's to
    /// tell (credits dialog), and usage is the allowance minus what is left. A reading is good for a day and a half:
    /// it is taken only while the Flow tab is open.
    /// </summary>
    public static ProviderSnapshot Snapshot(Reading reading, CreditCycleSettings settings, DateTimeOffset now)
    {
        var total = settings.Allowance is > 0 ? settings.Allowance : null;
        var configured = settings.Period(now);
        var end = reading.ResetsAt ?? configured.End;
        var start = reading.ResetsAt is { } refill ? refill.AddMonths(-1) : configured.Start;
        var cycle = start is { } s && end is { } e && e > s && s <= now;
        var expired = cycle && end <= now;
        var stale = now - reading.At > TimeSpan.FromHours(36) || reading.At > now.AddMinutes(1) || expired;
        double? spent = total is { } t ? Math.Max(0, t - reading.Available) : null;
        var pt = CultureInfo.GetCultureInfo("pt-BR");
        var lines = new List<string> { $"Disponíveis: {CreditFigures.N(reading.Available)} (página do Flow, lida em {reading.At.LocalDateTime.ToString("dd/MM HH:mm", pt)})" };
        lines.Add(total is { } allowance ? $"Franquia do ciclo: {CreditFigures.N(allowance)} (configuração sua)" : "Franquia do ciclo: não informada; configure pelo botão direito.");
        if (spent is { } used) lines.Add($"Usados no ciclo: ~{CreditFigures.N(used)} (estimativa: franquia − saldo)");
        if (end is { } renewal) lines.Add($"Renovação: {renewal.LocalDateTime.ToString("dd/MM/yyyy HH:mm", pt)} ({(reading.ResetsAt is not null ? "página do Flow" : "configuração sua")})");
        else lines.Add("Renovação: ainda não lida. Abra o menu da conta na aba Flow da Central.");
        if (expired) lines.Add("O ciclo renovou depois da última leitura: abra a aba Flow na Central para atualizar.");
        else if (stale) lines.Add("Leitura antiga: abra a aba Flow na Central para atualizar.");
        lines.Add("O saldo só é lido enquanto a aba Flow da Central está aberta.");
        List<LimitWindow> windows = [];
        if (spent is { } consumed && total is { } whole)
            windows.Add(new LimitWindow("Mensal", Math.Clamp(consumed / whole * 100, 0, 100), cycle ? end : null, WindowKind.Monthly, reading.ResetsAt is null,
                cycle ? null : "abra o menu da conta na aba Flow") { StartsAt = cycle ? start : null });
        return new("Flow", windows, reading.At, Source: Source, Stale: stale, Note: string.Join("\n", lines)) { Credits = new CreditFigures(reading.Available, total, spent, true) { AllowanceManual = total is not null }, RenewsAt = cycle ? end : null };
    }

    /// <summary>"85", "1.250", "1,250" → the whole number of credits.</summary>
    public static double? ParseAmount(string text)
    {
        var digits = new string(text.Where(char.IsDigit).ToArray());
        return digits.Length is > 0 and < 10 && double.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : null;
    }

    private static readonly string[] Months = ["jan", "fev", "mar", "abr", "mai", "jun", "jul", "ago", "set", "out", "nov", "dez"];
    private static readonly string[] MonthsEn = ["jan", "feb", "mar", "apr", "may", "jun", "jul", "aug", "sep", "oct", "nov", "dec"];

    /// <summary>"20 de nov., 21:30" or "Nov 20, 9:30 PM", in this computer's time zone. A date without a year is the next one to come.</summary>
    public static DateTimeOffset? ParseReset(string text, DateTimeOffset now)
    {
        int day, month, hour, minute; int? year = null;
        var pt = Regex.Match(text, @"(\d{1,2})\s+de\s+([A-Za-zçÇ]{3,})\.?(?:\s+de\s+(\d{4}))?[,\s]*(?:às\s+)?(\d{1,2})[:h](\d{2})", RegexOptions.IgnoreCase);
        var en = Regex.Match(text, @"([A-Za-z]{3,})\.?\s+(\d{1,2})(?:,\s*(\d{4}))?[,\s]*(?:at\s+)?(\d{1,2}):(\d{2})\s*(AM|PM)?", RegexOptions.IgnoreCase);
        if (pt.Success)
        {
            month = Array.IndexOf(Months, pt.Groups[2].Value.ToLowerInvariant()[..3]) + 1;
            day = int.Parse(pt.Groups[1].Value, CultureInfo.InvariantCulture);
            if (pt.Groups[3].Success) year = int.Parse(pt.Groups[3].Value, CultureInfo.InvariantCulture);
            hour = int.Parse(pt.Groups[4].Value, CultureInfo.InvariantCulture);
            minute = int.Parse(pt.Groups[5].Value, CultureInfo.InvariantCulture);
        }
        else if (en.Success)
        {
            month = Array.IndexOf(MonthsEn, en.Groups[1].Value.ToLowerInvariant()[..3]) + 1;
            day = int.Parse(en.Groups[2].Value, CultureInfo.InvariantCulture);
            if (en.Groups[3].Success) year = int.Parse(en.Groups[3].Value, CultureInfo.InvariantCulture);
            hour = int.Parse(en.Groups[4].Value, CultureInfo.InvariantCulture);
            minute = int.Parse(en.Groups[5].Value, CultureInfo.InvariantCulture);
            if (en.Groups[6].Success) hour = hour % 12 + (en.Groups[6].Value.Equals("PM", StringComparison.OrdinalIgnoreCase) ? 12 : 0);
        }
        else return null;
        if (month < 1 || day is < 1 or > 31 || hour > 23 || minute > 59) return null;
        try
        {
            var local = new DateTime(year ?? now.LocalDateTime.Year, month, Math.Min(day, DateTime.DaysInMonth(year ?? now.LocalDateTime.Year, month)), hour, minute, 0, DateTimeKind.Local);
            if (year is null && local < now.LocalDateTime.AddDays(-2)) local = local.AddYears(1);
            return new DateTimeOffset(local);
        }
        catch (ArgumentOutOfRangeException) { return null; }
    }
}
