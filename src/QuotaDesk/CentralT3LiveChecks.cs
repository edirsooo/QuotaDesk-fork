using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace AIUsageMonitor;

/// <summary>The rules of the T3 page, without a browser.</summary>
internal static class CentralT3PolicyChecks
{
    internal static IEnumerable<(string Name, bool Ok)> Run()
    {
        var o = new Uri("http://127.0.0.1:3773");
        const string at = "http://127.0.0.1:3773";
        CentralT3Policy.Popup By(string a, bool user = true) => CentralT3Policy.ForPopup(o, a, user, at + "/amb/conversa");
        bool FromPreview(string a) => CentralT3Policy.ForPopup(o, a, true, at + "/api/assets/t/x.html") is CentralT3Policy.Popup.Refuse && CentralT3Policy.ForPopup(o, a, true, "about:srcdoc") is CentralT3Policy.Popup.Refuse && CentralT3Policy.ForPopup(o, a, true, null) is CentralT3Policy.Popup.Refuse;
        yield return ("T3 regra: prévia de agente não troca a página nem abre janela de arquivo, só link da web", FromPreview(at + "/settings") && FromPreview(at + "/api/assets/t/x.png") && CentralT3Policy.ForPopup(o, "https://github.com/", true, "about:srcdoc") is CentralT3Policy.Popup.Browser);
        yield return ("T3 regra: salvar recusa o que a prévia inventa (data: e blob:null)", CentralT3Policy.MaySave(o, at + "/api/assets/t/a.bin") && CentralT3Policy.MaySave(o, "blob:" + at + "/1") && !new[] { "data:application/octet-stream;base64,x", "data:image/png;base64,x", "blob:null/1", "https://x.com/a" }.Any(a => CentralT3Policy.MaySave(o, a)));
        yield return ("T3 regra: dois cancelar seguidos calam os pedidos por 30 s", !CentralT3Host.Insisting(1, DateTime.UnixEpoch, DateTime.UnixEpoch) && CentralT3Host.Insisting(2, DateTime.UnixEpoch, DateTime.UnixEpoch.AddSeconds(29)) && !CentralT3Host.Insisting(2, DateTime.UnixEpoch, DateTime.UnixEpoch.AddSeconds(31)));
        yield return ("T3 regra: link da web clicado abre no navegador", By("https://github.com/a/b/pull/1?x=1#y") == CentralT3Policy.Popup.Browser && By("http://localhost:5173/") == CentralT3Policy.Popup.Browser);
        yield return ("T3 regra: sem clique nada abre", By("https://github.com/", false) == CentralT3Policy.Popup.Refuse && By(at + "/x", false) == CentralT3Policy.Popup.Refuse && By(at + "/api/assets/a/b.png", false) == CentralT3Policy.Popup.Refuse);
        yield return ("T3 regra: só http e https saem", new[] { "file:///c:/x.exe", "javascript:alert(1)", "data:text/html,x", "ms-settings:", "vscode://file/x", "about:blank", "", "x" }.All(a => By(a) == CentralT3Policy.Popup.Refuse));
        yield return ("T3 regra: usuário e senha no endereço não saem", By("https://a:b@github.com/") == CentralT3Policy.Popup.Refuse);
        foreach (var alias in new[] { "http://localhost:3773/api/assets/a/b", "http://[::1]:3773/", "http://127.0.0.2:3773/", "http://a.localhost:3773/", "http://localhost.:3773/", "http://0.0.0.0:3773/", "http://[::ffff:127.0.0.1]:3773/", "http://[::]:3773/", "https://127.0.0.1:3773/", "http://2130706433:3773/", "http://0x7f.1:3773/", "http://0:3773/", "http://127.0.0.1.nip.io:3773/api/assets/a/b", "http://localtest.me:3773/", "http://%31%32%37.0.0.1:3773/" })
            yield return ("T3 regra: o servidor do T3 com outro nome não sai (" + alias + ")", By(alias) is not CentralT3Policy.Popup.Browser);
        yield return ("T3 regra: link de pareamento nunca sai nem navega", new[] { "https://app.t3.codes/pair#token=ABC", "https://x.com/pair?code=1", at + "/pair#token=ABC", at + "/pair?token=ABC", at + "/%70air#token=A", at + "/PAIR#token=A", at + "//pair#token=A", at + "/x/..%2fpair#token=A" }.All(a => By(a) == CentralT3Policy.Popup.Refuse && !CentralT3Policy.MayNavigate(o, a, false)));
        yield return ("T3 regra: telas de aprovação e chamadas do servidor não tomam o lugar do app", new[] { "/oauth/mcp/authorize?x", "/connect-agent", "/connect-agent/x", "/guest/1", "/api/auth/session", "/mcp", "/ws", "/.well-known/x" }.All(p => By(at + p) == CentralT3Policy.Popup.Refuse && !CentralT3Policy.MayNavigate(o, at + p, false)));
        yield return ("T3 regra: páginas do app continuam no lugar", new[] { "/", "/settings/access", "/pairing-guide", "/apis" }.All(p => By(at + p) == CentralT3Policy.Popup.App && CentralT3Policy.MayNavigate(o, at + p, false)));
        yield return ("T3 regra: o app pode ir sozinho para o pareamento, sem código", CentralT3Policy.MayNavigate(o, at + "/pair", false) && !CentralT3Policy.MayNavigate(o, at + "/pair#x", false));
        yield return ("T3 regra: só a Central abre a tela de pareamento por cima da sessão", CentralT3Policy.MayNavigate(o, at + CentralT3Policy.PairingPath, true) && !CentralT3Policy.MayNavigate(o, at + CentralT3Policy.PairingPath, false) && !CentralT3Policy.MayNavigate(o, "https://x.com/", true));
        yield return ("T3 regra: arquivo do servidor abre em janela própria", By(at + "/api/assets/tok.sig/foto.png") == CentralT3Policy.Popup.File && By(at + "/api/assets/../auth/session") != CentralT3Policy.Popup.File && By(at + "/api/assets/%2e%2e/auth") != CentralT3Policy.Popup.File && !CentralT3Policy.MayNavigate(o, at + "/api/assets/t/x.png", false));
        const string mac = "mac-mini.exemplo.ts.net";
        Uri? Asset(string url) => CentralT3FileLinks.AssetAddress(o, mac, url);
        yield return ("T3 arquivo em aba: só ativos da própria origem ou do Mac configurado",
            Asset(at + "/api/assets/claim.sig/painel%20local.html") is not null &&
            Asset($"https://{mac}/api/assets/claim.sig/painel.html") is not null &&
            new[] { "https://outro.ts.net/api/assets/claim.sig/a.html", $"http://{mac}/api/assets/claim.sig/a.html",
                at + "/api/assets/claim.sig/a%2fb.html", at + "/api/assets/claim.sig/a.html?token=abc",
                at + "/api/auth/session", "file:///C:/painel.html" }.All(url => Asset(url) is null));
        yield return ("T3 regra: pedidos e quadros só da própria origem", CentralT3Policy.MayRequest(o, at + "/x") && CentralT3Policy.MayRequest(o, "data:image/png;base64,x") && CentralT3Policy.MayRequest(o, "blob:" + at + "/1") && !CentralT3Policy.MayRequest(o, "blob:null/1") && !CentralT3Policy.MayRequest(o, "https://x.com/a.png") && !CentralT3Policy.MayRequest(o, "http://127.0.0.1:3774/")
            && CentralT3Policy.MayFrame(o, "blob:" + at + "/1") && CentralT3Policy.MayFrame(o, "about:srcdoc") && !CentralT3Policy.MayFrame(o, "blob:null/1") && !CentralT3Policy.MayFrame(o, "http://localhost:3773/") && !CentralT3Policy.MayFrame(o, "https://x.com/"));
        yield return ("T3 regra: ambiente remoto só o nome do Mac no Tailscale, https, sem navegar", CentralT3Policy.EnvironmentHostOf("https://mac-mini.exemplo.ts.net/") == "mac-mini.exemplo.ts.net"
            && new[] { "http://mac.exemplo.ts.net/", "https://exemplo.com/", "https://x.ts.net.evil.com/", "https://a:b@mac.exemplo.ts.net/", "https://mac.exemplo.ts.net:0/", "https://mac.exemplo.ts.net:65536/", "https://-a.ts.net/", null, "" }.All(a => CentralT3Policy.EnvironmentHostOf(a) is null)
            && CentralT3Policy.ToEnvironment("mac.exemplo.ts.net", "https://mac.exemplo.ts.net/.well-known/t3/environment") && CentralT3Policy.ToEnvironment("mac.exemplo.ts.net", "https://MAC.exemplo.ts.net/api/x")
            && !new[] { "http://mac.exemplo.ts.net/", "https://outro.exemplo.ts.net/", "https://mac.exemplo.ts.net.evil.com/", "https://mac.exemplo.ts.net:8443/", "https://u@mac.exemplo.ts.net/" }.Any(a => CentralT3Policy.ToEnvironment("mac.exemplo.ts.net", a))
            && !CentralT3Policy.MayNavigate(o, "https://mac.exemplo.ts.net/", false) && CentralT3Policy.ForPopup(o, "https://mac.exemplo.ts.net/", true, at + "/") is not CentralT3Policy.Popup.App);
        const string secondary = mac + ":8443";
        const string url = "https://" + secondary;
        const string assetPath = "/api/assets/claim.sig/painel.html";
        yield return ("T3 Mac: conserva porta explícita e normaliza 443", MacConfig.Normalize(secondary) == url + "/"
            && CentralT3Policy.EnvironmentHostOf(url + "/") == secondary
            && CentralT3Policy.EnvironmentHostOf("https://" + mac + ":443/") == mac
            && CentralT3Policy.ToEnvironment(mac, "https://" + mac + ":443/"));
        yield return ("T3 Mac: API e arquivos só na porta configurada",
            CentralT3Policy.ToEnvironment(secondary, url + "/.well-known/t3/environment")
            && CentralT3FileLinks.AssetAddress(o, secondary, url + assetPath)?.Port == 8443
            && CentralT3FileLinks.AssetAddress(o, secondary, "https://" + mac + assetPath) is null
            && Asset(url + assetPath) is null);
        var isolated = true;
        foreach (var candidate in new[] { "https://" + mac, "https://" + mac + ":9443", "https://user@" + secondary,
            "http://" + secondary, "https://outro.exemplo.ts.net:8443" })
            isolated &= !CentralT3Policy.ToEnvironment(secondary, candidate);
        yield return ("T3 Mac: rejeita porta, protocolo, usuário e endereço diferentes", isolated);
        yield return ("T3 Mac: a navegação não mistura contas", CentralT3Policy.IsAppPage(new Uri(url), url + "/")
            && !CentralT3Policy.MayNavigate(new Uri(url), "https://" + mac + "/", true));
        // The address rule lives in CentralT3Guide (its own cases run anywhere); here, each address with the answer it must give.
        yield return ("T3 Mac: a regra do endereço dá a resposta esperada para cada endereço (a mesma na Central e no CentralT3Guide)",
            new (string? Address, string? Host)[] { (url + "/", secondary), (url + "/a/b?c#d", secondary), ("https://" + mac + "/", mac), ("https://" + mac + ":443/", mac),
                ("http://" + secondary, null), ("https://mac.exemplo:8443/", null), ("https://u@" + secondary + "/", null), ("https://" + mac + ":0/", null), ("", null), (null, null) }
            .All(c => CentralT3Policy.EnvironmentHostOf(c.Address) == c.Host && CentralT3Guide.Authority(c.Address) == c.Host));
        var macId = Guid.Parse("11111111-2222-3333-4444-555555555555");
        var otherId = Guid.Parse("99999999-2222-3333-4444-555555555555");
        yield return ("T3 Mac na 8443: a conversa é lida só no endereço do próprio T3",
            T3Executor.Read(url + "/" + otherId.ToString("D") + "/thread-1", new Uri(url)) == otherId
            && T3Executor.Read(url + "/" + macId.ToString("D") + "/thread-1", new Uri(url)) == macId
            && T3Executor.Read("https://" + mac + "/" + macId.ToString("D") + "/thread-1", new Uri(url)) is null);
        yield return ("T3 Mac na 8443: a página de aviso (data:) não é conversa de ninguém e «Tentar de novo» é do próprio T3",
            T3Executor.Read("data:text/html;charset=utf-8;base64,PGh0bWw+", new Uri(url)) is null
            && T3Executor.Read("about:blank", new Uri(url)) is null
            && CentralT3Guide.Page("t", "m", url + "/x").Contains("href='" + url + "/'", StringComparison.Ordinal));
        // The notice loaded again (reload button, F5, Ctrl+R) is "try again", with the Central's own
        // filter (OpensWindow) saying what is allowed; its link to the Configurações is never an address to visit or keep.
        const string notice = "data:text/html;charset=utf-8;base64,PGh0bWw+";
        yield return ("T3 Mac: o filtro das abas recusa «data:», então o aviso só passa pedido e, recarregado, vira nova tentativa",
            !CentralForm.OpensWindow(notice)
            && CentralT3Guide.Navigation(true, false, notice, CentralForm.OpensWindow(notice)) == CentralT3Guide.NoticeNav.Show
            && CentralT3Guide.Navigation(false, true, notice, CentralForm.OpensWindow(notice)) == CentralT3Guide.NoticeNav.Retry
            && CentralT3Guide.Navigation(false, false, notice, CentralForm.OpensWindow(notice)) == CentralT3Guide.NoticeNav.Refuse
            && CentralT3Guide.Navigation(false, true, url + "/", CentralForm.OpensWindow(url + "/")) == CentralT3Guide.NoticeNav.Web);
        yield return ("T3 Mac: o link «Abrir Configurações» do aviso não é página, nem conversa, nem entra no histórico",
            CentralT3Guide.Navigation(false, true, CentralT3Guide.SettingsLink, CentralForm.OpensWindow(CentralT3Guide.SettingsLink)) == CentralT3Guide.NoticeNav.Settings
            && CentralBrowserStore.SanitizeForHistory(CentralT3Guide.SettingsLink) is null && CentralBrowserStore.SanitizeForHistory(notice) is null
            && CentralT3Policy.EnvironmentHostOf(CentralT3Guide.SettingsLink) is null);
        yield return ("T3 Mac: sem endereço que a aba abra, a aba não guarda endereço nenhum e a caixa fica vazia",
            CentralT3Guide.NoticeAddress("http://" + secondary) == "" && CentralT3Guide.NoticeAddress(url + "/x") == url + "/" && CentralForm.OpensWindow("about:blank"));
        yield return ("T3 regra: microfone e colar só para o T3; câmera, local e avisos não", CentralT3Policy.MayUse(o, at, CoreWebView2PermissionKind.Microphone) && CentralT3Policy.MayUse(o, at + "/", CoreWebView2PermissionKind.ClipboardRead) && !CentralT3Policy.MayUse(o, "https://x.com", CoreWebView2PermissionKind.Microphone)
            && !new[] { CoreWebView2PermissionKind.Camera, CoreWebView2PermissionKind.Geolocation, CoreWebView2PermissionKind.Notifications, CoreWebView2PermissionKind.FileReadWrite }.Any(k => CentralT3Policy.MayUse(o, at, k)));
        yield return ("T3 regra: nome de arquivo seguro para salvar", CentralT3Policy.SafeName(@"C:\x\..\a<b>:c.png") is var n && n.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 && n.EndsWith(".png", StringComparison.Ordinal) && CentralT3Policy.SafeName("..") == "arquivo" && CentralT3Policy.SafeName(null) == "arquivo" && CentralT3Policy.SafeName(new string('a', 400) + ".md") is { Length: <= 120 } l && l.EndsWith(".md", StringComparison.Ordinal));
        yield return ("T3 regra: o pareamento pede leitura de arquivos e nunca aparelhos, T3 Connect ou manutenção", CentralT3Policy.Scopes.Contains("filesystem:read") && CentralT3Policy.Scopes.Distinct().Count() == 11 && !CentralT3Policy.Scopes.Any(s => s.StartsWith("access:", StringComparison.Ordinal) || s.StartsWith("relay:", StringComparison.Ordinal) || s.StartsWith("environment:", StringComparison.Ordinal)));
        yield return ("T3 regra: comando de pareamento recusa caminho estranho ou que não existe", CentralT3Policy.PairCommand(@"C:\nada\t3.cmd") is null && CentralT3Policy.PairCommand("C:\\a\" & calc & \"\\t3.cmd") is null);
        DateTime since = default, last = default;
        var t = new DateTime(2026, 11, 29, 0, 0, 0, DateTimeKind.Utc);
        var early = CentralT3Host.HungTooLong(ref since, ref last, t) || CentralT3Host.HungTooLong(ref since, ref last, t.AddSeconds(10)) || CentralT3Host.HungTooLong(ref since, ref last, t.AddSeconds(25));
        var late = CentralT3Host.HungTooLong(ref since, ref last, t.AddSeconds(31));
        var fresh = CentralT3Host.HungTooLong(ref since, ref last, t.AddMinutes(5));
        yield return ("T3 regra: engasgo curto não derruba a página, travamento de 30 s sim", !early && late && !fresh);
        var past = new Queue<DateTime>();
        yield return ("T3 regra: volta sozinha no máximo 3 vezes por minuto", Enumerable.Range(0, 3).All(i => CentralT3Host.MayComeBack(past, t.AddSeconds(i))) && !CentralT3Host.MayComeBack(past, t.AddSeconds(5)) && CentralT3Host.MayComeBack(past, t.AddSeconds(64)));
    }
}

