const FILE_LIMIT = 128;
const PART_LIMIT = 32;
const DIFF_LIMIT = 48000;
const TURN_DIFF_LIMIT = 384000;
const FILE_KIND = { add: "Criado", update: "Alterado", delete: "Excluído", write: "Gravado", delivery: "Entregue" };
const IMAGE_FILE = /\.(png|jpe?g|gif|webp|bmp|ico|avif|svg)$/i;

/** A link target as written in markdown ("Minha%20pasta") back to the real name; a bad escape keeps the text. */
function unescapePath(path) {
  if (!/%[0-9a-f]{2}/i.test(path)) return path;
  try { return decodeURIComponent(path); } catch { return path; }
}
/**
 * The full Windows path (case kept): file:/// undone, relative paths on the working folder, ".." resolved.
 * A raw path keeps a literal "%HH": only file:/// URIs are decoded here, and markdown link targets are
 * decoded where they are read (deliveredPaths), since those are the ones written encoded.
 */
function fullPath(path) {
  let full = path.replace(/^<(.+)>$/, "$1");
  if (/^file:\/\/\//i.test(full)) {
    try { full = decodeURIComponent(full.slice(8)); } catch { return ""; }
  }
  full = full.replace(/:\d+$/, "").replace(/\//g, "\\");
  if (!/^[a-z]:\\/i.test(full)) {
    if (/^[\\]|:/.test(full)) return "";
    const cwd = S.cwd || S.scratch;
    if (cwd) full = cwd.replace(/\//g, "\\").replace(/\\+$/, "") + "\\" + full;
  }
  const segments = [];
  for (const part of full.split("\\").filter(Boolean)) {
    if (part === "." || part === "..") {
      if (part === ".." && segments.length > 1) segments.pop();
    } else segments.push(part);
  }
  return segments.join("\\");
}
function fileKey(path) { return fullPath(path).toLowerCase(); }

function boundPart(diff, label) {
  return { diff: diff.slice(0, DIFF_LIMIT), label, clipped: diff.length > DIFF_LIMIT };
}

function responseFile(path, kind, parts = []) {
  if (typeof path !== "string") return null;
  const trimmed = path.trim();
  const bare = trimmed.replace(/^<(.+)>$/, "$1");
  if (!bare || bare.length > 2048 || /[\u0000-\u001f<>"|?*]/.test(bare)) return null;
  const key = fileKey(trimmed);
  return key ? { key, path: bare, kind, parts } : null;
}

function trackFile(file) {
  if (!file) return;
  const files = S.responseFiles || (S.responseFiles = new Map()), old = files.get(file.key);
  if (!old) {
    if (files.size >= FILE_LIMIT) { S.filesClipped = true; return; }
    files.set(file.key, { path: file.path, kind: file.kind, parts: [] });
  }
  const entry = files.get(file.key);
  if (old && file.kind !== "delivery") {
    if (old.kind === "delivery") entry.path = file.path;
    entry.kind = old.kind === "add" && file.kind === "update" ? "add" : file.kind;
  }
  for (const part of file.parts) {
    if (entry.parts.length >= PART_LIMIT || (S.diffSize || 0) + part.diff.length > TURN_DIFF_LIMIT) {
      entry.clipped = true;
      break;
    }
    entry.parts.push(part);
    S.diffSize = (S.diffSize || 0) + part.diff.length;
  }
  if (file.clipped) entry.clipped = true;
}

function deliveredPaths(text) {
  const body = el("div");
  body.innerHTML = markdown(text);
  // (item 32): mantem caminhos literais ("docs/100%20.md", Windows, <...>) intactos ate o resolvedor; apenas URIs file:/// sao decodificadas (uma vez).
  const paths = [...body.querySelectorAll(".local-path")].map(a => a.dataset.path);
  let fence = null;
  for (const line of text.split("\n")) {
    const marker = line.match(/^\s*(\x60{3,}|~{3,})/);
    if (marker) {
      if (!fence) fence = marker[1][0];
      else if (fence === marker[1][0]) fence = null;
      continue;
    }
    if (fence) continue;
    const output = line.match(/^\s*(?:[-*+]\s+)?(?:\*\*)?(?:sa[ií]da|arquivo(?:s)? entregue(?:s)?|salv[oa])\s*(?:em\b\s*:?\s*|:\s*)(?:\*\*)?\s*(.*?)\s*$/i)?.[1];
    if (!output || /^\[/.test(output)) continue;
    const wrapped = output.match(/^[\x60<"]([^\x60>"]+)[\x60>"]/);
    const path = wrapped ? wrapped[1] : output.replace(/[.!]$/, "");
    if (/^(?:[a-z]:[\\/]|file:\/\/\/|\.{1,2}[\\/])|^[^\s]+[\\/]|[.][a-z0-9]{1,12}(?::\d+)?$/i.test(path))
      paths.push(path);
  }
  return paths;
}

function collectDelivery(text) {
  for (const path of deliveredPaths(text)) trackFile(responseFile(path, "delivery"));
}

function claudeFile(name, input, result, output) {
  if (!input) return null;
  if (/^(?:.*__)?SendUserFile$/i.test(name)) return responseFile(input.file_path || input.path, "delivery");
  const path = input.file_path || (name === "NotebookEdit" && input.notebook_path);
  const edits = name === "MultiEdit" ? input.edits : [input];
  let kind = "update", parts = [], clipped = !!input.qdChangesClipped;
  if (name === "Write") {
    if (result?.type === "create" || /file created successfully/i.test(output)) kind = "add";
    else kind = result?.type === "update" || /\b(?:has been updated|was overwritten)\b/i.test(output) ? "update" : "write";
    if (typeof input.content === "string")
      parts.push(boundPart(snippetDiff("", input.content), kind === "add" ? "Conteúdo criado" : "Conteúdo gravado · versão anterior indisponível"));
  } else if (name === "Edit" || name === "MultiEdit") {
    if (Array.isArray(edits)) for (const edit of edits.slice(0, PART_LIMIT)) {
      if (typeof edit?.old_string !== "string" || typeof edit.new_string !== "string") continue;
      const label = edit.replace_all ? "Trecho substituído · pode ocorrer várias vezes" : "Trecho substituído";
      parts.push(boundPart(snippetDiff(edit.old_string, edit.new_string), label));
    }
    if (edits?.length > PART_LIMIT) clipped = true;
  } else if (name === "NotebookEdit") {
    if (typeof input.new_source === "string" && input.edit_mode !== "delete") {
      const label = input.edit_mode === "insert" ? "Célula inserida" : "Nova célula · versão anterior indisponível";
      parts.push(boundPart(snippetDiff("", input.new_source), label));
    }
  } else return null;
  const file = responseFile(path, kind, parts);
  if (file && clipped) file.clipped = true;
  return file;
}

function codexFiles(changes) {
  const files = [];
  // Marked before cutting: a list past the limit no longer loses its warning.
  if (Array.isArray(changes) && changes.length > FILE_LIMIT) S.filesClipped = true;
  for (const c of Array.isArray(changes) ? changes.slice(0, FILE_LIMIT) : []) {
    if (!c || typeof c !== "object") continue;
    const type = typeof c.kind === "string" ? c.kind : c.kind?.type;
    const kind = type === "add" || type === "delete" ? type : "update";
    const parts = typeof c.diff === "string" && c.diff.length ?
      [boundPart(c.content === true ? snippetDiff(kind === "delete" ? c.diff : "", kind === "delete" ? "" : c.diff) : c.diff,
        c.content === true ? "Conteúdo do arquivo" : "Diff do Codex")] : [];
    const file = responseFile(c.kind?.movePath || c.path, kind, parts);
    if (c.clipped && file) file.clipped = true;
    if (file) files.push(file);
  }
  return files;
}

function openChanges(files, path, agent) {
  post({ t: "showDiff", files, path }, agent);
}

function toolChanges(tool, files) {
  files = files.filter(file => file.kind !== "delivery");
  if (!tool || !files.length || tool.changes) return;
  const agent = S.provider, button = el("button", "btn file-tool-diff", "Ver mudanças");
  tool.changes = button;
  button.onclick = () => openChanges(files, files.length === 1 ? files[0].path : undefined, agent);
  tool.d.appendChild(button);
}

function clearResponseFiles() {
  S.responseFiles = null; S.aggregateDiff = null; S.aggregateClipped = false; S.diffSize = 0; S.filesClipped = false;
  S.changeTurnId = null;
  thumbnails.clear();
  queuedThumbnails.length = 0;
}

function recordAggregateDiff(diff, clipped = false) {
  if (typeof diff !== "string") return;
  S.aggregateDiff = diff.slice(0, TURN_DIFF_LIMIT);
  S.aggregateClipped = clipped || diff.length > TURN_DIFF_LIMIT;
}

function takeResponseFiles() {
  const aggregate = unifiedFiles(S.aggregateDiff);
  if (S.aggregateClipped && aggregate.length) aggregate[aggregate.length - 1].clipped = true;
  for (const file of codexFiles(aggregate)) {
    const old = S.responseFiles?.get(file.key);
    if (!old || old.kind === "delivery") trackFile(file);
    else if (!old.parts.length) {
      file.kind = old.kind;
      trackFile(file);
    }
  }
  const files = [...(S.responseFiles?.values() || [])];
  const clipped = !!S.filesClipped || !!S.aggregateClipped || aggregate.length > FILE_LIMIT;
  clearResponseFiles();
  return { files, clipped };
}

const thumbnails = new Map();
const queuedThumbnails = [];
let thumbnailSequence = 0;
function requestThumbnails() {
  while (thumbnails.size < 2 && queuedThumbnails.length) {
    const img = queuedThumbnails.shift();
    if (!img?.isConnected) continue;
    const request = String(++thumbnailSequence);
    thumbnails.set(request, img);
    post({ t: "fileThumbnail", path: img.dataset.path, request }, img.dataset.agent);
  }
}
const thumbnailObserver = typeof IntersectionObserver === "function" ? new IntersectionObserver(entries => {
  for (const entry of entries) if (entry.isIntersecting) {
    const img = entry.target.thumbnail;
    thumbnailObserver.unobserve(entry.target);
    if (img?.isConnected && queuedThumbnails.length < FILE_LIMIT) queuedThumbnails.push(img);
  }
  requestThumbnails();
}) : null;

function receiveThumbnail(m) {
  const img = thumbnails.get(m.request);
  thumbnails.delete(m.request);
  requestThumbnails();
  if (img?.isConnected && typeof m.url === "string" && /^data:image\/(?:png|jpeg|gif|webp);base64,[a-z0-9+/=]+$/i.test(m.url)) {
    img.onload = () => { img.hidden = false; img.previousElementSibling.hidden = true; };
    img.src = m.url;
  }
}

function fileIcon(path) {
  if (IMAGE_FILE.test(path)) return "🖼";
  if (/\.(mp4|mov|mkv|webm|m4v)$/i.test(path)) return "🎞";
  if (/\.(mp3|wav|ogg|flac)$/i.test(path)) return "♫";
  if (/\.(csv|xlsx?|ods)$/i.test(path)) return "▦";
  if (/\.(cs|js|ts|py|json|html|css|ps1)$/i.test(path)) return "⌘";
  if (/\.(zip|7z|rar)$/i.test(path)) return "▣";
  return "📄";
}

// Helper files of the agent (its scratch/temp folder): listed last, dimmed.
const SCRATCH_FILE = /\\appdata\\local\\temp\\|\\scratchpad\\/i;
const KIND_PLURAL = { delivery: ["entregue", "entregues"], add: ["criado", "criados"], update: ["alterado", "alterados"], write: ["gravado", "gravados"], delete: ["excluído", "excluídos"] };
/**
 * The files of an answer: one closed line
 * ("📎 7 arquivos · 3 entregues · 2 alterados") that opens into thin one-line rows. Delivered files first, the agent's
 * own helper scripts last.
 */
function drawResponseFiles(files, clipped, place) {
  if (!files.length && !clipped) return;
  const agent = S.provider;
  const rank = f => f.kind === "delivery" ? 0 : SCRATCH_FILE.test(fullPath(f.path) || f.path) ? 2 : 1;
  files = files.slice().sort((a, b) => rank(a) - rank(b));
  const box = el("details", "response-files"), head = el("summary", "files-heading");
  const counts = {};
  for (const f of files) counts[f.kind] = (counts[f.kind] || 0) + 1;
  const parts = Object.keys(KIND_PLURAL).filter(k => counts[k]).map(k => counts[k] + " " + KIND_PLURAL[k][counts[k] === 1 ? 0 : 1]);
  head.append(el("span", "files-chevron", "▸"), el("b", null, files.length ? `📎 ${files.length} arquivo${files.length === 1 ? "" : "s"} desta resposta` : "📎 Arquivos desta resposta"),
    el("span", "files-summary", files.length ? parts.join(" · ") : "lista truncada"));
  const changed = files.filter(file => file.kind !== "delivery");
  if (changed.length) {
    const all = el("button", "btn", "Todas as mudanças");
    all.onclick = e => { e.preventDefault(); e.stopPropagation(); openChanges(changed, undefined, agent); };
    head.appendChild(all);
  }
  box.appendChild(head);
  for (const file of files) {
    const path = file.path;
    let display = fullPath(path) || path.replace(/:\d+$/, "");   // raw path kept as written
    const cut = Math.max(display.lastIndexOf("/"), display.lastIndexOf("\\"));
    const row = el("div", "response-file" + (rank(file) === 2 ? " scratch" : "")), open = el("button", "file-open"), icon = el("span", "file-icon", fileIcon(display));
    open.type = "button"; open.title = display;
    open.onclick = () => post({ t: "openPath", path: display, action: "open" }, agent);
    const img = el("img", "file-thumb"); img.hidden = true; img.alt = "";
    const info = el("span", "file-info");
    const count = changeCount(file);
    // Seen by comparing the folder, not reported by the agent: any program may have made that change.
    const stats = el("span", "file-kind", (FILE_KIND[file.kind] || FILE_KIND.delivery) + (file.observed ? " · observado na pasta" : "") +
      (count ? " · " + count + (file.clipped || file.parts.some(part => part.clipped || /Trecho|indisponível/.test(part.label)) ? " no trecho" : "") : ""));
    info.append(el("b", null, display.slice(cut + 1) || display), stats, el("span", "file-folder", display.slice(0, cut) || S.cwd || S.scratch || "."));
    open.append(icon, img, info);
    const reveal = el("button", "btn icon", "📂");
    reveal.title = "Mostrar na pasta";
    reveal.onclick = () => post({ t: "openPath", path: display, action: "reveal" }, agent);
    row.append(open, reveal);
    if (file.kind !== "delivery") {
      const diff = el("button", "btn icon", "±");
      diff.title = "Ver mudanças";
      diff.onclick = () => openChanges(changed, path, agent);
      row.appendChild(diff);
    } else if (changed.length) row.appendChild(el("span", "btn-gap"));   // keeps 📂 in one column
    box.appendChild(row);
    if (host && thumbnailObserver && file.kind !== "delete" && /\.(png|jpe?g|gif|webp)$/i.test(display)) {
      img.dataset.path = path; img.dataset.agent = agent;
      // Observe the visible button since the image starts hidden.
      open.thumbnail = img;
      thumbnailObserver.observe(open);
    }
  }
  if (clipped) box.appendChild(el("p", "files-clipped", "Parte dos arquivos ou mudanças excedeu o limite de exibição."));   // own class: shown at the table too
  if (files.some(f => f.observed)) box.appendChild(el("p", "files-observed", "Mudanças observadas na pasta durante a resposta: podem ter vindo do agente ou de outro programa."));
  if (place) {
    // Put back where its turn was, not at the end of the conversation; at the table it keeps its agent's colour.
    if (S.mesa) { box.dataset.by = agent; box.classList.add("c-" + agent); }
    place(box);
  } else add(box);
  return box;
}

function finishResponseFiles() {
  const { files, clipped } = takeResponseFiles();
  const box = drawResponseFiles(files, clipped);
  S.lastFiles = { box, files, clipped };
  return { files, clipped };
}

// ---- each turn's files, kept by (conversation, agent, turn) until the folder's answer for that turn
// The conversation: S.turnFiles belongs to the agent and is dropped when the conversation on screen changes (reset).
// The agent and turn: the host answers every fsDiff with {t:"fsChanges", agent, turn}, even when it found nothing.
const SAID_WAIT = 6000;
/** The block a late list of files goes after when the turn had none of its own. */
function lastBlockOf(agent) {
  let at = thread.lastElementChild;
  while (at && (at.classList.contains("dots") || (S.mesa && at.dataset.by && at.dataset.by !== agent && at.dataset.by !== "user"))) at = at.previousElementSibling;
  return at;
}
/** The turn that just ended, with its files as the agent reported them; the folder's answer completes it. */
function openTurnFiles(turn, response) {
  const map = S.turnFiles || (S.turnFiles = new Map());
  const last = S.lastFiles || {};
  // done: the record no longer waits (answer or timeout); answered: the folder's answer came, so a late
  // one is still merged into the card and the review after the record went; unavailable: the folder was not compared.
  const entry = { turn, agent: S.provider, mesaId: S.mesaId || "", convGen: S.convGen || 0, box: last.box || null, anchor: last.box || lastBlockOf(S.provider),
    files: (response.files || []).slice(), clipped: !!response.clipped, said: null, text: "", row: null, done: false, answered: false,
    unavailable: false, cancelled: false, note: null, waiters: [], reviewTimer: 0, sent: false, timer: 0 };
  const old = map.get(turn);
  if (old) flushSaid(old);
  map.set(turn, entry);
  while (map.size > 12) { const [k, e] = map.entries().next().value; flushSaid(e); e.cancelled = true; runWaiters(e); map.delete(k); }
  return entry;
}
/** The table's record of a turn goes to the host once, with the files observed in the folder when they came in time. */
function flushSaid(entry) {
  if (!entry || entry.cancelled || entry.sent || !entry.said) return;
  entry.sent = true; clearTimeout(entry.timer);
  const s = entry.said;
  // The turn's own id goes with it: the host decides its handoff by how that very turn ended.
  if (s.text || entry.files.length || entry.clipped)
    post({ t: "said", text: s.text, files: entry.files, clipped: entry.clipped, diff: s.diff, halted: s.halted, mesaId: entry.mesaId, convGen: entry.convGen || 0,
      ...(entry.turn > 0 ? { turn: entry.turn } : {}) }, entry.agent);
}
// ---- the review waits for the folder's answer of its turn
const REVIEW_WAIT = 15000;
/** Runs <go> once the folder's answer for this turn came, or after REVIEW_WAIT (then the comparison counts as unavailable). */
function whenCompared(entry, go) {
  if (!entry || entry.cancelled) return;
  if (entry.answered) { go(); return; }
  entry.waiters.push(go);
  if (!entry.reviewTimer) entry.reviewTimer = setTimeout(() => { entry.reviewTimer = 0; if (entry.cancelled) return; if (!entry.answered) { entry.unavailable = true; markUnavailable(entry); } runWaiters(entry); }, REVIEW_WAIT);
}
function runWaiters(entry) {
  if (!entry) return;
  clearTimeout(entry.reviewTimer); entry.reviewTimer = 0;
  const list = entry.waiters || []; entry.waiters = [];
  if (entry.cancelled) return;
  for (const go of list) try { go(); } catch (e) { console.error(e); }
}
/** "Comparação indisponível" under the turn's card (or its last block), never read as a turn without changes. */
function markUnavailable(entry) {
  if (!entry.unavailable || entry.cancelled) return;
  if (entry.row && entry.row.isConnected && typeof reviewFiles === "function") reviewFiles(entry.row, entry.row._files);
  if (entry.note && entry.note.isConnected) return;
  const note = el("p", "files-observed", "Comparação da pasta indisponível nesta resposta (pasta grande ou lenta demais): aparecem só os arquivos que o agente informou.");
  if (S.mesa) { note.dataset.by = entry.agent; note.classList.add("c-" + entry.agent); }
  if (entry.box && entry.box.isConnected) entry.box.appendChild(note);
  else if (entry.row && entry.row.isConnected) entry.row.before(note);
  else if (entry.anchor && entry.anchor.isConnected) entry.anchor.after(note);
  else return;
  entry.note = note;
}
/** Waits for the folder's answer to write the record; past SAID_WAIT it goes with what is known. */
function armSaid(entry, said, text, row) {
  if (!entry || entry.cancelled) return;
  entry.said = said; entry.text = text; entry.row = row;
  if (entry.done) { flushSaid(entry); return; }
  entry.timer = setTimeout(() => { if (!entry.cancelled) { entry.done = true; flushSaid(entry); } }, SAID_WAIT);
}
/** Records still waiting go out now (the conversation is about to change: they belong to the one on screen). */
function flushTurnSaids() { each(() => { for (const e of (S.turnFiles || new Map()).values()) { e.done = true; flushSaid(e); } }); }
function dropTurnFiles() {
  for (const e of (S.turnFiles || new Map()).values()) {
    e.done = true;
    clearTimeout(e.timer);
    clearTimeout(e.reviewTimer);
    if (e.mesaId === (S.mesaId || "") && (e.convGen || 0) === (S.convGen || 0)) flushSaid(e);
    e.cancelled = true;
    e.waiters = [];
  }
  S.turnFiles = new Map();
}

// Files the agent wrote through the terminal: the host compared the working folder before and after the answer.
// Matched by agent and turn: the card, the review button and the record of that very turn are updated.
// A late answer (after the record went at SAID_WAIT) is still merged into that turn's card, review and persisted log.
function receiveFolderChanges(m) {
  if (typeof m.convGen === "number" && (S.convGen || 0) !== m.convGen) return;
  if (m.mesaId && S.mesaId && m.mesaId !== S.mesaId) return;
  const map = S.turnFiles;
  if (!map) return;
  const entry = map.get(m.turn) || (!map.has(m.turn) ? map.get(0) : null);
  if (!entry || entry.cancelled || entry.answered) return;
  entry.answered = true; entry.done = true; clearTimeout(entry.timer);
  entry.unavailable = !!m.unavailable;   // the answer itself says; a review that gave up waiting had marked it meanwhile
  if (!entry.unavailable && entry.row && entry.row.isConnected && typeof reviewFiles === "function") reviewFiles(entry.row, entry.row._files);
  const known = new Set(entry.files.map(f => fileKey(f.path)));
  const extra = [];
  for (const f of Array.isArray(m.files) ? m.files.slice(0, FILE_LIMIT) : []) {
    if (!f || typeof f.path !== "string" || !FILE_KIND[f.kind]) continue;
    const parts = typeof f.content === "string" ? [boundPart(snippetDiff("", f.content), "Conteúdo criado")] : [];
    const file = responseFile(f.path, f.kind, parts);
    if (file && !known.has(file.key)) { known.add(file.key); file.observed = true; extra.push(file); }
  }
  // The scanner's own cut is kept even when every file it returned was already on the card.
  const clippedNow = !entry.clipped && (!!m.clipped || (Array.isArray(m.files) && m.files.length > FILE_LIMIT));
  if (clippedNow) entry.clipped = true;
  if (extra.length || clippedNow) {
    entry.files = entry.files.concat(extra);
    const old = entry.box;
    const box = drawResponseFiles(entry.files, entry.clipped, node => {
      if (old && old.isConnected) old.replaceWith(node);
      else if (entry.anchor && entry.anchor.isConnected) entry.anchor.after(node);
      else thread.appendChild(node);
    });
    entry.box = box; entry.anchor = box;
    if (S.lastFiles && S.lastFiles.box === old) S.lastFiles = { box, files: entry.files, clipped: entry.clipped };
    // The table: the review of this turn now counts the files found in the folder too.
    if (S.mesa && typeof handoffRow === "function") {
      if (entry.row && entry.row.isConnected) reviewFiles(entry.row, entry.files);
      else if (entry.said && !hasPassBlock(entry.said.text)) {
        entry.row = handoffRow(entry.agent, entry.text, entry.files, entry.said.diff, node => box.after(node));
        entry.row._entry = entry;
      }
    }
  }
  markUnavailable(entry);
  const alreadySent = entry.sent;
  flushSaid(entry);
  if (alreadySent && S.mesa && (extra.length || clippedNow || entry.unavailable))
    post({ t: "saidUpdate", files: entry.files, clipped: entry.clipped, unavailable: !!entry.unavailable, mesaId: entry.mesaId, convGen: entry.convGen || 0,
      ...(entry.turn > 0 ? { turn: entry.turn } : {}) }, entry.agent);
  runWaiters(entry);   // a review asked meanwhile goes now, with these files
}
