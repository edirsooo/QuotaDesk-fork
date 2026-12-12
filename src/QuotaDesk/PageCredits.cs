using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
#if WITH_CENTRAL
using Microsoft.Web.WebView2.Core;
#endif

namespace AIUsageMonitor;

/// <summary>
/// Services without an official balance connection (HeyGen, Suno, Adobe Firefly, Kling, Runway, Leonardo, and
/// ElevenLabs while no API key is set) are read like Flow: from the service's own page open in the Central, already
/// signed in. The page sends only the short lines that mention credits or the renewal; no cookie or token is read.
/// Flow keeps its own reader (<see cref="FlowCredits"/>).
/// </summary>
internal static class PageCredits
{
    public sealed record Reading(double Available, double? Total, DateTimeOffset? ResetsAt, DateTimeOffset At);

    public static event Action? Changed;
    public const string Source = "Central · página do serviço";
    private static readonly object Sync = new();
    private static string Root => Path.Combine(ClaudeIntegration.DataDirectory, "credits");
    public static string PathFor(string id, string? root = null) => Path.Combine(root ?? Root, id + "-page.json");

    /// <summary>The sites read here and the hosts each one lives on.</summary>
    internal static readonly (string Id, string[] Hosts)[] Sites =
    [
        ("elevenlabs", ["elevenlabs.io"]),
        ("heygen", ["app.heygen.com"]),
        ("suno", ["suno.com"]),
        ("firefly", ["firefly.adobe.com"]),
        ("kling", ["app.klingai.com", "klingai.com"]),
        ("runway", ["app.runwayml.com"]),
        ("leonardo", ["app.leonardo.ai"]),
    ];

    public static bool Reads(string id) => Sites.Any(s => s.Id == id);

    /// <summary>Sales, price and help pages. The same expression is in <see cref="Script"/> (blockedPath): change both.</summary>
    internal const string BlockedPath = @"/(pricing|plans?|precos?|pre%C3%A7os|subscribe|checkout|blog|docs?)(/|$)";

    public static string? ServiceFor(Uri page)
    {
        if (page.Scheme != Uri.UriSchemeHttps) return null;
        // Sales and price pages list plan allowances ("2.500 credits/month"), not the balance.
        if (Regex.IsMatch(page.AbsolutePath, BlockedPath, RegexOptions.IgnoreCase)) return null;
        foreach (var (id, hosts) in Sites)
            if (hosts.Any(h => page.Host.Equals(h, StringComparison.OrdinalIgnoreCase) || page.Host.EndsWith("." + h, StringComparison.OrdinalIgnoreCase)))
                return id;
        return null;
    }

    // kept in memory between the card's 5 s ticks (see SavedReadings).
    private static readonly SavedReadings<Reading> Saved = new();
    /// <summary>Checks only: how many times a reading's file was really opened.</summary>
    internal static int FileReads => Saved.FileReads;

    public static Reading? Load(string id, string? root = null) => Saved.Get(PathFor(id, root), Read);