/// <summary>
/// --t3-check &lt;pasta&gt;: the real WebView2 with the Central's own rules in front of a server of its own (never
/// the user's T3, nor the paired profile). Links are recorded, nothing opens; the microphone is Chromium's simulated one.
/// </summary>
internal static class CentralT3LiveChecks
{
    private const string Page = """
        <!doctype html><meta charset=utf-8><title>app</title><style>a,button{display:block;height:22px}</style>
        <a id=ext href="https://example.com/pagina" target=_blank>a</a><a id=top href="https://example.com/mesma">b</a>
        <a id=pair href="/pair#token=ROUBO" target=_blank>c</a><a id=pairtop href="/pair#token=ROUBO">d</a><a id=oauth href="/oauth/mcp/authorize" target=_blank>e</a>
        <a id=file href="/api/assets/tok/foto.svg" target=_blank>f</a><a id=att href="/api/assets/tok/anexo.bin" target=_blank>g</a>
        <a id=blob>h</a><a id=alias href="" target=_blank>i</a><a id=app href="/outra" target=_blank>j</a><button id=mic>k</button><button id=login>l</button><button data-testid=sidebar-working-shelf-toggle><span>Trabalhando</span></button><div data-sidebar-row><span id=bola class="inline-flex font-medium text-info-foreground"><svg width=9 height=9></svg>3min</span></div><a id=sumiu href="/api/assets/tok/sumiu.png" target=_blank>m</a>
        <div role=dialog><div><input data-slot=autocomplete-input id=campo aria-describedby=enviar><button id=enviar onclick="enviados++"><span id=rotulo>Adicionar</span></button></div><div id=rodape data-slot=command-footer>x</div></div>
        <a id=localChip class=chat-markdown-file-link data-markdown-copy=test><span>painel local</span></a>
        <button id=remoteChip class=chat-markdown-file-link data-markdown-copy=test><span>painel remoto</span></button>
        <script type=module src="/assets/diffRendering-DymrpUg7.js"></script>
        <script>
        window.enviados=0;document.documentElement.lang='pt-BR';
        blob.href=URL.createObjectURL(new Blob(['ola'],{type:'text/plain'}));blob.download='nota.txt';
        alias.href='http://localhost:'+location.port+'/api/assets/tok/foto.svg';
        login.onclick=async()=>{const t=window.open('','_blank');await fetch('/vazio');t?t.location.href='https://example.com/entrar':window.open('https://example.com/entrar','_blank','noopener,noreferrer')};
        mic.onclick=()=>navigator.mediaDevices.getUserMedia({audio:true}).then(s=>{s.getTracks().forEach(t=>t.stop());window.micOk='sim'},e=>window.micOk='nao:'+e.name);
        let localPath = __LOCAL_TEST_PATH__;
        localChip.setAttribute("href", localPath);
        window.panelOpens = 0;
        function fileChip(chip, path) {
            chip["__reactFiber$test"]={ memoizedProps: {
                targetPath: path, iconPath: path, workspaceRelativePath: "painel.html",
                threadRef: { environmentId: "fixture", threadId: "thread" },
                resolveCopyPaths: async () => ({fullPath:path})
            }};
            chip.onclick = event => { event.preventDefault(); panelOpens++; };
            chip.oncontextmenu = event => {
                event.preventDefault();
                document.querySelector('[data-context-menu]')?.remove();
                const menu = document.createElement('div');
                menu.setAttribute('role','menu');
                menu.dataset.contextMenu='true'; menu.dataset.level='0';
                menu.style.cssText='position:fixed; top:120px; left:400px; width:260px; z-index:10; background:white';
                const list = document.createElement('div');
                for (const label of ['Abrir no navegador integrado','Baixar','Copiar caminho relativo','Copiar caminho completo']) {
                    const button = document.createElement('button');
                    button.type='button'; button.tabIndex=-1; button.setAttribute('role','menuitem');
                    button.className='t3-menu-item';
                    const text = document.createElement('span'); text.className='truncate'; text.textContent=label;
                    button.append(text); list.append(button);
                }
                menu.append(list); document.body.append(menu);
                menu.onkeydown = e => { if(e.key==='Escape') menu.remove(); };
            };
        }
        fileChip(localChip, localPath);
        fileChip(remoteChip, '/Users/fixture/Projeto/painel.html');
        </script>
        """;

