'use strict'

const $ = id => document.getElementById(id)
const send = (action, data) => window.qd.send(action, data)
const groups = { ia: 'IA', other: 'Criativos e outros' }
const modal = document.querySelector('dialog')
const form = $('editor')
const prefsKey = 'quotadesk.central.cards.1'
const marks = new Map(Object.entries({
  t3: 'T3', habblaud: 'Hb', openbot: 'Ob', chatgpt: 'G', claude: '✳',
  gemini: '✦', higgsfield: 'H', codex: '›_', pc: 'PC', antigravity: 'A'
}))
const tones = new Map(Object.entries({
  codex: 0, claude: 1, antigravity: 2, openbot: 3, t3: 4, gemini: 5, higgsfield: 6,
  habblaud: 7, chatgpt: 2, pc: 0, flow: 5
}))
let state = { apps: [], tabs: [], cards: [], active: '' }
let shelf = false, editing = null, previous = '', section = '', dragging = null
let layoutKey = '', chromeKey = '', cardsKey = '', resultsKey = '', modalKey = ''
let prefs = { order: [], hidden: [], collapsed: false }
try {
  const saved = JSON.parse(localStorage.getItem(prefsKey))
  if (Array.isArray(saved?.order) && Array.isArray(saved.hidden)) prefs = saved
} catch {}

function node(tag, className, text) {
  const el = document.createElement(tag)
  if (className) el.className = className
  if (text !== undefined) el.textContent = text
  return el
}

function icon(el, name) {
  if (!el.textContent.trim()) {
    el.classList.add('icon')
    el.setAttribute('aria-label', el.title)
  }
  const ns = 'http://www.w3.org/2000/svg'
  const svg = document.createElementNS(ns, 'svg')
  const use = document.createElementNS(ns, 'use')
  use.setAttribute('href', '#' + name)
  svg.setAttribute('aria-hidden', 'true')
  svg.append(use)
  el.prepend(svg)
}
for (const el of document.querySelectorAll('[data-icon]')) icon(el, el.dataset.icon)

function button(title, onClick, symbol) {
  const el = node('button')
  el.type = 'button'
  el.title = title
  el.onclick = onClick
  if (symbol) icon(el, symbol)
  return el
}

function emblem(item) {
  const id = item.id.toLowerCase()
  const initials = marks.get(id) || Array.from(item.name.trim())[0]?.toUpperCase() || '•'
  const el = node('span', 'mark', initials)
  el.dataset.tone = tones.get(id) ?? [...id].reduce((n, ch) => (n + ch.codePointAt(0)) % 8, 0)
  el.setAttribute('aria-hidden', 'true')
  return el
}

function parse(text) {
  try {
    const u = new URL(text)
    if (u.username || u.password) return null
    if (u.protocol === 'https:' || (u.protocol === 'http:' && ['localhost', '127.0.0.1', '[::1]'].includes(u.hostname))) return u
  } catch {}
  return null
}

const appFor = id => state.apps.find(item => item.id === id)
const pageFor = id => state.pages?.find(item => item.id === id) || appFor(id) || { id, name: 'Página' }
const groupItems = group => state.apps.filter(x => x.group === group)
const cardsInOrder = () => [...state.cards].sort((a, b) =>
  (prefs.order.indexOf(a.id) + 1 || Infinity) - (prefs.order.indexOf(b.id) + 1 || Infinity))

function placeView() {
  const rect = $('stage').getBoundingClientRect()
  const bounds = !state.active || shelf || modal.open || state.error || rect.width < 2 || rect.height < 2
    ? null : { x: Math.round(rect.left), y: Math.round(rect.top), width: Math.floor(rect.width), height: Math.floor(rect.height) }
  const key = JSON.stringify([state.active, bounds])
  if (key !== layoutKey) {
    layoutKey = key
    send('bounds', bounds)
  }
}

new ResizeObserver(placeView).observe($('stage'))
window.addEventListener('resize', placeView)

function choose(id, action = 'select') {
  const wasLocal = shelf
  shelf = false
  send(wasLocal && id === state.active ? 'select' : action, id)
  if (wasLocal) render()
}

function shift(list, from, to) {
  const out = list.slice()
  out.splice(to, 0, out.splice(from, 1)[0])
  return out
}

function saveCards(next) {
  prefs = { ...prefs, ...next }
  try { localStorage.setItem(prefsKey, JSON.stringify(prefs)) } catch {}
  render()
}

