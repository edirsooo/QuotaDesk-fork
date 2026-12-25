using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AIUsageMonitor;

/// <summary>What the Central remembers between openings (central.json in the app's data folder). No credentials.</summary>
internal sealed partial class CentralSettings
{
    public string? ClaudeCwd { get; set; }
    public string? CodexCwd { get; set; }
    public string? ClaudeModel { get; set; }
    public string? CodexModel { get; set; }
    public string? ClaudeMode { get; set; }
    public string? CodexMode { get; set; }
    public string? ClaudeEffort { get; set; }
    public string? CodexEffort { get; set; }
    /// <summary>The team table keeps choices of its own: it never inherits a chat tab's "no questions" permission.</summary>
    public string? MesaCwd { get; set; }
    public string? MesaClaudeModel { get; set; }
    public string? MesaCodexModel { get; set; }
    public string? MesaClaudeMode { get; set; }
    public string? MesaCodexMode { get; set; }
    public string? MesaClaudeEffort { get; set; }
    public string? MesaCodexEffort { get; set; }
    public string? MesaClaudeRole { get; set; }
    public string? MesaCodexRole { get; set; }
    /// <summary>The panel's row of rooms along the bottom of the Central.</summary>
    public bool ShowScene { get; set; } = true;
    /// <summary>where those cards go: "bottom" or "right";  "auto" (the default) follows the monitor's shape.</summary>
    public string CardsPosition { get; set; } = "auto";
    /// <summary>an earlier fixed choice became "auto" once, as asked; a later choice of the user stays.</summary>
    public bool CardsAutoAdopted { get; set; }
    /// <summary>The divider beside the cards, dragged: the share of the window's width the cards take
    /// on the right and of its height along the bottom (CentralCardsSize); 0 = automatic. Anything that is not a share
    /// (NaN, negative, too large: a file edited by hand) becomes 0 as it is read.</summary>
    public double CardsSizeRight { get => _cardsSizeRight; set => _cardsSizeRight = CentralCardsSize.Normalize(value); }
    public double CardsSizeBottom { get => _cardsSizeBottom; set => _cardsSizeBottom = CentralCardsSize.Normalize(value); }
    private double _cardsSizeRight, _cardsSizeBottom;
    /// <summary>The share saved for a side ("right" or "bottom"); 0 = automatic.</summary>
    internal double CardsSize(string side) => side == "right" ? CardsSizeRight : CardsSizeBottom;

    /// <summary>Landscape screen: cards on the right (along the bottom they squeeze the page); portrait: along the bottom.</summary>
    internal static string CardsFor(Rectangle screen) => screen.Height > screen.Width ? "bottom" : "right";
    /// <summary>The Navegador tab's last page: it opens there again (Google the first time).</summary>
    public string? BrowserUrl { get; set; }
    /// <summary>Accessible mode (off by default): the tab row takes the keyboard (F6, Tab, arrows) and shows a focus ring.</summary>
    public bool Accessibility { get; set; }
    public bool AiBrowser { get; set; } = true;          // the agents may use the Navegador tab
    public string FloatButtonMode { get; set; } = "always";
    internal bool ShowRobot(bool needsAttention) => FloatButtonMode switch
    {
        "hidden" => false,
        "requests" => needsAttention,
        _ => true
    };

    internal bool TrySetRobot(string mode)
    {
        if (mode is not ("always" or "requests" or "hidden")) return false;
        var previous = FloatButtonMode;
        FloatButtonMode = mode;
        if (Save()) return true;
        FloatButtonMode = previous;
        return false;
    }

    public string FloatMode { get; set; } = "float";     // the chat on the Navegador tab: float, side or min
    /// <summary>Sites (scheme://host:port) whose switch "IA pode controlar" the user turned on; none at first.</summary>
    public List<string> AiSites { get; set; } = [];
    /// <summary>The AI clicks freely where it is allowed, payments and passwords aside; off: it only fills in.</summary>
    public bool AiFree { get; set; } = true;
    public bool AiEverywhere { get; set; }
    public bool AiGlobalConsentRecorded { get; set; }
    /// <summary>The change above reached this file: done once, so turning it off stays off.</summary>
    public bool AiEverywhereAdopted { get; set; }
    public List<string> AiBlocked { get; set; } = [];         // ... except these
    public int PopWidth { get; set; } = 360;            // the small pop-up over the page, in 100% pixels
    /// <summary>Where the user left the "Falar com a IA" button, as a share of the free room (0 to 1); null: the corner.</summary>
    public double? FloatButtonX { get; set; }
    public double? FloatButtonY { get; set; }
    public int FloatHeight { get; set; } = 420;          // the chat under the page (portrait window), in 100% pixels
    public string? SiteClaudeModel { get; set; }
    public string? SiteCodexModel { get; set; }
    public string? SiteClaudeEffort { get; set; }
    public string? SiteCodexEffort { get; set; }
    /// <summary>Site chat paid by the user's own API credit instead of the plan; off at first. The keys are never here.</summary>
    public bool SiteClaudeApi { get; set; }
    public bool SiteCodexApi { get; set; }
    /// <summary>Saves and autofills passwords via WebView2's own encrypted store on regular tabs (never exposed to AI).</summary>
    public bool BrowserSavePasswords { get; set; } = true;
    public int FloatWidth { get; set; } = 430;           // ... its width (side panel or corner), in 100% pixels
    public List<ChatChoice> ClaudeModels { get; set; } = [];
    public int[]? Bounds { get; set; }          // x, y, width, height of the restored window
    public bool Maximized { get; set; } = true;
    public string? Screen { get; set; }
    public string? LastTab { get; set; }
    public List<string> ExtraTabs { get; set; } = [];
    public List<string> ExtraTabIds { get; set; } = [];
    public List<string> HiddenTabs { get; set; } = [];
    public List<string> TabOrder { get; set; } = [];
    public List<string> CreativeStartupTabs { get; set; } = [];
    /// <summary>
    /// T3 Code is the Central's first tab: set once, the first time the Central opens on
    /// a computer that has the T3 desktop app. Mesa, Claude and Codex leave the row then (nothing is deleted).
    ///  nothing brings them back while T3 is adopted: the conversations live in T3.
    /// </summary>
    public bool T3Adopted { get; set; }
    /// <summary>tools of the top bar that are switched off (ids of <see cref="CentralForm.BarTools"/>; the creative sites keep their own choice in CreditChoice).</summary>
    public List<string> BarHidden { get; set; } = [];
    /// <summary>The one-time defaults of the editable bar were applied (Orca starts off, but can be switched on).</summary>
    public bool BarDefaultsApplied { get; set; }
    /// <summary>One "T3" tab (the Mac's page, which also sees this PC through T3 Connect); the PC's own T3 tab is parked, never closed.</summary>
    public bool SingleT3 { get; set; }
    /// <summary>The T3 page prefers the Central's colours ("follow", the default) or is left to T3 ("t3"). See <see cref="CentralT3Guide.Scheme"/>.</summary>
    public string T3Theme { get; set; } = CentralT3Guide.Follow;
    /// <summary>
    /// The sidebar of each chat tab as the user arranged it: own sections, pinned and unread
    /// conversations, hidden sections, grouping. Kept as the page writes it, one entry per tab kind (claude, codex, mesa).
    /// </summary>
    public Dictionary<string, JsonElement> Sidebar { get; set; } = new(StringComparer.Ordinal);
    /// <summary>A test's settings: never written to disk.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public bool Volatile { get; set; }

    private static string FilePath => Path.Combine(FolderForTests ?? ClaudeIntegration.DataDirectory, "central.json");
    internal static string? FolderForTests { get; set; }
    /// <summary>The file on disk could not be read: the first save keeps a copy of it, and without the copy nothing is saved.</summary>
    private bool _keepFirst;
    /// <summary>What to tell the person when the Central's settings on disk could not be read; null when all is fine.</summary>
    internal string? LoadProblem { get; private set; }

