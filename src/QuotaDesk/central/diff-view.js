const viewHost = window.chrome?.webview;
const picker = document.getElementById("file"), main = document.getElementById("changes");
let files = [];

function element(tag, text, cls) {
  const node = document.createElement(tag);
  if (text != null) node.textContent = text;
  if (cls) node.className = cls;
  return node;
}

// Several files: each opens with its name and count, and its lines are drawn only when opened.
function showDiff() {
  const selected = picker.value === "" ? files : [files[Number(picker.value)]].filter(Boolean);
  main.replaceChildren();
  // "Todas as mudanças" always opens as a summary, even with one file: thousands of lines no longer draw at once.
  const lazy = picker.value === "" || selected.length > 1;
  for (const file of selected) {
    if (!lazy) { main.appendChild(fileSection(file, element("section"))); continue; }
    const box = element("details"), head = element("summary");
    const count = changeCount(file);
    head.append(element("b", file.path), element("span", count ? "  " + count : ""));
    box.appendChild(head);
    box.addEventListener("toggle", () => { if (box.open && !box.dataset.drawn) { box.dataset.drawn = "1"; fileSection(file, box, true); } });
    main.appendChild(box);
  }
}

function fileSection(file, section, inDetails) {
  {
    let remaining = 16000;
    if (!inDetails) section.appendChild(element("h2", file.path));
    const count = changeCount(file);
    if (count && !inDetails) section.appendChild(element("p", count));
    if (!file.parts.length) section.appendChild(element("p", "O provedor não registrou o diff deste arquivo."));
    for (const part of file.parts) {
      section.appendChild(element("p", part.label));
      if (!part.diff) { section.appendChild(element("p", "Sem diferença no trecho informado.")); continue; }
      // The rows the summary already parsed for this very part (rowsOf, change-diff.js): no second parse on expanding.
      const pre = element("pre"), rows = rowsOf(part);
      const size = Math.min(4000, rows.length, remaining);
      for (const row of rows.slice(0, size))
        pre.appendChild(element("span", row.line, row.sign === "+" ? "plus" : row.sign === "-" ? "minus" : ""));
      remaining -= size;
      if (size) section.appendChild(pre);
      if (part.clipped || rows.length > size) section.appendChild(element("p", "Diff exibido parcialmente.", "notice"));
    }
    if (file.clipped) section.appendChild(element("p", "Parte das mudanças excedeu o limite do histórico ou da resposta.", "notice"));
  }
  return section;
}

picker.onchange = showDiff;
if (viewHost) {
  viewHost.addEventListener("message", ({ data }) => {
    if (data?.t !== "diffData") return;
    files = data.files;
    picker.replaceChildren(new Option("Todas as mudanças da resposta", ""));
    files.forEach((file, i) => picker.add(new Option(file.path, String(i))));
    const found = files.findIndex(file => file.path === data.path);
    picker.value = found < 0 ? "" : String(found);
    showDiff();
  });
  viewHost.postMessage({ t: "ready" });
}
