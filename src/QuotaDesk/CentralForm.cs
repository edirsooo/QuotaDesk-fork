using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace AIUsageMonitor;

/// <summary>One tab of the Central: a local agent's chat, or a site in the built-in browser.</summary>
internal sealed class CentralTab
{
    public required string Id { get; init; }
    public required string Title { get; set; }
    public string? Url { get; init; }                 // null: a chat tab
    public CentralPath? Preview { get; init; }
    public CentralT3Asset? T3Asset { get; set; }
    public bool IsFilePreview => Preview is not null || T3Asset is not null;
    public string? DiffJson { get; init; }
    public bool Closable { get; init; }
    public bool SavedSite { get; init; }
    public Color Accent { get; init; } = Theme.Label;
    public WebView2? View { get; set; }
    /// <summary>The view being created: a second click while it starts waits for this same task.</summary>
    public Task? Opening { get; set; }
    /// <summary>The browser environment the view was made on: replaced when its process ends.</summary>
    public CoreWebView2Environment? Host { get; set; }
    public ChatBackend? Chat { get; init; }
    public Mesa? Mesa { get; init; }                  // the team table: two agents in one conversation
    /// <summary>The agents behind this tab, each under the name the page knows it by.</summary>
    public (string Agent, ChatBackend Chat)[] Agents => Mesa is not null
        ? [("claude", Mesa.Claude), ("codex", Mesa.Codex)]
        : Chat is not null ? [(Id, Chat)] : [];
    public Image? Icon { get; set; }                  // the site's own icon, for tabs opened with "+"
    public string Address { get; set; } = "";
    public bool CanBack { get; set; }
    public bool CanForward { get; set; }
    public bool Loading { get; set; }
    /// <summary>The next navigation is the Central's own notice of a T3 page that did not load (used once).</summary>
    public bool NoticeNext { get; set; }
    /// <summary>That notice is the page on screen: loading it again tries the T3 again (the navigation filter).</summary>
    public bool Notice { get; set; }
    public bool PageReady { get; set; }
    /// <summary>Sleeping tabs: when it was last on screen, whether it sleeps, and where to wake it.</summary>
    public DateTime LastSeen { get; set; } = DateTime.Now;
    public bool Sleeping { get; set; }
    public string? ResumeAddress { get; set; }
    /// <summary>Opened by a page as a new window (a sign-in pop-up): kept linked to its opener, never let go.</summary>
    public bool IsPopup { get; set; }
    /// <summary>The page that opened it as an ordinary new tab, and when: some sign-ins open this way too.</summary>
    public CentralTab? OpenedBy { get; set; }
    public DateTime OpenedAt { get; set; }
    public string? OpenedFrom { get; set; }
    /// <summary>When the user last changed something on the page, and last chose or sent a file or form.</summary>
    public DateTime EditedAt { get; set; }
    /// <summary>The chat has something written, attached or queued that was not sent.</summary>
    public bool ChatDraft { get; set; }
    /// <summary>The page could not be watched for edits: it is never let go by itself.</summary>
    public bool Unwatched { get; set; }
    public DateTime SentAt { get; set; }
    /// <summary>When the chat page's process died lately: it comes back by itself three times a minute at most.</summary>
    public Queue<DateTime> Falls { get; } = new();
    /// <summary>Downloads still arriving from this page: meanwhile it neither sleeps nor is let go.</summary>
    public HashSet<object> Downloads { get; } = [];
    public bool IsBrowser => Id == CentralForm.BrowserId;
    public bool IsT3 => Id == CentralForm.T3Id;
    public bool IsHabblaud => Id == CentralForm.HabblaudId;
    /// <summary>Orca's tab: like T3, its page lives only in its own host.</summary>
    public bool IsOrca => Id == CentralForm.OrcaId;
    public bool IsChat => Url is null && !IsT3 && !IsHabblaud && !IsOrca;
    // Following the apps: the conversation on screen and its file, how much of it the page has already
    // shown, and what the sidebar was last told - so both are redrawn when another app writes, and only then.
    public string? OpenId { get; set; }
    /// <summary>Raised on every request to open a conversation: a read that ends after a newer click is dropped.</summary>
    public int OpenGen { get; set; }
    /// <summary>
    /// The token (an OpenGen value) of the open or fork still being read, 0 when none. Meanwhile sends,
    /// compaction and handoffs of this tab are refused; the session, folder and history land together at its end.
    /// </summary>
    public int OpeningGen { get; set; }
    /// <summary>Closed or discarded: a read, open or send that finishes later lands nowhere.</summary>
    public bool Gone { get; set; }
    /// <summary>The Claude app's own id of the conversation on screen, learned from the shared index.</summary>
    public string? OpenAppId { get; set; }
    /// <summary>
    /// What the last list sent to the page named, id → file and folder. Open, fork and trash act only on
    /// these: the page names a conversation by its id, never by a path of its own.
    /// </summary>
    public Dictionary<string, (string File, string Cwd)> Catalog { get; set; } = new(StringComparer.Ordinal);
    /// <summary>How many times the page said "ready": more than once means it reloaded.</summary>
    public int Loads { get; set; }
    /// <summary>Raised when the page starts loading again or its process dies: an older refill posts nothing.</summary>
    public int LoadGen { get; set; }
    /// <summary>Monotonic per-tab sequence number shared across host Mesa logs and live events.</summary>
    public long EventSeq { get; set; }
    public long NextSeq() => ++EventSeq;
    public bool TimelineTruncated { get; set; }
    public string? OpenFile { get; set; }
    public long OpenLength { get; set; }
    public DateTime SettleUntil { get; set; }
    public string ListStamp { get; set; } = "";
    public string ListJson { get; set; } = "";
    public bool Following { get; set; }
    // Several conversations alive in one tab: each one is a tab object of its own, with its page and
    // its agents. One is in the tab row; the others go on working out of sight (CentralForm._parked).
    public string Key { get; } = Guid.NewGuid().ToString("N");
    public string State { get; set; } = "";          // what its page last said: busy, ask, done, err
    public string? StateTitle { get; set; }
    public (string Id, string Cwd, string File)? PendingOpen { get; set; }   // opened as soon as its page loads
    public DateTime ParkedAt { get; set; }
    // The list's own choices: showing the archived conversations instead of the others; and whether the
    // last list had a conversation written to by an app a moment ago (then it is redrawn until that one goes quiet).
    public bool ShowArchived { get; set; }
    public bool ListHadLive { get; set; }
    /// <summary>The names the last list gave each conversation: a redraw of the one on screen needs no new listing.</summary>
    public Dictionary<string, string> Titles { get; set; } = [];
    /// <summary>The kind of conversation the overlay of names and archive knows this tab's by.</summary>
    public string Kind => Mesa is not null ? "mesa" : Id;
    /// <summary>Queued JSON payloads waiting to be coalesced or chunk-drained into this page.</summary>
    internal readonly List<(string Json, long Seq)> PostQueue = [];
}

/// <summary>
/// The Central: one window with a tab per assistant. Claude and Codex are chats drawn by the app and answered by the
/// tools installed on this computer (they work on the local project folder). Creative tools and tabs opened with
/// "+" use the built-in browser (WebView2, the Edge engine that ships with Windows), with
/// a sign-in store of its own. Each tab is loaded only when first shown and everything is released on close.
/// </summary>
internal sealed partial class CentralForm : DarkForm
{
    private const int MinW = 760, MinH = 560, Grip = 5;
    private readonly CentralSettings _settings;
    private readonly List<CentralTab> _tabs = [];
    private readonly HashSet<string> _startupSites;
    private readonly List<CentralTab> _parked = [];   // conversations working in the background
    private const int MaxWorking = 4, MaxIdleParked = 2;
    private readonly CentralStrip _strip;
    private readonly Panel _host = new() { Dock = DockStyle.Fill, BackColor = Theme.Skin(Color.FromArgb(7, 11, 24)) };
    private readonly CentralScene? _scene;
    private readonly string? _profile, _browserArguments;
    private readonly VoiceTranscriber _voice = new();
    private readonly VoiceSpeaker _speaker = new();
    private Task<CoreWebView2Environment>? _environment;
    private readonly CentralBrowserStore _navStore;
    private BrowserLibraryForm? _library;
    private CentralTab _current;
    private CreativeShelf? _shelf;
    private readonly System.Windows.Forms.Timer _postFlush = new() { Interval = 16 };
    private const int PostChunkLimit = 64;

    private float _s = 1;
    private int _extra;   // serial of the preview and changes tabs of this session
    private bool _maximized;
    private Rectangle _restore;

    /// <summary>The creative sites: the same services as the Criativos card (CreditChoice.Catalog), in its order.</summary>
    public static readonly (string Id, string Title, string Url, Color Accent)[] Sites =
        CreditChoice.Catalog.Select(s => (s.Id, s.Name, s.Url, s.Accent)).ToArray();

    public const string T3Id = "t3";
    /// <summary>The T3 Code server on the Mac, through Tailscale. A fixed page tab in the shared browser
    /// profile, where the pairing was made; the T3 icon opens it. The local server stays in the "t3" tab (T3 (este PC)).</summary>
    public const string T3MacId = "t3mac";
    /// <summary>From the configuration (MacConfig.T3Url): nothing personal fixed in the code. Read once per Central.</summary>
    private readonly Lazy<string?> _t3MacUrl = new(() => MacConfig.T3Url);
    internal string T3MacUrl => _t3MacUrl.Value ?? "about:blank";
    private readonly Lazy<string> _t3MacName = new(() => MacConfig.T3Name);
    internal string T3MacName => _t3MacName.Value;
    internal CentralTabChoice T3MacChoice => new(T3MacId, SingleT3 ? "T3" : T3MacName, Color.FromArgb(236, 238, 242), T3MacNoticeOnly ? "about:blank" : T3MacUrl);
    /// <summary>Only the real Central (not a check) and only where T3 is adopted.</summary>
    // Only on a PC that reaches the Mac (SSH alias "mac") and knows a T3 address the tab opens; elsewhere only the local T3.
    private bool UsesT3Mac => !_settings.Volatile && _settings.T3Adopted && MacQuota.Enabled && CentralT3Policy.EnvironmentHostOf(_t3MacUrl.Value) is not null;
    /// <summary>Whether this PC reaches the Mac at all, read once per Central.</summary>
    private readonly Lazy<bool> _macHere = new(() => MacQuota.Enabled);
    /// <summary>The Mac's tab with no address it opens: nothing of the T3 is set up in it, only the notice.</summary>
    private bool T3MacNoticeOnly => CentralT3Policy.EnvironmentHostOf(_t3MacUrl.Value) is null;
    /// <summary>
    /// A PC that reaches the Mac but has no address the tab opens still has the Mac's tab, with the reason and the way
    /// to the Configurações in it. The rule is <see cref="CentralT3Guide.ExplainsMac"/>.
    /// </summary>
    private bool ExplainsT3Mac => !_settings.Volatile && T3MacNoticeOnly && CentralT3Guide.ExplainsMac(_settings.T3Adopted, CentralT3Guide.Mac(_macHere.Value, _t3MacUrl.Value));
    /// <summary>The Mac's tab is offered in the row: the T3 itself, or the notice of why it cannot open.</summary>
    private bool HasT3MacTab => UsesT3Mac || ExplainsT3Mac;
    /// <summary>This PC's own T3 tab: named "T3 · este PC" beside the Mac's.</summary>
    private CentralTabChoice LocalT3Choice => FixedTabs.First(f => f.Id == T3Id) is var t && (_settings.Volatile || !HasT3MacTab) ? t : t with { Title = CentralT3Guide.LocalName };
    /// <summary>Habblaud's tab. Not one of FixedTabs: it only exists while open, on a computer that has it.</summary>
    public const string HabblaudId = "habblaud";

    internal static readonly CentralTabChoice[] FixedTabs =
    [
        new(T3Id, "T3 (este PC)", Color.FromArgb(236, 238, 242)),
        new(OrcaId, "Orca", Color.FromArgb(236, 238, 242)),
        new("mesa", "Mesa", Theme.Skin(Color.FromArgb(223, 229, 245))),
        new("claude", "Claude", Theme.Orange),
        new("codex", "Codex", Theme.Blue)
    ];

    /// <param name="profile">Browser data folder; null uses the app's own (a test passes a throwaway one).</param>
    /// <param name="scene">The panel's rooms and how to open the panel: shown along the bottom when given.</param>
    public CentralForm(CentralSettings? settings = null, string? profile = null, string? browserArguments = null, PanelScene? scene = null) : base("Central")
    {
        _settings = settings ?? CentralSettings.Load();
        _profile = profile;
        _browserArguments = browserArguments;
        var storeDir = !_settings.Volatile
            ? ClaudeIntegration.DataDirectory
            : _profile is { Length: > 0 } profilePath
                ? Path.GetDirectoryName(Path.GetFullPath(profilePath)) ?? profilePath
                : null;
        _navStore = new CentralBrowserStore(storeDir, persist: storeDir is { Length: > 0 });
        _navStore.Changed += OnNavStoreChanged;
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        AutoScaleMode = AutoScaleMode.None;
        StartPosition = FormStartPosition.Manual;
        KeyPreview = true;
        var startup = _settings.StartupTabs();
        _startupSites = startup.Where(tab => tab.IsExtra).Select(tab => tab.Id).ToHashSet();
        // with the single "T3" tab the PC's own tab stays out (it would come back as the "first tab" when Orca and Pc are both off).
        var skipPc = SingleT3 && !_settings.HiddenTabs.Contains(T3MacId);
        foreach (var choice in startup) if (!(skipPc && choice.Id == T3Id)) _tabs.Add(CreateTab(choice.Id == T3Id ? LocalT3Choice : choice));
        // the T3 on the Mac is the default T3; the local one stays as "T3 · este PC" (checks keep the old layout).
        var withMac = HasT3MacTab && !_settings.HiddenTabs.Contains(T3MacId);
        if (withMac) _tabs.Insert(_tabs.FindIndex(tab => tab.IsT3) is var at and >= 0 ? at : SlotFor(T3Id), CreateTab(T3MacChoice));
        var selectedId = _settings.StartupTabId(startup);
        // only a Mac tab that opens the T3 takes the start; the notice stays reachable from its own tab.
        if (withMac && UsesT3Mac && (selectedId == T3Id || _settings.LastTab is T3Id or T3MacId)) selectedId = T3MacId;
        _current = _tabs.Find(tab => tab.Id == selectedId) ?? _tabs[0];

        _strip = new CentralStrip(this) { TabStop = _settings.Accessibility };
        Controls.Add(_strip);
        _shelf = new CreativeShelf(this);
        Bar.Controls.Add(_shelf);
        SetUpBrowser();
        SetUpAgentBar();
        SetUpHabblaud();
        Bar.Resize += (_, _) => ArrangeTitleButtons();
        // The window's own buttons sit together at the end of the title bar: to the tray, minimize, full screen, close.
        // "–" is a real minimize (stays on the taskbar); the tray has its own button.
        Bar.TrayClick = ToTray;
        Bar.TrayTip = "Guardar o QuotaDesk na bandeja (as conversas continuam); clique no ícone ao lado do relógio para voltar";
        Bar.MinimizeClick = () => WindowState = FormWindowState.Minimized;
        Bar.MaximizeClick = ToggleMaximize;
        Bar.MaximizeMenu = () => _strip.ShowScreens(Cursor.Position);
        Bar.IsMaximized = () => _maximized;
        Bar.MinimizeTip = "Minimizar (fica na barra de tarefas)";
        Bar.CloseTip = "Fechar a Central e voltar ao painel do QuotaDesk";
        Bar.MaximizeTip = "Tela cheia neste monitor · botão direito escolhe o monitor · arrastar a janela até o topo também enche a tela";

        if (scene is not null)
        {
            _scene = new CentralScene(scene)
            {
                Visible = _settings.ShowScene, CardsOnly = () => CardsOnlyGet(), Position = () => EffectiveCardsPosition,
                MissingHeight = () => _strip.AddressRoom, CardMenu = ShowCardMenu,
                // The divider beside the cards; its size is the user's, saved in central.json.
                UserShare = side => _settings.CardsSize(side), SaveShare = SaveCardsSize,
            };
            Controls.Add(_scene);
        }
        Controls.Add(_host);
        Bar.SendToBack();          // docks first: the title bar on top, then the tabs, then the rooms, then the page
        _scene?.BringToFront();
        _host.BringToFront();
        Arrange(DeviceDpi / 96f);
        Place();
        Shown += (_, _) =>
        {
            Select(_current);
            ArrangeTitleButtons();
            AfterMove();
            _ = WarmAsync();
            if (_settings.AiBrowser && !_settings.Volatile) SetAiBrowser(true, addTab: false);
        };
        // The panel's music and effects wait while the Central is open; the speaker in the tab row brings them back.
        // Kept in the tray it is not "open": the sound follows the window on screen.
        VisibleChanged += (_, _) => { if (scene is not null && !IsDisposed) PanelSound.Held = Visible; };
        FormClosed += (_, _) => { if (scene is not null) PanelSound.Held = false; };
        // The table knows how much quota each agent has left, to offer the other one when one is near the limit.
        QuotaBoard.Updated += PostQuotas;
        FormClosed += (_, _) => QuotaBoard.Updated -= PostQuotas;
        PanelSound.Changed += SoundChanged;
        Cast.Changed += SoundChanged;
        CreditChoice.CentralChanged += TopSitesChanged;
        _postFlush.Tick += (_, _) => FlushPendingPosts();
        FormClosing += (_, e) =>
        {
            // Closing ends the conversations that are still answering; the tray button keeps them going.
            if (e.CloseReason == CloseReason.UserClosing && AllPages.Any(Occupied) &&
                MessageBox.Show(this, "Há conversa trabalhando na Central. Fechar agora interrompe a resposta.\n\nFechar mesmo assim? (Para continuar em segundo plano, use o botão de guardar na bandeja.)",
                    "QuotaDesk · fechar a Central", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            { e.Cancel = true; return; }
            Remember();
        };
        StartFollowing();
        StartSleeping();
    }

    private void SoundChanged() { if (!IsDisposed && IsHandleCreated) { _strip.Invalidate(); _scene?.InvalidateScene(); } }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            foreach (var live in _monitors.Values.ToArray()) live.Dispose();
            _floatTip.Dispose();
            _navStore.Changed -= OnNavStoreChanged;
            Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
            _library?.Dispose();
            _library = null;
            PanelSound.Changed -= SoundChanged;
            Cast.Changed -= SoundChanged;
            CreditChoice.CentralChanged -= TopSitesChanged;
            _postFlush.Stop();
            _postFlush.Dispose();
            _afterMoveTimer?.Dispose();
            foreach (var t in AllPages) t.PostQueue.Clear();
            _ = Task.Run(() => { try { _voice.Dispose(); } catch (Exception) { } });
            _ = Task.Run(() => { try { _speaker.Dispose(); } catch (Exception) { } });
        }
        base.Dispose(disposing);
    }

    private static string Existing(string? folder) => folder is { Length: > 0 } && Directory.Exists(folder) ? folder : "";

    internal IReadOnlyList<CentralTab> Tabs => _tabs;
    internal IReadOnlyList<CentralTab> Parked => _parked;
    internal Task? BeforeAdoptionForTests;
    internal CentralTab Current => _current;
    internal CentralBrowserStore BrowserStoreForTests => _navStore;
    internal bool CanManageRemotes => !_settings.Volatile && RemotePc.Enabled;
    internal bool BrowserSavePasswords => _settings.BrowserSavePasswords;
    internal BrowserLibraryForm? LibraryForTests => _library;
    internal CentralTab? FindPage(string id) => _tabs.FirstOrDefault(tab => tab.Id == id);
    internal bool Maximized => _maximized;
    // With T3 the old chat tabs have no place in the row: one that is there anyway can always be closed.
    internal bool CanClose(CentralTab tab) => (tab.Closable || _settings.T3Adopted && CentralSettings.ClassicIds.Contains(tab.Id)) && _tabs.Count > 1;
    internal IEnumerable<CentralTabChoice> AvailableTabs() =>
        _settings.OrderedTabs().Where(choice => choice.Id != HabblaudId && _tabs.All(tab => tab.Id != choice.Id));   // Habblaud opens by its own button

    /// <summary>The "to the tray" button: the owner hides the Central (conversations and pages stay as they are).</summary>
    public event Action? TrayRequested;
    internal void ToTray() { if (TrayRequested is { } ask) ask(); else WindowState = FormWindowState.Minimized; }
    internal bool HasScene => _scene is not null;
    internal bool SceneShown => _scene is { Visible: true };
    internal void ToggleScene()
    {
        if (_scene is null) return;
        _scene.Visible = !_scene.Visible;
        _settings.ShowScene = _scene.Visible;
        _settings.Save();
        _strip.Invalidate();
    }
    internal float UiScale => _s;

    // ---------------------------------------------------------------- window

    private int Px(float v) => (int)Math.Round(v * _s);

    private void Arrange(float scale)
    {
        _s = scale;
        Bar.Height = Px(TitleBar.LogicalHeight);
        Padding = new Padding(Px(Grip));
        // Never wider or taller than the monitor it is on: 760 at 150% is 1140, more than a 1080 portrait screen.
        var work = System.Windows.Forms.Screen.FromControl(this).WorkingArea;
        MinimumSize = new Size(Math.Min(Px(MinW), work.Width), Math.Min(Px(MinH), work.Height));
        _strip.Arrange();
        ArrangeTitleButtons();
        _scene?.Fit(_s);
        _t3Host?.Fit(_s);
        _orcaHost?.Fit(_s);
        FitHabblaud();
    }

    // Recompute from the source colours even when the window was first opened in Moderno.
    // Do not retain disposed tabs, or repaint WebView2 pages belonging to external sites.
    internal void SkinChanged()
    {
        RefreshChrome();
        _host.BackColor = Theme.Skin(Color.FromArgb(7, 11, 24));
        if (_failure is { } failure)
        {
            failure.BackColor = _host.BackColor;
            failure.ForeColor = Theme.TextDim;
            failure.Font = Theme.Font("mono", 14f * _s);
        }
        _strip.ApplySkin();
        CentralSkin.Changed();
        ArrangeTitleButtons();
        Invalidate(true);
        _floatButton?.Invalidate();   // its layered window is drawn by itself, not by the parent's repaint
    }

    private void ArrangeTitleButtons()
    {
        // T3 Code, Orca and Habblaud stay grouped at the top-left right after the title, separated by a thin divider from the creative tools.
        var left = Bar.TitleEnd() + Px(10);
        left = ArrangeAgentIcons(left, Bar.Height, _s);
        _shelf?.Fit(left, Math.Max(0, TitleToolsRight - Px(12) - left), Bar.Height, _s);
        SyncAgentDividerVisibility();
        UpdateTitleButtonStates();
    }

    /// <summary>Where the agents and the creative tools end in the title bar: just before the window's own buttons.</summary>
    private int TitleToolsRight => Bar.Width - Bar.ButtonsWidth - Px(8);

    /// <summary>Which of the agents and creative logos is in front or active: no geometry here.</summary>
    private void UpdateTitleButtonStates()
    {
        _shelf?.SyncLit();
        UpdateAgentIconStates();
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        Arrange(e.DeviceDpiNew / 96f);
        AfterMove();
        // Windows scales the children's own fonts after this returns, on top of what Arrange just set: set them again.
        if (IsHandleCreated) BeginInvoke(() => { if (!IsDisposed) { ArrangeTitleButtons(); PlaceFloatButton(); } });
    }

    /// <summary>
    /// Opens filling the monitor where the pointer is (the one whose CENTRAL button was clicked): asked for on
    /// in place of the last position, which left a small window on the wrong monitor. The size it was left
    /// with is what "restore" goes back to.
    /// </summary>
    private void Place()
    {
        var screen = System.Windows.Forms.Screen.FromPoint(Cursor.Position);
        var area = screen.WorkingArea;
        _restore = Centered(area, new Size(Px(1180), Px(860)));
        if (_settings.Bounds is { Length: 4 } b && area.Contains(new Rectangle(b[0], b[1], b[2], b[3])))
            _restore = new Rectangle(b[0], b[1], Math.Max(b[2], MinimumSize.Width), Math.Max(b[3], MinimumSize.Height));
        // A check's throwaway settings say how the window is to open.
        _maximized = !_settings.Volatile || _settings.Maximized;
        Bounds = _maximized ? area : _restore;
    }

    private static Rectangle Centered(Rectangle area, Size wanted)
    {
        var size = new Size(Math.Min(area.Width, wanted.Width), Math.Min(area.Height, wanted.Height));
        return new Rectangle(area.X + (area.Width - size.Width) / 2, area.Y + (area.Height - size.Height) / 2, size.Width, size.Height);
    }

    /// <summary>
    /// Fills the monitor under the pointer (where the clicked button is), not the one holding most of the window: a
    /// window dragged half way to the other monitor goes where the user is looking.
    /// </summary>
    internal void ToggleMaximize()
    {
        if (_maximized)
        {
            _maximized = false;
            // The remembered size may belong to another monitor: it comes back inside the one the window is on.
            var area = System.Windows.Forms.Screen.FromControl(this).WorkingArea;
            Bounds = area.Contains(_restore) ? _restore : Centered(area, _restore.Size);
            AfterMove();
            MaxChanged();
        }
        else MaximizeOn(System.Windows.Forms.Screen.FromPoint(Cursor.Position));
    }

    internal void MaximizeOn(System.Windows.Forms.Screen screen)
    {
        if (!_maximized) _restore = Bounds;
        _maximized = true;
        Bounds = screen.WorkingArea;
        AfterMove();
        MaxChanged();
    }

    private void MaxChanged() { _strip.Invalidate(); Bar.Invalidate(); }

    // with the cards on "Automático", a window moved to a monitor of another shape (or a monitor turned
    // portrait) puts the cards where they fit: on the right of a landscape screen, along the bottom of a portrait one.
    private string? _cardsShown;

    protected override void OnLocationChanged(EventArgs e)
    {
        base.OnLocationChanged(e);
        FollowScreenShape();
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        if (IsHandleCreated && !IsDisposed) BeginInvoke(() => { if (!IsDisposed) FollowScreenShape(); });
    }

    private void FollowScreenShape()
    {
        if (!IsHandleCreated || IsDisposed) return;
        var now = EffectiveCardsPosition;
        if (_cardsShown is null) { _cardsShown = now; return; }
        if (now == _cardsShown) return;
        _cardsShown = now;
        AfterMove();
        _strip.Invalidate();
    }

    /// <summary>
    /// The rooms along the bottom are laid out again from scratch after the window changes monitor or size (what hiding
    /// and showing them did by hand): otherwise a part of them could stay black, painted for the old shape.
    /// </summary>
    /// <summary>The panel changed shape (only the cards, or the rooms back): the footer is measured and laid out again.</summary>
    internal void SceneShapeChanged() => AfterMove();

    // One timer for the late second look, started over on each call: a new one per click piled up.
    private System.Windows.Forms.Timer? _afterMoveTimer;

    private void AfterMove()
    {
        if (_scene is null || !IsHandleCreated) return;
        BeginInvoke(() => { if (!IsDisposed) { PerformLayout(); _scene.Relayout(); } });
        if (_afterMoveTimer is null)
        {
            _afterMoveTimer = new System.Windows.Forms.Timer { Interval = 700 };
            _afterMoveTimer.Tick += (_, _) => { _afterMoveTimer.Stop(); if (!IsDisposed) _scene.Relayout(); };
        }
        _afterMoveTimer.Stop();
        _afterMoveTimer.Start();
    }

    protected override void OnResizeEnd(EventArgs e)
    {
        base.OnResizeEnd(e);
        var pointer = Cursor.Position;
        var target = System.Windows.Forms.Screen.FromPoint(pointer);
        var moved = _dragSize == Size;
        _dragSize = Size.Empty;
        // Dropped with the pointer at the top of a monitor, or carried to another monitor: it fills that monitor (the
        // window has no Windows frame, so Windows does not do it). What "restore" gives back is a window in the middle.
        if (moved && (pointer.Y <= target.Bounds.Top + Px(10) || _dragScreen is { } from && from != target.DeviceName))
        {
            _restore = Centered(target.WorkingArea, _maximized ? _restore.Size : Size);
            _maximized = true;
            Bounds = target.WorkingArea;
        }
        // Dragged or resized by hand: it is no longer the full work area.
        else if (_maximized && Bounds != System.Windows.Forms.Screen.FromControl(this).WorkingArea) _maximized = false;
        _dragScreen = null;
        MaxChanged();
        AfterMove();
    }

    private void Remember()
    {
        var bounds = _maximized ? _restore : Bounds;
        _settings.Bounds = [bounds.X, bounds.Y, bounds.Width, bounds.Height];
        _settings.Maximized = _maximized;
        _settings.Screen = System.Windows.Forms.Screen.FromControl(this).DeviceName;
        CentralTab? lastTab = _current;
        if (lastTab is { IsHabblaud: true }) lastTab = HabblaudReturn();
        _settings.LastTab = lastTab is { Closable: false } && _tabs.Contains(lastTab) ? lastTab.Id : _settings.T3Adopted ? T3Id : "claude";
        RememberSites();
        _settings.Save();
    }

    private void RememberSites()
    {
        var saved = new List<CentralTabChoice>();
        foreach (var choice in _settings.SavedTabs())
        {
            if (_settings.SiteLabels.ContainsKey(choice.Id) || !_startupSites.Contains(choice.Id) || _settings.HiddenTabs.Contains(choice.Id))
            {
                saved.Add(choice);
                continue;
            }
            if (_tabs.FirstOrDefault(tab => tab.Id == choice.Id) is { } open)
                saved.Add(CentralBrowserStore.SanitizeForHistory(open.Address) is { } address ? choice with { Url = address } : choice);
        }
        saved.AddRange(_tabs.Where(tab => tab.Closable && !tab.SavedSite && !tab.IsBrowser && !Sites.Any(site => site.Id == tab.Id) && CentralBrowserStore.SanitizeForHistory(tab.Address) != null)
            .Select(tab => new CentralTabChoice(tab.Id, tab.Title, tab.Accent, CentralBrowserStore.SanitizeForHistory(tab.Address), true)));
        _settings.SetSavedTabs(saved);
        var known = CentralForm.FixedTabs.Concat(WebChatChoices).Concat(saved).Select(tab => tab.Id).Append(HabblaudId).Append(T3MacId).ToHashSet();   // Habblaud keeps its place even closed
        _settings.HiddenTabs.RemoveAll(id => !known.Contains(id));
        _settings.TabOrder.RemoveAll(id => !known.Contains(id));
    }

    [StructLayout(LayoutKind.Sequential)] private struct MoveRect { public int Left, Top, Right, Bottom; }
    private Size _dragSize;
    private string? _dragScreen;

    // The band of padding around the content is the resize border (the form has no Windows frame).
    protected override void WndProc(ref Message m)
    {
        const int WM_NCHITTEST = 0x84, WM_ENTERSIZEMOVE = 0x231, WM_MOVING = 0x216, WM_NCLBUTTONDBLCLK = 0xA3;
        if (m.Msg == WM_NCLBUTTONDBLCLK) { ToggleMaximize(); return; }
        if (m.Msg == WM_ENTERSIZEMOVE)
        {
            _dragSize = Size;
            _dragScreen = System.Windows.Forms.Screen.FromPoint(Cursor.Position).DeviceName;
        }
        if (m.Msg == WM_MOVING && _maximized && m.LParam != IntPtr.Zero)
        {
            // Pulled away while filling the screen: it takes its smaller size back under the pointer, like any window.
            var r = Marshal.PtrToStructure<MoveRect>(m.LParam);
            var pointer = Cursor.Position;
            var width = Math.Max(MinimumSize.Width, Math.Min(_restore.Width, r.Right - r.Left));
            var height = Math.Max(MinimumSize.Height, Math.Min(_restore.Height, r.Bottom - r.Top));
            var share = Math.Clamp((pointer.X - r.Left) / (float)Math.Max(1, r.Right - r.Left), 0f, 1f);
            r.Left = pointer.X - (int)(width * share);
            r.Right = r.Left + width;
            r.Bottom = r.Top + height;
            Marshal.StructureToPtr(r, m.LParam, false);
            _maximized = false;
            _dragSize = new Size(width, height);
            m.Result = 1;
            MaxChanged();
            return;
        }
        if (m.Msg == WM_NCHITTEST && !_maximized)
        {
            var p = PointToClient(new Point(unchecked((short)(long)m.LParam), unchecked((short)((long)m.LParam >> 16))));
            var g = Px(Grip + 3);
            var left = p.X < g; var right = p.X >= ClientSize.Width - g; var top = p.Y < Px(Grip); var bottom = p.Y >= ClientSize.Height - g;
            var hit = top && left ? 13 : top && right ? 14 : bottom && left ? 16 : bottom && right ? 17 : left ? 10 : right ? 11 : top ? 12 : bottom ? 15 : 0;
            if (hit != 0) { m.Result = hit; return; }
        }
        base.WndProc(ref m);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (QuickKey(e)) { e.Handled = true; e.SuppressKeyPress = true; return; }
        if (e.Control && e.KeyCode == Keys.T) { AddTab(null); e.Handled = true; }
        else if (e.Control && e.KeyCode == Keys.W && CanClose(_current)) { CloseTab(_current); e.Handled = true; }
        else if (e.Control && e.Shift && e.KeyCode == Keys.B && !_current.IsT3 && !_current.IsOrca && !_current.IsHabblaud)
        {
            OpenBrowserLibrary(history: false);
            e.Handled = true;
            e.SuppressKeyPress = true;
        }
        else if (e.Control && e.KeyCode == Keys.H && IsRegularBrowsingTab(_current))
        {
            OpenBrowserLibrary(history: true);
            e.Handled = true;
            e.SuppressKeyPress = true;
        }
        else if (e.Control && e.KeyCode == Keys.D && (IsRegularBrowsingTab(_current) || _current.IsBrowser))
        {
            ToggleCurrentBookmark();
            e.Handled = true;
            e.SuppressKeyPress = true;
        }
        else if (e.Control && e.KeyCode == Keys.L && !_current.IsChat && !_current.IsT3 && !_current.IsOrca && !_current.IsHabblaud && !_current.IsFilePreview && _current.DiffJson is null) { _strip.FocusAddress(); e.Handled = true; }
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        // The agents' processes (and whatever they started) are ended in the background: the window closes at once.
        var chats = AllPages.SelectMany(t => t.Agents).Select(a => a.Chat).ToArray();
        _ = Task.Run(() => { foreach (var chat in chats) try { chat.Dispose(); } catch (Exception) { } });
        try
        {
            foreach (var tab in AllPages.ToArray())
            {
                try { tab.View?.Dispose(); } catch (Exception ex) when (ex is COMException or InvalidOperationException) { }
                tab.View = null;
                var icon = tab.Icon;
                tab.Icon = null;
                icon?.Dispose();
            }
        }
        finally { base.OnFormClosed(e); }
    }

    // ---------------------------------------------------------------- tabs