    public static CentralSettings Load()
    {
        CentralSettings settings;
        var (readable, held) = (true, false);
        try { settings = BrokenFile.Read(FilePath) is { } text ? FromJson(text) : new(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            held = ex is not JsonException;
            settings = new() { _keepFirst = held || !BrokenFile.TryKeep(FilePath), LoadProblem = BrokenFile.Said("ajustes da Central", FilePath, "ela abriu com os de fábrica", held) };
            readable = false;
        }
        settings.AiEverywhereAdopted = true;
        // A file held by another program may be good: nothing of this session goes over it. A broken one has its copy (or the first
        // save makes it), so what the person changes is saved. The first-time
        // switches below are only saved after a good read (or with no file yet); otherwise they are made for this session, as on a
        // new computer, and go with the first save instead of coming at the next start over what was chosen meanwhile.
        settings._readable = !held;
        settings.Volatile = !readable;
        if (File.Exists(CentralT3Discovery.DesktopExe)) settings.AdoptT3();
        if (settings.ApplyBarDefaults()) settings.Save();
        settings.Volatile = false;
        return settings;
    }

    /// <summary>Orca starts hidden (bar icon and tab) the first time; the bar's right click brings it back. True when it changed.</summary>
    internal bool ApplyBarDefaults()
    {
        var changed = false;
        if (!BarDefaultsApplied)
        {
            BarDefaultsApplied = changed = true;
            if (!BarHidden.Contains(CentralForm.OrcaId)) BarHidden.Add(CentralForm.OrcaId);
            if (!HiddenTabs.Contains(CentralForm.OrcaId)) HiddenTabs.Add(CentralForm.OrcaId);
        }
        // Antigravity and Wispr Flow only open the installed apps, so they leave the bar once;
        // the bar's right click still brings them back.
        if (!BarLaunchersHidden)
        {
            BarLaunchersHidden = changed = true;
            foreach (var id in new[] { CentralForm.AntigravityToolId, CentralForm.WisprToolId })
                if (!BarHidden.Contains(id)) BarHidden.Add(id);
        }
        return changed;
    }

    /// <summary>The one-time hiding of the Antigravity and Wispr Flow launchers was applied.</summary>
    public bool BarLaunchersHidden { get; set; }

    /// <summary>the AI of the chat over the sites, kept between openings ("claude" or "codex").</summary>
    public string FloatAgent { get; set; } = "claude";

    /// <summary>The one-time switch to T3 first; the classic tabs are hidden, never removed. Returns true when it changed.</summary>
    internal bool AdoptT3()
    {
        if (T3Adopted) return false;
        T3Adopted = true;
        foreach (var id in ClassicIds) if (!HiddenTabs.Contains(id)) HiddenTabs.Add(id);
        HiddenTabs.RemoveAll(id => id == CentralForm.T3Id);
        TabOrder.RemoveAll(id => id == CentralForm.T3Id);
        if (TabOrder.Count > 0) TabOrder.Insert(0, CentralForm.T3Id);
        LastTab = CentralForm.T3Id;
        Save();
        return true;
    }

    internal static readonly string[] ClassicIds = ["mesa", "claude", "codex"];

    /// <summary>Whether Orca's tab exists here; a check sets its own answer.</summary>
    internal static Func<bool> OrcaInstalled { get; set; } = () => CentralOrcaDiscovery.Installed;

    /// <summary>Whether Habblaud takes a place in the order; a check sets its own answer.</summary>
    internal static Func<bool> HabblaudInstalled { get; set; } = () => HabblaudClient.Installed;

    internal static readonly CentralTabChoice HabblaudChoice = new(CentralForm.HabblaudId, "Habblaud", Color.FromArgb(120, 160, 240));

    internal static CentralSettings FromJson(string json)
    {
        var settings = JsonSerializer.Deserialize<CentralSettings>(json) ?? throw new JsonException();
        if (settings.FloatButtonMode is not ("requests" or "hidden")) settings.FloatButtonMode = "always";
        if (!settings.AiGlobalConsentRecorded) settings.AiEverywhere = false;
        settings.AiSites ??= [];
        settings.AiBlocked ??= [];
        settings.AiEverywhereAdopted = true;
        if (!settings.CardsAutoAdopted) { settings.CardsPosition = "auto"; settings.CardsAutoAdopted = true; }
        if (settings.CardsPosition is not ("right" or "bottom" or "auto")) settings.CardsPosition = "auto";
        settings.ExtraTabs ??= [];
        settings.ExtraTabIds ??= [];
        settings.HiddenTabs ??= [];
        settings.BarHidden ??= [];
        settings.TabOrder ??= [];
        settings.StartupWebTabs = (settings.StartupWebTabs ?? []).Where(CentralForm.IsWebChatId).Distinct().ToList();
        settings.BarOrder ??= [];
        settings.SiteLabels = (settings.SiteLabels ?? []).Where(p => p.Key.StartsWith("extra-", StringComparison.Ordinal) && Label(p.Value) != null)
            .ToDictionary(p => p.Key, p => p.Value.Trim());
        settings.CreativeStartupTabs ??= [];
        settings.T3Theme = CentralT3Guide.Theme(settings.T3Theme);
        settings.Sidebar = settings.Sidebar is null ? new(StringComparer.Ordinal) : new(settings.Sidebar.Where(p => p.Value.ValueKind == JsonValueKind.Object), StringComparer.Ordinal);
        if (settings.ExtraTabIds.Count == 0 && settings.ExtraTabs.Count > 0)
        {
            var extras = settings.SavedTabs();
            // Older versions loaded only the first eight saved sites.
            settings.HiddenTabs.AddRange(extras.Skip(8).Select(tab => tab.Id));
            settings.SetSavedTabs(extras);
        }
        return settings;
    }

    internal CentralTabChoice[] SavedTabs()
    {
        var seen = new HashSet<string>();
        return ExtraTabs.Select((url, index) =>
        {
            var id = index < ExtraTabIds.Count ? ExtraTabIds[index] : null;
            if (id is null || !id.StartsWith("extra-", StringComparison.Ordinal) || !seen.Add(id))
            {
                id = $"extra-legacy-{index}";
                while (!seen.Add(id)) id += "-";
            }
            return new CentralTabChoice(id, SiteLabels.GetValueOrDefault(id) ?? CentralTabChoice.SiteName(url ?? ""), Theme.Label, url ?? "", true);
        }).Where((_, index) => index >= ExtraTabIds.Count || ExtraTabIds[index] != CentralForm.BrowserId).ToArray();   // saved by mistake until the AI's page never opens on the signed-in profile
    }

    internal void SetSavedTabs(IEnumerable<CentralTabChoice> tabs)
    {
        var extras = tabs.ToArray();
        ExtraTabs = extras.Select(tab => tab.Url!).ToList();
        ExtraTabIds = extras.Select(tab => tab.Id).ToList();
    }

    internal CentralTabChoice[] OrderedTabs()
    {
        // Orca: only on a computer that has it; the first time it lands right after T3.
        var fixedTabs = CentralForm.FixedTabs.Where(tab => (T3Adopted || tab.Id != CentralForm.T3Id) && (tab.Id != CentralForm.OrcaId || OrcaInstalled())).ToList();
        // Habblaud: T3, Orca, then Habblaud; it opens by its own button, but keeps its place in the row.
        var habblaud = HabblaudInstalled();
        if (habblaud) fixedTabs.Insert(fixedTabs.FindLastIndex(tab => tab.Id is CentralForm.T3Id or CentralForm.OrcaId) + 1, HabblaudChoice);
        var defaults = fixedTabs.Concat(CentralForm.WebChatChoices).Concat(SavedTabs()).ToArray();
        var catalog = defaults.ToDictionary(tab => tab.Id);
        var order = TabOrder.ToList();
        if (!order.Contains(CentralForm.OrcaId) && order.IndexOf(CentralForm.T3Id) is var t3 and >= 0) order.Insert(t3 + 1, CentralForm.OrcaId);
        if (habblaud && !order.Contains(CentralForm.HabblaudId) && Math.Max(order.IndexOf(CentralForm.OrcaId), order.IndexOf(CentralForm.T3Id)) is var anchor and >= 0)
            order.Insert(anchor + 1, CentralForm.HabblaudId);
        return order.Concat(defaults.Select(tab => tab.Id)).Distinct()
            .Where(id => id is not null && catalog.ContainsKey(id) && !(T3Adopted && ClassicIds.Contains(id))).Select(id => catalog[id]).ToArray();
    }

    internal CentralTabChoice[] StartupTabs()
    {
        var ordered = OrderedTabs().Where(tab => !CentralForm.IsCreativeUrl(tab.Url) && tab.Id != CentralForm.HabblaudId &&
            (!CentralForm.IsWebChatId(tab.Id) || StartupWebTabs.Contains(tab.Id))).ToArray();   // Habblaud starts minimized
        var visible = ordered.Where(tab => !HiddenTabs.Contains(tab.Id)).ToArray();
        var creative = CentralForm.CreativeTabChoices().Where(tab => CreativeStartupTabs.Contains(tab.Id) && CreditChoice.InCentral(tab.Id)).ToArray();
        var regular = visible.Length > 0 || creative.Length > 0 ? visible : [ordered[0]];
        return regular.Concat(creative).ToArray();
    }

    internal string StartupTabId(IReadOnlyList<CentralTabChoice> visible) =>
        visible.FirstOrDefault(tab => tab.Id == LastTab)?.Id ?? visible[0].Id;

    internal static Func<CentralSettings, bool>? SaveOverrideForTests { get; set; }

    private bool _readable = true;

    /// <summary>False when the file could not be written; a test's settings (Volatile) count as saved.</summary>
    public bool Save()
    {
        if (!_readable) return false;
        if (SaveOverrideForTests is { } hook && !hook(this)) return false;
        if (Volatile) return true;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            if (_keepFirst) { BrokenFile.Keep(FilePath); _keepFirst = false; }
            File.WriteAllText(FilePath + ".tmp", JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(FilePath + ".tmp", FilePath, true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>Keeps the cards' place only if it can be written; otherwise the last saved one stays.</summary>
    internal bool TrySetCardsPosition(string position)
    {
        position = position is "right" or "bottom" ? position : "auto";
        var before = CardsPosition;
        if (before == position) return true;
        CardsPosition = position;
        if (Save()) return true;
        CardsPosition = before;
        return false;
    }

    /// <summary>Keeps the size the divider gave the cards on a side (0 = automatic) only if it can be
    /// written; otherwise the last saved one stays.</summary>
    internal bool TrySetCardsSize(string side, double share)
    {
        share = CentralCardsSize.Normalize(share);
        var (right, before) = (side == "right", CardsSize(side));
        if (before == share) return true;
        if (right) CardsSizeRight = share; else CardsSizeBottom = share;
        if (Save()) return true;
        if (right) CardsSizeRight = before; else CardsSizeBottom = before;
        return false;
    }
}

internal sealed record CentralTabChoice(string Id, string Title, Color Accent, string? Url = null, bool IsExtra = false)
{
    internal static string SiteName(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var site) && site.Host.Length > 0 ? site.Host + site.AbsolutePath.TrimEnd('/') : url;
}

internal sealed record ChatChoice(string Id, string Label, string? Hint = null);
internal sealed record ChatImage(string Name, string MediaType, string Data);

/// <summary>
/// The images of one message, checked as a whole: at most 8, PNG/JPG/WebP/GIF only, valid base64, up to
/// 20 MB each and 30 MB together once decoded (the same caps as the page). Any failure refuses the whole batch with a
/// reason in Portuguese; nothing is cut in silence.
/// </summary>
internal static class ChatImages
{
    public const int MaxCount = 8;
    public const long MaxEach = 20L * 1024 * 1024, MaxTotal = 30L * 1024 * 1024;
    private static readonly HashSet<string> Types = new(StringComparer.OrdinalIgnoreCase) { "image/png", "image/jpeg", "image/webp", "image/gif" };

    public static (List<ChatImage> Images, string? Refused) Read(JsonElement message)
    {
        var images = new List<ChatImage>();
        if (!message.TryGetProperty("images", out var list) || list.ValueKind != JsonValueKind.Array) return (images, null);
        if (list.GetArrayLength() > MaxCount) return ([], $"A mensagem não foi enviada: são até {MaxCount} imagens por mensagem.");
        long total = 0;
        foreach (var image in list.EnumerateArray())
        {
            if (image.ValueKind != JsonValueKind.Object) return ([], "A mensagem não foi enviada: uma das imagens veio num formato que não dá para ler.");
            var type = image.TryGetProperty("mediaType", out var mt) && mt.ValueKind == JsonValueKind.String ? mt.GetString() ?? "" : "";
            if (!Types.Contains(type)) return ([], "A mensagem não foi enviada: só vão imagens PNG, JPG, WebP ou GIF.");
            var data = image.TryGetProperty("data", out var d) && d.ValueKind == JsonValueKind.String ? d.GetString() ?? "" : "";
            var size = DecodedLength(data);
            if (size <= 0) return ([], "A mensagem não foi enviada: uma das imagens chegou incompleta. Anexe de novo.");
            if (size > MaxEach) return ([], "A mensagem não foi enviada: cada imagem pode ter até 20 MB.");
            total += size;
            if (total > MaxTotal) return ([], "A mensagem não foi enviada: as imagens somam mais de 30 MB. Tire alguma e envie de novo.");
            var name = image.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() ?? "imagem" : "imagem";
            images.Add(new(name.Length > 0 ? name : "imagem", type.ToLowerInvariant(), data));
        }
        return (images, null);
    }

    /// <summary>The decoded size of a base64 text, or -1 when it is not valid base64 (no whitespace accepted).</summary>
    internal static long DecodedLength(string data)
    {
        if (data.Length == 0 || data.Length % 4 != 0) return -1;
        var pad = data.EndsWith("==", StringComparison.Ordinal) ? 2 : data.EndsWith('=') ? 1 : 0;
        for (var i = 0; i < data.Length - pad; i++)
        {
            var c = data[i];
            if (!(c is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= '0' and <= '9' or '+' or '/')) return -1;
        }
        return data.Length / 4L * 3 - pad;
    }
}
/// <summary>A conversation in a list. AppId: the Claude app's own id for it ("local_…"), when the app knows it.</summary>
internal sealed record ChatSessionInfo(string Id, string Title, string Cwd, string File, DateTime When, string? AppId = null);

/// <summary>
/// One local agent behind a chat tab. The Central only draws the conversation: the work is done by the command-line
/// tool installed on this computer (Claude Code or Codex), signed in with the user's own account, in the project folder.
/// Events arrive on worker threads.
/// </summary>
internal abstract class ChatBackend : IDisposable
{
    public event Action<string>? Line;        // one raw JSON line from the tool
    public event Action<bool>? Running;
    public event Action<string>? Error;
    /// <summary>Explicit terminal outcome of the active turn: true success, false failure/stop, null unknown.</summary>
    public event Action<bool?>? TurnOutcome;
    public string? SessionId { get; protected set; }
    public string Cwd { get; set; } = "";
    public string? Model { get; set; }
    public string? Mode { get; set; }
    public string? Effort { get; set; }
    public string? SystemAppendix { get; set; }
    public abstract string? Executable { get; }
    public abstract void Send(string text, IReadOnlyList<ChatImage> images);
    public abstract void Stop();
    /// <summary>Stops at once and ends the tool's process; the conversation is kept and reopens on the next message.</summary>
    public abstract void Halt();
    /// <summary>Whether the tool's process is open.</summary>
    public abstract bool Alive { get; }
    /// <summary>Whether a message is being answered.</summary>
    public abstract bool Busy { get; }
    public virtual void Permission(string requestId, bool allow, JsonElement? input, string? message) { }
    public virtual void ModelChanged() { }
    public virtual void ModeChanged() { }
    public virtual void EffortChanged() { }
    public virtual void SystemAppendixChanged() { }
    /// <summary>The tool's own /compact, with optional correlation id.</summary>
    public virtual void Compact(string? requestId = null) { }
    /// <summary>The tab was opened: whatever can be learned before the first message (models, efforts).</summary>
    public virtual void Warm() { }
    /// <summary>Asks for the list of connectors (MCP servers); the answer arrives through <see cref="Info"/>.</summary>
    public virtual void Connectors() { }
    /// <summary>A message for the page that is not part of the conversation (JSON with a "t" field).</summary>
    public event Action<string>? Info;
    protected void OnInfo(string json) => Info?.Invoke(json);
    /// <summary>Starts a new conversation (null) or points at a saved one; the next message opens it.</summary>
    public abstract void Reset(string? sessionId);
    public abstract void Dispose();
    protected void OnLine(string line) => Line?.Invoke(line);
    protected void OnRunning(bool on) => Running?.Invoke(on);
    protected void OnError(string text) => Error?.Invoke(text);
    protected void OnTurnOutcome(bool? ok) => TurnOutcome?.Invoke(ok);

    /// <summary>Starts a command-line tool with its pipes in UTF-8. A .cmd shim (npm) has to go through cmd.exe.</summary>
    /// <summary>The browser connector's generation this backend's process was started with (see <see cref="BrowserBridge"/>).</summary>
    protected int BridgeGeneration { get; set; } = -1;

    /// <summary>The site chat's own connector: used instead of the shared one, for as long as the conversation lives.</summary>
    public BrowserBridge.Grant? SiteGrant { get; set; }
    protected int GrantGeneration => SiteGrant is null ? BrowserBridge.Generation : int.MinValue + Volatile.Read(ref _payEpoch);

    /// <summary>
    /// Who pays for the site chat: the plan, or the user's own API key. Read when the process starts; a change
    /// closes the old process before the next message. A key that is missing stops the message: it never falls to the plan.
    /// </summary>
    internal Func<string?>? SiteKey { get; private set; }
    private int _payEpoch;
    internal void PayWith(Func<string?>? key) { SiteKey = key; Interlocked.Increment(ref _payEpoch); }
    internal const string NoKey = "A chave da API não pôde ser lida; nada foi enviado. Clique em \"API\" na janelinha e coloque a chave de novo, ou volte para o plano.";

    /// <summary>The site chat's environment, or null when a key is needed and cannot be read. Empty values are removed from it.</summary>
    internal static Dictionary<string, string>? ClaudePay(Func<string?>? key)
    {
        // Credentials that came with the PC's environment never decide who pays.
        var all = new Dictionary<string, string> { ["ANTHROPIC_API_KEY"] = "", ["ANTHROPIC_AUTH_TOKEN"] = "", ["ANTHROPIC_BASE_URL"] = "", ["CLAUDE_CODE_USE_BEDROCK"] = "", ["CLAUDE_CODE_USE_VERTEX"] = "", ["CLAUDE_CODE_USE_FOUNDRY"] = "", ["ANTHROPIC_CUSTOM_HEADERS"] = "" };
        if (key is null) return all;
        if (key() is not { Length: > 0 } value) return null;
        var space = value.IndexOf(' ');   // "key workspace": see SiteKeyText.Stored
        all["ANTHROPIC_API_KEY"] = space < 0 ? value : value[..space];
        if (space > 0) all["ANTHROPIC_CUSTOM_HEADERS"] = "anthropic-workspace-id: " + value[(space + 1)..];
        all["CLAUDE_CODE_OAUTH_TOKEN"] = "";
        all["CLAUDE_CODE_SUBPROCESS_ENV_SCRUB"] = "1";   // hooks and other children do not receive the key
        return all;
    }

    internal const string CodexProvider = "qdapi", CodexKeyVariable = "QD_OPENAI_KEY";
    /// <summary>A provider of its own, whose only credential is the key: without it Codex refuses, instead of using the sign-in.</summary>
    internal static IEnumerable<string> CodexPayArgs(string url = "https://api.openai.com/v1") =>
        new[] { $"model_provider=\"{CodexProvider}\"", "name=\"OpenAI API\"", $"base_url=\"{url}\"", $"env_key=\"{CodexKeyVariable}\"", "wire_api=\"responses\"", "requires_openai_auth=false", "supports_websockets=false" }
            .SelectMany((a, i) => new[] { "-c", i == 0 ? a : $"model_providers.{CodexProvider}.{a}" });

    protected static Process Start(string exe, IEnumerable<string> args, string cwd, IReadOnlyDictionary<string, string>? environment = null)
    {
        var info = new ProcessStartInfo
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = cwd,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8, StandardInputEncoding = new UTF8Encoding(false)
        };
        Target(info, exe, args);
        // Started from inside another agent's terminal, these would make the tool think it is nested.
        foreach (var name in new[] { "CLAUDECODE", "CLAUDE_CODE_ENTRYPOINT", "CLAUDE_CODE_SSE_PORT", "CODEX_SANDBOX", "CODEX_THREAD_ID", BrowserBridge.TokenVariable }) info.Environment.Remove(name);
        if (environment is not null) foreach (var (name, value) in environment) { if (value.Length == 0) info.Environment.Remove(name); else info.Environment[name] = value; }
        var process = new Process { StartInfo = info, EnableRaisingEvents = true };
        process.Start();
        ChildJob.Add(process);   // ends with the app, with everything it started
        return process;
    }

    private static bool IsBatch(string exe) =>
        exe.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase) || exe.EndsWith(".bat", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Why cmd would not run a .cmd/.bat wrapper at this path as written, or null: cmd expands % (and !
    /// with delayed expansion) even inside quotes, ^ and quotes change how the line is read, and control characters
    /// end it. Such a wrapper is refused with the reason instead of starting another program, or none.
    /// </summary>
    internal static string? WrapperPathProblem(string exe) =>
        IsBatch(exe) && exe.IndexOfAny(['%', '!', '^', '"', '\r', '\n', '\0']) >= 0
            ? $"o atalho \"{exe}\" tem no caminho %, !, ^ ou aspas, que o cmd alteraria ao abri-lo; aponte o executável (.exe) ou instale pelo npm numa pasta sem esses caracteres."
            : null;

    /// <summary>
    /// Fills the program and arguments of <paramref name="info"/> for <paramref name="exe"/>. The real
    /// program is preferred, called with ArgumentList (each argument exactly as written): an npm wrapper's Node and
    /// script, or a .exe of the same name next to a .cmd/.bat. With <paramref name="interactive"/>, opens a visible
    /// console without shell interpolation (or <c>cmd /d /v:off /k</c> for a safe bare wrapper). Refuses unsafe paths
    /// or arguments via <see cref="InvalidOperationException"/> with the reason in Portuguese.
    /// </summary>
    internal static void Target(ProcessStartInfo info, string exe, IEnumerable<string> args, bool interactive = false)
    {
        if (NpmShim(exe) is { } shim)
        {
            // An npm wrapper (codex.cmd, claude.cmd): Node runs the tool's script directly, each argument passed as
            // written. Through cmd, quotes and line breaks in the instructions were lost.
            info.FileName = shim.Node;
            info.ArgumentList.Add(shim.Script);
            foreach (var a in args) info.ArgumentList.Add(a);
            if (interactive) { info.UseShellExecute = false; info.CreateNoWindow = false; }
        }
        else if (IsBatch(exe) && SiblingExe(exe) is { } real)
        {
            info.FileName = real;
            foreach (var a in args) info.ArgumentList.Add(a);
            if (interactive) { info.UseShellExecute = false; info.CreateNoWindow = false; }
        }
        else if (IsBatch(exe))
        {
            // The wrapper's own path goes into the cmd line: one that cmd would alter is refused.
            if (WrapperPathProblem(exe) is { } problem) throw new InvalidOperationException(problem);
            var list = args.ToList();
            if (list.Any(a => a.IndexOfAny(['"', '\r', '\n', '%', '\0']) >= 0 || (a.EndsWith('\\') && Quote(a) != a)))
                throw new InvalidOperationException("o atalho .cmd não preserva este texto; instale pelo npm ou aponte o executável.");
            info.FileName = Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe";
            // /v:off: no delayed expansion of ! even where the registry turns it on.
            var switchOp = interactive ? "/k" : "/s /c";
            info.Arguments = $"/d /v:off {switchOp} \"\"" + exe + "\" " + string.Join(' ', list.Select(Quote)) + "\"";
            if (interactive) { info.UseShellExecute = false; info.CreateNoWindow = false; }
        }
        else
        {
            info.FileName = exe;
            foreach (var a in args) info.ArgumentList.Add(a);
            if (interactive) { info.UseShellExecute = false; info.CreateNoWindow = false; }
        }
    }

    /// <summary>A .exe of the same name next to a .cmd/.bat wrapper (codex.cmd beside codex.exe), when there is one.</summary>
    private static string? SiblingExe(string exe)
    {
        try { var real = Path.ChangeExtension(Path.GetFullPath(exe), ".exe"); return File.Exists(real) ? real : null; }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or System.Security.SecurityException) { return null; }
    }

    /// <summary>The Node program and script an npm .cmd wrapper runs, when it is one ("%dp0%\node_modules\…\x.js").</summary>
    internal static (string Node, string Script)? NpmShim(string exe)
    {
        if (!exe.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase)) return null;
        try
        {
            var dir = Path.GetDirectoryName(Path.GetFullPath(exe))!;
            var match = Regex.Match(File.ReadAllText(exe), @"""%(?:dp0%|~dp0)\\?([^""%]+?\.(?:js|cjs|mjs))""", RegexOptions.IgnoreCase);
            if (!match.Success) return null;
            var script = Path.GetFullPath(Path.Combine(dir, match.Groups[1].Value.TrimStart('\\')));
            if (!File.Exists(script)) return null;
            var node = Path.Combine(dir, "node.exe");
            if (!File.Exists(node))
                node = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries)
                    .Select(p => { try { return Path.Combine(p.Trim().Trim('"'), "node.exe"); } catch (ArgumentException) { return ""; } })
                    .FirstOrDefault(File.Exists) ?? "";
            return node.Length > 0 ? (node, script) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return null; }
    }

    private static string Quote(string a) => a.Length > 0 && a.All(c => char.IsLetterOrDigit(c) || "-_=.:/\\,".Contains(c)) ? a : "\"" + a.Replace("\"", "") + "\"";

    protected static void Kill(Process? process)
    {
        try { if (process is { HasExited: false }) process.Kill(entireProcessTree: true); }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException or AggregateException) { }
    }

