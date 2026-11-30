const bridge = window.chrome?.webview;
const content = document.getElementById("document");
const send = message => bridge?.postMessage(message);
const documentLinks = pathLinks(content, send);

function showDocument(message) {
  content.innerHTML = markdown(message.text, true);
  if (!message.line) return;
  let target;
  for (const node of content.querySelectorAll("[data-line]")) {
    const line = Number(node.dataset.line);
    if (line > message.line) break;
    target = node;
  }
  if (target) {
    target.classList.add("requested-line");
    target.scrollIntoView({ block: "center" });
  }
}

document.getElementById("editor").onclick = () => send({ t: "editor" });
document.getElementById("reveal").onclick = () => send({ t: "reveal" });
content.addEventListener("click", e => {
  const link = e.target.closest("a");
  if (link && !link.hasAttribute("data-path")) {
    e.preventDefault();
    send({ t: "openExternal", url: link.getAttribute("href") });
  }
  if (e.target.classList.contains("copy")) {
    const b = e.target, show = t => { b.textContent = t; setTimeout(() => b.textContent = "copiar", 1400); };
    navigator.clipboard.writeText(b.nextElementSibling.textContent).then(() => show("copiado"), () => show("não copiou"));
  }
});
bridge?.addEventListener("message", ({ data: m }) => {
  if (m.t === "documentInfo") {
    document.getElementById("name").textContent = m.title;
    document.getElementById("path").textContent = m.path;
  }
  if (m.t === "document") showDocument(m);
  if (m.t === "pathTypes") documentLinks.receive(m);
  if (m.t === "hint") {
    const status = document.getElementById("status");
    status.textContent = m.text;
    status.className = m.kind || "err";
  }
});
send({ t: "ready" });