function move(kind, from, to, group) {
  if (kind === 'tabs') {
    send('tabs', shift(state.tabs, state.tabs.indexOf(from), state.tabs.indexOf(to)))
    return
  }
  if (kind === 'cards') {
    const order = cardsInOrder().map(x => x.id)
    saveCards({ order: shift(order, order.indexOf(from), order.indexOf(to)) })
    return
  }
  const apps = [...groupItems('ia'), ...groupItems('other')]
  const item = appFor(from)
  const target = appFor(to)
  if (!item) return
  const changed = { ...item, group: target?.group ?? group }
  const out = apps.filter(a => a.id !== from)
  if (target) out.splice(apps.indexOf(target), 0, changed)
  else out.push(changed)
  send('apps', out)
}

function draggable(el, kind, id, group) {
  if (id) {
    el.draggable = true
    el.ondragstart = e => {
      dragging = { kind, id }
      e.dataTransfer.setData('text/plain', kind)
      e.dataTransfer.effectAllowed = 'move'
      el.classList.add('dragging')
    }
    el.ondragend = () => {
      dragging = null
      el.classList.remove('dragging')
      document.querySelectorAll('.target').forEach(n => n.classList.remove('target'))
    }
  }
  el.ondragover = e => {
    if (dragging?.kind !== kind) return
    e.preventDefault()
    e.stopPropagation()
    el.classList.add('target')
  }
  el.ondragleave = () => el.classList.remove('target')
  el.ondrop = e => {
    e.preventDefault()
    e.stopPropagation()
    el.classList.remove('target')
    if (dragging?.kind === kind && dragging.id !== id) move(kind, dragging.id, id, group)
    dragging = null
  }
}

function editOnRightClick(el, item) {
  el.oncontextmenu = event => {
    event.preventDefault()
    edit(item)
  }
}

function renderChrome() {
  const { active, apps, tabs, canBack, canForward, loading } = state
  const key = JSON.stringify([active, apps, tabs, state.pages, shelf])
  if (key !== chromeKey) {
    chromeKey = key
    const dock = $('dock'), tabBar = $('tabs')
    dock.replaceChildren()
    tabBar.replaceChildren()
    for (const [group, name] of Object.entries(groups)) {
      const cluster = node('div', 'cluster')
      cluster.setAttribute('role', 'group')
      cluster.setAttribute('aria-label', name)
      draggable(cluster, 'apps', null, group)
      for (const item of groupItems(group)) {
        const el = button(item.name, () => choose(item.id, 'toggle'))
        el.setAttribute('aria-label', item.name)
        el.setAttribute('aria-pressed', item.id === active && !shelf)
        el.classList.toggle('open', tabs.includes(item.id))
        el.append(emblem(item))
        editOnRightClick(el, item)
        draggable(el, 'apps', item.id)
        cluster.append(el)
      }
      dock.append(cluster)
    }
    for (const id of tabs) {
      const item = pageFor(id)
      const tab = node('div', 'tab')
      const current = id === active && !shelf
      tab.classList.toggle('active', current)
      const select = button(item.name, () => choose(id))
      select.setAttribute('aria-pressed', current)
      select.append(emblem(appFor(id) || item), node('span', 'name', item.name))
      tab.append(select, button('Fechar ' + item.name, () => send('close', id), 'x'))
      draggable(tab, 'tabs', id)
      tabBar.append(tab)
    }
    for (const nav of [dock, tabBar]) nav.querySelector('[aria-pressed="true"]')?.scrollIntoView({ block: 'nearest', inline: 'nearest' })
  }
  const local = !active || shelf
  $('library').setAttribute('aria-pressed', local)
  $('address').hidden = local
  const currentURL = pageFor(active)?.url || ''
  if (document.activeElement !== $('location') || previous !== active) {
    $('location').value = currentURL
    $('location').setCustomValidity('')
  }
  $('back').disabled = local || !canBack
  $('forward').disabled = local || !canForward
  $('reload').disabled = $('external').disabled = local
  $('live').disabled = local || !active.startsWith('t3')
  document.body.classList.toggle('loading', !!loading && !local)
}

function renderLibrary() {
  $('shelf').hidden = !!state.active && !shelf
  if ($('shelf').hidden) return
  $('return').hidden = !state.active
  const query = $('filter').value.trim().toLocaleLowerCase()
  const key = JSON.stringify([state.apps, query])
  if (key === resultsKey) return
  resultsKey = key
  const results = $('results')
  results.replaceChildren()
  for (const [group, name] of Object.entries(groups)) {
    const tiles = node('div', 'tiles')
    for (const item of groupItems(group)) {
      const host = parse(item.url)?.host || 'Configurar endereço'
      if (!(item.name + ' ' + host).toLocaleLowerCase().includes(query)) continue
      const tile = node('div', 'tile')
      const select = button(item.name, () => item.url ? choose(item.id, 'toggle') : edit(item))
      const info = node('span')
      info.append(node('strong', '', item.name), node('small', '', host))
      select.append(emblem(item), info)
      tile.append(select, button('Editar ' + item.name, () => edit(item), 'edit'))
      draggable(tile, 'apps', item.id)
      tiles.append(tile)
    }
    if (tiles.childElementCount) results.append(node('h3', '', name), tiles)
  }
  if (!results.childElementCount) results.append(node('p', '', query ? 'Nenhum atalho encontrado.' : 'Adicione um link para começar.'))
}

