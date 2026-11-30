using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Web.WebView2.Core;

namespace AIUsageMonitor;

/// <summary>
/// Free control: the AI opens, searches, reads, writes and clicks like in a browser extension,
/// Gerar and Enviar included. Paying, passwords and card data stay with the user, always. Publishing, deleting and giving
/// access ask first, in a window of the app that no page can press. A site never used before is asked once.
/// </summary>
internal sealed partial class CentralForm
{
    internal bool AiFree => _settings.AiFree;
    internal bool AiEverywhere => _settings.AiEverywhere;
    /// <summary>Test hook: answers the questions. ("site", host) or ("ask", button) → 0 no, 1 yes, 2 every site.</summary>
    internal Func<string, string, int>? FreeHook;

    internal void ToggleFree()
    {
        _settings.AiFree = !_settings.AiFree;
        AccessChanged();
    }

    internal void ToggleEverywhere()
    {
        _settings.AiEverywhere = !_settings.AiEverywhere;
        AccessChanged();
    }

    private void AccessChanged()
    {
        if (!_settings.Volatile) _settings.Save();
        BrowserBridge.SiteFree = _settings.AiFree;
        foreach (var panel in _sitePanels)
        {
            EndTurn(panel);
            if (panel.Server is { } server) server.Names = AiFree ? CentralBrowserServer.ToolNames : CentralBrowserServer.SiteToolNames;
            panel.Tab.Chat?.PayWith(panel.Tab.Chat.SiteKey);   // the next message opens the tool again, with the new instructions
        }
        _strip.Arrange();
        _strip.Invalidate();
        PostFloat();
    }

    private int AskUser(string kind, string what, string heading, string text, bool everywhere)
    {
        if (FreeHook is { } hook) return hook(kind, what);
        if (IsDisposed || !Visible || WindowState == FormWindowState.Minimized) return 0;
        var yes = new TaskDialogButton(kind == "site" ? "Permitir neste site" : "Permitir desta vez");
        var all = new TaskDialogButton("Permitir em todos os sites");
        var no = new TaskDialogButton("Não");
        var page = new TaskDialogPage { Caption = "QuotaDesk", Heading = heading, Text = text, Icon = TaskDialogIcon.ShieldBlueBar, AllowCancel = true, DefaultButton = no };
        page.Buttons.Add(yes);
        if (everywhere) page.Buttons.Add(all);
        page.Buttons.Add(no);
        _confirming = true;
        try
        {
            var answer = TaskDialog.ShowDialog(this, page);
            return answer == yes ? 1 : everywhere && answer == all ? 2 : 0;
        }
        finally { _confirming = false; }
    }

    private BrowserToolResult? AllowOrigin(string? origin)
    {
        if (origin is null) return BrowserToolResult.Fail("Esta página não tem um endereço http ou https que a IA possa usar.");
        if (SiteAllowed(origin)) return null;
        var host = new Uri(origin).Host;
        if (_settings.AiEverywhere && _settings.AiBlocked.Contains(origin, StringComparer.Ordinal))
            return BrowserToolResult.Fail($"O usuário desligou a IA em {host}. Só ele liga de novo.");
        switch (AskUser("site", host, $"A IA pode usar {host}?", "Ela poderá ler, escrever e clicar neste site, com a conta em que você estiver. Pagamentos e senhas continuam com você.", everywhere: true))
        {
            case 1: if (!_settings.AiSites.Contains(origin, StringComparer.Ordinal)) _settings.AiSites.Add(origin); break;
            case 2: _settings.AiEverywhere = true; break;
            default: return BrowserToolResult.Fail($"O usuário não permitiu o uso de {host}. Não tente de novo sem ele pedir.");
        }
        if (!_settings.Volatile) _settings.Save();
        _strip.Arrange();
        _strip.Invalidate();
        PostFloat();
        return null;
    }

    private const string PayLeft = "Pagamento, compra e dados de pagamento ficam com o usuário. Nada foi clicado. Deixe tudo pronto e diga em qual botão ele deve clicar.";

