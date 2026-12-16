// T3 0.1.16. Keep React's chat, composer, permissions and stream in their original DOM.
(() => {
  if (top !== self || document[Symbol.for("qd.workspace")]) return;
  document[Symbol.for("qd.workspace")] = true;
  const key = "quotadesk.workspace.1";
  let mode = "auto", split = 52, current, frame;
  try {
    const saved = JSON.parse(localStorage.getItem(key));
    if (["auto","stack","below","side"].includes(saved?.mode)) mode = saved.mode;
    if (Number.isFinite(saved?.split)) split = Math.min(72, Math.max(28, saved.split));
  } catch {}
  function save() {
    try { localStorage.setItem(key, JSON.stringify({mode, split})); } catch {}
  }
  const sheet = new CSSStyleSheet();
  sheet.replaceSync(`
    [data-qd-names]:empty {display:none}
    [data-qd-names] {display:flex;align-items:center;gap:10px;overflow-x:auto;flex:none;
      padding:4px 10px;font:600 11px/1.35 system-ui;background:#101926}
    [data-qd-names] label {display:flex;align-items:center;gap:8px;white-space:nowrap}
    [data-qd-names] input {width:140px;max-width:45vw;border:1px solid #435166;border-radius:6px;
      padding:3px 7px;background:#192637;color:#fff;font:500 12px/1.4 system-ui}
    [data-qd-names] input::placeholder {color:#bbc8d9}
    [data-qd-agent] {pointer-events:none!important}
    [data-qd-agent] > svg {color:var(--qd-ink)!important;fill:#101926!important}
    [data-qd-agent] .animate-status-ping {background:var(--qd-ink)!important;box-shadow:0 0 0 2px #101926}
    [data-qd-agent]::after {content:attr(data-qd-agent);position:absolute;left:14px;top:15px;
      font:650 11px/1.4 system-ui;white-space:nowrap;overflow:hidden;text-overflow:ellipsis;
      border-radius:6px;padding:3px 7px;background:#101926;color:var(--qd-ink);border:1px solid;
      max-width:var(--qd-room,180px);box-sizing:border-box;box-shadow:0 2px 5px #0005}
    [data-qd-agent][data-qd-left]::after {left:-7px;transform:translateX(-100%)}
    [data-qd-agent][data-qd-above]::after {top:-28px}
    [data-qd-stack] {flex-direction:column!important}
    [data-qd-stack] > [data-chat-column] {flex:1 1 0%!important;width:100%!important;min-height:0!important}
    [data-qd-stack] > [data-qd-preview] {order:-1;flex:0 0 var(--qd-height)!important;
      width:100%!important;height:var(--qd-height)!important;min-height:0!important;
      border-left:0!important;transition:none!important;padding-bottom:10px!important;box-sizing:border-box}
    [data-qd-stack] > [data-qd-preview] > div:not([role=separator]) > div {width:100%!important}
    [data-qd-stack] > [data-qd-preview] > [role=separator] {display:none!important}
    [data-qd-stack] > [data-qd-preview] > [data-qd-divider] {display:block!important}
    [data-qd-below] > [data-qd-preview] {order:1;padding-top:10px!important;padding-bottom:0!important}
    [data-qd-below] > [data-qd-preview] > [data-qd-divider] {top:0;bottom:auto}
    [data-qd-divider] {display:none;position:absolute;bottom:0;left:0;right:0;height:10px;cursor:row-resize;
      background:var(--muted,#242834);touch-action:none;z-index:45;-webkit-app-region:no-drag}
    [data-qd-divider]::after {content:"";display:block;width:46px;height:4px;border-radius:4px;
      margin:3px auto;background:currentColor;opacity:.38}
    [data-qd-divider]:is(:hover,:focus-visible)::after {background:#4097ff;opacity:1}
    [data-qd-toolbar] {display:flex;flex:none;padding:4px 7px;gap:4px;align-items:center;
      border-bottom:1px solid var(--border,#5556);font:500 12px/1.3 system-ui;overflow-x:auto;-webkit-app-region:no-drag}
    [data-qd-toolbar] button {color:inherit;white-space:nowrap;cursor:pointer;
      border-radius:6px;border:1px solid transparent;padding:4px 8px;min-height:26px;font:inherit}
    [data-qd-toolbar] button:hover {background:color-mix(in srgb,currentColor 10%,transparent)}
    [data-qd-toolbar] button[aria-pressed=true] {background:color-mix(in srgb,#428fff 18%,transparent);
      border-color:color-mix(in srgb,#428fff 44%,transparent)}
    [data-qd-toolbar] button:last-child {margin-left:auto}
    [data-qd-focus] {position:fixed!important;inset:0!important;z-index:24!important;background:var(--background,#111);
      width:100vw!important;height:100dvh!important}
    [data-slot="sidebar-wrapper"]:has([data-qd-focus]) :is([data-slot="sidebar-gap"],[data-slot="sidebar-container"]) {display:none!important}
  `);
  document.adoptedStyleSheets = [...document.adoptedStyleSheets,sheet];
  // A T3 preview identifies the session, not necessarily its provider. Keep raw thread keys
  // out of labels and preferences. A different preview with the same thread shares its color.
  const cursorSelector = "[data-agent-browser-cursor]";
  const aliases = new Map();
  function identity(surface, cursor) {
    const thread = surface.closest("[data-preview-view]")?.dataset.threadKey;
    const agent = cursor?.dataset.agentId || surface.dataset.agentId;
    const source = JSON.stringify([location.origin, thread || location.pathname,
      agent || null, thread ? null : surface.dataset.serverBrowserSurface]);
    let h = 2166136261;
    for (let i = 0; i < source.length; i++) h = Math.imul(h ^ source.charCodeAt(i), 16777619);
    h = (h ^ (h >>> 16)) >>> 0;
    const id = h.toString(36).toUpperCase().padStart(7, "0");
    const code = id.slice(-5);
    const pref = "quotadesk.cursor.1." + id;
    if (!aliases.has(pref)) {
      let value;
      try { value = localStorage.getItem(pref); } catch {}
      aliases.set(pref, clean(value));
    }
    const alias = aliases.get(pref);
    const who = alias || clean(cursor?.dataset.agentName || surface.dataset.agentName) ||
      (agent ? "Agente" : "Sessão");
    return {pref, code, alias, label:who + " · " + code, color:"hsl(" + h%360 + " 86% 73%)"};
  }
  function clean(name) {
    return Array.from((name || "").replace(/[\p{Cc}\p{Cf}]/gu,"").trim()).slice(0,20).join("");
  }
  // The floating view uses the exact same identity. Only our own alias keys are read.
  Object.defineProperty(document, Symbol.for("qd.cursor.identity"), {value:identity});
  const tracked = new Map();
  function track(cursor, surface) {
    let ref;
    const place = () => {
      const target = surface.getBoundingClientRect();
      const tip = cursor.getBoundingClientRect();
      const flip = target.right - tip.left < 200 && tip.left - target.left > target.width/2;
      cursor.toggleAttribute("data-qd-left", flip);
      cursor.toggleAttribute("data-qd-above", target.bottom - tip.top < 46);
      const room = flip ? tip.left - target.left : target.right - tip.left;
      const max = Math.max(0, Math.floor(room - 18)) + "px";
      if (cursor.style.getPropertyValue("--qd-room") !== max) cursor.style.setProperty("--qd-room",max);
    };
    const move = () => { if (!ref) ref = requestAnimationFrame(()=>{ref=0;place()}); };
    const observer = new MutationObserver(move);
    observer.observe(cursor, {attributes:true,attributeFilter:["style"]});
    const size = new ResizeObserver(move);
    size.observe(surface);
    cursor.addEventListener("transitionend", move);
    move();
    return () => {
      observer.disconnect();size.disconnect();
      cursor.removeEventListener("transitionend",move);
      cancelAnimationFrame(ref);
      cursor.removeAttribute("data-qd-agent");
      cursor.removeAttribute("data-qd-left");
      cursor.removeAttribute("data-qd-above");
      cursor.style.removeProperty("--qd-ink");cursor.style.removeProperty("--qd-room");
    };
  }
  function refreshPointers() {
    for (const [cursor, info] of tracked) {
      if (!cursor.isConnected || !cursor.matches(cursorSelector) || cursor.closest("[data-server-browser-surface]") !== info.surface) {
        info.dispose();tracked.delete(cursor);
      }
    }
    for (const surface of document.querySelectorAll("[data-server-browser-surface]")) {
      for (const cursor of surface.querySelectorAll(cursorSelector)) {
        if (cursor.closest("[data-server-browser-surface]") !== surface) continue;
        const who = identity(surface,cursor);
        if (cursor.dataset.qdAgent !== who.label || !cursor.style.getPropertyValue("--qd-ink")) {
          cursor.dataset.qdAgent = who.label;
          cursor.style.setProperty("--qd-ink",who.color);
        }
        if (!tracked.has(cursor)) tracked.set(cursor,{surface,dispose:track(cursor,surface)});
      }
    }
    current?.refreshNames();
  }
  addEventListener("storage", event => {
    if (event.key === null || event.key.startsWith("quotadesk.cursor.1.")) {aliases.clear();queue()}
  });
  function cursorNames(panel,toolbar) {
    const fields = document.createElement("div");
    fields.dataset.qdNames="";
    toolbar.after(fields);
    return {fields, refreshNames() {
      const visible = new Map();
      for (const surface of panel.querySelectorAll("[data-server-browser-surface]")) {
        if (!surface.getClientRects().length || surface.closest("[inert],[aria-hidden=true]")) continue;
        const cursors = [...surface.querySelectorAll(cursorSelector)];
        for (const cursor of cursors.length ? cursors : [null]) {
          const who = identity(surface,cursor);
          visible.set(who.pref,who);
        }
      }
      for (const child of [...fields.children]) if (!visible.has(child.dataset.pref)) child.remove();
      for (const {pref,code,color,alias} of visible.values()) {
        let item = fields.querySelector('[data-pref="'+pref+'"]');
        if (!item) {
          item = document.createElement("label");
          item.dataset.pref=pref;
          item.textContent="↖ " + code;
          item.style.color=color;
          const input = document.createElement("input");
          input.type="text";input.maxLength=20;input.autocomplete="off";input.spellcheck=false;
          input.placeholder="Nome do agente";
          input.title="Apelido local do cursor nesta sessão. Apague para voltar ao padrão.";
          input.setAttribute("aria-label","Nome do agente da sessão "+code);
          input.onkeydown=e=>{
            e.stopPropagation();
            if (e.key==="Escape") {input.value=aliases.get(pref)||"";input.blur()}
            if (e.key==="Enter") {e.preventDefault();input.blur()}
          };
          input.onchange=()=>{
            const value=clean(input.value);
            aliases.set(pref,value);
            try {if (value) localStorage.setItem(pref,value);else localStorage.removeItem(pref)} catch {}
            input.value=value;queue();
          };
          item.append(input);fields.append(item);
        }
        if (document.activeElement !== item.lastChild) item.lastChild.value=alias;
      }
    }};
  }
  function mount(panel, bar) {
    const root = panel.parentElement;
    const toolbar = document.createElement("div");
    toolbar.dataset.qdToolbar = "";
    toolbar.setAttribute("role","group");
    toolbar.setAttribute("aria-label","Organização do painel e do chat");
    const divider = document.createElement("div");
    divider.dataset.qdDivider = "";
    divider.tabIndex = 0;
    for (const [k,v] of Object.entries({role:"separator","aria-label":"Altura do painel","aria-orientation":"horizontal",
      "aria-valuemin":"28","aria-valuemax":"72"})) divider.setAttribute(k,v);
    const layout = () => {
      const stack = mode === "stack" || mode === "below" || (mode === "auto" && innerHeight > innerWidth);
      root.toggleAttribute("data-qd-stack", stack);
      root.toggleAttribute("data-qd-below", mode === "below");
      const height = root.clientHeight;
      const fraction = height > 440 ? Math.min(height-210,Math.max(210,height*split/100)) : height/2;
      root.style.setProperty("--qd-height", Math.round(fraction)+"px");
      divider.setAttribute("aria-valuenow",String(split));
      for (const b of toolbar.children) b.setAttribute("aria-pressed",String(b.dataset.mode === mode ||
        (b.dataset.mode === "focus" && root.hasAttribute("data-qd-focus"))));
      toolbar.lastChild.textContent = root.hasAttribute("data-qd-focus") ? "Sair do foco" : "Foco + chat";
    };
    const focus = on => {root.toggleAttribute("data-qd-focus",on); layout()};
    const escape = e => {
      if(e.key === "Escape" && root.hasAttribute("data-qd-focus") && !document.fullscreenElement &&
          !document.querySelector('[role=dialog],[role=menu]')) focus(false);
    };
    for (const [id,name] of [["auto","Auto"],["stack","Em cima"],["below","Embaixo"],["side","Ao lado"],["focus","Foco + chat"]]) {
      const btn = document.createElement("button");
      btn.type="button"; btn.dataset.mode=id; btn.textContent=name;
      btn.title = ({auto:"Empilhar no monitor vertical",stack:"Painel acima da conversa",below:"Painel abaixo da conversa",
        side:"Painel ao lado da conversa",focus:"Ocupar a área do T3 com painel e conversa (Esc para sair)"})[id];
      btn.onclick = () => {
        if (id === "focus") focus(!root.hasAttribute("data-qd-focus"));
        else {mode=id; layout(); save()}
      };
      toolbar.append(btn);
    }
    function size(v) {split=Math.max(28,Math.min(72,Math.round(v))); layout()}
    divider.onpointerdown = e => { if(e.button===0) divider.setPointerCapture(e.pointerId) };
    divider.onpointermove = e => {
      if (!divider.hasPointerCapture(e.pointerId)) return;
      const bounds=root.getBoundingClientRect();
      const height=mode==="below" ? bounds.bottom-e.clientY : e.clientY-bounds.top;
      if (bounds.height) size(height*100/bounds.height);
    };
    divider.onlostpointercapture=save;
    divider.ondblclick=()=>{size(52);save()};
    divider.onkeydown=e=>{
      if (e.key !== "ArrowUp" && e.key !== "ArrowDown") return;
      e.preventDefault(); size(split+(e.key==="ArrowUp"?-3:3)*(mode==="below"?-1:1)); save();
    };
    panel.dataset.qdPreview="";
    bar.after(toolbar); panel.append(divider);
    const {fields,refreshNames}=cursorNames(panel,toolbar);
    const observer=new ResizeObserver(layout); observer.observe(root);
    addEventListener("resize",layout); addEventListener("keydown",escape);
    layout();
    refreshNames();
    return {root,panel,bar,toolbar,divider,refreshNames,dispose() {
      observer.disconnect(); removeEventListener("resize",layout);removeEventListener("keydown",escape);
      fields.remove();toolbar.remove();divider.remove();
      root.removeAttribute("data-qd-focus");root.removeAttribute("data-qd-stack");root.removeAttribute("data-qd-below");
      root.style.removeProperty("--qd-height");panel.removeAttribute("data-qd-preview");
    }};
  }
  function refresh() {
    frame=0;
    refreshPointers();
    // The tab bar is shared by the picker and all surfaces, even while a file loads.
    const panel = [...document.querySelectorAll('[data-preview-panel-mode="inline"][data-preview-panel-maximized="false"]:not([data-workspace-unavailable=true])')]
      .find(p=>p.parentElement?.querySelector(':scope > [data-chat-column]:not([inert])') &&
        p.querySelector('[data-right-panel-tabbar]') && p.getClientRects().length);
    const bar=panel?.querySelector("[data-right-panel-tabbar]");
    if(current && current.panel===panel && current.bar===bar && current.toolbar.previousElementSibling===bar && current.divider.parentElement===panel && current.root===panel.parentElement) return;
    current?.dispose();current=null;
    if(bar) current=mount(panel,bar);
  }
  function queue(){if(!frame)frame=requestAnimationFrame(refresh)}
  new MutationObserver(queue).observe(document,{childList:true,subtree:true,attributes:true,
    attributeFilter:["data-thread-key","data-server-browser-surface","data-agent-browser-cursor","data-agent-id","data-agent-name","aria-hidden","data-workspace-unavailable","data-preview-panel-maximized","inert","hidden","data-preview-panel-mode","data-right-panel-tabbar"]});
  addEventListener("resize",queue);queue();
})();
