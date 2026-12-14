/* T3 Code em português e pedido de aprovação em destaque (QuotaDesk, 04/12/2026).
 * Tradução e destaques para a interface opcional do T3 Desktop.
 * 1. Corrige o catálogo pt-BR do próprio T3 antes do primeiro desenho: "thread" vira "conversa" e alguns termos soltos.
 * 2. Traduz os botões que chegam do servidor já em inglês (Approve, Decline, Allow once...).
 * 3. Destaca o pedido de aprovação: painel com borda e brilho, botões grandes, faixa de aviso, título da aba e barra lateral.
 * Não lê nem grava conversa, senha ou arquivo; não clica em nada: aprovar continua sendo o clique da pessoa. */
(function () {
  "use strict";
  var G = typeof window !== "undefined" ? window : globalThis;
  if (G.__qdT3ptbr) return;
  G.__qdT3ptbr = true;

  /* ---------- 1. Catálogo ---------- */
  var INTEIROS = {
    "Thread": "Conversa", "Threads": "Conversas", "Workspace": "Espaço de trabalho", "Workflow": "Fluxo de trabalho",
    "Desktop": "Computador", "Offline": "Sem conexão", "Trace": "Rastreio", "Mocks": "Simulações", "Build": "Compilação",
    "Chat": "Conversa", "Total": "Total", "setup": "configuração", "monitor": "monitor"
  };
  var PALAVRAS = [
    [/\bthreads\b/g, "conversas"], [/\bThreads\b/g, "Conversas"], [/\bthread\b/g, "conversa"], [/\bThread\b/g, "Conversa"],
    [/\btasks\b/g, "tarefas"], [/\bTasks\b/g, "Tarefas"], [/\btask\b/g, "tarefa"], [/\bTask\b/g, "Tarefa"]
  ];
  // "o thread"/"um thread" viram "a conversa"/"uma conversa".
  var ARTIGOS = [
    [/\b([Oo])s conversas\b/g, function (_m, o) { return (o === "O" ? "A" : "a") + "s conversas"; }],
    [/\b([Oo]) conversa\b/g, function (_m, o) { return (o === "O" ? "A" : "a") + " conversa"; }],
    [/\b([Uu])m conversa\b/g, function (_m, u) { return u + "ma conversa"; }],
    [/\b([Dd])o conversa\b/g, function (_m, d) { return d + "a conversa"; }],
    [/\b([Nn])o conversa\b/g, function (_m, n) { return n + "a conversa"; }],
    [/\b([Ee])ste conversa\b/g, function (_m, e) { return e + "sta conversa"; }],
    [/\b([Ee])sse conversa\b/g, function (_m, e) { return e + "ssa conversa"; }],
    [/\bnovo conversa\b/g, "nova conversa"], [/\bNovo conversa\b/g, "Nova conversa"]
  ];
  // Nomes de variável ({thread}) e chaves de escolha (", thread {") ficam como estão.
  var ARGS = /\{\s*[A-Za-z_]\w*/g;
  function assinatura(s) { return (s.match(ARGS) || []).join("|"); }
  function corrigeTexto(s) {
    if (typeof s !== "string" || !/thread|task/i.test(s)) return s;
    var guardados = [];
    var t = s.replace(/\{\s*[A-Za-z_]\w*|(?:[,}]\s*)[A-Za-z_]\w*(?=\s*\{)/g, function (m) { guardados.push(m); return "\u0001" + (guardados.length - 1) + "\u0002"; });
    for (var i = 0; i < PALAVRAS.length; i++) t = t.replace(PALAVRAS[i][0], PALAVRAS[i][1]);
    for (var j = 0; j < ARTIGOS.length; j++) t = t.replace(ARTIGOS[j][0], ARTIGOS[j][1]);
    t = t.replace(/\u0001(\d+)\u0002/g, function (_m, n) { return guardados[+n]; });
    return assinatura(t) === assinatura(s) ? t : s;
  }
  function corrigeValor(v) {
    if (typeof v === "string") return Object.prototype.hasOwnProperty.call(INTEIROS, v) ? INTEIROS[v] : corrigeTexto(v);
    if (Array.isArray(v)) { for (var i = 0; i < v.length; i++) v[i] = corrigeValor(v[i]); return v; }
    if (v && typeof v === "object" && "c" in v) v.c = corrigeValor(v.c);
    return v;
  }
  function corrigeCatalogo(cat) {
    if (!cat || typeof cat !== "object" || cat.__qdCorrigido) return 0;
    var n = 0;
    for (var k in cat) {
      if (!Object.prototype.hasOwnProperty.call(cat, k)) continue;
      var antes = JSON.stringify(cat[k]);
      cat[k] = corrigeValor(cat[k]);
      if (JSON.stringify(cat[k]) !== antes) n++;
    }
    try { Object.defineProperty(cat, "__qdCorrigido", { value: true }); } catch (e) { /* congelado: segue */ }
    return n;
  }
  G.__qdT3Corrige = { texto: corrigeTexto, catalogo: corrigeCatalogo };
  if (typeof document === "undefined") return;   // teste fora do navegador

  var script = document.currentScript;
  var nome = script && script.getAttribute("data-catalogo");
  if (nome && /^pt-BR-[\w-]+\.js$/.test(nome)) {
    import("/assets/" + nome).then(function (m) { corrigeCatalogo(m && m.default); }).catch(function () {});
  }

  /* ---------- 2. Botões que chegam em inglês ---------- */
  var BOTOES = {
    "Approve": "Aprovar", "Decline": "Recusar", "Deny": "Recusar", "Cancel": "Cancelar", "Allow once": "Permitir uma vez",
    "Always allow": "Sempre permitir", "Allow for this thread": "Permitir nesta conversa", "Allow for this session": "Permitir nesta sessão",
    "Always allow this session": "Sempre permitir nesta sessão", "Submit empty value": "Enviar em branco", "Option": "Opção",
    "Approve for session": "Aprovar nesta sessão", "Allow": "Permitir", "Reject": "Recusar", "Yes": "Sim", "No": "Não",
    "Negar": "Recusar"
  };
  var REGRAS = [
    [/^Allow every (.+) request this session$/, "Permitir todo pedido de $1 nesta sessão"],
    [/^Allow (.+) this session$/, "Permitir $1 nesta sessão"],
    [/^Question (\d+)$/, "Pergunta $1"]
  ];
  var CONTEUDO = "pre, code, textarea, input, [contenteditable=''], [contenteditable='true'], .prose, [data-markdown], .xterm, [data-sidebar-row] [data-thread-title]";
  var ACAO = "button, [role='button'], [role='menuitem'], [role='menuitemradio'], [role='option']";
  function traduz(texto) {
    var limpo = texto.trim();
    if (!limpo || limpo.length > 120) return null;
    if (Object.prototype.hasOwnProperty.call(BOTOES, limpo)) return texto.replace(limpo, BOTOES[limpo]);
    for (var i = 0; i < REGRAS.length; i++) if (REGRAS[i][0].test(limpo)) return texto.replace(limpo, limpo.replace(REGRAS[i][0], REGRAS[i][1]));
    return null;
  }
  function traduzNo(no) {
    var el = no.parentElement;
    if (!el || !el.closest(ACAO) || el.closest(CONTEUDO)) return;
    var novo = traduz(no.nodeValue || "");
    if (novo !== null && novo !== no.nodeValue) no.nodeValue = novo;
  }
  function traduzEm(raiz) {
    if (!raiz) return;
    if (raiz.nodeType === 3) { traduzNo(raiz); return; }
    if (raiz.nodeType !== 1 && raiz.nodeType !== 9 && raiz.nodeType !== 11) return;
    var w = document.createTreeWalker(raiz, NodeFilter.SHOW_TEXT);
    for (var n = w.nextNode(); n; n = w.nextNode()) traduzNo(n);
    var alvos = raiz.querySelectorAll ? raiz.querySelectorAll("[aria-label]") : [];
    for (var i = 0; i < alvos.length; i++) {
      var a = alvos[i].getAttribute("aria-label"), t = a && traduz(a);
      if (t && alvos[i].matches(ACAO)) alvos[i].setAttribute("aria-label", t);
    }
  }

  /* ---------- 3. Pedido de aprovação em destaque ---------- */
  var SIM = /^(Aprovar|Permitir uma vez|Permitir|Sempre permitir.*|Permitir nesta .*|Permitir .* nesta sessão|Permitir todo pedido .*)$/;
  var NAO = /^(Recusar|Negar|Cancelar)$/;
  var PENDENTE = /^(Aprovação pendente|Precisa de aprovação|precisa de aprovação|Aguardando aprovação|Aprovação solicitada|Aprovação necessária.*)$/;
  var tituloBase = null, tituloNosso = null, avisoAtivo = false;

  function textoDe(el) { return (el.textContent || "").replace(/\s+/g, " ").trim(); }

  function marcaPainel(btn) {
    var p = btn.closest("[data-v2-item-type='approval_request']");
    if (!p) {
      p = btn.parentElement;
      // Sobe até o bloco que tem o pedido (mais de um botão e algum texto além deles), sem pegar a conversa toda.
      for (var i = 0; p && i < 5; i++) {
        if (p.querySelectorAll("button").length >= 2 && textoDe(p).length > 40) break;
        p = p.parentElement;
      }
      if (!p || p === document.body || p.querySelector("[data-v2-item-type='approval_request']") && !p.matches("[data-v2-item-type='approval_request']")) p = btn.parentElement;
    }
    return p;
  }

  function procura() {
    var paineis = new Set();
    var marcados = document.querySelectorAll("[data-qd-botao]");
    var vistos = new Set();
    var botoes = document.querySelectorAll("button");
    for (var i = 0; i < botoes.length; i++) {
      var b = botoes[i];
      if (b.closest(CONTEUDO) || b.closest("[data-qd-aviso]")) continue;
      var t = textoDe(b), sim = SIM.test(t), nao = NAO.test(t);
      if (!sim && !nao) continue;
      // Só vale ao lado de outro botão de resposta (um "Cancelar" sozinho num diálogo não é pedido).
      var grupo = b.parentElement, irmaos = grupo ? grupo.querySelectorAll("button") : [], par = false;
      for (var j = 0; j < irmaos.length; j++) {
        if (irmaos[j] === b) continue;
        var u = textoDe(irmaos[j]);
        if (sim ? NAO.test(u) || u === "" : SIM.test(u)) { par = true; break; }
      }
      var noPedido = b.closest("[data-v2-item-type='approval_request']");
      if (!par && !noPedido) continue;
      if (sim && !par && noPedido && !NAO.test(t) && irmaos.length < 2) { /* resposta única dentro do pedido: vale */ }
      // Verde só para "aprovar uma vez"; o que vale para a sessão toda fica discreto, para não ser clicado por engano.
      var papel = sim ? (/^(Aprovar|Permitir uma vez|Permitir)$/.test(t) ? "aprovar" : "sempre") : t === "Cancelar" ? "cancelar" : "recusar";
      if (b.getAttribute("data-qd-botao") !== papel) b.setAttribute("data-qd-botao", papel);
      vistos.add(b);
      if (!b.disabled) paineis.add(marcaPainel(b));
    }
    for (var k = 0; k < marcados.length; k++) if (!vistos.has(marcados[k])) marcados[k].removeAttribute("data-qd-botao");

    var antigos = document.querySelectorAll("[data-qd-aprovacao]");
    for (var a = 0; a < antigos.length; a++) if (!paineis.has(antigos[a])) antigos[a].removeAttribute("data-qd-aprovacao");
    paineis.forEach(function (p) { if (p && !p.hasAttribute("data-qd-aprovacao")) p.setAttribute("data-qd-aprovacao", ""); });

    // Barra lateral: a conversa que espera fica marcada.
    var linhas = document.querySelectorAll("[data-sidebar-row]");
    for (var r = 0; r < linhas.length; r++) {
      var espera = false, partes = linhas[r].querySelectorAll("span, div, p");
      for (var s = 0; s < partes.length && !espera; s++) {
        if (partes[s].children.length === 0 && PENDENTE.test(textoDe(partes[s]))) espera = true;
      }
      if (!espera) { var rot = linhas[r].getAttribute("aria-label") || linhas[r].getAttribute("title") || ""; espera = /aprovação pendente|precisa de aprovação|aguardando aprovação/i.test(rot); }
      if (espera !== linhas[r].hasAttribute("data-qd-pede-aprovacao")) linhas[r].toggleAttribute("data-qd-pede-aprovacao", espera);
    }

    var quantos = paineis.size || document.querySelectorAll("[data-qd-pede-aprovacao]").length;
    document.documentElement.toggleAttribute("data-qd-aprovacao-pendente", quantos > 0);
    titulo(quantos > 0);
    aviso(paineis);
  }

  var PREFIXO = "🔴 Aprovar? · ";
  function titulo(pendente) {
    var atual = document.title;
    if (pendente) {
      if (atual !== tituloNosso) { tituloBase = atual.indexOf(PREFIXO) === 0 ? atual.slice(PREFIXO.length) : atual; tituloNosso = PREFIXO + tituloBase; }
      if (document.title !== tituloNosso) document.title = tituloNosso;
    } else if (tituloNosso !== null) {
      if (atual === tituloNosso && tituloBase !== null) document.title = tituloBase;
      tituloNosso = tituloBase = null;
    }
  }

  var faixa = null;
  function aviso(paineis) {
    var algum = null;
    paineis.forEach(function (p) { if (!algum && p && p.isConnected) algum = p; });
    if (!algum) { if (faixa) faixa.hidden = true; avisoAtivo = false; return; }
    var r = algum.getBoundingClientRect(), visivel = r.bottom > 0 && r.top < innerHeight && r.width > 0;
    if (!faixa) {
      faixa = document.createElement("button");
      faixa.type = "button";
      faixa.setAttribute("data-qd-aviso", "");
      faixa.innerHTML = '<span data-qd-aviso-ponto></span><span>A IA está pedindo sua aprovação</span><span data-qd-aviso-ver>Ver pedido ↓</span>';
      faixa.addEventListener("click", function () {
        var alvo = document.querySelector("[data-qd-aprovacao]");
        if (alvo) { alvo.scrollIntoView({ block: "center", behavior: "smooth" }); alvo.setAttribute("data-qd-chamou", ""); setTimeout(function () { alvo.removeAttribute("data-qd-chamou"); }, 1600); }
      });
      document.body.appendChild(faixa);
    }
    faixa.hidden = visivel;
    avisoAtivo = !visivel;
  }

  var CSS = [
    ":root{--qd-alerta:#ff8a1f;--qd-alerta-forte:#ff6a00;--qd-sim:#17a34a;--qd-sim-hover:#13883e;--qd-nao:#dc2626}",
    "[data-qd-aprovacao]{position:relative;border:2px solid var(--qd-alerta)!important;border-radius:12px!important;",
    "background:color-mix(in srgb,var(--qd-alerta) 11%,transparent)!important;padding:10px 12px!important;margin-block:6px!important;",
    "box-shadow:0 0 0 3px color-mix(in srgb,var(--qd-alerta) 22%,transparent),0 0 22px 2px color-mix(in srgb,var(--qd-alerta) 38%,transparent);",
    "animation:qd-brilho 1.6s ease-in-out infinite}",
    "[data-qd-aprovacao]::before{content:'⚠ Pedido de aprovação';display:inline-flex;align-items:center;gap:6px;margin:0 0 6px;padding:2px 9px;",
    "border-radius:999px;background:var(--qd-alerta);color:#1b0d00;font:700 11.5px/1.6 system-ui,sans-serif;letter-spacing:.02em}",
    "[data-qd-chamou]{outline:3px solid var(--qd-alerta-forte);outline-offset:3px}",
    "@keyframes qd-brilho{0%,100%{box-shadow:0 0 0 3px color-mix(in srgb,var(--qd-alerta) 22%,transparent),0 0 14px 1px color-mix(in srgb,var(--qd-alerta) 28%,transparent)}",
    "50%{box-shadow:0 0 0 4px color-mix(in srgb,var(--qd-alerta) 40%,transparent),0 0 28px 6px color-mix(in srgb,var(--qd-alerta) 50%,transparent)}}",
    "[data-qd-aprovacao] [data-qd-botao]{min-height:36px!important;height:auto!important;padding:6px 16px!important;font-size:14px!important;",
    "font-weight:650!important;border-radius:9px!important;max-width:none!important;cursor:pointer}",
    "[data-qd-aprovacao] [data-qd-botao] span{max-width:none!important;white-space:normal!important}",
    "[data-qd-aprovacao] [data-qd-botao='aprovar']{background:var(--qd-sim)!important;color:#fff!important;border:1px solid var(--qd-sim)!important}",
    "[data-qd-aprovacao] [data-qd-botao='aprovar']:hover:not(:disabled){background:var(--qd-sim-hover)!important}",
    "[data-qd-aprovacao] [data-qd-botao='recusar']{background:transparent!important;color:var(--qd-nao)!important;border:1.5px solid var(--qd-nao)!important}",
    "[data-qd-aprovacao] [data-qd-botao='recusar']:hover:not(:disabled){background:color-mix(in srgb,var(--qd-nao) 12%,transparent)!important}",
    "[data-qd-aprovacao] [data-qd-botao='sempre']{background:transparent!important;font-weight:550!important;border:1px solid color-mix(in srgb,currentColor 35%,transparent)!important}",
    "[data-qd-aprovacao] [data-qd-botao]:focus-visible{outline:3px solid var(--qd-alerta-forte)!important;outline-offset:2px}",
    "[data-qd-aprovacao] [data-qd-botao]:disabled{opacity:.55;cursor:default}",
    "[data-qd-aviso]{position:fixed;z-index:2147483000;top:12px;left:50%;transform:translateX(-50%);display:inline-flex;align-items:center;gap:10px;",
    "max-width:calc(100vw - 24px);padding:9px 16px;border-radius:999px;border:0;background:var(--qd-alerta);color:#1b0d00;",
    "font:700 14px/1.3 system-ui,sans-serif;box-shadow:0 6px 24px rgb(0 0 0/.35),0 0 0 3px color-mix(in srgb,var(--qd-alerta) 35%,transparent);cursor:pointer;",
    "animation:qd-aviso 1.6s ease-in-out infinite}",
    "[data-qd-aviso][hidden]{display:none}",
    "[data-qd-aviso] span:nth-child(2){white-space:nowrap;overflow:hidden;text-overflow:ellipsis;min-width:0}",
    "[data-qd-aviso-ver]{flex:none;padding:2px 9px;border-radius:999px;background:rgb(0 0 0/.16);font-weight:650;font-size:12.5px}",
    "[data-qd-aviso-ponto]{flex:none;width:9px;height:9px;border-radius:50%;background:#fff;box-shadow:0 0 6px 2px rgb(255 255 255/.8)}",
    "@keyframes qd-aviso{0%,100%{filter:none}50%{filter:brightness(1.12)}}",
    "[data-qd-pede-aprovacao]{border-inline-start:3px solid var(--qd-alerta)!important;background:color-mix(in srgb,var(--qd-alerta) 18%,transparent)!important}",
    "[data-qd-pede-aprovacao]::after{content:'Aprovar?';flex:none;margin-inline-start:6px;padding:1px 7px;border-radius:999px;background:var(--qd-alerta);",
    "color:#1b0d00;font:700 10.5px/1.6 system-ui,sans-serif;animation:qd-aviso 1.6s ease-in-out infinite}",
    "@media (prefers-reduced-motion:reduce){[data-qd-aprovacao],[data-qd-aviso],[data-qd-pede-aprovacao]::after{animation:none!important}}"
  ].join("");

  function poeEstilo() {
    if (document.getElementById("qd-t3-estilo")) return;
    var st = document.createElement("style");
    st.id = "qd-t3-estilo";
    st.textContent = CSS;
    (document.head || document.documentElement).appendChild(st);
  }

  var agendado = false, pendentes = [];
  function agenda() {
    if (agendado) return;
    agendado = true;
    requestAnimationFrame(function () {
      agendado = false;
      var lote = pendentes; pendentes = [];
      try {
        for (var i = 0; i < lote.length; i++) traduzEm(lote[i]);
        procura();
      } catch (e) { /* nunca derruba a página */ }
    });
  }
  function liga() {
    poeEstilo();
    pendentes.push(document.body);
    agenda();
    new MutationObserver(function (lista) {
      for (var i = 0; i < lista.length; i++) {
        var m = lista[i];
        if (m.type === "characterData") pendentes.push(m.target);
        else for (var j = 0; j < m.addedNodes.length; j++) pendentes.push(m.addedNodes[j]);
        if (m.type === "attributes" || m.removedNodes.length) pendentes.push(null);
      }
      agenda();
    }).observe(document.body, { childList: true, subtree: true, characterData: true, attributes: true, attributeFilter: ["disabled"] });
    new MutationObserver(function () { if (tituloNosso !== null && document.title !== tituloNosso) agenda(); })
      .observe(document.querySelector("title") || document.head, { childList: true, characterData: true, subtree: true });
    addEventListener("scroll", function () { if (faixa && document.querySelector("[data-qd-aprovacao]")) agenda(); }, true);
    addEventListener("resize", agenda);
  }
  if (document.body) liga(); else document.addEventListener("DOMContentLoaded", liga, { once: true });
})();
