using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AIUsageMonitor;

internal sealed record CreditBalanceFacts(double Available, double? TotalPlan = null, double? Spent = null,
    string? Plan = null, bool HasExtraCredits = false, DateTimeOffset? StartsAt = null,
    DateTimeOffset? ResetsAt = null)
{
    /// <summary>The renewal comes from the interval between past renewals, not from the service.</summary>
    public bool ResetEstimated { get; init; }
    /// <summary>Where allowance, usage and cycle start came from when not from the balance tool itself.</summary>
    public string? CycleSource { get; init; }
    /// <summary>Allowance, usage and dates are the last ones known: this time the history could not be read.</summary>
    public bool Unconfirmed { get; init; }
    /// <summary>
    /// The renewal passed and no new refill showed up yet: the cycle was moved one month on from the last
    /// one known, waiting for the refill to confirm it.
    /// </summary>
    public bool AwaitingRefill { get; init; }
    /// <summary>
    /// The subscription's own renewal when it is far off (an annual plan with monthly credits). Shown apart,
    /// never as the end of the credit cycle.
    /// </summary>
    public DateTimeOffset? PlanRenewsAt { get; init; }
    /// <summary>
    /// (revisão): the plan refill the estimated cycle counts from. A cycle rolled once (31/01 → 28/02) is
    /// rolled again from here, never from its own start, so the day of the month does not slip (31/03, not 28/03).
    /// </summary>
    public DateTimeOffset? CycleAnchor { get; init; }
}

internal sealed record CreditHistoryItem(string Name, double Credits, string Action, DateTimeOffset At);

