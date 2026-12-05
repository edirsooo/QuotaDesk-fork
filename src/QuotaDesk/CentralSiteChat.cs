using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace AIUsageMonitor;

/// <summary>
/// The AI on every site tab: a Claude and a Codex conversation of their own, outside the
/// tab row, shown over whichever site is in front. Each has its own connector (port and key), so the server knows which
/// conversation is calling; the page it may act on is fixed by the host when the message is sent and ends with the turn.
/// Control is given per site and starts off. The AI fills in; generating, sending, buying and publishing are left to the
/// user, and that is enforced here, on the page, not asked of the model.
/// </summary>
internal sealed partial class CentralForm
{
    /// <summary>One message's permission: the page it was sent from. Broken for good when the page leaves the site.</summary>
    internal sealed record SiteTurn(CentralTab Tab, WebView2 View, string Origin)
    {
        public bool Broken { get; set; }
        /// <summary>Free control: the message follows its tab from site to site, each one allowed by the user.</summary>
        public bool Free { get; init; }
    }

    /// <summary>A conversation of the site chat, with a connector of its own.</summary>
    internal sealed class SitePanel(CentralTab tab)
    {
        public CentralTab Tab { get; } = tab;
        public CentralBrowserServer? Server { get; set; }
        public string? ConfigPath { get; set; }
        public SiteTurn? Turn;
        /// <summary>The permission of a message still on its way out; broken by the same events as a turn.</summary>
        public SiteTurn? Pending;
    }

    private readonly List<SitePanel> _sitePanels = [];
    private CentralTab? _aiTab;

    internal IEnumerable<CentralTab> AllPages => _tabs.Concat(_parked).Concat(_sitePanels.Select(p => p.Tab));
    private SitePanel? PanelOf(CentralTab tab) => _sitePanels.FirstOrDefault(p => ReferenceEquals(p.Tab, tab));

    /// <summary>Test hook: gives the conversations of the site chat instead of the real tools (never set in normal use).</summary>
    internal Func<string, ChatBackend>? SiteChatFactory;
    internal IReadOnlyList<SitePanel> SitePanels => _sitePanels;

    // ---------------------------------------------------------------- which tabs, which sites

    /// <summary>An ordinary web page: the Navegador, the creative sites and the tabs of "+". Never a sign-in window.</summary>
    internal static bool IsSite(CentralTab tab) =>
        !tab.IsChat && !tab.IsT3 && !tab.IsOrca && !tab.IsHabblaud && !tab.IsArsenal && !tab.IsPopup && tab.Preview is null && tab.DiffJson is null;

    /// <summary>scheme://host:port in one spelling, or null when the address is not an ordinary web page.</summary>
    internal static string? OriginOf(string? address) =>
        AllowedUrl(address) && new Uri(address!) is { } u && u.UserInfo.Length == 0 ? $"{u.Scheme}://{u.IdnHost.ToLowerInvariant()}:{u.Port}" : null;

