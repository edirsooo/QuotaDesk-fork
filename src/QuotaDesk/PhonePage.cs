namespace AIUsageMonitor;

/// <summary>The phone page: the panel's rooms on top (all the characters) and one card per tool below.</summary>
internal static class PhonePage
{
    public const string Html = """
<!doctype html>
<html lang="pt-BR">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1, viewport-fit=cover">
<meta name="theme-color" content="#090a14">
<meta name="apple-mobile-web-app-capable" content="yes">
<meta name="apple-mobile-web-app-title" content="QuotaDesk">
<link rel="manifest" href="/manifest.webmanifest?k=__KEY__">
<link rel="icon" href="/icon.png">
<link rel="apple-touch-icon" href="/icon.png">
<title>QuotaDesk</title>
<style>
  :root { --bg:#090a14; --card:#11132a; --edge:#282c4e; --text:#eaeeff; --dim:#98a0c4; --amber:#ffbe46; --red:#ff6b6b; --green:#3cffaa; }
  * { box-sizing:border-box; }
  body { margin:0; background:var(--bg); color:var(--text); font:15px/1.35 ui-monospace,"Cascadia Mono","JetBrains Mono",Menlo,monospace; padding:env(safe-area-inset-top) 0 24px; }
  header { display:flex; align-items:center; gap:10px; padding:14px 16px 8px; }
  header img { width:28px; height:28px; image-rendering:pixelated; border-radius:6px; }
  header h1 { font-size:17px; margin:0; letter-spacing:.06em; }
  header small { color:var(--dim); margin-left:auto; font-size:12px; }
  button { background:#1d2140; color:var(--text); border:1px solid var(--edge); border-radius:8px; padding:6px 10px; font:inherit; font-size:13px; }
  .scene { margin:4px 12px 10px; border:1px solid var(--edge); border-radius:10px; overflow:auto; background:#05070f; -webkit-overflow-scrolling:touch; }
  .scene img { display:block; width:100%; height:auto; image-rendering:auto; }
  .scene.big img { width:220%; }
  .hint { color:var(--dim); font-size:11px; margin:-4px 16px 10px; }
  .grid { display:grid; grid-template-columns:repeat(auto-fill,minmax(300px,1fr)); gap:10px; padding:0 12px; }
  .card { background:var(--card); border:1px solid var(--edge); border-left:4px solid var(--c,#888); border-radius:10px; padding:10px 12px; }
  .card h2 { font-size:14px; margin:0 0 6px; display:flex; justify-content:space-between; gap:8px; letter-spacing:.04em; }
  .card h2 span { color:var(--dim); font-weight:normal; font-size:12px; }
  .row { margin:6px 0; }
  .row .top { display:flex; justify-content:space-between; font-size:13px; }
  .bar { height:8px; background:#1e2140; border-radius:5px; overflow:hidden; margin-top:3px; }
  .bar i { display:block; height:100%; background:var(--c,#888); border-radius:5px; }
  .dim { color:var(--dim); font-size:12px; }
  .alert { color:var(--amber); font-size:12px; margin-top:4px; }
  .alert.severe { color:var(--red); }
  .stale { color:var(--amber); }
  ul { margin:4px 0 0; padding-left:18px; }
  .err { color:var(--red); padding:16px; }
</style>
</head>
<body>
<header><img src="/icon.png" alt=""><h1>QUOTADESK</h1><small id="at">…</small><button id="reload">↻</button></header>
<div class="scene" id="scene"><img id="sceneImg" alt="Personagens do QuotaDesk"></div>
<div class="hint">Toque nos personagens para ampliar. Para virar app: menu do navegador → "Adicionar à tela inicial".</div>
<div class="grid" id="cards"></div>
<script>
const K = new URLSearchParams(location.search).get("k") || "";
const $ = id => document.getElementById(id);
const esc = s => String(s ?? "").replace(/[&<>"]/g, c => ({ "&":"&amp;", "<":"&lt;", ">":"&gt;", '"':"&quot;" })[c]);
const N = n => n == null ? "—" : Number(n).toLocaleString("pt-BR", { maximumFractionDigits: n % 1 ? 2 : 0 });
function until(iso) {
  if (!iso) return "";
  const ms = new Date(iso) - Date.now();
  if (ms <= 0) return "renovou";
  const m = Math.round(ms / 60000), h = Math.floor(m / 60), d = Math.floor(h / 24);
  return d >= 1 ? `renova em ${d}d ${h % 24}h` : h >= 1 ? `renova em ${h}h ${String(m % 60).padStart(2, "0")}min` : `renova em ${m} min`;
}
function bar(pct, color) { return `<div class="bar"><i style="width:${Math.max(0, Math.min(100, pct || 0))}%;background:${color}"></i></div>`; }
function card(c) {
  if (c.kind === "credit") {
    const left = c.allowance ? 100 - Math.min(100, c.used ?? (100 - c.available / c.allowance * 100)) : null;
    return `<div class="card" style="--c:${c.color}"><h2>${esc(c.name)}<span class="${c.stale ? "stale" : ""}">${c.at ? new Date(c.at).toLocaleString("pt-BR", { day:"2-digit", month:"2-digit", hour:"2-digit", minute:"2-digit" }) : "sem leitura"}</span></h2>
      <div class="row"><div class="top"><b>${N(c.available)}${c.allowance ? ` <span class="dim">de ${N(c.allowance)}</span>` : ""}</b><span class="dim">${c.renews ? until(c.renews) : ""}</span></div>
      ${left != null ? bar(left, c.color) : ""}</div>${c.alert ? `<div class="alert ${c.severe ? "severe" : ""}">⚠ ${esc(c.alert)}</div>` : ""}</div>`;
  }
  const rows = (c.windows || []).map(w => `<div class="row"><div class="top"><span>${esc(w.label)}</span><span><b>${Math.round(w.used)}%</b> <span class="dim">${until(w.resets)}</span></span></div>${bar(w.used, w.used >= 90 ? "var(--red)" : w.used >= 70 ? "var(--amber)" : c.color)}</div>`).join("");
  const state = { working: "trabalhando", waiting: "esperando você", idle: "parado" }[c.state] || "";
  return `<div class="card" style="--c:${c.color}"><h2>${esc(c.name)}<span class="${c.stale ? "stale" : ""}">${state}</span></h2>${rows || `<div class="dim">${esc(c.error || "sem leitura")}</div>`}</div>`;
}
function pcCard(p) {
  if (!p) return "";
  const t = p.task;
  return `<div class="card" style="--c:#7ad7ff"><h2>PC<span>${esc(p.verdict)}</span></h2>
    <div class="dim">CPU ${p.cpu}%${p.gpu != null ? ` · GPU ${p.gpu}%` : ""} · RAM ${p.ram}%${p.cpuTemp ? ` · ${Math.round(p.cpuTemp)}°C` : ""}</div>
    ${t ? `<div class="row"><div class="top"><span>${esc(t.line)}</span><span class="dim">${t.eta != null ? "falta " + Math.ceil(t.eta / 60) + " min" : ""}</span></div>${t.progress != null ? bar(t.progress * 100, "#7ad7ff") : ""}</div>` : ""}</div>`;
}
async function load() {
  try {
    const r = await fetch("/api/status?k=" + encodeURIComponent(K), { cache: "no-store" });
    if (!r.ok) throw new Error(r.status);
    const s = await r.json();
    $("at").textContent = new Date(s.at).toLocaleTimeString("pt-BR", { hour: "2-digit", minute: "2-digit" });
    const todo = (s.todo || []).length ? `<div class="card" style="--c:#c48bff"><h2>ROTINA</h2><ul>${s.todo.map(t => `<li>${esc(t)}</li>`).join("")}</ul></div>` : "";
    $("cards").innerHTML = s.cards.map(card).join("") + pcCard(s.pc) + todo;
  } catch (e) { $("cards").innerHTML = `<div class="err">Sem conexão com o QuotaDesk no PC (${esc(e.message)}). O celular precisa estar no mesmo Wi-Fi e o PC ligado.</div>`; }
}
function scene() { $("sceneImg").src = "/scene.png?k=" + encodeURIComponent(K) + "&t=" + Date.now(); }
$("scene").onclick = () => $("scene").classList.toggle("big");
$("reload").onclick = () => { load(); scene(); };
load(); scene();
setInterval(load, 30000);
setInterval(scene, 60000);
document.addEventListener("visibilitychange", () => { if (!document.hidden) { load(); scene(); } });
</script>
</body>
</html>
""";
}
