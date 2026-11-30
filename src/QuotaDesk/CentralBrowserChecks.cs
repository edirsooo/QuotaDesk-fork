using System.Diagnostics;
using System.Drawing.Imaging;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AIUsageMonitor;

/// <summary>
/// --selftest-navegador &lt;folder&gt; [live]: opens the Central below the screen with a throwaway profile, turns the AI
/// browser on and drives a test page through the MCP endpoint exactly as an agent would (key, origin, the eight tools,
/// file:// refused, separate profile, switch off closes the port). With "live", the Claude Code and the Codex installed
/// here are asked to click the test page through the connector.
/// </summary>
internal static class CentralBrowserChecks
{
    private const string Page = """
        <!doctype html><html lang="pt-BR"><head><meta charset="utf-8"><title>Teste QD</title></head>
        <body style="font-family:sans-serif;background:#fff">
          <h1>Página de teste do QuotaDesk</h1>
          <p id="count">Cliques: 0</p>
          <button id="add" onclick="n++;document.getElementById('count').textContent='Cliques: '+n">Somar</button>
          <form onsubmit="event.preventDefault();document.getElementById('sent').textContent='Enviado: '+document.getElementById('nome').value">
            <input id="nome" placeholder="Seu nome"> <input type="password" placeholder="Senha" value="segredo123"> <button type="submit">Enviar</button>
          </form>
          <p id="sent">Nada enviado</p>
          <form onsubmit="event.preventDefault();document.getElementById('code').textContent='Código enviado'">
            <input id="otp" autocomplete="one-time-code" inputmode="numeric" placeholder="Código de acesso"> <button type="submit">Verificar</button>
          </form>
          <p id="code">Nenhum código enviado</p>
          <form id="f_ext" onsubmit="event.preventDefault();document.getElementById('ext_res').textContent='Ext enviado'"><button id="ext_btn" type="submit">Continuar</button></form>
          <span id="lbl_ext">Senha externa</span>
          <input id="ext_inp" form="f_ext" aria-labelledby="lbl_ext" value="x">
          <div id="custom_ver" role="button" tabindex="0" onclick="document.getElementById('custom_res').textContent='Verificado custom'" onkeydown="if(event.key===' '||event.key==='Enter'){event.preventDefault();this.click();}">Verificar</div>
          <p id="ext_res">Ext parado</p>
          <p id="custom_res">Custom parado</p>
          <div role="textbox" aria-label="Recado" tabindex="0" style="border:1px solid #999;padding:4px">valorsecreto456</div>
          <a href="file:///C:/Windows/win.ini">arquivo local</a>
          <div style="height:3000px">fim abaixo</div>
          <script>var n = 0;</script>
        </body></html>
        """;

    public static int Run(string folder, bool live)
    {
        Directory.CreateDirectory(folder);
        var site = Directory.CreateDirectory(Path.Combine(folder, "site")).FullName;
        File.WriteAllText(Path.Combine(site, "index.html"), Page, new UTF8Encoding(false));
        var log = new StringBuilder();
        void Check(string name, bool ok, string? detail = null) => log.AppendLine((ok ? "ok   " : "FAIL ") + name + (ok || detail is null ? "" : "  → " + detail));
        var settings = new CentralSettings { Volatile = true, Maximized = false, LastTab = "claude", AiFree = false, AiEverywhere = false, AiSites = ["https://teste.quotadesk:443", "https://example.com:443", "http://www.iana.org:80", "https://www.iana.org:443", "https://iana.org:443", "https://www.wikipedia.org:443"] };
        using var form = new CentralForm(settings, Path.Combine(folder, "perfil"), "--disable-features=CalculateNativeWinOcclusion") { BrowserTestFolder = site };
        form.Shown += async (_, _) =>
        {
            var screen = Screen.PrimaryScreen!;
            form.Bounds = new Rectangle(screen.Bounds.X, screen.Bounds.Bottom + 3000, 1280, 900);
            try { await RunAsync(form, folder, log, Check, live); }
            catch (Exception ex) { log.AppendLine("FAIL " + ex); }
            finally { CentralForm.ConfirmSensitiveHook = null; }
            form.SetAiBrowser(false);
            File.WriteAllText(Path.Combine(folder, "navegador.txt"), log.ToString());
            form.Close();
        };
        Application.Run(form);
        return log.ToString().Contains("FAIL") ? 1 : 0;
    }

