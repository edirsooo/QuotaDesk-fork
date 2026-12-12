import { strict as assert } from 'node:assert';
import { readFileSync } from 'node:fs';
import { test } from 'node:test';
import { runInNewContext } from 'node:vm';

const code = readFileSync(new URL('../assets/habblaud/office.js', import.meta.url), 'utf8');
const origin = 'http://127.0.0.1:4747';
const key = Symbol.for('quotadesk.office');
const task = (session, parentSession = null) => ({ session, parentSession, provider: 'codex', state: 'working', started: 1 });
function setup(options = {}) {
  const raw = {
    meta: { startedAt: 42 }, rooms: [{ id: 'room', slot: 0 }],
    accounts: [['.claude', 'Conta A'], ['.claude-mac', 'Mac'], ['.codex', 'Codex X', 'codex'],
      ['.codex-mac', 'Codex Mac', 'codex'], ['.antigravity-t3', 'Antigravity T3', 'antigravity'],
      ['.antigravity-app', 'Antigravity App', 'antigravity'], ['.codex-extra', 'Equipe', 'codex']]
      .map(([id, name, provider]) => ({ id, name, provider, sessions: 0 })),
    agents: [{ id: 'id', sessionId: 'session', provider: 'codex', account: '.codex-mac', name: 'Daniela',
      kind: 'main', status: 'idle', roomId: 'room', seed: 77, look: 'm', lastEventAt: 1, ...options.agent }]
  };
  const chars = new Map();
  const store = {
    setSnapshot(snap) {
      this.snapshot = snap;
      chars.clear();
      for (const a of snap.agents) chars.set(a.id, { info: a });
    },
    agent(id) { return this.snapshot.agents.find(a => a.id === id); },
    ...options.store
  };
  store.setSnapshot(raw);
  const window = { habblaud: { store, world: { debug: { sim: { chars } } } } };
  window.top = options.frame ? {} : window;
  const context = {
    window, location: { origin, pathname: '/', ...options.location },
    document: { querySelectorAll() { return []; } }, requestAnimationFrame: fn => fn()
  };
  const install = () => runInNewContext(code, context)(origin, 'PC', 'Mac');
  install();
  return { store, raw, chars, install, update: window[key] };
}

test('somente o documento principal na origem local recebe dados', () => {
  assert.equal(setup({ frame: true }).update, undefined);
  assert.equal(setup({ location: { origin: 'https://example.org' } }).update, undefined);
  assert.equal(setup({ location: { pathname: '/login' } }).update, undefined);
  const mock = setup({ store: { mock: true } });
  mock.update([task('sub')]);
  assert.equal(mock.store.snapshot, mock.raw);
});

test('filtros e etiquetas não mudam o nome no editor, na aprovação ou no servidor', () => {
  const { update, store, raw, chars, install } = setup();
  install();
  update([]);
  assert.deepEqual(store.snapshot.accounts.map(a => a.id), raw.accounts.map(a => a.id));
  assert.deepEqual(store.snapshot.accounts.map(a => a.name), ['Claude · PC', 'Claude · Mac', 'Codex · PC',
    'Codex · Mac', 'Antigravity T3', 'Antigravity App', 'Equipe']);
  assert.equal(chars.get('id').info.name, 'Daniela · Mac');
  assert.equal(store.agent('id').name, 'Daniela');
  assert.equal(store.agent('id').look, 'f');
  assert.equal(raw.agents[0].look, 'm');
  assert.equal(raw.accounts[0].name, 'Conta A');
  for (const agent of [{ custom: true }, { parts: { hairStyle: 'short' } }, { name: 'QA' }]) {
    const custom = setup({ agent });
    custom.update([]);
    assert.equal(custom.store.agent('id').look, 'm');
    assert.deepEqual(custom.store.agent('id').parts, agent.parts);
  }
});

test('identifica atalhos gerados pelo Habblaud e preserva apelidos e contas extras', () => {
  const { raw, store, update } = setup();
  const labels = [['C', 'Conta C'], ['B', 'Conta B'], ['Y', 'Codex Y'], ['M', 'Codex M']];
  for (const [i, [short, name]] of labels.entries()) Object.assign(raw.accounts[i], { short, name });
  Object.assign(raw.accounts[6], { short: 'Z', name: 'Codex Z' });
  update([]);
  assert.deepEqual(store.snapshot.accounts.map(a => a.name), ['Claude · PC', 'Claude · Mac',
    'Codex · PC', 'Codex · Mac', 'Antigravity T3', 'Antigravity App', 'Codex Z']);
  const renamed = raw.accounts.map(a => a.id === '.codex-mac' ? { ...a, name: 'Codex principal' } : a);
  store.setSnapshot({ ...raw, accounts: renamed });
  assert.equal(store.snapshot.accounts[3].name, 'Codex principal');
  assert.equal(raw.accounts[3].name, 'Codex M');
});

test('sessão espelhada, filho e conversa sem arquivo entram uma vez e expiram', () => {
  const { update, store, raw } = setup();
  const items = [task('sub', 'session'), task('session'), task('other'), task('other')];
  update(items);
  assert.equal(store.agent('id').status, 'working');
  assert.equal(store.snapshot.agents.length, 3);
  const sub = store.snapshot.agents.find(a => a.kind === 'sub');
  assert.equal(sub.parentId, 'id');
  assert.equal(sub.roomId, 'room');
  assert.equal(store.snapshot.rooms.length, 2);
  assert.equal(raw.agents.length, 1);
  store.setSnapshot({ ...raw, agents: [...raw.agents, { ...raw.agents[0], id: 'new', sessionId: 'other' }] });
  assert.equal(store.snapshot.agents.length, 3);
  assert.equal(store.snapshot.rooms.length, 1);
  assert.equal(store.agent('new').status, 'working');
  update([]);
  assert.equal(store.snapshot.agents.length, 2);
  assert.equal(store.agent('id').status, 'idle');
});

test('pedidos e reprodução preservam o próprio estado', () => {
  const { store, update, raw } = setup({ agent: { status: 'waiting', permission: { id: 'p' } } });
  update([task('session'), task('other')]);
  assert.equal(store.agent('id').status, 'waiting');
  const rendered = store.snapshot;
  store.replaying = true;
  store.setSnapshot(raw);
  update([task('hidden')]);
  assert.equal(store.snapshot, raw);
  store.replaying = false;
  store.setSnapshot({ ...rendered, serverTime: 50 });
  assert.equal(store.snapshot.agents.length, 2);
  update([]);
  assert.equal(store.snapshot.agents.length, 1);
  assert.equal(store.snapshot.rooms.length, 1);
  assert.equal(store.agent('id').permission.id, 'p');
});

test('ferramenta com o mesmo identificador do pai não recebe o estado da conversa', () => {
  const { raw, store, update } = setup();
  const parent = { ...raw.agents[0], provider: 'claude', account: '.claude-mac' };
  store.setSnapshot({ ...raw, agents: [parent, { ...parent, id: 'tool', kind: 'sub', parentId: parent.id }] });
  update([{ ...task('session'), provider: 'claude' }]);
  assert.equal(store.agent('id').status, 'working');
  assert.equal(store.agent('tool').status, 'idle');
  assert.equal(store.snapshot.agents.length, 2);
});
