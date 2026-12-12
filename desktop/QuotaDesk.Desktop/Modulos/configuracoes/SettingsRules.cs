using System.Globalization;
using System.Text.Json.Nodes;
using AIUsageMonitor;

namespace QuotaDesk.Desktop.Modulos.Configuracoes;

/// <summary>
/// Pure rules for the desktop Settings window: card order and visibility (reusing <see cref="CardCatalog"/>),
/// refresh intervals (matching <see cref="Board"/> safe bounds), and duration labels.
/// </summary>
internal static class SettingsRules
{
    public const string VisibleIntervalKey = "DesktopVisibleIntervalSeconds";
    public const string HiddenIntervalKey = "DesktopHiddenIntervalSeconds";

    public const int DefaultVisibleSeconds = 5;
    public const int MinVisibleSeconds = 2;
    public const int MaxVisibleSeconds = 300;

    public const int DefaultHiddenSeconds = 60;
    public const int MinHiddenSeconds = 10;
    public const int MaxHiddenSeconds = 3600;

    public static readonly IReadOnlyList<int> VisiblePresets = [2, 5, 10, 15, 30, 60, 120, 300];
    public static readonly IReadOnlyList<int> HiddenPresets = [10, 30, 60, 120, 300, 600, 900, 1800, 3600];

    public const string SaveFailedText = "Não foi possível salvar a configuração. Nada mudou.";
    public const string IntervalSaveFailedText = "Não foi possível salvar o intervalo de atualização. Nada mudou.";

    // ---------------------------------------------------------------- refresh intervals

    public static int ClampVisibleSeconds(double seconds) =>
        double.IsNaN(seconds) || double.IsInfinity(seconds)
            ? DefaultVisibleSeconds
            : Math.Clamp((int)Math.Round(seconds, MidpointRounding.AwayFromZero), MinVisibleSeconds, MaxVisibleSeconds);

    public static int ClampHiddenSeconds(double seconds) =>
        double.IsNaN(seconds) || double.IsInfinity(seconds)
            ? DefaultHiddenSeconds
            : Math.Clamp((int)Math.Round(seconds, MidpointRounding.AwayFromZero), MinHiddenSeconds, MaxHiddenSeconds);

    /// <summary>Reads a numeric JSON value and clamps it to the allowed bounds; missing or invalid values fall back to default.</summary>
    public static int ReadIntervalSeconds(JsonNode? node, int defaultSeconds, int minSeconds, int maxSeconds)
    {
        if (node is not JsonValue value) return defaultSeconds;
        if (value.TryGetValue<int>(out var integer)) return Math.Clamp(integer, minSeconds, maxSeconds);
        if (value.TryGetValue<long>(out var wide)) return (int)Math.Clamp(wide, minSeconds, maxSeconds);
        if (value.TryGetValue<double>(out var number) && !double.IsNaN(number) && !double.IsInfinity(number))
            return Math.Clamp((int)Math.Round(number, MidpointRounding.AwayFromZero), minSeconds, maxSeconds);
        return defaultSeconds;
    }

    public static (int VisibleSeconds, int HiddenSeconds) ReadIntervals(Func<string, JsonNode?> readExtra) =>
    (
        ReadIntervalSeconds(readExtra(VisibleIntervalKey), DefaultVisibleSeconds, MinVisibleSeconds, MaxVisibleSeconds),
        ReadIntervalSeconds(readExtra(HiddenIntervalKey), DefaultHiddenSeconds, MinHiddenSeconds, MaxHiddenSeconds)
    );

    public static void WriteIntervals(JsonObject extra, int visibleSeconds, int hiddenSeconds)
    {
        extra[VisibleIntervalKey] = ClampVisibleSeconds(visibleSeconds);
        extra[HiddenIntervalKey] = ClampHiddenSeconds(hiddenSeconds);
    }

    /// <summary>Only the interval that was changed (the other may be on its way to the disk, or be another program's).</summary>
    public static void WriteInterval(JsonObject extra, string key, int seconds) =>
        extra[key] = key == VisibleIntervalKey ? ClampVisibleSeconds(seconds) : ClampHiddenSeconds(seconds);

    /// <summary>Preset options plus the current value when settings.json holds a custom clamped number.</summary>
    public static IReadOnlyList<int> OptionsWithCurrent(IReadOnlyList<int> presets, int current)
    {
        if (presets.Contains(current)) return presets;
        var list = new List<int>(presets.Count + 1);
        list.AddRange(presets);
        list.Add(current);
        list.Sort();
        return list;
    }

    public static string FormatDuration(int seconds, bool isDefault = false)
    {
        string text;
        if (seconds < 60)
            text = seconds == 1 ? "1 segundo" : string.Create(CultureInfo.InvariantCulture, $"{seconds} segundos");
        else if (seconds % 3600 == 0)
        {
            var hours = seconds / 3600;
            text = hours == 1 ? "1 hora" : string.Create(CultureInfo.InvariantCulture, $"{hours} horas");
        }
        else if (seconds % 60 == 0)
        {
            var minutes = seconds / 60;
            text = minutes == 1 ? "1 minuto" : string.Create(CultureInfo.InvariantCulture, $"{minutes} minutos");
        }
        else
        {
            var minutes = seconds / 60;
            var rem = seconds % 60;
            text = string.Create(CultureInfo.InvariantCulture, $"{minutes} min {rem} s");
        }
        return isDefault ? text + " (padrão)" : text;
    }

    // ---------------------------------------------------------------- cards (CardCatalog rules)