/// <summary>
/// Higgsfield's read-only "transactions" history. A "Subscription Credits" grant is the plan refill: its amount is the
/// allowance and its time the cycle start; the gap to the previous refill gives the expected next one.
/// </summary>
internal static class CreditHistory
{
    public static (List<CreditHistoryItem> Items, long? Next) ParsePage(JsonElement toolResult)
    {
        var payload = toolResult;
        if (toolResult.TryGetProperty("structuredContent", out var structured) && structured.ValueKind == JsonValueKind.Object) payload = structured;
        else if (toolResult.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.Array)
            foreach (var block in content.EnumerateArray())
                if (block.ValueKind == JsonValueKind.Object && block.TryGetProperty("text", out var text) && text.ValueKind == JsonValueKind.String &&
                    text.GetString()!.TrimStart().StartsWith('{'))
                { using var doc = JsonDocument.Parse(text.GetString()!); payload = doc.RootElement.Clone(); break; }
        var items = new List<CreditHistoryItem>();
        if (payload.ValueKind != JsonValueKind.Object || !payload.TryGetProperty("items", out var list) || list.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("Histórico de créditos em formato inesperado.");
        foreach (var item in list.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("credits", out var c) || c.ValueKind != JsonValueKind.Number ||
                !c.TryGetDouble(out var credits) || !double.IsFinite(credits) ||
                !item.TryGetProperty("created_at", out var at) || at.ValueKind != JsonValueKind.String ||
                !DateTimeOffset.TryParse(at.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var when)) continue;
            var name = item.TryGetProperty("display_name", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString()! : "";
            var action = item.TryGetProperty("action", out var a) && a.ValueKind == JsonValueKind.String ? a.GetString()! : "";
            items.Add(new(name, credits, action, when));
        }
        long? next = payload.TryGetProperty("next_cursor", out var cursor) && cursor.ValueKind == JsonValueKind.Number && cursor.TryGetInt64(out var v) ? v : null;
        return (items, next);
    }

    public static bool IsPlanRefill(CreditHistoryItem i) => i.Action == "grant" && i.Credits > 0 &&
        i.Name.Contains("Subscription", StringComparison.OrdinalIgnoreCase) && !i.Name.Contains("Reset", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The history failed this time: the allowance, usage and dates already known stay with the new balance while
    /// the same plan's cycle runs. past the renewal the dates are no longer dropped; the cycle moves on one
    /// month at a time from the last one known and stays marked as waiting for the refill.
    /// </summary>
    public static CreditBalanceFacts Keep(CreditBalanceFacts balance, CreditBalanceFacts? last, DateTimeOffset now)
    {
        if (last is not { StartsAt: { } start } || last.Plan != balance.Plan) return balance;
        // A reading saved before has the history's cycle start without a renewal: one month after it, the
        // same estimate CreditProjection.ServiceDates shows, so a failed history never drops the dates (revisão).
        var end = last.ResetsAt ?? (last.CycleSource is not null ? start.AddMonths(1) : null);
        if (end is not { } until0 || until0 <= start) return balance;
        var kept = balance with
        {
            TotalPlan = last.TotalPlan, Spent = last.Spent, StartsAt = start, ResetsAt = until0,
            HasExtraCredits = balance.HasExtraCredits || last.HasExtraCredits, ResetEstimated = last.ResetEstimated || last.ResetsAt is null,
            CycleSource = last.CycleSource, Unconfirmed = true, AwaitingRefill = last.AwaitingRefill,
            PlanRenewsAt = balance.PlanRenewsAt ?? last.PlanRenewsAt, CycleAnchor = last.CycleAnchor
        };
        if (now < until0) return kept;
        var (from, until) = Roll(last.CycleAnchor ?? start, now);
        return kept with { StartsAt = from, ResetsAt = until, ResetEstimated = true, AwaitingRefill = true };
    }

    /// <summary>
    /// The monthly cycle that holds <paramref name="now"/>, counted in calendar months from a known cycle start (the day
    /// of the month is kept: 31/01 → 28/02 → 31/03). Before the anchor, the anchor's own month.
    /// </summary>
    public static (DateTimeOffset Start, DateTimeOffset End) Roll(DateTimeOffset anchor, DateTimeOffset now)
    {
        var at = now.ToOffset(anchor.Offset);
        var months = Math.Max(0, (at.Year - anchor.Year) * 12 + at.Month - anchor.Month);
        while (months > 0 && anchor.AddMonths(months) > now) months--;
        while (anchor.AddMonths(months + 1) <= now) months++;
        return (anchor.AddMonths(months), anchor.AddMonths(months + 1));
    }

    /// <summary>
    /// Null until a plan refill is in the history read so far. (the renewal vanished after a plan change):
    /// the next refill is one calendar month after the last one, always an estimate. The gap between the last two
    /// refills is only a cross-check: a plan change leaves two refills a few days apart, and an annual plan still
    /// refills its credits every month, so a gap outside 20–40 days never empties the renewal any more.
    /// </summary>
    public static CreditBalanceFacts? Apply(CreditBalanceFacts balance, IReadOnlyList<CreditHistoryItem> items, DateTimeOffset? now = null)
    {
        var refills = items.Where(IsPlanRefill).OrderByDescending(i => i.At).ToList();
        if (refills.Count == 0) return null;
        var last = refills[0];
        var since = items.Where(i => i.At > last.At).ToList();
        // Net usage: spends are negative, refunds give credits back. Other grants (top-ups, bonuses, cashback) are extras.
        var spent = Math.Max(0, -since.Where(i => i.Action is "spend" or "refund").Sum(i => i.Credits));
        var extras = since.Any(i => i.Action == "grant" && !IsPlanRefill(i));
        var (start, reset) = (last.At, last.At.AddMonths(1));
        // Past the renewal with no new refill in the history yet: the cycle moves on, marked as waiting for it.
        var waiting = now is { } n && n >= reset;
        if (waiting) (start, reset) = Roll(last.At, now!.Value);
        return balance with
        {
            TotalPlan = last.Credits, Spent = Math.Round(spent, 2), StartsAt = start, ResetsAt = reset,
            HasExtraCredits = balance.HasExtraCredits || extras, ResetEstimated = true, CycleSource = "histórico de transações",
            AwaitingRefill = waiting, CycleAnchor = last.At
        };
    }
}

/// <summary>Reads only the documented paid-balance fields from the two providers' MCP results.</summary>
internal static class CreditBalanceParsing
{
    public static CreditBalanceFacts Parse(string provider, JsonElement toolResult)
    {
        var id = provider.Trim().ToLowerInvariant();
        if (id is not ("magnific" or "freepik" or "higgsfield"))
            throw new InvalidDataException("Provedor de créditos desconhecido.");
        RequireObject(toolResult);
        RejectError(toolResult);

        // MCP structured output is authoritative. A malformed balance must never fall back to
        // an unrelated number in a human-readable content block.
        if (toolResult.TryGetProperty("structuredContent", out var structured))
            return ParsePayload(id, structured);

        if (!toolResult.TryGetProperty("content", out var content))
            return ParsePayload(id, toolResult);
        if (content.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("Conteúdo MCP de saldo inválido.");

        CreditBalanceFacts? balance = null;
        foreach (var block in content.EnumerateArray())
        {
            if (block.ValueKind != JsonValueKind.Object ||
                !block.TryGetProperty("type", out var type) || type.ValueKind != JsonValueKind.String || type.GetString() != "text" ||
                !block.TryGetProperty("text", out var text) || text.ValueKind != JsonValueKind.String)
                continue;
            var payload = ParseText(text.GetString()!);
            RejectError(payload);
            // Text blocks such as a note can accompany the result. Only the documented root
            // credits field may select a balance; trial counters never participate.
            if (!payload.TryGetProperty("credits", out _)) continue;
            var next = ParsePayload(id, payload);
            if (balance is not null && balance != next)
                throw new InvalidDataException("O MCP devolveu saldos conflitantes.");
            balance = next;
        }
        return balance ?? throw new InvalidDataException("O MCP não informou o saldo de créditos.");
    }

    private static CreditBalanceFacts ParsePayload(string provider, JsonElement payload)
    {
        RequireObject(payload);
        RejectError(payload);
        double available;
        double? total = null, spent = null;
        string? plan = null;
        var extras = false;
        if (provider is "magnific" or "freepik")
        {
            if (!payload.TryGetProperty("credits", out var credits))
                throw new InvalidDataException("O Magnific não informou credits.available.");
            RequireObject(credits);
            RejectError(credits);
            available = RequiredAmount(credits, "available");
            total = OptionalAmount(credits, "totalPlan");
            spent = OptionalAmount(credits, "spent");
            if (credits.TryGetProperty("hasExtraCredits", out var extra))
            {
                if (extra.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                    throw new InvalidDataException("hasExtraCredits inválido.");
                extras = extra.GetBoolean();
            }
            if (payload.TryGetProperty("plan", out var details) && details.ValueKind != JsonValueKind.Null)
            {
                RequireObject(details);
                RejectError(details);
                plan = OptionalString(details, "productName") ?? OptionalString(details, "tier");
            }
        }
        else
        {
            // The selected workspace's paid balance. free_trial.trial_credits,
            // unlim_remaining and free_gens.remaining are different allowances.
            available = RequiredAmount(payload, "credits");
            plan = OptionalString(payload, "subscription_plan_type");
        }

        // These are explicit subscription periods only. Generic expires_at / ends_at fields,
        // especially those in free_trial, cannot establish the paid subscription cycle.
        var period = payload;
        if (payload.TryGetProperty("subscription", out var subscription) && subscription.ValueKind != JsonValueKind.Null)
        {
            RequireObject(subscription);
            RejectError(subscription);
            period = subscription;
        }
        var start = OptionalDate(period, "current_period_start");
        var end = OptionalDate(period, "current_period_end");
        if (start is { } from && end is { } until && until <= from)
            throw new InvalidDataException("Período de assinatura inválido.");
        // Higgsfield refills credits every month even on an annual plan. A period longer than 40 days (or an
        // end that far ahead) is the plan's renewal, not the credits': kept apart and never used as the cycle.
        DateTimeOffset? planRenews = null;
        if (provider == "higgsfield" && end is { } far && far - (start ?? DateTimeOffset.UtcNow) > TimeSpan.FromDays(40))
            (planRenews, start, end) = (far, null, null);
        return new CreditBalanceFacts(available, total, spent, plan, extras, start, end) { PlanRenewsAt = planRenews };
    }

    private static void RequireObject(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("Resposta de saldo ausente ou inválida.");
    }

    private static void RejectError(JsonElement value)
    {
        RequireObject(value);
        foreach (var property in value.EnumerateObject())
        {
            if (property.Name.Equals("isError", StringComparison.OrdinalIgnoreCase) &&
                property.Value.ValueKind != JsonValueKind.False)
                throw new InvalidDataException("O MCP informou erro ao consultar os créditos.");
            if ((property.Name.Equals("error", StringComparison.OrdinalIgnoreCase) ||
                 property.Name.Equals("errors", StringComparison.OrdinalIgnoreCase)) &&
                property.Value.ValueKind != JsonValueKind.Null)
                throw new InvalidDataException("O provedor informou erro ao consultar os créditos.");
        }
    }

    private static double RequiredAmount(JsonElement source, string name)
    {
        if (!source.TryGetProperty(name, out var amount) || amount.ValueKind != JsonValueKind.Number ||
            !amount.TryGetDouble(out var number) || !double.IsFinite(number) || number < 0)
            throw new InvalidDataException("Saldo de créditos ausente ou inválido: " + name + ".");
        return number;
    }

    private static double? OptionalAmount(JsonElement source, string name) =>
        source.TryGetProperty(name, out _) ? RequiredAmount(source, name) : null;

    private static string? OptionalString(JsonElement source, string name)
    {
        if (!source.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null) return null;
        if (value.ValueKind != JsonValueKind.String)
            throw new InvalidDataException("Nome de plano inválido.");
        var text = value.GetString()?.Trim();
        return string.IsNullOrEmpty(text) ? null : text;
    }

    private static DateTimeOffset? OptionalDate(JsonElement source, string name)
    {
        if (!source.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null) return null;
        if (value.ValueKind == JsonValueKind.String &&
            DateTimeOffset.TryParse(value.GetString(), CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal, out var date)) return date;
        throw new InvalidDataException("Data do período da assinatura inválida.");
    }

    private static JsonElement ParseText(string text)
    {
        text = text.Trim();
        if (text.StartsWith("```", StringComparison.Ordinal))
        {
            var newline = text.IndexOf('\n');
            if (newline < 0 || !text.EndsWith("```", StringComparison.Ordinal))
                throw new InvalidDataException("Bloco de saldo inválido.");
            text = text[(newline + 1)..^3].Trim();
        }
        if (text.StartsWith('{'))
        {
            try
            {
                using var json = JsonDocument.Parse(text);
                RequireObject(json.RootElement);
                return json.RootElement.Clone();
            }
            catch (JsonException exception)
            {
                throw new InvalidDataException("JSON de saldo inválido.", exception);
            }
        }
        return ParseSimpleToon(text);
    }

    // The balance tools use a small TOON mapping: key: scalar and indented child mappings.
    // Arrays and tables are intentionally opaque; none contains a paid balance field.
    private static JsonElement ParseSimpleToon(string text)
    {
        var root = new Dictionary<string, object?>();
        var parents = new Stack<(int Indent, Dictionary<string, object?> Object)>();
        parents.Push((-1, root));
        var skipArrayBelow = -1;
        foreach (var raw in text.Replace("\r\n", "\n").Split('\n'))
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            var indent = raw.TakeWhile(char.IsWhiteSpace).Count();
            if (skipArrayBelow >= 0 && indent > skipArrayBelow) continue;
            skipArrayBelow = -1;
            var line = raw.Trim();
            var match = Regex.Match(line, @"^([A-Za-z_][A-Za-z0-9_-]*)(\[[^\]]*\](?:\{[^}]*\})?)?\s*:\s*(.*)$", RegexOptions.CultureInvariant);
            if (!match.Success)
                throw new InvalidDataException("Formato de saldo MCP não reconhecido.");
            while (parents.Count > 1 && parents.Peek().Indent >= indent) parents.Pop();
            var parent = parents.Peek().Object;
            var key = match.Groups[1].Value;
            if (parent.ContainsKey(key)) throw new InvalidDataException("Campo duplicado no saldo MCP.");
            var value = match.Groups[3].Value.Trim();
            if (match.Groups[2].Success)
            {
                parent[key] = Array.Empty<object>();
                skipArrayBelow = indent;
            }
            else if (value.Length == 0)
            {
                var child = new Dictionary<string, object?>();
                parent[key] = child;
                parents.Push((indent, child));
            }
            else parent[key] = ParseScalar(value);
        }
        return JsonSerializer.SerializeToElement(root);
    }

    private static object? ParseScalar(string value)
    {
        if (value == "null") return null;
        if (value == "true") return true;
        if (value == "false") return false;
        if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
        {
            // JSON cannot serialize NaN/Infinity; preserve them as text so RequiredAmount rejects.
            return double.IsFinite(number) ? number : value;
        }
        if (value.StartsWith('"'))
        {
            try { return JsonSerializer.Deserialize<string>(value); }
            catch (JsonException exception) { throw new InvalidDataException("Texto de saldo inválido.", exception); }
        }
        return value;
    }
}
