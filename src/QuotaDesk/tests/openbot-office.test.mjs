import assert from 'node:assert/strict';
import { test } from 'node:test';
import { runInNewContext } from 'node:vm';
import { readFileSync } from 'node:fs';

const code = readFileSync(new URL('../assets/habblaud/office.js', import.meta.url),'utf8');
const origin = 'http://127.0.0.1:4747';
const agent = { id: '123456789abcdef0', state: 'working', provider: 'codex', started: 1234 };
const feed = { version: 1, at: Date.now(), agents: [agent] };

function setup() {
  const base = { meta: { startedAt: 1 }, accounts: [], agents: [], rooms: [] };
  const store = { snapshot: base, setSnapshot(s) { this.snapshot = s; }, agent(id) { return this.snapshot.agents.find(a => a.id === id); } };
  const window = { habblaud: { store } };
  window.top = window;
  let expire;
  runInNewContext(code, {
    window, location: { origin, pathname: '/' }, document: { querySelectorAll: () => [] },
    requestAnimationFrame: f => f(), setTimeout: f => { expire = f; }, clearTimeout: () => {}
  })(origin,'PC','Mac');
  return { base, store, update: window[Symbol.for('quotadesk.office')], expire: () => expire() };
}

test('OpenBot ocupa sua sala, sem misturar sessões, pedidos ou dados com o T3', () => {
  const { update, base, store, expire } = setup();
  const task = { session: agent.id, provider: agent.provider, started: 123, state: 'working' };
  update([task], null, { ...feed, agents: [{ ...agent, prompt: 'não exibir' }, agent] });
  assert.equal(base.agents.length, 0);
  assert.equal(store.snapshot.rooms.length, 2);
  assert.equal(store.snapshot.agents.length, 2);
  const bot = store.snapshot.agents.find(a => a.role === 'OpenBot');
  assert.equal(bot.status, 'working');
  assert.equal(bot.roomId, 'quotadesk:openbot');
  assert.equal(JSON.stringify(store.snapshot).includes('não exibir'), false);
  for (const state of ['waiting','idle']) {
    update([task], null, { ...feed, agents: [{ ...agent, state }] });
    assert.equal(store.agent(bot.id).status, state);
    assert.equal(store.agent(bot.id).permission, undefined);
  }
  expire();
  assert.equal(store.snapshot.agents.length, 1);
  assert.equal(store.snapshot.agents[0].role, 'T3 Code');
});

test('ignora leituras antigas, futuras, desconhecidas, excessivas ou malformadas', () => {
  const { update, store } = setup();
  for (const change of [{at: Date.now()-46000}, {at: Date.now()+6000}, {version: 2},
      {agents:[{...agent,id:'<img>'}]}, {agents:[{...agent,state:'other'}]},
      {agents:[{...agent,provider:'unknown'}]}, {agents:Array(65).fill(agent)}]) {
    update([], null, feed);
    assert.equal(store.snapshot.agents.length, 1);
    update([], null, {...feed,...change});
    assert.equal(store.snapshot.agents.length, 0);
    assert.equal(store.snapshot.rooms.length, 0);
  }
});