    private static Reading? Read(string path)
    {
        try
        {
            return File.Exists(path) && JsonSerializer.Deserialize<Reading>(File.ReadAllText(path)) is { } r &&
                   double.IsFinite(r.Available) && r.Available >= 0 && (r.Total is null || double.IsFinite(r.Total.Value) && r.Total > 0) ? r : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    /// <summary>Removes the saved reading. A file that cannot be removed (in use, no permission) is reported, never hidden.</summary>
    public static void Forget(string id, string? root = null)
    {
        // Delete directly: File.Exists returns false on access denied and would hide the failure.
        // A missing file or folder already means "forgotten"; Changed fires only after success.
        var path = PathFor(id, root);
        try { File.Delete(path); }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new IOException("Não foi possível apagar a leitura salva (o arquivo está em uso ou sem permissão). Tente de novo.", ex);
        }
        finally { Saved.Drop(path); }
        Changed?.Invoke();
    }

    /// <summary>
    /// Runs in every Central page and does nothing outside the sites above. At most every 4 s (about 1 s after a click),
    /// and only while the page is visible, it sends the lines (and their neighbours, where the number often sits) that
    /// talk about credits.
    /// Account menus live in shadow roots, so those are always read, observed
    /// one by one (the page's observer does not see inside them) and looked at again after a click; a busy page no longer
    /// postpones the reading for ever; lines with a number go first, so the balance is never cut off by generic text.
    /// </summary>
    private const string Script = """
        (() => {
          const hosts = ['elevenlabs.io','app.heygen.com','suno.com','firefly.adobe.com','klingai.com','app.runwayml.com','app.leonardo.ai'];
          const h = location.hostname;
          if (!hosts.some(x => h === x || h.endsWith('.' + x)) || !window.chrome || !window.chrome.webview) return;
          let last = '', timer = 0, dueAt = 0, lastAt = 0, sentAt = 0;
          // Same rule as PageCredits.BlockedPath. Looked at on every reading: a single-page app moves without reloading.
          const blockedPath = /\/(pricing|plans?|precos?|pre%C3%A7os|subscribe|checkout|blog|docs?)(\/|$)/i;
          const words = /cr[eé]dit|token|generativ|renov|renew|reset|redefin|refresh|reinicia|remaining|restantes/i;
          const skip = new Set(['SVG', 'PATH', 'SCRIPT', 'STYLE', 'NOSCRIPT', 'TEMPLATE']);
          // One timer, never pushed further away: only a sooner reading replaces the one already waiting.
          const later = soon => {
            const wait = soon === true ? 900 : Math.max(800, 4000 - (Date.now() - lastAt));
            if (timer && Date.now() + wait >= dueAt) return;
            clearTimeout(timer);
            dueAt = Date.now() + wait;
            timer = setTimeout(() => { timer = 0; scan(); }, wait);
          };
          const observer = new MutationObserver(() => later());
          const watched = new WeakSet();
          const watch = node => {
            if (!node || watched.has(node)) return;
            watched.add(node);
            observer.observe(node, { childList: true, subtree: true, characterData: true });
          };
          // Account menus (Adobe's) live in shadow roots or same-site frames, which body.innerText does not include.
          const deep = () => {
            const parts = [document.body ? document.body.innerText : ''];
            let visited = 0;
            const skipped = n => skip.has(n.tagName.toUpperCase());
            const textOf = n => n.nodeType === 3 ? n.textContent : n.nodeType === 1 && !skipped(n) ? (n.innerText ?? n.textContent) : '';
            const visit = (root, depth) => {
              if (depth > 10 || visited > 8000) return;
              const walker = document.createTreeWalker(root, NodeFilter.SHOW_ELEMENT, { acceptNode: n => skipped(n) ? NodeFilter.FILTER_REJECT : NodeFilter.FILTER_ACCEPT });
              for (let el = walker.nextNode(); el && visited <= 8000; el = walker.nextNode()) {
                visited++;
                const shadow = el.shadowRoot;
                if (shadow) {
                  watch(shadow);
                  for (const n of shadow.childNodes) { const t = textOf(n); if (t) parts.push(t); }
                  visit(shadow, depth + 1);
                }
                if (el.tagName === 'IFRAME') {
                  try {
                    const d = el.contentDocument;
                    const loc = d && d.location;
                    // Before any text is read: a price or checkout frame never speaks for the page that holds it.
                    if (!loc || blockedPath.test(loc.pathname)) continue;
                    if (d.body) { parts.push(d.body.innerText); visit(d.body, depth + 1); }
                  } catch (_) { }
                }
              }
            };
            try { if (document.body) visit(document.body, 0); } catch (_) { }
            return parts.join('\n');
          };
          const scan = () => {
            if (blockedPath.test(location.pathname)) return;
            if (document.hidden || !document.body) return;
            lastAt = Date.now();
            const lines = deep().split('\n').map(l => l.trim()).filter(l => l.length > 0 && l.length < 140);
            const keep = new Set();
            // At most 60 lines (each with its neighbours): first the ones that read like a balance or a renewal, then the
            // other ones with a credit word and a number, then the rest.
            const take = test => lines.forEach((l, i) => { if (test(l)) for (const j of [i, i - 1, i + 1]) if (j >= 0 && j < lines.length && keep.size < 60) keep.add(j); });
            take(l => words.test(l) && /\d/.test(l) && /restantes|remaining|redefin|renov|renew|reset|reinicia|\d\s*\/\s*\d/i.test(l));
            take(l => words.test(l) && /\d/.test(l));
            take(l => words.test(l));
            const text = [...keep].sort((a, b) => a - b).map(i => lines[i]).join('\n');
            // The same text again after a minute still counts: it renews the time of the reading.
            if (!text || (text === last && Date.now() - sentAt < 60000)) return;
            last = text;
            sentAt = Date.now();
            window.chrome.webview.postMessage({ pageCredits: { text } });
          };
          const start = () => { watch(document.documentElement); later(); };
          if (document.documentElement) start(); else document.addEventListener('DOMContentLoaded', start);
          addEventListener('load', () => later());
          addEventListener('click', () => later(true), true);
          addEventListener('pointerup', () => later(true), true);
          document.addEventListener('visibilitychange', () => { if (!document.hidden) sentAt = 0; later(true); });
        })();
        """;

#if WITH_CENTRAL
    private static readonly object QueueGate = new();
    private static Task _workChain = Task.CompletedTask;
    private static void EnqueueWork(Action action)
    {
        lock (QueueGate)
            _workChain = _workChain.ContinueWith(_ => { try { action(); } catch (Exception) { } },
                CancellationToken.None, TaskContinuationOptions.DenyChildAttach, TaskScheduler.Default);
    }

    /// <summary>
    /// Follows one browser tab: nothing happens unless it is showing one of the sites above. <paramref name="root"/> is
    /// only for the self-test, which reads into a folder of its own (the user's readings are never touched).
    /// </summary>
    public static Task Watch(CoreWebView2 core, string? root = null)
    {
        var added = core.AddScriptToExecuteOnDocumentCreatedAsync(Script);
        core.WebMessageReceived += (_, e) =>
        {
            if (!Uri.TryCreate(e.Source, UriKind.Absolute, out var source) || ServiceFor(source) is not { } id) return;
            var rawJson = e.WebMessageAsJson;
            EnqueueWork(() =>
            {
                try
                {
                    using var doc = JsonDocument.Parse(rawJson);
                    if (!doc.RootElement.TryGetProperty("pageCredits", out var page) || page.ValueKind != JsonValueKind.Object ||
                        !page.TryGetProperty("text", out var t) || t.ValueKind != JsonValueKind.String) return;
                    var now = DateTimeOffset.Now;
                    if (Parse(id, t.GetString()!, now) is { } found) Report(id, found.Available, found.Total, found.ResetsAt, now, root);
                    else if (t.GetString()!.Trim().Length > 0) ReadHealth.Missed(id, now, root);
                }
                catch (Exception ex) when (ex is JsonException or InvalidOperationException) { }
            });
        };
        core.WebResourceResponseReceived += async (_, e) =>
        {
            // Suno's own billing request answers with the balance and the monthly allowance.
            if (e.Response.StatusCode != 200 || !Uri.TryCreate(e.Request.Uri, UriKind.Absolute, out var uri)) return;
            if (!uri.Host.EndsWith("suno.com", StringComparison.OrdinalIgnoreCase) || !uri.AbsolutePath.Contains("/billing/info", StringComparison.OrdinalIgnoreCase)) return;
            if (!Uri.TryCreate(core.Source, UriKind.Absolute, out var page) || ServiceFor(page) != "suno") return;
            try
            {
                using var content = await e.Response.GetContentAsync();
                if (content is null || content.Length is 0 or > 200_000) return;
                using var reader = new StreamReader(content);
                var body = await reader.ReadToEndAsync();
                var now = DateTimeOffset.Now;
                EnqueueWork(() =>
                {
                    try { if (ParseSunoBilling(body, now) is { } found) Report("suno", found.Available, found.Total, found.ResetsAt, now, root); }
                    catch (Exception ex) when (ex is JsonException or InvalidOperationException) { }
                });
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException or System.Runtime.InteropServices.COMException or IOException) { }
        };
        return added;
    }
#endif

    public static void Report(string id, double available, double? total, DateTimeOffset? reset, DateTimeOffset now, string? root = null)
    {
        if (root is null && double.IsFinite(available) && available >= 0) ReadHealth.Read(id, now);
        if (!double.IsFinite(available) || available < 0) return;
        if (total is { } t && (!double.IsFinite(t) || t <= 0 || t < available)) total = null;
        var path = PathFor(id, root);
        lock (Sync)
        {
            var old = Load(id, root);
            // A later reading without the date (or the allowance) keeps the one already known while it is still ahead.
            reset ??= old?.ResetsAt is { } known && known > now ? known : null;
            total ??= old?.Total is { } whole && whole >= available && old.ResetsAt == reset ? whole : null;
            if (old is not null && old.Available == available && old.Total == total && old.ResetsAt == reset && now - old.At < TimeSpan.FromMinutes(1)) return;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(new Reading(available, total, reset, now), new JsonSerializerOptions { WriteIndented = true }));
                File.Move(path + ".tmp", path, true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return; }
            finally { Saved.Drop(path); }   // the next question reads the file just written
        }
        Changed?.Invoke();
    }

