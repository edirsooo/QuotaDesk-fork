using System.Text.Json.Serialization;

namespace AIUsageMonitor;

internal sealed partial class CentralSettings
{
    // Manual sites keep a stable title and home URL even when the user navigates away.
    // Existing sites without a label retain the browser's usual last-page behaviour.
    public Dictionary<string, string> SiteLabels { get; set; } = [];
    public List<string> StartupWebTabs { get; set; } = [];
    public List<string> BarOrder { get; set; } = [];
    /// <summary>The offline picture of the Central (--central-shot demonstracao): no page is ever loaded.</summary>
    [JsonIgnore] internal bool OfflinePreview { get; set; }

    internal const string WriteProblem = "Não foi possível salvar as preferências da Central. A configuração anterior foi mantida.";

    internal static string? SiteAddress(string? raw)
    {
        var text = raw?.Trim();
        if (text is not { Length: > 0 and <= 2048 } || text.Any(char.IsControl)) return null;
        if (!text.Contains("://", StringComparison.Ordinal) && !text.Contains(':')) text = "https://" + text;
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")
            || uri.UserInfo.Length > 0 || uri.Host.Length == 0 || CentralForm.IsCreativeUrl(uri.AbsoluteUri)) return null;
        // Reject pasted sign-in links rather than saving credentials or silently changing a URL.
        return CentralBrowserStore.SanitizeForHistory(uri.AbsoluteUri) == uri.AbsoluteUri ? uri.AbsoluteUri : null;
    }

    internal static string? Label(string? raw)
    {
        var text = raw?.Trim();
        return text is { Length: > 0 and <= 64 } && !text.Any(char.IsControl) ? text : null;
    }

    // All navigation preferences changed by the editors are committed together or rolled back.
    internal bool ChangeNavigation(Action change)
    {
        var saved = (ExtraTabs.ToList(), ExtraTabIds.ToList(), HiddenTabs.ToList(), TabOrder.ToList(),
            new Dictionary<string, string>(SiteLabels), StartupWebTabs.ToList(), BarOrder.ToList(), BarHidden.ToList());
        change();
        if (Save()) return true;
        (ExtraTabs, ExtraTabIds, HiddenTabs, TabOrder, SiteLabels, StartupWebTabs, BarOrder, BarHidden) = saved;
        return false;
    }

    internal bool EditSite(string? existingId, string title, string url)
    {
        if (Label(title) is not { } name || SiteAddress(url) is not { } address) return false;
        var sites = SavedTabs().ToList();
        var index = sites.FindIndex(site => site.Id == existingId);
        if (existingId is not null && index < 0) return false;
        var id = existingId ?? $"extra-{Guid.NewGuid():N}";
        var site = new CentralTabChoice(id, name, Theme.Label, address, true);
        if (index < 0) sites.Add(site); else sites[index] = site;
        return ChangeNavigation(() =>
        {
            SiteLabels[id] = name;
            SetSavedTabs(sites);
        });
    }

    internal bool RemoveSite(string id)
    {
        if (!SavedTabs().Any(site => site.Id == id) || StartupTabs() is [var only] && only.Id == id) return false;
        return ChangeNavigation(() =>
        {
            SetSavedTabs(SavedTabs().Where(site => site.Id != id));
            HiddenTabs.RemoveAll(item => item == id);
            TabOrder.RemoveAll(item => item == id);
            SiteLabels.Remove(id);
        });
    }

    internal bool SetStartup(string id, bool show)
    {
        if (id == CentralForm.HabblaudId || !OrderedTabs().Any(t => t.Id == id)) return false;
        var before = StartupTabs();
        if (!show && before is [var last] && last.Id == id) return false;
        return ChangeNavigation(() =>
        {
            if (before is [var only]) HiddenTabs.RemoveAll(key => key == only.Id);
            HiddenTabs.RemoveAll(key => key == id);
            if (CentralForm.IsWebChatId(id))
            {
                StartupWebTabs.RemoveAll(key => key == id);
                if (show) StartupWebTabs.Add(id);
            }
            else if (!show) HiddenTabs.Add(id);
        });
    }

    internal bool MoveTab(string id, int by)
    {
        var order = OrderedTabs().Select(t => t.Id).ToList();
        var index = order.IndexOf(id);
        int next = index + by;
        if (index < 0 || next < 0 || next >= order.Count) return false;
        return ChangeNavigation(() =>
        {
            if (StartupTabs() is [var only]) HiddenTabs.RemoveAll(item => item == only.Id);
            (order[index], order[next]) = (order[next], order[index]);
            TabOrder = order;
        });
    }

    internal IReadOnlyList<CentralForm.BarTool> OrderedTools()
    {
        var tools = CentralForm.BarTools.ToDictionary(t => t.Id);
        return BarOrder.Concat(CentralForm.BarTools.Select(t => t.Id)).Distinct()
            .Where(id => id != null && tools.ContainsKey(id)).Select(id => tools[id]).OrderBy(t => t.Creative).ToArray();
    }

    internal bool MoveTool(string id, string neighbor)
    {
        var order = OrderedTools().ToList();
        var from = order.FindIndex(t => t.Id == id);
        var to = order.FindIndex(t => t.Id == neighbor);
        if (from < 0 || to < 0 || from == to || order[from].Creative != order[to].Creative) return false;
        (order[from], order[to]) = (order[to], order[from]);
        return ChangeNavigation(() => BarOrder = order.Select(t => t.Id).ToList());
    }
}