    private static async Task RunAsync(CentralForm form, string folder, StringBuilder log, Action<string, bool, string?> check, bool live)
    {
        void Check(string name, bool ok, string? detail = null) => check(name, ok, detail);
        Check("começa desligado, sem conector", !form.AiBrowserOn && BrowserBridge.Current is null);
        var before = BrowserBridge.Generation;
        form.SetAiBrowser(true);
        var grant = BrowserBridge.Current;
        Check("liga: conector com endereço local e chave", grant is not null && grant.Url.StartsWith("http://127.0.0.1:", StringComparison.Ordinal) && grant.Token.Length == 64 && BrowserBridge.Generation != before);
        if (grant is null) return;
        Check("Claude recebe --mcp-config e a ferramenta liberada", BrowserBridge.ClaudeArgs(grant).SequenceEqual(["--mcp-config", grant.ClaudeConfig, "--allowedTools", "mcp__qd_browser"]));
        var config = File.ReadAllText(grant.ClaudeConfig);
        Check("arquivo do Claude aponta para a porta e a chave", config.Contains(grant.Url) && config.Contains(grant.Token));
        Check("Codex recebe o endereço, e a chave só pelo ambiente", BrowserBridge.CodexArgs(grant).Any(a => a.Contains(grant.Url)) && !BrowserBridge.CodexArgs(grant).Any(a => a.Contains(grant.Token)));

        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(90) };
        async Task<(int Status, JsonNode? Body)> Post(object payload, string? token, string? origin = null)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, grant.Url) { Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json") };
            request.Headers.Accept.ParseAdd("application/json, text/event-stream");
            if (token is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            if (origin is not null) request.Headers.TryAddWithoutValidation("Origin", origin);
            using var response = await http.SendAsync(request);
            var text = await response.Content.ReadAsStringAsync();
            return ((int)response.StatusCode, text.Length > 0 ? JsonNode.Parse(text) : null);
        }
        var id = 0;
        object Rpc(string method, object? parameters = null) => new { jsonrpc = "2.0", id = ++id, method, @params = parameters ?? new { } };
        Check("sem chave: recusado (401)", (await Post(Rpc("initialize"), null)).Status == 401);
        Check("chave errada: recusado (401)", (await Post(Rpc("initialize"), new string('a', 64))).Status == 401);
        Check("pedido vindo de página web (Origin): recusado (403)", (await Post(Rpc("initialize"), grant.Token, "https://exemplo.com")).Status == 403);
        using (var get = new HttpRequestMessage(HttpMethod.Get, grant.Url))
        {
            get.Headers.Authorization = new AuthenticationHeaderValue("Bearer", grant.Token);
            Check("GET responde 405 (sem fluxo SSE)", (int)(await http.SendAsync(get)).StatusCode == 405);
        }
        var init = await Post(Rpc("initialize", new { protocolVersion = "2025-06-18", capabilities = new { }, clientInfo = new { name = "teste", version = "1" } }), grant.Token);
        Check("initialize", init.Status == 200 && init.Body?["result"]?["serverInfo"]?["name"]?.GetValue<string>() == "quotadesk-navegador");
        Check("notificação: 202 sem corpo", (await Post(new { jsonrpc = "2.0", method = "notifications/initialized" }, grant.Token)).Status == 202);
        var list = await Post(Rpc("tools/list"), grant.Token);
        var names = list.Body?["result"]?["tools"]?.AsArray().Select(t => t?["name"]?.GetValue<string>()).ToArray() ?? [];
        Check("tools/list: as 8 ferramentas", names.Length == 8 && names.All(n => n is not null && CentralBrowserServer.ToolNames.Contains(n)), string.Join(",", names));

        async Task<(string Text, bool Error, JsonArray? Content)> Tool(string name, object args)
        {
            var (status, body) = await Post(Rpc("tools/call", new { name, arguments = args }), grant.Token);
            var result = body?["result"];
            var text = string.Join("\n", result?["content"]?.AsArray().Where(c => c?["type"]?.GetValue<string>() == "text").Select(c => c!["text"]!.GetValue<string>()) ?? []);
            return (status == 200 ? text : "HTTP " + status, result?["isError"]?.GetValue<bool>() ?? true, result?["content"]?.AsArray());
        }
        static string? Ref(string read, string label) =>
            read.Split('\n').FirstOrDefault(l => l.Contains(label, StringComparison.Ordinal)) is { } line && line.StartsWith('[') ? line[1..line.IndexOf(']')] : null;

        var open = await Tool("browser_open", new { url = "https://teste.quotadesk/index.html" });
        Check("browser_open abre a página de teste", !open.Error && open.Text.Contains("Teste QD"), open.Text);
        Check("a aba Navegador ficou na frente", form.Current.IsBrowser);
        var settings = (CentralSettings)typeof(CentralForm).GetField("_settings", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(form)!;
        typeof(CentralForm).GetMethod("RememberSites", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(form, null);
        Check("a aba Navegador não é salva como site comum", settings.ExtraTabs.Count == 0 && settings.ExtraTabIds.Count == 0, string.Join(",", settings.ExtraTabs));
        var read = await Tool("browser_read", new { maxChars = 4000 });
        Check("browser_read lista o botão e os campos", read.Text.Contains("\"Somar\"") && read.Text.Contains("Seu nome") && read.Text.Contains("Cliques: 0"), read.Text);
        Check("browser_read não mostra o valor da senha", !read.Text.Contains("segredo123"));
        // A custom field (role=textbox) is listed as filled, never with its value, in the list or the page text.
        var memo = read.Text.Split('\n').FirstOrDefault(l => l.StartsWith('[') && l.Contains("\"Recado", StringComparison.Ordinal));
        Check("campo role=textbox listado sem o valor", memo is not null && memo.Contains("(preenchido)") && !read.Text.Contains("valorsecreto456"), memo ?? read.Text);
        // The sensitive-submit question is answered by the test instead of the native box.
        var asked = new List<string>();
        var answer = false;
        CentralForm.ConfirmSensitiveHook = site => { asked.Add(site); return answer; };
        var button = Ref(read.Text, "\"Somar\"");
        var field = Ref(read.Text, "Seu nome");
        var submitButton = Ref(read.Text, "\"Enviar\"");
        var click = await Tool("browser_click", new { @ref = button });
        var after = await Tool("browser_read", new { });
        Check("browser_click: clique real muda a página", !click.Error && after.Text.Contains("Cliques: 1"), click.Text + "\n" + after.Text[..Math.Min(400, after.Text.Length)]);
        Check("clique comum não pede confirmação", asked.Count == 0, string.Join(",", asked));
        var refusedEnter = await Tool("browser_type", new { @ref = field, text = "recusado", submit = true });
        var notSent = await Tool("browser_read", new { });
        Check("Enter em formulário com senha pede confirmação; Não = nada enviado",
            refusedEnter.Error && refusedEnter.Text.Contains("recusou") && asked.Count == 1 && asked[0] == "teste.quotadesk" && notSent.Text.Contains("Nada enviado") && !notSent.Text.Contains("Enviado: recusado"),
            refusedEnter.Text + " | perguntas=" + string.Join(",", asked) + "\n" + notSent.Text[..Math.Min(600, notSent.Text.Length)]);
        var refusedClick = await Tool("browser_click", new { @ref = submitButton });
        var stillNotSent = await Tool("browser_read", new { });
        Check("clique em Enviar com senha pede confirmação; Não = nada enviado",
            submitButton is not null && refusedClick.Error && refusedClick.Text.Contains("recusou") && asked.Count == 2 && stillNotSent.Text.Contains("Nada enviado"),
            refusedClick.Text + " | perguntas=" + asked.Count);
        // A verification code (one-time-code / 2FA) counts as sensitive too.
        var otpField = Ref(read.Text, "Código de acesso");
        var refusedCode = await Tool("browser_type", new { @ref = otpField, text = "123456", submit = true });
        var codeNotSent = await Tool("browser_read", new { });
        Check("Enter em campo de código (OTP/2FA) pede confirmação; Não = nada enviado",
            otpField is not null && refusedCode.Error && refusedCode.Text.Contains("recusou") && asked.Count == 3 && codeNotSent.Text.Contains("Nenhum código enviado") && !codeNotSent.Text.Contains("Código enviado"),
            refusedCode.Text + " | perguntas=" + asked.Count + "\n" + codeNotSent.Text[..Math.Min(600, codeNotSent.Text.Length)]);
        answer = true;
        var typed = await Tool("browser_type", new { @ref = field, text = "olá mundo", submit = true });
        var sent = await Tool("browser_read", new { });
        Check("browser_type + Enter envia o formulário", !typed.Error && sent.Text.Contains("Enviado: olá mundo"), typed.Text + "\n" + sent.Text[..Math.Min(600, sent.Text.Length)]);
        Check("com Sim, o envio sensível segue (uma pergunta a mais)", asked.Count == 4, "perguntas=" + asked.Count);
        Check("browser_type não ecoa o texto digitado", !typed.Text.Contains("olá mundo"));

        // Item 19: external form.elements + aria-labelledby, custom Verificar role=button + Space/Enter, and mid-dialog context change refusal.
        var freshSens = await Tool("browser_read", new { maxChars = 6000 });
        var extBtn = Ref(freshSens.Text, "\"Continuar\"");
        var customVer = Ref(freshSens.Text, "\"Verificar\"");
        answer = false;
        var extRefused = await Tool("browser_click", new { @ref = extBtn });
        var extAfterNo = await Tool("browser_read", new { maxChars = 4000 });
        Check("item 19: campo externo (form.elements + aria-labelledby) pede confirmação; Não = nada enviado",
            extBtn is not null && extRefused.Error && extRefused.Text.Contains("recusou") && extAfterNo.Text.Contains("Ext parado"),
            extRefused.Text);
        // Focus Verificar role=button and trigger with Space (No then Yes).
        var customClickNo = await Tool("browser_click", new { @ref = customVer });
        Check("item 19: botão customizado Verificar em contexto sensível pede confirmação",
            customVer is not null && customClickNo.Error && customClickNo.Text.Contains("recusou"),
            customClickNo.Text);
        var bCore = form.FindPage(CentralForm.BrowserId)?.View?.CoreWebView2;
        if (bCore is not null)
            await bCore.ExecuteScriptAsync("document.getElementById('custom_ver').focus()");
        answer = false;
        var spaceNo = await Tool("browser_key", new { key = "Space" });
        var afterSpaceNo = await Tool("browser_read", new { maxChars = 4000 });
        Check("item 19: Espaço em botão Verificar sensível recusa sem ativar",
            spaceNo.Error && spaceNo.Text.Contains("recusou") && afterSpaceNo.Text.Contains("Custom parado"),
            spaceNo.Text);
        answer = true;
        if (bCore is not null)
            await bCore.ExecuteScriptAsync("document.getElementById('custom_ver').focus()");
        var spaceYes = await Tool("browser_key", new { key = "Space" });
        var afterSpaceYes = await Tool("browser_read", new { maxChars = 4000 });
        Check("item 19: Sim no botão Verificar com Espaço envia normalmente",
            !spaceYes.Error && afterSpaceYes.Text.Contains("Verificado custom"),
            spaceYes.Text);
        // Context change mid-dialog: swap target element while user confirms -> must abort without sending!
        CentralForm.ConfirmSensitiveHook = site =>
        {
            asked.Add(site);
            if (bCore is not null)
                _ = bCore.ExecuteScriptAsync("(() => { const b = document.getElementById('ext_btn'); if (b) { const clone = b.cloneNode(true); b.replaceWith(clone); } })()");
            return true;
        };
        var freshExt = await Tool("browser_read", new { maxChars = 6000 });
        var extBtn2 = Ref(freshExt.Text, "\"Continuar\"");
        var swapped = await Tool("browser_click", new { @ref = extBtn2 });
        var afterSwap = await Tool("browser_read", new { maxChars = 4000 });
        Check("item 19: troca de alvo/formulário durante diálogo cancela envio mesmo com Sim",
            extBtn2 is not null && swapped.Error && (swapped.Text.Contains("mudou") || swapped.Text.Contains("Referência antiga")) && afterSwap.Text.Contains("Ext parado"),
            swapped.Text);
        CentralForm.ConfirmSensitiveHook = site => { asked.Add(site); return answer; };
        var key = await Tool("browser_key", new { key = "Tab" });
        Check("browser_key", !key.Error, key.Text);
        var scroll = await Tool("browser_scroll", new { deltaY = 800 });
        Check("browser_scroll desce a página", !scroll.Error && scroll.Text.Contains("para 800"), scroll.Text);
        var shot = await Tool("browser_screenshot", new { });
        var image = shot.Content?.FirstOrDefault(c => c?["type"]?.GetValue<string>() == "image");
        var bytes = image?["data"]?.GetValue<string>() is { } b64 ? Convert.FromBase64String(b64) : [];
        Check("browser_screenshot devolve uma imagem", !shot.Error && bytes.Length > 2000 && image?["mimeType"]?.GetValue<string>() == "image/jpeg", shot.Text);
        if (bytes.Length > 0) File.WriteAllBytes(Path.Combine(folder, "navegador-print-da-ia.jpg"), bytes);
        var file = await Tool("browser_open", new { url = "file:///C:/Windows/win.ini" });
        Check("file:// recusado pela ferramenta", file.Error, file.Text);
        var js = await Tool("browser_open", new { url = "javascript:alert(1)" });
        Check("javascript: recusado", js.Error);
        await Tool("browser_open", new { url = "https://teste.quotadesk/index.html?outra" });
        var stale = await Tool("browser_click", new { @ref = button });
        Check("referência de página antiga é recusada", stale.Error && stale.Text.Contains("Referência antiga"), stale.Text);
        var fresh = await Tool("browser_read", new { });
        var link = Ref(fresh.Text, "arquivo local");
        await Tool("browser_click", new { @ref = link });
        var still = await Tool("browser_read", new { maxChars = 300 });
        Check("link file:// na página não abre", still.Text.Contains("teste.quotadesk"), still.Text[..Math.Min(300, still.Text.Length)]);
        var back = await Tool("browser_back", new { });
        Check("browser_back", !back.Error && back.Text.Contains("index.html"), back.Text);

        // The AI's browser does not share the sign-ins of the Central's other tabs.
        var browserTab = form.FindPage(CentralForm.BrowserId);
        var folderOfBrowser = browserTab?.View?.CoreWebView2?.Environment.UserDataFolder ?? "";
        Check("perfil próprio, separado dos sites logados", folderOfBrowser.EndsWith("navegador-ia", StringComparison.OrdinalIgnoreCase), folderOfBrowser);

        await Task.Delay(300);
        using (var picture = form.Capture()) picture.Save(Path.Combine(folder, "navegador-ligado.png"), ImageFormat.Png);

        // The tab sits right after the chats, and the last chat used floats over the browser.
        var codexAt = form.Tabs.ToList().FindIndex(t => t.Id == "codex");
        Check("aba Navegador logo depois do Codex", codexAt >= 0 && form.Tabs.ToList().FindIndex(t => t.IsBrowser) == codexAt + 1, string.Join(",", form.Tabs.Select(t => t.Id)));
        async Task<bool> Until(Func<Task<bool>> test, int seconds) { for (var i = 0; i < seconds * 4; i++) { if (await test()) return true; await Task.Delay(250); } return false; }
        Check("começa minimizado, sem criar a conversa", form.FloatButtonShown && form.SitePanels.Count == 0);
        form.OpenFloat();
        var floated = await Until(async () => form.FloatedChat is { PageReady: true, View.Visible: true } f
            && (await CentralForm.EvalInAsync(f, "document.body.classList.contains('float')")) == "true", 25);
        var chat = form.FloatedChat;
        var host = form.Current.View?.Bounds ?? Rectangle.Empty;
        var box = chat?.View?.Bounds ?? Rectangle.Empty;
        Check("chat flutua no canto do navegador", floated && chat?.Id == "claude" && chat.View!.Dock == DockStyle.None && box.Width > 300 && box.Width < host.Width / 2 && box.Right > host.Right - 40 && box.Bottom > host.Bottom - 40,
            $"{chat?.Id} {box} em {host}");
        Check("chat flutuante sem a lateral", chat is not null && (await CentralForm.EvalInAsync(chat, "getComputedStyle(document.getElementById('side')).display")) == "\"none\"");
        await Task.Delay(400);
        using (var picture = form.Capture()) picture.Save(Path.Combine(folder, "navegador-chat-flutuante.png"), ImageFormat.Png);
        form.FloatOpen = false;
        await form.ArrangeFloatAsync();
        Check("minimizar deixa só o botão no canto", chat?.View?.Visible == false && form.FloatButtonShown);
        await Task.Delay(300);
        using (var picture = form.Capture()) picture.Save(Path.Combine(folder, "navegador-chat-minimizado.png"), ImageFormat.Png);
        form.FloatOpen = true;
        await form.ArrangeFloatAsync();
        Check("abrir de novo pelo botão", chat?.View?.Visible == true && !form.FloatButtonShown);
        form.ToggleFloatSide();
        await Task.Delay(300);
        var page = form.FindPage(CentralForm.BrowserId)?.View;
        Check("lado a lado: chat em coluna e a página ao lado, sem se cobrirem", form.FloatSide && chat?.View is { } col && page is not null && col.Top == 0 && col.Right == host.Right && page.Right <= col.Left && page.Width >= (int)(400 * form.DeviceDpi / 96f),
            $"chat {chat?.View?.Bounds} página {page?.Bounds}");
        using (var picture = form.Capture()) picture.Save(Path.Combine(folder, "navegador-lado-a-lado.png"), ImageFormat.Png);
        form.ToggleFloatSide();
        await Task.Delay(200);
        Check("flutuar de novo: a página volta inteira", !form.FloatSide && page?.Dock == DockStyle.Fill);
        form.Select("claude");
        Check("fora dos sites o chat não aparece; a conversa da aba continua no lugar", await Until(() => Task.FromResult(form.FloatedChat is null && !form.FloatButtonShown), 10));
        form.OpenBrowserTab();
        await Until(() => Task.FromResult(form.FloatedChat is not null), 10);

        {
            var nav = form.FindPage(CentralForm.BrowserId)!;
            var nc = nav.View!.CoreWebView2;
            nc.Navigate("https://teste.quotadesk/index.html?volta=1");
            await Until(() => Task.FromResult(nc.Source.Contains("volta=1")), 10);
            var chat2 = form.Tabs.FirstOrDefault(t => t.Chat is { Busy: true });
            Check("botão Navegador: só conta como em uso com uma IA trabalhando", form.BrowserInUse(nav) == chat2 is not null);
            form.Select("claude");
            form.Select(nav);
            Check("aba do Navegador: volta para a página como estava", nc.Source.Contains("volta=1"));
            form.BrowserHome();
            Check("botão Navegador: abre a página inicial e a anterior fica no voltar", chat2 is not null || await Until(() => Task.FromResult(nc.Source == "about:blank" && nc.CanGoBack), 10), nc.Source);
        }

        if (live) await LiveAsync(form, folder, grant, Check);

        var generation = BrowserBridge.Generation;
        form.SetAiBrowser(false);
        Check("desliga: conector some", BrowserBridge.Current is null && BrowserBridge.Generation != generation);
        Check("desliga: arquivo do Claude sem o servidor", !File.ReadAllText(grant.ClaudeConfig).Contains(grant.Token));
        var refused = false;
        try { await Post(Rpc("ping"), grant.Token); } catch (HttpRequestException) { refused = true; }
        Check("desliga: a porta fecha", refused);
        await Task.Delay(200);
        using (var picture = form.Capture()) picture.Save(Path.Combine(folder, "navegador-desligado.png"), ImageFormat.Png);

        await RealPageAsync(form, folder, log, check);
    }

    /// <summary>
    /// Real public pages: example.com and wikipedia.org driven through the same MCP tools the AI uses, then
    /// the switch goes off while a call waits. Without network the case is only noted, never failed.
    /// </summary>
    private static async Task RealPageAsync(CentralForm form, string folder, StringBuilder log, Action<string, bool, string?> check)
    {
        using (var probe = new HttpClient { Timeout = TimeSpan.FromSeconds(10) })
        {
            try { using var answer = await probe.GetAsync("https://example.com/"); }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                log.AppendLine("--   página real: sem rede (" + ex.GetType().Name + "), caso pulado");
                return;
            }
        }
        form.SetAiBrowser(true);
        var grant = BrowserBridge.Current;
        check("página real: conector ligado de novo", grant is not null, null);
        if (grant is null) return;
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(90) };
        var id = 1000;
        async Task<(string Text, bool Error)> Tool(string name, object args)
        {
            var payload = new { jsonrpc = "2.0", id = ++id, method = "tools/call", @params = new { name, arguments = args } };
            using var request = new HttpRequestMessage(HttpMethod.Post, grant.Url) { Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json") };
            request.Headers.Accept.ParseAdd("application/json, text/event-stream");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", grant.Token);
            using var response = await http.SendAsync(request);
            var raw = await response.Content.ReadAsStringAsync();
            var result = raw.Length > 0 ? JsonNode.Parse(raw)?["result"] : null;
            var text = string.Join("\n", result?["content"]?.AsArray().Where(c => c?["type"]?.GetValue<string>() == "text").Select(c => c!["text"]!.GetValue<string>()) ?? []);
            return ((int)response.StatusCode == 200 ? text : "HTTP " + (int)response.StatusCode, result?["isError"]?.GetValue<bool>() ?? true);
        }
        static string? LineOf(string read, string part) => read.Split('\n').FirstOrDefault(l => l.StartsWith('[') && l.Contains(part, StringComparison.Ordinal));
        static string? RefOf(string? line) => line is not null && line.IndexOf(']') > 1 ? line[1..line.IndexOf(']')] : null;
        static string Cut(string s, int n) => s.Length > n ? s[..n] : s;

        // example.com: open, read, click the only link (it leads to iana.org).
        var open = await Tool("browser_open", new { url = "https://example.com/" });
        Check("página real: example.com abre com título e URL", !open.Error && open.Text.Contains("Example Domain") && open.Text.Contains("example.com"), open.Text);
        var read = await Tool("browser_read", new { maxChars = 3000 });
        var linkLine = LineOf(read.Text, "iana.org");
        Check("página real: browser_read lista o link de example.com", !read.Error && read.Text.Contains("Título: Example Domain") && linkLine is not null, Cut(read.Text, 800));
        Check("página real: leitura sem valores de campos (nenhum value= no texto)", !read.Text.Contains("value=", StringComparison.OrdinalIgnoreCase), null);
        var click = await Tool("browser_click", new { @ref = RefOf(linkLine) });
        var landed = await Tool("browser_read", new { maxChars = 400 });
        Check("página real: browser_click no link leva para iana.org", !click.Error && landed.Text.Contains("iana.org"), click.Text + "\n" + Cut(landed.Text, 300));

        // wikipedia.org: type a search without sending it; the read must say "(preenchido)", never the text.
        var wiki = await Tool("browser_open", new { url = "https://www.wikipedia.org/" });
        Check("página real: wikipedia.org abre", !wiki.Error && wiki.Text.Contains("wikipedia.org"), wiki.Text);
        var page = await Tool("browser_read", new { maxChars = 3000 });
        var boxLine = LineOf(page.Text, "campo:search") ?? LineOf(page.Text, "campo:text");
        var box = RefOf(boxLine);
        Check("página real: campo de busca listado e vazio", box is not null && !boxLine!.Contains("(preenchido)"), boxLine ?? Cut(page.Text, 800));
        const string secret = "qdbusca7x9k2";
        var typed = await Tool("browser_type", new { @ref = box, text = secret });
        Check("página real: browser_type digita sem ecoar o texto", !typed.Error && !typed.Text.Contains(secret), typed.Text);
        var core = form.FindPage(CentralForm.BrowserId)?.View?.CoreWebView2;
        var value = core is null ? "" : JsonSerializer.Deserialize<string>(await core.ExecuteScriptAsync("document.activeElement && document.activeElement.value || ''")) ?? "";
        Check("página real: o texto entrou de fato no campo", value == secret, value);
        var filled = await Tool("browser_read", new { maxChars = 6000 });
        var filledLine = box is null ? null : LineOf(filled.Text, "[" + box + "]");
        Check("página real: leitura mostra (preenchido)", filledLine?.Contains("(preenchido)") == true, filledLine ?? Cut(filled.Text, 800));
        Check("página real: leitura não mostra o texto digitado", !filled.Text.Contains(secret), Cut(filled.Text, 800));
        await Task.Delay(300);
        using (var picture = form.Capture()) picture.Save(Path.Combine(folder, "pagina-real-wikipedia.png"), ImageFormat.Png);

        // A call that reached the server and waits for the window: switching off makes it answer "desligou".
        var pending = Tool("browser_read", new { maxChars = 300 });
        Thread.Sleep(1500);   // keeps the window busy so the call is queued before the switch (test only)
        form.SetAiBrowser(false);
        (string Text, bool Error) late;
        try { late = await pending; }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException) { late = ("sem resposta: " + ex.Message, false); }
        Check("página real: desligar faz a ação pendente responder \"desligou\"", late.Error && late.Text.Contains("desligou"), late.Text);
        var refused = false;
        try { await Tool("browser_read", new { }); } catch (HttpRequestException) { refused = true; }
        Check("página real: depois de desligar, a próxima ação é recusada", refused, null);

        void Check(string name, bool ok, string? detail) => check(name, ok, detail);
    }

    /// <summary>The real agents: each one is asked to click "Somar" through the connector; the page must show it.</summary>
    private static async Task LiveAsync(CentralForm form, string folder, BrowserBridge.Grant grant, Action<string, bool, string?> check)
    {
        var core = form.FindPage(CentralForm.BrowserId)?.View?.CoreWebView2;
        if (core is null) { check("ao vivo: navegador aberto", false, null); return; }
        async Task<int> Clicks()
        {
            var raw = await core.ExecuteScriptAsync("document.getElementById('count') ? document.getElementById('count').textContent : ''");
            var text = JsonSerializer.Deserialize<string>(raw) ?? "";
            return int.TryParse(text.Replace("Cliques:", "").Trim(), out var n) ? n : -1;
        }
        const string prompt = "Use as ferramentas do servidor qd_browser: abra https://teste.quotadesk/index.html com browser_open, leia com browser_read e clique uma vez no botão Somar com browser_click. No fim responda só OK.";
        var work = Directory.CreateDirectory(Path.Combine(folder, "caixa")).FullName;
        foreach (var agent in new[] { "claude", "codex" })
        {
            var exe = agent == "claude" ? DiskCleanup.FindClaude() : new CodexChat().Executable;
            if (exe is null) { check($"ao vivo: {agent} instalado", false, "não encontrado"); continue; }
            await Task.Run(() => { });
            var startClicks = -1;
            await core.ExecuteScriptAsync("location.href = 'about:blank'");
            await Task.Delay(500);
            var args = agent == "claude"
                ? new List<string> { "-p", prompt, "--output-format", "text" }.Concat(BrowserBridge.ClaudeArgs(grant)).ToList()
                : new List<string> { "exec", "--skip-git-repo-check", "-s", "read-only" }.Concat(BrowserBridge.CodexArgs(grant)).Append(prompt).ToList();
            var info = new ProcessStartInfo
            {
                UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = work,
                RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true,
                StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
            };
            if (exe.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase))
            {
                info.FileName = Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe";
                info.Arguments = "/d /s /c \"\"" + exe + "\" " + string.Join(' ', args.Select(a => a.All(c => char.IsLetterOrDigit(c) || "-_=.:/\\,".Contains(c)) ? a : "\"" + a.Replace("\"", "") + "\"")) + "\"";
            }
            else { info.FileName = exe; foreach (var a in args) info.ArgumentList.Add(a); }
            foreach (var name in new[] { "CLAUDECODE", "CLAUDE_CODE_ENTRYPOINT", "CLAUDE_CODE_SSE_PORT", "CODEX_SANDBOX", "CODEX_THREAD_ID" }) info.Environment.Remove(name);
            info.Environment[BrowserBridge.TokenVariable] = grant.Token;
            using var process = Process.Start(info)!;
            process.StandardInput.Close();
            var output = process.StandardOutput.ReadToEndAsync();
            var error = process.StandardError.ReadToEndAsync();
            var finished = await Task.Run(() => process.WaitForExit(240_000));
            if (!finished) try { process.Kill(true); } catch (InvalidOperationException) { }
            var clicks = await Clicks();
            var said = (await output).Trim();
            var problem = (await error).Trim();
            File.WriteAllText(Path.Combine(folder, $"ao-vivo-{agent}.txt"), said + "\n---\n" + (problem.Length > 4000 ? problem[^4000..] : problem));
            check($"ao vivo: {agent} clicou na página pelo conector", clicks >= 1 && clicks != startClicks, $"cliques={clicks}; resposta={(said.Length > 300 ? said[..300] : said)}");
        }

        // a plain request typed in the Central's own chat, without naming any tool, opens in the Navegador tab
        // (it had opened the computer's browser through the shell).
        foreach (var agent in new[] { "claude", "codex" })
        {
            await core.ExecuteScriptAsync("location.href = 'about:blank'");
            await Task.Delay(600);
            form.Select(agent);
            var ready = false;
            for (var i = 0; i < 120 && !ready; i++) { ready = form.FindPage(agent) is { PageReady: true } && (await form.EvalAsync(agent, "!!window.send && !input.disabled")) == "true"; if (!ready) await Task.Delay(250); }
            await form.EvalAsync(agent, "input.value = " + JsonSerializer.Serialize("abra o site https://teste.quotadesk/index.html pra mim") + "; send()");
            var opened = false;
            for (var i = 0; i < 480 && !opened; i++)
            {
                await Task.Delay(500);
                opened = (JsonSerializer.Deserialize<string>(await core.ExecuteScriptAsync("location.href")) ?? "").Contains("teste.quotadesk");
            }
            check($"ao vivo: pedido normal no chat do {agent} abre na aba Navegador", opened && form.Current.IsBrowser, "aba na frente: " + form.Current.Id);
            using (var picture = form.Capture()) picture.Save(Path.Combine(folder, $"pedido-{agent}.png"), ImageFormat.Png);
            for (var i = 0; i < 120; i++) { if ((await form.EvalAsync(agent, "S.running")) == "false") break; await Task.Delay(500); }
        }
    }
}