    protected static bool IsOpen(Process? process)
    {
        try { return process is { HasExited: false }; }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { return false; }
    }

    protected static string Json(object value) => JsonSerializer.Serialize(value);

    /// <summary>Reasoning efforts the two tools know; anything else is refused before a launch or a turn.</summary>
    internal static readonly string[] EffortIds = ["none", "minimal", "low", "medium", "high", "xhigh", "max"];

    /// <summary>
    /// A model id as the tools name them ("claude-opus-5-5[1m]", "gpt-6.2-sol", "default"): letters, digits and a
    /// few separators, no spaces, quotes or %. Empty means the tool's own default.
    /// </summary>
    internal static bool SafeModelId(string? id) => string.IsNullOrEmpty(id) || Regex.IsMatch(id, @"^[A-Za-z0-9][A-Za-z0-9._:/@\[\]-]{0,99}$");
}

/// <summary>
/// One child's stdin, written in order by one writer at a time, never under the backend's state lock.
/// Before, the pipe was written while holding the same lock the stdout reader and the window (Busy) take: a big
/// message (images) filled the pipe, the tool stopped reading stdin while it waited to write its own output, our
/// reader waited for the lock, and the window froze for good .
/// Lines are written in the order they were queued; a caller that needs the result awaits the returned task.
/// </summary>
internal sealed class StdinQueue(StreamWriter writer)
{
    private readonly object _gate = new();
    private Task<bool> _tail = Task.FromResult(true);
    private bool _closed;

    public Task<bool> Enqueue(string line)
    {
        lock (_gate)
        {
            if (_closed) return Task.FromResult(false);   // nothing is written after the close
            return _tail = _tail.ContinueWith(_ =>
            {
                try { writer.Write(line + "\n"); writer.Flush(); return true; }
                catch (Exception ex) when (ex is IOException or InvalidOperationException or ObjectDisposedException or NotSupportedException) { return false; }
            }, CancellationToken.None, TaskContinuationOptions.DenyChildAttach, TaskScheduler.Default);
        }
    }

    /// <summary>Closes stdin after what is already queued, by the same single writer; later lines are refused.</summary>
    public Task Close()
    {
        lock (_gate)
        {
            _closed = true;
            return _tail = _tail.ContinueWith(_ =>
            {
                try { writer.Close(); } catch (Exception ex) when (ex is IOException or InvalidOperationException or ObjectDisposedException or NotSupportedException) { }
                return false;
            }, CancellationToken.None, TaskContinuationOptions.DenyChildAttach, TaskScheduler.Default);
        }
    }

    /// <summary>
    /// Ends a child: killed first, so a write blocked on a full pipe fails at once; stdin closed by its
    /// writer; the process released. Off the window's thread when called from it (nothing here may hold the screen).
    /// </summary>
    public static void Teardown(Process process, StdinQueue? stdin, Action<Process?> kill)
    {
        void Run()
        {
            kill(process);
            if (stdin is not null) stdin.Close().Wait(5000);
            else try { process.StandardInput.Close(); } catch (Exception ex) when (ex is IOException or InvalidOperationException or ObjectDisposedException) { }
            try { process.Dispose(); } catch (Exception ex) when (ex is IOException or InvalidOperationException) { }
        }
        if (SynchronizationContext.Current is WindowsFormsSynchronizationContext) _ = Task.Run(Run); else Run();
    }
}

/// <summary>
/// Claude Code without its screen: <c>claude -p</c> with JSON lines in both directions. One process stays open per
/// conversation (so follow-ups are immediate) and is closed after ten idle minutes; the conversation itself lives in
/// Claude Code's own files, and the next message reopens it with <c>--resume</c>.
/// </summary>
internal sealed class ClaudeChat : ChatBackend
{
    private readonly object _sync = new();
    /// <summary>
    /// One launch of Claude Code and everything that belongs to it: its process, the record of what it was
    /// started with, its error tail, its idle and stop timers and the approval requests it asked. A run is retired
    /// (under the lock) before its process is closed, so a timer, a reader or a page answer of an older run can no
    /// longer touch the current one.
    /// </summary>
    private sealed class Run(Process process, int id, string launched, StdinQueue? stdin = null)
    {
        public Process Process { get; } = process;
        public StdinQueue Stdin { get; } = stdin ?? new(process.StandardInput);
        public int Id { get; } = id;
        public string Launched { get; } = launched;
        public readonly Queue<string> Stderr = new();
        public readonly HashSet<string> Approvals = new(StringComparer.Ordinal);
        public System.Threading.Timer? Idle, StopGuard;
        public bool Over;
        public bool OutcomeSent;
        public bool RunningNotified;
    }
    private readonly object _emitSync = new();
    private Run? _run;
    private int _runs;
    /// <summary>
    /// The launch generation: every unconditional close (Halt, Dispose, Reset) or interrupted pending send
    /// moves it on under <see cref="_sync"/>, so a process still starting at that moment is ended instead of being published.
    /// </summary>
    private int _launchGen;
    /// <summary>Set once by <see cref="Dispose"/>: nothing starts after it.</summary>
    private bool _disposed;
    /// <summary>The current run is answering a message (kept as a field of its own: the reload check sets it).</summary>
    private bool _turn;
    /// <summary>A send reserved before Ensure finished was cancelled by Stop/Halt/Dispose.</summary>
    private bool _sendCancelled;
    private int _request;
    /// <summary>What is fixed when Claude Code starts (the model is changed live, so it is not part of it).</summary>
    private string LaunchKey => $"{Mode}|{Effort}|{SystemAppendix}";

    internal Func<string?>? ExecutableOverrideForTests { get; set; }
    public override string? Executable => ExecutableOverrideForTests?.Invoke() ?? DiskCleanup.FindClaude();

    public override void Reset(string? sessionId)
    {
        Close();
        SessionId = sessionId;
    }

    /// <summary>Ends a run's timers and approvals and marks it over. Called with <see cref="_sync"/> held.</summary>
    private static void Retire(Run run)
    {
        run.Over = true;
        run.Idle?.Dispose(); run.Idle = null;
        run.StopGuard?.Dispose(); run.StopGuard = null;
        run.Approvals.Clear();
    }

    /// <summary>
    /// Closes the current run. With <paramref name="only"/>, only when that run is still the current one and
    /// <paramref name="still"/> (checked under the same lock) holds: an older run's timer never closes a newer process.
    /// True when something was closed.
    /// </summary>
    private bool Close(Run? only = null, Func<bool>? still = null)
    {
        Run? old;
        lock (_sync)
        {
            if (only is not null && (!ReferenceEquals(_run, only) || (still is not null && !still()))) return false;
            // An unconditional close also ends a launch still under way.
            if (only is null) _launchGen++;
            old = _run; _run = null; _turn = false;
            if (old is null) return false;
            Retire(old);
        }
        // killed first (a write still blocked on a full pipe fails at once), stdin closed by its own writer,
        // and never on the window's thread (Reset is called from it).
        StdinQueue.Teardown(old.Process, old.Stdin, Kill);
        return true;
    }

    // Two messages at once (the table's handoff, /compact and a send) must not start two processes: the first would
    // be lost, never closed, and still write its answer to the page.
    private readonly object _startSync = new();

    private Run? Ensure(int expectedGen)
    {
        lock (_startSync) return EnsureLocked(expectedGen);
    }

    /// <summary>Permission modes Claude Code accepts from this app (the same list as the selector), "" = its own default.</summary>
    internal static readonly string[] ModeIds = ["", "default", "auto", "bypassPermissions", "acceptEdits", "plan"];

    /// <summary>Why a mode, effort or model would not be passed to Claude Code as is, or null when they are fine.</summary>
    internal static string? LaunchProblem(string? mode, string? effort, string? model)
    {
        if (!ModeIds.Contains(mode ?? "")) return $"O modo de permissão \"{mode}\" não é conhecido. Escolha outro no seletor de permissão e envie de novo.";
        if (effort is { Length: > 0 } && !EffortIds.Contains(effort)) return $"O esforço \"{effort}\" não é conhecido. Escolha outro no seletor de esforço e envie de novo.";
        if (!SafeModelId(model)) return "O nome do modelo escolhido não é válido. Escolha outro no seletor de modelo e envie de novo.";
        return null;
    }

