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
    const observer=new ResizeObserver(layout); observer.observe(root);
    addEventListener("resize",layout); addEventListener("keydown",escape);
    layout();
    return {root,panel,bar,toolbar,divider,dispose() {
      observer.disconnect(); removeEventListener("resize",layout);removeEventListener("keydown",escape);
      toolbar.remove();divider.remove();
      root.removeAttribute("data-qd-focus");root.removeAttribute("data-qd-stack");root.removeAttribute("data-qd-below");
      root.style.removeProperty("--qd-height");panel.removeAttribute("data-qd-preview");
    }};
  }
  function refresh() {
    frame=0;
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
    attributeFilter:["data-workspace-unavailable","data-preview-panel-maximized","inert","hidden","data-preview-panel-mode","data-right-panel-tabbar"]});
  addEventListener("resize",queue);queue();
})();