    // ------------------------------------------------------------------ reading the lines the page sent

    private const string Num = @"(\d{1,3}(?:[.,  ]\d{3})+(?:[.,]\d{1,2})?|\d+(?:[.,]\d{1,2})?)";
    private const string Word = @"(?:cr[eé]ditos?|credits?|tokens?)(?:\s+generativos)?";
    private const string Pre = @"(?:generative\s+|fast\s+)?";
    private static readonly Regex Pair = new($@"{Num}\s*(?:/|of|de)\s*{Num}\s*{Pre}{Word}", RegexOptions.IgnoreCase);
    private static readonly Regex Left = new($@"{Num}\s*{Pre}{Word}\s*(?:restantes?|remaining|left|dispon[ií]veis)", RegexOptions.IgnoreCase);
    private static readonly Regex LabelFirst = new($@"(?:{Pre}{Word}\s*(?:restantes?|remaining|left|dispon[ií]veis|balance|saldo)|(?:remaining|restantes|saldo(?:\s+de)?|balance)\s+{Pre}{Word})\s*:?\s*{Num}(?![\d/])", RegexOptions.IgnoreCase);
    private static readonly Regex Plain = new($@"(?<![\d.,])\b{Num}\s*{Pre}{Word}\b", RegexOptions.IgnoreCase);
    // HeyGen: "100 usados" and "200 restantes" on lines of their own.
    private static readonly Regex LeftAlone = new($@"^{Num}\s+(?:restantes?|remaining|left|dispon[ií]veis)$", RegexOptions.IgnoreCase);
    private static readonly Regex UsedAlone = new($@"^{Num}\s+(?:usados?|used|utilizados?)$", RegexOptions.IgnoreCase);
    private static readonly Regex LabelOnly = new($@"^{Pre}{Word}\s*:?\s*{Num}$", RegexOptions.IgnoreCase);
    // Lines that are about buying or plans, not about this account's balance.
    private static readonly Regex Sales = new(@"/\s*(?:m[eê]s|month|mo|ano|year|yr)\b|por\s+m[eê]s|per\s+(?:month|year)|mensais|monthly|\$|R\$|US\$|€|£|\b(?:buy|comprar|upgrade|assinar|subscribe|get|ganhe|earn|save|economize|off|desconto|grátis|free|bonus|b[oô]nus|top.?up|recarga|price|pre[cç]o|plans?|planos?|per\s+(?:video|image|second|minute))\b|%", RegexOptions.IgnoreCase);
    private static readonly Regex LeftPair = new($@"{Pre}{Word}\s*(?:left|remaining|restantes?)\s*:?\s*{Num}\s*(?:/|of|de)\s*{Num}", RegexOptions.IgnoreCase);
    private static readonly Regex Money = new(@"\$|R\$|€|£", RegexOptions.IgnoreCase);
    private static readonly Regex Used = new(@"\b(?:used|usados?|utilizados?|consumidos?|spent|gastos?)\b", RegexOptions.IgnoreCase);
    private static readonly Regex Renewal = new(@"(?:renova(?:[cç][aã]o)?(?:\s+em)?|reinicia(?:\s+em)?|restarts?(?:\s+on)?|renews?(?:\s+on)?|resets?(?:\s+on)?|refresh(?:es)?(?:\s+on)?|redefini[cç][aã]o[^:\n]{0,30}|pr[oó]xima\s+(?:cobran[cç]a|renova[cç][aã]o)|next\s+(?:billing|renewal|refill))\s*:?\s*([^\n]{3,48})", RegexOptions.IgnoreCase);

