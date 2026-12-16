/* Character name catalog adapted from Habblaud (shared/names.ts).
MIT License

Copyright (c) 2026 Márcio Junior

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
*/
// Presentation only. The original snapshot, account IDs, preferences, editor and server stay independent.
((origin, pc, mac) => {
  if (window !== window.top || location.origin !== origin || location.pathname !== '/') return;
  const key = Symbol.for('quotadesk.office');
  if (window[key]) return;
  const tools = { claude: 'Claude', codex: 'Codex', antigravity: 'Antigravity' };
  // Generated names only, in older clients without the updated character selection.
  const catalog = new Map();
  for (const name of 'Ana Beatriz Camila Daniela Eduarda Fernanda Gabriela Helena Isabela Júlia Larissa Mariana Natália Olívia Paula Rebeca Sofia Tatiana Valentina Yasmin Alice Bianca Cecília Débora Elisa Flávia Giovana Heloísa Iara Jéssica Lívia Manuela Melissa Nina Priscila Rafaela Sabrina Teresa Vitória Zoe Aline Bruna Clara Estela Fabiana Glória Ingrid Joana Kátia Lara Maitê Mirela Noemi Pietra Renata Simone Sara Vanessa Luana Marina'.split(' ')) catalog.set(name, 'f');
  for (const name of 'Arthur Bruno Caio Diego Enzo Felipe Gustavo Henrique Igor João Kauã Lucas Mateus Nicolas Otávio Pedro Rafael Samuel Thiago Vinícius Bernardo Danilo Davi Emanuel Fábio Gael Heitor Hugo Joaquim Jorge Leonardo Lorenzo Luan Marcelo Murilo Noah Otto Raul Renato Ricardo Rodrigo Sérgio Theo Tomás Ulisses Vicente Wagner Yuri Augusto Benício César Douglas Elias Francisco Guilherme Ícaro Jonas Leandro Miguel Paulo'.split(' ')) catalog.set(name, 'm');
  const code = text => {
    let value = 2166136261;
    for (const c of text) value = Math.imul(value ^ c.charCodeAt(0), 16777619);
    return value >>> 0;
  };
  const shortPc = pc.split(' ')[0].slice(0, 7), shortMac = mac.split(' ').at(-1);
  function source(a) {
    const provider = a.provider || 'claude';
    const id = a.id.toLowerCase();
    const name = (a.name || '').trim();
    if (!Object.hasOwn(tools, provider)) return {};
    if (provider === 'antigravity') {
      if (/^\.antigravity-(t3|app)$/.test(id)) return { badge: id.endsWith('app') ? 'App' : 'T3' };
      if (id !== '.antigravity-mac') return {};
    }
    const remote = id === '.' + provider + '-mac' || /^(?:Claude |Codex |Antigravity )?Mac$/i.test(name);
    const local = id === '.' + provider || /^(?:Conta A|Codex X)$/.test(name);
    if (!remote && !local) return {};
    // The stock client uses the account shortcut (e.g. Codex M, Conta B), which can
    // change if another provider has claimed that letter. Preserve explicit nicknames.
    const shortcut = (a.short || '').trim();
    const generated = shortcut && (provider === 'codex' && name === 'Codex ' + shortcut ||
      provider === 'claude' && name === 'Conta ' + shortcut);
    const defaultName = generated || /^(?:Conta A|Claude|Claude Code|Codex(?: X)?|(?:Claude |Codex |Antigravity )?Mac)$/i.test(name);
    return {
      remote,
      name: defaultName ? tools[provider] + ' · ' + (remote ? mac : pc) : name,
      badge: remote ? shortMac : shortPc
    };
  }

  // OpenBot contributes only to this local view. The server never receives
  // identities or status, and there are no synthetic approvals or conversations.
  let botFeed, expiry;
  function currentBots(feed) {
    const now = Date.now();
    if (feed?.version !== 1 || !Number.isSafeInteger(feed.at) || feed.at < now - 45000 ||
        feed.at > now + 5000 || !Array.isArray(feed.agents) || feed.agents.length > 64) return [];
    const ids = new Set();
    return feed.agents.filter(a => {
      if (!a || typeof a.id !== 'string' || !/^[a-f0-9]{16}$/.test(a.id) || ids.has(a.id) ||
          !['working','waiting','idle'].includes(a.state) || !Number.isSafeInteger(a.started) ||
          a.started <= 0 || a.started > feed.at ||
          !['claude','antigravity','codex','other'].includes(a.provider)) return false;
      ids.add(a.id);
      return true;
    });
  }
  function addBots(raw, rooms, accounts, agents, badges) {
    const bots = currentBots(botFeed);
    if (!bots.length) return;
    const roomId = 'quotadesk:openbot';
    rooms.push({ id: roomId, name: 'OpenBot', path: '', createdAt: raw.meta.startedAt,
      slot: rooms.reduce((n, r) => Math.max(n, r.slot + 1), 0), seed: code(roomId) });
    for (const bot of bots) {
      const id = roomId + ':' + bot.id;
      const account = roomId + ':' + bot.provider;
      const label = tools[bot.provider] || 'Agente';
      const provider = bot.provider === 'other' ? undefined : bot.provider;
      const seed = code(id);
      let group = accounts.find(x => x.id === account);
      if (!group) {
        group = { id: account, name: 'OpenBot · ' + label, provider, short: 'OB',
          color: '#cda0ff', sessions: 0, configDir: '', usageStatus: 'disabled' };
        accounts.push(group);
        badges.set(account, 'OpenBot');
      }
      group.sessions++;
      agents.push({ id, roomId, account, provider, seed, look: seed % 2 ? 'm' : 'f',
        kind: 'main', name: label + ' ' + bot.id.slice(-5).toUpperCase(), role: 'OpenBot',
        title: 'OpenBot · ' + label, status: bot.state, startedAt: bot.started,
        statusSince: bot.started, lastEventAt: bot.started, sessionId: '', recent: [], tasks: [],
        ...(bot.state === 'waiting' ? { waitingFor: 'Aguardando no OpenBot' } : {}),
        stats: { toolCalls: 0, tokensIn: 0, tokensOut: 0, subagents: 0 } });
    }
  }

  // Session IDs are scoped by provider. A T3 child is still a child if Habblaud saw an independent rollout.
  function view(raw, active) {
    const accounts = raw.accounts.map(a => ({ ...a, name: source(a).name || a.name }));
    const badges = new Map(raw.accounts.map(a => [a.id, source(a).badge]));
    const agents = raw.agents.map(a => ({ ...a }));
    const rooms = raw.rooms.slice();
    const bySession = new Map();
    for (const a of agents) {
      if (!a.sessionId) continue;
      const k = (a.provider || 'claude') + ':' + a.sessionId;
      // Claude tools can reuse the parent's session. Keep their independent state.
      if (!bySession.has(k) || (a.kind === 'main' && bySession.get(k).kind !== 'main')) bySession.set(k, a);
    }
    const roomId = 'quotadesk:t3-mac';
    const fresh = new Set();
    for (const item of active) {
      const { provider, session, state, started } = item;
      const k = provider + ':' + session;
      if (!Object.hasOwn(tools, provider) || !session || fresh.has(k) || !['working', 'waiting'].includes(state)) continue;
      fresh.add(k);
      let agent = bySession.get(k);
      if (!agent) {
        // Keep unmirrored work distinct from server-backed agents. No invented project, transcript, or actions.
        let account = accounts.find(a => (a.provider || 'claude') === provider && badges.get(a.id) === shortMac);
        if (!account) {
          account = { id: 'quotadesk:mac:' + provider, name: tools[provider] + ' · ' + mac, provider,
            short: shortMac, color: '#70bbe6', sessions: 0, configDir: '', usageStatus: 'disabled' };
          accounts.push(account);
          badges.set(account.id, shortMac);
        }
        const seed = code(k);
        const serial = seed.toString(36).slice(-4).toUpperCase();
        agent = { id: 'quotadesk:t3:' + seed, kind: 'main', provider, roomId, account: account.id,
          name: 'T3 ' + serial, title: tools[provider] + ' no T3 · ' + mac, look: seed % 2 ? 'm' : 'f',
          role: 'T3 Code', seed, sessionId: '', recent: [], tasks: [], status: state, startedAt: started,
          statusSince: started, lastEventAt: started, stats: { toolCalls: 0, tokensIn: 0, tokensOut: 0, subagents: 0 } };
        agents.push(agent);
        bySession.set(k, agent);
      }
      if (agent.status !== state && !agent.permission && !agent.reply && agent.status !== 'waiting') {
        agent.status = state;
        agent.statusSince = started;
        agent.lastEventAt = Math.max(started, agent.lastEventAt);
        delete agent.activity;
      }
      if (agent.status === 'waiting' && !agent.waitingFor) agent.waitingFor = 'Ver solicitação no T3 Code';
    }
    for (const { provider, session, parentSession } of active) {
      if (!parentSession || parentSession === session || !fresh.has(provider + ':' + session)) continue;
      const child = bySession.get(provider + ':' + session);
      const parent = bySession.get(provider + ':' + parentSession);
      if (!child) continue;
      child.kind = 'sub';
      if (parent && parent !== child && parent.parentId !== child.id) {
        child.parentId = parent.id;
        child.roomId = parent.roomId;
      }
    }
    if (agents.some(a => a.roomId === roomId)) {
      rooms.push({ id: roomId, name: 'T3 Code · ' + mac, path: '', createdAt: raw.meta.startedAt,
        slot: rooms.reduce((n, r) => Math.max(n, r.slot + 1), 0), seed: code(roomId) });
    }
    for (const a of agents) {
      if (a.id.startsWith('quotadesk:t3:') && a.kind === 'main') {
        const account = accounts.find(x => x.id === a.account);
        if (account) account.sessions++;
      }
      // Respect the character editor. Use the game's own presentation hint for automatic avatars.
      if (store.quotaDeskAvatars || a.custom || a.parts || !a.name) continue;
      const look = catalog.get(a.name.replace(/ (?:[2-9]|[1-9]\d+)$/, ''));
      if (!look) continue;
      a.look = look;
      const styles = look === 'f' ? ['long', 'bob', 'ponytail', 'bun', 'wavy'] : ['short', 'side_part', 'spiky', 'curly', 'buzz'];
      a.parts = { hairStyle: styles[(a.seed >>> 0) % styles.length] };
    }
    addBots(raw, rooms, accounts, agents, badges);
    return { snap: { ...raw, rooms, accounts, agents }, badges };
  }

  function decorate(store, badges) {
    if (store.replaying) return;
    const chars = window.habblaud?.world?.debug?.sim?.chars;
    for (const agent of store.snapshot.agents) {
      const tag = badges.get(agent.account);
      const ch = chars?.get?.(agent.id);
      // Only the rendered label gets the suffix. The drawer, approvals and saved name use the original.
      const name = agent.name + ' · ' + tag;
      if (ch && tag && ch.info.name !== name) ch.info = { ...ch.info, name };
    }
    for (const row of document.querySelectorAll('.ui-agent[data-id]')) {
      const tag = badges.get(store.agent(row.dataset.id)?.account);
      const head = row.querySelector('.ui-agent__top');
      if (!head) continue;
      if (tag && head.dataset.qdMachine !== tag) head.dataset.qdMachine = tag;
      if (!tag && head.hasAttribute('data-qd-machine')) delete head.dataset.qdMachine;
    }
  }
  let store, raw, original, active = [], signature, badges, presented;
  let queued = false;
  function afterPaint() {
    if (!queued) {
      queued = true;
      requestAnimationFrame(() => {
        queued = false;
        if (store.snapshot && badges) decorate(store, badges);
      });
    }
  }
  function render(snapshot) {
    if (store.replaying || snapshot?.meta?.demo) return original(snapshot);
    // stopReplay may restore the previously rendered live snapshot with a new clock.
    raw = snapshot.agents === presented ? { ...raw, serverTime: snapshot.serverTime } : snapshot;
    let next;
    try { next = view(raw, active); } catch { return original(snapshot); }
    badges = next.badges;
    presented = next.snap.agents;
    const result = original(next.snap);
    afterPaint();
    return result;
  }
  function update(items, palette, feed) {
    if (location.origin !== origin || location.pathname !== '/') return;
    const target = window.habblaud?.store;
    if (!target || target.mock || target.replaying || !target.snapshot || target.snapshot.meta?.demo ||
        typeof target.setSnapshot !== 'function' || typeof target.agent !== 'function') return;
    const bots = currentBots(feed);
    if (feed?.at !== botFeed?.at && typeof setTimeout === 'function') {
      clearTimeout(expiry);
      if (bots.length) expiry = setTimeout(() => {
        botFeed = null;
        signature = null;
        if (!store.replaying && store === window.habblaud?.store && raw && !store.snapshot?.meta?.demo)
          render(raw);
      }, Math.max(1, feed.at + 45001 - Date.now()));
    }
    botFeed = bots.length ? feed : null;
    const next = JSON.stringify([items, bots]);
    if (store !== target) {
      store = target;
      raw = store.snapshot;
      original = store.setSnapshot.bind(store);
      store.setSnapshot = render;
      signature = null;
    }
    stylePanels(palette);
    if (next !== signature) {
      signature = next;
      active = items;
      render(raw);
    } else if (badges) afterPaint();
  }

  let sheet, lastPalette;
  function stylePanels(palette) {
    if (typeof CSSStyleSheet !== 'function' || !document.adoptedStyleSheets) return;
    const colors = JSON.stringify(palette);
    if (sheet && lastPalette === colors) return;
    if (!sheet) {
      sheet = new CSSStyleSheet();
      document.adoptedStyleSheets = [...document.adoptedStyleSheets, sheet];
    }
    lastPalette = colors;
    // Replacing our own sheet also restores the original office colors, without reloading the world.
    const modern = palette && ['bg', 'card', 'raised', 'edge', 'text', 'dim', 'accent']
      .every(key => /^#[0-9a-f]{6}$/i.test(palette[key]));
    const theme = modern ? `
      html #ui.ui-root {
        --ui-bg: ${palette.card}; --ui-bg-solid: ${palette.card}; --ui-bg-soft: ${palette.raised};
        --ui-bg-hover: color-mix(in srgb, ${palette.text} 6%, ${palette.raised});
        --ui-line: ${palette.edge}; --ui-line-strong: color-mix(in srgb, ${palette.text} 14%, ${palette.edge});
        --ui-text: ${palette.text}; --ui-muted: ${palette.dim}; --ui-faint: ${palette.dim};
        --ui-accent: ${palette.accent}; --ui-accent-soft: color-mix(in srgb, ${palette.accent} 13%, ${palette.card});
        --font-ui: "Segoe UI Variable Text","Segoe UI",system-ui,sans-serif; --font-px: var(--font-ui);
        font-family: var(--font-ui);
      }
      html #ui.ui-root :is(.ui-panel,.ui-popover,.ui-usage-tip,.ui-btn-group,.ui-usage-card) { background: var(--ui-bg); border-color: var(--ui-line); }
      html #ui.ui-root .ui-topbar { background: ${palette.bg}; border-color: var(--ui-line); }
      html #ui.ui-root :is(.qd-cam-btn.is-on,.qd-text-btn[aria-expanded='true']) { color: var(--ui-accent); }
      html #ui.ui-root .ui-meter__bar { background: var(--ui-bg-hover); }
      html #ui.ui-root .ui-icon-btn:hover { background: var(--ui-bg-hover); }
    ` : '';
    sheet.replaceSync(theme + `
      .ui-acc-filters:not([hidden]) { display: grid; grid-template-columns: repeat(auto-fit,minmax(min(100%,124px),1fr)); gap: 5px; }
      .ui-acc-filter { min-width: 0; gap: 5px; padding: 4px 5px; height: auto; min-height: 30px; font-size: 11.5px; line-height: 1.25; text-align: left; }
      .ui-acc-filter__name { min-width: 0; overflow-wrap: anywhere; white-space: normal; }
      .ui-acc-filter.is-off { opacity: 1; color: var(--ui-muted); background: transparent; border-style: dashed; border-color: var(--ui-line-strong); }
      .ui-acc-filter.is-off:hover { background: var(--ui-bg-hover); color: var(--ui-text); }
      .ui-root :is(.ui-acc-filter,.ui-agent,.ui-room__head):focus-visible, .ui-root .ui-search:focus-within {
        outline: 2px solid var(--ui-accent); outline-offset: -2px;
      }
      .ui-agent__top[data-qd-machine]::after { content: attr(data-qd-machine); color: var(--ui-muted);
        font-size: 10.5px; font-weight: 600; background: var(--ui-bg-soft); padding: 2px 4px; border-radius: 5px; flex: none; order: 1; }
      .ui-agent__top[data-qd-machine] .ui-agent__name { max-width: min(48%, max(40px, 100% - 88px)); }
      .ui-agent__top[data-qd-machine] :is(.ui-role,.ui-agent__since) { min-width: 0; order: 2; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
      .ui-agent.is-working .ui-agent__top[data-qd-machine]::after { color: #6fe2ae; background: #173d32; }
      @media (prefers-reduced-motion: reduce) { .ui-acc-filter, .ui-agent { transition: none; } }
      @media (forced-colors: active) {
        .ui-acc-filter.is-off { border-color: ButtonText; }
        .ui-agent__top[data-qd-machine]::after { border: 1px solid currentColor; }
        .ui-root :is(.ui-acc-filter,.ui-agent,.ui-room__head):focus-visible, .ui-root .ui-search:focus-within { outline-color: Highlight; }
      }
    `);
  }
  Object.defineProperty(window, key, { value: update });
})