    internal static string? SiteOriginOf(CentralTab tab)
    {
        try { return IsSite(tab) ? OriginOf(tab.View?.CoreWebView2?.Source) : null; }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or ObjectDisposedException) { return null; }
    }

    internal bool SiteAllowed(string? origin) => origin is not null && (_settings.AiEverywhere ? !_settings.AiBlocked.Contains(origin, StringComparer.Ordinal) : _settings.AiSites.Contains(origin, StringComparer.Ordinal));
    internal bool CurrentSiteAllowed => SiteAllowed(SiteOriginOf(_current));

    /// <summary>The address row's switch and the chat's own: only the user's click gets here, and only for the site in front.</summary>
    internal void ToggleSite()
    {
        if (SiteOriginOf(_current) is not { } origin) return;
        var list = _settings.AiEverywhere ? _settings.AiBlocked : _settings.AiSites;
        if (!list.Remove(origin)) list.Add(origin);
        if (!_settings.Volatile) _settings.Save();
        // Turned off: what was under way on that site ends at once; turned on again, only a new message gets it.
        foreach (var panel in _sitePanels) if ((panel.Turn ?? panel.Pending) is { } turn && (turn.Origin == origin || turn.Free && SiteOriginOf(turn.Tab) == origin)) EndTurn(panel);
        _strip.Arrange();
        _strip.Invalidate();
        PostFloat();
    }

    /// <summary>The page changed address: a turn whose page left the site is over, and the chat says where it is now.</summary>
    private void SiteMoved(CentralTab tab)
    {
        foreach (var panel in _sitePanels)
            foreach (var turn in new[] { panel.Turn, panel.Pending })
                if (turn is { Free: false } && ReferenceEquals(turn.Tab, tab) && SiteOriginOf(tab) != turn.Origin) turn.Broken = true;
        if (!ReferenceEquals(tab, _current)) return;
        _strip.Arrange();
        _strip.Invalidate();
        PostFloat();
    }

    /// <summary>What the chat page sends back with a message: the page it was showing as its target.</summary>
    private static string SiteKey(CentralTab tab) => tab.Key + "|" + (SiteOriginOf(tab) ?? "");

    private object FloatMessage(bool focus, bool appeared)
    {
        var origin = SiteOriginOf(_current);
        return new
        {
            t = "float", on = true, others = FloatChoices(), side = FloatSide, bottom = FloatBottom, focus, appeared,
            site = origin is null ? "" : new Uri(origin).Host, siteKey = SiteKey(_current), allowed = SiteAllowed(origin), api = _floated is { } shown && SiteApi(shown.Id), free = AiFree
        };
    }

    private void PostFloat(bool focus = false, bool appeared = false)
    {
        if (_floated is { PageReady: true } chat && IsSite(_current)) Post(chat, FloatMessage(focus, appeared));
    }

    // ---------------------------------------------------------------- the conversations

    /// <summary>Recommended for filling in pages: light and quick, until the user picks another.</summary>
    internal const string SiteClaudeDefault = "sonnet", SiteCodexDefault = "gpt-6.1-terra";

    private static readonly (string Id, string Title)[] SiteAgents = [("claude", "Claude"), ("codex", "ChatGPT")];

    /// <summary>The conversation of this provider, made the first time it is opened (a minimized chat costs nothing).</summary>
    private SitePanel EnsurePanel(string id)
    {
        if (_sitePanels.FirstOrDefault(p => p.Tab.Id == id) is { } ready) return ready;
        Directory.CreateDirectory(Scratch);
        ChatBackend chat = SiteChatFactory?.Invoke(id) ?? (id == "codex"
            ? new CodexChat { Model = _settings.SiteCodexModel ?? SiteCodexDefault, Effort = _settings.SiteCodexEffort is { Length: > 0 } level ? level : "low" }
            : new ClaudeChat { Model = _settings.SiteClaudeModel ?? SiteClaudeDefault, Effort = _settings.SiteClaudeEffort is { Length: > 0 } chosen ? chosen : "low" });
        chat.Cwd = Scratch;
        // Fixed on purpose: the page's text reaches this conversation, so it asks for nothing and writes nothing.
        chat.Mode = id == "codex" ? "read-only" : "default";
        if (SiteApi(id)) chat.PayWith(() => ApiKeyStore.Load(SiteKeyRoot, KeyId(id)));
        var tab = new CentralTab { Id = id, Title = id == "codex" ? "Codex" : "Claude", Accent = id == "codex" ? Theme.Blue : Theme.Orange, Chat = chat };
        var panel = new SitePanel(tab);
        try
        {
            panel.Server = new CentralBrowserServer((_, _, _) => Task.FromResult(BrowserToolResult.Fail("Sem acesso à página.")), AiFree ? CentralBrowserServer.ToolNames : CentralBrowserServer.SiteToolNames,
                () => { var turn = Volatile.Read(ref panel.Turn); return (tool, args, token) => RunSiteToolAsync(panel, turn, tool, args, token); });
            panel.Server.Start();
            panel.ConfigPath = BrowserProfile + $"-site-{id}-mcp.json";
            Directory.CreateDirectory(Path.GetDirectoryName(panel.ConfigPath)!);
            File.WriteAllText(panel.ConfigPath, ClaudeConfigFor(panel.Server));
            chat.SiteGrant = new BrowserBridge.Grant(panel.Server.Url, panel.Server.Token, panel.ConfigPath);
        }
        catch (Exception ex) when (ex is System.Net.Sockets.SocketException or IOException or UnauthorizedAccessException)
        {
            panel.Server?.Dispose();
            chat.Dispose();
            throw new InvalidOperationException("não foi possível abrir o conector do navegador: " + ex.Message, ex);
        }
        _sitePanels.Add(panel);
        Wire(tab);
        // After Wire's own handler: the turn is over, and so is its permission.
        chat.Running += on => { if (!on) Volatile.Write(ref panel.Turn, null); Ui(() => { UpdateFloatButton(); _strip.Invalidate(); }); };
        return panel;
    }

    // ---------------------------------------------------------------- who pays: the plan or the user's API credit

    /// <summary>Where the protected keys are kept (the tests use a folder of their own).</summary>
    internal string SiteKeyRoot = ClaudeIntegration.DataDirectory;
    /// <summary>Test hook: answers the key window.</summary>
    internal Func<string?>? SiteKeyAsk;
    internal static string KeyId(string id) => id == "codex" ? "sitechat-openai" : "sitechat-anthropic";
    internal bool SiteApi(string id) => id == "codex" ? _settings.SiteCodexApi : _settings.SiteClaudeApi;

    /// <summary>Changes who pays. Never in the middle of an answer; the conversation starts again, on the other account.</summary>
    internal bool SetSiteApi(string id, bool on, bool newKey = false)
    {
        var panel = _sitePanels.FirstOrDefault(p => p.Tab.Id == id);
        var (asked, moved) = (panel, false);
        void Refuse(string why) { if (asked is not null) Post(asked.Tab, new { t = "hint", kind = "err", text = why + (SiteApi(asked.Tab.Id) ? " Nada mudou: segue a chave de antes." : " Nada mudou: este chat segue no seu plano.") }); }
        if (panel is { Tab.Chat.Busy: true }) { Post(panel.Tab, new { t = "hint", kind = "err", text = "Espere a resposta terminar para trocar." }); return false; }
        if (on && (newKey || !ApiKeyStore.Has(SiteKeyRoot, KeyId(id))))
        {
            var key = SiteKeyAsk is { } ask ? ask() : KeyPrompt.Ask(this, id);
            if (string.IsNullOrWhiteSpace(key)) return false;
            var read = SiteKeyText.Read(key);
            if (read.Key is null) { Refuse(read.Problem!); return false; }
            // The key says which AI it is for: the other company's key goes to the other chat, which comes to the front.
            if (read.Owner is { } owner && owner != id)
            {
                if (_sitePanels.Any(p => p.Tab.Id == owner && p.Tab.Chat is { Busy: true })) { Refuse("Essa chave é do " + KeyPrompt.Company(owner) + ", que está respondendo. Espere terminar."); return false; }
                id = owner;
                panel = _sitePanels.FirstOrDefault(p => p.Tab.Id == id);
                moved = newKey = true;
            }
            else if (panel is { Tab.Chat.Busy: true }) { Refuse("Espere a resposta terminar para trocar."); return false; }
            try { ApiKeyStore.Save(SiteKeyRoot, KeyId(id), read.Stored!); }
            catch (CreditConnectionException ex) { Refuse(ex.Message); return false; }
        }
        // The key window is modal to this form only: an answer may have begun meanwhile.
        if (panel is { Tab.Chat.Busy: true }) { Post(panel.Tab, new { t = "hint", kind = "err", text = "Espere a resposta terminar para trocar." }); return false; }
        if (on == SiteApi(id) && !newKey) return true;
        if (id == "codex") _settings.SiteCodexApi = on; else _settings.SiteClaudeApi = on;
        _settings.Save();
        if (panel is { Tab: { Chat: { } chat } tab })
        {
            EndTurn(panel);
            chat.Halt();
            chat.PayWith(on ? () => ApiKeyStore.Load(SiteKeyRoot, KeyId(id)) : null);
            NewConversation(tab);
        }
        PostFloat();
        // Also takes the place of an earlier refusal, which would say the opposite of what is true now.
        var done = on ? "Agora usando a API " + (id == "codex" ? "da OpenAI." : "da Anthropic.") : "Agora usando o seu plano.";
        foreach (var told in new[] { asked, panel }.OfType<SitePanel>().Distinct())
            Post(told.Tab, new { t = "hint", kind = "ok", text = told.Tab.Id == id ? done : "Chave do " + KeyPrompt.Company(id) + " guardada. Este chat segue como estava." });
        if (moved) ShowAgent(id);
        return true;
    }

    private void ShowAgent(string id)
    {
        if (_floatId == id) return;
        _floatId = id;
        _ = ArrangeFloatAsync(focus: true);
    }

    /// <summary>The other AI, from the same menu: its API, asking for the key when there is none.</summary>
    internal void UseOther(string id, bool api)
    {
        if (SiteApi(id) == api || SetSiteApi(id, api)) { if (SiteApi(id) == api) ShowAgent(id); }
    }

    /// <summary>Back to the plan first; the key only goes after that.</summary>
    internal bool ForgetSiteKey(string id) => SetSiteApi(id, false) && ApiKeyStore.Remove(SiteKeyRoot, KeyId(id));

    internal ContextMenuStrip SitePayMenu(string id)
    {
        var menu = AppMenu.Create(UiScale);
        var (plan, api) = id == "codex" ? ("Plano do ChatGPT", "API da OpenAI") : ("Plano do Claude", "API da Anthropic");
        menu.Items.Add(AppMenu.Heading(menu, "Este chat usa"));
        menu.Items.Add(AppMenu.Radio(menu, plan, !SiteApi(id), () => SetSiteApi(id, false), "Conta nos limites da sua assinatura"));
        menu.Items.Add(AppMenu.Radio(menu, api, SiteApi(id), () => BeginInvoke(() => SetSiteApi(id, true)), "Cobra do seu crédito da API; não mexe nos limites do plano"));
        var other = id == "codex" ? "claude" : "codex";
        var (otherPlan, otherApi) = other == "codex" ? ("ChatGPT · plano", "ChatGPT · API da OpenAI") : ("Claude · plano", "Claude · API da Anthropic");
        menu.Items.Add(AppMenu.Separator());
        menu.Items.Add(AppMenu.Heading(menu, "Trocar para"));
        menu.Items.Add(AppMenu.Item(menu, otherPlan, () => BeginInvoke(() => UseOther(other, false))));
        menu.Items.Add(AppMenu.Item(menu, otherApi, () => BeginInvoke(() => UseOther(other, true))));
        menu.Items.Add(AppMenu.Separator());
        if (!ApiKeyStore.Has(SiteKeyRoot, KeyId(id))) { menu.Items.Add(AppMenu.Item(menu, "Colocar a chave…", () => BeginInvoke(() => SetSiteApi(id, true, newKey: true)))); return menu; }
        menu.Items.Add(AppMenu.Item(menu, "Trocar a chave…", () => BeginInvoke(() => SetSiteApi(id, true, newKey: true))));
        menu.Items.Add(AppMenu.Item(menu, "Remover a chave (volta ao plano)", () => ForgetSiteKey(id), dim: true));
        return menu;
    }

    private void ShowSitePay(CentralTab tab)
    {
        if (PanelOf(tab) is null) return;
        var menu = SitePayMenu(tab.Id);
        menu.Closed += (_, _) => BeginInvoke(menu.Dispose);
        menu.Show(Cursor.Position);
    }

    private static string ClaudeConfigFor(CentralBrowserServer server) => new JsonObject
    {
        ["mcpServers"] = new JsonObject
        {
            [BrowserBridge.ServerName] = new JsonObject
            {
                ["type"] = "http", ["url"] = server.Url,
                ["headers"] = new JsonObject { ["Authorization"] = "Bearer " + server.Token }
            }
        }
    }.ToJsonString();

    private void EndTurn(SitePanel panel)
    {
        if (Interlocked.Exchange(ref panel.Turn, null) is { } turn) turn.Broken = true;
        if (panel.Pending is { } pending) pending.Broken = true;
        _strip.Invalidate();
    }

    private void ClosePanels()
    {
        foreach (var panel in _sitePanels)
        {
            EndTurn(panel);
            panel.Server?.Dispose();
            try { if (panel.ConfigPath is { } file) File.WriteAllText(file, "{\"mcpServers\":{}}"); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>The page a message sent now is about. Null when the chat is on a site whose switch is off: text only.</summary>
    private SiteTurn? CaptureTurn() =>
        IsSite(_current) && SiteOriginOf(_current) is { } origin && (AiFree || SiteAllowed(origin)) && _current.View is { } view ? new SiteTurn(_current, view, origin) { Free = AiFree } : null;

    /// <summary>A page with a turn under way neither sleeps nor is let go.</summary>
    private bool HasTurn(CentralTab tab) => _sitePanels.Any(p => p.Turn is { Broken: false } turn && ReferenceEquals(turn.Tab, tab));

    private bool Holds(SitePanel panel, SiteTurn turn) =>
        !turn.Broken && ReferenceEquals(Volatile.Read(ref panel.Turn), turn) && _tabs.Contains(turn.Tab) && ReferenceEquals(turn.Tab.View, turn.View)
        && !turn.View.IsDisposed && (turn.Free || SiteOriginOf(turn.Tab) == turn.Origin && SiteAllowed(turn.Origin));

    // ---------------------------------------------------------------- the actions

    private Task<BrowserToolResult> RunSiteToolAsync(SitePanel panel, SiteTurn? turn, string tool, JsonObject args, CancellationToken token)
    {
        var done = new TaskCompletionSource<BrowserToolResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        // Taken as the call arrived, before the queue: a call made under one message never acts under the next.
        if (turn is null)
            return Task.FromResult(BrowserToolResult.Fail("Sem acesso à página: a chave \"IA pode controlar\" estava desligada neste site quando a mensagem foi enviada, ou a resposta já terminou. Peça ao usuário para ligar a chave e enviar de novo."));
        if (IsDisposed || !IsHandleCreated) return Task.FromResult(BrowserToolResult.Fail("A Central foi fechada."));
        BeginInvoke(async () =>
        {
            var gone = BrowserToolResult.Fail("O acesso à página terminou: a aba foi fechada, mudou de site, ou o usuário desligou a chave. Nada mais foi feito. Peça uma nova mensagem.");
            // Input only reaches a page that is on screen, and the user watches what is filled in: asked again at each step.
            var input = tool is "browser_click" or "browser_type" or "browser_key" or "browser_screenshot" or "browser_open" or "browser_back";
            bool Seen() => ReferenceEquals(_current, turn.Tab) && Visible && WindowState != FormWindowState.Minimized;
            bool Granted() => !token.IsCancellationRequested && !IsDisposed && Holds(panel, turn) && (!input || Seen());
            _aiBusy++;
            _aiAction = ActionLabel(tool);
            _aiTab = turn.Tab;
            _strip.Invalidate();
            try
            {
                if (Holds(panel, turn) && input && !Seen())
                { done.TrySetResult(BrowserToolResult.Fail("A aba desta mensagem não está na frente. Nada foi feito. Peça ao usuário para voltar a ela.")); return; }
                if (!Granted()) { done.TrySetResult(gone); return; }
                if (_confirming) { done.TrySetResult(BrowserToolResult.Fail("Aguardando o usuário responder uma pergunta no QuotaDesk. Tente de novo depois.")); return; }
                Wake(turn.Tab);
                var result = turn.Free ? await FreeToolAsync(turn.View.CoreWebView2, tool, args, token, Granted, gone, askToOpen: true) : await SiteToolAsync(turn.View.CoreWebView2, tool, args, token, Granted, gone);
                done.TrySetResult(Granted() ? result : gone);
            }
            catch (Exception ex) when (ex is COMException or InvalidOperationException or ArgumentException or JsonException or ObjectDisposedException or OperationCanceledException)
            {
                done.TrySetResult(BrowserToolResult.Fail("Falha no navegador: " + ex.Message));
            }
            finally
            {
                if (--_aiBusy == 0) { _aiAction = null; _aiTab = null; }
                if (!IsDisposed) _strip.Invalidate();
            }
        });
        return done.Task;
    }

    private const string LeftToUser = "Este controle fica para o usuário: a IA preenche, mas não gera, envia, compra, publica, salva nem apaga. Nada foi clicado. Deixe tudo preenchido e diga em qual botão ele deve clicar.";

    private async Task<BrowserToolResult> SiteToolAsync(CoreWebView2 core, string tool, JsonObject args, CancellationToken token, Func<bool> granted, BrowserToolResult gone)
    {
        switch (tool)
        {
            case "browser_read" or "browser_scroll" or "browser_screenshot":
                return await PageToolAsync(core, tool, args, token, granted, gone);
            case "browser_click":
                return await GuardedClickAsync(core, Arg(args, "ref"), token, granted, gone);
            case "browser_type":
            {
                if (BoolArg(args, "submit", false)) return BrowserToolResult.Fail(LeftToUser);
                var (reference, text, replace) = (JsonSerializer.Serialize(Arg(args, "ref")), Arg(args, "text"), BoolArg(args, "replace", true));
                if (await SiteProblemAsync(core, FieldScript.Replace("%REF%", reference)) is { } refused) return refused;
                if (!granted()) return gone;
                var focus = await ScriptAsync(core, FocusScript.Replace("%REF%", reference).Replace("%REPLACE%", replace ? "true" : "false"));
                if (focus is null) return BrowserToolResult.Fail("Não foi possível achar o campo.");
                using (var doc = JsonDocument.Parse(focus))
                    if (doc.RootElement.TryGetProperty("error", out var error)) return BrowserToolResult.Fail(Problem(error.GetString()));
                // Focus handlers of the page may have moved the focus: what is typed goes to this field or nowhere.
                if (await SiteProblemAsync(core, HasFocusScript.Replace("%REF%", reference)) is { } moved) return moved;
                if (!granted()) return gone;
                if (text.Length > 0) await core.CallDevToolsProtocolMethodAsync("Input.insertText", JsonSerializer.Serialize(new { text }));
                else if (replace && !await KeyAsync(core, "Backspace", granted)) return gone;
                return Describe(core, $"Digitou {text.Length} caractere(s).");
            }
            case "browser_key":
            {
                var key = Arg(args, "key");
                if (key is not ("Escape" or "ArrowUp" or "ArrowDown" or "ArrowLeft" or "ArrowRight" or "PageUp" or "PageDown" or "Home" or "End"))
                    return BrowserToolResult.Fail("Tecla não permitida aqui: Enter, Espaço e atalhos podem enviar ou gerar. " + LeftToUser);
                if (!granted()) return gone;
                if (!await KeyAsync(core, key, granted)) return gone;
                await SettleAsync(core, token);
                return Describe(core, "Tecla " + key + ".");
            }
        }
        return BrowserToolResult.Fail("Ferramenta não disponível neste chat.");
    }

    private static async Task<BrowserToolResult?> SiteProblemAsync(CoreWebView2 core, string script)
    {
        if (await ScriptAsync(core, script) is not { } json) return BrowserToolResult.Fail("Não foi possível conferir este elemento; nada foi feito.");
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("error", out var error)) return null;
        var code = error.GetString();
        return BrowserToolResult.Fail(code switch { "left" => LeftToUser, "private" => "Campo de senha, código ou pagamento: só o usuário preenche. Nada foi digitado.", _ => Problem(code) });
    }

    /// <summary>
    /// A real click that only lands on the very element that passed the check: a listener in front of the page's own
    /// checks the target and its label again at every step of the gesture and swallows it when anything changed.
    /// </summary>
    private async Task<BrowserToolResult> GuardedClickAsync(CoreWebView2 core, string reference, CancellationToken token, Func<bool> granted, BrowserToolResult gone, bool free = false)
    {
        var json = await ScriptAsync(core, (free ? GuardFree : GuardScript).Replace("%REF%", JsonSerializer.Serialize(reference)));
        if (json is null) return BrowserToolResult.Fail("Não foi possível conferir este elemento; nada foi clicado.");
        using var doc = JsonDocument.Parse(json);
        var r = doc.RootElement;
        if (r.TryGetProperty("error", out var error)) return BrowserToolResult.Fail(error.GetString() == "left" ? LeftToUser : Problem(error.GetString()));
        var clicked = await MouseClickAsync(core, r.GetProperty("x").GetDouble(), r.GetProperty("y").GetDouble(), granted);
        var blocked = await ScriptAsync(core, "(() => { const g = window.__qdGuard; if (!g) return window.__qdDoc ? 'missed' : ''; g.off(); return g.blocked ? 'blocked' : g.clicked ? '' : g.seen ? 'half' : 'missed'; })()");
        if (!clicked) return gone;
        if (blocked == "blocked") return BrowserToolResult.Fail("A página mudou no meio do clique; o gesto foi cancelado. Leia a página de novo.");
        if (blocked == "missed") return BrowserToolResult.Fail("O clique não chegou ao elemento conferido. Leia a página de novo.");
        await SettleAsync(core, token);
        if (blocked == "half") return Describe(core, "Pressionou, mas a página não confirmou o clique (um menu pode ter aberto). Leia a página para conferir.");
        return Describe(core, "Clicou.");
    }

    // ---------------------------------------------------------------- page scripts (fixed; only the reference goes in)

    /// <summary>
    /// What the AI may press. The default is no: only choices (tabs, options, menus, switches, selectors), plain same-site
    /// links and buttons whose whole name is a known harmless one. Any word of generating, sending, buying or publishing,
    /// in the text, the accessible name, the title or an icon's name, refuses whatever the control is.
    /// </summary>
    private const string RulesBase = """
          const plain = t => (t || '').normalize('NFD').replace(/[̀-ͯ]/g, '').toLowerCase().replace(/([a-z])_(?=[a-z])/g, '$1 ').replace(/\s+/g, ' ').trim();
          const VETO = /\b(ger(a|ar|e|ando)|generat(e|ing|or)|regenerat\w*|cri(a|ar|e)|creat(e|ing)|compor|compose|produz(a|ir)|produce|render(izar)?|envi(a|ar|e)|send|submit|post(ar)?|public(a|ar)|publique|publish|share|compartilh\w+|compr(a|ar|e)|buy|purchase|pag(a|ar|ue)|pay|checkout|assin(a|ar|e)|subscribe|upgrade|redeem|resgat\w+|order|confirm(a|ar|e)?|apply|aplicar|salv(a|ar|e)|save|exclu(a|ir)|apag(a|ar|ue)|delete|remove(r)?|limpar|clear|start|inici(a|ar|e)|run|execut(a|ar|e)|launch|remix\w*|extend|estender|upscale|retry|refazer|reutilizar|reuse|download|baixar|upload|log ?in|log ?out|sign ?(in|up|out)|entrar|sair|continu(a|ar|e)|next|proximo|avancar|conclu(a|ir)|finish|done|finaliz\w+|arrow (forward|upward|right|up)|play arrow|auto awesome|auto fix\w*|spark|magic\w*|animat(e|ar)|animar|make|go|ok|yes|sim|accept|aceit(a|ar|o)|allow|permitir|autoriz\w+|authorize|transfer\w*|doar|donate|invite|convidar|follow|seguir|like|curtir)\b/;
          const SAFE = /^(close|fechar|cancel|cancelar|dismiss|voltar|back|custom|simple|advanced|sounds?|simples|avancado|personalizado|instrumental|lyrics|letra|letras|styles?|estilos?|more options|mais opcoes|options|opcoes|settings|configuracoes|ajustes|show more|show less|mostrar mais|mostrar menos|ver mais|ver menos|expand|expandir|collapse|recolher|image|imagem|images|imagens|video|videos|audio|ingredients|ingredientes|frames|quadros|landscape|portrait|square|paisagem|retrato|quadrado|16:9|9:16|1:1|4:3|3:4|x[1-4]|[1-4]x)$/;
          const ROLES = /^(tab|option|radio|checkbox|switch|combobox|menuitem|menuitemradio|menuitemcheckbox|textbox|searchbox|spinbutton|slider|treeitem)$/;
          const byIds = (n, a) => (n.getAttribute(a) || '').split(/\s+/).filter(Boolean).map(i => document.getElementById(i)?.textContent || '').join(' ');
          const texts = n => {
            const own = m => [m.getAttribute('aria-label'), byIds(m, 'aria-labelledby'), byIds(m, 'aria-describedby'), m.getAttribute('title'), m.getAttribute('alt'), m.getAttribute('data-testid'), m.getAttribute('data-icon')];
            const inner = [...n.querySelectorAll('[aria-label],[title],[alt],svg,i,[data-icon],[data-testid]')].slice(0, 60).flatMap(m => [...own(m), m.tagName === 'svg' ? m.querySelector('title')?.textContent : '', m.getAttribute('data-lucide')]);
            return [...own(n), n.tagName === 'INPUT' && /^(submit|button|reset|image)$/.test(n.type) ? n.value : '', n.textContent, ...inner].map(plain).filter(Boolean);
          };
          const ACT = 'a,button,input,textarea,select,summary,label,[role],[onclick],[contenteditable]:not([contenteditable="false"])';
          const PRESS = 'a[href],button,summary,[role=button],[role=link],[role=menuitem],[onclick],input[type=submit],input[type=image],input[type=button]';
        """;

    private const string Rules = RulesBase + """
          const blocked = n => {
            const tag = n.tagName, role = n.getAttribute('role') || '', type = (n.getAttribute('type') || (tag === 'BUTTON' ? 'submit' : '')).toLowerCase();
            if (tag.includes('-') || n.shadowRoot || /^(IFRAME|FRAME|OBJECT|EMBED|CANVAS)$/.test(tag)) return true;
            if (n.disabled) return true;
            const form = n.form || n.closest('form');
            if ((tag === 'BUTTON' && (type === 'submit' || type === 'reset') && form) || (tag === 'INPUT' && /^(submit|image|reset|file)$/.test(type))) return true;
            const field = tag === 'TEXTAREA' || tag === 'SELECT' || n.isContentEditable || (tag === 'INPUT' && !/^(button|checkbox|radio)$/.test(type)) || /^(textbox|searchbox|spinbutton)$/.test(role);
            if (field) return false;
            const all = texts(n);
            if (!all.length && !(tag === 'INPUT' && (type === 'checkbox' || type === 'radio'))) return true;
            if (all.some(t => VETO.test(t))) return true;
            if (tag === 'INPUT' && (type === 'checkbox' || type === 'radio')) return [...(n.labels || [])].some(l => texts(l).some(t => VETO.test(t)));
            for (let p = n.parentElement; p; p = p.parentElement) if (p.matches(PRESS) && texts(p).some(t => VETO.test(t))) return true;
            if (tag === 'A' && n.hasAttribute('href')) {
              if (!/^https?:$/.test(n.protocol) || n.origin !== location.origin || n.hasAttribute('download') || (n.target && n.target !== '_self')) return true;
              let path = n.pathname + ' ' + n.search + ' ' + n.hash; try { path = decodeURIComponent(path); } catch (e) { }
              if (VETO.test(plain(path.replace(/[^\p{L}\p{N}]+/gu, ' ')))) return true;
              return role !== '' && role !== 'link' && !ROLES.test(role);
            }
            if (tag === 'SUMMARY') return false;
            if (ROLES.test(role)) return false;
            if (tag === 'BUTTON' || role === 'button') {
              if (/^(true|menu|listbox|tree|grid)$/.test(n.getAttribute('aria-haspopup') || '')) return false;
              if (['aria-expanded', 'aria-pressed', 'aria-selected', 'aria-checked'].some(a => n.hasAttribute(a))) return false;
              return !SAFE.test(plain(n.getAttribute('aria-label') || n.innerText));
            }
            return true;
          };
        """;

    /// <summary>Free control's click: the same gesture watch, with the few limits that remain.</summary>
    private static readonly string GuardFree = GuardScript.Replace(Rules, RulesBase + RulesFree)
        .Replace("if (t.shadowRoot || t.tagName.includes('-') || /^(IFRAME", "if (/^(IFRAME")
        .Replace("return t === el || c === el ||", "return t === el || c === el || [...(el.labels || [])].some(l => l.contains(t)) ||");

    private const string FieldScript = "(() => {" + FindElement + """
          const q = /senha|password|passwd|card|cart[aã]o|cvv|cvc|cpf|cnpj|pix|iban|c[oó]digo de|one[-_ ]?time/i;
          const type = (el.type || '').toLowerCase(), ac = (el.getAttribute('autocomplete') || '').toLowerCase();
          if (el.tagName.includes('-') || el.shadowRoot || el.tagName === 'IFRAME') return JSON.stringify({ error: 'not_editable' });
          const labels = el.labels ? [...el.labels].map(l => l.innerText).join(' ') : '';
          const by = (el.getAttribute('aria-labelledby') || '').split(/\s+/).filter(Boolean).map(i => document.getElementById(i)?.innerText || '').join(' ');
          const t = [el.name, el.id, el.getAttribute('aria-label'), by, el.getAttribute('placeholder'), labels].join(' ');
          if (type === 'password' || /(^|\s)cc-|one-time-code|(current|new)-password/.test(ac) || q.test(t) || /(^|[^a-z])(otp|2fa|mfa)/i.test(t)) return JSON.stringify({ error: 'private' });
          return JSON.stringify({ ok: true });
        })()
        """;

    private const string HasFocusScript = "(() => {" + FindElement + """
          const f = document.activeElement;
          return JSON.stringify(f && (f === el || (el.isContentEditable && el.contains(f))) ? { ok: true } : { error: 'focus_lost' });
        })()
        """;

    private const string GuardScript = "(() => {" + FindElement + Rules + """
          if (blocked(el)) return JSON.stringify({ error: 'left' });
          el.scrollIntoView({ block: 'center', inline: 'center', behavior: 'instant' });
          const r = el.getBoundingClientRect(), x = r.left + r.width / 2, y = r.top + r.height / 2;
          // The control that would really get the press: the same one, never a button inside or over it.
          const within = t => { if (!t || !t.closest) return false; if (t.shadowRoot || t.tagName.includes('-') || /^(IFRAME|FRAME|OBJECT|EMBED)$/.test(t.tagName)) return false; const c = t.closest(ACT); return t === el || c === el || (el.contains(t) && !(c && c !== el && el.contains(c) && blocked(c))); };
          if (!within(document.elementFromPoint(x, y))) return JSON.stringify({ error: 'covered' });
          if (window.__qdGuard) window.__qdGuard.off();
          const types = ['pointerdown', 'mousedown', 'pointerup', 'mouseup', 'click'];
          const was = texts(el).join('|'), g = { blocked: false, seen: false, clicked: false };
          const check = e => {
            g.seen = true;
            const t = e.composedPath ? e.composedPath()[0] : e.target;
            // Going down, it must be the same control with the same texts. Going up, a menu that opened may lie over it:
            // then only another control the AI may not press is refused.
            const c = t && t.closest ? t.closest(ACT) : null, down = /down$/.test(e.type);
            if (g.blocked || blocked(el) || (down ? !within(t) || texts(el).join('|') !== was : !!c && c !== el && blocked(c))) {
              g.blocked = true; e.preventDefault(); e.stopImmediatePropagation();
            } else if (e.type === 'click' && within(t)) g.clicked = true;
          };
          g.off = () => { for (const n of types) window.removeEventListener(n, check, true); window.__qdGuard = null; };
          for (const n of types) window.addEventListener(n, check, true);
          setTimeout(() => { if (window.__qdGuard === g) g.off(); }, 4000);
          window.__qdGuard = g;
          return JSON.stringify({ x, y });
        })()
        """;

    /// <summary>For the classic chats on the Navegador: the same rules on the creative sites, the final actions everywhere.</summary>
    private const string FinalScript = "(() => {" + FindElement + Rules + """
          const b = el.closest(PRESS) || el;
          const HARD = /\b(gerar|generate|criar|create|comprar|buy|purchase|pagar|pay|publicar|publish)\b/;
          return JSON.stringify((%STRICT% ? blocked(el) : texts(b).some(t => HARD.test(t))) ? { error: 'left' } : { ok: true });
        })()
        """;
}