    private async Task<BrowserToolResult> FreeToolAsync(CoreWebView2 core, string tool, JsonObject args, CancellationToken token, Func<bool> standing, BrowserToolResult gone, bool askToOpen)
    {
        if (tool == "browser_open")
        {
            var url = Arg(args, "url").Trim();
            if (!AllowedUrl(url)) return BrowserToolResult.Fail("Só endereços http:// ou https:// podem ser abertos.");
            // The address itself can carry text out of this page: the destination is asked before it is called.
            if (askToOpen && AllowOrigin(OriginOf(url)) is { } no) return no;
            return standing() ? await PageToolAsync(core, tool, args, token, standing, gone) : gone;
        }
        if (tool == "browser_back") return await PageToolAsync(core, tool, args, token, standing, gone);
        var origin = OriginOf(core.Source);
        if (AllowOrigin(origin) is { } refused) return refused;
        bool Granted() => standing() && OriginOf(core.Source) == origin && SiteAllowed(origin);
        if (!Granted()) return gone;
        switch (tool)
        {
            case "browser_read" or "browser_scroll" or "browser_screenshot":
                return await PageToolAsync(core, tool, args, token, Granted, gone);
            case "browser_click":
            {
                var reference = Arg(args, "ref");
                if (await GateAsync(core, reference, "click", Granted, gone) is { } stop) return stop;
                if (await ConfirmSubmitAsync(core, reference, "click", Granted, gone) is { } sensitive) return sensitive;
                return await GuardedClickAsync(core, reference, token, Granted, gone, free: true);
            }
            case "browser_type":
            {
                var (raw, text, replace) = (Arg(args, "ref"), Arg(args, "text"), BoolArg(args, "replace", true));
                var reference = JsonSerializer.Serialize(raw);
                if (await SiteProblemAsync(core, FieldScript.Replace("%REF%", reference)) is { } problem) return problem;
                if (!Granted()) return gone;
                if (await SiteProblemAsync(core, FocusScript.Replace("%REF%", reference).Replace("%REPLACE%", replace ? "true" : "false")) is { } unfit) return unfit;
                if (await SiteProblemAsync(core, HasFocusScript.Replace("%REF%", reference)) is { } moved) return moved;
                if (!Granted()) return gone;
                if (text.Length > 0) await core.CallDevToolsProtocolMethodAsync("Input.insertText", JsonSerializer.Serialize(new { text }));
                else if (replace && !await KeyAsync(core, "Backspace", Granted)) return gone;
                if (BoolArg(args, "submit", false))
                {
                    if (await GateAsync(core, raw, "enter", Granted, gone) is { } stop) return stop;
                    if (await ConfirmSubmitAsync(core, raw, "enter", Granted, gone, requireFocus: true) is { } sensitive) return sensitive;
                    if (!await KeyAsync(core, "Enter", Granted)) return gone;
                    await SettleAsync(core, token);
                }
                return Describe(core, $"Digitou {text.Length} caractere(s).");
            }
            case "browser_key":
            {
                var key = Arg(args, "key");
                if (!KeyCodes.ContainsKey(key)) return BrowserToolResult.Fail("Tecla não suportada: " + key);
                if (key is "Enter" or "Space")
                {
                    var mode = key == "Enter" ? "enter" : "space";
                    if (await GateAsync(core, null, mode, Granted, gone) is { } stop) return stop;
                    if (await ConfirmSubmitAsync(core, null, mode, Granted, gone) is { } sensitive) return sensitive;
                }
                if (!await KeyAsync(core, key, Granted)) return gone;
                await SettleAsync(core, token);
                return Describe(core, "Tecla " + key + ".");
            }
        }
        return BrowserToolResult.Fail("Ferramenta não disponível neste chat.");
    }

    private sealed record Risk(string Kind, string Name, string Error);

    private static async Task<Risk> RiskAsync(CoreWebView2 core, string? reference, string mode)
    {
        var json = await ScriptAsync(core, RiskScript.Replace("%REF%", JsonSerializer.Serialize(reference)).Replace("%MODE%", JsonSerializer.Serialize(mode)));
        if (json is null) return new("", "", "Não foi possível conferir este elemento; nada foi feito.");
        using var doc = JsonDocument.Parse(json);
        string Str(string k) => doc.RootElement.TryGetProperty(k, out var v) ? v.GetString() ?? "" : "";
        return new(Str("kind"), Str("name"), Str("error") is { Length: > 0 } e ? Problem(e) : "");
    }

