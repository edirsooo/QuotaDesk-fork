// Shared by the chat and the isolated changes tab.
function diffLines(text) {
  return text === "" ? [] : text.replace(/\r\n?/g, "\n").replace(/\n$/, "").split("\n");
}

function snippetDiff(before, after) {
  const old = diffLines(before), next = diffLines(after);
  let start = 0, end = 0;
  while (start < Math.min(old.length, next.length) && old[start] === next[start]) start++;
  while (end < Math.min(old.length, next.length) - start && old[old.length - 1 - end] === next[next.length - 1 - end]) end++;
  const removed = old.slice(start, old.length - end), added = next.slice(start, next.length - end);
  if (!removed.length && !added.length) {
    return before === after ? "" : "−/+ Apenas a quebra de linha mudou.";
  }
  // Keep unchanged lines between edits when the comparison is small.
  const width = added.length + 1;
  if (removed.length && added.length && (removed.length + 1) * width <= 120000) {
    const lcs = new Uint32Array((removed.length + 1) * width);
    for (let i = removed.length - 1; i >= 0; i--) for (let j = added.length - 1; j >= 0; j--) {
      const at = i * width + j;
      lcs[at] = removed[i] === added[j] ? 1 + lcs[at + width + 1] : Math.max(lcs[at + width], lcs[at + 1]);
    }
    const rows = [];
    let i = 0, j = 0;
    while (i < removed.length || j < added.length) {
      const at = i * width + j;
      if (i < removed.length && j < added.length && removed[i] === added[j]) { rows.push(" " + removed[i]); i++; j++; }
      else if (i < removed.length && (j === added.length || lcs[at + width] >= lcs[at + 1])) rows.push("-" + removed[i++]);
      else rows.push("+" + added[j++]);
    }
    return rows.join("\n");
  }
  return [...removed.map(line => "-" + line), ...added.map(line => "+" + line)].join("\n");
}

// Each diff is split into rows once: the count and the view used to parse it twice.
const rowsCache = new Map();
function diffRows(text) {
  if (rowsCache.has(text)) return rowsCache.get(text);
  const rows = parseRows(text);
  if (rowsCache.size > 300) rowsCache.delete(rowsCache.keys().next().value);   // the oldest goes, not all
  rowsCache.set(text, rows);
  return rows;
}
function parseRows(text) {
  const lines = diffLines(text), rows = [];
  let unified = lines.some(line => /^@@ |^diff --git /.test(line)), hunk = false;
  for (const line of lines) {
    if (/^diff --git /.test(line)) hunk = false;
    if (/^@@ /.test(line)) hunk = true;
    const sign = (!unified || hunk) && /^[+-]/.test(line) ? line[0] : "";
    rows.push({ line, sign });
  }
  return rows;
}

// The parse of each part stays with the part itself: a summary of more than 300 distinct hunks no longer
// pushes the first ones out of the shared cache, and opening one of them reuses its rows instead of parsing on the UI
// again. A WeakMap, so the rows are never serialized with the part (said, showDiff) and go when the part goes.
const partRows = new WeakMap();
function rowsOf(part) {
  if (!part || typeof part !== "object") return diffRows("");
  let rows = partRows.get(part);
  if (!rows) partRows.set(part, rows = diffRows(part.diff || ""));
  return rows;
}

function changeCount(file) {
  let plus = 0, minus = 0;
  for (const part of file.parts) for (const row of rowsOf(part)) {
    if (row.sign === "+") plus++;
    if (row.sign === "-") minus++;
  }
  return plus || minus ? "+" + plus + " / −" + minus : "";
}

function gitPath(value, stripPrefix = true) {
  if (value.startsWith('"') && value.endsWith('"')) {
    const bytes = [], encoder = new TextEncoder();
    for (const token of value.slice(1, -1).match(/\\[0-7]{3}|\\.|[\s\S]/gu) || []) {
      if (/^\\[0-7]{3}$/.test(token)) bytes.push(parseInt(token.slice(1), 8));
      else bytes.push(...encoder.encode(token.replace(/^\\/, "")));
    }
    value = new TextDecoder().decode(new Uint8Array(bytes));
  }
  return stripPrefix ? value.replace(/^[ab]\//, "") : value;
}

function unifiedFiles(diff) {
  if (typeof diff !== "string") return [];
  const items = [];
  for (const chunk of diff.split(/(?=^diff --git )/m)) {
    if (!chunk.startsWith("diff --git ")) continue;
    const headerEnd = chunk.search(/^@@ /m), header = headerEnd < 0 ? chunk : chunk.slice(0, headerEnd);
    const before = header.match(/^--- (.+)$/m)?.[1].split("\t")[0].trimEnd();
    const after = header.match(/^\+\+\+ (.+)$/m)?.[1].split("\t")[0].trimEnd();
    const paths = header.match(/^diff --git (.+?) ("?b\/.+)$/m);
    const renamed = header.match(/^rename to (.+)$/m)?.[1].trimEnd();
    const name = renamed || (after === "/dev/null" ? before : after) || paths?.[2]?.trimEnd();
    if (!name) continue;
    items.push({ path: gitPath(name, !renamed), kind: before === "/dev/null" || /^new file mode/m.test(header) ? "add" :
      after === "/dev/null" || /^deleted file mode/m.test(header) ? "delete" : "update", diff: chunk });
  }
  return items;
}