    /// <summary>
    /// Balance, allowance and renewal from the lines the page sent. Clear forms come first ("120 / 500 créditos",
    /// "Credits remaining: 1.234"); a bare "85 credits" only counts on a line that is not about prices or plans.
    /// </summary>
    public static Reading? Parse(string id, string text, DateTimeOffset now)
    {
        var lines = text.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).Take(80).ToList();
        // A number on the line after its label ("Credits" / "1,234") is read as one line.
        var joined = lines.Select((l, i) => i + 1 < lines.Count ? l + " " + lines[i + 1] : l).ToList();
        double? available = null, total = null;

        bool Try(Func<string, bool> attempt, IEnumerable<string> source) { foreach (var l in source) if (attempt(l)) return true; return false; }
        bool PairOf(string l)
        {
            if (Sales.IsMatch(l) || Pair.Match(l) is not { Success: true } m || ParseNumber(m.Groups[1].Value) is not { } a || ParseNumber(m.Groups[2].Value) is not { } b || b <= 0 || a > b) return false;
            (available, total) = Used.IsMatch(l) ? (b - a, b) : (a, b);
            return true;
        }
        bool One(Regex rx, string l)
        {
            if (Sales.IsMatch(l) || rx.Match(l) is not { Success: true } m || ParseNumber(m.Groups[1].Value) is not { } n || Used.IsMatch(l)) return false;
            available = n;
            return true;
        }
        bool UsedAndLeft(string l)
        {
            if (LeftAlone.Match(l) is not { Success: true } m || ParseNumber(m.Groups[1].Value) is not { } left) return false;
            available = left;
            foreach (var u in lines)
                if (UsedAlone.Match(u) is { Success: true } um && ParseNumber(um.Groups[1].Value) is { } used) { total = used + left; break; }
            return true;
        }
        // (Higgsfield): "Monthly credits left 2 158 / 3 000" is this account's balance and allowance, even with
        // "monthly" on the line; a price on it still rules it out.
        bool LeftOf(string l)
        {
            if (Money.IsMatch(l) || LeftPair.Match(l) is not { Success: true } m || ParseNumber(m.Groups[1].Value) is not { } a || ParseNumber(m.Groups[2].Value) is not { } b || b <= 0 || a > b) return false;
            (available, total) = (a, b);
            return true;
        }
        var found = Try(LeftOf, lines) || Try(PairOf, lines) || Try(l => One(Left, l), lines) || Try(l => One(LabelFirst, l), joined) ||
                    Try(l => One(LabelOnly, l), joined) || Try(UsedAndLeft, lines) || Try(l => One(Plain, l), lines);
        if (!found || available is not { } balance) return null;
        // the credits' reset comes before any other renewal on the page; the plan's own renewal more than
        // 40 days ahead ("Your plan renews November 29, 2027" on an annual plan) is never the credits' one.
        DateTimeOffset? reset = null;
        var rank = int.MaxValue;
        foreach (var l in lines)
        {
            if (Renewal.Match(l) is not { Success: true } r || ParseDate(r.Groups[1].Value, now) is not { } d || d <= now.AddMinutes(-1)) continue;
            var credits = Regex.IsMatch(l, @"cr[eé]dit|token", RegexOptions.IgnoreCase);
            if (!credits && Regex.IsMatch(l, @"\b(?:plan|plano|subscription|assinatura)\b", RegexOptions.IgnoreCase) && d > now.AddDays(40)) continue;
            var score = credits ? 0 : 1;
            if (score < rank) (reset, rank) = (d, score);
        }
        return new Reading(balance, total, reset, now);
    }

    /// <summary>Suno's billing answer: "total_credits_left", "monthly_limit" and, when present, the renewal day.</summary>
    public static Reading? ParseSunoBilling(string json, DateTimeOffset now)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object) return null;
        static double? Number(JsonElement o, string name) =>
            o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var n) && double.IsFinite(n) && n >= 0 ? n : null;
        if ((Number(root, "total_credits_left") ?? Number(root, "credits")) is not { } left) return null;
        var limit = Number(root, "monthly_limit");
        DateTimeOffset? reset = null;
        foreach (var name in new[] { "renews_on", "period_end", "next_billing_date" })
            if (root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String &&
                DateTimeOffset.TryParse(v.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var d) && d > now) { reset = d; break; }
        return new Reading(left, limit is > 0 ? limit : null, reset, now);
    }

    /// <summary>"85", "1.250", "1,250", "12,5", "1.234,56", "10 000" → the number. A last group of three digits is thousands.</summary>
    public static double? ParseNumber(string text)
    {
        var s = text.Trim().Replace(" ", " ");
        var last = s.LastIndexOfAny(['.', ',', ' ']);
        string whole, frac = "";
        if (last >= 0 && s.Length - last - 1 is 1 or 2 && s[last] != ' ') { whole = s[..last]; frac = s[(last + 1)..]; }
        else whole = s;
        whole = new string(whole.Where(char.IsDigit).ToArray());
        if (whole.Length is 0 or > 9) return null;
        return double.TryParse(frac.Length > 0 ? whole + "." + frac : whole, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var n) ? n : null;
    }

    private static readonly string[] Months = ["jan", "fev", "mar", "abr", "mai", "jun", "jul", "ago", "set", "out", "nov", "dez"];
    private static readonly string[] MonthsEn = ["jan", "feb", "mar", "apr", "may", "jun", "jul", "aug", "sep", "oct", "nov", "dec"];

    /// <summary>A renewal as pages write it: with a time (as Flow's), a day or "em 5 dias".</summary>
    public static DateTimeOffset? ParseDate(string text, DateTimeOffset now)
    {
        if (FlowCredits.ParseReset(text, now) is { } withTime) return withTime;
        if (Regex.Match(text, @"\b(?:in|em)\s+(\d{1,3})\s+(?:days?|dias?)\b", RegexOptions.IgnoreCase) is { Success: true } rel)
            return new DateTimeOffset(now.LocalDateTime.Date.AddDays(int.Parse(rel.Groups[1].Value, CultureInfo.InvariantCulture)));
        int day, month; int? year = null;
        var pt = Regex.Match(text, @"\b(\d{1,2})\s+de\s+([A-Za-zçÇ]{3,})\.?(?:\s+(?:de\s+)?(\d{4}))?", RegexOptions.IgnoreCase);
        var en = Regex.Match(text, @"\b([A-Za-z]{3,})\.?\s+(\d{1,2})(?:st|nd|rd|th)?\b(?:,?\s*(\d{4}))?", RegexOptions.IgnoreCase);
        var en2 = Regex.Match(text, @"\b(\d{1,2})\s+([A-Za-z]{3,})\.?,?\s+(\d{4})\b", RegexOptions.IgnoreCase);
        var num = Regex.Match(text, @"\b(\d{1,2})/(\d{1,2})/(\d{4})\b");
        if (pt.Success && Array.IndexOf(Months, pt.Groups[2].Value.ToLowerInvariant()[..3]) is var pm and >= 0)
        { day = int.Parse(pt.Groups[1].Value, CultureInfo.InvariantCulture); month = pm + 1; if (pt.Groups[3].Success) year = int.Parse(pt.Groups[3].Value, CultureInfo.InvariantCulture); }
        else if (en.Success && Array.IndexOf(MonthsEn, en.Groups[1].Value.ToLowerInvariant()[..3]) is var em and >= 0)
        { day = int.Parse(en.Groups[2].Value, CultureInfo.InvariantCulture); month = em + 1; if (en.Groups[3].Success) year = int.Parse(en.Groups[3].Value, CultureInfo.InvariantCulture); }
        else if (en2.Success && Array.IndexOf(MonthsEn, en2.Groups[2].Value.ToLowerInvariant()[..3]) is var em2 and >= 0)
        { day = int.Parse(en2.Groups[1].Value, CultureInfo.InvariantCulture); month = em2 + 1; year = int.Parse(en2.Groups[3].Value, CultureInfo.InvariantCulture); }
        else if (num.Success)
        { day = int.Parse(num.Groups[1].Value, CultureInfo.InvariantCulture); month = int.Parse(num.Groups[2].Value, CultureInfo.InvariantCulture); year = int.Parse(num.Groups[3].Value, CultureInfo.InvariantCulture); }
        else return null;
        if (month is < 1 or > 12 || day is < 1 or > 31) return null;
        var y = year ?? now.LocalDateTime.Year;
        if (y < 2000 || y > 2100) return null;
        var local = new DateTime(y, month, Math.Min(day, DateTime.DaysInMonth(y, month)), 0, 0, 0, DateTimeKind.Local);
        if (year is null && local < now.LocalDateTime.Date.AddDays(-2)) local = local.AddYears(1);
        return new DateTimeOffset(local);
    }

    /// <summary>
    /// The card's figures. The page gives the balance and, when it shows them, the allowance and the renewal; what it
    /// does not show comes from the credits dialog. A reading is good for a day and a half: it is taken only while the
    /// service's tab is open in the Central.
    /// </summary>
    public static ProviderSnapshot Snapshot(string id, Reading reading, CreditCycleSettings settings, DateTimeOffset now)
    {
        var name = CreditChoice.Name(id);
        var total = reading.Total ?? (settings.Allowance is > 0 ? settings.Allowance : null);
        var configured = settings.Period(now);
        var end = reading.ResetsAt ?? configured.End;
        var start = reading.ResetsAt is { } refill ? refill.AddMonths(-1) : configured.Start;
        var cycle = start is { } s && end is { } e && e > s && s <= now;
        var expired = cycle && end <= now;
        var stale = now - reading.At > TimeSpan.FromHours(36) || reading.At > now.AddMinutes(1) || expired;
        double? spent = total is { } t ? Math.Max(0, t - reading.Available) : null;
        var pt = CultureInfo.GetCultureInfo("pt-BR");
        var lines = new List<string> { $"Disponíveis: {CreditFigures.N(reading.Available)} (página do {name}, lida em {reading.At.LocalDateTime.ToString("dd/MM HH:mm", pt)})" };
        lines.Add(total is { } allowance ? $"Franquia do ciclo: {CreditFigures.N(allowance)} ({(reading.Total is not null ? "página do serviço" : "configuração sua")})" : "Franquia do ciclo: não informada; configure pelo botão direito.");
        if (spent is { } used) lines.Add($"Usados no ciclo: ~{CreditFigures.N(used)} (estimativa: franquia − saldo)");
        if (end is { } renewal) lines.Add($"Renovação: {renewal.LocalDateTime.ToString("dd/MM/yyyy", pt)} ({(reading.ResetsAt is not null ? "página do serviço" : "configuração sua")})");
        else lines.Add("Renovação: não lida na página; configure pelo botão direito.");
        if (expired) lines.Add($"O ciclo renovou depois da última leitura: abra a aba {name} na Central para atualizar.");
        else if (stale) lines.Add($"Leitura antiga: abra a aba {name} na Central para atualizar.");
        lines.Add($"O saldo é lido da página enquanto a aba {name} da Central está aberta e visível.");
        List<LimitWindow> windows = [];
        if (spent is { } consumed && total is { } whole)
            windows.Add(new LimitWindow("Mensal", Math.Clamp(consumed / whole * 100, 0, 100), cycle ? end : null, WindowKind.Monthly, reading.ResetsAt is null,
                cycle ? null : "informe a renovação") { StartsAt = cycle ? start : null });
        return new(name, windows, reading.At, Source: Source, Stale: stale, Note: string.Join("\n", lines)) { Credits = new CreditFigures(reading.Available, total, spent, true) { AllowanceManual = total is not null && reading.Total is null }, RenewsAt = cycle ? end : null };
    }
}