    private CentralTab CreateTab(CentralTabChoice choice)
    {
        // T3 Code: no agents, no page of its own; the tab shows the T3 host.
        if (choice.Id == T3Id) return new CentralTab { Id = T3Id, Title = choice.Title, Accent = choice.Accent };
        if (choice.Id == OrcaId) return new CentralTab { Id = OrcaId, Title = choice.Title, Accent = choice.Accent };
        var tab = new CentralTab
        {
            Id = choice.Id, Title = choice.Title, Address = choice.Url ?? "",
            Url = choice.IsExtra && string.IsNullOrEmpty(choice.Url) ? HomeUrl : choice.Url,
            Accent = choice.Accent, Closable = choice.IsExtra, SavedSite = choice.IsExtra,
            Chat = choice.Id switch
            {
                "claude" => new ClaudeChat { Cwd = Existing(_settings.ClaudeCwd), Model = _settings.ClaudeModel, Mode = _settings.ClaudeMode, Effort = _settings.ClaudeEffort is { Length: > 0 } chosen ? chosen : "high" },
                "codex" => new CodexChat { Cwd = Existing(_settings.CodexCwd), Model = _settings.CodexModel, Mode = _settings.CodexMode ?? "workspace-write", Effort = _settings.CodexEffort is { Length: > 0 } level ? level : CodexChat.ConfiguredEffort() },
                _ => null
            },
            Mesa = choice.Id == "mesa" ? CreateMesa() : null
        };
        Wire(tab);
        return tab;
    }

    private Mesa CreateMesa()
    {
        // Elevated permissions only apply when picked in the message box.
        var claudeMode = _settings.MesaClaudeMode == "bypassPermissions" ? null : _settings.MesaClaudeMode;
        var codexMode = _settings.MesaCodexMode is null or "full" ? "workspace-write" : _settings.MesaCodexMode;
        var mesaCwd = Existing(_settings.MesaCwd);
        var mesa = new Mesa(
            new ClaudeChat { Cwd = mesaCwd, Model = _settings.MesaClaudeModel ?? _settings.ClaudeModel, Mode = claudeMode, Effort = (_settings.MesaClaudeEffort ?? _settings.ClaudeEffort) is { Length: > 0 } claudeEffort ? claudeEffort : "high" },
            new CodexChat { Cwd = mesaCwd, Model = _settings.MesaCodexModel ?? _settings.CodexModel, Mode = codexMode, Effort = (_settings.MesaCodexEffort ?? _settings.CodexEffort) is { Length: > 0 } codexEffort ? codexEffort : CodexChat.ConfiguredEffort() },
            _settings.Volatile && _profile is not null ? Path.Combine(Path.GetDirectoryName(_profile) ?? _profile, "mesa") : Mesa.DefaultFolder);
        if (_settings.MesaClaudeRole is { Length: > 0 } cr) mesa.SetRole("claude", cr, logChange: false);
        if (_settings.MesaCodexRole is { Length: > 0 } xr) mesa.SetRole("codex", xr, logChange: false);
        return mesa;
    }

    private CentralTab NewSiteTab(string? url) => new()
    {
        Id = $"extra-{Guid.NewGuid():N}", Title = "Nova aba", Url = url is { Length: > 0 } ? url : HomeUrl, Closable = true,
        Accent = Theme.Label, Address = url is { Length: > 0 } ? url : ""
    };

    internal CentralTab AddTab(string? url, bool select = true)
    {
        var tab = NewSiteTab(url);
        _tabs.Add(tab);
        _strip.Arrange();
        if (select) { Select(tab); if (url is not { Length: > 0 }) _strip.FocusAddress(); }
        return tab;
    }

    internal void CloseTab(CentralTab tab)
    {
        if (!CanClose(tab)) return;
        var index = _tabs.IndexOf(tab);
        if (index < 0) return;
        _tabs.RemoveAt(index);
        if (tab.IsHabblaud) _habblaud?.Release();
        foreach (var panel in _sitePanels) if ((panel.Turn ?? panel.Pending) is { } turn && ReferenceEquals(turn.Tab, tab)) EndTurn(panel);
        if (ReferenceEquals(_floatPage, tab)) FillPage();
        if (CentralSettings.ClassicIds.Contains(tab.Id)) Discard(tab);   // its agents end with it: no process stays behind
        else if (tab.IsChat) Retire(tab);   // a read or open still pending lands nowhere
        if (tab.View is { } view)
        {
            tab.View = null;
            _host.Controls.Remove(view);
            // A failing view must not stop the selection and the saved choice below.
            try { view.Dispose(); } catch (Exception ex) when (ex is COMException or InvalidOperationException or ObjectDisposedException) { }
        }
        var oldIcon = tab.Icon;
        tab.Icon = null;
        oldIcon?.Dispose();
        if (ReferenceEquals(_current, tab))
        {
            // Closing a neighbour never lands on Habblaud by chance: it goes where he was before it.
            var next = _tabs[Math.Min(index, _tabs.Count - 1)];
            Select(tab.IsHabblaud || next.IsHabblaud ? HabblaudReturn() : next);
        }
        _strip.Arrange();
        UpdateAgentIconStates();
        if (tab.IsHabblaud) PaintHabblaud();
        // A creative site closed by its "x" stops opening with the Central too, and its logo on top goes dark.
        if (Sites.Any(site => site.Id == tab.Id) && _settings.CreativeStartupTabs.RemoveAll(id => id == tab.Id) > 0) _settings.Save();
        _shelf?.Invalidate();
    }

    internal void Select(CentralTab tab)
    {
        if (tab.IsHabblaud && !_current.IsHabblaud) _beforeHabblaud = _current.Id;
        _current.LastSeen = tab.LastSeen = DateTime.Now;
        _current = tab;
        // One layout for the whole change: the row (with or without the address bar) and the page that goes
        // with it take their places together, so nothing jumps in between.
        SuspendLayout();
        try
        {
            _strip.Arrange();
            UpdateTitleButtonStates();   // only their colours: placing them again on every change made the top flicker
            _ = ShowAsync(tab);
            PaintHabblaud();
        }
        finally { ResumeLayout(true); }
    }

    internal void Select(string id)
    {
        if (FindPage(id) is { } tab) Select(tab);
        else if (IsWebChatId(id)) SetAgentVisible(id, true);
        else if (Sites.Any(site => site.Id == id)) OpenCreativeSite(id);
        else if (AvailableTabs().FirstOrDefault(choice => choice.Id == id) is { } choice)
        {
            var opened = CreateTab(choice);
            _tabs.Insert(SlotFor(choice.Id), opened);   // back in its place in the order, not at the end
            Select(opened);
        }
    }

    /// <summary>Where a tab opened later goes: before the first open tab that comes after it in the order of the Configurações
    /// (T3, Orca, Habblaud... by default). One outside the order goes right after T3 and Orca.</summary>
    internal int SlotFor(string id)
    {
        var order = _settings.OrderedTabs().Select(tab => tab.Id).ToList();
        var rank = order.IndexOf(id);
        if (rank < 0)
        {
            var anchor = _tabs.FindLastIndex(tab => tab.IsT3 || tab.IsOrca);
            return anchor >= 0 ? anchor + 1 : _tabs.FindLastIndex(tab => FixedTabs.Any(f => f.Id == tab.Id)) + 1;
        }
        for (var i = 0; i < _tabs.Count; i++)
            if (order.IndexOf(OrderId(_tabs[i])) is var other && (other < 0 || other > rank)) return i;
        return _tabs.Count;
    }

    // The two T3 sessions share one position in preferences. Moving the pair never reloads their pages.
    private static string OrderId(CentralTab tab) => tab.Id == T3MacId ? T3Id : tab.Id;

    internal void AddTabPreferences(ContextMenuStrip menu, CentralTab tab)
    {
        var id = OrderId(tab);
        var order = _settings.OrderedTabs().Select(t => t.Id).ToList();
        var index = order.IndexOf(id);
        if (index < 0) return;
        if (IsWebChatId(id) || _settings.SiteLabels.ContainsKey(id))
        {
            var startup = _settings.StartupTabs();
            var pinned = startup.Any(t => t.Id == id);
            var item = AppMenu.Check(menu, "Abrir com a Central", pinned, () =>
            {
                if (!_settings.SetStartup(id, !pinned)) ReportBarProblem();
            });
            item.Enabled = !pinned || startup.Length > 1;
            menu.Items.Add(item);
        }
        var visible = _tabs.Select(OrderId).Distinct().ToList();
        var position = visible.IndexOf(id);
        if (position < 0) return;
        void Offer(int step, string title)
        {
            var slot = position + step;
            if (slot < 0 || slot >= visible.Count) return;
            var neighbor = visible[slot];
            var target = order.IndexOf(neighbor);
            if (target < 0) return;
            menu.Items.Add(AppMenu.Item(menu, title, () =>
            {
                if (!_tabs.Contains(tab) || !_tabs.Any(t => OrderId(t) == neighbor)) return;
                if (!_settings.MoveTab(id, target - index)) { ReportBarProblem(); return; }
                var moving = _tabs.Where(t => OrderId(t) == id).ToList();
                _tabs.RemoveAll(t => OrderId(t) == id);
                var at = step < 0 ? _tabs.FindIndex(t => OrderId(t) == neighbor) : _tabs.FindLastIndex(t => OrderId(t) == neighbor) + 1;
                _tabs.InsertRange(at, moving);
                _strip.Arrange();
            }));
        }
        Offer(-1, "Mover guia para a esquerda");
        Offer(1, "Mover guia para a direita");
    }

    internal void OpenCreativeSite(string id)
    {
        if (FindPage(id) is { } existing) { Select(existing); return; }
        var choice = CreativeTabChoices().FirstOrDefault(site => site.Id == id);
        if (choice is null) return;
        var tab = CreateTab(choice);
        _tabs.Add(tab);
        Select(tab);
        _shelf?.Invalidate();
    }

    internal static IEnumerable<CentralTabChoice> CreativeTabChoices() =>
        Sites.Select(site => new CentralTabChoice(site.Id, site.Title, site.Accent, site.Url, IsExtra: true));

    internal void SetCreativeStartup(string id, bool enabled)
    {
        var choice = CreativeTabChoices().FirstOrDefault(site => site.Id == id);
        if (choice is null) return;
        var existing = FindPage(id);
        if (enabled)
        {
            if (!_settings.CreativeStartupTabs.Contains(id)) _settings.CreativeStartupTabs.Add(id);
            if (existing is null)
            {
                _tabs.Add(CreateTab(choice));
                _strip.Arrange();
            }
        }
        else
        {
            _settings.CreativeStartupTabs.RemoveAll(saved => saved == id);
            if (existing is not null) CloseTab(existing);
        }
        _settings.Save();
        _shelf?.Invalidate();
    }

    internal static bool IsCreativeUrl(string? url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return false;
        static string Host(Uri u) => u.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? u.Host[4..] : u.Host;
        return Sites.Any(site => string.Equals(Host(new Uri(site.Url)), Host(uri), StringComparison.OrdinalIgnoreCase));
    }

    // ---------------------------------------------------------------- resting the pages out of sight
    // Each site opened in the Central keeps a browser process of 100-300 MB. In the tray or minimized, every page is
    // asked to use little memory and the sites (not the chats, which go on receiving answers, nor Flow, whose credits
    // are read from the page) are suspended. Shown again, the page in front is woken; the others wake when chosen.

    private void Rest()
    {
        foreach (var tab in AllPages.Concat(_hiddenPages.Values).ToArray())
        {
            if (CoreOf(tab) is not { } core) continue;
            try
            {
                core.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Low;
                if (!Watching(tab.Id) && (CanSleep(tab) || CanSuspendAi(tab, away: true)) && !PlaysAudio(core)) _ = SuspendAsync(tab, core);
            }
            catch (Exception ex) when (ex is COMException or InvalidOperationException or ObjectDisposedException) { }
        }
        if (!Watching(T3Id)) _t3Host?.Rest(suspend: true);
    }

