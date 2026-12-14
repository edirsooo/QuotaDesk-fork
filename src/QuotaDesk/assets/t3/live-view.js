// Read only the T3 preview. Never follow a conversation or browser switch silently.
(origin, pinned, label, widthLimit = 960) => {
  if (self !== top || location.origin !== origin) return null;
  const visible = el => el && el.clientWidth && el.clientHeight &&
    getComputedStyle(el).visibility === "visible" && getComputedStyle(el).display !== "none";
  const surfaces = [...document.querySelectorAll("[data-server-browser-surface]")]
    .filter(s => visible(s) && !s.querySelector("embed") && visible(s.querySelector("canvas")));
  const key = s => JSON.stringify([location.pathname, s.closest("[data-preview-view]")?.dataset.threadKey, s.dataset.serverBrowserSurface]);
  const surface = pinned ? surfaces.find(s => key(s) === pinned) : surfaces[0];
  if (!surface) return null;
  const src = surface.querySelector("canvas");
  if (!src.width || !src.height) return null;
  const dst = document.createElement("canvas");
  const scale = Math.min(1, widthLimit/src.width, (widthLimit * 0.625)/src.height);
  dst.width = Math.max(1, Math.round(src.width*scale));
  dst.height = Math.max(1, Math.round(src.height*scale));
  const ctx = dst.getContext("2d");
  ctx.drawImage(src, 0, 0, dst.width, dst.height);
  const cursor = surface.querySelector("[data-agent-browser-cursor]");
  if (cursor && getComputedStyle(cursor).opacity !== "0" && getComputedStyle(cursor).visibility === "visible") {
    const r = src.getBoundingClientRect(), p = cursor.getBoundingClientRect();
    const fit = Math.min(r.width/src.width, r.height/src.height);
    const x = dst.width/2 + (p.left-r.left-r.width/2)*scale/fit;
    const y = dst.height/2 + (p.top-r.top-r.height/2)*scale/fit;
    const click = cursor.querySelector(".animate-status-ping");
    ctx.strokeStyle = click ? "#ffb741" : "#3ce1c5";
    ctx.lineWidth = 3;
    ctx.beginPath(); ctx.arc(x,y,click ? 18 : 8,0,2*Math.PI); ctx.stroke();
    ctx.font = "bold 14px Segoe UI";
    const width = ctx.measureText(label).width + 16;
    const left = Math.max(0, Math.min(x+12,dst.width-width));
    const topY = Math.max(0, Math.min(y+12,dst.height-24));
    ctx.fillStyle = "#101c30"; ctx.fillRect(left,topY,width,24);
    ctx.fillStyle = "#fff"; ctx.fillText(label,left+8,topY+17);
  }
  return { key:key(surface), frame:dst.toDataURL("image/jpeg",.78) };
}