/// <summary>
/// The Criativos card asks for every saved reading on each 5 s tick, more than once, and each answer opened,
/// read and parsed the file again (some 35 files per tick, also with the panel hidden). A reading now stays in memory with
/// the date and size of its file: asking again costs one look at the folder entry, and the file is opened only when it
/// changed. The app's own writes drop the entry, and a file written in the last seconds is never kept (two writes in the
/// same clock tick can carry the same date), so a change made by anybody shows as soon as it did before.
/// </summary>
internal sealed class SavedReadings<T> where T : class
{
    private static readonly TimeSpan Settled = TimeSpan.FromSeconds(5);
    private readonly Dictionary<string, (DateTime Written, long Length, T? Value)> _seen = new(StringComparer.OrdinalIgnoreCase);
    private int _reads;

    /// <summary>Checks only: how many times a file was really opened.</summary>
    internal int FileReads => Volatile.Read(ref _reads);

    /// <summary>What <paramref name="read"/> gives for the file, asked again only when the file is another one.</summary>
    public T? Get(string path, Func<string, T?> read)
    {
        (DateTime Written, long Length)? stamp = null;
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists) { Drop(path); return null; }   // what File.Exists answered before: no reading
            stamp = (info.LastWriteTimeUtc, info.Length);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { }
        if (stamp is { } now)
            lock (_seen)
                if (_seen.TryGetValue(path, out var kept) && kept.Written == now.Written && kept.Length == now.Length) return kept.Value;
        Interlocked.Increment(ref _reads);
        var value = read(path);
        lock (_seen)
        {
            // No reading is never kept: it may be a file somebody held open for a moment, and the next look must try again.
            if (value is not null && stamp is { } seen && DateTime.UtcNow - seen.Written > Settled) _seen[path] = (seen.Written, seen.Length, value);
            else _seen.Remove(path);
        }
        return value;
    }

    public void Drop(string path) { lock (_seen) _seen.Remove(path); }
}