function renderCards() {
  const key = JSON.stringify([state.cards, prefs])
  if (key === cardsKey) return
  cardsKey = key
  const cards = $('cards')
  const collapsed = !!prefs.collapsed
  cards.closest('footer').classList.toggle('collapsed', collapsed)
  $('collapse').title = collapsed ? 'Mostrar cartões' : 'Recolher cartões'
  $('collapse').setAttribute('aria-label', $('collapse').title)
  $('collapse').setAttribute('aria-expanded', !collapsed)
  const visible = cardsInOrder().filter(item => !prefs.hidden.includes(item.id))
  cards.style.setProperty('--columns', visible.length === 4 ? 2 : Math.min(visible.length || 1, 3))
  cards.replaceChildren()
  for (const item of visible) {
    const card = node('article')
    const badge = emblem(item)
    card.dataset.tone = badge.dataset.tone
    const head = node('div', 'identity')
    const status = node('span', 'status', item.status)
    status.title = item.status || ''
    head.append(badge, node('b', '', item.name), status)
    card.append(head)
    for (const line of item.lines || []) {
      const row = node('div', 'reading')
      row.title = line.label + ' · ' + line.value
      row.append(node('span', '', line.label), node('span', '', line.value))
      card.append(row)
      if (Number.isFinite(line.percent)) {
        const meter = node('progress')
        meter.max = 100
        meter.value = Math.max(0, Math.min(100, line.percent))
        meter.setAttribute('aria-label', line.label)
        card.append(meter)
      }
    }
    draggable(card, 'cards', item.id)
    cards.append(card)
  }
  if (!visible.length) cards.append(node('p', '', state.cards.length ? 'Cartões ocultos' : 'Aguardando leituras…'))
}

function render() {
  renderChrome()
  renderLibrary()
  renderCards()
  $('failure').hidden = !state.error || shelf || !state.active
  $('error').textContent = state.error || ''
  if (modal.open && section) renderOptions()
  $('newtab').disabled = state.tabs.length >= 64
  previous = state.active
  placeView()
}

function settings(category) {
  section = category
  $('title').textContent = 'Configurações'
  $('options').hidden = false
  form.hidden = true
  renderOptions()
  if (!modal.open) modal.showModal()
  placeView()
}

function renderOptions() {
  const apps = section === 'apps'
  const key = JSON.stringify([section, state.apps, prefs, state.cards.map(x => x.id)])
  if (key === modalKey) return
  modalKey = key
  $('shortcuts').setAttribute('aria-pressed', apps)
  $('appearance').setAttribute('aria-pressed', !apps)
  $('another').hidden = !apps
  $('another').disabled = state.apps.length >= 64
  const rows = $('rows')
  rows.replaceChildren()
  const items = apps ? [...groupItems('ia'), ...groupItems('other')] : cardsInOrder()
  rows.append(node('p', '', apps
    ? 'Arraste os atalhos ou use as setas. Ao alterar o endereço ou remover um atalho, a aba correspondente será fechada.'
    : 'Marque os cartões que deseja ver no rodapé e arraste para ordená-los.'))
  let group = ''
  items.forEach((item, i) => {
    if (apps && item.group !== group) {
      group = item.group
      rows.append(node('h3', '', groups[group]))
    }
    const row = node('div', 'row')
    const title = node('div', 'name', item.name)
    row.append(emblem(item), title)
    if (apps) {
      title.append(node('small', '', parse(item.url)?.host || ''))
      row.append(button('Editar ' + item.name, () => edit(item), 'edit'))
    } else {
      const input = node('input')
      input.type = 'checkbox'
      input.checked = !prefs.hidden.includes(item.id)
      input.setAttribute('aria-label', 'Exibir ' + item.name)
      input.onchange = () => saveCards({ hidden: input.checked ? prefs.hidden.filter(x => x !== item.id) : [...prefs.hidden, item.id] })
      row.append(input)
    }
    const order = (delta, label) => {
      const target = items[i + delta]
      const b = button(label + item.name, () => move(section, item.id, target.id), 'down')
      b.disabled = !target || (apps && item.group !== target.group)
      if (delta < 0) b.classList.add('up')
      return b
    }
    row.append(order(-1, 'Subir '), order(1, 'Descer '))
    draggable(row, section, item.id)
    rows.append(row)
  })
  if (!items.length) rows.append(node('p', '', apps ? 'Sem atalhos salvos.' : 'Aguardando leituras…'))
}

