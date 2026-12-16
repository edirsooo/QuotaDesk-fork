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
  const identity = document[Symbol.for("qd.cursor.identity")];
  const bounds = src.getBoundingClientRect();
  const fit = Math.min(bounds.width/src.width, bounds.height/src.height);
  const boxes = [];
  for (const cursor of surface.querySelectorAll("[data-agent-browser-cursor]")) {
    const style = getComputedStyle(cursor);
    if (!cursor.getClientRects().length || Number(style.opacity) === 0 || style.visibility !== "visible" || !fit) continue;
    const p = cursor.getBoundingClientRect();
    const x = dst.width * (.5 + (p.left-bounds.left-bounds.width/2)/(fit*src.width));
    const y = dst.height * (.5 + (p.top-bounds.top-bounds.height/2)/(fit*src.height));
    if (x < 0 || y < 0 || x > dst.width || y > dst.height) continue;
    const who = typeof identity === "function" ? identity(surface,cursor) : null;
    const userLabel = label && label !== "Agente" ? label : "";
    const text = userLabel ? userLabel + (who ? " · " + who.code : "") : who?.label || "Agente";
    const ink = who?.color || "#3ce1c5";
    const click = cursor.querySelector(".animate-status-ping");
    ctx.strokeStyle = ink;
    ctx.lineWidth = 3;
    ctx.beginPath();ctx.arc(x,y,click ? 17 : 8,0,2*Math.PI);ctx.stroke();
    if (click) {
      ctx.fillStyle = ink;
      ctx.beginPath();ctx.arc(x,y,5,0,2*Math.PI);ctx.fill();
    }
    ctx.font = "bold 14px system-ui";
    const width = Math.min(dst.width,Math.ceil(ctx.measureText(text).width)+16);
    if (width <= 16 || dst.height < 24) continue;
    const left = Math.max(0, x+16+width <= dst.width ? x+16 : x-16-width);
    const below = Math.min(dst.height-24,y+16);
    const above = Math.max(0,y-40);
    const rows = y+40 <= dst.height ? [below,above] : [above,below];
    const free = top => boxes.every(b => left >= b.right || left+width <= b.left || top >= b.top+25 || top+25 <= b.top);
    let topY = rows.find(free);
    if (topY === undefined) {
      for (let row=0; row<=dst.height-24;row+=25) if (free(row)) {topY=row;break}
      topY ??= rows[0];
    }
    boxes.push({left,right:left+width,top:topY});
    ctx.fillStyle = "#101926";ctx.fillRect(left,topY,width,24);
    ctx.fillStyle = ink;ctx.fillText(text,left+8,topY+17,width-16);
  }
  return { key:key(surface), frame:dst.toDataURL("image/jpeg",.78) };
}