    /// <summary>Only the cards that exist in this app right now, ordered by <see cref="CardCatalog.Normalize"/>.</summary>
    public static List<string> OrderedAvailableCards(IEnumerable<string> availableIds, IEnumerable<string>? savedOrder)
    {
        var available = availableIds.Where(CardCatalog.All.Contains).ToHashSet(StringComparer.Ordinal);
        return CardCatalog.Normalize(savedOrder).Where(available.Contains).ToList();
    }

    /// <summary>The available cards currently shown on the panel (never empty while at least one card exists).</summary>
    public static List<string> VisibleCards(IEnumerable<string> availableIds, IEnumerable<string>? savedOrder, IEnumerable<string>? savedHidden) =>
        CardCatalog.EffectiveVisibleIds(OrderedAvailableCards(availableIds, savedOrder), savedHidden);

    /// <summary>False when <paramref name="id"/> is the last visible card among the available ones.</summary>
    public static bool CanHide(string id, IEnumerable<string> availableIds, IEnumerable<string>? savedOrder, IEnumerable<string>? savedHidden)
    {
        var shown = VisibleCards(availableIds, savedOrder, savedHidden);
        return !shown.Contains(id) || shown.Count > 1;
    }

    /// <summary>Moves <paramref name="id"/> one step up (-1) or down (+1) among available cards, preserving any non-available ids in <see cref="AppSettings.CardOrder"/>.</summary>
    public static bool TryApplyShift(AppSettings settings, IReadOnlyList<string> availableIds, string id, int step)
    {
        var visibleOrder = OrderedAvailableCards(availableIds, settings.CardOrder);
        var from = visibleOrder.IndexOf(id);
        var to = from + step;
        if (from < 0 || to < 0 || to >= visibleOrder.Count) return false;

        var neighbor = visibleOrder[to];
        var full = CardCatalog.Normalize(settings.CardOrder);
        var fullFrom = full.IndexOf(id);
        var fullTo = full.IndexOf(neighbor);
        if (fullFrom < 0 || fullTo < 0) return false;

        (full[fullFrom], full[fullTo]) = (full[fullTo], full[fullFrom]);
        settings.CardOrder = full.SequenceEqual(CardCatalog.All) ? null : full;
        return true;
    }

    /// <summary>
    /// Hides or shows an available card. Refuses hiding the last visible card with <see cref="CardCatalog.LastOneHint"/>.
    /// Non-available ids already saved in <see cref="AppSettings.HiddenCards"/> are preserved.
    /// </summary>
    public static bool TryApplyHidden(AppSettings settings, IReadOnlyList<string> availableIds, string id, bool hide, out string? refusal)
    {
        refusal = null;
        var available = availableIds.Where(CardCatalog.All.Contains).ToHashSet(StringComparer.Ordinal);
        if (!available.Contains(id)) return false;

        var ordered = OrderedAvailableCards(available, settings.CardOrder);
        var shown = CardCatalog.EffectiveVisibleIds(ordered, settings.HiddenCards);
        var hiddenSet = (settings.HiddenCards ?? []).Where(CardCatalog.All.Contains).ToHashSet(StringComparer.Ordinal);
        // Recovery: every available card was marked hidden in settings.json, so EffectiveVisibleIds shows them all.
        var recovering = shown.Contains(id) && shown.All(hiddenSet.Contains);
        if (recovering ? !hide : hiddenSet.Contains(id) == hide) return false;
        if (hide && !CanHide(id, available, settings.CardOrder, settings.HiddenCards))
        {
            refusal = CardCatalog.LastOneHint;
            return false;
        }

        if (recovering) hiddenSet.ExceptWith(shown);
        if (hide) hiddenSet.Add(id); else hiddenSet.Remove(id);
        if (hiddenSet.Count >= CardCatalog.All.Count) hiddenSet.Clear();
        settings.HiddenCards = hiddenSet.Count == 0 ? null : CardCatalog.All.Where(hiddenSet.Contains).ToList();
        return true;
    }

    /// <summary>Whether available cards differ from the default order or have any available card hidden.</summary>
    public static bool IsCustomCards(AppSettings settings, IReadOnlyList<string> availableIds)
    {
        var available = availableIds.Where(CardCatalog.All.Contains).ToHashSet(StringComparer.Ordinal);
        var defaultOrder = CardCatalog.All.Where(available.Contains).ToList();
        var currentOrder = OrderedAvailableCards(available, settings.CardOrder);
        if (!currentOrder.SequenceEqual(defaultOrder)) return true;
        var hiddenSet = (settings.HiddenCards ?? []).Where(available.Contains).ToHashSet(StringComparer.Ordinal);
        return hiddenSet.Count > 0;
    }

    /// <summary>Restores the default order and makes every available card visible (preserving hidden flags of unavailable cards).</summary>
    public static bool ApplyResetCards(AppSettings settings, IReadOnlyList<string> availableIds)
    {
        if (!IsCustomCards(settings, availableIds)) return false;
        var available = availableIds.Where(CardCatalog.All.Contains).ToHashSet(StringComparer.Ordinal);
        settings.CardOrder = null;
        var remainingHidden = (settings.HiddenCards ?? [])
            .Where(id => CardCatalog.All.Contains(id) && !available.Contains(id))
            .Distinct(StringComparer.Ordinal)
            .ToList();
        settings.HiddenCards = remainingHidden.Count == 0 ? null : CardCatalog.All.Where(remainingHidden.Contains).ToList();
        return true;
    }

    /// <summary>Safe display name without touching Windows-only registry calls in PcText.MachineName().</summary>
    public static string CardDisplayName(string id, string? pcName, string? fallbackPcName = null) =>
        id == "pc"
            ? CardCatalog.Name("pc", !string.IsNullOrWhiteSpace(pcName) ? pcName : fallbackPcName)
            : CardCatalog.Name(id);
}