    /// <summary>What this click or key would do: null to go on. The answer is bound to the control and its name.</summary>
    private async Task<BrowserToolResult?> GateAsync(CoreWebView2 core, string? reference, string mode, Func<bool> granted, BrowserToolResult gone)
    {
        var risk = await RiskAsync(core, reference, mode);
        if (risk.Error.Length > 0) return BrowserToolResult.Fail(risk.Error);
        if (!granted()) return gone;
        switch (risk.Kind)
        {
            case "": return null;
            case "pay": return BrowserToolResult.Fail(PayLeft);
            case "frame": return BrowserToolResult.Fail("Este quadro embutido não pode ser conferido. Deixe este clique para o usuário.");
            case "file": return BrowserToolResult.Fail("Escolher arquivos do computador fica com o usuário. Nada foi clicado.");
            case "off": return BrowserToolResult.Fail("Este controle está desativado na página.");
        }
        var host = Uri.TryCreate(core.Source, UriKind.Absolute, out var at) ? at.Host : "";
        if (AskUser("ask", risk.Name, $"A IA quer clicar em \"{risk.Name}\"", $"Em {host}. Esta ação pode publicar, apagar ou dar acesso a algo.", everywhere: false) == 0)
            return BrowserToolResult.Fail($"O usuário não permitiu \"{risk.Name}\". Nada foi clicado; não tente de novo sem ele pedir.");
        if (!granted()) return gone;
        return await RiskAsync(core, reference, mode) == risk ? null : BrowserToolResult.Fail("A página mudou enquanto o usuário respondia. Leia a página de novo.");
    }