    private void Wake(CentralTab? tab)
    {
        if (tab is not null) { tab.Sleeping = false; tab.LastSeen = DateTime.Now; }
        if (CoreOf(tab) is not { } core) return;
        try { core.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Normal; if (core.IsSuspended) core.Resume(); }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or ObjectDisposedException) { }
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        if (IsDisposed) return;
        if (Visible && WindowState != FormWindowState.Minimized) OnScreenAgain(); else Away();
    }

    private void Away() { if (_awaySince == DateTime.MaxValue) _awaySince = DateTime.Now; BeginInvoke(Rest); }

    /// <summary>On screen again: the tab in front wakes, or is opened anew when it was let go while away.</summary>
    private void OnScreenAgain()
    {
        _awaySince = DateTime.MaxValue;
        if (_current.View is null && !_current.IsChat || Dead(_current)) _ = ShowAsync(_current); else Wake(_current);
    }

    private FormWindowState _lastState;
    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        if (WindowState == _lastState || !IsHandleCreated) return;
        _lastState = WindowState;
        if (WindowState == FormWindowState.Minimized) Away(); else if (Visible) OnScreenAgain();
    }

    /// <summary>
    /// The other tabs load behind the one in front, one at a time, a moment after the Central opens: a click on a tab
    /// finds its page there instead of a dark screen that only then starts to load. They
    /// wait with the low-memory target until chosen.
    /// </summary>
    private async Task WarmAsync()
    {
        if (_settings.Volatile) return;   // a check opens only what it asks for
        await Task.Delay(2500);
        foreach (var tab in _tabs.ToArray())
        {
            // Minimized or in the tray: nothing more is loaded behind; a tab still loads when it is chosen.
            if (IsDisposed || !Visible || WindowState == FormWindowState.Minimized) return;
            if (tab.IsT3 || tab.IsOrca || tab.IsHabblaud || tab.View is not null || tab.IsFilePreview || tab.DiffJson is not null || !_tabs.Contains(tab)) continue;
            // Creative sites wait to be chosen: each one is a page process of hundreds of MB. Flow stays,
            // its credits are read from the page.
            if (tab.Id != "flow" && Sites.Any(site => site.Id == tab.Id)) continue;
            try
            {
                await CreateViewAsync(tab, navigate: true);
                if (!ReferenceEquals(_current, tab) && tab.View?.CoreWebView2 is { } core) core.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Low;
            }
            catch (Exception ex) when (ex is COMException or InvalidOperationException or IOException or UnauthorizedAccessException or ArgumentException or ObjectDisposedException or WebView2RuntimeNotFoundException) { return; }
            await Task.Delay(900);
        }
    }

    private async Task ShowAsync(CentralTab tab)
    {
        // A form becomes visible before Shown. The isolated preview must never open the selected web account.
        if (_settings.OfflinePreview) return;
        if (tab.IsT3) { ShowT3(); UpdateAgentIconStates(); return; }
        if (tab.IsOrca) { ShowOrca(); UpdateAgentIconStates(); return; }
        if (tab.IsHabblaud) { ShowHabblaud(); UpdateAgentIconStates(); return; }
        // A page already there comes in front before T3 or Habblaud leave, with no empty frame between them; one still
        // to be made has nothing to show yet, so they leave at once.
        void LeaveOthers()
        {
            if (_t3Host is not null) { _t3Host.Visible = false; _t3Host.Rest(suspend: false); }
            if (_orcaHost is not null) _orcaHost.Visible = false;
            _habblaud?.Put(false);
        }
        try
        {
            if (!IsSite(tab)) LandFloat(); else if (!ReferenceEquals(_floatPage, tab)) HideFloat();
            if (Dead(tab)) LetGo(tab);   // its browser process ended and the notice did not come: made again
            // A view still starting is awaited too: showing it before then found an empty page.
            if (tab.View is null || tab.Opening is { IsCompleted: false })
            {
                LeaveOthers();
                await CreateViewAsync(tab, navigate: true);
            }
            if (!ReferenceEquals(_current, tab) || tab.View is null) return;
            Wake(tab);
            if (_failure is not null) _host.Controls.Remove(_failure);   // an earlier failure message does not cover a tab that opened
            tab.View.Visible = true;
            tab.View.BringToFront();
            if (!_strip.AddressFocused) tab.View.Focus();
            foreach (var other in _tabs) if (other.View is { } v && !ReferenceEquals(other, tab)) v.Visible = false;
            LeaveOthers();
            await ArrangeFloatAsync();
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or IOException or UnauthorizedAccessException or ArgumentException or WebView2RuntimeNotFoundException)
        {
            if (!ReferenceEquals(_current, tab)) return;
            LeaveOthers();
            ShowFailure(ex is WebView2RuntimeNotFoundException
                ? "O navegador embutido do Windows (WebView2) não está instalado neste computador.\nInstale o \"Microsoft Edge WebView2 Runtime\" e abra a Central de novo."
                : "Não foi possível abrir esta aba: " + ex.Message);
        }
    }

    private Label? _failure;
    private void ShowFailure(string text)
    {
        _failure ??= new Label { Dock = DockStyle.Fill, ForeColor = Theme.TextDim, BackColor = _host.BackColor, TextAlign = ContentAlignment.MiddleCenter, Font = Theme.Font("mono", 14f * _s) };
        _failure.Text = text;
        if (!_host.Controls.Contains(_failure)) _host.Controls.Add(_failure);
        _failure.BringToFront();
    }

    private Task<CoreWebView2Environment> EnvironmentAsync()
    {
        var folder = _profile ?? Path.Combine(ClaudeIntegration.DataDirectory, "central-navegador");
        Directory.CreateDirectory(folder);
        return _environment ??= CoreWebView2Environment.CreateAsync(null, folder,
            new CoreWebView2EnvironmentOptions(_browserArguments) { AllowSingleSignOnUsingOSPrimaryAccount = !_settings.Volatile });
    }

    /// <summary>One creation per tab at a time: a call while one is running gets that same task.</summary>
    private Task CreateViewAsync(CentralTab tab, bool navigate)
    {
        if (tab.Opening is { IsCompleted: false } running) return running;
        var task = CreateViewCoreAsync(tab, navigate);
        tab.Opening = task;
        return task;
    }

    private async Task CreateViewCoreAsync(CentralTab tab, bool navigate)
    {
        if (tab.IsT3 || tab.IsOrca || tab.IsHabblaud) return;   // the T3 page lives only in its own host, with its own filters
        var view = new WebView2 { Dock = DockStyle.Fill, DefaultBackgroundColor = Theme.Skin(Color.FromArgb(7, 11, 24)), Visible = false };
        view.GotFocus += (_, _) => AppMenu.DismissActiveForWebViewFocus();
        tab.View = view;
        _host.Controls.Add(view);
        // The AI's browser has a sign-in store of its own: nothing signed in on the other tabs is within its reach.
        CoreWebView2Environment? usedEnvironment = null;
        try
        {
            usedEnvironment = tab.T3Asset?.Environment ?? await (tab.IsBrowser ? BrowserEnvironmentAsync() : EnvironmentAsync());
            await view.EnsureCoreWebView2Async(usedEnvironment);
        }
        catch
        {
            // A failed start leaves nothing behind: the next click on the tab tries again from scratch,
            // instead of finding an empty view and skipping the creation.
            if (ReferenceEquals(tab.View, view)) tab.View = null;
            _host.Controls.Remove(view);
            view.Dispose();
            if (!tab.IsBrowser && _environment is { IsFaulted: true }) _environment = null;
            throw;
        }
        tab.Host = usedEnvironment;
        if (view.IsDisposed || view.CoreWebView2 is not { } core) return;
        core.Settings.IsStatusBarEnabled = false;
        if (tab.IsChat)
        {
            ApplyBrowsingSecuritySettings(tab, core);
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.IsZoomControlEnabled = false;
            core.Settings.AreBrowserAcceleratorKeysEnabled = false;
            core.Settings.AreDefaultContextMenusEnabled = true;
            // The chat page and the app's fonts are files next to the exe, served under a name of their own.
            ConfigureLocalDocument(core);
            CentralSkin.Watch(core);
            core.WebMessageReceived += (_, e) => { if (e.Source.Split('?')[0] == "https://central.quotadesk/chat.html") OnChatMessage(tab, e.WebMessageAsJson); };
            core.NewWindowRequested += (_, e) => { e.Handled = true; if (Web(e.Uri)) AddTab(e.Uri); };
            core.NavigationStarting += (_, e) =>
            {
                if (e.Uri.Split('?', '#')[0] != "https://central.quotadesk/chat.html") { e.Cancel = true; if (Web(e.Uri)) AddTab(e.Uri); return; }
                // The page loads again (a reload, or after its process died): from here on the live events wait for its
                // "ready", and the refill of an older load posts nothing. Before, the buffer began only at "ready".
                if (tab.Loads > 0) StartReload(tab);
            };
            // The page's process died: it loads again, and its "ready" brings back the conversation,
            // running turns and approvals (RestorePageAsync). The whole browser process gone: the view is made anew.
            core.ProcessFailed += (_, e) =>
            {
                var kind = e.ProcessFailedKind;
                if (kind is not (CoreWebView2ProcessFailedKind.RenderProcessExited or CoreWebView2ProcessFailedKind.BrowserProcessExited)) return;
                BeginInvoke(() =>
                {
                    if (view.IsDisposed || !ReferenceEquals(tab.View, view)) return;
                    if (kind == CoreWebView2ProcessFailedKind.BrowserProcessExited) { ChatFallen(tab, view, usedEnvironment); return; }
                    StartReload(tab);
                    if (!CentralT3Host.MayComeBack(tab.Falls, DateTime.UtcNow)) { LeaveChat(tab, null); return; }
                    try { core.Reload(); }
                    catch (Exception ex) when (ex is COMException or InvalidOperationException) { RecreateView(tab, view, usedEnvironment); }
                });
            };
            // The chat over the sites is narrow from its first frame: no sidebar flashing in a 360 px window.
            core.Navigate("https://central.quotadesk/chat.html" + (PanelOf(tab) is null ? "" : FloatSide ? "?float=1&side=1" : "?float=1"));
            return;
        }
        // The browser process of any other page is gone: the dead view goes too, or the tab stays stuck.
        core.ProcessFailed += (_, e) =>
        {
            if (e.ProcessFailedKind != CoreWebView2ProcessFailedKind.BrowserProcessExited || IsDisposed || !IsHandleCreated) return;
            BeginInvoke(() => Fallen(tab, view, usedEnvironment));
        };
        if (tab.T3Asset is { } asset)
        {
            ApplyBrowsingSecuritySettings(tab, core);
            ConfigureT3Asset(tab, core, asset);
            return;
        }
        if (tab.Preview is { } preview)
        {
            ApplyBrowsingSecuritySettings(tab, core);
            ConfigurePreview(tab, core, preview);
            return;
        }
        if (tab.DiffJson is { } changes)
        {
            ApplyBrowsingSecuritySettings(tab, core);
            ConfigureChanges(tab, core, changes);
            return;
        }
        if (tab.IsBrowser)
        {
            ConfigureBrowser(tab, core);
            ApplyBrowsingSecuritySettings(tab, core);
            // Back after its process died, on the page it was showing.
            if (navigate && (AllowedUrl(tab.ResumeAddress) ? tab.ResumeAddress : tab.Url) is { } start && start != "about:blank") core.Navigate(start);
            tab.ResumeAddress = null;
            return;
        }
        ApplyBrowsingSecuritySettings(tab, core);
        if (tab.Id == T3MacId && !T3MacNoticeOnly)   // With no address the tab opens, only the notice (below)
        {
            _macRoute = null;
            _ = IdentifyEnvironmentsAsync();
            // The page follows the Central's colours, and a page that did not load says why in the tab (CentralT3Guide has the words).
            bool Alive() => !IsDisposed && !view.IsDisposed && ReferenceEquals(tab.View, view);
            var started = "";
            var askedAgain = false;
            await PreferSchemeAsync(core, T3Scheme);
            if (!Alive()) return;
            core.NavigationStarting += (_, e) =>
            {
                started = e.Uri;
                _ = PreferSchemeAsync(core, T3Scheme);
            };
            core.NavigationCompleted += (_, e) =>
            {
                if (!Alive()) return;
                var own = CentralT3Policy.ToEnvironment(CentralT3Policy.EnvironmentHostOf(T3MacUrl) ?? "", started);
                // Only what means "nobody answered there": a cancelled or replaced navigation and a download are not it.
                if (own && CentralT3Guide.IsDown(e.IsSuccess, e.WebErrorStatus.ToString(), e.HttpStatusCode)) ShowT3MacDown(tab, core);
                // The Mac was off when the tab was made: once its page loads, ask again which T3 it is, so the tab gets its name.
                else if (own && e.IsSuccess && _macEnvironment is null && !askedAgain) { askedAgain = true; _ = IdentifyEnvironmentsAsync(); }
            };
            core.SourceChanged += (_, _) =>
            {
                if (IsDisposed || view.IsDisposed || !ReferenceEquals(tab.View, view)) return;
                _macRoute = T3Executor.Read(core.Source, new Uri(T3MacUrl));
                _strip.Invalidate();
            };
            await DressT3MacAsync(core, () => !IsDisposed && !view.IsDisposed && ReferenceEquals(tab.View, view));
            if (view.IsDisposed || !ReferenceEquals(tab.View, view)) return;
        }
        // Under the notice the address box keeps the T3's own address, never the notice's "data:…".
        core.SourceChanged += (_, _) => { tab.Address = tab.Notice ? CentralT3Guide.NoticeAddress(_t3MacUrl.Value) : core.Source == "about:blank" ? "" : core.Source; if (ReferenceEquals(_current, tab)) _strip.ShowAddress(); SiteMoved(tab); };
        core.HistoryChanged += (_, _) => { tab.CanBack = core.CanGoBack; tab.CanForward = core.CanGoForward; _strip.Invalidate(); };
        core.Settings.AreHostObjectsAllowed = false;
        core.Settings.AreDevToolsEnabled = false;
        core.PermissionRequested += (_, e) => e.SavesInProfile = false;
        core.LaunchingExternalUriScheme += (_, e) => e.Cancel = true;
        core.FrameNavigationStarting += (_, e) => { if (!OpensWindow(e.Uri) && e.Uri != "about:srcdoc") e.Cancel = true; };
        core.NavigationStarting += (_, e) =>
        {
            // The one page not from the web is the Central's notice in the Mac's T3 tab (ShowT3MacDown,
            // ShowT3MacNotice), let through once. Review of the same day: loaded again (the reload button, F5, Ctrl+R)
            // it used to die here in silence; now that means "try the T3 again", and its link to the Configurações
            // opens them. The rule is CentralT3Guide.Navigation; a tab that never showed a notice is filtered as before.
            var step = CentralT3Guide.Navigation(tab.NoticeNext, tab.Notice, e.Uri, OpensWindow(e.Uri));
            tab.NoticeNext = false;
            if (step is CentralT3Guide.NoticeNav.Web or CentralT3Guide.NoticeNav.Show)
            {
                tab.Notice = step == CentralT3Guide.NoticeNav.Show;
                tab.Loading = true; _strip.Invalidate();
                return;
            }
            e.Cancel = true;
            bool Here() => !view.IsDisposed && ReferenceEquals(tab.View, view);
            if (step == CentralT3Guide.NoticeNav.Retry) Ui(() => { if (Here()) RetryT3Mac(tab, core); });
            else if (step == CentralT3Guide.NoticeNav.Settings) Ui(() => { if (Here()) OpenAppSettings?.Invoke(); });
        };
        core.NavigationCompleted += (_, e) =>
        {
            tab.Loading = false;
            if (e.IsSuccess && !tab.IsBrowser) _navStore.RecordVisit(core.Source, core.DocumentTitle);
            if (e.IsSuccess && tab.Id == T3MacId && !tab.Notice) _ = ProbeT3MacAsync();   // the notice is not the Mac's page: nothing to prove on it
            _strip.Invalidate();
        };
        core.DocumentTitleChanged += (_, _) =>
        {
            if (!tab.IsBrowser) _navStore.UpdateHistoryTitle(core.Source, core.DocumentTitle);
            if (!tab.Closable || _settings.SiteLabels.ContainsKey(tab.Id) || Sites.Any(site => site.Id == tab.Id)) return;
            tab.Title = core.DocumentTitle is { Length: > 0 } title && title != "about:blank" ? title : "Nova aba";
            _strip.Invalidate();
        };
        core.FaviconChanged += async (_, _) =>
        {
            if (!tab.Closable && tab.Id is not ("claudeai" or "chatgpt" or OpenBotId)) return;
            try
            {
                using var stream = await core.GetFaviconAsync(CoreWebView2FaviconImageFormat.Png);
                if (stream is null || stream.Length == 0) return;
                // The tab closed or its page was let go while the icon was read: nothing to keep.
                if (!ReferenceEquals(tab.View, view) || !_tabs.Contains(tab)) return;
                using var source = Image.FromStream(stream);
                var old = tab.Icon;
                tab.Icon = new Bitmap(source);
                old?.Dispose();
                _strip.Invalidate();
                if (CreativeShelf.Remember(tab.Id, tab.Icon)) _shelf?.Invalidate();
            }
            catch (Exception ex) when (ex is COMException or ArgumentException or InvalidOperationException or IOException) { }
        };
        // A link that asks for a new window opens as a tab of its own and stays linked to the page that opened it
        // (sign-in pop-ups depend on that link).
        core.NewWindowRequested += async (_, e) =>
        {
            // The Central has no browser extensions: none of their pages gets a window.
            if (!OpensWindow(e.Uri)) { e.Handled = true; return; }
            // Free control: a link the AI pressed goes on in the same tab, where its message still reaches.
            if (Web(e.Uri) && !e.WindowFeatures.HasSize && _aiBusy > 0 && ReferenceEquals(_aiTab, tab) && _sitePanels.Any(p => p.Turn is { Free: true, Broken: false } t && ReferenceEquals(t.Tab, tab)))
            {
                e.Handled = true;
                core.Navigate(e.Uri);
                return;
            }
            // A window with a size or without the bars is a sign-in; a plain new tab usually is just a link.
            var signIn = e.WindowFeatures is { HasSize: true } or { HasPosition: true } or { ShouldDisplayToolbar: false };
            var deferral = e.GetDeferral();
            // Ours from here on: whatever fails below, no loose Edge window is left behind.
            e.Handled = true;
            CentralTab? child = null;
            var adopted = false;
            try
            {
                var opened = child = AddTab(null, select: false);
                opened.IsPopup = signIn;   // a sign-in window: neither it nor its opener is let go while it is open
                (opened.OpenedBy, opened.OpenedAt, opened.OpenedFrom) = (tab, DateTime.Now, tab.Address);   // the others, for a while: some sign-ins open like a link
                await CreateViewAsync(opened, navigate: false);
                if (_settings.Volatile && BeforeAdoptionForTests is { } barrier) await barrier;
                // The opener or the window went away while the new page started: its event arguments are dead, and
                // writing to them ended the app with an access violation.
                if (IsDisposed || view.IsDisposed || !ReferenceEquals(tab.View, view) || !_tabs.Contains(opened)
                    || opened.View is not { IsDisposed: false, CoreWebView2: { } childCore }) return;
                e.NewWindow = childCore;
                adopted = true;
                Select(opened);
            }
            catch (Exception ex) when (ex is COMException or InvalidOperationException or ArgumentException or IOException) { }
            finally
            {
                // Whatever the clean-up does, the page is still waiting for its answer: Complete always runs.
                try { if (!adopted && child is not null && !IsDisposed && _tabs.Contains(child)) CloseTab(child); }
                catch (Exception ex) { Debug.WriteLine("NewWindowRequested: " + ex); }
                finally
                {
                    try { deferral.Complete(); }
                    catch (Exception ex) when (ex is COMException or InvalidOperationException) { }
                }
            }
        };
        core.WindowCloseRequested += (_, _) => CloseTab(tab);
        core.DownloadStarting += (_, e) =>
        {
            var file = e.DownloadOperation;
            tab.Downloads.Add(file);
            file.StateChanged += (_, _) => { if (file.State != CoreWebView2DownloadState.InProgress) tab.Downloads.Remove(file); };
        };
        FlowCredits.Watch(core);
        _ = PageCredits.Watch(core);
        ClaudeResets.Watch(core);
        tab.Unwatched = true;   // until it is sure
        var watched = await WatchEditsAsync(tab, view, core);
        if (view.IsDisposed || !ReferenceEquals(tab.View, view)) return;
        tab.Unwatched = !watched;
        if (navigate && tab.Id == T3MacId && T3MacNoticeOnly)
        {
            ShowT3MacNotice(tab, core);   // No address the tab opens: why, and where to fix it
            tab.ResumeAddress = null;
        }
        else if (navigate)
        {
            // A tab let go while asleep comes back on the page it was showing, not on its home.
            var to = Web(tab.ResumeAddress) ? tab.ResumeAddress! : tab.Url!;
            try { core.Navigate(to); }
            catch (Exception ex) when (ex is COMException or ArgumentException or InvalidOperationException)
            {
                // Nothing half-made is left behind: the next click tries again, on the same address.
                if (ReferenceEquals(tab.View, view)) { tab.View = null; tab.Opening = null; }
                _host.Controls.Remove(view);
                try { view.Dispose(); } catch (Exception inner) when (inner is COMException or InvalidOperationException or ObjectDisposedException) { }
                throw;
            }
            tab.ResumeAddress = null;
        }
    }

    /// <summary>
    /// A chat page whose browser process is gone: the dead view is closed and a new one made, on a new
    /// browser environment when the old one died with it. Its "ready" refills the conversation; live events wait
    /// until then (StartReload was called first).
    /// </summary>
    private void RecreateView(CentralTab tab, WebView2 view, CoreWebView2Environment? environment)
    {
        if (IsDisposed || !ReferenceEquals(tab.View, view)) return;
        tab.View = null;
        tab.Opening = null;
        _host.Controls.Remove(view);
        try { view.Dispose(); } catch (Exception ex) when (ex is COMException or InvalidOperationException or ObjectDisposedException) { }
        ForgetEnvironment(environment);
        if (!AllPages.Contains(tab)) return;
        if (ReferenceEquals(_floated, tab)) { _floated = null; _ = ArrangeFloatAsync(); return; }
        if (ReferenceEquals(_current, tab)) { _ = ShowAsync(tab); return; }
        _ = CreateViewAsync(tab, navigate: true).ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
    }

    /// <summary>The browser process of a chat page is gone: made anew, within the same limit as any other fall.</summary>
    private void ChatFallen(CentralTab tab, WebView2 view, CoreWebView2Environment? environment)
    {
        StartReload(tab);
        if (CentralT3Host.MayComeBack(tab.Falls, DateTime.UtcNow)) RecreateView(tab, view, environment);
        else LeaveChat(tab, environment);
    }

    /// <summary>
    /// A chat page that keeps dying is closed instead of made again without end; the conversation goes on, and
    /// the page opens again on a click (on its tab, or on the chat button over a site).
    /// </summary>
    private void LeaveChat(CentralTab tab, CoreWebView2Environment? environment)
    {
        ForgetEnvironment(environment);
        if (IsDisposed) return;
        var floated = ReferenceEquals(_floated, tab);
        if (floated) HideFloat();
        Release(tab);
        _strip.Invalidate();
        if (floated) { FloatOpen = false; ShowFloatButton("O chat caiu várias vezes · abrir de novo"); }
        else if (ReferenceEquals(_current, tab)) ShowFailure("Esta conversa caiu várias vezes seguidas.\nClique na aba para abrir de novo.");
    }

    /// <summary>Only the environment that died is replaced: the other tabs on a newer one keep it.</summary>
    private void ForgetEnvironment(CoreWebView2Environment? environment)
    {
        if (environment is null) return;
        if (_environment is { IsCompletedSuccessfully: true } sites && ReferenceEquals(sites.Result, environment)) _environment = null;
        if (_browserEnvironment is { IsCompletedSuccessfully: true } browser && ReferenceEquals(browser.Result, environment)) _browserEnvironment = null;
    }

    private readonly Queue<DateTime> _fallen = new();

    /// <summary>
    /// A site, the Navegador or a preview whose browser process is gone: its dead view is let go
    /// and the tab opens again when chosen; the one in front, at once (at most three times a minute).
    /// </summary>
    private void Fallen(CentralTab tab, WebView2 view, CoreWebView2Environment? environment)
    {
        ForgetEnvironment(environment);
        if (IsDisposed || !ReferenceEquals(tab.View, view)) return;
        LetGo(tab);
        if (!ReferenceEquals(_current, tab) || !Visible || WindowState == FormWindowState.Minimized) return;
        if (CentralT3Host.MayComeBack(_fallen, DateTime.UtcNow)) _ = ShowAsync(tab);
        else ShowFailure("Esta aba caiu várias vezes seguidas.\nClique nela para abrir de novo.");
    }

    /// <summary>The dead view of a page goes, with whatever the AI was doing on it; the conversation of a chat goes on.</summary>
    private void LetGo(CentralTab tab)
    {
        ForgetEnvironment(tab.Host);
        if (tab.IsChat) StartReload(tab);
        foreach (var panel in _sitePanels) if ((panel.Turn ?? panel.Pending) is { } turn && ReferenceEquals(turn.Tab, tab)) EndTurn(panel);
        if (ReferenceEquals(_floatPage, tab)) FillPage();
        Release(tab);
        _strip.Invalidate();
    }

    private static bool Web(string? url) => url is not null && (url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("http://", StringComparison.OrdinalIgnoreCase));

    /// <summary>What a site may open as a tab of its own: anything but a browser extension page.</summary>
    internal static bool OpensWindow(string? url) => url == "about:blank" || AllowedUrl(url);

    // ---------------------------------------------------------------- browser commands (from the strip)

    internal void Navigate(string text)
    {
        if (_current.IsChat || _current.IsT3 || _current.IsOrca || _current.IsHabblaud || _current.IsFilePreview || _current.DiffJson is not null || CoreOf(_current) is not { } core) return;
        text = text.Trim();
        if (text.Length == 0) return;
        var url = Web(text) ? text
            : !text.Contains(' ') && text.Contains('.') ? "https://" + text
            : "https://www.google.com/search?q=" + Uri.EscapeDataString(text);
        try { core.Navigate(url); _current.View!.Focus(); }
        catch (Exception ex) when (ex is ArgumentException or COMException or InvalidOperationException) { }
    }

    internal void Back() => OnPage(core => { if (core.CanGoBack) core.GoBack(); });
    internal void Forward() => OnPage(core => { if (core.CanGoForward) core.GoForward(); });
    // On the notice of the Mac's T3, "reload" is "try the T3 again" (before, it reloaded the notice, which the filter refused).
    internal void Reload() => OnPage(core => { if (_current.Loading) core.Stop(); else if (_current.Notice) RetryT3Mac(_current, core); else core.Reload(); });
    internal void Home() { if (!_current.Closable && _current.Url is { } url) OnPage(core => core.Navigate(url)); }

    /// <summary>A browser button on the page in front; one that just died does nothing.</summary>
    private void OnPage(Action<CoreWebView2> act)
    {
        try { if (CoreOf(_current) is { } core) act(core); }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or ArgumentException) { }
    }

    internal void OpenOutside()
    {
        if (!Web(_current.Address)) return;
        try { Process.Start(new ProcessStartInfo(_current.Address) { UseShellExecute = true })?.Dispose(); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { }
    }

    private static void ConfigureLocalDocument(CoreWebView2 core)
    {
        core.Settings.AreHostObjectsAllowed = false;
        core.SetVirtualHostNameToFolderMapping("central.quotadesk", Path.Combine(AppContext.BaseDirectory, "central"), CoreWebView2HostResourceAccessKind.Deny);
        core.SetVirtualHostNameToFolderMapping("fonts.quotadesk", Path.Combine(AppContext.BaseDirectory, "fonts"), CoreWebView2HostResourceAccessKind.Allow);
        core.PermissionRequested += (_, e) =>
        {
            e.SavesInProfile = false;
            e.State = e.PermissionKind == CoreWebView2PermissionKind.Microphone &&
                Uri.TryCreate(e.Uri, UriKind.Absolute, out var origin) && origin.GetLeftPart(UriPartial.Authority) == "https://central.quotadesk"
                ? CoreWebView2PermissionState.Allow : CoreWebView2PermissionState.Deny;
            e.Handled = true;
        };
        core.LaunchingExternalUriScheme += (_, e) => e.Cancel = true;
        core.FrameNavigationStarting += (_, e) => e.Cancel = true;
        core.DownloadStarting += (_, e) => e.Cancel = true;
    }

    internal static bool IsRegularBrowsingTab(CentralTab tab) =>
        !tab.IsChat && !tab.IsBrowser && !tab.IsT3 && !tab.IsOrca && !tab.IsHabblaud && !tab.IsFilePreview && tab.DiffJson is null;

    private void ApplyBrowsingSecuritySettings(CentralTab tab, CoreWebView2 core)
    {
        var allowPasswords = IsRegularBrowsingTab(tab) && _settings.BrowserSavePasswords;
        core.Settings.IsGeneralAutofillEnabled = allowPasswords;
        core.Settings.IsPasswordAutosaveEnabled = allowPasswords;
        try
        {
            if (core.Profile is { } profile)
            {
                if (IsRegularBrowsingTab(tab))
                {
                    profile.IsGeneralAutofillEnabled = allowPasswords;
                    profile.IsPasswordAutosaveEnabled = allowPasswords;
                    profile.PreferredTrackingPreventionLevel = CoreWebView2TrackingPreventionLevel.Basic;
                }
                else if (tab.IsBrowser)
                {
                    profile.IsGeneralAutofillEnabled = false;
                    profile.IsPasswordAutosaveEnabled = false;
                }
            }
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException) { }
    }

    internal void ToggleBrowserSavePasswords()
    {
        _settings.BrowserSavePasswords = !_settings.BrowserSavePasswords;
        if (!_settings.Volatile) _settings.Save();
        foreach (var tab in AllPages)
        {
            if (CoreOf(tab) is { } core && IsRegularBrowsingTab(tab))
                ApplyBrowsingSecuritySettings(tab, core);
        }
        _strip.Invalidate();
    }

    internal bool CurrentTabBookmarked => AllowedUrl(_current.Address) && _navStore.IsBookmarked(_current.Address);

    internal bool ToggleCurrentBookmark()
    {
        if (!AllowedUrl(_current.Address)) return false;
        var added = _navStore.ToggleBookmark(_current.Address, _current.Title);
        _strip.Invalidate();
        return added;
    }

    internal void OpenUrlInTab(string url, bool newTab)
    {
        if (CentralBrowserStore.NormalizeUrl(url) is not { } clean) return;
        if (newTab || !IsRegularBrowsingTab(_current))
        {
            AddTab(clean);
            return;
        }
        Navigate(clean);
    }

    internal void OpenBrowserLibrary(bool history)
    {
        if (_library is { IsDisposed: false } existing)
        {
            existing.SwitchMode(history);
            if (existing.WindowState == FormWindowState.Minimized) existing.WindowState = FormWindowState.Normal;
            if (!existing.Visible) existing.Show(this);
            existing.Activate();
            return;
        }
        var form = new BrowserLibraryForm(_navStore, (url, inNewTab) => OpenUrlInTab(url, inNewTab), history);
        form.FormClosed += (_, _) => { if (ReferenceEquals(_library, form)) _library = null; };
        _library = form;
        if (Visible && Left > -10000)
        {
            var area = System.Windows.Forms.Screen.FromControl(this).WorkingArea;
            var x = Math.Clamp(Left + (Width - form.Width) / 2, area.Left, Math.Max(area.Left, area.Right - form.Width));
            var y = Math.Clamp(Top + (Height - form.Height) / 2, area.Top, Math.Max(area.Top, area.Bottom - form.Height));
            form.StartPosition = FormStartPosition.Manual;
            form.Location = new Point(x, y);
        }
        form.Show(this);
    }

    private void OnNavStoreChanged()
    {
        if (IsDisposed || !IsHandleCreated) return;
        BeginInvoke(() => { if (!IsDisposed) _strip.Invalidate(); });
    }

    // ---------------------------------------------------------------- chat tabs

    private static string AgentName(CentralTab tab, ChatBackend chat) =>
        tab.Agents.FirstOrDefault(a => ReferenceEquals(a.Chat, chat)).Agent ?? tab.Id;

    private void Wire(CentralTab tab)
    {
        // The table's log could not be written: said on the page, once per run of failures.
        if (tab.Mesa is { } logged) logged.LogFailed += text => Ui(() => Post(tab, new { t = "hint", text, kind = "err" }));
        // Every message to the page says which agent it is about; a tab with one agent ignores that.
        foreach (var (agent, chat) in tab.Agents)
        {
            var tag = "\"agent\":\"" + agent + "\",";
            // Approval requests are kept until answered, so a reloaded page shows them again.
            // Lines that arrive while the page is being refilled wait in HoldLine and go out after it.
            // At a table, each event uses the shared monotonic sequence number and stays retained until said persists.
            chat.Line += line => Ui(() =>
            {
                NoteAsk(chat, line);
                var json = "{\"t\":\"line\"," + tag + "\"data\":" + line + "}";
                var seq = tab.NextSeq();
                var turn = _runTurnInfo.TryGetValue(chat, out var rt) ? rt.Turn : TurnOf(chat);
                RecordMesaEvent(tab, chat, agent, turn, "line", json, seq);
                if (!HoldLine(tab, json, seq)) EnqueuePost(tab, json, seq);
            });
            void Send(string json, string kind = "info")
            {
                var seq = tab.NextSeq();
                var turn = _runTurnInfo.TryGetValue(chat, out var rt) ? rt.Turn : TurnOf(chat);
                RecordMesaEvent(tab, chat, agent, turn, kind, json, seq);
                if (!HoldLine(tab, json, seq)) EnqueuePost(tab, json, seq);
            }
            // Explicit terminal result from backend.
            chat.TurnOutcome += outcome => Ui(() => { if (_turnStops.ContainsKey(chat)) _turnOutcome[chat] = outcome; });
            // An error during a turn means it did not end well: no automatic handoff from it.
            chat.Error += text => Ui(() => { if (_turnStops.ContainsKey(chat)) _turnFailed.Add(chat); Send(JsonSerializer.Serialize(new { t = "error", agent, text }), "error"); });
            chat.Info += json => Ui(() => Send(json.StartsWith('{') ? "{" + tag + json[1..] : json, "info"));
            chat.Running += on => Ui(() =>
            {
                // How the turn ended, as the backend explicitly confirms:
                // explicit success (true), explicit failure/interruption (false), or unknown/unconfirmed (null).
                int activeTurn;
                bool? finalOutcome = null;
                if (on && !_turnStops.ContainsKey(chat))
                {
                    _turnFailed.Remove(chat); _turnOutcome.Remove(chat); _turnStops[chat] = StopsOf(chat);
                    activeTurn = TurnOf(chat);
                    _runTurnInfo[chat] = (tab.Mesa?.Id, activeTurn, tab.OpenGen);
                    var runOn = JsonSerializer.Serialize(new { t = "running", agent, on = true, turn = activeTurn });
                    Send(runOn, "running_on");
                }
                else if (!on)
                {
                    var started = _turnStops.Remove(chat, out var stopsThen);
                    var hadFail = _turnFailed.Remove(chat);
                    var hadOutcome = _turnOutcome.Remove(chat, out var explicitOutcome);
                    finalOutcome = !started || hadFail || stopsThen != StopsOf(chat) || explicitOutcome == false
                        ? false
                        : hadOutcome ? explicitOutcome : null;
                    _turnOk[chat] = finalOutcome == true;
                    activeTurn = TurnOf(chat);
                    if (_runTurnInfo.Remove(chat, out var ran))
                    {
                        activeTurn = ran.Turn;
                        NoteTurnResult(chat, ran.MesaId, ran.Turn, ran.Gen, finalOutcome);
                    }
                    // Retain the finished turn's timeline in Mesa until ConfirmSaidPersisted.
                    var runOff = JsonSerializer.Serialize(new { t = "running", agent, on = false, turn = activeTurn });
                    Send(runOff, "running_off");
                }
                else
                {
                    Send(JsonSerializer.Serialize(new { t = "running", agent, on, turn = TurnOf(chat) }), on ? "running_on" : "running_off");
                }
                _strip.SetBusy(tab.Id, Panes(tab.Id).Any(Occupied));
                if (on) return;
                // An automatic handoff that waited for the backend's word on this turn.
                if (_pendingPass.Remove(chat, out var decide)) decide(finalOutcome);
                ForgetAsks(chat);   // requests do not outlive their turn
                tab.Mesa?.NoteSession(agent, chat.SessionId);
                _ = LoadSessionsAsync(tab);
                // A conversation that ended in the background: the list on screen learns of it too.
                if (!_tabs.Contains(tab) && _tabs.FirstOrDefault(t => t.Id == tab.Id) is { } front) _ = LoadSessionsAsync(front);
            });
        }
    }

    // ---------------------------------------------------------------- several conversations alive in one tab
    // Asked for by user : while an agent answers, the user opens another conversation (or starts a
    // new one) and the first goes on working. Each living conversation keeps its own page and its own agents; the
    // one that leaves the screen is parked, and comes back as it was when its line in the list is clicked.

    private IEnumerable<CentralTab> Panes(string id) => _tabs.Where(t => t.Id == id).Concat(_parked.Where(t => t.Id == id));

    /// <summary>
    /// Working, or holding a message accepted but not yet with the backend: a reserved agent (waiting for
    /// the folder's mark, a model or effort change) counts as busy, so an open meanwhile goes to a page of its own.
    /// UI thread only.
    /// </summary>
    private bool Occupied(CentralTab tab) => tab.Agents.Any(a => a.Chat.Busy || _reserved.Contains(a.Chat));

    /// <summary>{ claude: { used, label, resets }, codex: {...} } from the panel's last reading (the tightest window of each).</summary>
    internal static object QuotasMessage(IReadOnlyList<AgentStatus> agents)
    {
        var map = new Dictionary<string, object>();
        foreach (var a in agents.Where(a => Mesa.AgentIds.Contains(a.Id)))
            if (QuotaBoard.Tightest(a) is { } w && !a.Quota.Stale)
                map[a.Id] = new { used = Math.Round(w.Used), label = w.Label, resets = w.ResetsAt };
        return new { t = "quotas", agents = map };
    }

    private string _quotasJson = "";

    private void PostQuotas()
    {
        if (IsDisposed) return;
        var json = JsonSerializer.Serialize(QuotasMessage(QuotaBoard.Agents));
        if (json == _quotasJson) return;
        _quotasJson = json;
        foreach (var tab in AllPages.Where(t => t.Mesa is not null && t.PageReady)) Post(tab, json);
    }
    /// <summary>A conversation is working somewhere (an automatic update waits for it to finish).</summary>
    public bool AnyChatBusy => AllPages.Any(Occupied);

    private static string? ConversationOf(CentralTab tab) => tab.Mesa is { } mesa ? mesa.Id : tab.OpenId ?? tab.Chat?.SessionId;

    /// <summary>A new conversation of the same kind, with the same choices (folder, model, effort, permission).</summary>
    private CentralTab Fresh(CentralTab like)
    {
        static ChatBackend Copy(ChatBackend from) => from switch
        {
            ClaudeChat => new ClaudeChat { Cwd = from.Cwd, Model = from.Model, Mode = from.Mode, Effort = from.Effort },
            _ => new CodexChat { Cwd = from.Cwd, Model = from.Model, Mode = from.Mode, Effort = from.Effort }
        };
        Mesa? newMesa = null;
        if (like.Mesa is { } mesa)
        {
            newMesa = new Mesa(Copy(mesa.Claude), Copy(mesa.Codex), Path.GetDirectoryName(mesa.LogFile)!);
            foreach (var (agentId, role) in mesa.SnapshotRoles()) newMesa.SetRole(agentId, role, logChange: false);
        }
        var tab = newMesa is not null
            ? new CentralTab { Id = like.Id, Title = like.Title, Accent = like.Accent, Mesa = newMesa }
            : new CentralTab { Id = like.Id, Title = like.Title, Accent = like.Accent, Chat = Copy(like.Chat!) };
        Wire(tab);
        return tab;
    }

    /// <summary>
    /// A tab that goes away: every open, fork or history read still pending is dropped (its token moves
    /// on), nothing waits to open on its page, and a send still waiting is not delivered.
    /// </summary>
    private static void Retire(CentralTab tab)
    {
        tab.Gone = true;
        tab.PageReady = false;
        tab.OpenGen++;
        tab.OpeningGen = 0;
        tab.PendingOpen = null;
    }

    /// <summary>Ends a conversation's agents and closes its page.</summary>
    private void Discard(CentralTab tab)
    {
        _parked.Remove(tab);
        Retire(tab);
        if (ReferenceEquals(_floated, tab)) _floated = null;
        var chats = tab.Agents.Select(a => a.Chat).ToArray();
        foreach (var chat in chats)
        {
            ForgetAsks(chat);   //
            _reserved.Remove(chat); _turnFailed.Remove(chat); _turnOutcome.Remove(chat); _turnStops.Remove(chat); _turnOk.Remove(chat); _pendingPass.Remove(chat);
            _folderShots.Remove(chat); _markDropped.Remove(chat);
            ForgetTurns(chat);
        }
        ClearTabTimeline(tab);
        tab.PostQueue.Clear();
        _held.Remove(tab);
        _ = Task.Run(() => { foreach (var chat in chats) try { chat.Dispose(); } catch (Exception) { } });
        if (tab.View is { } view)
        {
            _host.Controls.Remove(view);
            try { view.Dispose(); } catch (Exception ex) when (ex is COMException or InvalidOperationException) { }
            tab.View = null;
        }
    }

    /// <summary>Puts <paramref name="pane"/> on screen where <paramref name="front"/> was. What was on screen goes on in the background while it works or waits for an approval; idle, it is closed (its conversation is in the list).</summary>
    private void Bring(CentralTab front, CentralTab pane)
    {
        var index = _tabs.IndexOf(front);
        if (index < 0 || ReferenceEquals(front, pane)) return;
        _parked.Remove(pane);
        _tabs[index] = pane;
        if (Occupied(front) || front.State == "ask")
        {
            front.ParkedAt = DateTime.UtcNow;
            _parked.Add(front);
            if (front.View is { } view) view.Visible = false;
        }
        else Discard(front);
        // Finished conversations kept in the background: the oldest go first.
        foreach (var old in _parked.Where(p => p.Id == pane.Id && !Occupied(p) && p.State != "ask").OrderByDescending(p => p.ParkedAt).Skip(MaxIdleParked).ToArray()) Discard(old);
        if (ReferenceEquals(_current, front)) Select(pane); else _strip.Arrange();
        if (_current.IsBrowser) _ = ArrangeFloatAsync();   // the chat over the browser follows the conversation picked in it
        pane.ListJson = "";
        _ = LoadSessionsAsync(pane);
        PostOthers(pane.Id);
        _strip.SetBusy(pane.Id, Panes(pane.Id).Any(Occupied));
    }

    /// <summary>
    /// A request to leave the conversation on screen (open another, start a new one). True: it was taken care of here —
    /// the conversation asked for is alive in the background and came back, or the one on screen is working and the
    /// request went to a new page (<paramref name="prepare"/> sets it up). False: the tab is free, do it in place.
    /// </summary>
    private bool Elsewhere(CentralTab tab, string? id, Action<CentralTab> prepare)
    {
        if (PanelOf(tab) is not null)
        {
            if (id is null && !Occupied(tab)) return false;
            Post(tab, new { t = "hint", text = id is null ? "Espere a resposta terminar, ou pare-a, para começar outra conversa." : "Abra esta conversa na aba do chat." });
            return true;
        }
        if (!_tabs.Contains(tab)) return true;   // a page in the background is not on screen: it has no say in this
        if (id is not null && _parked.FirstOrDefault(p => p.Id == tab.Id && ConversationOf(p) == id) is { } alive) { Bring(tab, alive); return true; }
        var busy = Occupied(tab) || tab.State == "ask";
        if (!busy) return false;
        if (id is not null && id == ConversationOf(tab)) return true;   // it is the one on screen
        if (Panes(tab.Id).Count(p => Occupied(p) || p.State == "ask") >= MaxWorking)
        {
            Post(tab, new { t = "hint", text = "Já há " + MaxWorking + " conversas trabalhando aqui. Espere uma terminar, ou pare uma delas." });
            return true;
        }
        var pane = Fresh(tab);
        prepare(pane);
        Bring(tab, pane);
        return true;
    }

    /// <summary>Every page of a tab (on screen and in the background) redraws its list: after a rename, archive or removal.</summary>
    private void RefreshLists(string id)
    {
        ForgetIndex(id);   // the change was made here: the folders are walked again
        foreach (var pane in Panes(id).Where(p => p.PageReady).ToArray()) { pane.ListJson = ""; _ = LoadSessionsAsync(pane); }
    }

    /// <summary>Tells the page on screen which other conversations of its tab are alive in the background, and how each is doing.</summary>
    private void PostOthers(string id)
    {
        if (_tabs.FirstOrDefault(t => t.Id == id) is not { } front) return;
        Post(front, new
        {
            t = "others",
            items = _parked.Where(p => p.Id == id && p.State is "busy" or "ask" or "done" or "err")
                .Select(p => new { pane = p.Key, id = ConversationOf(p), state = Occupied(p) && p.State is "done" or "err" ? "busy" : p.State, title = p.StateTitle }).ToArray()
        });
    }

    private void Ui(Action action)
    {
        if (IsDisposed || !IsHandleCreated) return;
        try { BeginInvoke(action); } catch (Exception ex) when (ex is ObjectDisposedException or InvalidOperationException) { }
    }

    /// <summary>
    /// Atomic 3-state gate between UI commit and timeout: once the timeout claims <paramref name="timeoutMs"/>,
    /// a late UI callback cannot run <paramref name="commit"/> anymore; if UI already began, caller waits for its result.
    /// </summary>
    internal static async Task<bool> RunAtomicUiCommitAsync(Action<Action> postToUi, Func<bool> evaluateAndCommit, int timeoutMs = 5000)
    {
        var answer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var state = 0; // 0 = pending, 1 = UI committed/evaluating, 2 = timed out
        try
        {
            postToUi(() =>
            {
                if (Interlocked.CompareExchange(ref state, 1, 0) != 0)
                {
                    answer.TrySetResult(false);
                    return;
                }
                var ok = false;
                try { ok = evaluateAndCommit(); }
                finally { answer.TrySetResult(ok); }
            });
        }
        catch (Exception ex) when (ex is ObjectDisposedException or InvalidOperationException) { return false; }
        var done = await Task.WhenAny(answer.Task, Task.Delay(timeoutMs)).ConfigureAwait(false);
        if (done != answer.Task)
        {
            if (Interlocked.CompareExchange(ref state, 2, 0) == 0) return false;
        }
        return await answer.Task.ConfigureAwait(false);
    }

    /// <summary>
    /// Runs <paramref name="commit"/> on the UI thread under the same exclusion as session switches:
    /// verifies the tab is still alive, on <paramref name="gen"/>, with no opening in flight, on <paramref name="conversation"/>
    /// and folder <paramref name="cwd"/>. Returns true only when accepted.
    /// </summary>
    private Task<bool> CommitIfBoundAsync(CentralTab tab, int gen, string? conversation, string cwd, Func<bool> canAccept, Action commit)
    {
        if (IsDisposed || !IsHandleCreated) return Task.FromResult(false);
        return RunAtomicUiCommitAsync(
            act => BeginInvoke(act),
            () =>
            {
                var ok = !IsDisposed && !tab.Gone && tab.OpenGen == gen && tab.OpeningGen == 0
                    && (conversation is null || ConversationOf(tab) == conversation)
                    && tab.Agents.Any(a => string.Equals(a.Chat.Cwd, cwd, StringComparison.OrdinalIgnoreCase))
                    && canAccept();
                if (ok) commit();
                return ok;
            });
    }

    private const string Unbound = "A conversa mudou antes de a mensagem sair; ela não foi enviada. Envie de novo nesta conversa.";

    private void Post(CentralTab tab, object message) => Post(tab, JsonSerializer.Serialize(message));

    private void Post(CentralTab tab, string json)
    {
        // A page the timer does not look at keeps the old way: everything that waited goes out now.
        if (tab.PostQueue.Count > 0 && !AllPages.Contains(tab)) FlushTabQueue(tab, int.MaxValue);
        PostInOrder(tab, json);
        if (tab.PostQueue.Count > 0 && !IsDisposed && !_postFlush.Enabled) _postFlush.Start();
    }

    /// <summary>Marks a message that waited its turn behind queued lines: it belongs to the page it was written for.</summary>
    internal const long DirectSeq = long.MinValue;
    /// <summary>The most text one packet carries: 64 lines of an agent can be megabytes each.</summary>
    internal const int PostChunkChars = 1_000_000;

    /// <summary>
    /// (A-001): a direct message used to push the page's whole backlog out first, in this one callback of the
    /// window's thread (thousands of lines after a burst). Now at most one packet goes out here (as a tick of the 16 ms
    /// timer would send); if lines are still waiting, the message takes its place behind them and the timer goes on
    /// draining. The page gets everything in the very same order.
    /// </summary>
    internal static void PostInOrder(CentralTab tab, string json, Action<string>? sinkForTests = null)
    {
        if (sinkForTests is null && !tab.PageReady) { tab.PostQueue.Clear(); return; }
        if (tab.PostQueue.Count > 0) FlushTabQueue(tab, PostChunkLimit, sinkForTests);
        if (tab.PostQueue.Count > 0) { tab.PostQueue.Add((json, DirectSeq)); return; }
        if (sinkForTests is not null) sinkForTests(json);
        else PostDirect(tab, json);
    }

    private void EnqueuePost(CentralTab tab, string json, long seq = -1)
    {
        if (IsDisposed || tab.Gone || !tab.PageReady) return;
        tab.PostQueue.Add((json, seq));
        if (!_postFlush.Enabled) _postFlush.Start();
    }

    private void FlushPendingPosts()
    {
        if (IsDisposed) { _postFlush.Stop(); return; }
        var remaining = false;
        foreach (var tab in AllPages.ToArray())
        {
            if (tab.Gone || !tab.PageReady) { tab.PostQueue.Clear(); continue; }
            if (tab.PostQueue.Count > 0) FlushTabQueue(tab, PostChunkLimit);
            if (tab.PostQueue.Count > 0) remaining = true;
        }
        if (!remaining) _postFlush.Stop();
    }

    internal static void FlushTabQueue(CentralTab tab, int chunkLimit, Action<string>? sinkForTests = null)
    {
        if (sinkForTests is null && (!tab.PageReady || tab.PostQueue.Count == 0)) { if (!tab.PageReady) tab.PostQueue.Clear(); return; }
        while (tab.PostQueue.Count > 0)
        {
            // (A-001): a packet also ends at PostChunkChars of text (always at least one message).
            var most = Math.Min(tab.PostQueue.Count, Math.Max(1, Math.Min(chunkLimit, PostChunkLimit)));
            var take = 0;
            for (long chars = 0; take < most; take++)
            {
                chars += tab.PostQueue[take].Json.Length;
                if (take > 0 && chars > PostChunkChars) break;
            }
            string payload;
            if (take == 1)
            {
                payload = tab.PostQueue[0].Json;
                tab.PostQueue.RemoveAt(0);
            }
            else
            {
                var sb = new System.Text.StringBuilder("{\"t\":\"batch\",\"items\":[");
                for (var i = 0; i < take; i++)
                {
                    if (i > 0) sb.Append(',');
                    sb.Append(tab.PostQueue[i].Json);
                }
                sb.Append("]}");
                tab.PostQueue.RemoveRange(0, take);
                payload = sb.ToString();
            }
            if (sinkForTests is not null) sinkForTests(payload);
            else PostDirect(tab, payload);
            if (chunkLimit <= PostChunkLimit) break;
        }
    }

    private static void PostDirect(CentralTab tab, string json)
    {
        if (!tab.PageReady) return;
        try { tab.View?.CoreWebView2?.PostWebMessageAsJson(json); }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or ObjectDisposedException or ArgumentException) { }
    }

    private static readonly ChatChoice[] ClaudeModes =
    [
        new("", "Permissão padrão", "Usa o modo de permissão já configurado no seu Claude Code."),
        new("auto", "Automático", "Age sozinho; um verificador barra só o que parecer arriscado."),
        new("bypassPermissions", "Ignorar permissões", "Não pergunta nada. Use só em pastas em que você confia no que vai ser feito."),
        new("default", "Perguntar antes de agir", "Pede sua aprovação para editar arquivos e rodar comandos."),
        new("acceptEdits", "Aceitar edições", "Edita arquivos sem perguntar; comandos ainda pedem aprovação."),
        new("plan", "Só planejar", "Lê e monta um plano, sem alterar nada."),
    ];
    private static readonly ChatChoice[] CodexModes =
    [
        new("workspace-write", "Automático no projeto", "Age sozinho dentro da pasta do projeto; pede aprovação só para sair dela ou usar a rede."),
        new("full", "Acesso total", "Sem área protegida e sem perguntas: pode escrever e rodar comandos em qualquer lugar."),
        new("untrusted", "Perguntar antes de agir", "Pede sua aprovação antes de rodar comandos e alterar arquivos."),
        new("read-only", "Só leitura", "Lê e responde; para alterar algo, pede aprovação."),
    ];

    private static readonly ChatChoice[] Efforts =
    [
        new("low", "Baixo", "Mais rápido, pensa menos."),
        new("medium", "Médio"),
        new("high", "Alto"),
        new("xhigh", "Extra alto"),
        new("max", "Max", "Mais lento, pensa mais; gasta mais da cota."),
    ];

    private List<ChatChoice> Models(string agent, ChatBackend chat)
    {
        if (agent == "codex")
        {
            var list = CodexChat.Models();
            if (list.Count > 0 && !list.Any(m => m.Id == chat.Model))
                chat.Model = CodexChat.ConfiguredModel() is { } configured && list.Any(m => m.Id == configured) ? configured : list[0].Id;
            return list;
        }
        // Claude Code lists its models when it first answers; until then, the names it always accepts.
        return _settings.ClaudeModels.Count > 0 ? _settings.ClaudeModels
            : [new("default", "Modelo padrão"), new("fable", "Fable"), new("opus", "Opus"), new("sonnet", "Sonnet"), new("haiku", "Haiku")];
    }

    /// <summary>What the page needs to know about one agent before the first message.</summary>
    private object InitOf(string agent, ChatBackend chat, Mesa? mesa = null)
    {
        var exe = chat.Executable;
        var modes = agent == "claude"
            ? ClaudeModes.Select(c => c.Id.Length == 0 ? c with { Label = "Permissão: " + ClaudeChat.DefaultModeName() } : c)
            : CodexModes;
        var statusText = exe is null
            ? (agent == "claude" ? "Claude Code não instalado" : "Codex não instalado")
            : (agent == "claude" ? "Claude Code deste PC" : "Codex deste PC");
        return new
        {
            t = "init", provider = agent, logo = LogoUrl(agent + "-logo.png"), models = Choices(Models(agent, chat)), model = chat.Model ?? "default",
            modes = Choices(modes),
            mode = chat.Mode ?? "", efforts = Choices(Efforts), effort = chat.Effort ?? "", cwd = chat.Cwd,
            available = exe is not null,
            modeDefault = agent == "claude" ? ClaudeChat.DefaultModeName() : null, scratch = Scratch,
            role = mesa?.RoleOf(agent) ?? "Livre",
            statusText
        };
    }

    /// <summary>A choice of the message box, kept for the next opening (the table's "no questions" modes are not kept).</summary>
    private void Keep(CentralTab tab, string agent, string what, string? value)
    {
        if (PanelOf(tab) is not null)
            switch (what)   // the site chat keeps choices of its own; its permission is fixed
            {
                case "model": if (agent == "claude") _settings.SiteClaudeModel = value; else _settings.SiteCodexModel = value; break;
                case "effort": if (agent == "claude") _settings.SiteClaudeEffort = value; else _settings.SiteCodexEffort = value; break;
            }
        else if (tab.Mesa is not null)
            switch (what)
            {
                case "model": if (agent == "claude") _settings.MesaClaudeModel = value; else _settings.MesaCodexModel = value; break;
                case "effort": if (agent == "claude") _settings.MesaClaudeEffort = value; else _settings.MesaCodexEffort = value; break;
                case "mode" when value is not ("bypassPermissions" or "full"): if (agent == "claude") _settings.MesaClaudeMode = value; else _settings.MesaCodexMode = value; break;
                case "role": if (agent == "claude") _settings.MesaClaudeRole = value; else _settings.MesaCodexRole = value; break;
            }
        else
            switch (what)
            {
                case "model": if (agent == "claude") _settings.ClaudeModel = value; else _settings.CodexModel = value; break;
                case "effort": if (agent == "claude") _settings.ClaudeEffort = value; else _settings.CodexEffort = value; break;
                case "mode": if (agent == "claude") _settings.ClaudeMode = value; else _settings.CodexMode = value; break;
            }
        _settings.Save();
    }

    /// <summary>
    /// One agent's message goes to the other, because the user sent it across (or automatic handoff forwarded it).
    /// The receiving agent gets it labelled as the other agent's, with that text fenced as quoted content. After
    /// <see cref="Mesa.MaxStreak"/> crossings in a row with no message from the user, nothing is sent until the user says to go on.
    /// </summary>
    private void Handoff(CentralTab tab, Mesa mesa, string? from, string? to, string request, string quote, bool goOn, string approval = "manual", string? reason = null,
        string? model = null, string? effort = null)
    {
        if (from is null || to is null || from == to || mesa.Agent(from) is null || mesa.Agent(to) is not { } target) return;
        if (tab.OpeningGen != 0) { Post(tab, new { t = "handoff", ok = false, from, to, text = "A mesa ainda está abrindo; nada foi passado. Tente de novo em um instante." }); return; }
        // A send being prepared for the same agent counts as working: the second one is refused out loud.
        if (target.Busy || _reserved.Contains(target)) { Post(tab, new { t = "handoff", ok = false, from, to, text = "O " + Mesa.Name(to) + " ainda está trabalhando. Espere terminar, ou pare, antes de passar outra tarefa." }); return; }
        if (!Directory.Exists(target.Cwd)) { Post(tab, new { t = "handoff", ok = false, from, to, text = "A pasta de trabalho não existe mais." }); return; }
        if (!goOn && !mesa.CanPass) { Post(tab, new { t = "handoff", ok = false, limit = Mesa.MaxStreak, from, to }); return; }
        var (setModel, setEffort, refused) = HandoffChoice(to, target, model, effort);
        var nextModel = setModel ?? target.Model;
        var nextEffort = setEffort ?? target.Effort;
        var text = Mesa.Compose(from, to, request, quote, Mesa.UserName, mesa.RoleOf(to));
        var before = MarkFolder(tab, target);
        var stops = StopsOf(target);
        _reserved.Add(target);   // until the destination accepts on UI thread after snapshot
        var (acceptedGen, acceptedIn, acceptedCwd) = (tab.OpenGen, ConversationOf(tab), target.Cwd);
        Task.Run(async () =>
        {
            try
            {
                var marked = await AwaitMarkAsync(target, before, stops);
                if (!marked)
                {
                    Ui(() => { if (!tab.Gone) Post(tab, new { t = "handoff", ok = false, from, to, text = "A passagem foi interrompida antes de começar." }); });
                    return;
                }
                var limitHit = false;
                // Publish Passed, advance streak and persist/apply model/effort only after destination accepts.
                var accepted = await CommitIfBoundAsync(tab, acceptedGen, acceptedIn, acceptedCwd,
                    () =>
                    {
                        if (!ReferenceEquals(tab.Mesa, mesa) || target.Busy) return false;
                        if (goOn && !mesa.CanPass) mesa.Continue();
                        if (!mesa.CanPass) { limitHit = true; return false; }
                        return true;
                    },
                    () =>
                    {
                        if (setModel is not null) { target.Model = nextModel; Keep(tab, to, "model", nextModel); target.ModelChanged(); }
                        if (setEffort is not null) { target.Effort = nextEffort; Keep(tab, to, "effort", nextEffort); target.EffortChanged(); }
                        mesa.Passed(from, to, request, text, approval, reason, tab.NextSeq());
                        Post(tab, new { t = "handoff", ok = true, from, to, request, quote, text, count = mesa.Streak, limit = Mesa.MaxStreak, approval, reason,
                            model = setModel, effort = setEffort, refused });
                    });
                if (accepted) target.Send(text, []);
                else Ui(() =>
                {
                    if (tab.Gone) return;
                    if (limitHit) Post(tab, new { t = "handoff", ok = false, limit = Mesa.MaxStreak, from, to });
                    else Post(tab, new { t = "handoff", ok = false, from, to, text = Unbound });
                });
            }
            finally { Ui(() => _reserved.Remove(target)); }
        });
    }

    // Agents with a send or a handoff being prepared (the folder's mark, a new model or effort): reserved from the
    // moment the host takes the message until the backend has the turn. UI thread only.
    private readonly HashSet<ChatBackend> _reserved = [];
    // How each agent's turn ended, as its backend reported it: errors seen and Parar counted while it
    // ran. The automatic handoff goes only after a turn that ended well. UI thread only.
    private readonly HashSet<ChatBackend> _turnFailed = [];
    private readonly Dictionary<ChatBackend, bool?> _turnOutcome = new();
    private readonly Dictionary<ChatBackend, int> _turnStops = new();
    private readonly Dictionary<ChatBackend, bool> _turnOk = new();
    private readonly Dictionary<ChatBackend, Action<bool?>> _pendingPass = new();
    // Per agent, Mesa, turn and conversation generation:
    // bool? outcome: true explicit success, false explicit error/stop, null unknown/unconfirmed.
    private readonly Dictionary<ChatBackend, (string? MesaId, int Turn, int Gen)> _runTurnInfo = new();
    private readonly Dictionary<(ChatBackend Chat, string? MesaId, int Turn, int Gen), bool?> _turnResults = new();
    private readonly Dictionary<(ChatBackend Chat, string? MesaId, int Turn, int Gen), Action<bool?>> _pendingTurnPass = new();

    /// <summary>How turn <paramref name="turn"/> of <paramref name="chat"/> ended; a handoff that waited for it is decided now.</summary>
    private void NoteTurnResult(ChatBackend chat, string? mesaId, int turn, int gen, bool? outcome)
    {
        var key = (chat, mesaId, turn, gen);
        _turnResults[key] = outcome;
        foreach (var old in _turnResults.Keys.Where(k => ReferenceEquals(k.Chat, chat) && (k.Gen != gen || k.Turn < turn - 16)).ToArray())
            _turnResults.Remove(old);
        if (_pendingTurnPass.Remove(key, out var decide)) decide(outcome);
    }

    private void ForgetTurns(ChatBackend chat)
    {
        _runTurnInfo.Remove(chat);
        foreach (var key in _turnResults.Keys.Where(k => ReferenceEquals(k.Chat, chat)).ToArray()) _turnResults.Remove(key);
        foreach (var key in _pendingTurnPass.Keys.Where(k => ReferenceEquals(k.Chat, chat)).ToArray()) _pendingTurnPass.Remove(key);
    }

    /// <summary>
    /// The working folder as it is now, taken by the host before the message goes.
    /// Also initializes folder comparison state keyed by (tab, agent, turn, convGen).
    /// </summary>
    private Task MarkFolder(CentralTab tab, ChatBackend chat, int? fixedTurn = null)
    {
        var cwd = chat.Cwd;
        var turn = fixedTurn is > 0 ? fixedTurn.Value : NextTurn(chat);
        var shot = Task.Run(() => FolderSnapshot.Take(cwd));
        _folderShots[chat] = (cwd, shot, turn, tab.OpenGen, tab.Mesa?.Id ?? "");
        _markDropped.Remove(chat);
        NoteFolderPending(tab, chat, turn);
        return shot;
    }

    // How many times each agent was told to stop: a message still waiting for the folder's mark when Parar is
    // pressed is not sent at all. Counted from any thread; read just before sending.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<ChatBackend, int> _stops = new();
    private int StopsOf(ChatBackend chat) => _stops.GetValueOrDefault(chat);
    private void NoteStop(ChatBackend chat) => _stops.AddOrUpdate(chat, 1, (_, n) => n + 1);

    /// <summary>
    /// Waits up to 2 s for the folder's mark. A mark that takes longer is dropped: finished after the
    /// agent began, it would hide the agent's own files from the turn. False when Parar came while waiting.
    /// </summary>
    private async Task<bool> AwaitMarkAsync(ChatBackend chat, Task before, int stops)
    {
        var late = await Task.WhenAny(before, Task.Delay(2000)) != before;
        var stopped = StopsOf(chat) != stops;
        if (late || stopped)
            Ui(() =>
            {
                if (_folderShots.TryGetValue(chat, out var shot) && ReferenceEquals(shot.Before, before)) _folderShots.Remove(chat);
                // Dropped on purpose: the page's fsMark for this turn must not take a new, later mark.
                if (late && !stopped) _markDropped.Add(chat);
            });
        return !stopped;
    }

    /// <summary>Agents whose current turn runs without a folder mark on purpose (it came too late); cleared at fsDiff or the next send.</summary>
    private readonly HashSet<ChatBackend> _markDropped = [];

    /// <summary>
    /// Whether the file the page asked to open is the conversation it names: Claude Code keeps one as
    /// &lt;id&gt;.jsonl in its projects, Codex as rollout-…-&lt;id&gt;.jsonl in its sessions.
    /// </summary>
    private static bool FileOfConversation(string kind, string id, string file)
    {
        if (id.Length is 0 or > 80 || !id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_') || !ChatSessions.IsConversationFile(file)) return false;
        string full;
        try { full = Path.GetFullPath(file); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or System.Security.SecurityException) { return false; }
        var name = Path.GetFileNameWithoutExtension(full);
        return kind switch
        {
            "claude" => name.Equals(id, StringComparison.OrdinalIgnoreCase)
                && UnderRoot(full, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude", "projects")),
            "codex" => name.StartsWith("rollout-", StringComparison.OrdinalIgnoreCase) && name.EndsWith("-" + id, StringComparison.OrdinalIgnoreCase)
                && UnderRoot(full, Path.Combine(CodexChat.Home, "sessions"), Path.Combine(CodexChat.Home, "archived_sessions")),
            _ => false
        };
    }

    /// <summary>
    /// The real place of a file, not only its text: the full path is under one of the roots, the file
    /// exists, and neither it nor any folder between it and that root is a junction or link (a reparse point that
    /// could lead outside). The root itself is the tool's own folder and may be linked by the user.
    /// </summary>
    internal static bool UnderRoot(string file, params string[] roots)
    {
        string full;
        try { full = Path.GetFullPath(file); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or System.Security.SecurityException) { return false; }
        foreach (var each in roots)
        {
            string root;
            try { root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(each)); }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or System.Security.SecurityException) { continue; }
            if (!full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                if (!File.Exists(full)) return false;
                for (var at = full; at.Length > root.Length; at = Path.GetDirectoryName(at) ?? root)
                    if ((File.GetAttributes(at) & FileAttributes.ReparsePoint) != 0) return false;
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return false; }
        }
        return false;
    }

    /// <summary>
    /// The file and folder of a conversation the last list showed, checked again on disk: its id, its
    /// app or this table's folder, the real path under that root. Null: not listed, or no longer where it was.
    /// </summary>
    private static (string File, string Cwd)? Listed(CentralTab tab, string? id)
    {
        if (id is not { Length: > 0 } || !tab.Catalog.TryGetValue(id, out var entry)) return null;
        var ok = tab.Mesa is { } mesa
            ? Path.GetDirectoryName(mesa.LogFile) is { } tables && ChatSessions.IsMesaFile(entry.File, id, tables) && UnderRoot(entry.File, tables)
            : FileOfConversation(tab.Kind, id, entry.File);
        return ok ? entry : null;
    }

    /// <summary>The page asked for a conversation the host does not list (any more): said, nothing is done.</summary>
    private void NotListed(CentralTab tab) =>
        Post(tab, new { t = "hint", text = (tab.Mesa is null ? "Esta conversa" : "Esta mesa") + " não está mais na lista. Atualize a lista e tente de novo." });

    /// <summary>
    /// The model and effort an agent asked for its colleague in a handoff, checked against what the colleague offers.
    /// Returns only what changes; what does not exist is named in <c>refused</c> and the handoff goes with the current choice.
    /// </summary>
    private (string? Model, string? Effort, string? Refused) HandoffChoice(string to, ChatBackend target, string? model, string? effort)
    {
        string? setModel = null, setEffort = null;
        var refused = new List<string>();
        if (model is { Length: > 0 })
        {
            var known = Models(to, target);
            var hit = known.FirstOrDefault(c => string.Equals(c.Id, model, StringComparison.OrdinalIgnoreCase))
                ?? known.FirstOrDefault(c => string.Equals(c.Label, model, StringComparison.OrdinalIgnoreCase));
            if (hit is null) refused.Add($"modelo \"{model}\"");
            else if (hit.Id != target.Model) setModel = hit.Id;
        }
        if (effort is { Length: > 0 })
        {
            var forModel = setModel ?? target.Model ?? "";
            var levels = to == "codex" ? CodexChat.EffortsOf(forModel) : [];
            if (levels.Count == 0) levels = Efforts.Select(e => e.Id).ToList();
            var hit = levels.FirstOrDefault(l => string.Equals(l, effort, StringComparison.OrdinalIgnoreCase));
            if (hit is null) refused.Add($"esforço \"{effort}\" (este modelo aceita: {string.Join(", ", levels)})");
            else if (hit != target.Effort) setEffort = hit;
        }
        return (setModel, setEffort, refused.Count > 0 ? "Não existe " + string.Join(" nem ", refused) + "; foi com o que já estava escolhido." : null);
    }

    private void OnChatMessage(CentralTab tab, string json)
    {
        var mesa = tab.Mesa;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var m = doc.RootElement;
            string? Text(string name) => m.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            // The table's page names the agent a message is for; what concerns the table as a whole goes to both.
            var agent = mesa is null ? tab.Id : Text("agent") == "codex" ? "codex" : "claude";
            var chat = mesa is null ? tab.Chat! : mesa.Agent(agent)!;
            switch (Text("t"))
            {
                case "draft":
                    tab.ChatDraft = m.TryGetProperty("on", out var draft) && draft.ValueKind == JsonValueKind.True;
                    break;
                case "ready":
                    tab.ChatDraft = false;   // a page that has just loaded says so again if there is any
                    var reloaded = tab.Loads++ > 0;   // seen before: the page reloaded
                    tab.PageReady = true;
                    tab.ListJson = "";   // a page that has just loaded knows nothing yet
                    if (mesa is null) Post(tab, InitOf(agent, chat));
                    else Post(tab, new
                    {
                        t = "init", provider = "mesa", cwd = mesa.Claude.Cwd, scratch = Scratch, mesaId = mesa.Id, convGen = tab.OpenGen, limit = Mesa.MaxStreak,
                        autoPass = mesa.AutoPass, roles = Choices(Mesa.RoleChoices),
                        agents = tab.Agents.Select(a => InitOf(a.Agent, a.Chat, mesa)).ToArray()
                    });
                    if (mesa is not null) Post(tab, QuotasMessage(QuotaBoard.Agents));
                    Post(tab, LayoutMessage(tab.Kind));
                    _ = LoadSessionsAsync(tab);
                    foreach (var (_, each) in tab.Agents) each.Warm();
                    // A reloaded page gets back its conversation, running turns and unanswered approvals.
                    if (reloaded && tab.PendingOpen is null) _ = RestorePageAsync(tab);
                    else ReleaseHeld(tab);   // nothing to refill: what waited goes out now
                    if (tab.PendingOpen is { } open)
                    {
                        tab.PendingOpen = null;
                        _ = mesa is null ? OpenSessionAsync(tab, open.Id, open.Cwd, open.File) : OpenMesaAsync(tab, mesa, open.Id, open.Cwd, open.File);
                    }
                    PostOthers(tab.Id);
                    if (ReferenceEquals(tab, _floated)) PostFloat(focus: true);
                    break;
                case "sitePay": if (ReferenceEquals(tab, _floated)) ShowSitePay(tab); break;   // plan or API
                case "floatMin": if (ReferenceEquals(tab, _floated)) { FloatOpen = false; _ = ArrangeFloatAsync(); } break;
                case "siteToggle": if (ReferenceEquals(tab, _floated) && Text("key") == SiteKey(_current)) ToggleSite(); break;
                // The page's lasting tools have no place in the site chat: its folder and its permission do not change.
                case "mode" or "project" or "pickFolder" or "noFolder" or "connectors" or "fork" or "open" when PanelOf(tab) is not null: break;   // the chat over the browser, shrunk to its button
                case "floatDock": ToggleFloatSide(); break;   // corner ⇄ column beside the page                    // ... or opened in its own tab
                case "floatSwap": if (ReferenceEquals(tab, _floated) && Text("to") is { } to && SiteAgents.Any(a => a.Id == to)) { _floatId = to; _ = ArrangeFloatAsync(focus: true); } break;
                case "state":     // the page says how its conversation is doing (the list of the page on screen shows it)
                    tab.State = Text("state") ?? "";
                    tab.StateTitle = Text("title");
                    if (PanelOf(tab) is not null) UpdateFloatButton(); else if (!_tabs.Contains(tab)) PostOthers(tab.Id);
                    break;
                case "front":     // a conversation alive in the background, clicked in the list
                    if (Text("pane") is { } key && _tabs.Contains(tab) && _parked.FirstOrDefault(p => p.Key == key && p.Id == tab.Id) is { } wanted) Bring(tab, wanted);
                    break;
                case "stopAll":   // all agents at once, and their processes with them
                    if (mesa is not null) mesa.AutoPass = false;
                    foreach (var (_, each) in tab.Agents) { NoteStop(each); Task.Run(each.Halt); }
                    break;
                case "handoff":
                    if (mesa is not null) Handoff(tab, mesa, Text("from"), Text("to"), Text("request") ?? "", Text("quote") ?? "", m.TryGetProperty("goOn", out var go) && go.ValueKind == JsonValueKind.True, Text("approval") ?? "manual", Text("reason"),
                        Text("model"), Text("effort"));
                    break;
                case "role":
                    if (mesa is not null && Text("id") is { Length: > 0 } newRole)
                    {
                        mesa.SetRole(agent, newRole);
                        Keep(tab, agent, "role", newRole);
                        Post(tab, new { t = "roleChanged", agent, role = mesa.RoleOf(agent) });
                    }
                    break;
                case "autoPass":
                    if (mesa is not null)
                    {
                        mesa.AutoPass = m.TryGetProperty("on", out var ap) && ap.ValueKind == JsonValueKind.True;
                        Post(tab, new { t = "autoPass", on = mesa.AutoPass });
                    }
                    break;
                case "review":
                    if (mesa is not null)
                    {
                        var fromAg = Text("from") ?? agent;
                        var toAg = Text("to") ?? mesa.PreferredReviewerFor(fromAg);
                        var files = ResponseFile.Read(m, chat.Cwd);
                        var aggDiff = Text("diff");
                        var (req, quote) = Mesa.BuildReviewPayload(fromAg, Text("request"), Text("text") ?? "", files, aggDiff);
                        // The folder of that turn could not be compared: the reviewer is told the list may be short.
                        if (m.TryGetProperty("compareUnavailable", out var cu) && cu.ValueKind == JsonValueKind.True)
                            req += "\n\n(Observação: a comparação da pasta desta rodada não ficou disponível; a lista de arquivos traz só o que o agente informou.)";
                        if (m.TryGetProperty("sendNow", out var sn) && sn.ValueKind == JsonValueKind.True)
                            Handoff(tab, mesa, fromAg, toAg, req, quote, goOn: false, approval: "manual", reason: "revisão");
                        else
                            Post(tab, new { t = "reviewReady", from = fromAg, to = toAg, request = req, quote });
                    }
                    break;
                case "copyText":
                    // The page waits for this answer before saying "copiado".
                    var copiedOk = Text("text") is { Length: > 0 } toCopy && Mesa.CopyToClipboard(toCopy);
                    if (m.TryGetProperty("cid", out var cidEl) && cidEl.ValueKind == JsonValueKind.Number)
                        Post(tab, new { t = "copied", cid = cidEl.GetInt32(), ok = copiedOk });
                    break;
                case "mesaSummary":
                    if (mesa is not null)
                    {
                        var md = mesa.BuildHandoffMarkdown(Text("title"));
                        var summaryCopied = Mesa.CopyToClipboard(md);
                        Post(tab, new { t = "mesaSummary", markdown = md, copied = summaryCopied });
                    }
                    break;
                case "said":      // what an agent answered in the turn that just ended: kept in the table's log
                {
                    // Correlate (mesaId, convGen, agent, turn) before persisting or deciding handoff.
                    int? saidGen = m.TryGetProperty("convGen", out var cgEl) && cgEl.ValueKind == JsonValueKind.Number && cgEl.TryGetInt32(out var cgVal) ? cgVal : null;
                    if (saidGen is { } sg && sg > 0 && sg != tab.OpenGen) break;
                    if (mesa is not null && Text("mesaId") is { Length: > 0 } saidAt && saidAt != mesa.Id) break;
                    int effectiveGen = saidGen is > 0 ? saidGen.Value : tab.OpenGen;
                    int? saidTurn = m.TryGetProperty("turn", out var saidTurnEl) && saidTurnEl.ValueKind == JsonValueKind.Number && saidTurnEl.TryGetInt32(out var saidTurnNum) && saidTurnNum > 0 ? saidTurnNum : null;
                    int effectiveTurn = saidTurn ?? TurnOf(chat);
                    if (mesa is not null)
                    {
                        if (IsSaidRecorded(tab, agent, effectiveTurn, effectiveGen)) break;
                        MarkSaidRecorded(tab, agent, effectiveTurn, effectiveGen);
                        var answer = Text("text") ?? "";
                        var files = ResponseFile.Read(m, chat.Cwd);
                        var turnDiff = Text("diff");
                        var isClipped = m.TryGetProperty("clipped", out var clipped) && clipped.ValueKind == JsonValueKind.True;
                        var passReq = Mesa.ExtractPassRequest(agent, answer);
                        var logText = passReq is not null ? passReq.CleanedText : answer;
                        if (logText.Length > 0 || files.Length > 0 || isClipped)
                            mesa.AgentSaid(agent, logText, files, isClipped, turnDiff, tab.NextSeq(), effectiveTurn,
                                ok => { if (ok) Ui(() => { if (!tab.Gone && tab.OpenGen == effectiveGen) ConfirmSaidPersisted(tab, agent, effectiveTurn, effectiveGen); }); });
                        else
                            ConfirmSaidPersisted(tab, agent, effectiveTurn, effectiveGen);
                        if (passReq is not null)
                        {
                            var halted = m.TryGetProperty("halted", out var ht) && ht.ValueKind == JsonValueKind.True;
                            Mesa table = mesa;
                            var capturedMesaId = table.Id;
                            void Decide(bool? outcome)
                            {
                                if (!ReferenceEquals(tab.Mesa, table) || effectiveGen != tab.OpenGen || table.Id != capturedMesaId) return;
                                if (outcome == true && table.AutoPass && table.CanPass && !halted)
                                {
                                    Handoff(tab, table, agent, passReq.To, passReq.Request, passReq.CleanedText, goOn: false, approval: "automatico", reason: passReq.Reason,
                                        model: passReq.Model, effort: passReq.Effort);
                                    return;
                                }
                                // Unknown terminal outcome pauses AutoPass and shows manual decision card.
                                if (outcome is null && table.AutoPass)
                                {
                                    table.AutoPass = false;
                                    Post(tab, new { t = "autoPass", on = false });
                                }
                                Post(tab, new
                                {
                                    t = "passRequest",
                                    from = agent,
                                    to = passReq.To,
                                    reason = passReq.Reason,
                                    request = passReq.Request,
                                    quote = passReq.CleanedText,
                                    model = passReq.Model,
                                    effort = passReq.Effort,
                                    uncertain = outcome is null,
                                    limitReached = table.AutoPass && !table.CanPass,
                                    limit = Mesa.MaxStreak
                                });
                            }
                            if (saidTurn is { } st)
                            {
                                var turnKey = (chat, (string?)table.Id, st, effectiveGen);
                                if (_turnResults.TryGetValue(turnKey, out var endedOutcome)) Decide(endedOutcome);
                                else if (_runTurnInfo.TryGetValue(chat, out var running) && running.Turn == st && running.Gen == effectiveGen && running.MesaId == table.Id)
                                    _pendingTurnPass[turnKey] = Decide;
                                else Decide(null);
                            }
                            else if (_turnStops.ContainsKey(chat)) _pendingPass[chat] = Decide;
                            else Decide(_turnOutcome.TryGetValue(chat, out var known) ? known : (_turnOk.TryGetValue(chat, out var b) ? b : null));
                        }
                    }
                    break;
                }
                case "saidUpdate":   // Late folder comparison arrives past SAID_WAIT and updates persisted log.
                {
                    int? updGen = m.TryGetProperty("convGen", out var ucg) && ucg.ValueKind == JsonValueKind.Number && ucg.TryGetInt32(out var ug) ? ug : null;
                    if (updGen is { } ugv && ugv > 0 && ugv != tab.OpenGen) break;
                    if (mesa is null) break;
                    if (Text("mesaId") is { Length: > 0 } updAt && updAt != mesa.Id) break;
                    var updTurn = m.TryGetProperty("turn", out var utEl) && utEl.ValueKind == JsonValueKind.Number && utEl.TryGetInt32(out var ut) ? ut : TurnOf(chat);
                    var files = ResponseFile.Read(m, chat.Cwd);
                    var updClipped = m.TryGetProperty("clipped", out var uc) && uc.ValueKind == JsonValueKind.True;
                    if (files.Length > 0 || updClipped)
                        mesa.AgentFilesUpdated(agent, updTurn, files, updClipped, tab.NextSeq());
                    break;
                }
                case "compact":
                    // Not while the conversation is still being opened, reserved or busy;
                    // echoes the request id so the page correlates accept/refusal cleanly.
                    var compactId = Text("id") is { Length: > 0 and <= 80 } givenCid ? givenCid : null;
                    if (tab.OpeningGen != 0 || _reserved.Contains(chat))
                    {
                        Post(tab, new { t = "compactRefused", agent, id = compactId, busy = _reserved.Contains(chat) || chat.Busy,
                            text = tab.OpeningGen != 0 ? "A conversa ainda está abrindo; compacte em um instante." : "O " + Mesa.Name(agent) + " está recebendo uma mensagem; compacte quando ele terminar." });
                        break;
                    }
                    Task.Run(() => chat.Compact(compactId));
                    break;
                // The working folder before and after an answer: files the agent wrote through the terminal.
                case "fsMark":    // the page's mark only when the host did not take one before sending
                    if (!_folderShots.ContainsKey(chat) && !_markDropped.Contains(chat))
                    {
                        // Reuse the live turn id if the turn already started so buffered lines and said keep the exact same turn id.
                        var liveTurn = _runTurnInfo.TryGetValue(chat, out var curRt) && curRt.Turn > 0 ? curRt.Turn : (int?)null;
                        MarkFolder(tab, chat, liveTurn);
                        Post(tab, new { t = "turnId", agent, id = liveTurn ?? TurnOf(chat) });   // the page names its fsDiff with it
                    }
                    break;
                case "fsDiff":
                    // The page says which turn it closes; an older turn's fsDiff leaves the current mark alone.
                    int? fsDiffTurn = m.TryGetProperty("turn", out var fsTurnEl) && fsTurnEl.ValueKind == JsonValueKind.Number && fsTurnEl.TryGetInt32(out var fsTurnNum) ? fsTurnNum : null;
                    if (fsDiffTurn is { } closing && closing != TurnOf(chat)) { PostNoChanges(tab, agent, closing, tab.OpenGen, mesa?.Id ?? "", unavailable: true); break; }
                    var markWasDropped = _markDropped.Remove(chat);
                    if (_folderShots.TryGetValue(chat, out var shot) && (fsDiffTurn is null || fsDiffTurn == shot.Turn))
                    {
                        _folderShots.Remove(chat);
                        _ = FolderChangesAsync(tab, shot.Cwd, shot.Before, agent, shot.Turn, shot.ConvGen, shot.MesaId);
                    }
                    else PostNoChanges(tab, agent, fsDiffTurn ?? TurnOf(chat), tab.OpenGen, mesa?.Id ?? "", unavailable: markWasDropped);
                    break;
                case "connectors": chat.Connectors(); break;
                case "voice":
                    if (Text("data") is { Length: > 0 } audio)
                        _ = TranscribeAsync(tab, audio, Text("mime") ?? "", Text("device") ?? "", m.TryGetProperty("peak", out var pk) && pk.ValueKind == JsonValueKind.Number ? pk.GetDouble() : -1,
                            Text("vid") is { Length: > 0 and <= 80 } vid ? vid : null);
                    break;
                case "talkWarm":  // the voice conversation started: load the transcriber and the voice before the first words
                    _ = Task.Run(_voice.WarmAsync);
                    _ = Task.Run(_speaker.WarmAsync);
                    break;
                case "talkCompact": SetTalkCompact(tab, m.TryGetProperty("on", out var tc) && tc.ValueKind == JsonValueKind.True); break;
                case "speak":     // the voice conversation: one piece of an answer, read aloud
                    if (Text("text") is { Length: > 0 } speech && m.TryGetProperty("id", out var sid) && sid.ValueKind == JsonValueKind.Number)
                        _ = SpeakAsync(tab, sid.GetInt32(), speech);
                    break;
                case "dictate":   // no local transcription: Windows' own voice typing over the message box
                    tab.View?.Focus();
                    BeginInvoke(VoiceTranscriber.WindowsDictation);
                    break;
                case "voiceLog":
                    VoiceLog($"microfone · pico {(m.TryGetProperty("peak", out var lp) && lp.ValueKind == JsonValueKind.Number ? lp.GetDouble() : -1):0.###}");
                    break;
                case "reveal":
                    if (Directory.Exists(chat.Cwd))
                        try { Process.Start(new ProcessStartInfo(chat.Cwd) { UseShellExecute = true })?.Dispose(); }
                        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { }
                    break;
                case "send":
                {
                    // Each message carries the page's id, and sendAck(ok:true) is emitted ONLY once AwaitMarkAsync and final
                    // UI-thread binding acceptance pass. Until then the agent stays reserved and the
                    // page keeps text/images/queue entry intact.
                    var sendId = Text("id") is { Length: > 0 and <= 80 } givenId ? givenId : null;
                    void Ack(bool ok, string? reason = null, bool busy = false) { if (!tab.Gone) Post(tab, new { t = "sendAck", agent, id = sendId, ok, reason, busy }); }
                    if (tab.OpeningGen != 0) { Ack(false, "A conversa ainda está abrindo; a mensagem não foi enviada. Envie de novo em um instante."); break; }
                    if (chat.Busy || _reserved.Contains(chat)) { Ack(false, "O " + Mesa.Name(agent) + " ainda está respondendo; a mensagem não foi enviada. Envie de novo quando ele terminar.", busy: true); break; }
                    // The site chat: the page is the one that was in front, and shown as the target, when he sent it.
                    var panel = PanelOf(tab);
                    if (panel is not null && (!ReferenceEquals(tab, _floated) || Text("siteKey") != SiteKey(_current))) { Ack(false, "A página mudou antes de a mensagem sair. Confira o site indicado e envie de novo."); break; }
                    var siteTurn = panel is null ? null : CaptureTurn();
                    var (images, imagesRefused) = ChatImages.Read(m);
                    if (imagesRefused is not null) { Ack(false, imagesRefused); break; }
                    _reserved.Add(chat);
                    if (panel is not null) panel.Pending = siteTurn;
                    var text = Text("text") ?? "";
                    var wantedModel = Text("model");
                    var alias = agent == "claude" && wantedModel is "default" or "fable" or "opus" or "sonnet" or "haiku";
                    var (autoModel, autoEffort, autoRefused) = HandoffChoice(agent, chat, alias ? null : wantedModel, Text("effort"));
                    if (alias && wantedModel != chat.Model) autoModel = wantedModel;
                    var newModel = autoModel is { Length: > 0 } && autoModel != chat.Model;
                    var newEffort = autoEffort is { Length: > 0 } && autoEffort != chat.Effort;
                    var before = MarkFolder(tab, chat);
                    var stops = StopsOf(chat);
                    var (acceptedGen, acceptedIn, acceptedCwd) = (tab.OpenGen, ConversationOf(tab), chat.Cwd);
                    Task.Run(async () =>
                    {
                        try
                        {
                            var marked = await AwaitMarkAsync(chat, before, stops);
                            if (!marked)
                            {
                                Ui(() => Ack(false, "A mensagem foi interrompida antes de sair."));
                                return;
                            }
                            var accepted = await CommitIfBoundAsync(tab, acceptedGen, acceptedIn, acceptedCwd,
                                () => !chat.Busy && _reserved.Contains(chat) && (panel is null || StopsOf(chat) == stops) && (siteTurn is null || !siteTurn.Broken && SiteOriginOf(siteTurn.Tab) == siteTurn.Origin && (siteTurn.Free || SiteAllowed(siteTurn.Origin)) && ReferenceEquals(siteTurn.Tab.View, siteTurn.View)),
                                () =>
                                {
                                    if (panel is not null) { Volatile.Write(ref panel.Turn, siteTurn); panel.Pending = null; }
                                    if (autoRefused is not null) Post(tab, new { t = "hint", text = autoRefused, kind = "err" });
                                    if (newModel) { chat.Model = autoModel; Keep(tab, agent, "model", autoModel); chat.ModelChanged(); }
                                    if (newEffort) { chat.Effort = autoEffort; Keep(tab, agent, "effort", autoEffort); chat.EffortChanged(); }
                                    mesa?.UserSpoke(agent, text, tab.NextSeq());
                                    Ack(true);
                                });
                            // Stopped between the commit and here (site chat): nothing goes out.
                            if (accepted && panel is not null && StopsOf(chat) != stops) Ui(() => { EndTurn(panel); Post(tab, new { t = "error", text = "A mensagem foi interrompida antes de sair; o texto voltou ao campo." }); Post(tab, new { t = "insert", text }); });
                            else if (accepted) chat.Send(text, images);
                            else Ui(() => Ack(false, Unbound));
                        }
                        finally { Ui(() => _reserved.Remove(chat)); }
                    });
                    break;
                }
                case "stop": if (PanelOf(tab) is { } stopped) EndTurn(stopped); NoteStop(chat); Task.Run(chat.Stop); break;
                case "new":
                    if (!Elsewhere(tab, null, _ => { })) NewConversation(tab);
                    break;
                case "open":
                    // By id only: the file and folder are the ones the host itself listed for this page,
                    // checked again on disk; a path from the page is never used.
                    if (Text("id") is not { Length: > 0 } id) break;
                    if (Listed(tab, id) is not { } listed) { NotListed(tab); break; }
                    {
                        var (file, cwd) = listed;
                        if (Elsewhere(tab, id, pane => { pane.PendingOpen = (id, cwd, file); foreach (var (_, each) in pane.Agents) each.Cwd = cwd; })) break;
                        _ = mesa is null ? OpenSessionAsync(tab, id, cwd, file) : OpenMesaAsync(tab, mesa, id, cwd, file);
                    }
                    break;
                case "pickFolder": PickFolder(tab); break;
                case "noFolder":
                    try { Directory.CreateDirectory(Scratch); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Post(tab, new { t = "error", text = "Não foi possível criar a pasta das conversas sem projeto." }); break; }
                    var quiet = m.TryGetProperty("quiet", out var q) && q.ValueKind == JsonValueKind.True;
                    if (!quiet && Elsewhere(tab, null, pane => SetCwd(pane, Scratch))) break;
                    SetCwd(tab, Scratch);
                    if (!quiet) NewConversation(tab);
                    break;
                case "model":
                    chat.Model = Text("id");
                    Keep(tab, agent, "model", chat.Model);
                    Task.Run(chat.ModelChanged);
                    break;
                case "mode":
                    // Only a mode of this agent's own list reaches the CLI.
                    if (!(agent == "claude" ? ClaudeModes : CodexModes).Any(c => c.Id == (Text("id") ?? ""))) break;
                    chat.Mode = Text("id");
                    Keep(tab, agent, "mode", chat.Mode);
                    Task.Run(chat.ModeChanged);
                    break;
                case "effort":
                    if (Text("id") is { Length: > 0 } wantedEffort && !Efforts.Any(e => e.Id == wantedEffort)
                        && !(agent == "codex" && CodexChat.EffortsOf(chat.Model ?? "").Contains(wantedEffort))) break;   //
                    chat.Effort = Text("id");
                    Keep(tab, agent, "effort", chat.Effort);
                    Task.Run(chat.EffortChanged);
                    break;
                case "project":   // one of the recent projects, picked in the sidebar: a new conversation there
                    if (Text("path") is not { } folder || !Directory.Exists(folder)) { Post(tab, new { t = "error", text = "Esta pasta não existe mais." }); break; }
                    if (Elsewhere(tab, null, pane => SetCwd(pane, folder))) break;
                    SetCwd(tab, folder);
                    NewConversation(tab);
                    break;
                case "models":   // Claude Code lists its models when it starts: kept for the next opening
                    if (agent != "claude" || !m.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array) break;
                    var found = new List<ChatChoice>();
                    foreach (var item in items.EnumerateArray())
                        if (item.TryGetProperty("id", out var mid) && mid.GetString() is { Length: > 0 } value)
                            found.Add(new(value, item.TryGetProperty("label", out var label) ? label.GetString() ?? value : value, item.TryGetProperty("hint", out var hint) ? hint.GetString() : null));
                    if (found.Count == 0) break;
                    _settings.ClaudeModels = found;
                    _settings.Save();
                    Post(tab, new { t = "models", agent, items = Choices(found), model = chat.Model ?? "default" });
                    break;
                case "permission":
                    if (Text("requestId") is not { } request) break;
                    var allow = m.TryGetProperty("allow", out var a) && a.ValueKind == JsonValueKind.True;
                    JsonElement? input = m.TryGetProperty("input", out var i) && i.ValueKind == JsonValueKind.Object ? i.Clone() : null;
                    var reason = Text("message") ?? Text("scope");   // Codex: "session" allows for the rest of the conversation
                    AnsweredAsk(chat, request);   // no longer shown again after a reload
                    Task.Run(() => chat.Permission(request, allow, input, reason));
                    break;
                case "openExternal":
                    if (Web(Text("url"))) AddTab(Text("url"));
                    break;
                case "openPath":
                    HandlePath(tab, chat.Cwd, Text("path"), Text("action"), ReadPathLine(m));
                    break;
                case "classifyPaths":
                    _ = ClassifyPathsAsync(tab, m, tab.Agents[0].Chat.Cwd, mesa?.Codex.Cwd);
                    break;
                case "fileThumbnail":
                    _ = SendThumbnailAsync(tab, chat.Cwd, Text("path"), Text("request"));
                    break;
                case "showDiff":
                    OpenChanges(tab, m, chat.Cwd);
                    break;
                // The list's own actions: rename, archive, move to the trash, show the archived ones.
                case "rename":
                    if (Text("id") is { Length: > 0 } renamed) { CentralLibrary.Rename(tab.Kind, renamed, Text("title")); RefreshLists(tab.Id); }
                    break;
                case "archive":
                case "unarchive":
                case "trash":
                    if (!m.TryGetProperty("items", out var picked) || picked.ValueKind != JsonValueKind.Array) break;
                    var action = Text("t")!;
                    var pickedIds = new List<(string Id, string Title)>();
                    foreach (var item in picked.EnumerateArray())
                        if (item.ValueKind == JsonValueKind.Object && item.TryGetProperty("id", out var pid) && pid.ValueKind == JsonValueKind.String && pid.GetString() is { Length: > 0 } one)
                            pickedIds.Add((one, item.TryGetProperty("title", out var pt2) && pt2.ValueKind == JsonValueKind.String ? pt2.GetString() ?? "" : ""));
                    if (action == "trash")
                    {
                        // After the page's own confirmation, a native one too; asked once the page's message is done.
                        BeginInvoke(() => TrashPicked(tab, pickedIds));
                        break;
                    }
                    foreach (var (one, _) in pickedIds) CentralLibrary.Archive(tab.Kind, one, action == "archive");
                    RefreshLists(tab.Id);
                    break;
                case "showArchived":
                    tab.ShowArchived = m.TryGetProperty("on", out var on) && on.ValueKind == JsonValueKind.True;
                    tab.ListJson = "";
                    _ = LoadSessionsAsync(tab);
                    break;
                // The sidebar's right-click menus: its arrangement, a forked copy, a conversation in the terminal.
                case "layout":
                    if (m.TryGetProperty("data", out var layout) && layout.ValueKind == JsonValueKind.Object && layout.GetRawText().Length < 400_000)
                    {
                        _settings.Sidebar[tab.Kind] = layout.Clone();
                        _settings.Save();
                        foreach (var pane in AllPages.Where(p => p.Kind == tab.Kind && p.PageReady && !ReferenceEquals(p, tab)).ToArray())
                            Post(pane, LayoutMessage(tab.Kind));
                    }
                    break;
                case "fork":
                    // The source file, folder and FileIdentity are the ones the host resolved for that id.
                    if (mesa is null && Text("id") is { Length: > 0 } forkId)
                    {
                        if (Listed(tab, forkId) is not { } source) { NotListed(tab); break; }
                        _ = ForkAsync(tab, forkId, source.File, source.Cwd, Text("title") ?? "", DiskCleanup.ReadId(source.File));
                    }
                    break;
                case "openIn":
                    if (mesa is null && Text("where") == "terminal" && Text("id") is { Length: > 0 } termId && Guid.TryParse(termId, out _) && Text("cwd") is { } termCwd && Directory.Exists(termCwd))
                        OpenInTerminal(tab, chat, termId, termCwd);
                    break;
                case "revealFile":   // "Abrir pasta" of a conversation in the list: only folders the list itself showed
                    if (Text("cwd") is { Length: > 0 } where && Directory.Exists(where))
                        try { Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { where } })?.Dispose(); }
                        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { }
                    break;
            }
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { }
    }

    /// <summary>A recording from the page's microphone button becomes text for the message box.</summary>
    /// <summary>One line per use of the microphone (device, level, time, how much text): what to look at when it "does not work".</summary>
    private static void VoiceLog(string line)
    {
        try { BoundedLog.Append(Path.Combine(ClaudeIntegration.DataDirectory, "central-voz.log"), $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {line}"); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>
    /// One recording to text. Every answer repeats the page's <paramref name="vid"/>: the page drops an
    /// answer meant for a recording it has already given up on.
    /// </summary>
    private async Task TranscribeAsync(CentralTab tab, string base64, string mime, string device = "", double peak = -1, string? vid = null)
    {
        var clock = Stopwatch.StartNew();
        byte[] audio;
        try { audio = Convert.FromBase64String(base64); }
        catch (FormatException) { Post(tab, new { t = "voice", vid, error = "A gravação chegou corrompida." }); return; }
        var extension = mime.Contains("wav", StringComparison.OrdinalIgnoreCase) ? ".wav" : mime.Contains("ogg", StringComparison.OrdinalIgnoreCase) ? ".ogg" : ".webm";
        var fast = device == "conversa por voz";   // the conversation wants speed over the last word of accuracy
        var (text, error, slow) = await Task.Run(() => _voice.TranscribeAsync(audio, extension, fast: fast));
        VoiceLog($"pico {peak:0.###} · {audio.Length / 1024} KB · {clock.Elapsed.TotalSeconds:0.0} s · " +
            (error is not null ? "erro de transcrição" : $"{text?.Length ?? 0} caracteres"));
        if (IsDisposed) return;
        // No local transcription on this computer: from now on the button opens Windows' voice typing.
        Post(tab, new { t = "voice", vid, text, error, slow, fallback = _voice.Available == false });
    }

    private async Task SpeakAsync(CentralTab tab, int id, string text)
    {
        var (mp3, error) = await Task.Run(() => _speaker.SpeakAsync(text.Length > 1500 ? text[..1500] : text));
        if (IsDisposed) return;
        Ui(() => Post(tab, new { t = "spoken", id, data = mp3, error, fallback = _speaker.Available == false }));
    }

    /// <summary>Where a conversation with no project works: a folder of its own in the user's documents.</summary>
    private static string Scratch => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "QuotaDesk", "Conversas sem pasta");

    private static object[] Choices(IEnumerable<ChatChoice> choices) => choices.Select(c => (object)new { id = c.Id, label = c.Label, hint = c.Hint }).ToArray();

    /// <summary>A conversation belongs to the folder it began in and to the agents it began with: this starts another.</summary>
    private void NewConversation(CentralTab tab)
    {
        tab.OpenGen++;
        ClearTabTimeline(tab);
        CancelOpening(tab);   // an open still being read no longer lands
        foreach (var (_, chat) in tab.Agents) { chat.Reset(null); ForgetTurns(chat); }
        (tab.OpenId, tab.OpenFile, tab.OpenLength, tab.OpenAppId) = (null, null, 0, null);
        tab.Mesa?.New();
        Post(tab, new { t = "cleared", mesaId = tab.Mesa?.Id, convGen = tab.OpenGen });
    }

    /// <summary>The sidebar arrangement of one kind of tab, as the page last wrote it (null: never arranged).</summary>
    private object LayoutMessage(string kind) =>
        new { t = "layout", data = _settings.Sidebar.TryGetValue(kind, out var saved) && saved.ValueKind == JsonValueKind.Object ? (object)saved : null };

    /// <summary>"Bifurcar": a copy of the conversation under a name of its own, opened at once (the original stays as it was).</summary>
    private async Task ForkAsync(CentralTab tab, string id, string? file, string cwd, string title, DiskCleanup.FileIdentity? expectedId = null)
    {
        if (Panes(tab.Id).Any(p => Occupied(p) && ConversationOf(p) == id)) { Post(tab, new { t = "hint", text = "Espere a conversa terminar de responder para bifurcar." }); return; }
        // A token of its own, taken at the request: a second fork or an open asked meanwhile moves it on,
        // and this copy is then only listed, without taking the screen.
        var gen = BeginOpening(tab);
        try
        {
            // From the very file and FileIdentity the catalog resolved and checked: no second search that could land elsewhere.
            var copy = file is null ? null : await Task.Run(() => ChatSessions.ForkFrom(tab.Kind, id, file, expectedId));
            if (IsDisposed) return;
            if (copy is not { } made) { Post(tab, new { t = "hint", text = "Não foi possível bifurcar: o arquivo da conversa não foi encontrado." }); return; }
            var name = title.Length > 0 ? title : "Conversa";
            if (name.Length > 100) name = name[..100];
            CentralLibrary.Rename(tab.Kind, made.Id, name + " (bifurcada)");
            RefreshLists(tab.Id);
            if (gen != tab.OpenGen) { Post(tab, new { t = "hint", text = "Bifurcada: a cópia está na lista de conversas.", kind = "ok" }); return; }
            Post(tab, new { t = "forked", from = id, id = made.Id });
            if (!Directory.Exists(cwd)) return;
            EndOpening(tab, gen);   // a busy tab sends the copy to a page of its own
            if (Elsewhere(tab, made.Id, pane => { pane.PendingOpen = (made.Id, cwd, made.File); foreach (var (_, each) in pane.Agents) each.Cwd = cwd; })) return;
            gen = BeginOpening(tab);
            await OpenSessionCoreAsync(tab, made.Id, cwd, made.File, gen);
        }
        finally { EndOpening(tab, gen); }
    }

    /// <summary>
    /// Starts an open or a fork: a new token, and the page is told to hold its sends, compaction and
    /// handoffs until <see cref="EndOpening"/> with the same token. A newer request or a new conversation moves it on.
    /// </summary>
    private int BeginOpening(CentralTab tab)
    {
        var gen = ++tab.OpenGen;
        tab.OpeningGen = gen;
        Post(tab, new { t = "opening", on = true });
        return gen;
    }

    /// <summary>Ends the open of <paramref name="gen"/>; an older one that ends late changes nothing.</summary>
    private void EndOpening(CentralTab tab, int gen)
    {
        if (tab.OpeningGen != gen) return;
        tab.OpeningGen = 0;
        Post(tab, new { t = "opening", on = false });
    }

    private void CancelOpening(CentralTab tab) { if (tab.OpeningGen != 0) EndOpening(tab, tab.OpeningGen); }

    /// <summary>
    /// Collects related + primary files with canonical path and FileIdentity for one conversation.
    /// Related files come first so any partial failure leaves the primary catalog file on disk for retry.
    /// </summary>
    private static List<(string File, DiskCleanup.FileIdentity? Id)> ConversationInventory(CentralTab tab, string id, string primaryFile)
    {
        var related = new List<(string File, DiskCleanup.FileIdentity? Id)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (tab.Mesa is null && tab.Kind == "claude")
        {
            foreach (var file in ChatSessions.ClaudeFilesOf(id))
            {
                if (string.Equals(file, primaryFile, StringComparison.OrdinalIgnoreCase)) continue;
                var stem = Path.GetFileNameWithoutExtension(file);
                if (!FileOfConversation("claude", stem, file) || !ChatSessions.IsClaudeContinuation(id, stem)) continue;
                var canon = DiskCleanup.CanonicalPath(file) ?? Path.GetFullPath(file);
                if (seen.Add(canon)) related.Add((canon, DiskCleanup.ReadId(canon)));
            }
        }
        var primaryCanon = DiskCleanup.CanonicalPath(primaryFile) ?? Path.GetFullPath(primaryFile);
        if (seen.Add(primaryCanon)) related.Add((primaryCanon, DiskCleanup.ReadId(primaryCanon)));
        return related;
    }

    /// <summary>
    /// "Apagar" of one or more conversations: captures confirmed inventory (files + identities) before the
    /// dialog, revalidates the related files and identities after it, asks again if the set changed while waiting,
    /// treats related files before primary and reports cumulative errors on both trash routes.
    /// </summary>
    private void TrashPicked(CentralTab tab, List<(string Id, string Title)> picked)
    {
        if (IsDisposed || picked.Count == 0) return;
        var mesa = tab.Mesa;
        var listed = picked.Select(p => (p.Id, p.Title, Entry: Listed(tab, p.Id))).ToList();
        var unknown = listed.Count(p => p.Entry is null);
        var beforeSet = new List<(string Id, string Title, List<(string File, DiskCleanup.FileIdentity? Id)> Files)>();
        foreach (var item in listed)
        {
            if (item.Entry is not { } e) continue;
            beforeSet.Add((item.Id, item.Title, ConversationInventory(tab, item.Id, e.File)));
        }
        if (beforeSet.Count == 0) { NotListed(tab); return; }
        var totalBeforeFiles = beforeSet.Sum(x => x.Files.Count);
        var noun = mesa is null ? (beforeSet.Count == 1 ? "conversa" : "conversas") : (beforeSet.Count == 1 ? "mesa" : "mesas");
        if (MessageBox.Show(this, $"Mover {beforeSet.Count} {noun} ({totalBeforeFiles} arquivo{(totalBeforeFiles == 1 ? "" : "s")}) para a lixeira?\n\nNada é apagado de vez: os arquivos ficam na lixeira para você revisar.",
                "QuotaDesk · lixeira", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
        {
            Post(tab, new { t = "hint", text = "Nada foi movido para a lixeira.", kind = "ok" });
            return;
        }
        var roots = tab.Mesa is { } m && Path.GetDirectoryName(m.LogFile) is { } tables
            ? [tables]
            : ChatSessions.ConversationRoots(tab.Kind);
        var refused = unknown;
        var (partMoved, partTotal, unconfirmed, missingFiles, failedFiles) = (0, 0, 0, 0, 0);
        var errorDetails = new List<string>();
        foreach (var (one, title, initialFiles) in beforeSet)
        {
            // A conversation being answered (here or in the background) is left alone: its files are open.
            if (Panes(tab.Id).Any(p => Occupied(p) && ConversationOf(p) == one)) { refused++; continue; }
            if (Listed(tab, one) is not { } entry) { refused++; continue; }
            var currentFiles = ConversationInventory(tab, one, entry.File);
            static bool SameInventory(List<(string File, DiskCleanup.FileIdentity? Id)> a, List<(string File, DiskCleanup.FileIdentity? Id)> b) =>
                a.Count == b.Count && a.Zip(b, (x, y) => string.Equals(x.File, y.File, StringComparison.OrdinalIgnoreCase) && x.Id == y.Id).All(eq => eq);
            if (!SameInventory(initialFiles, currentFiles))
            {
                // The related files or their identities changed while waiting for confirmation — ask again for the updated set.
                var askAgain = MessageBox.Show(this,
                    $"Os arquivos da conversa \"{title}\" mudaram enquanto o diálogo estava aberto ({currentFiles.Count} arquivo(s) agora).\n\nConfirmar exclusão do novo conjunto?",
                    "QuotaDesk · confirmar novo conjunto", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
                if (askAgain != DialogResult.Yes) { refused++; continue; }
                if (Listed(tab, one) is not { } entry2) { refused++; continue; }
                var recheck = ConversationInventory(tab, one, entry2.File);
                if (!SameInventory(currentFiles, recheck)) { refused++; errorDetails.Add($"{title}: conjunto voltou a mudar durante a confirmação"); continue; }
                currentFiles = recheck;
            }
            var idMap = currentFiles.ToDictionary(x => x.File, x => x.Id, StringComparer.OrdinalIgnoreCase);
            var result = CentralLibrary.Trash(tab.Kind, one, currentFiles.Select(x => x.File), title, roots, idMap);
            unconfirmed += result.Unconfirmed;
            missingFiles += result.Missing;
            failedFiles += result.Failed;
            if (result.Errors is { Count: > 0 } errs) errorDetails.AddRange(errs.Take(3));
            if (result.Partial) { partMoved += result.Moved; partTotal += result.Total; }
            else if (!result.Done) refused++;
            else if (ConversationOf(tab) == one && !Occupied(tab)) NewConversation(tab);
        }
        // Cumulative reporting across unconfirmed, partial moves, missing/locked errors and refusals.
        var notices = new List<string>();
        if (partTotal > 0) notices.Add($"movi {partMoved} de {partTotal} arquivos (o restante continua na lista para nova tentativa)");
        if (unconfirmed > 0) notices.Add((unconfirmed == 1 ? "1 arquivo foi movido" : $"{unconfirmed} arquivos foram movidos") + " sem confirmação no registro (marcado como pendente)");
        if (missingFiles > 0) notices.Add($"{missingFiles} arquivo(s) ausente(s)");
        if (failedFiles > 0) notices.Add($"{failedFiles} arquivo(s) bloqueado(s)/com falha");
        if (refused > 0) notices.Add($"{refused} conversa(s) não concluída(s)");
        if (errorDetails.Count > 0) notices.Add(string.Join("; ", errorDetails.Take(3)));
        if (notices.Count > 0)
            Post(tab, new { t = "hint", text = "Lixeira: " + string.Join(" · ", notices) + "." });
        else
            Post(tab, new { t = "hint", text = CentralLibrary.TrashRoot is { } bin ? "Movida para " + Path.Combine(bin, DateTime.Now.ToString("yyyy-MM-dd"), "QuotaDesk-conversas") + "." : "Movida para a Lixeira do Windows." });
        RefreshLists(tab.Id);
    }

    /// <summary>"Abrir em › Terminal": the conversation resumed by the Claude Code or Codex of this computer, using the same safe launcher resolution as ChatBackend.</summary>
    private void OpenInTerminal(CentralTab tab, ChatBackend chat, string id, string cwd)
    {
        if (chat.Executable is not { } exe) { Post(tab, new { t = "hint", text = tab.Id == "claude" ? "Claude Code não encontrado neste computador." : "Codex não encontrado neste computador." }); return; }
        string[] args = tab.Id == "claude" ? ["--resume", id] : ["resume", id];
        try
        {
            var psi = new ProcessStartInfo { WorkingDirectory = cwd };
            ChatBackend.Target(psi, exe, args, interactive: true);
            Process.Start(psi)?.Dispose();
        }
        catch (InvalidOperationException ex) { Post(tab, new { t = "hint", text = "Não foi possível abrir o terminal: " + ex.Message, kind = "err" }); }
        catch (System.ComponentModel.Win32Exception) { Post(tab, new { t = "hint", text = "Não foi possível abrir o terminal.", kind = "err" }); }
    }

    private void PickFolder(CentralTab tab)
    {
        var current = tab.Agents[0].Chat.Cwd;
        using var dialog = new FolderBrowserDialog
        {
            Description = tab.Mesa is null ? "Pasta do projeto em que o " + tab.Title + " vai trabalhar" : "Pasta do projeto em que o Claude e o Codex vão trabalhar", UseDescriptionForTitle = true,
            InitialDirectory = Directory.Exists(current) ? current : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
        };
        if (dialog.ShowDialog(this) != DialogResult.OK || !Directory.Exists(dialog.SelectedPath)) return;
        if (string.Equals(dialog.SelectedPath, current, StringComparison.OrdinalIgnoreCase)) return;
        var chosen = dialog.SelectedPath;
        if (Elsewhere(tab, null, pane => SetCwd(pane, chosen))) return;
        SetCwd(tab, chosen);
        NewConversation(tab);
    }

    private void SetCwd(CentralTab tab, string cwd)
    {
        foreach (var (_, chat) in tab.Agents) chat.Cwd = cwd;
        if (tab.Mesa is not null) _settings.MesaCwd = cwd;
        else if (tab.Id == "claude") _settings.ClaudeCwd = cwd;
        else _settings.CodexCwd = cwd;
        _settings.Save();
        Post(tab, new { t = "cwd", cwd });
    }

    // One index of conversations per kind: every page of the same kind (the tab on screen and the ones in
    // the background) shares one walk of the tool's folders, keyed by the folders' stamp. A walk still running is
    // awaited by the others; a stamp taken a moment ago is used again. UI thread only.
    private readonly Dictionary<string, (string Stamp, Task<List<ChatSessionInfo>> List)> _index = new();
    private readonly Dictionary<string, (DateTime At, Task<string> Stamp)> _stamps = new();

    private static string IndexKey(CentralTab tab) => tab.Mesa is { } mesa ? "mesa:" + Path.GetDirectoryName(mesa.LogFile) : tab.Id;

    /// <summary>The folders' stamp of this kind of tab, shared for a second.</summary>
    private Task<string> StampAsync(CentralTab tab)
    {
        var key = IndexKey(tab);
        if (_stamps.TryGetValue(key, out var hit) && (!hit.Stamp.IsCompleted || DateTime.UtcNow - hit.At < TimeSpan.FromSeconds(1))) return hit.Stamp;
        var mesa = tab.Mesa;
        var claude = tab.Id == "claude";
        // the walk of every conversation file is kept while Windows reports nothing new under the tool's
        // folders (FolderWatch); after a change made here it is done again at once.
        var fresh = _freshWalk.Remove(key);
        var task = Task.Run(() => mesa is not null ? MesaStamp(mesa) : claude ? ChatSessions.ClaudeStampWatched(fresh) : ChatSessions.CodexStampWatched(fresh));
        _stamps[key] = (DateTime.UtcNow, task);
        return task;
    }
    private readonly HashSet<string> _freshWalk = new(StringComparer.Ordinal);

    /// <summary>
    /// Full conversations index for <paramref name="stamp"/>: Claude indexes all app sessions
    /// beyond the 140-item sidebar limit so follow-up lookup by session/AppId keeps working.
    /// </summary>
    private Task<List<ChatSessionInfo>> IndexAsync(CentralTab tab, string stamp)
    {
        var key = IndexKey(tab);
        if (_index.TryGetValue(key, out var hit) && hit.Stamp == stamp && !hit.List.IsFaulted) return hit.List;
        var tables = tab.Mesa is null ? null : Path.GetDirectoryName(tab.Mesa.LogFile);
        var claude = tab.Id == "claude";
        var task = Task.Run(() => tables is not null ? Mesa.List(tables).Select(t => new ChatSessionInfo(t.Id, t.Title, t.Cwd, t.File, t.When)).ToList()
            : claude ? ChatSessions.ClaudeIndex() : ChatSessions.Codex(140));
        _index[key] = (stamp, task);
        return task;
    }

    /// <summary>A change made here (trash, a fork): the next list of this kind walks the folders again.</summary>
    private void ForgetIndex(string id)
    {
        foreach (var key in _index.Keys.Where(k => k == id || (id == "mesa" && k.StartsWith("mesa:", StringComparison.Ordinal))).ToArray()) _index.Remove(key);
        foreach (var key in _stamps.Keys.Where(k => k == id || (id == "mesa" && k.StartsWith("mesa:", StringComparison.Ordinal))).ToArray()) _stamps.Remove(key);
        if (id != "mesa") _freshWalk.Add(id);
    }

    private async Task LoadSessionsAsync(CentralTab tab)
    {
        // Conversations begun in the temporary folder are tests and automations, not the user's projects.
        var temp = Path.GetTempPath();
        var isMesa = tab.Mesa is not null;
        var claude = tab.Id == "claude";
        var kind = tab.Kind;
        var archived = tab.ShowArchived;
        var volatileList = _settings.Volatile;
        var all = await IndexAsync(tab, await StampAsync(tab));
        if (IsDisposed) return;
        // Everything that reads the disk or sorts the list runs away from the screen: the names and the
        // archive applied, the app's own arrangement, the "working" state from each file's write time.
        var built = await Task.Run(() =>
        {
            var filtered = CentralLibrary.Apply(kind, all.Where(s => volatileList || !s.Cwd.StartsWith(temp, StringComparison.OrdinalIgnoreCase)), archived);   // the Central's own live tests
            var sessions = filtered.Take(140).ToList();   // Cap applies only to presented sidebar list
            // the app's own arrangement (its groups/projects and pins), read from its files, shown as it is there.
            var app = isMesa ? AppArrangement.None : claude ? AppSidebar.Claude() : AppSidebar.Codex();
            var pt = CultureInfo.GetCultureInfo("pt-BR");
            var today = DateTime.Today;
            // A conversation whose file was written in the last seconds is being answered somewhere (the Claude or Codex
            // app, a terminal, another page of this window): the list shows it working, as the apps do.
            var now = DateTime.Now;
            // also a turn still open in the file (a long tool call writes nothing for minutes).
            bool Live(ChatSessionInfo s) => !isMesa && ChatSessions.Working(s.File, claude, TimeSpan.FromSeconds(LiveSeconds));
            var items = sessions.Select(s => new
            {
                id = s.Id, title = s.Title, cwd = s.Cwd, file = s.File, project = Path.GetFileName(s.Cwd.TrimEnd('\\', '/')) is { Length: > 0 } name ? name : s.Cwd,
                when = s.When.Date == today ? "hoje " + s.When.ToString("HH:mm", pt) : s.When.Date == today.AddDays(-1) ? "ontem " + s.When.ToString("HH:mm", pt) : s.When.ToString("dd/MM", pt),
                live = Live(s), ts = new DateTimeOffset(s.When).ToUnixTimeMilliseconds() / 60_000 * 60_000,   // to the minute, like "when"; "Agrupar por › Data" in the sidebar
                grp = app.GroupFor(claude ? s.AppId : s.Id, s.Cwd),
                apin = (claude ? s.AppId : s.Id) is { } key && app.Pinned.Contains(key)
            }).ToArray();
            // Each group with the folder a new conversation in it starts in: the project's own folder (Codex) or the one its
            // newest conversation is in (the Claude app's groups are not tied to a folder).
            var groups = app.Groups.Select(g => new
            {
                id = g.Id, name = g.Name, sort = g.Sort, collapsed = g.Collapsed,
                cwd = g.Roots.Select(AppSidebar.Plain).FirstOrDefault(Directory.Exists) ?? items.FirstOrDefault(i => i.grp == g.Id)?.cwd
            }).ToArray();
            var json = JsonSerializer.Serialize(new { t = "sessions", archived, items, app = new { source = app.Source, groups } });
            var catalog = new Dictionary<string, (string File, string Cwd)>(StringComparer.Ordinal);
            foreach (var s in sessions) catalog.TryAdd(s.Id, (s.File, s.Cwd));
            return (Json: json, Catalog: catalog, Live: items.Any(i => i.live), First: sessions.Count > 0 ? sessions[0].Cwd : null,
                Titles: sessions.GroupBy(s => s.Id).ToDictionary(g => g.Key, g => g.First().Title));
        });
        if (IsDisposed || archived != tab.ShowArchived) return;   // the view changed meanwhile: its own list is on the way
        // No folder chosen yet: start where the most recent conversation was.
        if (tab.Agents[0].Chat.Cwd.Length == 0 && built.First is { } first && !tab.ShowArchived) SetCwd(tab, first);
        tab.ListHadLive = built.Live;
        tab.Titles = built.Titles;
        // What the page can act on is exactly what it was shown.
        tab.Catalog = built.Catalog;
        if (built.Json == tab.ListJson) return;   // nothing the sidebar shows has changed: it is left alone
        tab.ListJson = built.Json;
        Post(tab, built.Json);
    }

    // ---------------------------------------------------------------- following the apps
    // The same conversations are open in the Claude and Codex apps. Every two seconds each chat tab looks at what
    // those apps keep on disk: a new, renamed or archived conversation redraws the sidebar; new lines in the
    // conversation on screen (written by the app, not by this window) redraw it. Nothing is read when nothing changed.

    private readonly System.Windows.Forms.Timer _follow = new() { Interval = 2000 };
    private int _followTicks;
    /// <summary>How recently a conversation's file must have been written for the list to show it working.</summary>
    private const int LiveSeconds = 12;

    private void StartFollowing()
    {
        _follow.Tick += (_, _) =>
        {
            // Out of sight (in the tray or minimized) nothing is looked at: the first tick after it comes back catches up.
            if (!Visible || WindowState == FormWindowState.Minimized) { FolderWatch.StopAll(); return; }
            // The tab on screen every 2 s; the others every 10 s.
            var slow = ++_followTicks % 5 == 0;
            foreach (var tab in _tabs.Where(t => t.IsChat && t.PageReady && !t.Following && (slow || ReferenceEquals(t, _current)))) _ = FollowAsync(tab);
        };
        _follow.Start();
        FormClosed += (_, _) => { _follow.Dispose(); FolderWatch.StopAll(); };
    }

    private async Task FollowAsync(CentralTab tab)
    {
        tab.Following = true;
        try
        {
            var claude = tab.Id == "claude";
            // The sidebar: one stamp and one listing shared by every page of this kind.
            var stamp = await StampAsync(tab);
            if (IsDisposed || tab.Gone) return;
            var changed = stamp != tab.ListStamp;
            // A conversation shown as working is looked at again until it goes quiet, even with nothing new on disk.
            if (changed || tab.ListHadLive) { tab.ListStamp = stamp; await LoadSessionsAsync(tab); }
            // The conversation on screen (the table has a log of its own, written only here). Not while another one is
            // being opened: that one lands with its own history.
            if (IsDisposed || tab.Gone || tab.Mesa is not null || tab.Chat is not { } chat || tab.OpeningGen != 0) return;
            if (chat.Busy) { tab.SettleUntil = DateTime.UtcNow.AddSeconds(6); return; }
            var id = tab.OpenId ?? chat.SessionId;
            if (id is null) return;
            var openFile = tab.OpenFile;
            // Claude: the known session file while the folders' stamp is unchanged (no conversation moved
            // on to a new file meanwhile); otherwise the shared index of the list, by id or by the app's own id. Only a
            // conversation the index does not have is looked for again in the folders.
            var index = claude && (changed || openFile is null) ? await IndexAsync(tab, stamp) : null;
            if (IsDisposed || tab.Gone) return;
            var appId = tab.OpenAppId;
            // The file's size is read away from the screen too.
            var (now, file, length, learned) = await Task.Run(() =>
            {
                string at = id, path;
                string? app = appId;
                if (!claude) path = openFile ?? ChatSessions.CodexFile(id) ?? "";
                else if (index is null && openFile is not null) path = openFile;
                else if (index?.FirstOrDefault(s => s.Id.Equals(id, StringComparison.OrdinalIgnoreCase)) is { } same) (path, app) = (same.File, same.AppId ?? appId);
                else if (appId is not null && index?.FirstOrDefault(s => s.AppId == appId) is { } movedOn) (at, path) = (movedOn.Id, movedOn.File);
                else (at, path) = ChatSessions.ClaudeCurrent(id) ?? (id, openFile ?? "");
                return (at, path, path.Length > 0 && File.Exists(path) ? new FileInfo(path).Length : -1L, app);
            });
            // Re-check reservation, open state and generation after awaiting file reads.
            if (IsDisposed || tab.Gone || Occupied(tab) || length < 0 || tab.OpeningGen != 0 || id != (tab.OpenId ?? chat.SessionId)) return;
            tab.OpenAppId = learned;
            var first = tab.OpenFile is null;
            var moved = !first && !string.Equals(file, tab.OpenFile, StringComparison.OrdinalIgnoreCase);
            // What this window has just written itself (and the few lines the tool adds right after a turn) is already on screen.
            if (first || DateTime.UtcNow < tab.SettleUntil) { (tab.OpenId, tab.OpenFile, tab.OpenLength) = (now, file, length); if (moved) chat.Reset(now); return; }
            if (!moved && length == tab.OpenLength) return;
            if (moved) chat.Reset(now);   // the app moved the conversation on to a new file: the next message goes there
            await ShowHistoryAsync(tab, now, chat.Cwd, file, live: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException) { }
        finally { tab.Following = false; }
    }

    private static string MesaStamp(Mesa mesa)
    {
        try
        {
            var folder = Path.GetDirectoryName(mesa.LogFile);
            if (folder is null || !Directory.Exists(folder)) return "";
            long count = 0, newest = 0;
            foreach (var file in new DirectoryInfo(folder).EnumerateFiles("*.jsonl")) { count++; newest = Math.Max(newest, file.LastWriteTimeUtc.Ticks); }
            return count + ":" + newest;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return ""; }
    }

    /// <summary>
    /// A conversation's history as the page message, read away from the screen: the file's size, its
    /// title and its lines. Length 0 with a null message: the file is gone.
    /// </summary>
    private async Task<(string? Json, long Length)> ReadHistoryAsync(CentralTab tab, string id, string cwd, string file, bool live)
    {
        var claude = tab.Id == "claude";
        var known = CentralLibrary.TitleOf(tab.Kind, id) ?? tab.Titles.GetValueOrDefault(id);
        return await Task.Run(() =>
        {
            if (!File.Exists(file)) return ((string?)null, 0L);
            var length = new FileInfo(file).Length;
            var title = known ?? (claude ? ChatSessions.Claude(140) : ChatSessions.Codex(140)).FirstOrDefault(s => s.Id == id)?.Title ?? "Conversa";
            string json;
            if (claude)
            {
                var (lines, truncated) = ChatSessions.ClaudeHistory(file);
                json = "{\"t\":\"history\",\"id\":" + JsonSerializer.Serialize(id) + ",\"cwd\":" + JsonSerializer.Serialize(cwd) + ",\"title\":" + JsonSerializer.Serialize(title) +
                    ",\"live\":" + (live ? "true" : "false") + ",\"truncated\":" + (truncated ? "true" : "false") + ",\"lines\":[" + string.Join(',', lines) + "]}";
            }
            else
            {
                var (turns, truncated) = ChatSessions.CodexHistory(file);
                json = JsonSerializer.Serialize(new { t = "history", id, cwd, title, live, truncated, lines = turns }, ResponseFile.Wire);
            }
            return (json, length);
        });
    }

    private async Task ShowHistoryAsync(CentralTab tab, string id, string cwd, string file, bool live)
    {
        var gen = tab.OpenGen;
        var (json, length) = await ReadHistoryAsync(tab, id, cwd, file, live);
        // A newer open, an open still being read, or a reserved/busy send: the page or new send owns the conversation.
        if (json is null || IsDisposed || tab.Gone || gen != tab.OpenGen || tab.OpeningGen != 0 || (live && Occupied(tab))) return;
        (tab.OpenId, tab.OpenFile, tab.OpenLength) = (id, file, length);
        Post(tab, json);
    }

    private Task OpenSessionAsync(CentralTab tab, string id, string cwd, string file) => OpenSessionCoreAsync(tab, id, cwd, file, BeginOpening(tab));

    /// <summary>
    /// Opens a saved conversation under the token <paramref name="gen"/>: the history is read first, and
    /// only then, if the token is still the current one, the session, the folder and the history land together. Before,
    /// the chat already pointed at the new conversation while its history was still being read.
    /// </summary>
    private async Task OpenSessionCoreAsync(CentralTab tab, string id, string cwd, string file, int gen)
    {
        try
        {
            var exists = await Task.Run(() => Directory.Exists(cwd) && File.Exists(file));
            if (IsDisposed || gen != tab.OpenGen) return;
            if (!exists) { Post(tab, new { t = "error", text = "Esta conversa não está mais no disco." }); return; }
            var (json, length) = await ReadHistoryAsync(tab, id, cwd, file, live: false);
            if (IsDisposed || gen != tab.OpenGen) return;   // another conversation was asked for meanwhile
            if (json is null) { Post(tab, new { t = "error", text = "Esta conversa não está mais no disco." }); return; }
            ClearTabTimeline(tab);
            tab.Chat!.Reset(id);
            ForgetTurns(tab.Chat!);
            SetCwd(tab, cwd);
            (tab.OpenId, tab.OpenFile, tab.OpenLength, tab.SettleUntil, tab.OpenAppId) = (id, file, length, default, null);
            Post(tab, json);
        }
        finally { EndOpening(tab, gen); }
    }

    /// <summary>A saved table: each agent goes back to its own conversation, and the page shows the table's log.</summary>
    private async Task OpenMesaAsync(CentralTab tab, Mesa mesa, string id, string cwd, string file)
    {
        var gen = BeginOpening(tab);
        try
        {
            var folder = Path.GetDirectoryName(file)!;
            var read = await Task.Run(() =>
            {
                if (!Directory.Exists(cwd) || !File.Exists(file)) return ((List<string>, Dictionary<string, string>, bool, Dictionary<string, string>, string)?)null;
                var r = Mesa.Read(file);
                return (r.Lines, r.Sessions, r.Truncated, Mesa.ReadRoles(file), Mesa.List(folder).FirstOrDefault(t => t.Id == id)?.Title ?? "Mesa");
            });
            if (IsDisposed || gen != tab.OpenGen) return;   // another table or conversation was opened meanwhile
            if (read is not { } got) { Post(tab, new { t = "error", text = "Esta mesa não está mais no disco." }); return; }
            var (lines, sessions, truncated, roles, title) = got;
            // A log whose first line does not name this table comes back empty: nothing is resumed from it.
            if (lines.Count == 0 && sessions.Count == 0) { Post(tab, new { t = "error", text = "Não foi possível abrir esta mesa: o registro dela não confere." }); return; }
            ClearTabTimeline(tab);
            foreach (var (agent, chat) in tab.Agents) { chat.Reset(sessions.GetValueOrDefault(agent)); ForgetTurns(chat); }
            mesa.Resume(id, sessions);
            // The table's own roles come back with it, and the page is told the effective state: Resume turns
            // the automatic handoff off, and the selector used to keep showing it on.
            foreach (var (agent, role) in roles) mesa.SetRole(agent, role, logChange: false);
            SetCwd(tab, cwd);
            Post(tab, "{\"t\":\"history\",\"mesa\":true,\"id\":" + JsonSerializer.Serialize(id) + ",\"convGen\":" + gen + ",\"cwd\":" + JsonSerializer.Serialize(cwd) + ",\"title\":" + JsonSerializer.Serialize(title) +
                ",\"truncated\":" + (truncated ? "true" : "false") + ",\"lines\":[" + string.Join(',', lines) + "]}");
            PostMesaState(tab, mesa);
        }
        finally { EndOpening(tab, gen); }
    }

    /// <summary>
    /// What a reopened (or reloaded) table is, for the page: each agent's conversation and role and the
    /// effective automatic handoff. With the sessions back, "Compactar" works again and the role selector shows the
    /// table's own roles.
    /// </summary>
    private void PostMesaState(CentralTab tab, Mesa mesa)
    {
        Post(tab, new
        {
            t = "mesaState", autoPass = mesa.AutoPass,
            agents = tab.Agents.ToDictionary(a => a.Agent, a => new { session = a.Chat.SessionId, role = mesa.RoleOf(a.Agent) })
        });
        Post(tab, new { t = "autoPass", on = mesa.AutoPass });
        foreach (var (agent, _) in tab.Agents) Post(tab, new { t = "roleChanged", agent, role = mesa.RoleOf(agent) });
    }

    private static string LogoUrl(string resourceName)
    {
        var assembly = typeof(CentralForm).Assembly;
        var resource = assembly.GetManifestResourceNames().FirstOrDefault(n => n.EndsWith("." + resourceName, StringComparison.Ordinal));
        if (resource is null) return "";
        using var stream = assembly.GetManifestResourceStream(resource)!;
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return "data:image/png;base64," + Convert.ToBase64String(memory.ToArray());
    }

    // ---------------------------------------------------------------- tests and pictures

    /// <summary>Feeds recorded lines to a chat tab as if the tool had answered (pictures of the layout, no tool is run).</summary>
    internal async Task<bool> ReplayAsync(string tabId, string userText, IEnumerable<string> lines, string? agent = null)
    {
        if (_tabs.FirstOrDefault(t => t.Id == tabId) is not { } tab) return false;
        for (var i = 0; i < 100 && !tab.PageReady; i++) await Task.Delay(100);
        if (!tab.PageReady || tab.View?.CoreWebView2 is not { } core) return false;
        var to = agent is null ? "" : "\"agent\":" + JsonSerializer.Serialize(agent) + ",";
        if (userText.Length > 0) await core.ExecuteScriptAsync(agent is null ? "userBubble(" + JsonSerializer.Serialize(userText) + ")" : "as(" + JsonSerializer.Serialize(agent) + ", () => userBubble(" + JsonSerializer.Serialize(userText) + "))");
        foreach (var line in lines) EnqueuePost(tab, "{\"t\":\"line\"," + to + "\"data\":" + line + "}");
        FlushTabQueue(tab, int.MaxValue);
        return true;
    }

    internal async Task<string> EvalAsync(string tabId, string script)
    {
        return FindPage(tabId)?.View?.CoreWebView2 is { } core ? await core.ExecuteScriptAsync(script) : "";
    }

    /// <summary>A browser-level command (tests use it for real mouse input: hover and clicks as the pointer makes them).</summary>
    /// <summary>The same two for any page, the site chat's included (tests).</summary>
    internal static async Task<string> EvalInAsync(CentralTab? tab, string script) => tab?.View?.CoreWebView2 is { } core ? await core.ExecuteScriptAsync(script) : "";

    internal async Task DevToolsAsync(string tabId, string method, string json)
    {
        if (FindPage(tabId)?.View?.CoreWebView2 is { } core) await core.CallDevToolsProtocolMethodAsync(method, json);
    }

    /// <summary>The window as the screen compositor has it: title bar, tabs and the page inside the browser.</summary>
    internal new Bitmap Capture()
    {
        var shot = new Bitmap(Width, Height);
        using var g = Graphics.FromImage(shot);
        var hdc = g.GetHdc();
        try { PrintWindow(Handle, hdc, 2); }   // PW_RENDERFULLCONTENT: includes the browser's own surface
        finally { g.ReleaseHdc(hdc); }
        return shot;
    }

    internal Rectangle FooterBounds => _scene?.Bounds ?? Rectangle.Empty;
    internal string FooterInfo => $"{_scene?.Dock} {_scene?.Bounds} visível {_scene?.Visible} · janela {ClientSize} · página {_host.Bounds} · abas {_strip.Bounds}";

    /// <summary>The footer alone, as it paints itself now (a check's picture: the compositor's copy goes stale off screen).</summary>
    internal Bitmap? FooterShot()
    {
        if (_scene is not { Visible: true, Width: > 0, Height: > 0 }) return null;
        var shot = new Bitmap(_scene.Width, _scene.Height);
        _scene.DrawToBitmap(shot, new Rectangle(0, 0, shot.Width, shot.Height));
        return shot;
    }

    [DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);
}

/// <summary>How the Central borrows the panel's row of rooms: its size, a picture of it at a scale, and the panel itself.</summary>
internal sealed record PanelScene(Func<float, SizeF> Size, Action<float> Stack, Func<float, bool, Bitmap?> Render, Func<int> Interval,
    Action<PointF, MouseButtons> Click, Action<PointF, int> Wheel, Func<PointF, bool> Hot)
{
    /// <summary>The "?" of a card under a point of the footer: its sheet, a key and the icon (panel units).</summary>
    public Func<PointF, (InfoSheet Sheet, string Key, RectangleF Icon)?>? Info { get; init; }
    /// <summary>Monotonic revision bumped when scene inputs change. A size
    /// asked for (<c>Size</c>) is not one of them, only the arrangement really put in use (<c>Stack</c>): the footer measures
    /// the arrangements it is not using at every fit, and keeps its picture while the revision holds.</summary>
    public Func<long>? Revision { get; init; }
    /// <summary>True when active motion/countdowns warrant fast animation ticks.</summary>
    public Func<bool>? IsAnimated { get; init; }
    /// <summary>How many cards the panel shows (the footer of only the cards picks its columns by it).</summary>
    public Func<int>? Items { get; init; }
    /// <summary>False when the panel draws only the cards: the right column then has no rooms.</summary>
    public Func<bool>? Rooms { get; init; }
    /// <summary>The card under a point (panel units; true also counts its room), for dragging and the right click.</summary>
    public Func<PointF, bool, string?>? CardAt { get; init; }
    public Func<string, RectangleF>? CardBounds { get; init; }
}

/// <summary>
/// The panel's characters and cards along the bottom of the Central, or in a column on its right, drawn by the panel
/// with its live state. A click or the wheel acts on the card under the pointer as it does on the panel, a card can be
/// dragged to another place, and the panel itself stays closed.
/// </summary>
internal sealed class CentralScene : Control
{
    private readonly PanelScene _panel;
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 200 };
    private Bitmap? _frame;
    private long _renderedRev = -1;
    private float _renderedZoom;
    private float _renderedCard = float.NaN;
    private DateTime _renderedTickUtc = DateTime.MinValue;
    internal int RenderCountForTests { get; private set; }

    private float _s = 1;

    public CentralScene(PanelScene panel)
    {
        _panel = panel;
        Dock = DockStyle.Bottom;
        TabStop = false;
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        _timer.Tick += (_, _) => Next(true);
        CardCatalog.Changed += CardsChanged;
    }

    private void CardsChanged() { if (!IsDisposed) { SuppressGesture(); Relayout(); } }

    private float Pad => 6 * _s;

    private float _card;      // 0 = the single row; -1 = every room beside its card, in two columns; -2 = the column on the right
    private const float Beside = -1, Tower = -2, Tower3 = -3, Tower1 = -4;
    private static float TowerShare(float card) => card == Tower3 ? 0.44f : card == Tower1 ? 0.26f : 0.34f;
    /// <summary>The widest part of the window the column of only the cards takes: one column of them, or two.</summary>
    private static float CardsShare(float card) => CentralCardsSize.CardsShare((int)(card / MonitorForm.FooterGridCode));
    /// <summary>The footer's code for only the cards in that many columns, each card at its own width (the column on the right).</summary>
    private static float GridCode(int columns) => columns * MonitorForm.FooterGridCode + MonitorForm.GridCellMin;

    /// <summary>"bottom" or "right" (Settings → Aparência and the gear): set by the Central.</summary>
    internal Func<string> Position = () => "bottom";
    private bool OnRight => Position() == "right";
    /// <summary>The address row's height while it is not showing: the column is measured as if it were, so going from
    /// the T3 tab to a site and back changes neither its width nor where its cards are.</summary>
    internal Func<int> MissingHeight = () => 0;
    private float ColumnHeight => Math.Max(1, Height - MissingHeight() - 2 * Pad);
    internal string? DockForTests => Dock.ToString();

    /// <summary>
    /// Along the bottom: the whole width when that fits in the share of the window's height the arrangement may take;
    /// otherwise as tall as that allows, centred. On the right: as
    /// tall as the column really is, up to the share of the window's width the arrangement may take and to
    /// CentralCardsSize.MaxZoom; the cards alone no longer stop at 90% of their own size there, which left a tall window
    /// with a band above and another below them (four cards or more; up to three keep that reading size while the size is
    /// automatic, CentralCardsSize.AutoZoom). With the divider dragged (<see cref="_room"/>), the size the user chose
    /// replaces the built-in share on either side, and nothing else stops the cards.
    /// </summary>
    private float ZoomOf(float card)
    {
        var size = _panel.Size(card);
        if (size.Width <= 0 || size.Height <= 0 || Parent is null) return 0;
        // Only the cards along the bottom: the zoom FitCards chose with the arrangement (CentralFooterFit.CardsBottom).
        if (card >= MonitorForm.FooterGridCode && Dock == DockStyle.Bottom && card == _cardsCode && _cardsZoom > 0) return _cardsZoom;
        var grid = card >= MonitorForm.FooterGridCode && Dock == DockStyle.Right;
        if (grid || card <= Tower)
        {
            if (_roomRight && _room > 0) return CentralCardsSize.ZoomRight(size, ColumnHeight, _room, Pad, float.MaxValue);
            // Three cards alone or fewer stay at the reading size, as before (CentralCardsSize.AutoZoom).
            var most = grid ? CentralCardsSize.AutoZoom(_panel.Items?.Invoke() ?? 6) : CentralCardsSize.MaxZoom;
            var zoom = CentralCardsSize.ZoomRight(size, ColumnHeight, Parent.ClientSize.Width * (grid ? CardsShare(card) : TowerShare(card)), Pad, most * _s);
            return card == Tower1 ? Math.Min(zoom, 0.95f * _s) : zoom;   // one or two cards alone stay at reading size
        }
        if (!_roomRight && _room > 0) return Math.Min((Width - 2 * Pad) / size.Width, (_room - 2 * Pad) / size.Height);
        var fit = Math.Min((Width - 2 * Pad) / size.Width, Math.Max(150 * _s, Parent.ClientSize.Height * (card != 0 ? 0.42f : 0.36f)) / size.Height);
        // Only the cards: they stop a little under their own size, so the footer gets smaller instead of the cards bigger.
        return CardsAlone ? Math.Min(fit, CardsZoom * _s) : fit;
    }

    /// <summary>
    /// What the divider gave the cards on the side they are on, padding included (the column's width
    /// on the right, the footer's height along the bottom); 0 = automatic. Worked out by <see cref="Fit"/> for the window as
    /// it is, between the least the cards are read at and what leaves the page its own (CentralCardsSize).
    /// </summary>
    private float _room;
    private bool _roomRight;   // the side it was worked out for

    private float RoomNow()
    {
        if (Parent is null) return 0;
        var right = _roomRight = OnRight;
        var share = _gripShare ?? UserShare(right ? "right" : "bottom");
        // On the other side still (the move is on its way, Redock): measured right after it.
        if (!(share > 0) || Dock != (right ? DockStyle.Right : DockStyle.Bottom)) return 0;
        var (window, alone) = (Parent.ClientSize, CardsAlone && _panel.Items is not null);
        if (right)
            return CentralCardsSize.RoomRight(share, window.Width, ColumnHeight, _s, Pad,
                alone ? new[] { 1, 2 }.Select(columns => _panel.Size(GridCode(columns))) : new[] { Tower1, Tower, Tower3 }.Select(_panel.Size));
        var items = Math.Max(1, _panel.Items?.Invoke() ?? 1);
        // The page starts under whatever is docked at the top (the title, the tabs with the address row).
        var top = Parent.Controls.Cast<Control>().Where(c => c.Visible && c.Dock == DockStyle.Top).Select(c => c.Bottom).DefaultIfEmpty(Parent.Padding.Top).Max();
        // The cards alone never go under the size they are read at, so their least is the height their
        // arrangement needs at this width (two rows on a narrow window), not one row's: under it they were cut off.
        return CentralCardsSize.RoomBottom(share, window.Height, window.Height - top - Parent.Padding.Bottom - MissingHeight(), _s,
            alone ? CentralFooterFit.LeastBottom(items, window.Width - 2 * Pad, _s, Pad, MonitorForm.GridCellMin, MonitorForm.GridCellMax, GridOf(items))
                : CentralCardsSize.MinHeight(new[] { 0f, Beside }.Select(_panel.Size), _s, Pad));
    }

    /// <summary>The grid's picture by its sums: asking the panel for each try would make it draw the footer again.</summary>
    private static Func<int, float, SizeF> GridOf(int items) =>
        (columns, cell) => CentralFooterFit.GridPicture(items, columns, MathF.Floor(cell), MonitorForm.FooterGridCardHeight, MonitorForm.CardsGap);

    /// <summary>
    /// No rooms: the cards-only choice, the Moderno, or a panel with no rooms to draw. What the panel really draws
    /// decides (CentralFooterFit.CardsAlone); the choice alone gave the rooms the grid's code.
    /// </summary>
    private bool CardsAlone => CentralFooterFit.CardsAlone(_panel.Rooms?.Invoke(), CardsOnly());

    /// <summary>The panel shows only the cards (no rooms): set by the Central.</summary>
    internal Func<bool> CardsOnly = () => false;
    private const float CardsZoom = 0.9f;
    /// <summary>The arrangement of only the cards along the bottom and its zoom (FitCards).</summary>
    private float _cardsCode = float.NaN, _cardsZoom;
    /// <summary>The height of the rooms' footer and the window it was for: "only the cards" stays shorter in that window.</summary>
    private int _roomsHeight;
    private Size _roomsFor;

    private float Zoom() => ZoomOf(_card);

    /// <summary>
    /// Along the bottom (the default): one row of rooms over their cards, or every room beside its own card in two
    /// columns, whichever shows the rooms clearly larger. On the right: the rooms above their cards in a column from
    /// the tabs to the bottom, two wide (three or one when that shows them clearly larger).
    /// </summary>
    public void Fit(float scale)
    {
        _s = scale;
        _room = RoomNow();
        if (CardsAlone && Parent is not null && _panel.Items is not null) { if (OnRight) FitCardsRight(); else FitCards(); return; }
        var card = 0f;
        if (OnRight && Parent is not null)
        {
            card = Tower;
            var items = _panel.Items?.Invoke() ?? 6;
            // Up to three cards stay in one column unless two show them clearly larger (a short window).
            float one = ZoomOf(Tower1), two = ZoomOf(Tower);
            if (items == 1 || (items <= 3 ? two <= one * 1.15f : one > two * 1.15f)) card = Tower1;
            else if (items > 3)
            {
                float z2 = ZoomOf(Tower), z3 = ZoomOf(Tower3);
                // The page keeps a wide share; when two columns would be too small to read, it gives up some of it.
                // (with the divider dragged the user already said how much the page keeps.)
                var page = z2 < 0.6f * _s ? 760 : 980;
                if (z3 > z2 * 1.15f && (_room > 0 || Parent.ClientSize.Width - _panel.Size(Tower3).Width * z3 >= page * _s)) card = Tower3;
            }
            // Dragged too narrow for that arrangement to be read: the one that still is, if there is one.
            if (_room > 0 && items > 1 && ZoomOf(card) < CentralFooterFit.MinUsefulZoom * _s
                && (items > 3 ? new[] { Tower1, Tower, Tower3 } : [Tower1, Tower]).MaxBy(ZoomOf) is var read && ZoomOf(read) >= CentralFooterFit.MinUsefulZoom * _s) card = read;
        }
        // A room is 285 of the panel's units wide in the row and 387 beside its card (as tall as the card).
        else if (Parent is not null && _panel.Size(Beside) != _panel.Size(0) && ZoomOf(Beside) * 387 > ZoomOf(0) * 285 * 1.15f) card = Beside;
        var switched = card != _card;
        if (switched) { _card = card; _frame?.Dispose(); _frame = null; }
        var dock = card <= Tower ? DockStyle.Right : DockStyle.Bottom;
        if (Dock != dock) { Redock(dock); return; }
        _panel.Stack(_card);
        if (card <= Tower) { FitWidth(switched); return; }
        var zoom = Zoom();
        if (zoom <= 0) return;
        var height = CentralCardsSize.Ended(_panel.Size(_card).Height * zoom + 2 * Pad, _roomRight ? 0 : _room);
        // The rooms' footer for this window: "only the cards" stays shorter than it (CentralFooterFit.CardsBottom).
        // (Its own height, not one the user dragged it to.)
        if (_room <= 0) (_roomsHeight, _roomsFor) = (height, Parent?.ClientSize ?? Size.Empty);
        if (height != Height)
        {
            Height = height;      // (resizing draws the new arrangement)
            // Called from inside the window's own layout, which ignores a nested one: the page above is placed right after it.
            if (IsHandleCreated) BeginInvoke(() => { if (!IsDisposed) Parent?.PerformLayout(); });
        }
        else if (switched) Next(false);
    }

    private void Redock(DockStyle dock)
    {
        Dock = dock;
        if (dock == DockStyle.Right && Parent is not null) Width = Parent.ClientSize.Width / 3;
        // Called from inside the window's own layout, which ignores a nested one: lay out again right after it,
        // and measure the new side then.
        if (IsHandleCreated) BeginInvoke(() => { if (IsDisposed || Parent is null) return; Parent.PerformLayout(); Fit(_s); Next(false); });
    }

    /// <summary>The column on the right is exactly as wide as its picture (with the divider dragged, never so narrow that it
    /// is not drawn: CentralCardsSize.ColumnWidth).</summary>
    private void FitWidth(bool switched)
    {
        var size = _panel.Size(_card);
        var fit = ZoomOf(_card);
        if (fit <= 0) return;
        var width = CentralCardsSize.ColumnWidth(size.Width * fit + 2 * Pad, _roomRight ? _room : 0);
        if (width != Width)
        {
            Width = width;
            if (IsHandleCreated) BeginInvoke(() => { if (!IsDisposed) Parent?.PerformLayout(); });   // its left edge moves with it
        }
        else if (switched) Next(false);
        else Invalidate();
    }

    /// <summary>
    /// Only the cards on the right: two columns of them on a wide window with more than three, one column otherwise,
    /// never so wide that the page or the chat beside it is squeezed, and never taller than the window.
    /// The choice and its sums are CentralCardsSize.CardsRight, the same ones <see cref="ZoomOf"/> uses, so
    /// they also run without a window; the cards take the column's height instead of stopping at 90% of their size.
    /// </summary>
    private void FitCardsRight()
    {
        if (Dock != DockStyle.Right) { Redock(DockStyle.Right); return; }
        var items = Math.Max(1, _panel.Items!());
        var fit = CentralCardsSize.CardsRight(items, Parent!.ClientSize.Width, ColumnHeight, _s, Pad, _room, columns => _panel.Size(GridCode(columns)));
        var card = GridCode(fit.Columns);
        var switched = card != _card;
        if (switched) SwitchTo(card);
        _panel.Stack(_card);
        FitWidth(switched);
    }

    /// <summary>
    /// Only the cards: always along the bottom, as many columns as fit at reading size (one row of six on a wide window,
    /// three or two as it narrows), the cards widened to the whole width, and the footer exactly as tall as the rows.
    /// </summary>
    private void FitCards()
    {
        if (Dock != DockStyle.Bottom) { Redock(DockStyle.Bottom); return; }
        var items = Math.Max(1, _panel.Items!());
        var avail = Parent!.ClientSize.Width - 2 * Pad;
        // Two rows of three at reading size made "only the cards" taller than the rooms
        // with their cards. The arrangement that shows the cards largest under a height shorter than the rooms' footer
        // (CentralFooterFit.CardsBottom); never smaller than a useful size.
        var rooms = _roomsFor == Parent.ClientSize ? _roomsHeight : 0;
        // With the divider dragged, the height chosen replaces both limits and the 90% of the cards' size.
        var fit = CentralFooterFit.CardsBottom(items, avail, Parent.ClientSize.Height, rooms, _s, Pad,
            MonitorForm.GridCellMin, MonitorForm.GridCellMax, _room > 0 ? float.MaxValue : CardsZoom * _s, GridOf(items), _room);
        var card = fit.Columns * MonitorForm.FooterGridCode + fit.Cell;
        (_cardsCode, _cardsZoom) = (card, fit.Zoom);
        var switched = card != _card;
        if (switched) SwitchTo(card);
        _panel.Stack(_card);
        var z2 = Zoom();
        if (z2 <= 0) return;
        var height = CentralCardsSize.Ended(_panel.Size(_card).Height * z2 + 2 * Pad, _roomRight ? 0 : _room);
        if (height != Height)
        {
            Height = height;
            // The page above takes the height the footer gave back (or gives it) right away.
            if (IsHandleCreated) BeginInvoke(() => { if (!IsDisposed) Parent?.PerformLayout(); });
        }
        else if (switched) Next(false);
    }

    /// <summary>Forgets the arrangement and the picture and lays both out again for the window as it is now.</summary>
    public void Relayout()
    {
        SuppressGesture();
        if (!Visible || IsDisposed) return;
        _card = float.NaN;
        _renderedRev = -1;
        _frame?.Dispose();
        _frame = null;
        Fit(_s);
        Next(false);
    }

    public void InvalidateScene()
    {
        if (IsDisposed) return;
        _renderedRev = -1;
        if (Visible) Next(false); else Invalidate();
    }

    internal void TriggerTickForTests(bool tick = true) => Next(tick);

    private void Next(bool tick)
    {
        if (!Visible || Width < CentralCardsSize.DrawnWidth || IsDisposed) return;
        // Each frame redraws every room and card, which is the Central's main cost: when active & animated it runs smoothly,
        // when idle it slows down to ambient ticks, and identical non-tick redraws reuse the cached bitmap.
        var form = FindForm();
        if (form is { WindowState: FormWindowState.Minimized }) { _timer.Interval = 2000; return; }
        var active = ReferenceEquals(Form.ActiveForm, form);
        var animated = _panel.IsAnimated?.Invoke() ?? true;
        _timer.Interval = active
            ? (animated ? Math.Clamp(_panel.Interval() * 2, 250, 500) : 2000)
            : (animated ? 1500 : 4000);
        var zoom = Zoom();
        if (zoom <= 0) return;
        var rev = _panel.Revision?.Invoke() ?? -1;
        // A stationary pointer must not pin yesterday's sheet when the reading changes.
        if (_info is { Visible: true } && rev != _renderedRev)
        {
            _info.Forget();
            ShowInfo(ToPanel(PointToClient(Cursor.Position)));
        }
        var sameView = _frame is not null && rev >= 0 && rev == _renderedRev && Math.Abs(zoom - _renderedZoom) < 0.001f && _card == _renderedCard;
        if (sameView && (!tick || (!animated && (DateTime.UtcNow - _renderedTickUtc).TotalMilliseconds < 1800)))
        {
            if (_stale) { _stale = false; Invalidate(); }   // back at the size the picture was drawn for
            return;
        }
        // While the window's edge is being dragged every size event asked for the whole picture again
        // (every room and card, dozens of times a second). Now it is drawn at most every SizingGapMs during the drag;
        // between two drawings the last one is shown stretched to the new size, and stopping or letting go draws the
        // exact one. Only for a change of size: new numbers (another revision) are drawn at once, as before.
        var sameContent = _frame is not null && rev >= 0 && rev == _renderedRev && _renderedZoom > 0 && (_card == _renderedCard || SameGrid(_card, _renderedCard));
        if (!tick && HoldWhileSizing(Sizing, sameContent, (DateTime.UtcNow - _renderedTickUtc).TotalMilliseconds))
        {
            _stale = true;
            Settle();
            Invalidate();
            return;
        }
        _stale = false;
        var old = _frame;
        try
        {
            _frame = _panel.Render(zoom, tick);
            _renderedRev = rev;
            _renderedZoom = zoom;
            _renderedCard = _card;
            _renderedTickUtc = DateTime.UtcNow;
            RenderCountForTests++;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.Runtime.InteropServices.ExternalException)
        {
            _frame = null;
            _renderedRev = -1;
        }
        old?.Dispose();
        Invalidate();
    }

    protected override void OnResize(EventArgs e) { base.OnResize(e); SuppressGesture(); Fit(_s); Next(false); }
    // One resize listener on the current parent only: each move used to add another one, never removed.
    private Control? _resizeParent;
    private void ParentResized(object? sender, EventArgs e) => Fit(_s);
    protected override void OnParentChanged(EventArgs e)
    {
        base.OnParentChanged(e);
        if (_resizeParent is not null) _resizeParent.Resize -= ParentResized;
        _resizeParent = Parent;
        if (_resizeParent is not null) _resizeParent.Resize += ParentResized;
        WatchSizing(FindForm());
    }

    // ---------------------------------------------------------------- the window's edge being dragged

    /// <summary>The least time between two drawings of the whole picture while the window is being sized by hand.</summary>
    internal const int SizingGapMs = 120;
    private bool _sizing, _stale;   // _stale: the picture kept was drawn for another size
    /// <summary>The window's edge is being dragged, or the divider beside the cards: the same economy of drawings.</summary>
    private bool Sizing => _sizing || _gripMoved;
    private Form? _sizingForm;
    private System.Windows.Forms.Timer? _settle;

    internal static bool HoldWhileSizing(bool sizing, bool sameContent, double sinceLastMs) => sizing && sameContent && sinceLastMs >= 0 && sinceLastMs < SizingGapMs;

    /// <summary>The same number of columns of only the cards, with cards of another width: the kept picture can stand in for it.</summary>
    internal static bool SameGrid(float a, float b) =>
        a >= MonitorForm.FooterGridCode && b >= MonitorForm.FooterGridCode && (int)(a / MonitorForm.FooterGridCode) == (int)(b / MonitorForm.FooterGridCode);

    /// <summary>Another arrangement: the picture goes, except in the middle of a drag of the edge, where it stands in for a moment.</summary>
    private void SwitchTo(float card)
    {
        var keep = Sizing && _frame is not null && SameGrid(card, _renderedCard);
        _card = card;
        if (keep) { _stale = true; return; }
        _frame?.Dispose();
        _frame = null;
    }

    private void WatchSizing(Form? form)
    {
        if (ReferenceEquals(form, _sizingForm)) return;
        if (_sizingForm is not null) { _sizingForm.ResizeBegin -= SizingBegan; _sizingForm.ResizeEnd -= SizingEnded; }
        _sizingForm = form;
        _sizing = false;
        if (form is not null) { form.ResizeBegin += SizingBegan; form.ResizeEnd += SizingEnded; }
    }

    private void SizingBegan(object? sender, EventArgs e) => _sizing = true;

    private void SizingEnded(object? sender, EventArgs e)
    {
        _sizing = false;
        _settle?.Stop();
        if (_stale && !IsDisposed) Next(false);
    }

    /// <summary>The drag stopped without letting go: the exact picture comes right after the gap, not at the next tick.</summary>
    private void Settle()
    {
        if (_settle is null)
        {
            _settle = new System.Windows.Forms.Timer { Interval = SizingGapMs + 10 };
            _settle.Tick += (_, _) => { _settle.Stop(); if (_stale && !IsDisposed) Next(false); };
        }
        _settle.Stop();
        _settle.Start();
    }

    internal void SizingForTests(bool sizing) { if (sizing) SizingBegan(null, EventArgs.Empty); else SizingEnded(null, EventArgs.Empty); }
    internal bool StaleForTests => _stale;

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        if (Visible) { WatchSizing(FindForm()); Fit(_s); Next(false); _timer.Start(); }
        else { _timer.Stop(); _settle?.Stop(); _stale = false; _renderedRev = -1; _frame?.Dispose(); _frame = null; HideInfo(); }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        using (var back = new SolidBrush(Theme.Skin(Color.FromArgb(9, 11, 19)))) g.FillRectangle(back, ClientRectangle);
        using (var line = new Pen(Theme.Skin(Color.FromArgb(30, 36, 54))))
            if (Dock == DockStyle.Right) g.DrawLine(line, 0, 0, 0, Height); else g.DrawLine(line, 0, 0, Width, 0);
        PaintGrip(g);
        if (_frame is not { } frame) return;
        if (_stale)
        {
            // Drawn for another size: shown at the size the next one will have, for at most SizingGapMs.
            var (now, size) = (Zoom(), _panel.Size(_card));
            if (now <= 0) return;
            var want = new Size(Math.Max(1, (int)Math.Ceiling(size.Width * now)), Math.Max(1, (int)Math.Ceiling(size.Height * now)));
            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.Bilinear;
            g.DrawImage(frame, new Rectangle(Origin(want), want));
            return;
        }
        var origin = Origin(frame);
        g.DrawImageUnscaled(frame, origin.X, origin.Y);
        if (_dragging && _dragId is not null && Zoom() is > 0 and var zoom)
            MonitorForm.PaintDragMarks(g, OnScreen(_dragId, origin, zoom), _dropId is null ? RectangleF.Empty : OnScreen(_dropId, origin, zoom), _s);
    }

    private RectangleF OnScreen(string id, Point origin, float zoom) =>
        _panel.CardBounds?.Invoke(id) is { IsEmpty: false } r ? new RectangleF(origin.X + r.X * zoom, origin.Y + r.Y * zoom, r.Width * zoom, r.Height * zoom) : RectangleF.Empty;

    /// <summary>
    /// Where the picture goes: centred along the bottom; in the column on the right, at its top, under the height kept for
    /// the address row. It was centred there too, so when the width (or the largest zoom) stopped the
    /// cards the room left over was split above and below them; now it is all under them (CentralCardsSize.TopOf).
    /// </summary>
    private Point Origin(Bitmap frame) => Origin(frame.Size);
    private Point Origin(Size frame) => new((Width - frame.Width) / 2,
        Dock == DockStyle.Right ? CentralCardsSize.TopOf(MissingHeight(), Pad) : (Height - frame.Height) / 2);

    /// <summary>A point of this control as a point of the picture, in the panel's own units.</summary>
    private PointF? ToPanel(Point p)
    {
        if (_frame is not { } frame) return null;
        var zoom = Zoom();
        if (zoom <= 0) return null;
        var origin = Origin(frame);
        var x = (p.X - origin.X) / zoom;
        var y = (p.Y - origin.Y) / zoom;
        return x < 0 || y < 0 || x > frame.Width / zoom || y > frame.Height / zoom ? null : new PointF(x, y);
    }

    // ---------------------------------------------------------------- dragging a card, and its right click

    private string? _dragId, _dropId;
    private Point _dragStart;
    private bool _dragging, _pressed, _suppressed;
    internal bool Dragging => _dragging;
    /// <summary>The mouse buttons held right now (the checks replace it).</summary>
    internal Func<MouseButtons> HeldButtons = () => MouseButtons;
    /// <summary>The menu of a card without a right click of its own: set by the Central.</summary>
    internal Action<string, Point>? CardMenu;

    /// <summary>The middle of a card in this control's pixels (for the checks).</summary>
    internal Point? CardCenterForTests(string id)
    {
        if (_frame is not { } frame || Zoom() is not (> 0 and var zoom)) return null;
        var r = OnScreen(id, Origin(frame), zoom);
        return r.IsEmpty ? null : new Point((int)(r.X + r.Width / 2), (int)(r.Y + r.Height * 0.6f));
    }

    /// <summary>A card's whole rectangle in this control's pixels (for the checks).</summary>
    internal RectangleF CardRectForTests(string id) =>
        _frame is { } frame && Zoom() is > 0 and var zoom ? OnScreen(id, Origin(frame), zoom) : RectangleF.Empty;

    private string? CardAt(Point p, bool rooms) => ToPanel(p) is { } point ? _panel.CardAt?.Invoke(point, rooms) : null;

    // ---------------------------------------------------------------- the divider beside the cards

    /// <summary>
    /// The share of the window the user gave the cards on a side ("right": of its
    /// width; "bottom": of its height; 0 = automatic). Set by the Central, from its settings.
    /// </summary>
    internal Func<string, double> UserShare = _ => 0;
    /// <summary>
    /// The divider was let go at a share of the window (0: two clicks on it, back to automatic): the Central saves it.
    /// False when it could not be saved: the cards go back to the size that is saved. Without it there is no divider.
    /// </summary>
    internal Func<string, double, bool>? SaveShare;

    private bool _gripHot, _gripPress, _gripMoved;
    private Point? _gripFrom;      // where on the screen the divider was taken; null: this press does not drag (two clicks)
    private Point _gripFar;        // the cards' far corner on the screen then (it stays put), plus where in the divider the press was
    private double? _gripShare;    // the share under the pointer while the divider is dragged (nothing is saved yet)

    private string Side => Dock == DockStyle.Right ? "right" : "bottom";
    private int GripSize => Math.Max(4, (int)MathF.Round(CentralCardsSize.Grip * _s));
    /// <summary>The divider: the padding on the cards' inner edge (their left edge on the right, their top edge along the
    /// bottom), a few pixels with nothing of a card in them, so every click, drag and wheel on a card is as before.</summary>
    private Rectangle GripRect => SaveShare is null ? Rectangle.Empty
        : Dock == DockStyle.Right ? new Rectangle(0, 0, GripSize, Height) : new Rectangle(0, 0, Width, GripSize);
    internal Rectangle GripRectForTests => GripRect;
    internal bool GripDraggingForTests => _gripMoved;
    internal float RoomForTests => _room;

    private void PaintGrip(Graphics g)
    {
        var grip = GripRect;
        if (grip.IsEmpty) return;
        var active = _gripHot || _gripPress;
        var right = Dock == DockStyle.Right;
        // Under the pointer or held: the whole edge lights up a little; at rest only a short handle in its middle says it moves.
        if (active)
            using (var edge = new SolidBrush(Theme.Skin(_gripMoved ? Color.FromArgb(78, 92, 130) : Color.FromArgb(52, 62, 90))))
                g.FillRectangle(edge, right ? new RectangleF(0, 0, 2 * _s, Height) : new RectangleF(0, 0, Width, 2 * _s));
        var (length, thick) = (36 * _s, Math.Max(2, 2 * _s));
        var handle = right ? new RectangleF((grip.Width - thick) / 2, (Height - length) / 2, thick, length) : new RectangleF((Width - length) / 2, (grip.Height - thick) / 2, length, thick);
        using var dash = new SolidBrush(Theme.Skin(active ? Color.FromArgb(132, 146, 184) : Color.FromArgb(52, 62, 90)));
        g.FillRectangle(dash, handle);
    }

    private void GripDown(MouseEventArgs e)
    {
        (_pressed, _suppressed, _gripPress, _gripMoved) = (false, false, true, false);
        HideInfo();
        // Two clicks: back to the automatic size (the release that follows is not a click on what lands under the pointer).
        if (e.Clicks >= 2) { _gripFrom = null; ResetShare(); return; }
        // In screen points: this control's own edge moves under the pointer as the cards are sized.
        _gripFrom = PointToScreen(e.Location);
        var far = PointToScreen(new Point(Width, Height));
        _gripFar = new Point(far.X + e.X, far.Y + e.Y);
        Invalidate();
    }

    /// <summary>The pointer is the cards' inner edge: what lies between it and the window's far edge is theirs.</summary>
    private void GripTo(Point p)
    {
        if (_gripFrom is not { } from || Parent is null) return;
        var (right, at) = (Dock == DockStyle.Right, PointToScreen(p));
        if (!_gripMoved)
        {
            // A click on the divider is not a size: it moves only after a few pixels along its way.
            if (Math.Abs(right ? at.X - from.X : at.Y - from.Y) <= 3 * _s) return;
            _gripMoved = true;
            Focus();   // so Esc reaches this control while the button is down (as when a card is dragged)
        }
        var share = right ? CentralCardsSize.ShareOf(_gripFar.X - at.X, Parent.ClientSize.Width) : CentralCardsSize.ShareOf(_gripFar.Y - at.Y, Parent.ClientSize.Height);
        if (share == _gripShare) return;
        _gripShare = share;
        // The cards and the rooms are fitted again to that size, live; the pictures at most every SizingGapMs (Sizing).
        Fit(_s);
        Invalidate();
    }

    private void GripUp()
    {
        var moved = _gripMoved;
        (_gripPress, _gripMoved, _gripFrom) = (false, false, null);
        if (moved && Parent is not null && !IsDisposed)
        {
            // What is saved is what is seen: the column's height (or the page's least) may have stopped the cards before the pointer.
            var share = Dock == DockStyle.Right ? CentralCardsSize.ShareOf(Width, Parent.ClientSize.Width) : CentralCardsSize.ShareOf(Height, Parent.ClientSize.Height);
            SaveShare?.Invoke(Side, share);
        }
        _gripShare = null;
        _settle?.Stop();
        if (moved && !IsDisposed) { Fit(_s); Next(false); }   // (a size that could not be saved goes back to the saved one)
        Invalidate();
    }

    private void ResetShare()
    {
        _gripShare = null;
        if (UserShare(Side) > 0 && SaveShare?.Invoke(Side, 0) == true) Relayout();
        Invalidate();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;
        CancelDrag();
        if (GripRect.Contains(e.Location)) { GripDown(e); return; }
        (_pressed, _suppressed) = (true, false);
        _dragStart = e.Location;
        _dragId = CardAt(e.Location, rooms: false);
    }

    private bool DragTo(MouseEventArgs e)
    {
        if (_dragId is null) return false;
        if ((e.Button & MouseButtons.Left) == 0) { _pressed = false; CancelDrag(); return false; }
        if (!_dragging)
        {
            var limit = 8 * _s;
            if (Math.Abs(e.X - _dragStart.X) <= limit && Math.Abs(e.Y - _dragStart.Y) <= limit) return false;
            _dragging = true;
            HideInfo();
            Focus();   // so Esc reaches this control while the button is down
        }
        var target = CardAt(e.Location, rooms: true);
        _dropId = target == _dragId ? null : target;
        Cursor = Cursors.SizeAll;
        Invalidate();
        return true;
    }

    internal void CancelDrag()
    {
        (_dragId, _dropId) = (null, null);
        if (!_dragging) return;
        _dragging = false;
        Cursor = Cursors.Default;
        Invalidate();
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.Escape && _dragging) { SuppressGesture(); return true; }
        // Esc with the divider held: the size goes back to the saved one and nothing is saved.
        if (keyData == Keys.Escape && _gripMoved) { (_gripFrom, _gripMoved, _gripShare) = (null, false, null); Fit(_s); Next(false); Invalidate(); return true; }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    internal bool PressEscapeForTests() { var m = new Message(); return ProcessCmdKey(ref m, Keys.Escape); }

    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        base.OnMouseCaptureChanged(e);
        if (!Capture && (HeldButtons() & MouseButtons.Left) != 0)
        {
            SuppressGesture();
            if (_gripPress) GripUp();   // the divider stays where it was taken to
        }
    }

    /// <summary>The press under way is given up (Esc, the mouse taken away, the cards or their place changed): letting go does nothing.</summary>
    private void SuppressGesture()
    {
        if (!_pressed && !_dragging) return;
        CancelDrag();
        _suppressed = true;
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        // The divider let go: its size is saved, and this release is not a click on a card.
        if (_gripPress && e.Button == MouseButtons.Left) { GripUp(); base.OnMouseUp(e); return; }
        var (id, dragged, suppressed) = (_dragId, _dragging, _suppressed);
        // The destination is the card under the pointer now, not the one of the last move.
        var target = e.Button == MouseButtons.Left && dragged && !suppressed ? CardAt(e.Location, rooms: true) : null;
        if (e.Button == MouseButtons.Left) { (_pressed, _suppressed) = (false, false); CancelDrag(); }
        base.OnMouseUp(e);
        if (e.Button == MouseButtons.Left && (dragged || suppressed))
        {
            if (id is not null && target is not null && target != id) CardCatalog.Move(id, target);
            return;
        }
        // The Criativos card keeps its own right click (credits and connections), as on the panel.
        if (e.Button == MouseButtons.Right && CardMenu is not null && CardAt(e.Location, rooms: false) is { } card && card != "creative")
        {
            HideInfo();
            CardMenu(card, PointToScreen(e.Location));
            return;
        }
        if (ToPanel(e.Location) is not { } point) return;
        _panel.Click(point, e.Button);
        Next(false);
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        if (ToPanel(e.Location) is not { } point) return;
        _panel.Wheel(point, e.Delta);
        Next(false);
    }

    private InfoPopup? _info;

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_gripPress)
        {
            // (The button let go outside the window: the release never came.)
            if ((e.Button & MouseButtons.Left) == 0) GripUp(); else GripTo(e.Location);
            return;
        }
        if (DragTo(e)) return;
        // Over the divider (and no card held), the cursor says which way it moves.
        var grip = !_pressed && GripRect.Contains(e.Location);
        if (grip != _gripHot) { _gripHot = grip; Invalidate(); }
        if (grip) { Cursor = Dock == DockStyle.Right ? Cursors.SizeWE : Cursors.SizeNS; HideInfo(); return; }
        var point = ToPanel(e.Location);
        Cursor = point is { } p && _panel.Hot(p) ? Cursors.Hand : Cursors.Default;
        ShowInfo(point);
    }

    private void ShowInfo(PointF? point)
    {
        if (point is { } q && _panel.Info?.Invoke(q) is { } info && _frame is { } frame)
        {
            var zoom = Zoom();
            var (ox, oy) = (Origin(frame).X, Origin(frame).Y);
            var icon = Rectangle.Round(new RectangleF(ox + info.Icon.X * zoom, oy + info.Icon.Y * zoom, info.Icon.Width * zoom, info.Icon.Height * zoom));
            (_info ??= new InfoPopup()).ShowAt(info.Sheet, info.Key, RectangleToScreen(icon), DeviceDpi / 96f);
        }
        else HideInfo();
    }

    private void HideInfo()
    {
        if (_info is { Visible: true }) _info.Hide();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        HideInfo();
        if (_gripHot) { _gripHot = false; Invalidate(); }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            if (_resizeParent is not null) { _resizeParent.Resize -= ParentResized; _resizeParent = null; }
            WatchSizing(null);
            CardCatalog.Changed -= CardsChanged;
            _timer.Dispose(); _settle?.Dispose(); _info?.Dispose(); _frame?.Dispose(); _frame = null;
        }
        base.Dispose(disposing);
    }
}