    internal static int Run(string folder)
    {
        Directory.CreateDirectory(folder);
        var localPath = Path.GetFullPath(Path.Combine(folder, "painel ç # local.html"));
        File.WriteAllText(localPath, "<title>Painel local</title>");
        Environment.SetEnvironmentVariable("WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS", "--use-fake-device-for-media-stream --mute-audio");
        var log = new StringBuilder();
        var failed = 0;
        void Check(string name, bool ok) { log.AppendLine((ok ? "ok   " : "FAIL ") + name); if (!ok) failed++; }
        using var server = new HttpListener();
        var port = 0;
        for (var p = 38773; p < 38800 && port == 0; p++)
            try { server.Prefixes.Clear(); server.Prefixes.Add($"http://127.0.0.1:{p}/"); server.Start(); port = p; } catch (HttpListenerException) { }
        var hits = new System.Collections.Concurrent.ConcurrentQueue<string>();
        _ = Task.Run(async () =>
        {
            while (server.IsListening)
            {
                HttpListenerContext call;
                try { call = await server.GetContextAsync(); } catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException or InvalidOperationException) { return; }
                var path = call.Request.Url!.AbsolutePath;
                hits.Enqueue(path);
                var (type, body) = path switch
                {
                    "/api/assets/tok/foto.svg" => ("image/svg+xml", Encoding.UTF8.GetBytes("<svg xmlns='http://www.w3.org/2000/svg' width='400' height='300'><rect width='400' height='300' fill='#2a7'/></svg>")),
                    "/api/assets/tok/anexo.bin" => ("application/octet-stream", Encoding.UTF8.GetBytes("anexo")),
                    "/api/assets/tok/doc.pdf" => ("application/pdf", Pdf()),
                    "/api/assets/tok/previa.html" => ("text/html; charset=utf-8", Encoding.UTF8.GetBytes("<body style='margin:0;background:#ddd'><a id=x href='/outra' target=_blank style='display:block;height:40px'>app</a><a href='/api/assets/tok/foto.svg' target=_blank style='display:block;height:40px'>arquivo</a><a href='https://example.com/da-previa' target=_blank style='display:block;height:40px'>web</a><script>function b(u){const a=document.createElement('a');a.href=u;a.download='Setup.exe';document.body.append(a);a.click()}b('data:application/octet-stream;base64,TVqQ');b('data:image/png;base64,TVqQ');b(URL.createObjectURL(new Blob(['x'])));</script>")),
                    "/mic" => ("text/html", Encoding.UTF8.GetBytes("<body onload=\"navigator.mediaDevices.getUserMedia({audio:true}).then(()=>parent.frameMic='sim',e=>parent.frameMic='nao')\">")),
                    "/fala" => ("text/html", Encoding.UTF8.GetBytes("<script>try{chrome.webview.postMessage(JSON.stringify({t:'pasta',id:1,v:'~/'}))}catch{}</script>")),
                    "/assets/diffRendering-DymrpUg7.js" => ("text/javascript", Encoding.UTF8.GetBytes("""
                        export const AC = {};
                        export const Li = () => ({httpBaseUrl: location.origin});
                        export const Xr = {createUrl: input => input};
                        export const sT = async (_, input) => input.input.resource.path === "/Users/fixture/Projeto/painel.html" &&
                            input.input.resource._tag === "workspace-file" ? {_tag:"Success",value:{relativeUrl:"/api/assets/tok/painel.html"}} : {_tag:"Failure"};
                        """)),
                    "/" or "/outra" => ("text/html; charset=utf-8",
                        Encoding.UTF8.GetBytes(Page.Replace("__LOCAL_TEST_PATH__", JsonSerializer.Serialize(localPath), StringComparison.Ordinal))),
                    _ => ("text/html; charset=utf-8", Encoding.UTF8.GetBytes("<title>tela:" + path + "</title>"))
                };
                try
                {
                    if (path.EndsWith("sumiu.png", StringComparison.Ordinal)) call.Response.StatusCode = 404;
                    call.Response.ContentType = type;
                    if (path.EndsWith("previa.html", StringComparison.Ordinal)) call.Response.AddHeader("Content-Security-Policy", "sandbox allow-scripts allow-forms allow-popups allow-downloads");
                    if (path.EndsWith(".bin", StringComparison.Ordinal)) call.Response.AddHeader("Content-Disposition", "attachment; filename=\"anexo.bin\"");
                    call.Response.OutputStream.Write(body);
                    call.Response.Close();
                }
                catch (Exception ex) when (ex is HttpListenerException or InvalidOperationException) { }
            }
        });

