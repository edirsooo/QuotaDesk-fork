using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace AIUsageMonitor;

/// <summary>
/// The "Navegador" tab: a browser of its own (separate sign-in store, no access to the sites signed in on
/// the other tabs) that the Central's Claude and Codex can drive while "IA" is switched on, with the user watching.
/// </summary>
internal sealed partial class CentralForm
{
    public const string BrowserId = "navegador";
    private Task<CoreWebView2Environment>? _browserEnvironment;
    private CentralBrowserServer? _bridge;
    private int _aiBusy;
    private string? _aiAction;
    private bool _confirming;

    /// <summary>
    /// Test hook: when set, answers the sensitive-submit question instead of the native dialog; receives the
    /// site and returns true for "Sim". Never set in normal use.
    /// </summary>
    internal static Func<string, bool>? ConfirmSensitiveHook;

    /// <summary>A test serves its page from this folder under https://teste.quotadesk/ (never set in normal use).</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal string? BrowserTestFolder { get; set; }

    internal bool AiBrowserOn => _bridge is not null;
    /// <summary>What the agent is doing in the browser right now (null when it is not acting).</summary>
    internal string? AiAction => _aiAction;
    internal string? AiActionHere => ReferenceEquals(_aiTab, _current) ? _aiAction : null;

    private string BrowserProfile => _profile is { } p
        ? Path.Combine(Path.GetDirectoryName(Path.GetFullPath(p)) ?? p, "navegador-ia")
        : Path.Combine(ClaudeIntegration.DataDirectory, "central-navegador-ia");

    private Task<CoreWebView2Environment> BrowserEnvironmentAsync()
    {
        // A failed start is not kept: the next attempt creates the environment again.
        if (_browserEnvironment is { IsFaulted: true } or { IsCanceled: true }) _browserEnvironment = null;
        return _browserEnvironment ??= CoreWebView2Environment.CreateAsync(null, BrowserProfile,
            _browserArguments is null ? null : new CoreWebView2EnvironmentOptions(_browserArguments));
    }

    private void SetUpBrowser()
    {
        BrowserBridge.SiteFree = AiFree;
        FormClosed += (_, _) => { ClosePanels(); SetAiBrowser(false); };
        SetUpFloat();
    }

    internal void OpenBrowserTab()
    {
        var tab = BrowserTab() ?? AddBrowserTab();
        Select(tab);
    }

    /// <summary>The button: Google's first page, ready to type. The page that was there stays one step behind (←), and
    /// clicking the tab itself returns to it as it is. An AI that may be using the page is never interrupted.</summary>
    internal void BrowserHome()
    {
        var open = BrowserTab();
        OpenBrowserTab();
        if (open is not null && !BrowserInUse(open) && open.View?.CoreWebView2 is { } core)
        {
            try { core.Navigate(BrowserStart); }
            catch (Exception ex) when (ex is COMException or InvalidOperationException) { }
        }
        if (_current.View is { IsDisposed: false } view) view.Focus();
    }

    internal bool BrowserInUse(CentralTab tab) =>
        _sitePanels.Any(p => p.Turn is { } turn && ReferenceEquals(turn.Tab, tab)) || AiBrowserOn && AllPages.Any(t => t.Chat is { Busy: true });

    private string BrowserStart => BrowserTestFolder is not null ? "about:blank" : HomeUrl;

    private CentralTab? BrowserTab() => _tabs.FirstOrDefault(t => t.Id == BrowserId);

    private CentralTab AddBrowserTab()
    {
        var tab = new CentralTab
        {
            // Google's first page, never an empty black page.
            Id = BrowserId, Title = "Navegador", Url = BrowserStart,
            Address = "", Closable = true, Accent = Theme.Green
        };
        // Right after the chats: not at the end, behind the creative sites opened later.
        var after = _tabs.FindLastIndex(t => t.IsHabblaud || FixedTabs.Any(f => f.Id == t.Id));
        _tabs.Insert(after < 0 ? _tabs.Count : after + 1, tab);
        _strip.Arrange();
        return tab;
    }

    /// <summary>Where a new browser page starts.</summary>
    internal const string HomeUrl = "https://www.google.com/";