/// <summary>
/// The Central's tab row and, for site tabs, the browser row under it (back, forward, reload, address, open outside).
/// </summary>
internal sealed partial class CentralStrip : Control
{
    private const float TabsH = 40, AddressH = 38;
    private readonly CentralForm _form;
    private readonly TextBox _address = new() { BorderStyle = BorderStyle.None, BackColor = Theme.Skin(Color.FromArgb(16, 20, 34)), ForeColor = Theme.Text, TabStop = false };
    private readonly ToolTip _tips = new() { InitialDelay = 350, ReshowDelay = 100, AutoPopDelay = 12000 };
    private string? _hover, _lastTip;
    private ContextMenuStrip? _screens, _allTabs, _tabMenu, _soundMenu, _quick, _bookmarksMenu, _historyMenu;
    private long _quickClickedAway = long.MinValue / 2;   // when a click outside closed the gear's menu
    internal bool QuickOpenForTests => _quick is { Visible: true };
    internal void CloseQuickAsClickForTests() => _quick?.Close(ToolStripDropDownCloseReason.AppClicked);
    private static readonly Lazy<Image> Higgsfield = new(() => MonitorForm.LoadLogo("higgsfield-logo.png"));
    private static readonly Lazy<Image> Magnific = new(() => MonitorForm.LoadLogo("magnific-logo.png"));