function edit(item, temporary = false) {
  section = ''
  editing = item
  $('options').hidden = true
  form.hidden = false
  $('details').hidden = temporary
  $('remove').hidden = !item
  $('remove').textContent = 'Remover'
  $('title').textContent = temporary ? 'Nova aba' : item ? 'Editar atalho' : 'Adicionar atalho'
  $('save').textContent = temporary ? 'Abrir' : 'Salvar'
  form.elements.url.setCustomValidity('')
  form.elements.url.value = item?.url || ''
  form.elements.name.value = item?.name || ''
  form.elements.group.value = item?.group || 'ia'
  form.elements.t3.checked = !!item?.id.startsWith('t3')
  form.elements.t3.parentElement.hidden = !!item
  if (!modal.open) modal.showModal()
  form.elements.url.focus()
  form.elements.url.select()
  placeView()
}

function readAddress(field, permanent) {
  const url = parse(field.value.trim())
  if (!url || url.href.length > 4096) field.setCustomValidity('Use HTTPS ou HTTP local, sem usuário ou senha.')
  else if (permanent && ([...url.searchParams.keys()].some(k=>/token|secret|password|pairing|access.key|code|auth|signature|session|key/i.test(k)) || url.hash)) {
    field.setCustomValidity('Use o endereço principal, sem códigos de acesso.')
  } else return url
  field.reportValidity()
  return null
}

form.onsubmit = event => {
  event.preventDefault()
  const temporary = $('details').hidden
  const url = readAddress(form.elements.url, !temporary)
  if (!url) return
  if (temporary) {
    shelf = false
    send('new', url.href)
  } else {
    const item = {
      id: editing?.id || (form.elements.t3.checked ? 't3-' : 'link-') + crypto.randomUUID(),
      name: form.elements.name.value.trim() || url.hostname.slice(0, 48),
      url: url.href,
      group: form.elements.group.value
    }
    send('apps', editing ? state.apps.map(a => a.id === editing.id ? item : a) : [...state.apps, item])
  }
  modal.close()
}

$('remove').onclick = () => {
  if (!editing) return
  if ($('remove').textContent === 'Remover') {
    $('remove').textContent = 'Confirmar remoção'
    return
  }
  send('apps', state.apps.filter(x => x.id !== editing.id))
  modal.close()
}
$('address').onsubmit = event => {
  event.preventDefault()
  const url = readAddress($('location'), false)
  if (url) {
    $('location').blur()
    send('navigate', url.href)
  }
}
for (const field of [form.elements.url, $('location')]) {
  field.maxLength = 4096
  field.oninput = () => field.setCustomValidity('')
}
$('location').onfocus = () => $('location').select()
$('location').onkeydown = e => {
  if (e.key === 'Escape') {
    $('location').value = pageFor(state.active).url || ''
    $('location').setCustomValidity('')
    $('location').blur()
  }
}
$('prefs').onclick = $('shortcuts').onclick = () => settings('apps')
$('customize').onclick = $('appearance').onclick = () => settings('cards')
$('another').onclick = $('addlink').onclick = $('create').onclick = () => edit(null)
$('newtab').onclick = () => edit(null, true)
$('dismiss').onclick = $('cancel').onclick = () => modal.close()
modal.onclose = () => { section = ''; render() }
$('filter').oninput = renderLibrary
$('library').onclick = $('home').onclick = () => {
  shelf = !shelf && !!state.active
  render()
  if (!$('shelf').hidden) $('filter').focus()
}
$('return').onclick = () => { shelf = false; render() }
$('collapse').onclick = () => saveCards({ collapsed: !prefs.collapsed })
$('refresh').onclick = () => {
  send('refresh')
  $('refresh').classList.add('cycling')
  setTimeout(() => $('refresh').classList.remove('cycling'), 850)
}
$('panel').onclick = () => { modal.close(); send('panel') }
for (const action of ['back', 'forward', 'reload', 'external', 'live']) $(action).onclick = () => send(action)
for (const bar of [$('tabs'), $('dock')]) {
  bar.onwheel = e => {
    if (!e.deltaX && !e.ctrlKey && bar.scrollWidth > bar.clientWidth) {
      e.preventDefault()
      bar.scrollLeft += e.deltaY
    }
  }
}
$('retry').onclick = () => send('reload')
window.qd.onState(next => {
  if (next.active !== state.active) {
    shelf = false
    $('filter').value = ''
  }
  state = next
  $('addlink').disabled = $('create').disabled = state.apps.length >= 64
  render()
})