    private const string RulesFree = """
          const PAY = /\b(compr(a|ar|e)|buy|purchase|pag(ar|ue)|pay|paypal|checkout|finalizar (a )?(compra|pedido)|fechar pedido|place (your )?order|order now|fazer pedido|doar|donate|upgrade|transferir|transfer|add (funds|credits)|adicionar (saldo|creditos)|start (free )?trial|iniciar (teste|avaliacao))\b/;
          const PRICE = /(r\$|us\$|\$|€|£)\s?\d|\d\s?(reais|usd|brl|eur)\b/;
          const ASK = /^\W*(exclu(ir|a)|apag(ar|ue)|delet(e|ar)|remov(er|e) (a )?(conta|account|perfil|projeto|project)|public(ar|a)|publique|publish|posta(r|gem)?|post|tweet(ar)?|compartilh(ar|e)|share|autoriz(ar|e|o)|authorize|permitir|allow|grant|conceder|convidar|invite|assin(ar|e)|subscribe|inscrev(er|a)(-se)?|encerrar|desativar|deactivate|cancelar (a )?(conta|assinatura|plano)|cancel (subscription|plan|account)|revog(ar|ue)|revoke)\b/;
          // "Confirmar", "Sim", "OK": the label says nothing, so the question around it is read.
          const VAGUE = /^\W*(confirm\w*|sim|yes|ok|okay|continu\w*|aceit\w*|accept|prossegu\w*|proceed|conclu\w*|finaliz\w*|entendi)\b/;
          const FIRM = /^\W*(confirm\w*|sim|yes)\b/;
          const RISKY = /\b(exclu\w+|apag\w+|delet\w+|remov\w+|public\w+|publiq\w+|publish\w*|post(ar|agem)|tweet\w*|compartilh\w+|shar(e|ing)|autoriz\w+|authoriz\w+|permiss\w+|permission\w*|permit\w+|allow|grant\w*|conced\w+|convid\w+|invit\w+|assinatura|subscri\w+|encerr\w+|desativ\w+|deactivat\w+|cancel(ar|e|amento) (a |o |sua |seu )?(conta|assinatura|plano)|cancel (your )?(subscription|plan|account)|revog\w+|revoke|permanente\w*|permanently|acesso|access|irreversivel|undone|desfe\w+)\b/;
          // Cookies are only an exception when the question is consent, not cleaning data.
          // The whole label has to be the consent: "Permitir cookies e apagar histórico" is not.
          const CONSENT = /^\W*(allow|permitir|autorizar|aceitar|accept)( (all|only|todos|somente|apenas|os|the|essential|necessary|optional|essenciais|necessarios|opcionais))* cookies( (all|todos|essenciais|necessarios|opcionais))*\W*$/;
          const DANGER = /\b(exclu\w+|apag\w+|delet\w+|remov\w+|limp\w+|clear|eras\w+|public(ar|a)|publiq\w+|publish\w*|convid\w+|invit\w+|encerr\w+|cancel\w*|desativ\w+|deactivat\w+|transfer\w*|conced\w+|grant\w*|dar acesso|give access|permanente\w*|permanently)\b/;
          const DIALOG = 'dialog,[role=dialog],[role=alertdialog],[aria-modal=true]';
          const shown = b => { const r = b.getBoundingClientRect(); return r.width > 0 && r.height > 0 && getComputedStyle(b).visibility !== 'hidden'; };
          // near: the question right around the button. all: everything up to six levels, short warnings included.
          const around = n => {
            const box = n.closest(DIALOG);
            if (box) { const t = plain(box.innerText).slice(0, 2000); return { near: t, all: t }; }
            const own = plain(n.innerText || n.value).length;
            let near = '', all = '';
            for (let p = n.parentElement, i = 0; p && p !== document.body && i < 6; p = p.parentElement, i++) {
              const t = plain(p.innerText);
              if (t.length > 600) break;
              if (t.length > own) all = t;
              if (!near && t.length > own + 15) near = t;
            }
            const form = n.closest('form');
            if (form) { near = plain(form.innerText).slice(0, 2000) || near; all += ' ' + near; }
            return { near, all };
          };
          // In a text, "transferir" is only money when the text speaks of money; a file transfer just asks.
          const MONEY = /\b(pix|saldo|banc\w*|dinheiro|bank\w*|funds|balance|money|reais|ted|iban)\b/;
          const TRANSFER = /\b(transferir|transfer)\b/g;
          const paying = t => PRICE.test(t) || PAY.test(t.replace(TRANSFER, ' ')) || (t.search(TRANSFER) >= 0 && MONEY.test(t));
          const vague = chain => {
            const c = chain.find(x => names(x).some(t => VAGUE.test(t)));
            if (!c) return '';
            const { near, all } = around(c), label = names(c).join(' ');
            if (paying(near)) return 'pay';
            if (/cookie/.test(near + ' ' + label) && !DANGER.test(all + ' ' + label)) return '';
            return !all.trim() || RISKY.test(all) || DANGER.test(all) || PAY.test(all) || PRICE.test(all) || names(c).some(x => FIRM.test(x)) ? 'ask' : '';
          };
          const big = f => { const r = f.getBoundingClientRect(); return r.width > 40 && r.height > 16; };
          const checkout = () => /(^|[/._-])(checkout|payments?|pagamentos?|billing|pay|cobranca)([/._-]|$)/i.test(location.hostname + location.pathname)
            || [...document.querySelectorAll('input[autocomplete^="cc-"],input[name*="cardnumber" i],input[name*="card_number" i],iframe[name^="__privateStripeFrame"]')].some(big);
          const PRESS2 = PRESS + ',label,[role=menuitemradio],[role=option],[role=tab],[role=switch],[role=checkbox],input[type=checkbox],input[type=radio]';
          const names = n => texts(n).filter(t => t.length <= 80);
          const risk = n => {
            const tag = n.tagName, type = (n.getAttribute('type') || '').toLowerCase();
            if (/^(IFRAME|FRAME|OBJECT|EMBED)$/.test(tag)) return 'frame';
            if (tag === 'INPUT' && type === 'file') return 'file';
            if (n.disabled || n.getAttribute('aria-disabled') === 'true') return 'off';
            const field = tag === 'TEXTAREA' || tag === 'SELECT' || n.isContentEditable || (tag === 'INPUT' && !/^(button|submit|image|reset|checkbox|radio)$/.test(type));
            if (field) return '';
            const chain = [n, ...(n.labels || [])]; for (let p = n.parentElement; p; p = p.parentElement) if (p.matches(PRESS2)) chain.push(p);
            if (chain.some(c => c.matches('label') && c.control && c.control.type === 'file')) return 'file';
            const button = c => c.tagName === 'BUTTON' || c.tagName === 'INPUT' || /^(button|menuitem)$/.test(c.getAttribute('role') || '') || (c.hasAttribute('onclick') && c.tagName !== 'A');
            if (chain.some(c => names(c).some(t => PAY.test(t)) || (button(c) && names(c).some(t => PRICE.test(t))))) return 'pay';
            if (checkout() && chain.some(c => button(c) && !SAFE.test(plain(c.getAttribute('aria-label') || c.innerText)) && !/^(checkbox|radio)$/.test(c.type || ''))) return 'pay';
            for (const c of chain) if (c.tagName === 'A' && c.hasAttribute('href') && !/^(https?|javascript|blob|data):$/.test(c.protocol)) return 'ask';
            return chain.some(c => names(c).some(t => ASK.test(t) && !CONSENT.test(t))) ? 'ask' : vague(chain);
          };
          const modal = () => [...document.querySelectorAll('dialog[open],[role=dialog],[role=alertdialog],[aria-modal=true]')].filter(shown).pop() || null;
          // Enter can reach a page handler that presses the button of the dialog, or of the box the field is in.
          const pressedByEnter = n => {
            const look = box => {
              const found = [...box.querySelectorAll('button,[role=button],input[type=button],input[type=submit],[onclick]:not(a)')].filter(b => b !== n && shown(b)).map(b => ({ b, k: risk(b) }));
              return found.find(x => x.k === 'pay') || found.find(x => x.k === 'ask') || null;
            };
            const box = n && n.closest(DIALOG) || modal();
            if (box) return look(box);
            // No dialog role: goes up until a risky button, the fixed box, or a part too long to be one question.
            for (let p = n && n.parentElement, i = 0; p && p !== document.body && i < 8; p = p.parentElement, i++) {
              if (plain(p.innerText).length > 600) break;
              const hit = look(p); if (hit) return hit;
              if (getComputedStyle(p).position === 'fixed') break;
            }
            return null;
          };
          const blocked = n => { const k = risk(n); return !!k && !(k === 'ask' && (n === el || el.contains(n) || n.contains(el))); };
        """;