        using var raw = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        raw.Start();
        var rawPort = ((IPEndPoint)raw.LocalEndpoint).Port;
        var origin = new Uri($"http://127.0.0.1:{port}");
        var opened = new List<string>();
        var localActions = new List<(CentralPath File, bool Outside)>();
        var assetTabs = new List<CentralT3Asset>();
        var asked = new List<string>();
        var told = new List<string>();
        string? answer = null;
        var alive = true;
        var folders = new List<string>();
        string? folderAnswer = null;
        var sync = Path.Combine(folder, "sinc-" + Guid.NewGuid().ToString("N")[..6]);
        Directory.CreateDirectory(sync);
        var prefs = Path.Combine(sync, "prefs", "client-settings.json");
        Directory.CreateDirectory(Path.GetDirectoryName(prefs)!);
        File.WriteAllText(prefs, """{"language":"pt-BR","fontSizeInterface":18,"fontSizePrompt":15,"fontSizeCode":14,"fontSizeTerminal":13,"notificationMode":"notifications"}""");
        File.WriteAllText(Path.Combine(sync, "sincronia-app.json"), """{"t3code:theme":{"v":"ocean","t":1000}}""");
        var look = Path.Combine(folder, "barra-" + Guid.NewGuid().ToString("N")[..6] + ".css");
        var found = new CentralT3Discovery.T3Found(CentralT3Discovery.T3State.Ready, "", origin, Guid.NewGuid(), "0.1.13", 2, Environment.ProcessId, DateTime.UnixEpoch);
        using var form = new Form { Size = new Size(900, 700), StartPosition = FormStartPosition.Manual, Location = new Point(-32000, -32000), ShowInTaskbar = false };
        var host = new CentralT3Host
        {
            Dock = DockStyle.Fill,
            ProfileRoot = Path.Combine(folder, "perfil-" + Guid.NewGuid().ToString("N")[..8]),
            OpenLink = opened.Add,
            OpenLocalFile = (file, outside) => localActions.Add((file, outside)),
            OpenAssetTab = assetTabs.Add,
            AskWhere = (_, name) => { asked.Add(name); return answer; },
            Tell = (_, text, ok) => told.Add((ok ? "ok " : "erro ") + text),
            Find = _ => Task.FromResult(alive ? found : found with { State = CentralT3Discovery.T3State.Stale, Origin = null }),
            Owned = _ => alive,
            LookFile = look,
            SyncFolder = sync,
            SettingsFile = prefs,
            AskFolder = (_, start) => { folders.Add(start); return folderAnswer; }
        };
        form.Controls.Add(host);
        form.Shown += async (_, _) =>
        {
            try { await Scene(); }
            catch (Exception ex) { Check("cena inteira: " + ex.GetType().Name + " " + ex.Message, false); }
            File.WriteAllText(Path.Combine(folder, "t3-check.txt"), log.ToString() + (failed == 0 ? "TUDO OK" : $"{failed} FALHA(S)"));
            form.Close();
        };
        Application.Run(form);
        server.Stop();
        return failed == 0 ? 0 : 1;

