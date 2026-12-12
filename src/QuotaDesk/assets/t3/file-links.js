// The web client renders these chips and builds its own context menu.
((options) => {
    if (window !== window.top || location.origin !== options.origin ||
        /^\/(?:api|guest|pair|oauth|connect-agent|ws|mcp|\.well-known)(?:\/|$)/i.test(location.pathname)) return;
    const webview = window.chrome?.webview;
    if (!webview) return;

    const post = webview.postMessage.bind(webview);
    const encode = JSON.stringify.bind(JSON);
    const capability = options.capability;
    const pending = new Map();
    const owns = Object.hasOwn;
    let serial = 0;
    let menuTrigger;

    webview.addEventListener("message", ({ data }) => {
        if (data?.t === "qd-t3-file-result") pending.get(data.id)?.(data.result);
    });

    function request(action, value) {
        return new Promise(resolve => {
            const id = ++serial;
            function complete(result) {
                pending.delete(id);
                clearTimeout(timer);
                resolve(result);
            }
            const timer = setTimeout(() => complete(null), 2500);
            pending.set(id, complete);
            post(capability + encode([id, action, value]));
        });
    }

    function readLink(event) {
        const chip = event.target instanceof Element && event.target.closest(".chat-markdown-file-link");
        if (!chip) return null;
        const key = Object.keys(chip).find(name => name.startsWith("__reactFiber$"));
        for (let fiber = key && chip[key], depth = 0; fiber && depth < 20; fiber = fiber.return, depth++) {
            const props = fiber.memoizedProps;
            if (!props || !owns(props, "targetPath") || typeof props.resolveCopyPaths !== "function") continue;
            const href = chip.getAttribute("href");
            if (href !== null && href !== props.targetPath) return null;
            if (typeof props.targetPath !== "string" || props.targetPath.length > 32767) return null;
            return {
                chip, path: props.targetPath, filePath: props.iconPath, thread: props.threadRef,
                inWorkspace: typeof props.workspaceRelativePath === "string", resolvePath: props.resolveCopyPaths
            };
        }
        return null;
    }

    async function fullPath(link) {
        const absolute = /^(?:[A-Za-z]:[\\/]|\/(?!\/)|file:\/\/\/)/i;
        if (typeof link.filePath === "string" && absolute.test(link.filePath)) return link.filePath;
        if (absolute.test(link.path)) return link.path;
        try {
            const result = await link.resolvePath();
            return typeof result?.fullPath === "string" ? result.fullPath : link.path;
        } catch { return link.path; }
    }

    function allowedAsset(value) {
        try {
            const url = new URL(value, options.origin);
            if (!url.pathname.startsWith("/api/assets/") || url.username || url.password) return "";
            if (url.origin === options.origin ||
                (options.macHost && url.protocol === "https:" && !url.port && url.hostname === options.macHost)) return url.href;
        } catch {}
        return "";
    }

    async function resolveAsset(link) {
        // T3's assets.createUrl atom and its prepared connection on the installed web client.
        // The chunk name pins the export names to the client build that defines them.
        const moduleUrl = options.origin + "/assets/diffRendering-DymrpUg7.js";
        if (!performance.getEntriesByName(moduleUrl).length || !link.thread || typeof link.filePath !== "string") return "";
        const { AC: store, Li: connectionFor, Xr: assets, sT: run } = await import(moduleUrl);
        const { environmentId, threadId } = link.thread;
        const base = connectionFor(environmentId)?.httpBaseUrl;
        if (!base) return "";
        const origin = new URL(base).origin;
        if (!allowedAsset(origin + "/api/assets/check/check")) return "";
        const resource = {
            _tag: link.inWorkspace ? "workspace-file" : "media-file",
            threadId, path: link.filePath
        };
        const result = await run(store, assets.createUrl({ environmentId, input: { resource } }),
            { reportFailure: false, refresh: true });
        const address = result?._tag === "Success" && result.value?.relativeUrl;
        return typeof address === "string" ? allowedAsset(new URL(address, base).href) : "";
    }

    async function open(link, action) {
        const path = await fullPath(link);
        const result = await request(action, path);
        if (action !== "tab" || result !== "remote") return;
        let address = /^https?:\/\//i.test(path) ? allowedAsset(path) : "";
        if (!address) {
            try { address = await resolveAsset(link); } catch {}
        }
        await request("asset", address);
    }

    function alternateClick(event) {
        if (!event.isTrusted || !(event.type === "click" ? event.button === 0 && event.ctrlKey : event.button === 1)) return;
        const link = readLink(event);
        if (!link) return;
        event.preventDefault();
        event.stopImmediatePropagation();
        void open(link, "tab");
    }
    window.addEventListener("click", alternateClick, true);
    window.addEventListener("auxclick", alternateClick, true);

    window.addEventListener("contextmenu", event => {
        menuTrigger = event.isTrusted ? readLink(event) : null;
        const link = menuTrigger;
        if (link) setTimeout(() => { if (menuTrigger === link) menuTrigger = null; }, 300);
    }, true);

    const entries = new WeakMap();

    function addEntry(template, menu, link, action, label) {
        const button = template.cloneNode(true);
        const text = button.querySelector("span.truncate");
        if (text) text.textContent = label;
        else button.textContent = label;
        button.removeAttribute("title");
        button.removeAttribute("aria-label");
        button.dataset.quotadeskFileAction = action;
        function highlight() {
            const active = button.matches(":hover, :focus");
            button.style.background = active ? "var(--accent)" : "transparent";
            button.style.color = active ? "var(--contrast-accent-foreground)" : "var(--contrast-foreground)";
        }
        for (const event of ["mouseenter", "mouseleave", "focus", "blur"]) {
            button.addEventListener(event, highlight);
        }
        button.addEventListener("mouseenter", () => button.focus({ preventScroll: true }));
        highlight();
        entries.set(button, { link, action, menu });
        return button;
    }

    function selectEntry(event) {
        if (!event.isTrusted || (event.type === "keydown" && ![" ", "Enter"].includes(event.key))) return;
        const button = event.target instanceof Element && event.target.closest("button[data-quotadesk-file-action]");
        const entry = button && entries.get(button);
        if (!entry || !entry.menu.isConnected || button.disabled) return;
        event.preventDefault();
        event.stopImmediatePropagation();
        // Let T3 close its own menu and restore focus, as it does on Escape.
        button.focus({ preventScroll: true });
        button.dispatchEvent(new KeyboardEvent("keydown", { bubbles: true, key: "Escape" }));
        void open(entry.link, entry.action);
    }
    window.addEventListener("click", selectEntry, true);
    window.addEventListener("keydown", selectEntry, true);

    const menuSelector = '[role="menu"][data-context-menu="true"][data-level="0"]';
    const copyLabels = new Set(["Copy full path", "Copiar caminho completo"]);
    const browserLabels = new Set(["Open in integrated browser", "Abrir no navegador integrado"]);
    new MutationObserver(changes => {
        if (!menuTrigger) return;
        for (const change of changes) {
            for (const node of change.addedNodes) {
                if (!(node instanceof Element) || !node.matches(menuSelector)) continue;
                const buttons = Array.from(node.querySelectorAll('button[role="menuitem"]:enabled'));
                const copy = buttons.find(button => copyLabels.has(button.textContent.trim()));
                if (!copy) continue;
                const link = menuTrigger;
                menuTrigger = null;
                const browser = buttons.find(button => browserLabels.has(button.textContent.trim()));
                const template = browser ?? copy;
                const tab = addEntry(template, node, link, "tab", "Abrir em nova aba da Central");
                if (browser) browser.after(tab);
                else copy.before(tab);
                void fullPath(link).then(path => request("inspect", path)).then(result => {
                    if (!node.isConnected) return;
                    if (result === "local") {
                        tab.after(addEntry(template, node, link, "outside", "Abrir fora do QuotaDesk"));
                        const rect = node.getBoundingClientRect();
                        if (rect.bottom > innerHeight - 4) node.style.top = Math.max(4, innerHeight - rect.height - 4) + "px";
                        if (rect.right > innerWidth - 4) node.style.left = Math.max(4, innerWidth - rect.width - 4) + "px";
                    } else tab.title = "Arquivos remotos usam um link assinado do T3 e abrem na Central.";
                });
                return;
            }
        }
    }).observe(document, { childList: true, subtree: true });
})