    private Run? EnsureLocked(int expectedGen)
    {
        // The browser switch changed since this process started: it is reopened (same conversation) with or without
        // the connector, unless it is in the middle of an answer.
        bool stale;
        lock (_sync)
        {
            if (_disposed || _sendCancelled || _launchGen != expectedGen) return null;   // cancelled or closed while waiting _startSync
            // A process started with another permission mode, effort or instructions is reopened before the next
            // message (unless it is mid-answer): a change made while it was busy must not be skipped.
            if (_run is { } alive && IsOpen(alive.Process) && ((BridgeGeneration == GrantGeneration && alive.Launched == LaunchKey) || _turn)) return alive;
            // Any other run (outdated, or already ended but not yet collected) is retired before a new one.
            stale = _run is not null;
        }
        if (stale) Close();
        // Taken under _sync: if Halt/Dispose/Stop occurred during Close() or before Start(), abort.
        int launch;
        lock (_sync)
        {
            if (_disposed || _sendCancelled) return null;
            launch = _launchGen;
        }
        if (Executable is not { } exe) { OnError("Claude Code não foi encontrado neste computador. Instale com: npm install -g @anthropic-ai/claude-code"); return null; }
        if (!Directory.Exists(Cwd)) { OnError("A pasta do projeto não existe mais: " + Cwd); return null; }
        // What is fixed at start, read once: the arguments and the record of what was launched are the same values
        // even if the user changes the mode while the process starts.
        var (mode, effort, appendix) = (Mode, Effort, SystemAppendix);
        // Checked against the known lists before anything starts: a value saved by an older version or
        // typed in central.json is refused with the reason instead of reaching the command line.
        if (LaunchProblem(mode, effort, Model) is { } problem) { OnError(problem); return null; }
        var launched = $"{mode}|{effort}|{appendix}";
        var args = new List<string> { "-p", "--output-format", "stream-json", "--input-format", "stream-json", "--verbose", "--include-partial-messages", "--permission-prompt-tool", "stdio" };
        if (SessionId is { Length: > 0 } id) { args.Add("--resume"); args.Add(id); }
        if (Model is { Length: > 0 } and not "default") { args.Add("--model"); args.Add(Model); }
        if (mode == "bypassPermissions") args.Add("--dangerously-skip-permissions");
        else if (mode is { Length: > 0 }) { args.Add("--permission-mode"); args.Add(mode); }
        if (effort is { Length: > 0 }) { args.Add("--effort"); args.Add(effort); }
        var bridge = SiteGrant is null ? BrowserBridge.Instructions : BrowserBridge.SiteText;
        var joined = appendix is { Length: > 0 } sys ? sys.TrimEnd() + "\n\n" + bridge : bridge;
        // The instructions go in a file (--append-system-prompt-file), so line breaks, quotes and % reach Claude Code
        // as written on every launcher, npm or not.
        if (WriteInstructions(joined) is { } file) { args.Add("--append-system-prompt-file"); args.Add(file); }
        else
        {
            // Fallback when the file cannot be written: the text inline, exactly as written. A bare launcher
            // (.cmd/.bat) (not an npm shim) cannot carry line breaks, quotes or %: rather than send changed
            // instructions, the start is refused with the reason.
            if ((exe.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase) || exe.EndsWith(".bat", StringComparison.OrdinalIgnoreCase)) && NpmShim(exe) is null)
            {
                OnError("Não foi possível gravar as instruções do Claude Code num arquivo, e o atalho .cmd deste computador não as passa sem alterar. Confira a permissão da pasta do QuotaDesk ou instale o Claude Code pelo npm.");
                return null;
            }
            args.Add("--append-system-prompt");
            args.Add(joined);
        }
        var generation = GrantGeneration;
        var grant = SiteGrant ?? BrowserBridge.Current;
        if (grant is not null) args.AddRange(SiteGrant is null ? BrowserBridge.ClaudeArgs(grant) : BrowserBridge.ClaudeSiteArgs(grant));
        BridgeGeneration = generation;
        Dictionary<string, string>? pay = null;
        if (SiteGrant is not null && (pay = ClaudePay(SiteKey)) is null) { OnError(NoKey); return null; }
        Process process;
        if (grant is not null) (pay ??= new())[BrowserBridge.TokenVariable] = grant.Token;
        try { process = Start(exe, args, Cwd, pay); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException) { OnError("Não foi possível iniciar o Claude Code: " + ex.Message); return null; }
        var run = new Run(process, Interlocked.Increment(ref _runs), launched);
        // First in its queue, before the run is published: a model change can only come after it.
        _ = run.Stdin.Enqueue(Json(new { type = "control_request", request_id = "init_" + Interlocked.Increment(ref _request), request = new { subtype = "initialize" } }));
        bool valid;
        lock (_sync) { valid = !_disposed && !_sendCancelled && _launchGen == launch; if (valid) { _run = run; _turn = false; } }
        if (!valid)
        {
            // Halted, reset or disposed while it was starting: this process belongs to nothing and ends at once.
            StdinQueue.Teardown(process, run.Stdin, Kill);
            return null;
        }
        _ = Task.Run(() => ReadAsync(run));
        _ = Task.Run(() => DrainAsync(run));
        return run;
    }

    private bool Current(Run run) { lock (_sync) return ReferenceEquals(_run, run) && !run.Over; }

    private async Task ReadAsync(Run run)
    {
        var process = run.Process;
        try
        {
            while (await process.StandardOutput.ReadLineAsync() is { } line)
            {
                if (line.Length == 0 || line[0] != '{') continue;
                // A run already replaced or closed (another conversation, a new mode) no longer speaks to the page.
                if (!Current(run)) continue;
                // Only the facts the app itself needs; the page reads the rest.
                if (line.Contains("\"type\":\"system\"", StringComparison.Ordinal) && line.Contains("\"subtype\":\"init\"", StringComparison.Ordinal) &&
                    Regex.Match(line, "\"session_id\":\"([0-9a-fA-F-]{8,})\"") is { Success: true } m) SessionId = m.Groups[1].Value;
                // The approval requests this run asked: only those can be answered, and only while it is current.
                if (line.Contains("control_", StringComparison.Ordinal) && ApprovalOf(line) is { } approval)
                    lock (_sync) { if (ReferenceEquals(_run, run) && !run.Over) { if (approval.Asked) run.Approvals.Add(approval.Key); else run.Approvals.Remove(approval.Key); } }
                OnLine(line);
                if (line.Contains("\"type\":\"result\"", StringComparison.Ordinal) && !line.Contains("\"parent_tool_use_id\":\"", StringComparison.Ordinal))
                    TurnEnded(run, ParseClaudeResultOutcome(line));
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException) { }
        bool mine, wasRunning;
        string tail;
        lock (_sync)
        {
            mine = ReferenceEquals(_run, run);
            wasRunning = mine && _turn;
            tail = string.Join("\n", run.Stderr);
            if (mine) { _run = null; _turn = false; Retire(run); }
        }
        if (!mine) return;
        try { process.Dispose(); } catch (Exception ex) when (ex is InvalidOperationException) { }   // it ended by itself: its handle goes too
        if (wasRunning)
        {
            OnError(tail.Length > 0 ? "O Claude Code parou: " + tail : "O Claude Code parou antes de terminar a resposta.");
            if (MarkOutcome(run, true)) OnTurnOutcome(false);
            EmitRunningOff(run);
        }
    }

    private bool MarkOutcome(Run run, bool _) { lock (_sync) { if (run.OutcomeSent) return false; run.OutcomeSent = true; return true; } }

    private void EmitRunningOn(Run run)
    {
        lock (_emitSync)
        {
            bool emit;
            lock (_sync)
            {
                emit = ReferenceEquals(_run, run) && !run.Over && _turn && !run.RunningNotified;
                if (emit) run.RunningNotified = true;
            }
            if (emit) OnRunning(true);
        }
    }

    private void EmitRunningOff(Run? run)
    {
        lock (_emitSync)
        {
            if (run is not null)
            {
                lock (_sync)
                {
                    if (!run.RunningNotified) return;
                    run.RunningNotified = false;
                }
            }
            OnRunning(false);
        }
    }

    /// <summary>Parses explicit Claude result terminal status: is_error true => false, explicit ok => true, else null.</summary>
    internal static bool? ParseClaudeResultOutcome(string line)
    {
        try
        {
            using var doc = JsonDocument.Parse(line);
            var r = doc.RootElement;
            if (!r.TryGetProperty("type", out var t) || t.GetString() != "result") return null;
            if (r.TryGetProperty("is_error", out var err))
                return err.ValueKind == JsonValueKind.True ? false : err.ValueKind == JsonValueKind.False ? true : null;
            return true;
        }
        catch (JsonException) { return null; }
    }

    /// <summary>
    /// A Claude Code line that asks for approval (true) or withdraws one (false), with its request_id; null for any
    /// other line.
    /// </summary>
    internal static (string Key, bool Asked)? ApprovalOf(string line)
    {
        try
        {
            using var doc = JsonDocument.Parse(line);
            var r = doc.RootElement;
            if (r.ValueKind != JsonValueKind.Object || !r.TryGetProperty("type", out var type) || type.ValueKind != JsonValueKind.String) return null;
            static string? Id(JsonElement e) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty("request_id", out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            var request = r.TryGetProperty("request", out var q) ? q : default;
            var subtype = request.ValueKind == JsonValueKind.Object && request.TryGetProperty("subtype", out var s) && s.ValueKind == JsonValueKind.String ? s.GetString() : null;
            return type.GetString() switch
            {
                "control_request" when subtype == "can_use_tool" && Id(r) is { } asked => (asked, true),
                "control_request" when subtype is "cancel" or "cancel_request" or "control_cancel_request" && (Id(request) ?? Id(r)) is { } gone => (gone, false),
                "control_cancel_request" when (Id(r) ?? Id(request)) is { } gone => (gone, false),
                _ => null,
            };
        }
        catch (JsonException) { return null; }
    }

    private async Task DrainAsync(Run run)
    {
        try
        {
            while (await run.Process.StandardError.ReadLineAsync() is { } line)
                // Each run keeps its own errors: an old one closing cannot fill the new one's tail.
                lock (_sync) { if (!run.Over && line.Trim().Length > 0) { run.Stderr.Enqueue(line.Length > 400 ? line[..400] : line); if (run.Stderr.Count > 6) run.Stderr.Dequeue(); } }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException) { }
    }

    private void TurnEnded(Run run, bool? outcome)
    {
        bool emitOutcome;
        lock (_sync)
        {
            if (!ReferenceEquals(_run, run) || run.Over) return;
            _turn = false;
            run.StopGuard?.Dispose(); run.StopGuard = null;
            // The approvals of the turn that ended are no longer answerable.
            run.Approvals.Clear();
            run.Idle?.Dispose();
            // The idle close belongs to this run: if another one replaced it meanwhile, the timer leaves it alone.
            run.Idle = new System.Threading.Timer(_ => Close(run, () => !_turn), null, TimeSpan.FromMinutes(10), Timeout.InfiniteTimeSpan);
            emitOutcome = !run.OutcomeSent;
            run.OutcomeSent = true;
        }
        if (emitOutcome) OnTurnOutcome(outcome);
        EmitRunningOff(run);
    }

    /// <summary>Queues a line for the run's stdin; the state lock is only held for the "is it over" check.</summary>
    private Task<bool> Queue(Run run, string line)
    {
        lock (_sync) if (run.Over) return Task.FromResult(false);   // a retired run's pipe is not written to
        return run.Stdin.Enqueue(line);
    }

    /// <summary>Writes and waits for the result. Background threads only; the window uses <see cref="Queue"/>.</summary>
    private bool Write(Run run, string line) => Queue(run, line).GetAwaiter().GetResult();

    // A send being prepared: reserved before the process is chosen, so a second message at the same time
    // (a handoff, /compact, a send) is refused instead of riding a busy process started with another permission mode.
    private bool _sending;

    public override void Send(string text, IReadOnlyList<ChatImage> images)
    {
        bool busy, disposed;
        int sendGen;
        lock (_sync)
        {
            disposed = _disposed;
            busy = _turn || _sending;
            if (!disposed && !busy) { _sending = true; _sendCancelled = false; }
            sendGen = _launchGen;
        }
        if (disposed) return;
        if (busy)
        {
            // Refuse duplicate send without emitting OnRunning(true), leaving running governed by the active turn.
            const string msg = "O Claude ainda está respondendo a outra mensagem; esta não foi enviada. Envie de novo quando ele terminar.";
            OnError(msg);
            OnInfo(Json(new { t = "sendRefused", text = msg, busy = true }));
            return;
        }
        try
        {
            // Generation captured at acceptance before waiting _startSync.
            if (Ensure(sendGen) is not { } run) { EmitRunningOff(null); return; }
            var content = new List<object>();
            foreach (var image in images) content.Add(new { type = "image", source = new { type = "base64", media_type = image.MediaType, data = image.Data } });
            if (text.Length > 0 || content.Count == 0) content.Add(new { type = "text", text });
            var payload = Json(new { type = "user", message = new { role = "user", content }, parent_tool_use_id = (string?)null, session_id = SessionId ?? "default" });
            bool live;
            Task<bool>? queuedWrite = null;
            lock (_sync)
            {
                // The run chosen above may have been closed or Stop called during _sending.
                // Enqueue under the same lock that publishes _turn = true: Stop() can never overtake user.
                live = !_disposed && !_sendCancelled && ReferenceEquals(_run, run) && !run.Over;
                if (live)
                {
                    run.Idle?.Dispose();
                    run.Idle = null;
                    _turn = true;
                    run.OutcomeSent = false;
                    queuedWrite = run.Stdin.Enqueue(payload);
                }
            }
            if (!live || queuedWrite is null)
            {
                if (!_sendCancelled) OnError("O Claude Code foi fechado antes de receber a mensagem; envie de novo.");
                OnTurnOutcome(false);
                EmitRunningOff(null);
                return;
            }
            EmitRunningOn(run);
            if (!queuedWrite.GetAwaiter().GetResult())
            {
                lock (_sync) if (ReferenceEquals(_run, run)) _turn = false;
                OnError("Não foi possível enviar a mensagem ao Claude Code.");
                if (MarkOutcome(run, true)) OnTurnOutcome(false);
                EmitRunningOff(run);
            }
        }
        finally { lock (_sync) _sending = false; }
    }

    public override void Stop()
    {
        Run? run;
        bool pendingSendOnly;
        lock (_sync)
        {
            if (!_turn && !_sending) return;
            if (!_turn && _sending)
            {
                // Stop arriving while Send is inside Ensure() invalidates the pending launch.
                _sendCancelled = true;
                _launchGen++;
                pendingSendOnly = true;
                run = _run;
            }
            else
            {
                pendingSendOnly = false;
                run = _run;
            }
        }
        if (pendingSendOnly)
        {
            Close();
            OnError("Interrompido.");
            OnTurnOutcome(false);
            EmitRunningOff(null);
            return;
        }
        if (run is null) return;
        // An interrupt that is not answered: close the process; the conversation is kept and reopens on the next message.
        // The guard belongs to this run: it closes it only if it is still the current one, still mid-turn.
        // the guard is armed BEFORE the interrupt is queued, and interrupt is queued under _sync so it
        // strictly follows the user line that flipped _turn = true.
        var interrupt = Json(new { type = "control_request", request_id = "stop_" + Interlocked.Increment(ref _request), request = new { subtype = "interrupt" } });
        lock (_sync)
        {
            if (!ReferenceEquals(_run, run) || run.Over) return;
            run.StopGuard?.Dispose();
            run.StopGuard = new System.Threading.Timer(_ => { if (Close(run, () => _turn)) { if (MarkOutcome(run, true)) OnTurnOutcome(false); EmitRunningOff(run); } }, null, TimeSpan.FromSeconds(6), Timeout.InfiniteTimeSpan);
            _ = run.Stdin.Enqueue(interrupt);
        }
    }

    public override void Halt()
    {
        Run? run; bool was; lock (_sync) { run = _run; was = _turn; }
        Close();
        if (was) { OnError("Interrompido."); if (run is null || MarkOutcome(run, true)) OnTurnOutcome(false); EmitRunningOff(run); }
    }

    public override bool Alive { get { lock (_sync) return _run is { Over: false } run && IsOpen(run.Process); } }
    public override bool Busy { get { lock (_sync) return _turn || _sending; } }

    public override void Permission(string requestId, bool allow, JsonElement? input, string? message)
    {
        // An approval only answers the run and turn that asked for it: a card left from a closed process,
        // or from a turn that ended, answers nothing.
        Run? run;
        lock (_sync) run = _turn && _run is { Over: false } r && r.Approvals.Remove(requestId) ? r : null;
        if (run is null) return;
        object decision = allow
            ? new { behavior = "allow", updatedInput = input ?? JsonSerializer.SerializeToElement(new { }) }
            : new { behavior = "deny", message = message ?? "Negado pelo usuário." };
        Write(run, Json(new { type = "control_response", response = new { subtype = "success", request_id = requestId, response = decision } }));
    }

    public override void ModelChanged() => Control(new { subtype = "set_model", model = Model is { Length: > 0 } ? Model : "default" });
    // The permission mode is fixed when the tool starts: close it, and the next message reopens the same
    // conversation (--resume) in the new mode.
    // The check and the close happen under one lock: a send that starts meanwhile keeps its process.
    public override void ModeChanged() { Run? run; lock (_sync) run = _run; if (run is not null) Close(run, () => !_turn && !_sending); }

    public override void EffortChanged() => ModeChanged();   // also fixed at start
    public override void SystemAppendixChanged() => ModeChanged();

    public override void Compact(string? requestId = null) => Send("/compact", []);

    /// <summary>The permission mode Claude Code itself is set to on this computer, in plain words.</summary>
    public static string DefaultModeName()
    {
        try
        {
            var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude", "settings.json");
            if (!File.Exists(path)) return "perguntar antes";
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            var mode = doc.RootElement.TryGetProperty("permissions", out var p) && p.TryGetProperty("defaultMode", out var m) ? m.GetString() : null;
            return mode switch { "auto" => "automático", "bypassPermissions" => "ignorar permissões", "acceptEdits" => "aceitar edições", "plan" => "só planejar", _ => "perguntar antes" };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException) { return "perguntar antes"; }
    }

    private void Control(object request)
    {
        Run? run; lock (_sync) run = _run;
        // Called by the window (model change): queued, never waited for here. It still goes before the
        // message that follows, which is queued after it.
        if (run is not null && IsOpen(run.Process)) _ = Queue(run, Json(new { type = "control_request", request_id = "set_" + Interlocked.Increment(ref _request), request }));
    }

    public override void Dispose()
    {
        // Permanent, set before the close: a launch under way is ended and none starts after.
        lock (_sync) _disposed = true;
        Close();
        // This tab's instructions file goes with it.
        try { if (File.Exists(_instructionsFile)) File.Delete(_instructionsFile); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static int _instructionsSeq;
    private static int _instructionsSwept;
    private static string InstructionsDir => Path.Combine(ClaudeIntegration.DataDirectory, "instrucoes");
    // One file per tab and app run: rewritten before each launch of this tab's process.
    private readonly string _instructionsFile = Path.Combine(InstructionsDir, $"claude-{Environment.ProcessId}-{Interlocked.Increment(ref _instructionsSeq)}.txt");

    /// <summary>Writes the launch instructions to this tab's file; null when it cannot (the text then goes inline).</summary>
    private string? WriteInstructions(string text)
    {
        try
        {
            Directory.CreateDirectory(InstructionsDir);
            // Files left by earlier runs that ended without closing their tabs, once per run.
            if (Interlocked.Exchange(ref _instructionsSwept, 1) == 0)
                foreach (var old in Directory.EnumerateFiles(InstructionsDir, "claude-*.txt"))
                    try { if (!old.Contains($"claude-{Environment.ProcessId}-", StringComparison.Ordinal) && File.GetLastWriteTimeUtc(old) < DateTime.UtcNow.AddDays(-2)) File.Delete(old); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            File.WriteAllText(_instructionsFile, text, new UTF8Encoding(false));
            // cmd cannot carry a path with % or quotes: inline text instead.
            return _instructionsFile.IndexOfAny(['"', '%']) >= 0 ? null : _instructionsFile;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return null; }
    }
}

/// <summary>
/// The walk of a tool's folders, kept while nothing changed under them. The Central asked for the stamp of
/// every conversation file each two seconds, which listed thousands of files with nothing new most of the time. Windows
/// now tells when something under those folders is created, removed, renamed or written (its size or write time), and
/// only then, or after <see cref="Reserve"/> without a walk, the files are listed again. A folder that cannot be
/// watched (missing, a failed watcher) is walked every time, as before.
/// </summary>
internal sealed class FolderWatch : IDisposable
{
    /// <summary>The longest a kept walk is trusted: what Windows did not report is seen by then.</summary>
    internal static TimeSpan Reserve = TimeSpan.FromSeconds(10);
    internal static int WalksForTests;
    private static readonly Dictionary<string, FolderWatch> All = new(StringComparer.Ordinal);

    private readonly string _key;
    private readonly List<FileSystemWatcher> _watchers = [];
    private long _version;
    private volatile bool _blind;
    private string? _part;
    private long _walkedVersion = -1, _walkedAt;

    private FolderWatch(string key, IReadOnlyList<string> roots)
    {
        _key = key;
        try
        {
            foreach (var root in roots)
            {
                var watcher = new FileSystemWatcher(root)
                {
                    IncludeSubdirectories = true,
                    InternalBufferSize = 64 * 1024,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size
                };
                _watchers.Add(watcher);
                watcher.Changed += Bump;
                watcher.Created += Bump;
                watcher.Deleted += Bump;
                watcher.Renamed += Bump;
                // More news than fit: something changed, the watcher goes on. Anything else: it is no longer trusted.
                watcher.Error += (_, e) => { if (e.GetException() is not InternalBufferOverflowException) _blind = true; Interlocked.Increment(ref _version); };
                watcher.EnableRaisingEvents = true;
            }
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or PlatformNotSupportedException) { _blind = true; }
    }

    private void Bump(object? sender, FileSystemEventArgs e) => Interlocked.Increment(ref _version);

    /// <summary>
    /// <paramref name="walk"/>'s answer for these folders: the kept one while nothing changed, a new one otherwise. The
    /// version is read before the walk, so what changes during it asks for another one.
    /// </summary>
    internal static string Walked(string kind, IReadOnlyList<string> roots, Func<string> walk, bool fresh = false)
    {
        var key = string.Join("|", roots);
        FolderWatch? watch;
        lock (All)
        {
            if (!All.TryGetValue(kind, out watch) || !string.Equals(watch._key, key, StringComparison.OrdinalIgnoreCase))
            {
                watch?.Dispose();
                All[kind] = watch = new FolderWatch(key, roots);
            }
            if (!fresh && !watch._blind && watch._part is { } kept && Interlocked.Read(ref watch._version) == watch._walkedVersion &&
                Environment.TickCount64 - watch._walkedAt < Reserve.TotalMilliseconds)
                return kept;
        }
        var version = Interlocked.Read(ref watch._version);
        var part = walk();
        Interlocked.Increment(ref WalksForTests);
        lock (All) { (watch._part, watch._walkedVersion, watch._walkedAt) = (part, version, Environment.TickCount64); }
        return part;
    }

    /// <summary>Nobody is looking (the Central closed, in the tray or minimized): the folders are let go; the next look starts over.</summary>
    internal static void StopAll()
    {
        lock (All)
        {
            foreach (var watch in All.Values) watch.Dispose();
            All.Clear();
        }
    }

    public void Dispose()
    {
        foreach (var watcher in _watchers)
            try { watcher.EnableRaisingEvents = false; watcher.Dispose(); }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException) { }
        _watchers.Clear();
    }
}

/// <summary>The conversations each tool keeps on this computer: listed for the sidebar, and read back to show them.</summary>
internal static class ChatSessions
{
    private static string ClaudeProjects => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude", "projects");

    /// <summary>
    /// Whether a path the page sent is a conversation file the Central itself lists: a .jsonl inside Claude Code's
    /// projects, Codex's sessions or the table's folder. The page never chooses other files to open, copy or move.
    /// </summary>
    public static bool IsConversationFile(string? file)
    {
        if (string.IsNullOrWhiteSpace(file)) return false;
        string full;
        try { full = Path.GetFullPath(file); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or System.Security.SecurityException) { return false; }
        if (!full.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase) || !File.Exists(full)) return false;
        string[] roots = [ClaudeProjects, Path.Combine(CodexChat.Home, "sessions"), Path.Combine(CodexChat.Home, "archived_sessions"), Mesa.DefaultFolder];
        return roots.Any(root => IsInside(full, root));
    }

    /// <summary>A saved table's log: a .jsonl named by its id, right inside the table's folder.</summary>
    public static bool IsMesaFile(string? file, string? id, string? folder)
    {
        if (string.IsNullOrWhiteSpace(file) || id is null || folder is null || !Regex.IsMatch(id, @"^[\w-]{1,80}$")) return false;
        try
        {
            var full = Path.GetFullPath(file);
            return File.Exists(full) && string.Equals(Path.GetFileName(full), id + ".jsonl", StringComparison.OrdinalIgnoreCase)
                && string.Equals(Path.GetDirectoryName(full), Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)), StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or System.Security.SecurityException) { return false; }
    }

    private static bool IsInside(string full, string root)
    {
        var r = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)) + Path.DirectorySeparatorChar;
        return full.StartsWith(r, StringComparison.OrdinalIgnoreCase);
    }

    // ---------------------------------------------------------------- the Claude app's own list
    // The Claude desktop app keeps one small file per conversation of its Code tab: the name it shows, whether it is
    // archived, and the Claude Code session files behind it (a long conversation moves on to a new file; the older
    // ones stay on disk). Listing the files alone showed every continuation as a conversation of its own, under the
    // text of its last message, and showed the archived ones too. With these files the list is the app's list.

    private sealed record AppSession(string Title, string Cwd, string Current, string[] Prior, bool Archived, DateTime When, string? LocalId = null);
    private static readonly Dictionary<string, (long Stamp, AppSession? Session)> AppCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, (long Stamp, string? Cwd, string? Title)> LooseCache = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>
    /// The top of each Codex session file: Stamp is the size and write time it was read at, Final a
    /// definitive discard (a subagent's session). A Skip that is not final (a header read while being written) and a
    /// file without its first request yet are read again once the stamp changes.
    /// </summary>
    private static readonly Dictionary<string, (string? Id, string? Cwd, string? Title, bool Skip, bool Final, long Stamp)> CodexCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly object CacheSync = new();

    internal static string[]? AppSessionRootsForTests { get; set; }

    private static IEnumerable<DirectoryInfo> AppSessionRoots()
    {
        if (AppSessionRootsForTests is { } custom) return custom.Where(Directory.Exists).Select(d => new DirectoryInfo(d));
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var candidates = new List<string> { Path.Combine(roaming, "Claude", "claude-code-sessions") };
        foreach (var (parent, pattern, rest) in new[] { (Path.Combine(local, "Claude-Data"), "claude_*", "claude-code-sessions"), (Path.Combine(local, "Packages"), "Claude_*", Path.Combine("LocalCache", "Roaming", "Claude", "claude-code-sessions")) })
            try { if (Directory.Exists(parent)) candidates.AddRange(Directory.EnumerateDirectories(parent, pattern).Select(d => Path.Combine(d, rest))); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return candidates.Where(Directory.Exists).Select(d => new DirectoryInfo(d));
    }

    private static List<FileInfo> AppSessionFiles()
    {
        var files = new List<FileInfo>();
        foreach (var root in AppSessionRoots())
            try { files.AddRange(root.EnumerateFiles("local_*.json", SearchOption.AllDirectories)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return files;
    }

    private static AppSession? ReadAppSession(FileInfo file)
    {
        var stamp = file.LastWriteTimeUtc.Ticks ^ file.Length;
        lock (CacheSync) if (AppCache.TryGetValue(file.FullName, out var hit) && hit.Stamp == stamp) return hit.Session;
        AppSession? session = null;
        try
        {
            using var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var doc = JsonDocument.Parse(stream);
            var root = doc.RootElement;
            string? Text(string name) => root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            var prior = new List<string>();
            if (root.TryGetProperty("priorCliSessionIds", out var ids))
            {
                if (ids.ValueKind == JsonValueKind.Array) prior.AddRange(ids.EnumerateArray().Where(i => i.ValueKind == JsonValueKind.String).Select(i => i.GetString()!));
                else if (ids.ValueKind == JsonValueKind.String) prior.Add(ids.GetString()!);
            }
            var when = root.TryGetProperty("lastActivityAt", out var at) && at.ValueKind == JsonValueKind.Number && at.TryGetInt64(out var ms)
                ? DateTimeOffset.FromUnixTimeMilliseconds(ms).LocalDateTime : file.LastWriteTime;
            if (Text("cliSessionId") is { Length: > 0 } current && Text("cwd") is { Length: > 0 } cwd)
                session = new(Text("title") ?? "", cwd, current, [.. prior], root.TryGetProperty("isArchived", out var gone) && gone.ValueKind == JsonValueKind.True, when, Text("sessionId"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or ArgumentOutOfRangeException) { return null; }   // being written (or a date out of range): next time
        lock (CacheSync) AppCache[file.FullName] = (stamp, session);
        return session;
    }

    private static Dictionary<string, FileInfo> ClaudeFiles()
    {
        var files = new Dictionary<string, FileInfo>(StringComparer.OrdinalIgnoreCase);
        if (!Directory.Exists(ClaudeProjects)) return files;
        foreach (var folder in new DirectoryInfo(ClaudeProjects).EnumerateDirectories().Where(d => !d.Name.Contains("claude-spares", StringComparison.OrdinalIgnoreCase)))
            try { foreach (var file in folder.EnumerateFiles("*.jsonl")) files[Path.GetFileNameWithoutExtension(file.Name)] = file; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return files;
    }

    /// <summary>Changes whenever a conversation is created, renamed, archived or written to (mtime or length): invalidates index caches.</summary>
    public static string ClaudeStamp()
    {
        try { return $"{ClaudeWalk()}:{AppSidebar.Stamp("claude")}"; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return ""; }
    }

    /// <summary>The part of the stamp that walks every conversation file of Claude Code and of the Claude app.</summary>
    private static string ClaudeWalk()
    {
        long count = 0, newest = 0, hash = 0;
        foreach (var file in ClaudeFiles().Values.Concat(AppSessionFiles()))
        {
            count++;
            var ticks = file.LastWriteTimeUtc.Ticks;
            newest = Math.Max(newest, ticks);
            hash ^= unchecked((file.FullName.GetHashCode(StringComparison.OrdinalIgnoreCase) * 397L) ^ ticks ^ (file.Length * 0x9E3779B1L));
        }
        return $"{count}:{newest}:{hash}";
    }

    public static string CodexStamp()
    {
        try
        {
            var root = Path.Combine(CodexChat.Home, "sessions");
            return Directory.Exists(root) ? $"{CodexWalk(root)}:{CodexLoose()}" : "";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return ""; }
    }

    private static string CodexWalk(string root)
    {
        long count = 0, newest = 0, hash = 0;
        foreach (var file in new DirectoryInfo(root).EnumerateFiles("rollout-*.jsonl", SearchOption.AllDirectories))
        {
            count++;
            var ticks = file.LastWriteTimeUtc.Ticks;
            newest = Math.Max(newest, ticks);
            // Include per-file length + ticks so a growing file with unchanged max folder mtime invalidates the index.
            hash ^= unchecked((file.FullName.GetHashCode(StringComparison.OrdinalIgnoreCase) * 397L) ^ ticks ^ (file.Length * 0x9E3779B1L));
        }
        return $"{count}:{newest}:{hash}";
    }

    /// <summary>What is read with one look each (the names' file and the app's own arrangement): never kept.</summary>
    private static string CodexLoose()
    {
        var index = new FileInfo(Path.Combine(CodexChat.Home, "session_index.jsonl"));
        return $"{(index.Exists ? index.LastWriteTimeUtc.Ticks ^ index.Length : 0)}:{AppSidebar.Stamp("codex")}";
    }

    /// <summary>
    /// The same stamps for the look of every two seconds: the walk of every conversation file is kept while
    /// Windows reports nothing new under those folders (see <see cref="FolderWatch"/>), and done again at least every
    /// ten seconds. <paramref name="fresh"/> walks now (a change made by this window).
    /// </summary>
    internal static string ClaudeStampWatched(bool fresh = false)
    {
        try
        {
            var roots = new List<string> { ClaudeProjects };
            roots.AddRange(AppSessionRoots().Select(r => r.FullName));
            return $"{FolderWatch.Walked("claude", roots, ClaudeWalk, fresh)}:{AppSidebar.Stamp("claude")}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return ""; }
    }

    internal static string CodexStampWatched(bool fresh = false)
    {
        try
        {
            var root = Path.Combine(CodexChat.Home, "sessions");
            return Directory.Exists(root) ? $"{FolderWatch.Walked("codex", [root], () => CodexWalk(root), fresh)}:{CodexLoose()}" : "";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return ""; }
    }

    private static readonly Dictionary<string, (long Length, long Ticks, bool Working)> WorkingCache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// A
    /// conversation is working when its file was written in the last seconds OR its last turn is still open — Claude:
    /// the last assistant record stopped for a tool (or the last record is the user's prompt/tool result), with no
    /// "stop_hook_summary"/"turn_duration" after it; Codex: the last turn event is "task_started". A long tool call
    /// writes nothing for minutes, which the write-time rule alone missed. Quiet for over an hour = not working (a
    /// window closed mid-turn). Only the file's tail is read, once per size and write time.
    /// </summary>
    public static bool Working(string file, bool claude, TimeSpan recent)
    {
        try
        {
            var info = new FileInfo(file);
            if (!info.Exists) return false;
            var age = DateTime.Now - info.LastWriteTime;
            if (age < recent) return true;
            if (age > TimeSpan.FromHours(1)) return false;
            lock (WorkingCache)
                if (WorkingCache.TryGetValue(file, out var hit) && hit.Length == info.Length && hit.Ticks == info.LastWriteTimeUtc.Ticks) return hit.Working;
            bool? status = null;
            foreach (var window in new[] { 128 * 1024, 512 * 1024, 2 * 1024 * 1024 })
            {
                status = OpenTurnStatus(TailLines(file, window), claude);
                if (status is not null || info.Length <= window) break;
            }
            var working = status == true;
            lock (WorkingCache)
            {
                if (WorkingCache.Count > 400) WorkingCache.Clear();
                WorkingCache[file] = (info.Length, info.LastWriteTimeUtc.Ticks, working);
            }
            return working;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return false; }
    }

    private static List<string> TailLines(string file, int bytes)
    {
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var start = Math.Max(0, stream.Length - bytes);
        stream.Seek(start, SeekOrigin.Begin);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        var lines = reader.ReadToEnd().Split('\n').ToList();
        if (start > 0 && lines.Count > 0) lines.RemoveAt(0);   // the first one is cut in the middle
        return lines;
    }

    internal static bool OpenTurn(IReadOnlyList<string> lines, bool claude) => OpenTurnStatus(lines, claude) == true;

    internal static bool? OpenTurnStatus(IReadOnlyList<string> lines, bool claude)
    {
        for (var i = lines.Count - 1; i >= 0; i--)
        {
            var line = lines[i].Trim();
            if (line.Length == 0 || line[0] != '{') continue;
            try
            {
                using var doc = JsonDocument.Parse(line);
                var root = doc.RootElement;
                var type = root.TryGetProperty("type", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null;
                if (!claude)
                {
                    if (type != "event_msg" || !root.TryGetProperty("payload", out var payload) || payload.ValueKind != JsonValueKind.Object) continue;
                    var kind = payload.TryGetProperty("type", out var k) && k.ValueKind == JsonValueKind.String ? k.GetString() : null;
                    if (kind == "task_started") return true;
                    if (kind is "task_complete" or "turn_aborted") return false;
                    continue;
                }
                switch (type)
                {
                    case "system":
                        var sub = root.TryGetProperty("subtype", out var s) && s.ValueKind == JsonValueKind.String ? s.GetString() : null;
                        if (sub is "stop_hook_summary" or "turn_duration") return false;
                        continue;
                    case "assistant":
                        if (!root.TryGetProperty("message", out var message) || message.ValueKind != JsonValueKind.Object) continue;
                        var stop = message.TryGetProperty("stop_reason", out var r) && r.ValueKind == JsonValueKind.String ? r.GetString() : null;
                        return stop is null or "tool_use" or "pause_turn";
                    case "user":
                        if (root.TryGetProperty("isMeta", out var meta) && meta.ValueKind == JsonValueKind.True) continue;
                        // "[Request interrupted by user]" closes the turn.
                        return !line.Contains("[Request interrupted", StringComparison.Ordinal);
                    default:
                        continue;
                }
            }
            catch (JsonException) { }
        }
        return null;
    }

    /// <summary>
    /// The file a conversation is being written to now. The app moves a long conversation on to a new session file:
    /// given any of its files, this answers the current one (id and path); null when nothing is known about it.
    /// </summary>
    public static (string Id, string File)? ClaudeCurrent(string id)
    {
        try
        {
            var files = ClaudeFiles();
            foreach (var meta in AppSessionFiles())
                if (ReadAppSession(meta) is { } app && (app.Current.Equals(id, StringComparison.OrdinalIgnoreCase) || app.Prior.Contains(id, StringComparer.OrdinalIgnoreCase)))
                    return files.TryGetValue(app.Current, out var now) ? (app.Current, now.FullName) : files.TryGetValue(id, out var same) ? (id, same.FullName) : null;
            return files.TryGetValue(id, out var file) ? (id, file.FullName) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Every file of a Claude conversation: the current one and those the app moved on from.</summary>
    public static List<string> ClaudeFilesOf(string id)
    {
        var result = new List<string>();
        try
        {
            var files = ClaudeFiles();
            var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { id };
            foreach (var meta in AppSessionFiles())
                if (ReadAppSession(meta) is { } app && (app.Current.Equals(id, StringComparison.OrdinalIgnoreCase) || app.Prior.Contains(id, StringComparer.OrdinalIgnoreCase)))
                { ids.Add(app.Current); ids.UnionWith(app.Prior); }
            foreach (var each in ids) if (files.TryGetValue(each, out var file)) result.Add(file.FullName);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return result;
    }

    /// <summary>The allowed root folders for a conversation kind.</summary>
    internal static string[] ConversationRoots(string kind) => kind switch
    {
        "claude" => [ClaudeProjects],
        "codex" => [Path.Combine(CodexChat.Home, "sessions"), Path.Combine(CodexChat.Home, "archived_sessions")],
        "mesa" => [Mesa.DefaultFolder],
        _ => [],
    };

    /// <summary>
    /// Verifies that <paramref name="candidateSessionId"/> actually belongs to conversation <paramref name="id"/>
    /// via the Claude app's continuation metadata, never trusting an arbitrary unrelated UUID.
    /// </summary>
    internal static bool IsClaudeContinuation(string id, string candidateSessionId)
    {
        if (string.Equals(id, candidateSessionId, StringComparison.OrdinalIgnoreCase)) return true;
        try
        {
            foreach (var meta in AppSessionFiles())
            {
                if (ReadAppSession(meta) is not { } app) continue;
                var hasId = app.Current.Equals(id, StringComparison.OrdinalIgnoreCase) || app.Prior.Contains(id, StringComparer.OrdinalIgnoreCase);
                var hasCandidate = app.Current.Equals(candidateSessionId, StringComparison.OrdinalIgnoreCase) || app.Prior.Contains(candidateSessionId, StringComparer.OrdinalIgnoreCase);
                if (hasId && hasCandidate) return true;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return false;
    }

    /// <summary>
    /// "Bifurcar": a copy of a conversation that goes on apart from it. The session file is copied next
    /// to the original under a new id (every mention of the old id in it becomes the new one); the original is not
    /// touched. Returns the new id and file, or null when the file could not be read or written.
    /// </summary>
    public static (string Id, string File)? Fork(string kind, string id, string? known)
    {
        if (!Guid.TryParse(id, out _)) return null;
        var source = kind == "claude" ? ClaudeCurrent(id) is { } now ? now.File : known
            : kind == "codex" ? CodexFile(id) ?? known : null;
        return source is null ? null : ForkFrom(kind, id, source);
    }

    /// <summary>
    /// "Bifurcar" from a file already resolved and validated by the caller: validates canonical root,
    /// reparse-free handle, expected FileIdentity and verified session linkage before copying with CreateNew.
    /// </summary>
    public static (string Id, string File)? ForkFrom(string kind, string id, string resolvedFile, DiskCleanup.FileIdentity? expectedId = null, string[]? rootsOverride = null)
    {
        if (!Guid.TryParse(id, out _) || !IsConversationFile(resolvedFile) && rootsOverride is null) return null;
        var roots = rootsOverride ?? ConversationRoots(kind);
        if (roots.Length == 0) return null;
        var (ok, text, _, canonical) = DiskCleanup.ReadFileByValidatedHandle(resolvedFile, roots, expectedId);
        if (!ok || text is null || canonical is null) return null;
        if (ForkOldId(kind, id, canonical) is not { } oldId) return null;
        var newId = Guid.NewGuid().ToString();
        var parent = Path.GetDirectoryName(canonical)!;
        if (DiskCleanup.LinkOnTheWay(parent)) return null;
        var target = Path.Combine(parent, Path.GetFileName(canonical).Replace(oldId, newId, StringComparison.OrdinalIgnoreCase));
        return WriteForkCreateNew(canonical, target, text, oldId, newId) ? (newId, target) : null;
    }

    /// <summary>
    /// The id to replace when forking <paramref name="file"/>: <paramref name="id"/> when the file is named
    /// by it; for Claude, another session UUID only when verified as a continuation of <paramref name="id"/>. Null otherwise.
    /// </summary>
    internal static string? ForkOldId(string kind, string id, string file)
    {
        var stem = Path.GetFileNameWithoutExtension(file);
        if (kind == "codex")
            return stem.StartsWith("rollout-", StringComparison.OrdinalIgnoreCase) && stem.EndsWith("-" + id, StringComparison.OrdinalIgnoreCase) ? id : null;
        if (kind == "claude")
        {
            if (stem.Equals(id, StringComparison.OrdinalIgnoreCase)) return id;
            return Guid.TryParse(stem, out _) && IsClaudeContinuation(id, stem) ? stem : null;
        }
        return stem.EndsWith(id, StringComparison.OrdinalIgnoreCase) ? id : null;
    }

    /// <summary>The copy itself: <paramref name="source"/> to <paramref name="target"/> with <paramref name="oldId"/> replaced, using FileMode.CreateNew.</summary>
    internal static bool ForkFile(string source, string oldId, string newId, string target, DiskCleanup.FileIdentity? expectedId = null, string[]? roots = null)
    {
        if (string.Equals(source, target, StringComparison.OrdinalIgnoreCase)) return false;
        var (ok, text, _, canonical) = DiskCleanup.ReadFileByValidatedHandle(source, roots ?? [], expectedId);
        if (!ok || text is null || canonical is null) return false;
        var targetDir = Path.GetDirectoryName(Path.GetFullPath(target));
        if (string.IsNullOrEmpty(targetDir) || DiskCleanup.LinkOnTheWay(targetDir)) return false;
        return WriteForkCreateNew(canonical, target, text, oldId, newId);
    }

    private static bool WriteForkCreateNew(string canonicalSource, string target, string text, string oldId, string newId)
    {
        if (string.Equals(canonicalSource, Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase)) return false;
        if (!text.Contains(oldId, StringComparison.OrdinalIgnoreCase)) return false;
        try
        {
            var payload = new UTF8Encoding(false).GetBytes(text.Replace(oldId, newId, StringComparison.OrdinalIgnoreCase));
            // FileMode.CreateNew guarantees collision never overwrites an existing file.
            using var dst = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            dst.Write(payload, 0, payload.Length);
            dst.Flush(flushToDisk: true);
            try { File.SetLastWriteTime(target, DateTime.Now); } catch (IOException) { }
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    public static string? CodexFile(string id)
    {
        try
        {
            var root = Path.Combine(CodexChat.Home, "sessions");
            return Directory.Exists(root) ? Directory.EnumerateFiles(root, "rollout-*" + id + ".jsonl", SearchOption.AllDirectories).FirstOrDefault() : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    public static List<ChatSessionInfo> Claude(int max = 40) => [.. ClaudeIndex(Math.Max(max, 140) * 3).Take(max)];

    /// <summary>
    /// Full Claude conversation index across all app sessions and recent loose transcripts:
    /// visual lists apply the display limit separately, so follow-up lookup keeps older conversations by session or AppId.
    /// </summary>
    public static List<ChatSessionInfo> ClaudeIndex(int looseCap = 420)
    {
        var list = new List<ChatSessionInfo>();
        try
        {
            var files = ClaudeFiles();
            // 1. The app's conversations, under the app's names; the archived ones and every continuation file are
            //    taken out of what is left.
            var owned = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var meta in AppSessionFiles())
            {
                if (ReadAppSession(meta) is not { } app) continue;
                owned.Add(app.Current);
                foreach (var id in app.Prior) owned.Add(id);
                if (app.Archived || !Directory.Exists(app.Cwd)) continue;
                var id2 = app.Current;
                if (!files.TryGetValue(id2, out var file))
                {
                    // Not written yet (or cleared): the newest of its earlier files, if any.
                    file = app.Prior.Select(p => files.GetValueOrDefault(p)).Where(f => f is not null).OrderByDescending(f => f!.LastWriteTimeUtc).FirstOrDefault();
                    if (file is null) continue;
                    id2 = Path.GetFileNameWithoutExtension(file.Name);
                }
                var title = Clean(app.Title);
                if (title.Length == 0) title = LooseTitle(file).Title is { } found ? Clean(found) : "";
                if (title.Length == 0) title = "Conversa";
                list.Add(new(id2, title, app.Cwd, file.FullName, file.LastWriteTime > app.When ? file.LastWriteTime : app.When, app.LocalId));
            }
            // 2. What the app does not know: conversations of the terminal, of the Central itself, of other tools.
            foreach (var file in files.Values.Where(f => !owned.Contains(Path.GetFileNameWithoutExtension(f.Name))).OrderByDescending(f => f.LastWriteTimeUtc).Take(looseCap))
            {
                if (file.Length < 200) continue;
                var (cwd, title) = LooseTitle(file);
                if (cwd is null || title is null || !Directory.Exists(cwd)) continue;
                title = Clean(title);
                if (title.Length == 0) continue;
                list.Add(new(Path.GetFileNameWithoutExtension(file.Name), title, cwd, file.FullName, file.LastWriteTime));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return [.. list.OrderByDescending(s => s.When)];
    }

    private static (string? Cwd, string? Title) LooseTitle(FileInfo file)
    {
        var stamp = file.LastWriteTimeUtc.Ticks ^ file.Length;
        lock (CacheSync) if (LooseCache.TryGetValue(file.FullName, out var hit) && hit.Stamp == stamp) return (hit.Cwd, hit.Title);
        string? cwd, title;
        try
        {
            var tail = Tail(file.FullName, 400_000);
            cwd = Last(tail, "cwd");
            title = Last(tail, "customTitle") ?? Last(tail, "aiTitle") ?? Last(tail, "lastPrompt") ?? Last(tail, "summary");
            if (cwd is null || title is null)
            {
                var head = Head(file.FullName, 200_000);
                cwd ??= Last(head, "cwd");
                title ??= Last(head, "customTitle") ?? Last(head, "lastPrompt") ??
                    (Regex.Match(head, "\"role\":\"user\",\"content\":\"((?:[^\"\\\\]|\\\\.){1,300})") is { Success: true } m ? Unescape(m.Groups[1].Value) : null);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return (null, null); }
        lock (CacheSync) LooseCache[file.FullName] = (stamp, cwd, title);
        return (cwd, title);
    }

    /// <summary>The names the Codex app gives its conversations (session_index.jsonl: one line per rename, the last wins).</summary>
    private static (long Stamp, Dictionary<string, string> Names) _codexNames = (0, new());

    private static Dictionary<string, string> CodexNames()
    {
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var path = Path.Combine(CodexChat.Home, "session_index.jsonl");
            if (!File.Exists(path)) return names;
            // Read again only when the app has written to it (a new name).
            var info = new FileInfo(path);
            var stamp = info.LastWriteTimeUtc.Ticks ^ info.Length;
            lock (CacheSync) if (_codexNames.Stamp == stamp) return _codexNames.Names;
            names = CodexNamesFrom(path);
            lock (CacheSync) _codexNames = (stamp, names);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return names;
    }

    private static Dictionary<string, string> CodexNamesFrom(string path)
    {
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var line in ReadLines(path))
            {
                if (line.Length < 20 || line.Length > 4000) continue;
                try
                {
                    using var doc = JsonDocument.Parse(line);
                    if (doc.RootElement.TryGetProperty("id", out var id) && id.GetString() is { Length: > 0 } key &&
                        doc.RootElement.TryGetProperty("thread_name", out var name) && name.GetString() is { Length: > 0 } value) names[key] = value;
                }
                catch (Exception ex) when (ex is JsonException or InvalidOperationException) { }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return names;
    }

    public static List<ChatSessionInfo> Codex(int max = 40)
    {
        var list = new List<ChatSessionInfo>();
        try
        {
            var root = Path.Combine(CodexChat.Home, "sessions");
            if (!Directory.Exists(root)) return list;
            var files = new DirectoryInfo(root).EnumerateFiles("rollout-*.jsonl", SearchOption.AllDirectories).OrderByDescending(f => f.LastWriteTimeUtc).Take(max * 6);
            var names = CodexNames();
            // Scripts that call Codex with the same request every time would fill the list: one line per request, the newest.
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            // The first request sits near the top of the file. Old or automated sessions without one are given up
            // on early, and the whole listing has a time limit: a long history must not hold the sidebar back.
            var clock = Stopwatch.StartNew();
            foreach (var file in files)
            {
                if (list.Count >= max || clock.ElapsedMilliseconds > 5000) break;
                (string? Id, string? Cwd, string? Title, bool Skip, bool Final, long Stamp) head;
                bool known;
                var stamp = CodexStampOf(file);
                lock (CacheSync) known = CodexCache.TryGetValue(file.FullName, out head);
                // The top of a file never changes once it has its first request; anything less is read again when the
                // file has changed.
                if (CodexHeadNeedsRead(known, head.Skip, head.Final, head.Title is not null, head.Stamp, stamp))
                {
                    var read = CodexHead(file.FullName);
                    head = (read.Id, read.Cwd, read.Title, read.Skip, read.Final, stamp);
                    lock (CacheSync) CodexCache[file.FullName] = head;
                }
                if (head.Id is null || head.Cwd is null || head.Skip || !Directory.Exists(head.Cwd)) continue;
                // The app's own name when it gave one; "Guardian review" is its automatic approval reviewer, not a conversation.
                var title = names.TryGetValue(head.Id, out var named) ? named : head.Title;
                if (title is null || title.Equals("Guardian review", StringComparison.OrdinalIgnoreCase)) continue;
                title = Clean(title);
                // A name given in the Central (a forked copy, a rename) makes it a conversation of its own, not a repeat.
                var own = CentralLibrary.TitleOf("codex", head.Id);
                if (title.Length > 0 && seen.Add(own ?? title)) list.Add(new(head.Id, title, head.Cwd, file.FullName, file.LastWriteTime));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return list;
    }

    /// <summary>Size and write time of a session file together (either one changing means it was written to).</summary>
    private static long CodexStampOf(FileInfo file)
    {
        try { return file.LastWriteTimeUtc.Ticks ^ (file.Length * 0x9E3779B1L); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return 0; }
    }

    /// <summary>
    /// Whether a Codex session's cached top must be read (again): not known yet; a tentative discard or a
    /// file still without its first request whose size or write time changed since. A definitive discard and a file
    /// with its first request are kept.
    /// </summary>
    internal static bool CodexHeadNeedsRead(bool known, bool skip, bool final, bool hasTitle, long cachedStamp, long stamp) =>
        !known || (!final && (skip || !hasTitle) && cachedStamp != stamp);

    private static (string? Id, string? Cwd, string? Title, bool Skip, bool Final) CodexHead(string path)
    {
        string? id = null, cwd = null, title = null;
        var subagent = false;
        var count = 0;
        try
        {
            foreach (var line in ReadLines(path))
            {
                if (++count > 160 || line.Length > 4_000_000) break;
                if (count == 1)
                {
                    try
                    {
                        using var doc = JsonDocument.Parse(line);
                        var p = doc.RootElement.GetProperty("payload");
                        id = p.TryGetProperty("id", out var i) ? i.GetString() : null;
                        cwd = p.TryGetProperty("cwd", out var c) ? c.GetString() : null;
                        subagent = p.TryGetProperty("source", out var s) && s.ValueKind == JsonValueKind.Object;
                    }
                    catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException) { }
                    if (id is null || cwd is null || subagent) break;
                    continue;
                }
                if (CodexMessage(line) is { Role: "user" } message) { title = message.Text; break; }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        // A subagent's session is left out for good; a header without id or folder may be one still being written.
        return (id, cwd, title, subagent || id is null || cwd is null, subagent);
    }

    /// <summary>The end of a Claude Code conversation, reduced to what the page draws (no image data, clipped outputs).</summary>
    public static (List<string> Lines, bool Truncated) ClaudeHistory(string file, int keep = 160)
    {
        const int span = 16_000_000;
        var lines = new List<string>();
        var truncated = false;
        try
        {
            var length = new FileInfo(file).Length;
            truncated = length > span;
            foreach (var line in Tail(file, span).Split('\n'))
            {
                if (line.Length < 20 || line[0] != '{') continue;
                if (!line.Contains("\"type\":\"user\"", StringComparison.Ordinal) && !line.Contains("\"type\":\"assistant\"", StringComparison.Ordinal)) continue;
                if (Reduce(line) is { } reduced) lines.Add(reduced);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        if (lines.Count > keep) { lines.RemoveRange(0, lines.Count - keep); truncated = true; }
        return (lines, truncated);
    }

    internal static string? Reduce(string line)
    {
        try
        {
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            var type = root.TryGetProperty("type", out var t) ? t.GetString() : null;
            if (type is not ("user" or "assistant") || !root.TryGetProperty("message", out var message) || message.ValueKind != JsonValueKind.Object) return null;
            if (root.TryGetProperty("isSidechain", out var side) && side.ValueKind == JsonValueKind.True) return null;
            using var stream = new MemoryStream();
            using (var w = new Utf8JsonWriter(stream))
            {
                w.WriteStartObject();
                w.WriteString("type", type);
                if (root.TryGetProperty("isMeta", out var meta) && meta.ValueKind == JsonValueKind.True) w.WriteBoolean("isMeta", true);
                if (root.TryGetProperty("isCompactSummary", out var compact) && compact.ValueKind == JsonValueKind.True) w.WriteBoolean("isCompactSummary", true);
                w.WriteStartObject("message");
                if (message.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String) w.WriteString("id", id.GetString());
                // The model and the input figures: a reopened conversation shows how full its context is.
                if (type == "assistant" && message.TryGetProperty("model", out var model) && model.ValueKind == JsonValueKind.String &&
                    message.TryGetProperty("usage", out var usage) && usage.ValueKind == JsonValueKind.Object)
                {
                    w.WriteString("model", model.GetString());
                    w.WriteStartObject("usage");
                    foreach (var field in new[] { "input_tokens", "cache_read_input_tokens", "cache_creation_input_tokens" })
                        if (usage.TryGetProperty(field, out var n) && n.TryGetInt64(out var v)) w.WriteNumber(field, v);
                    w.WriteEndObject();
                }
                if (!message.TryGetProperty("content", out var content)) return null;
                if (content.ValueKind == JsonValueKind.String) w.WriteString("content", Clip(content.GetString()!, 20_000));
                else if (content.ValueKind == JsonValueKind.Array)
                {
                    w.WriteStartArray("content");
                    foreach (var block in content.EnumerateArray())
                    {
                        var kind = block.TryGetProperty("type", out var k) ? k.GetString() : null;
                        switch (kind)
                        {
                            case "text":
                                w.WriteStartObject(); w.WriteString("type", "text"); w.WriteString("text", Clip(block.TryGetProperty("text", out var text) ? text.GetString() ?? "" : "", 40_000)); w.WriteEndObject();
                                break;
                            case "image":
                                w.WriteStartObject(); w.WriteString("type", "image"); w.WriteEndObject();
                                break;
                            case "tool_use":
                                w.WriteStartObject(); w.WriteString("type", "tool_use");
                                w.WriteString("id", block.TryGetProperty("id", out var uid) ? uid.GetString() : "");
                                w.WriteString("name", block.TryGetProperty("name", out var name) ? name.GetString() : "");
                                w.WritePropertyName("input");
                                var tool = name.ValueKind == JsonValueKind.String ? name.GetString() : null;
                                if (block.TryGetProperty("input", out var input)) ReduceClaudeInput(w, tool, input);
                                else { w.WriteStartObject(); w.WriteEndObject(); }
                                w.WriteEndObject();
                                break;
                            case "tool_result":
                                w.WriteStartObject(); w.WriteString("type", "tool_result");
                                w.WriteString("tool_use_id", block.TryGetProperty("tool_use_id", out var rid) ? rid.GetString() : "");
                                if (block.TryGetProperty("is_error", out var bad) && bad.ValueKind == JsonValueKind.True) w.WriteBoolean("is_error", true);
                                if ((root.TryGetProperty("toolUseResult", out var result) || root.TryGetProperty("tool_use_result", out result)) &&
                                    ResponseFile.Text(result, "type") is "create" or "update")
                                    w.WriteString("fileResult", result.GetProperty("type").GetString());
                                w.WriteString("content", Clip(ResultText(block), 3000));
                                w.WriteEndObject();
                                break;
                        }
                    }
                    w.WriteEndArray();
                }
                else return null;
                w.WriteEndObject();
                w.WriteEndObject();
            }
            return Encoding.UTF8.GetString(stream.ToArray());
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { return null; }
    }

    private static void ReduceClaudeInput(Utf8JsonWriter writer, string? tool, JsonElement input)
    {
        bool change = tool is "Write" or "Edit" or "MultiEdit" or "NotebookEdit" ||
            (tool?.EndsWith("SendUserFile", StringComparison.OrdinalIgnoreCase) ?? false);
        var raw = input.GetRawText();
        if (raw.Length <= (change ? 48_000 : 6000)) { input.WriteTo(writer); return; }
        writer.WriteStartObject();
        if (change)
        {
            foreach (var key in new[] { "file_path", "notebook_path", "path" })
                if (ResponseFile.Text(input, key) is { Length: <= 2048 } path) writer.WriteString(key, path);
            writer.WriteBoolean("qdChangesClipped", true);
        }
        else writer.WriteString("resumo", Clip(raw, 600));
        writer.WriteEndObject();
    }

    private static string ResultText(JsonElement block)
    {
        if (!block.TryGetProperty("content", out var content)) return "";
        if (content.ValueKind == JsonValueKind.String) return content.GetString() ?? "";
        if (content.ValueKind != JsonValueKind.Array) return "";
        var text = new StringBuilder();
        foreach (var part in content.EnumerateArray())
            if (part.TryGetProperty("type", out var k) && k.GetString() == "text" && part.TryGetProperty("text", out var t)) text.AppendLine(t.GetString());
            else if (part.TryGetProperty("type", out var i) && i.GetString() == "image") text.AppendLine("[imagem]");
        return text.ToString().TrimEnd();
    }

    internal sealed record CodexHistoryLine(string Role, string Text, CodexSavedChange[]? Changes = null, bool Clipped = false);
    internal sealed record CodexSavedChange(string Path, string Kind, string? Diff, bool Content, bool Clipped);

    /// <summary>Recent Codex speech and persisted patch events in log order.</summary>
    public static (List<CodexHistoryLine> Turns, bool Truncated) CodexHistory(string file, int keep = 120)
    {
        var turns = new Queue<CodexHistoryLine>();
        bool truncated = false;
        int size = 0;
        CodexHistoryLine? context = null;
        static int TextSize(CodexHistoryLine row) => row.Text.Length + (row.Changes?.Sum(change => change.Path.Length + (change.Diff?.Length ?? 0)) ?? 0);
        try
        {
            foreach (var line in ReadLines(file))
            {
                if (line.Length >= 8_000_000) continue;
                if (CodexContext(line) is { } reading) { context = reading; continue; }
                var item = CodexMessage(line) is { } message ? new CodexHistoryLine(message.Role, Clip(message.Text, 40_000)) : CodexChanges(line);
                if (item is null) continue;
                turns.Enqueue(item);
                size += TextSize(item);
                while (turns.Count > keep || size > 6_000_000)
                {
                    size -= TextSize(turns.Dequeue());
                    truncated = true;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        // The last reading only (a long conversation has hundreds), after the turns: the reopened page shows it.
        if (context is not null) turns.Enqueue(context);
        return ([.. turns], truncated);
    }

    /// <summary>A Codex token reading ("used/window", as the context bar shows it live), or null.</summary>
    internal static CodexHistoryLine? CodexContext(string line)
    {
        if (!line.Contains("\"token_count\"", StringComparison.Ordinal) || !line.Contains("\"event_msg\"", StringComparison.Ordinal)) return null;
        try
        {
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            if (ResponseFile.Text(root, "type") != "event_msg" || !root.TryGetProperty("payload", out var payload) ||
                ResponseFile.Text(payload, "type") != "token_count" || !payload.TryGetProperty("info", out var info) || info.ValueKind != JsonValueKind.Object ||
                !info.TryGetProperty("last_token_usage", out var last) || !last.TryGetProperty("total_tokens", out var used) ||
                !info.TryGetProperty("model_context_window", out var window) ||
                !used.TryGetInt64(out var u) || !window.TryGetInt64(out var w) || u < 0 || w <= 0) return null;
            return new("context", u + "/" + w);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { return null; }
    }

    internal static CodexHistoryLine? CodexChanges(string line)
    {
        if (!line.Contains("\"event_msg\"", StringComparison.Ordinal) ||
            (!line.Contains("\"patch_apply_end\"", StringComparison.Ordinal) && !line.Contains("\"turn_diff\"", StringComparison.Ordinal))) return null;
        try
        {
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            if (ResponseFile.Text(root, "type") != "event_msg" || !root.TryGetProperty("payload", out var payload)) return null;
            switch (ResponseFile.Text(payload, "type"))
            {
                case "turn_diff":
                    var diff = ResponseFile.Text(payload, "unified_diff") ?? ResponseFile.Text(payload, "diff");
                    return diff is { Length: > 0 } ? new("diff", diff[..Math.Min(384_000, diff.Length)], Clipped: diff.Length > 384_000) : null;
                case "patch_apply_end":
                    if (!payload.TryGetProperty("success", out var success) || success.ValueKind != JsonValueKind.True ||
                        !payload.TryGetProperty("changes", out var changes) || changes.ValueKind != JsonValueKind.Object) return null;
                    var files = new List<CodexSavedChange>();
                    int remaining = 96_000;
                    foreach (var entry in changes.EnumerateObject().Take(128))
                    {
                        if (entry.Name.Length > 2048) continue;
                        var change = entry.Value;
                        var kind = ResponseFile.Text(change, "type");
                        if (kind is null && change.ValueKind == JsonValueKind.Object)
                        {
                            var variant = change.EnumerateObject().FirstOrDefault();
                            if (variant.Value.ValueKind != JsonValueKind.Object) continue;
                            kind = variant.Name.ToLowerInvariant();
                            change = variant.Value;
                        }
                        if (kind is not ("add" or "update" or "delete")) continue;
                        var path = ResponseFile.Text(change, "move_path") ?? entry.Name;
                        if (path.Length > 2048) continue;
                        var body = kind == "update" ? ResponseFile.Text(change, "unified_diff") : ResponseFile.Text(change, "content");
                        body ??= ResponseFile.Text(change, "diff");
                        var size = Math.Min(body?.Length ?? 0, Math.Min(48_000, remaining));
                        files.Add(new(path, kind, body is null ? null : body[..size], kind != "update" && ResponseFile.Text(change, "content") is not null,
                            (body?.Length ?? 0) > size));
                        remaining -= size;
                    }
                    return files.Count > 0 ? new("changes", "", [.. files]) : null;
                default: return null;
            }
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { return null; }
    }

    private static (string Role, string Text)? CodexMessage(string line)
    {
        if (!line.Contains("\"type\":\"event_msg\"", StringComparison.Ordinal)) return null;
        var user = line.Contains("\"type\":\"UserMessage\"", StringComparison.Ordinal) || line.Contains("\"type\":\"user_message\"", StringComparison.Ordinal);
        var agent = line.Contains("\"type\":\"AgentMessage\"", StringComparison.Ordinal) || line.Contains("\"type\":\"agent_message\"", StringComparison.Ordinal);
        if (!user && !agent) return null;
        try
        {
            using var doc = JsonDocument.Parse(line);
            var p = doc.RootElement.GetProperty("payload");
            var kind = p.GetProperty("type").GetString();
            if (kind is "user_message" or "agent_message")
                return p.TryGetProperty("message", out var m) && m.GetString() is { Length: > 0 } text ? (kind == "user_message" ? "user" : "assistant", text) : null;
            if (kind != "item_completed" || !p.TryGetProperty("item", out var item)) return null;
            var type = item.GetProperty("type").GetString();
            if (type is not ("UserMessage" or "AgentMessage") || !item.TryGetProperty("content", out var content)) return null;
            var all = new StringBuilder();
            foreach (var part in content.EnumerateArray())
                if (part.TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.String) all.Append(t.GetString());
            return all.Length > 0 ? (type == "UserMessage" ? "user" : "assistant", all.ToString()) : null;
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException) { return null; }
    }

    // ---------------------------------------------------------------- reading helpers

    private static IEnumerable<string> ReadLines(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        while (reader.ReadLine() is { } line) yield return line;
    }

    private static string Tail(string path, int bytes)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var start = Math.Max(0, stream.Length - bytes);
        stream.Seek(start, SeekOrigin.Begin);
        var buffer = new byte[stream.Length - start];
        stream.ReadExactly(buffer);
        var text = Encoding.UTF8.GetString(buffer);
        if (start == 0) return text;
        var cut = text.IndexOf('\n');
        return cut < 0 ? "" : text[(cut + 1)..];
    }

    private static string Head(string path, int bytes)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var buffer = new byte[Math.Min(bytes, stream.Length)];
        stream.ReadExactly(buffer);
        return Encoding.UTF8.GetString(buffer);
    }

    private static string? Last(string text, string field)
    {
        var key = "\"" + field + "\":\"";
        var at = text.LastIndexOf(key, StringComparison.Ordinal);
        if (at < 0) return null;
        var start = at + key.Length;
        var end = start;
        while (end < text.Length && text[end] != '"') end += text[end] == '\\' ? 2 : 1;
        return end >= text.Length ? null : Unescape(text[start..end]);
    }

    private static string? Unescape(string raw)
    {
        try { return JsonSerializer.Deserialize<string>("\"" + raw + "\""); }
        catch (JsonException) { return null; }
    }

    // Built once: the list cleans up to 140 titles each time it is drawn.
    private static readonly Regex CodexRequest = new("## My request for Codex:\\s*([\\s\\S]+)", RegexOptions.Compiled);
    private static readonly Regex Tags = new("<system-reminder>[\\s\\S]*?</system-reminder>|<[^>]{1,80}>", RegexOptions.Compiled);
    private static readonly Regex Spaces = new("\\s+", RegexOptions.Compiled);

    private static string Clean(string title)
    {
        // The Codex app wraps the request in a list of the files it mentions.
        if (CodexRequest.Match(title) is { Success: true } request) title = request.Groups[1].Value;
        title = Tags.Replace(title, " ");
        title = Spaces.Replace(title, " ").Trim();
        return title.Length > 90 ? title[..89] + "…" : title;
    }

    private static string Clip(string text, int max) => text.Length <= max ? text : text[..max] + $"\n… (+{text.Length - max} caracteres)";
}

/// <summary>
/// Checks conversation and approval handling, with no tool started and no real
/// conversation touched. Returns the names of the checks that failed (empty: all passed).
/// </summary>
internal static class CentralChatSelfTest
{
    internal static List<string> Run()
    {
        var failed = new List<string>();
        void Check(string name, Func<bool> ok)
        {
            try { if (!ok()) failed.Add(name); }
            catch (Exception ex) { failed.Add(name + " (" + ex.GetType().Name + ")"); }
        }
        var id = Guid.NewGuid().ToString();
        var other = Guid.NewGuid().ToString();
        // 2: the fork copies the file it was given, only a conversation file of the kind's own folders, and only linked continuations.
        Check("Bifurcar: Codex usa o id do nome do arquivo", () => ChatSessions.ForkOldId("codex", id, $@"C:\x\rollout-2026-11-25T10-00-00-{id}.jsonl") == id);
        Check("Bifurcar: Codex recusa arquivo de outro id", () => ChatSessions.ForkOldId("codex", id, $@"C:\x\rollout-{other}.jsonl") is null);
        Check("Bifurcar: Claude recusa UUID solto sem vínculo de continuação", () => ChatSessions.ForkOldId("claude", id, $@"C:\x\{other}.jsonl") is null);
        Check("Bifurcar: Claude segue o arquivo novo da conversa vinculada", () =>
        {
            var tmpApp = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "qd-fork-app-" + Guid.NewGuid().ToString("N")[..6])).FullName;
            File.WriteAllText(Path.Combine(tmpApp, "local_link.json"),
                JsonSerializer.Serialize(new { cliSessionId = other, priorCliSessionIds = new[] { id }, cwd = tmpApp }));
            ChatSessions.AppSessionRootsForTests = [tmpApp];
            try { return ChatSessions.ForkOldId("claude", id, $@"C:\x\{other}.jsonl") == other; }
            finally { ChatSessions.AppSessionRootsForTests = null; }
        });
        Check("Bifurcar: Claude recusa nome que não é id", () => ChatSessions.ForkOldId("claude", id, @"C:\x\notas.jsonl") is null);
        Check("Bifurcar: arquivo que não é conversa é recusado", () =>
            ChatSessions.ForkFrom("claude", id, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "win.ini")) is null
            && ChatSessions.ForkFrom("codex", id, Path.Combine(Path.GetTempPath(), id + ".jsonl")) is null
            && ChatSessions.ForkFrom("mesa", id, Path.Combine(Path.GetTempPath(), id + ".jsonl")) is null
            && ChatSessions.ForkFrom("claude", "../../x", @"C:\x.jsonl") is null);
        // 22: a header read while being written is read again when the file changes; a final discard is not.
        Check("Lista do Codex: arquivo novo é lido", () => ChatSessions.CodexHeadNeedsRead(false, false, false, false, 0, 1));
        Check("Lista do Codex: descarte provisório relido quando o arquivo muda", () => ChatSessions.CodexHeadNeedsRead(true, true, false, false, 1, 2));
        Check("Lista do Codex: descarte provisório não relido sem mudança", () => !ChatSessions.CodexHeadNeedsRead(true, true, false, false, 1, 1));
        Check("Lista do Codex: subagente fica fora para sempre", () => !ChatSessions.CodexHeadNeedsRead(true, true, true, false, 1, 2));
        Check("Lista do Codex: com o primeiro pedido não relê", () => !ChatSessions.CodexHeadNeedsRead(true, false, false, true, 1, 2));
        Check("Lista do Codex: sem o primeiro pedido relê quando muda", () => ChatSessions.CodexHeadNeedsRead(true, false, false, false, 1, 2));
        // 10: a wrapper whose path cmd would alter is refused with the reason; an .exe goes with ArgumentList.
        Check("Atalho .cmd com % no caminho é recusado", () => ChatBackend.WrapperPathProblem(@"C:\100%x%\codex.cmd") is not null);
        Check("Atalho .cmd com ! ou ^ no caminho é recusado", () => ChatBackend.WrapperPathProblem(@"C:\a!b\codex.cmd") is not null && ChatBackend.WrapperPathProblem(@"C:\a^b\claude.bat") is not null);
        Check("Atalho .cmd com & ou espaço no caminho é aceito", () => ChatBackend.WrapperPathProblem(@"E:\Pasta & Nome\codex.cmd") is null);
        Check("Executável com % no caminho não passa pelo cmd", () =>
        {
            var info = new ProcessStartInfo();
            ChatBackend.Target(info, @"C:\100%x%\codex.exe", new[] { "app-server", "a b" });
            return info.FileName == @"C:\100%x%\codex.exe" && info.ArgumentList.SequenceEqual(new[] { "app-server", "a b" }) && info.Arguments.Length == 0;
        });
        Check("Abrir atalho .cmd com % no caminho dá o motivo", () =>
        {
            try { ChatBackend.Target(new ProcessStartInfo(), @"C:\nao-existe-" + Guid.NewGuid().ToString("N")[..6] + @"\100%x%\codex.cmd", new[] { "app-server" }); return false; }
            catch (InvalidOperationException ex) { return ex.Message.Contains('%'); }
        });
        // 9: once disposed, a tab starts nothing.
        Check("Aba do Claude fechada não abre processo", () =>
        {
            var chat = new ClaudeChat { Cwd = Path.GetTempPath() };
            chat.Dispose();
            chat.Send("teste", []);
            return !chat.Alive && !chat.Busy;
        });
        Check("Aba do Codex fechada não abre processo", () =>
        {
            var chat = new CodexChat { Cwd = Path.GetTempPath() };
            chat.Dispose();
            chat.Warm();
            Thread.Sleep(50);
            return !chat.Alive && !chat.Busy;
        });
        // what runs in the Claude/Codex apps shows as working while its turn is open, not only for 12 s.
        Check("Turno aberto no arquivo conta como trabalhando (Claude e Codex)", () =>
        {
            string A(string stop) => "{\"type\":\"assistant\",\"message\":{\"stop_reason\":\"" + stop + "\",\"content\":[]}}";
            const string user = "{\"type\":\"user\",\"message\":{\"content\":[{\"type\":\"tool_result\"}]}}";
            const string hook = "{\"type\":\"system\",\"subtype\":\"stop_hook_summary\"}";
            const string stopped = "{\"type\":\"user\",\"message\":{\"content\":[{\"type\":\"text\",\"text\":\"[Request interrupted by user]\"}]}}";
            string E(string kind) => "{\"type\":\"event_msg\",\"payload\":{\"type\":\"" + kind + "\"}}";
            return ChatSessions.OpenTurn([A("tool_use"), "{\"type\":\"attachment\"}"], true)
                && ChatSessions.OpenTurn([A("end_turn"), user], true)
                && !ChatSessions.OpenTurn([A("tool_use"), A("end_turn"), hook], true)
                && !ChatSessions.OpenTurn([A("tool_use"), stopped], true)
                && ChatSessions.OpenTurn([E("task_complete"), E("task_started"), E("token_count")], false)
                && !ChatSessions.OpenTurn([E("task_started"), E("task_complete")], false)
                && !ChatSessions.OpenTurn(["{corrompido", ""], true);
        });
        // the freeze. A big message to a tool that is not reading its stdin must not hold the caller,
        // and lines still arrive whole and in order once it reads again.
        Check("Escrita grande num processo que não lê não prende quem envia", () =>
        {
            using var server = new System.IO.Pipes.AnonymousPipeServerStream(System.IO.Pipes.PipeDirection.Out);
            using var client = new System.IO.Pipes.AnonymousPipeClientStream(System.IO.Pipes.PipeDirection.In, server.ClientSafePipeHandle);
            using var writer = new StreamWriter(server) { AutoFlush = false };
            var queue = new StdinQueue(writer);
            var big = new string('x', 1 << 20);
            var watch = Stopwatch.StartNew();
            var first = queue.Enqueue(big);
            var second = queue.Enqueue("depois");
            var quick = watch.ElapsedMilliseconds < 500 && !first.IsCompleted;
            using var reader = new StreamReader(client);
            var read = Task.Run(() => (reader.ReadLine(), reader.ReadLine()));
            if (!read.Wait(5000)) { server.Dispose(); return false; }   // never hangs the self-test
            var (a, b) = read.Result;
            var closed = queue.Close();
            var refused = queue.Enqueue("tarde");
            return quick && a == big && b == "depois" && first.Wait(5000) && first.Result && second.Wait(5000) && second.Result
                && closed.Wait(5000) && refused.Wait(1000) && !refused.Result;
        });
        Check("Turno aberto com registro final > 128 KB continua trabalhando", () =>
        {
            var tmp = Path.Combine(Path.GetTempPath(), "qd-working-big-" + Guid.NewGuid().ToString("N")[..6] + ".jsonl");
            try
            {
                var huge = "{\"type\":\"user\",\"message\":{\"content\":[{\"type\":\"text\",\"text\":\"" + new string('a', 150_000) + "\"}]}}\n";
                File.WriteAllText(tmp, huge);
                File.SetLastWriteTimeUtc(tmp, DateTime.UtcNow.AddMinutes(-2));
                return ChatSessions.Working(tmp, true, TimeSpan.FromSeconds(12));
            }
            finally { try { if (File.Exists(tmp)) File.Delete(tmp); } catch (IOException) { } }
        });
        Check("Stop logo após Send no Claude enfileira interrupt depois do user", () =>
        {
            using var server = new System.IO.Pipes.AnonymousPipeServerStream(System.IO.Pipes.PipeDirection.Out);
            using var client = new System.IO.Pipes.AnonymousPipeClientStream(System.IO.Pipes.PipeDirection.In, server.ClientSafePipeHandle);
            using var writer = new StreamWriter(server) { AutoFlush = false };
            var queue = new StdinQueue(writer);
            var chat = new ClaudeChat { Cwd = Path.GetTempPath() };
            var runType = typeof(ClaudeChat).GetNestedType("Run", System.Reflection.BindingFlags.NonPublic)!;
            var run = runType.GetConstructors()[0].Invoke([new Process(), 1, "||", queue]);
            typeof(ClaudeChat).GetField("_run", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.SetValue(chat, run);
            typeof(ClaudeChat).GetField("_turn", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.SetValue(chat, true);
            queue.Enqueue("{\"type\":\"user\"}");
            chat.Stop();
            (runType.GetField("StopGuard")!.GetValue(run) as System.Threading.Timer)?.Dispose();
            using var reader = new StreamReader(client);
            var lines = Task.Run(() => (reader.ReadLine() ?? "", reader.ReadLine() ?? ""));
            var ok = lines.Wait(3000) && lines.Result.Item1.Contains("\"user\"", StringComparison.Ordinal) && lines.Result.Item2.Contains("\"interrupt\"", StringComparison.Ordinal);
            queue.Close().Wait(1000);
            typeof(ClaudeChat).GetField("_run", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.SetValue(chat, null);
            return ok;
        });
        return failed;
    }
}