        WebView2? View() => (WebView2?)typeof(CentralT3Host).GetField("_view", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(host);

        async Task<bool> Until(Func<bool> ok, int ms = 8000)
        {
            for (var left = ms; left > 0; left -= 100) { if (ok()) return true; await Task.Delay(100); }
            return ok();
        }

        async Task<string> Js(string code) => View()?.CoreWebView2 is { } c ? await c.ExecuteScriptAsync(code) : "";

        // A click like the user's: through the browser's input, so it counts as a gesture.
        async Task Click(string id, string button = "left", int modifiers = 0)
        {
            var rect = JsonDocument.Parse(await Js($"(()=>{{const r=document.getElementById('{id}').getBoundingClientRect();return [r.left+4,r.top+8]}})()")).RootElement;
            string N(int i) => rect[i].GetDouble().ToString(System.Globalization.CultureInfo.InvariantCulture);
            foreach (var kind in new[] { "mousePressed", "mouseReleased" })
                await View()!.CoreWebView2.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", $"{{\"type\":\"{kind}\",\"x\":{N(0)},\"y\":{N(1)},\"button\":\"{button}\",\"modifiers\":{modifiers},\"clickCount\":1}}");
            await Task.Delay(700);
        }

        async Task<bool> OnApp() => (await Js("location.pathname+location.hash")) == "\"/\"";

        async Task ClickAt(int y)
        {
            var width = int.Parse(await Js("innerWidth"));
            foreach (var kind in new[] { "mousePressed", "mouseReleased" })
                await View()!.CoreWebView2.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", $"{{\"type\":\"{kind}\",\"x\":{width - 290},\"y\":{y},\"button\":\"left\",\"clickCount\":1}}");
            await Task.Delay(700);
        }

        async Task Scene()
        {
            host.Fit(1);
            host.Activate();
            Check("a página abre", await Until(() => View() is { Visible: true, CoreWebView2: not null }, 20000));
            await Until(() => hits.Contains("/"));
            await Task.Delay(500);

            async Task<string> Emoji() => await Js("getComputedStyle(document.querySelector('[data-testid=sidebar-working-shelf-toggle]>span'),'::before').content");
            async Task<bool> Soon(Func<Task<bool>> ok) { for (var i = 0; i < 80; i++) { if (await ok()) return true; await Task.Delay(100); } return false; }
            await Click("localChip");
            Check("links do chat: clique normal mantém a ação do painel do T3", await Js("panelOpens") == "1" && localActions.Count == 0);
            await Click("localChip", modifiers: 2);
            await Click("localChip", button: "middle");
            Check("links do chat: Ctrl+clique e botão do meio pedem aba local",
                localActions.Count == 2 && localActions.All(action => action.File.Path == localPath && !action.Outside)
                && await Js("panelOpens") == "1");
            await Click("localChip", button: "right");
            Check("links do chat: dois itens com o estilo do menu do T3", await Soon(async () => await Js("""
                [...document.querySelectorAll('[data-quotadesk-file-action]')].map(b=>b.className+':'+b.textContent).join('|')
                """) == "\"t3-menu-item:Abrir em nova aba da Central|t3-menu-item:Abrir fora do QuotaDesk\""));
            await Js("""
                let outsideOption = document.querySelector('[data-quotadesk-file-action="outside"]');
                if(outsideOption) { outsideOption.id = 'outsideOption'; outsideOption.click(); }
                localChip.dispatchEvent(new MouseEvent('click',{bubbles:true,ctrlKey:true}));
                chrome.webview.postMessage(JSON.stringify([7,'asset',location.origin+'/api/assets/tok/painel.html']));
                """);
            await Task.Delay(250);
            Check("links do chat: clique sintético e mensagem direta não abrem nada", localActions.Count == 2 && assetTabs.Count == 0);
            if (await Js("!!document.getElementById('outsideOption')") == "true") await Click("outsideOption");
            Check("links do chat: item Abrir fora envia o arquivo local escolhido", localActions.Count == 3 && localActions[2].Outside);
            await Click("remoteChip", button: "right");
            Check("links do chat: fora do QuotaDesk fica oculto no arquivo remoto", await Soon(async () => await Js("""
                !!document.querySelector('[data-quotadesk-file-action="tab"]')?.title &&
                !document.querySelector('[data-quotadesk-file-action="outside"]')
                """) == "true"));
            await Js("""
                const remoteOption = document.querySelector('[data-quotadesk-file-action="tab"]');
                if(remoteOption) remoteOption.id = 'remoteOption';
                """);
            if (await Js("!!document.getElementById('remoteOption')") == "true") await Click("remoteOption");
            Check("links do chat: URL assinada do T3 vai para a aba da Central",
                await Until(() => assetTabs.Count == 1, 2500) && assetTabs[0].Address.AbsolutePath == "/api/assets/tok/painel.html");
            Check("barra do T3: emoji na página da Central", (await Emoji()).Contains("🤖", StringComparison.Ordinal));
            Check("barra do T3: bolinha piscando no lugar do ícone", await Js("getComputedStyle(bola,'::before').animationName+'|'+getComputedStyle(bola.querySelector('svg')).display") == "\"barra-t3-pisca|none\"");
            await Js("window.antes=1");
            File.WriteAllText(look, "[data-testid=sidebar-working-shelf-toggle]>span::before{content:'ALFA'}");
            Check("barra do T3: folha da pessoa vale ao vivo, sem recarregar", await Soon(async () => (await Emoji()).Contains("ALFA", StringComparison.Ordinal)) && await Js("window.antes") == "1");
            File.WriteAllText(look, "@import 'https://example.com/x.css';[data-testid=sidebar-working-shelf-toggle]>span::before{content:'BETA'}");
            Check("barra do T3: folha que carrega de fora é recusada e vale a de fábrica", await Soon(async () => (await Emoji()).Contains("🤖", StringComparison.Ordinal)));
            File.WriteAllText(look, "[data-testid=sidebar-working-shelf-toggle]>span::before{content:'GAMA'}");
            await Soon(async () => (await Emoji()).Contains("GAMA", StringComparison.Ordinal));
            await Js("location.reload()");
            Check("barra do T3: continua depois de recarregar", await Soon(async () => await Js("window.antes===undefined&&document.readyState==='complete'") == "true" && (await Emoji()).Contains("GAMA", StringComparison.Ordinal)));
            await Task.Delay(500);

            // ---- the bridge with the T3 app (folder window, preferences, theme)
            async Task<string> Local(string key) => await Js($"localStorage.getItem('{key}')");
            const string cfg = "t3code:client-settings:v1";
            var appSide = Path.Combine(sync, "sincronia-app.json");
            var centralSide = Path.Combine(sync, "sincronia-central.json");
            void Swap(string file, string text) { File.WriteAllText(file + ".novo", text); File.Move(file + ".novo", file, true); }
            string Text(string file) { try { return File.Exists(file) ? File.ReadAllText(file) : ""; } catch (IOException) { return ""; } }
            Check("sincronia: ao abrir, a página recebe as preferências do app", await Soon(async () =>
                (await Local(cfg)) is { } s0 && s0.Contains("fontSizeInterface\\\":18") && s0.Contains("fontSizePrompt\\\":15") &&
                s0.Contains("fontSizeCode\\\":14") && s0.Contains("fontSizeTerminal\\\":13") && !s0.Contains("notificationMode")));
            Check("sincronia: ao abrir, a página recebe o tema do app", await Soon(async () => await Local("t3code:theme") == "\"ocean\""));
            await Js("window.eventos=[];addEventListener('storage',e=>eventos.push(e.key+'='+e.newValue))");
            Swap(appSide, """{"t3code:theme":{"v":"ember","t":2000}}""");
            Check("sincronia: tema trocado no app vale na Central na hora", await Soon(async () => await Local("t3code:theme") == "\"ember\"") && (await Js("eventos.join()")).Contains("t3code:theme=ember"));
            Swap(prefs, """{"language":"pt-BR","fontSizeInterface":20,"fontSizePrompt":17,"fontSizeCode":16,"fontSizeTerminal":15,"notificationMode":"notifications"}""");
            Check("sincronia: preferência trocada no app vale na Central na hora", await Soon(async () =>
                (await Local(cfg)) is { } s1 && s1.Contains("fontSizeInterface\\\":20") && s1.Contains("fontSizePrompt\\\":17") &&
                s1.Contains("fontSizeCode\\\":16") && s1.Contains("fontSizeTerminal\\\":15")) && (await Js("eventos.join()")).Contains(cfg));
            await Js($"localStorage.setItem('{cfg}',JSON.stringify({{...JSON.parse(localStorage.getItem('{cfg}')),language:'en',fontSizeInterface:19,fontSizePrompt:16,fontSizeCode:15,fontSizeTerminal:14,notificationMode:'off'}}))");
            Check("sincronia: preferência trocada na Central vai para o arquivo do app", await Until(() =>
                Text(prefs) is { } pt && pt.Contains("\"language\":\"en\"") && pt.Contains("\"fontSizeInterface\":19") &&
                pt.Contains("\"fontSizePrompt\":16") && pt.Contains("\"fontSizeCode\":15") && pt.Contains("\"fontSizeTerminal\":14")) && Text(prefs).Contains("\"notificationMode\":\"notifications\""));
            await Js("localStorage.setItem('t3code:theme','grove');localStorage.setItem('t3code:typography-advanced','true');localStorage.setItem('t3code:composer-drafts:v1','x');localStorage.setItem('t3code:cloud-auth','x');sessionStorage.setItem('t3code:theme-halves:v1','x')");
            Check("sincronia: tema e tipografia avançada trocados na Central saem para o app", await Until(() =>
                CentralT3Sync.Read(Text(centralSide)) is var cs &&
                cs.TryGetValue("t3code:theme", out var e) && e.Value == "grove" && e.Time > 2000 &&
                cs.TryGetValue("t3code:typography-advanced", out var ta) && ta.Value == "true"));
            await Task.Delay(300);
            Check("sincronia: rascunho, sessão e o que não é combinado não saem", !Text(centralSide).Contains("draft") && !Text(centralSide).Contains("auth") && !Text(centralSide).Contains("halves"));
            Swap(appSide, """{"t3code:theme":{"v":"iris","t":3000}}""");
            await Task.Delay(900);
            Check("sincronia: notícia velha do app não desfaz a troca mais nova", await Local("t3code:theme") == "\"grove\"");
            await Js("localStorage.removeItem('t3code:theme')");
            Check("sincronia: tema removido também sai", await Until(() => CentralT3Sync.Read(Text(centralSide)).TryGetValue("t3code:theme", out var e) && e.Value is null));
            Swap(prefs, "{ quebrado");
            await Js($"localStorage.setItem('{cfg}',JSON.stringify({{...JSON.parse(localStorage.getItem('{cfg}')),language:'fr'}}))");
            await Task.Delay(900);
            Check("sincronia: arquivo do app ilegível não é reescrito nem vai para a página", Text(prefs) == "{ quebrado" && (await Local(cfg)).Contains("fr"));

            Check("pasta: sem caminho no campo não há botão", await Js("document.querySelector('[data-quotadesk-pasta]')===null") == "true");
            async Task Type(string v, string label) => await Js($"document.getElementById('rotulo').textContent={JsonSerializer.Serialize(label)};campo.value={JsonSerializer.Serialize(v)};campo.dispatchEvent(new Event('input',{{bubbles:true}}))");
            await Type("~/", "Adicionar");
            Check("pasta: o botão aparece no rodapé da janela do T3", await Soon(async () => await Js("document.querySelector('#rodape>[data-quotadesk-pasta]')?.textContent") == "\"Abrir no Explorador de Arquivos\""));
            await Js("document.querySelector('[data-quotadesk-pasta]').click()");
            await Task.Delay(400);
            Check("pasta: clique feito por script não abre janela", folders.Count == 0);
            await Js("{const f=document.createElement('iframe');f.src='/fala';document.body.append(f)}");
            await Task.Delay(900);
            Check("pasta: quadro dentro da página não tem voz", folders.Count == 0);
            await Js("document.querySelector('[data-quotadesk-pasta]').id='pasta'");
            await Click("pasta");
            Check("pasta: cancelar não muda nada", folders.Count == 1 && await Js("campo.value") == "\"~/\"" && await Js("window.enviados") == "0");
            folderAnswer = @"E:\Pasta & Nome\Teste 'á'";
            await Click("pasta");
            Check("pasta: a escolhida entra no campo do T3", await Soon(async () => await Js("campo.value") == JsonSerializer.Serialize(folderAnswer + "\\").Replace("\\u0026", "&").Replace("\\u0027", "'").Replace("\\u00E1", "á")));
            Check("pasta: com 'Adicionar' o projeto é adicionado, uma vez só", await Soon(async () => await Js("window.enviados") == "1"));
            await Task.Delay(1200);
            Check("pasta: não repete", await Js("window.enviados") == "1" && folders.Count == 2);
            await Type("C:/", "Clonar");
            await Click("pasta");
            await Task.Delay(1500);
            Check("pasta: ao clonar, só preenche; a pessoa confirma", folders.Count == 3 && await Js("window.enviados") == "1" && (await Js("campo.value")).Contains("Teste"));
            await Type("C:/", "Adicionar");
            await Js("campo.addEventListener('input',()=>{rotulo.textContent='Criar e adicionar'},{once:true})");
            await Click("pasta");
            await Task.Delay(1500);
            Check("pasta: se o T3 não vê a pasta ('Criar e adicionar'), nada é enviado", folders.Count == 4 && await Js("window.enviados") == "1");
            await Type("https://github.com/a/b", "Continuar");
            Check("pasta: some fora da escolha de pasta", await Soon(async () => await Js("document.querySelector('[data-quotadesk-pasta]')===null") == "true"));

            await Click("ext");
            Check("link em nova aba vai para o navegador", opened.SequenceEqual(["https://example.com/pagina"]) && await OnApp());
            await Click("top");
            Check("link na mesma aba vai para o navegador e o app fica", opened.LastOrDefault() == "https://example.com/mesma" && opened.Count == 2 && await OnApp());
            await Js("setTimeout(()=>window.open('https://example.com/sozinho'),7000)");   // past the gesture of the last click
            await Task.Delay(8000);
            Check("abrir janela sem clique não sai", opened.Count == 2);
            await Js("setTimeout(()=>{location.href='https://example.com/sozinho2'},7000)");
            await Task.Delay(8000);
            Check("a página não muda de endereço sozinha", opened.Count == 2 && await OnApp());
            await Js("window.marca=1");   // a page that was left and came back would lose it
            await Click("pair");
            await Click("pairtop");
            Check("link de pareamento não troca a sessão", await OnApp() && await Js("window.marca") == "1" && opened.Count == 2);
            await Click("oauth");
            Check("tela de aprovação de agente externo não abre", await OnApp() && await Js("window.marca") == "1" && opened.Count == 2);
            await Click("alias");
            Check("arquivo assinado do T3 por outro nome não sai para o navegador", opened.Count == 2 && host.FileWindow is null);

            await Click("file");
            Check("arquivo abre em janela própria e o app fica", await Until(() => host.FileWindow is { Visible: true }) && await OnApp());
            host.FileWindow?.Close();

            answer = Path.Combine(folder, "salvo-" + Guid.NewGuid().ToString("N")[..6] + ".bin");
            await Click("att");
            var first = answer;
            Check("anexo pergunta onde salvar e grava", await Until(() => File.Exists(first) && new FileInfo(first).Length == 5) && asked.LastOrDefault() == "anexo.bin" && await OnApp());
            Check("anexo salvo avisa onde ficou e não deixa janela vazia", await Until(() => told.Count == 1 && told[0].StartsWith("ok ", StringComparison.Ordinal)) && host.FileWindow is null);
            await Click("sumiu");
            Check("arquivo que não existe mais mostra o aviso", await Until(() => host.FileWindow is { Visible: true } w && w.Text.Contains("não disponível", StringComparison.Ordinal)));
            host.FileWindow?.Close();
            var links = opened.Count;
            await Click("login");
            Check("entrar num provedor abre no navegador", await Until(() => opened.Count == links + 1) && opened.Last() == "https://example.com/entrar");

            // A preview written by an agent, in the same sandbox T3 uses.
            var questions = asked.Count;
            links = opened.Count;
            await Js("window.marca=2;window.previa=document.createElement('iframe');previa.sandbox='allow-scripts allow-forms allow-popups allow-downloads';previa.style='position:fixed;right:0;top:0;width:300px;height:200px;border:0';previa.src='/api/assets/tok/previa.html';document.body.append(previa)");
            await Task.Delay(1500);
            Check("prévia não abre 'salvar' sozinha", asked.Count == questions);
            await ClickAt(20);
            Check("prévia não troca a página do T3", await OnApp() && await Js("window.marca") == "2" && opened.Count == links);
            await ClickAt(60);
            Check("prévia não abre a janela de arquivo", host.FileWindow is null && asked.Count == questions);
            await ClickAt(100);
            Check("link da web dentro da prévia abre no navegador", opened.Count == links + 1 && opened.Last() == "https://example.com/da-previa");
            await Js("previa.remove()");
            foreach (var (name, where) in new[] { ("página", "window"), ("prévia", "frame") })
            {
                var open = $"new Promise(r=>{{try{{const w=new WebSocket('ws://localhost:{rawPort}/ws');w.onopen=()=>r('abriu');w.onerror=()=>r('nao');setTimeout(()=>r('tempo'),3000)}}catch(e){{r('nao')}}}})";
                await Js(where == "window" ? $"window.ws='';{open}.then(x=>window.ws=x)" : $"window.ws='';{{const f=document.createElement('iframe');f.sandbox='allow-scripts';f.srcdoc=\"<script>{open}.then(x=>parent.postMessage(x,'*'))<\\/script>\";onmessage=e=>window.ws=e.data;document.body.append(f)}}");
                await Task.Delay(3500);
                Check($"{name} não fala com outro endereço por WebSocket", (await Js("window.ws")) is "\"nao\"" or "\"tempo\"" && !raw.Pending());
            }

            answer = null;
            var before = asked.Count;
            await Click("blob");
            Check("cancelar o salvar não grava nada", await Until(() => asked.Count == before + 1) && asked.LastOrDefault() == "nota.txt");
            answer = Path.Combine(folder, "nota-" + Guid.NewGuid().ToString("N")[..6] + ".txt");
            var second = answer;
            await Click("blob");
            Check("salvar arquivo feito pela página", await Until(() => File.Exists(second) && File.ReadAllText(second) == "ola"));

            await Click("mic");
            Check("ditado: o T3 pode usar o microfone", await WaitJs("window.micOk", "\"sim\""));
            await Js("window.frameMic='';{const f=document.createElement('iframe');f.allow='microphone';f.src='/mic';document.body.append(f)}");
            Check("prévia dentro da página não herda o microfone", await WaitJs("window.frameMic", "\"nao\""));
            await Js("window.foto='';{const i=new Image();i.onload=()=>window.foto='sim';i.onerror=()=>window.foto='nao';i.src='/api/assets/tok/foto.svg'}");
            Check("imagem do servidor aparece", await WaitJs("window.foto", "\"sim\""));
            await Js("window.fora='';{const i=new Image();i.onload=()=>window.fora='sim';i.onerror=()=>window.fora='nao';i.src='https://example.com/favicon.ico'}");
            Check("imagem de fora continua bloqueada", await WaitJs("window.fora", "\"nao\""));

            await Js("{document.body.innerHTML='';const f=document.createElement('iframe');f.style='position:fixed;inset:0;width:100%;height:100%';f.src='/api/assets/tok/doc.pdf';document.body.append(f)}");
            await Task.Delay(3000);
            await using (var png = File.Create(Path.Combine(folder, "pdf.png"))) await View()!.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, png);

            host.Reload();
            await Task.Delay(1200);
            Check("Recarregar volta ao app", await OnApp() && await Js("!!document.getElementById('ext')") == "true");
            host.ShowPairing(View()!.CoreWebView2, origin);
            await Task.Delay(1200);
            Check("Parear de novo abre a tela de pareamento por cima da sessão", hits.Contains("/pair") && (await Js("location.pathname")) == "\"/pair\"");
            host.Reload();
            await Task.Delay(1200);
            Check("Recarregar sai do pareamento", await OnApp());
            await Click("app");
            Check("página do próprio app abre no lugar", (await Js("location.pathname")) == "\"/outra\"");
            host.Reload();
            await Task.Delay(1200);
            Check("Recarregar fica na mesma conversa", (await Js("location.pathname")) == "\"/outra\"");

            alive = false;
            Check("T3 fechou: a página sai", await Until(() => View() is null, 9000));
            await Task.Delay(4000);   // at least one quiet look that finds a stale record
            alive = true;
            Check("T3 voltou (mesmo depois de um registro velho): a página volta sozinha", await Until(() => View() is { Visible: true, CoreWebView2: not null }, 40000));

            var old = View();
            try { await old!.CoreWebView2.CallDevToolsProtocolMethodAsync("Page.crash", "{}").WaitAsync(TimeSpan.FromSeconds(2)); }
            catch (Exception ex) when (ex is TimeoutException or System.Runtime.InteropServices.COMException or InvalidOperationException) { }
            Check("página que cai volta sozinha", await Until(() => View() is { Visible: true, CoreWebView2: not null } v && !ReferenceEquals(v, old), 20000));
        }

        async Task<bool> WaitJs(string code, string want)
        {
            for (var i = 0; i < 60; i++) { if (await Js(code) == want) return true; await Task.Delay(100); }
            log.AppendLine($"     ({code} = {await Js(code)})");
            return false;
        }
    }

    private static byte[] Pdf()
    {
        const string stream = "BT /F1 48 Tf 60 400 Td (PDF DE TESTE) Tj ET";
        string[] objects = ["<</Type/Catalog/Pages 2 0 R>>", "<</Type/Pages/Kids[3 0 R]/Count 1>>", "<</Type/Page/Parent 2 0 R/MediaBox[0 0 500 600]/Contents 4 0 R/Resources<</Font<</F1 5 0 R>>>>>>", $"<</Length {stream.Length}>>stream\n{stream}\nendstream", "<</Type/Font/Subtype/Type1/BaseFont/Helvetica>>"];
        var text = new StringBuilder("%PDF-1.4\n");
        var at = new List<int>();
        for (var i = 0; i < objects.Length; i++) { at.Add(text.Length); text.Append($"{i + 1} 0 obj{objects[i]}\nendobj\n"); }
        var xref = text.Length;
        text.Append($"xref\n0 {objects.Length + 1}\n0000000000 65535 f \n");
        foreach (var a in at) text.Append($"{a:D10} 00000 n \n");
        text.Append($"trailer<</Size {objects.Length + 1}/Root 1 0 R>>\nstartxref\n{xref}\n%%EOF");
        return Encoding.ASCII.GetBytes(text.ToString());
    }
}

/// <summary>The rules of the bridge between the Central's T3 page and the T3 app, without a browser.</summary>
internal static class CentralT3SyncChecks
{
    internal static IEnumerable<(string Name, bool Ok)> Run()
    {
        var origin = new Uri("https://host.example.ts.net/");
        var env = Guid.NewGuid();
        yield return ("T3 executor direto", T3Executor.Read($"{origin}{env}/thread", origin) == env);
        yield return ("T3 executor vinculado", T3Executor.Read($"{origin}linked/{Guid.NewGuid()}/{env}/thread", origin) == env);
        yield return ("T3 não confunde origem e executor", T3Executor.Read($"https://external.invalid/{env}/thread", origin) == null);
        yield return ("T3 sem executor em configuração", T3Executor.Read($"{origin}settings/browser", origin) == null);
        const string file = """{"language":"pt-BR","fontSizeInterface":18,"notificationMode":"notifications","voiceMicrophone":"app","favorites":[]}""";
        var merged = CentralT3Sync.Merge(file, """{"language":"pt-BR","fontSizeInterface":16,"notificationMode":"off"}""", """{"language":"en","fontSizeInterface":16,"notificationMode":"off","voiceMicrophone":"central"}""");
        yield return ("T3 sincronia: só o que mudou na Central vai para o app", merged is not null && merged.Contains("\"language\":\"en\"") && merged.Contains("\"fontSizeInterface\":18") && merged.Contains("\"favorites\":[]"));
        yield return ("T3 sincronia: microfone e avisos do Windows ficam de cada janela", merged is not null && merged.Contains("\"notificationMode\":\"notifications\"") && merged.Contains("\"voiceMicrophone\":\"app\""));
        yield return ("T3 sincronia: nada mudou = nada gravado", CentralT3Sync.Merge(file, file, file) is null && CentralT3Sync.Merge(file, "{}", """{"notificationMode":"off"}""") is null);
        yield return ("T3 sincronia: arquivo ausente ou quebrado nunca é reescrito", new[] { null, "", "{", "[]", "\"x\"" }.All(f => CentralT3Sync.Merge(f, "{}", """{"language":"en"}""") is null));
        yield return ("T3 sincronia: página sem baseline ou com preferências inválidas não grava",
            CentralT3Sync.Merge(file, null, """{"language":"en"}""") is null &&
            CentralT3Sync.Merge(file, "", """{"language":"en"}""") is null &&
            new[] { null, "", "{", "[]" }.All(a => CentralT3Sync.Merge(file, file, a) is null));
        yield return ("T3 sincronia: formato antigo com \"settings\" é preservado", CentralT3Sync.Merge("""{"settings":{"a":1},"v":2}""", """{"a":1}""", """{"a":3}""") is """{"settings":{"a":3},"v":2}""");
        yield return ("T3 sincronia: acentos continuam legíveis no arquivo", CentralT3Sync.Merge("""{"a":"x"}""", """{"a":"x"}""", """{"a":"ação"}""") is """{"a":"ação"}""");
        yield return ("T3 sincronia: a página recebe o arquivo sem o que é de cada janela", CentralT3Sync.ForPage(file) is { } page && page.Contains("fontSizeInterface") && !page.Contains("notificationMode") && !page.Contains("voiceMicrophone") && CentralT3Sync.ForPage("{") is null);
        var entries = CentralT3Sync.Read("""{"t3code:theme":{"v":"ocean","t":5},"t3code:themes:v1":{"v":null,"t":6},"t3code:typography-advanced":{"v":"true","t":8},"t3code:cloud-auth":{"v":"x","t":9},"t3code:theme-halves:v1":{"v":1,"t":7},"t3code:theme-follow-system":{"v":"a"}}""");
        yield return ("T3 sincronia: só as chaves combinadas, e bem formadas", entries.Count == 3 && CentralT3Sync.Keys.Contains("t3code:typography-advanced") && entries["t3code:theme"] == new CentralT3Sync.Entry("ocean", 5) && entries["t3code:themes:v1"] == new CentralT3Sync.Entry(null, 6) && entries["t3code:typography-advanced"] == new CentralT3Sync.Entry("true", 8));
        yield return ("T3 sincronia: nenhuma chave de sessão, código ou rascunho", !CentralT3Sync.Keys.Any(k => k.Contains("auth") || k.Contains("draft") || k.Contains("stash") || k.Contains("connection")));
        yield return ("T3 sincronia: ida e volta do arquivo", CentralT3Sync.Read(CentralT3Sync.Write(entries)).OrderBy(e => e.Key).SequenceEqual(entries.OrderBy(e => e.Key)));
        yield return ("T3 sincronia: arquivo quebrado = nada", new[] { null, "", "{", "[]", "1" }.All(t => CentralT3Sync.Read(t).Count == 0));
        var mine = new Dictionary<string, CentralT3Sync.Entry> { ["t3code:theme"] = new("grove", 5), ["t3code:themes:v1"] = new(null, 1) };
        yield return ("T3 sincronia: vale o mais recente e o próprio eco não volta", CentralT3Sync.Newer(mine, entries).Select(n => n.Key).ToHashSet().SetEquals(["t3code:themes:v1", "t3code:typography-advanced"]));
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        yield return ("T3 pasta: começa no que está no campo, ou na pasta da pessoa", CentralT3Sync.StartFolder("~/") == (OperatingSystem.IsWindows() ? home + "\\" : home) && CentralT3Sync.StartFolder("") == home && CentralT3Sync.StartFolder(null) == home
            && CentralT3Sync.StartFolder(home.Replace('\\', '/') + "/nao-existe-" + Guid.NewGuid().ToString("N") + "/x") == home);
        yield return ("T3 pasta: caminho de rede nunca é tocado", new[] { @"\\servidor\pasta", "//servidor/pasta", @"\\?\C:\", "file:///c:/", "relativo" }.All(p => CentralT3Sync.StartFolder(p) == home));
    }
}