    private const string RiskScript = """
        (() => {
          const ref = %REF%, mode = %MODE%; let el;
          if (ref !== null) {
            const doc = window.__qdDoc;
            if (!doc || !ref.startsWith(doc + ':')) return JSON.stringify({ error: 'stale_ref' });
            el = document.querySelector('[data-qd-ref="' + CSS.escape(ref) + '"]');
            if (!el) return JSON.stringify({ error: 'stale_ref' });
          } else el = document.activeElement;
        """ + RulesBase + RulesFree + """
          const reply = x => JSON.stringify({ kind: x.k, name: (names(x.b)[0] || 'este controle').slice(0, 60) });
          if (!el || el === document.body) { const hit = mode === 'enter' && pressedByEnter(null); return hit ? reply(hit) : JSON.stringify({ kind: '', name: '' }); }
          let target = el;
          if (mode === 'enter' && /^(INPUT|SELECT)$/.test(el.tagName) && !/^(button|submit|image|reset)$/.test(el.type || '')) {
            // Enter in a field presses its form's button.
            const form = el.form || el.closest('form');
            const send = form && [...form.elements].find(b => (b.tagName === 'BUTTON' && b.type === 'submit') || (b.tagName === 'INPUT' && /^(submit|image)$/.test(b.type)));
            if (send) target = send; else if (checkout()) return JSON.stringify({ kind: 'pay', name: '' });
          }
          const kind = risk(target);
          // A control that takes Enter itself, or a text box outside a dialog (Enter writes a line or sends), is not looked around.
          if (mode === 'enter' && target === el && kind === '' && !el.matches(PRESS) && (el.closest(DIALOG) || (el.tagName !== 'TEXTAREA' && !el.isContentEditable))) { const hit = pressedByEnter(el); if (hit) return reply(hit); }
          return JSON.stringify({ kind: target !== el && kind === 'off' ? '' : kind, name: (names(target)[0] || 'este controle').slice(0, 60) });
        })()
        """;
}