    public CentralStrip(CentralForm form)
    {
        _form = form;
        Dock = DockStyle.Top;
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        TabStop = false;  // with the accessible mode on: reached by Tab or F6, the arrows move between its parts (CentralStripAccess.cs)
        AccessibleName = "Abas e botões da Central";
        Controls.Add(_address);
        _address.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; _form.Navigate(_address.Text); }
            else if (e.KeyCode == Keys.Escape) { e.SuppressKeyPress = true; ShowAddress(); }
        };
        _address.Enter += (_, _) => { BeginInvoke(_address.SelectAll); Invalidate(); };
        _address.Leave += (_, _) => Invalidate();
        _address.PlaceholderText = "Digite um endereço ou uma busca";
    }

    /// <summary>
    /// A right click on the full-screen button lists the monitors: one click puts the Central full screen on the one
    /// chosen, wherever the window is now.
    /// </summary>
    internal void ShowScreens(Point at)
    {
        if (_screens is { Visible: true }) return;
        _screens?.Dispose();
        var menu = DarkMenu();
        var screens = System.Windows.Forms.Screen.AllScreens.OrderBy(sc => sc.Bounds.X).ToArray();
        var here = System.Windows.Forms.Screen.FromControl(_form);
        foreach (var screen in screens)
        {
            var portrait = screen.Bounds.Height > screen.Bounds.Width;
            var twins = screens.Count(o => (o.Bounds.Height > o.Bounds.Width) == portrait) > 1;
            var name = (portrait ? "monitor em pé" : "monitor deitado") + (twins ? " " + (Array.IndexOf(screens, screen) + 1) : "");
            var target = screen;
            menu.Items.Add(AppMenu.Radio(menu, $"Tela cheia no {name}  ({screen.Bounds.Width} × {screen.Bounds.Height})",
                _form.Maximized && screen.DeviceName == here.DeviceName, () => _form.MaximizeOn(target)));
        }
        if (_form.Maximized)
        {
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(AppMenu.Item(menu, "Restaurar o tamanho", _form.ToggleMaximize, dim: true));
        }
        _screens = menu;
        menu.Show(new Point(at.X - menu.PreferredSize.Width, at.Y + (int)(14 * S)));
    }

    /// <summary>Every menu of the row, in the app's menu style.</summary>
    private ContextMenuStrip DarkMenu() => AppMenu.Create(S);

    private VolumePopup? _mixer;
    internal VolumePopup? Mixer => _mixer is { IsDisposed: false, Visible: true } ? _mixer : null;

    /// <summary>The speaker clicked: the mixer drops under it (a second click puts it away).</summary>
    internal void ShowMixer()
    {
        if (Mixer is { } open) { open.Close(); return; }
        _mixer?.Dispose();
        _mixer = new VolumePopup(SoundOnScreen, hold: true);
        if (SoundOnScreen() is { } button) _mixer.ShowUnder(_form, button, S);
    }

    private Rectangle? SoundOnScreen()
    {
        if (IsDisposed || !Visible || _form.WindowState == FormWindowState.Minimized) return null;
        var r = SoundRect;
        return RectangleToScreen(Rectangle.Round(new RectangleF(r.X * S, r.Y * S, r.Width * S, r.Height * S)));
    }

    /// <summary>The same as a menu: the speaker's right click, the keyboard and the screen reader.</summary>
    private void ShowSound()
    {
        Mixer?.Close();
        _soundMenu?.Dispose();
        var menu = DarkMenu();
        SoundMenu.Fill(menu, menu.Items, hold: true, () => { _lastTip = null; Invalidate(); });
        _soundMenu = menu;
        var r = SoundRect;
        menu.Show(this, new Point((int)(r.Right * S) - menu.PreferredSize.Width, (int)((r.Bottom + 4) * S)));
    }

    /// <summary>The gear (and Ctrl+vírgula): what is changed while working, in one short menu, plus the way to everything else.</summary>
    internal void ShowQuickSettings()
    {
        if (_quick is { Visible: true }) { _quick.Close(); return; }
        // The press that closes the open menu closes it before reaching the gear: without this it opened right again.
        if (Environment.TickCount64 - _quickClickedAway < 200) { _quickClickedAway = long.MinValue / 2; return; }
        _quick?.Dispose();
        var menu = _quick = BuildQuickSettings();
        menu.Closed += (_, e) => { if (e.CloseReason == ToolStripDropDownCloseReason.AppClicked) _quickClickedAway = Environment.TickCount64; };
        var r = GearRect;
        menu.Show(this, new Point((int)(r.Right * S) - menu.PreferredSize.Width, (int)((r.Bottom + 4) * S)));
    }

    /// <summary>
    /// Each style shows only what it has. Moderno: one switch for the footer's cards and the music. Escritório:
    /// the footer's three choices, the cast (with the rooms on) and the sound with the characters' effects.
    /// </summary>
    internal ContextMenuStrip BuildQuickSettings()
    {
        var menu = DarkMenu();
        if (_form.HasScene)
        {
            var footer = _form.Footer;
            menu.Items.Add(AppMenu.Heading(menu, "Cartões"));
            if (!CentralForm.HasCharacters)
                menu.Items.Add(AppMenu.Check(menu, "Mostrar os cartões " + _form.CardsPlace, footer != FooterMode.Hidden,
                    () => _form.SetFooter(footer == FooterMode.Hidden ? FooterMode.Cards : FooterMode.Hidden), "Ctrl+Shift+P faz o mesmo"));
            else
            {
                menu.Items.Add(AppMenu.Radio(menu, "Personagens e cartões", footer == FooterMode.Full, () => _form.SetFooter(FooterMode.Full)));
                menu.Items.Add(AppMenu.Radio(menu, "Só os cartões", footer == FooterMode.Cards, () => _form.SetFooter(FooterMode.Cards), "Mais espaço para o chat e o navegador; vale também para o painel"));
                menu.Items.Add(AppMenu.Radio(menu, _form.CardsOnRight ? "Esconder os cartões" : "Esconder o rodapé", footer == FooterMode.Hidden, () => _form.SetFooter(FooterMode.Hidden)));
                if (Cast.CanSwitch && footer == FooterMode.Full)
                {
                    var cast = AppMenu.Submenu(menu, "Elenco: " + Cast.Label(Cast.Current));
                    foreach (var id in Cast.Available)
                    {
                        var target = id;
                        cast.DropDownItems.Add(AppMenu.Radio(cast.DropDown, Cast.Label(id), id == Cast.Current, () => { Cast.Set(target); Invalidate(); }));
                    }
                    menu.Items.Add(cast);
                }
            }
            menu.Items.Add(_form.PositionMenu(menu));
            menu.Items.Add(_form.VisibleCardsMenu(menu));
            var sound = AppMenu.Submenu(menu, !PanelSound.Available ? "Som indisponível" : PanelSound.Playing ? $"Música: tocando, {PanelSound.Volume}%" : "Música: em pausa");
            SoundMenu.Fill(sound.DropDown, sound.DropDownItems, hold: true, () => { _lastTip = null; Invalidate(); });
            menu.Items.Add(sound);
            menu.Items.Add(AppMenu.Separator());
        }
        if (_form.RefreshQuotas is { } refresh)
        {
            // In submenus: the menu has to fit a 1080 px screen at 150%.
            var app = AppMenu.Submenu(menu, "Painel do QuotaDesk");
            void Add(string text, Action? act) { if (act is not null) app.DropDownItems.Add(AppMenu.Item(app.DropDown, text, () => BeginInvoke(act))); }
            Add("Atualizar as cotas agora", refresh);
            Add("Rotina e lembretes…", _form.OpenRoutine);
            Add("Histórico e custos…", _form.OpenHistoryWindow);
            Add("Limpeza do computador…", _form.OpenCleanupWindow);
            Add("Esvaziar a pasta de revisão…", _form.OpenTrashWindow);
            Add("Otimizar computador…", _form.OpenOptimizeWindow);
            app.DropDownItems.Add(AppMenu.Separator());
            app.DropDownItems.Add(AppMenu.Item(app.DropDown, "Hibernar IAs em 2º plano agora", () =>
            {
                var n = _form.SuspendBackgroundPages();
                BeginInvoke(() => MessageBox.Show(_form, n > 0
                    ? $"{n} aba(s) em segundo plano foram hibernadas para economizar memória e CPU.\nSuas conversas continuam salvas e voltam ao clicar."
                    : "As abas em segundo plano já estão descansando.", "QuotaDesk · Economia de recursos", MessageBoxButtons.OK, MessageBoxIcon.Information));
            }));
            menu.Items.Add(app);
        }
        menu.Items.Add(_form.BarToolsMenu(menu));
        if (_form.CanManageRemotes)
            menu.Items.Add(AppMenu.Item(menu, "Computadores remotos…", () => BeginInvoke(() =>
            {
                if (RemotePc.Open(_form, changeId: true) is { } problem)
                    MessageBox.Show(_form, problem, "QuotaDesk · Remoto", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }), "Gerencie os atalhos para computadores no RustDesk"));
        var creative = AppMenu.Submenu(menu, "Criativos");
        var top = AppMenu.Submenu(creative.DropDown, "Mostrar no topo da Central");
        CentralForm.FillServices(top.DropDown, top.DropDownItems, central: true);
        creative.DropDownItems.Add(top);
        var card = AppMenu.Submenu(creative.DropDown, "Mostrar no cartão Criativos");
        CentralForm.FillServices(card.DropDown, card.DropDownItems, central: false);
        creative.DropDownItems.Add(card);
        if (_form.OpenCreditsWindow is { } credits) creative.DropDownItems.Add(AppMenu.Item(creative.DropDown, "Conexões e assinaturas…", () => BeginInvoke(credits)));
        CentralForm.KeepWhileChoosing(creative.DropDown);
        CentralForm.KeepWhileChoosing(menu);
        menu.Items.Add(creative);
        menu.Items.Add(AppMenu.Separator());
        menu.Items.Add(AppMenu.Heading(menu, "Navegador"));
        var navLib = AppMenu.Submenu(menu, "Favoritos, histórico e senhas");
        navLib.DropDownItems.Add(AppMenu.Item(navLib.DropDown, "Gerenciar favoritos… (Ctrl+Shift+B)", () => BeginInvoke(() => _form.OpenBrowserLibrary(history: false))));
        navLib.DropDownItems.Add(AppMenu.Item(navLib.DropDown, "Abrir histórico… (Ctrl+H)", () => BeginInvoke(() => _form.OpenBrowserLibrary(history: true))));
        navLib.DropDownItems.Add(AppMenu.Separator());
        navLib.DropDownItems.Add(AppMenu.Check(navLib.DropDown, "Salvar e preencher senhas (WebView segura)", _form.BrowserSavePasswords,
            () => { _form.ToggleBrowserSavePasswords(); Invalidate(); },
            "Usa o cofre criptografado da WebView2 só nas abas normais; a IA nunca tem acesso e abas da IA ficam bloqueadas"));
        menu.Items.Add(navLib);
        var assistant = AppMenu.Submenu(menu, "Assistente");
        var actions = assistant.DropDown;
        var chatItem = AppMenu.Item(actions, _form.FloatedChat is null ? "Abrir chat" : "Minimizar chat", _form.ToggleSiteChat);
        chatItem.Enabled = CentralForm.IsSite(_form.Current);
        actions.Items.Add(chatItem);
        actions.Items.Add(AppMenu.Check(actions, "Chat lado a lado com a página", _form.FloatSide, _form.ToggleFloatSide));
        actions.Items.Add(AppMenu.Heading(actions, "Robô no canto"));
        foreach (var (mode, label) in new[] { ("always", "Sempre visível"), ("requests", "Só quando a IA pedir atenção"), ("hidden", "Oculto") })
            actions.Items.Add(AppMenu.Radio(actions, label, _form.RobotMode == mode, () => _form.SetRobotMode(mode)));
        actions.Items.Add(AppMenu.Separator());
        var origin = CentralForm.SiteOriginOf(_form.Current);
        var permission = AppMenu.Check(actions, "A IA pode controlar este site", _form.CurrentSiteAllowed, () =>
        {
            if (origin is not null && origin == CentralForm.SiteOriginOf(_form.Current)) _form.ToggleSite();
        }, origin is null ? "Abra um site para alterar a permissão" : "Vale só para " + new Uri(origin).Host);
        permission.Enabled = origin is not null;
        actions.Items.Add(permission);
        actions.Items.Add(AppMenu.Check(actions, "Permitir navegação entre sites", _form.AiFree, _form.ToggleFree,
            "A IA pode abrir endereços autorizados e preencher campos. Você confirma as ações finais."));
        actions.Items.Add(AppMenu.Check(actions, "Em todos os sites, sem perguntar", _form.AiEverywhere, _form.ToggleEverywhere,
            "Desligado por padrão. Autorize cada site separadamente ou ligue para permitir todos"));
        menu.Items.Add(assistant);
        menu.Items.Add(AppMenu.Separator());
        menu.Items.Add(AppMenu.Check(menu, "Modo acessível", _form.AccessibilityOn, () => { _form.ToggleAccessibility(); Invalidate(); },
            "Teclado na fileira de abas (F6, Tab, setas, Enter) com contorno de foco; desligado, nada muda na tela"));
        menu.Items.Add(AppMenu.Item(menu, "Atalhos do teclado…", () => BeginInvoke(_form.ShowShortcuts)));
        if (_form.OpenAppSettings is { } open) menu.Items.Add(AppMenu.Item(menu, "Todas as configurações…", open));
        if (_form.OpenPanel is { } panel) menu.Items.Add(AppMenu.Item(menu, "Abrir o painel do QuotaDesk", panel, dim: true));
        return menu;
    }

    /// <summary>"+" is a new browser tab, with no question. Hidden saved sites come back in Configurações.</summary>
    internal void ShowAddTabs() => _form.AddTab(null);

    protected override void Dispose(bool disposing)
    {
        if (disposing) { _allTabs?.Dispose(); _tabMenu?.Dispose(); _screens?.Dispose(); _soundMenu?.Dispose(); _mixer?.Dispose(); _quick?.Dispose(); _bookmarksMenu?.Dispose(); _historyMenu?.Dispose(); _turn?.Dispose(); _tips.Dispose(); }
        base.Dispose(disposing);
    }

    internal sealed class DarkMenuColors : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground => Theme.Skin(Color.FromArgb(16, 20, 34));
        public override Color MenuItemSelected => Theme.Skin(Color.FromArgb(34, 42, 66));
        public override Color MenuItemBorder => Theme.Skin(Color.FromArgb(60, 72, 104));
        public override Color MenuBorder => Theme.Skin(Color.FromArgb(52, 62, 90));
        public override Color SeparatorDark => Theme.Skin(Color.FromArgb(40, 47, 70));
        public override Color SeparatorLight => Theme.Skin(Color.FromArgb(16, 20, 34));
        public override Color MenuItemSelectedGradientBegin => MenuItemSelected;
        public override Color MenuItemSelectedGradientEnd => MenuItemSelected;
        public override Color MenuItemPressedGradientBegin => MenuItemSelected;
        public override Color MenuItemPressedGradientEnd => MenuItemSelected;
        public override Color ImageMarginGradientBegin => ToolStripDropDownBackground;
        public override Color ImageMarginGradientMiddle => ToolStripDropDownBackground;
        public override Color ImageMarginGradientEnd => ToolStripDropDownBackground;
    }

    /// <summary>
    /// Paints the item under the pointer itself: the stock renderer used the light system highlight there, and the
    /// light text over it could not be read.
    /// </summary>
    internal sealed class DarkMenuRenderer() : ToolStripProfessionalRenderer(new DarkMenuColors())
    {
        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
        {
            var box = new Rectangle(2, 0, e.Item.Width - 4, e.Item.Height);
            using var fill = new SolidBrush(e.Item.Selected && e.Item.Enabled ? Theme.Skin(Color.FromArgb(38, 48, 78)) : Theme.Skin(Color.FromArgb(16, 20, 34)));
            e.Graphics.FillRectangle(fill, box);
        }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = !e.Item.Enabled ? Theme.TextFaint : e.Item.Selected ? Color.White : e.Item.ForeColor;
            base.OnRenderItemText(e);
        }
    }

    private float S => _form.UiScale;
    /// <summary>How much taller this row would be with the address under the tabs (0 while it is showing).</summary>
    internal int AddressRoom => Math.Max(0, (int)Math.Round((TabsH + AddressH) * S) - Height);
    private bool Browsing => !_form.Current.IsChat && !_form.Current.IsT3 && !_form.Current.IsOrca && !_form.Current.IsHabblaud && !_form.Current.IsFilePreview && _form.Current.DiffJson is null;
    public bool AddressFocused => _address.Focused;
    public void FocusAddress() { if (Browsing) { _address.Focus(); _address.SelectAll(); } }
    public void ShowAddress() { if (!_address.Focused || _address.Text.Length == 0) _address.Text = _form.Current.Address; Invalidate(); }

    internal void ApplySkin()
    {
        _address.BackColor = Theme.Skin(Color.FromArgb(16, 20, 34));
        _address.ForeColor = Theme.Text;
        Arrange();
    }

    public void Arrange()
    {
        Height = (int)Math.Round((TabsH + (Browsing ? AddressH : 0)) * S);
        _address.Visible = Browsing;
        _address.Font = Theme.Font("mono", 13.5f * S);
        var box = AddressBox;
        var h = _address.PreferredHeight;
        _address.SetBounds((int)((box.X + 12) * S), (int)((box.Y + box.Height / 2) * S - h / 2f), Math.Max(16, (int)((box.Width - 24) * S)), h);
        if (Browsing && !_address.Focused) _address.Text = _form.Current.Address;
        Invalidate();
    }

    protected override void OnResize(EventArgs e) { base.OnResize(e); if (_form is not null) Arrange(); }

    // ---------------------------------------------------------------- layout (logical units)

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal float? LogicalWidthOverrideForTests { get; set; }
    private float W => LogicalWidthOverrideForTests ?? (Width / S);
    // Many tabs (or a narrow window) shrink them down to the icon alone, never over the "+" and the buttons.
    // When even that does not fit, the tabs that do not fit leave the row for the "»" menu; the current one stays
    // in sight. Painting, hit testing and the keyboard all use this same reckoning.
    private const float MinTab = 26, MaxTab = 176;
    private (int First, int Count, float Step, bool Overflow) TabLayout()
    {
        var n = _form.Tabs.Count;
        var room = ButtonsLeft - 46;
        if (n * MinTab <= room) return (0, n, Math.Clamp(room / Math.Max(1, n), MinTab, MaxTab), false);
        room -= 34;   // the "»" button
        var count = Math.Max(1, (int)(room / MinTab));
        var current = Math.Max(0, _form.Tabs.ToList().IndexOf(_form.Current));
        var first = current < count ? 0 : current - count + 1;
        return (first, count, Math.Clamp(room / count, MinTab, MaxTab), true);
    }
    /// <summary>Empty for a tab that is only in the "»" menu.</summary>
    private RectangleF TabRect(int i)
    {
        var (first, count, step, _) = TabLayout();
        return i < first || i >= first + count ? RectangleF.Empty : new(10 + (i - first) * step, 6, step - 4, TabsH - 6);
    }
    /// <summary>
    /// The "×" of tab <paramref name="i"/>, empty when it has none. Only where it fits beside the icon
    /// with a positive gap (from 56 px for both active and inactive tabs, avoiding any icon overlap at 48–51 px).
    /// A narrower tab is all selection (close it via Ctrl+W, middle click, the tab context menu, or the "»" menu).
    /// Painting, mouse hit-testing, keyboard, and UI Automation all share this exact geometry.
    /// </summary>
    internal const float CloseMinWidth = 56;
    private RectangleF CloseRect(int i)
    {
        if (i < 0 || i >= _form.Tabs.Count || !_form.CanClose(_form.Tabs[i])) return RectangleF.Empty;
        var r = TabRect(i);
        if (r.IsEmpty || r.Width < CloseMinWidth) return RectangleF.Empty;
        return new(r.Right - 22, r.Y + (r.Height - 20) / 2, 20, 20);
    }

    private static RectangleF IconRectForTab(RectangleF r, bool canClose)
    {
        var narrow = r.Width < 92;
        var iconX = narrow && !canClose ? r.X + (r.Width - 20) / 2 : r.X + (r.Width < 48 ? 2 : 10);
        return new(iconX, r.Y + (r.Height - 20) / 2, 20, 20);
    }

    internal (int First, int Count, float Step, bool Overflow) TabLayoutForTests() => TabLayout();
    internal RectangleF TabRectForTests(int i) => TabRect(i);
    internal RectangleF CloseRectForTests(int i) => CloseRect(i);
    internal RectangleF IconRectForTests(int i)
    {
        var r = TabRect(i);
        return r.IsEmpty ? RectangleF.Empty : IconRectForTab(r, !CloseRect(i).IsEmpty);
    }
    internal string? HitForTests(PointF logicalPoint) => Hit(logicalPoint);

    internal ContextMenuStrip BuildTabMenu(int i)
    {
        _tabMenu?.Dispose();
        var menu = DarkMenu();
        var tab = _form.Tabs[i];
        if (!ReferenceEquals(_form.Current, tab))
        {
            menu.Items.Add(AppMenu.Item(menu, "Selecionar aba", () => { if (_form.Tabs.Contains(tab)) _form.Select(tab); }));
        }
        if (CentralForm.IsTopAgentId(tab.Id))
        {
            menu.Items.Add(AppMenu.Item(menu, "Ocultar aba (manter sessão)", () => { if (_form.Tabs.Contains(tab)) _form.SetAgentVisible(tab.Id, false); },
                "Remove a aba da fileira sem encerrar a sessão em segundo plano"));
        }
        if (_form.CanClose(tab))
        {
            menu.Items.Add(AppMenu.Item(menu, "Fechar", () => { if (_form.Tabs.Contains(tab)) _form.CloseTab(tab); }));
        }
        _form.AddTabPreferences(menu, tab);
        _form.AddT3Tools(menu, tab);
        _tabMenu = menu;
        return menu;
    }

    internal void ShowTabMenu(int i, Point clientLocation)
    {
        if (i < 0 || i >= _form.Tabs.Count) return;
        var menu = BuildTabMenu(i);
        if (menu.Items.Count > 0) menu.Show(this, clientLocation);
        else { _tabMenu = null; menu.Dispose(); }
    }
    private RectangleF MoreRect
    {
        get
        {
            var (_, count, step, overflow) = TabLayout();
            return overflow ? new(Math.Min(10 + count * step + 2, ButtonsLeft - 68), 9, 30, 26) : RectangleF.Empty;
        }
    }
    private RectangleF PlusRect
    {
        get
        {
            var more = MoreRect;
            if (!more.IsEmpty) return new(more.Right + 4, 9, 30, 26);
            var (_, count, step, _) = TabLayout();
            return new(Math.Min(10 + count * step + 2, ButtonsLeft - 34), 9, 30, 26);
        }
    }

    /// <summary>The "»" menu: every tab, the current one checked.</summary>
    private void ShowAllTabs()
    {
        _allTabs?.Dispose();
        var menu = DarkMenu();
        foreach (var tab in _form.Tabs.ToArray())
        {
            var title = tab.Title.Length <= 52 ? tab.Title : tab.Title[..51] + "…";
            // The current tab: the round mark on the left and semibold.
            var current = ReferenceEquals(tab, _form.Current);
            var item = AppMenu.Radio(menu, title, current, () => { if (_form.Tabs.Contains(tab)) _form.Select(tab); });
            if (current) item.Font = new Font("Segoe UI Semibold", menu.Font.SizeInPoints);
            menu.Items.Add(item);
        }
        // A tab too narrow for its "×" is closed here too, besides Ctrl+W and the middle button.
        if (_form.Current is { } shown && _form.CanClose(shown))
        {
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(AppMenu.Item(menu, "Fechar a aba atual (Ctrl+W)", () => { if (_form.Tabs.Contains(shown)) _form.CloseTab(shown); }));
        }
        _allTabs = menu;
        var r = MoreRect;
        menu.Show(this, new Point((int)(r.Left * S), (int)((r.Bottom + 4) * S)));
    }
    // What belongs to the rooms (who is in them, their sound, showing them); the window's buttons are in the title bar.
    // The gear (quick settings) closes the row; the cast is chosen in its menu.
    private RectangleF GearRect => new(W - 42, 8, 32, 26);
    private RectangleF SceneRect => _form.HasScene ? new(W - 78, 8, 32, 26) : RectangleF.Empty;
    private RectangleF SoundRect => _form.HasScene ? new(W - 114, 8, 32, 26) : RectangleF.Empty;
    // The panel's "update the quotas", only when the app is behind the window.
    private RectangleF RefreshRect => _form.RefreshQuotas is null ? RectangleF.Empty : new((_form.HasScene ? SoundRect.Left : GearRect.Left) - 36, 8, 32, 26);
    private float ButtonsLeft => _form.RefreshQuotas is not null ? RefreshRect.Left : !_form.HasScene ? GearRect.Left : SoundRect.Left;
    private System.Windows.Forms.Timer? _turn;
    private float _angle;

    /// <summary>A reading started or ended: the arrow turns while it runs, and the tip tells the result.</summary>
    internal void QuotasChanged()
    {
        _lastTip = null;
        if (_form.QuotasRefreshing())
        {
            if (_turn is null) { _turn = new() { Interval = 40 }; _turn.Tick += (_, _) => { _angle = (_angle + 14) % 360; Invalidate(); }; }
            _turn.Start();
        }
        else { _turn?.Stop(); _angle = 0; }
        Invalidate();
    }
    private static bool SoundOn => PanelSound.Audible;
    // The row's own buttons belong to the window, not to the tab in front: one colour on every tab.
    private static Color ActiveTone => Theme.Modern ? Theme.ModernText : Theme.Cyan;
    private RectangleF NavRect(int i) => new(12 + i * 34, TabsH + 5, 30, 28);
    private RectangleF OutRect => new(W - 44, TabsH + 5, 32, 28);
    private RectangleF HistoryRect => new(OutRect.Left - 34, TabsH + 5, 30, 28);
    private RectangleF BookmarksRect => new(HistoryRect.Left - 34, TabsH + 5, 30, 28);
    private RectangleF FavRect => new(BookmarksRect.Left - 34, TabsH + 5, 30, 28);
    private RectangleF AddressBox => new(12 + 3 * 34 + 6, TabsH + 5, Math.Max(80, FavRect.Left - 8 - (12 + 3 * 34 + 6)), 28);
    internal bool HasNavPartForTests(string id) => Parts().Any(p => p.Id == id && !p.Rect.IsEmpty);
    internal ContextMenuStrip BuildBookmarksMenuForTests() => BuildBookmarksMenu();
    internal ContextMenuStrip BuildHistoryMenuForTests() => BuildHistoryMenu();

    // The buttons answer over the whole height of the row and up to their neighbour: the drawing is 32x26
    // inside 40, and a click a few pixels off it was taken as dragging the window, so nothing seemed to happen.
    private static RectangleF Reach(RectangleF drawn) => drawn.IsEmpty ? drawn : new(drawn.X - 2, 0, drawn.Width + 4, TabsH);
    private RectangleF GearReach => new(GearRect.X - 2, 0, W - (GearRect.X - 2), TabsH);   // up to the window's edge

    private string? Hit(PointF p)
    {
        if (Reach(PlusRect).Contains(p)) return "plus";
        if (Reach(MoreRect).Contains(p)) return "more";
        if (GearReach.Contains(p)) return "gear";
        if (Reach(RefreshRect).Contains(p)) return "refresh";
        if (Reach(SceneRect).Contains(p)) return "scene";
        if (Reach(SoundRect).Contains(p)) return "sound";
        for (var i = 0; i < _form.Tabs.Count; i++)
        {
            var r = TabRect(i);
            if (!r.Contains(p)) continue;
            return CloseRect(i).Contains(p) ? "close" + i : "tab" + i;
        }
        if (!Browsing) return null;
        if (NavRect(0).Contains(p)) return "back";
        if (NavRect(1).Contains(p)) return "forward";
        if (NavRect(2).Contains(p)) return "reload";
        if (FavRect.Contains(p)) return "fav";
        if (BookmarksRect.Contains(p)) return "bookmarks";
        if (HistoryRect.Contains(p)) return "history";
        if (OutRect.Contains(p)) return "out";
        return null;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var hit = Hit(new PointF(e.X / S, e.Y / S));
        if (hit != _hover)
        {
            _hover = hit; Cursor = hit is null ? Cursors.Default : Cursors.Hand; Invalidate();
        }
        var tip = TipFor(hit);
        if (tip == _lastTip) return;
        _lastTip = tip;
        _tips.SetToolTip(this, tip);
    }

    /// <summary>What a part of the row does: the tooltip, and the name a screen reader says.</summary>
    private string? TipFor(string? hit) =>
        hit switch
        {
            "plus" => "Abrir uma aba · Ctrl+T abre uma nova",
            "more" => "Todas as abas abertas",
            "refresh" => _form.QuotasRefreshing() ? "Atualizando as cotas…" : _form.QuotasTip() is { Length: > 0 } result ? result : "Atualizar as cotas agora",
            "sound" => Mixer is not null ? null
                : !PanelSound.Available ? "A música não tocou · clique para tentar de novo"
                : PanelSound.Playing ? $"Música tocando{(PanelSound.NowPlaying is { } now ? ": " + now : "")}, volume {PanelSound.Volume}% · clique para a mesa de som"
                : "Música em pausa enquanto a Central está aberta · clique para tocar, escolher e nivelar os sons",
            "gear" when _form.AiActionHere is { } action => $"IA {action}… · Permissões em Assistente",
            "gear" => CentralForm.HasCharacters ? "Ajustes rápidos da Central: cartões, personagens, música, assistente e navegador (Ctrl+vírgula)"
                : "Ajustes rápidos da Central: cartões, música, assistente e navegador (Ctrl+vírgula)",
            "scene" when !CentralForm.HasCharacters => _form.Footer == FooterMode.Hidden ? $"Cartões escondidos · clique para mostrar os cartões {_form.CardsPlace} (Ctrl+Shift+P)"
                : $"Cartões {_form.CardsPlace} · clique para esconder e ganhar espaço (Ctrl+Shift+P)",
            "scene" => _form.Footer switch
            {
                FooterMode.Full => "Personagens ligados · clique para deixar só os cartões (Ctrl+Shift+P)",
                FooterMode.Cards => "Só os cartões · clique para ver os personagens de novo (Ctrl+Shift+P)",
                _ => _form.CardsOnRight ? "Cartões à direita escondidos · clique para mostrar os personagens e os cartões" : "Rodapé escondido · clique para mostrar os personagens e os cartões"
            },
            "back" => "Voltar", "forward" => "Avançar",
            "reload" => _form.Current.Loading ? "Parar de carregar" : "Recarregar",
            "fav" => !CentralForm.AllowedUrl(_form.Current.Address) ? "Abra um site http(s) para salvar nos favoritos"
                : _form.CurrentTabBookmarked ? "Remover dos favoritos (Ctrl+D)" : "Salvar nos favoritos (Ctrl+D)",
            "bookmarks" => "Favoritos (Ctrl+Shift+B)",
            "history" => "Histórico recente (Ctrl+H)",
            "out" => "Abrir esta página no seu navegador padrão",
            _ when hit is not null && hit.StartsWith("close", StringComparison.Ordinal) => "Fechar a aba (Ctrl+W)",
            _ when hit is not null && hit.StartsWith("tab", StringComparison.Ordinal) && int.TryParse(hit.AsSpan(3), out var i) && i < _form.Tabs.Count =>
                _form.Tabs[i].Mesa is not null ? "Mesa: o Claude e o Codex na mesma pasta e na mesma conversa; você passa o trabalho de um para o outro"
                : _form.Tabs[i].IsHabblaud ? _form.HabblaudTip
                : _form.Tabs[i].IsChat ? _form.Tabs[i].Title + ": chat com o agente instalado neste computador"
                : _form.Tabs[i].Sleeping ? _form.Tabs[i].Title + " · dormindo para poupar memória (clique para acordar)" : _form.Tabs[i].Title,
            _ => null
        };

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (_hover is not null) { _hover = null; Invalidate(); }
    }

    private void DropTip()
    {
        if (IsHandleCreated) _tips.Hide(this);
        _tips.SetToolTip(this, null);
        _lastTip = null;
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        var hit = Hit(new PointF(e.X / S, e.Y / S));
        if (e.Button == MouseButtons.Middle && hit is not null && (hit.StartsWith("tab", StringComparison.Ordinal) || hit.StartsWith("close", StringComparison.Ordinal)) &&
            int.TryParse(hit.AsSpan(hit.StartsWith("tab", StringComparison.Ordinal) ? 3 : 5), out var mid) && mid < _form.Tabs.Count) { _form.CloseTab(_form.Tabs[mid]); return; }
        if (e.Button == MouseButtons.Right && hit is not null && (hit.StartsWith("tab", StringComparison.Ordinal) || hit.StartsWith("close", StringComparison.Ordinal)) &&
            int.TryParse(hit.AsSpan(hit.StartsWith("tab", StringComparison.Ordinal) ? 3 : 5), out var rid) && rid < _form.Tabs.Count) { ShowTabMenu(rid, e.Location); return; }
        if (hit == "sound" && e.Button is MouseButtons.Left or MouseButtons.Right)
        {
            DropTip();   // also the one still waiting to appear: it would cover the mixer
            if (e.Button == MouseButtons.Right) ShowSound(); else ShowMixer();
            Invalidate();
            return;
        }
        if (e.Button != MouseButtons.Left) return;
        if (hit is null)
        {
            // Empty part of the tab row: drag the window by it, like the title bar.
            if (e.Y < TabsH * S)
            {
                if (e.Clicks == 2) { _form.ToggleMaximize(); return; }
                ReleaseCapture(); SendMessage(_form.Handle, 0xA1, 2, 0);
            }
            return;
        }
        Act(hit);
    }

    /// <summary>A part of the row pressed: by the mouse, the keyboard (Enter or Space) or a screen reader.</summary>
    private void Act(string hit)
    {
        // These change what is on screen: the tip still open (or waiting) goes away; the next move shows the new one.
        if (hit is "scene" or "sound" or "gear" or "refresh" or "fav" or "bookmarks" or "history") DropTip();
        switch (hit)
        {
            case "plus": ShowAddTabs(); break;
            case "more": ShowAllTabs(); break;
            case "gear": ShowQuickSettings(); break;
            case "refresh": _form.RefreshQuotas?.Invoke(); break;
            case "scene": _form.ToggleCharacters(); break;
            case "sound": ShowSound(); break;
            case "back": _form.Back(); break;
            case "forward": _form.Forward(); break;
            case "reload": _form.Reload(); break;
            case "fav": _form.ToggleCurrentBookmark(); break;
            case "bookmarks": ShowBookmarksMenu(); break;
            case "history": ShowHistoryMenu(); break;
            case "out": _form.OpenOutside(); break;
            default:
                if (hit.StartsWith("close", StringComparison.Ordinal) && int.TryParse(hit.AsSpan(5), out var c) && c < _form.Tabs.Count) _form.CloseTab(_form.Tabs[c]);
                else if (hit.StartsWith("tab", StringComparison.Ordinal) && int.TryParse(hit.AsSpan(3), out var t) && t < _form.Tabs.Count)
                {
                    // A second click on a fixed site's tab goes back to its start page.
                    if (ReferenceEquals(_form.Current, _form.Tabs[t])) _form.Home(); else _form.Select(_form.Tabs[t]);
                }
                break;
        }
    }

    // ---------------------------------------------------------------- paint

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        using (var back = new SolidBrush(Theme.Skin(Color.FromArgb(9, 11, 19)))) g.FillRectangle(back, ClientRectangle);
        g.ScaleTransform(S, S);
        var surface = Theme.Skin(Color.FromArgb(14, 18, 32));
        var font = Theme.Font("mono", 13f);
        using var format = new StringFormat { LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };

        for (var i = 0; i < _form.Tabs.Count; i++)
        {
            var tab = _form.Tabs[i];
            var r = TabRect(i);
            if (r.IsEmpty) continue;   // only in the "»" menu
            var current = ReferenceEquals(tab, _form.Current);
            var hot = _hover == "tab" + i || _hover == "close" + i;
            if (Theme.Modern)
            {
                // Moderno: each tab is a soft capsule; the one in front a lighter glass
                // capsule ringed in its own colour.
                var capsule = new RectangleF(r.X + 1.5f, r.Y + 3, r.Width - 3, r.Height - 6);
                using var path = Theme.Rounded(capsule, capsule.Height / 2);
                using (var fill = new SolidBrush(current ? Theme.ModernSelected : hot ? Theme.ModernRaised : Theme.ModernCard)) g.FillPath(fill, path);
                using var edge = new Pen(current ? Theme.ModernAccent : hot ? Theme.ModernEdge : Theme.ModernCard, current ? 1.4f : 1f);
                g.DrawPath(edge, path);
            }
            else
            {
                using (var path = TopRounded(r, 8))
                {
                    if (current || hot)
                        using (var fill = new SolidBrush(current ? surface : Theme.Skin(Color.FromArgb(16, 19, 31)))) g.FillPath(fill, path);
                    using var edge = new Pen(current ? tab.Accent : Theme.Skin(Color.FromArgb(40, 47, 70)), current ? 1.6f : 1f);
                    g.DrawPath(edge, path);
                }
                if (current)
                    using (var cover = new SolidBrush(surface)) g.FillRectangle(cover, r.X + 1, r.Bottom - 1.2f, r.Width - 2, 2.4f);
            }
            var narrow = r.Width < 92;
            var closeRect = CloseRect(i);
            var canClose = !closeRect.IsEmpty;   // the "×" only where it fits beside the icon with positive gap
            var icon = IconRectForTab(r, canClose);
            PaintIcon(g, tab, icon);
            if (!current && _busy.Contains(tab.Id))
                using (var dot = new SolidBrush(Theme.Amber)) g.FillEllipse(dot, icon.Right - 5, icon.Y - 2, 7, 7);
            if (!current && tab.IsHabblaud && _form.HabblaudWaitingCount > 0)
                using (var dot = new SolidBrush(Color.FromArgb(226, 58, 58))) g.FillEllipse(dot, icon.Right - 5, icon.Y - 2, 7, 7);
            var textRight = r.Right - (canClose ? 24 : 8);
            if (textRight - (icon.Right + 7) >= 40 && (!narrow || canClose))   // less than that is a letter or two: only the icon
                using (var brush = new SolidBrush(current ? Theme.Text : tab.Sleeping ? Color.FromArgb(130, Theme.TextDim) : Theme.TextDim))
                    g.DrawString(_form.ExecutorTitle(tab), font, brush, new RectangleF(icon.Right + 7, r.Y, Math.Max(0, textRight - icon.Right - 7), r.Height), format);
            if (canClose)
            {
                var cx = closeRect.X + closeRect.Width / 2; var cy = closeRect.Y + closeRect.Height / 2;
                if (_hover == "close" + i)
                    using (var fill = new SolidBrush(Theme.Skin(Color.FromArgb(60, 232, 72, 48)))) g.FillEllipse(fill, cx - 8, cy - 8, 16, 16);
                if (Icons.Draw(g, "cross", cx, cy, 9, _hover == "close" + i ? Color.White : Theme.TextFaint)) continue;
                using var pen = new Pen(_hover == "close" + i ? Color.White : Theme.TextFaint, 1.5f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
                g.DrawLine(pen, cx - 3.5f, cy - 3.5f, cx + 3.5f, cy + 3.5f);
                g.DrawLine(pen, cx + 3.5f, cy - 3.5f, cx - 3.5f, cy + 3.5f);
            }
        }

        // "»": the tabs that did not fit in the row.
        if (MoreRect is { IsEmpty: false } more)
        {
            Button(g, more, _hover == "more");
            if (!Icons.Draw(g, "angle-double-right", Center(more).X, Center(more).Y, 13, _hover == "more" ? Color.White : Theme.Label))
            using (var pen = new Pen(_hover == "more" ? Color.White : Theme.Label, 1.6f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            {
                var m = Center(more);
                foreach (var dx in new[] { -3.5f, 1.5f })
                    g.DrawLines(pen, [new PointF(m.X + dx - 1.5f, m.Y - 4), new PointF(m.X + dx + 2, m.Y), new PointF(m.X + dx - 1.5f, m.Y + 4)]);
            }
        }
        // "+" and maximize.
        Button(g, PlusRect, _hover == "plus");
        if (!Icons.Draw(g, "plus", Center(PlusRect).X, Center(PlusRect).Y, 13, _hover == "plus" ? Color.White : Theme.Label))
        using (var pen = new Pen(_hover == "plus" ? Color.White : Theme.Label, 1.7f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
        {
            var c = Center(PlusRect);
            g.DrawLine(pen, c.X - 5.5f, c.Y, c.X + 5.5f, c.Y);
            g.DrawLine(pen, c.X, c.Y - 5.5f, c.X, c.Y + 5.5f);
        }
        if (!RefreshRect.IsEmpty)
        {
            Button(g, RefreshRect, _hover == "refresh");
            var k = Center(RefreshRect);
            var kept = g.Save();
            g.TranslateTransform(k.X, k.Y);
            g.RotateTransform(_angle);
            var tone = _hover == "refresh" || _angle > 0 ? Color.White : Theme.Label;
            if (!Icons.Draw(g, "refresh", 0, 0, 15, tone))
                using (var ring = new Pen(tone, 1.7f)) g.DrawArc(ring, -6, -6, 12, 12, -60, 290);
            g.Restore(kept);
        }
        if (_form.HasScene)
        {
            // Speaker: the panel's sound, which waits while the Central is open.
            Button(g, SoundRect, _hover == "sound");
            {
                var k = Center(SoundRect);
                var tone = _hover == "sound" ? Color.White : SoundOn ? ActiveTone : Theme.TextFaint;
                if (!Icons.Draw(g, SoundOn ? "volume" : "volume-mute", k.X, k.Y, 16, tone))
                {
                    using var horn = new SolidBrush(tone);
                    g.FillPolygon(horn, [new PointF(k.X - 8, k.Y - 2.5f), new PointF(k.X - 4.5f, k.Y - 2.5f), new PointF(k.X - 0.5f, k.Y - 6.5f), new PointF(k.X - 0.5f, k.Y + 6.5f), new PointF(k.X - 4.5f, k.Y + 2.5f), new PointF(k.X - 8, k.Y + 2.5f)]);
                    using var wave = new Pen(tone, 1.5f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
                    if (SoundOn) { g.DrawArc(wave, k.X - 3, k.Y - 3.5f, 7, 7, -55, 110); g.DrawArc(wave, k.X - 5, k.Y - 6.5f, 13, 13, -50, 100); }
                    else { g.DrawLine(wave, k.X + 2.5f, k.Y - 3, k.X + 8, k.Y + 3); g.DrawLine(wave, k.X + 8, k.Y - 3, k.X + 2.5f, k.Y + 3); }
                }
            }

            // The characters: a little room with someone in it (on), two cards (only the cards), struck out (hidden).
            Button(g, SceneRect, _hover == "scene");
            var c = Center(SceneRect);
            var footer = _form.Footer;
            using var pen = new Pen(_hover == "scene" ? Color.White : footer == FooterMode.Full || (!CentralForm.HasCharacters && footer == FooterMode.Cards) ? ActiveTone : Theme.Label, 1.5f) { LineJoin = LineJoin.Round };
            using var body = new SolidBrush(pen.Color);
            if (footer == FooterMode.Cards || !CentralForm.HasCharacters)
            {
                g.DrawRectangle(pen, c.X - 8, c.Y - 5.5f, 7, 11);
                g.DrawRectangle(pen, c.X + 1, c.Y - 5.5f, 7, 11);
                if (footer == FooterMode.Hidden) g.DrawLine(pen, c.X - 9, c.Y + 7, c.X + 9, c.Y - 7);   // Moderno: cards hidden
            }
            else
            {
                g.DrawRectangle(pen, c.X - 7, c.Y - 5.5f, 14, 11);
                g.FillEllipse(body, c.X - 2, c.Y - 3.5f, 4, 4);
                g.FillRectangle(body, c.X - 3, c.Y + 1, 6, 4.5f);
                if (footer == FooterMode.Hidden) g.DrawLine(pen, c.X - 9, c.Y + 7, c.X + 9, c.Y - 7);
            }
        }
        {
            // Gear: the Central's quick settings.
            Button(g, GearRect, _hover == "gear");
            var k = Center(GearRect);
            var tone = _hover == "gear" ? Color.White : Theme.Label;
            if (!Icons.Draw(g, "settings", k.X, k.Y, 16, tone))
            {
                using var teeth = new Pen(tone, 2.4f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
                for (var a = 0; a < 8; a++)
                {
                    var angle = a * MathF.PI / 4;
                    g.DrawLine(teeth, k.X + 5.2f * MathF.Cos(angle), k.Y + 5.2f * MathF.Sin(angle), k.X + 7.4f * MathF.Cos(angle), k.Y + 7.4f * MathF.Sin(angle));
                }
                using var ring = new Pen(tone, 1.7f);
                g.DrawEllipse(ring, k.X - 5, k.Y - 5, 10, 10);
                g.DrawEllipse(ring, k.X - 1.8f, k.Y - 1.8f, 3.6f, 3.6f);
            }
        }

        // The same line under every tab: in the tab's colour only without the address bar, it jumped between T3 and a site.
        using (var line = new Pen(Theme.Skin(Color.FromArgb(30, 36, 54)), 1f))
            g.DrawLine(line, 0, TabsH - 0.5f, W, TabsH - 0.5f);
        if (!Browsing) { PaintFocus(g); return; }

        // Browser row.
        using (var fill = new SolidBrush(surface)) g.FillRectangle(fill, 0, TabsH, W, AddressH);
        using (var line = new Pen(Theme.Skin(Color.FromArgb(30, 36, 54)))) g.DrawLine(line, 0, TabsH + AddressH - 0.5f, W, TabsH + AddressH - 0.5f);
        var current2 = _form.Current;
        Nav(g, NavRect(0), "back", current2.CanBack);
        Nav(g, NavRect(1), "forward", current2.CanForward);
        Nav(g, NavRect(2), "reload", true);
        Nav(g, FavRect, "fav", CentralForm.AllowedUrl(current2.Address));
        Nav(g, BookmarksRect, "bookmarks", true);
        Nav(g, HistoryRect, "history", true);
        Nav(g, OutRect, "out", current2.Address.StartsWith("http", StringComparison.OrdinalIgnoreCase));
        using (var box = Theme.Rounded(AddressBox, 8))
        {
            using var fill = new SolidBrush(_address.BackColor);
            g.FillPath(fill, box);
            using var edge = new Pen(_address.Focused ? current2.Accent : Theme.Skin(Color.FromArgb(44, 52, 78)), 1.2f);
            g.DrawPath(edge, box);
        }
        if (_form.AiActionHere is not null)
        {
            using var active = new Pen(Theme.Amber, 2);
            g.DrawLine(active, AddressBox.Left + 8, AddressBox.Bottom, AddressBox.Right - 8, AddressBox.Bottom);
        }
        PaintFocus(g);
    }

    private readonly HashSet<string> _busy = [];
    /// <summary>Marks a chat tab as answering: a small dot on its icon while another tab is in front.</summary>
    public void SetBusy(string id, bool on) { if (on ? _busy.Add(id) : _busy.Remove(id)) Invalidate(); }

    private static PointF Center(RectangleF r) => new(r.X + r.Width / 2, r.Y + r.Height / 2);

    private static void Button(Graphics g, RectangleF r, bool hot)
    {
        if (!hot) return;
        using var path = Theme.Rounded(r, 6);
        using var fill = new SolidBrush(Theme.Skin(Color.FromArgb(34, 40, 62)));
        g.FillPath(fill, path);
    }

    private void Nav(Graphics g, RectangleF r, string id, bool enabled)
    {
        var hot = enabled && _hover == id;
        Button(g, r, hot);
        var c = Center(r);
        using var pen = new Pen(!enabled ? Theme.Skin(Color.FromArgb(70, 78, 104)) : hot ? Color.White : Theme.Label, 1.7f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        switch (id)
        {
            case "back":
                g.DrawLine(pen, c.X + 6, c.Y, c.X - 6, c.Y);
                g.DrawLines(pen, [new PointF(c.X - 1, c.Y - 5), new PointF(c.X - 6, c.Y), new PointF(c.X - 1, c.Y + 5)]);
                break;
            case "forward":
                g.DrawLine(pen, c.X - 6, c.Y, c.X + 6, c.Y);
                g.DrawLines(pen, [new PointF(c.X + 1, c.Y - 5), new PointF(c.X + 6, c.Y), new PointF(c.X + 1, c.Y + 5)]);
                break;
            case "reload":
                if (_form.Current.Loading) { g.DrawLine(pen, c.X - 4.5f, c.Y - 4.5f, c.X + 4.5f, c.Y + 4.5f); g.DrawLine(pen, c.X + 4.5f, c.Y - 4.5f, c.X - 4.5f, c.Y + 4.5f); break; }
            {
                // the usual reload mark — a ring open at the top right, ending at the top in a solid
                // arrowhead that points into the gap (the old loose chevron read as a "0" with a tick).
                const float ring = 5.5f;
                g.DrawArc(pen, c.X - ring, c.Y - ring, ring * 2, ring * 2, -30, 300);
                using var head = new SolidBrush(pen.Color);
                g.FillPolygon(head, [new PointF(c.X + 3.4f, c.Y - ring), new PointF(c.X - 0.6f, c.Y - ring - 3.4f), new PointF(c.X - 0.6f, c.Y - ring + 3.4f)]);
                break;
            }
            case "out":
                g.DrawLines(pen, [new PointF(c.X - 1, c.Y - 5.5f), new PointF(c.X - 6, c.Y - 5.5f), new PointF(c.X - 6, c.Y + 6), new PointF(c.X + 5.5f, c.Y + 6), new PointF(c.X + 5.5f, c.Y + 1)]);
                g.DrawLine(pen, c.X, c.Y, c.X + 6.5f, c.Y - 6.5f);
                g.DrawLines(pen, [new PointF(c.X + 2, c.Y - 6.5f), new PointF(c.X + 6.5f, c.Y - 6.5f), new PointF(c.X + 6.5f, c.Y - 2)]);
                break;
            case "fav":
            {
                var pts = new PointF[10];
                for (var k = 0; k < 10; k++)
                {
                    var rad = (k % 2 == 0) ? 6.6f : 2.8f;
                    var a = -MathF.PI / 2f + k * MathF.PI / 5f;
                    pts[k] = new PointF(c.X + rad * MathF.Cos(a), c.Y + rad * MathF.Sin(a));
                }
                if (_form.CurrentTabBookmarked && enabled)
                {
                    using var starFill = new SolidBrush(Theme.Amber);
                    using var starEdge = new Pen(Theme.Amber, 1.3f) { LineJoin = LineJoin.Round };
                    g.FillPolygon(starFill, pts);
                    g.DrawPolygon(starEdge, pts);
                }
                else
                {
                    using var starEdge = new Pen(pen.Color, 1.5f) { LineJoin = LineJoin.Round };
                    g.DrawPolygon(starEdge, pts);
                }
                break;
            }
            case "bookmarks":
                g.DrawPolygon(pen, [
                    new PointF(c.X - 4.5f, c.Y - 6f),
                    new PointF(c.X + 4.5f, c.Y - 6f),
                    new PointF(c.X + 4.5f, c.Y + 6f),
                    new PointF(c.X, c.Y + 2.5f),
                    new PointF(c.X - 4.5f, c.Y + 6f),
                ]);
                break;
            case "history":
                if (!Icons.Draw(g, "clock", c.X, c.Y, 15, pen.Color))
                {
                    g.DrawEllipse(pen, c.X - 6f, c.Y - 6f, 12f, 12f);
                    g.DrawLines(pen, [new PointF(c.X, c.Y - 3.5f), new PointF(c.X, c.Y), new PointF(c.X + 2.8f, c.Y + 1.5f)]);
                }
                break;
        }
    }

    private ContextMenuStrip BuildBookmarksMenu()
    {
        _bookmarksMenu?.Dispose();
        var menu = DarkMenu();
        menu.Items.Add(AppMenu.Heading(menu, "Favoritos"));
        if (CentralForm.AllowedUrl(_form.Current.Address))
        {
            var marked = _form.CurrentTabBookmarked;
            menu.Items.Add(AppMenu.Item(menu, marked ? "Remover página atual dos favoritos" : "Salvar página atual nos favoritos (Ctrl+D)", () => _form.ToggleCurrentBookmark()));
            menu.Items.Add(AppMenu.Separator());
        }
        var items = _form.BrowserStoreForTests.Bookmarks.Take(15).ToArray();
        if (items.Length == 0)
        {
            var empty = AppMenu.Item(menu, "Nenhum favorito salvo ainda", null, dim: true);
            empty.Enabled = false;
            menu.Items.Add(empty);
        }
        else
        {
            foreach (var bm in items)
            {
                var targetUrl = bm.Url;
                var label = bm.Title.Length <= 46 ? bm.Title : bm.Title[..45] + "…";
                menu.Items.Add(AppMenu.Item(menu, label, () => _form.OpenUrlInTab(targetUrl, newTab: false), targetUrl));
            }
        }
        menu.Items.Add(AppMenu.Separator());
        menu.Items.Add(AppMenu.Item(menu, "Gerenciar favoritos… (Ctrl+Shift+B)", () => BeginInvoke(() => _form.OpenBrowserLibrary(history: false))));
        _bookmarksMenu = menu;
        return menu;
    }

    private void ShowBookmarksMenu()
    {
        var menu = BuildBookmarksMenu();
        var r = BookmarksRect;
        menu.Show(this, new Point((int)Math.Max(8 * S, r.Right * S - menu.PreferredSize.Width), (int)((r.Bottom + 4) * S)));
    }

    private ContextMenuStrip BuildHistoryMenu()
    {
        _historyMenu?.Dispose();
        var menu = DarkMenu();
        menu.Items.Add(AppMenu.Heading(menu, "Histórico recente"));
        var entries = _form.BrowserStoreForTests.History.Take(15).ToArray();
        if (entries.Length == 0)
        {
            var empty = AppMenu.Item(menu, "Nenhuma página visitada ainda", null, dim: true);
            empty.Enabled = false;
            menu.Items.Add(empty);
        }
        else
        {
            foreach (var entry in entries)
            {
                var targetUrl = entry.Url;
                var label = entry.Title.Length <= 46 ? entry.Title : entry.Title[..45] + "…";
                menu.Items.Add(AppMenu.Item(menu, label, () => _form.OpenUrlInTab(targetUrl, newTab: false), targetUrl));
            }
        }
        menu.Items.Add(AppMenu.Separator());
        menu.Items.Add(AppMenu.Item(menu, "Abrir histórico completo… (Ctrl+H)", () => BeginInvoke(() => _form.OpenBrowserLibrary(history: true))));
        if (_form.BrowserStoreForTests.History.Count > 0)
            menu.Items.Add(AppMenu.Item(menu, "Limpar histórico", () => _form.BrowserStoreForTests.ClearHistory(), dim: true));
        _historyMenu = menu;
        return menu;
    }

    private void ShowHistoryMenu()
    {
        var menu = BuildHistoryMenu();
        var r = HistoryRect;
        menu.Show(this, new Point((int)Math.Max(8 * S, r.Right * S - menu.PreferredSize.Width), (int)((r.Bottom + 4) * S)));
    }

    private static GraphicsPath TopRounded(RectangleF r, float radius)
    {
        var path = new GraphicsPath();
        var d = radius * 2;
        path.AddLine(r.X, r.Bottom, r.X, r.Y + radius);
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddLine(r.Right, r.Y + radius, r.Right, r.Bottom);
        return path;
    }

    private static void PaintIcon(Graphics g, CentralTab tab, RectangleF box)
    {
        // Known creative sites first: the official icon, before any older drawn tile.
        if (CreativeLogos.Get(tab.Id) is { } official)
        {
            CreativeLogos.DrawRounded(g, official, box, 5);
            return;
        }
        switch (tab.Id)
        {
            case "claude": case "codex": MonitorForm.PaintLogoTile(g, tab.Id, box, 5, 2.5f); return;
            case CentralForm.T3Id: case CentralForm.T3MacId: CentralT3Host.PaintIcon(g, box); return;
            case CentralForm.ClaudeWebId: MonitorForm.PaintLogoTile(g, "claude", box, 5, 2.5f); return;
            case CentralForm.ChatGptId: MonitorForm.PaintLogoTile(g, "codex", box, 5, 2.5f); return;
            case CentralForm.OpenBotId: CentralForm.PaintOpenBot(g, box, null, 5); return;
            case CentralForm.OrcaId: CentralOrcaHost.PaintIcon(g, box); return;
            case CentralForm.HabblaudId: HabblaudButton.PaintTab(g, box); return;
            case CentralForm.BrowserId:
            {
                // A globe: the AI's browser.
                using var tile = Theme.Rounded(box, 5);
                using (var fill = new SolidBrush(Theme.Skin(Color.FromArgb(14, 40, 30)))) g.FillPath(fill, tile);
                using (var edge = new Pen(tab.Accent, 1.3f)) g.DrawPath(edge, tile);
                var c = Center(box);
                using var globe = new Pen(tab.Accent, 1.4f);
                g.DrawEllipse(globe, c.X - 6, c.Y - 6, 12, 12);
                g.DrawEllipse(globe, c.X - 2.8f, c.Y - 6, 5.6f, 12);
                g.DrawLine(globe, c.X - 6, c.Y, c.X + 6, c.Y);
                return;
            }
            case "mesa":
            {
                // Both agents at the table, in their room colours (orange + blue).
                var d = box.Width * 0.62f;
                var y = box.Y + (box.Height - d) / 2;
                using var blue = new SolidBrush(Theme.Skin(Color.FromArgb(235, Theme.Blue)));
                using var orange = new SolidBrush(Theme.Skin(Color.FromArgb(235, Theme.Orange)));
                g.FillEllipse(blue, box.Right - d, y, d, d);
                g.FillEllipse(orange, box.X, y, d, d);
                return;
            }
            case "higgsfield": case "magnific":
            {
                var saved = g.Save();
                using (var tile = Theme.Rounded(box, 5)) g.SetClip(tile, CombineMode.Intersect);
                g.DrawImage(tab.Id == "higgsfield" ? Higgsfield.Value : Magnific.Value, RectangleF.Inflate(box, 1, 1));
                g.Restore(saved);
                return;
            }
            case "gemini":
            {
                // A four-point spark in Gemini's blue-to-violet.
                using var brush = new LinearGradientBrush(box, Theme.Skin(Color.FromArgb(66, 133, 244)), Theme.Skin(Color.FromArgb(155, 114, 203)), 45f);
                var c = Center(box); var a = box.Width / 2; var k = a * 0.22f;
                using var path = new GraphicsPath();
                path.AddBezier(c.X, c.Y - a, c.X + k, c.Y - k, c.X + k, c.Y - k, c.X + a, c.Y);
                path.AddBezier(c.X + a, c.Y, c.X + k, c.Y + k, c.X + k, c.Y + k, c.X, c.Y + a);
                path.AddBezier(c.X, c.Y + a, c.X - k, c.Y + k, c.X - k, c.Y + k, c.X - a, c.Y);
                path.AddBezier(c.X - a, c.Y, c.X - k, c.Y - k, c.X - k, c.Y - k, c.X, c.Y - a);
                g.FillPath(brush, path);
                return;
            }
            case "flow":
            {
                // A film frame with a play mark.
                using var tile = Theme.Rounded(box, 5);
                using (var fill = new SolidBrush(Theme.Skin(Color.FromArgb(24, 34, 62)))) g.FillPath(fill, tile);
                using (var edge = new Pen(tab.Accent, 1.3f)) g.DrawPath(edge, tile);
                var c = Center(box);
                using var play = new SolidBrush(tab.Accent);
                g.FillPolygon(play, [new PointF(c.X - 3, c.Y - 4.5f), new PointF(c.X + 4.5f, c.Y), new PointF(c.X - 3, c.Y + 4.5f)]);
                return;
            }
        }
        if (tab.Icon is { } icon)
        {
            try { g.DrawImage(icon, RectangleF.Inflate(box, -2, -2)); return; }
            catch (ArgumentException) { tab.Icon = null; }
        }
        // A creative site whose icon has not loaded yet: the same tile as on the Criativos card.
        if (CreditChoice.All.Contains(tab.Id))
        {
            var saved = g.Save();
            using (var tile = Theme.Rounded(box, 5)) g.SetClip(tile, CombineMode.Intersect);
            g.DrawImage(MonitorForm.ServiceTile(tab.Id), RectangleF.Inflate(box, 1, 1));
            g.Restore(saved);
            return;
        }
        // A page not loaded yet: a small globe.
        using var pen = new Pen(Theme.TextFaint, 1.3f);
        var r = RectangleF.Inflate(box, -3, -3);
        g.DrawEllipse(pen, r);
        g.DrawEllipse(pen, r.X + r.Width * 0.28f, r.Y, r.Width * 0.44f, r.Height);
        g.DrawLine(pen, r.X, r.Y + r.Height / 2, r.Right, r.Y + r.Height / 2);
    }

    [DllImport("user32.dll")] private static extern bool ReleaseCapture();
    [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr window, int message, nint wParam, nint lParam);
}
