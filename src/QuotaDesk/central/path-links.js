function pathLinks(root, send, scope = () => "", agentOf = () => "") {
  const menu = document.createElement("div");
  menu.className = "path-menu";
  menu.hidden = true;
  menu.setAttribute("role", "group");
  menu.setAttribute("aria-label", "Ações do caminho");
  document.body.append(menu);

  let selected, timer, pending, serial = 0, currentScope;
  const folders = new Map();
  const key = a => agentOf(a) + "|" + a.dataset.path;
  const links = () => root.querySelectorAll("a[data-path]");
  function scan() {
    clearTimeout(timer);
    timer = setTimeout(() => {
      if (scope() !== currentScope) { currentScope = scope(); folders.clear(); pending = null; }
      if (pending) return;
      const paths = new Map();
      for (const a of links()) {
        const k = key(a);
        // The agent often writes its own icon ("📁 [Pasta](...)"): do not add a second one.
        const before = a.previousSibling;
        if (before && before.nodeType === 3 && /\p{Extended_Pictographic}️?\s*$/u.test(before.textContent)) a.classList.add("no-icon");
        if (folders.has(k)) a.toggleAttribute("data-folder", folders.get(k));
        else if (paths.size < 32) paths.set(k, { path: a.dataset.path, agent: agentOf(a) });
      }
      if (paths.size) {
        pending = { request: ++serial, keys: [...paths.keys()] };
        send({ t: "classifyPaths", request: pending.request, paths: [...paths.values()] });
      }
    }, 140);
  }
  new MutationObserver(scan).observe(root, { childList: true, subtree: true });
  scan();

  function close(restoreFocus = false) {
    menu.hidden = true;
    if (restoreFocus && selected?.anchor.isConnected) selected.anchor.focus();
    selected = null;
  }
  function open(path, agent, action) {
    send({ t: "openPath", path, action }, agent);
  }
  for (const [label, action] of [["Abrir", "open"], ["Mostrar na pasta", "reveal"], ["Copiar caminho", "copy"]]) {
    const button = document.createElement("button");
    button.textContent = label;
    button.type = "button";
    button.onclick = () => {
      if (selected && selected.scope === scope()) open(selected.path, selected.agent, action);
      close(true);
    };
    menu.append(button);
  }

  function menuAt(a, x, y) {
    selected = { anchor: a, path: a.dataset.path, agent: agentOf(a), scope: scope() };
    menu.hidden = false;
    menu.style.left = Math.max(4, Math.min(x, innerWidth - menu.offsetWidth - 4)) + "px";
    menu.style.top = Math.max(4, Math.min(y, innerHeight - menu.offsetHeight - 4)) + "px";
    menu.firstElementChild.focus();
  }
  root.addEventListener("click", e => {
    const a = e.target.closest("a[data-path]");
    if (!a) return;
    e.preventDefault();
    e.stopPropagation();
    close();
    open(a.dataset.path, agentOf(a), "open");
  });
  root.addEventListener("contextmenu", e => {
    const a = e.target.closest("a[data-path]");
    if (!a) return;
    e.preventDefault();
    const rect = a.getBoundingClientRect();
    menuAt(a, e.clientX || rect.left, e.clientY || rect.bottom);
  });
  document.addEventListener("pointerdown", e => { if (!menu.contains(e.target)) close(); });
  document.addEventListener("keydown", e => {
    if (e.key === "Escape" && !menu.hidden) {
      e.preventDefault();
      e.stopPropagation();
      close(true);
    }
  }, true);
  window.addEventListener("resize", () => close());

  return {
    receive(m) {
      if (!pending || m.request !== pending.request) return;
      if (scope() === currentScope) pending.keys.forEach((k, i) => folders.set(k, !!m.folders[i]));
      pending = null;
      scan();
    }
  };
}