    internal static bool AllowedUrl(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" && !uri.IsUnc && uri.Host.Length > 0;

    private void ConfigureBrowser(CentralTab tab, CoreWebView2 core)
    {
        core.Settings.IsWebMessageEnabled = false;
        core.Settings.AreHostObjectsAllowed = false;
        core.Settings.IsGeneralAutofillEnabled = false;
        core.Settings.IsPasswordAutosaveEnabled = false;
        if (BrowserTestFolder is { } test) core.SetVirtualHostNameToFolderMapping("teste.quotadesk", test, CoreWebView2HostResourceAccessKind.Allow);
        // Only web pages: no file://, no javascript:, no other app opened by a link.
        core.NavigationStarting += (_, e) =>
        {
            if (e.Uri == "about:blank" || AllowedUrl(e.Uri)) { tab.Loading = true; _strip.Invalidate(); return; }
            e.Cancel = true;
        };
        core.FrameNavigationStarting += (_, e) => { if (e.Uri != "about:blank" && !e.Uri.StartsWith("about:", StringComparison.Ordinal) && !AllowedUrl(e.Uri)) e.Cancel = true; };
        core.LaunchingExternalUriScheme += (_, e) => e.Cancel = true;
        core.DownloadStarting += (_, e) => e.Cancel = true;
        // A link that wants a new window opens here, in the same tab.
        core.NewWindowRequested += (_, e) => { e.Handled = true; if (AllowedUrl(e.Uri)) core.Navigate(e.Uri); };
        core.SourceChanged += (_, _) =>
        {
            tab.Address = core.Source == "about:blank" ? "" : core.Source;
            if (AllowedUrl(core.Source) && BrowserTestFolder is null) _settings.BrowserUrl = core.Source;   // saved with the window
            if (ReferenceEquals(_current, tab)) _strip.ShowAddress();
            SiteMoved(tab);
        };
        core.HistoryChanged += (_, _) => { tab.CanBack = core.CanGoBack; tab.CanForward = core.CanGoForward; _strip.Invalidate(); };
        core.NavigationCompleted += (_, _) => { tab.Loading = false; _strip.Invalidate(); };
        core.DocumentTitleChanged += (_, _) =>
        {
            tab.Title = core.DocumentTitle is { Length: > 0 } title && title != "about:blank" ? "Navegador · " + title : "Navegador";
            _strip.Invalidate();
        };
        core.WindowCloseRequested += (_, _) => core.Navigate(HomeUrl);
    }

    // ---------------------------------------------------------------- the switch

    internal void ToggleAiBrowser()
    {
        SetAiBrowser(!AiBrowserOn);
        _settings.AiBrowser = AiBrowserOn;
        if (!_settings.Volatile) _settings.Save();
    }

    internal void SetAiBrowser(bool on, bool addTab = true)
    {
        if (on == AiBrowserOn) return;
        if (!on)
        {
            var old = _bridge;
            _bridge = null;
            BrowserBridge.Set(null);
            old?.Dispose();
            try { File.WriteAllText(ClaudeConfigPath, "{\"mcpServers\":{}}"); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        else
        {
            var server = new CentralBrowserServer(RunToolAsync);
            try
            {
                server.Start();
                Directory.CreateDirectory(Path.GetDirectoryName(ClaudeConfigPath)!);
                var config = new JsonObject
                {
                    ["mcpServers"] = new JsonObject
                    {
                        [BrowserBridge.ServerName] = new JsonObject
                        {
                            ["type"] = "http", ["url"] = server.Url,
                            ["headers"] = new JsonObject { ["Authorization"] = "Bearer " + server.Token }
                        }
                    }
                };
                File.WriteAllText(ClaudeConfigPath, config.ToJsonString());
            }
            catch (Exception ex) when (ex is System.Net.Sockets.SocketException or IOException or UnauthorizedAccessException)
            {
                server.Dispose();
                MessageBox.Show(this, "Não foi possível ligar o navegador para a IA: " + ex.Message, "QuotaDesk", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            _bridge = server;
            BrowserBridge.Set(new BrowserBridge.Grant(server.Url, server.Token, ClaudeConfigPath));
            if (addTab && BrowserTab() is null) AddBrowserTab();
        }
        _strip.Arrange();
        _strip.Invalidate();
    }

    private string ClaudeConfigPath => BrowserProfile + "-mcp.json";

    // ---------------------------------------------------------------- the actions

    /// <summary>Runs one tool call on the window's thread and reports it in the address row while it lasts.</summary>
    private Task<BrowserToolResult> RunToolAsync(string tool, JsonObject args, CancellationToken token)
    {
        var done = new TaskCompletionSource<BrowserToolResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (IsDisposed || !IsHandleCreated) { done.SetResult(BrowserToolResult.Fail("A Central foi fechada.")); return done.Task; }
        // The grant is taken when the call arrives, not when the UI gets to it, and is tied to the call's token:
        // a call queued before the switch went off (or on again) never acts.
        var grant = Volatile.Read(ref _bridge);
        bool Granted() => !token.IsCancellationRequested && grant is not null && ReferenceEquals(Volatile.Read(ref _bridge), grant);
        BeginInvoke(async () =>
        {
            _aiBusy++;
            _aiAction = ActionLabel(tool);
            _aiTab = BrowserTab();
            _strip.Invalidate();
            try
            {
                var off = BrowserToolResult.Fail("O usuário desligou o controle do navegador pela IA.");
                if (!Granted()) { done.TrySetResult(off); return; }
                // While the user is answering a confirmation, no other call acts on the page.
                if (_confirming) { done.TrySetResult(BrowserToolResult.Fail("Aguardando o usuário responder uma confirmação no QuotaDesk. Tente de novo depois.")); return; }
                var result = await ToolAsync(tool, args, token, Granted);
                // The same grant is checked once more before anything is handed back: revoked mid-call → "desligou", no data.
                done.TrySetResult(Granted() ? result : off);
            }
            catch (Exception ex) when (ex is COMException or InvalidOperationException or ArgumentException or JsonException or ObjectDisposedException or TaskCanceledException)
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

    private static string ActionLabel(string tool) => tool switch
    {
        "browser_open" => "abrindo página", "browser_read" => "lendo a página", "browser_click" => "clicando",
        "browser_type" => "digitando", "browser_key" => "apertando tecla", "browser_scroll" => "rolando",
        "browser_back" => "voltando", "browser_screenshot" => "tirando print", _ => "agindo"
    };

    private async Task<CoreWebView2> BrowserCoreAsync()
    {
        var tab = BrowserTab() ?? AddBrowserTab();
        if (tab.View is null) await CreateViewAsync(tab, navigate: false);
        if (tab.View?.CoreWebView2 is not { } core) throw new InvalidOperationException("o navegador não abriu");
        // The user sees what the agent does: the tab comes to the front while the Central is on screen.
        if (Visible && WindowState != FormWindowState.Minimized && !ReferenceEquals(_current, tab)) Select(tab);
        Wake(tab);
        return core;
    }

    private static string Arg(JsonObject args, string name) => args[name] is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";
    private static int IntArg(JsonObject args, string name, int fallback) =>
        args[name] is JsonValue v && (v.TryGetValue<int>(out var i) || (v.TryGetValue<double>(out var d) && (i = (int)d) == i)) ? i : fallback;
    private static bool BoolArg(JsonObject args, string name, bool fallback) => args[name] is JsonValue v && v.TryGetValue<bool>(out var b) ? b : fallback;

    /// <summary>
    /// One tool call. <paramref name="granted"/> is asked again right before every action that changes the page (open,
    /// back, click steps, focus, type, key, submit, scroll): switching the AI's control off, or the call being cancelled,
    /// stops a call already under way.
    /// </summary>
    private async Task<BrowserToolResult> ToolAsync(string tool, JsonObject args, CancellationToken token, Func<bool> granted)
    {
        var off = BrowserToolResult.Fail("O usuário desligou o controle do navegador pela IA.");
        var core = await BrowserCoreAsync();
        if (!granted()) return off;
        if (tool != "browser_open")
        {
            // The switch is per site: opening a page shows it to the user; reading or acting needs the site on.
            if (AiFree) return await FreeToolAsync(core, tool, args, token, granted, off, askToOpen: false);
            var origin = OriginOf(core.Source);
            if (!SiteAllowed(origin)) return BrowserToolResult.Fail("A chave \"IA pode controlar\" está desligada neste site. Peça ao usuário para ligá-la ao lado do endereço, na aba Navegador.");
            var before = granted;
            granted = () => before() && SiteAllowed(origin) && (tool is "browser_click" or "browser_type" or "browser_key" or "browser_back" || OriginOf(core.Source) == origin);
            if (tool is "browser_click" && await SiteProblemAsync(core, FinalScript.Replace("%REF%", JsonSerializer.Serialize(Arg(args, "ref"))).Replace("%STRICT%", IsCreativeUrl(core.Source) ? "true" : "false")) is { } final) return final;
            // On the creative sites Enter and Space can generate: there the classic chats fill in too, and the user sends.
            if (IsCreativeUrl(core.Source) && (tool is "browser_type" && BoolArg(args, "submit", false) || tool is "browser_key" && Arg(args, "key") is "Enter" or "Space")) return BrowserToolResult.Fail(LeftToUser);
        }
        return await PageToolAsync(core, tool, args, token, granted, off);
    }

    private async Task<BrowserToolResult> PageToolAsync(CoreWebView2 core, string tool, JsonObject args, CancellationToken token, Func<bool> granted, BrowserToolResult off)
    {
        switch (tool)
        {
            case "browser_open":
            {
                var url = Arg(args, "url").Trim();
                if (!AllowedUrl(url)) return BrowserToolResult.Fail("Só endereços http:// ou https:// podem ser abertos.");
                if (!granted()) return off;
                var ok = await NavigateAndWaitAsync(core, () => core.Navigate(url), token);
                return Describe(core, ok ? "Página aberta." : "A página não terminou de carregar (ou foi bloqueada).", !ok && core.Source == "about:blank");
            }
            case "browser_back":
            {
                if (!core.CanGoBack) return BrowserToolResult.Fail("Não há página anterior.");
                if (!granted()) return off;
                await NavigateAndWaitAsync(core, core.GoBack, token);
                return Describe(core, "Voltou.");
            }
            case "browser_read":
            {
                var max = Math.Clamp(IntArg(args, "maxChars", 6000), 200, 40000);
                // The same grant is checked before reading and again before the text is handed back:
                // access revoked while the page was being read returns nothing of it.
                if (!granted()) return off;
                var json = await ScriptAsync(core, ReadScript.Replace("%MAX%", max.ToString(System.Globalization.CultureInfo.InvariantCulture)));
                if (!granted()) return off;
                if (json is null) return BrowserToolResult.Fail("Não foi possível ler esta página.");
                using var doc = JsonDocument.Parse(json);
                var r = doc.RootElement;
                var text = new System.Text.StringBuilder();
                text.AppendLine($"URL: {r.GetProperty("url").GetString()}");
                text.AppendLine($"Título: {r.GetProperty("title").GetString()}");
                text.AppendLine($"Rolagem: {r.GetProperty("scrollY").GetInt32()} de {r.GetProperty("height").GetInt32()} px (janela de {r.GetProperty("viewport").GetInt32()} px)");
                text.AppendLine();
                text.AppendLine("Elementos ([ref] tipo \"nome\"):");
                foreach (var line in r.GetProperty("elements").EnumerateArray()) text.AppendLine(line.GetString());
                text.AppendLine();
                text.AppendLine("Texto da página:");
                text.Append(r.GetProperty("text").GetString());
                if (r.GetProperty("truncated").GetBoolean()) text.Append("\n[… texto cortado; use maxChars maior ou role a página]");
                return new BrowserToolResult(text.ToString());
            }
            case "browser_click":
            {
                // A click that sends a form with passwords, card or CPF asks the user first.
                if (await ConfirmSubmitAsync(core, Arg(args, "ref"), "click", granted, off) is { } refused) return refused;
                // On the creative sites the gesture itself is watched too, as in the site chat.
                if (IsCreativeUrl(core.Source)) return await GuardedClickAsync(core, Arg(args, "ref"), token, granted, off);
                var spot = await LocateAsync(core, Arg(args, "ref"));
                if (spot.Error is { } problem) return BrowserToolResult.Fail(problem);
                if (!granted()) return off;
                if (!await MouseClickAsync(core, spot.X, spot.Y, granted)) return off;
                await SettleAsync(core, token);
                return Describe(core, "Clicou.");
            }
            case "browser_type":
            {
                var reference = Arg(args, "ref");
                var replace = BoolArg(args, "replace", true);
                var text = Arg(args, "text");
                if (!granted()) return off;
                var focus = await ScriptAsync(core, FocusScript.Replace("%REF%", JsonSerializer.Serialize(reference)).Replace("%REPLACE%", replace ? "true" : "false"));
                if (focus is null) return BrowserToolResult.Fail("Não foi possível achar o campo.");
                using (var doc = JsonDocument.Parse(focus))
                    if (doc.RootElement.TryGetProperty("error", out var error)) return BrowserToolResult.Fail(Problem(error.GetString()));
                if (!granted()) return off;
                if (text.Length > 0) await core.CallDevToolsProtocolMethodAsync("Input.insertText", JsonSerializer.Serialize(new { text }));
                else if (replace && !await KeyAsync(core, "Backspace", granted)) return off;
                if (BoolArg(args, "submit", false))
                {
                    if (await ConfirmSubmitAsync(core, reference, "enter", granted, off, requireFocus: true) is { } refused) return refused;
                    if (!granted()) return off;
                    if (!await KeyAsync(core, "Enter", granted)) return off;
                    await SettleAsync(core, token);
                }
                return Describe(core, $"Digitou {text.Length} caractere(s).");
            }
            case "browser_key":
            {
                var key = Arg(args, "key");
                if (!KeyCodes.ContainsKey(key)) return BrowserToolResult.Fail("Tecla não suportada: " + key);
                // Enter (or Space on a button) on the focused element can send a form too.
                if (key is "Enter" or "Space" && await ConfirmSubmitAsync(core, null, key == "Enter" ? "enter" : "space", granted, off) is { } refused) return refused;
                if (!granted()) return off;
                if (!await KeyAsync(core, key, granted)) return off;
                await SettleAsync(core, token);
                return Describe(core, "Tecla " + key + ".");
            }
            case "browser_scroll":
            {
                var dy = IntArg(args, "deltaY", 600);
                if (!granted()) return off;
                var json = await ScriptAsync(core, ScrollScript.Replace("%REF%", JsonSerializer.Serialize(Arg(args, "ref"))).Replace("%DY%", dy.ToString(System.Globalization.CultureInfo.InvariantCulture)));
                if (json is null) return BrowserToolResult.Fail("Não foi possível rolar.");
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.TryGetProperty("error", out var error)) return BrowserToolResult.Fail(Problem(error.GetString()));
                return new BrowserToolResult($"Rolou de {doc.RootElement.GetProperty("before").GetInt32()} para {doc.RootElement.GetProperty("after").GetInt32()} px.");
            }
            case "browser_screenshot":
            {
                if (!granted()) return off;   // before and after the capture
                var (bytes, type) = await ShotAsync(core);
                if (!granted()) return off;
                return new BrowserToolResult($"Print de {core.Source}", Image: bytes, ImageType: type);
            }
        }
        return BrowserToolResult.Fail("Ferramenta desconhecida.");
    }

    /// <summary>
    /// Native confirmation for sensitive submits: when the action (click, Enter, Space) on this target would
    /// send a form with a password, card, CVV, CPF, PIX or IBAN field, a Yes/No box asks the user. The answer is bound to
    /// the target, the action and the grant: after "Sim" the grant and the same target on the same site are checked again.
    /// Null means go ahead; otherwise the result to hand back (refused, off or stale).
    /// </summary>
    private sealed record SensitiveCheck(bool Sensitive, string Site, string Doc, string Href, string FormSig, string TargetSig, string? Error);

    private async Task<BrowserToolResult?> ConfirmSubmitAsync(CoreWebView2 core, string? reference, string mode, Func<bool> granted, BrowserToolResult off, bool requireFocus = false)
    {
        var script = SensitiveScript
            .Replace("%REF%", JsonSerializer.Serialize(string.IsNullOrEmpty(reference) ? null : reference))
            .Replace("%MODE%", JsonSerializer.Serialize(mode))
            .Replace("%REQUIRE_FOCUS%", requireFocus ? "true" : "false");
        async Task<SensitiveCheck> CheckAsync()
        {
            // A page that cannot be checked counts as sensitive: the user is asked rather than the form sent blind.
            var json = await ScriptAsync(core, script);
            if (json is null) return new(true, Uri.TryCreate(core.Source, UriKind.Absolute, out var u) ? u.Host : core.Source, "", core.Source ?? "", "", "", null);
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            if (r.TryGetProperty("error", out var error)) return new(false, "", "", "", "", "", Problem(error.GetString()));
            string Str(string k) => r.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
            return new(r.GetProperty("sensitive").GetBoolean(), Str("site"), Str("doc"), Str("href"), Str("formSig"), Str("targetSig"), null);
        }
        var first = await CheckAsync();
        if (first.Error is { } problem) return BrowserToolResult.Fail(problem);
        if (!first.Sensitive) return null;
        if (!granted()) return off;
        var site = first.Site.Length > 0 ? first.Site : "esta página";
        var question = $"A IA quer enviar um formulário com dados sensíveis em {site}. Permitir?";
        bool yes;
        _confirming = true;
        try
        {
            yes = ConfirmSensitiveHook is { } hook ? hook(site)
                : (Visible && WindowState != FormWindowState.Minimized
                    ? MessageBox.Show(this, question, "QuotaDesk", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2)
                    : MessageBox.Show(question, "QuotaDesk", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2)) == DialogResult.Yes;
        }
        finally { _confirming = false; }
        if (!yes) return BrowserToolResult.Fail("O usuário recusou o envio do formulário com dados sensíveis. Nada foi enviado; não tente de novo sem o usuário pedir.");
        if (!granted()) return off;
        var again = await CheckAsync();
        if (again.Error is { } changed) return BrowserToolResult.Fail(changed);
        if (!string.Equals(again.Site, first.Site, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(again.Doc, first.Doc, StringComparison.Ordinal) ||
            !string.Equals(again.Href, first.Href, StringComparison.Ordinal) ||
            !string.Equals(again.FormSig, first.FormSig, StringComparison.Ordinal) ||
            !string.Equals(again.TargetSig, first.TargetSig, StringComparison.Ordinal))
            return BrowserToolResult.Fail("A página, o formulário ou o alvo mudou enquanto o usuário respondia. Nada foi enviado; leia a página de novo.");
        return null;
    }

    private static string Problem(string? code) => code switch
    {
        "stale_ref" => "Referência antiga: a página mudou. Leia de novo com browser_read.",
        "covered" => "O elemento está coberto por outro (um aviso ou janela na frente). Leia a página de novo e feche o que estiver na frente.",
        "not_editable" => "Esse elemento não aceita texto.",
        "focus_lost" => "O foco saiu do campo antes do envio; nada foi enviado. Leia a página de novo.",
        _ => code ?? "erro"
    };

    private static BrowserToolResult Describe(CoreWebView2 core, string what, bool error = false) =>
        new($"{what}\nURL: {core.Source}\nTítulo: {core.DocumentTitle}", error);

    private static async Task<string?> ScriptAsync(CoreWebView2 core, string script)
    {
        var raw = await core.ExecuteScriptAsync(script);
        if (string.IsNullOrEmpty(raw) || raw == "null") return null;
        return JsonSerializer.Deserialize<string>(raw);
    }

    private static async Task<bool> NavigateAndWaitAsync(CoreWebView2 core, Action start, CancellationToken token)
    {
        var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Finished(object? s, CoreWebView2NavigationCompletedEventArgs e) => done.TrySetResult(e.IsSuccess);
        core.NavigationCompleted += Finished;
        try
        {
            start();
            var first = await Task.WhenAny(done.Task, Task.Delay(30000, token));
            return first == done.Task && done.Task.Result;
        }
        finally { core.NavigationCompleted -= Finished; }
    }

    /// <summary>After a click or a key: waits for a navigation it started, or a moment for the page to react.</summary>
    private static async Task SettleAsync(CoreWebView2 core, CancellationToken token)
    {
        var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var finished = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Start(object? s, CoreWebView2NavigationStartingEventArgs e) => started.TrySetResult(true);
        void End(object? s, CoreWebView2NavigationCompletedEventArgs e) => finished.TrySetResult(true);
        core.NavigationStarting += Start;
        core.NavigationCompleted += End;
        try
        {
            if (await Task.WhenAny(started.Task, Task.Delay(700, token)) == started.Task)
                await Task.WhenAny(finished.Task, Task.Delay(20000, token));
            else await Task.Delay(150, token);
        }
        finally { core.NavigationStarting -= Start; core.NavigationCompleted -= End; }
    }

    private readonly record struct Spot(double X, double Y, string? Error);

    private static async Task<Spot> LocateAsync(CoreWebView2 core, string reference)
    {
        var json = await ScriptAsync(core, LocateScript.Replace("%REF%", JsonSerializer.Serialize(reference)));
        if (json is null) return new(0, 0, "Não foi possível achar o elemento.");
        using var doc = JsonDocument.Parse(json);
        var r = doc.RootElement;
        if (r.TryGetProperty("error", out var error)) return new(0, 0, Problem(error.GetString()));
        if (r.GetProperty("covered").GetBoolean()) return new(0, 0, Problem("covered"));
        return new(r.GetProperty("x").GetDouble(), r.GetProperty("y").GetDouble(), null);
    }

    /// <summary>
    /// Asks <paramref name="granted"/> before each step that starts something; once the button is down it is
    /// always released, so the page is never left with a pressed mouse. False when the click did not happen.
    /// Revoked between press and release: the gesture is cancelled, not finished. The page first gets a
    /// one-shot blocker for the release and click, then the pointer moves to the corner and is released there, so the
    /// target never receives its click (nor a link, button or form its default action).
    /// </summary>
    private static async Task<bool> MouseClickAsync(CoreWebView2 core, double x, double y, Func<bool> granted)
    {
        if (!granted()) return false;
        await core.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", JsonSerializer.Serialize(new { type = "mouseMoved", x, y }));
        if (!granted()) return false;
        await core.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", JsonSerializer.Serialize(new { type = "mousePressed", x, y, button = "left", clickCount = 1 }));
        if (!granted())
        {
            try { await core.ExecuteScriptAsync(CancelGestureScript); } catch (Exception ex) when (ex is COMException or InvalidOperationException) { }
            await core.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", JsonSerializer.Serialize(new { type = "mouseMoved", x = 0, y = 0, button = "left", buttons = 1 }));
            await core.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", JsonSerializer.Serialize(new { type = "mouseReleased", x = 0, y = 0, button = "left", clickCount = 1 }));
            return false;
        }
        await core.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", JsonSerializer.Serialize(new { type = "mouseReleased", x, y, button = "left", clickCount = 1 }));
        return true;
    }

    private static readonly Dictionary<string, (int Code, string Dom, string? Text)> KeyCodes = new(StringComparer.Ordinal)
    {
        ["Enter"] = (13, "Enter", "\r"), ["Tab"] = (9, "Tab", null), ["Escape"] = (27, "Escape", null), ["Backspace"] = (8, "Backspace", null),
        ["Space"] = (32, "Space", " "), ["ArrowUp"] = (38, "ArrowUp", null), ["ArrowDown"] = (40, "ArrowDown", null),
        ["ArrowLeft"] = (37, "ArrowLeft", null), ["ArrowRight"] = (39, "ArrowRight", null), ["PageUp"] = (33, "PageUp", null),
        ["PageDown"] = (34, "PageDown", null), ["Home"] = (36, "Home", null), ["End"] = (35, "End", null),
    };

    /// <summary>One key press; asks <paramref name="granted"/> first and always sends the key up once the key is down.</summary>
    private static async Task<bool> KeyAsync(CoreWebView2 core, string name, Func<bool> granted)
    {
        if (!granted()) return false;
        var (code, dom, text) = KeyCodes[name];
        var key = name == "Space" ? " " : name;
        var down = text is null
            ? JsonSerializer.Serialize(new { type = "rawKeyDown", key, code = dom, windowsVirtualKeyCode = code, nativeVirtualKeyCode = code })
            : JsonSerializer.Serialize(new { type = "keyDown", key, code = dom, windowsVirtualKeyCode = code, nativeVirtualKeyCode = code, text, unmodifiedText = text });
        await core.CallDevToolsProtocolMethodAsync("Input.dispatchKeyEvent", down);
        // Revoked while the key is down: the key-up still goes (no stuck key) but its default action, like
        // Space pressing a button, is blocked first.
        var revoked = !granted();
        if (revoked) try { await core.ExecuteScriptAsync(CancelGestureScript); } catch (Exception ex) when (ex is COMException or InvalidOperationException) { }
        await core.CallDevToolsProtocolMethodAsync("Input.dispatchKeyEvent", JsonSerializer.Serialize(new { type = "keyUp", key, code = dom, windowsVirtualKeyCode = code, nativeVirtualKeyCode = code }));
        return !revoked;
    }

    /// <summary>The visible part of the page; wide pages are reduced to 1280 px and sent as JPEG to stay small.</summary>
    private static async Task<(byte[], string)> ShotAsync(CoreWebView2 core)
    {
        using var png = new MemoryStream();
        await core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, png);
        // decoding, reducing and the JPEG run away from the window's thread (the same picture, byte for byte).
        return (await Task.Run(() => ShrinkToJpeg(png)), "image/jpeg");
    }

    /// <summary>A PNG as the JPEG the agent gets: at most 1280 px wide, quality 82.</summary>
    internal static byte[] ShrinkToJpeg(Stream png)
    {
        png.Position = 0;
        using var source = Image.FromStream(png);
        var scale = Math.Min(1.0, 1280.0 / source.Width);
        using var small = new Bitmap(Math.Max(1, (int)(source.Width * scale)), Math.Max(1, (int)(source.Height * scale)));
        using (var g = Graphics.FromImage(small))
        {
            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
            g.DrawImage(source, 0, 0, small.Width, small.Height);
        }
        var jpeg = ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid);
        using var quality = new EncoderParameters(1);
        quality.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 82L);
        using var output = new MemoryStream();
        small.Save(output, jpeg, quality);
        return output.ToArray();
    }

    // ---------------------------------------------------------------- page scripts (fixed; only serialized values go in)

    private const string ReadScript = """
        (() => {
          const max = %MAX%;
          if (!window.__qdDoc) window.__qdDoc = Math.random().toString(36).slice(2, 8);
          const doc = window.__qdDoc;
          let n = window.__qdN || 0;
          const sel = 'a[href],button,input,textarea,select,summary,[role=button],[role=link],[role=checkbox],[role=radio],[role=tab],[role=menuitem],[role=option],[role=switch],[role=textbox],[role=combobox],[role=searchbox],[role=spinbutton],[contenteditable=""],[contenteditable=true],[onclick]';
          // Editable subtrees: nothing inside a field is listed except real inputs, and no listed name is
          // taken from text that contains a field, so what was typed never reaches the list.
          const editable = 'textarea,select,[contenteditable]:not([contenteditable="false"]),[role=textbox],[role=combobox],[role=searchbox],[role=spinbutton]';
          const shown = el => { const r = el.getBoundingClientRect(); if (r.width < 1 || r.height < 1) return false; const s = getComputedStyle(el); return s.visibility !== 'hidden' && s.display !== 'none'; };
          const out = [];
          for (const el of document.querySelectorAll(sel)) {
            if (el.type === 'hidden' || el.disabled || !shown(el)) continue;
            const inField = el.parentElement && el.parentElement.closest(editable);
            if (inField && !/^(INPUT|TEXTAREA|SELECT)$/.test(el.tagName)) continue;
            let ref = el.getAttribute('data-qd-ref');
            if (!ref || !ref.startsWith(doc + ':')) { ref = doc + ':e' + (++n); el.setAttribute('data-qd-ref', ref); }
            const tag = el.tagName.toLowerCase();
            // A submit/button/reset/image input is a button: its visible name is its value, not a typed text.
            const buttonInput = tag === 'input' && /^(submit|button|reset|image)$/.test(el.type);
            const kind = el.getAttribute('role') || (tag === 'a' ? 'link' : buttonInput ? 'botao:' + el.type : tag === 'input' ? 'campo:' + (el.type || 'text') : tag === 'textarea' ? 'campo:texto' : el.isContentEditable ? 'campo:editavel' : tag);
            // Fields never show what is in them, only that something is there.
            const field = !buttonInput && (tag === 'input' || tag === 'textarea' || tag === 'select' || el.isContentEditable || /^(textbox|combobox|searchbox|spinbutton)$/.test(el.getAttribute('role') || ''));
            const label = field && el.labels && el.labels[0] && !el.labels[0].contains(el) ? el.labels[0].innerText : '';
            const holdsField = !field && !!el.querySelector(editable + ',input');
            let name = (buttonInput ? el.getAttribute('aria-label') || el.value || el.alt || el.title || el.name || ''
              : el.getAttribute('aria-label') || (field || holdsField ? label : el.innerText) || el.placeholder || el.title || el.alt || el.name || '').trim().replace(/\s+/g, ' ');
            if (el.type === 'password') name = (el.placeholder || 'senha') + ' (senha)';
            else if (tag === 'select') { if (el.value) name = (name ? name + ' ' : '') + '(escolhido)'; }
            else if ((tag === 'input' || tag === 'textarea') && !buttonInput && el.value && el.type !== 'checkbox' && el.type !== 'radio') name = (name ? name + ' ' : '') + '(preenchido)';
            else if (field && tag !== 'input' && tag !== 'textarea' && (el.innerText || '').trim()) name = (name ? name + ' ' : '') + '(preenchido)';
            if (el.type === 'checkbox' || el.type === 'radio') name += el.checked ? ' [marcado]' : ' [desmarcado]';
            out.push('[' + ref + '] ' + kind + ' "' + name.slice(0, 100) + '"' + (tag === 'a' && el.href ? ' -> ' + el.href.slice(0, 120) : ''));
            if (out.length >= 200) break;
          }
          window.__qdN = n;
          // Visible text only, without what is inside fields or editable areas.
          // Custom fields too: what is typed in them stays out.
          const skip = 'script,style,noscript,template,textarea,select,option,input,[contenteditable]:not([contenteditable="false"]),[role=textbox],[role=combobox],[role=searchbox],[role=spinbutton]';
          const seen = new Map(), blocks = new Map();
          const visible = el => { if (!seen.has(el)) seen.set(el, el.checkVisibility ? el.checkVisibility({ visibilityProperty: true }) : el.getClientRects().length > 0); return seen.get(el); };
          const blockOf = el => {
            if (blocks.has(el)) return blocks.get(el);
            let e = el;
            while (e && e !== document.body && e.parentElement) { const d = getComputedStyle(e).display; if (!d.startsWith('inline') && d !== 'contents') break; e = e.parentElement; }
            blocks.set(el, e); return e;
          };
          const parts = []; let size = 0, last = null;
          if (document.body) {
            const walker = document.createTreeWalker(document.body, NodeFilter.SHOW_TEXT);
            for (let node = walker.nextNode(); node && size <= max; node = walker.nextNode()) {
              const p = node.parentElement;
              if (!p || p.isContentEditable || p.closest(skip) || !visible(p)) continue;
              const t = node.nodeValue.replace(/\s+/g, ' ').trim();
              if (!t) continue;
              const b = blockOf(p);
              const piece = (parts.length ? (b === last ? ' ' : '\n') : '') + t;
              parts.push(piece); size += piece.length; last = b;
            }
          }
          const text = parts.join('');
          return JSON.stringify({ url: location.href, title: document.title, text: text.slice(0, max), truncated: text.length > max,
            scrollY: Math.round(scrollY), height: document.documentElement.scrollHeight, viewport: innerHeight, elements: out });
        })()
        """;

    private const string FindElement = """
          const ref = %REF%; const doc = window.__qdDoc;
          if (!doc || typeof ref !== 'string' || !ref.startsWith(doc + ':')) return JSON.stringify({ error: 'stale_ref' });
          const el = document.querySelector('[data-qd-ref="' + CSS.escape(ref) + '"]');
          if (!el) return JSON.stringify({ error: 'stale_ref' });
        """;

    private const string LocateScript = "(() => {" + FindElement + """
          el.scrollIntoView({ block: 'center', inline: 'center' });
          const r = el.getBoundingClientRect();
          const x = r.left + r.width / 2, y = r.top + r.height / 2;
          const top = document.elementFromPoint(x, y);
          const covered = !!top && top !== el && !el.contains(top) && !top.contains(el) && !(el.labels && [...el.labels].some(l => l.contains(top)));
          return JSON.stringify({ x, y, covered });
        })()
        """;

    private const string FocusScript = "(() => {" + FindElement + """
          const editable = el.isContentEditable || el.tagName === 'TEXTAREA' || (el.tagName === 'INPUT' && !['button','submit','checkbox','radio','file','image','reset','range','color'].includes(el.type));
          if (!editable) return JSON.stringify({ error: 'not_editable' });
          el.scrollIntoView({ block: 'center' });
          el.focus();
          if (%REPLACE%) { if (typeof el.select === 'function') el.select(); else { const s = getSelection(); s.selectAllChildren(el); } }
          else if (typeof el.setSelectionRange === 'function') { try { const l = el.value.length; el.setSelectionRange(l, l); } catch (e) {} }
          return JSON.stringify({ ok: true });
        })()
        """;

    /// <summary>
    /// Would this action send a form with sensitive data? %REF% is the target (null: the focused element);
    /// %MODE% is "click", "enter" or "space". A submit button, an Enter in a field or a button labelled like "Entrar" or
    /// "Pagar" counts as sending; sensitive is a password, a cc-* autocomplete, or a name/id/label/placeholder with
    /// senha, password, card, cartão, CVV, CPF, PIX or IBAN in the form (or the page, when there is no form). A
    /// verification code counts too: autocomplete=one-time-code, or otp, 2fa, mfa, token, código, verification,
    /// verificação or one-time in a field the user fills (not a hidden one).
    /// </summary>
    private const string SensitiveScript = """
        (() => {
          const ref = %REF%; const mode = %MODE%; const requireFocus = %REQUIRE_FOCUS%;
          const site = location.host || location.href;
          const docToken = window.__qdDoc || '';
          const href = location.href || '';
          // WeakMap keys bind identity to the live DOM object itself, not copyable HTML attributes.
          const nodeIds = window.__qdNodeIds || (window.__qdNodeIds = new WeakMap());
          const stamp = node => {
            if (!node) return '';
            let v = nodeIds.get(node);
            if (!v) {
              v = (typeof crypto?.randomUUID === 'function' ? crypto.randomUUID() : String(Math.random()).slice(2));
              nodeIds.set(node, v);
            }
            return v;
          };
          let el;
          if (ref) {
            const doc = window.__qdDoc;
            if (!doc || typeof ref !== 'string' || !ref.startsWith(doc + ':')) return JSON.stringify({ error: 'stale_ref' });
            el = document.querySelector('[data-qd-ref="' + CSS.escape(ref) + '"]');
            if (!el) return JSON.stringify({ error: 'stale_ref' });
            if (requireFocus && document.activeElement !== el && !el.contains(document.activeElement))
              return JSON.stringify({ error: 'focus_lost' });
          } else el = document.activeElement;
          try {
            if (!el || el === document.body || el === document.documentElement) return JSON.stringify({ sensitive: false, site, doc: docToken, href, formSig: '', targetSig: '' });
            // Focus inside a frame cannot be looked into: the user is asked.
            if (el.tagName === 'IFRAME' || el.tagName === 'FRAME') return JSON.stringify({ sensitive: true, site, doc: docToken, href, formSig: '', targetSig: stamp(el) });
            const words = /senha|password|passwd|card|cart[aã]o|cvv|cvc|cpf|cnpj|pix|iban/i;
            // Verification codes: otp/mfa/token must start a word ("otpCode", "mfa_token"), so
            // "footprint" stays out.
            const codeWords = /(^|[^a-z])(otp|2fa|mfa|token)|c[oó]digo|verification|verifica[cç][aã]o|one[-_ ]?time/i;
            // Include aria-labelledby and form.elements for externally associated controls.
            const labelled = n => {
              const ids = (n.getAttribute('aria-labelledby') || '').trim().split(/\s+/).filter(Boolean);
              return ids.map(id => document.getElementById(id)?.innerText || '').join(' ');
            };
            const sensitiveField = f => {
              const type = (f.type || '').toLowerCase();
              if (type === 'password') return true;
              const ac = (f.getAttribute('autocomplete') || '').toLowerCase();
              if (/(^|\s)cc-/.test(ac) || /(current|new)-password/.test(ac) || /(^|\s)one-time-code(\s|$)/.test(ac)) return true;
              const labels = f.labels ? [...f.labels].map(l => l.innerText).join(' ') : '';
              const text = [f.getAttribute('name'), f.id, f.getAttribute('aria-label'), labelled(f), f.getAttribute('placeholder'), labels].join(' ');
              if (words.test(text)) return true;
              // A hidden csrf_token is in almost every form: only fields the user fills count as a code.
              return type !== 'hidden' && codeWords.test(text);
            };
            const q = 'input,select,textarea,[role=textbox],[contenteditable]:not([contenteditable="false"])';
            const fields = scope => {
              const list = [...(scope.matches && scope.matches(q) ? [scope] : []), ...scope.querySelectorAll(q)];
              if (scope.tagName === 'FORM' && scope.elements)
                for (const item of scope.elements) if (!list.includes(item)) list.push(item);
              return list;
            };
            const sendWords = /enviar|entrar|login|log in|sign in|acessar|pagar|pague|confirmar|finalizar|comprar|concluir|continuar|verificar|verify|submit|pay|next|pr[oó]ximo|avan[cç]ar/i;
            let sends = false, scope = null, formOwner = null;
            const b = el.closest('button,input[type=submit],input[type=image],[role=button]');
            const typing = /^(INPUT|TEXTAREA|SELECT)$/.test(el.tagName) && el !== b;
            if (b && !(mode === 'enter' && typing)) {
              // Pressing a button (click, Space or Enter on it).
              const form = b.form || b.closest('form');
              formOwner = form;
              const type = (b.getAttribute('type') || (b.tagName === 'BUTTON' ? 'submit' : '')).toLowerCase();
              const btnLabel = [b.getAttribute('aria-label'), labelled(b), b.innerText, b.value].filter(Boolean).join(' ');
              if (form && (b.tagName === 'BUTTON' || b.tagName === 'INPUT') && (type === 'submit' || type === 'image')) { sends = true; scope = form; }
              else if (sendWords.test(btnLabel)) { sends = true; scope = form || document; }
            } else if (mode === 'enter' && (el.tagName === 'INPUT' || el.tagName === 'SELECT' || el.getAttribute('role') === 'textbox' || el.isContentEditable)) {
              // Enter in a field sends its form; without a form, only the field itself is looked at.
              formOwner = el.form || el.closest('form');
              sends = true; scope = formOwner || el;
            }
            const sensitive = sends && !!scope && fields(scope).some(sensitiveField);
            return JSON.stringify({
              sensitive, site, doc: docToken, href,
              formSig: formOwner ? stamp(formOwner) : '',
              targetSig: stamp(el)
            });
          } catch (e) { return JSON.stringify({ sensitive: true, site, doc: docToken, href, formSig: '', targetSig: '' }); }
        })()
        """;

    /// <summary>A one-shot blocker for the rest of a gesture cancelled by revocation; it lapses after 1.5 s.</summary>
    private const string CancelGestureScript = """
        (() => {
          const block = e => { e.preventDefault(); e.stopImmediatePropagation(); };
          for (const type of ['pointerup', 'mouseup', 'click', 'auxclick', 'dblclick', 'keyup', 'keypress']) {
            window.addEventListener(type, block, { capture: true, once: true });
            setTimeout(() => window.removeEventListener(type, block, { capture: true }), 1500);
          }
          return 'ok';
        })()
        """;

    private const string ScrollScript = """
        (() => {
          const ref = %REF%; const dy = %DY%;
          let target = null;
          if (ref) {
            const doc = window.__qdDoc;
            if (!doc || !ref.startsWith(doc + ':')) return JSON.stringify({ error: 'stale_ref' });
            target = document.querySelector('[data-qd-ref="' + CSS.escape(ref) + '"]');
            if (!target) return JSON.stringify({ error: 'stale_ref' });
          }
          const before = Math.round(target ? target.scrollTop : scrollY);
          if (target) target.scrollBy(0, dy); else window.scrollBy(0, dy);
          const after = Math.round(target ? target.scrollTop : scrollY);
          return JSON.stringify({ before, after });
        })()
        """;
}
